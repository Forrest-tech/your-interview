using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Interviews.Domain;
using YourInterview.Services.Interviews.Domain.JsonFields;
using YourInterview.Services.Interviews.Infrastructure.Persistence;
using YourInterview.Services.Interviews.Infrastructure.Services;
using YourInterview.Services.Interviews.Infrastructure.Storage;
using YourInterview.SharedContracts.Ai;
using YourInterview.Services.Interviews.Localization;

namespace YourInterview.Services.Interviews.Application;

// ============================ 校验器 ============================
// 注意:校验器由 ServiceDefaults 的反射扫描自动注册(踩过"忘了注册导致校验静默失效"的坑)。

public sealed class CreateEntryCommandValidator : AbstractValidator<CreateEntryCommand>
{
    public CreateEntryCommandValidator()
    {
        // 票107:必填/长度文案分挂两条规则(WithMessage 只挂紧邻的前一条规则,
        // 合并一句实际只挂在 MaximumLength 上,空值只回英文默认文案)。
        RuleFor(x => x.CompanyName).NotEmpty().WithMessage(_ => InterviewsMessages.Get("interviews.entry.companyRequired"))
            .MaximumLength(300).WithMessage(_ => InterviewsMessages.Get("interviews.entry.companyTooLong"));
        RuleFor(x => x.Role).NotEmpty().WithMessage(_ => InterviewsMessages.Get("interviews.entry.roleRequired"))
            .MaximumLength(300).WithMessage(_ => InterviewsMessages.Get("interviews.entry.roleTooLong"));
        RuleFor(x => x.JdText).MaximumLength(60000);
    }
}

public sealed class UpdateEntryCommandValidator : AbstractValidator<UpdateEntryCommand>
{
    public UpdateEntryCommandValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.CompanyName).NotEmpty().MaximumLength(300);
        RuleFor(x => x.Role).NotEmpty().MaximumLength(300);
        RuleFor(x => x.RoundNo).InclusiveBetween(1, 20).WithMessage(_ => InterviewsMessages.Get("interviews.round.numberRange"));
    }
}

public sealed class AttachAssetCommandValidator : AbstractValidator<AttachAssetCommand>
{
    private static readonly string[] AllowedKinds =
        ["Audio", "Transcript", "Notes", "Text", "PrepDoc", "Email", "Feedback", "Other"];
    private static readonly string[] AllowedPhases = ["Pre", "Post"];

    public AttachAssetCommandValidator()
    {
        RuleFor(x => x.EntryId).NotEmpty();
        RuleFor(x => x.FileName).NotEmpty().MaximumLength(500);
        RuleFor(x => x.Kind).Must(k => AllowedKinds.Contains(k, StringComparer.OrdinalIgnoreCase))
            .WithMessage(_ => InterviewsMessages.Get("interviews.asset.invalidKind"));
        // 文本类材料必须有内容 —— 这条规则挡掉了"传了个空的 Transcript"
        RuleFor(x => x.TranscriptText)
            .NotEmpty()
            .When(x => !string.Equals(x.Kind, "Audio", StringComparison.OrdinalIgnoreCase))
            .WithMessage(_ => InterviewsMessages.Get("interviews.asset.textRequired"));
        // 2026-10-20 详情页 v2:统一入口允许条目级材料(RoundId=null → 沟通记录),
        // 不再强制 RoundId;给了 RoundId 时由领域层校验轮次存在。
        RuleFor(x => x.Phase)
            .Must(p => p is null || AllowedPhases.Contains(p, StringComparer.OrdinalIgnoreCase))
            .WithMessage(_ => InterviewsMessages.Get("interviews.asset.invalidPhaseHint"));
    }
}

public sealed class UploadAssetFileCommandValidator : AbstractValidator<UploadAssetFileCommand>
{
    public UploadAssetFileCommandValidator()
    {
        RuleFor(x => x.EntryId).NotEmpty();
        RuleFor(x => x.FileName).NotEmpty().WithMessage(_ => InterviewsMessages.Get("interviews.audio.fileRequired"))
            .MaximumLength(500).WithMessage(_ => InterviewsMessages.Get("interviews.audio.fileNameTooLong"));
        // 大小上限在 Handler 里对着真实流校验(信 Form 长度不如信实读字节数),
        // 这里只挡明显非法的值,避免双重报错口径。
        RuleFor(x => x.DurationSeconds).InclusiveBetween(0, 24 * 3600)
            .When(x => x.DurationSeconds.HasValue)
            .WithMessage(_ => InterviewsMessages.Get("interviews.audio.durationTooLong"));
        // 2026-10-20 详情页 v2:录音也可归条目级(沟通电话录音),RoundId 可空。
        RuleFor(x => x.Phase)
            .Must(p => p is null || p.Equals("Pre", StringComparison.OrdinalIgnoreCase)
                                || p.Equals("Post", StringComparison.OrdinalIgnoreCase))
            .WithMessage(_ => InterviewsMessages.Get("interviews.asset.invalidPhaseHint"));
    }
}

public sealed class AddQuestionCommandValidator : AbstractValidator<AddQuestionCommand>
{
    public AddQuestionCommandValidator()
    {
        RuleFor(x => x.EntryId).NotEmpty();
        RuleFor(x => x.QuestionText).NotEmpty().MaximumLength(8000);
        RuleFor(x => x.Difficulty).InclusiveBetween(1, 5);
    }
}

public sealed class AddRoundCommandValidator : AbstractValidator<AddRoundCommand>
{
    public AddRoundCommandValidator()
    {
        RuleFor(x => x.EntryId).NotEmpty();
        RuleFor(x => x.Stage).NotEmpty().MaximumLength(50);
    }
}

public sealed class UpdateRoundCommandValidator : AbstractValidator<UpdateRoundCommand>
{
    public UpdateRoundCommandValidator()
    {
        RuleFor(x => x.EntryId).NotEmpty();
        RuleFor(x => x.RoundId).NotEmpty();
        RuleFor(x => x.Stage).NotEmpty().MaximumLength(50);
        RuleFor(x => x.Outcome).NotEmpty();
        RuleFor(x => x.Interviewers).MaximumLength(1000);
        RuleFor(x => x.Location).MaximumLength(300);
    }
}

// ============================ Playbook 重做(A1–A7)校验器 ============================

public sealed class UpdateQuestionMasteryCommandValidator
    : AbstractValidator<UpdateQuestionMasteryCommand>
{
    public UpdateQuestionMasteryCommandValidator()
    {
        RuleFor(x => x.EntryId).NotEmpty();
        RuleFor(x => x.QuestionId).NotEmpty();
        RuleFor(x => x.Mastery).InclusiveBetween(0, 3)
            .WithMessage(_ => InterviewsMessages.Get("interviews.question.masteryRange"));
    }
}

public sealed class UpdateRoundEmailsCommandValidator : AbstractValidator<UpdateRoundEmailsCommand>
{
    public UpdateRoundEmailsCommandValidator()
    {
        RuleFor(x => x.EntryId).NotEmpty();
        RuleFor(x => x.RoundId).NotEmpty();
        RuleFor(x => x.Emails).NotNull().WithMessage(_ => InterviewsMessages.Get("interviews.emails.required"));
        RuleForEach(x => x.Emails).ChildRules(email =>
        {
            email.RuleFor(e => e.From).MaximumLength(500);
            email.RuleFor(e => e.Subject).MaximumLength(1000);
            email.RuleFor(e => e.Date).MaximumLength(100);
            email.RuleFor(e => e.Snippet).MaximumLength(4000);
        });
    }
}

