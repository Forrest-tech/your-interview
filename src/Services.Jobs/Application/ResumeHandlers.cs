using YourInterview.Services.Jobs.Localization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Jobs.Domain;
using YourInterview.Services.Jobs.Infrastructure.Persistence;

namespace YourInterview.Services.Jobs.Application;

// ============================================================================
//  简历正文(2026-09-18)
//
//  用途:简历匹配分析(简历 vs JD 关键词比对)+ 面试前准备包的输入。
//  一人一份主版本 —— 简历是长期资产,按岗微调不改主版本。
//  Forrest 2026-09-18 定夺:放 Jobs 域(求职资产),不放 Assessment。
// ============================================================================

/// <summary>简历读取结果。未设置时返回空内容 + Version 0(不是失败)。
/// 票101:RowVersion = 读时 xmin(与域内 Version 计数是两回事;保存回传钉版用)。</summary>
public sealed record ResumeDto(string Content, int Version, DateTimeOffset? UpdatedAt, uint RowVersion = 0);

/// <summary>读简历。未设置返回空 DTO 而不是 NotFound —— 前端据此提示"先录入简历"。</summary>
public sealed record GetResumeQuery(Guid UserId) : IRequest<Result<ResumeDto>>;

public sealed class GetResumeQueryHandler(JobsDbContext db)
    : IRequestHandler<GetResumeQuery, Result<ResumeDto>>
{
    public async Task<Result<ResumeDto>> Handle(GetResumeQuery request, CancellationToken ct)
    {
        var row = await db.Resumes.AsNoTracking()
            .Where(x => x.UserId == request.UserId)
            .Select(x => new { x.Content, x.Version, x.UpdatedAt, RowVersion = EF.Property<uint>(x, "xmin") })
            .FirstOrDefaultAsync(ct);

        // 未设置是正常状态,不是错误。
        return Result.Success(row is null
            ? new ResumeDto(string.Empty, 0, null)
            : new ResumeDto(row.Content, row.Version, row.UpdatedAt, row.RowVersion));
    }
}

/// <summary>
/// 存/覆盖简历。空内容视为"清空"(删除记录),避免库里留一条空字符串记录 ——
/// 空串和"没设置"在查询里表现不同,会制造"明明清空了却还说有简历"的怪象。
/// </summary>
public sealed record SaveResumeCommand(Guid UserId, string Content, uint? RowVersion = null) : IRequest<Result<ResumeDto>>;

public sealed class SaveResumeCommandHandler(JobsDbContext db)
    : IRequestHandler<SaveResumeCommand, Result<ResumeDto>>
{
    public async Task<Result<ResumeDto>> Handle(SaveResumeCommand request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Content))
            return Result.Failure<ResumeDto>(Error.Validation("Resume.Empty", JobsMessages.Get("jobs.resume.empty")));

        var existing = await db.Resumes.FirstOrDefaultAsync(x => x.UserId == request.UserId, ct);

        if (existing is null)
        {
            var created = new UserResume(request.UserId, request.Content.Trim());
            db.Resumes.Add(created);
            await db.SaveChangesAsync(ct);
            var rv1 = await ReadRowVersionAsync(request.UserId, ct);
            return Result.Success(new ResumeDto(created.Content, created.Version, created.UpdatedAt, rv1));
        }

        ConcurrencyPin.Pin(db, existing, request.RowVersion);
        existing.Update(request.Content.Trim());
        await db.SaveChangesAsync(ct);
        // S17 修复:保存后回读新的 xmin，否则回传 0，下一次保存必 409。
        var rv2 = await ReadRowVersionAsync(request.UserId, ct);
        return Result.Success(new ResumeDto(existing.Content, existing.Version, existing.UpdatedAt, rv2));
    }

    private async Task<uint> ReadRowVersionAsync(Guid userId, CancellationToken ct) =>
        await db.Resumes.AsNoTracking()
            .Where(x => x.UserId == userId)
            .Select(x => EF.Property<uint>(x, "xmin"))
            .FirstAsync(ct);
}

/// <summary>清空简历(回到未设置状态)。幂等:没有记录也算成功。</summary>
public sealed record DeleteResumeCommand(Guid UserId) : IRequest<Result>;

public sealed class DeleteResumeCommandHandler(JobsDbContext db)
    : IRequestHandler<DeleteResumeCommand, Result>
{
    public async Task<Result> Handle(DeleteResumeCommand request, CancellationToken ct)
    {
        var existing = await db.Resumes.FirstOrDefaultAsync(x => x.UserId == request.UserId, ct);
        if (existing is null) return Result.Success();   // 幂等

        db.Resumes.Remove(existing);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}
