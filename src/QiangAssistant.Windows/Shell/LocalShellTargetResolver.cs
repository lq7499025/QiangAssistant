using System.IO;
using System.Runtime.InteropServices;
using QiangAssistant.Core;

namespace QiangAssistant.Windows.Shell;

/// <summary>Resolves a Desktop or File Explorer UI item to one unique local filesystem path.</summary>
public sealed class LocalShellTargetResolver : ILocalShellTargetResolver
{
    private static readonly HashSet<string> ItemControlTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "ListItem", "TreeItem", "DataItem", "Button",
    };

    private readonly IUiAutomation _uia;
    private readonly IShellWindowPathProvider _folders;
    private readonly ILog _log;
    private readonly string _userDesktop;
    private readonly string _commonDesktop;

    public LocalShellTargetResolver(
        IUiAutomation uia,
        IShellWindowPathProvider folders,
        ILog log,
        string? userDesktop = null,
        string? commonDesktop = null)
    {
        _uia = uia;
        _folders = folders;
        _log = log;
        _userDesktop = userDesktop ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        _commonDesktop = commonDesktop ?? Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
    }

    public TargetContext? Resolve(int physicalX, int physicalY, TargetContext windowContext)
    {
        try
        {
            var roots = GetRoots(windowContext)
                .Where(Directory.Exists)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (roots.Length == 0)
                return null;

            var item = _uia.ElementFromPoint(physicalX, physicalY);
            if (item is null ||
                item.TargetType != TargetType.UiElement ||
                string.IsNullOrWhiteSpace(item.UiaName) ||
                string.IsNullOrWhiteSpace(item.UiaControlType) ||
                item.ScreenRect.IsEmpty ||
                !ItemControlTypes.Contains(item.UiaControlType))
                return null;

            var candidates = roots
                .SelectMany(EnumerateDirectChildren)
                .Take(5000)
                .ToArray();

            var path = ShellItemPathMatcher.TryMatch(item.UiaName, candidates);
            if (path is null)
                return null;

            return new TargetContext
            {
                TargetType = Directory.Exists(path) ? TargetType.Folder : TargetType.File,
                FilePath = path,
                FilePaths = [path],
                ScreenRect = item.ScreenRect,
                UiaName = item.UiaName,
                UiaControlType = item.UiaControlType,
                AutomationId = item.AutomationId,
                UiaIsEnabled = item.UiaIsEnabled,
                Hwnd = windowContext.Hwnd,
                ProcessName = windowContext.ProcessName,
                ProcessPath = windowContext.ProcessPath,
                WindowTitle = windowContext.WindowTitle,
                Source = "shell",
                Confidence = 0.98,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException)
        {
            _log.Debug($"Shell 文件目标解析失败: {ex.Message}");
            return null;
        }
    }

    private IEnumerable<string> GetRoots(TargetContext windowContext)
    {
        if (windowContext.TargetType == TargetType.ScreenRegion)
            return [_userDesktop, _commonDesktop];

        if (!string.Equals(windowContext.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase))
            return [];

        var folder = _folders.TryGetFolderPath(windowContext.Hwnd);
        return string.IsNullOrWhiteSpace(folder) ? [] : [folder];
    }

    private static IEnumerable<string> EnumerateDirectChildren(string root) =>
        Directory.EnumerateFileSystemEntries(root, "*", SearchOption.TopDirectoryOnly);
}
