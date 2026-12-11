namespace YourInterview.BuildingBlocks.Storage;

/// <summary>
/// S08 账号删除时的文件清理工具。
/// 只删除位于给定根目录之内的路径;任何越界路径(含 ..、绝对路径指向根外)一律跳过并计入 skipped,
/// 绝不因为存库里的路径异常而误删根目录之外的文件。删除不存在的文件视为成功(幂等)。
/// </summary>
public static class UserFilePurge
{
    public readonly record struct Result(int FilesDeleted, int Skipped);

    /// <summary>删除一组存库路径。相对路径按 root 解析,绝对路径须位于 root 之内。</summary>
    public static Result DeleteFiles(string root, IEnumerable<string?> storedPaths)
    {
        var rootFull = Path.GetFullPath(root);
        var deleted = 0;
        var skipped = 0;
        foreach (var raw in storedPaths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string full;
            try
            {
                full = Path.IsPathRooted(raw) ? Path.GetFullPath(raw) : Path.GetFullPath(Path.Combine(rootFull, raw));
            }
            catch (Exception)
            {
                skipped++;
                continue;
            }
            if (!IsWithin(rootFull, full)) { skipped++; continue; }
            if (File.Exists(full))
            {
                File.Delete(full);
                deleted++;
            }
        }
        return new Result(deleted, skipped);
    }

    /// <summary>递归删除 root 下的子目录 relativeDir(若存在),返回其中被删除的文件数。</summary>
    public static int DeleteDirectory(string root, string relativeDir)
    {
        if (string.IsNullOrWhiteSpace(relativeDir)) return 0;
        var rootFull = Path.GetFullPath(root);
        var dir = Path.GetFullPath(Path.Combine(rootFull, relativeDir));
        if (!IsWithin(rootFull, dir) || string.Equals(dir, rootFull, StringComparison.Ordinal)) return 0;
        if (!Directory.Exists(dir)) return 0;

        var count = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Count();
        Directory.Delete(dir, recursive: true);
        return count;
    }

    /// <summary>目标路径是否等于根或位于根之下(大小写按平台约定比较)。</summary>
    public static bool IsWithin(string rootFull, string fullPath)
    {
        var root = rootFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var candidate = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return candidate.StartsWith(root, cmp);
    }
}
