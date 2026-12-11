using YourInterview.Services.Jobs.Localization;
using System.Text;
using FluentValidation;
using MediatR;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Jobs.Infrastructure.Persistence;

namespace YourInterview.Services.Jobs.Application;

// ============================================================================
//  S13:粘贴定制简历文本(无 PDF)
//
//  Playbook「添加简历 → 粘贴定制文本」的写入口。文本落为该投递的 tailored 简历行
//  (与 PDF 上传同一张表、同一「有效简历」回落规则),文件名固定为 tailored-resume.txt,
//  TextContent 即评分输入。PDF 上传路径(SaveResumeFileCommand)一字不动。
// ============================================================================

/// <summary>粘贴定制简历文本。ApplicationId 必须是本人的投递。</summary>
public sealed record SaveTailoredResumeTextCommand(Guid UserId, Guid ApplicationId, string TextContent)
    : IRequest<Result<ResumeFileDto>>;

public sealed class SaveTailoredResumeTextCommandValidator : AbstractValidator<SaveTailoredResumeTextCommand>
{
    public SaveTailoredResumeTextCommandValidator()
    {
        RuleFor(x => x.TextContent)
            .NotNull().WithMessage(_ => JobsMessages.Get("jobs.validation.resumeTextRequired"))
            .Must(t => !string.IsNullOrWhiteSpace(t)).WithMessage(_ => JobsMessages.Get("jobs.validation.resumeTextEmpty"))
            .MaximumLength(JdTextLimits.MaxLength).WithMessage(_ => JobsMessages.Get("jobs.validation.resumeTextTooLong"));
    }
}

public sealed class SaveTailoredResumeTextCommandHandler(JobsDbContext db)
    : IRequestHandler<SaveTailoredResumeTextCommand, Result<ResumeFileDto>>
{
    /// <summary>tailored 文本的固定文件名(下载时即为 .txt)。</summary>
    public const string FileName = "tailored-resume.txt";
    public const string ContentType = "text/plain; charset=utf-8";

    public async Task<Result<ResumeFileDto>> Handle(SaveTailoredResumeTextCommand request, CancellationToken ct)
    {
        var text = request.TextContent.Trim();
        var inner = new SaveResumeFileCommand(request.UserId, request.ApplicationId, FileName, ContentType,
            Encoding.UTF8.GetBytes(text), text, ExpectedVersion: null);
        return await new SaveResumeFileCommandHandler(db).Handle(inner, ct);
    }
}
