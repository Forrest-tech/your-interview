namespace YourInterview.BuildingBlocks.Localization;

/// <summary>
/// 共享消息键(BuildingBlocks 自己发出的文案)。服务专属键放各服务自己的 resx 里,命名空间前缀区分。
/// 键一经发布不改名:前端 i18n 与测试都按键名引用。
/// </summary>
public static class MessageKeys
{
    public const string AuthUnauthorized = "auth.unauthorized";
    public const string AuthForbidden = "auth.forbidden";
    public const string CommonUnexpected = "common.unexpected";
    public const string CommonValidationFailed = "common.validationFailed";
    public const string CommonConcurrencyConflict = "common.concurrencyConflict";
    public const string CommonDataConflict = "common.dataConflict";
    public const string CommonUpstreamTimeout = "common.upstreamTimeout";
}
