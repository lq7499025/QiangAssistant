using System.IO;

namespace QiangAssistant.Core;

/// <summary>
/// 最近操作上下文（进程内单例）：记住最近任务的源文件与输出文件，
/// 支撑「把刚才那个视频再压一下」「给它转成 mp4」这类指代式指令——不需要用户重新选文件。
/// 线程安全；只记文件路径，不记内容。
/// </summary>
public sealed class RecentContextStore
{
    public static RecentContextStore Instance { get; } = new();

    private readonly object _lock = new();
    private readonly List<string> _files = new();
    private const int Capacity = 12;

    /// <summary>登记一次任务的文件（源文件在前，输出文件在后，越新越靠前）。</summary>
    public void Record(IEnumerable<string?> targets, IEnumerable<string> outputs)
    {
        lock (_lock)
        {
            var fresh = targets.Concat(outputs.Cast<string?>())
                .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
                .Select(p => Path.GetFullPath(p!))
                .ToList();
            // 新文件插到最前，去重
            foreach (var p in fresh.AsEnumerable().Reverse())
            {
                _files.RemoveAll(f => string.Equals(f, p, StringComparison.OrdinalIgnoreCase));
                _files.Insert(0, p);
            }
            if (_files.Count > Capacity) _files.RemoveRange(Capacity, _files.Count - Capacity);
        }
    }

    /// <summary>最近出现过的文件（新的在前）。</summary>
    public List<string> Latest(int count = 8)
    {
        lock (_lock) return _files.Take(count).ToList();
    }

    /// <summary>
    /// 指代消解：从最近文件里找「与期望类别匹配的最新一个」。
    /// 期望类别为 null 时返回最新的非目录文件。
    /// 已被删掉的路径要跳过：登记之后用户把文件挪走或清空了回收站，这时候认领到一个不存在的
    /// 文件，工具报出来的错跟用户说的话毫无关系。
    /// </summary>
    public string? LatestMatching(FileCategory? expected)
    {
        lock (_lock)
        {
            foreach (var f in _files)
            {
                if (!File.Exists(f)) continue;
                if (expected is null) return f;
                if (FileTypes.Detect(f) == expected.Value) return f;
            }
            return null;
        }
    }

    /// <summary>
    /// 按「工具收得下的类别集合」认领最近文件：新的在前，第一个存在的、类别对得上的就用。
    /// 空集合返回 null（调用方据此回落到其它策略，绝不乱塞）。
    /// </summary>
    public string? LatestMatching(IReadOnlyList<FileCategory> expected)
    {
        if (expected.Count == 0) return null;
        lock (_lock)
        {
            foreach (var f in _files)
            {
                if (!File.Exists(f)) continue;
                if (expected.Contains(FileTypes.Detect(f))) return f;
            }
            return null;
        }
    }

    /// <summary>
    /// 工具说「我没有目标」时替它补一个：用户先把文件拖给了小秘，再只说动作（「截取前10秒」），
    /// 话里没有任何指代词，但他认为文件已经交出去了。类别由声明表给出，所以只会认领该工具收得下的文件。
    /// </summary>
    public string? ResolveForTool(IReadOnlyList<FileCategory> accepted) => LatestMatching(accepted);

    /// <summary>
    /// 指令只说「这个视频」「刚才那个」而没带文件时，从最近文件里认领一个；认不出来返回 null。
    /// </summary>
    public string? ResolveReferred(string text)
    {
        if (Latest(1).Count == 0 || !ReferredHint.IsMatch(text)) return null;
        return LatestMatching(GuessCategory(text));
    }

    /// <summary>
    /// 指代语气。「这个视频」也得能认领：语音那条路只有说话内容，文件是先前拖进小秘的，
    /// 只列「这个文件/它」的话「截取这个视频前10秒」永远接不上。
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex ReferredHint =
        new(@"它|他|她|刚才|刚刚|上次|该|[这那]\s*[个条段张本首份只些]");

    /// <summary>从指令猜期望的文件类别：「再压一下」+ 最近文件里有视频 → 用视频。</summary>
    public static FileCategory? GuessCategory(string text)
    {
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"视频|mp4|mov|mkv|webm", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return FileCategory.Video;
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"图片|照片|png|jpe?g|webp", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return FileCategory.Image;
        // 电子书要排在 pdf 之前：「把这本 epub 转成 pdf」的目标是书，pdf 只是想要的结果。
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"电子书|epub|mobi|azw3|fb2", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return FileCategory.Ebook;
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"音频|音乐|mp3|m4a|aac|flac|wav|ogg", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return FileCategory.Audio;
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"pdf", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return FileCategory.Pdf;
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"word|docx|文档", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return FileCategory.Word;
        return null;
    }

    public void Clear()
    {
        lock (_lock) _files.Clear();
    }
}
