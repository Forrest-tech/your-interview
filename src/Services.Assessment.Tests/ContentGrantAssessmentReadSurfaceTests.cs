using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using YourInterview.BuildingBlocks.Security;
using YourInterview.SharedContracts.Security;
using YourInterview.Services.Assessment.Api;
using Xunit;

namespace YourInterview.Services.Assessment.Tests;

/// <summary>
/// S09 管理员内容查看 · 分区读取面(AssessmentController 所属分区):
/// 授权令牌只带 User 角色的 *.read 权限(与 Identity 签发口径一致)。本测试逐个检查控制器的
/// 每个 GET 端点:要么由授权令牌携带的读权限放行,要么列入下方 NotGrantReadable 并写明原因。
/// 新增 GET 若既无读权限又未列入,即失败 —— 防止分区悄悄漏出或悄悄被挡。
/// 写方法不在此测:中间件对一切非 GET/HEAD 统一 403(见 BuildingBlocks.Tests/ContentGrantAreaTests)。
/// </summary>
public sealed class ContentGrantAssessmentReadSurfaceTests
{
    private static readonly string[] GrantReadPermissions =
        Roles.DefaultPermissions[Roles.User].Where(p => p.EndsWith(".read", StringComparison.Ordinal)).ToArray();

    /// <summary>不可经授权令牌读取(或刻意不在查看分区展示)的 GET,键为 "GET 模板",值为原因。</summary>
    private static readonly Dictionary<string, string> NotGrantReadable = new()
    {
        ["GET sessions/{id:guid}/context"] = "需要 mock.answer(答题上下文),管理员只读分区未放行;放宽须另票审批",
        ["GET storage/settings"] = "仅要求登录(无权限点,按 UserId 隔离的存储偏好):只读可达但不在查看分区展示",
    };

    [Fact]
    public void EveryGetEndpoint_IsGrantReadable_OrExplicitlyExcluded()
    {
        var offenders = new List<string>();
        var seenKeys = new HashSet<string>();
        foreach (var (key, policy, perm) in GetEndpoints(typeof(AssessmentController)))
        {
            seenKeys.Add(key);
            if (perm is not null && GrantReadPermissions.Contains(perm)) continue;
            if (!NotGrantReadable.ContainsKey(key)) offenders.Add($"{key} -> {policy ?? "(no policy)"}");
        }
        offenders.Should().BeEmpty();
        NotGrantReadable.Keys.Should().BeSubsetOf(seenKeys, "排除清单里不应留有已不存在的端点");
    }

    [Fact]
    public void Area_HasAtLeastOneGrantReadableEndpoint()
    {
        GetEndpoints(typeof(AssessmentController))
            .Count(e => e.Perm is not null && GrantReadPermissions.Contains(e.Perm))
            .Should().BeGreaterThan(0);
    }

    private static IEnumerable<(string Key, string? Policy, string? Perm)> GetEndpoints(Type controller)
    {
        foreach (var m in controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        {
            var get = m.GetCustomAttribute<HttpGetAttribute>();
            if (get is null) continue;
            var key = "GET " + (get.Template ?? string.Empty);
            var policy = m.GetCustomAttribute<AuthorizeAttribute>()?.Policy;
            var perm = policy is not null && policy.StartsWith(PermissionPolicy.Prefix, StringComparison.Ordinal)
                ? policy[PermissionPolicy.Prefix.Length..]
                : null;
            yield return (key, policy, perm);
        }
    }
}
