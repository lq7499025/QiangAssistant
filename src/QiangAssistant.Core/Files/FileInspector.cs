using System.IO.Compression;
using System.Text;

namespace QiangAssistant.Core;

public sealed class FileInspector : IFileInspector
{
    public IReadOnlyList<FileDescriptor> InspectMany(IEnumerable<string> paths) =>
        paths.Distinct(StringComparer.OrdinalIgnoreCase).Select(Inspect).ToList();

    public FileDescriptor Inspect(string path)
    {
        var full = Path.GetFullPath(path);
        if (Directory.Exists(full))
        {
            var directory = new DirectoryInfo(full);
            return new(full, true, FileCategory.Folder, "folder", "inode/directory",
                0, directory.LastWriteTimeUtc, 1.0, null);
        }

        if (!File.Exists(full))
            throw new FileNotFoundException("文件不存在。", full);

        var info = new FileInfo(full);
        var fallback = FileTypes.Detect(full);
        var extension = info.Extension.TrimStart('.').ToLowerInvariant();
        var detected = DetectContent(full);
        var category = detected?.Category ?? fallback;
        var format = detected?.Format ?? (extension.Length == 0 ? "unknown" : extension);
        var mime = detected?.Mime ?? MimeFromCategory(category);
        var warning = detected is not null && extension.Length > 0 && !ExtensionMatchesFormat(extension, format)
            ? $"文件内容是 {format.ToUpperInvariant()}，与扩展名 .{extension} 不一致。"
            : null;

        return new(full, false, category, format, mime, info.Length,
            info.LastWriteTimeUtc, detected is null ? 0.65 : 1.0, warning);
    }

    private static (FileCategory Category, string Format, string Mime)? DetectContent(string path)
    {
        Span<byte> header = stackalloc byte[16];
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var count = stream.Read(header);
        var bytes = header[..count];

        if (bytes.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
            return (FileCategory.Image, "png", "image/png");
        if (bytes.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF }))
            return (FileCategory.Image, "jpeg", "image/jpeg");
        if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8))
            return (FileCategory.Image, "gif", "image/gif");
        if (bytes.StartsWith("BM"u8))
            return (FileCategory.Image, "bmp", "image/bmp");
        if (count >= 12 && bytes.StartsWith("RIFF"u8) && Encoding.ASCII.GetString(bytes[8..12]) == "WEBP")
            return (FileCategory.Image, "webp", "image/webp");
        // 经典 TIFF 的两种字节序；BigTIFF（0x2B）Skia/WIC 支持不稳，不认领
        if (bytes.StartsWith(new byte[] { 0x49, 0x49, 0x2A, 0x00 }) || bytes.StartsWith(new byte[] { 0x4D, 0x4D, 0x00, 0x2A }))
            return (FileCategory.Image, "tiff", "image/tiff");
        if (bytes.StartsWith("%PDF-"u8))
            return (FileCategory.Pdf, "pdf", "application/pdf");
        if (bytes.StartsWith(new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C }))
            return (FileCategory.Archive, "7z", "application/x-7z-compressed");
        if (bytes.StartsWith(new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07 }))
            return (FileCategory.Archive, "rar", "application/vnd.rar");
        if (bytes.StartsWith("fLaC"u8))
            return (FileCategory.Audio, "flac", "audio/flac");
        if (bytes.StartsWith("OggS"u8))
            return (FileCategory.Audio, "ogg", "audio/ogg");
        if (bytes.StartsWith("ID3"u8))
            return (FileCategory.Audio, "mp3", "audio/mpeg");
        if (count >= 12 && bytes.StartsWith("RIFF"u8) && Encoding.ASCII.GetString(bytes[8..12]) == "WAVE")
            return (FileCategory.Audio, "wav", "audio/wav");
        if (count >= 12 && Encoding.ASCII.GetString(bytes[4..8]) == "ftyp")
            return (FileCategory.Video, "mp4", "video/mp4");
        if (bytes.StartsWith(new byte[] { 0x50, 0x4B, 0x03, 0x04 }))
            return DetectZipFamily(path);

        return null;
    }

    private static bool ExtensionMatchesFormat(string extension, string format) => format switch
    {
        "jpeg" => extension is "jpg" or "jpeg",
        "tiff" => extension is "tif" or "tiff",
        // ISO BMFF brands share the same ftyp signature; a lightweight header check
        // cannot reliably distinguish MP4, M4V and QuickTime MOV containers.
        "mp4" => extension is "mp4" or "m4v" or "mov",
        _ => string.Equals(extension, format, StringComparison.OrdinalIgnoreCase),
    };

    private static (FileCategory, string, string) DetectZipFamily(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            // OOXML 优先：docx/xlsx/pptx 同样是 zip 容器，判成电子书会让菜单整条走偏。
            var contentTypes = zip.GetEntry("[Content_Types].xml");
            if (contentTypes is not null)
            {
                var xml = ReadEntry(contentTypes);
                if (xml.Contains("wordprocessingml.document.main+xml", StringComparison.Ordinal))
                    return (FileCategory.Word, "docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document");
                if (xml.Contains("spreadsheetml.sheet.main+xml", StringComparison.Ordinal))
                    return (FileCategory.Excel, "xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
                if (xml.Contains("presentationml.presentation.main+xml", StringComparison.Ordinal))
                    return (FileCategory.Ppt, "pptx", "application/vnd.openxmlformats-officedocument.presentationml.presentation");
            }
            // epub 规格要求 mimetype 与 META-INF/container.xml 都在；只命中一个当作普通 zip。
            if (zip.GetEntry("mimetype") is { } mimetype &&
                ReadEntry(mimetype, 64).StartsWith("application/epub+zip", StringComparison.OrdinalIgnoreCase) &&
                zip.GetEntry("META-INF/container.xml") is not null)
                return (FileCategory.Ebook, "epub", "application/epub+zip");
            return ZipResult;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException
                                       or UnauthorizedAccessException or ArgumentException)
        {
            // 被其它进程占用的 zip 会抛 IOException；菜单在拖拽路径上同步构建，不能冒泡出去。
            return ZipResult;
        }
    }

    private static readonly (FileCategory, string, string) ZipResult =
        (FileCategory.Archive, "zip", "application/zip");

    /// <summary>读条目前若干字符（解包上限 256K，防 zip 炸弹条目）；读不动就当没内容。</summary>
    private static string ReadEntry(ZipArchiveEntry entry, int maxChars = 256 * 1024)
    {
        try
        {
            using var stream = entry.Open();
            using var reader = new StreamReader(stream);
            var builder = new StringBuilder();
            var buffer = new char[Math.Min(maxChars, 8 * 1024)];
            int read;
            while (builder.Length < maxChars && (read = reader.Read(buffer, 0, buffer.Length)) > 0)
                builder.Append(buffer, 0, read);
            return builder.ToString(0, Math.Min(builder.Length, maxChars));
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private static string MimeFromCategory(FileCategory category) => category switch
    {
        FileCategory.Image => "image/*",
        FileCategory.Video => "video/*",
        FileCategory.Audio => "audio/*",
        FileCategory.Pdf => "application/pdf",
        FileCategory.Word => "application/msword",
        FileCategory.Excel => "application/vnd.ms-excel",
        FileCategory.Ppt => "application/vnd.ms-powerpoint",
        FileCategory.Text => "text/plain",
        _ => "application/octet-stream",
    };
}
