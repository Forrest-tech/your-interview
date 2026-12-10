using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using YourInterview.BuildingBlocks.Security;
using YourInterview.BuildingBlocks.Web;
using YourInterview.Services.Analytics.Application;
using YourInterview.SharedContracts.Security;

namespace YourInterview.Services.Analytics.Api;

/// <summary>
/// Analytics API —— 全部是读接口(读模型的本分)。
///
/// 唯一两个写接口是 RecordAbility(让 Assessment 打完分立刻反映到雷达图)
/// 和 ResetReadModel(重建读模型用)。除此之外 Analytics 只从事件流接收输入。
/// </summary>
[ApiController]
[Route("api/analytics")]
[Authorize]
public sealed class AnalyticsController(ISender sender, ICurrentUser currentUser) : ControllerBase
{
    private Guid Me => currentUser.UserId ?? Guid.Empty;

    /// <summary>仪表盘首屏 —— 雷达图 + 趋势 + 漏斗 + 掌握分布 + 一句话洞察,一次拿全。</summary>
    [HttpGet("dashboard")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AnalyticsRead)]
    public async Task<IResult> Dashboard([FromQuery] int trendDays = 30, CancellationToken ct = default)
    {
        var r = await sender.Send(new GetDashboardQuery(Me, trendDays), ct);
        return r.IsSuccess ? Results.Ok(r.Value) : r.ToProblemDetails();
    }

    /// <summary>
    /// 只要雷达图(小部件用)。S21:每个来源一个 radar(interview / mock / practice / knowledge),
    /// 维度无数据时 hasData=false(前端显示 "no data",不是 0)。可按 source 过滤。
    /// </summary>
    [HttpGet("radar")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AnalyticsRead)]
    public async Task<IResult> Radar([FromQuery] string? source = null, CancellationToken ct = default)
    {
        var r = await sender.Send(new GetRadarQuery(Me, source), ct);
        return r.IsSuccess ? Results.Ok(r.Value) : r.ToProblemDetails();
    }

    /// <summary>
    /// 能力趋势(FUN-08/票36)—— 基于 AbilitySnapshots 历史按天聚合(每日取 Max,
    /// 口径见 AbilityTrendAggregation)。S21:可传 source(interview/mock/practice/knowledge)
    /// 只看一个来源;缺省取主来源。无快照时返回空 series(200),不 404。
    /// </summary>
    [HttpGet("ability/trend")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AnalyticsRead)]
    public async Task<IResult> AbilityTrend([FromQuery] int days = 30, [FromQuery] string? source = null,
        CancellationToken ct = default)
    {
        var r = await sender.Send(new GetAbilityTrendQuery(Me, days, source), ct);
        return r.IsSuccess ? Results.Ok(r.Value) : r.ToProblemDetails();
    }

    /// <summary>
    /// 求职漏斗(S22):每阶段 reached(曾到达,可按首次到达日期 from/to 过滤)、current(当前在阶段,
    /// 时点值,来自 Jobs stats,Jobs 不可达时为 null)、conversionFromPrevious(百分比,分母 0 为 null)。
    /// </summary>
    [HttpGet("funnel")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AnalyticsRead)]
    public async Task<IResult> Funnel([FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null,
        CancellationToken ct = default)
    {
        var r = await sender.Send(new GetFunnelQuery(Me, from, to), ct);
        return r.IsSuccess ? Results.Ok(r.Value) : r.ToProblemDetails();
    }

    /// <summary>求职漏斗趋势。</summary>
    [HttpGet("pipeline")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AnalyticsRead)]
    public async Task<IResult> Pipeline([FromQuery] int days = 90, CancellationToken ct = default)
    {
        var r = await sender.Send(new GetPipelineTrendQuery(Me, days), ct);
        return r.IsSuccess ? Results.Ok(r.Value) : r.ToProblemDetails();
    }

    /// <summary>写入一条能力快照(已弃用,见下方 remarks)。</summary>
    /// <remarks>
    /// COD-02:归属默认以当前登录用户(Me)为准,请求体不接受 UserId,
    /// 杜绝带他人 UserId 替他人写入能力快照(可写型 IDOR)。
    /// 票56(解法A)可信通道:Worker 服务账号回写走 ?ownerUserId=(与票03 query 形态对齐),
    /// 仅当 JWT 带 perm claim analytics.writeback 时 honoured;判定见 AbilityOwnership。
    /// </remarks>
    /// <remarks>
    /// S21 已弃用:仓库内已无任何调用方(Worker 的 HTTP 回写路径已删除,改由事件驱动)。
    /// 保留仅为兼容 analytics.writeback 服务账号的既有调用;新代码请发布
    /// InterviewAnalysisCompleted / MockAnswerScored / PracticeTakeScored 事件。
    /// </remarks>
    [Obsolete("S21: deprecated; use the ability events instead.")]
    [HttpPost("ability")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AnalyticsWrite)]
    public async Task<IResult> RecordAbility(
        [FromBody] RecordAbilityBody body,
        [FromQuery] Guid? ownerUserId = null,
        CancellationToken ct = default)
    {
        var callerPermissions = User.FindAll(CustomClaims.Permission).Select(c => c.Value);
        var owner = AbilityOwnership.Resolve(Me, callerPermissions, ownerUserId);
        var r = await sender.Send(new RecordAbilityCommand(
            owner, body.Dimension, body.Score, body.Source ?? "mock"), ct);
        return r.IsSuccess ? Results.NoContent() : r.ToProblemDetails();
    }

    /// <summary>
    /// 投影对账(票34/REQ-18,只读):经 Knowledge API 拉真源,与本地 Mastery 投影
    /// + knowledge 来源 technicalDepth 逐项比对,返回差异清单。Pipeline 为逐日增量
    /// 口径不在可比范围,报告中单列说明。
    /// </summary>
    [HttpGet("reconcile")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AnalyticsRead)]
    public async Task<IResult> Reconcile(CancellationToken ct = default)
    {
        var r = await sender.Send(new ReconcileProjectionQuery(Me), ct);
        return r.IsSuccess ? Results.Ok(r.Value) : r.ToProblemDetails();
    }

    /// <summary>
    /// 投影重建(票34/REQ-18):以 Knowledge 真源全量重建当前用户的 Mastery 投影
    /// (分布 + 单条目台账 + knowledge 来源 technicalDepth)。可重复执行、幂等;
    /// 真源不可达时失败且不改动投影。
    /// </summary>
    [HttpPost("rebuild")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AnalyticsWrite)]
    public async Task<IResult> Rebuild(CancellationToken ct = default)
    {
        var r = await sender.Send(new RebuildProjectionCommand(Me), ct);
        return r.IsSuccess ? Results.Ok(r.Value) : r.ToProblemDetails();
    }

    /// <summary>清空当前用户的读模型(重建/排障用)。</summary>
    [HttpPost("reset")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AnalyticsWrite)]
    public async Task<IResult> Reset(CancellationToken ct)
    {
        var r = await sender.Send(new ResetReadModelCommand(Me), ct);
        return r.IsSuccess ? Results.Ok(r.Value) : r.ToProblemDetails();
    }
}

public sealed record RecordAbilityBody(string Dimension, int Score, string? Source);
