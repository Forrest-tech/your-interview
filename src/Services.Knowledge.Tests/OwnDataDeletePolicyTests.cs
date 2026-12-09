using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.Knowledge.Api;
using YourInterview.SharedContracts.Security;
using Xunit;

namespace YourInterview.Services.Knowledge.Tests;

/// <summary>
/// 票68 / S02:知识点 DELETE 端点策略必须为 knowledge.write(普通用户持有),
/// 不得为 knowledge.delete。归属由处理器按 UserId 过滤。纯反射,不依赖数据库。
/// </summary>
public sealed class OwnDataDeletePolicyTests
{
    [Fact]
    public void KnowledgeDelete_RequiresKnowledgeWrite()
    {
        var method = typeof(KnowledgeController).GetMethod(nameof(KnowledgeController.Delete),
            BindingFlags.Public | BindingFlags.Instance);
        method.Should().NotBeNull();
        var authorize = method!.GetCustomAttributes<AuthorizeAttribute>().SingleOrDefault();
        authorize.Should().NotBeNull();
        authorize!.Policy.Should().Be(PermissionPolicy.Prefix + Permissions.KnowledgeWrite);
    }

    [Fact]
    public void UserRole_HoldsKnowledgeWrite()
        => Roles.DefaultPermissions[Roles.User].Should().Contain(Permissions.KnowledgeWrite);
}
