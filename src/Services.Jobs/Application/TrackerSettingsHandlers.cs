using YourInterview.Services.Jobs.Localization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Jobs.Domain;
using YourInterview.Services.Jobs.Infrastructure.Persistence;

namespace YourInterview.Services.Jobs.Application;

// 票73 / S16:Tracker 账号级偏好(停滞阈值、每周目标)与幽灵横幅「不再提示」(按投递)。
// 收藏与自备问题见 TrackerPreferenceHandlers.cs(同一口径:数据恒带归属谓词)。

// ============================ DTO ============================

/// <summary>账号偏好。Version = 读时 xmin,更新回传用于乐观并发钉版(票101 口径)。</summary>
public sealed record TrackerPreferencesDto(int StaleDays, int WeeklyGoal, uint Version);

// ============================ 偏好 ============================

public sealed record GetTrackerPreferencesQuery(Guid UserId) : IRequest<Result<TrackerPreferencesDto>>;

/// <summary>整体替换 StaleDays/WeeklyGoal。Version 为空 = 不钉版(旧调用方,LWW)。</summary>
public sealed record PutTrackerPreferencesCommand(Guid UserId, int StaleDays, int WeeklyGoal, uint? Version)
    : IRequest<Result<TrackerPreferencesDto>>;

// ============================ 幽灵横幅「不再提示」 ============================

public sealed record ListGhostingDismissalsQuery(Guid UserId) : IRequest<Result<IReadOnlyList<Guid>>>;

/// <summary>加「不再提示」(幂等)。投递必须属于当前用户,否则 NotFound。</summary>
public sealed record AddGhostingDismissalCommand(Guid UserId, Guid ApplicationId) : IRequest<Result>;

/// <summary>取消「不再提示」(幂等:不存在也成功)。</summary>
public sealed record RemoveGhostingDismissalCommand(Guid UserId, Guid ApplicationId) : IRequest<Result>;

// ============================ 校验 ============================

public sealed class PutTrackerPreferencesCommandValidator : AbstractValidator<PutTrackerPreferencesCommand>
{
    public PutTrackerPreferencesCommandValidator()
    {
        RuleFor(x => x.StaleDays)
            .InclusiveBetween(TrackerPreference.MinStaleDays, TrackerPreference.MaxStaleDays)
            .WithMessage(_ => JobsMessages.Get("jobs.validation.staleDaysRange"));
        RuleFor(x => x.WeeklyGoal)
            .InclusiveBetween(TrackerPreference.MinWeeklyGoal, TrackerPreference.MaxWeeklyGoal)
            .WithMessage(_ => JobsMessages.Get("jobs.validation.weeklyGoalRange"));
    }
}

// ============================ Handler:偏好 ============================

public sealed class GetTrackerPreferencesQueryHandler(JobsDbContext db)
    : IRequestHandler<GetTrackerPreferencesQuery, Result<TrackerPreferencesDto>>
{
    public async Task<Result<TrackerPreferencesDto>> Handle(GetTrackerPreferencesQuery request, CancellationToken ct)
    {
        var dto = await TrackerPreferenceReads.ReadAsync(db, request.UserId, ct);
        if (dto is not null) return Result.Success(dto);

        // 首读:建默认行。并发首读撞主键时改读对方已建的行。
        db.TrackerPreferences.Add(new TrackerPreference(request.UserId));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
        }
        dto = await TrackerPreferenceReads.ReadAsync(db, request.UserId, ct);
        return dto is null
            ? Result.Failure<TrackerPreferencesDto>(JobsMessages.NotFound("Tracker 偏好", "jobs.notFound.trackerPreferences"))
            : Result.Success(dto);
    }
}

public sealed class PutTrackerPreferencesCommandHandler(JobsDbContext db)
    : IRequestHandler<PutTrackerPreferencesCommand, Result<TrackerPreferencesDto>>
{
    public async Task<Result<TrackerPreferencesDto>> Handle(PutTrackerPreferencesCommand request, CancellationToken ct)
    {
        var p = await db.TrackerPreferences.FirstOrDefaultAsync(x => x.UserId == request.UserId, ct);
        if (p is null)
        {
            p = new TrackerPreference(request.UserId);
            db.TrackerPreferences.Add(p);
        }
        else
        {
            ConcurrencyPin.Pin(db, p, request.Version);
        }
        p.Update(request.StaleDays, request.WeeklyGoal);
        await db.SaveChangesAsync(ct);

        var dto = await TrackerPreferenceReads.ReadAsync(db, request.UserId, ct);
        return dto is null
            ? Result.Failure<TrackerPreferencesDto>(JobsMessages.NotFound("Tracker 偏好", "jobs.notFound.trackerPreferences"))
            : Result.Success(dto);
    }
}

/// <summary>偏好读取的共享投影(读时 xmin 随 DTO 返回)。</summary>
internal static class TrackerPreferenceReads
{
    public static Task<TrackerPreferencesDto?> ReadAsync(JobsDbContext db, Guid userId, CancellationToken ct) =>
        db.TrackerPreferences.AsNoTracking()
            .Where(p => p.UserId == userId)
            .Select(p => new TrackerPreferencesDto(p.StaleDays, p.WeeklyGoal, EF.Property<uint>(p, "xmin")))
            .FirstOrDefaultAsync(ct);
}

// ============================ Handler:「不再提示」 ============================

public sealed class ListGhostingDismissalsQueryHandler(JobsDbContext db)
    : IRequestHandler<ListGhostingDismissalsQuery, Result<IReadOnlyList<Guid>>>
{
    public async Task<Result<IReadOnlyList<Guid>>> Handle(ListGhostingDismissalsQuery request, CancellationToken ct)
    {
        var ids = await db.GhostingDismissals.AsNoTracking()
            .Where(g => g.UserId == request.UserId)
            .Select(g => g.ApplicationId)
            .ToListAsync(ct);
        return Result.Success<IReadOnlyList<Guid>>(ids);
    }
}

public sealed class AddGhostingDismissalCommandHandler(JobsDbContext db)
    : IRequestHandler<AddGhostingDismissalCommand, Result>
{
    public async Task<Result> Handle(AddGhostingDismissalCommand request, CancellationToken ct)
    {
        var owned = await db.Applications.AsNoTracking()
            .AnyAsync(a => a.Id == request.ApplicationId && a.UserId == request.UserId, ct);
        if (!owned) return Result.Failure(JobsMessages.ApplicationNotFound());

        var exists = await db.GhostingDismissals.AsNoTracking()
            .AnyAsync(g => g.UserId == request.UserId && g.ApplicationId == request.ApplicationId, ct);
        if (exists) return Result.Success();

        db.GhostingDismissals.Add(new GhostingDismissal(request.UserId, request.ApplicationId));
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

public sealed class RemoveGhostingDismissalCommandHandler(JobsDbContext db)
    : IRequestHandler<RemoveGhostingDismissalCommand, Result>
{
    public async Task<Result> Handle(RemoveGhostingDismissalCommand request, CancellationToken ct)
    {
        await db.GhostingDismissals
            .Where(g => g.UserId == request.UserId && g.ApplicationId == request.ApplicationId)
            .ExecuteDeleteAsync(ct);
        return Result.Success();
    }
}
