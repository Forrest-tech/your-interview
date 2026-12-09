using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.Interviews.Api;
using YourInterview.SharedContracts.Security;
using Xunit;

namespace YourInterview.Services.Interviews.Tests;

/// <summary>
/// 票68 / S02:面试条目 DELETE 端点策略必须为 interviews.write(普通用户持有),
/// 不得为 interviews.delete。归属由处理器按 UserId 过滤,不靠权限点把关。
/// 纯反射,不依赖数据库。
/// </summary>
public sealed class OwnDataDeletePolicyTests
{
    [Fact]
    public void EntryDelete_RequiresInterviewsWrite()
    {
        var method = typeof(InterviewsController).GetMethod(nameof(InterviewsController.Delete),
            BindingFlags.Public | BindingFlags.Instance);
        method.Should().NotBeNull();
        var authorize = method!.GetCustomAttributes<AuthorizeAttribute>().SingleOrDefault();
        authorize.Should().NotBeNull();
        authorize!.Policy.Should().Be(PermissionPolicy.Prefix + Permissions.InterviewsWrite);
    }

    [Fact]
    public void UserRole_HoldsInterviewsWrite()
        => Roles.DefaultPermissions[Roles.User].Should().Contain(Permissions.InterviewsWrite);
}
