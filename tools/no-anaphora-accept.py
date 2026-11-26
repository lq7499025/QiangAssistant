#!/usr/bin/env python3
"""装机验收（不碰鼠标）：文件已经交给小秘之后，只说一个动作（「截取前10秒」）能不能落到那个文件上。

两轮真实失败都留档在 history.jsonl：
  2026-09-30T10:00:09  截取这个视频的前10秒  → 目标类型不匹配
  2026-09-30T11:36:36  截取前10秒            → 没有可用的目标文件（文件的名字就印在拖入菜单上）
第二轮那句里连「这个/它」都没有，所以认领不能再以「话里有指代词」为前提。

跑法：QIANG_DEMO_MENU 把文件交给小秘（和真拖放同一个 ShowFileMenu 入口，登记最近文件也在那里），
QIANG_DEMO_TEXT 再按语音那条路原样调 RunTextCommandAsync(text)——零目标。
两个后门拼起来就是用户当时的动作：文件拖进来、菜单还开着、说一句话。
不用鼠标是因为这条分支只吃「说话文字 + 最近登记的文件」，而按坐标点小球会在用户干活时点到别的应用身上
（真实事故见记忆「GUI 验收」：点遮挡窗口的「关闭」结果点进了用户的微信输入框）。

判据全落在真东西上：history.jsonl 那一行的 success/result/outputFiles、
TEMP 里真多出来的 _clip_*.mp4、ffprobe 读到的产物时长，加日志里认领那两行。

用法：python tools/no-anaphora-accept.py
"""
import io, json, os, shutil, subprocess, sys, time

HERE = os.path.dirname(os.path.abspath(__file__))
EXE = os.path.expandvars(r'%LOCALAPPDATA%\Programs\QiangAssistant\QiangAssistant.exe')
HISTORY = os.path.expandvars(r'%APPDATA%\QiangAssistant\history.jsonl')
LOG = os.path.join(os.environ['LOCALAPPDATA'], 'QiangAssistant', 'logs',
                   'app-%s.log' % time.strftime('%Y%m%d'))
REPO = os.path.dirname(HERE)
TMP = os.path.join(os.environ['TEMP'], 'qiang-noanaphora')
PLAIN = '截取前10秒'
ANAPHORA = '截取这个视频的前10秒'
fails = []


def check(name, ok, detail=''):
    print(('  OK   ' if ok else '  FAIL ') + name + (' ' + detail if detail else ''))
    if not ok:
        fails.append(name)
    return ok


def pids():
    out = subprocess.run(['powershell', '-NoProfile', '-Command',
                          'Get-Process QiangAssistant -ErrorAction SilentlyContinue | Select-Object -Expand Id'],
                         capture_output=True, text=True).stdout.split()
    return [int(s) for s in out]


def kill():
    subprocess.run(['powershell', '-NoProfile', '-Command',
                    'Get-Process QiangAssistant,qiang-agent -ErrorAction SilentlyContinue | Stop-Process -Force'])
    time.sleep(2.0)


def launch(env):
    e = dict(os.environ, **env)
    for k in ('QIANG_DEBUG', 'QIANG_DEMO_MENU', 'QIANG_DEMO_TEXT', 'QIANG_DUMP_VF'):
        e.pop(k, None)
    e.update(env)
    subprocess.Popen([EXE], env=e, shell=False)
    for _ in range(40):
        time.sleep(0.5)
        if pids():
            return
    raise SystemExit('小秘起不来')


def log_lines(from_byte):
    with io.open(LOG, 'rb') as f:
        f.seek(from_byte)
        return f.read().decode('utf-8', errors='replace').splitlines()


def history_rows():
    out = []
    if os.path.exists(HISTORY):
        with io.open(HISTORY, encoding='utf-8') as f:
            for line in f:
                if line.strip():
                    out.append(json.loads(line))
    return out


def run_case(tag, demo_menu, phrase, timeout=150):
    """重启小秘 → 拖入文件（可选）→ 说一句话；返回 (这一行的日志尾部, 新增的 history 行)。"""
    kill()
    mark = os.path.getsize(LOG)
    n0 = len(history_rows())
    env = {'QIANG_DEBUG': '1', 'QIANG_DEMO_TEXT': phrase}
    if demo_menu:
        env['QIANG_DEMO_MENU'] = demo_menu
    launch(env)
    time.sleep(6.0)            # 菜单登记 + 后门延迟 2.5s，再留点余量给路由
    rows = []
    tail = []
    t0 = time.time()
    while time.time() - t0 < timeout:
        tail = log_lines(mark)
        rows = history_rows()[n0:]
        hit = [r for r in rows if r.get('userCommand') == phrase]
        if hit:
            break
        time.sleep(1.0)
    print(f'\n=== {tag} ===')
    if not rows:
        check(f'[{tag}] 有 history 行', False, '等不到，日志尾部：' + ' / '.join(tail[-3:])[:160])
    return tail, rows


def newest_artifact(src, prefix):
    d = os.path.join(os.path.dirname(src), f'{os.path.basename(src).rsplit(".", 1)[0]}_橙子')
    if not os.path.isdir(d):
        return None, d
    new = [f for f in os.listdir(d) if f.startswith(prefix) and f.endswith('.mp4')]
    return (os.path.join(d, sorted(new)[-1]) if new else None), d


def duration(path):
    return subprocess.run(['ffprobe', '-v', 'error', '-show_entries', 'format=duration',
                           '-of', 'csv=p=0', path], capture_output=True, text=True).stdout.strip()


def positive(tag, phrase, src, log_token):
    tail, rows = run_case(tag, src, phrase)
    row = next((r for r in rows if r.get('userCommand') == phrase), None)
    hit = [l for l in tail if log_token in l]
    # 认领有三处记号：路由前的「指代消解」、规则层试出工具的「路由补位」、执行门补目标的「补位·执行」。
    # 本轮新验那句（无指代词）必然走「路由补位 + 补位·执行」。
    check(f'[{tag}] 日志里认领到了文件', bool(hit), hit[0][:100] if hit else '没有认领日志：' + ' / '.join(tail[-4:])[:160])
    # 规则已经从话里读出 durationSec=10，就不该再让大模型改判（3.67 那条 startSec 抖动）
    ruled = [l for l in tail if '路由(规则·参数)' in l]
    check(f'[{tag}] 走的是规则·参数那条路（数字来自用户用词）', bool(ruled),
          ruled[0][:110] if ruled else '没走规则：' + ' / '.join(l for l in tail if '路由' in l)[:150])
    llm = [l for l in tail if '路由(LLM)' in l]
    check(f'[{tag}] 大模型没来覆盖这条判断', not llm, llm[0][:110] if llm else '')
    stem = os.path.basename(src).rsplit('.', 1)[0]
    art, out_dir = newest_artifact(src, f'{stem}_clip_')
    check(f'[{tag}] 真产物存在', bool(art), art or out_dir)
    if art:
        # 剪的必须是 0-10 那一段：叫成 _clip_10-20 就说明「前10秒」又被听成了「从第10秒起」
        check(f'[{tag}] 剪的是开头 10 秒（文件名带 _clip_0-10）',
              os.path.basename(art) == f'{stem}_clip_0-10.mp4', os.path.basename(art))
    if row:
        check(f'[{tag}] history 成功且带产物', row.get('success') is True and bool(row.get('outputFiles')),
              f"toolId={row.get('toolId')} result={row.get('result')!r}")
    if art:
        d = duration(art)
        check(f'[{tag}] 产物时长在 10 秒上下（流复制会贴到关键帧）', bool(d) and 2.0 < float(d) < 12.0, f'{d}s')
    for l in tail[-6:]:
        print('    ', l[:110])


def negative_nothing_in_hand(tag, phrase):
    """小秘里什么都没有时不能硬猜：要诚实说没有可用的目标文件，且绝不产出东西。"""
    tail, rows = run_case(tag, None, phrase, timeout=60)
    row = next((r for r in rows if r.get('userCommand') == phrase), None)
    if row:
        check(f'[{tag}] 失败原因写成「没有可用的目标文件」',
              row.get('result') == '没有可用的目标文件', repr(row.get('result')))
        check(f'[{tag}] 没有产物', row.get('success') is False and not row.get('outputFiles'))
    for l in tail[-4:]:
        print('    ', l[:110])


def negative_wrong_category(tag, phrase, src):
    """手上只有 PDF 时，「截取前10秒」不能把 PDF 塞给视频工具——类别对不上就是不行。"""
    tail, rows = run_case(tag, src, phrase, timeout=90)
    row = next((r for r in rows if r.get('userCommand') == phrase), None)
    if row:
        trim = row.get('toolId') == 'file.video.trim'
        check(f'[{tag}] 视频工具没拿到 PDF',
              (not trim) or (row.get('success') is False and not row.get('outputFiles')),
              f"toolId={row.get('toolId')} success={row.get('success')} result={row.get('result')!r}")
    art, _ = newest_artifact(src, 'a_clip_')
    check(f'[{tag}] 没有从 PDF 切出视频', art is None, art or '')
    for l in tail[-4:]:
        print('    ', l[:110])


def main():
    if not os.path.exists(EXE):
        raise SystemExit('没装小秘')
    shutil.rmtree(TMP, ignore_errors=True)
    os.makedirs(TMP, exist_ok=True)

    # 素材：挑一条够长的真录屏（>=40s）当副本。LLM 把「前10秒」给成 startSec=10 还是 0 并不稳定，
    # 源片太短会让 trim 报「开始时间超出时长」——那是路由的脾气，不是这条认领路径要验的东西。
    vids = os.path.join(os.environ['USERPROFILE'], 'Videos', 'QiangAssistant')
    best, best_dur = None, 0.0
    for f in sorted(os.listdir(vids)):
        if not f.endswith('.mp4'):
            continue
        path = os.path.join(vids, f)
        d = subprocess.run(['ffprobe', '-v', 'error', '-show_entries', 'format=duration',
                            '-of', 'csv=p=0', path], capture_output=True, text=True).stdout.strip()
        try:
            dur = float(d)
        except ValueError:
            continue          # 半截文件（moov 没写完）ffprobe 直接报错
        if dur > best_dur:
            best, best_dur = path, dur
    if not best or best_dur < 40:
        raise SystemExit(f'{vids} 里没有够长的 mp4 当素材（最长 {best_dur:.1f}s）')
    plain = os.path.join(TMP, 'plain.mp4')
    src = os.path.join(TMP, 'src.mp4')
    shutil.copyfile(best, plain)
    shutil.copyfile(best, src)
    pdf = os.path.join(TMP, 'a.pdf')
    shutil.copyfile(os.path.join(REPO, 'tests', 'fixtures', 'sample.pdf'), pdf)
    print(f'素材（{os.path.basename(best)} {best_dur:.1f}s 的两份副本）\nPDF 反例素材：{pdf}')

    # 正例2 就是用户这次报的那句；正例1 是上一轮的说法，不能退化。
    positive('正例·只报动作', PLAIN, plain, '补位·执行')
    positive('正例·带指代词', ANAPHORA, src, '指代消解')
    negative_nothing_in_hand('反例·手上没文件', PLAIN)
    negative_wrong_category('反例·只有 PDF 却说要剪视频', PLAIN, pdf)

    kill()
    subprocess.Popen([EXE], env={k: v for k, v in os.environ.items()
                                 if k not in ('QIANG_DEBUG', 'QIANG_DEMO_MENU', 'QIANG_DEMO_TEXT', 'QIANG_DUMP_VF')},
                     shell=False)
    time.sleep(3.0)
    print('\n小秘已按正常环境重启')
    print('产物与截图目录：', TMP)
    print('\n' + ('ALL PASS' if not fails else 'FAILURES: ' + ', '.join(fails)))
    return 0 if not fails else 1


if __name__ == '__main__':
    sys.exit(main())
