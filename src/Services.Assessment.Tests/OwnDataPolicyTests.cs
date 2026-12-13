using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.Assessment.Api;
using YourInterview.SharedContracts.Security;
using Xunit;

namespace YourInterview.Services.Assessment.Tests;

/// <summary>
/// S02：跟读（shadow）行与人声轨是用户自己的数据，写入只需 mock.answer（按 UserId 隔离）；
/// 本机录音存储目录的写入（保存 / 迁移）属于设置写入，需要 settings.write；读取仅需登录。
/// 纯反射，不依赖数据库。
/// </summary>
public sealed class OwnDataPolicyTests
{
    [Theory]
    [InlineData(nameof(AssessmentController.CreateShadowRow))]
    [InlineData(nameof(AssessmentController.UploadVoiceTrack))]
    public void ShadowReadingOwnDataWrites_RequireMockAnswer(string methodName)
    {
        PolicyOf(methodName).Should().Be(PermissionPolicy.Prefix + Permissions.MockAnswer);
    }

    [Theory]
    [InlineData(nameof(AssessmentController.SaveStorageSettings))]
    [InlineData(nameof(AssessmentController.MigrateStorage))]
    public void StorageSettingsWrites_RequireSettingsWrite(string methodName)
    {
        PolicyOf(methodName).Should().Be(PermissionPolicy.Prefix + Permissions.SettingsWrite);
    }

    [Fact]
    public void StorageSettingsRead_OnlyRequiresLogin()
    {
        var method = typeof(AssessmentController).GetMethod(nameof(AssessmentController.GetStorageSettings),
            BindingFlags.Public | BindingFlags.Instance);
        method.Should().NotBeNull();
        method!.GetCustomAttributes<AuthorizeAttribute>().Single().Policy.Should().BeNull();
    }

    private static string PolicyOf(string methodName)
    {
        var method = typeof(AssessmentController).GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance);
        method.Should().NotBeNull($"AssessmentController.{methodName} 应存在");
        return method!.GetCustomAttributes<AuthorizeAttribute>().Single().Policy!;
    }
}
