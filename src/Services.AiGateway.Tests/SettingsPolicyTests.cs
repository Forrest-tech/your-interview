using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.AiGateway.Api;
using YourInterview.SharedContracts.Security;
using Xunit;

namespace YourInterview.Services.AiGateway.Tests;

/// <summary>
/// 票68 / S02:AI 与检索设置的写入(PUT/DELETE)必须为 settings.write;
/// 读取设置仅需登录。纯反射,不依赖数据库。
/// </summary>
public sealed class SettingsPolicyTests
{
    [Theory]
    [InlineData(nameof(AiController.SaveSetting))]
    [InlineData(nameof(AiController.DeleteSetting))]
    [InlineData(nameof(AiController.SavePrepSourceSettings))]
    [InlineData(nameof(AiController.TestCredential))] // S02:保存前的凭据校验属于设置写入流程
    public void SettingsWrite_RequiresSettingsWritePolicy(string methodName)
    {
        PolicyOf(methodName).Should().Be(PermissionPolicy.Prefix + Permissions.SettingsWrite);
    }

    [Theory]
    [InlineData(nameof(AiController.GetSetting))]
    [InlineData(nameof(AiController.GetPrepSourceSettings))]
    public void SettingsRead_OnlyRequiresLogin(string methodName)
    {
        var method = typeof(AiController).GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance);
        method.Should().NotBeNull();
        var authorize = method!.GetCustomAttributes<AuthorizeAttribute>().Single();
        authorize.Policy.Should().BeNull();
    }

    private static string PolicyOf(string methodName)
    {
        var method = typeof(AiController).GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance);
        method.Should().NotBeNull($"AiController.{methodName} 应存在");
        return method!.GetCustomAttributes<AuthorizeAttribute>().Single().Policy!;
    }
}
