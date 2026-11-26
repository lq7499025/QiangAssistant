"""装机版验收：一次完整录屏在任务历史里只留一行「录屏」，不再开始 / 停止各写一行。

用户的话：产出物都是同一个，写两行干嘛？除非出错。所以判据是历史文件本身，不看界面——
history.jsonl 是 App 唯一写入口，读它比读 ListView 诚实。

用法：python tools/hist-merge.py
（会真的录 ~8 秒；动态缩放开着时，停止后还要等缩放版编完才写那一行）
"""
import ctypes, json, subprocess, sys, time
from datetime import datetime
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
UIA = str(ROOT / "tools" / "uia.ps1")
GUI = str(ROOT / "tools" / "gui.ps1")
BALL = str(ROOT / "tools" / "ball.ps1")
HISTORY = Path.home() / "AppData/Roaming/QiangAssistant/history.jsonl"
RECS = Path.home() / "Videos" / "QiangAssistant"
u = ctypes.windll.user32


def ps(script, *a):
    r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, *a],
                       capture_output=True, text=True, encoding="utf-8", errors="replace")
    return (r.stdout or "").strip()


def ball_center():
    out = [l.strip() for l in ps(BALL).splitlines() if l.strip()]
    if not out or out[0].startswith("NO-"):
        raise SystemExit(f"找不到小球窗口：{out}")
    x, y, w, h = (int(v) for v in out[0].split(","))
    return x + w // 2, y + h // 2


def right_click(x, y):
    u.SetCursorPos(x, y)
    time.sleep(0.15)
    for dn, up in ((0x0008, 0x0010),):
        u.mouse_event(dn, 0, 0, 0, ctypes.c_void_p(0))
        time.sleep(0.05)
        u.mouse_event(up, 0, 0, 0, ctypes.c_void_p(0))


def invoke_menu(cx, cy, name):
    for i in range(3):
        right_click(cx, cy)
        time.sleep(0.8)
        if ps(UIA, "invoke", name) == "invoked":
            return i + 1
        ps(GUI, "key", "-Text", "esc")
        time.sleep(0.6)
    raise SystemExit(f"菜单里的 {name} 三次都没点到")


def rows():
    if not HISTORY.exists():
        return []
    return [json.loads(l) for l in HISTORY.read_text(encoding="utf-8").splitlines() if l.strip()]


def row_time(r):
    """TaskRecord.Time 落盘是带时区的 ISO8601（实测 "2026-09-28T11:05:59.434+08:00"），
    不是 System.Text.Json 文档里那个 "09/28/2026" 默认串 —— 按 ISO 解。"""
    try:
        return datetime.fromisoformat(str(r.get("time", ""))).timestamp()
    except ValueError:
        return 0.0


checks = []


def chk(name, ok, detail=""):
    checks.append(ok)
    print("%s %s%s" % ("PASS" if ok else "FAIL", name, (" — " + detail) if detail else ""))


before_n = len(rows())
print(f"历史里已有 {before_n} 行")

cx, cy = ball_center()
invoke_menu(cx, cy, "rec-start")
t_start = time.time()
# 动两下鼠标：让采样器攒到事件，缩放版才会生成，走的是用户平常那条完整路径
for x, y in ((500, 400), (1200, 700)):
    u.SetCursorPos(x, y); time.sleep(0.4)
    u.mouse_event(0x0002, 0, 0, 0, ctypes.c_void_p(0)); time.sleep(0.05)
    u.mouse_event(0x0004, 0, 0, 0, ctypes.c_void_p(0))
    time.sleep(1.5)
time.sleep(max(0.0, 8.0 - (time.time() - t_start)))

new = rows()[before_n:]
chk("开始录屏不再单独写一行", not any(r.get("toolId") == "win.start_recording" for r in new),
    f"停止前新增 {len(new)} 行")

before_files = set(RECS.glob("录屏_*.mp4"))
invoke_menu(cx, cy, "rec-stop")
t_stop = time.time()
final = None
for _ in range(300):
    time.sleep(1.0)
    new = rows()[before_n:]
    if any(r.get("toolId") == "win.stop_recording" for r in new):
        final = [r for r in new if r.get("toolId") == "win.stop_recording"][-1]
        break
if final is None:
    raise SystemExit("FAIL 等 300 秒历史里没出现停止录屏那一行")

recs = [r for r in new if str(r.get("toolId", "")).endswith("_recording")]
chk("整段录屏只写一行", len(recs) == 1, f"实际 {len(recs)} 行：{[r.get('toolName') for r in recs]}")
chk("这一行叫「录屏」", final.get("toolName") == "录屏", f"toolName={final.get('toolName')!r}")
chk("指令列也不再写开始/停止", final.get("userCommand") == "录屏", f"userCommand={final.get('userCommand')!r}")
chk("成功", final.get("success") is True, str(final.get("result"))[:60])
dur = final.get("durationMs") or 0
row_t = row_time(final)
chk("时长 = 真正录了多久", t_stop - t_start - 3 < dur / 1000 < t_stop - t_start + 8,
    f"durationMs={dur:.0f}，开始→停止 = {t_stop - t_start:.1f}s（旧写法这里填的是编码耗时）")
chk("时刻记在开始那一刻，不是停止那一刻",
    abs(row_t - t_start) < 6 and row_t < t_stop - 5,
    f"time={final.get('time')!r} 开始={time.strftime('%H:%M:%S', time.localtime(t_start))} "
    f"停止={time.strftime('%H:%M:%S', time.localtime(t_stop))}")
chk("产物还在这一行上", len(final.get("outputFiles") or []) >= 1, str(final.get("outputFiles"))[:90])

# 失败必须单独成行：没在录的时候按停止，走的就是这条路
before_n2 = len(rows())
invoke_menu(cx, cy, "rec-stop")
time.sleep(4.0)
fail = rows()[before_n2:]
chk("没在录时按停止：仍单独写一行失败",
    any(r.get("toolId") == "win.stop_recording" and r.get("success") is False for r in fail),
    f"新增 {len(fail)} 行：{[(r.get('toolName'), r.get('success')) for r in fail]}")

print("\n结论: " + ("%d/%d 全绿" % (sum(checks), len(checks)) if all(checks) else "有红灯"))
sys.exit(0 if all(checks) else 1)
