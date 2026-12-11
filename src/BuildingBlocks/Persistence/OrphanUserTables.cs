using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace YourInterview.BuildingBlocks.Persistence;

/// <summary>
/// S08 账号清理:处理"库里仍有、代码里已无实体映射"的遗留表(含 UserId 列)。
/// 这些表不经 EF 模型,因此用原生 SQL 删除;表不存在(环境差异)时直接跳过,绝不因此中断清理。
/// 表名只允许来自调用方的常量字符串(非用户输入),用户 Id 一律作为参数传入。
/// 在调用方的当前事务内执行(若有)。
/// </summary>
public static class OrphanUserTables
{
    /// <summary>删除遗留表中该用户的行;返回删除行数(表不存在返回 0)。</summary>
    public static async Task<int> DeleteByUserIdAsync(DbContext db, string qualifiedTable, Guid userId, CancellationToken ct)
    {
        if (!await TableExistsAsync(db, qualifiedTable, ct)) return 0;
        // 表名为调用方常量(见类注释),用户 Id 走参数
        return await ExecuteAsync(db,
            $"DELETE FROM {qualifiedTable} WHERE \"UserId\" = @userId", ct,
            ("@userId", userId));
    }

    private static async Task<bool> TableExistsAsync(DbContext db, string qualifiedTable, CancellationToken ct)
    {
        var reg = await ScalarAsync(db, "SELECT to_regclass(@t)::text", ct, ("@t", qualifiedTable));
        return reg is not null && reg != DBNull.Value;
    }

    private static async Task<object?> ScalarAsync(DbContext db, string sql, CancellationToken ct, params (string Name, object Value)[] args)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = (db.Database.CurrentTransaction as IInfrastructure<DbTransaction>)?.Instance;
        foreach (var (n, v) in args) AddParam(cmd, n, v);
        return await cmd.ExecuteScalarAsync(ct);
    }

    private static async Task<int> ExecuteAsync(DbContext db, string sql, CancellationToken ct, params (string Name, object Value)[] args)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = (db.Database.CurrentTransaction as IInfrastructure<DbTransaction>)?.Instance;
        foreach (var (n, v) in args) AddParam(cmd, n, v);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    private static void AddParam(DbCommand cmd, string name, object value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        cmd.Parameters.Add(p);
    }
}
