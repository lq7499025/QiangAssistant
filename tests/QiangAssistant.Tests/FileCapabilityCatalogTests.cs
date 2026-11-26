using QiangAssistant.Core;
using QiangAssistant.Tools.Tools;
using System.IO.Compression;
using Xunit;

namespace QiangAssistant.Tests;

public sealed class FileCapabilityCatalogTests
{
    private static FileDescriptor Descriptor(FileCategory category, string format = "bin") =>
        new(@"C:\fixture." + format, false, category, format, "application/octet-stream",
            10, DateTimeOffset.UnixEpoch, 1.0, null);

    [Fact]
    public void SingleImageOmitsExplorerBasics()
    {
        var actions = FileCapabilityCatalog.CreateDefault().GetActions(
            [Descriptor(FileCategory.Image, "png")], Tools("file.image.compress", "file.image.convert.png"));

        Assert.Contains(actions, a => a.ToolId == "file.image.compress");
        Assert.DoesNotContain(actions, a => a.ToolId is "file.open_file" or "file.open_folder"
            or "file.move" or "file.delete" or "file.rename");
    }

    [Fact]
    public void MultiImageAddsAiBatchRename()
    {
        var actions = FileCapabilityCatalog.CreateDefault().GetActions(
            [Descriptor(FileCategory.Image, "png"), Descriptor(FileCategory.Image, "jpeg")],
            Tools("file.image.compress", "file.batch.rename"));

        Assert.Contains(actions, a => a.ToolId == "file.batch.rename" && a.Label == "按规则批量重命名");
    }

    [Fact]
    public void VideoConversionUsesRegisteredGenericId()
    {
        var actions = FileCapabilityCatalog.CreateDefault().GetActions(
            [Descriptor(FileCategory.Video, "mov")], Tools("file.video.convert"));

        var mp4 = Assert.Single(actions, a => a.Label == "转 MP4");
        Assert.Equal("file.video.convert", mp4.ToolId);
        Assert.Equal("mp4", mp4.Parameters["format"]);
    }

    [Fact]
    public void UnregisteredActionsExplainUnavailability()
    {
        var actions = FileCapabilityCatalog.CreateDefault().GetActions(
            [Descriptor(FileCategory.Pdf, "pdf")], []);

        Assert.All(actions, a => Assert.Equal(FileCapabilityState.Unavailable, a.State));
        Assert.All(actions, a => Assert.Equal("工具未注册", a.UnavailableReason));
    }

    [Fact]
    public void MenuModelUsesInspectedContent()
    {
        var path = Path.Combine(Path.GetTempPath(), "qiang_menu_" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            File.WriteAllBytes(path, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
            var model = new FileMenuModelBuilder(new FileInspector(), FileCapabilityCatalog.CreateDefault())
                .Build([path], Tools("file.image.compress"));

            Assert.Equal(FileCategory.Image, model.Files[0].Category);
            Assert.Contains(model.Actions, action => action.ToolId == "file.image.compress");
            Assert.Contains("扩展名", model.Files[0].Warning);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void ResolvedXlsxBuildsExcelMenuModel()
    {
        var path = Path.Combine(Path.GetTempPath(), $"qiang_{Guid.NewGuid():N}.xlsx");
        try
        {
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("[Content_Types].xml");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("<Types><Override ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/></Types>");
            }

            var model = new FileMenuModelBuilder(new FileInspector(), FileCapabilityCatalog.CreateDefault())
                .Build([path], Tools("file.office_to_pdf", "file.excel_to_csv", "file.csv_to_xlsx"));

            Assert.Equal(FileCategory.Excel, model.Files[0].Category);
            Assert.DoesNotContain(model.Actions, action => action.ToolId == "file.word_to_pdf");
            Assert.Contains(model.Actions, action =>
                action.ToolId == "file.office_to_pdf" && action.State != FileCapabilityState.Unavailable);
            // .xlsx 该看到「转 CSV」，不该看到只吃 csv 的「转 Excel」
            Assert.Contains(model.Actions, action => action.ToolId == "file.excel_to_csv");
            Assert.DoesNotContain(model.Actions, action => action.ToolId == "file.csv_to_xlsx");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Csv在Excel类别里只拿到转Excel()
    {
        var actions = FileCapabilityCatalog.CreateDefault().GetActions(
            [Descriptor(FileCategory.Excel, "csv")], Tools("file.office_to_pdf", "file.excel_to_csv", "file.csv_to_xlsx"));

        Assert.Contains(actions, a => a.ToolId == "file.csv_to_xlsx");
        Assert.DoesNotContain(actions, a => a.ToolId == "file.excel_to_csv");
    }

    [Fact]
    public void MissingEngineGraysOutWithHonestReason()
    {
        var catalog = FileCapabilityCatalog.CreateDefault(engine => engine != EngineKind.Ghostscript);
        var actions = catalog.GetActions(
            [Descriptor(FileCategory.Pdf, "pdf")], Tools("file.pdf_compress", "file.pdf_to_word"));

        var compress = Assert.Single(actions, a => a.ToolId == "file.pdf_compress");
        Assert.Equal(FileCapabilityState.Unavailable, compress.State);
        Assert.Contains("Ghostscript", compress.UnavailableReason);
        Assert.Equal(FileCapabilityState.Ready,
            Assert.Single(actions, a => a.ToolId == "file.pdf_to_word").State);
        // 灰显沉底，不挡常用动作：它后面不许再有能点的按钮。
        // 不写成 actions[^1]——PDF 工具箱越长，最后一条越是低分动作，跟本意无关。
        Assert.All(actions.SkipWhile(a => a.ToolId != "file.pdf_compress").Skip(1),
            a => Assert.Equal(FileCapabilityState.Unavailable, a.State));
    }

    [Fact]
    public void CatalogWithoutProbeBehavesAsBefore()
    {
        var actions = FileCapabilityCatalog.CreateDefault().GetActions(
            [Descriptor(FileCategory.Pdf, "pdf")], Tools("file.pdf_compress"));

        Assert.Equal(FileCapabilityState.Ready,
            Assert.Single(actions, a => a.ToolId == "file.pdf_compress").State);
    }

    /// <summary>
    /// 「目标体积」是全表唯一要用户打字填数字的字段：菜单上的 key 和工具里 GetParam 的 key 对不上时
    /// 不会报错，只会静默丢掉用户填的值，压出来的还是默认档——等于骗人（视频那行真出过这事故）。
    /// 压缩 PDF 反过来：故意不留参数层，点一下就用常用档，目标体积只从语音/Agent 走。
    /// </summary>
    [Fact]
    public void TargetSizeFieldKeysMatchWhatToolsRead()
    {
        Assert.Contains("targetKB", FieldKeys(FileCategory.Image, "png", "file.image.compress.target"));
        Assert.Contains("targetKB", FieldKeys(FileCategory.Audio, "mp3", "file.audio.compress"));
        Assert.Contains("targetSizeMB", FieldKeys(FileCategory.Video, "mp4", "file.video.compress"));
        Assert.Empty(FieldKeys(FileCategory.Pdf, "pdf", "file.pdf_compress"));
    }

    private static IReadOnlyList<string> FieldKeys(FileCategory category, string format, string toolId) =>
        FileCapabilityCatalog.CreateDefault().GetActions([Descriptor(category, format)], Tools(toolId))
            .Single(a => a.ToolId == toolId).Fields.Select(f => f.Key).ToList();

    [Fact]
    public void UnregisteredOutranksMissingEngine()
    {
        var actions = FileCapabilityCatalog.CreateDefault(_ => false).GetActions(
            [Descriptor(FileCategory.Pdf, "pdf")], []);

        Assert.Equal("工具未注册",
            Assert.Single(actions, a => a.ToolId == "file.pdf_compress").UnavailableReason);
    }

    [Fact]
    public void EngineProbedOncePerMenuBuild()
    {
        int calls = 0;
        var catalog = FileCapabilityCatalog.CreateDefault(_ => { calls++; return true; });
        catalog.GetActions([Descriptor(FileCategory.Video, "mp4")],
            Tools("file.video.trim", "file.video.compress", "file.video.rotate", "file.video.convert"));

        Assert.Equal(1, calls);
    }

    [Fact]
    public void SchemaFieldsMakeActionNeedsInput()
    {
        var actions = FileCapabilityCatalog.CreateDefault().GetActions(
            [Descriptor(FileCategory.Video, "mp4")], Tools("file.video.compress", "file.video.convert"));

        var compress = Assert.Single(actions, a => a.ToolId == "file.video.compress");
        Assert.Equal(FileCapabilityState.NeedsInput, compress.State);
        Assert.Equal(["targetSizeMB", "scaleHeight", "fps"], compress.Fields.Select(f => f.Key));
        Assert.All(compress.Fields, f => Assert.Null(f.Default)); // 留空即不下发

        Assert.Equal(FileCapabilityState.Ready,
            Assert.Single(actions, a => a.Label == "转 MP4").State); // 无 schema 的行保持一键
    }

    [Fact]
    public void RotationOffersEveryImplementedMode()
    {
        var actions = FileCapabilityCatalog.CreateDefault().GetActions(
            [Descriptor(FileCategory.Video, "mp4")], Tools("file.video.rotate"));

        Assert.Equal(["cw90", "ccw90", "180", "hflip", "vflip"],
            actions.Where(a => a.ToolId == "file.video.rotate")
                .Select(a => a.Parameters["mode"]?.ToString()));
    }

    [Fact]
    public void ConfirmTemplateTravelsWithAction()
    {
        var actions = FileCapabilityCatalog.CreateDefault().GetActions(
            [Descriptor(FileCategory.Image, "png")], Tools("file.image.compress"));

        Assert.Equal("准备把 {n} 张图片压缩到更小体积。",
            Assert.Single(actions, a => a.ToolId == "file.image.compress").ConfirmTemplate);
    }

    /// <summary>PDF 工具箱（阶段 3-A）：菜单列全，常用区没被顶爆，带参数的行开参数层。</summary>
    [Fact]
    public void PDF菜单列全工具箱且常用区没被顶爆()
    {
        var actions = FileCapabilityCatalog.CreateDefault().GetActions(
            [Descriptor(FileCategory.Pdf, "pdf")], RealTools());

        // 每一行都指向已注册工具：灰显只可能是缺引擎
        Assert.All(actions, a => Assert.NotEqual("工具未注册", a.UnavailableReason));
        // 整条菜单一次锁死：顺序 = 分数，标签 = 用户看到的字，状态 = 一键还是开参数层。
        // 「常用」是 Score>=80 的前 6 行，其余进「更多」；超过 8 行会把菜单顶出屏幕。
        Assert.Equal(
            ["转 Word=Ready", "转长图=Ready", "压缩 PDF=Ready", "转为图片…=NeedsInput", "按页拆分=Ready",
             "提取指定页…=NeedsInput", "去水印（极速）=Ready", "压缩（极速）=Ready", "拉伸铺满（极速）=Ready",
             "解除密码（极速）…=NeedsInput", "删除指定页…=NeedsInput", "加水印…=NeedsInput", "加页码…=NeedsInput"],
            actions.Select(a => $"{a.Label}={a.State}"));
        // 合并只在一次拖多本时出现，单文件菜单里不该有它
        Assert.DoesNotContain(actions, a => a.ToolId == "file.pdf_merge");

        var extract = Assert.Single(actions, a => a.ToolId == "file.pdf_extract_pages");
        Assert.Equal("pages", Assert.Single(extract.Fields).Key);
    }

    private static readonly string[] ImageToolIds =
    [
        "file.image.compress", "file.image.compress.target", "file.image.compress.lossless",
        "file.image.resize", "file.image.crop", "file.image.rotate", "file.image.watermark",
        "file.image.convert.jpg", "file.image.convert.png", "file.image.convert.webp",
        "file.image.convert", "file.image.convert.bmp", "file.image.convert.tiff",
        "file.image.to_pdf", "file.image.merge_pdf", "file.image.stitch", "file.batch.rename",
    ];

    [Fact]
    public void ImageMenuSplitsCommonFromMore()
    {
        var actions = FileCapabilityCatalog.CreateDefault().GetActions(
            [Descriptor(FileCategory.Image, "png"), Descriptor(FileCategory.Image, "jpeg")],
            Tools([.. ImageToolIds, "file.zip"]));

        // 每一行都指向已注册工具：任何一行灰显都说明 catalog 与 ToolFactory 对不上
        Assert.All(actions, a => Assert.NotEqual(FileCapabilityState.Unavailable, a.State));
        // 「常用」超过 8 行就会把菜单顶出屏幕
        Assert.Equal(8, actions.Count(a => a.Score >= 80));
        Assert.Equal(
            ["压缩图片", "压缩到指定体积…", "无损压缩", "修改尺寸…", "裁剪·改比例…", "旋转·翻转…", "加水印…", "转 JPG"],
            actions.Where(a => a.Score >= 80).OrderByDescending(a => a.Score).Select(a => a.Label));
    }

    [Fact]
    public void 单张图片的菜单里没有藏起来的转PDF()
    {
        var actions = FileCapabilityCatalog.CreateDefault().GetActions(
            [Descriptor(FileCategory.Image, "png")], Tools([.. ImageToolIds, "file.zip"]));
        var layout = FileMenuLayout.Arrange(actions);

        // 平铺后所有动作都直接可见：转 PDF 不在任何折叠组里
        Assert.DoesNotContain(layout, e => e.IsGroup);
        Assert.Contains(layout, e => e.Items[0].Label == "转 PDF…");
    }

    [Fact]
    public void ImageMenuRowsResolveAgainstTheRealToolFactory()
    {
        // catalog 写错一个 toolId，用户看到的就是「未注册的工具」——这里用真实注册表兜底
        var tools = ToolFactory.CreateDefault(new ToolServices { Log = new NullLog(), Settings = new AppSettings() }).All;
        var actions = FileCapabilityCatalog.CreateDefault().GetActions(
            [Descriptor(FileCategory.Image, "png"), Descriptor(FileCategory.Image, "jpeg")], tools);

        Assert.NotEmpty(actions);
        Assert.All(actions, a => Assert.NotEqual(FileCapabilityState.Unavailable, a.State));
    }

    [Fact]
    public void ImageMenuHidesBatchOnlyRowsForSingleFile()
    {
        var single = FileCapabilityCatalog.CreateDefault().GetActions(
            [Descriptor(FileCategory.Image, "png")], Tools(ImageToolIds)).Select(a => a.ToolId);

        Assert.DoesNotContain("file.image.merge_pdf", single);
        Assert.DoesNotContain("file.image.stitch", single);
        Assert.DoesNotContain("file.batch.rename", single);
    }

    [Fact]
    public void ParameterizedImageRowsOpenTheLayerWhilePlainOnesRunAtOnce()
    {
        var actions = FileCapabilityCatalog.CreateDefault().GetActions(
            [Descriptor(FileCategory.Image, "png")], Tools(ImageToolIds));

        var resize = Assert.Single(actions, a => a.ToolId == "file.image.resize");
        Assert.Equal(FileCapabilityState.NeedsInput, resize.State);
        Assert.Equal(["width", "height", "keepRatio", "mode", "bg"], resize.Fields.Select(f => f.Key));

        var crop = Assert.Single(actions, a => a.ToolId == "file.image.crop");
        Assert.Equal("ratio", crop.Fields[0].Key);
        Assert.Equal("1:1", crop.Fields[0].Choices![0].Value); // 有默认值 → 话术里的 {ratio} 一定展开得出

        Assert.Equal(FileCapabilityState.Ready, Assert.Single(actions, a => a.Label == "转 JPG").State);
    }

    private static IReadOnlyCollection<IQiangTool> RealTools() =>
        ToolFactory.CreateDefault(new ToolServices { Log = new NullLog(), Settings = new AppSettings() }).All;

    [Fact]
    public void EveryCatalogRowPointsAtARegisteredTool()
    {
        // catalog 与 ToolFactory 对不上时，用户点到的每一行都是「未注册的工具」——历史上真出过这事故。
        // 逐个类型翻菜单会漏掉 OnlyExt 那几行（"bin" 根本进不了 jpg 专属行），所以直接翻整表。
        var catalog = FileCapabilityCatalog.CreateDefault();
        var tools = RealTools();
        var registered = tools.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var row in catalog.Rows())
        {
            // 诚实灰显的行（.mobi/.azw3 那几本）本来就没打算点得动，也就不该有工具
            if (row.Unsupported) continue;
            Assert.True(registered.Contains(row.ToolId), $"catalog 里的 {row.ToolId} 没在 ToolFactory 注册");

            // 按声明表自己的条件挑文件：专属扩展名换成 "bin" 就永远露不了面，Multiple 行只有一个文件也不出
            var ext = row.OnlyExt.Count > 0 ? row.OnlyExt[0] : "bin";
            var descriptors = row.Multiple
                ? new[] { Descriptor(row.Category, ext), Descriptor(row.Category, ext) }
                : new[] { Descriptor(row.Category, ext) };
            var actions = catalog.GetActions(descriptors, tools);
            var shown = Assert.Single(actions, a => a.ToolId == row.ToolId && a.Label == row.Label);
            Assert.NotEqual("工具未注册", shown.UnavailableReason);
        }
    }

    [Fact]
    public void CategoriesForListsOnlyTheFileTypesThatToolAccepts()
    {
        // 执行门靠这个反查决定「能不能把最近文件塞给这个工具」：列多了会把 PDF 交给视频工具，列少了认领不到。
        var catalog = FileCapabilityCatalog.CreateDefault();
        Assert.Equal<IEnumerable<FileCategory>>([FileCategory.Video], catalog.CategoriesFor("file.video.trim"));
        Assert.Equal<IEnumerable<FileCategory>>([FileCategory.Audio], catalog.CategoriesFor("file.audio.trim"));
        // 同一工具在多个类别下都有行（打包 ZIP 对文件夹和杂类文件都开）
        Assert.Equal<IEnumerable<FileCategory>>([FileCategory.Folder, FileCategory.Other], catalog.CategoriesFor("file.zip"));
        // 诚实灰显的行没有对应工具，不能算「这个工具收这种文件」
        Assert.Empty(catalog.CategoriesFor("file.ebook.convert"));
        Assert.Empty(catalog.CategoriesFor("wechat.send"));
    }

    private static readonly string[] AudioToolIds =
    [
        "file.audio.convert", "file.audio.compress", "file.audio.trim", "file.audio.volume",
        "file.audio.denoise", "file.audio.speed", "file.audio.info",
        "file.zip", "file.batch.rename",
    ];

    [Fact]
    public void AudioMenuOffersTheFullToolkitNotJustZip()
    {
        var actions = FileCapabilityCatalog.CreateDefault().GetActions(
            [Descriptor(FileCategory.Audio, "mp3")], Tools(AudioToolIds));

        Assert.All(actions, a => Assert.NotEqual(FileCapabilityState.Unavailable, a.State));
        // 「常用」超过 8 行会把菜单顶出屏幕
        Assert.Equal(
            ["转格式…", "压缩到指定体积…", "截取片段…", "调整音量…", "降噪…", "变速…"],
            actions.Where(a => a.Score >= 80).OrderByDescending(a => a.Score).Select(a => a.Label));
    }

    [Fact]
    public void AudioRowsGrayOutWhenFFmpegIsMissing()
    {
        var actions = FileCapabilityCatalog.CreateDefault(e => e != EngineKind.FFmpeg).GetActions(
            [Descriptor(FileCategory.Audio, "mp3"), Descriptor(FileCategory.Audio, "mp3")], Tools(AudioToolIds));

        var convert = Assert.Single(actions, a => a.ToolId == "file.audio.convert");
        Assert.Equal(FileCapabilityState.Unavailable, convert.State);
        Assert.Contains("FFmpeg", convert.UnavailableReason);

        var needsFFmpeg = actions.Where(a => a.ToolId.StartsWith("file.audio.", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(needsFFmpeg);
        Assert.All(needsFFmpeg, a =>
        {
            Assert.Equal(FileCapabilityState.Unavailable, a.State);
            Assert.StartsWith("需要 FFmpeg", a.UnavailableReason);
        });
        // 只有依赖 FFmpeg 的行会灰，且灰显沉底不挡常用动作
        Assert.Equal(needsFFmpeg.Count, actions.Count(a => a.State == FileCapabilityState.Unavailable));
        Assert.Equal(FileCapabilityState.Unavailable, actions[^1].State);
    }

    [Fact]
    public void NewVideoRowsStayBelowTheCommonCutSoTheCurrentMenuIsUnchanged()
    {
        var actions = FileCapabilityCatalog.CreateDefault().GetActions(
            [Descriptor(FileCategory.Video, "mp4"), Descriptor(FileCategory.Video, "mov")], Tools(VideoToolIds));

        Assert.All(actions, a => Assert.NotEqual(FileCapabilityState.Unavailable, a.State));
        // 阶段 0 交付的「常用」那几个字，一个不多一个不少
        // （「提取音频」带了格式选项后按 ellipsis 约定改名并转为 NeedsInput，默认值仍是原来的 m4a）
        Assert.Equal(
            ["截取片段…", "拼接成一个视频", "压缩视频", "提取音频…", "降噪", "响度标准化", "顺时针旋转 90°", "转 MP4"],
            actions.Where(a => a.Score >= 80).OrderByDescending(a => a.Score).Select(a => a.Label));
        Assert.Equal(FileCapabilityState.NeedsInput,
            Assert.Single(actions, a => a.ToolId == "file.video.extract_audio").State);

        foreach (var id in new[] { "file.video.resize", "file.video.crop", "file.video.to_gif",
                     "file.video.speed", "file.video.frame", "file.video.watermark" })
            Assert.Equal(FileCapabilityState.NeedsInput, Assert.Single(actions, a => a.ToolId == id).State);
    }

    private static readonly string[] VideoToolIds =
    [
        "file.video.trim", "file.video.compress", "file.video.extract_audio", "file.video.denoise",
        "file.video.volume", "file.video.rotate", "file.video.convert",
        "file.video.concat", "file.batch.rename", "file.video.resize", "file.video.crop",
        "file.video.to_gif", "file.video.speed", "file.video.frame", "file.video.watermark",
        "file.zip",
    ];

    private static string Expand(string template, int n = 1, string name = "a.png",
        IReadOnlyDictionary<string, object?>? parameters = null) =>
        ConfirmText.Expand(template, n, name, parameters ?? new Dictionary<string, object?>());

    [Fact]
    public void ConfirmTextExpandsCountNameAndParameters()
    {
        Assert.Equal("准备把 3 张图片转 MP4。",
            Expand("准备把 {n} 张图片转 {format}。", 3, parameters: new Dictionary<string, object?> { ["format"] = "MP4" }));

        // 首个文件名走 {name}，多文件时数量走 {n}
        Assert.Equal("准备把 long-shot.mp4 截取片段。",
            Expand("准备把 {name} 截取片段。", 2, "long-shot.mp4"));
    }

    [Fact]
    public void ConfirmTextKeepsDoubledBracesLiteral()
    {
        // catalog 里写 {{原名}}，展开后必须是给用户看的 {原名}，不能被当成占位符吃掉
        var template = Assert.Single(FileCapabilityCatalog.CreateDefault().GetActions(
            [Descriptor(FileCategory.Image, "png"), Descriptor(FileCategory.Image, "jpeg")],
            Tools("file.batch.rename")), a => a.ToolId == "file.batch.rename").ConfirmTemplate;

        Assert.Equal("准备把 2 个文件重命名（模式 {原名}_{序号}）。", Expand(template!, 2));
    }

    [Fact]
    public void ConfirmTextTreatsUnknownAndUnpairedBracesAsSafe()
    {
        Assert.Equal("缺参数就留空: <>", Expand("缺参数就留空: <{nope}>"));
        Assert.Equal("没闭合的大括号原样留着 {n", Expand("没闭合的大括号原样留着 {n"));
    }

    // ==================== 菜单布局：一级平铺，拖入文件后所有功能直接可选 ====================

    private static List<FileCapabilityAction> Menu(FileCategory category, string ext) =>
        FileCapabilityCatalog.CreateDefault()
            .GetActions([Descriptor(category, ext)], []).ToList();

    [Theory]
    [InlineData(FileCategory.Image, "png")]
    [InlineData(FileCategory.Video, "mp4")]
    [InlineData(FileCategory.Audio, "mp3")]
    [InlineData(FileCategory.Pdf, "pdf")]
    [InlineData(FileCategory.Ebook, "epub")]
    public void 菜单一级平铺_不折叠不分组(FileCategory category, string ext)
    {
        var entries = FileMenuLayout.Arrange(Menu(category, ext));
        // 每个动作独占一格：没有分类折叠入口，也没有「更多功能」组
        Assert.All(entries, e => Assert.False(e.IsGroup, $"出现折叠入口「{e.Label}」"));
        Assert.All(entries, e => Assert.Single(e.Items));
    }

    [Theory]
    [InlineData(FileCategory.Image, "png")]
    [InlineData(FileCategory.Video, "mp4")]
    [InlineData(FileCategory.Audio, "mp3")]
    [InlineData(FileCategory.Pdf, "pdf")]
    [InlineData(FileCategory.Ebook, "epub")]
    public void 平铺不丢动作(FileCategory category, string ext)
    {
        var actions = Menu(category, ext);
        var shown = FileMenuLayout.Arrange(actions).SelectMany(e => e.Items)
            .Select(a => a.ToolId + "|" + a.Label).OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.Equal(actions.Select(a => a.ToolId + "|" + a.Label).OrderBy(x => x, StringComparer.Ordinal), shown);
    }

    [Fact]
    public void 平铺按分值从高到低排()
    {
        var actions = FileMenuLayout.Arrange(Menu(FileCategory.Video, "mp4")).Select(e => e.Items[0]).ToList();
        // 100 分的截取片段排在 95 分的压缩视频前面，且整体严格按分值降序
        Assert.True(actions.FindIndex(a => a.Label == "截取片段…") < actions.FindIndex(a => a.Label == "压缩视频"),
            string.Join(" / ", actions.Select(a => a.Label)));
        Assert.Equal(actions.OrderByDescending(a => a.Score).Select(a => a.ToolId), actions.Select(a => a.ToolId));
    }

    [Fact]
    public void 常用动作仍然直接可见()
    {
        var entries = FileMenuLayout.Arrange(Menu(FileCategory.Pdf, "pdf"));
        Assert.Contains(entries, e => e.Items[0].Label == "转 Word");
        Assert.Contains(entries, e => e.Items[0].Label == "压缩 PDF");
    }

    internal static IReadOnlyCollection<IQiangTool> Tools(params string[] ids) =>
        ids.Select(id => (IQiangTool)new FakeTool(id)).ToList();

    private sealed class NullLog : ILog
    {
        public void Debug(string m) { }
        public void Info(string m) { }
        public void Warn(string m) { }
        public void Error(string m, Exception? e = null) { }
    }

    private sealed class FakeTool(string id) : IQiangTool
    {
        public string Id => id;
        public string Name => id;
        public string Description => id;
        public TargetType[] AcceptedTargetTypes => [TargetType.File, TargetType.Folder];
        public RiskLevel Risk => RiskLevel.Low;
        public bool CanExecute(ToolRequest request) => true;
        public Task<ToolResult> ExecuteAsync(ToolRequest request, IProgress<ToolProgress>? progress, CancellationToken ct) =>
            Task.FromResult(ToolResult.Ok("ok"));
    }
}
