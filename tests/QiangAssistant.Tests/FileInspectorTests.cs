using System.IO.Compression;
using QiangAssistant.Core;
using Xunit;

namespace QiangAssistant.Tests;

public sealed class FileInspectorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "qiang_inspect_" + Guid.NewGuid().ToString("N"));

    public FileInspectorTests() => Directory.CreateDirectory(_dir);

    [Fact]
    public void PngSignatureWinsOverTxtExtension()
    {
        var path = Path.Combine(_dir, "renamed.txt");
        File.WriteAllBytes(path, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        var result = new FileInspector().Inspect(path);

        Assert.Equal(FileCategory.Image, result.Category);
        Assert.Equal("png", result.Format);
        Assert.Equal("image/png", result.MimeType);
        Assert.Equal(1.0, result.Confidence);
        Assert.Contains("扩展名", result.Warning);
    }

    [Fact]
    public void PngSignatureWarnsWhenImageExtensionClaimsJpeg()
    {
        var path = Path.Combine(_dir, "renamed.jpg");
        File.WriteAllBytes(path, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        var result = new FileInspector().Inspect(path);

        Assert.Equal("png", result.Format);
        Assert.Contains("扩展名", result.Warning);
    }

    [Fact]
    public void OpenXmlContentTypeDistinguishesDocxFromZip()
    {
        var path = Path.Combine(_dir, "report.bin");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("[Content_Types].xml");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("<Types><Override ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
        }

        var result = new FileInspector().Inspect(path);

        Assert.Equal(FileCategory.Word, result.Category);
        Assert.Equal("docx", result.Format);
    }

    [Fact]
    public void UnknownContentFallsBackToExtension()
    {
        var path = Path.Combine(_dir, "notes.md");
        File.WriteAllText(path, "# 小秘");

        var result = new FileInspector().Inspect(path);

        Assert.Equal(FileCategory.Text, result.Category);
        Assert.Equal("md", result.Format);
        Assert.Equal(0.65, result.Confidence);
        Assert.Null(result.Warning);
    }

    [Fact]
    public void EpubDetectedByBothMarkers()
    {
        var path = Path.Combine(_dir, "book.epub");
        WriteZip(path, ("mimetype", "application/epub+zip"), ("META-INF/container.xml", "<container/>"));

        var result = new FileInspector().Inspect(path);

        Assert.Equal(FileCategory.Ebook, result.Category);
        Assert.Equal("epub", result.Format);
        Assert.Null(result.Warning);
    }

    [Fact]
    public void MimetypeWithoutContainerXmlIsStillZip()
    {
        var path = Path.Combine(_dir, "fake.epub");
        WriteZip(path, ("mimetype", "application/epub+zip"));

        Assert.Equal(FileCategory.Archive, new FileInspector().Inspect(path).Category);
    }

    [Fact]
    public void OfficeMimetypeOutranksEpubMarkers()
    {
        var path = Path.Combine(_dir, "both.epub");
        WriteZip(path,
            ("[Content_Types].xml", "<Types><Override ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>"),
            ("mimetype", "application/epub+zip"),
            ("META-INF/container.xml", "<container/>"));

        var result = new FileInspector().Inspect(path);

        Assert.Equal(FileCategory.Word, result.Category);
        Assert.Equal("docx", result.Format);
    }

    [Fact]
    public void EbookExtensionFallbackCoversNonZipBooks()
    {
        var path = Path.Combine(_dir, "legacy.mobi");
        File.WriteAllText(path, "不是 zip 容器的旧式 mobi");

        var result = new FileInspector().Inspect(path);

        Assert.Equal(FileCategory.Ebook, result.Category);
        Assert.Equal("mobi", result.Format);
    }

    private void WriteZip(string path, params (string Name, string Content)[] entries)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var entry = archive.CreateEntry(name);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(content);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }
}
