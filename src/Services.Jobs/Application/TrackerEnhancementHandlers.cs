using YourInterview.Services.Jobs.Localization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Jobs.Domain;
using YourInterview.Services.Jobs.Infrastructure.Persistence;

namespace YourInterview.Services.Jobs.Application;

// ============================ DTO ============================

public sealed record AnswerTemplateDto(
    Guid Id, string Category, string Question, string Answer, int SortOrder,
    DateTimeOffset CreatedAt, DateTimeOffset? UpdatedAt,
    // 票101:读时 xmin(更新回传钉版;0 = 未填充)。
    uint Version = 0);

public sealed record CommunicationDto(
    Guid Id, Guid ApplicationId, string Type, string? Subject, string Content,
    string? ContactName, string? ContactEmail, DateTimeOffset OccurredAt,
    DateTimeOffset CreatedAt, DateTimeOffset? UpdatedAt,
    // 2026-10-20 Playbook v2:解析元数据 + 安排处理状态(Tracker 旧 UI 忽略)。
    string? MetaJson = null, string? HandlingStatus = null,
    // 票101:读时 xmin(更新回传钉版;0 = 未填充)。
    uint Version = 0);

// ============================ 申请问答库(用户级) ============================

public sealed record ListAnswerTemplatesQuery(Guid UserId, string? Category = null)
    : IRequest<Result<IReadOnlyList<AnswerTemplateDto>>>;

public sealed record CreateAnswerTemplateCommand(Guid UserId, string Category, string Question, string Answer)
    : IRequest<Result<Guid>>;

public sealed record UpdateAnswerTemplateCommand(Guid Id, Guid UserId, string Category, string Question, string Answer,
    uint? Version = null) // 票101:读时 xmin 回传钉版,null=旧调用方不钉
    : IRequest<Result>;

public sealed record DeleteAnswerTemplateCommand(Guid Id, Guid UserId) : IRequest<Result>;

// ============================ 沟通记录(投递级) ============================

public sealed record ListCommunicationsQuery(Guid UserId, Guid ApplicationId)
    : IRequest<Result<IReadOnlyList<CommunicationDto>>>;

public sealed record CreateCommunicationCommand(
    Guid UserId, Guid ApplicationId, string Type, string? Subject, string Content,
    string? ContactName, string? ContactEmail, DateTimeOffset OccurredAt,
    string? MetaJson = null, string? HandlingStatus = null)
    : IRequest<Result<Guid>>;

public sealed record UpdateCommunicationCommand(
    Guid UserId, Guid Id, Guid ApplicationId, string Type, string? Subject, string Content,
    string? ContactName, string? ContactEmail, DateTimeOffset OccurredAt,
    uint? Version = null) // 票101:同 UpdateAnswerTemplateCommand
    : IRequest<Result>;

/// <summary>Playbook v2:单独更新沟通的元数据 / 安排处理状态(不动正文)。</summary>
public sealed record SetCommunicationMetaCommand(
    Guid UserId, Guid Id, Guid ApplicationId, string? MetaJson = null, string? HandlingStatus = null)
    : IRequest<Result>;

public sealed record DeleteCommunicationCommand(Guid UserId, Guid Id, Guid ApplicationId) : IRequest<Result>;

// ============================ 校验 ============================

public sealed class CreateAnswerTemplateCommandValidator : AbstractValidator<CreateAnswerTemplateCommand>
{
    public CreateAnswerTemplateCommandValidator()
    {
        // 票107:必填/长度文案分挂两条规则(WithMessage 只挂紧邻的前一条规则)。
        RuleFor(x => x.Category).NotEmpty().WithMessage(_ => JobsMessages.Get("jobs.validation.categoryRequired"))
            .MaximumLength(100).WithMessage(_ => JobsMessages.Get("jobs.validation.categoryTooLong"));
        RuleFor(x => x.Question).NotEmpty().WithMessage(_ => JobsMessages.Get("jobs.validation.questionRequired"))
            .MaximumLength(500).WithMessage(_ => JobsMessages.Get("jobs.validation.questionTooLong"));
        RuleFor(x => x.Answer).NotEmpty().WithMessage(_ => JobsMessages.Get("jobs.validation.answerRequired"))
            .MaximumLength(20000).WithMessage(_ => JobsMessages.Get("jobs.validation.answerTooLong"));
    }
}

public sealed class CreateCommunicationCommandValidator : AbstractValidator<CreateCommunicationCommand>
{
    public CreateCommunicationCommandValidator()
    {
        RuleFor(x => x.Type).NotEmpty()
            .Must(t => new[] { "Email", "Call", "Interview", "Message", "Note" }.Contains(t))
            .WithMessage(_ => JobsMessages.Get("jobs.validation.communicationTypeInvalid"));
        RuleFor(x => x.Content).NotEmpty().WithMessage(_ => JobsMessages.Get("jobs.validation.contentRequired"))
            .MaximumLength(20000).WithMessage(_ => JobsMessages.Get("jobs.validation.contentTooLong"));
        RuleFor(x => x.Subject).MaximumLength(300);
        RuleFor(x => x.ContactName).MaximumLength(300);
        RuleFor(x => x.ContactEmail).MaximumLength(300);
    }
}

// ============================ Handler:问答库 ============================

public sealed class ListAnswerTemplatesQueryHandler(JobsDbContext db)
    : IRequestHandler<ListAnswerTemplatesQuery, Result<IReadOnlyList<AnswerTemplateDto>>>
{
    public async Task<Result<IReadOnlyList<AnswerTemplateDto>>> Handle(ListAnswerTemplatesQuery request, CancellationToken ct)
    {
        var q = db.AnswerTemplates.AsNoTracking().Where(t => t.UserId == request.UserId);
        if (!string.IsNullOrWhiteSpace(request.Category))
            q = q.Where(t => t.Category == request.Category.Trim());

        var items = await q.OrderBy(t => t.Category).ThenBy(t => t.SortOrder).ThenBy(t => t.Question)
            .Select(t => new AnswerTemplateDto(t.Id, t.Category, t.Question, t.Answer, t.SortOrder, t.CreatedAt, t.UpdatedAt,
                EF.Property<uint>(t, "xmin")))
            .ToListAsync(ct);

        return Result.Success<IReadOnlyList<AnswerTemplateDto>>(items);
    }
}

public sealed class CreateAnswerTemplateCommandHandler(JobsDbContext db)
    : IRequestHandler<CreateAnswerTemplateCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(CreateAnswerTemplateCommand request, CancellationToken ct)
    {
        var sortOrder = await db.AnswerTemplates.AsNoTracking()
            .Where(t => t.UserId == request.UserId).CountAsync(ct) + 1;

        var t = new ApplicationAnswerTemplate(request.UserId, request.Category.Trim(),
            request.Question.Trim(), request.Answer, sortOrder);
        db.AnswerTemplates.Add(t);
        await db.SaveChangesAsync(ct);
        return Result.Success(t.Id);
    }
}

public sealed class UpdateAnswerTemplateCommandHandler(JobsDbContext db)
    : IRequestHandler<UpdateAnswerTemplateCommand, Result>
{
    public async Task<Result> Handle(UpdateAnswerTemplateCommand request, CancellationToken ct)
    {
        var t = await db.AnswerTemplates.FirstOrDefaultAsync(x => x.Id == request.Id && x.UserId == request.UserId, ct);
        if (t is null) return Result.Failure(JobsMessages.NotFound("问答模板", "jobs.notFound.answerTemplate"));
        ConcurrencyPin.Pin(db, t, request.Version);

        t.Update(request.Category.Trim(), request.Question.Trim(), request.Answer, t.SortOrder);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

public sealed class DeleteAnswerTemplateCommandHandler(JobsDbContext db)
    : IRequestHandler<DeleteAnswerTemplateCommand, Result>
{
    public async Task<Result> Handle(DeleteAnswerTemplateCommand request, CancellationToken ct)
    {
        var t = await db.AnswerTemplates.FirstOrDefaultAsync(x => x.Id == request.Id && x.UserId == request.UserId, ct);
        if (t is null) return Result.Failure(JobsMessages.NotFound("问答模板", "jobs.notFound.answerTemplate"));

        t.MarkDeleted();
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

// ============================ Handler:沟通记录 ============================

public sealed class ListCommunicationsQueryHandler(JobsDbContext db)
    : IRequestHandler<ListCommunicationsQuery, Result<IReadOnlyList<CommunicationDto>>>
{
    public async Task<Result<IReadOnlyList<CommunicationDto>>> Handle(ListCommunicationsQuery request, CancellationToken ct)
    {
        if (!await db.Applications.AsNoTracking().AnyAsync(x => x.Id == request.ApplicationId && x.UserId == request.UserId, ct))
            return Result.Failure<IReadOnlyList<CommunicationDto>>(JobsMessages.ApplicationNotFound());

        var items = await db.Communications.AsNoTracking()
            .Where(c => c.ApplicationId == request.ApplicationId && c.UserId == request.UserId)
            .OrderByDescending(c => c.OccurredAt).ThenByDescending(c => c.CreatedAt)
            .Select(c => new CommunicationDto(c.Id, c.ApplicationId, c.Type, c.Subject, c.Content,
                c.ContactName, c.ContactEmail, c.OccurredAt, c.CreatedAt, c.UpdatedAt,
                c.MetaJson, c.HandlingStatus, EF.Property<uint>(c, "xmin")))
            .ToListAsync(ct);

        return Result.Success<IReadOnlyList<CommunicationDto>>(items);
    }
}

public sealed class CreateCommunicationCommandHandler(JobsDbContext db)
    : IRequestHandler<CreateCommunicationCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(CreateCommunicationCommand request, CancellationToken ct)
    {
        var app = await db.Applications.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == request.ApplicationId && x.UserId == request.UserId, ct);
        if (app is null)
            return Result.Failure<Guid>(JobsMessages.ApplicationNotFound());

        // 归属从所属投递盖章(不从请求另传)—— 沟通的主人恒等于投递的主人
        var c = new ApplicationCommunication(request.ApplicationId, request.Type, request.Subject,
            request.Content, request.ContactName, request.ContactEmail, request.OccurredAt,
            userId: app.UserId);
        if (!string.IsNullOrWhiteSpace(request.MetaJson)) c.SetMeta(request.MetaJson);
        if (!string.IsNullOrWhiteSpace(request.HandlingStatus)) c.SetHandlingStatus(request.HandlingStatus);
        db.Communications.Add(c);
        await db.SaveChangesAsync(ct);
        return Result.Success(c.Id);
    }
}

public sealed class SetCommunicationMetaCommandHandler(JobsDbContext db)
    : IRequestHandler<SetCommunicationMetaCommand, Result>
{
    public async Task<Result> Handle(SetCommunicationMetaCommand request, CancellationToken ct)
    {
        var c = await db.Communications.FirstOrDefaultAsync(
            x => x.Id == request.Id && x.ApplicationId == request.ApplicationId && x.UserId == request.UserId, ct);
        if (c is null) return Result.Failure(JobsMessages.NotFound("沟通记录", "jobs.notFound.communication"));

        if (request.MetaJson is not null) c.SetMeta(request.MetaJson);
        if (request.HandlingStatus is not null) c.SetHandlingStatus(request.HandlingStatus);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

public sealed class UpdateCommunicationCommandHandler(JobsDbContext db)
    : IRequestHandler<UpdateCommunicationCommand, Result>
{
    public async Task<Result> Handle(UpdateCommunicationCommand request, CancellationToken ct)
    {
        var c = await db.Communications.FirstOrDefaultAsync(
            x => x.Id == request.Id && x.ApplicationId == request.ApplicationId && x.UserId == request.UserId, ct);
        if (c is null) return Result.Failure(JobsMessages.NotFound("沟通记录", "jobs.notFound.communication"));
        ConcurrencyPin.Pin(db, c, request.Version);

        c.Update(request.Type, request.Subject, request.Content, request.ContactName,
            request.ContactEmail, request.OccurredAt);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

public sealed class DeleteCommunicationCommandHandler(JobsDbContext db)
    : IRequestHandler<DeleteCommunicationCommand, Result>
{
    public async Task<Result> Handle(DeleteCommunicationCommand request, CancellationToken ct)
    {
        var c = await db.Communications.FirstOrDefaultAsync(
            x => x.Id == request.Id && x.ApplicationId == request.ApplicationId && x.UserId == request.UserId, ct);
        if (c is null) return Result.Failure(JobsMessages.NotFound("沟通记录", "jobs.notFound.communication"));

        c.MarkDeleted();
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}
