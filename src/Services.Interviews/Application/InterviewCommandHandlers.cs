using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Interviews.Domain;
using YourInterview.Services.Interviews.Domain.JsonFields;
using YourInterview.Services.Interviews.Infrastructure.Persistence;
using YourInterview.Services.Interviews.Infrastructure.Services;
using YourInterview.Services.Interviews.Infrastructure.Storage;
using YourInterview.SharedContracts.Ai;
using YourInterview.Services.Interviews.Localization;

namespace YourInterview.Services.Interviews.Application;

// ============================ Handler:命令 ============================

public sealed class CreateEntryCommandHandler(InterviewsDbContext db)
    : IRequestHandler<CreateEntryCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(CreateEntryCommand request, CancellationToken ct)
    {
        // FUN-03(票10):JobApplicationId 幂等 —— Tracker 点 Prep 重复点击/重试时,
        // 当前用户名下已有同 JobApplicationId 的条目就直接返回既有条目 id、不新建,
        // 否则同一投递散落两条备考记录,轮次/材料各记一半。口径与票03 用户隔离
        // 一致:只查当前用户自己的条目(全局过滤器之外再显式带 UserId 谓词);
        // 软删条目被全局过滤器排除,删除后重新 Prep 仍可正常新建。
        // 无 JobApplicationId(或空 Guid)的建单不参与去重,行为不变。
        // 存量若已有多条重复,返回最早建的那条(原始条目)。
        if (request.JobApplicationId is { } jobApplicationId && jobApplicationId != Guid.Empty)
        {
            var existingId = await db.Entries.AsNoTracking()
                .Where(x => x.UserId == request.UserId && x.JobApplicationId == jobApplicationId)
                .OrderBy(x => x.CreatedAt)
                .Select(x => (Guid?)x.Id)
                .FirstOrDefaultAsync(ct);
            if (existingId is not null)
                return Result.Success(existingId.Value);
        }

        // CompanyId 可空:Tracker 一键创建时只知道公司名,按名复用已有公司的 Id,
        // 找不到则生成新的 —— 避免 Guid.Empty 导致公司树聚合错乱。
        var companyId = request.CompanyId;
        if (companyId is null || companyId == Guid.Empty)
        {
            var existing = await db.Entries.AsNoTracking()
                .Where(x => x.CompanyName == request.CompanyName && x.UserId == request.UserId)
                .Select(x => x.CompanyId)
                .FirstOrDefaultAsync(ct);
            companyId = existing == Guid.Empty ? Guid.NewGuid() : existing;
        }

        var entry = new InterviewEntry(companyId.Value, request.CompanyName, request.Role,
            request.JobApplicationId, userId: request.UserId);

        if (request.CompanyProfile is not null || request.JdText is not null
            || request.JdSummary is not null || request.Interviewers is not null
            || request.InterviewDate is not null || request.Location is not null
            || request.Notes is not null)
        {
            entry.UpdateBasicInfo(request.CompanyName, request.Role, request.CompanyProfile,
                request.JdText, request.JdSummary, 1, request.InterviewDate,
                request.InterviewFormat, request.Interviewers, request.Location, null,
                request.Notes);
        }

        // 从 Tracker 建条目必须至少有一个 Round 实体,否则 Rounds tab 与 Basic info 不一致
        var round = entry.AddRound();
        if (request.InterviewDate is not null || request.InterviewFormat is not null
            || request.Interviewers is not null || request.Location is not null)
        {
            entry.UpdateRound(round.Id, round.Stage, request.InterviewDate,
                request.Interviewers, request.InterviewFormat, request.Location,
                round.Outcome, null, null);
        }

        db.Entries.Add(entry);
        await db.SaveChangesAsync(ct);
        // CONF-CAL-2:建单带的首轮排期即时生成提醒(派生数据,失败不连坐,查询侧对账兜底)。
        await ReminderSync.SafeSyncEntryAsync(db, request.UserId, entry.Id, ct);
        return Result.Success(entry.Id);
    }
}

public sealed class UpdateEntryCommandHandler(InterviewsDbContext db)
    : IRequestHandler<UpdateEntryCommand, Result>
{
    public async Task<Result> Handle(UpdateEntryCommand request, CancellationToken ct)
    {
        // 票04:UpdateBasicInfo 要按 RoundNo 找对应轮次的定论枚举填结构化 outcome,
        // 必须带 Rounds 加载,否则 _rounds 为空、事件永远无枚举。
        var e = await db.Entries.Include(x => x.Rounds).FirstOrDefaultAsync(x => x.Id == request.Id && x.UserId == request.UserId, ct);
        if (e is null) return Result.Failure(InterviewsErrors.EntryNotFound());
        ConcurrencyPin.Pin(db, e, request.Version);

        // 票186 W3:变异前取派生 Outcome,变异后、保存前按变前/变后对比刷新进入时刻。
        var beforeOutcome = InterviewMappingExtensions.DeriveOutcome(e);
        e.UpdateBasicInfo(request.CompanyName, request.Role, request.CompanyProfile,
            request.JdText, request.JdSummary, request.RoundNo, request.InterviewDate,
            request.InterviewFormat, request.Interviewers, request.Location, request.Result,
            request.Notes, request.QuestionsToAskJson);
        if (request.DebriefJson is not null)
            e.SetDebrief(request.DebriefJson);
        InterviewMappingExtensions.RefreshEnteredActiveAt(e, beforeOutcome);

        await db.SaveChangesAsync(ct);
        // CONF-CAL-2:基本信息里的日期/结果变更可能影响轮次排期与终态,同步提醒。
        await ReminderSync.SafeSyncEntryAsync(db, request.UserId, e.Id, ct);
        return Result.Success();
    }
}

public sealed class LinkJobApplicationCommandHandler(InterviewsDbContext db)
    : IRequestHandler<LinkJobApplicationCommand, Result>
{
    public async Task<Result> Handle(LinkJobApplicationCommand request, CancellationToken ct)
    {
        var e = await db.Entries.FirstOrDefaultAsync(x => x.Id == request.Id && x.UserId == request.UserId, ct);
        if (e is null) return Result.Failure(InterviewsErrors.EntryNotFound());
        if (e.LinkJobApplication(request.JobApplicationId))
            await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

public sealed class DeleteEntryCommandHandler(InterviewsDbContext db)
    : IRequestHandler<DeleteEntryCommand, Result>
{
    public async Task<Result> Handle(DeleteEntryCommand request, CancellationToken ct)
    {
        var e = await db.Entries.FirstOrDefaultAsync(x => x.Id == request.Id && x.UserId == request.UserId, ct);
        if (e is null) return Result.Failure(InterviewsErrors.EntryNotFound());
        ConcurrencyPin.Pin(db, e, request.Version);
        e.MarkDeleted();   // 软删除:全局查询过滤器会自动隐藏
        await db.SaveChangesAsync(ct);
        // CONF-CAL-2:条目删除 → 其待触发提醒取消(同步层按「条目不可见」对账)。
        await ReminderSync.SafeSyncEntryAsync(db, request.UserId, e.Id, ct);
        return Result.Success();
    }
}

public sealed class AttachAssetCommandHandler(InterviewsDbContext db)
    : IRequestHandler<AttachAssetCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(AttachAssetCommand request, CancellationToken ct)
    {
        // 带子集合加载 —— 聚合方法要往集合里加东西(Rounds 用于校验 RoundId)
        var e = await db.Entries.Include(x => x.Assets).Include(x => x.Questions)
            .Include(x => x.Weaknesses).Include(x => x.Rounds)
            .FirstOrDefaultAsync(x => x.Id == request.EntryId && x.UserId == request.UserId, ct);
        if (e is null) return Result.Failure<Guid>(InterviewsErrors.EntryNotFound());

        if (!Enum.TryParse<AssetKind>(request.Kind, true, out var kind))
            return Result.Failure<Guid>(InterviewsErrors.Validation("Asset.InvalidKind", "interviews.asset.invalidKind"));

        // 2026-10-19:阶段枚举(Pre=面试前 / Post=面试后),大小写不敏感
        AssetPhase? phase = null;
        if (!string.IsNullOrWhiteSpace(request.Phase))
        {
            if (!Enum.TryParse<AssetPhase>(request.Phase, true, out var p))
                return Result.Failure<Guid>(InterviewsErrors.Validation("Asset.InvalidPhase", "interviews.asset.invalidPhase"));
            phase = p;
        }

        try
        {
            var asset = e.AttachAsset(kind, request.FileName, request.ContentType, request.SizeBytes,
                request.StoragePath, request.BlobUrl, request.TranscriptText,
                request.TranscriptSegmentsJson, request.DurationSeconds, request.SourceLanguage,
                request.Sha256, request.RoundId, phase, request.MetaJson);
            await db.SaveChangesAsync(ct);
            return Result.Success(asset.Id);
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure<Guid>(Error.Conflict("Asset.InvalidState", ex.Message));
        }
    }
}

public sealed class UploadAssetFileCommandHandler(
    InterviewsDbContext db,
    IInterviewAudioStore store,
    ILogger<UploadAssetFileCommandHandler> logger)
    : IRequestHandler<UploadAssetFileCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(UploadAssetFileCommand request, CancellationToken ct)
    {
        if (request.Content is null || request.Content.CanRead == false)
            return Result.Failure<Guid>(InterviewsErrors.Validation("Asset.EmptyFile", "interviews.audio.empty"));

        if (request.Content.Length > LocalInterviewAudioStore.MaxFileBytes)
            return Result.Failure<Guid>(InterviewsErrors.Validation("Asset.TooLarge",
                "interviews.audio.tooLarge", LocalInterviewAudioStore.MaxFileBytes / 1024 / 1024));

        var e = await db.Entries.Include(x => x.Assets).Include(x => x.Questions)
            .Include(x => x.Weaknesses).Include(x => x.Rounds)
            .FirstOrDefaultAsync(x => x.Id == request.EntryId && x.UserId == request.UserId, ct);
        if (e is null) return Result.Failure<Guid>(InterviewsErrors.EntryNotFound());

        // 1) 先落盘(文件名由存储层生成,天然唯一;tmp+原子改名,崩溃不留半截文件)
        StoredAudioFile stored;
        try
        {
            stored = await store.SaveAsync(request.EntryId, request.FileName, request.Content, ct);
        }
        catch (InvalidOperationException ex)   // 扩展名白名单拒绝
        {
            return Result.Failure<Guid>(Error.Validation("Asset.BadFormat", ex.Message));
        }

        // 2) 再登记元数据。落盘成功但入库失败时,尽力清掉孤儿文件 ——
        //    留着它,巡检永远报"数据库里没有这条资产"。
        AssetPhase? phase = null;
        if (!string.IsNullOrWhiteSpace(request.Phase))
        {
            if (!Enum.TryParse<AssetPhase>(request.Phase, true, out var p2))
                return Result.Failure<Guid>(InterviewsErrors.Validation("Asset.InvalidPhase", "interviews.asset.invalidPhase"));
            phase = p2;
        }
        try
        {
            var asset = e.AttachAsset(AssetKind.Audio, request.FileName, request.ContentType,
                stored.SizeBytes, stored.RelativePath, null, null, null,
                request.DurationSeconds, request.SourceLanguage ?? "en", stored.Sha256,
                request.RoundId, phase);
            await db.SaveChangesAsync(ct);
            return Result.Success(asset.Id);
        }
        catch (InvalidOperationException ex)
        {
            await TryDeleteQuietly(stored.RelativePath, ct);
            return Result.Failure<Guid>(Error.Conflict("Asset.InvalidState", ex.Message));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "登记录音元数据失败,清理已落盘文件 {Path}", stored.RelativePath);
            await TryDeleteQuietly(stored.RelativePath, ct);
            throw;
        }
    }

    private async Task TryDeleteQuietly(string relativePath, CancellationToken ct)
    {
        try { await store.DeleteAsync(relativePath, ct); }
        catch (Exception ex) { logger.LogWarning(ex, "清理孤儿录音文件失败 {Path}", relativePath); }
    }
}

public sealed class GetAssetAudioQueryHandler(
    InterviewsDbContext db,
    IInterviewAudioStore store)
    : IRequestHandler<GetAssetAudioQuery, Result<(Stream, string, string)>>
{
    public async Task<Result<(Stream, string, string)>> Handle(GetAssetAudioQuery request,
        CancellationToken ct)
    {
        if (!await OwnedEntry.ExistsAsync(db, request.EntryId, request.UserId, ct))
            return Result.Failure<(Stream, string, string)>(InterviewsErrors.AssetNotFound());

        var a = await db.Assets.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == request.AssetId
                && x.InterviewEntryId == request.EntryId, ct);
        if (a is null) return Result.Failure<(Stream, string, string)>(InterviewsErrors.AssetNotFound());

        if (string.IsNullOrWhiteSpace(a.StoragePath))
            return Result.Failure<(Stream, string, string)>(InterviewsErrors.NotFound("AssetAudio",
                "interviews.asset.noLocalFile"));

        var stream = await store.OpenReadAsync(a.StoragePath, ct);
        if (stream is null)
            return Result.Failure<(Stream, string, string)>(InterviewsErrors.NotFound("AssetAudio",
                "interviews.audio.fileMissing"));

        return Result.Success((stream,
            a.ContentType ?? "application/octet-stream", a.FileName));
    }
}

/// <summary>读取转写稿(供 Analysis.Worker 文本模式取粘贴文本)。</summary>
public sealed record GetTranscriptQuery(Guid UserId, Guid EntryId, Guid AssetId, Guid? OwnerUserId = null)
    : IRequest<Result<TranscriptPayload>>;

public sealed record TranscriptPayload(string? FullText, string? SegmentsJson);

public sealed class GetTranscriptQueryHandler(InterviewsDbContext db)
    : IRequestHandler<GetTranscriptQuery, Result<TranscriptPayload>>
{
    public async Task<Result<TranscriptPayload>> Handle(GetTranscriptQuery request,
        CancellationToken ct)
    {
        var e = await OwnedEntry.LoadNoTrackingAsync(db, request.EntryId, request.UserId, request.OwnerUserId,
            q => q.Include(x => x.Assets), ct);
        if (e is null) return Result.Failure<TranscriptPayload>(InterviewsErrors.EntryNotFound());
        var a = e.Assets.FirstOrDefault(x => x.Id == request.AssetId);
        if (a is null) return Result.Failure<TranscriptPayload>(InterviewsErrors.AssetNotFound());
        return Result.Success(new TranscriptPayload(a.TranscriptText, a.TranscriptSegmentsJson));
    }
}

public sealed class SaveTranscriptCommandHandler(InterviewsDbContext db)
    : IRequestHandler<SaveTranscriptCommand, Result>
{
    public async Task<Result> Handle(SaveTranscriptCommand request, CancellationToken ct)
    {
        var e = await OwnedEntry.LoadAsync(db, request.EntryId, request.UserId, request.OwnerUserId,
            q => q.Include(x => x.Assets).Include(x => x.Questions).Include(x => x.Weaknesses), ct);
        if (e is null) return Result.Failure(InterviewsErrors.EntryNotFound());

        try
        {
            e.CompleteTranscription(request.AssetId, request.FullText, request.SegmentsJson);
            // 转写稿落库 = 管线走完了前半程:同事务关单(Succeeded)
            await db.StageCloseOpenJobsAsync(request.EntryId, AnalysisJobStatus.Succeeded, null, ct);
            await db.SaveChangesAsync(ct);
            return Result.Success();
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(Error.Conflict("Transcript.InvalidState", ex.Message));
        }
    }
}

/// <summary>
/// S04:排队录音转写前的 Speech 密钥预检(module-review 2026-12)。
/// 只在条目含录音材料时检查 —— 纯文本条目不需要 Speech 密钥,行为不变。
/// 检查的是**调用者自己**的密钥(转发其 JWT 到 AiGateway 的 /api/ai/speech/status),
/// 因此服务账号调用须由调用方通过 SkipSpeechCheck 跳过。
/// </summary>
internal static class SpeechKeyPrecheck
{
    public const string NotConfiguredCode = "speech.notConfigured";

    /// <summary>返回 null = 放行;否则返回应直接回给调用方的失败结果。</summary>
    public static async Task<Result?> CheckAsync(IAiGatewayClient ai, InterviewEntry e, CancellationToken ct)
    {
        var hasAudio = e.Assets.Any(a => a.Kind == AssetKind.Audio && !string.IsNullOrWhiteSpace(a.StoragePath));
        if (!hasAudio) return null;

        bool configured;
        try
        {
            configured = await ai.GetSpeechConfiguredAsync(ct);
        }
        catch (AiGatewayException)
        {
            // 无法确认密钥状态:不放行(避免入队后 Worker 才失败),也不误报"未配置"
            return Result.Failure(new Error("speech.statusUnavailable",
                "Could not verify the Azure Speech key status. Try again shortly.", ErrorType.Failure));
        }

        return configured
            ? null
            : Result.Failure(Error.Conflict(NotConfiguredCode,
                "Azure Speech key is not set. Add your key under Settings > AI before analysing recordings."));
    }
}

public sealed class RequestAnalysisCommandHandler(InterviewsDbContext db, IAiGatewayClient ai)
    : IRequestHandler<RequestAnalysisCommand, Result>
{
    public async Task<Result> Handle(RequestAnalysisCommand request, CancellationToken ct)
    {
        var e = await OwnedEntry.LoadAsync(db, request.EntryId, request.UserId, request.OwnerUserId,
            q => q.Include(x => x.Assets).Include(x => x.Questions).Include(x => x.Weaknesses), ct);
        if (e is null) return Result.Failure(InterviewsErrors.EntryNotFound());

        if (!request.SkipSpeechCheck)
        {
            var block = await SpeechKeyPrecheck.CheckAsync(ai, e, ct);
            if (block is not null) return block;
        }

        try
        {
            e.StartAnalysis();
            await db.SaveChangesAsync(ct);   // 领域事件在保存后由拦截器发布 → 触发 Worker
            return Result.Success();
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(Error.Conflict("Analysis.InvalidState", ex.Message));
        }
    }
}

public sealed class ApplyAnalysisCommandHandler(InterviewsDbContext db, IAiGatewayClient ai)
    : IRequestHandler<ApplyAnalysisCommand, Result>
{
    public async Task<Result> Handle(ApplyAnalysisCommand request, CancellationToken ct)
    {
        var e = await OwnedEntry.LoadAsync(db, request.EntryId, request.UserId, request.OwnerUserId,
            q => q.Include(x => x.Assets).Include(x => x.Questions).Include(x => x.Rounds)
                .Include(x => x.Weaknesses).Include(x => x.Snapshots), ct);
        if (e is null) return Result.Failure(InterviewsErrors.EntryNotFound());

        try
        {
            e.ApplyAnalysis(request.Overall, request.Pronunciation, request.Fluency,
                request.Structure, request.TechnicalDepth, request.Relevance, request.Summary,
                request.Questions, request.Weaknesses, request.SpeechMetricsJson,
                request.CandidateTranscript, request.SentenceIntegrity);
            // A3:每次分析成功回写记一条快照 —— 趋势曲线与"较上次"对比的数据源。
            // DimensionsJson 存 6 维可空分数;Summary 按句切成 3~5 条一句话结论。
            e.AddAnalysisSnapshot(request.Overall,
                PlaybookText.BuildDimensionsJson(request.Overall, request.Pronunciation,
                    request.Fluency, request.Structure, request.TechnicalDepth,
                    request.Relevance),
                PlaybookText.SummaryToBulletsJson(request.Summary));
            // 分析结果回写 = 流水线终点:同事务关单
            await db.StageCloseOpenJobsAsync(request.EntryId, AnalysisJobStatus.Succeeded, null, ct);
            // S20:用户配置了 LLM 凭据时,为本条目各可复盘轮次入队逐题自动复盘(同事务落库)
            await QuestionReviewJobs.EnqueueAfterAnalysisAsync(db, ai, e, DateTimeOffset.UtcNow, ct);
            await db.SaveChangesAsync(ct);
            return Result.Success();
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(Error.Conflict("Analysis.InvalidState", ex.Message));
        }
    }
}

public sealed class MarkEntryFailedCommandHandler(InterviewsDbContext db)
    : IRequestHandler<MarkEntryFailedCommand, Result>
{
    public async Task<Result> Handle(MarkEntryFailedCommand request, CancellationToken ct)
    {
        var e = await OwnedEntry.LoadAsync(db, request.EntryId, request.UserId, request.OwnerUserId, null, ct);
        if (e is null) return Result.Failure(InterviewsErrors.EntryNotFound());
        try
        {
            e.MarkFailed(request.Reason);
            // 失败上报:同事务把任务关成 Failed,原因留档可查
            await db.StageCloseOpenJobsAsync(request.EntryId, AnalysisJobStatus.Failed,
                request.Reason, ct);
            await db.SaveChangesAsync(ct);
            return Result.Success();
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(Error.Conflict("Entry.InvalidState", ex.Message));
        }
    }
}

public sealed class AddQuestionCommandHandler(InterviewsDbContext db)
    : IRequestHandler<AddQuestionCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(AddQuestionCommand request, CancellationToken ct)
    {
        var e = await db.Entries.Include(x => x.Questions).Include(x => x.Rounds)
            .FirstOrDefaultAsync(x => x.Id == request.EntryId && x.UserId == request.UserId, ct);
        if (e is null) return Result.Failure<Guid>(InterviewsErrors.EntryNotFound());

        if (!Enum.TryParse<QuestionCategory>(request.Category, true, out var cat))
            return Result.Failure<Guid>(InterviewsErrors.Validation("Question.InvalidCategory", "interviews.question.invalidCategory"));

        InterviewQuestion q;
        try
        {
            q = e.AddQuestion(request.QuestionText, request.MyAnswerText, cat, request.Difficulty,
                request.RoundId, request.AskedBy);
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure<Guid>(Error.Conflict("Question.InvalidState", ex.Message));
        }
        if (request.Assessment is not null)
            q.UpdateFromAnalysis(request.QuestionText, request.MyAnswerText, request.Assessment,
                cat, request.Difficulty, false, null, null, null);

        await db.SaveChangesAsync(ct);
        return Result.Success(q.Id);
    }
}

public sealed class UpdateQuestionCommandHandler(InterviewsDbContext db)
    : IRequestHandler<UpdateQuestionCommand, Result>
{
    public async Task<Result> Handle(UpdateQuestionCommand request, CancellationToken ct)
    {
        var e = await db.Entries.Include(x => x.Questions).FirstOrDefaultAsync(x => x.Id == request.EntryId && x.UserId == request.UserId, ct);
        if (e is null) return Result.Failure(InterviewsErrors.EntryNotFound());

        if (!Enum.TryParse<QuestionCategory>(request.Category, true, out var cat))
            return Result.Failure(InterviewsErrors.Validation("Question.InvalidCategory", "interviews.question.invalidCategory"));

        // 票101:钉版对象是题目行本身。
        if (request.Version is { } qv)
        {
            var q = e.Questions.FirstOrDefault(x => x.Id == request.QuestionId);
            if (q is not null) ConcurrencyPin.Pin(db, q, qv);
        }

        try
        {
            e.UpdateQuestion(request.QuestionId, request.QuestionText, request.MyAnswerText, cat,
                request.Difficulty, request.Assessment, request.GotStuck, request.StuckReason,
                request.RecommendedAnswer);
            await db.SaveChangesAsync(ct);
            return Result.Success();
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(InterviewsErrors.NotFoundFrom(ex));
        }
    }
}

public sealed class RemoveQuestionCommandHandler(InterviewsDbContext db)
    : IRequestHandler<RemoveQuestionCommand, Result>
{
    public async Task<Result> Handle(RemoveQuestionCommand request, CancellationToken ct)
    {
        var e = await db.Entries.Include(x => x.Questions).FirstOrDefaultAsync(x => x.Id == request.EntryId && x.UserId == request.UserId, ct);
        if (e is null) return Result.Failure(InterviewsErrors.EntryNotFound());
        try
        {
            e.RemoveQuestion(request.QuestionId);
            await db.SaveChangesAsync(ct);
            return Result.Success();
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(InterviewsErrors.NotFoundFrom(ex));
        }
    }
}

public sealed class AddRoundCommandHandler(InterviewsDbContext db)
    : IRequestHandler<AddRoundCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(AddRoundCommand request, CancellationToken ct)
    {
        var e = await db.Entries.Include(x => x.Rounds).FirstOrDefaultAsync(x => x.Id == request.EntryId && x.UserId == request.UserId, ct);
        if (e is null) return Result.Failure<Guid>(InterviewsErrors.EntryNotFound());

        if (!string.IsNullOrWhiteSpace(request.TimeZone) && !ReminderSchedule.IsValidTimeZone(request.TimeZone))
            return Result.Failure<Guid>(InterviewsErrors.Validation("Round.InvalidTimeZone", "interviews.round.invalidTimeZone"));

        var r = e.AddRound(request.Stage);
        // ★ 一次性设置日期/面试官/形式/地点,避免建完再改两步走
        if (request.ScheduledDate.HasValue || !string.IsNullOrWhiteSpace(request.Interviewers) ||
            !string.IsNullOrWhiteSpace(request.Format) || !string.IsNullOrWhiteSpace(request.Location))
        {
            e.UpdateRound(r.Id, request.Stage, request.ScheduledDate, request.Interviewers,
                request.Format, request.Location, InterviewRoundOutcome.Pending, null, null);
        }
        // 2026-10-20 v2 修复:开始时间此前被丢弃 —— 统一入口/沟通建轮次都带时间,必须落库。
        if (!string.IsNullOrWhiteSpace(request.ScheduledTime))
        {
            r.UpdateDetails(null, request.ScheduledTime, null, null, null, null);
        }
        // S15:提醒按轮次时区计算,新建时就记下,不等到首次读提醒才回填。
        if (!string.IsNullOrWhiteSpace(request.TimeZone))
            r.UpdateDetails(null, null, null, null, null, null, timeZone: request.TimeZone.Trim());
        await db.SaveChangesAsync(ct);
        // CONF-CAL-2:新轮次带排期 → 生成两条提醒。
        await ReminderSync.SafeSyncEntryAsync(db, request.UserId, e.Id, ct);
        return Result.Success(r.Id);
    }
}

/// <summary>全局 upcoming:未来 N 天内所有条目的轮次,按日期排序,供日历视图用。</summary>
/// <summary>给日历/即将面试的行补展示编号(编号要看条目的全部轮次,不只查询窗口内的)。</summary>
internal static class UpcomingRoundNumbers
{
    public static async Task<List<UpcomingRoundDto>> ApplyAsync(InterviewsDbContext db, Guid userId,
        List<UpcomingRoundDto> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return rows;
        var entryIds = rows.Select(r => r.EntryId).Distinct().ToList();
        var all = await db.Entries.AsNoTracking()
            .Where(e => e.UserId == userId && entryIds.Contains(e.Id))
            .SelectMany(e => e.Rounds, (e, r) => new { EntryId = e.Id, r.Id, r.ScheduledDate, r.Order })
            .ToListAsync(ct);
        var numbers = all.GroupBy(x => x.EntryId)
            .SelectMany(g => RoundNumbering.Map(g.Select(x => new RoundNumbering.Key(x.Id, x.ScheduledDate, x.Order))))
            .ToDictionary(x => x.Key, x => x.Value);
        return rows.Select(r => r with { DisplayNo = numbers.GetValueOrDefault(r.RoundId, r.Order) }).ToList();
    }
}

public sealed class GetUpcomingRoundsQueryHandler(InterviewsDbContext db)
    : IRequestHandler<GetUpcomingRoundsQuery, Result<List<UpcomingRoundDto>>>
{
    public async Task<Result<List<UpcomingRoundDto>>> Handle(
        GetUpcomingRoundsQuery request, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow.Date);
        // 天数夹到 1–365:不限上界时单次查询可被放大成全表扫描。
        var limit = today.AddDays(Math.Clamp(request.Days, 1, 365));

        var rows = await db.Entries.AsNoTracking()
            .Where(e => e.UserId == request.UserId)
            .SelectMany(e => e.Rounds, (e, r) => new { e, r })
            .Where(x => x.r.ScheduledDate != null
                && x.r.ScheduledDate >= today
                && x.r.ScheduledDate <= limit)
            .OrderBy(x => x.r.ScheduledDate).ThenBy(x => x.r.ScheduledTime)
            .Select(x => new UpcomingRoundDto(
                x.r.Id, x.e.Id, x.e.CompanyName, x.e.Role,
                x.r.Order, x.r.Stage, x.r.ScheduledDate, x.r.ScheduledTime,
                x.r.Interviewers, x.r.Format, x.r.Location,
                x.r.MeetingLink, x.r.Outcome.ToString(), 0))
            .ToListAsync(ct);

        return Result.Success(await UpcomingRoundNumbers.ApplyAsync(db, request.UserId, rows, ct));
    }
}

/// <summary>日历按月取数:闭区间内带日期的轮次,含过去与结果;跨度超过 62 天(含首尾)或 to 早于 from 返回 400。</summary>
public sealed class GetRoundsInRangeQueryHandler(InterviewsDbContext db)
    : IRequestHandler<GetRoundsInRangeQuery, Result<List<UpcomingRoundDto>>>
{
    /// <summary>42 格月历 + 首尾留白;超出即拒绝,防止无界查询。</summary>
    public const int MaxSpanDays = 62;

    public async Task<Result<List<UpcomingRoundDto>>> Handle(GetRoundsInRangeQuery request, CancellationToken ct)
    {
        if (request.To < request.From)
            return Result.Failure<List<UpcomingRoundDto>>(InterviewsErrors.Validation("Rounds.RangeReversed", "interviews.rounds.rangeReversed"));
        var span = request.To.DayNumber - request.From.DayNumber + 1;
        if (span > MaxSpanDays)
            return Result.Failure<List<UpcomingRoundDto>>(
                InterviewsErrors.Validation("Rounds.RangeTooLong", "interviews.rounds.rangeTooLong", MaxSpanDays));

        var rows = await db.Entries.AsNoTracking()
            .Where(e => e.UserId == request.UserId)
            .SelectMany(e => e.Rounds, (e, r) => new { e, r })
            .Where(x => x.r.ScheduledDate != null
                && x.r.ScheduledDate >= request.From
                && x.r.ScheduledDate <= request.To)
            .OrderBy(x => x.r.ScheduledDate).ThenBy(x => x.r.ScheduledTime)
            .Select(x => new UpcomingRoundDto(
                x.r.Id, x.e.Id, x.e.CompanyName, x.e.Role,
                x.r.Order, x.r.Stage, x.r.ScheduledDate, x.r.ScheduledTime,
                x.r.Interviewers, x.r.Format, x.r.Location,
                x.r.MeetingLink, x.r.Outcome.ToString(), 0))
            .ToListAsync(ct);

        return Result.Success(await UpcomingRoundNumbers.ApplyAsync(db, request.UserId, rows, ct));
    }
}

/// <summary>日历「无日期轮次」:该用户全部 ScheduledDate 为空的轮次(不限时间窗),按公司、轮次序排列。</summary>
public sealed class GetUndatedRoundsQueryHandler(InterviewsDbContext db)
    : IRequestHandler<GetUndatedRoundsQuery, Result<List<UpcomingRoundDto>>>
{
    public async Task<Result<List<UpcomingRoundDto>>> Handle(GetUndatedRoundsQuery request, CancellationToken ct)
    {
        var rows = await db.Entries.AsNoTracking()
            .Where(e => e.UserId == request.UserId)
            .SelectMany(e => e.Rounds, (e, r) => new { e, r })
            .Where(x => x.r.ScheduledDate == null)
            .OrderBy(x => x.e.CompanyName).ThenBy(x => x.r.Order)
            .Select(x => new UpcomingRoundDto(
                x.r.Id, x.e.Id, x.e.CompanyName, x.e.Role,
                x.r.Order, x.r.Stage, x.r.ScheduledDate, x.r.ScheduledTime,
                x.r.Interviewers, x.r.Format, x.r.Location,
                x.r.MeetingLink, x.r.Outcome.ToString(), 0))
            .ToListAsync(ct);

        return Result.Success(await UpcomingRoundNumbers.ApplyAsync(db, request.UserId, rows, ct));
    }
}

public sealed class UpdateRoundCommandHandler(InterviewsDbContext db)
    : IRequestHandler<UpdateRoundCommand, Result>
{
    public async Task<Result> Handle(UpdateRoundCommand request, CancellationToken ct)
    {
        var e = await db.Entries.Include(x => x.Rounds).FirstOrDefaultAsync(x => x.Id == request.EntryId && x.UserId == request.UserId, ct);
        if (e is null) return Result.Failure(InterviewsErrors.EntryNotFound());

        // 票216 + S10:下拉框发 'Failed'、枚举无此值——经 RoundOutcomeParser 归一化为 Rejected 别名。
        if (!RoundOutcomeParser.TryParse(request.Outcome, out var outcome))
            return Result.Failure(InterviewsErrors.Validation("Round.InvalidOutcome", "interviews.round.invalidOutcome"));

        // S15:轮次时区必须是可解析的 IANA ID(空串 = 清空,null = 不改)。
        if (!string.IsNullOrWhiteSpace(request.TimeZone) && !ReminderSchedule.IsValidTimeZone(request.TimeZone))
            return Result.Failure(InterviewsErrors.Validation("Round.InvalidTimeZone", "interviews.round.invalidTimeZone"));

        // 票101:钉版对象是轮次行本身。
        if (request.Version is { } rv)
        {
            var r0 = e.Rounds.FirstOrDefault(x => x.Id == request.RoundId);
            if (r0 is not null) ConcurrencyPin.Pin(db, r0, rv);
        }

        try
        {
            // 票186 W2:变异前取派生 Outcome,变异后、保存前按变前/变后对比刷新进入时刻。
            var beforeOutcome = InterviewMappingExtensions.DeriveOutcome(e);
            e.UpdateRound(request.RoundId, request.Stage, request.ScheduledDate, request.Interviewers,
                request.Format, request.Location, outcome, request.Notes, request.Feedback);
            var round = e.Rounds.FirstOrDefault(r => r.Id == request.RoundId);
            round?.UpdateDetails(request.MeetingLink, request.ScheduledTime, request.PrepQuestionsJson,
                request.EmailsJson, request.Transcript, request.RecordingUrl, request.ChecklistJson,
                request.TimeZone?.Trim());
            InterviewMappingExtensions.RefreshEnteredActiveAt(e, beforeOutcome);
            await db.SaveChangesAsync(ct);
            // CONF-CAL-2:改期 → 提醒重算;出终态 → 取消待触发提醒。
            await ReminderSync.SafeSyncEntryAsync(db, request.UserId, e.Id, ct);
            return Result.Success();
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(InterviewsErrors.NotFoundFrom(ex));
        }
    }
}

public sealed class RemoveRoundCommandHandler(InterviewsDbContext db)
    : IRequestHandler<RemoveRoundCommand, Result>
{
    public async Task<Result> Handle(RemoveRoundCommand request, CancellationToken ct)
    {
        var e = await db.Entries.Include(x => x.Rounds).FirstOrDefaultAsync(x => x.Id == request.EntryId && x.UserId == request.UserId, ct);
        if (e is null) return Result.Failure(InterviewsErrors.EntryNotFound());
        try
        {
            // 票186 W4:变异前取派生 Outcome,变异后、保存前按变前/变后对比刷新进入时刻。
            var beforeOutcome = InterviewMappingExtensions.DeriveOutcome(e);
            e.RemoveRound(request.RoundId);
            InterviewMappingExtensions.RefreshEnteredActiveAt(e, beforeOutcome);
            await db.SaveChangesAsync(ct);
            // CONF-CAL-2:轮次删除 → 其待触发提醒取消。
            await ReminderSync.SafeSyncEntryAsync(db, request.UserId, e.Id, ct);
            return Result.Success();
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(InterviewsErrors.NotFoundFrom(ex));
        }
    }
}

/// <summary>
/// 轮次结果解析(S10):接受旧客户端的别名 "Failed"(Jobs 侧命名)= Rejected,其余按枚举名忽略大小写解析。
/// 旧前端仍发 Failed 时不再 400;新前端改发 Rejected。
/// </summary>
public static class RoundOutcomeParser
{
    public static bool TryParse(string? raw, out InterviewRoundOutcome outcome)
    {
        // 票216 口径:Trim 后忽略大小写全等于 "Failed" 才归一化;不认子串与自由文本。
        if (string.Equals(raw?.Trim(), "Failed", StringComparison.OrdinalIgnoreCase))
        {
            outcome = InterviewRoundOutcome.Rejected;
            return true;
        }
        return Enum.TryParse(raw, ignoreCase: true, out outcome);
    }
}
