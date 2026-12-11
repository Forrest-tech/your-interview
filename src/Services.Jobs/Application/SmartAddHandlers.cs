using YourInterview.Services.Jobs.Localization;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Jobs.Domain;
using YourInterview.Services.Jobs.Infrastructure.Persistence;
using YourInterview.Services.Jobs.Infrastructure.Services;
using YourInterview.SharedContracts.Ai;

namespace YourInterview.Services.Jobs.Application;

// ============================================================================
//  Tracker 智能粘贴的编排层(需求 6.2.2 / 6.2.3)
//
//  纯规则解析放在 SmartParseRules.cs(零依赖、可独立验证),这里负责编排:
//    1. 识别粘贴类型(链接 / 文本 / 图片);
//    2. 调规则解析出一份草稿;
//    3. 可选地让 AI 补规则解不出的字段;
//    4. 判定状态(Ok / Partial / Failed)并给出人话提示。
//
//  业务背景:用户每天从 LinkedIn / Indeed / 公司官网 / Greenhouse / Workday
//  看到岗位,再手动把公司、职位、地点、薪资、JD 一个个敲进表格 ——
//  这一步的摩擦大到足以让人放弃记录。所以入口必须是"粘贴一下就完事"。
//
//  ⚠️ 兜底是硬要求:任何一层失败都不能让整条链路挂掉。
//     解析不出来就返回 Failed 让前端回退手动填写 —— 这是验收标准明确写的。
// ============================================================================

/// <summary>
/// FUN-07(票35):parse 成功响应的用户提示不再直出中文句 —— 后端只回结构化码列表,
/// 前端 smart-add-dialog 按码查 i18n 字典本地化拼接(parse.* 键,zh 值与改前原句逐字对齐)。
/// 码序即呈现序:主状态码在前,附加说明(fetch/AI 降级)在后。
/// </summary>
public static class ParseMessageCodes
{
    public const string JdOkAi = "Parse.JdOkAi";
    public const string JdOk = "Parse.JdOk";
    public const string JdPartial = "Parse.JdPartial";
    public const string JdFailed = "Parse.JdFailed";
    public const string ImageUnsupported = "Parse.ImageUnsupported";
    public const string FetchBlocked = "Parse.FetchBlocked";
    public const string InviteOk = "Parse.InviteOk";
    public const string InvitePartial = "Parse.InvitePartial";
    public const string InviteFailed = "Parse.InviteFailed";
    public const string AiNoCredentials = "Parse.AiNoCredentials";
    public const string AiFailed = "Parse.AiFailed";
    public const string AiTimeout = "Parse.AiTimeout";

    /// <summary>AI 降级说明的种类(内部枚举,出门即转码)。</summary>
    public enum AiNoteKind { None, NoCredentials, Failed, Timeout }

    public static string CodeFor(AiNoteKind kind) => kind switch
    {
        AiNoteKind.NoCredentials => AiNoCredentials,
        AiNoteKind.Timeout => AiTimeout,
        _ => AiFailed
    };

    /// <summary>JD 主状态码:Ok 时区分是否经 AI 补齐(与改前文案分支一致)。</summary>
    public static IReadOnlyList<string> ComposeJd(string status, bool usedAi,
        bool fetchBlocked, AiNoteKind aiNote)
    {
        var codes = new List<string>
        {
            status switch
            {
                ParseOutcome.Ok => usedAi ? JdOkAi : JdOk,
                ParseOutcome.Partial => JdPartial,
                _ => JdFailed
            }
        };
        if (fetchBlocked) codes.Add(FetchBlocked);
        if (aiNote != AiNoteKind.None) codes.Add(CodeFor(aiNote));
        return codes;
    }

    /// <summary>Invite 主状态码:改前 Ok 句不带 AI 说明,仅 Partial/Failed 追加(口径不变)。</summary>
    public static IReadOnlyList<string> ComposeInvite(string status, AiNoteKind aiNote)
    {
        var codes = new List<string>
        {
            status switch
            {
                ParseOutcome.Ok => InviteOk,
                ParseOutcome.Partial => InvitePartial,
                _ => InviteFailed
            }
        };
        if (status != ParseOutcome.Ok && aiNote != AiNoteKind.None) codes.Add(CodeFor(aiNote));
        return codes;
    }
}

/// <summary>解析一段粘贴内容。UseAi=false 时只做确定性解析(未配 AI 凭据也能用)。</summary>
public sealed record ParseJdCommand(string Raw, bool UseAi = true) : IRequest<Result<ParsedJdDto>>;

public sealed class ParseJdCommandHandler(
    IAiGatewayClient ai,
    YourInterview.Services.Jobs.Infrastructure.Services.IJobPageFetcher pageFetcher)
    : IRequestHandler<ParseJdCommand, Result<ParsedJdDto>>
{
    public async Task<Result<ParsedJdDto>> Handle(ParseJdCommand request, CancellationToken ct)
    {
        var raw = request.Raw ?? string.Empty;
        if (raw.Trim().Length == 0)
            return Result.Failure<ParsedJdDto>(Error.Validation("Parse.Empty", JobsMessages.Get("jobs.parse.empty")));

        if (raw.Length > 200_000)
            return Result.Failure<ParsedJdDto>(Error.Validation("Parse.TooLong", JobsMessages.Get("jobs.parse.jdTooLong")));

        var kind = JdPasteParser.DetectKind(raw);

        // 图片:当前链路没有 OCR / 视觉模型,硬解只会给出假字段。
        // 明确告诉前端"识别为图片但读不出内容",让界面直接回退手动填写 —— 比编造字段诚实。
        if (kind == PasteKind.Image)
        {
            return Result.Success(new ParsedJdDto(
                kind, ParseOutcome.Failed, new[] { ParseMessageCodes.ImageUnsupported },
                null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null,
                new Dictionary<string, int>(), false, true));
        }

        // 链接:先尝试把页面抓下来再解析 —— 光靠 URL 模式只能猜出公司名。
        // LinkedIn / Indeed 等反爬站点抓不到,返回 null 后降级为 URL 模式解析,
        // 并给用户一句人话提示(改粘贴 JD 文本)。
        string? fetchNote = null;
        string parseInput = raw;
        if (kind == PasteKind.Url)
        {
            var urlMatch = System.Text.RegularExpressions.Regex.Match(
                raw.Trim(), @"https?://[^\s)】」,\u3002]+",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (urlMatch.Success)
            {
                var fetched = await pageFetcher.FetchPageTextAsync(urlMatch.Value, ct);
                if (fetched is not null)
                {
                    // 抓到的正文 + 原链接一起解析:正文给字段,链接保留为职位链接。
                    parseInput = fetched + "\n" + urlMatch.Value;
                    kind = PasteKind.Text;
                }
                else
                {
                    fetchNote = ParseMessageCodes.FetchBlocked;
                }
            }
        }

        var draft = JdPasteParser.Parse(parseInput, kind);
        // 抓取成功时把原始链接写回 Link 字段,方便用户回看原文。
        if (fetchNote is null && parseInput != raw && draft.Link is null)
        {
            var urlMatch = System.Text.RegularExpressions.Regex.Match(
                raw.Trim(), @"https?://[^\s)】」,\u3002]+",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (urlMatch.Success)
                draft = draft with { Link = urlMatch.Value };
        }
        var usedAi = false;
        var aiNoteKind = ParseMessageCodes.AiNoteKind.None;

        if (request.UseAi)
        {
            // AI 只是"补缺的帮手",不是必经之路:失败一律降级为确定性结果,绝不把错误抛给用户。
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                var enriched = await JdAiEnricher.EnrichAsync(ai, parseInput, draft, cts.Token);
                if (enriched is not null) { draft = enriched; usedAi = true; }
            }
            catch (AiGatewayException ex)
            {
                aiNoteKind = ex.IsConfigurationError
                    ? ParseMessageCodes.AiNoteKind.NoCredentials
                    : ParseMessageCodes.AiNoteKind.Failed;
            }
            catch (OperationCanceledException)
            {
                aiNoteKind = ParseMessageCodes.AiNoteKind.Timeout;
            }
            catch (Exception)
            {
                aiNoteKind = ParseMessageCodes.AiNoteKind.Failed;
            }
        }

        var filled = JdPasteParser.CountFilled(draft);
        var status = filled >= 4 ? ParseOutcome.Ok
                   : filled >= 1 ? ParseOutcome.Partial
                   : ParseOutcome.Failed;

        return Result.Success(draft with
        {
            Status = status,
            MessageCodes = ParseMessageCodes.ComposeJd(status, usedAi,
                fetchBlocked: fetchNote is not null, aiNoteKind),
            UsedAi = usedAi,
            NeedsManualReview = status != ParseOutcome.Ok
        });
    }
}

// ============================ 一键建档(解析结果 → 投递记录) ============================

public sealed record SmartAddApplicationCommand(
    Guid UserId, string? Company, string? Role, string? Location, string? Salary, string? WorkMode, string? JobType,
    string? JdSummary, string? MatchKeywords, string? Priority, string? Link,
    string? JdText, string? Source, string? Status, DateOnly? Deadline = null,
    string? CompanyDescription = null, string? WorkAuthorization = null,
    string? Requirements = null, string? Benefits = null,
    // 票 150:解析到的真实 logo(li-logo)经此透传落库;此前 Body/Command 无此字段,
    // 真实 logo 在 Smart-add 边界静默丢失,新公司只剩 favicon 派生。
    string? LogoUrl = null,
    // 票 154:对话框确认后的小节列表 JSON（已过对话框编辑）。非 null 时后端据此重算
    // requirements / benefits 投影（小节模式 wins，调用方传的旧字段被忽略）；
    // null 时走 legacy（调用方传的 requirements / benefits 原样落库）。
    string? SectionsJson = null)
    : IRequest<Result<SmartAddResultDto>>;

public sealed record SmartAddResultDto(
    Guid ApplicationId, Guid CompanyId, string CompanyName, bool CompanyCreated, string Status);

public sealed class SmartAddApplicationCommandValidator
    : AbstractValidator<SmartAddApplicationCommand>
{
    public SmartAddApplicationCommandValidator()
    {
        // FUN-04:此前 SmartAdd 无校验,长 JD 直接撞列上限整单 500 (Postgres 22001)。
        // 与全仓统一口径对齐 (JdTextLimits.MaxLength),超限在落库前给 400 校验提示。
        RuleFor(x => x.JdText).MaximumLength(JdTextLimits.MaxLength);
        // 票62:解析出的四段长文本同型隐患 —— 单段超旧列上限 20000 同样整单 500。
        // 列已扩 text,四段与 JdText 共用同一闸门,超限在落库前给 400 字段提示。
        RuleFor(x => x.JdSummary).MaximumLength(JdTextLimits.MaxLength);
        RuleFor(x => x.Requirements).MaximumLength(JdTextLimits.MaxLength);
        RuleFor(x => x.Benefits).MaximumLength(JdTextLimits.MaxLength);
        RuleFor(x => x.CompanyDescription).MaximumLength(JdTextLimits.MaxLength);
        // 票 150:LogoUrl 列上限 1024(JobsDbContext),超限在落库前给 400 提示。
        RuleFor(x => x.LogoUrl).MaximumLength(1024);
        // 票 154:小节列表 JSON 与四段长文本同闸门（JdTextLimits.MaxLength）。
        RuleFor(x => x.SectionsJson).MaximumLength(JdTextLimits.MaxLength);
    }
}

public sealed class SmartAddApplicationCommandHandler(JobsDbContext db)
    : IRequestHandler<SmartAddApplicationCommand, Result<SmartAddResultDto>>
{
    /// <summary>
    /// 解析出来的草稿经用户改过之后才落库 —— 所以这里只做"公司按名解析 + 建档",
    /// 不做任何猜测式补全(公司名对不上就新建,绝不静默合并到别的公司)。
    /// </summary>
    public async Task<Result<SmartAddResultDto>> Handle(SmartAddApplicationCommand request, CancellationToken ct)
    {
        var companyName = (request.Company ?? string.Empty).Trim();
        var role = (request.Role ?? string.Empty).Trim();

        if (companyName.Length == 0)
            return Result.Failure<SmartAddResultDto>(Error.Validation("SmartAdd.NoCompany", JobsMessages.Get("jobs.smartAdd.companyRequired")));
        if (role.Length == 0)
            return Result.Failure<SmartAddResultDto>(Error.Validation("SmartAdd.NoRole", JobsMessages.Get("jobs.smartAdd.roleRequired")));

        // 公司按名大小写不敏感匹配 —— "Shopify" 与 "shopify" 是同一家,
        // 不这样做会在看板上出现两条同名的公司列。
        // COD-01:find-or-create 按 (Name, UserId) 双条件 —— 同名公司在他人名下不算已存在
        var existing = await db.Companies
            .FirstOrDefaultAsync(c => c.Name.ToLower() == companyName.ToLower() && c.UserId == request.UserId, ct);

        var created = false;
        if (existing is null)
        {
            // 只在链接指向公司自有站点时才把它当官网 —— LinkedIn/Indeed 这类聚合站的域名
            // 不是公司官网,存进去会让"公司官网"字段变成噪音(Logo 也会取成招聘站的图标)。
            var website = JdPasteParser.IsAggregator(request.Link) ? null : JdPasteParser.HostOf(request.Link);
            // 票 150:新建优先用解析到的显式 logo(li-logo),其次 Website 派生。
            existing = new Company(companyName,
                website: website,
                logoUrl: CompanyLogoRules.ResolveNewCompanyLogo(request.LogoUrl, website),
                userId: request.UserId);
            db.Companies.Add(existing);
            created = true;
        }
        // 票 150:已存在公司且存量 logo 为空时,用这次解析到的显式 logo 补上;
        // 已有值绝不覆盖(ShouldFillExistingLogo 把关)。
        else if (CompanyLogoRules.ShouldFillExistingLogo(existing.LogoUrl, request.LogoUrl))
        {
            existing.SetLogoUrl(request.LogoUrl!.Trim());
        }

        var app = new JobApplication(existing.Id, role,
            location: NullIfBlank(request.Location),
            link: NullIfBlank(request.Link),
            salary: NullIfBlank(request.Salary),
            workMode: NullIfBlank(request.WorkMode),
            source: NullIfBlank(request.Source),
            jdSummary: NullIfBlank(request.JdSummary),
            userId: request.UserId);

        if (!string.IsNullOrWhiteSpace(request.Priority)
            && Enum.TryParse<Priority>(request.Priority, true, out var p))
            app.SetPriority(p);

        // JD 全文与出处:解析出来的正文原样存下来,日后做简历匹配/面经预测要用。
        app.SetJdContent(request.JdText, request.Link);

        // 公司介绍:Smart paste 从 "About the company" 段提取,建档时一并存下。
        if (!string.IsNullOrWhiteSpace(request.CompanyDescription))
            app.SetCompanyDescription(request.CompanyDescription.Trim());

        // 工作身份要求:Smart paste 从 JD 正文提取,建档时一并存下。
        if (!string.IsNullOrWhiteSpace(request.WorkAuthorization))
            app.SetWorkAuthorization(request.WorkAuthorization.Trim());

        // 岗位性质:Smart paste 从 JD 正文提取,建档时一并存下。
        if (!string.IsNullOrWhiteSpace(request.JobType))
            app.SetJobType(request.JobType.Trim());

        // 票 154：小节模式（SectionsJson 非 null）时，requirements / benefits 由后端
        // 从最终小节列表重算（投影），调用方传的旧字段被忽略 —— 对话框改了小节正文，
        // 投影同步变，不出现“对话框改了 A、入库还是旧 B”的分裂；小节 JSON 先过
        // Canonicalize（去空节、key 由最终标题重算），非法 JSON 整单 400。
        if (request.SectionsJson is not null)
        {
            if (!JdSectionJson.IsValid(request.SectionsJson))
                return Result.Failure<SmartAddResultDto>(Error.Validation("SmartAdd.SectionsInvalid", JobsMessages.Get("jobs.application.sectionsInvalid")));
            var canonical = JdSectionJson.Canonicalize(request.SectionsJson);
            var sections = canonical is null
                ? new List<JdSection>()
                : JdSectionJson.Parse(canonical)!.ToList();
            app.SetSections(canonical);
            app.SetRequirements(JdSectionProjection.ProjectRequirements(sections));
            app.SetBenefits(JdSectionProjection.ProjectBenefits(sections));
        }
        else
        {
            // 任职要求:Smart paste 从 Qualifications/Requirements 段提取,建档时一并存下。
            if (!string.IsNullOrWhiteSpace(request.Requirements))
                app.SetRequirements(request.Requirements.Trim());

            // 福利待遇:Smart paste 从 Benefits/Advantages 段提取,建档时一并存下。
            if (!string.IsNullOrWhiteSpace(request.Benefits))
                app.SetBenefits(request.Benefits.Trim());
        }

        if (!string.IsNullOrWhiteSpace(request.MatchKeywords))
            app.SetAnalysis(null, null, request.MatchKeywords.Trim());

        app.SetDeadline(request.Deadline);
        db.Applications.Add(app);

        // 解析出"已投递"之类的状态时顺手流转。
        // ★ F-09:沿状态机路径逐级走(不绕过状态机,也不静默丢弃跨级目标)——
        //   旧逻辑把"越级到 Interview"直接忽略,建出来的投递状态与真实进度矛盾。
        if (!string.IsNullOrWhiteSpace(request.Status)
            && Enum.TryParse<ApplicationStatus>(request.Status, true, out var target)
            && target != ApplicationStatus.Saved)
        {
            app.TryWalkToStatus(target, "智能粘贴建档");
        }

        await db.SaveChangesAsync(ct);

        return Result.Success(new SmartAddResultDto(
            app.Id, existing.Id, existing.Name, created, app.Status.ToString()));
    }

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}


public sealed record ParseInviteCommand(string Raw, bool UseAi = true) : IRequest<Result<ParsedInviteDto>>;

public sealed class ParseInviteCommandHandler(IAiGatewayClient ai)
    : IRequestHandler<ParseInviteCommand, Result<ParsedInviteDto>>
{
    public async Task<Result<ParsedInviteDto>> Handle(ParseInviteCommand request, CancellationToken ct)
    {
        var raw = request.Raw ?? string.Empty;
        if (raw.Trim().Length == 0)
            return Result.Failure<ParsedInviteDto>(Error.Validation("Parse.Empty", JobsMessages.Get("jobs.parse.empty")));
        if (raw.Length > 100_000)
            return Result.Failure<ParsedInviteDto>(Error.Validation("Parse.TooLong", JobsMessages.Get("jobs.parse.inviteTooLong")));

        var draft = InvitePasteParser.Parse(raw);
        var usedAi = false;
        var aiNoteKind = ParseMessageCodes.AiNoteKind.None;

        if (request.UseAi)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                var enriched = await InviteAiEnricher.EnrichAsync(ai, raw, draft, cts.Token);
                if (enriched is not null) { draft = enriched; usedAi = true; }
            }
            catch (AiGatewayException ex)
            {
                aiNoteKind = ex.IsConfigurationError
                    ? ParseMessageCodes.AiNoteKind.NoCredentials
                    : ParseMessageCodes.AiNoteKind.Failed;
            }
            catch (OperationCanceledException) { aiNoteKind = ParseMessageCodes.AiNoteKind.Timeout; }
            catch (Exception) { aiNoteKind = ParseMessageCodes.AiNoteKind.Failed; }
        }

        var filled = InvitePasteParser.CountFilled(draft);
        var status = filled >= 3 ? ParseOutcome.Ok : filled >= 1 ? ParseOutcome.Partial : ParseOutcome.Failed;
        return Result.Success(draft with
        {
            Status = status,
            MessageCodes = ParseMessageCodes.ComposeInvite(status, aiNoteKind),
            UsedAi = usedAi,
            NeedsManualReview = status != ParseOutcome.Ok
        });
    }
}

/// <summary>
/// 一键关联:把解析出的邀请落到某条投递上 —— 登记轮次 + 推进到面试中。
/// 走聚合的 RegisterInvitation:S10 起轮次只归 Interviews 持有,Jobs 不再建轮次投影;
/// 聚合只推进投递状态并发出"邀请已登记"事件,由 Interviews 消费后建条目与轮次。
/// </summary>
public sealed record LinkInviteCommand(
    Guid UserId, Guid ApplicationId, string? Stage, DateOnly? ScheduledDate, string? Interviewer,
    string? Format, string? Notes)
    : IRequest<Result<LinkInviteResultDto>>;

public sealed record LinkInviteResultDto(Guid ApplicationId, int RoundNo, string Status);

public sealed class LinkInviteCommandHandler(JobsDbContext db)
    : IRequestHandler<LinkInviteCommand, Result<LinkInviteResultDto>>
{
    public async Task<Result<LinkInviteResultDto>> Handle(LinkInviteCommand request, CancellationToken ct)
    {
        var app = await db.Applications.Include(x => x.History)
            .FirstOrDefaultAsync(x => x.Id == request.ApplicationId && x.UserId == request.UserId, ct);
        if (app is null) return Result.Failure<LinkInviteResultDto>(JobsMessages.ApplicationNotFound());

        var stage = string.IsNullOrWhiteSpace(request.Stage) ? "面试" : request.Stage.Trim();

        // 已在终局状态(已拒/失联/已录用)时不再推进状态 —— 但轮次照记,
        // 用户明确点"关联"就说明这条信息要留下,不该因为状态机被吞掉。
        // 是否真的推进由聚合内的 RegisterInvitation 判断(只有 已投递/初筛 会转面试中)。
        // notes 随邀请事件(InterviewInviteRecorded.Notes)交给 Interviews,由其写入新建轮次的 Notes;
        // Jobs 侧不落库(轮次只归 Interviews 持有)。
        var roundNo = app.RegisterInvitation(stage, request.ScheduledDate, NullIfBlank(request.Interviewer),
            NullIfBlank(request.Format), NullIfBlank(request.Notes));

        await db.SaveChangesAsync(ct);
        return Result.Success(new LinkInviteResultDto(app.Id, roundNo, app.Status.ToString()));
    }

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

// ============================================================================

internal static class JdAiEnricher
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>返回 null 表示"这次精修没拿到可用结果",调用方保持原样即可。</summary>
    public static async Task<ParsedJdDto?> EnrichAsync(IAiGatewayClient ai, string raw,
        ParsedJdDto draft, CancellationToken ct)
    {
        // 票 152 R-152-3：AI 材料先过同一模块切除（链接路径材料已是提纯后文本仍要过一遍，
        // 防提纯层遗漏；粘贴文本路径材料直接过切除），再 12,000 字截断。
        var cutMaterial = RelatedModuleCut.Cut(draft.JdText ?? raw);
        var material = cutMaterial.Length > 12_000 ? cutMaterial[..12_000] : cutMaterial;

        var prompt = $$"""
            你是招聘信息结构化提取器。只搬运原文：从下面的内容中提取字段,只输出一个 JSON 对象,不要任何解释文字。

            字段(缺失就给 null,不要编造):
            {
              "company": "公司名称原文",
              "role": "职位名称原文",
              "location": "工作地点原文",
              "salary": "薪资范围原文逐字摘录，不得换算、不得从百分比/年限等其他数字推导，找不到就 null",
              "workMode": "Remote | Hybrid | Onsite",
              "jobType": "Full-time | Part-time | Permanent | Contract | Temporary | Freelance | Internship 或 null",
              "companyDescription": "公司介绍段落原文逐字摘录，不得改写、不得翻译、不得扩写、不得把相关文章/博客/推荐模块内容当成段落内容",
              "requirements": "任职要求/资格段落原文逐字摘录，不得改写、不得翻译、不得扩写、不得把相关文章/博客/推荐模块内容当成段落内容",
              "benefits": "福利待遇段落原文逐字摘录，不得改写、不得翻译、不得扩写、不得把相关文章/博客/推荐模块内容当成段落内容",
              "workAuthorization": "工作身份要求原文逐字摘录，不得改写、不得翻译、不得扩写",
              "matchKeywords": "与岗位强相关的技术关键词，中文逗号分隔，最多 12 个，每个关键词必须在材料原文中出现"
            }

            内容(三短横之间):
            ---
            {{material}}
            ---
            """;

        var result = await ai.CompleteAsync("jd-parse", prompt,
            "你只输出 JSON,不要 markdown 代码块,不要解释。", 0.1, 1200, ct);

        var json = ExtractJson(result.Text);
        if (json is null) return null;

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string? S(string name) => root.TryGetProperty(name, out var v)
            && v.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(v.GetString())
                ? v.GetString()!.Trim() : null;

        // 票 152 R-152-5：输出校验 —— AI 值必须为归一化材料的子串，否则静默置 null
        // （不报错、不降级提示、不回退到旧 AI 值；对话框里用户可见空字段自填）。
        // 归一化：小写 + 全部空白折叠为单空格 + trim；标点保留（从严：宁可误杀，不可放行编造）。
        // 校验材料 = AI 看到的同一份（模块切除后、12,000 字截断后）。
        static string Normalize(string s)
            => Regex.Replace(s.ToLowerInvariant(), @"\s+", " ").Trim();
        var normalizedMaterial = Normalize(material);
        string? V(string name, Func<string, bool>? extra = null)
        {
            var v = S(name);
            if (v is null) return null;
            if (!normalizedMaterial.Contains(Normalize(v))) return null;
            if (extra is not null && !extra(v)) return null;
            return v;
        }
        static bool IsWorkMode(string v)
            => string.Equals(v, "Remote", StringComparison.OrdinalIgnoreCase)
            || string.Equals(v, "Hybrid", StringComparison.OrdinalIgnoreCase)
            || string.Equals(v, "Onsite", StringComparison.OrdinalIgnoreCase);
        static bool IsJobType(string v)
            => new[] { "Full-time", "Part-time", "Permanent", "Contract", "Temporary", "Freelance", "Internship" }
                .Any(x => string.Equals(x, v, StringComparison.OrdinalIgnoreCase));

        // 票 152 R-152-5 评分 −0.1 修正：location 同列校验（删除后剩余 AI 字段中
        // 唯一既无逐字措辞又无校验覆盖的字段，与 company/role 同规则）。
        var company = draft.Company ?? V("company");
        var role = draft.Role ?? V("role");
        var location = draft.Location ?? V("location");
        var salary = draft.Salary ?? V("salary");
        var workMode = draft.WorkMode ?? V("workMode", IsWorkMode);
        var jobType = draft.JobType ?? V("jobType", IsJobType);

        // 票 152 R-152-4：摘要归规则摘录，AI 不再产摘要 —— draft 摘要即最终摘要。
        var jdSummary = draft.JdSummary;

        // 段落级字段:规则没解出来时用 AI 的（已校验）
        var companyDescription = draft.CompanyDescription ?? V("companyDescription");
        var requirements = draft.Requirements ?? V("requirements");
        var benefits = draft.Benefits ?? V("benefits");
        var workAuthorization = draft.WorkAuthorization ?? V("workAuthorization");

        // 关键词取并集 —— 规则命中的偏"技术名词",模型给的偏"岗位要求",两者互补；
        // AI 侧逐个校验，不通过的单个丢弃，不株连整组。
        string? filteredAiKeywords = null;
        var aiKeywords = S("matchKeywords");
        if (!string.IsNullOrWhiteSpace(aiKeywords))
        {
            var kept = aiKeywords.Split([',', '、', ';'], StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim())
                .Where(p => p.Length > 0 && normalizedMaterial.Contains(Normalize(p)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            filteredAiKeywords = kept.Count == 0 ? null : string.Join(", ", kept);
        }
        var keywords = MergeKeywords(draft.MatchKeywords, filteredAiKeywords);

        // 票 152 R-152-4：priority / deadline 不再由 AI 定 —— priority 无原文依据，
        // 回对话框默认值（调用方/对话框层处理），deadline 归规则 GuessDeadline。
        var priority = draft.Priority;
        var deadline = draft.Deadline;

        var conf = new Dictionary<string, int>(draft.Confidence);
        if (company is not null) conf["company"] = Math.Max(conf.GetValueOrDefault("company"), 90);
        if (role is not null) conf["role"] = Math.Max(conf.GetValueOrDefault("role"), 90);
        if (jobType is not null) conf["jobType"] = Math.Max(conf.GetValueOrDefault("jobType"), 85);
        if (companyDescription is not null) conf["companyDescription"] = Math.Max(conf.GetValueOrDefault("companyDescription"), 85);
        if (requirements is not null) conf["requirements"] = Math.Max(conf.GetValueOrDefault("requirements"), 85);
        if (benefits is not null) conf["benefits"] = Math.Max(conf.GetValueOrDefault("benefits"), 85);
        if (workAuthorization is not null) conf["workAuthorization"] = Math.Max(conf.GetValueOrDefault("workAuthorization"), 85);

        // 票 154 R-154-8：AI 补出的段落值物化为小节，使小节列表与固定字段永远一致。
        // 只物化 Requirements / Benefits（companyDescription 有独立面板，不物化）；
        // 规则已产出同字段值时 AI 值在上文已被丢弃（draft ?? AI），此处不追加重复节。
        var sections = draft.Sections is not null ? draft.Sections.ToList() : new List<JdSection>();
        if (draft.Requirements is null && requirements is not null)
            sections.Add(new JdSection("Requirements", JdSectionJson.NormalizeTitle("Requirements"),
                requirements, "auto", false));
        if (draft.Benefits is null && benefits is not null)
            sections.Add(new JdSection("Benefits", JdSectionJson.NormalizeTitle("Benefits"),
                benefits, "auto", false));

        return draft with
        {
            Company = company, Role = role, Location = location, Salary = salary,
            WorkMode = workMode, JobType = jobType, JdSummary = jdSummary, MatchKeywords = keywords,
            Priority = priority, Deadline = deadline, Confidence = conf,
            CompanyDescription = companyDescription, Requirements = requirements, Benefits = benefits,
            WorkAuthorization = workAuthorization,
            Sections = sections.Count == 0 ? draft.Sections : sections
        };
    }

    private static string? MergeKeywords(string? ruleBased, string? aiBased)
    {
        var set = new List<string>();
        void Add(string? src)
        {
            if (string.IsNullOrWhiteSpace(src)) return;
            foreach (var part in src.Split(new char[] { ',', '、', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var p = part.Trim();
                if (p.Length == 0) continue;
                if (!set.Any(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase))) set.Add(p);
            }
        }
        Add(ruleBased);
        Add(aiBased);
        return set.Count == 0 ? null : string.Join(", ", set.Take(16));
    }

    /// <summary>模型偶尔会裹一层 ```json 或前后加寒暄,这里把真正的 JSON 抠出来。</summary>
    private static string? ExtractJson(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = text.Trim();
        s = Regex.Replace(s, @"^```(?:json)?", string.Empty, RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"```$", string.Empty).Trim();

        var start = s.IndexOf('{');
        var end = s.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        return s[start..(end + 1)];
    }
}

// ============================================================================

internal static class InviteAiEnricher
{
    public static async Task<ParsedInviteDto?> EnrichAsync(IAiGatewayClient ai, string raw,
        ParsedInviteDto draft, CancellationToken ct)
    {
        var material = raw.Length > 8_000 ? raw[..8_000] : raw;

        var prompt = $$"""
            你是面试邀请信息提取器。从下面的邮件/消息中提取字段,只输出一个 JSON 对象,不要任何解释。

            字段(缺失就给 null,不要编造):
            {
              "company": "公司名称",
              "role": "职位名称",
              "roundNo": 轮次数字(第几轮,整数),
              "stage": "Screen | Technical | SystemDesign | Behavioral | Final",
              "scheduledAt": "面试时间,ISO 8601(如 2026-10-05T14:30:00),带时区偏移;无法确定时区就按 -04:00(多伦多夏令时)",
              "format": "Phone | Video | Onsite",
              "location": "地点或会议平台",
              "interviewer": "面试官姓名或团队"
            }

            内容(三短横之间):
            ---
            {{material}}
            ---
            """;

        var result = await ai.CompleteAsync("invite-parse", prompt,
            "你只输出 JSON,不要 markdown 代码块,不要解释。", 0.1, 800, ct);

        var json = ExtractJson(result.Text);
        if (json is null) return null;

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string? S(string name) => root.TryGetProperty(name, out var v)
            && v.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString()!.Trim() : null;

        int? N(string name) => root.TryGetProperty(name, out var v) switch
        {
            true when v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) => n,
            true when v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var n2) => n2,
            _ => null
        };

        var at = draft.ScheduledAt;
        var s = S("scheduledAt");
        if (at is null && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal, out var parsed))
            at = parsed;

        return draft with
        {
            Company = draft.Company ?? S("company"),
            Role = draft.Role ?? S("role"),
            RoundNo = draft.RoundNo ?? N("roundNo"),
            Stage = draft.Stage ?? S("stage"),
            ScheduledAt = at,
            Format = draft.Format ?? S("format"),
            Location = draft.Location ?? S("location"),
            Interviewer = draft.Interviewer ?? S("interviewer")
        };
    }

    private static string? ExtractJson(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = Regex.Replace(text.Trim(), @"^```(?:json)?", string.Empty, RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"```$", string.Empty).Trim();
        var start = s.IndexOf('{');
        var end = s.LastIndexOf('}');
        return start < 0 || end <= start ? null : s[start..(end + 1)];
    }
}
