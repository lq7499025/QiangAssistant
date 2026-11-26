#!/usr/bin/env python3
"""真任务路径上验「成功那一下」（不走 QIANG_DEMO_STATE 重播）。

为什么还要再写一个探针：brand-accept.py 那条路是后门直接 SetStatus(Success)，它永远不会经过
TaskExecutor 的 finally 里紧跟着的那句 SetStatus(Idle)——而"成功没有效果"这个 bug 恰恰只在这句
收尾上发作。只有把文件菜单 → 确认执行 → 真产物这一整条走一遍，才证得到延后归位那个修好了。

判据是"连续若干帧在球外环带上都有差异"：菜单收起、气泡出现都只改一帧，礼花会连着亮 1 秒。

用法：python tools/success-e2e.py [--exe <装机版 exe>]
"""
import argparse
import ctypes
import importlib
import os
import shutil
import subprocess
import sys
import threading
import time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
brand = importlib.import_module('brand-accept')

PS = ['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass']
u = ctypes.windll.user32


def sh(*args):
    return subprocess.run(PS + list(args), capture_output=True, text=True).stdout.strip()


def rows(pid):
    """本进程当前可见元素的 (类型, 名字, 矩形)。

    不用 uia.ps1 find -Name 的精确匹配：拖入菜单的按钮名是「压缩 (3) ▸」这种带数量和箭头的，
    按整串名字找永远 MISSING，只能按包含关系挑。"""
    out = os.path.join(os.environ.get('TEMP', '.'), 'qiang-e2e-rows.csv')
    sh('-File', os.path.join(HERE, 'uia.ps1'), 'rows', '-ProcId', str(pid), '-Out', out)
    items = []
    try:
        with open(out, encoding='utf-8-sig') as f:
            for line in f:
                parts = line.rstrip('\r\n').split('|')
                if len(parts) != 3 or not parts[2]:
                    continue
                x, y, w, h = (int(v) for v in parts[2].split(','))
                if w > 0 and h > 0:
                    items.append((parts[0], parts[1], (x, y, w, h)))
    except FileNotFoundError:
        pass
    return items


def find_btn(pid, needle):
    for kind, name, rect in rows(pid):
        if kind.endswith('.Button') and needle in name:
            return rect
    return None


def click(x, y):
    u.SetCursorPos(int(x), int(y))
    time.sleep(0.12)
    u.mouse_event(0x0002, 0, 0, 0, ctypes.c_void_p(0))
    time.sleep(0.05)
    u.mouse_event(0x0004, 0, 0, 0, ctypes.c_void_p(0))


def click_named(pid, needle, timeout=8.0):
    """等那个按钮出现并真点一下，返回它的矩形（点不着返回 None）。"""
    t0 = time.time()
    while time.time() - t0 < timeout:
        r = find_btn(pid, needle)
        if r:
            click(r[0] + r[2] / 2, r[1] + r[3] / 2)
            return r
        time.sleep(0.2)
    return None


def wait_ball(times=40):
    """等小球窗口出现且位置停稳（RestorePosition 会挪一次窗）。"""
    prev = None
    for _ in range(times):
        time.sleep(0.25)
        try:
            pid = brand.qiang_pid()
            _, rect = brand.find_ball(pid)
        except SystemExit:
            continue
        box = (rect.left, rect.top, rect.right, rect.bottom)
        if box == prev:
            return box, pid
        prev = box
    raise SystemExit('等不到小球停稳')


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--exe', default=os.path.expandvars(
        r'%LOCALAPPDATA%\Programs\QiangAssistant\QiangAssistant.exe'))
    ap.add_argument('--out', default=os.path.join(os.environ.get('TEMP', '.'), 'qiang-e2e'))
    ap.add_argument('--seconds', type=float, default=12.0)
    ap.add_argument('--cat', default='压缩', help='拖入菜单里的分类按钮（按包含匹配）')
    ap.add_argument('--act', default='无损压缩', help='要真点的动作按钮')
    args = ap.parse_args()
    os.makedirs(args.out, exist_ok=True)

    src_png = os.path.join(os.path.dirname(HERE), 'src', 'QiangAssistant.App', 'Assets', 'ball.png')
    work = os.path.join(args.out, 'work')
    os.makedirs(work, exist_ok=True)
    target = os.path.join(work, 'shot.png')
    shutil.copyfile(src_png, target)
    out_dir = os.path.join(work, 'shot_橙子')
    before = set(os.listdir(out_dir)) if os.path.isdir(out_dir) else set()

    brand.kill_qiang()
    subprocess.Popen([os.path.abspath(args.exe)],
                     env=dict(os.environ, QIANG_DEBUG='1', QIANG_DEMO_MENU=target), shell=False)
    ball, pid = wait_ball()
    box = brand.fx_box(ball, pad=120)
    print(f'ball={ball} box={box} pid={pid}')

    if not find_btn(pid, args.act):
        if not click_named(pid, args.cat, timeout=8):
            raise SystemExit(f'找不到分类 {args.cat}')
    action = click_named(pid, args.act, timeout=8)
    if not action:
        raise SystemExit(f'找不到动作按钮 {args.act}')

    frames = os.path.join(args.out, 'frames')
    os.makedirs(frames, exist_ok=True)
    paths, done = [], threading.Event()

    def grab():
        i = 0
        while not done.is_set():
            paths.append(brand.capture(box, os.path.join(frames, f'f{i:03d}.png')))
            i += 1
            time.sleep(0.03)

    def confirm():
        # 确认气泡比截图慢一拍是常态（UIA 起 PowerShell 要半秒），所以单独一个线程盯着它
        click_named(pid, '确认', timeout=10)

    t = threading.Thread(target=grab, daemon=True)
    t.start()
    threading.Thread(target=confirm, daemon=True).start()
    time.sleep(args.seconds)
    done.set()
    t.join(timeout=5)

    mask = build_mask(box, ball)
    rings = [(k, count_ring(paths[k - 1], paths[k], mask)) for k in range(1, len(paths))]
    peak = max(rings, key=lambda x: x[1]) if rings else (0, 0)
    run = best = 0
    for _, px in rings:
        run = run + 1 if px > 250 else 0
        best = max(best, run)
    produced = sorted(set(os.listdir(out_dir)) - before) if os.path.isdir(out_dir) else []
    print(f'frames={len(paths)} peak_ring={peak[1]}px@f{peak[0]:03d} '
          f'连续{best}帧 产物={produced}')
    print('peak ->', paths[peak[0]] if paths else None)
    verdict = 'PASS' if (peak[1] > 600 and best >= 4 and produced) else 'FAIL'
    print(f'{verdict}: 球外环带连续 {best} 帧有差异 = 礼花真放出来了；产物 {len(produced)} 个 = 真任务路径')
    brand.kill_qiang()
    subprocess.Popen([os.path.abspath(args.exe)], env=dict(os.environ), shell=False)
    return 0 if verdict == 'PASS' else 1


def build_mask(box, ball, r_in=42, r_out=112):
    wide = box[2] - box[0]
    tall = box[3] - box[1]
    cx, cy = ball[0] - box[0] + 38, ball[1] - box[1] + 48   # 果心 DIP(38,48)，本机 1 DIP = 1 px
    rows = []
    for py in range(tall):
        dy = (py - cy) ** 2
        rows.append([(px - cx) ** 2 + dy <= r_out * r_out and
                     (px - cx) ** 2 + dy >= r_in * r_in for px in range(wide)])
    return rows


def count_ring(prev_path, frame_path, mask):
    from PIL import Image, ImageChops
    a = Image.open(prev_path).convert('RGB')
    b = Image.open(frame_path).convert('RGB')
    if a.size != b.size:
        return 0
    d = ImageChops.difference(a, b).convert('L').point(lambda v: 255 if v > 24 else 0)
    data = list(d.getdata())
    wide = d.size[0]
    return sum(1 for i, v in enumerate(data)
               if v and mask[i // wide][i % wide])


if __name__ == '__main__':
    sys.exit(main())
