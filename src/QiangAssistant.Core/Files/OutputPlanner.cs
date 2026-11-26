namespace QiangAssistant.Core;

/// <summary>
/// 转换输出的落盘规则：在源文件旁建 <c>&lt;原名&gt;_小秘/</c> 子目录，产物用原名换扩展名，永不覆盖源文件。
/// 幂等：把 _小秘 目录里的成品再拖一次，输出仍落在同一个 _小秘 目录，不会出现 _小秘_小秘。
/// 兼容：旧版产生的「_小秘」目录同样被识别为产物目录——老成品再拖进来仍落在原目录，不会套出「_小秘_小秘」。
/// 纯函数（OutputDir/OutputDirForBatch/PlanFile）不碰磁盘；Ensure* 才建目录并做重名去重。
/// </summary>
public static class OutputPlanner
{
    public const string DirSuffix = "_小秘";
    /// <summary>旧版品牌遗留的产物目录后缀，仍按产物目录对待（只识别、不再新建）。</summary>
    public const string LegacyDirSuffix = "_橙子";
    private const int MaxStemLength = 80;

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CLOCK$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>单文件产物目录。</summary>
    public static string OutputDir(string sourcePath)
    {
        var full = Path.GetFullPath(sourcePath);
        var ancestor = ExistingOutputDir(full);
        if (ancestor is not null) return ancestor;

        var parent = Path.GetDirectoryName(full) ?? "";
        // 文件夹本身是操作对象（如打包 ZIP）时落在它的父目录，避免把产物写进被打包的目录里。
        if (Directory.Exists(full)) return parent;

        return Path.Combine(parent, SafeStem(StemOf(full)) + DirSuffix);
    }

    /// <summary>
    /// 多文件共用的产物目录：取各源文件所在目录的最深公共祖先，目录名用第一个源文件的原名。
    /// 公共祖先本身已是 _小秘 目录时直接复用它（幂等）。
    /// </summary>
    public static string OutputDirForBatch(IReadOnlyList<string> sourcePaths)
    {
        if (sourcePaths.Count == 0) throw new ArgumentException("至少需要一个源文件路径。", nameof(sourcePaths));

        var parents = sourcePaths
            .Select(p => ExistingOutputDir(Path.GetFullPath(p)) ?? Path.GetDirectoryName(Path.GetFullPath(p)) ?? "")
            .Where(d => d.Length > 0)
            .ToList();
        if (parents.Count == 0) throw new ArgumentException("源文件路径无法解析出目录。", nameof(sourcePaths));

        var common = CommonAncestor(parents);
        if (common is null || IsDriveRoot(common)) common = parents[0];
        if (IsOutputDirPath(common)) return common;

        var first = Path.GetFullPath(sourcePaths[0]);
        return Path.Combine(common, SafeStem(StemOf(first)) + DirSuffix);
    }

    /// <summary>纯函数：算出目录内的目标文件名，不查磁盘。</summary>
    public static string PlanFile(string sourcePath, string dir, string targetExt, string? suffix = null)
    {
        var trimmed = string.IsNullOrWhiteSpace(suffix) ? "" : "_" + SafeStem(suffix.Trim());
        return Path.Combine(dir, SafeStem(StemOf(sourcePath)) + trimmed + "." + NormalizeExt(targetExt));
    }

    /// <summary>建目录并返回不冲突的产物路径（重名自动追加 " (2)"）。</summary>
    public static string EnsureFile(string sourcePath, string targetExt, out string dir, string? suffix = null)
    {
        dir = OutputDir(sourcePath);
        EnsureDir(dir);
        return FileNameGenerator.Unique(PlanFile(sourcePath, dir, targetExt, suffix));
    }

    public static string EnsureBatchFile(IReadOnlyList<string> sourcePaths, string targetExt, out string dir, string? suffix = null)
    {
        dir = OutputDirForBatch(sourcePaths);
        EnsureDir(dir);
        return FileNameGenerator.Unique(PlanFile(sourcePaths[0], dir, targetExt, suffix));
    }

    public static string EnsureDir(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>
    /// 在 parentDir 下建一个名为 name 的子目录并返回其路径（重名自动追加 " (2)"）。
    /// 解压这类「产物是整个目录」的工具专用——FileNameGenerator.Unique 只查文件，护不住目录。
    /// </summary>
    public static string EnsureSubDir(string parentDir, string name)
    {
        EnsureDir(parentDir);
        var stem = SafeStem(name);
        for (int i = 1; i < 1000; i++)
        {
            var candidate = Path.Combine(parentDir, i == 1 ? stem : $"{stem} ({i})");
            if (!Directory.Exists(candidate)) return EnsureDir(candidate);
        }
        throw new IOException($"无法生成不重复的目录名: {name}");
    }

    /// <summary>路径自身或其任一祖先目录是小秘产物目录（含旧版 _小秘）。用于 ZIP 自包含防护与幂等判定。</summary>
    public static bool IsUnderOutputDir(string path)
    {
        var full = Path.GetFullPath(path);
        if (IsOutputDirPath(Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))))
            return true;
        return ExistingOutputDir(full) is not null;
    }

    /// <summary>返回包含该路径的最近一层产物目录（_小秘 或旧版 _小秘，不含路径自身）；没有则 null。</summary>
    public static string? ExistingOutputDir(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        var guard = 0;
        while (dir is not null && guard++ < 64)
        {
            if (IsOutputDirPath(Path.GetFileName(dir))) return dir;
            dir = Path.GetDirectoryName(dir);
        }
        return null;
    }

    private static bool IsOutputDirPath(string name)
    {
        // 当前品牌后缀与旧版遗留后缀都算产物目录；新目录只用 _小秘。
        return (name.EndsWith(DirSuffix, StringComparison.Ordinal)
                || name.EndsWith(LegacyDirSuffix, StringComparison.Ordinal))
               && name.Length > DirSuffix.Length;
    }

    public static string NormalizeExt(string ext)
    {
        var cleaned = (ext ?? "").Trim().TrimStart('.').ToLowerInvariant();
        if (cleaned.Length == 0) throw new ArgumentException("目标扩展名不能为空。", nameof(ext));
        return cleaned == "jpeg" ? "jpg" : cleaned;
    }

    /// <summary>清洗成可安全落盘的文件名主干：去非法字符、去尾部点/空格、限长、避开 Windows 保留名。</summary>
    public static string SafeStem(string stem)
    {
        var buffer = new System.Text.StringBuilder((stem ?? "").Length);
        foreach (var ch in stem ?? "")
            buffer.Append(ValidFileNameChar(ch) ? ch : '_');
        var name = buffer.ToString().TrimEnd('.', ' ');
        if (name.Length > MaxStemLength) name = name[..MaxStemLength].TrimEnd('.', ' ');
        if (name.Length == 0) name = "输出";
        if (ReservedNames.Contains(name)) name = "_" + name;
        return name;
    }

    private static bool ValidFileNameChar(char ch) =>
        ch != '\\' && ch != '/' && ch != ':' && ch != '*' && ch != '?'
        && ch != '"' && ch != '<' && ch != '>' && ch != '|' && !char.IsControl(ch);

    /// <summary>文件取无扩展名主干；目录（或无扩展名路径）取末段名。</summary>
    private static string StemOf(string fullPath)
    {
        var name = Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (name.Length == 0) return fullPath;
        return Directory.Exists(fullPath) ? name : Path.GetFileNameWithoutExtension(name);
    }

    private static string? CommonAncestor(IReadOnlyList<string> dirs)
    {
        string? common = null;
        foreach (var dir in dirs)
        {
            var segments = Split(dir);
            if (common is null) { common = dir; continue; }
            var keep = new List<string>();
            var limit = Math.Min(Split(common).Length, segments.Length);
            var commonParts = Split(common);
            for (int i = 0; i < limit; i++)
            {
                if (!string.Equals(commonParts[i], segments[i], StringComparison.OrdinalIgnoreCase)) break;
                keep.Add(segments[i]);
            }
            common = Combine(keep);
            if (common.Length == 0) return null;
        }
        return common;
    }

    private static string[] Split(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);

    private static string Combine(IReadOnlyList<string> segments)
    {
        if (segments.Count == 0) return "";
        var root = segments[0].EndsWith(':') ? segments[0] + Path.DirectorySeparatorChar : Path.DirectorySeparatorChar + segments[0];
        return Path.Combine(new[] { root }.Concat(segments.Skip(1)).ToArray());
    }

    private static bool IsDriveRoot(string path)
    {
        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return trimmed.Length <= 1 || (trimmed.Length == 2 && trimmed[1] == ':');
    }
}
