using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Storage;
using YourInterview.Services.Assessment.Infrastructure.Persistence;

using Msg = YourInterview.Services.Assessment.Localization.AssessmentMessages;

namespace YourInterview.Services.Assessment.Infrastructure.Storage;

/// <summary>
/// 音频存储抽象。
///
/// 为什么要有这层抽象(2026-09-15 方案决策):
///   录音字节**不进 Postgres** —— 二进制大对象会把库撑大、拖慢备份、
///   让 pg_dump 体积失控。所以走文件系统。
///   但"文件系统"只是**当前**选择:以后单人用久了想上对象存储
///   (S3 / Azure Blob)只需要新增一个实现类,Application 层一行都不用改。
///
/// 只存**相对路径**在数据库里:这样整个 storage 目录可以整体搬走/挂载,
/// 换机器不用改数据。
/// </summary>
public interface IAudioStore
{
    /// <summary>把音频写盘,返回**相对**当前生效根目录的路径。</summary>
    Task<string> SaveAsync(Guid userId, Guid recordingId, string extension,
        Stream content, CancellationToken ct);

    /// <summary>
    /// 票 259(S3-S2)：把**人声轨**写盘,返回相对路径。
    /// 文件名与混音轨区分：`{recordingId}-voice.{ext}`（SaveAsync 的
    /// `{recordingId}.{ext}` 与之同扩展名时会撞名 —— 人声轨绝不能复用
    /// SaveAsync，否则同扩展名的混音会被人声覆盖）。根目录解析、原子写盘
    /// 与 SaveAsync 完全一致；读/删走相对路径，不用改。
    /// </summary>
    Task<string> SaveVoiceTrackAsync(Guid userId, Guid recordingId, string extension,
        Stream content, CancellationToken ct);

    /// <summary>打开音频读取流。文件不存在返回 null(不抛)。</summary>
    Task<Stream?> OpenReadAsync(Guid userId, string relativePath, CancellationToken ct);

    /// <summary>删除音频文件。文件已不在也视为成功(幂等)。</summary>
    Task<bool> DeleteAsync(Guid userId, string relativePath, CancellationToken ct);

    /// <summary>
    /// S08 账号清理:删除给定存库相对路径的文件,并删除各候选根下的用户目录 {userId:N}。
    /// 候选根 = 当前生效 + 默认 + 用户自选(若有)。越界路径被跳过(见 UserFilePurge)。幂等。
    /// </summary>
    /// <remarks>默认实现不删除任何文件(测试替身沿用);真实实现见 LocalAudioStore。</remarks>
    Task<int> PurgeUserFilesAsync(Guid userId, IEnumerable<string> relativePaths, CancellationToken ct)
        => Task.FromResult(0);

    /// <summary>是否已配置存储根目录。</summary>
    bool IsConfigured { get; }

    /// <summary>部署层给的默认根目录(配置/环境变量/兜底) —— 设置页展示用。</summary>
    string DefaultRoot { get; }

    /// <summary>
    /// 解析某用户**当前生效**的根目录。
    /// 用户自选目录不可用(未挂载/没权限)时退回默认目录 —— 宁可换位置,
    /// 也绝不让录音写进一个本机看不到的地方。
    /// </summary>
    Task<StorageRoots> ResolveRootsAsync(Guid userId, CancellationToken ct);
}

/// <summary>
/// 根目录三元组:默认(部署) / 用户自选 / 当前实际生效。
/// 设置页据此告诉用户"你现在到底存到哪了",避免界面与落盘分叉。
/// </summary>
public sealed record StorageRoots(
    string DefaultRoot,
    string? DesiredRoot,
    string ActiveRoot,
    bool DesiredActive,
    string? Reason);

/// <summary>
/// 本地文件系统实现(当前默认)。
///
/// 目录结构:`{Root}/{userId 前8位}/{yyyy}/{MM}/{recordingId}.{ext}`
///   · 按用户 + 年月分目录:单个目录不会堆几十万文件(某些文件系统会因此变慢);
///   · 用 GUID 当文件名:天然防冲突,也不会把用户素材名泄漏到文件系统上。
///
/// 其中 `{Root}` = 用户在"我的账户"里自选的本机目录 + 服务子目录 assessment
/// (未设置或不可用时 = 部署默认目录,见 <see cref="StorageRoots"/>)。
/// </summary>
public sealed class LocalAudioStore(IConfiguration config, IServiceScopeFactory scopeFactory,
    ILogger<LocalAudioStore> logger) : IAudioStore
{
    /// <summary>
    /// 部署层给的默认根目录 —— 解析链已收编 BuildingBlocks adapter(ARC-12/票39),
    /// 本类不再自带实现:见 <see cref="StorageRootResolver.ResolveAssessmentDefaultRoot(IConfiguration)"/>。
    /// </summary>
    private readonly string _defaultRoot = StorageRootResolver.ResolveAssessmentDefaultRoot(config);

    public string DefaultRoot => _defaultRoot;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_defaultRoot);

    // ---------- 根目录解析 ----------

    /// <summary>用户在"我的账户"里保存的本机目录(未设置返回 null)。</summary>
    private async Task<string?> DesiredRootAsync(Guid userId, CancellationToken ct)
    {
        if (userId == Guid.Empty) return null;
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AssessmentDbContext>();
            var row = await db.StorageSettings.AsNoTracking()
                .FirstOrDefaultAsync(x => x.UserId == userId, ct);
            return string.IsNullOrWhiteSpace(row?.RootPath) ? null : row!.RootPath;
        }
        catch (Exception ex)
        {
            // 查库失败不该让录音功能整体挂掉 —— 退回默认目录,但如实记录
            logger.LogWarning(ex, "读取用户自定义存储目录失败,退回部署默认目录");
            return null;
        }
    }

    public async Task<StorageRoots> ResolveRootsAsync(Guid userId, CancellationToken ct)
    {
        var raw = await DesiredRootAsync(userId, ct);
        if (string.IsNullOrWhiteSpace(raw))
            return new StorageRoots(_defaultRoot, null, _defaultRoot, false, null);

        var desired = LocalStorageRules.Normalize(raw);
        var audioRoot = LocalStorageRules.AudioRootFor(desired);

        // ① 路径在服务**自己眼里**就可用(原生运行时 / 用户填的就是容器内已挂载的路径)
        var (usable, reason) = LocalStorageRules.Evaluate(audioRoot);
        if (usable)
            return new StorageRoots(_defaultRoot, desired, audioRoot, true, null);

        // ② 容器里的**典型情形**:用户填的是 Mac 上的路径(`/Users/…/Documents/…`),
        //    容器里当然看不到它 —— 真正的对应关系是"部署时把哪个本机目录挂了进来"
        //    (compose 注入的 Storage:HostDirectory)。两者一致 = 已经生效。
        var hostDirRaw = config["Storage:HostDirectory"];
        if (!string.IsNullOrWhiteSpace(hostDirRaw))
        {
            var hostDir = LocalStorageRules.Normalize(hostDirRaw);
            if (string.Equals(hostDir, desired, StringComparison.Ordinal))
                return new StorageRoots(_defaultRoot, desired, _defaultRoot, true, null);

            return new StorageRoots(_defaultRoot, desired, _defaultRoot, false,
                Msg.Get("assessment.storage.mountMismatch", hostDirRaw));
        }

        return new StorageRoots(_defaultRoot, desired, _defaultRoot, false, reason);
    }

    public Task<string> SaveAsync(Guid userId, Guid recordingId, string extension,
        Stream content, CancellationToken ct)
        => SaveInternalAsync(userId, recordingId.ToString("N") + "." + extension.TrimStart('.'),
            content, ct);

    /// <summary>票 259(S3-S2)：人声轨与混音轨文件名区分（见接口注）。</summary>
    public Task<string> SaveVoiceTrackAsync(Guid userId, Guid recordingId, string extension,
        Stream content, CancellationToken ct)
        => SaveInternalAsync(userId, recordingId.ToString("N") + "-voice." + extension.TrimStart('.'),
            content, ct);

    private async Task<string> SaveInternalAsync(Guid userId, string fileName,
        Stream content, CancellationToken ct)
    {
        var roots = await ResolveRootsAsync(userId, ct);
        if (!roots.DesiredActive && roots.DesiredRoot is not null)
            logger.LogWarning("用户自定义存储目录 {Desired} 当前不可用({Reason}),本次录音仍写入默认目录 {Root}",
                roots.DesiredRoot, roots.Reason, roots.ActiveRoot);

        var now = DateTimeOffset.UtcNow;
        // S08:新录音用完整 GUID 作用户目录(8 位前缀可能与他人碰撞)。既有文件留在原处,删除按存库路径。
        var userPart = userId.ToString("N");
        var relDir = Path.Combine(userPart, now.Year.ToString("D4"), now.Month.ToString("D2"));
        var relative = Path.Combine(relDir, fileName);

        var absolute = Path.Combine(roots.ActiveRoot, relative);

        // 先写临时文件再原子改名:中途崩了也不会留下半截录音被当成完整文件
        // (机制已收编 BuildingBlocks adapter,ARC-12/票39)
        await LocalFileStorage.WriteAtomicallyAsync(absolute, fs => content.CopyToAsync(fs, ct), ct);

        logger.LogInformation("录音已保存 {Relative} → {Root}({Bytes} 字节)",
            relative, roots.ActiveRoot, new FileInfo(absolute).Length);
        return StorageRelativePaths.ToPortableRelative(relative);   // 统一成正斜杠,跨平台可移植
    }

    public async Task<Stream?> OpenReadAsync(Guid userId, string relativePath, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return null;

        // 依次在「当前生效根目录 → 默认根目录」里找:
        // 用户换了存储位置后,**旧位置的历史录音仍然要能播** ——
        // 相对路径是一样的,所以换根目录不等于换路径,两边都找一遍即可。
        var roots = await ResolveRootsAsync(userId, ct);
        foreach (var root in CandidateRoots(roots))
        {
            // 票94:规范守卫组合(与 Interviews 同一判定,见 adapter 文档)——
            // 穿越/rooted 路径返回 null,按「该候选根下无此文件」跳过,绝不出根读
            var absolute = StorageRelativePaths.CombineUnderRoot(root, relativePath);
            if (absolute is null || !File.Exists(absolute)) continue;

            Stream s = new FileStream(absolute, FileMode.Open, FileAccess.Read, FileShare.Read);
            return s;
        }
        return null;
    }

    public async Task<int> PurgeUserFilesAsync(Guid userId, IEnumerable<string> relativePaths, CancellationToken ct)
    {
        var roots = await ResolveRootsAsync(userId, ct);
        var candidates = new[] { roots.ActiveRoot, roots.DefaultRoot, roots.DesiredRoot }
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => LocalStorageRules.Normalize(r!))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var paths = relativePaths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        var deleted = 0;
        foreach (var root in candidates)
        {
            ct.ThrowIfCancellationRequested();
            deleted += UserFilePurge.DeleteFiles(root, paths).FilesDeleted;
            deleted += UserFilePurge.DeleteDirectory(root, userId.ToString("N"));
        }
        logger.LogInformation("账号清理:用户 {UserId} 录音/缓存文件删除 {Count} 个", userId, deleted);
        return deleted;
    }

    public async Task<bool> DeleteAsync(Guid userId, string relativePath, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return true;

        // 删除要**一处不留**:新旧根目录里都可能有(换过目录/迁移半途),
        // 只删当前生效的那一份就会留下孤儿文件。
        var roots = await ResolveRootsAsync(userId, ct);
        var allGone = true;

        foreach (var root in CandidateRoots(roots))
        {
            // 票94:同 OpenReadAsync —— 穿越路径返回 null,视为无此文件(幂等),绝不出根删
            var absolute = StorageRelativePaths.CombineUnderRoot(root, relativePath);
            if (absolute is null || !File.Exists(absolute)) continue;

            try
            {
                File.Delete(absolute);
            }
            catch (Exception ex)
            {
                // 删不掉不该让整个删除请求失败 —— 元数据已硬删,文件留待人工清理
                logger.LogWarning(ex, "删除录音文件失败 {Relative}", relativePath);
                allGone = false;
            }
        }

        // 文件压根不在(两端都没有)也视为成功 —— 幂等
        return allGone;
    }

    /// <summary>候选根目录(去重、保序):当前生效的在前,默认目录兜底。</summary>
    private static IEnumerable<string> CandidateRoots(StorageRoots roots)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in new[] { roots.ActiveRoot, roots.DefaultRoot })
        {
            if (string.IsNullOrWhiteSpace(r)) continue;
            var normalized = LocalStorageRules.Normalize(r);
            if (seen.Add(normalized)) yield return normalized;
        }
    }
}
