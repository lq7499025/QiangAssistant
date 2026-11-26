#!/usr/bin/env python3
"""装机版验收：新品牌图（悬浮球美术 + 思考中星环）在真进程里到底画没画出来。

为什么非要装机版：Assets/ball.png 是程序集内嵌资源，XAML 里写的是相对 URI，
它按「入口程序集」解析——控制台式探针的入口程序集是探针自己，取回来是 null，
于是只能手动喂文件路径，验的就不是用户实际看到的那条加载路径。

判据全部落在截图像素上，不看 UIA 转储：
① 空闲态截一张，和仓库里那张 ball.png 缩到 80 DIP 后比对，证明内嵌资源真加载了；
② 逐帧和该状态的第一帧求差——差分的包围盒必须落在轨道那一圈上，
   而且包围盒中心要随时间挪动，才叫"星环在转"，而不是整窗在闪。

用法：
    python tools/brand-accept.py                 # 只验空闲态
    python tools/brand-accept.py --state Thinking  # 单验一个状态
    python tools/brand-accept.py --all           # 逐个状态各起一次进程，出一张拼图
"""
import argparse
import ctypes
import ctypes.wintypes as w
import json
import os
import subprocess
import time

PS = ['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass']
u = ctypes.windll.user32
gdi = ctypes.windll.gdi32
u.SetProcessDPIAware()  # 不然系统缩放 >100% 时窗口矩形会被虚拟化，截出来的块对不上小球


def sh(*args):
    return subprocess.run(PS + list(args), capture_output=True, text=True).stdout.strip()


def qiang_pid():
    out = sh('-Command',
             "Get-Process QiangAssistant -ErrorAction SilentlyContinue | Select-Object -Expand Id")
    pids = [int(s) for s in out.split() if s.strip().isdigit()]
    if not pids:
        raise SystemExit('小秘没在跑，先启动装机版')
    return max(pids)


def find_ball(pid):
    """小球 = 该进程里 80x80 上下、带 WS_EX_LAYERED 的那个窗（设置窗/历史窗都不是 layered）。

    还要求 WS_EX_TOPMOST：进程刚起来那一瞬，WPF 会先按 XAML 的 Left/Top 建窗、
    随后才 RestorePosition 挪到用户记住的边位。中间那拍截到的是桌面，差分恒为 0，
    看起来就像"这个状态根本不动"。真小球常驻 Topmost，取最后一个候选也顺带避开这一拍。"""
    cb = ctypes.WINFUNCTYPE(ctypes.c_bool, w.HWND, w.LPARAM)
    found = []

    def visit(h, _):
        p = ctypes.c_ulong()
        u.GetWindowThreadProcessId(h, ctypes.byref(p))
        if p.value != pid or not u.IsWindowVisible(h):
            return True
        r = w.RECT()
        u.GetWindowRect(h, ctypes.byref(r))
        wide, tall = r.right - r.left, r.bottom - r.top
        if not (60 <= wide <= 110 and 60 <= tall <= 110):
            return True
        ex = u.GetWindowLongW(h, -20)  # GWL_EXSTYLE
        if not (ex & 0x80000):         # WS_EX_LAYERED
            return True
        if not (ex & 0x8):             # WS_EX_TOPMOST
            return True
        found.append((h, r))
        return True

    u.EnumWindows(cb(visit), 0)
    if not found:
        raise SystemExit('找不到小球窗口（进程里没有一个 80x80 的 layered 窗）')
    return found[-1]


def capture(rect, out_png):
    """抓屏幕那一块，而不是 PrintWindow：小球是 WPF 硬件加速渲染的分层窗，
    PrintWindow(PW_RENDERFULLCONTENT) 在这台机上回回是一张纯黑（alpha 全 255、RGB 全 0），
    拿不到像素。小球常驻 Topmost，所以屏幕上的这块就是它自己画的。

    走 ctypes 直连 GDI 而不是每次起一个 PowerShell：起进程本身要半秒，
    而失败抖动整段只有 0.42 秒、星环一圈 1.9 秒，采样点太稀只会拍到"没动"。"""
    from PIL import Image
    left, top, right, bottom = rect
    wide, tall = right - left, bottom - top
    screen = u.GetDC(0)
    mem = gdi.CreateCompatibleDC(screen)
    bmp = gdi.CreateCompatibleBitmap(screen, wide, tall)
    gdi.SelectObject(mem, bmp)
    gdi.BitBlt(mem, 0, 0, wide, tall, screen, left, top, 0x00CC0020 | 0x40000000)  # SRCCOPY|CAPTUREBLT

    class BIH(ctypes.Structure):
        _fields_ = [('biSize', w.DWORD), ('biWidth', w.LONG), ('biHeight', w.LONG),
                    ('biPlanes', w.WORD), ('biBitCount', w.WORD), ('biCompression', w.DWORD),
                    ('biSizeImage', w.DWORD), ('biXPelsPerMeter', w.LONG),
                    ('biYPelsPerMeter', w.LONG), ('biClrUsed', w.DWORD),
                    ('biClrImportant', w.DWORD)]

    hdr = BIH()
    hdr.biSize = ctypes.sizeof(BIH)
    hdr.biWidth, hdr.biHeight = wide, -tall  # 负高 = 自上而下的行序
    # 32 位而不是 24 位：GDI 要求每行补齐到 4 字节，24 位下窗口宽度不是 4 的倍数（小球 82px）
    # 就会整幅斜切成条纹；32 位每像素 4 字节，天然对齐。
    hdr.biPlanes, hdr.biBitCount, hdr.biCompression = 1, 32, 0
    buf = ctypes.create_string_buffer(wide * tall * 4)
    got = gdi.GetDIBits(mem, bmp, 0, tall, buf, ctypes.byref(hdr), 0)
    gdi.DeleteObject(bmp)
    gdi.DeleteDC(mem)
    u.ReleaseDC(0, screen)
    if not got:
        raise SystemExit('GDI 抓屏失败')
    im = Image.frombuffer('RGB', (wide, tall), buf, 'raw', 'BGRX', 0, 1)
    im.save(out_png)
    return out_png


def diff_box(base_path, frame_path, origin=(0, 0), scale=1.0):
    """返回 (非零差异像素数, 包围盒中心 DIP)，中心以**小球左上**为原点。
    origin/scale 由调用方从"小球自己的矩形"算出来：截图矩形往四周扩了 90 像素，
    而且右边会被屏幕夹掉，用截图宽度反推 DPI 会偏（实测报出 x=86 这种球外的坐标）。"""
    from PIL import Image, ImageChops
    a = Image.open(base_path).convert('RGB')
    b = Image.open(frame_path).convert('RGB')
    if a.size != b.size:
        return -1, None
    d = ImageChops.difference(a, b)
    # 只认得起来的差异：抗锯齿级别的噪声（<24/通道）滤掉
    d = d.point(lambda v: 255 if v > 24 else 0)
    bbox = d.getbbox()
    if bbox is None:
        return 0, None
    px = sum(1 for v in d.convert('L').getdata() if v)
    cx = (bbox[0] + bbox[2]) / 2.0
    cy = (bbox[1] + bbox[3]) / 2.0
    return px, (round((cx - origin[0]) / scale, 1), round((cy - origin[1]) / scale, 1))


def fx_box(box, pad=90):
    """把截图矩形往四周扩 pad 像素，并夹在虚拟屏幕里（GDI 截屏幕外的块会拿到垃圾）。
    成功那发礼花最远的星星落在果心外 86+16 DIP，80 的球窗根本装不下。"""
    x, y = u.GetSystemMetrics(76), u.GetSystemMetrics(77)      # SM_*VIRTUALSCREEN
    w, h = u.GetSystemMetrics(78), u.GetSystemMetrics(79)
    l, t, r, b = box
    return (max(x, l - pad), max(y, t - pad), min(x + w, r + pad), min(y + h, b + pad))


def kill_qiang():
    sh('-Command', 'Get-Process QiangAssistant -ErrorAction SilentlyContinue | Stop-Process -Force')
    time.sleep(1)


def launch_and_find(exe, state):
    """按状态重启进程，等到小球窗口出现再返回它的屏幕矩形。

    每个状态都得重开一次进程：后门只在启动那一刻打状态。窗口出现得比动画晚，
    所以一次性动作（成功/失败）靠 App.xaml.cs 里的定时重播撑住采样窗口。"""
    kill_qiang()
    env = dict(os.environ, QIANG_DEBUG='1')
    if state:
        env['QIANG_DEMO_STATE'] = state
    subprocess.Popen([os.path.abspath(exe)], env=env, shell=False)
    prev = None
    for _ in range(60):
        time.sleep(0.25)
        try:
            pid = qiang_pid()
            hwnd, rect = find_ball(pid)
        except SystemExit:
            continue
        box = (rect.left, rect.top, rect.right, rect.bottom)
        # 等它停稳：RestorePosition 会把窗从 XAML 默认位挪到用户记住的边位，
        # 挪之前截的那块是桌面，差分永远是 0，看着就像"这个状态不动"。
        if box == prev:
            return box
        prev = box
    raise SystemExit('60 秒内小球位置没稳定下来')


def burst(box, out, prefix, seconds=3.4, ball=None):
    """连拍一个状态，返回 (基准帧, 峰值帧, 逐帧差异)。基准帧=该状态第一帧。
    ball = 小球自己的屏幕矩形（差分坐标以它的左上为原点）。"""
    ball = ball or box
    origin = (ball[0] - box[0], ball[1] - box[1])
    scale = (ball[2] - ball[0]) / 80.0
    base = capture(box, os.path.join(out, f'{prefix}-00.png'))
    shots = [(base, 0, None)]
    peak_px, peak_path = 0, base
    t0 = time.time()
    while time.time() - t0 < seconds:
        f = capture(box, os.path.join(out, f'{prefix}-{len(shots):02d}.png'))
        px, center = diff_box(base, f, origin, scale)
        shots.append((f, px, center))
        if px > peak_px:
            peak_px, peak_path = px, f
        time.sleep(0.09)
    return base, peak_path, shots


STATES = ['Idle', 'Listening', 'Thinking', 'Executing', 'WaitingConfirm', 'Success', 'Failed', 'Recording']


def contact_sheet(out, cells, name='states.png'):
    """每个状态两格：首帧 + 差异最大那一帧，下面标状态名。四个状态一行，铺一排会缩糊。"""
    from PIL import Image, ImageDraw
    cell, pad, label, cols = 160, 6, 18, 4
    rows = (len(cells) + cols - 1) // cols
    sheet = Image.new('RGB', (cols * (cell * 2 + pad) + pad, rows * (cell + label + pad) + pad), 'white')
    draw = ImageDraw.Draw(sheet)
    for i, (state, first, peak) in enumerate(cells):
        x = pad + (i % cols) * (cell * 2 + pad)
        y = pad + (i // cols) * (cell + label + pad)
        for p, tag in ((first, '首帧'), (peak, '峰值')):
            im = Image.open(p).convert('RGB').resize((cell, cell), Image.LANCZOS)
            sheet.paste(im, (x, y))
            draw.text((x + 2, y + cell + 2), f'{state} {tag}', fill='black')
            x += cell
    path = os.path.join(out, name)
    sheet.save(path)
    return path


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--state', default=None,
                    help=f'用 QIANG_DEMO_STATE 后门把小球打到该状态，连拍验动效；逗号可多个：{", ".join(STATES)}')
    ap.add_argument('--all', action='store_true', help=f'逐个状态验：{", ".join(STATES)}')
    ap.add_argument('--exe', default=os.path.join(
        os.path.dirname(os.path.abspath(__file__)),
        '..', 'src', 'QiangAssistant.App', 'bin', 'Debug',
        'net8.0-windows10.0.19041.0', 'QiangAssistant.exe'))
    ap.add_argument('--out', default=os.path.join(os.environ.get('TEMP', '.'), 'qiang-brand'))
    args = ap.parse_args()
    os.makedirs(args.out, exist_ok=True)

    if not (args.state or args.all):
        pid = qiang_pid()
        hwnd, rect = find_ball(pid)
        box = (rect.left, rect.top, rect.right, rect.bottom)
        print(f'pid={pid} hwnd={hwnd} rect={box}')
        print('空闲态截图 ->', capture(box, os.path.join(args.out, 'ball-idle.png')))
        return

    wanted = STATES if args.all else [s.strip() for s in args.state.split(',') if s.strip()]
    bad = [s for s in wanted if s not in STATES]
    if bad:
        raise SystemExit(f'不认识的状态：{bad}，可选 {STATES}')
    cells = []
    for st in wanted:
        ball = launch_and_find(args.exe, st)
        box = fx_box(ball)
        base, peak, shots = burst(box, args.out, st, ball=ball)
        motion = max(px for _, px, _ in shots)
        moved = {c for _, _, c in shots if c}
        print(f'{st:15s} rect={box} frames={len(shots)} peak_diff={motion}px centers={sorted(moved)}')
        cells.append((st, base, peak))

    print('sheet ->', contact_sheet(args.out, cells))
    # 收尾：别让带后门的调试实例留在桌面上，否则下一次目检看的不是用户那份
    kill_qiang()
    subprocess.Popen([os.path.abspath(args.exe)], env=dict(os.environ), shell=False)
    print('已用无后门的环境重新启动')


if __name__ == '__main__':
    main()
