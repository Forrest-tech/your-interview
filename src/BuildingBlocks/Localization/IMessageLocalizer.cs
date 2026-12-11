namespace YourInterview.BuildingBlocks.Localization;

/// <summary>按当前请求语言(<see cref="RequestLanguage"/>)解析消息键。</summary>
public interface IMessageLocalizer
{
    string this[string key] { get; }
    string Get(string key, params object?[] args);
}

public sealed class MessageLocalizer : IMessageLocalizer
{
    public string this[string key] => Get(key);

    public string Get(string key, params object?[] args) =>
        MessageCatalog.Resolve(key, RequestLanguage.Value, args);
}
