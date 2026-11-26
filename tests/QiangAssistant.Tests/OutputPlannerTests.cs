using QiangAssistant.Core;
using Xunit;

namespace QiangAssistant.Tests;

public sealed class OutputPlannerTests : IDisposable
{
    private static readonly string TempRoot = Path.Combine(Path.GetTempPath(), "qiang_output_" + Guid.NewGuid().ToString("N"));

    public OutputPlannerTests() => Directory.CreateDirectory(TempRoot);

    public void Dispose()
    {
        try { if (Directory.Exists(TempRoot)) Directory.Delete(TempRoot, true); } catch { }
    }

    private string Touch(string relativePath)
    {
        var path = Path.Combine(TempRoot, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [1, 2, 3]);
        return path;
    }

    [Fact]
    public void 输出目录_在源文件旁加_小秘后缀()
    {
        Assert.Equal(@"C:\work\报告_小秘", OutputPlanner.OutputDir(@"C:\work\报告.docx"));
    }

    [Fact]
    public void 输出文件名_保留原名_换目标扩展名()
    {
        var planned = OutputPlanner.PlanFile(@"C:\work\报告.docx", @"C:\work\报告_小秘", "pdf");
        Assert.Equal(Path.Combine(@"C:\work\报告_小秘", "报告.pdf"), planned);
    }

    [Fact]
    public void 目标扩展名_大小写与前导点归一()
    {
        Assert.Equal("pdf", OutputPlanner.NormalizeExt(".PDF"));
        Assert.Equal("jpg", OutputPlanner.NormalizeExt("jpeg"));
        Assert.Equal("png", OutputPlanner.NormalizeExt(" png "));
        Assert.Throws<ArgumentException>(() => OutputPlanner.NormalizeExt("  "));
    }

    [Fact]
    public void 同名冲突_追加空格括号序号()
    {
        var src = Touch("冲突\\a.png");
        var first = OutputPlanner.EnsureFile(src, "jpg", out var dir);
        Assert.Equal(Path.Combine(dir, "a.jpg"), first);

        File.WriteAllBytes(first, [9]);
        var second = OutputPlanner.EnsureFile(src, "jpg", out _);
        Assert.Equal(Path.Combine(dir, "a (2).jpg"), second);
    }

    [Fact]
    public void 二次拖入输出目录_不再嵌套_幂等()
    {
        var product = Touch("幂等\\视频_小秘\\视频.mp4");
        var dir = OutputPlanner.OutputDir(product);
        Assert.Equal(Path.GetDirectoryName(product), dir);

        var planned = OutputPlanner.PlanFile(product, dir, "mp4");
        // 与源同名，但绝不覆盖源文件：EnsureFile 会去重成 "视频 (2).mp4"
        var actual = OutputPlanner.EnsureFile(product, "mp4", out _);
        Assert.NotEqual(product, actual);
        Assert.Equal(Path.Combine(dir, "视频 (2).mp4"), actual);
        Assert.False(planned.Contains("_小秘_小秘"));
    }

    [Fact]
    public void 旧版橙子目录_仍被识别为产物目录_不嵌套()
    {
        // 老版本生成的「_橙子」目录里的成品再拖进来，仍落在原目录，不会套出「_小秘_橙子」
        var product = Touch("兼容\\报告_橙子\\报告.pdf");
        var dir = OutputPlanner.OutputDir(product);
        Assert.Equal(Path.GetDirectoryName(product), dir);

        var actual = OutputPlanner.EnsureFile(product, "docx", out _);
        Assert.StartsWith(Path.Combine(TempRoot, "兼容", "报告_橙子"), actual);
        Assert.False(actual.Contains("_小秘"));
    }

    [Fact]
    public void 批量多文件_共用同一输出目录()
    {
        var a = Touch("批量\\x.jpg");
        var b = Touch("批量\\y.png");
        var dir = OutputPlanner.OutputDirForBatch([a, b]);
        Assert.Equal(Path.Combine(Path.GetDirectoryName(a)!, "x_小秘"), dir);
    }

    [Fact]
    public void 批量跨目录_取最深公共祖先()
    {
        var a = Touch("公共\\一层\\二层的甲\\m.jpg");
        var b = Touch("公共\\一层\\二层的乙\\n.jpg");
        var dir = OutputPlanner.OutputDirForBatch([a, b]);
        Assert.Equal(Path.Combine(TempRoot, "公共", "一层", "m_小秘"), dir);
    }

    [Fact]
    public void 批量已在输出目录内_直接复用不嵌套()
    {
        var a = Touch("复用\\out_小秘\\a.jpg");
        var b = Touch("复用\\out_小秘\\b.jpg");
        Assert.Equal(Path.GetDirectoryName(a), OutputPlanner.OutputDirForBatch([a, b]));
    }

    [Fact]
    public void 批量无公共目录_退回首个源所在目录()
    {
        var a = Touch("甲侧\\x.jpg");
        var dir = OutputPlanner.OutputDirForBatch([a, @"Z:\另一处\not\y.jpg"]);
        Assert.Equal(Path.Combine(Path.GetDirectoryName(a)!, "x_小秘"), dir);
    }

    [Fact]
    public void 批量空列表_抛参数异常()
    {
        Assert.Throws<ArgumentException>(() => OutputPlanner.OutputDirForBatch(Array.Empty<string>()));
    }

    [Fact]
    public void 文件夹打包_输出落在其父目录()
    {
        var folder = Path.Combine(TempRoot, "待打包");
        Directory.CreateDirectory(folder);
        Assert.Equal(TempRoot, OutputPlanner.OutputDir(folder));
    }

    [Fact]
    public void 源文件绝不出现在输出路径()
    {
        foreach (var src in new[] { Touch("不覆盖\\p.png"), Touch("不覆盖\\q.jpg"), Touch("不覆盖\\r.webp") })
        {
            var outPath = OutputPlanner.EnsureFile(src, "pdf", out _);
            Assert.NotEqual(src, outPath);
            Assert.DoesNotContain(Path.GetFileName(src), outPath);
            Assert.True(File.Exists(src));
        }
    }

    [Fact]
    public void 非法字符与超长主干_清洗后不抛异常()
    {
        var stem = new string('长', 200);
        var planned = OutputPlanner.PlanFile($@"C:\work\a<b>c|d?e*{stem}.png", @"C:\out", "jpg");
        var name = Path.GetFileNameWithoutExtension(planned);
        Assert.DoesNotContain('<', name);
        Assert.DoesNotContain('|', name);
        Assert.True(name.Length <= 80);
    }

    [Fact]
    public void Windows保留名_作为主干时自动加前缀()
    {
        Assert.Equal("_CON", OutputPlanner.SafeStem("CON"));
        Assert.Equal("_nul", OutputPlanner.SafeStem("nul"));
        Assert.Equal("_com1", OutputPlanner.SafeStem("com1"));
        Assert.Equal("正常名字", OutputPlanner.SafeStem("正常名字"));
        Assert.Equal("输出", OutputPlanner.SafeStem("..."));
    }

    [Fact]
    public void 中文与emoji主干_原样保留()
    {
        Assert.Equal("报告 2026 🍊", OutputPlanner.SafeStem("报告 2026 🍊"));
    }

    [Fact]
    public void 识别小秘产物目录()
    {
        var inside = Touch("识别\\产物_小秘\\内层\\z.pdf");
        Assert.True(OutputPlanner.IsUnderOutputDir(inside));
        Assert.True(OutputPlanner.IsUnderOutputDir(Path.Combine(TempRoot, "识别", "产物_小秘")));
        Assert.False(OutputPlanner.IsUnderOutputDir(Touch("识别\\普通\\z.pdf")));
    }

    [Fact]
    public void 操作后缀_拼在主干与扩展名之间()
    {
        var planned = OutputPlanner.PlanFile(@"C:\work\报告.docx", @"C:\work\报告_小秘", "pdf", "compressed");
        Assert.Equal(Path.Combine(@"C:\work\报告_小秘", "报告_compressed.pdf"), planned);
    }

    [Fact]
    public void 空白后缀_不留悬空下划线()
    {
        Assert.Equal("报告.pdf", Path.GetFileName(OutputPlanner.PlanFile(@"C:\work\报告.docx", @"C:\work", "pdf", null)));
        Assert.Equal("报告.pdf", Path.GetFileName(OutputPlanner.PlanFile(@"C:\work\报告.docx", @"C:\work", "pdf", "   ")));
    }

    [Fact]
    public void 后缀里的非法字符与路径分隔_一并清洗()
    {
        var planned = OutputPlanner.PlanFile(@"C:\work\a.png", @"C:\out", "jpg", "../evil:x");
        Assert.Equal(Path.Combine(@"C:\out", "a_.._evil_x.jpg"), planned);
    }

    [Fact]
    public void 带后缀的产物_同目录多次操作互不覆盖()
    {
        var src = Touch("后缀\\b.png");
        var first = OutputPlanner.EnsureFile(src, "jpg", out var dir, "compressed");
        File.WriteAllBytes(first, [1]);
        var second = OutputPlanner.EnsureFile(src, "jpg", out _, "compressed");
        Assert.Equal(Path.Combine(dir, "b_compressed (2).jpg"), second);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void 解压子目录_重名追加空格括号序号()
    {
        var parent = Path.Combine(TempRoot, "解压");
        var first = OutputPlanner.EnsureSubDir(parent, "包A");
        Assert.Equal(Path.Combine(parent, "包A"), first);
        Assert.True(Directory.Exists(first));

        Assert.Equal(Path.Combine(parent, "包A (2)"), OutputPlanner.EnsureSubDir(parent, "包A"));
        Assert.Equal(Path.Combine(parent, "包A (3)"), OutputPlanner.EnsureSubDir(parent, "包A"));
    }
}
