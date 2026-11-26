"""把强哥 3D 卡通图处理成悬浮球外观：保留整张图片，只抠白底、不裁剪。

用法: python tools/make_avatar.py <源图> <输出png>
- 颜色阈值抠掉纯白背景（保留人物全部内容 + 底部艺术字，不裁剪任何部分）
- 整张图按比例缩放，居中放入 320x320 RGBA 正方形画布，四周透明
- 悬浮球窗口 80x80 DIP，正方形源图配 Stretch=Fill 不会变形

注意：整张图是竖版，等比缩放后图形偏瘦长，这是保留全部内容的必然结果。
"""
from __future__ import annotations

import sys
from pathlib import Path

import numpy as np
from PIL import Image


def main() -> None:
    src = Path(sys.argv[1])
    dst = Path(sys.argv[2])
    img = Image.open(src).convert("RGB")
    arr = np.array(img).astype(np.float32)
    h, w = arr.shape[:2]
    print(f"源图: {w}x{h}")

    # 到纯白的距离：三通道最小值越低说明越“非白”。背景 255 → dist 0
    dist = 255.0 - arr.min(axis=2)
    alpha = np.clip((dist - 8.0) / 32.0 * 255.0, 0, 255).astype(np.uint8)
    rgba = np.dstack([arr.astype(np.uint8), alpha])

    SIZE = 320
    PAD = 8  # 四周留白，避免贴边被 80x80 窗口裁掉
    box = SIZE - PAD * 2
    scale = min(box / w, box / h)
    nw, nh = int(w * scale), int(h * scale)
    print(f"整图等比缩放: {w}x{h} -> {nw}x{nh}")

    resized = Image.fromarray(rgba, "RGBA").resize((nw, nh), Image.LANCZOS)
    canvas = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    x0, y0 = (SIZE - nw) // 2, (SIZE - nh) // 2
    canvas.paste(resized, (x0, y0))

    dst.parent.mkdir(parents=True, exist_ok=True)
    canvas.save(dst)
    print(f"已保存: {dst}  {SIZE}x{SIZE} RGBA (整图, x0={x0}, y0={y0})")


if __name__ == "__main__":
    main()
