namespace QiangAssistant.Core;

/// <summary>
/// 随安装包一起携带的引擎，落在安装目录下的 tools\ 子目录。
/// 各服务的探测顺序统一为「设置里手填的路径 → 自带 → 系统」：机器上装了别的版本也不会改变本机的转换行为。
/// </summary>
public static class BundledTools
{
    /// <summary>引擎根目录；QIANG_TOOLS_DIR 让装机验收/排障时能把整包指到别处，普通用户不用设。</summary>
    public static string Root
    {
        get
        {
            var configured = Environment.GetEnvironmentVariable("QIANG_TOOLS_DIR");
            return string.IsNullOrWhiteSpace(configured)
                ? Path.Combine(AppContext.BaseDirectory, "tools")
                : configured;
        }
    }

    /// <summary>自带引擎的可执行文件路径；未随包发行时返回 null。</summary>
    public static string? Find(params string[] relativeParts)
    {
        var full = Path.Combine(Root, Path.Combine(relativeParts));
        return File.Exists(full) ? full : null;
    }
}
