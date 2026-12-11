using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace YourInterview.BuildingBlocks.Localization;

/// <summary>
/// S29 本地化基座:支持 en / zh-CN / fr,默认 en,只按 Accept-Language 决定语言
/// (不读 query/cookie,避免被 URL 参数切换)。与前端 AcceptLanguageInterceptor 口径一致。
/// 不使用 ASP.NET RequestLocalization:它依赖 CultureInfo,而容器是 InvariantGlobalization,
/// 无法创建 fr / zh-CN 文化(见 <see cref="MessageCatalog"/> 注释)。
/// </summary>
public static class LocalizationSetup
{
    public static IServiceCollection AddYourInterviewLocalization(this IServiceCollection services)
    {
        services.AddSingleton<IMessageLocalizer, MessageLocalizer>();
        // FluentValidation 内置文案随请求语言切换(模板取自 Messages*.resx 的 fv.* 键)
        ValidatorOptions.Global.LanguageManager = new RequestLanguageValidationMessages();
        return services;
    }

    public static IApplicationBuilder UseYourInterviewLocalization(this IApplicationBuilder app) =>
        app.Use(async (HttpContext ctx, Func<Task> next) =>
        {
            RequestLanguage.Value = RequestLanguage.Resolve(ctx.Request.Headers.AcceptLanguage.ToString());
            await next();
        });
}
