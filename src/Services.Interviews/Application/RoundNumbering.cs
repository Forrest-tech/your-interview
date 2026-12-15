using YourInterview.Services.Interviews.Domain;

namespace YourInterview.Services.Interviews.Application;

/// <summary>
/// 展示编号(与前端 roundDisplayNo 同口径,S12):轮次在本条目「日期序」中的位置(1 起)——
/// 有日期的按日期,无日期的排最后;同日或都无日期按存储 Order,再按 Id。
/// 只用于给人看的编号;匹配、去重、权限仍用 RoundId / 存储 Order。
/// </summary>
public static class RoundNumbering
{
    public readonly record struct Key(Guid Id, DateOnly? Date, int Order);

    public static Dictionary<Guid, int> Map(IEnumerable<Key> rounds) => rounds
        .OrderBy(r => r.Date is null)
        .ThenBy(r => r.Date)
        .ThenBy(r => r.Order)
        .ThenBy(r => r.Id.ToString("D"), StringComparer.Ordinal)
        .Select((r, i) => (r.Id, No: i + 1))
        .ToDictionary(x => x.Id, x => x.No);

    public static Dictionary<Guid, int> Map(IEnumerable<InterviewRound> rounds)
        => Map(rounds.Select(r => new Key(r.Id, r.ScheduledDate, r.Order)));

    public static int Of(IEnumerable<InterviewRound> rounds, InterviewRound round)
        => Map(rounds).GetValueOrDefault(round.Id, round.Order);
}
