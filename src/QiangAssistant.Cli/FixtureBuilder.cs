using System.IO;
using System.IO.Compression;
using System.Text;
using QiangAssistant.Tools.Pdf;
using SkiaSharp;

namespace QiangAssistant.Cli;

/// <summary>生成验收测试所需的最小文件集（jpg/png/webp/pdf/docx/zip/txt；mp4 需要 FFmpeg）。</summary>
public static class FixtureBuilder
{
    public static List<string> MakeAll(string outDir, string? ffmpegPath)
    {
        Directory.CreateDirectory(outDir);
        var created = new List<string>();

        created.Add(MakeImage(Path.Combine(outDir, "sample.jpg"), SKEncodedImageFormat.Jpeg, 90, 1280, 800, quality: 92));
        created.Add(MakeImage(Path.Combine(outDir, "sample.png"), SKEncodedImageFormat.Png, 90, 640, 480));
        created.Add(MakeImage(Path.Combine(outDir, "sample.webp"), SKEncodedImageFormat.Webp, 90, 640, 480, quality: 85));
        created.Add(MakePdf(Path.Combine(outDir, "sample.pdf"), pages: 3));
        created.Add(MakeDocx(Path.Combine(outDir, "sample.docx")));
        created.Add(MakeZip(Path.Combine(outDir, "sample.zip")));
        created.Add(MakeText(Path.Combine(outDir, "说明.txt"), "这是强哥小秘的测试夹具。"));

        if (!string.IsNullOrEmpty(ffmpegPath) && File.Exists(ffmpegPath))
        {
            try
            {
                var mp4 = Path.Combine(outDir, "sample.mp4");
                if (!File.Exists(mp4))
                {
                    Run(ffmpegPath, $"-hide_banner -y -f lavfi -i testsrc2=size=640x360:rate=15:duration=6 -f lavfi -i sine=frequency=440:duration=6 -shortest -pix_fmt yuv420p \"{mp4}\"");
                }
                if (File.Exists(mp4)) created.Add(mp4);
            }
            catch { /* 没有FFmpeg就跳过视频夹具 */ }
        }
        return created;
    }

    private static string MakeImage(string path, SKEncodedImageFormat fmt, int alpha, int w, int h, int quality = 90)
    {
        using var bmp = new SKBitmap(w, h);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.White);
            using var p1 = new SKPaint { Color = new SKColor(0xF5, 0x7C, 0x00) };
            canvas.DrawCircle(w * 0.4f, h * 0.5f, h * 0.32f, p1);
            using var p2 = new SKPaint { Color = new SKColor(0x33, 0x69, 0x1E) };
            canvas.DrawRect(w * 0.6f, h * 0.25f, w * 0.25f, h * 0.5f, p2);
            using var p3 = new SKPaint { Color = SKColors.Black, TextSize = h / 8f };
            canvas.DrawText("Qiang Fixture", w * 0.08f, h * 0.12f, p3);
        }
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(fmt, quality) ?? throw new InvalidOperationException("编码失败");
        using var fs = File.Create(path);
        data.SaveTo(fs);
        return path;
    }

    private static string MakePdf(string path, int pages)
    {
        var doc = new global::PdfSharp.Pdf.PdfDocument { Info = { Title = "Qiang Fixture" } };
        for (int i = 1; i <= pages; i++)
        {
            var page = doc.AddPage();
            page.Size = global::PdfSharp.PageSize.A4;
            // 纯图形内容（PdfSharp6 在 .NET 上默认不带系统字体解析器，不画文本）
            using var g = global::PdfSharp.Drawing.XGraphics.FromPdfPage(page);
            g.DrawRectangle(new global::PdfSharp.Drawing.XSolidBrush(global::PdfSharp.Drawing.XColor.FromArgb(0xF5, 0x7C, 0x00)),
                60, 80 + i * 20, 200, 60);
            g.DrawRectangle(new global::PdfSharp.Drawing.XSolidBrush(global::PdfSharp.Drawing.XColor.FromArgb(0x33, 0x69, 0x1E)),
                90, 220 + i * 10, 320, 40);
        }
        doc.Save(path);
        return path;
    }

    /// <summary>最小合法 DOCX（OOXML 三件套）。</summary>
    private static string MakeDocx(string path)
    {
        const string contentTypes =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
            "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
            "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>" +
            "</Types>";
        const string rels =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>" +
            "</Relationships>";
        const string document =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">" +
            "<w:body>" +
            "<w:p><w:r><w:t>强哥小秘测试文档</w:t></w:r></w:p>" +
            "<w:p><w:r><w:t>这是用于 Word 转 PDF 验收测试的 DOCX 夹具。</w:t></w:r></w:p>" +
            "<w:p><w:r><w:t>Qiang Assistant fixture document line three.</w:t></w:r></w:p>" +
            "<w:sectPr/></w:body></w:document>";

        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        void Add(string name, string content)
        {
            var e = zip.CreateEntry(name, CompressionLevel.Optimal);
            using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
            w.Write(content);
        }
        Add("[Content_Types].xml", contentTypes);
        Add("_rels/.rels", rels);
        Add("word/document.xml", document);
        return path;
    }

    private static string MakeZip(string path)
    {
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        var e1 = zip.CreateEntry("inside/a.txt");
        using (var w = new StreamWriter(e1.Open())) w.Write("hello from zip");
        var e2 = zip.CreateEntry("inside/b.txt");
        using (var w = new StreamWriter(e2.Open())) w.Write("second file");
        return path;
    }

    private static string MakeText(string path, string content)
    {
        File.WriteAllText(path, content, Encoding.UTF8);
        return path;
    }

    private static void Run(string exe, string args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = exe,
            Arguments = args,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var p = System.Diagnostics.Process.Start(psi)!;
        if (!p.WaitForExit(120_000)) throw new TimeoutException("ffmpeg 超时");
    }
}
