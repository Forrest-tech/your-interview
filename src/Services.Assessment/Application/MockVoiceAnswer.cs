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

using Msg = YourInterview.Services.Assessment.Localization.AssessmentMessages;

namespace YourInterview.Services.Assessment.Application;

/// <summary>口述作答的入口限制(S23)。</summary>
public static class VoiceAnswerLimits
{
    public const int MaxAudioBytes = 25 * 1024 * 1024;

    /// <summary>
    /// 按规格与协调者决定:单次口述最长 5 分钟。
    /// 风险:Azure 短音频 REST 单次上限为 60 秒,超过 60 秒的录音可能被上游拒绝(见 evidence/S23-live.md)。
    /// </summary>
    public const double MaxDurationSeconds = 300.0;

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
    ISttClient stt,
    ISender sender)
    : IRequestHandler<AnswerVoiceQuestionCommand, Result>
{
    public const string NotConfiguredCode = "speech.notConfigured";
    public const string NoSpeechCode = "speech.noSpeech";

    public async Task<Result> Handle(AnswerVoiceQuestionCommand r, CancellationToken ct)
    {
        var s = await db.Sessions.Include(x => x.Questions)
            .FirstOrDefaultAsync(x => x.Id == r.SessionId && x.UserId == r.UserId, ct);
        if (s is null) return Result.Failure(Msg.NotFound("模拟练习", "assessment.notFound.session"));

        var q = s.Questions.FirstOrDefault(x => x.Id == r.QuestionId);
        if (q is null) return Result.Failure(Msg.NotFound("题目", "assessment.notFound.question"));
        if (q.State == QuestionState.Scored)
            return Result.Failure(Msg.Validation("Answer", "assessment.question.alreadyScored"));

        // 用户自己的 Speech key(AiGateway 保管)。没有就明确拒绝,不回落到他人/环境密钥。
        // 假转写(Speech:Provider=Fake)不需要密钥,此时不取密钥、不出站。
        var creds = stt.RequiresUserKey
            ? await keys.ResolveAsync(r.UserId, ct)
            : new SpeechKeySnapshot(null, "fake", null);
        if (stt.RequiresUserKey && !creds.HasKey)
            return Result.Failure(Msg.Validation(NotConfiguredCode, "assessment.voice.notConfigured"));

        var recordingId = Guid.NewGuid();
        var ext = r.ContentType.Contains("ogg", StringComparison.OrdinalIgnoreCase) ? "ogg" : "webm";
        await using var stream = new MemoryStream(r.Audio, writable: false);
        var audioPath = await audioStore.SaveAsync(r.UserId, recordingId, ext, stream, ct);

        var transcript = await stt.TranscribeAsync(r.Audio, r.ContentType, creds, ct);
        if (transcript.Status != "Success" || string.IsNullOrWhiteSpace(transcript.Text))
            return Result.Failure(Msg.Validation(NoSpeechCode, "assessment.voice.noSpeech"));

        // 口述无脚本:规格未定义发音的参考文本,故不做逐词发音评估。发音一律 null(显示"—"),不编造。
        // 流利度与语句完整性由转写文本的指标规则评分。
        var segments = new List<TranscriptSegment>
        {
            new(0, 0, r.DurationSeconds, transcript.Text, "CANDIDATE", 1.0)
        };
        var metrics = SpeechMetricsCalculator.Calculate(segments, [], r.DurationSeconds, hasAudio: true);
        var speech = SpeechScoring.Score(metrics);
        var speechJson = new MockSpeechScores(null, speech.Fluency, speech.SentenceIntegrity).ToJson();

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
