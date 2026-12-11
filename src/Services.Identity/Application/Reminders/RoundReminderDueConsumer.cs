using System.Globalization;
using System.Text.Json;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using YourInterview.BuildingBlocks.Email;
using YourInterview.Services.Identity.Application.Auth;
using YourInterview.Services.Identity.Infrastructure.Persistence;
using YourInterview.SharedContracts.Events;

namespace YourInterview.Services.Identity.Application.Reminders;

/// <summary>
/// 轮次提醒邮件副本(S15):消费 Interviews 发布的 RoundReminderDue,入 S05 出站表。
///
/// 规则:
///  · 用户不存在 / 非 Active / 关闭了 ReminderEmailEnabled → 跳过(不入队,不报错);
///  · 幂等键 reminder:{ReminderId}:同一提醒的重投只入队一次;
///  · 开场时间按用户偏好时区展示(用户无时区 → 轮次时区 → UTC);
///  · 深链 {PublicBaseUrl}/playbook/{EntryId}。
/// 邮件只经出站表派发,本消费者不直接发信。
/// </summary>
public sealed class RoundReminderDueConsumer(
    IdentityDbContext db,
    IOptions<AppPublicOptions> app,
    TimeProvider clock,
    ILogger<RoundReminderDueConsumer> logger) : IConsumer<RoundReminderDue>
{
    public const string Template = "round-reminder";

    public async Task Consume(ConsumeContext<RoundReminderDue> context)
    {
        await HandleAsync(context.Message, context.CancellationToken);
    }

    /// <summary>处理一条提醒事件;返回 true 表示本次新入队了邮件。</summary>
    public async Task<bool> HandleAsync(RoundReminderDue e, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == e.UserId, ct);
        if (user is null || !user.IsActive || !user.ReminderEmailEnabled)
        {
            logger.LogInformation("提醒邮件跳过 reminder={ReminderId}:用户不可发信或已关闭提醒邮件", e.ReminderId);
            return false;
        }

        var key = "reminder:" + e.ReminderId.ToString("D");
        if (await db.EmailOutbox.AnyAsync(m => m.IdempotencyKey == key, ct))
            return false;

        var zone = ResolveZone(user.TimeZone) ?? ResolveZone(e.TimeZone) ?? TimeZoneInfo.Utc;
        var local = TimeZoneInfo.ConvertTime(e.StartsAtUtc, zone);
        var baseUrl = app.Value.PublicBaseUrl.TrimEnd('/');
        var model = new Dictionary<string, string>
        {
            ["DisplayName"] = user.DisplayName,
            ["Company"] = e.Company,
            ["Role"] = e.Role,
            ["Stage"] = e.Stage,
            ["StartsAt"] = local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " (" + zone.Id + ")",
            ["LeadTime"] = LeadTimeText(e.Kind, user.PreferredLanguage),
            ["ReviewUrl"] = $"{baseUrl}/playbook/{e.EntryId:D}",
        };

        db.EmailOutbox.Add(new EmailOutboxMessage(
            user.Email, Template, user.PreferredLanguage ?? "en",
            JsonSerializer.Serialize(model), clock.GetUtcNow(), idempotencyKey: key));
        await db.SaveChangesAsync(ct);
        return true;
    }

    private static TimeZoneInfo? ResolveZone(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id.Trim()); }
        catch (TimeZoneNotFoundException) { return null; }
        catch (InvalidTimeZoneException) { return null; }
    }

    /// <summary>提前量文案(zh/en/fr,与模板语言对齐;其它语言回落 en)。</summary>
    private static string LeadTimeText(string kind, string? language)
    {
        var lang = (language ?? "en").Trim().ToLowerInvariant();
        var day = kind == "DayBefore";
        return lang switch
        {
            "zh" => day ? "1 天后" : "1 小时后",
            "fr" => day ? "dans 1 jour" : "dans 1 heure",
            _ => day ? "in 1 day" : "in 1 hour",
        };
    }
}
