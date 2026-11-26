"""量装机版真录出来的那条 -vf：逐帧算 perspective 角点位移，看还有没有「抽搐」。

上一版的角点是 sin³ 的脉冲（掠一下就没了），后来又是半余弦（两端一阶导为 0、二阶导不为 0，
镜头停稳那刻倾角还在拐弯），现在和镜头三条通道共用同一条五次缓动 6u⁵-15u⁴+10u³。段与段的幅值一般
首尾相接，所以表达式有四种写法：从 0 升 `A*ease`、升到既有值 `A+D*ease`、从既有值降回 `A-D*ease`、
以及常数 `A`（停留窗）。`ease = st(0,(on-a)/N)*pow(ld(0),2)*(ld(0)*(ld(0)*6-15)+10)`，`on` 是
perspective 自己的帧号——`u` 只写一遍存进变量 0，后面全用 `ld(0)` 取（16 个簇原样抄五遍会撑爆命令行）。
这里不靠推理，直接从装机版落盘的那串表达式逐帧求值，量三件事：
1) 最大单帧跳变 / 峰值 —— 连续性；
2) 每个方向的峰值，换算成对边长比（和参考片量到的 0.83 / 0.79~1.34 直接可比）；
3) 停留窗里是不是真的挂住不变。

台阶只看进窗那一帧。出窗时不是 0 只有一种情况是硬的：这条 enable 窗在片子中间就关了，而画面还挂着倾角
——那下一帧门一关就折平。若它的关窗时刻就是整条链最后一扇窗的末尾，那是录到停，镜头停在聚焦状态上，
本来就没有"下一帧"。
"""
import io
import os
import re
import sys
from pathlib import Path

# 装机版真正跑过的那条 -vf 由 App 落在 QIANG_DUMP_VF 指的目录（FFmpegService.DumpFilterChain）。
# 日志里那条命令行只留前 12 个参数，窗口档的 -vf 排在后面，抠不到——所以判据不能吃日志。
DUMP = Path(os.environ.get("QIANG_DUMP_VF")
            or Path.home() / "AppData/Local/QiangAssistant/vf-dump") / "vf.log"
if len(sys.argv) > 1:
    # 验收之外的场合：直接读一条 -vf（单测导出的）来验证解析和曲线
    line = io.open(sys.argv[1], encoding="utf-8").read()
elif DUMP.exists():
    line = [l for l in io.open(DUMP, encoding="utf-8").read().splitlines() if "perspective=" in l][-1]
else:
    sys.exit(f"找不到 {DUMP}：装机验收要先带着 QIANG_DUMP_VF 启动 App（tools/card-corner-accept.py 会设）")

NODE = re.compile(r"perspective=([xy])\d='(.*?)':([xy])\d='(\d+)-\2'")
ENABLE_END = re.compile(r"between\(t,([0-9.]+),([0-9.]+)\)")
# 一段 = 一个时间窗 + 窗内的幅值表达式（写成嵌套 if，先匹配到的说了算）
SEG = re.compile(r"between\(on,(\d+),(\d+)\),")
# 五次缓动整体换成一个 S(u)：认不出这个形状就报错，绝不能把它当普通数字 eval 掉——
# 那会把「缓动又退回了半余弦」读成一条健康的曲线。
SMOOTH = re.compile(
    r"st\(0,\(on-(\d+)\)/(\d+)\)\*pow\(ld\(0\),2\)\*\(ld\(0\)\*\(ld\(0\)\*6-15\)\+10\)")
ALLOWED = re.compile(r"^(?:[0-9.+\-*/()\s]|\bon\b|\bS\b)*$")


def ease(u):
    return u * u * u * (u * (u * 6 - 15) + 10)


def read_body(expr, i):
    """从窗后第一个字符读到深度 0 的逗号（表达式里的逗号都在函数括号内，不算分隔符）。"""
    depth = 0
    for j in range(i, len(expr)):
        ch = expr[j]
        if ch == "(":
            depth += 1
        elif ch == ")":
            if depth == 0:
                return expr[i:j]
            depth -= 1
        elif ch == "," and depth == 0:
            return expr[i:j]
    raise SystemExit(f"倾角表达式没闭合：{expr[i:i + 80]}")


def value(body, on):
    """窗内幅值表达式 → 该帧的收边像素。只认得数字、on、S() 和四则运算，别的一律报错。"""
    py = SMOOTH.sub(lambda m: f"S((on-{m[1]})/{m[2]})", body)
    if not ALLOWED.fullmatch(py):
        raise SystemExit(f"读不懂的倾角表达式（缓动形状变了？）：{body[:120]}")
    return float(eval(py, {"__builtins__": {}}, {"on": on, "S": ease}))


def curve(expr):
    """一条角点表达式 → {帧号: 收边像素}。"""
    win = {}
    for m in SEG.finditer(expr):
        a, b = int(m[1]), int(m[2])
        body = read_body(expr, m.end())
        for on in range(a, b + 1):
            win.setdefault(on, value(body, on))
    return win


nodes = []
for m in NODE.finditer(line):
    # span 是那条边的边长（宽或高），用来把收边像素换算成对边长比——和参考片量到的比值直接可比
    gate = re.search(r"enable='([^']*)'", line[m.end():m.end() + 800])
    ends = [float(w[2]) for w in ENABLE_END.finditer(gate.group(1))] if gate else []
    nodes.append((m.group(1), m.group(2), float(m.group(4)), curve(m.group(2)), max(ends, default=0.0)))
if not nodes:
    sys.exit("日志里找不到逐帧倾角表达式，装机的还是旧链")

clip_end = max(e for *_, e in nodes)
print(f"最近一条 ffmpeg 链：{len(line)} 字符，perspective 节点 {len(nodes)} 条，最后一扇窗到 {clip_end:.3f}s")
edge_worst = 0.0
parked = ""
for axis, expr, span, win, end in nodes:
    if not win:
        continue
    frames = sorted(win)
    # 窗外角点是 0（enable 也把门外的帧直接旁路掉），所以进窗第一帧就是台阶所在。
    seq = [(on, win.get(on, 0.0)) for on in range(frames[0], frames[-1] + 1)]
    peak = max(v for _, v in seq)
    edge_worst = max(edge_worst, seq[0][1])
    side = "顶/底边" if axis == "x" else "左/右边"
    out = seq[-1][1]
    # 出窗不为 0：窗在片中间关了才是硬跳，关在整条链的末尾是"录到停"
    if out >= 1 and end < clip_end - 0.02:
        edge_worst = max(edge_worst, out)
        parked = ""
    elif out >= 1:
        parked = parked or f"{side} {out:.0f}px"
    # 途中最大单帧位移：斜坡中段本来就该快（同期倍率也在走），只有它大而两端也跳才是抽搐。
    worst = max(abs(seq[i + 1][1] - seq[i][1]) for i in range(len(seq) - 1)) if len(seq) > 1 else 0.0
    flat = [on for on in frames if win.get(on - 1, -1) == win.get(on) == win.get(on + 1, -1)]
    print(f"  {side}: 峰值 {peak:5.1f}px → 对边长比 {1 - 2 * peak / span:.3f}，"
          f"进窗 {seq[0][1]:.2f} / 出窗 {out:.2f}（关窗 {end:.3f}s），途中最大单帧位移 {worst:.2f}px，"
          f"挂住不动 {len(flat)} 帧")
tail = f"；片尾停在 {parked} 上（录制结束，不是台阶）" if parked else ""
print(f"\n台阶判据 = 接缝那两帧的位移：{edge_worst:.2f}px。"
      f"{'镜头是连续起伏的，接缝处一点不跳' if edge_worst < 1 else '接缝还在硬跳——又能看见抽搐了'}"
      f"{tail}。参考片停在目标点上时顶/底边比 0.831、左/右边比 0.79~1.34。")
