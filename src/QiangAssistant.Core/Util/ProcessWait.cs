using System.Diagnostics;

namespace QiangAssistant.Core;

/// <summary>
/// 外部引擎进程（FFmpeg / LibreOffice / Ghostscript / 7-Zip）的等待与中止。
/// <see cref="Process"/> 没有带 CancellationToken 的同步 WaitForExit，而「等不到就算了」是不够的：
/// 不杀掉整棵进程树，工具已经报错返回，ffmpeg/soffice 还在后台继续写同一个输出文件。
/// </summary>
public static class ProcessWait
{
    /// <summary>
    /// 等到进程退出；取消则抛 <see cref="OperationCanceledException"/>（执行器报「已中止」），
    /// 自身超时则抛 <see cref="InvalidOperationException"/>（工具按普通失败转成气泡文案）。
    /// 两种情况都会先杀掉进程树。
    /// </summary>
    public static void ExitOrKill(this Process process, CancellationToken ct, int timeoutSeconds, string what)
    {
        using var killer = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, killer.Token);
        try
        {
            process.WaitForExitAsync(linked.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(true);
                process.WaitForExit(5000);
            }
            catch { /* 进程已退出或无权限，交给下面的结论 */ }
            if (ct.IsCancellationRequested) throw new OperationCanceledException($"{what}已取消。", ct);
            throw new InvalidOperationException($"{what}超过 {timeoutSeconds} 秒未完成，已中止。");
        }
    }
}
