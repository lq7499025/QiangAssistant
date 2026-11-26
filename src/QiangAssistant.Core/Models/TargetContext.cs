namespace QiangAssistant.Core;

/// <summary>
/// 统一 Target 模型。AI 不需要关心目标是怎么被识别出来的（Win32/UIA/DOM/OCR）。
/// </summary>
public sealed class TargetContext
{
    public TargetType TargetType { get; set; }

    public string? ProcessName { get; set; }
    public string? ProcessPath { get; set; }
    public string? WindowTitle { get; set; }
    public long Hwnd { get; set; }

    /// <summary>单文件/文件夹路径。</summary>
    public string? FilePath { get; set; }

    /// <summary>多文件拖拽时的全部路径（FilePath 为第一个）。</summary>
    public List<string> FilePaths { get; set; } = new();

    /// <summary>屏幕矩形（物理像素）。</summary>
    public RectI ScreenRect { get; set; }

    // ---- UI Automation (Level 2) ----
    public string? UiaName { get; set; }
    public string? UiaControlType { get; set; }
    public string? AutomationId { get; set; }
    public bool UiaIsEnabled { get; set; } = true;

    // ---- Browser DOM (Level 3) ----
    public string? BrowserUrl { get; set; }
    public string? BrowserTitle { get; set; }
    public string? DomTag { get; set; }
    public string? DomText { get; set; }
    public Dictionary<string, string> DomAttributes { get; set; } = new();
    public string? ImageUrl { get; set; }
    public string? VideoUrl { get; set; }

    // ---- OCR / Vision (Level 4) ----
    public string? OcrText { get; set; }

    /// <summary>识别置信度 0~1。</summary>
    public double Confidence { get; set; } = 1.0;

    /// <summary>选中层级：win32 / uia / dom / ocr。</summary>
    public string Source { get; set; } = "";

    /// <summary>给用户看的简短标签，例如「Chrome — 网页图片」「001.mp4」。</summary>
    public string Display()
    {
        switch (TargetType)
        {
            case TargetType.File:
            {
                var fileName = Path.GetFileName(FilePath ?? "");
                var label = FileTypes.Detect(FilePath ?? "") switch
                {
                    FileCategory.Image => "图片",
                    FileCategory.Excel => "Excel 表格",
                    FileCategory.Pdf => "PDF",
                    FileCategory.Word => "Word 文档",
                    FileCategory.Ppt => "PowerPoint",
                    FileCategory.Video => "视频",
                    FileCategory.Audio => "音频",
                    FileCategory.Archive => "压缩包",
                    FileCategory.Ebook => "电子书",
                    _ => "文件",
                };
                return string.IsNullOrWhiteSpace(fileName) ? label : $"{label} · {fileName}";
            }
            case TargetType.Folder:
            {
                var folderName = Path.GetFileName((FilePath ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                return string.IsNullOrWhiteSpace(folderName) ? "文件夹" : $"文件夹 · {folderName}";
            }
            case TargetType.BrowserElement:
                if (!string.IsNullOrEmpty(ImageUrl)) return "网页图片";
                if (!string.IsNullOrEmpty(VideoUrl)) return "网页视频";
                if (DomTag is "INPUT" or "TEXTAREA") return "网页输入框";
                if (DomTag == "BUTTON" || DomTag == "A") return string.IsNullOrEmpty(DomText) ? $"网页{DomTag}" : $"「{Truncate(DomText!, 12)}」";
                return DomTag is { Length: > 0 } ? $"网页元素 {DomTag}" : "网页元素";
            case TargetType.UiElement:
                return string.IsNullOrEmpty(UiaName) ? $"{ProcessName} 控件" : $"{Truncate(UiaName!, 14)}({UiaControlType})";
            case TargetType.Window:
                return string.IsNullOrEmpty(WindowTitle) ? (ProcessName ?? "窗口") : Truncate(WindowTitle!, 20);
            case TargetType.ScreenRegion:
                return "屏幕区域";
            default:
                return "未知目标";
        }
    }

    public Dictionary<string, object?> Describe() => new()
    {
        ["targetType"] = TargetType.ToString(),
        ["processName"] = ProcessName,
        ["windowTitle"] = WindowTitle,
        ["hwnd"] = Hwnd,
        ["filePath"] = FilePath,
        ["screenRect"] = ScreenRect.ToString(),
        ["uiaName"] = UiaName,
        ["uiaControlType"] = UiaControlType,
        ["automationId"] = AutomationId,
        ["browserUrl"] = BrowserUrl,
        ["domTag"] = DomTag,
        ["domText"] = DomText,
        ["imageUrl"] = ImageUrl,
        ["videoUrl"] = VideoUrl,
        ["ocrText"] = string.IsNullOrWhiteSpace(OcrText) ? null : OcrText!.Length > 300 ? OcrText![..300] : OcrText,
        ["source"] = Source,
        ["confidence"] = Confidence,
    };

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
