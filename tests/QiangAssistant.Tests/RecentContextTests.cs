using System;
using System.IO;
using QiangAssistant.Core;
using Xunit;

namespace QiangAssistant.Tests;

/// <summary>
/// 语音/面板那条路只有说话内容，文件是先前拖进小秘的，所以「这个视频」必须能认领到最近文件。
/// 真实失败（2026-09-30 装机版）：说「截取这个视频的前10秒」路由到了 file.video.trim，
/// 但执行时手上一个文件都没有，被判成「目标类型不匹配」——认锚的触发词里没有「这个视频」这一类说法。
/// </summary>
public class RecentContextTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "qiang-recent-" + Guid.NewGuid().ToString("N")[..8]);

    public RecentContextTests() => Directory.CreateDirectory(_dir);

    private string Make(string name)
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllBytes(p, new byte[] { 1, 2, 3 });
        return p;
    }

    [Theory]
    [InlineData("截取这个视频的前10秒", "video.mp4")]     // 指示词 + 类别词，本轮修的就是它
    [InlineData("把那段音频转成 mp3", "clip.wav")]
    [InlineData("这张图片压一下", "a.png")]
    [InlineData("给它转成 mp4", "video.mp4")]             // 原有说法不能退化
    [InlineData("刚才那个视频再压一下", "video.mp4")]
    [InlineData("把这个文件再压一下", "doc.docx")]        // 没有类别线索时拿登记在最前的（源文件排在输出前）
    public void 指代说法认领到对应类别的最近文件(string text, string expected)
    {
        var store = new RecentContextStore();
        store.Record(new[] { Make("doc.docx"), Make("a.png"), Make("video.mp4"), Make("clip.wav") }, Array.Empty<string>());
        Assert.EndsWith(expected, store.ResolveReferred(text));
    }

    [Theory]
    [InlineData("截取这个视频的前10秒")]
    [InlineData("这个文件转成 PDF")]   // PDF 是想要的结果，不是当前文件；没有 PDF 可认时不能硬塞一个别的文件
    public void 类别对不上时不硬塞(string text)
    {
        var store = new RecentContextStore();
        store.Record(new[] { Make("doc.docx") }, Array.Empty<string>());
        Assert.Null(store.ResolveReferred(text));
    }

    [Theory]
    [InlineData("打开网易云音乐播放邓紫棋的唯一")]
    [InlineData("把微信打开")]
    public void 没有指代语气时不认领(string text)
    {
        var store = new RecentContextStore();
        store.Record(new[] { Make("video.mp4") }, Array.Empty<string>());
        Assert.Null(store.ResolveReferred(text));
    }

    [Fact]
    public void 最近记录为空时不认领()
    {
        Assert.Null(new RecentContextStore().ResolveReferred("把这个视频压一下"));
    }

    // ===== 没有指代词也要认领：文件是先前拖给小秘的，话里只报动作 =====
    // 真实失败（2026-09-30 装机版）：拖入 数字人口播.mp4（文件名就印在菜单上）后说「截取前10秒」，
    // 路由到了 file.video.trim，执行时却因为话里没有「这个/它」而回「得先知道处理哪个文件」。

    [Fact]
    public void 工具缺目标时按类别认领最近文件_不需要指代词()
    {
        var store = new RecentContextStore();
        store.Record(new[] { Make("report.pdf"), Make("video.mp4") }, Array.Empty<string>());
        // 「截取前10秒」里既没指代词也没「视频」二字，只按工具收得下的类别找
        Assert.EndsWith("video.mp4", store.ResolveForTool([FileCategory.Video]));
    }

    [Fact]
    public void 认领只拿类别对得上的那一个()
    {
        var store = new RecentContextStore();
        // 最新的文件是 PDF，但视频工具不能拿它
        store.Record(new[] { Make("video.mp4"), Make("report.pdf") }, Array.Empty<string>());
        Assert.EndsWith("report.pdf", store.ResolveForTool([FileCategory.Pdf]));
        Assert.EndsWith("video.mp4", store.ResolveForTool([FileCategory.Video, FileCategory.Image]));
    }

    [Fact]
    public void 没有该类别的最近文件时不认领()
    {
        var store = new RecentContextStore();
        store.Record(new[] { Make("report.pdf") }, Array.Empty<string>());
        Assert.Null(store.ResolveForTool([FileCategory.Video]));
        // 声明表里查不到这个工具（非文件类工具）时不能顺手塞一个文件进去
        Assert.Null(store.ResolveForTool(Array.Empty<FileCategory>()));
    }

    [Fact]
    public void 已删除的文件不会被认领()
    {
        var gone = Make("a.mp4");
        var store = new RecentContextStore();
        store.Record(new[] { gone }, Array.Empty<string>());
        File.Delete(gone);
        Assert.Null(store.ResolveForTool([FileCategory.Video]));
    }

    [Fact]
    public void 已删除的文件不登记也就不认领()
    {
        var gone = Make("gone.mp4");
        var store = new RecentContextStore();
        store.Record(new[] { gone }, Array.Empty<string>());
        File.Delete(gone);
        store.Record(new[] { Path.Combine(_dir, "not-exist.mp4") }, Array.Empty<string>());
        Assert.Null(store.ResolveReferred("把这个视频压一下"));
    }

    [Fact]
    public void 同一次任务里源文件排在输出前面()
    {
        var src = Make("src.mp4");
        var outp = Make("src_clip_0-10.mp4");
        var store = new RecentContextStore();
        store.Record(new[] { src }, new[] { outp });
        // 说「这个视频」时应该拿到用户拖进来的那个，而不是小秘刚生成的半成品
        Assert.Equal(src, store.ResolveReferred("把这个视频压一下"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }
}
