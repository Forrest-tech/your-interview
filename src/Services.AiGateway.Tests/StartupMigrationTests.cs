using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.AiGateway.Infrastructure.Persistence;
using Xunit;

namespace YourInterview.Services.AiGateway.Tests;

// ============================================================================
//  启动迁移:全新安装(无旧语音密钥)直接建 speech_settings;
//  还有旧密钥且开关关闭时不建表、不复制;开关打开时建表并复制。
//  每例用自己的临时库,结束即删。
// ============================================================================
public sealed class StartupMigrationTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private readonly string _database = "startup_" + Guid.NewGuid().ToString("N");
    private bool _available;

    private string TempCs => new NpgsqlConnectionStringBuilder(Cs)
    {
        Database = _database, SearchPath = "aigateway", Pooling = false
    }.ConnectionString;

    public async Task InitializeAsync()
    {
        try
        {
            await ExecuteAsync(Cs, $"CREATE DATABASE \"{_database}\"");
            await ExecuteAsync(TempCs, "CREATE SCHEMA aigateway");
            _available = true;
        }
        catch (Exception ex) { TestDbGate.Check(false, ex); }
    }

    public async Task DisposeAsync()
    {
        if (_available) await ExecuteAsync(Cs, $"DROP DATABASE IF EXISTS \"{_database}\" WITH (FORCE)");
    }

    [Theory]
    [InlineData(false)]   // 旧表不存在
    [InlineData(true)]    // 旧表存在但没有行
    public async Task FreshInstall_CreatesSpeechTable_WithFlagOff(bool emptyLegacyTable)
    {
        if (!_available) return;
        if (emptyLegacyTable) await CreateLegacyTableAsync();

        await StartAsync(flag: false);

        (await SpeechTableExistsAsync()).Should().BeTrue();
    }

    [Fact]
    public async Task LegacyKeys_WithFlagOff_AreNotTouched_ThenCopiedWhenEnabled()
    {
        if (!_available) return;
        await CreateLegacyTableAsync();
        await ExecuteAsync(TempCs,
            "INSERT INTO assessment.speech_settings VALUES (gen_random_uuid(), 'old-key', 'eastus', NULL, now())");

        await StartAsync(flag: false);
        (await SpeechTableExistsAsync()).Should().BeFalse("有旧密钥时必须先备份、再由开关放行");

        await StartAsync(flag: true);
        (await ScalarAsync("SELECT count(*) FROM aigateway.speech_settings")).Should().Be(1L);
    }

    private async Task StartAsync(bool flag)
    {
        var services = new ServiceCollection();
        // 迁移历史表配置与 Program.cs 一致,否则第二次启动读不到历史
        services.AddDbContext<AiGatewayDbContext>(o => o.UseNpgsql(TempCs,
            npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", AiGatewayDbContext.Schema)));
        services.AddSingleton(new CredentialCipher(Enumerable.Range(0, 32).Select(i => (byte)i).ToArray()));
        await using var provider = services.BuildServiceProvider();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Migrations:S03SpeechEnabled"] = flag.ToString() })
            .Build();
        await AiGatewayDbSeeder.MigrateAndSeedAsync(provider, config, NullLogger.Instance);
    }

    private Task CreateLegacyTableAsync() => ExecuteAsync(TempCs,
        """
        CREATE SCHEMA assessment;
        CREATE TABLE assessment.speech_settings (
            "UserId" uuid PRIMARY KEY, "Key" text NOT NULL, "Region" text NOT NULL,
            "Endpoint" text, "UpdatedAt" timestamptz NOT NULL)
        """);

    private async Task<bool> SpeechTableExistsAsync()
        => (bool)(await ScalarAsync("SELECT to_regclass('aigateway.speech_settings') IS NOT NULL"))!;

    private async Task<object?> ScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(TempCs);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
