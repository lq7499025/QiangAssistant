using QiangAssistant.Core;

namespace QiangAssistant.Tools.Tools;

/// <summary>
/// 极速 PDF 工具的入口。拖入文件、选中菜单后由后台执行器直接运算并写盘
/// （pdf.js 分析版面 + pdf-lib 重组 + 浏览器图像编码），不弹窗、不经 Python agent。
/// 工具本身只负责校验文件、把调用交给宿主，并把结果话术交给上层展示。
/// </summary>
public abstract class PdfFastToolBase : QiangToolBase
{
    private readonly string _feature;
    private readonly string _label;

    protected PdfFastToolBase(ToolServices s, string feature, string label) : base(s)
    {
        _feature = feature;
        _label = label;
    }

    public override TargetType[] AcceptedTargetTypes => [TargetType.File];
    public override RiskLevel Risk => RiskLevel.Low;

    public override bool CanExecute(ToolRequest r) =>
        r.AllFilePaths().Any(p => p.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase));

    public override async Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var run = Services.RunPdfFastTool;
        if (run is null)
            return ToolResult.Fail("当前运行模式不支持 PDF 极速工具，请在桌面端使用。");

        var files = r.AllFilePaths()
            .Where(p => p.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (files.Count == 0)
            return ToolResult.Fail($"请拖入要{_label}的 PDF 文件。");

        var password = (r.GetParam<string>("password", "") ?? "").Trim();
        try
        {
            return await run(_feature, files, password.Length == 0 ? null : password, progress, ct);
        }
        catch (Exception ex)
        {
            Services.Log.Error($"PDF {_label}执行失败", ex);
            return ToolResult.Fail($"PDF {_label}失败：{ex.Message}");
        }
    }
}

/// <summary>识别并裁掉扫描全能王右下角水印，按版面保留正文。</summary>
public sealed class PdfFastWatermarkTool : PdfFastToolBase
{
    public PdfFastWatermarkTool(ToolServices s) : base(s, "watermark", "去水印") { }
    public override string Id => "file.pdf.fast.watermark";
    public override string Name => "PDF 去水印（极速）";
    public override string Description => "本地引擎识别并裁掉扫描件角落水印，正文原样保留；拖入即处理，支持批量。";
}

/// <summary>图像级重编码压缩：不整页渲染，直接换图像流，速度快且保留版面结构。</summary>
public sealed class PdfFastCompressTool : PdfFastToolBase
{
    public PdfFastCompressTool(ToolServices s) : base(s, "compress", "压缩") { }
    public override string Id => "file.pdf.fast.compress";
    public override string Name => "PDF 压缩（极速）";
    public override string Description => "本地引擎对页内图像重采样压缩，保留版面结构；拖入即处理，支持批量。";
}

/// <summary>去水印后把正文按比例放大铺满整页，同时完成压缩。</summary>
public sealed class PdfFastStretchTool : PdfFastToolBase
{
    public PdfFastStretchTool(ToolServices s) : base(s, "stretch", "拉伸铺满") { }
    public override string Id => "file.pdf.fast.stretch";
    public override string Name => "PDF 拉伸铺满（极速）";
    public override string Description => "去掉角落水印并把正文放大到满页，等比居中不变形；本地完成。";
}

/// <summary>去除所有者密码与权限限制；打开密码正确时也能去除。</summary>
public sealed class PdfFastUnlockTool : PdfFastToolBase
{
    public PdfFastUnlockTool(ToolServices s) : base(s, "unlock", "解除密码") { }
    public override string Id => "file.pdf.fast.unlock";
    public override string Name => "PDF 解除密码（极速）";
    public override string Description => "本地引擎去除所有者密码与编辑/打印限制，证书加密不支持。";
}
