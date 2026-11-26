using QiangAssistant.Windows.Shell;
using Xunit;

namespace QiangAssistant.Tests;

public sealed class ShellItemPathMatcherTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("qiang_shell_").FullName;

    [Fact]
    public void MatchesExactFileAndDirectoryNames()
    {
        var xlsx = Path.Combine(_dir, "报表.xlsx");
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "资料")).FullName;
        File.WriteAllBytes(xlsx, []);

        Assert.Equal(xlsx, ShellItemPathMatcher.TryMatch("报表.xlsx", [xlsx, folder]));
        Assert.Equal(folder, ShellItemPathMatcher.TryMatch("资料", [xlsx, folder]));
    }

    [Fact]
    public void MatchesAUniqueHiddenExtensionDisplayName()
    {
        var xlsx = Path.Combine(_dir, "季度报表.xlsx");
        File.WriteAllBytes(xlsx, []);

        Assert.Equal(xlsx, ShellItemPathMatcher.TryMatch("季度报表", [xlsx]));
    }

    [Fact]
    public void RefusesAmbiguousHiddenExtensions()
    {
        var xlsx = Path.Combine(_dir, "季度报表.xlsx");
        var csv = Path.Combine(_dir, "季度报表.csv");
        File.WriteAllBytes(xlsx, []);
        File.WriteAllBytes(csv, []);

        Assert.Null(ShellItemPathMatcher.TryMatch("季度报表", [xlsx, csv]));
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }
}
