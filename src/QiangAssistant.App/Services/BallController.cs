using System.IO;
using System.Windows;
using System.Windows.Threading;
using QiangAssistant.App.UI;
using QiangAssistant.Windows;
using QiangAssistant.Core;

namespace QiangAssistant.App.Services;

/// <summary>小球状态。Listening 是「按住小秘正在说话」，和 Executing（真的在跑任务）必须分开：
/// 以前听的时候也显示 Executing，用户分不清是自己话没说完还是软件在干活。</summary>
public enum BallState { Idle, Listening, Thinking, Executing, WaitingConfirm, Success, Failed, Recording }

/// <summary>悬浮球周边 UI（气泡/状态/确认框/文件菜单/录屏状态）的统一入口。</summary>
public sealed class BallController
{
    private readonly QiangBallWindow _ball;
    private readonly ToolRegistry _registry;
    private readonly FileMenuModelBuilder _fileMenus;
    private readonly ILog _log;
    private BubbleWindow? _bubble;
    private FileActionWindow? _fileMenu;
    private readonly DispatcherTimer _recTimer;
    private bool _recShown;

    public TaskExecutor Executor { get; set; } = null!;
    /// <summary>工具注册表：右键菜单「常用/全部功能」动态构建时读取。</summary>
    public ToolRegistry Registry => _registry;
    public Voice.VoiceController? AppVoice { get; set; }
    public IRecorder? Recorder { get; set; }

    public BallController(
        QiangBallWindow ball,
        ToolRegistry registry,
        FileMenuModelBuilder fileMenus,
        ILog log)
    {
        _ball = ball;
        _registry = registry;
        _fileMenus = fileMenus;
        _log = log;
        _recTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _recTimer.Tick += (_, _) => SyncRecordingState();
        _recTimer.Start();
    }

    private void SyncRecordingState()
    {
        try
        {
            var rec = Recorder?.IsRecording == true;
            // 只在真的翻面时推一次。每 500 毫秒重推一遍会把红点的脉动从头开始（900ms 的动画永远跑不完一轮，
            // 屏幕上就是每半秒抖一下），也会把录制中那圈常亮环反复淡入。
            if (rec == _recShown) return;
            _recShown = rec;
            _ball.SetRecording(rec);
            if (rec)
            {
                _ball.SetStatus(BallState.Recording);
                // 「开始录屏…」那颗进度气泡是在录制真正打开之前几十毫秒弹的（IsRecording 那时还是 false，
                // 拦不住它），进度气泡的兜底定时又是 60 秒——不管就整张挂在那儿，既进了视频也挡住了小球。
                HideBubble();
            }
            else if (_ball.LastState == BallState.Recording) _ball.SetStatus(BallState.Idle);
        }
        catch { }
    }

    public void SetStatus(BallState state) => _ball.Dispatcher.Invoke(() => _ball.SetStatus(state));

    /// <summary>在小秘附近显示信息气泡（自动消失）。</summary>
    public void ShowInfo(string text, int autoHideMs = 3200)
    {
        if (SuppressedWhileRecording("信息", text)) return;
        _ball.Dispatcher.Invoke(() =>
        {
            var b = GetBubble();
            b.ShowMessage(text, autoHideMs);
            PositionNearBall(b);
        });
    }

    /// <summary>显示进度气泡（不自动消失）。</summary>
    public void ShowProgress(string text, double? percent)
    {
        if (SuppressedWhileRecording("进度", text)) return;
        _ball.Dispatcher.Invoke(() =>
        {
            var b = GetBubble();
            b.ShowProgress(text, percent);
            PositionNearBall(b);
        });
    }

    /// <summary>成功气泡：附「打开文件 / 打开所在文件夹」按钮。</summary>
    public void ShowSuccess(string text, List<string> outputFiles)
    {
        if (SuppressedWhileRecording("结果", text)) return;
        _ball.Dispatcher.Invoke(() =>
        {
            var b = GetBubble();
            b.ShowSuccess(text, outputFiles);
            PositionNearBall(b);
        });
    }

    /// <summary>
    /// 录制进行中一律不弹气泡：气泡是画在桌面上的，弹出去就等于弹进用户刚录的那段视频里，
    /// 而且它贴着小球摆，正好压在窗口档录制的角落那一块（装机验收的成片里亲眼看到「开始录屏（窗口）…」
    /// 那张卡盖住靶子右上角的色块）。信息不会丢：任务历史里那一行、产物路径、小球的录制状态都还在，
    /// 而「停止录屏」那次的气泡是在录制已经关掉之后弹的，照常能点到「打开文件」。
    /// 确认气泡（<see cref="Confirm"/>）不在这条规则里——它必须有人回答，藏起来任务就死了。
    /// 拦下来时顺手把已经挂在那儿的气泡收掉：不拦的那次（录制打开前的进度提示）弹过了就一直挂着，
    /// 只挡新弹出的等于把上一颗留在视频里。
    /// </summary>
    private bool SuppressedWhileRecording(string kind, string text)
    {
        if (Recorder?.IsRecording != true) return false;
        HideBubble();
        _log.Info($"录制中，不弹{kind}气泡：{text}");
        return true;
    }

    /// <summary>确认气泡：确认执行 / 取消（默认取消）。</summary>
    public Task<bool> Confirm(string text)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ball.Dispatcher.BeginInvoke(async () =>
        {
            SetStatus(BallState.WaitingConfirm);
            var b = GetBubble();
            var task = b.ShowConfirm(text);
            PositionNearBall(b);
            var result = await task;
            SetStatus(BallState.Idle);
            tcs.TrySetResult(result);
        });
        return tcs.Task;
    }

    /// <summary>文件拖拽 → 快捷菜单。</summary>
    public void ShowFileMenu(List<string> files)
    {
        // 登记最近文件：把文件交给小秘的三条路（拖放、叶片选中、验收后门）都收在这一个入口，
        // 之后说「把这个视频截取前10秒」才认领得到。放在调用方会漏——真实失败：语音那条路只有文字。
        RecentContextStore.Instance.Record(files, Array.Empty<string>());
        _ball.Dispatcher.Invoke(() =>
        {
            _fileMenu?.Close();
            try
            {
                var menu = new FileActionWindow(files, _fileMenus.Build(files, _registry.All), Executor);
                // 参数层展开会让面板变高，重新贴边定位，否则球靠屏幕边缘时菜单会伸出屏幕外
                menu.ContentExpanded += () => PositionNearBall(menu);
                _fileMenu = menu;
            }
            catch (FileNotFoundException)
            {
                ShowInfo("文件已不存在，请重新拖入。", 3600);
                return;
            }
            catch (Exception ex)
            {
                _log.Error("读取拖入文件信息失败", ex);
                ShowInfo($"无法读取文件信息：{ex.Message}", 5000);
                return;
            }
            PositionNearBall(_fileMenu);
            _fileMenu.Show();
        });
    }

    public void HideBubble()
    {
        // 等确认的那一颗不算：确认气泡和信息气泡是同一个窗，顺手一 Hide 就把没人回答的确认框变没了，任务直接僵死。
        _ball.Dispatcher.Invoke(() =>
        {
            if (_bubble is { IsVisible: true } b && _ball.LastState != BallState.WaitingConfirm) b.Hide();
        });
    }

    /// <summary>
    /// 把窗口贴着小秘摆放：候选位置依次为 下方→右侧→左侧→上方，
    /// 选第一个能完整放下且不遮挡小秘的；都不行则取屏幕内空间最大的一侧并夹紧。
    /// 窗口真实渲染后再校正一次（SizeToContent 首次测量的高度可能偏小）。
    /// </summary>
    public void PositionNearBall(Window w)
    {
        _ball.Dispatcher.Invoke(() => RepositionNearBall(w));

        // 显示后用真实尺寸再校正（只挂一次）
        if (!_repositionHooked.Contains(w))
        {
            _repositionHooked.Add(w);
            w.ContentRendered += RepositionHook;
        }
    }

    private readonly HashSet<Window> _repositionHooked = new();

    private void RepositionHook(object? sender, EventArgs e)
    {
        if (sender is Window w)
        {
            w.ContentRendered -= RepositionHook;
            _repositionHooked.Remove(w);
            _ball.Dispatcher.Invoke(() => RepositionNearBall(w));
        }
    }

    private void RepositionNearBall(Window w)
    {
        var vs = DpiHelper.GetVirtualScreenRect();
        var scale = DpiHelper.GetScaleForPoint(vs.X + vs.Width / 2, vs.Y + vs.Height / 2);
        double dipVx = vs.X / scale, dipVy = vs.Y / scale;
        double dipVw = vs.Width / scale, dipVh = vs.Height / scale;
        double viewR = dipVx + dipVw - 4, viewB = dipVy + dipVh - 4;

        w.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double ww = w.ActualWidth > 0 ? w.ActualWidth : w.DesiredSize.Width;
        double wh = w.ActualHeight > 0 ? w.ActualHeight : w.DesiredSize.Height;
        if (ww <= 0 || double.IsNaN(ww)) ww = 320;
        if (wh <= 0 || double.IsNaN(wh)) wh = 60;
        // 球矩形（DIP）
        double bx = _ball.Left, by = _ball.Top, bw = _ball.ActualWidth, bh = _ball.ActualHeight;

        bool Fits(double x, double y) =>
            x >= dipVx + 4 && y >= dipVy + 4 && x + ww <= viewR && y + wh <= viewB &&
            // 不与小秘本体相交
            (x + ww <= bx - 4 || x >= bx + bw + 4 || y + wh <= by - 4 || y >= by + bh + 4);

        var candidates = new (double X, double Y)[]
        {
            (bx, by + bh + 8),      // 下方
            (bx + bw + 8, by),      // 右侧
            (bx - ww - 8, by),      // 左侧
            (bx, by - wh - 8),      // 上方
        };

        double chosenX = double.NaN, chosenY = double.NaN;
        foreach (var (x, y) in candidates)
        {
            if (Fits(x, y)) { chosenX = x; chosenY = y; break; }
        }

        if (double.IsNaN(chosenX))
        {
            // 放不下：取屏幕内最大剩余空间的象限并夹紧（尽量避开球）
            double cx = Math.Clamp(bx + bw / 2, dipVx, dipVx + dipVw);
            double cy = Math.Clamp(by + bh / 2, dipVy, dipVy + dipVh);
            bool ballInLeftHalf = cx < dipVx + dipVw / 2;
            bool ballInTopHalf = cy < dipVy + dipVh / 2;
            chosenX = ballInLeftHalf ? dipVx + dipVw - ww - 4 : dipVx + 4;
            chosenY = ballInTopHalf ? dipVy + dipVh - wh - 4 : dipVy + 4;
        }

        w.Left = chosenX;
        w.Top = chosenY;
    }

    private BubbleWindow GetBubble()
    {
        if (_bubble is null)
        {
            _bubble = new BubbleWindow();
            _bubble.Show();
            _bubble.Hide();
        }
        return _bubble;
    }
}
