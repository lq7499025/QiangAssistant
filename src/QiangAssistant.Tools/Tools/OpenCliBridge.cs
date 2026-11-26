using System.Diagnostics;
using System.IO;
using System.Text;
using QiangAssistant.Core;

namespace QiangAssistant.Tools.Tools;

/// <summary>
/// OpenCLI（github.com/jackwener/opencli，Apache-2.0）可选只读桥接。
/// 策略（提示词第十七节）：
///   1. 默认关闭（settings.OpenCliEnabled=false）；未安装/未启用时主程序一切正常；
///   2. 只做探测 + 接口 + 文档，不猜测其命令格式，不把自然语言翻译成 OpenCLI 命令；
///   3. 只允许白名单只读命令（get_url / read_page / list_tabs / screenshot）；
///   4. 参数一律 ArgumentList；超时/取消/输出截断；日志只记命令名，不记敏感参数。
/// 若未来实际安装了 OpenCLI，先运行 opencli.status 查看探测结果再决定是否放行。
/// </summary>
public static class OpenCliClient
{
    /// <summary>允许的只读子命令白名单（第一阶段）。</summary>
    public static readonly IReadOnlyList<string> ReadOnlyCommands = ["get_url", "read_page", "list_tabs", "screenshot", "--version", "--help"];

    public static string? FindExecutable(AppSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.OpenCliExecutablePath))
            return File.Exists(settings.OpenCliExecutablePath) ? settings.OpenCliExecutablePath : null;
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        return pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(d => Path.Combine(d.Trim(), "opencli.exe"))
            .FirstOrDefault(File.Exists);
    }

    /// <summary>探测：是否存在 + 版本输出。任何失败都返回可读原因，不伪装可用。</summary>
    public static (bool Ok, string Detail, string? Version) Probe(AppSettings settings, ILog log)
    {
        if (!settings.OpenCliEnabled)
            return (false, "OpenCLI 未启用（设置 → OpenCliEnabled）。当前一切浏览器能力由内置 Playwright 提供，不受影响。", null);
        var exe = FindExecutable(settings);
        if (exe is null)
            return (false, "OpenCLI 已启用但未找到 opencli.exe（请在设置中配置 OpenCliExecutablePath）。", null);
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            psi.ArgumentList.Add("--version"); // 只探测版本，不猜测其他命令格式
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync().GetAwaiter().GetResult();
            if (!p.WaitForExit(Math.Clamp(settings.OpenCliTimeoutSeconds * 1000, 3000, 30000)))
            {
                try { p.Kill(true); } catch { }
                return (false, "opencli --version 超时。", null);
            }
            var version = stdout.Trim().Split('\n').FirstOrDefault() ?? "";
            log.Info($"OpenCLI 探测成功：{version}");
            return (true, $"OpenCLI 可用：{version}", version);
        }
        catch (Exception ex)
        {
            return (false, $"opencli 执行失败：{ex.Message}", null);
        }
    }

    /// <summary>
    /// 执行只读命令。返回 (ok, output, error)。
    /// 约束：命令必须在白名单；输出截断 8KB；不记录参数内容（只记命令名）。
    /// </summary>
    public static (bool Ok, string Output, string? Error) ExecuteReadOnly(
        AppSettings settings, ILog log, string command, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        if (!settings.OpenCliEnabled)
            return (false, "", "OpenCLI 未启用。");
        if (!ReadOnlyCommands.Contains(command, StringComparer.OrdinalIgnoreCase))
            return (false, "", $"命令「{command}」不在只读白名单内（允许：{string.Join("、", ReadOnlyCommands)}）。");
        var exe = FindExecutable(settings);
        if (exe is null)
            return (false, "", "未找到 opencli.exe。");

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add(command);
        foreach (var a in arguments) psi.ArgumentList.Add(a);
        log.Info($"OpenCLI 只读命令: {command}（参数 {arguments.Count} 个，内容不落日志）");
        try
        {
            using var p = Process.Start(psi)!;
            var stdoutTask = p.StandardOutput.ReadToEndAsync(ct);
            var errTask = p.StandardError.ReadToEndAsync(ct);
            if (!p.WaitForExit(Math.Clamp(settings.OpenCliTimeoutSeconds * 1000, 3000, 60000)))
            {
                try { p.Kill(true); } catch { }
                return (false, "", "OpenCLI 命令超时。");
            }
            var stdout = stdoutTask.IsCompletedSuccessfully ? stdoutTask.Result : "";
            var err = errTask.IsCompletedSuccessfully ? errTask.Result : "";
            if (stdout.Length > 8192) stdout = stdout[..8192] + "\n…(输出已截断)";
            return p.ExitCode == 0
                ? (true, stdout, null)
                : (false, stdout, $"OpenCLI 退出码 {p.ExitCode}: {(err.Length > 200 ? err[..200] : err)}");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return (false, "", $"OpenCLI 执行异常：{ex.Message}");
        }
    }
}

/// <summary>opencli.status：探测 OpenCLI 可用性（只读、无副作用）。默认返回「未启用」的诚实说明。</summary>
public sealed class OpenCliStatusTool : QiangToolBase
{
    public OpenCliStatusTool(ToolServices s) : base(s) { }
    public override string Id => "opencli.status";
    public override string Name => "OpenCLI 状态";
    public override string Description => "探测可选外部后端 OpenCLI（只读桥接）是否启用与可用。未启用/未安装不影响任何内置功能。";
    public override RiskLevel Risk => RiskLevel.Low;

    public override Task<ToolResult> ExecuteAsync(ToolRequest r, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var (ok, detail, version) = OpenCliClient.Probe(Services.Settings, Services.Log);
        return Task.FromResult(new ToolResult
        {
            Success = true, // 探测本身总是成功的；可用性体现在数据里
            Message = detail + (ok
                ? $"\n只读命令白名单：{string.Join("、", OpenCliClient.ReadOnlyCommands)}"
                : "\n（浏览器相关能力全部由内置 AI 浏览器/Playwright 提供，无需 OpenCLI。）"),
            Data = new()
            {
                ["enabled"] = Services.Settings.OpenCliEnabled,
                ["available"] = ok,
                ["version"] = version,
                ["allowed_domains"] = Services.Settings.AllowedDomains,
                ["read_only_commands"] = OpenCliClient.ReadOnlyCommands,
            },
        });
    }
}
