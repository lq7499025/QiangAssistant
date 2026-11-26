using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace QiangAssistant.Tools.Ebooks;

/// <summary>
/// EPUB 读取：进程内完成（System.IO.Compression + LINQ to XML），零安装、不引新依赖。
/// 只做无 DRM 的书：<c>META-INF/encryption.xml</c> 里出现 EncryptedData 就直接拒，不尝试任何解密。
///
/// 章节顺序取 OPF 的 spine（阅读顺序），章节名优先取 NCX 的 navLabel；
/// 正文按「一个块级元素 = 一段」抽成纯文本段落，实体由 <see cref="System.Net.WebUtility.HtmlDecode"/> 解。
/// </summary>
public static class EbookOps
{
    public sealed record Chapter(string Title, IReadOnlyList<string> Paragraphs);

    public sealed record Book(
        string? Title,
        string? Creator,
        string? Publisher,
        string? Language,
        IReadOnlyList<Chapter> Chapters)
    {
        /// <summary>正文字数（不含空白），用来在结果里给用户一个「这本书多大」的量感。</summary>
        public int CharCount => Chapters.Sum(c => c.Paragraphs.Sum(p => p.Length));
    }

    private static readonly Regex Noise = new(
        @"<(script|style)\b[^>]*>.*?</\1>|<!--.*?-->",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex BodyElement = new(
        @"<body\b[^>]*>(.*)</body>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    /// <summary>块级标签（含 br/hr）换行；行内标签交给下面的 Tag 直接剥掉，不产生换行。</summary>
    private static readonly Regex BlockTag = new(
        @"<br\b[^>]*/?>|<hr\b[^>]*/?>|</?(p|div|h[1-6]|li|ul|ol|blockquote|section|article|header|footer|figure|figcaption|pre|dd|dt|tr|table)\b[^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Tag = new(@"<[^>]*>", RegexOptions.Compiled);

    private static readonly Regex Spaces = new(@" {2,}", RegexOptions.Compiled);

    /// <summary>解析一本 epub。给用户看的失败原因一律走 <see cref="InvalidOperationException.Message"/>。</summary>
    public static Book Load(string epubPath)
    {
        try
        {
            return Read(epubPath);
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidOperationException) { throw; }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"读取 epub 失败：{ex.Message}", ex);
        }
    }

    private static ZipArchive OpenZip(string epubPath)
    {
        try
        {
            return ZipFile.OpenRead(epubPath);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("这个 epub 打不开，文件可能已损坏或不完整。", ex);
        }
    }

    private static Book Read(string epubPath)
    {
        using var zip = OpenZip(epubPath);

        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            var key = Normalize(entry.FullName);
            if (key.Length > 0) entries[key] = entry;
        }

        if (entries.TryGetValue("META-INF/encryption.xml", out var encryption) &&
            ReadText(encryption).Contains("EncryptedData", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("这本书带有 DRM 加密。小秘只处理无加密的电子书。");

        if (!entries.TryGetValue("META-INF/container.xml", out var container))
            throw new InvalidOperationException("这本 epub 缺少 container.xml，不是完整的 EPUB。");

        var opfPath = XDocument.Parse(ReadText(container)).Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "rootfile")?
            .Attribute("full-path")?.Value;
        if (string.IsNullOrWhiteSpace(opfPath))
            throw new InvalidOperationException("这本 epub 没有指向内容清单（OPF），读不出目录。");

        var opfKey = Normalize(opfPath);
        if (!entries.TryGetValue(opfKey, out var opfEntry))
            throw new InvalidOperationException($"这本 epub 的清单文件在压缩包里找不到：{opfPath}");

        XDocument package;
        try
        {
            package = XDocument.Parse(ReadText(opfEntry));
        }
        catch (Exception ex) when (ex is XmlException or ArgumentException)
        {
            throw new InvalidOperationException("这本 epub 的目录文件（OPF）格式不规范，无法解析。", ex);
        }

        var dir = opfKey.Contains('/') ? opfKey[..opfKey.LastIndexOf('/')] : "";
        var metadata = package.Descendants().FirstOrDefault(e => e.Name.LocalName == "metadata");
        var spine = package.Descendants().FirstOrDefault(e => e.Name.LocalName == "spine");

        var manifest = new Dictionary<string, (string Href, string MediaType)>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in package.Descendants().Where(e => e.Name.LocalName == "item"))
        {
            var id = item.Attribute("id")?.Value;
            var href = item.Attribute("href")?.Value;
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(href)) continue;
            manifest[id] = (href, item.Attribute("media-type")?.Value ?? "");
        }

        var readingOrder = new List<string>();
        if (spine is not null)
            readingOrder = spine.Descendants()
                .Where(e => e.Name.LocalName == "itemref")
                .Where(e => !string.Equals(e.Attribute("linear")?.Value, "no", StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Attribute("idref")?.Value)
                .Where(id => id is not null && manifest.ContainsKey(id!))
                .Select(id => id!)
                .ToList();
        if (readingOrder.Count == 0)
            // 没有可用 spine（少数不规范 epub）：退回清单里 XHTML 的出现顺序，至少正文能出来。
            readingOrder = manifest
                .Where(kv => kv.Value.MediaType.Contains("html", StringComparison.OrdinalIgnoreCase))
                .Select(kv => kv.Key).ToList();

        var labels = ReadNavLabels(entries, dir, manifest,
            spine?.Attribute("toc")?.Value, ReadText);

        var chapters = new List<Chapter>();
        foreach (var id in readingOrder)
        {
            var (href, mediaType) = manifest[id];
            if (mediaType.Length > 0 && !mediaType.Contains("html", StringComparison.OrdinalIgnoreCase)
                && !mediaType.EndsWith("xml", StringComparison.OrdinalIgnoreCase))
                continue;

            var key = ResolveKey(dir, href);
            if (!entries.TryGetValue(key, out var entry)) continue;

            var paragraphs = HtmlToParagraphs(ReadText(entry));
            if (paragraphs.Count == 0) continue;

            var title = labels.TryGetValue(key, out var label) && label.Length > 0
                ? label
                : GuessTitle(paragraphs, key);
            chapters.Add(new Chapter(title, paragraphs));
        }

        if (chapters.Count == 0)
            throw new InvalidOperationException("这本 epub 里没有可提取的文字（多半是扫描图片书）。这种情况走「转为图片」更合适。");

        return new Book(
            Text(metadata, "title"), Text(metadata, "creator"),
            Text(metadata, "publisher"), Text(metadata, "language"),
            chapters);
    }

    /// <summary>NCX 的 navLabel：内容文件路径 → 章节名。同名多条取第一条。</summary>
    private static Dictionary<string, string> ReadNavLabels(
        Dictionary<string, ZipArchiveEntry> entries, string opfDir,
        Dictionary<string, (string Href, string MediaType)> manifest,
        string? tocId, Func<ZipArchiveEntry, string> read)
    {
        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(tocId) || !manifest.TryGetValue(tocId!, out var ncx)) return labels;
        if (!entries.TryGetValue(ResolveKey(opfDir, ncx.Href), out var entry)) return labels;

        try
        {
            foreach (var point in XDocument.Parse(read(entry)).Descendants()
                         .Where(e => e.Name.LocalName == "navPoint"))
            {
                var text = point.Descendants().FirstOrDefault(e => e.Name.LocalName == "text")?.Value?.Trim();
                var src = point.Descendants().FirstOrDefault(e => e.Name.LocalName == "content")
                    ?.Attribute("src")?.Value;
                if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(src)) continue;
                var key = ResolveKey(opfDir, src.Split('#', '?')[0]);
                if (!labels.ContainsKey(key)) labels[key] = text;
            }
        }
        catch (Exception ex) when (ex is XmlException or IOException or InvalidDataException)
        {
            // 目录坏了不影响正文：章节名退回正文里的小标题。
        }

        return labels;
    }

    /// <summary>整本 TXT 正文：书名/作者做开头，每章一个标题行 + 若干段落。</summary>
    public static string PlainText(Book book)
    {
        var sb = new StringBuilder();
        var head = new List<string>();
        if (!string.IsNullOrWhiteSpace(book.Title)) head.Add(book.Title.Trim());
        if (!string.IsNullOrWhiteSpace(book.Creator)) head.Add("作者：" + book.Creator.Trim());
        if (head.Count > 0) sb.Append(string.Join("\n", head)).Append("\n\n");

        foreach (var chapter in book.Chapters)
        {
            var body = chapter.Paragraphs;
            if (chapter.Title.Length > 0)
            {
                sb.Append(chapter.Title).Append('\n');
                // 标题来自正文第一段时别重复印一遍
                if (body.Count > 0 && body[0] == chapter.Title) body = body.Skip(1).ToList();
            }
            sb.AppendJoin('\n', body).Append("\n\n");
        }
        return sb.ToString().TrimEnd('\n') + "\n";
    }

    /// <summary>
    /// 整本 → XHTML：只带文字结构（书名页 + 每章一个 h2 + 每段一个 p），不带插图。
    /// 版式（页面大小、字号、缩进）交给排版引擎，这里只管内容。
    /// </summary>
    public static string ToXhtml(Book book)
    {
        var sb = new StringBuilder();
        sb.Append("<html><head><title>")
          .Append(E(book.Title ?? "电子书"))
          .Append("</title></head><body>\n");

        // 书名页单独一页（排版侧按 .cover 断页），后面正文接着排
        sb.Append("<div class=\"cover\">");
        if (!string.IsNullOrWhiteSpace(book.Title))
            sb.Append("<h1 class=\"book\">").Append(E(book.Title.Trim())).Append("</h1>\n");
        if (!string.IsNullOrWhiteSpace(book.Creator))
            sb.Append("<p class=\"by\">作者：").Append(E(book.Creator.Trim())).Append("</p>\n");
        sb.Append("</div>\n");

        foreach (var chapter in book.Chapters)
        {
            var body = chapter.Paragraphs;
            if (chapter.Title.Length > 0)
            {
                sb.Append("<h2>").Append(E(chapter.Title)).Append("</h2>\n");
                // 标题来自正文第一段时别重复印一遍
                if (body.Count > 0 && body[0] == chapter.Title) body = body.Skip(1).ToList();
            }
            foreach (var paragraph in body)
                sb.Append("<p>").Append(E(paragraph)).Append("</p>\n");
        }
        sb.Append("</body></html>");
        return sb.ToString();

        static string E(string s) => System.Net.WebUtility.HtmlEncode(s);
    }

    /// <summary>一章的纯文本（不含书名头）。</summary>
    public static string ChapterText(Chapter chapter)
    {
        var body = chapter.Paragraphs;
        var sb = new StringBuilder();
        if (chapter.Title.Length > 0)
        {
            sb.Append(chapter.Title).Append('\n');
            if (body.Count > 0 && body[0] == chapter.Title) body = body.Skip(1).ToList();
        }
        sb.AppendJoin('\n', body);
        return sb.ToString().TrimEnd('\n') + "\n";
    }

    /// <summary>XHTML → 段落列表（已去标签、解实体、去空行）。</summary>
    internal static List<string> HtmlToParagraphs(string html)
    {
        var s = Noise.Replace(html, " ");
        var body = BodyElement.Match(s);
        if (body.Success) s = body.Groups[1].Value;
        s = BlockTag.Replace(s, "\n");
        s = Tag.Replace(s, "");
        s = System.Net.WebUtility.HtmlDecode(s);

        var list = new List<string>();
        foreach (var raw in s.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = Spaces.Replace(raw.Replace('\u00A0', ' '), " ").Trim();
            if (line.Length > 0) list.Add(line);
        }
        return list;
    }

    private static string GuessTitle(IReadOnlyList<string> paragraphs, string key)
    {
        var first = paragraphs[0];
        return first.Length <= 40 ? first : Path.GetFileNameWithoutExtension(key);
    }

    private static string? Text(XContainer? parent, string localName)
    {
        var value = parent?.Descendants().FirstOrDefault(e => e.Name.LocalName == localName)?.Value;
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string ReadText(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static string Normalize(string path) =>
        Uri.UnescapeDataString(path).Replace('\\', '/').TrimStart('/');

    /// <summary>OPF 里的 href 是相对 OPF 所在目录的路径，可能带 ./ 与 ../。</summary>
    private static string ResolveKey(string opfDir, string href)
    {
        var raw = Normalize(href).Split('#', '?')[0];
        var segments = new List<string>();
        var combined = opfDir.Length == 0 ? raw : opfDir + "/" + raw;
        foreach (var seg in combined.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg == ".") continue;
            if (seg == "..")
            {
                if (segments.Count > 0) segments.RemoveAt(segments.Count - 1);
                continue;
            }
            segments.Add(seg);
        }
        return string.Join('/', segments);
    }
}
