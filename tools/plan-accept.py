"""装机验收：右键小球「开始录屏」→ 取景向导 → 勾收声/隐藏桌面 → 选区域拖框或点选窗口 → 停止。

这条路径只有装机版能验（向导窗在 App 进程里，单测够不着），所以判据全部落在真东西上：
截图看窗、ffprobe 看母带尺寸和音轨、日志看桌面元素真的藏没藏。

用法：python tools/plan-accept.py region|window
"""
import ctypes, ctypes.wintypes, os, subprocess, sys, time

HERE = os.path.dirname(os.path.abspath(__file__))
UIA, BALL, SHOT = (os.path.join(HERE, n) for n in ('uia.ps1', 'ball.ps1', 'shot.ps1'))
PS = ['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass']
VID = os.path.join(os.environ['USERPROFILE'], 'Videos', 'QiangAssistant')
MODE = (sys.argv[1] if len(sys.argv) > 1 else 'region').lower()
TMP = os.path.join(os.environ['TEMP'], 'plan-accept')
u = ctypes.windll.user32
os.makedirs(TMP, exist_ok=True)


def ps(*a):
    return subprocess.run(PS + list(a), capture_output=True, text=True).stdout.strip()


def pid():
    out = ps('-Command', "Get-Process QiangAssistant -ErrorAction SilentlyContinue | Select-Object -Expand Id")
    pids = [int(s) for s in out.split() if s.strip().isdigit()]
    if not pids:
        subprocess.run(PS + ['-File', os.path.join(HERE, 'launch.ps1')], capture_output=True)
        time.sleep(4)
        out = ps('-Command', "Get-Process QiangAssistant -ErrorAction SilentlyContinue | Select-Object -Expand Id")
        pids = [int(s) for s in out.split() if s.strip().isdigit()]
    if not pids:
        raise SystemExit('小秘起不来')
    return max(pids)


def move(x, y):
    """SetCursorPos 是异步的：不确认光标真的到位就按下，按下会落在上一处的坐标上（踩过）。"""
    for _ in range(20):
        u.SetCursorPos(x, y)
        time.sleep(0.04)
        pt = ctypes.wintypes.POINT()
        u.GetCursorPos(ctypes.byref(pt))
        if abs(pt.x - x) <= 2 and abs(pt.y - y) <= 2:
            return True
    return False


def click(x, y, right=False):
    if not move(x, y):
        print(f'  ! 光标没移到 {x},{y}')
    time.sleep(0.1)
    dn, up = (0x0008, 0x0010) if right else (0x0002, 0x0004)
    u.mouse_event(dn, 0, 0, 0, ctypes.c_void_p(0))
    time.sleep(0.06)
    u.mouse_event(up, 0, 0, 0, ctypes.c_void_p(0))


def drag(x0, y0, x1, y1):
    if not move(x0, y0):
        raise SystemExit('按下前光标没到位')
    time.sleep(0.25)
    u.mouse_event(0x0002, 0, 0, 0, ctypes.c_void_p(0))
    time.sleep(0.15)
    for i in range(1, 9):
        t = i / 8
        move(int(x0 + (x1 - x0) * t), int(y0 + (y1 - y0) * t))
        time.sleep(0.05)
    time.sleep(0.25)
    u.mouse_event(0x0004, 0, 0, 0, ctypes.c_void_p(0))
    time.sleep(0.2)


def rect(name, within=None, proc=None):
    a = ['-File', UIA, 'find', '-Name', name]
    if within:
        a += ['-Within', within]
    if proc:
        a += ['-ProcId', str(proc)]
    parts = ps(*a).split(',')
    return tuple(int(v) for v in parts) if len(parts) == 4 else None


def center(r):
    return r[0] + r[2] // 2, r[1] + r[3] // 2


def shot(tag):
    out = os.path.join(TMP, f'{MODE}-{tag}.png')
    ps('-File', SHOT, '-Out', out)
    print('  截图', out)


def probe(path):
    return subprocess.run(['ffprobe', '-v', 'error', '-show_entries',
                           'stream=codec_type,codec_name,width,height', '-of', 'csv=p=0', path],
                          capture_output=True, text=True).stdout.strip()


def menu_state():
    """菜单里折叠掉（Visibility.Collapsed）的项不会进 UIA 树，所以"找不找得到"就是它显没显示。"""
    return present('rec-start'), present('rec-stop')


def present(name):
    return rect(name, proc=P) is not None


P = pid()
print(f'小秘 pid={MODE} {P}')
bx, by, bw, bh = (int(v) for v in ps('-File', BALL, 'QiangAssistant').splitlines()[0].split(','))
ball = (bx + bw // 2, by + bh // 2)
before = set(os.listdir(VID))

click(*ball, right=True)
time.sleep(0.8)
s, t = menu_state()
print(f'没在录时菜单：开始录屏={s} 停止录屏={t}（要 开始=True 停止=False）')
print('菜单点「开始录屏」:', ps('-File', UIA, 'invoke', '-Name', 'rec-start', '-ProcId', str(P)))
time.sleep(1.2)
print('向导窗矩形:', rect('plan-win'))
shot('01-wizard')

card = 'plan-region' if MODE == 'region' else 'plan-window'
click(*center(rect(card, within='plan-win')))
time.sleep(0.4)
for box in ('plan-mic', 'plan-icons', 'plan-taskbar'):
    print(f'  勾选 {box}:', ps('-File', UIA, 'toggle', '-Name', box, '-Within', 'plan-win'))
shot('02-selected')

print('点「开始录制」:', ps('-File', UIA, 'invoke', '-Name', 'plan-start', '-Within', 'plan-win'))
time.sleep(1.5)
shot('03-overlay')
if MODE == 'region':
    drag(420, 260, 1020, 760)
else:
    # 点选：光标停到某个真窗口上让覆盖层描边，再按一下确认
    if not move(1200, 500):
        print('  ! 光标没停到窗口上')
    time.sleep(0.9)
    shot('03b-hover')
    click(1200, 500)
time.sleep(1.5)

for sec in (3, 6):
    click(*ball, right=True)
    time.sleep(0.9)
    s, t = menu_state()
    print(f'录制中菜单：开始录屏={s} 停止录屏={t}（要 开始=False 停止=True）')
    shot(f'04-during{sec}s')
    time.sleep(3)
click(*ball, right=True)
time.sleep(0.9)
print('点「停止录屏」:', ps('-File', UIA, 'invoke', '-Name', 'rec-stop', '-ProcId', str(P)))
time.sleep(30)
shot('05-restored')

new = [f for f in sorted(os.listdir(VID)) if f not in before and f.endswith('.mp4')]
print('=== 新产物 ===')
for f in new:
    print(' ', f, '->', probe(os.path.join(VID, f)).replace('\n', ' | '))

log = os.path.join(os.environ['LOCALAPPDATA'], 'QiangAssistant', 'logs', 'app-%s.log' % time.strftime('%Y%m%d'))
print('=== 日志尾部 ===')
for line in open(log, encoding='utf-8', errors='replace').read().splitlines()[-12:]:
    print(' ', line)
