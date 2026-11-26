using System;
using System.IO;
using QiangAssistant.Core;
using QiangAssistant.Tools.Archive;
using QiangAssistant.Tools.Media;
using QiangAssistant.Tools.Office;
using Xunit;

namespace QiangAssistant.Tests;

/// <summary>
/// 安装版把转换引擎随软件一起发（安装目录下的 tools\），所以探测器必须先认自带的那份：
/// 否则同一台机器上装了别的版本的 ffmpeg/LibreOffice，转换结果就会随机器变化。
/// </summary>
public class BundledEngineTests : IDisposable
{
    private readonly string _toolsRoot = Path.Combine(AppContext.BaseDirectory, "tools");
    private readonly bool _preexisting;

    public BundledEngineTests()
    {
        // QIANG_FFMPEG_PATH 是「强制指定」通道，会短路整条探测链，测试期间必须清掉
        Environment.SetEnvironmentVariable("QIANG_FFMPEG_PATH", null);
        _preexisting = Directory.Exists(_toolsRoot);
    }

    public void Dispose()
    {
        if (_preexisting) return;
        try { Directory.Delete(_toolsRoot, true); } catch { }
    }

    private string Stage(string relative)
    {
        var full = Path.Combine(_toolsRoot, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, "占位：只测路径探测，不当真程序跑");
        return full;
    }

    private static AppSettings NothingConfigured() => new();

    [Fact]
    public void 没随包带引擎时自带探测返回空()
    {
        Assert.Null(BundledTools.Find("ffmpeg", "ffmpeg.exe"));
    }

    /// <summary>
    /// 解压挑引擎看的是文件头，不是扩展名：下载站把 RAR 改名成 .zip 太常见，
    /// 拿 ZipFile 去开只会抛「归档损坏」，用户以为文件坏了、其实换个引擎就能开。
    /// </summary>
    [Fact]
    public void Zip签名只认PK那三种()
    {
        var dir = Path.Combine(Path.GetTempPath(), "qiang-zipmagic", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string Write(string name, byte[] head)
            {
                var p = Path.Combine(dir, name);
                File.WriteAllBytes(p, head);
                return p;
            }
            Assert.True(ArchiveService.HasZipMagic(Write("body.zip", new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x14 })));
            Assert.True(ArchiveService.HasZipMagic(Write("empty.zip", new byte[] { 0x50, 0x4B, 0x05, 0x06 })));
            Assert.True(ArchiveService.HasZipMagic(Write("split.zip", new byte[] { 0x50, 0x4B, 0x07, 0x08 })));
            // Rar!\x1A\x07 —— 名字后缀是 .zip 也不算 zip
            Assert.False(ArchiveService.HasZipMagic(Write("fake.zip", new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01 })));
            Assert.False(ArchiveService.HasZipMagic(Write("short.zip", new byte[] { 0x50, 0x4B })));
            Assert.False(ArchiveService.HasZipMagic(Path.Combine(dir, "不存在.zip")));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void 自带的ffmpeg优先于系统PATH里的那份()
    {
        var staged = Stage(Path.Combine("ffmpeg", "ffmpeg.exe"));

        var svc = new FFmpegService(NothingConfigured(), new NullLog());
        Assert.Equal(staged, svc.Detect());
    }

    [Fact]
    public void 用户在设置里手填的路径仍然大于自带()
    {
        Stage(Path.Combine("ffmpeg", "ffmpeg.exe"));
        var chosen = Stage(Path.Combine("mine", "ffmpeg.exe"));
        var settings = NothingConfigured();
        settings.FFmpegPath = chosen;

        Assert.Equal(chosen, new FFmpegService(settings, new NullLog()).Detect());
    }

    [Fact]
    public void 自带的LibreOffice与7Zip能被认出来()
    {
        var soffice = Stage(Path.Combine("libreoffice", "program", "soffice.exe"));
        var seven = Stage(Path.Combine("7zip", "7z.exe"));

        Assert.Equal(soffice, new OfficeService(NothingConfigured(), new NullLog()).DetectLibreOffice());
        Assert.Equal(seven, new ArchiveService(NothingConfigured(), new NullLog()).DetectSevenZip());
    }

    private sealed class NullLog : ILog
    {
        public void Debug(string m) { }
        public void Info(string m) { }
        public void Warn(string m) { }
        public void Error(string m, Exception? e = null) { }
    }
}
