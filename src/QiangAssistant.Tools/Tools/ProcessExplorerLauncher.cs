using System.Diagnostics;
using QiangAssistant.Core;

namespace QiangAssistant.Tools.Tools;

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
