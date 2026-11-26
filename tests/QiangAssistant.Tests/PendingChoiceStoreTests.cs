using System;
using System.Collections.Generic;
using QiangAssistant.Core;
using Xunit;

namespace QiangAssistant.Tests;

/// <summary>
/// 「列了候选就要能接着选」。工具诚实地回了 1./2./3.，但如果没人认得「第2个」，
/// 这条指令就走到死路，用户看到的效果等于功能坏了（网易云播放 AMBIGUOUS 真实踩过）。
/// </summary>
public class PendingChoiceStoreTests
{
    private static PendingChoiceStore Fresh()
    {
        var store = new PendingChoiceStore();
        return store;
    }

    private static PendingChoice Song() => new()
    {
        ToolId = "netmusic.play",
        BaseParameters = new Dictionary<string, object?> { ["task"] = "唯一 邓紫棋" },
        Options = new List<PendingOption>
        {
            new("唯一 - G.E.M.邓紫棋", new Dictionary<string, object?> { ["candidate"] = "唯一 - G.E.M.邓紫棋" }),
            new("唯一 (Live) - G.E.M.邓紫棋", new Dictionary<string, object?> { ["candidate"] = "唯一 (Live) - G.E.M.邓紫棋" }),
            new("唯一(cover:某人)", new Dictionary<string, object?> { ["candidate"] = "唯一(cover:某人)" }),
        },
    };

    [Theory]
    [InlineData("第2个")]
    [InlineData("第二个")]
    [InlineData("2")]
    [InlineData("播放第2个")]
    [InlineData("就第二首")]
    [InlineData("选 3")]
    [InlineData("第2个。")]
    public void 各种序号说法都认(string text)
    {
        var store = Fresh();
        store.Record(Song());
        var intent = store.TryResolve(text);
        Assert.NotNull(intent);
        Assert.Equal("netmusic.play", intent!.ToolId);
        Assert.Equal("唯一 邓紫棋", intent.Parameters["task"]);
        Assert.Equal("choice", intent.Source);
    }

    [Fact]
    public void 选中项的参数并入基础参数()
    {
        var store = Fresh();
        store.Record(Song());
        var intent = store.TryResolve("第2个");
        Assert.Equal("唯一 (Live) - G.E.M.邓紫棋", intent!.Parameters["candidate"]);
    }

    [Fact]
    public void 选完就作废不能重复触发()
    {
        var store = Fresh();
        store.Record(Song());
        Assert.NotNull(store.TryResolve("第1个"));
        Assert.Null(store.TryResolve("第1个"));
    }

    [Theory]
    [InlineData("第9个")]          // 超出候选数
    [InlineData("打开微信")]        // 根本不是序号
    [InlineData("压缩到50M")]       // 含数字但不是选序号
    [InlineData("第二个文件夹")]    // 后面还有别的词 → 不是纯序号
    [InlineData("")]
    public void 不是序号就交回正常路由(string text)
    {
        var store = Fresh();
        store.Record(Song());
        Assert.Null(store.TryResolve(text));
        // 没选中时挂起必须还在（换话题才由调用方 Clear）
        Assert.NotNull(store.Peek());
    }

    [Fact]
    public void 说别的话就作废挂起候选()
    {
        var store = Fresh();
        store.Record(Song());
        store.Clear();
        Assert.Null(store.Peek());
        Assert.Null(store.TryResolve("第1个"));
    }

    [Fact]
    public void 过期候选不再被接住()
    {
        var store = Fresh();
        store.Record(new PendingChoice
        {
            ToolId = "netmusic.play",
            RecordedAt = DateTime.Now.AddMinutes(-6),
            Options = new List<PendingOption> { new("x", new Dictionary<string, object?>()) },
        });
        Assert.Null(store.Peek());
        Assert.Null(store.TryResolve("第1个"));
    }

    [Theory]
    [InlineData("一", 1)]
    [InlineData("九", 9)]
    [InlineData("十", 10)]
    [InlineData("十一", 11)]
    [InlineData("二十", 20)]
    [InlineData("二十一", 21)]
    [InlineData("两", 2)]
    [InlineData("AB", 0)]
    [InlineData("", 0)]
    public void 中文数字(string text, int expect)
    {
        var got = PendingChoiceStore.ChineseNumber(text);
        Assert.Equal(expect == 0 ? null : expect, got);
    }
}
