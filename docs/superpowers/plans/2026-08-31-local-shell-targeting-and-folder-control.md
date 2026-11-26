# Local Shell Targeting and Folder Control Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make the qiang leaf resolve desktop and File Explorer items to real local paths, then add deterministic text/voice commands for opening drives and folders.

**Architecture:** A pure Core parser turns explicit Chinese Windows-folder phrases into canonical paths. A testable Windows Shell resolver combines UI Automation hit data with Explorer/Desktop directory context, returns `TargetType.File` or `TargetType.Folder`, and feeds the existing `FileInspector` and capability menu. `OpenFolderTool` gains an injected Explorer launcher so routing and process arguments can be tested without opening real windows.

**Tech Stack:** C# 12, .NET 8, WPF, FlaUI UIA3, Windows Shell COM automation, xUnit 2.9.2.

**Spec:** `docs/superpowers/specs/2026-08-31-local-shell-targeting-and-folder-control-design.md`

## Global Constraints

- Windows 10/11 x64 and .NET 8 remain the runtime baseline.
- Do not add a browser extension or ordinary Chrome/Edge media download in this phase.
- Shell resolution must never delete, rename, move, copy, or modify a user file.
- Resolve only the current Explorer folder or Desktop's direct children; never recursively scan a drive.
- A path must be a unique local filesystem match. Ambiguity returns no file target instead of guessing.
- File contents stay local and continue through the existing `FileInspector` and `FileCapabilityCatalog`.
- Preserve existing UIA, Win32-window, browser-DOM, and OCR fallback behavior when Shell resolution cannot produce a path.
- New behavior follows test-first red-green-refactor cycles.
- If Git identity is still unavailable, keep changes staged and report the exact commit failure instead of inventing an identity.

---

## File Map

- Create `src/QiangAssistant.Core/Files/LocalFolderCommandParser.cs`: pure parser for explicit drive/folder commands.
- Modify `src/QiangAssistant.Core/Abstractions/PlatformAbstractions.cs`: add optional `IExplorerLauncher` service.
- Modify `src/QiangAssistant.Core/Router/TaskRouter.cs`: route parsed folder commands before generic app launching.
- Modify `src/QiangAssistant.Tools/Tools/FileTools.cs`: let `OpenFolderTool` consume a target path or explicit `path` parameter.
- Create `src/QiangAssistant.Tools/Tools/ProcessExplorerLauncher.cs`: safe `ProcessStartInfo.ArgumentList` implementation.
- Create `src/QiangAssistant.Windows/Shell/ILocalShellTargetResolver.cs`: Shell target and folder-context contracts.
- Create `src/QiangAssistant.Windows/Shell/ShellItemPathMatcher.cs`: unique hidden-extension-aware path matching.
- Create `src/QiangAssistant.Windows/Shell/ShellWindowPathProvider.cs`: match Explorer HWND to current filesystem folder through Shell COM.
- Create `src/QiangAssistant.Windows/Shell/LocalShellTargetResolver.cs`: coordinate/UIA/Shell orchestration.
- Modify `src/QiangAssistant.Windows/TargetIdentifier.cs`: put Shell files before screen/UIA fallback.
- Modify `src/QiangAssistant.Core/Models/TargetContext.cs`: add useful local-file hover labels.
- Modify `src/QiangAssistant.App/Picker/TargetPickerController.cs`: send resolved files directly to the dynamic file menu.
- Modify `src/QiangAssistant.App/App.xaml.cs`: compose resolver and Explorer launcher.
- Create `tests/QiangAssistant.Tests/LocalFolderCommandParserTests.cs`.
- Create `tests/QiangAssistant.Tests/ShellItemPathMatcherTests.cs`.
- Create `tests/QiangAssistant.Tests/LocalShellTargetResolverTests.cs`.
- Modify `tests/QiangAssistant.Tests/TaskRouterTests.cs` and `ServiceTests.cs`.

### Task 1: Parse Explicit Local Folder Commands

**Files:**
- Create: `src/QiangAssistant.Core/Files/LocalFolderCommandParser.cs`
- Create: `tests/QiangAssistant.Tests/LocalFolderCommandParserTests.cs`
- Modify: `src/QiangAssistant.Core/Router/TaskRouter.cs`
- Modify: `tests/QiangAssistant.Tests/TaskRouterTests.cs`

**Interfaces:**
- Consumes: natural-language text passed to `TaskRouter.Parse`.
- Produces: `LocalFolderCommandParser.TryParse(string text)` returning a canonical absolute directory path or `null`; `TaskRouter` intent `file.open_folder` with `Parameters["path"]`.

- [ ] **Step 1: Write parser tests first**

```csharp
public sealed class LocalFolderCommandParserTests
{
    [Theory]
    [InlineData("打开 D 盘", @"D:\")]
    [InlineData(@"打开 D:\资料", @"D:\资料")]
    [InlineData("打开D盘的资料文件夹", @"D:\资料")]
    [InlineData(@"打开 D 盘的项目\合同文件夹", @"D:\项目\合同")]
    public void ParsesExplicitWindowsFolderCommands(string text, string expected) =>
        Assert.Equal(expected, LocalFolderCommandParser.TryParse(text));

    [Theory]
    [InlineData("打开资源管理器")]
    [InlineData("打开一个文件夹")]
    [InlineData("删除 D 盘资料")]
    public void RejectsCommandsWithoutAnExplicitFolderPath(string text) =>
        Assert.Null(LocalFolderCommandParser.TryParse(text));
}
```

- [ ] **Step 2: Run the parser tests and verify RED**

Run:

```powershell
dotnet test tests/QiangAssistant.Tests/QiangAssistant.Tests.csproj --no-restore --filter FullyQualifiedName~LocalFolderCommandParserTests
```

Expected: compilation fails because `LocalFolderCommandParser` does not exist.

- [ ] **Step 3: Implement the minimal parser**

Create a static parser that:

```csharp
public static class LocalFolderCommandParser
{
    public static string? TryParse(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || !Regex.IsMatch(text, @"打开|进入|定位到")) return null;
        if (Regex.IsMatch(text, @"删除|清空|格式化")) return null;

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
        if (tail.Split('\\', StringSplitOptions.RemoveEmptyEntries).Contains("..")) return null;
        if (tail.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return null;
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
```

Do not call `Directory.EnumerateDirectories` or recursively search.

- [ ] **Step 4: Run parser tests and verify GREEN**

Run the Step 2 command. Expected: all parser tests pass.

- [ ] **Step 5: Add failing router tests**

Add these assertions to `TaskRouterTests.cs` using the existing registry helper:

```csharp
[Theory]
[InlineData("打开 D 盘", @"D:\")]
[InlineData("打开D盘的资料文件夹", @"D:\资料")]
public void RoutesFolderCommandsBeforeGenericAppLaunch(string text, string expected)
{
    var intent = Router().Parse(text, [], []);
    Assert.NotNull(intent);
    Assert.Equal("file.open_folder", intent!.ToolId);
    Assert.Equal(expected, intent.Parameters["path"]);
}
```

- [ ] **Step 6: Run router tests and verify RED**

Run:

```powershell
dotnet test tests/QiangAssistant.Tests/QiangAssistant.Tests.csproj --no-restore --filter "FullyQualifiedName~RoutesFolderCommandsBeforeGenericAppLaunch"
```

Expected: route is null or resolves to generic Explorer launch.

- [ ] **Step 7: Route folder commands before app matching**

At the start of `ParseSystemCommand`, add:

```csharp
if (LocalFolderCommandParser.TryParse(text) is { } folderPath)
    return new ParsedIntent
    {
        ToolId = "file.open_folder",
        Parameters = new() { ["path"] = folderPath },
        Say = $"准备打开文件夹 {folderPath}。",
    };
```

Keep existing “打开资源管理器” and application aliases unchanged.

- [ ] **Step 8: Run parser, router, and full tests**

Run:

```powershell
dotnet test tests/QiangAssistant.Tests/QiangAssistant.Tests.csproj --no-restore --filter "FullyQualifiedName~LocalFolderCommandParserTests|FullyQualifiedName~RoutesFolderCommandsBeforeGenericAppLaunch"
dotnet test QiangAssistant.sln --configuration Debug --no-restore --verbosity minimal
```

Expected: all tests pass.

- [ ] **Step 9: Commit Task 1**

```powershell
git add src/QiangAssistant.Core/Files/LocalFolderCommandParser.cs src/QiangAssistant.Core/Router/TaskRouter.cs tests/QiangAssistant.Tests/LocalFolderCommandParserTests.cs tests/QiangAssistant.Tests/TaskRouterTests.cs
git commit -m "feat: route explicit local folder commands"
```

### Task 2: Open Folders Through a Testable Explorer Launcher

**Files:**
- Modify: `src/QiangAssistant.Core/Abstractions/PlatformAbstractions.cs`
- Create: `src/QiangAssistant.Tools/Tools/ProcessExplorerLauncher.cs`
- Modify: `src/QiangAssistant.Tools/Tools/FileTools.cs:955-973`
- Modify: `src/QiangAssistant.App/App.xaml.cs`
- Modify: `tests/QiangAssistant.Tests/ServiceTests.cs`

**Interfaces:**
- Consumes: a target path, `Parameters["path"]`, or legacy `Parameters["file"]`.
- Produces: `IExplorerLauncher.OpenDirectory(string path)` and `SelectFile(string path)`; `OpenFolderTool` with deterministic success/failure behavior.

- [ ] **Step 1: Write failing launcher/tool tests**

```csharp
[Fact]
public async Task OpenFolderToolUsesExplicitPathWhenNoTargetExists()
{
    var dir = Directory.CreateTempSubdirectory("qiang_open_").FullName;
    var launcher = new RecordingExplorerLauncher();
    try
    {
        var tool = new OpenFolderTool(new ToolServices
        {
            Log = new StubLog(), Settings = new AppSettings(), Explorer = launcher,
        });
        var result = await tool.ExecuteAsync(new ToolRequest
        {
            ToolId = tool.Id,
            Parameters = new() { ["path"] = dir },
        }, null, CancellationToken.None);
        Assert.True(result.Success, result.Error);
        Assert.Equal(dir, launcher.OpenedDirectory);
        Assert.Null(launcher.SelectedFile);
    }
    finally { Directory.Delete(dir); }
}

[Fact]
public async Task OpenFolderToolSelectsAFileTarget()
{
    var file = Path.GetTempFileName();
    var launcher = new RecordingExplorerLauncher();
    try
    {
        var tool = new OpenFolderTool(new ToolServices
        {
            Log = new StubLog(), Settings = new AppSettings(), Explorer = launcher,
        });
        var result = await tool.ExecuteAsync(new ToolRequest
        {
            ToolId = tool.Id,
            Targets = [new TargetContext { TargetType = TargetType.File, FilePath = file }],
        }, null, CancellationToken.None);
        Assert.True(result.Success, result.Error);
        Assert.Equal(file, launcher.SelectedFile);
    }
    finally { File.Delete(file); }
}

private sealed class RecordingExplorerLauncher : IExplorerLauncher
{
    public string? OpenedDirectory { get; private set; }
    public string? SelectedFile { get; private set; }
    public void OpenDirectory(string path) => OpenedDirectory = path;
    public void SelectFile(string path) => SelectedFile = path;
}
```

- [ ] **Step 2: Run tests and verify RED**

Run:

```powershell
dotnet test tests/QiangAssistant.Tests/QiangAssistant.Tests.csproj --no-restore --filter "FullyQualifiedName~OpenFolderToolUsesExplicitPathWhenNoTargetExists|FullyQualifiedName~OpenFolderToolSelectsAFileTarget"
```

Expected: `ToolServices.Explorer` and `IExplorerLauncher` do not exist, or the explicit path is ignored.

- [ ] **Step 3: Add the launcher contract and Windows process implementation**

Add to `PlatformAbstractions.cs`:

```csharp
public interface IExplorerLauncher
{
    void OpenDirectory(string path);
    void SelectFile(string path);
}
```

Add `public IExplorerLauncher? Explorer { get; init; }` to `ToolServices`.

Create `ProcessExplorerLauncher`:

```csharp
public sealed class ProcessExplorerLauncher : IExplorerLauncher
{
    public void OpenDirectory(string path) => Start(path, select: false);
    public void SelectFile(string path) => Start(path, select: true);

    public static ProcessStartInfo BuildStartInfo(string path, bool select)
    {
        var info = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
        info.ArgumentList.Add(select ? $"/select,{path}" : path);
        return info;
    }

    private static void Start(string path, bool select) =>
        Process.Start(BuildStartInfo(path, select));
}
```

Assert `BuildStartInfo(@"D:\含 空格\报表.xlsx", true).ArgumentList` contains exactly one value: `/select,D:\含 空格\报表.xlsx`. This locks the Explorer syntax without launching a process.

- [ ] **Step 4: Update `OpenFolderTool` path resolution**

Use:

```csharp
var path = r.FirstFilePath()
    ?? r.GetParam<string?>("path", null)
    ?? r.GetParam<string?>("file", null);
if (string.IsNullOrWhiteSpace(path))
    return Task.FromResult(ToolResult.Fail("缺少要打开的文件夹路径。"));

var launcher = Services.Explorer ?? new ProcessExplorerLauncher();
if (Directory.Exists(path))
{
    launcher.OpenDirectory(path);
    return Task.FromResult(ToolResult.Ok($"已打开文件夹 {Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar))}."));
}
if (File.Exists(path))
{
    launcher.SelectFile(path);
    return Task.FromResult(ToolResult.Ok("已打开所在文件夹并选中文件。"));
}
return Task.FromResult(ToolResult.Fail($"路径不存在：{path}"));
```

- [ ] **Step 5: Inject the launcher in the App composition root**

Set `Explorer = new ProcessExplorerLauncher()` in `_services` inside `App.xaml.cs`. CLI/test callers may leave it null and receive the safe default only when they deliberately execute this tool.

- [ ] **Step 6: Run focused and full tests**

Run the Step 2 command, then:

```powershell
dotnet test QiangAssistant.sln --configuration Debug --no-restore --verbosity minimal
```

Expected: all tests pass without opening Explorer during unit tests.

- [ ] **Step 7: Commit Task 2**

```powershell
git add src/QiangAssistant.Core/Abstractions/PlatformAbstractions.cs src/QiangAssistant.Tools/Tools/ProcessExplorerLauncher.cs src/QiangAssistant.Tools/Tools/FileTools.cs src/QiangAssistant.App/App.xaml.cs tests/QiangAssistant.Tests/ServiceTests.cs
git commit -m "feat: open explicit folders safely"
```

### Task 3: Match Shell Display Names to Unique Paths

**Files:**
- Create: `src/QiangAssistant.Windows/Shell/ShellItemPathMatcher.cs`
- Create: `tests/QiangAssistant.Tests/ShellItemPathMatcherTests.cs`

**Interfaces:**
- Consumes: UIA display name and direct-child candidate paths.
- Produces: `ShellItemPathMatcher.TryMatch(string displayName, IEnumerable<string> candidates)` returning one canonical path or `null`.

- [ ] **Step 1: Write matcher tests**

```csharp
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
        File.WriteAllBytes(xlsx, []); File.WriteAllBytes(csv, []);
        Assert.Null(ShellItemPathMatcher.TryMatch("季度报表", [xlsx, csv]));
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }
}
```

- [ ] **Step 2: Run tests and verify RED**

Run:

```powershell
dotnet test tests/QiangAssistant.Tests/QiangAssistant.Tests.csproj --no-restore --filter FullyQualifiedName~ShellItemPathMatcherTests
```

Expected: compilation fails because the matcher does not exist.

- [ ] **Step 3: Implement unique matching**

Normalize the UIA name with `Trim()`. For each existing direct child, compare case-insensitively against:

```csharp
Directory.Exists(path) ? Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar))
                       : Path.GetFileName(path)
```

If no exact match exists, compare the display name with `Path.GetFileNameWithoutExtension(path)` for files. Return only when exactly one distinct full path matches. Cap materialization at 5,000 candidates and use `Path.GetFullPath` before returning.

- [ ] **Step 4: Run matcher and full tests**

Run the Step 2 command followed by the full solution test command. Expected: all pass.

- [ ] **Step 5: Commit Task 3**

```powershell
git add src/QiangAssistant.Windows/Shell/ShellItemPathMatcher.cs tests/QiangAssistant.Tests/ShellItemPathMatcherTests.cs
git commit -m "feat: match shell items to local paths"
```

### Task 4: Resolve Desktop and Explorer Items Before Screen Fallback

**Files:**
- Create: `src/QiangAssistant.Windows/Shell/ILocalShellTargetResolver.cs`
- Create: `src/QiangAssistant.Windows/Shell/ShellWindowPathProvider.cs`
- Create: `src/QiangAssistant.Windows/Shell/LocalShellTargetResolver.cs`
- Modify: `src/QiangAssistant.Windows/TargetIdentifier.cs`
- Modify: `src/QiangAssistant.App/App.xaml.cs`
- Create: `tests/QiangAssistant.Tests/LocalShellTargetResolverTests.cs`

**Interfaces:**
- Consumes: `IUiAutomation.ElementFromPoint`, WindowFinder's `TargetContext`, Explorer HWND, Desktop directories.
- Produces: `ILocalShellTargetResolver.Resolve(int physicalX, int physicalY, TargetContext windowContext)` returning a file/folder `TargetContext` or `null`.

- [ ] **Step 1: Define fakes and failing resolver tests**

```csharp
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
    TargetType = TargetType.Window, ProcessName = "explorer", Hwnd = 42, Source = "win32",
};

private sealed class FakeFolders(string? path) : IShellWindowPathProvider
{
    public string? TryGetFolderPath(long hwnd) => path;
}

private sealed class FakeUia(TargetContext? target) : IUiAutomation
{
    public TargetContext? ElementFromPoint(int x, int y) => target;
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
```

- [ ] **Step 2: Run resolver tests and verify RED**

Run:

```powershell
dotnet test tests/QiangAssistant.Tests/QiangAssistant.Tests.csproj --no-restore --filter FullyQualifiedName~LocalShellTargetResolverTests
```

Expected: resolver contracts do not exist.

- [ ] **Step 3: Add Shell contracts**

```csharp
public interface ILocalShellTargetResolver
{
    TargetContext? Resolve(int physicalX, int physicalY, TargetContext windowContext);
}

public interface IShellWindowPathProvider
{
    string? TryGetFolderPath(long hwnd);
}
```

Keep both in `QiangAssistant.Windows.Shell`; they are platform contracts, not general Core abstractions.

- [ ] **Step 4: Implement Explorer HWND-to-folder lookup**

`ShellWindowPathProvider.TryGetFolderPath` creates `Shell.Application` through `Type.GetTypeFromProgID("Shell.Application")`, enumerates `Windows()`, compares each window's `HWND` to the supplied HWND, and reads `Document.Folder.Self.Path`. Accept only `Path.IsPathFullyQualified(path)` and `Directory.Exists(path)`. Release COM objects in `finally` with `Marshal.FinalReleaseComObject`; catch COM and access exceptions and return `null`.

- [ ] **Step 5: Implement `LocalShellTargetResolver`**

Constructor dependencies:

```csharp
public LocalShellTargetResolver(
    IUiAutomation uia,
    IShellWindowPathProvider folders,
    ILog log,
    string? userDesktop = null,
    string? commonDesktop = null)
```

Resolution algorithm:

1. Call `uia.ElementFromPoint(x, y)`.
2. Require `TargetType.UiElement`, nonempty `UiaName`, nonempty item-sized `ScreenRect`, and control type `ListItem`, `TreeItem`, `DataItem`, or `Button`.
3. For an Explorer window, obtain one filesystem folder from `folders.TryGetFolderPath(hwnd)` and enumerate only its direct files/directories.
4. For a `ScreenRegion` desktop context, enumerate only injected/current-user and common desktop roots.
5. Call `ShellItemPathMatcher.TryMatch`.
6. Return a new context with `TargetType` based on `Directory.Exists`, full `FilePath`, `FilePaths = [path]`, the UIA item rectangle/name/type, `Source = "shell"`, and confidence `0.98`.

Catch `IOException`, `UnauthorizedAccessException`, `COMException`, and project-disappeared races; log debug and return `null`.

- [ ] **Step 6: Put the resolver ahead of the existing desktop early-return**

Change `TargetIdentifier` constructor to receive `ILocalShellTargetResolver`. Immediately after `WindowFinder.WindowFromPointContext` returns a context, call:

```csharp
if (_shell.Resolve(physX, physY, win) is { } shellTarget)
    return shellTarget;
if (win.TargetType == TargetType.ScreenRegion)
    return win;
```

Do not change browser-DOM or generic UIA ordering after this block.

- [ ] **Step 7: Compose production dependencies**

In `App.xaml.cs`:

```csharp
var shellTargets = new LocalShellTargetResolver(
    _uia, new ShellWindowPathProvider(_log), _log);
_identifier = new TargetIdentifier(_uia, shellTargets, hwnd, _log);
```

- [ ] **Step 8: Run resolver, build, and full tests**

```powershell
dotnet test tests/QiangAssistant.Tests/QiangAssistant.Tests.csproj --no-restore --filter FullyQualifiedName~LocalShellTargetResolverTests
dotnet build QiangAssistant.sln --configuration Debug --no-restore --nologo
dotnet test QiangAssistant.sln --configuration Debug --no-restore --verbosity minimal
```

Expected: resolver tests and full suite pass; build has zero errors.

- [ ] **Step 9: Commit Task 4**

```powershell
git add src/QiangAssistant.Windows/Shell src/QiangAssistant.Windows/TargetIdentifier.cs src/QiangAssistant.App/App.xaml.cs tests/QiangAssistant.Tests/LocalShellTargetResolverTests.cs
git commit -m "feat: resolve desktop and explorer file targets"
```

### Task 5: Send Shell Targets to the Dynamic File Menu

**Files:**
- Modify: `src/QiangAssistant.Core/Models/TargetContext.cs`
- Modify: `src/QiangAssistant.App/Picker/TargetPickerController.cs:82-151`
- Modify: `tests/QiangAssistant.Tests/ModelTests.cs`
- Modify: `tests/QiangAssistant.Tests/FileCapabilityCatalogTests.cs`

**Interfaces:**
- Consumes: Shell `TargetContext` with `FilePath` and `ScreenRect`.
- Produces: category-aware hover labels, recent-context registration, and `BallController.ShowFileMenu` on leaf release.

- [ ] **Step 1: Write failing display and menu integration tests**

```csharp
[Theory]
[InlineData(@"C:\桌面\照片.png", "图片")]
[InlineData(@"C:\桌面\报表.xlsx", "Excel")]
public void LocalFileDisplayIncludesUsefulCategory(string path, string expected)
{
    var target = new TargetContext { TargetType = TargetType.File, FilePath = path, Source = "shell" };
    Assert.Contains(expected, target.Display());
}

[Fact]
public void ResolvedXlsxBuildsExcelMenuModel()
{
    var path = Path.Combine(Path.GetTempPath(), $"qiang_{Guid.NewGuid():N}.xlsx");
    try
    {
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("[Content_Types].xml");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("<Types><Override ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/></Types>");
        }
        var model = new FileMenuModelBuilder(new FileInspector(), FileCapabilityCatalog.CreateDefault())
            .Build([path], []);
        Assert.Equal(FileCategory.Excel, model.Files[0].Category);
        Assert.Contains(model.Actions, action => action.ToolId == "file.word_to_pdf");
    }
    finally
    {
        if (File.Exists(path)) File.Delete(path);
    }
}
```

- [ ] **Step 2: Run tests and verify RED**

Run:

```powershell
dotnet test tests/QiangAssistant.Tests/QiangAssistant.Tests.csproj --no-restore --filter "FullyQualifiedName~LocalFileDisplayIncludesUsefulCategory|FullyQualifiedName~ResolvedXlsxBuildsExcelMenuModel"
```

Expected: file display only contains the filename or the integration assertion is absent/fails.

- [ ] **Step 3: Add lightweight hover labels**

For `TargetType.File`, call extension-only `FileTypes.Detect` and prefix these labels without opening the file on every mouse move:

```csharp
FileCategory.Image => "图片",
FileCategory.Excel => "Excel 表格",
FileCategory.Pdf => "PDF",
FileCategory.Word => "Word 文档",
FileCategory.Ppt => "PowerPoint",
FileCategory.Video => "视频",
_ => "文件",
```

Return `$"{label} · {filename}"`; folder targets return `$"文件夹 · {name}"`. The post-release menu still uses content-aware `FileInspector`.

- [ ] **Step 4: Route file/folder completion before OCR**

In `TargetPickerController.End`, after browser-address handling and before the `ScreenRegion` branch:

```csharp
if (target.TargetType is TargetType.File or TargetType.Folder &&
    !string.IsNullOrWhiteSpace(target.FilePath))
{
    var paths = target.FilePaths.Count > 0 ? target.FilePaths : [target.FilePath];
    RecentContextStore.Instance.Record(paths, Array.Empty<string>());
    _ui.ShowFileMenu(paths);
    return;
}
```

This must not open the file or perform any operation automatically.

- [ ] **Step 5: Run focused and full tests**

Run Step 2, then the full solution test command. Expected: all pass.

- [ ] **Step 6: Commit Task 5**

```powershell
git add src/QiangAssistant.Core/Models/TargetContext.cs src/QiangAssistant.App/Picker/TargetPickerController.cs tests/QiangAssistant.Tests/ModelTests.cs tests/QiangAssistant.Tests/FileCapabilityCatalogTests.cs
git commit -m "feat: open file menus from leaf targets"
```

### Task 6: Verify, Deploy, and Perform Desktop Smoke Tests

**Files:**
- Modify if needed: `README.md`, `HANDOFF.md`
- Verify: `QiangAssistant.sln`, `scripts/test.ps1`, desktop shortcut.

**Interfaces:**
- Consumes: all previous tasks.
- Produces: current executable, updated shortcut, automated evidence, and honest GUI-smoke status.

- [ ] **Step 1: Restore, build, and run the complete suite**

```powershell
dotnet restore QiangAssistant.sln --nologo
dotnet build QiangAssistant.sln --configuration Debug --no-restore --nologo
dotnet test QiangAssistant.sln --configuration Debug --no-build --no-restore --nologo --verbosity minimal
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\test.ps1
```

Expected: restore/build exit 0, zero test failures, and real file smoke actions pass.

- [ ] **Step 2: Add a non-destructive folder-open CLI smoke fixture**

Use a temporary directory and a recording/fake launcher in tests; do not open Explorer from the automated CLI suite. The only real Explorer launches happen in the explicit desktop smoke step.

- [ ] **Step 3: Update documentation**

Document:

- Leaf-to-desktop/Explorer file recognition.
- Excel/image/folder hover labels and dynamic menus.
- “打开 D 盘/打开 D:\路径” examples.
- Virtual Shell locations and ambiguous hidden-extension names as known fallbacks.
- Browser-extension/download work explicitly deferred.

- [ ] **Step 4: Build and update the desktop shortcut**

```powershell
dotnet build src/QiangAssistant.App/QiangAssistant.App.csproj --configuration Debug --no-restore --nologo
powershell -NoProfile -ExecutionPolicy Bypass -File tools\make-shortcut.ps1
```

Read the `.lnk` back with `WScript.Shell` and verify `TargetPath` exists and uses `net8.0-windows10.0.19041.0`.

- [ ] **Step 5: Perform controlled Windows desktop smoke tests**

Use the computer-use skill and stop if user input or another automation session steals focus. Create only copied smoke fixtures in a dedicated workspace directory:

- valid PNG,
- minimal XLSX,
- ordinary text file,
- test folder.

Verify, without modifying source fixtures:

1. Leaf over each desktop icon highlights one item rather than the virtual screen.
2. Labels say 图片, Excel 表格, 文件, and 文件夹.
3. Releasing over PNG/XLSX/folder opens the matching dynamic menu.
4. Entering “打开 D 盘” opens `D:\`.
5. Entering an existing explicit test path opens that directory.
6. A nonexistent path returns a readable failure and does not open a guessed directory.

- [ ] **Step 6: Final Git checks and commit**

```powershell
git add README.md HANDOFF.md docs scripts src tests tools agent .gitignore Directory.Build.props QiangAssistant.sln
git diff --cached --check
git status --short --branch
git commit -m "feat: add local shell file targeting and folder control"
```

If identity is missing, preserve the staged tree and report:

```powershell
git config user.name "你的名字"
git config user.email "你的邮箱"
git commit -m "feat: add local shell file targeting and folder control"
```
