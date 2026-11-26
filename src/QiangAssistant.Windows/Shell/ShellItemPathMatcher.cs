using System.IO;

namespace QiangAssistant.Windows.Shell;

public static class ShellItemPathMatcher
{
    private const int MaxCandidates = 5000;

    public static string? TryMatch(string displayName, IEnumerable<string> candidates)
    {
        var visibleName = displayName?.Trim();
        if (string.IsNullOrWhiteSpace(visibleName) || candidates is null)
            return null;

        var existing = candidates
            .Take(MaxCandidates)
            .Select(TryCanonicalize)
            .Where(path => path is not null)
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var exactMatches = existing
            .Where(path => string.Equals(GetVisibleName(path), visibleName, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (exactMatches.Length == 1)
            return exactMatches[0];
        if (exactMatches.Length > 1)
            return null;

        var hiddenExtensionMatches = existing
            .Where(File.Exists)
            .Where(path => string.Equals(Path.GetFileNameWithoutExtension(path), visibleName, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        return hiddenExtensionMatches.Length == 1 ? hiddenExtensionMatches[0] : null;
    }

    private static string? TryCanonicalize(string candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
            return null;

        try
        {
            return File.Exists(candidate) || Directory.Exists(candidate)
                ? Path.GetFullPath(candidate)
                : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string GetVisibleName(string path)
    {
        if (Directory.Exists(path))
            return new DirectoryInfo(path).Name;

        return Path.GetFileName(path);
    }
}
