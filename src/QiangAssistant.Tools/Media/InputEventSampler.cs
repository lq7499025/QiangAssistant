using System.Diagnostics;
using System.Runtime.InteropServices;

namespace QiangAssistant.Tools.Media;

/// <summary>
/// 录屏期间采样鼠标点击、键盘打字和框选拖拽，供 <see cref="ZoomPathPlanner"/> 生成放大路径。
/// 用 30Hz 轮询 GetAsyncKeyState + GetCursorPos，不用低级钩子：钩子要装消息泵、会拖慢全系统输入，
/// 而放大只需要「哪一刻、哪个位置有动作」这种粗粒度信息，轮询完全够。
/// 光标每轮都取一次，因为按住左键期间要一路记下拖过的范围。
/// </summary>
public sealed class InputEventSampler : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    private static readonly int[] MouseKeys = [0x01, 0x02, 0x04]; // 左/右/中

    /// <summary>右键和中键没有「按住拖出一块区域」这回事，按下就是一次点击。</summary>
    private static readonly int[] InstantClickKeys = [0x02, 0x04];

    /// <summary>拖出的包围盒最长边超过这个距离才算框选：横着框一行字只有十几个像素高，按短边会漏。</summary>
    private const int DragMinPx = 24;

    /// <summary>会往输入框里写字的键。方向键、功能键、修饰键都不算——它们不改变画面焦点区域。</summary>
    private static readonly int[] TextKeys =
    [
        0x08, 0x09, 0x0D, 0x20,                                  // 退格/Tab/回车/空格
        .. Range(0x30, 0x39),                                    // 数字
        .. Range(0x41, 0x5A),                                    // 字母
        .. Range(0x60, 0x69),                                    // 小键盘数字
        .. Range(0xBA, 0xBF), .. Range(0xDB, 0xDF),              // 标点
    ];

    private static IEnumerable<int> Range(int from, int to)
    {
        for (var i = from; i <= to; i++) yield return i;
    }

    private readonly int _originX;
    private readonly int _originY;
    private readonly Dictionary<int, bool> _down = new();
    private readonly List<InputEvent> _events = [];
    private readonly List<ZoomPathPlanner.PointerPoint> _track = [];
    private readonly object _gate = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private int _lastX = int.MinValue;
    private int _lastY = int.MinValue;

    /// <summary>
    /// ffmpeg 出第一帧时本采样器已经跑了多少秒。子进程启动 + gdigrab 建上下文有几百毫秒，
    /// 这几百毫秒里采到的时间全部偏大，镜头的提前量会被它吃掉一半——所以等到第一帧再定零点。
    /// 未设（0）时按旧行为：以采样器启动为零点。
    /// </summary>
    private double _zeroAt;
    private bool _zeroed;

    // 左键按下时还不知道它是单击还是框选，先记着，抬起那一刻再结算。
    private (double Time, int X, int Y)? _pendingLeft;
    private int _selL, _selT, _selR, _selB;

    /// <param name="originX">录制区域左上角的屏幕横坐标（虚拟屏，多屏时可为负）。</param>
    public InputEventSampler(int originX, int originY)
    {
        _originX = originX;
        _originY = originY;
        foreach (var k in MouseKeys.Concat(TextKeys)) _down[k] = false;
        _loop = Task.Run(RunAsync);
    }

    /// <summary>把零点挪到"录制画面真的开始"的那一刻，只认第一次上报。</summary>
    public void MarkZero()
    {
        lock (_gate)
        {
            if (_zeroed) return;
            _zeroed = true;
            _zeroAt = _clock.Elapsed.TotalSeconds;
        }
    }

    /// <summary>一次录制的采样结果：动作事件 + 指针轨迹，都换算到「相对录制开始 / 相对录制区域」。</summary>
    public readonly record struct SampledInput(
        IReadOnlyList<InputEvent> Events, IReadOnlyList<ZoomPathPlanner.PointerPoint> Track);

    /// <summary>结束采样并返回已记录的事件（时间相对录制开始，坐标相对录制区域）。</summary>
    public SampledInput Finish()
    {
        _cts.Cancel();
        try { _loop.Wait(500); } catch { }
        lock (_gate)
        {
            if (_pendingLeft is not null) _events.Add(SettleLeft(_clock.Elapsed.TotalSeconds));
            return new SampledInput(
                _events.Select(e => e with { Time = e.Time - _zeroAt }).ToArray(),
                // 第一帧之前那段还没有画面，换算成负时间就贴不到任何东西上，直接丢。
                _track.Select(p => p with { Time = p.Time - _zeroAt })
                     .Where(p => p.Time >= 0).ToArray());
        }
    }

    /// <summary>录制画面已经跑了多久。用作关键帧规划的时间轴长度。</summary>
    public double ElapsedSeconds
    {
        get { lock (_gate) return Math.Max(0, _clock.Elapsed.TotalSeconds - _zeroAt); }
    }

    private async Task RunAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            Sample();
            try { await Task.Delay(33, _cts.Token); }
            catch (TaskCanceledException) { break; }
        }
    }

    private void Sample()
    {
        GetCursorPos(out var pt);
        var t = _clock.Elapsed.TotalSeconds;
        var x = pt.X - _originX;
        var y = pt.Y - _originY;

        // 轨迹只在真的动了的地方记一笔：原地抖半像素不值得占一行。十分钟的录制也就几万笔，
        // 反正规划那边还会按 3px 容差剪枝。
        if ((x != _lastX || y != _lastY) && _track.Count < 60_000)
        {
            _lastX = x;
            _lastY = y;
            lock (_gate) _track.Add(new ZoomPathPlanner.PointerPoint(t, x, y));
        }

        var batch = new List<InputEvent>();

        var left = (GetAsyncKeyState(0x01) & 0x8000) != 0;
        var leftWas = _down[0x01];
        _down[0x01] = left;
        if (left && !leftWas)
        {
            _pendingLeft = (t, x, y);
            _selL = _selR = x;
            _selT = _selB = y;
        }
        else if (left && _pendingLeft is not null)
        {
            // 按住不放期间一路记下光标扫过的范围，这就是被框住的那块区域。
            _selL = Math.Min(_selL, x);
            _selT = Math.Min(_selT, y);
            _selR = Math.Max(_selR, x);
            _selB = Math.Max(_selB, y);
        }
        else if (!left && leftWas)
        {
            batch.Add(SettleLeft(t));
        }

        foreach (var k in InstantClickKeys)
            if (IsPressEdge(k)) batch.Add(new InputEvent(t, InputEventKind.Click, x, y));
        foreach (var k in TextKeys)
            if (IsPressEdge(k)) batch.Add(new InputEvent(t, InputEventKind.Key, x, y));

        if (batch.Count == 0) return;
        lock (_gate) _events.AddRange(batch);
    }

    /// <summary>
    /// 抬起左键时才知道刚才那一下是什么：拖出的范围够大就是框选（时间是抬起这一刻，
    /// 因为高亮正是在这时出现的），否则就是普通点击（时间取按下那一刻）。
    /// </summary>
    private InputEvent SettleLeft(double releaseTime)
    {
        var (pressTime, px, py) = _pendingLeft ?? (releaseTime, 0, 0);
        _pendingLeft = null;
        return Math.Max(_selR - _selL, _selB - _selT) >= DragMinPx
            ? new InputEvent(releaseTime, InputEventKind.Selection, _selL, _selT, _selR, _selB)
            : new InputEvent(pressTime, InputEventKind.Click, px, py);
    }

    /// <summary>取按键沿：只在「上一轮没按下、这一轮按下」的那一帧报一次。</summary>
    private bool IsPressEdge(int vKey)
    {
        var down = (GetAsyncKeyState(vKey) & 0x8000) != 0;
        var was = _down[vKey];
        _down[vKey] = down;
        return down && !was;
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }
}
