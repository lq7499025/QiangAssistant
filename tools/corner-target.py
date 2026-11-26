"""验收靶子：一个四角有强结构的标准窗口，给录屏边角验收当目标。

为什么不用记事本：装机环境里的 notepad.exe 是商店版别名，起起来的窗口挂在另一个进程上，
按 pid 找窗口找不到（实测「记事本没起起来」）。tkinter 的窗口是自己进程里的普通顶层窗口，
而且能把四角画成高对比色块——成片里到底有没有那一角，像素比对才判得准。

色块按 <Configure> 的真实画布尺寸画：geometry() 给的是整个窗口（含标题栏和边框）的尺寸，
照请求的尺寸画会把右下角裁掉。

右下角原本是 #f9a825（琥珀），换成 #6a1b9a：验收要拿品牌橙 #FF963C 找成片里贴上去的点击高亮环，
而琥珀和它离得太近（RGB 距离 30），一块常驻画面的琥珀会被读成「一个没灭的环」。

用法：python tools/corner-target.py [x y w h]
"""
import sys
import tkinter as tk

TITLE = "小秘边角验收靶子"
X, Y, W, H = (int(v) for v in (sys.argv[1:5] if len(sys.argv) > 4 else [300, 150, 1300, 800]))
SIDE = 150            # 角上色块的边长：离窗口角内缩 14px 的点击点落在色块里

root = tk.Tk()
root.title(TITLE)
root.geometry(f"{W}x{H}+{X}+{Y}")
cv = tk.Canvas(root, bg="#f2f2f2", highlightthickness=0)
cv.pack(fill="both", expand=True)


def draw(*_):
    w, h = cv.winfo_width(), cv.winfo_height()
    if w < 2 * SIDE + 20 or h < 2 * SIDE + 20:
        return
    cv.delete("all")
    for px, py, sx, sy, color, label in [
            (0, 0, 1, 1, "#d32f2f", "左上"), (w, 0, -1, 1, "#1976d2", "右上"),
            (0, h, 1, -1, "#2e7d32", "左下"), (w, h, -1, -1, "#6a1b9a", "右下")]:
        cv.create_rectangle(px, py, px + sx * SIDE, py + sy * SIDE, fill=color, outline="")
        cv.create_text(px + sx * SIDE // 2, py + sy * SIDE // 2, text=label, fill="white",
                       font=("Microsoft YaHei UI", 22, "bold"))
    for i in range(8):
        for j in range(4):
            if (i + j) % 2:
                x0 = w // 2 - 200 + i * 50
                y0 = h // 2 - 100 + j * 50
                cv.create_rectangle(x0, y0, x0 + 50, y0 + 50, fill="#37474f", outline="")
    cv.create_text(w // 2, 40, text="点四个角，看成片里有没有那一下", fill="#111",
                   font=("Microsoft YaHei UI", 20))


cv.bind("<Configure>", draw)
root.after(400, lambda: print(root.winfo_id(), flush=True))
root.mainloop()
