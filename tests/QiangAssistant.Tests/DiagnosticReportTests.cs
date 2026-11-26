using QiangAssistant.Core;
using QiangAssistant.Core.Diagnostics;
using QiangAssistant.Windows.Diagnostics;
using Xunit;

namespace QiangAssistant.Tests;

/// <summary>
/// 「设置 → 诊断」那份文档。验的三件事都跟"能不能直接发给别人"有关：
/// 密钥不能漏、报错的来龙去脉要在、机型必须采得到。
/// </summary>
public sealed class DiagnosticReportTests
{
    private static readonly DateTime At = new(2026, 9, 29, 15, 4, 4);

    private static DiagnosticReport Report(List<string>? logLines = null,
        Func<string, string>? redact = null, List<string>? failed = null) => new()
    {
        GeneratedAt = At,
        App = [("应用版本", "0.9.0")],
        Machine = [("制造商 / 型号", "LENOVO / ThinkPad X1")],
        LogLines = logLines ?? [],
        FailedTasks = failed ?? [],
        Redact = redact ?? (s => s),
    };

    private static string Line(DateTime t, string level, string msg) =>
        $"{t:yyyy-MM-dd HH:mm:ss.fff} [{level}] {msg}";

    [Fact]
    public void RegisteredSecretNeverReachesTheDocument()
    {
        const string key = "zsk-abcdefghijklmnopqrstuvwxyz012345";
        var lines = new List<string>
        {
            Line(At, "INFO", $"发起请求，头里带 {key}"),
            Line(At, "ERROR", $"LLM 调用失败：Bearer {key}"),
        };
        var doc = Report(lines, s => s.Replace(key, "***")).Build();

        Assert.DoesNotContain(key, doc);
        Assert.Contains("***", doc);
    }

    /// <summary>调用方没注册密钥时也得拦得住：文档是要发出去的，不能赌打码的人想到了没。</summary>
    [Fact]
    public void SkStyleKeyIsMaskedEvenWithoutARegisteredRedactor()
    {
        var doc = Report([Line(At, "ERROR", "请求被拒 sk-abcdef1234567890ghij")]).Build();
        Assert.DoesNotContain("sk-abcdef1234567890ghij", doc);
        Assert.Contains("请求被拒", doc);
    }

    [Fact]
    public void OrdinarySentencesSurviveTheMask()
    {
        var doc = Report([Line(At, "ERROR", "找不到文件 C:\\Users\\me\\Downloads\\合同.pdf")]).Build();
        Assert.Contains("找不到文件", doc);
        Assert.Contains("合同.pdf", doc);
    }

    [Fact]
    public void ErrorBlockCarriesTheLinesAroundIt()
    {
        var lines = new List<string>
        {
            Line(At, "INFO", "任务开始：转 PDF"),
            Line(At, "INFO", "选中引擎 LibreOffice"),
            Line(At, "ERROR", "soffice 退出码 1"),
            "System.Exception: 启动失败",          // 异常堆栈：没有时间戳前缀，属于上一条
            Line(At.AddSeconds(2), "INFO", "已回退到默认引擎"),
            Line(At.AddSeconds(4), "INFO", "任务结束"),
            Line(At.AddSeconds(30), "INFO", "下一次任务开始"),
        };
        var blocks = DiagnosticReport.ErrorBlocks(lines);

        var only = Assert.Single(blocks);
        Assert.Contains("任务开始：转 PDF", only);           // 前两条
        Assert.Contains("soffice 退出码 1", only);
        Assert.Contains("System.Exception: 启动失败", only);  // 堆栈没被切走
        Assert.Contains("已回退到默认引擎", only);            // 后两条
        Assert.Contains("任务结束", only);
        Assert.DoesNotContain("下一次任务开始", only);        // 再往后就不摘了
    }

    [Fact]
    public void AdjacentErrorsMergeIntoOneBlock()
    {
        var lines = Enumerable.Range(0, 5)
            .Select(i => Line(At.AddSeconds(i), "ERROR", $"第{i}次失败"))
            .ToList();
        var blocks = DiagnosticReport.ErrorBlocks(lines);

        Assert.Single(blocks);
        Assert.Contains("第4次失败", blocks[0]);
    }

    [Fact]
    public void InfoOnlyLogsProduceNoBlocks()
    {
        Assert.Empty(DiagnosticReport.ErrorBlocks([Line(At, "INFO", "一切正常")]));
    }

    [Fact]
    public void DocumentHoldsMachineFactsAndFailureRows()
    {
        var doc = Report(failed: ["09-28 10:11 转为 PDF｜「把 a.docx 转 pdf」→ 引擎退出码 1"]).Build();

        Assert.Contains("【机器与系统】", doc);
        Assert.Contains("LENOVO / ThinkPad X1", doc);
        Assert.Contains("【最近失败的任务】", doc);
        Assert.Contains("引擎退出码 1", doc);
    }
    [Fact]
    public void EmptyLogSaysSoInsteadOfPrintingNothing()
    {
        Assert.Contains("（没有记录到报错或警告）", Report().Build());
    }

    [Fact]
    public void OnlyTheLastSevenDaysOfLogsAreRead()
    {
        var dir = Path.Combine(Path.GetTempPath(), "qiang-diag-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "app-20260929.log"), "今天的报错\n");
            File.WriteAllText(Path.Combine(dir, "app-20260923.log"), "七天前的报错\n");
            File.WriteAllText(Path.Combine(dir, "app-20260922.log"), "第八天的报错\n");
            File.WriteAllText(Path.Combine(dir, "notes.txt"), "不该读的文件\n");

            var lines = DiagnosticReport.CollectLogLines(dir, days: 7, now: At);

            Assert.Contains("今天的报错", lines);
            Assert.Contains("七天前的报错", lines);
            Assert.DoesNotContain("第八天的报错", lines);
            Assert.DoesNotContain("不该读的文件", lines);
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>装机版到底采得到采不到机型，只能真机验；这条至少保证注册表那几路没整体失败。</summary>
    [Fact]
    public void MachineFactsCollectsTheBasicsOnThisBox()
    {
        var rows = MachineFacts.Collect();
        Assert.Contains(rows, r => r.Label == "制造商 / 型号" && r.Value.Contains('/'));
        Assert.Contains(rows, r => r.Label == "操作系统" && r.Value.StartsWith("Windows"));
        Assert.Contains(rows, r => r.Label == "物理内存" && r.Value.EndsWith("GB"));
    }
}
