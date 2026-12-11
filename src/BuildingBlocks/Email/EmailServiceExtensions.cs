using Amazon;
using Amazon.SimpleEmailV2;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace YourInterview.BuildingBlocks.Email;

public static class EmailServiceExtensions
{
    /// <summary>
    /// 注册邮件能力:按 Email:Provider 选发信器(Ses 或 Log),并注册模板渲染器。
    /// Ses 且缺 FromAddress / AWS_REGION 时启动即失败(不带病启动后静默发不出去)。
    /// </summary>
    public static IServiceCollection AddEmail(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<EmailOptions>(configuration.GetSection(EmailOptions.SectionName));
        var options = configuration.GetSection(EmailOptions.SectionName).Get<EmailOptions>() ?? new EmailOptions();

        if (options.IsSes)
        {
            if (string.IsNullOrWhiteSpace(options.FromAddress))
                throw new InvalidOperationException("Email:Provider=Ses 时必须配置 Email:FromAddress");
            var region = EmailOptions.ResolveRegion(configuration);
            if (string.IsNullOrWhiteSpace(region))
                throw new InvalidOperationException("Email:Provider=Ses 时必须配置 AWS_REGION");

            services.AddSingleton<IAmazonSimpleEmailServiceV2>(_ =>
                new AmazonSimpleEmailServiceV2Client(RegionEndpoint.GetBySystemName(region)));
            services.AddSingleton<IEmailSender, SesEmailSender>();
        }
        else if (options.IsFake)
        {
            // 内存记录发信器:单例,测试宿主可经 services.GetRequiredService<FakeEmailSender>() 读取已发邮件
            services.AddSingleton<FakeEmailSender>();
            services.AddSingleton<IEmailSender>(sp => sp.GetRequiredService<FakeEmailSender>());
        }
        else
        {
            services.AddSingleton<IEmailSender, LogEmailSender>();
        }

        services.AddSingleton<IEmailTemplateRenderer, EmailTemplateRenderer>();
        return services;
    }

    /// <summary>注册某服务库上的出站派发器(TContext 是该服务的 DbContext,selector 指向其 email_outbox 集合)。</summary>
    public static IServiceCollection AddEmailOutboxDispatcher<TContext>(
        this IServiceCollection services, Func<TContext, DbSet<EmailOutboxMessage>> outboxSelector)
        where TContext : DbContext
    {
        services.AddHostedService(sp => new EmailOutboxDispatcher<TContext>(
            sp.GetRequiredService<IServiceScopeFactory>(),
            outboxSelector,
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<EmailOutboxDispatcher<TContext>>>()));
        return services;
    }
}

/// <summary>出站表的 EF 映射(各服务 OnModelCreating 中调用一次)。</summary>
public static class EmailOutboxModelBuilderExtensions
{
    public static void ApplyEmailOutbox(this ModelBuilder builder)
    {
        builder.Entity<EmailOutboxMessage>(e =>
        {
            e.ToTable("email_outbox");
            e.HasKey(x => x.Id);
            e.Property(x => x.To).HasMaxLength(320).IsRequired();
            e.Property(x => x.Template).HasMaxLength(64).IsRequired();
            e.Property(x => x.Culture).HasMaxLength(8).IsRequired();
            e.Property(x => x.ModelJson).HasColumnType("text").IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
            e.Property(x => x.LastError).HasMaxLength(EmailOutboxMessage.MaxLastErrorLength);
            e.Property(x => x.ProviderMessageId).HasMaxLength(256);
            e.Property(x => x.IdempotencyKey).HasMaxLength(200);
            e.HasIndex(x => x.IdempotencyKey).IsUnique().HasFilter("\"IdempotencyKey\" IS NOT NULL");
            e.HasIndex(x => new { x.Status, x.NextAttemptAt });
        });
    }
}
