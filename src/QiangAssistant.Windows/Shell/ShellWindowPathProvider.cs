using System.IO;
using System.Runtime.InteropServices;
using QiangAssistant.Core;

namespace QiangAssistant.Windows.Shell;

/// <summary>Reads the filesystem folder represented by a File Explorer window.</summary>
public sealed class ShellWindowPathProvider : IShellWindowPathProvider
{
    private readonly ILog _log;

    public ShellWindowPathProvider(ILog log) => _log = log;

    public string? TryGetFolderPath(long hwnd)
    {
        if (hwnd == 0)
            return null;

        object? shell = null;
        object? windows = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is null)
                return null;

            shell = Activator.CreateInstance(shellType);
            if (shell is null)
                return null;

            dynamic shellDynamic = shell;
            windows = shellDynamic.Windows();
            dynamic windowsDynamic = windows;
            var count = Convert.ToInt32(windowsDynamic.Count);

            for (var index = 0; index < count; index++)
            {
                object? window = null;
                object? document = null;
                object? folder = null;
                object? self = null;
                try
                {
                    window = windowsDynamic.Item(index);
                    if (window is null)
                        continue;
                    dynamic windowDynamic = window;
                    if (Convert.ToInt64(windowDynamic.HWND) != hwnd)
                        continue;

                    document = windowDynamic.Document;
                    if (document is null) return null;
                    dynamic documentDynamic = document;
                    folder = documentDynamic.Folder;
                    if (folder is null) return null;
                    dynamic folderDynamic = folder;
                    self = folderDynamic.Self;
                    if (self is null) return null;
                    dynamic selfDynamic = self;
                    var path = Convert.ToString(selfDynamic.Path)?.Trim();
                    if (!string.IsNullOrWhiteSpace(path) &&
                        Path.IsPathFullyQualified(path) &&
                        Directory.Exists(path))
                        return Path.GetFullPath(path);

                    return null;
                }
                finally
                {
                    ReleaseCom(self);
                    ReleaseCom(folder);
                    ReleaseCom(document);
                    ReleaseCom(window);
                }
            }
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or IOException or InvalidCastException)
        {
            _log.Debug($"读取资源管理器目录失败: {ex.Message}");
        }
        catch (Exception ex)
        {
            // Shell automation can expose provider-specific runtime exceptions. Target picking must fall back safely.
            _log.Debug($"Shell 窗口查询不可用: {ex.Message}");
        }
        finally
        {
            ReleaseCom(windows);
            ReleaseCom(shell);
        }

        return null;
    }

    private static void ReleaseCom(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
        {
            try { _ = Marshal.FinalReleaseComObject(value); }
            catch (InvalidComObjectException) { }
        }
    }
}
