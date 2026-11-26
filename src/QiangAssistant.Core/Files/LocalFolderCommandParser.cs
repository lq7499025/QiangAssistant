using System.Text.RegularExpressions;

namespace QiangAssistant.Core;

public static class LocalFolderCommandParser
{
    public static string? TryParse(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || !Regex.IsMatch(text, @"打开|进入|定位到"))
            return null;
        if (Regex.IsMatch(text, @"删除|清空|格式化"))
            return null;

        var direct = Regex.Match(text, @"(?<drive>[A-Za-z]):(?<tail>[\\/][^\r\n，。]*)?");
        if (direct.Success)
            return Normalize(direct.Groups["drive"].Value, direct.Groups["tail"].Value);

        var spoken = Regex.Match(text,
            @"(?<drive>[A-Za-z])\s*盘(?:\s*的)?\s*(?<tail>.*?)(?:文件夹|目录)?\s*$",
            RegexOptions.IgnoreCase);
        return spoken.Success
            ? Normalize(spoken.Groups["drive"].Value, spoken.Groups["tail"].Value)
            : null;
    }

    private static string? Normalize(string drive, string tail)
    {
        tail = tail.Trim().Trim('"', '\'', '“', '”').Replace('/', '\\');
        tail = Regex.Replace(tail, @"(?:文件夹|目录)?(?:吧|一下)?\s*$", "");
        tail = tail.Trim().TrimStart('\\');
        if (tail.Split('\\', StringSplitOptions.RemoveEmptyEntries).Contains(".."))
            return null;
        if (tail.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            return null;

        try
        {
            var path = Path.GetFullPath($"{char.ToUpperInvariant(drive[0])}:\\{tail}");
            return Path.IsPathFullyQualified(path) ? path.TrimEnd(' ') : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
