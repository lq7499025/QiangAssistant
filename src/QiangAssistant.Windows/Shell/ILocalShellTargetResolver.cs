using QiangAssistant.Core;

namespace QiangAssistant.Windows.Shell;

public interface ILocalShellTargetResolver
{
    TargetContext? Resolve(int physicalX, int physicalY, TargetContext windowContext);
}

public interface IShellWindowPathProvider
{
    string? TryGetFolderPath(long hwnd);
}
