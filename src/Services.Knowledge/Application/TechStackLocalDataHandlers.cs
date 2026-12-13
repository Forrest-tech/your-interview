using System.Globalization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Knowledge.Domain;
using YourInterview.Services.Knowledge.Infrastructure.Persistence;
using YourInterview.Services.Knowledge.Localization;

namespace YourInterview.Services.Knowledge.Application;

// ============================ DTO ============================
// 形状与票14/15 两面保持一致口径:导入返回 { imported, total } 对账。

public sealed record CustomCategoryDto(string Name, DateTimeOffset CreatedAt);

/// <summary>复习活动一天。Date 为用户本地日历日期串(YYYY-MM-DD,逐字口径)。</summary>
public sealed record ReviewActivityDto(string Date, int Count);

// ============================ 纯规则(单测直接覆盖) ============================

public static class TechStackLocalDataRules
{
    /// <summary>分类名上限(与 KnowledgeItem.Topic 的 HasMaxLength(100) 同口径)。</summary>
    public const int MaxCategoryNameLength = 100;
    /// <summary>单日复习次数上限(防脏数据把热力图档位打爆;真实日复习远低于此)。</summary>
    public const int MaxDailyCount = 100000;

    /// <summary>
    /// 分类名清洗:Trim、丢空/纯空白、超长截断不做(超长由校验器拒)、
    /// 大小写不敏感去重保首现原文与顺序。null 元素按空处理。
    /// </summary>
    public static IReadOnlyList<string> NormalizeCategoryNames(IEnumerable<string?>? names)
    {
        if (names is null) return [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var raw in names)
        {
            var name = (raw ?? string.Empty).Trim();
            if (name.Length == 0) continue;
            if (seen.Add(name)) result.Add(name);
        }
        return result;
    }

    /// <summary>
    /// 本地日期键解析:必须是严格 YYYY-MM-DD 且为真实日历日(2026-02-30 拒)。
    /// 只解析、不换算:键即用户本地日历日期,逐字保真(见实体注释)。
    /// </summary>
    public static bool TryParseLocalDate(string? raw, out DateOnly date)
        => DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out date);

    /// <summary>回查到的同名分类行状态(新增分类裁决的输入)。</summary>
    public enum ExistingCategoryState { None, Active, SoftDeleted }

    /// <summary>新增分类的处置裁决。</summary>
    public enum CategoryAddDecision { Create, Satisfied, Restore, Conflict }

    /// <summary>
    /// 票92:新增分类的处置裁决(纯逻辑,单测覆盖全组合)。
    /// raceLost=false 是首次「先查」的结果;true 是 SaveChanges 撞 DbUpdateException
    /// (唯一约束 23505 / xmin 并发)后的回查结果 —— 同名行已被并发请求建好
    /// (Active/SoftDeleted)则按本端点的幂等口径收敛为成功/恢复;回查仍无行,
    /// 说明撞的是别的约束,不是「重复创建」→ Conflict(409),不冒充成功。
    /// </summary>
    public static CategoryAddDecision DecideAddCategory(ExistingCategoryState state, bool raceLost)
        => (state, raceLost) switch
        {
            (ExistingCategoryState.Active, _) => CategoryAddDecision.Satisfied,
            (ExistingCategoryState.SoftDeleted, _) => CategoryAddDecision.Restore,
            (ExistingCategoryState.None, false) => CategoryAddDecision.Create,
            _ => CategoryAddDecision.Conflict,
        };
}

// ============================ 自定义分类 ============================

public sealed record ListCustomCategoriesQuery(Guid UserId)
    : IRequest<Result<IReadOnlyList<CustomCategoryDto>>>;

/// <summary>新增空分类(幂等:已存在含软删恢复,一律成功,不重复建行)。</summary>
public sealed record AddCustomCategoryCommand(Guid UserId, string Name) : IRequest<Result>;

/// <summary>删除空分类(幂等:不存在也成功)。</summary>
public sealed record RemoveCustomCategoryCommand(Guid UserId, string Name) : IRequest<Result>;

// ============================ 校验 ============================

public sealed class AddCustomCategoryCommandValidator : AbstractValidator<AddCustomCategoryCommand>
{
    public AddCustomCategoryCommandValidator()
    {
        // 票107:必填/长度文案分挂两条规则(WithMessage 只挂紧邻的前一条规则)。
        RuleFor(x => x.Name).NotEmpty().WithMessage(_ => KnowledgeMessages.Get("knowledge.category.nameRequired"))
            .MaximumLength(TechStackLocalDataRules.MaxCategoryNameLength)
            .WithMessage(_ => KnowledgeMessages.Get("knowledge.category.nameMaxLength"));
    }
}

// ============================ Handler:自定义分类 ============================

// S19:以下 custom-categories 处理器的真源已切到 knowledge_categories(单一分类实体);
// 端点契约不变;本组 CRUD 是分类功能的主路径(S30 保留)。旧表 tech_stack_categories 已由迁移 S30_DropTechStackCategory 删除。

public sealed class ListCustomCategoriesQueryHandler(KnowledgeDbContext db)
    : IRequestHandler<ListCustomCategoriesQuery, Result<IReadOnlyList<CustomCategoryDto>>>
{
    public async Task<Result<IReadOnlyList<CustomCategoryDto>>> Handle(
        ListCustomCategoriesQuery request, CancellationToken ct)
    {
        var items = await db.Categories.AsNoTracking()
            .Where(c => c.UserId == request.UserId)
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.Name)
            .Select(c => new CustomCategoryDto(c.Name, c.CreatedAt))
            .ToListAsync(ct);
        return Result.Success<IReadOnlyList<CustomCategoryDto>>(items);
    }
}

public sealed class AddCustomCategoryCommandHandler(KnowledgeDbContext db)
    : IRequestHandler<AddCustomCategoryCommand, Result>
{
    public async Task<Result> Handle(AddCustomCategoryCommand request, CancellationToken ct)
    {
        var name = TechStackLocalDataRules.NormalizeCategoryNames([request.Name]).FirstOrDefault();
        if (name is null) return Result.Failure(KnowledgeErrors.Validation("Category.Empty", "knowledge.category.nameEmpty"));

        // 含软删行查:删除是软删,重加必须恢复原行(NormalizedName 唯一索引不允许第二行)。
        // 票92 并发兜底:撞唯一约束/xmin 冲突后清跟踪回查,按 DecideAddCategory(raceLost: true)
        // 重新裁决;最多两轮,回查仍无行 → 409,绝不回原始异常。
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var row = await FindAsync(request.UserId, name, ct);
            switch (TechStackLocalDataRules.DecideAddCategory(StateOf(row), raceLost: attempt > 0))
            {
                case TechStackLocalDataRules.CategoryAddDecision.Satisfied:
                    return Result.Success();
                case TechStackLocalDataRules.CategoryAddDecision.Conflict:
                    return Conflict();
                case TechStackLocalDataRules.CategoryAddDecision.Restore:
                    row!.Restore();
                    try { await db.SaveChangesAsync(ct); return Result.Success(); }
                    catch (DbUpdateException) { db.ChangeTracker.Clear(); }
                    break;
                case TechStackLocalDataRules.CategoryAddDecision.Create:
                    var sort = await NextSortOrderAsync(request.UserId, ct);
                    db.Categories.Add(new KnowledgeCategory(request.UserId, name, sort));
                    try { await db.SaveChangesAsync(ct); return Result.Success(); }
                    catch (DbUpdateException) { db.ChangeTracker.Clear(); }
                    break;
            }
        }
        return Conflict();

        static Result Conflict() => Result.Failure(KnowledgeErrors.Conflict(
            "Category.CreateConflict", "knowledge.category.createConflict"));
    }

    private Task<KnowledgeCategory?> FindAsync(Guid userId, string name, CancellationToken ct)
    {
        var norm = KnowledgeCategory.Normalize(name);
        return db.Categories.IgnoreQueryFilters()
            .Where(c => c.UserId == userId && c.NormalizedName == norm)
            .FirstOrDefaultAsync(ct);
    }

    private async Task<int> NextSortOrderAsync(Guid userId, CancellationToken ct)
        => (await db.Categories.IgnoreQueryFilters()
                .Where(c => c.UserId == userId).Select(c => (int?)c.SortOrder).MaxAsync(ct) ?? 0) + 1;

    private static TechStackLocalDataRules.ExistingCategoryState StateOf(KnowledgeCategory? row)
        => row is null ? TechStackLocalDataRules.ExistingCategoryState.None
            : row.IsDeleted ? TechStackLocalDataRules.ExistingCategoryState.SoftDeleted
            : TechStackLocalDataRules.ExistingCategoryState.Active;
}

public sealed class RemoveCustomCategoryCommandHandler(KnowledgeDbContext db)
    : IRequestHandler<RemoveCustomCategoryCommand, Result>
{
    public async Task<Result> Handle(RemoveCustomCategoryCommand request, CancellationToken ct)
    {
        var name = (request.Name ?? string.Empty).Trim();
        if (name.Length == 0) return Result.Success(); // 幂等:空名无可删,按已删处理

        var cat = await KnowledgeCategoryOps.FindByNameAsync(db, request.UserId, name, ct);
        if (cat is null) return Result.Success(); // 幂等:不存在也算删除成功

        // 删除语义与 DELETE categories/{id} 一致:卡片回落 Uncategorized,分类软删。
        var r = await KnowledgeCategoryOps.DeleteAsync(db, request.UserId, cat, ct);
        return r.IsSuccess ? Result.Success() : Result.Failure(r.Error);
    }
}
