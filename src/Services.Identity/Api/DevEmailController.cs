using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using YourInterview.BuildingBlocks.Email;
using YourInterview.Services.Identity.Infrastructure.Persistence;

namespace YourInterview.Services.Identity.Api;

/// <summary>
/// 开发态出站表查看口(仅供 E2E 读取验证链接)。
/// 只有同时满足 ASPNETCORE_ENVIRONMENT=Development 且 Email:Provider 不是 Ses 时才启用,否则一律 404。
/// 网关另有闸门:Gateway:AllowDevRoutes=false 时 /api/auth/dev/** 直接 404(见 Gateway Program.cs)。
/// </summary>
[ApiController]
[Route("api/auth/dev")]
public sealed class DevEmailController(
    IdentityDbContext db, IConfiguration configuration, IHostEnvironment environment) : ControllerBase
{
    [HttpGet("outbox")]
    [AllowAnonymous]
    public async Task<IResult> Outbox([FromQuery] string? to, CancellationToken ct)
    {
        if (!environment.IsDevelopment() || EmailOptionsAreSes())
            return Microsoft.AspNetCore.Http.Results.NotFound();

        var query = db.EmailOutbox.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(to))
        {
            var address = to.Trim().ToLowerInvariant();
            query = query.Where(m => m.To == address);
        }

        var rows = await query
            .OrderByDescending(m => m.CreatedAt)
            .Take(20)
            .Select(m => new
            {
                m.Id,
                m.To,
                m.Template,
                m.Culture,
                status = m.Status.ToString(),
                m.Attempts,
                m.CreatedAt,
                m.SentAt,
                m.ProviderMessageId,
                m.ModelJson
            })
            .ToListAsync(ct);

        return Microsoft.AspNetCore.Http.Results.Ok(rows);
    }

    private bool EmailOptionsAreSes()
        => (configuration.GetSection(EmailOptions.SectionName)["Provider"] ?? "Log")
            .Equals("Ses", StringComparison.OrdinalIgnoreCase);
}
