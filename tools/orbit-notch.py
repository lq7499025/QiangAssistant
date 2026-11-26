#!/usr/bin/env python3
"""星环"右边缺个角"：量亮珠跑到轨道两个尖上时，窗边那一条里有多亮。

为什么这么量：轨道那两个尖实测在 x=0.05 和 x=79.35，而珠子本体半径 3.4、外面还包一层
BlurRadius=10 的辉光 —— 它跑到尖上必然越界，屏幕上就是"圆环右侧被削平一块"。
轨道不能缩（缩了珠子就不在美术图那条环上），窗不能扩（热区/吸边/锚点/探针筛选全按 80 算），
所以修法是让珠子在两个尖附近自己淡下去。要证它修好了，只能量珠子压到窗边那两条带子时还剩多少动静。

判据不能走绝对亮度：小球是透明分层窗，左右那两条带子里果子占不到的部分透的是桌面，
本机左侧正好压着一个白窗口，8×80 的带子直接饱和到 610/640，珠子再亮也加不上去。
桌面和美术环在两帧之间都不动，所以量的是**相邻帧在该带内的亮度变化**——
差的正是那颗跑过去的珠子（它每 0.05 秒沿轨道挪 4~5 像素，比珠子本身还小，足够留下差异）。
拿"改之前的装机版"和"改完的 Debug 版"各跑一遍，美术图完全相同，两次的峰值差就是珠子压在窗边时的亮度。

用法：python tools/orbit-notch.py [--a <装机版 exe>] [--b <Debug exe>]
"""
import argparse
import importlib
import os
import subprocess
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
brand = importlib.import_module('brand-accept')

BAND = 8      # 左右各取 8 列：珠子 3.4 + 辉光，够盖住越界那一段
STEP = 30     # 相邻帧亮度变化超过这个数才算珠子（抗锯齿噪声在 10 以下）
SCALE = 6     # 80 像素上眼睛看不出切边，边带裁出来放大


def band_delta(prev_path, path):
    """返回 (右带变化像素, 左带变化像素)：只数两条带子里亮度的相邻帧差。"""
    from PIL import Image, ImageChops
    a = Image.open(prev_path).convert('L')
    b = Image.open(path).convert('L')
    if a.size != b.size:
        return 0, 0
    d = ImageChops.difference(a, b)
    wide, tall = d.size
    px = d.load()
    left = right = 0
    for x in range(wide):
        if x >= BAND and x < wide - BAND:
            continue
        for y in range(tall):
            if px[x, y] > STEP:
                if x >= wide - BAND:
                    right += 1
                else:
                    left += 1
    return right, left


def run(exe, out, name, seconds=5.0):
    """启动该 exe 打到 Thinking，连拍小球窗，返回 (右带逐帧, 左带逐帧, 峰值帧路径×2, 小球矩形)。"""
    ball = brand.launch_and_find(exe, 'Thinking')
    paths = []
    t0 = time.time()
    while time.time() - t0 < seconds:
        paths.append(brand.capture(ball, os.path.join(out, f'{name}-{len(paths):03d}.png')))
        time.sleep(0.05)
    pairs = [band_delta(paths[i - 1], paths[i]) for i in range(1, len(paths))]
    rights = [r for r, _ in pairs]
    lefts = [l for _, l in pairs]
    peak_r = paths[1 + max(range(len(rights)), key=lambda i: rights[i])]
    peak_l = paths[1 + max(range(len(lefts)), key=lambda i: lefts[i])]
    return rights, lefts, peak_r, peak_l, ball


def zoom(src, dst, side):
    from PIL import Image
    im = Image.open(src).convert('RGB')
    wide, tall = im.size
    crop = im.crop((0, 0, BAND, tall)) if side == '左' else im.crop((wide - BAND, 0, wide, tall))
    crop = crop.resize((crop.width * SCALE, crop.height * SCALE), Image.NEAREST)
    crop.save(dst)
    return dst


def report(tag, label, side, counts, peak, out):
    """side 传 '左'/'右' 用于裁哪条带子，落盘文件名的前缀用调用方给的 ascii tag。"""
    z = zoom(peak, os.path.join(out, f'{tag}-{side}-zoom.png'), side)
    print(f'{label} {side}尖: 相邻帧带内变化像素 峰值={max(counts)} 均值={sum(counts) / len(counts):.1f} '
          f'帧数={len(counts)} -> {z}')


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--a', default=os.path.expandvars(
        r'%LOCALAPPDATA%\Programs\QiangAssistant\QiangAssistant.exe'), help='改之前那份（装机版），作对照')
    ap.add_argument('--b', default=os.path.join(
        os.path.dirname(HERE), 'src', 'QiangAssistant.App', 'bin', 'Debug',
        'net8.0-windows10.0.19041.0', 'QiangAssistant.exe'), help='改完那份')
    ap.add_argument('--out', default=os.path.join(os.environ.get('TEMP', '.'), 'qiang-notch'))
    args = ap.parse_args()
    os.makedirs(args.out, exist_ok=True)

    res = {}
    for (name, tag), exe in ((('A-修复前', 'A'), args.a), (('B-修复后', 'B'), args.b)):
        rights, lefts, peak_r, peak_l, ball = run(exe, args.out, tag)
        res[name] = (rights, lefts)
        print(f'球窗 {ball}')
        report(tag, name, '右', rights, peak_r, args.out)
        report(tag, name, '左', lefts, peak_l, args.out)

    (br, bl), (ar, al) = res['A-修复前'], res['B-修复后']
    ok = True
    for side, before, after in (('右', br, ar), ('左', bl, al)):
        pb, pa = max(before), max(after)
        hit = pa <= max(40, pb * 0.4)
        ok = ok and hit
        print(f'{side}尖：修复前珠子峰值 {pb}px → 修复后 {pa}px，降到 {pa / max(pb, 1):.0%} '
              f'{"OK" if hit else "仍亮"}')
    print('PASS' if ok else 'FAIL', '= 珠子压到窗边那两条带子基本不再变化，切不出缺角')
    brand.kill_qiang()
    subprocess.Popen([os.path.abspath(args.b)], env=dict(os.environ), shell=False)
    return 0 if ok else 1


if __name__ == '__main__':
    sys.exit(main())
