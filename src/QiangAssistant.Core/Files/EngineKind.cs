namespace QiangAssistant.Core;

/// <summary>
/// 能力所依赖的外部引擎。None = 纯进程内（SkiaSharp/PdfSharp/PDFtoImage），零安装。
/// 运行时是否真的可用由 Tools 层注入的探针决定（Core 不做探测）。
/// </summary>
public enum EngineKind
{
    None,
    FFmpeg,
    LibreOffice,

    /// <summary>Word/WPS COM 或 LibreOffice，任一可用即可（办公文档转 PDF）。</summary>
    OfficeConverter,
    SevenZip,
    Ghostscript,
    ChromiumPrint,
    Calibre,
}

public static class EngineHints
{
    /// <summary>灰显时给人看的中文原因。安装版自带 FFmpeg/LibreOffice/7-Zip，所以不让人去另装，只说重新装一遍。</summary>
    public static string Describe(EngineKind engine) => engine switch
    {
        EngineKind.FFmpeg => "需要 FFmpeg（音视频转码）。强哥小秘已内置该组件，看不到它请重新运行安装程序修复。",
        EngineKind.LibreOffice => "需要 LibreOffice（办公文档转 PDF）。强哥小秘已内置该组件，看不到它请重新运行安装程序修复。",
        EngineKind.OfficeConverter => "需要 Word/WPS 或 LibreOffice 才能转 PDF。强哥小秘已内置 LibreOffice，看不到它请重新运行安装程序修复。",
        EngineKind.SevenZip => "需要 7-Zip（解压 7z/RAR）。强哥小秘已内置该组件，看不到它请重新运行安装程序修复。",
        EngineKind.Ghostscript => "需要 Ghostscript 才能压缩 PDF，强哥小秘的安装包未附带该组件。",
        EngineKind.ChromiumPrint => "需要浏览器内核组件，当前安装包未附带；格式转换、图片、文档等其他功能不受影响。",
        EngineKind.Calibre => "该格式需要 Calibre 才能处理，当前版本不支持。",
        _ => "当前不可用。",
    };

    /// <summary>可复制的安装命令；只对「安装包确实没带」的引擎给，自带的说了反而让人去装重复的东西。</summary>
    public static string? InstallCommand(EngineKind engine) => engine switch
    {
        EngineKind.Ghostscript => "winget install --id ArtifexSoftware.GhostScript -e",
        EngineKind.Calibre => "winget install --id calibreapp.calibre -e",
        _ => null,
    };
}
