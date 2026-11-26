#!/usr/bin/env python3
"""空闲时那颗随机划过的流星：真等它划，而不是用后门催它划。

为什么不走 QIANG_DEMO_STATE：流星的触发条件恰恰是"小球静止在 Idle、且没有一次性动效在放"，
用后门打状态反而把要验的那个前提破坏了。所以这里只启动一份不带状态后门的进程，
老老实实等随机时钟（8~18 秒一次）自己响，采满一整段。

为什么数特效窗的 HWND 而不是数像素差分：小球左边正压着一个会自己动的窗口（信息流），
环带里的差异一大半是它刷出来的，实测三个"事件"里混着假阳性。特效层是一个 220×220 的
独立分层窗，只在放的那 0.8 秒存在，EnumWindows 一扫就准；出现时刻再回去截那一帧，
量的才是"它真画出了东西"，而不是"桌面上好像有什么在动"。

用法：python tools/meteor-accept.py [--seconds 50]
"""
import argparse
import ctypes
import ctypes.wintypes as w
import importlib
import os
import subprocess
import sys
import threading
import time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
brand = importlib.import_module('brand-accept')

u = ctypes.windll.user32
SIDE = 220            # BallFxWindow 的边长（DIP，本机 1 DIP = 1 px）


def fx_windows(pid):
    """该进程当前所有 ~220×220 的顶层窗 = 正在放的特效层。"""
    cb = ctypes.WINFUNCTYPE(ctypes.c_bool, w.HWND, w.LPARAM)
    found = []

    def visit(h, _):
        p = ctypes.c_ulong()
        u.GetWindowThreadProcessId(h, ctypes.byref(p))
        if p.value != pid or not u.IsWindowVisible(h):
            return True
        r = w.RECT()
        u.GetWindowRect(h, ctypes.byref(r))
        if abs((r.right - r.left) - SIDE) <= 3 and abs((r.bottom - r.top) - SIDE) <= 3:
            found.append((h, (r.left, r.top, r.right, r.bottom)))
        return True

    u.EnumWindows(cb(visit), 0)
    return found


def watch(pid, stop, log):
    """20 毫秒一扫，记录每个特效窗的出现/消失时刻。"""
    live = {}
    while not stop.is_set():
        now = time.time()
        seen = set()
        for h, box in fx_windows(pid):
            seen.add(h)
            live.setdefault(h, [now, now, box])
            live[h][1] = now
        for h in [k for k in live if k not in seen]:
            log.append(live.pop(h))
        time.sleep(0.02)
    for h in live:
        log.append(live[h])


def zoom(src, dst, box, ball):
    from PIL import Image
    im = Image.open(src).convert('RGB')
    l, t = max(0, ball[0] - box[0] - 20), max(0, ball[1] - box[1] - 20)
    crop = im.crop((l, t, min(im.size[0], l + 260), min(im.size[1], t + 260)))
    crop = crop.resize((crop.width * 2, crop.height * 2), Image.LANCZOS)
    crop.save(dst)
    return dst


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--exe', default=os.path.join(
        os.path.dirname(HERE), 'src', 'QiangAssistant.App', 'bin', 'Debug',
        'net8.0-windows10.0.19041.0', 'QiangAssistant.exe'))
    ap.add_argument('--out', default=os.path.join(os.environ.get('TEMP', '.'), 'qiang-meteor'))
    ap.add_argument('--seconds', type=float, default=50.0)
    args = ap.parse_args()
    os.makedirs(args.out, exist_ok=True)

    ball = brand.launch_and_find(args.exe, None)
    pid = brand.qiang_pid()
    box = brand.fx_box(ball, pad=120)
    print(f'球窗 {ball} 截图区 {box} 连拍 {args.seconds:.0f} 秒')

    frames = os.path.join(args.out, 'frames')
    os.makedirs(frames, exist_ok=True)
    series, t0 = [], time.time()
    stop = threading.Event()
    spans = []
    watcher = threading.Thread(target=watch, args=(pid, stop, spans), daemon=True)
    watcher.start()

    def grab():
        i = 0
        while not stop.is_set():
            p = brand.capture(box, os.path.join(frames, f'm{i:03d}.png'))
            series.append((p, time.time() - t0))
            i += 1
            time.sleep(0.05)

    g = threading.Thread(target=grab, daemon=True)
    g.start()
    time.sleep(args.seconds)
    stop.set()
    watcher.join(timeout=3)
    g.join(timeout=5)

    print(f'frames={len(series)} 帧率≈{len(series) / args.seconds:.0f}fps 特效窗出现 {len(spans)} 次')
    for n, (a, b, _) in enumerate(spans):
        mid = (a + b) / 2 - t0
        pick = min(series, key=lambda s: abs(s[1] - mid)) if series else None
        z = zoom(pick[0], os.path.join(args.out, f'ev{n}.png'), box, ball) if pick else None
        print(f'  特效{n}: 起 {a - t0:.2f}s 止 {b - t0:.2f}s 时长 {b - a:.2f}s 帧 {os.path.basename(pick[0])} -> {z}')
    starts = [a - t0 for a, _, _ in spans]
    gaps = [round(starts[k + 1] - starts[k], 1) for k in range(len(starts) - 1)]
    print('起始时刻(s):', [round(s, 1) for s in starts], '间隔(s):', gaps)
    ok = (len(spans) >= 2 and all(0.4 <= b - a <= 1.5 for a, b, _ in spans)
          and all(g >= 6.0 for g in gaps))
    print('PASS' if ok else 'FAIL',
          '= 特效层独立窗出现了 ≥2 次、每次活 0.4~1.5 秒、彼此间隔 ≥6 秒（随机时钟，不是常驻也不是每帧闪）')
    brand.kill_qiang()
    subprocess.Popen([os.path.abspath(args.exe)], env=dict(os.environ), shell=False)
    return 0 if ok else 1


if __name__ == '__main__':
    sys.exit(main())
