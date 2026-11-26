using System.Text.RegularExpressions;

namespace QiangAssistant.Core;

/// <summary>批量重命名 / 输出文件命名。保证不覆盖已存在文件（自动追加 (2)(3)…）。</summary>
public static partial class FileNameGenerator
{
    [GeneratedRegex(@"[\\/:*?""<>|]")]
    private static partial Regex InvalidChars();

    /// <summary>
    /// 按 pattern 生成文件名。可用占位符：{序号}（3 位）、{原名}、{日期}。
    /// 返回完整目标路径；若已存在则自动去重。
    /// </summary>
    public static string Generate(string directory, string pattern, string originalFilePath, int index, bool keepExtension = true)
    {
        var originalName = Path.GetFileName(originalFilePath);
        var stem = Path.GetFileNameWithoutExtension(originalFilePath);
        var ext = keepExtension ? Path.GetExtension(originalFilePath) : "";

        var name = pattern
            .Replace("{序号}", index.ToString("000", System.Globalization.CultureInfo.InvariantCulture))
            .Replace("{原名}", stem)
            .Replace("{日期}", DateTime.Now.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture));
        name = InvalidChars().Replace(name, "_").Trim();
        if (string.IsNullOrWhiteSpace(name)) name = $"file_{index:000}";

        return Unique(Path.Combine(directory, name + ext));
    }

    public static string Unique(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path) ?? ".";
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 2; i < 1000; i++)
        {
            var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        throw new IOException($"无法生成不重复的文件名: {path}");
    }
}
