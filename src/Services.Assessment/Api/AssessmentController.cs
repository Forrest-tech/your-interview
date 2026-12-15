using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using YourInterview.BuildingBlocks.Localization;
using YourInterview.BuildingBlocks.Security;
using YourInterview.BuildingBlocks.Web;
using YourInterview.Services.Assessment.Application;
using YourInterview.Services.Assessment.Domain;
using YourInterview.Services.Assessment.Infrastructure.Speech;
using YourInterview.SharedContracts.Ai;
using YourInterview.SharedContracts.Security;
using Msg = YourInterview.Services.Assessment.Localization.AssessmentMessages;

namespace YourInterview.Services.Assessment.Api;

/// <summary>
/// AI 实战模拟 API。
///
/// 流程:建会话 → AI 出题 → 我作答 → 评分 → 总评。
/// 每一步都是显式端点,而不是"一次调用跑完全程"——
/// 因为真实练习是交互式的(答一题就想看一题反馈),不是批处理。
/// </summary>
[ApiController]
[Route("api/assessment")]
[Authorize]
public sealed class AssessmentController(ISender sender, ICurrentUser currentUser,
    PronunciationAssessor assessor, SpeechSynthesizer synthesizer,
    ILogger<AssessmentController> logger) : ControllerBase
{
    private Guid Me => currentUser.UserId ?? Guid.Empty;

    // ---------------- 会话 ----------------

    [HttpGet("sessions")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockRead)]
    public async Task<IResult> List([FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        [FromQuery] string? status = null, [FromQuery] string? mode = null,
        CancellationToken ct = default)
    {
        var r = await sender.Send(new ListSessionsQuery(Me, page, pageSize, status, mode), ct);
        return r.IsSuccess ? Results.Ok(r.Value) : r.ToProblemDetails();
    }

    [HttpGet("sessions/{id:guid}")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockRead)]
    public async Task<IResult> Get(Guid id, CancellationToken ct)
    {
        var r = await sender.Send(new GetSessionQuery(id, Me), ct);
        return r.IsSuccess ? Results.Ok(r.Value) : r.ToProblemDetails();
    }

    [HttpPost("sessions")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockAnswer)]
    public async Task<IResult> Create([FromBody] CreateSessionBody body, CancellationToken ct)
    {
        // 票 63:mode 必须是 SessionMode 的合法枚举名(解析口径见 SessionModeParsing,
        // 有单测钉住)—— 解析失败回 400 字段级校验错误,不再静默回退 TopicDrill
        // (旧行为下前端误传 FullMock 时,用户选的「完整模拟」实际建成主题专项
        // 会话且无任何提示)。
        if (!SessionModeParsing.TryParse(body.Mode, out var mode))
            return Results.ValidationProblem(
                new Dictionary<string, string[]>
                {
                    ["Mode"] = [Msg.Get("assessment.session.invalidMode", body.Mode, SessionModeParsing.ValidNames)]
                },
                title: "Validation failure",
                statusCode: StatusCodes.Status400BadRequest);

        var r = await sender.Send(new CreateSessionCommand(Me, body.Title, mode, body.Topic,
            body.CompanyStyle, body.TargetQuestionCount, body.Language ?? "en", body.ApplicationId), ct);
        return r.IsSuccess
            ? Results.Created($"/api/assessment/sessions/{r.Value}", new { id = r.Value })
            : r.ToProblemDetails();
    }

    /// <summary>S24:会话的投递与生成时使用的上下文快照(前端"Based on"与上下文预览)。</summary>
    [HttpGet("sessions/{id:guid}/context")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockAnswer)]
    public async Task<IResult> GetContext(Guid id, CancellationToken ct)
    {
        var r = await sender.Send(new GetSessionContextQuery(id, Me), ct);
        return r.IsSuccess ? Results.Ok(r.Value) : r.ToProblemDetails();
    }

    [HttpDelete("sessions/{id:guid}")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockAnswer)]
    public async Task<IResult> Delete(Guid id, CancellationToken ct,
        [FromHeader(Name = "If-Match")] string? ifMatch = null)
    {
        var r = await sender.Send(new DeleteSessionCommand(id, Me, ConcurrencyPin.ParseIfMatch(ifMatch)), ct);
        return r.IsSuccess ? Results.NoContent() : r.ToProblemDetails();
    }

    /// <summary>结束练习并生成总评。</summary>
    [HttpPost("sessions/{id:guid}/complete")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockAnswer)]
    public async Task<IResult> Complete(Guid id, [FromBody] CompleteBody body, CancellationToken ct)
    {
        var r = await sender.Send(new CompleteSessionCommand(id, Me, body.OverallSummary,
            body.PriorityAction), ct);
        return r.IsSuccess ? Results.Ok(r.Value) : r.ToProblemDetails();
    }

    [HttpPost("sessions/{id:guid}/abandon")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockAnswer)]
    public async Task<IResult> Abandon(Guid id, CancellationToken ct)
    {
        var r = await sender.Send(new AbandonSessionCommand(id, Me), ct);
        return r.IsSuccess ? Results.NoContent() : r.ToProblemDetails();
    }

    // ---------------- 题目 ----------------

    /// <summary>AI 出题(一次可追加多道)。</summary>
    [HttpPost("sessions/{id:guid}/questions")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockManage)]
    public async Task<IResult> AddQuestions(Guid id, [FromBody] AddQuestionsBody body, CancellationToken ct)
    {
        var r = await sender.Send(new AddQuestionsCommand(id, Me, body.Questions), ct);
        return r.IsSuccess ? Results.Ok(new { ids = r.Value }) : r.ToProblemDetails();
    }

    /// <summary>票95:后端编排 AI 出题(幂等补差额;失败会话留 Draft 可重试)。</summary>
    [HttpPost("sessions/{id:guid}/generate")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockAnswer)]
    public async Task<IResult> Generate(Guid id, CancellationToken ct)
    {
        try
        {
            var r = await sender.Send(new GenerateQuestionsCommand(id, Me), ct);
            if (r.IsSuccess) return Results.Ok(new { questionCount = r.Value });
            if (r.Error.Code == "Mock.AiInvalidResponse")
                return AiProblem(502, "Mock.AiGenerationFailed", Msg.Get("assessment.mockAi.generationFailedTitle"), r.Error.Description);
            return r.ToProblemDetails();
        }
        catch (AiGatewayException ex) { return MapAiError(ex, scoring: false); }
    }

    /// <summary>票95:后端编排 AI 评分(答后调用;失败题停 Answered 可重试;已评分幂等)。</summary>
    [HttpPost("sessions/{id:guid}/questions/{questionId:guid}/score-ai")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockAnswer)]
    public async Task<IResult> ScoreAi(Guid id, Guid questionId, CancellationToken ct)
    {
        try
        {
            var r = await sender.Send(new ScoreQuestionWithAiCommand(id, questionId, Me), ct);
            if (r.IsSuccess) return Results.Ok(new { scored = true });
            if (r.Error.Code == "Mock.AiInvalidResponse")
                return AiProblem(502, "Mock.AiScoringFailed", Msg.Get("assessment.mockAi.scoringFailedTitle"), r.Error.Description);
            return r.ToProblemDetails();
        }
        catch (AiGatewayException ex) { return MapAiError(ex, scoring: true); }
    }

    // 票116 F-H2:按票47 定版脱敏 —— 对外 detail 用 MockAiFailure 固定文案,
    // 异常原文(含 AiGateway 连接细节)只进服务端日志,绝不下发。
    private IResult MapAiError(AiGatewayException ex, bool scoring)
    {
        logger.LogWarning(ex, "Mock AI 编排调用 AiGateway 失败(scoring={Scoring})", scoring);
        var p = MockAiFailure.For(ex, scoring);
        return AiProblem(p.StatusCode, p.Code, p.Title, p.Detail);
    }

    private static IResult AiProblem(int status, string code, string title, string? detail)
        => Results.Problem(title: title, detail: detail, statusCode: status,
            extensions: new Dictionary<string, object?> { ["code"] = code });

    /// <summary>作答:提交文本或音频。</summary>
    [HttpPost("sessions/{id:guid}/questions/{questionId:guid}/answer")]
    [Consumes("application/json")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockAnswer)]
    public async Task<IResult> Answer(Guid id, Guid questionId, [FromBody] AnswerBody body,
        CancellationToken ct)
    {
        var r = await sender.Send(new AnswerQuestionCommand(id, questionId, Me, body.AnswerText,
            body.AudioPath, body.DurationSeconds, body.TranscriptJson, body.Version), ct);
        return r.IsSuccess ? Results.NoContent() : r.ToProblemDetails();
    }

    /// <summary>
    /// 口述作答(S23):multipart/form-data 上传录音 + durationSeconds + version。
    /// 转写与规则评分在服务端用用户自己的 Speech key 完成;无密钥 409 speech.notConfigured。
    /// </summary>
    [HttpPost("sessions/{id:guid}/questions/{questionId:guid}/answer")]
    [Consumes("multipart/form-data")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockAnswer)]
    public async Task<IResult> AnswerVoice(Guid id, Guid questionId, IFormFile audio,
        [FromForm] double durationSeconds, [FromForm] uint? version, CancellationToken ct)
    {
        if (audio is null || audio.Length == 0)
            return AiProblem(400, "speech.audioMissing", Msg.Get("assessment.voice.audioMissingTitle"),
                Msg.Get("assessment.voice.audioMissing"));
        if (audio.Length > VoiceAnswerLimits.MaxAudioBytes)
            return AiProblem(413, "speech.tooLarge", Msg.Get("assessment.voice.tooLargeTitle"),
                Msg.Get("assessment.voice.tooLarge"));
        var contentType = VoiceAnswerLimits.NormalizeContentType(audio.ContentType);
        if (contentType is null)
            return AiProblem(415, "speech.unsupportedFormat", Msg.Get("assessment.voice.unsupportedFormatTitle"),
                Msg.Get("assessment.voice.unsupportedFormat"));
        if (!(durationSeconds > 0) || durationSeconds > VoiceAnswerLimits.MaxDurationSeconds)
            return AiProblem(422, "speech.tooLong", Msg.Get("assessment.voice.tooLongTitle"),
                Msg.Get("assessment.voice.tooLong",
                    VoiceAnswerLimits.MaxDurationSeconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture)));

        byte[] bytes;
        await using (var ms = new MemoryStream())
        {
            await audio.CopyToAsync(ms, ct);
            bytes = ms.ToArray();
        }

        try
        {
            var r = await sender.Send(new AnswerVoiceQuestionCommand(id, questionId, Me, bytes,
                contentType, durationSeconds, version), ct);
            if (r.IsSuccess) return Results.NoContent();
            return r.Error.Code switch
            {
                AnswerVoiceQuestionCommandHandler.NotConfiguredCode =>
                    AiProblem(409, AnswerVoiceQuestionCommandHandler.NotConfiguredCode, Msg.Get("assessment.voice.notConfiguredTitle"), r.Error.Description),
                AnswerVoiceQuestionCommandHandler.NoSpeechCode =>
                    AiProblem(422, AnswerVoiceQuestionCommandHandler.NoSpeechCode, Msg.Get("assessment.voice.noSpeechTitle"), r.Error.Description),
                _ => r.ToProblemDetails()
            };
        }
        catch (SpeechUpstreamException ex)
        {
            logger.LogWarning(ex, "口述作答转写/评估上游失败");
            return AiProblem(502, "speech.upstreamFailed", Msg.Get("assessment.voice.upstreamFailedTitle"),
                Msg.Get("assessment.voice.upstreamFailed"));
        }
        // 口述作答只向 AiGateway 取用户的 Speech 凭据:失败按语音服务口径报,不能说成「AI 出题失败」
        catch (AiGatewayException ex)
        {
            logger.LogWarning(ex, "口述作答取 Speech 凭据失败");
            return ex.IsConfigurationError
                ? AiProblem(409, AnswerVoiceQuestionCommandHandler.NotConfiguredCode,
                    Msg.Get("assessment.voice.notConfiguredTitle"), Msg.Get("assessment.voice.notConfigured"))
                : AiProblem(502, "speech.upstreamFailed", Msg.Get("assessment.voice.upstreamFailedTitle"),
                    Msg.Get("assessment.voice.upstreamFailed"));
        }
    }

    /// <summary>评分:写回六维分数 + 明细问题 + 推荐答案。</summary>
    [HttpPost("sessions/{id:guid}/questions/{questionId:guid}/score")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockManage)]
    public async Task<IResult> Score(Guid id, Guid questionId, [FromBody] ScoreBody body,
        CancellationToken ct)
    {
        var r = await sender.Send(new ScoreQuestionCommand(id, questionId, Me,
            body.Pronunciation, body.Fluency, body.SentenceIntegrity, body.Structure,
            body.TechnicalDepth, body.Relevance, body.Comment, body.RecommendedAnswer,
            body.BetterStructure, body.FillerWordsJson, body.Issues ?? [], body.Version), ct);
        return r.IsSuccess ? Results.NoContent() : r.ToProblemDetails();
    }

    [HttpPost("sessions/{id:guid}/questions/{questionId:guid}/skip")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockAnswer)]
    public async Task<IResult> Skip(Guid id, Guid questionId, [FromBody] SkipBody? body,
        CancellationToken ct)
    {
        var r = await sender.Send(new SkipQuestionCommand(id, questionId, Me, body?.Version), ct);
        return r.IsSuccess ? Results.NoContent() : r.ToProblemDetails();
    }

    // ---------------- 统计与联动 ----------------

    [HttpGet("stats")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockRead)]
    public async Task<IResult> Stats(CancellationToken ct)
    {
        var r = await sender.Send(new GetAssessmentStatsQuery(Me), ct);
        return r.IsSuccess ? Results.Ok(r.Value) : r.ToProblemDetails();
    }

    /// <summary>六维说明(雷达图轴定义 + 提升方法)。</summary>
    [HttpGet("dimensions")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockRead)]
    public async Task<IResult> Dimensions(CancellationToken ct)
    {
        var r = await sender.Send(new GetDimensionsQuery(), ct);
        return r.IsSuccess ? Results.Ok(r.Value) : r.ToProblemDetails();
    }

    /// <summary>根据历史短板推荐下一次该练什么。</summary>
    [HttpGet("suggest")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockRead)]
    public async Task<IResult> Suggest([FromQuery] int questionCount = 5, [FromQuery] string? lang = null, CancellationToken ct = default)
    {
        // S29:显式 ?lang= 仍优先(兼容旧前端);缺省时跟随 Accept-Language(此前缺省为 zh)。
        var effectiveLang = lang ?? (RequestLanguage.Value == "zh-CN" ? "zh" : RequestLanguage.Value);
        var r = await sender.Send(new SuggestSessionCommand(Me, questionCount, effectiveLang), ct);
        return r.IsSuccess ? Results.Ok(r.Value) : r.ToProblemDetails();
    }

    // ---------------- 发音评估(跟读练习) ----------------

    /// <summary>
    /// 对一段跟读录音做 Azure 发音评估。
    ///
    /// 音频怎么传:前端用 Web Audio API 把录音解成 Float32 PCM,
    /// 以 JSON 数组(或 base64)发过来,服务端这边重采样 + 装 WAV 头。
    /// 这样服务端不需要 ffmpeg —— 少一个系统依赖,部署面更小。
    ///
    /// key 只在服务端;浏览器拿不到,也就无法被滥用。
    /// </summary>
    [HttpPost("pronunciation/assess")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockAnswer)]
    public async Task<IResult> AssessPronunciation([FromBody] AssessPronunciationBody body,
        CancellationToken ct)
    {
        if (!await assessor.IsAvailableAsync(Me, ct))
            return Results.Problem(
                title: Msg.Get("assessment.speech.notConfiguredTitle"),
                detail: Msg.Get("assessment.pronunciation.notConfigured"),
                statusCode: StatusCodes.Status503ServiceUnavailable);

        // ★ 第四十九轮修复:此处原先只检查 Samples,导致 WavBase64 分支永远不可达
        //   (走 WavBase64 时 Samples 必为 null → 直接 400「音频为空」)。
        //   现在两种来源**任一有值**即可通过,与上面 DTO 注释里的「二选一」契约一致。
        var hasSamples = body.Samples is { Length: > 0 };
        var hasWavBase64 = !string.IsNullOrWhiteSpace(body.WavBase64);

        if (!hasSamples && !hasWavBase64)
            return Results.Problem(title: Msg.Get("assessment.pronunciation.audioEmptyTitle"),
                detail: Msg.Get("assessment.pronunciation.audioEmpty"),
                statusCode: StatusCodes.Status400BadRequest);

        // 前端已解码成 Float32 PCM,这里装成 16k 单声道 WAV
        var wav = hasWavBase64
            ? Convert.FromBase64String(body.WavBase64!)
            : PcmWav.FromFloat32(body.Samples!, body.SampleRate ?? 48000);

        if (!PcmWav.IsWav(wav))
            return Results.Problem(title: Msg.Get("assessment.pronunciation.audioFormatTitle"),
                detail: Msg.Get("assessment.pronunciation.audioFormat"),
                statusCode: StatusCodes.Status400BadRequest);

        try
        {
            // 传当前用户 id —— 让评估器解析"这个用户在设置页保存的 key"
            var result = await assessor.AssessAsync(wav, body.ReferenceText ?? string.Empty,
                body.Language ?? "en-US", ct, Me);

            // ★ 第三十四轮(Forrest:"给我准确的消耗了多少"):
            //   Azure 发音评估的真实计费单位是**音频时长**(按小时计价),不是 token。
            //   这个秒数从我们自己装的 WAV 头精确算出(字节率 × data 长度),
            //   不依赖 Azure 回报 —— 所以是精确值,不会因版本差异而缺失。
            //   拿不到就返回 null,不编造。
            var audioSeconds = PcmWav.DurationSeconds(wav);

            // 回传时把拿不到的维度如实置 null —— 不编造分数
            return Results.Ok(new
            {
                pronScore = result.PronScore,
                accuracyScore = result.AccuracyScore,
                fluencyScore = result.FluencyScore,
                completenessScore = result.CompletenessScore,
                prosodyScore = result.ProsodyScore,
                recognized = result.RecognizedText,
                words = result.Words.Select(w => new
                {
                    word = w.Word,
                    accuracy = w.Accuracy,
                    errorType = w.ErrorType,
                    offsetMs = w.OffsetMs,
                    durationMs = w.DurationMs
                }),
                // 计费口径:本次送评的音频时长(秒)。精确值。
                billedSeconds = audioSeconds,
                billedBytes = wav.Length,
                simulated = false
            });
        }
        catch (AzureAuthException ex)
        {
            // ⚠️ 与 /tts、/speech/test 同理:Azure 凭据错误是上游网关类错误,
            // 用 502 而不是 401(401 会被前端理解为"会话过期"→ 刷新/登出)。
            // 此处必须显式捕获:AzureAuthException 继承自 Exception 而非
            // InvalidOperationException,不捕获会漏到全局处理器变成 500。
            // ★ 票117:detail 改 SpeechAiFailure 固定脱敏文案 —— AzureAuthException
            // 消息拼有 Azure 上游响应 body,原文只进服务端日志(票47/116 定版)。
            logger.LogWarning(ex, "发音评估被 Azure 拒绝凭据");
            var p = SpeechAiFailure.For(SpeechAiFailure.Kind.InvalidCredential);
            return Results.Problem(title: p.Title, detail: p.Detail,
                statusCode: StatusCodes.Status502BadGateway);
        }
        catch (InvalidOperationException ex)
        {
            // ★ 票117:同上脱敏 —— 此链消息含重试聚合嵌的底层异常原文(last.Message)。
            logger.LogWarning(ex, "发音评估失败");
            var p = SpeechAiFailure.For(SpeechAiFailure.Kind.Pronunciation);
            return Results.Problem(title: p.Title, detail: p.Detail,
                statusCode: StatusCodes.Status502BadGateway);
        }
    }
    // ============================================================
    // /practice 页的持久化端点(2026-09-15 第十七轮)
    //
    // 设计口径:
    //   · materials / recordings 全部**按当前用户隔离**(RequireUserId),
    //     练习内容是最私人的数据,不能串号。
    //   · 树用"整树读写"而不是细粒度增删改 —— 见 SaveMaterialTreeCommand 注释。
    //   · 评分结果落库 = 同一段音频不重复消耗 Azure 额度(需求第 4 条)。
    // ============================================================

    // ---------- 素材树 ----------

    /// <summary>取我的整棵素材树。★ 票111 段2:包对象 { treeVersion, nodes }(乙案裁定传输形态)。</summary>
    [HttpGet("materials")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockRead)]
    public async Task<IResult> GetMaterials(CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var tree = await sender.Send(new GetMaterialTreeQuery(userId), ct);
        return Results.Ok(new { treeVersion = tree.TreeVersion, nodes = tree.Nodes });
    }

    /// <summary>
    /// 整树覆盖保存(新建/改名/改正文/拖拽排序/删除 全部走这一个端点)。
    /// 原子操作:要么全生效,要么什么都没变。
    /// </summary>
    [HttpPut("materials")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockManage)]
    public async Task<IResult> SaveMaterials([FromBody] SaveTreeBody body, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var result = await sender.Send(new SaveMaterialTreeCommand(userId, body.Nodes ?? [], body.Force, body.TreeVersion), ct);
        if (result.IsSuccess)
            return Results.Ok(new { saved = result.Value.Saved, treeVersion = result.Value.TreeVersion });
        // ★ 票111 段2:409 响应体附当前 treeVersion,供前端刷新对齐(裁定要求)。
        if (result.Error.Code == "concurrency_conflict")
        {
            var current = await sender.Send(new GetMaterialTreeQuery(userId), ct);
            return Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Concurrency conflict",
                detail: result.Error.Description,
                extensions: new Dictionary<string, object?>
                {
                    ["code"] = "concurrency_conflict",
                    ["treeVersion"] = current.TreeVersion
                });
        }
        return result.ToProblemDetails();
    }

    /// <summary>
    /// ★ 第四十三轮(Forrest):单独设置某素材的标记色 —— 点一下颜色立即落库,
    ///   不走整树 PUT(避免连带触发防误删熔断/软删对比)。
    ///   color: none/orange/red/green;none = 清除标记。
    /// </summary>
    public sealed record SetMarkBody(string? Color);

    [HttpPatch("materials/{materialId:guid}/mark")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockManage)]
    public async Task<IResult> SetMaterialMark(Guid materialId, [FromBody] SetMarkBody body, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var result = await sender.Send(new SetMaterialMarkCommand(userId, materialId, body.Color), ct);
        return result.IsSuccess ? Results.Ok(new { saved = true })
                                : result.ToProblemDetails();
    }

    // ---------- 素材回收站(★ 票124) ----------
    // 事故背景:整树覆盖保存会把「未出现在提交树里的存量节点」一律软删,
    // 而应用内没有任何列出/恢复已删素材的入口 —— 用户只能求助并靠一条
    // 经批准的 UPDATE 才恢复(135 条素材)。本组端点补这个缺口。
    //
    // 路由不冲突性:materials/{materialId:guid} 系列带 guid 约束,
    // 字面量 trash 不会被 guid 路由吞掉;trash/restore-all 与
    // {materialId:guid}/restore 形状不同,无歧义。

    /// <summary>
    /// 我的回收站清单(顶层已删节点)。
    /// </summary>
    /// <remarks>
    /// 裸数组返回(同 GET categories/recordings 的风格)。
    /// 清单单位 = 顶层已删节点;已删文件夹内部的已删子项不单独列。
    /// </remarks>
    [HttpGet("materials/trash")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockRead)]
    public async Task<IResult> GetMaterialTrash(CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var items = await sender.Send(new GetMaterialTrashQuery(userId), ct);
        return Results.Ok(items);
    }

    /// <summary>
    /// 恢复某个已删素材(含已删祖先链 + 全部已删后代)。
    /// </summary>
    /// <remarks>
    /// 响应回**整树包** { restored, treeVersion, nodes } —— 不只回版本号。
    /// 理由(规格 §6 契约 C1):只回版本号不回节点,会让「版本已对齐、payload
    /// 缺恢复项」的下一次整树保存畅通无阻地把它再删掉(碎纸机)。
    /// </remarks>
    [HttpPost("materials/{materialId:guid}/restore")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockManage)]
    public async Task<IResult> RestoreMaterial(Guid materialId, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var result = await sender.Send(new RestoreMaterialCommand(userId, materialId), ct);
        return result.IsSuccess
            ? Results.Ok(new
            {
                restored = result.Value.Restored,
                treeVersion = result.Value.TreeVersion,
                nodes = result.Value.Nodes
            })
            : result.ToProblemDetails();
    }

    /// <summary>
    /// 恢复我的全部已删素材(应对整树误删事故的一键兜底)。
    /// </summary>
    /// <remarks>
    /// 无已删行时 restored=0 且照常回当前树包(幂等,不报错)。
    /// </remarks>
    [HttpPost("materials/trash/restore-all")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockManage)]
    public async Task<IResult> RestoreAllMaterials(CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var result = await sender.Send(new RestoreAllMaterialsCommand(userId), ct);
        return result.IsSuccess
            ? Results.Ok(new
            {
                restored = result.Value.Restored,
                treeVersion = result.Value.TreeVersion,
                nodes = result.Value.Nodes
            })
            : result.ToProblemDetails();
    }

    // ---------- 练习类别(★ 2026-09-25 Forrest) ----------
    // 素材树上方的「练习类别」下拉 + 配置弹窗的数据源。
    // GET 用 MockRead(与读树同权),写操作用 MockManage(与改树同权)。

    /// <summary>我的类别列表(升序)。首次调用播种默认类别(工作面试/生活英语)。</summary>
    [HttpGet("categories")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockRead)]
    public async Task<IResult> GetCategories(CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var list = await sender.Send(new ListCategoriesQuery(userId), ct);
        return Results.Ok(list);
    }

    public sealed record CreateCategoryBody(string Name);

    [HttpPost("categories")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockManage)]
    public async Task<IResult> CreateCategory([FromBody] CreateCategoryBody body, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var result = await sender.Send(new CreateCategoryCommand(userId, body.Name), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblemDetails();
    }

    public sealed record RenameCategoryBody(string Name);

    [HttpPut("categories/{categoryId:guid}")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockManage)]
    public async Task<IResult> RenameCategory(Guid categoryId, [FromBody] RenameCategoryBody body, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var result = await sender.Send(new RenameCategoryCommand(userId, categoryId, body.Name), ct);
        return result.IsSuccess ? Results.Ok(new { saved = true }) : result.ToProblemDetails();
    }

    /// <summary>按数组顺序整体重排(类别管理弹窗拖拽排序用)。</summary>
    public sealed record ReorderCategoriesBody(IReadOnlyList<Guid> OrderedIds);

    [HttpPut("categories/reorder")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockManage)]
    public async Task<IResult> ReorderCategories([FromBody] ReorderCategoriesBody body, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var result = await sender.Send(new ReorderCategoriesCommand(userId, body.OrderedIds ?? []), ct);
        return result.IsSuccess ? Results.Ok(new { saved = true }) : result.ToProblemDetails();
    }

    /// <summary>设置/取消类别的数据源链接(如 "techstack")。null = 取消链接。</summary>
    public sealed record SetCategoryLinkBody(string? LinkedSource);

    [HttpPut("categories/{categoryId:guid}/link")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockManage)]
    public async Task<IResult> SetCategoryLink(Guid categoryId, [FromBody] SetCategoryLinkBody body, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var result = await sender.Send(new SetCategoryLinkCommand(userId, categoryId, body.LinkedSource), ct);
        return result.IsSuccess ? Results.Ok(new { saved = true }) : result.ToProblemDetails();
    }

    /// <summary>删除类别;素材由数据库 SetNull 自动回"未分类",数据零丢失。</summary>
    [HttpDelete("categories/{categoryId:guid}")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockAnswer)]
    public async Task<IResult> DeleteCategory(Guid categoryId, CancellationToken ct,
        [FromHeader(Name = "If-Match")] string? ifMatch = null)
    {
        var userId = currentUser.RequireUserId();
        var result = await sender.Send(new DeleteCategoryCommand(userId, categoryId, ConcurrencyPin.ParseIfMatch(ifMatch)), ct);
        return result.IsSuccess ? Results.Ok(new { deleted = true }) : result.ToProblemDetails();
    }

    // ---------- 录音 ----------

    /// <summary>某素材下的录音列表(含已缓存的评分)。</summary>
    [HttpGet("materials/{materialId:guid}/recordings")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockRead)]
    public async Task<IResult> ListRecordings(Guid materialId, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var list = await sender.Send(new ListRecordingsQuery(userId, materialId), ct);
        return Results.Ok(list);
    }

    /// <summary>
    /// ★ 第三十九轮:列出**当前用户的全部录音**(不按素材过滤)。
    ///   用途:数据安全兼底 —— 即使某个素材被删/ID 变动导致前端按
    ///   materialId 查不到,用户的录音也不会"凭空消失"。
    ///   前端可用它做"孤儿录音"发现与恢复。
    /// </summary>
    [HttpGet("recordings")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockRead)]
    public async Task<IResult> ListAllRecordings(CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var list = await sender.Send(new ListAllRecordingsQuery(userId), ct);
        return Results.Ok(list);
    }

    /// <summary>
    /// 上传一次录音(音频 + 元数据一步到位)。
    /// multipart/form-data:file=音频,durationSeconds/contentType 作表单字段。
    /// ★ 票258 S1:可选字段 isShadow(缺省 false)——跟读混音上传传 true,普通上传不传。
    /// ★ 票269:可选字段 isSentence(缺省 false) + sentenceText——一句话上传传，普通上传不传。
    /// </summary>
    [HttpPost("materials/{materialId:guid}/recordings")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockAnswer)]
    [RequestSizeLimit(26 * 1024 * 1024)]
    public async Task<IResult> SaveRecording(Guid materialId,
        [FromForm] double durationSeconds, [FromForm] string? contentType,
        [FromForm] string? language, IFormFile file, [FromForm] bool? isShadow,
        [FromForm] bool? isSentence, [FromForm] string? sentenceText, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        if (file is null || file.Length == 0)
            return Results.Problem(title: Msg.Get("assessment.recording.noAudioTitle"),
                detail: Msg.Get("assessment.recording.noAudio"),
                statusCode: StatusCodes.Status400BadRequest);

        await using var stream = file.OpenReadStream();
        var result = await sender.Send(new SaveRecordingCommand(userId, materialId, file.FileName,
            contentType ?? file.ContentType, durationSeconds, language ?? "en-US", stream,
            isShadow ?? false, isSentence ?? false, sentenceText), ct);

        return result.IsSuccess
            ? Results.Created($"/api/assessment/recordings/{result.Value.Id}", result.Value)
            : result.ToProblemDetails();
    }

    /// <summary>
    /// 票260 S3：创建跟读-only 行（两步创建的第一步，纯元数据，无文件）。
    /// P29b 修订后非 1x 行上服务端的唯一合法入口；普通上传流程一字不动
    /// （POST materials/{id}/recordings 仍要求 file 非空，单传人声 blob 仍被禁止）。
    /// JSON: durationSeconds（§5 联合时长，客户端算、服务端如实存）、
    /// takeRate（有限 double，(0, 2]，超出 → 400）、laneShiftSec（有限 double）。
    /// 返回新 GUID，行状态 = 未完成（无人声轨、无混音）；第二步经
    /// POST recordings/{id}/voice-track 传人声轨，成功后行 = 完整跟读行。
    /// </summary>
    [HttpPost("materials/{materialId:guid}/shadow-rows")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockAnswer)]
    public async Task<IResult> CreateShadowRow(Guid materialId,
        [FromBody] CreateShadowRowBody body, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var result = await sender.Send(new CreateShadowRowCommand(userId, materialId,
            body.DurationSeconds, body.TakeRate, body.LaneShiftSec), ct);
        return result.IsSuccess
            ? Results.Created($"/api/assessment/recordings/{result.Value.Id}", result.Value)
            : result.ToProblemDetails();
    }

    /// <summary>回放:取录音音频流。前端 &lt;audio src&gt; 直接指向这里。</summary>
    [HttpGet("recordings/{id:guid}/audio")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockRead)]
    public async Task<IResult> GetRecordingAudio(Guid id, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var result = await sender.Send(new GetRecordingAudioQuery(userId, id), ct);
        if (!result.IsSuccess) return result.ToProblemDetails();

        var (stream, contentType, fileName) = result.Value;
        // enableRangeProcessing:让浏览器音频控件能拖动进度条(否则只能从头播)
        return Results.File(stream, contentType, fileName, enableRangeProcessing: true);
    }

    /// <summary>删除一条录音(元数据软删 + 尽力删文件)。</summary>
    [HttpDelete("recordings/{id:guid}")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockAnswer)]
    public async Task<IResult> DeleteRecording(Guid id, CancellationToken ct,
        [FromHeader(Name = "If-Match")] string? ifMatch = null)
    {
        var userId = currentUser.RequireUserId();
        var result = await sender.Send(new DeleteRecordingCommand(userId, id, ConcurrencyPin.ParseIfMatch(ifMatch)), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblemDetails();
    }

    /// <summary>
    /// 票 259(S3-S2)：上传/覆盖一条录音的人声轨（跟读跨设备：人声跟人走）。
    /// 行归属口径与混音读/删一致：非本人行 = 404。重传整体覆盖（最后写入胜出）。
    /// </summary>
    [HttpPost("recordings/{id:guid}/voice-track")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockAnswer)]
    [RequestSizeLimit(26 * 1024 * 1024)]
    public async Task<IResult> UploadVoiceTrack(Guid id,
        [FromForm] double? takeRate, [FromForm] double? laneShiftSec,
        IFormFile file, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        if (file is null || file.Length == 0)
            return Results.Problem(title: Msg.Get("assessment.recording.noAudioTitle"),
                detail: Msg.Get("assessment.recording.noAudio"),
                statusCode: StatusCodes.Status400BadRequest);

        await using var stream = file.OpenReadStream();
        var result = await sender.Send(new UploadVoiceTrackCommand(userId, id, file.FileName,
            file.ContentType, stream, takeRate, laneShiftSec), ct);

        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblemDetails();
    }

    /// <summary>
    /// 票 259(S3-S2)：取一条录音的人声轨（另一设备打开时取回人声）。
    /// 无人声轨 → 404，调用方回落 S1 降级态（本设备无此人声道），绝不 500。
    /// </summary>
    [HttpGet("recordings/{id:guid}/voice-track")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockRead)]
    public async Task<IResult> GetVoiceTrack(Guid id, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var result = await sender.Send(new GetVoiceTrackQuery(userId, id), ct);
        if (!result.IsSuccess) return result.ToProblemDetails();

        var (stream, contentType, fileName) = result.Value;
        // 与混音回放一致：enableRangeProcessing 让浏览器音频控件能拖动进度条。
        return Results.File(stream, contentType, fileName, enableRangeProcessing: true);
    }

    /// <summary>
    /// 取已缓存的评分 —— **不调 Azure**。
    /// 前端打开录音列表时先打这个:命中就不必再花额度重评。
    /// </summary>
    [HttpGet("recordings/{id:guid}/score")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockRead)]
    public async Task<IResult> GetRecordingScore(Guid id, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var result = await sender.Send(new GetRecordingScoreQuery(userId, id), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblemDetails();
    }

    /// <summary>
    /// 保存评分结果(需求第 4 条:评分入库,避免重复评分)。
    ///
    /// ⚠️ 这里**不调 Azure** —— 分数是前端已经算好的,本端点只负责落库。
    ///    这样"评分"与"存分"两件事解耦:网络抖动时不会重复花额度。
    /// </summary>
    [HttpPost("recordings/{id:guid}/score")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockAnswer)]
    public async Task<IResult> SaveRecordingScore(Guid id, [FromBody] RecordingScoreBody body,
        CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var result = await sender.Send(new SaveRecordingScoreCommand(
            userId, id, body.PronScore, body.AccuracyScore, body.FluencyScore,
            body.CompletenessScore, body.ProsodyScore, body.RecognizedText ?? string.Empty,
            body.Words is null ? null : System.Text.Json.JsonSerializer.Serialize(body.Words),
            body.AzureRegion ?? "canadacentral", body.ReferenceText ?? string.Empty,
            // ★ 第三十四轮:计费口径由前端回传(它刚从 /pronunciation/assess
            //   的响应里拿到 billedSeconds/billedBytes)——
            //   这样读库路径也能显示"当时花了多少",信息不残缺。
            body.BilledSeconds, body.BilledBytes, body.Version), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblemDetails();
    }

    // ---------- Azure Speech 设置:已迁入 AiGateway(module-review 2026-12 · S03) ----------
    // 保留一个版本的 410 回执(ProblemDetails code = moved),前端改调 /api/ai/speech/*。下一版本删除。

    [HttpGet("speech/settings")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockRead)]
    public IResult GetSpeechSettings() => SpeechSettingsMoved();

    [HttpPut("speech/settings")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.SettingsWrite)]
    public IResult SaveSpeechSettings() => SpeechSettingsMoved();

    [HttpPost("speech/test-credential")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.SettingsWrite)]
    public IResult TestSpeechCredential() => SpeechSettingsMoved();

    private static IResult SpeechSettingsMoved() => Results.Problem(
        title: Msg.Get("assessment.speech.movedTitle"),
        detail: Msg.Get("assessment.speech.moved"),
        statusCode: StatusCodes.Status410Gone,
        extensions: new Dictionary<string, object?> { ["code"] = "moved" });


    /// <summary>
    /// 真连通性测试 —— 拿当前 key 去 Azure 走一次最小请求。
    ///
    /// 为什么要真测:只校验"字符串非空"毫无意义,用户填错区域或密钥时
    /// 界面会说"保存成功",等到练习时才炸 —— 那是骗人。
    /// 这里失败就如实报 401/403 与区域不匹配,绝不做假成功。
    /// </summary>
    [HttpPost("speech/test")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockManage)]
    public async Task<IResult> TestSpeech(CancellationToken ct)
    {
        if (!await assessor.IsAvailableAsync(Me, ct))
            return Results.Problem(title: Msg.Get("assessment.speech.notConfiguredTitle"),
                detail: Msg.Get("assessment.speech.testNotConfigured"),
                statusCode: StatusCodes.Status503ServiceUnavailable);

        try
        {
            var ok = await assessor.PingAsync(ct, Me);
            return ok
                ? Results.Ok(new { ok = true, message = Msg.Get("assessment.speech.testOk") })
                : Results.Problem(title: Msg.Get("assessment.speech.connectionFailedTitle"),
                    detail: Msg.Get("assessment.speech.unexpectedResponse"),
                    statusCode: StatusCodes.Status502BadGateway);
        }
        catch (AzureAuthException ex)
        {
            // ⚠️ 不能用 401 表示"Azure 密钥/区域错误"!
            // 401 在任何"需要鉴权"的 API 里都意味着"你的**访问令牌**无效,请重新登录"。
            // 前端拦截器据此自动刷新会话;这是**领域错误**不是**会话错误**,
            // 用它冒充 401 会让用户点一次示范朗读就被弹回登录页(2026-09-16 真实踩坑),
            // 更糟的是会触发刷新令牌轮转/复用检测,把整个会话搞废。
            //
            // 语义上这是"上游 Azure 拒绝了**我们自己**的凭据" —— 服务器对下游的
            // 网关错误,所以用 502 Bad Gateway。前端据 status 给出可操作提示。
            // 真正需要重新登录的情况由框架的 [Authorize] 中间件以 401 返回,
            // 与业务代码无关,两者从此不再混淆。
            // ★ 票117:detail 改固定脱敏文案,Azure 原文只进日志(同 pronunciation/assess)。
            logger.LogWarning(ex, "语音连通性测试被 Azure 拒绝凭据");
            var p = SpeechAiFailure.For(SpeechAiFailure.Kind.InvalidCredential);
            return Results.Problem(title: p.Title, detail: p.Detail,
                statusCode: StatusCodes.Status502BadGateway);
        }
    }

    // ---------- 示范朗读(Azure 神经语音合成) ----------

    /// <summary>
    /// 合成示范朗读音频(**带本地缓存** —— 2026-09-16 第三十一轮)。
    ///
    /// Forrest 需求第 3 条:
    ///   · 文本没改 → 直接回放上次合成的 MP3,**不再消耗 Azure TTS 额度**;
    ///   · 文本(或音色/倍速)变了 → 重新合成,并把新音频存下来;
    ///   · 需要强制重合成时传 force=true。
    ///
    /// 缓存键 = SHA-256(归一化文本 + 音色 + 倍速 + 语言),
    /// 音频落文件系统,库里只存路径 —— 与录音同一套存储约定。
    ///
    /// ⚠️ 没配 key 时返回 503 并说明原因,前端据此**如实**回退到浏览器语音,
    ///    并告知用户"Azure 不可用",绝不静默冒充。
    /// </summary>
    [HttpPost("tts")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.MockAnswer)]
    public async Task<IResult> Synthesize([FromBody] TtsBody body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body.Text))
            return Results.Problem(title: Msg.Get("assessment.tts.textEmptyTitle"),
                detail: Msg.Get("assessment.tts.textEmpty"),
                statusCode: StatusCodes.Status400BadRequest);

        try
        {
            var r = await sender.Send(new GetOrCreateTtsCommand(
                Me, body.Text, body.Voice, body.Speed, body.Language ?? "en-US", body.Force), ct);

            if (!r.IsSuccess)
            {
                // "未配 key"是**环境尚未就绪**(503),不是上游拒绝凭据(502)
                var code = r.Error?.Code ?? string.Empty;
                if (code == "Tts.NotConfigured")
                    return Results.Problem(title: Msg.Get("assessment.speech.notConfiguredTitle"),
                        detail: r.Error?.Description, statusCode: StatusCodes.Status503ServiceUnavailable);
                return r.ToProblemDetails();
            }

            var audio = r.Value;
            // 返回音频流而不是 base64 —— 前端直接 new Audio(objectURL) 播,省一次解码。
            //
            // ★ 第三十四轮(Forrest:"给我准确的消耗了多少"):
            //   额度信息通过响应头下发 —— 这是**精确可考**的数字,不是估算:
            //     X-Tts-Cache       : hit | miss        来源(是否调了 Azure)
            //     X-Tts-Chars       : 本次实际计费字符数(hit 时为 0)
            //     X-Tts-Chars-Full  : 这段文本的完整字符数(即使命中也有值)
            //     X-Tts-Voice       : 实际使用的音色(未指定则服务端默认)
            //     X-Tts-Bytes       : 音频字节数(便于核对)
            //   ⚠️ 别把它写成"token" —— Azure 语音不以 token 计费,
            //      真实计费单位是合成字符数。报个假 token 数比不报更坏。
            //   ⚠️ 新增的头**必须**加进 Access-Control-Expose-Headers,
            //      否则前端跨域读不到且**不报错**(静默变 null)。
            Response.Headers["X-Tts-Cache"] = audio.FromCache ? "hit" : "miss";
            Response.Headers["X-Tts-Chars"] = audio.BilledChars.ToString();
            Response.Headers["X-Tts-Chars-Full"] = GetOrCreateTtsCommandHandler
                .BilledChars(body.Text).ToString();
            Response.Headers["X-Tts-Voice"] = audio.Voice;
            Response.Headers["X-Tts-Bytes"] = audio.AudioBytes.ToString();
            Response.Headers["Access-Control-Expose-Headers"] =
                "X-Tts-Cache, X-Tts-Chars, X-Tts-Chars-Full, X-Tts-Voice, X-Tts-Bytes";
            return Results.File(audio.Audio, audio.ContentType, $"tts-{Guid.NewGuid():N}.mp3");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("未配置"))
        {
            // S29:异常原文(中文内部消息)不下发,detail 换成按请求语言的固定文案。
            return Results.Problem(title: Msg.Get("assessment.speech.notConfiguredTitle"),
                detail: Msg.Get("assessment.tts.notConfigured"),
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        catch (AzureAuthException ex)
        {
            // ⚠️ 同 TestSpeech:Azure 凭据错误绝不能用 401 —— 那会让前端拦截器
            // 误以为"会话过期"并触发刷新/登出。这是上游服务拒绝我们凭据的
            // 网关类错误,用 502;真正的会话失效由 [Authorize] 返回 401。
            // ★ 票117:detail 改固定脱敏文案,Azure 原文(消息含上游 body)只进日志。
            logger.LogWarning(ex, "语音合成被 Azure 拒绝凭据");
            var p = SpeechAiFailure.For(SpeechAiFailure.Kind.InvalidCredential);
            return Results.Problem(title: p.Title, detail: p.Detail,
                statusCode: StatusCodes.Status502BadGateway);
        }
        catch (InvalidOperationException ex)
        {
            // ★ 票117:同上脱敏 —— 合成链消息嵌 Azure 非成功状态的响应 body。
            logger.LogWarning(ex, "语音合成失败");
            var p = SpeechAiFailure.For(SpeechAiFailure.Kind.Synthesis);
            return Results.Problem(title: p.Title, detail: p.Detail,
                statusCode: StatusCodes.Status502BadGateway);
        }
    }
    // ==================== LLM 设置:已于 M2.3 收敛到 AiGateway ====================
    // api/assessment/ai/* 五个端点连同处理器/实体/KeyProvider 一并移除:
    //   凭据只存一处(aigateway.ai_settings),换 key 只改一个地方;
    //   用户在设置页保存的 key 与 Jobs 求职信生成(AiGatewayClient)读的是同一份 ——
    //   收敛之前是"界面存 Assessment、生成走 AiGateway"的割裂态,存了也不生效。
    // 历史数据(assessment.ai_settings)由 RemoveAiSettings 迁移自动搬走后删表。
    // 前端已改调 /api/ai/*(网关 YARP 直通 aigateway 集群)。

    // ---------- 本机录音存储目录(★ 2026-09-27 Forrest:"我的账户"里可自选) ----------

    /// <summary>
    /// 当前存储目录状态:用户选了哪、实际写到哪、能不能写、已有多少文件。
    /// ⚠️ 与实际落盘走同一套判定 —— 界面状态与磁盘真实位置不允许分叉。
    /// </summary>
    [HttpGet("storage/settings")]
    [Authorize]   // 只要求登录:这是**我自己**的存储偏好,按 UserId 隔离,与"管理题库"无关
    public async Task<IResult> GetStorageSettings(CancellationToken ct)
    {
        var status = await sender.Send(new GetStorageSettingQuery(currentUser.RequireUserId()), ct);
        return Results.Ok(status);
    }

    /// <summary>
    /// 保存自选目录。路径当前不可用(容器里还没挂载)也允许保存,
    /// 只是状态如实标为 CustomPendingMount —— 否则用户永远走不完"改设置 + 改挂载"两步。
    /// </summary>
    [HttpPut("storage/settings")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.SettingsWrite)]
    public async Task<IResult> SaveStorageSettings([FromBody] StorageSettingsBody body, CancellationToken ct)
    {
        var r = await sender.Send(
            new SaveStorageSettingCommand(currentUser.RequireUserId(), body.RootPath, body.Version), ct);
        return r.IsSuccess ? Results.Ok(r.Value) : r.ToProblemDetails();
    }

    /// <summary>把已有录音搬到自选目录(相对路径不变,所以不需要改任何数据库记录)。</summary>
    [HttpPost("storage/migrate")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.SettingsWrite)]
    public async Task<IResult> MigrateStorage(CancellationToken ct)
    {
        var r = await sender.Send(new MigrateStorageCommand(currentUser.RequireUserId()), ct);
        return r.IsSuccess ? Results.Ok(r.Value) : r.ToProblemDetails();
    }


}

// ---------------- 请求体 ----------------

public sealed record CreateSessionBody(string Title, string Mode, string? Topic,
    string? CompanyStyle, int TargetQuestionCount = 5, string? Language = null, Guid? ApplicationId = null);

/// <summary>票260 S3：跟读-only 行创建体（两步创建的第一步）。</summary>
public sealed record CreateShadowRowBody(double DurationSeconds, double TakeRate, double LaneShiftSec);

public sealed record CompleteBody(string? OverallSummary, string? PriorityAction);

public sealed record AddQuestionsBody(IReadOnlyList<QuestionDraftIn> Questions);

public sealed record AnswerBody(string? AnswerText, string? AudioPath, double? DurationSeconds,
    string? TranscriptJson,
    // ★ 票108 A09:题目行读时 xmin 回传钉版(不传 = 不钉,兼容旧调用方)。
    uint? Version = null);

public sealed record ScoreBody(int? Pronunciation, int? Fluency, int? SentenceIntegrity, int Structure,
    int TechnicalDepth, int Relevance, string? Comment, string? RecommendedAnswer,
    string? BetterStructure, string? FillerWordsJson, IReadOnlyList<IssueDraftIn>? Issues,
    // ★ 票108 A09:同 AnswerBody。
    uint? Version = null);

/// <summary>★ 票108 A09:skip 原无 body —— 可选 body 仅承载题目行 Version(不带 body 的旧调用照常)。</summary>
public sealed record SkipBody(uint? Version = null);

/// <summary>
/// 发音评估请求体。
/// 两种给音频的方式(二选一):
///   1. Samples —— 前端 Web Audio 解出的 Float32 PCM(推荐,服务端免 ffmpeg)
///   2. WavBase64 —— 前端已自行转好的完整 WAV
/// </summary>
public sealed record AssessPronunciationBody(
    float[]? Samples,
    int? SampleRate,
    string? WavBase64,
    string? ReferenceText,
    string? Language);

// ---- /practice 页请求体(2026-09-15 第十七轮)----

/// <summary>整树提交的根。★ 票111 段2:TreeVersion = 读树时摘要回传(缺省 null = 不校验兼容)。</summary>
public sealed record SaveTreeBody(IReadOnlyList<YourInterview.Services.Assessment.Application.MaterialNodeIn>? Nodes, bool Force = false, string? TreeVersion = null);

/// <summary>本机存储目录提交。RootPath 为空串 = 恢复部署默认目录。</summary>
public sealed record StorageSettingsBody(string? RootPath,
    // ★ 票108 A13:设置行读时 xmin 回传钉版(不传 = 不钉,兼容旧调用方)。
    uint? Version = null);


/// <summary>
/// 评分落库请求体。
/// 字段名与前端 snake→camel 对齐;可空维度保持可空 —— Free F0 拿不到就是 null,
/// **绝不用 0 填充**(0 分和"没这项"在界面上的含义完全不同)。
/// </summary>
public sealed record RecordingScoreBody(
    double? PronScore,
    double? AccuracyScore,
    double? FluencyScore,
    double? CompletenessScore,
    double? ProsodyScore,
    string? RecognizedText,
    string? ReferenceText,
    string? AzureRegion,
    List<WordScoreIn>? Words,
    // ★ 第三十四轮:评分时的音频时长(秒)/字节数 —— 由前端从
    //   /pronunciation/assess 的响应回传,用于在读数路径重现"花了多少"。
    double? BilledSeconds = null,
    int? BilledBytes = null,
    // ★ 票108 A10:既有评分行读时 xmin 回传钉版(不传 = 不钉,兼容旧调用方)。
    uint? Version = null);

/// <summary>逐词评分明细。★ 票122:补 OffsetMs/DurationMs(默认值参数)——
/// 此前仅三字段,前端透传的词级时间偏移在 STJ 绑定时被当未知属性丢弃,
/// 重载报告点词 seek 结构性不可达。补后保存路径逐字序列化自动进 WordsJson;
/// 旧客户端不传 → 0 = 「无偏移」语义,与落库旧记录同口径。</summary>
public sealed record WordScoreIn(string Word, double Accuracy, string ErrorType,
    double OffsetMs = 0, double DurationMs = 0);

/// <summary>
/// 示范朗读合成请求。
/// voice 为空用默认音色(en-US-AriaNeural);speed 1.0 = 原速。
/// force=true 时忽略本地缓存,强制重新合成(会消耗额度)。
/// </summary>
public sealed record TtsBody(string Text, string? Voice, double? Speed, bool Force = false,
    string? Language = null);
