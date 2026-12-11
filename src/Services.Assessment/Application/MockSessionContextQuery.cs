using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Assessment.Infrastructure.Persistence;

namespace YourInterview.Services.Assessment.Application;

/// <summary>S24:会话的投递归属与出题上下文快照。归属:他人会话 → 404。</summary>
public sealed record MockSessionContextDto(Guid? ApplicationId, string Mode, JsonElement? Snapshot);

public sealed record GetSessionContextQuery(Guid Id, Guid UserId) : IRequest<Result<MockSessionContextDto>>;

public sealed class GetSessionContextQueryHandler(AssessmentDbContext db)
    : IRequestHandler<GetSessionContextQuery, Result<MockSessionContextDto>>
{
    public async Task<Result<MockSessionContextDto>> Handle(GetSessionContextQuery r, CancellationToken ct)
    {
        var s = await db.Sessions.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == r.Id && x.UserId == r.UserId, ct);
        if (s is null) return Result.Failure<MockSessionContextDto>(Error.NotFound("模拟练习"));

        JsonElement? snapshot = null;
        if (!string.IsNullOrWhiteSpace(s.ContextSnapshotJson))
        {
            using var doc = JsonDocument.Parse(s.ContextSnapshotJson);
            snapshot = doc.RootElement.Clone();
        }
        return Result.Success(new MockSessionContextDto(s.ApplicationId, s.Mode.ToString(), snapshot));
    }
}
