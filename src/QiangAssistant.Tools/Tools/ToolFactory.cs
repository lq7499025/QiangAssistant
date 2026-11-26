using QiangAssistant.Core;
using QiangAssistant.Tools.Archive;
using QiangAssistant.Tools.Media;
using QiangAssistant.Tools.Office;
using QiangAssistant.Tools.Pdf;

namespace QiangAssistant.Tools.Tools;

/// <summary>组装默认 ToolRegistry（文件 + Windows + 浏览器 + OCR）。</summary>
public static class ToolFactory
{
    public static ToolRegistry CreateDefault(ToolServices services)
    {
        var ffmpeg = new FFmpegService(services.Settings, services.Log);
        var archive = new ArchiveService(services.Settings, services.Log);
        var office = new OfficeService(services.Settings, services.Log);
        var pdf = new PdfService(services.Settings, services.Log);

        var registry = new ToolRegistry(services.Log);
        registry.RegisterAll(new IQiangTool[]
        {
            // 文件
            new ImageCompressTool(services),
            new LosslessCompressTool(services),
            new ImageConvertTool(services, "jpg"),
            new ImageConvertTool(services, "png"),
            new ImageConvertTool(services, "webp"),
            new ImageConvertTool(services, "bmp"),
            new ImageConvertTool(services, "tiff"),
            new ImageConvertAnyTool(services),
            new ImageResizeTool(services),
            new ImageCropTool(services),
            new ImageRotateTool(services),
            new ImageCompressTargetTool(services),
            new ImageWatermarkTool(services),
            new ImageToPdfTool(services),
            new ImageMergePdfTool(services),
            new ImageStitchTool(services),
            new BatchRenameTool(services),
            new VideoCompressTool(services, ffmpeg),
            new VideoConvertTool(services, ffmpeg),
            new ExtractAudioTool(services, ffmpeg),
            new VideoTrimTool(services, ffmpeg),
            new VideoDenoiseTool(services, ffmpeg),
            new VideoVolumeTool(services, ffmpeg),
            new VideoRotateTool(services, ffmpeg),
            new VideoProcessTool(services, ffmpeg),
            new VideoConcatTool(services, ffmpeg),
            // 音频（FileCategory.Audio 原先零工具）
            new AudioConvertTool(services, ffmpeg),
            new AudioCompressTool(services, ffmpeg),
            new AudioTrimTool(services, ffmpeg),
            new AudioVolumeTool(services, ffmpeg),
            new AudioDenoiseTool(services, ffmpeg),
            new AudioSpeedTool(services, ffmpeg),
            new AudioInfoTool(services, ffmpeg),
            // 视频补全
            new VideoResizeTool(services, ffmpeg),
            new VideoRatioTool(services, ffmpeg),
            new VideoFrameTool(services, ffmpeg),
            new VideoToGifTool(services, ffmpeg),
            new VideoWatermarkTool(services, ffmpeg),
            new VideoSpeedTool(services, ffmpeg),
            new ZipTool(services, archive),
            new UnzipTool(services, archive, toSubfolder: false),
            new UnzipTool(services, archive, toSubfolder: true),
            new WordToPdfTool(services, office),
            new OfficeToPdfTool(services, office),
            new ExcelToCsvTool(services, office),
            new ExcelSummaryTool(services, office),
            new CsvToXlsxTool(services, office),
            new PptToImagesTool(services, office),
            new PdfToWordTool(services),
            new PdfToLongImageTool(services, pdf),
            new WordToLongImageTool(services, office, pdf),
            new PdfCompressTool(services, pdf),
            // PDF 工具箱（进程内，零安装）
            new PdfToImagesTool(services),
            new PdfSplitTool(services, pdf),
            new PdfMergeTool(services),
            new PdfExtractPagesTool(services),
            new PdfRemovePagesTool(services),
            new PdfWatermarkTool(services),
            new PdfPageNumbersTool(services),
            // 极速 PDF 工具箱（内置 WebView2 里的本地 HTML 引擎，替代旧的「瘦身（转图片）」）
            new PdfFastWatermarkTool(services),
            new PdfFastCompressTool(services),
            new PdfFastStretchTool(services),
            new PdfFastUnlockTool(services),
            // 电子书（EPUB 进程内解析，零安装）
            new EpubToTxtTool(services),
            new EpubToPdfTool(services),
            new EbookInfoTool(services),
            new OpenFileTool(services),
            new OpenFolderTool(services),
            new VerifyPathTool(services),
            new FindFolderTool(services),
            new FileSearchTool(services),
            // Windows
            new LaunchAppTool(services),
            new FocusWindowTool(services),
            new ClickUiElementTool(services),
            new InputTextTool(services),
            new SendHotkeyTool(services),
            new ScreenshotTool(services),
            new StartScreenRecordingTool(services),
            new StopScreenRecordingTool(services),
            // 应用管理（目录/运行实例/窗口）
            new AppListTool(services),
            new AppFindTool(services),
            new AppLaunchTool(services),
            new AppActivateTool(services, "app.activate", "切换应用前台", verifyForeground: false),
            new AppActivateTool(services, "app.focus", "聚焦应用窗口", verifyForeground: true),
            new AppWindowStateTool(services),
            new AppCloseTool(services),
            // 通用 UIA
            new UiInspectTool(services),
            new UiFindTool(services),
            new UiClickTool(services),
            new UiTypeTool(services),
            new UiSelectTool(services),
            new UiScrollTool(services),
            new UiHotkeyTool(services),
            new UiWaitTool(services),
            new UiVerifyTool(services),
            // 浏览器
            new OpenUrlTool(services),
            new ClickDomTool(services),
            new InputDomTool(services),
            new ExtractPageTextTool(services),
            new FindImagesTool(services),
            new DownloadImageTool(services),
            new DownloadPublicResourceTool(services),
            // 浏览器快照/引用号（结构化操作，保留截图与视觉兜底）
            new BrowserSnapshotTool(services),
            new BrowserFindTool(services),
            new BrowserClickRefTool(services),
            new BrowserFillRefTool(services),
            new BrowserScrollTool(services),
            new BrowserVerifyTool(services),
            new BrowserRunStepsTool(services),
            // OCR
            new ReadRegionTextTool(services),
            new ReadWindowTextTool(services),
            // 视觉 Agent（多步顺序桌面任务）
            new VisionAgentTool(services),
            // 网易云音乐确定性 Skill（搜索/播放/控制/验证，LOW 风险）
            new NetmusicSearchTool(services),
            new NetmusicPlayTool(services),
            new NetmusicControlTool(services, "netmusic.pause", "暂停/继续播放", "暂停或继续网易云音乐播放（系统媒体键）。", "play_pause"),
            new NetmusicControlTool(services, "netmusic.next", "下一首", "网易云音乐下一首（系统媒体键）。", "next"),
            new NetmusicVerifyTool(services),
            // WPS/Word 文档 Skill（COM 优先，无宏）
            new WpsNewWordTool(services),
            new WpsOpenDocumentTool(services),
            new WpsInsertTextTool(services),
            new WpsSaveDocumentTool(services),
            new WpsExportPdfTool(services),
            new WpsVerifyDocumentTool(services),
            // 微信 Skill（发送为 HIGH，确认+幂等+验证）
            new WechatFindContactTool(services),
            new WechatOpenChatTool(services),
            new WechatPrepareMessageTool(services),
            new WechatPreviewMessageTool(services),
            new WechatSendMessageTool(services),
            new WechatVerifySentTool(services),
            // 抖音网页版只读 Skill（无发布/删除/点赞/关注工具）
            new DouyinOpenTool(services),
            new DouyinSearchTool(services),
            new DouyinPlayTool(services),
            new DouyinVerifyTool(services),
            // OpenCLI 可选只读桥接（默认关）
            new OpenCliStatusTool(services),
            // AI 管家
            new ClipboardAiTool(services),
            new ScreenAskTool(services),
            new VolumeTool(services),
            new MediaControlTool(services),
            new FindLargeFilesTool(services),
            new ChatTool(services),
        });
        return registry;
    }

    /// <summary>FFmpeg 实例（供录屏控制器等复用同一检测结果）。</summary>
    public static FFmpegService CreateFFmpeg(ToolServices services) => new(services.Settings, services.Log);

    /// <summary>
    /// 文件菜单的引擎探针：决定「缺引擎」的动作是灰显说明，还是照常可点。
    /// 复用工具侧同一批 service 实例（检测结果带缓存，换实例会重复探测并重复打日志）。
    /// 任何探测异常都算「不可用」——菜单在拖拽路径上同步构建，不能抛。
    /// </summary>
    public static Func<EngineKind, bool> CreateEngineProbe(ToolServices services, FFmpegService? ffmpeg = null)
    {
        ffmpeg ??= CreateFFmpeg(services);
        var office = new OfficeService(services.Settings, services.Log);
        var archive = new ArchiveService(services.Settings, services.Log);
        var pdf = new PdfService(services.Settings, services.Log);
        var agent = services.Agent;

        bool Safe(Func<bool> probe)
        {
            try { return probe(); }
            catch (Exception ex) { services.Log.Warn($"引擎探测失败: {ex.Message}"); return false; }
        }

        return engine => engine switch
        {
            EngineKind.None => true,
            EngineKind.FFmpeg => Safe(() => ffmpeg.Detect() is not null),
            EngineKind.LibreOffice => Safe(() => office.DetectLibreOffice() is not null),
            // Word/WPS COM 或 LibreOffice 任一可用即可，否则 Word-only 机器会被误灰显。
            EngineKind.OfficeConverter => Safe(() => office.IsWordInstalled || office.DetectLibreOffice() is not null),
            EngineKind.SevenZip => Safe(() => archive.DetectSevenZip() is not null),
            EngineKind.Ghostscript => Safe(() => pdf.DetectGhostscript() is not null),
            EngineKind.ChromiumPrint => Safe(() => agent is AgentClient client && client.HasCapability("browser")),
            EngineKind.Calibre => false, // 明确不支持，永久灰显
            _ => true,
        };
    }
}
