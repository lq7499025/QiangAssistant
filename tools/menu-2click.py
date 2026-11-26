"""复现用户那条路：真鼠标右键开菜单 + 真鼠标左键点菜单项，数到第几次右键才开得出窗。

fore-accept.py 走的是 UIA InvokePattern，它绕过了「popup 还开着就把窗弹出来」这一段，
所以那条路一直绿；而用户的手是：右键 → 菜单出现 → 移过去点一下。两种只有真点击量得出来：
① 小球是 WS_EX_NOACTIVATE，进程不持有前台，第一下右键的菜单可能压根没被激活；
② MenuItem.Click 在 popup 仍持有捕获时触发，窗弹出来后 popup 一关，前台又可能被还回去。

用法：python tools/menu-2click.py settings|history
"""
import ctypes, ctypes.wintypes as W, os, subprocess, sys, time

HERE = os.path.dirname(os.path.abspath(__file__))
UIA, BALL = os.path.join(HERE, 'uia.ps1'), os.path.join(HERE, 'ball.ps1')
PS = ['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass']
WHICH = sys.argv[1] if len(sys.argv) > 1 else 'settings'
ITEM = {'settings': 'settings', 'history': 'history'}[WHICH]
WIN = {'settings': 'settings-win', 'history': 'hist-win'}[WHICH]
u = ctypes.windll.user32


def ps(*a):
    return subprocess.run(PS + list(a), capture_output=True, text=True).stdout.strip()


def qiang_pid():
    out = ps('-Command', "Get-Process QiangAssistant -ErrorAction SilentlyContinue | Select-Object -Expand Id")
    pids = [int(s) for s in out.split() if s.strip().isdigit()]
    if not pids:
        raise SystemExit('小秘没在跑')
    return max(pids)


def ball_center(pid):
    """小球是进程里最小的可见窗口（80x80），位置会被拖动，别写死。"""
    x, y, w, h = (int(v) for v in ps('-File', BALL, 'QiangAssistant').splitlines()[0].split(','))
    return x + w // 2, y + h // 2


def click(x, y, right=False):
    u.SetCursorPos(x, y)
    time.sleep(0.12)
    dn, up = (0x0008, 0x0010) if right else (0x0002, 0x0004)
    u.mouse_event(dn, 0, 0, 0, ctypes.c_void_p(0))
    time.sleep(0.05)
    u.mouse_event(up, 0, 0, 0, ctypes.c_void_p(0))


def menu_rect(name, pid):
    out = ps('-File', UIA, 'find', '-Name', name, '-ProcId', str(pid))
    parts = out.split(',')
    return tuple(int(v) for v in parts[:4]) if len(parts) == 4 and all(p.strip().lstrip('-').isdigit() for p in parts) else None


def fore():
    h = u.GetForegroundWindow()
    p = ctypes.c_ulong()
    tid = u.GetWindowThreadProcessId(h, ctypes.byref(p))
    n = ctypes.create_unicode_buffer(256)
    u.GetWindowTextW(h, n, 256)
    return h, p.value, tid, n.value


def window_hwnd(pid, minw=200):
    cb = ctypes.WINFUNCTYPE(ctypes.c_bool, ctypes.c_void_p, ctypes.c_long)
    got = []

    def f(h, l):
        p = ctypes.c_ulong()
        u.GetWindowThreadProcessId(h, ctypes.byref(p))
        if p.value == pid and u.IsWindowVisible(h):
            r = ctypes.wintypes.RECT()
            u.GetWindowRect(h, ctypes.byref(r))
            if (r.right - r.left) > minw:
                got.append(h)
        return True
    u.EnumWindows(cb(f), 0)
    return got[0] if got else None


def close_windows():
    for w in ('settings-win', 'hist-win'):
        ps('-File', UIA, 'invoke', '-Name', 'close', '-Within', w)
    time.sleep(0.9)


def give_foreground_away():
    """模拟用户正在别的应用里干活：小秘不持有前台。"""
    import ctypes.wintypes as W
    cb = ctypes.WINFUNCTYPE(ctypes.c_bool, W.HWND, W.LPARAM)
    picked = []

    def f(h, l):
        if u.IsWindowVisible(h):
            p = ctypes.c_ulong()
            u.GetWindowThreadProcessId(h, ctypes.byref(p))
            n = ctypes.create_unicode_buffer(256)
            u.GetWindowTextW(h, n, 256)
            r = W.RECT()
            u.GetWindowRect(h, ctypes.byref(r))
            if p.value != QIANG and n.value and (r.right - r.left) > 400:
                picked.append((h, p.value, n.value))
        return True
    u.EnumWindows(cb(f), 0)
    h, other_pid, title = picked[0]
    _, _, tt, _ = fore()
    cur = ctypes.windll.kernel32.GetCurrentThreadId()
    u.AttachThreadInput(tt, cur, True)
    u.SetForegroundWindow(h)
    u.BringWindowToTop(h)
    u.AttachThreadInput(tt, cur, False)
    time.sleep(0.5)
    return other_pid, title


QIANG = qiang_pid()
first_ok = None
for attempt in (1, 2, 3):
    close_windows()
    p_other, t_other = give_foreground_away()
    if p_other == QIANG:
        raise SystemExit('没能把前台让出去，测不了')
    click(*ball_center(QIANG), right=True)
    time.sleep(0.6)
    rect = menu_rect(ITEM, QIANG)
    _, p_menu, _, t_menu = fore()
    if rect is None:
        print(f'第 {attempt} 次右键：菜单没出现（前台 pid={p_menu} {t_menu!r}）')
        first_ok = first_ok or None
        continue
    print(f'第 {attempt} 次右键：菜单在 {rect}，菜单弹出时前台 pid={p_menu} {t_menu!r}（小秘={p_menu == QIANG}）')
    click(rect[0] + rect[2] // 2, rect[1] + rect[3] // 2)
    time.sleep(1.6)
    h_win = window_hwnd(QIANG)
    h_fore, p_now, _, t_now = fore()
    # 新加的补救分支会先挂 Topmost 把窗顶出来、延一拍再交还。1.6 秒后还挂着就是没交还，
    # 那扇窗会一直压在用户所有应用上面 —— 这也是 bug，判据得跟着写。
    still_top = bool(h_win) and bool(u.GetWindowLongW(h_win, -20) & 0x00000008)
    ok = bool(h_win) and h_win == h_fore
    print(f'  点「{ITEM}」之后：窗 hwnd={h_win} 前台={p_now} {t_now!r} Topmost 还挂着={still_top} → '
          f'{"窗开在最前面" if ok else ("窗压根没开" if not h_win else "窗开了但在别人后面")}')
    if ok and still_top:
        print('  FAIL：窗是开出来了，但 Topmost 没交还——它会一直盖着用户的应用')
        first_ok = 99
        break
    if ok:
        first_ok = attempt
        break
    close_windows()

close_windows()
if first_ok == 99:
    print('\n结论: 窗一次就开得出，但 Topmost 没交还（新分支漏了收尾）')
elif first_ok and first_ok > 1:
    print(f'\n结论: 第 {first_ok} 次右键才开得出窗（用户说的就是这个）')
elif first_ok == 1:
    print('\n结论: 一次就开得出窗——这条路径没复现，判据得换')
else:
    print('\n结论: 三次都没开出来')
sys.exit(0 if first_ok == 1 else 1)
