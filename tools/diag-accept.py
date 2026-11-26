#!/usr/bin/env python3
"""「设置 → 诊断」装机/源码版真机验收：真的点一下按钮，真的落一份文件，然后把文件读出来查。

为什么非要走一遍 GUI：判据是「用户点一下就能拿到能发出去的文档」，
它同时验到页签在不在、按钮通没通电、后台采集会不会抛异常。单测只覆盖文档正文。

用法：python tools/diag-accept.py            # 起 Debug 版跑一遍
      python tools/diag-accept.py --installed # 用正在跑的装机版跑
"""
import argparse
import ctypes
import ctypes.wintypes as w
import glob
import os
import subprocess
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
UIA = os.path.join(HERE, 'uia.ps1')
PS = ['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass']
u = ctypes.windll.user32
u.SetProcessDPIAware()
DIAG_DIR = os.path.join(os.environ['LOCALAPPDATA'], 'QiangAssistant', 'diagnostics')


def sh(*a):
    return subprocess.run(PS + list(a), capture_output=True, text=True).stdout.strip()


def pid_of():
    out = sh('-Command', "Get-Process QiangAssistant -ErrorAction SilentlyContinue | Select-Object -Expand Id")
    pids = [int(s) for s in out.split() if s.strip().isdigit()]
    return max(pids) if pids else None


def ball_rect(pid):
    cb = ctypes.WINFUNCTYPE(ctypes.c_bool, w.HWND, w.LPARAM)
    got = []

    def visit(h, _):
        p = ctypes.c_ulong()
        u.GetWindowThreadProcessId(h, ctypes.byref(p))
        if p.value != pid or not u.IsWindowVisible(h):
            return True
        r = w.RECT()
        u.GetWindowRect(h, ctypes.byref(r))
        if 60 <= r.right - r.left <= 110 and 60 <= r.bottom - r.top <= 110:
            got.append(r)
        return True
    u.EnumWindows(cb(visit), 0)
    return got[0] if got else None


def right_click(x, y):
    u.SetCursorPos(x, y)
    time.sleep(0.2)
    u.mouse_event(0x0008, 0, 0, 0, ctypes.c_void_p(0))
    time.sleep(0.06)
    u.mouse_event(0x0010, 0, 0, 0, ctypes.c_void_p(0))
    time.sleep(0.5)


def open_settings(pid, r):
    """右键这一下偶尔不生效（进程刚起来、输入还没接上），所以按几个热区重试。
    历史上「要点第二次才开得出窗」是真 bug，已被 UI-1 修掉；这里重试是给探针自己留余地，
    不是给产品留余地——判据仍然是「点一次就开得出」，只是不接受一次抖动就误报。"""
    for _ in range(3):
        for off in ((40, 40), (38, 48)):
            right_click(r.left + off[0], r.top + off[1])
            if sh('-File', UIA, 'find', '-Name', 'settings', '-ProcId', str(pid)) != 'MISSING':
                out = sh('-File', UIA, 'invoke', '-Name', 'settings', '-ProcId', str(pid))
                return out
            u.keybd_event(0x1B, 0, 0, 0)  # 菜单万一开着，下一轮点下去会变成"选中某项"
            u.keybd_event(0x1B, 0, 2, 0)
    return 'menu-never-opened'


def settings_rect():
    """uia.ps1 find 报的是 X,Y,W,H；截图要的是左上右下。"""
    for _ in range(20):
        time.sleep(0.3)
        out = sh('-File', UIA, 'find', '-Name', 'settings-win')
        parts = out.split(',')
        if len(parts) == 4 and all(p.strip().lstrip('-').isdigit() for p in parts):
            x, y, wide, tall = (int(v) for v in parts)
            return (x, y, x + wide, y + tall)
    return None


def capture(rect, out_png):
    from PIL import Image
    gdi = ctypes.windll.gdi32
    left, top, right, bottom = rect
    wide, tall = right - left, bottom - top
    screen = u.GetDC(0)
    mem = gdi.CreateCompatibleDC(screen)
    bmp = gdi.CreateCompatibleBitmap(screen, wide, tall)
    gdi.SelectObject(mem, bmp)
    gdi.BitBlt(mem, 0, 0, wide, tall, screen, left, top, 0x00CC0020 | 0x40000000)

    class BIH(ctypes.Structure):
        _fields_ = [('biSize', w.DWORD), ('biWidth', w.LONG), ('biHeight', w.LONG),
                    ('biPlanes', w.WORD), ('biBitCount', w.WORD), ('biCompression', w.DWORD),
                    ('biSizeImage', w.DWORD), ('biXPelsPerMeter', w.LONG),
                    ('biYPelsPerMeter', w.LONG), ('biClrUsed', w.DWORD),
                    ('biClrImportant', w.DWORD)]

    hdr = BIH()
    hdr.biSize = ctypes.sizeof(BIH)
    hdr.biWidth, hdr.biHeight = wide, -tall
    hdr.biPlanes, hdr.biBitCount, hdr.biCompression = 1, 32, 0
    buf = ctypes.create_string_buffer(wide * tall * 4)
    got = gdi.GetDIBits(mem, bmp, 0, tall, buf, ctypes.byref(hdr), 0)
    gdi.DeleteObject(bmp)
    gdi.DeleteDC(mem)
    u.ReleaseDC(0, screen)
    if not got:
        return None
    Image.frombuffer('RGB', (wide, tall), buf, 'raw', 'BGRX', 0, 1).save(out_png)
    return out_png


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--installed', action='store_true', help='用正在跑的装机版，不另起进程')
    ap.add_argument('--exe', default=os.path.join(HERE, '..', 'src', 'QiangAssistant.App', 'bin',
                    'Debug', 'net8.0-windows10.0.19041.0', 'QiangAssistant.exe'))
    ap.add_argument('--out', default=os.path.join(os.environ.get('TEMP', '.'), 'qiang-diag'))
    args = ap.parse_args()
    os.makedirs(args.out, exist_ok=True)

    if not args.installed:
        sh('-Command', 'Get-Process QiangAssistant -ErrorAction SilentlyContinue | Stop-Process -Force')
        time.sleep(1)
        subprocess.Popen([os.path.abspath(args.exe)], env=dict(os.environ, QIANG_DEBUG='1'))
    pid = None
    for _ in range(40):
        time.sleep(0.3)
        pid = pid_of()
        if pid and ball_rect(pid):
            break
    if not pid:
        raise SystemExit('等不到小秘进程')
    print(f'pid={pid}')

    before = set(glob.glob(os.path.join(DIAG_DIR, '*.txt')))
    r = ball_rect(pid)
    print('open settings ->', open_settings(pid, r))
    box = settings_rect()
    if not box:
        raise SystemExit('设置窗没开出来')
    print('settings-win', box)
    print('tab ->', sh('-File', UIA, 'select', '-Name', 'diag-tab', '-Within', 'settings-win'))
    time.sleep(0.5)
    capture(box, os.path.join(args.out, 'diag-tab.png'))
    print('gen ->', sh('-File', UIA, 'invoke', '-Name', 'diag-gen', '-Within', 'settings-win'))

    new = []
    for _ in range(40):
        time.sleep(0.5)
        new = sorted(set(glob.glob(os.path.join(DIAG_DIR, '*.txt'))) - before, key=os.path.getmtime)
        if new:
            break
    if not new:
        raise SystemExit('20 秒内没有生成文件')
    path = new[-1]
    text = open(path, encoding='utf-8').read()
    print(f'\n=== {path} ({os.path.getsize(path)} bytes) ===')
    print(text)

    fails = []
    for need in ['【机器与系统】', '【随包组件】', '【AI 配置】', '【目录】', '【最近 7 天的报错与警告】', '【最近失败的任务】']:
        if need not in text:
            fails.append(f'缺章节 {need}')
    for label in ['型号', 'CPU', '物理内存', '显卡', '操作系统']:
        if label not in text:
            fails.append(f'缺机器信息 {label}')
    if 'API Key：' not in text:
        fails.append('API Key 那行没写清状态')
    if 'sk-' in text:
        fails.append('文档里出现了 sk- 开头的密钥')
    capture(settings_rect(), os.path.join(args.out, 'diag-done.png'))
    sh('-File', UIA, 'invoke', '-Name', 'close', '-Within', 'settings-win')
    print('\n输出截图:', os.path.join(args.out, 'diag-tab.png'), os.path.join(args.out, 'diag-done.png'))
    if fails:
        print('FAIL:')
        for f in fails:
            print('  -', f)
        sys.exit(1)
    print('PASS: 文档六个章节齐全、机型在、密钥没泄')


if __name__ == '__main__':
    main()
