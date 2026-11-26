using QiangAssistant.Core;
using QiangAssistant.Windows.Shell;
using Xunit;

namespace QiangAssistant.Tests;

public sealed class LocalShellTargetResolverTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("qiang_resolve_").FullName;

    [Fact]
    public void ResolvesExplorerListItemToFileTarget()
    {
        var file = Path.Combine(_root, "季度报表.xlsx");
        File.WriteAllBytes(file, []);
        var item = Item("季度报表", "ListItem");
        var resolver = new LocalShellTargetResolver(
            new FakeUia(item), new FakeFolders(_root), new SilentLog(), _root, _root);

        var result = resolver.Resolve(50, 50, ExplorerWindow());

        Assert.NotNull(result);
        Assert.Equal(TargetType.File, result!.TargetType);
        Assert.Equal(file, result.FilePath);
        Assert.Equal(item.ScreenRect, result.ScreenRect);
        Assert.Equal("shell", result.Source);
    }

    [Fact]
    public void ResolvesDesktopItemFromCommonDesktop()
    {
        var userDesktop = Directory.CreateDirectory(Path.Combine(_root, "user")).FullName;
        var commonDesktop = Directory.CreateDirectory(Path.Combine(_root, "common")).FullName;
        var file = Path.Combine(commonDesktop, "海报.png");
        File.WriteAllBytes(file, []);
        var resolver = new LocalShellTargetResolver(
            new FakeUia(Item("海报", "ListItem")), new FakeFolders(null), new SilentLog(),
            userDesktop, commonDesktop);

        var result = resolver.Resolve(20, 20,
            new TargetContext { TargetType = TargetType.ScreenRegion, Source = "win32" });

        Assert.NotNull(result);
        Assert.Equal(file, result!.FilePath);
    }

    [Fact]
    public void ResolvesDirectoryAsFolderTarget()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "资料")).FullName;
        var resolver = new LocalShellTargetResolver(
            new FakeUia(Item("资料", "ListItem")), new FakeFolders(_root), new SilentLog(), _root, _root);

        var result = resolver.Resolve(10, 10, ExplorerWindow());

        Assert.NotNull(result);
        Assert.Equal(TargetType.Folder, result!.TargetType);
        Assert.Equal(folder, result.FilePath);
    }

    [Fact]
    public void IgnoresWholeWindowAndVirtualShellItems()
    {
        var wholeWindow = new TargetContext { TargetType = TargetType.Window, Source = "uia" };
        var resolver = new LocalShellTargetResolver(
            new FakeUia(wholeWindow), new FakeFolders(null), new SilentLog(), _root, _root);

        Assert.Null(resolver.Resolve(1, 1, ExplorerWindow()));
    }

    [Fact]
    public void IgnoresOrdinaryAppsWithoutQueryingUia()
    {
        var uia = new FakeUia(Item("保存", "Button"));
        var resolver = new LocalShellTargetResolver(
            uia, new FakeFolders(null), new SilentLog(), _root, _root);

        var result = resolver.Resolve(1, 1, new TargetContext
        {
            TargetType = TargetType.Window,
            ProcessName = "notepad",
            Hwnd = 88,
            Source = "win32",
        });

        Assert.Null(result);
        Assert.Equal(0, uia.QueryCount);
    }

    private static TargetContext Item(string name, string controlType) => new()
    {
        TargetType = TargetType.UiElement,
        UiaName = name,
        UiaControlType = controlType,
        ScreenRect = new RectI(10, 20, 80, 40),
        Source = "uia",
    };

    private static TargetContext ExplorerWindow() => new()
    {
        TargetType = TargetType.Window,
        ProcessName = "explorer",
        Hwnd = 42,
        Source = "win32",
    };

    private sealed class FakeFolders(string? path) : IShellWindowPathProvider
    {
        public string? TryGetFolderPath(long hwnd) => path;
    }

    private sealed class FakeUia(TargetContext? target) : IUiAutomation
    {
        public int QueryCount { get; private set; }
        public TargetContext? ElementFromPoint(int x, int y)
        {
            QueryCount++;
            return target;
        }
        public bool ClickElement(TargetContext value) => false;
        public bool InputText(TargetContext value, string text) => false;
        public string? GetElementText(TargetContext value) => null;
        public bool FocusWindow(long hwnd) => false;
        public string? GetWindowProcessName(long hwnd) => null;
    }

    private sealed class SilentLog : ILog
    {
        public void Debug(string msg) { }
        public void Info(string msg) { }
        public void Warn(string msg) { }
        public void Error(string msg, Exception? ex = null) { }
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
