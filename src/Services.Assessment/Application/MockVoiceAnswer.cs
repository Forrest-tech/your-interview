using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.BuildingBlocks.Speech;
using YourInterview.SharedContracts.Analysis;
using YourInterview.Services.Assessment.Domain;
using YourInterview.Services.Assessment.Infrastructure.Persistence;
using YourInterview.Services.Assessment.Infrastructure.Speech;
using YourInterview.Services.Assessment.Infrastructure.Storage;

namespace YourInterview.Services.Assessment.Application;

/// <summary>口述作答的入口限制(S23)。</summary>
public static class VoiceAnswerLimits
{
    public const int MaxAudioBytes = 25 * 1024 * 1024;

    /// <summary>
    /// 规格写的是 5 分钟,但 Azure 短音频 REST 单次上限 60 秒,故按平台上限拒绝。
    /// 冲突已登记在 S23 报告的 Blocked/conflicts 中。
    /// </summary>
    public const double MaxDurationSeconds = AzureSttClient.MaxShortAudioSeconds;

    /// <summary>允许的容器。webm(Chromium 默认)是否被 Azure REST 接受需真机核实,见报告。</summary>
    public static readonly string[] AllowedContentTypes = ["audio/webm", "audio/ogg"];

    public static string? NormalizeContentType(string? raw)
    {
        var baseType = raw?.Split(';')[0].Trim().ToLowerInvariant();
        return baseType is not null && AllowedContentTypes.Contains(baseType) ? baseType : null;
    }
}

/// <summary>
/// 口述作答(S23):转写 → 发音/流利度/完整性规则评分 → 写入作答。
/// 内容维度在随后的 score-ai 中由 LLM 评分。
/// </summary>
public sealed record AnswerVoiceQuestionCommand(Guid SessionId, Guid QuestionId, Guid UserId,
    byte[] Audio, string ContentType, double DurationSeconds, uint? Version = null) : IRequest<Result>;

public sealed class AnswerVoiceQuestionCommandHandler(
    AssessmentDbContext db,
    ISpeechKeyProvider keys,
    IAudioStore audioStore,
    AzureSttClient stt,
    PronunciationAssessor assessor,
    ISender sender)
    : IRequestHandler<AnswerVoiceQuestionCommand, Result>
{
    public const string NotConfiguredCode = "speech.notConfigured";
    public const string NoSpeechCode = "speech.noSpeech";

    public async Task<Result> Handle(AnswerVoiceQuestionCommand r, CancellationToken ct)
    {
        var s = await db.Sessions.Include(x => x.Questions)
            .FirstOrDefaultAsync(x => x.Id == r.SessionId && x.UserId == r.UserId, ct);
        if (s is null) return Result.Failure(Error.NotFound("模拟练习"));

        var q = s.Questions.FirstOrDefault(x => x.Id == r.QuestionId);
        if (q is null) return Result.Failure(Error.NotFound("题目"));
        if (q.State == QuestionState.Scored)
            return Result.Failure(Error.Validation("Answer", "该题已评分,不能重复作答"));

        // 用户自己的 Speech key(AiGateway 保管)。没有就明确拒绝,不回落到他人/环境密钥。
        var creds = await keys.ResolveAsync(r.UserId, ct);
        if (!creds.HasKey)
            return Result.Failure(Error.Validation(NotConfiguredCode, "尚未配置语音密钥,请到设置页保存 Azure Speech 密钥后再口述作答。"));

        var recordingId = Guid.NewGuid();
        var ext = r.ContentType.Contains("ogg", StringComparison.OrdinalIgnoreCase) ? "ogg" : "webm";
        await using var stream = new MemoryStream(r.Audio, writable: false);
        var audioPath = await audioStore.SaveAsync(r.UserId, recordingId, ext, stream, ct);

        var transcript = await stt.TranscribeAsync(r.Audio, r.ContentType, creds, ct);
        if (transcript.Status != "Success" || string.IsNullOrWhiteSpace(transcript.Text))
            return Result.Failure(Error.Validation(NoSpeechCode, "没有识别到语音内容,请再说一次或改用打字作答。"));

        // 发音:以转写文本为参考文本做逐词评估(见报告 Blocked/conflicts:无脚本的口述发音属自洽度量)。
        var pron = await assessor.AssessAsync(r.Audio, transcript.Text, "en-US", ct, r.UserId);
        var words = pron.Words.Select(w => new WordPronunciation(w.Word, w.Accuracy, null,
            w.OffsetMs / 1000.0, (w.OffsetMs + w.DurationMs) / 1000.0)).ToList();

        var segments = new List<TranscriptSegment>
        {
            new(0, 0, r.DurationSeconds, transcript.Text, "CANDIDATE", 1.0)
        };
        var metrics = SpeechMetricsCalculator.Calculate(segments, words, r.DurationSeconds, hasAudio: true);
        var speech = SpeechScoring.Score(metrics);
        var speechJson = new MockSpeechScores(speech.Pronunciation, speech.Fluency, speech.SentenceIntegrity).ToJson();

        var transcriptJson = JsonSerializer.Serialize(new
        {
            text = transcript.Text,
            words = transcript.Words.Select(w => new { w.Word, w.StartSeconds, w.DurationSeconds })
        });

        return await sender.Send(new AnswerQuestionCommand(r.SessionId, r.QuestionId, r.UserId,
            transcript.Text, audioPath, r.DurationSeconds, transcriptJson, r.Version,
            AnswerModes.Voice, speechJson), ct);
    }
}
