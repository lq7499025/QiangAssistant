"""装机版验收：任务历史里右键一条产物 → 「打开所在文件夹」真能开出资源管理器。

左点那一下是"打开文件"，本探针管的是右键那条新路。全程真鼠标 + UIA 读数：
右键必须由系统投递（WPF 的 ContextMenu 只认真实的 WM_CONTEXTMENU），
菜单项则改走 InvokePattern——历史上按坐标点菜单项静默落空过。

用法：python tools/hist-accept.py   （前提是历史里有带文件的任务；没有就先跑
      tools/rec-accept.py --single 录一段）
"""
import ctypes, ctypes.wintypes as w, subprocess, time, os, sys, io

UIA = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'uia.ps1')
PS = ['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File']
ROWS = os.path.join(os.environ['TEMP'], 'hist-rows.csv')
u = ctypes.windll.user32


def run(*a):
    return subprocess.run(PS + list(a), capture_output=True, text=True).stdout.strip()


def uia(action, name=None, pid=None, within=None):
    a = [UIA, action]
    if name:
        a += ['-Name', name]
    if pid:
        a += ['-ProcId', str(pid)]
    if within:
        a += ['-Within', within]
    return run(*a)


def click(x, y, right=False):
    u.SetCursorPos(x, y)
    time.sleep(0.15)
    dn, up = (0x0008, 0x0010) if right else (0x0002, 0x0004)
    u.mouse_event(dn, 0, 0, 0, ctypes.c_void_p(0))
    time.sleep(0.05)
    u.mouse_event(up, 0, 0, 0, ctypes.c_void_p(0))


def wins(minw=0):
    """可见顶层窗口：hwnd -> (标题, pid, 类名)。小球窗没有标题，所以不筛标题。"""
    cb = ctypes.WINFUNCTYPE(ctypes.c_bool, w.HWND, w.LPARAM)
    got = {}

    def f(h, _):
        if not u.IsWindowVisible(h):
            return True
        p = ctypes.c_ulong()
        u.GetWindowThreadProcessId(h, ctypes.byref(p))
        r = w.RECT()
        u.GetWindowRect(h, ctypes.byref(r))
        t = ctypes.create_unicode_buffer(512)
        u.GetWindowTextW(h, t, 512)
        c = ctypes.create_unicode_buffer(256)
        u.GetClassNameW(h, c, 256)
        if r.right - r.left > minw:
            got[h] = (t.value, p.value, c.value)
        return True
    u.EnumWindows(cb(f), 0)
    return got


def qiang_pid():
    out = subprocess.run(['powershell', '-NoProfile', '-Command',
                          "Get-Process QiangAssistant -ErrorAction SilentlyContinue | "
                          "Select-Object -Expand Id"], capture_output=True, text=True).stdout.split()
    pids = [int(s) for s in out if s.isdigit()]
    if not pids:
        raise SystemExit('小秘没在跑')
    return max(pids)


def ball_center(pid):
    """小球是进程里最小的可见窗口（80x80）；位置会被用户拖动，别写死坐标。"""
    rects = []
    for h, (t, p, c) in wins().items():
        if p != pid:
            continue
        r = w.RECT()
        u.GetWindowRect(h, ctypes.byref(r))
        rects.append((r.left, r.top, r.right - r.left, r.bottom - r.top))
    if not rects:
        raise SystemExit('找不到小球窗口，小秘没在跑？')
    x, y, ww, hh = min(rects, key=lambda t: t[2] * t[3])
    return x + ww // 2, y + hh // 2


def rows():
    """uia.ps1 rows 导出的 UTF-8 清单 → [(控制类型, 名称, x, y, 宽, 高)]"""
    run(UIA, 'rows', '-Out', ROWS)
    out = []
    for line in io.open(ROWS, encoding='utf-8-sig').read().splitlines():
        head, _, rect = line.rpartition('|')
        ctrl, _, name = head.partition('|')
        if not rect or ',' not in rect:
            continue
        x, y, ww, hh = (int(v) for v in rect.split(','))
        out.append((ctrl, name, x, y, ww, hh))
    return out


def find(rs, sub, ctrl=None):
    return [r for r in rs if sub in r[1] and (ctrl is None or ctrl in r[0])]


def root_of(hwnd):
    return u.GetAncestor(hwnd, 2)   # GA_ROOT


def owner_at(x, y):
    """那个坐标上真正收消息的顶层窗属于哪个进程。桌面上盖着历史窗的东西多了（这一轮是 WeGame）。"""
    pt = w.POINT(x, y)
    h = root_of(u.WindowFromPoint(pt))
    p = ctypes.c_ulong()
    u.GetWindowThreadProcessId(h, ctypes.byref(p))
    t = ctypes.create_unicode_buffer(256)
    u.GetWindowTextW(h, t, 256)
    return p.value, t.value


def raise_history(pid):
    """把历史窗提到最前。右键要落在这一格上，落在盖着它的那个应用上就什么也测不出来。"""
    for h, (t, p, c) in wins().items():
        if p == pid and '最近任务' in t:
            u.SetForegroundWindow(h)
            u.BringWindowToTop(h)
            time.sleep(0.5)
            return h
    raise SystemExit('历史窗没开出来')


pid = qiang_pid()
run(UIA, 'invoke', '-Name', 'close', '-Within', 'hist-win')   # 关掉上一轮残留，不然认错窗
time.sleep(0.8)
click(*ball_center(pid), right=True)
time.sleep(0.6)
print('菜单 invoke =', uia('invoke', 'history', pid))
time.sleep(1.8)
raise_history(pid)

r = rows()
cells = [x for x in find(r, '.mp4') if x[4] > 40]
if not cells:
    raise SystemExit('历史里没有带 .mp4 的产物行，先跑一次 tools/rec-accept.py --single')
ctrl, name, x, y, ww, hh = cells[0]
cx, cy = x + ww // 2, y + hh // 2
print(f'产物格 {ctrl} {name!r} 矩形 {x},{y},{ww}x{hh}')
want_dir = os.path.basename(os.path.dirname(name))

# 落点必须真的在这一格上：桌面上随时可能有别的窗盖住历史窗，那种右键测的是别人。
p_at, t_at = owner_at(cx, cy)
print(f'落点 {cx},{cy} 属于 pid={p_at} {t_at!r}')
if p_at != pid:
    raise SystemExit(f'FAIL：那一格被 {t_at!r} 盖住了，右键落不到产品上')

explorer_before = {h for h, v in wins().items() if v[2] == 'CabinetWClass'}
click(cx, cy, right=True)
time.sleep(1.0)
menu = find(rows(), '所在文件夹', 'ControlType.MenuItem')
print('右键后菜单项 =', menu or '没弹出来')
if not menu:
    raise SystemExit('FAIL：右键那一格没有上下文菜单')

print('invoke →', uia('invoke', 'reveal', pid))
time.sleep(2.5)
after = wins()
new = [h for h in after if after[h][2] == 'CabinetWClass' and h not in explorer_before]
titles = [after[h][0] for h in new]
print('新开的资源管理器窗口 =', titles)
# Win11 的标题是「QiangAssistant - 文件资源管理器」，不是光秃秃的目录名
ok = any(t == want_dir or t.startswith(want_dir + ' -') for t in titles)
for h in new:   # 探针自己开的窗，收干净再走
    u.PostMessageW(h, 0x0010, 0, 0)
print(f'期望标题 {want_dir!r}')
print('结论: ' + (f'右键一次就开到了「{want_dir}」并高亮该文件' if ok else 'FAIL：没有打开所在文件夹'))
sys.exit(0 if ok else 1)
