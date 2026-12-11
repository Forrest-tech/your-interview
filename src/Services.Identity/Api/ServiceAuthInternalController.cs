using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using YourInterview.BuildingBlocks.Results;
using YourInterview.BuildingBlocks.Web;
using YourInterview.Services.Identity.Application.Auth;

namespace YourInterview.Services.Identity.Api;

/// <summary>
/// 服务账号登录(内部端点)。服务间取令牌走这里,不走浏览器登录 <c>/api/auth/login</c>,因此不做 Turnstile。
/// 网关不转发 <c>/api/internal</c>;账号须持有 Service 角色,普通账号从这里拿不到令牌。
/// </summary>
[ApiController]
[Route("api/internal/auth")]
public sealed class ServiceAuthInternalController(ISender sender) : ControllerBase
{
    [HttpPost("service-login")]
    [AllowAnonymous]
    public async Task<IResult> ServiceLogin([FromBody] ServiceLoginBody body, CancellationToken ct)
    {
        var result = await sender.Send(new ServiceLoginCommand(
            body.Email ?? string.Empty, body.Password ?? string.Empty,
            Request.Headers.UserAgent.FirstOrDefault()), ct);
        return result.IsSuccess ? Microsoft.AspNetCore.Http.Results.Ok(result.Value) : result.ToProblemDetails();
    }

    public sealed record ServiceLoginBody(string? Email, string? Password);
}
