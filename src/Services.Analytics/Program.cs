using MassTransit;
using Microsoft.EntityFrameworkCore;
using Serilog;
using YourInterview.BuildingBlocks.Hosting;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.Analytics.Application;
using YourInterview.Services.Analytics.Infrastructure.Persistence;
using YourInterview.SharedContracts;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults("analytics-api");

// ---------- 读模型库:独占 schema "analytics" ----------
builder.Services.AddDbContext<AnalyticsDbContext>(options =>
{
    options.UseNpgsql(builder.Configuration.GetConnectionString("AnalyticsDb"),
        npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", AnalyticsDbContext.Schema));
});

builder.Services.AddHealthChecks().AddDbContextCheck<AnalyticsDbContext>("postgres");

builder.Services.AddCurrentUser();

// ---------- 票34:投影对账/重建的真源通道(经 Knowledge API 转发调用方令牌) ----------
builder.Services.AddHttpClient();
builder.Services.AddScoped<YourInterview.Services.Analytics.Application.IKnowledgeTruthSource,
    YourInterview.Services.Analytics.Infrastructure.Services.HttpKnowledgeTruthSource>();

// ---------- S22:漏斗读模型的真源通道 —— Jobs 投递历史(服务账号令牌)与当前分布(转发调用方令牌) ----------
// 服务账号令牌走 BuildingBlocks 共享实现(经 Identity /api/internal/auth/service-login,不过 Turnstile)
builder.Services.AddServiceAccountTokens();
builder.Services.AddScoped<YourInterview.Services.Analytics.Application.IJobsStatusHistorySource,
    YourInterview.Services.Analytics.Infrastructure.Services.HttpJobsStatusHistorySource>();
builder.Services.AddScoped<YourInterview.Services.Analytics.Application.IJobsStageCounts,
    YourInterview.Services.Analytics.Infrastructure.Services.HttpJobsStageCounts>();

// ---------- 消息总线:Analytics 是纯消费者(读模型由事件驱动) ----------
builder.Services.AddMassTransitWithRabbitMq(builder.Configuration, x =>
{
    // 每个消费者独立队列 —— 一个消费者反复失败(反复重投)不会拖垮其他读模型更新
    x.AddConsumer<KnowledgeLevelChangedConsumer>();
    x.AddConsumer<KnowledgeItemDeletedConsumer>();
    // S08:账号删除的跨服务清理
    x.AddConsumer<YourInterview.Services.Analytics.Application.AnalyticsUserDataPurgeConsumer>();
    // S22:同一用户的状态流转串行消费。并发时两条事件会同时为同一 (投递, 阶段) 插入"曾到达"行,
    // 撞复合主键 → 回滚重试(实测会刷 ERR 日志并拖慢)。串行后 AnyAsync 的先查后插即无竞态。
    x.AddConsumer<JobApplicationStatusChangedConsumer>(cfg =>
    {
        // S22:同一用户的状态流转串行消费。并发时两条事件会同时为同一 (投递, 阶段) 插入"曾到达"行,
        // 撞复合主键 → 回滚重试(实测刷 ERR 日志)。串行后消费者内的"先查后插"即无竞态。
        cfg.UseConcurrentMessageLimit(1);
    });
    x.AddConsumer<InterviewAnalysisCompletedConsumer>();
    x.AddConsumer<MockAnswerScoredConsumer>();
    x.AddConsumer<PracticeTakeScoredConsumer>();
});

// ---------- 鉴权 ----------
// ---------- JWT 认证(校验参数唯一定义在 ServiceDefaults,ARC-09/票18) ----------
builder.Services.AddJwtAuthentication(builder.Configuration);

builder.Services.AddAuthorization(options => PermissionPolicy.AddPermissionPolicies(options));

var app = builder.Build();

app.UseServiceDefaults("analytics-api");
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

// COD-14/票02:迁移失败即启动失败(fail-fast,共享处置见 ServiceDefaults)—— 不再带病启动假健康
await app.RunStartupMigrationsOrFailAsync("analytics-api", AnalyticsDbSeeder.MigrateAndSeedAsync);

app.Run();
