namespace QiangAssistant.Core;

/// <summary>
/// 「文件类型 → 可用操作」声明表。菜单是数据驱动的：加能力 = 加一行，不改 UI。
/// </summary>
public sealed class FileCapabilityCatalog
{
    private sealed record Definition(
        FileCategory Category,
        bool Multiple,
        string ToolId,
        string Label,
        int Score,
        Dictionary<string, object?> Parameters,
        string? Prefill,
        IReadOnlyList<ParamField> Schema,
        string? ConfirmTemplate,
        EngineKind Requires,
        IReadOnlyList<string> OnlyExt,
        bool Unsupported,
        string? Group);

    private readonly IReadOnlyList<Definition> _definitions;

    /// <summary>外部引擎探针；null 表示一律视为可用（旧行为，单测与无探针场景）。</summary>
    private readonly Func<EngineKind, bool>? _engineProbe;

    private FileCapabilityCatalog(
        IReadOnlyList<Definition> definitions,
        Func<EngineKind, bool>? engineProbe)
    {
        _definitions = definitions;
        _engineProbe = engineProbe;
    }

    public static FileCapabilityCatalog CreateDefault(Func<EngineKind, bool>? engineProbe = null) =>
        new(BuildDefinitions(), engineProbe);

    /// <summary>声明表里的一行，够外部做整表体检：这一行属于哪个类型、走哪个工具、要不要多文件、是不是故意灰显。</summary>
    public sealed record Row(
        FileCategory Category, string ToolId, string Label, bool Multiple,
        IReadOnlyList<string> OnlyExt, bool Unsupported);

    /// <summary>
    /// 整张声明表。菜单是数据驱动的，点一行就会拿 ToolId 去注册表里找工具，
    /// 所以「每一行都露得了面、也点得动」只能整表检查，逐个类型翻菜单会漏掉 onlyExt 那几行。
    /// </summary>
    public IReadOnlyList<Row> Rows() =>
        _definitions.Select(d => new Row(d.Category, d.ToolId, d.Label, d.Multiple, d.OnlyExt, d.Unsupported)).ToList();

    /// <summary>
    /// 反查：这个工具在声明表里收哪些文件类别。
    /// 灰显行（Unsupported）不算——那一行点了必失败，把它当"收这种文件"等于把文件塞进死路。
    /// </summary>
    public IReadOnlyList<FileCategory> CategoriesFor(string toolId) =>
        _definitions
            .Where(d => !d.Unsupported && string.Equals(d.ToolId, toolId, StringComparison.OrdinalIgnoreCase))
            .Select(d => d.Category)
            .Distinct()
            .ToList();

    public IReadOnlyList<FileCapabilityAction> GetActions(
        IReadOnlyList<FileDescriptor> files,
        IReadOnlyCollection<IQiangTool> tools)
    {
        if (files.Count == 0) return [];

        var registered = tools.Select(tool => tool.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var mixed = files.Select(file => file.Category).Distinct().Count() > 1;
        var category = mixed ? FileCategory.Other : files[0].Category;
        var multiple = files.Count > 1;
        var formats = files.Select(file => file.Format).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // 探针要读磁盘/问 agent，一次 drop 里同一个引擎可能被几十行问到，按引擎记忆化。
        var engines = new Dictionary<EngineKind, bool>();
        bool HasEngine(EngineKind engine)
        {
            if (engine == EngineKind.None || _engineProbe is null) return true;
            if (!engines.TryGetValue(engine, out var ok))
                engines[engine] = ok = _engineProbe(engine);
            return ok;
        }

        return _definitions
            .Where(definition =>
                (definition.Category == category || definition.Category == FileCategory.Other) &&
                (!definition.Multiple || multiple) &&
                // 同一类别里也可能只有部分扩展名适用（.csv 和 .xlsx 都算 Excel），不给用不上的按钮
                (definition.OnlyExt.Count == 0 || definition.OnlyExt.Any(formats.Contains)))
            .GroupBy(definition => new { definition.ToolId, definition.Label })
            .Select(group => group.OrderByDescending(definition => definition.Score).First())
            .Select(definition => ToAction(definition, registered, HasEngine))
            .OrderBy(action => action.State == FileCapabilityState.Unavailable)
            .ThenByDescending(action => action.Score)
            .ThenBy(action => action.Label, StringComparer.Ordinal)
            .ToList();
    }

    private static FileCapabilityAction ToAction(
        Definition definition,
        IReadOnlySet<string> registered,
        Func<EngineKind, bool> hasEngine)
    {
        // 判定顺序固定，写反就丢掉灰显原因：本版本不接 → 未注册 → 引擎缺失 → 待填参数 → 就绪。
        string? reason = null;
        var state = FileCapabilityState.Ready;
        if (definition.Unsupported)
        {
            // 这类行压根没有对应工具（有就是点了必失败的假按钮），原因只能来自格式本身。
            state = FileCapabilityState.Unavailable;
            reason = definition.Requires == EngineKind.None
                ? "当前版本不支持这种文件。"
                : EngineHints.Describe(definition.Requires);
        }
        else if (!registered.Contains(definition.ToolId))
        {
            state = FileCapabilityState.Unavailable;
            reason = "工具未注册";
        }
        else if (!hasEngine(definition.Requires))
        {
            state = FileCapabilityState.Unavailable;
            reason = EngineHints.Describe(definition.Requires);
        }
        else if (definition.Schema.Count > 0 || definition.Prefill is not null)
        {
            state = FileCapabilityState.NeedsInput;
        }

        return new(
            definition.ToolId,
            definition.Label,
            state,
            definition.Score,
            definition.Parameters,
            definition.Prefill,
            reason,
            definition.Schema,
            definition.ConfirmTemplate,
            definition.Requires,
            definition.Group);
    }

    private static IReadOnlyList<Definition> BuildDefinitions()
    {
        static Definition Define(
            FileCategory category,
            string toolId,
            string label,
            int score,
            bool multiple = false,
            string? prefill = null,
            string? confirm = null,
            EngineKind requires = EngineKind.None,
            IReadOnlyList<ParamField>? schema = null,
            IReadOnlyDictionary<string, object?>? with = null,
            string[]? onlyExt = null,
            bool unsupported = false,
            string? group = null) =>
            new(category, multiple, toolId, label, score,
                with is null ? [] : new Dictionary<string, object?>(with), prefill,
                schema ?? [], confirm, requires, onlyExt ?? [], unsupported, group);

        static Dictionary<string, object?> With(params (string Key, object? Value)[] pairs) =>
            pairs.ToDictionary(pair => pair.Key, pair => pair.Value);

        static List<ParamField> PdfPageSchema() =>
        [
            ParamField.Choice("pageSize", "纸张", "a4",
                ("a4", "A4"), ("letter", "信纸"), ("auto", "贴合图片")),
            ParamField.Choice("orientation", "方向", "auto",
                ("auto", "自动"), ("portrait", "竖"), ("landscape", "横")),
            ParamField.Int("marginPt", "页边距", 24, "pt", min: 0, max: 200),
        ];

        /// <summary>提取/删除指定页共用：页码写法由 PdfOps.ResolvePages 解释。</summary>
        static List<ParamField> PagesSchema() =>
        [
            ParamField.Text("pages", "页码", "必填，如 1-3 或 2,5"),
        ];

        return
        [
            Define(FileCategory.Image, "file.image.compress", "压缩图片", 100, confirm: "准备把 {n} 张图片压缩到更小体积。", group: "压缩"),
            Define(FileCategory.Image, "file.image.compress.target", "压缩到指定体积…", 98,
                confirm: "准备把 {n} 张图片压到指定体积。",
                group: "压缩",
                schema:
                [
                    ParamField.Int("targetKB", "目标体积", 500, "KB", min: 1),
                ]),
            Define(FileCategory.Image, "file.image.compress.lossless", "无损压缩", 95, confirm: "准备无损重编码 {n} 张图片（画质不变）。", group: "压缩"),
            Define(FileCategory.Image, "file.image.resize", "修改尺寸…", 92,
                confirm: "准备修改 {n} 张图片的尺寸。",
                group: "调整画面",
                schema:
                [
                    // 宽和高至少要填一个，都不填由工具给出「请先填写宽或高」
                    ParamField.Int("width", "宽", null, "px", min: 0),
                    ParamField.Int("height", "高", null, "px", min: 0),
                    ParamField.Flag("keepRatio", "等比缩放", true),
                    ParamField.Choice("mode", "方式", "fit",
                        ("fit", "适应"), ("fill", "填满裁切"), ("pad", "留白补齐")),
                    ParamField.Text("bg", "底色", "留空为白色，可填 F0F0F0"),
                ]),
            Define(FileCategory.Image, "file.image.crop", "裁剪·改比例…", 88,
                confirm: "准备把 {n} 张图片改成 {ratio}。",
                group: "调整画面",
                schema:
                [
                    ParamField.Choice("ratio", "目标比例", "1:1",
                        ("1:1", "1:1"), ("4:3", "4:3"), ("3:4", "3:4"),
                        ("16:9", "16:9"), ("9:16", "9:16"), ("3:2", "3:2")),
                    ParamField.Choice("mode", "方式", "crop",
                        ("crop", "裁掉多余"), ("pad", "留白补齐")),
                    ParamField.Text("bg", "底色", "留空为白色，可填 F0F0F0"),
                ]),
            Define(FileCategory.Image, "file.image.rotate", "旋转·翻转…", 86,
                confirm: "准备旋转或翻转 {n} 张图片。",
                group: "调整画面",
                schema:
                [
                    ParamField.Choice("mode", "动作", "cw90",
                        ("cw90", "顺时针 90°"), ("ccw90", "逆时针 90°"), ("180", "180°"),
                        ("hflip", "水平镜像"), ("vflip", "垂直翻转")),
                ]),
            Define(FileCategory.Image, "file.image.watermark", "加水印…", 84,
                confirm: "准备给 {n} 张图片加水印。",
                group: "调整画面",
                schema:
                [
                    ParamField.Text("text", "水印文字", "例如：© 张三 仅供内部使用"),
                    ParamField.Choice("position", "位置", "br",
                        ("tl", "左上"), ("tr", "右上"), ("bl", "左下"), ("br", "右下"), ("center", "居中")),
                    ParamField.Int("opacity", "不透明度", 45, "%", min: 5, max: 100),
                    ParamField.Int("fontSize", "字号", null, "px", min: 0),
                    ParamField.Text("color", "颜色", "留空为白色；浅色底图建议 333333"),
                ]),
            Define(FileCategory.Image, "file.image.convert.jpg", "转 JPG", 80, confirm: "准备把 {n} 张图片转为 JPG。", group: "转格式"),
            Define(FileCategory.Image, "file.image.convert.png", "转 PNG", 79, confirm: "准备把 {n} 张图片转为 PNG。", group: "转格式"),
            Define(FileCategory.Image, "file.image.convert.webp", "转 WebP", 78, confirm: "准备把 {n} 张图片转为 WebP。", group: "转格式"),
            Define(FileCategory.Image, "file.image.convert", "更多格式…", 77,
                confirm: "准备把 {n} 张图片转成 {format}。",
                group: "转格式",
                schema:
                [
                    ParamField.Choice("format", "目标格式", "bmp",
                        ("jpg", "JPG"), ("png", "PNG"), ("webp", "WebP"), ("bmp", "BMP"), ("tiff", "TIFF")),
                    ParamField.Int("quality", "画质", 95, "1-100", min: 1, max: 100),
                ]),
            // 图片转 PDF 和转 JPG 是同一件事，就摆在转格式组里；放进「合成导出」会被单图时组内只剩一项
            // 而拆散、分数又不到 80，最后掉进「更多功能」，用户看不到自己想要的转格式选项。
            Define(FileCategory.Image, "file.image.to_pdf", "转 PDF…", 74,
                confirm: "准备把 {n} 张图片各自导出为 PDF。",
                group: "转格式",
                schema: PdfPageSchema()),
            Define(FileCategory.Image, "file.image.merge_pdf", "多图合成 PDF…", 72, true,
                confirm: "准备把 {n} 张图片合成一个 PDF（一张一页）。",
                group: "合成导出",
                schema: PdfPageSchema()),
            Define(FileCategory.Image, "file.image.stitch", "合成一张长图…", 70, true,
                confirm: "准备把 {n} 张图片拼成一张。",
                group: "合成导出",
                schema:
                [
                    ParamField.Choice("direction", "方向", "vertical",
                        ("vertical", "纵向"), ("horizontal", "横向")),
                    ParamField.Int("width", "统一宽度", null, "px", min: 0),
                    ParamField.Int("gap", "间隔", 8, "px", min: 0),
                    ParamField.Text("bg", "底色", "留空为白色，可填 F0F0F0"),
                ]),
            Define(FileCategory.Image, "file.batch.rename", "按规则批量重命名", 72, true,
                confirm: "准备把 {n} 个文件重命名（模式 {{原名}}_{{序号}}）。"),
            Define(FileCategory.Image, "file.image.convert.bmp", "转 BMP", 68, confirm: "准备把 {n} 张图片转为 BMP。", group: "转格式"),
            Define(FileCategory.Image, "file.image.convert.tiff", "转 TIFF", 66, confirm: "准备把 {n} 张图片转为 TIFF。", group: "转格式"),

            Define(FileCategory.Audio, "file.audio.convert", "转格式…", 100,
                confirm: "准备把 {n} 个音频转成 {format}。", requires: EngineKind.FFmpeg,
                schema:
                [
                    ParamField.Choice("format", "目标格式", "mp3",
                        ("mp3", "MP3"), ("m4a", "M4A"), ("aac", "AAC"), ("wav", "WAV"),
                        ("flac", "FLAC"), ("ogg", "OGG"), ("opus", "OPUS")),
                ]),
            Define(FileCategory.Audio, "file.audio.compress", "压缩到指定体积…", 98,
                confirm: "准备把 {n} 个音频压到指定体积。", requires: EngineKind.FFmpeg,
                schema:
                [
                    ParamField.Double("targetKB", "目标体积", 1024, "KB", min: 1),
                    ParamField.Choice("format", "目标格式", "mp3",
                        ("mp3", "MP3"), ("m4a", "M4A"), ("ogg", "OGG"), ("opus", "OPUS")),
                ]),
            Define(FileCategory.Audio, "file.audio.trim", "截取片段…", 95, group: "剪辑·调整",
                confirm: "准备截取音频片段。", requires: EngineKind.FFmpeg,
                schema:
                [
                    // 留空不下发：工具把显式的 0 当成有效时长，会切出空片段。
                    ParamField.Double("startSec", "起点", null, "秒", min: 0),
                    ParamField.Double("durationSec", "时长", null, "秒", min: 0.1),
                    ParamField.Double("endSec", "终点", null, "秒", min: 0),
                    ParamField.Double("fadeInSec", "淡入", null, "秒", min: 0),
                    ParamField.Double("fadeOutSec", "淡出", null, "秒", min: 0),
                    ParamField.Flag("lossless", "无损直拷", true),
                ]),
            Define(FileCategory.Audio, "file.audio.volume", "调整音量…", 90, group: "剪辑·调整",
                confirm: "准备调整 {n} 个音频的音量。", requires: EngineKind.FFmpeg,
                schema:
                [
                    ParamField.Flag("normalize", "响度归一", true),
                    ParamField.Double("gainDb", "增益", null, "dB", min: -40, max: 20),
                ]),
            Define(FileCategory.Audio, "file.audio.denoise", "降噪…", 88, group: "剪辑·调整",
                confirm: "准备给 {n} 个音频降噪。", requires: EngineKind.FFmpeg,
                schema:
                [
                    ParamField.Int("strength", "降噪强度", 25, "dB", min: 10, max: 40),
                ]),
            Define(FileCategory.Audio, "file.audio.speed", "变速…", 86, group: "剪辑·调整",
                confirm: "准备把 {n} 个音频改成 {speed} 倍速。", requires: EngineKind.FFmpeg,
                schema:
                [
                    ParamField.Double("speed", "倍速", 1.5, "倍", min: 0.25, max: 8),
                ]),
            Define(FileCategory.Audio, "file.audio.info", "查看音频信息", 70, group: "剪辑·调整",
                confirm: "准备读取 {n} 个音频的格式信息。", requires: EngineKind.FFmpeg),

            Define(FileCategory.Video, "file.video.trim", "截取片段…", 100, false, "截取前 ", group: "剪辑·调整",
                confirm: "准备截取视频片段。", requires: EngineKind.FFmpeg,
                schema:
                [
                    // 留空的字段不下发：截取工具把显式的 0 当成有效时长，会切出空片段。
                    ParamField.Double("startSec", "起点", null, "秒", min: 0),
                    ParamField.Double("durationSec", "时长", null, "秒", min: 0.2),
                ]),
            Define(FileCategory.Video, "file.video.compress", "压缩视频", 95,
                confirm: "准备压缩 {n} 个视频。", requires: EngineKind.FFmpeg,
                schema:
                [
                    ParamField.Double("targetSizeMB", "目标体积", null, "MB", min: 1),
                    ParamField.Int("scaleHeight", "限制高度", null, "px", min: 0),
                    ParamField.Int("fps", "限制帧率", null, "帧/秒", min: 0),
                ]),
            Define(FileCategory.Video, "file.video.extract_audio", "提取音频…", 90, group: "声音",
                confirm: "准备提取音频。", requires: EngineKind.FFmpeg,
                schema:
                [
                    ParamField.Choice("format", "音频格式", "m4a",
                        ("m4a", "M4A（默认）"), ("mp3", "MP3"), ("aac", "AAC"), ("wav", "WAV（无损）"),
                        ("flac", "FLAC（无损）"), ("ogg", "OGG"), ("opus", "OPUS")),
                ]),
            Define(FileCategory.Video, "file.video.denoise", "降噪", 85, group: "剪辑·调整",
                confirm: "准备给视频降噪。", requires: EngineKind.FFmpeg),
            Define(FileCategory.Video, "file.video.volume", "响度标准化", 84, group: "剪辑·调整",
                confirm: "准备响度标准化。", requires: EngineKind.FFmpeg,
                with: With(("normalize", true))),
            Define(FileCategory.Video, "file.video.rotate", "顺时针旋转 90°", 82, group: "画面调整",
                confirm: "准备把画面顺时针转 90°。", requires: EngineKind.FFmpeg,
                with: With(("mode", "cw90"))),
            Define(FileCategory.Video, "file.video.convert", "转 MP4", 80, group: "转格式",
                confirm: "准备转为 MP4。", requires: EngineKind.FFmpeg,
                with: With(("format", "mp4"))),
            Define(FileCategory.Video, "file.video.rotate", "逆时针旋转 90°", 79, group: "画面调整",
                confirm: "准备把画面逆时针转 90°。", requires: EngineKind.FFmpeg,
                with: With(("mode", "ccw90"))),
            Define(FileCategory.Video, "file.video.convert", "转 MKV", 76, group: "转格式",
                confirm: "准备转为 MKV。", requires: EngineKind.FFmpeg,
                with: With(("format", "mkv"))),
            Define(FileCategory.Video, "file.video.rotate", "旋转 180°", 74, group: "画面调整",
                confirm: "准备把画面转 180°。", requires: EngineKind.FFmpeg,
                with: With(("mode", "180"))),
            Define(FileCategory.Video, "file.video.rotate", "水平镜像", 73, group: "画面调整",
                confirm: "准备水平翻转画面。", requires: EngineKind.FFmpeg,
                with: With(("mode", "hflip"))),
            Define(FileCategory.Video, "file.video.rotate", "垂直翻转", 72, group: "画面调整",
                confirm: "准备垂直翻转画面。", requires: EngineKind.FFmpeg,
                with: With(("mode", "vflip"))),
            // 新增行一律落在 80 分界以下：现网「常用」那几个不动，新能力收进「更多功能」。
            Define(FileCategory.Video, "file.video.resize", "修改尺寸…", 78, group: "画面调整",
                confirm: "准备修改视频尺寸。", requires: EngineKind.FFmpeg,
                schema:
                [
                    ParamField.Int("height", "高度", null, "px", min: 0),
                    ParamField.Int("width", "宽度", null, "px", min: 0),
                    ParamField.Int("fps", "帧率", null, "帧/秒", min: 0),
                ]),
            Define(FileCategory.Video, "file.video.crop", "改比例…", 77, group: "画面调整",
                confirm: "准备把画面改成 {ratio}。", requires: EngineKind.FFmpeg,
                schema:
                [
                    ParamField.Choice("ratio", "目标比例", "16:9",
                        ("16:9", "16:9"), ("9:16", "9:16"), ("1:1", "1:1"),
                        ("4:3", "4:3"), ("3:4", "3:4"), ("3:2", "3:2")),
                    ParamField.Choice("mode", "方式", "crop",
                        ("crop", "裁掉多余"), ("pad", "补齐黑边")),
                    ParamField.Text("bg", "底色", "留空为黑色，可填 white"),
                ]),
            Define(FileCategory.Video, "file.video.to_gif", "转 GIF…", 71, group: "转格式",
                confirm: "准备转成 GIF 动图。", requires: EngineKind.FFmpeg,
                schema:
                [
                    ParamField.Int("width", "宽度", 480, "px", min: 0),
                    ParamField.Int("fps", "帧率", 12, "帧/秒", min: 1),
                    ParamField.Double("startSec", "起点", null, "秒", min: 0),
                    ParamField.Double("durationSec", "时长", null, "秒", min: 0.1),
                ]),
            Define(FileCategory.Video, "file.video.speed", "变速…", 69, group: "剪辑·调整",
                confirm: "准备把视频改成 {speed} 倍速。", requires: EngineKind.FFmpeg,
                schema:
                [
                    ParamField.Double("speed", "倍速", 2, "倍", min: 0.25, max: 8),
                    ParamField.Flag("keepAudio", "保留声音", true),
                ]),
            Define(FileCategory.Video, "file.video.frame", "抽一帧当封面…", 68, group: "剪辑·调整",
                confirm: "准备从视频里取一帧存成图片。", requires: EngineKind.FFmpeg,
                schema:
                [
                    ParamField.Double("atSec", "第几秒", null, "秒", min: 0),
                    ParamField.Choice("format", "图片格式", "jpg",
                        ("jpg", "JPG"), ("png", "PNG"), ("webp", "WebP")),
                ]),
            Define(FileCategory.Video, "file.video.watermark", "加文字水印…", 66, group: "画面调整",
                confirm: "准备给画面加文字水印。", requires: EngineKind.FFmpeg,
                schema:
                [
                    ParamField.Text("text", "水印文字", "例如：© 张三"),
                    ParamField.Choice("position", "位置", "br",
                        ("tl", "左上"), ("tr", "右上"), ("bl", "左下"), ("br", "右下"), ("center", "居中")),
                    ParamField.Int("fontSize", "字号", null, "px", min: 0),
                    ParamField.Text("color", "颜色", "留空为白色；常见 white / black / yellow"),
                    ParamField.Int("opacity", "不透明度", 80, "%", min: 5, max: 100),
                ]),
            Define(FileCategory.Video, "file.video.concat", "拼接成一个视频", 98, true, group: "剪辑·调整",
                confirm: "准备把 {n} 个视频拼接成一个。", requires: EngineKind.FFmpeg),
            Define(FileCategory.Video, "file.batch.rename", "按规则批量重命名", 70, true,
                confirm: "准备把 {n} 个文件重命名（模式 {{原名}}_{{序号}}）。"),

            Define(FileCategory.Pdf, "file.pdf_to_word", "转 Word", 100),
            Define(FileCategory.Pdf, "file.pdf_to_long_image", "转长图", 95),
            // 故意不给参数层：菜单里点一下就压（常用档），目标体积走语音/Agent 下发（TaskRouter 会带 targetSizeMB）。
            // 加了 schema 这行就变成「压缩 PDF…」，每次点都要先填一个多数人不想填的数字。
            Define(FileCategory.Pdf, "file.pdf_compress", "压缩 PDF", 90, requires: EngineKind.Ghostscript),
            // ↓ PDF 工具箱：全进程内，一台软件都不用装
            Define(FileCategory.Pdf, "file.pdf_to_images", "转为图片…", 88,
                confirm: "准备把 {name} 逐页导出成图片。",
                schema:
                [
                    ParamField.Choice("format", "格式", "png",
                        ("png", "PNG"), ("jpg", "JPG"), ("webp", "WebP")),
                    ParamField.Int("dpi", "清晰度", 150, "dpi", min: 72, max: 600),
                    ParamField.Text("pages", "页码", "留空为全部，可填 1-3,5"),
                ]),
            Define(FileCategory.Pdf, "file.pdf_split", "按页拆分", 86, group: "页面处理",
                confirm: "准备把 {name} 的每一页存成单独的 PDF。"),
            Define(FileCategory.Pdf, "file.pdf_extract_pages", "提取指定页…", 84, group: "页面处理",
                confirm: "准备把 {name} 里你指定的页存成一个新的 PDF。",
                schema: PagesSchema()),
            Define(FileCategory.Pdf, "file.pdf_remove_pages", "删除指定页…", 78, group: "页面处理",
                confirm: "准备删掉 {name} 里你指定的页，其余存成一个新的 PDF。",
                schema: PagesSchema()),
            Define(FileCategory.Pdf, "file.pdf_merge", "多本合并成一个", 76, true, group: "合并·水印",
                confirm: "准备把 {n} 本 PDF 按顺序合并成一个新文件。"),
            Define(FileCategory.Pdf, "file.pdf_watermark", "加水印…", 74, group: "合并·水印",
                confirm: "准备给 {name} 的每页叠上文字水印，原文件不变。",
                schema:
                [
                    ParamField.Text("text", "水印文字", "例：内部资料 · 请勿外传"),
                    ParamField.Choice("position", "位置", "center",
                        ("center", "正中"), ("tl", "左上"), ("tr", "右上"), ("bl", "左下"), ("br", "右下")),
                    ParamField.Int("angle", "倾斜", 30, "°", min: -90, max: 90),
                    ParamField.Int("opacity", "不透明度", 20, "%", min: 3, max: 100),
                    ParamField.Int("fontSizePt", "字号（0=自动）", 0, "pt", min: 0, max: 200),
                    ParamField.Text("color", "颜色", "留空为灰色，可填 FF0000"),
                ]),
            Define(FileCategory.Pdf, "file.pdf_page_numbers", "加页码…", 72, group: "页面处理",
                confirm: "准备给 {name} 的每页写上页码，原文件不变。",
                schema:
                [
                    ParamField.Choice("format", "样式", "{n}",
                        ("{n}", "1"), ("第 {n} 页", "第 1 页"), ("第 {n} 页 / 共 {total} 页", "第 1 页 / 共 N 页"),
                        ("{n} / {total}", "1 / N")),
                    ParamField.Choice("position", "位置", "bc",
                        ("bc", "下中"), ("br", "右下"), ("bl", "左下"), ("tc", "上中"), ("tr", "右上")),
                    ParamField.Int("start", "起始页码", 1, min: 1, max: 9999),
                    ParamField.Int("fontSizePt", "字号（0=自动 11）", 0, "pt", min: 0, max: 72),
                    ParamField.Int("marginPt", "页边距", 24, "pt", min: 0, max: 200),
                ]),
            // ===== 极速 PDF 工具箱：浏览器本地引擎（pdf.js + pdf-lib），不经过 Python agent =====
            Define(FileCategory.Pdf, "file.pdf.fast.watermark", "去水印（极速）", 83, group: "合并·水印",
                confirm: "本地引擎自动识别并裁掉扫描件角落水印，正文原样保留，一次可处理多本。"),
            Define(FileCategory.Pdf, "file.pdf.fast.compress", "压缩（极速）", 82, group: "合并·水印",
                confirm: "本地引擎自动对页内图像重采样压缩，保留版面结构，一次可处理多本。"),
            Define(FileCategory.Pdf, "file.pdf.fast.stretch", "拉伸铺满（极速）", 81, group: "合并·水印",
                confirm: "本地引擎把内容页放大铺满整页，同时去掉角落水印，等比不变形。"),
            Define(FileCategory.Pdf, "file.pdf.fast.unlock", "解除密码（极速）…", 79, group: "合并·水印",
                confirm: "本地引擎去掉 {name} 的所有者密码与编辑/打印限制，证书加密不支持。",
                schema:
                [
                    ParamField.Text("password", "打开密码（可选）", "仅加密文件需要填写"),
                ]),
            Define(FileCategory.Word, "file.office_to_pdf", "转 PDF", 100,
                confirm: "准备把 {n} 个文档转成 PDF。", requires: EngineKind.OfficeConverter),
            Define(FileCategory.Word, "file.word_to_long_image", "转长图", 90,
                confirm: "准备把 {name} 先转 PDF 再拼接为长图。", requires: EngineKind.OfficeConverter),
            Define(FileCategory.Excel, "file.office_to_pdf", "转 PDF", 100,
                confirm: "准备把 {n} 个文档转成 PDF。", requires: EngineKind.OfficeConverter),
            // .csv 与 .xlsx 同属 Excel 类别，靠 OnlyExt 分流，否则会出现点了必然失败的按钮
            Define(FileCategory.Excel, "file.excel_to_csv", "转 CSV", 95,
                confirm: "准备导出 {n} 个表格为 CSV（每个工作表单独成一个文件）。", requires: EngineKind.LibreOffice,
                onlyExt: ["xlsx", "xls", "ods"]),
            Define(FileCategory.Excel, "file.csv_to_xlsx", "转 Excel", 95,
                confirm: "准备把 {n} 个 CSV 转成 Excel 表格。", requires: EngineKind.LibreOffice,
                onlyExt: ["csv"]),
            Define(FileCategory.Ppt, "file.office_to_pdf", "转 PDF", 100,
                confirm: "准备把 {n} 个文档转成 PDF。", requires: EngineKind.OfficeConverter),
            Define(FileCategory.Ppt, "file.ppt_to_images", "每页存为图片…", 92,
                confirm: "准备把 {name} 先转 PDF 再逐页导出成图片（幻灯片常用）。",
                requires: EngineKind.OfficeConverter,
                schema:
                [
                    ParamField.Choice("format", "格式", "png",
                        ("png", "PNG"), ("jpg", "JPG"), ("webp", "WebP")),
                    ParamField.Int("dpi", "清晰度", 150, "dpi", min: 72, max: 600),
                ]),
            // ===== 电子书：EPUB 全进程内解析（零安装）；mobi/azw3/fb2 诚实灰显，不给点了必失败的假按钮 =====
            Define(FileCategory.Ebook, "file.epub_to_txt", "转 TXT", 100, group: "转 TXT",
                confirm: "准备把 {name} 的正文按阅读顺序抽成一个 TXT（原书不变）。", onlyExt: ["epub"]),
            Define(FileCategory.Ebook, "file.epub_to_txt", "转 TXT（一章一个文件）", 96, group: "转 TXT",
                confirm: "准备把 {name} 按章节导出成多个 TXT。",
                with: With(("split", "chapters")), onlyExt: ["epub"]),
            Define(FileCategory.Ebook, "file.ebook.info", "查看书籍信息", 88,
                confirm: "准备读取 {name} 的书名、作者、章节数与字数。", onlyExt: ["epub"]),
            Define(FileCategory.Ebook, "file.ebook.convert", "转 TXT（非 epub 格式）", 60, group: "转 TXT",
                requires: EngineKind.Calibre, unsupported: true, onlyExt: ["mobi", "azw3", "azw", "fb2"]),
            // epub → PDF 走自带排版组件（MuPDF），成品是可选中、自动分页的文字版 PDF；插图不带，只支持 epub。
            // 不写 requires：这个组件是随包自带、App 启动时就拉起来的，不是"用户可能没装的引擎"。
            // 标了 PythonAgent 之后，开机头十几秒（agent 还在启动）拖进来的菜单会把它灰成「重启强哥小秘即可」，
            // 而重启根本不解决什么问题——PDF→Word 等其它走 agent 的行也都是交给工具自己去 EnsureAlive。
            Define(FileCategory.Ebook, "file.epub_to_pdf", "转 PDF…", 97,
                confirm: "准备把 {name} 排成一本自动分页的文字版 PDF（文字可选中复制，书里的插图不会带过去）。",
                onlyExt: ["epub"],
                schema:
                [
                    ParamField.Choice("pageSize", "开本", "a5",
                        ("a5", "A5（手机/电纸书）"), ("b5", "B5"), ("a4", "A4")),
                ]),

            Define(FileCategory.Archive, "file.unzip.subfolder", "解压到新文件夹", 100,
                confirm: "准备把内容解压到压缩包旁的 _小秘 目录下的同名子文件夹。"),
            Define(FileCategory.Archive, "file.unzip.here", "解压到小秘目录", 90,
                confirm: "准备把内容解压到压缩包旁的 _小秘 目录。"),
            Define(FileCategory.Folder, "file.zip", "打包为 ZIP", 100),
            Define(FileCategory.Other, "file.zip", "打包为 ZIP", 60, true),
            Define(FileCategory.Other, "file.batch.rename", "按规则批量重命名", 55, true,
                confirm: "准备把 {n} 个文件重命名（模式 {{原名}}_{{序号}}）。"),
        ];
    }
}
