"""装机版验收：右键小球开「设置 / 历史任务」时，第一击就得把窗口送到前台。

前提要摆对：用户是在别的应用里干活时右键小球的，小秘进程不持有前台
（小球是 WS_EX_NOACTIVATE，点它不会抢前台）。WPF 的 Show()/Activate() 会被系统
前台锁拒绝——窗口确实开了，只是留在别人后面，用户看到的就是"没弹出，得点第二次"。
所以判据不是"窗口存不存在"，而是"窗口 == 前台窗口"。

用法（需要先有 QIANG_DEMO_MENU 后门开着的装机版）：
    python tools/fore-accept.py settings
    python tools/fore-accept.py history
"""
import ctypes, ctypes.wintypes as w, subprocess, time, sys, os

UIA = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'uia.ps1')
PS = ['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass']


def run(*a):
    return subprocess.run(PS + list(a), capture_output=True, text=True).stdout.strip()


def uia(action, name, pid=None):
    """菜单项按 UIA Invoke 打，不按坐标点：坐标点会因菜单位置一变就点空，
    历史上还发生过"按坐标点被挡住的窗口"点进用户的应用。-ProcId 把搜索收进小秘进程。"""
    a = [UIA, action, '-Name', name]
    if pid:
        a += ['-ProcId', str(pid)]
    return run(*a)


def qiang_pid():
    """进程号每轮都变，别写死。"""
    out = run('-Command',
              "Get-Process QiangAssistant -ErrorAction SilentlyContinue | Select-Object -Expand Id")
    pids = [int(s) for s in out.split() if s.strip().isdigit()]
    if not pids:
        raise SystemExit('小秘没在跑')
    return max(pids)


def click(x, y, right=False):
    u.SetCursorPos(x, y)
    time.sleep(0.15)
    dn, up = (0x0008, 0x0010) if right else (0x0002, 0x0004)
    u.mouse_event(dn, 0, 0, 0, ctypes.c_void_p(0))
    time.sleep(0.05)
    u.mouse_event(up, 0, 0, 0, ctypes.c_void_p(0))


u = ctypes.windll.user32
k32 = ctypes.windll.kernel32


def hwnds_of(pid, minw=0):
    cb = ctypes.WINFUNCTYPE(ctypes.c_bool, w.HWND, w.LPARAM)
    got = []

    def f(h, l):
        p = ctypes.c_ulong()
        u.GetWindowThreadProcessId(h, ctypes.byref(p))
        if p.value == pid and u.IsWindowVisible(h):
            r = w.RECT()
            u.GetWindowRect(h, ctypes.byref(r))
            if (r.right - r.left) > minw:
                got.append((h, r.left, r.top, r.right - r.left, r.bottom - r.top))
        return True
    u.EnumWindows(cb(f), 0)
    return got


def hwnd_of(pid, minw=200):
    got = hwnds_of(pid, minw)
    return got[0][0] if got else None


def ball_center(pid):
    """小球是进程里最小的可见窗口（80x80）；别的窗都比它大。位置会被用户拖动，别写死坐标。"""
    ws = hwnds_of(pid)
    if not ws:
        raise SystemExit('找不到小球窗口，小秘没在跑？')
    _, x, y, ww, hh = min(ws, key=lambda t: t[3] * t[4])
    return x + ww // 2, y + hh // 2


def fore():
    h = u.GetForegroundWindow()
    p = ctypes.c_ulong()
    tid = u.GetWindowThreadProcessId(h, ctypes.byref(p))
    n = ctypes.create_unicode_buffer(256)
    u.GetWindowTextW(h, n, 256)
    return h, p.value, tid, n.value


def give_foreground(target_hwnd):
    """把前台交给别的进程（模拟用户正在用别的应用）。"""
    _, _, tt, _ = fore()
    cur = k32.GetCurrentThreadId()
    u.AttachThreadInput(tt, cur, True)
    u.SetForegroundWindow(target_hwnd)
    u.BringWindowToTop(target_hwnd)
    u.AttachThreadInput(tt, cur, False)


def other_window():
    cb = ctypes.WINFUNCTYPE(ctypes.c_bool, w.HWND, w.LPARAM)
    cand = []

    def cf(h, l):
        if u.IsWindowVisible(h):
            p = ctypes.c_ulong()
            u.GetWindowThreadProcessId(h, ctypes.byref(p))
            n = ctypes.create_unicode_buffer(256)
            u.GetWindowTextW(h, n, 256)
            r = w.RECT()
            u.GetWindowRect(h, ctypes.byref(r))
            if p.value != QIANG and n.value and (r.right - r.left) > 400:
                cand.append((h, p.value, n.value))
        return True
    u.EnumWindows(cb(cf), 0)
    return cand[0]


which = sys.argv[1] if len(sys.argv) > 1 else 'settings'
QIANG = qiang_pid()
# 两个窗口都关掉：留着上一个会把前台带回小秘进程，这一测的前提（小秘不持有前台）就没了。
for w_ in ('settings-win', 'hist-win'):
    run(UIA, 'invoke', '-Name', 'close', '-Within', w_)
time.sleep(0.8)

give_foreground(other_window()[0])
time.sleep(0.5)
_, p0, _, t0 = fore()
print('前置：前台=%d %r（小秘=%s）' % (p0, t0, p0 == QIANG))
if p0 == QIANG:
    raise SystemExit('没能把前台让出去，测不了')

click(*ball_center(QIANG), right=True)
time.sleep(0.6)
print('菜单项 find=%s，此时前台=%d' % (uia('find', which, QIANG), fore()[1]))
print('invoke → %s' % uia('invoke', which, QIANG))
time.sleep(1.6)
hh = hwnd_of(QIANG)
h1, p1, _, t1 = fore()
print('第一击：窗口 hwnd=%s 前台 pid=%d 标题=%r' % (hh, p1, t1))
ok = bool(hh) and hh == h1
print('结论: ' + ('一次就弹到前台' if ok else
      '复现 bug：' + ('窗口压根没开' if not hh else '窗口开了但在别人后面')))
sys.exit(0 if ok else 1)
