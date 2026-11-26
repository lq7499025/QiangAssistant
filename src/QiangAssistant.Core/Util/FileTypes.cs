namespace QiangAssistant.Core;

public enum FileCategory
{
    Folder,
    Image,
    Video,
    Audio,
    Pdf,
    Word,
    Excel,
    Ppt,
    Text,
    Archive,
    Other,

    /// <summary>电子书（epub/mobi/azw3/fb2）。历史上落在 Archive 里，只会得到「打包为 ZIP」。</summary>
    Ebook,
}

/// <summary>扩展名分类兜底；真实文件识别由 FileInspector 负责。</summary>
public static class FileTypes
{
    private static readonly Dictionary<FileCategory, string[]> Map = new()
    {
        [FileCategory.Image] = new[] { ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif", ".tif", ".tiff" },
        [FileCategory.Video] = new[] { ".mp4", ".mov", ".mkv", ".webm", ".avi", ".flv", ".wmv", ".m4v", ".ts" },
        [FileCategory.Audio] = new[] { ".mp3", ".m4a", ".aac", ".wav", ".flac", ".ogg", ".opus" },
        [FileCategory.Pdf] = new[] { ".pdf" },
        [FileCategory.Word] = new[] { ".docx", ".doc" },
        [FileCategory.Excel] = new[] { ".xlsx", ".xls", ".csv" },
        [FileCategory.Ppt] = new[] { ".pptx", ".ppt" },
        [FileCategory.Text] = new[] { ".txt", ".md", ".json", ".xml", ".html", ".htm", ".cs", ".py", ".js", ".log" },
        [FileCategory.Archive] = new[] { ".zip", ".7z", ".rar", ".tar", ".gz" },
        [FileCategory.Ebook] = new[] { ".epub", ".mobi", ".azw3", ".azw", ".fb2" },
    };

    public static FileCategory Detect(string path)
    {
        if (Directory.Exists(path)) return FileCategory.Folder;
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (string.IsNullOrEmpty(extension)) return FileCategory.Other;
        foreach (var (category, extensions) in Map)
            if (extensions.Contains(extension)) return category;
        return FileCategory.Other;
    }

    public static bool IsImage(string path) => Detect(path) == FileCategory.Image;
    public static bool IsVideo(string path) => Detect(path) == FileCategory.Video;
}
