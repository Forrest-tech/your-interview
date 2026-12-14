using MediatR;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Knowledge.Domain;
using YourInterview.Services.Knowledge.Infrastructure.Persistence;
using YourInterview.Services.Knowledge.Localization;

namespace YourInterview.Services.Knowledge.Application;

// ============================ 分类:请求 ============================

/// <summary>分类列表项(count = 该分类下未软删卡片数)。</summary>
public sealed record KnowledgeCategoryDto(Guid Id, string Name, int Count, int SortOrder);

public sealed record ListKnowledgeCategoriesQuery(Guid UserId)
    : IRequest<Result<IReadOnlyList<KnowledgeCategoryDto>>>;

public sealed record CreateKnowledgeCategoryCommand(Guid UserId, string Name) : IRequest<Result<Guid>>;

public sealed record RenameKnowledgeCategoryCommand(Guid UserId, Guid CategoryId, string Name)
    : IRequest<Result<int>>;

public sealed record DeleteKnowledgeCategoryCommand(Guid UserId, Guid CategoryId) : IRequest<Result<int>>;

/// <summary>合并:源分类的卡片迁入目标分类,源分类软删。返回迁移的卡片数。</summary>
public sealed record MergeKnowledgeCategoriesCommand(Guid UserId, Guid SourceId, Guid TargetId)
    : IRequest<Result<int>>;

// ============================ 分类:共享逻辑 ============================

/// <summary>
/// 分类解析与变更的唯一实现(S19)。所有写卡片的路径(创建/更新/导入/去重)经
/// <see cref="ResolveAsync"/> 取得分类;改名/删除/合并经本类的方法,卡片 Topic 副本
/// 与分类行在同一次 SaveChanges 内同步。
/// </summary>
public static class KnowledgeCategoryOps
{
    /// <summary>
    /// 按名取分类;不存在则新建(未保存,由调用方的 SaveChanges 落库)。
    /// 先查 ChangeTracker 本地集合,保证同一工作单元内(如批量导入)不会重复新建同名分类。
    /// </summary>
    public static async Task<KnowledgeCategory> ResolveAsync(
        KnowledgeDbContext db, Guid userId, string? topic, CancellationToken ct)
    {
        var name = string.IsNullOrWhiteSpace(topic) ? KnowledgeCategory.UncategorizedName : topic.Trim();
        var norm = KnowledgeCategory.Normalize(name);

        var local = db.Categories.Local.FirstOrDefault(c =>
            c.UserId == userId && c.NormalizedName == norm && !c.IsDeleted);
        if (local is not null) return local;

        var existing = await db.Categories.FirstOrDefaultAsync(c =>
            c.UserId == userId && c.NormalizedName == norm, ct);
        if (existing is not null) return existing;

        var max = await db.Categories.Where(c => c.UserId == userId)
            .Select(c => (int?)c.SortOrder).MaxAsync(ct) ?? 0;
        var created = new KnowledgeCategory(userId, name, max + 1);
        db.Categories.Add(created);
        return created;
    }

    /// <summary>
    /// S19:按 id 取本用户的分类(全局过滤已排除软删与他人的分类)。不存在或不属于本用户 → null,
    /// 由调用方转 400(不返回 404,避免泄露他人分类 id 是否存在)。
    /// </summary>
    public static Task<KnowledgeCategory?> FindOwnedAsync(
        KnowledgeDbContext db, Guid userId, Guid categoryId, CancellationToken ct) =>
        db.Categories.FirstOrDefaultAsync(c => c.Id == categoryId && c.UserId == userId, ct);

    /// <summary>把卡片归入某分类(同步 Topic 副本)。</summary>
    public static void Assign(KnowledgeItem item, KnowledgeCategory category)
        => item.AssignCategory(category.Id, category.Name);

    /// <summary>
    /// 改名(含仅改大小写)。若目标名已被另一分类占用,则合并进该分类(与旧 topics/rename
    /// 合并语义一致),源分类软删。返回受影响卡片数。
    /// </summary>
    public static async Task<Result<int>> RenameAsync(
        KnowledgeDbContext db, Guid userId, KnowledgeCategory source, string newName, CancellationToken ct)
    {
        var newNorm = KnowledgeCategory.Normalize(newName);
        var sameKey = newNorm == source.NormalizedName;
        var target = sameKey ? null : await db.Categories.FirstOrDefaultAsync(c =>
            c.UserId == userId && c.NormalizedName == newNorm, ct);

        var items = await db.Items.Where(x => x.UserId == userId && x.CategoryId == source.Id).ToListAsync(ct);
        if (target is null)
        {
            source.Rename(newName);
            foreach (var k in items) Assign(k, source);
        }
        else
        {
            foreach (var k in items) Assign(k, target);
            source.MarkDeleted();
        }
        await db.SaveChangesAsync(ct);
        return Result.Success(items.Count);
    }

    /// <summary>删除分类:卡片回落到 Uncategorized,分类软删。Uncategorized 本身不可删。</summary>
    public static async Task<Result<int>> DeleteAsync(
        KnowledgeDbContext db, Guid userId, KnowledgeCategory source, CancellationToken ct)
    {
        if (source.NormalizedName == KnowledgeCategory.Normalize(KnowledgeCategory.UncategorizedName))
            return Result.Failure<int>(KnowledgeErrors.Conflict("category.protected", "knowledge.category.protected"));

        var fallback = await ResolveAsync(db, userId, KnowledgeCategory.UncategorizedName, ct);
        var items = await db.Items.Where(x => x.UserId == userId && x.CategoryId == source.Id).ToListAsync(ct);
        foreach (var k in items) Assign(k, fallback);
        source.MarkDeleted();
        await db.SaveChangesAsync(ct);
        return Result.Success(items.Count);
    }

    /// <summary>按名字找到未软删分类(大小写不敏感)。</summary>
    public static Task<KnowledgeCategory?> FindByNameAsync(
        KnowledgeDbContext db, Guid userId, string name, CancellationToken ct)
    {
        var norm = KnowledgeCategory.Normalize(name);
        return db.Categories.FirstOrDefaultAsync(c => c.UserId == userId && c.NormalizedName == norm, ct)!;
    }
}

// ============================ 分类:处理器 ============================

public sealed class ListKnowledgeCategoriesQueryHandler(KnowledgeDbContext db)
    : IRequestHandler<ListKnowledgeCategoriesQuery, Result<IReadOnlyList<KnowledgeCategoryDto>>>
{
    public async Task<Result<IReadOnlyList<KnowledgeCategoryDto>>> Handle(
        ListKnowledgeCategoriesQuery request, CancellationToken ct)
    {
        var counts = await db.Items.AsNoTracking()
            .Where(x => x.UserId == request.UserId)
            .GroupBy(x => x.CategoryId)
            .Select(g => new { CategoryId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.CategoryId, x => x.Count, ct);

        var rows = await db.Categories.AsNoTracking()
            .Where(c => c.UserId == request.UserId)
            .OrderBy(c => c.SortOrder).ThenBy(c => c.CreatedAt)
            .ToListAsync(ct);

        IReadOnlyList<KnowledgeCategoryDto> list = rows
            .Select(c => new KnowledgeCategoryDto(c.Id, c.Name,
                counts.TryGetValue(c.Id, out var n) ? n : 0, c.SortOrder))
            .ToList();
        return Result.Success(list);
    }
}

public sealed class CreateKnowledgeCategoryCommandHandler(KnowledgeDbContext db)
    : IRequestHandler<CreateKnowledgeCategoryCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(CreateKnowledgeCategoryCommand request, CancellationToken ct)
    {
        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length == 0) return Result.Failure<Guid>(KnowledgeErrors.Validation("Category.Empty", "knowledge.category.nameEmpty"));
        if (name.Length > 100) return Result.Failure<Guid>(KnowledgeErrors.Validation("Category.TooLong", "knowledge.category.nameTooLong100"));

        if (await KnowledgeCategoryOps.FindByNameAsync(db, request.UserId, name, ct) is not null)
            return Result.Failure<Guid>(KnowledgeErrors.Conflict("category.exists", "knowledge.category.exists"));

        var cat = await KnowledgeCategoryOps.ResolveAsync(db, request.UserId, name, ct);
        await db.SaveChangesAsync(ct);
        return Result.Success(cat.Id);
    }
}

public sealed class RenameKnowledgeCategoryCommandHandler(KnowledgeDbContext db)
    : IRequestHandler<RenameKnowledgeCategoryCommand, Result<int>>
{
    public async Task<Result<int>> Handle(RenameKnowledgeCategoryCommand request, CancellationToken ct)
    {
        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length == 0) return Result.Failure<int>(KnowledgeErrors.Validation("Category.Empty", "knowledge.category.nameEmpty"));
        if (name.Length > 100) return Result.Failure<int>(KnowledgeErrors.Validation("Category.TooLong", "knowledge.category.nameTooLong100"));

        var source = await db.Categories.FirstOrDefaultAsync(c =>
            c.UserId == request.UserId && c.Id == request.CategoryId, ct);
        if (source is null) return Result.Failure<int>(KnowledgeErrors.CategoryNotFound());

        var clash = await KnowledgeCategoryOps.FindByNameAsync(db, request.UserId, name, ct);
        if (clash is not null && clash.Id != source.Id)
            return Result.Failure<int>(KnowledgeErrors.Conflict("category.exists", "knowledge.category.existsUseMerge"));

        return await KnowledgeCategoryOps.RenameAsync(db, request.UserId, source, name, ct);
    }
}

public sealed class DeleteKnowledgeCategoryCommandHandler(KnowledgeDbContext db)
    : IRequestHandler<DeleteKnowledgeCategoryCommand, Result<int>>
{
    public async Task<Result<int>> Handle(DeleteKnowledgeCategoryCommand request, CancellationToken ct)
    {
        var source = await db.Categories.FirstOrDefaultAsync(c =>
            c.UserId == request.UserId && c.Id == request.CategoryId, ct);
        if (source is null) return Result.Failure<int>(KnowledgeErrors.CategoryNotFound());
        return await KnowledgeCategoryOps.DeleteAsync(db, request.UserId, source, ct);
    }
}

public sealed class MergeKnowledgeCategoriesCommandHandler(KnowledgeDbContext db)
    : IRequestHandler<MergeKnowledgeCategoriesCommand, Result<int>>
{
    public async Task<Result<int>> Handle(MergeKnowledgeCategoriesCommand request, CancellationToken ct)
    {
        if (request.SourceId == request.TargetId)
            return Result.Failure<int>(KnowledgeErrors.Validation("Category.SameSource", "knowledge.category.mergeIntoSelf"));

        var cats = await db.Categories
            .Where(c => c.UserId == request.UserId && (c.Id == request.SourceId || c.Id == request.TargetId))
            .ToListAsync(ct);
        var source = cats.FirstOrDefault(c => c.Id == request.SourceId);
        var target = cats.FirstOrDefault(c => c.Id == request.TargetId);
        if (source is null || target is null) return Result.Failure<int>(KnowledgeErrors.CategoryNotFound());
        // Uncategorized 是兜底分类,合并会删掉来源,与"不可删"同口径拒绝。
        if (source.NormalizedName == KnowledgeCategory.Normalize(KnowledgeCategory.UncategorizedName))
            return Result.Failure<int>(KnowledgeErrors.Conflict("category.protected", "knowledge.category.protected"));

        var items = await db.Items.Where(x => x.UserId == request.UserId && x.CategoryId == source.Id).ToListAsync(ct);
        foreach (var k in items) KnowledgeCategoryOps.Assign(k, target);
        source.MarkDeleted();
        await db.SaveChangesAsync(ct);
        return Result.Success(items.Count);
    }
}
