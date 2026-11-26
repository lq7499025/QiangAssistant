#!/usr/bin/env python3
"""装机验收：语音/指令面板那条「手上没有文件」的路，说一句话能不能认领到刚交给小秘的文件。

两轮真实失败留档在 history.jsonl：
  2026-09-30T10:00:09  userCommand=截取这个视频的前10秒  result=目标类型不匹配
  2026-09-30T11:36:36  userCommand=截取前10秒          result=没有可用的目标文件
语音只回一句话，RunTextCommandAsync 拿不到目标；而 trim 的第一道门就是「有没有文件」
（VideoTrimTool.CanExecute => r.FirstFilePath() is not null），于是文件永远接不上。
第二轮那句里连「这个/它」都没有——用户认为文件已经拖给小秘了（文件名就印在菜单上），
所以认领不能再以"话里有指代词"为前提，要按工具收得下的文件类别去最近记录里找。

指令面板（快速按一下球的上半部）走的是同一句 RunTextCommandAsync(text)，所以这条路能自动跑；
拖放自动化不了，用现成的 QIANG_DEMO_MENU 后门把文件交给小秘——它和真拖放共用 ShowFileMenu，
「登记最近文件」也正是在那里，所以验的还是同一条路径。

为了不把按下时机压在 200ms 的按住阈值上（误触会真去按输入法的 ctrl+win，往用户当前窗口里塞东西），
跑之前把 settings.json 的 voiceHoldMs 临时调大，跑完原样写回。

判据全落在真东西上：history.jsonl 那一行的 result、日志里的「指代消解·执行」、
TEMP 里真多出来的 _clip_*.mp4，加截图。

用法：python tools/voice-anaphora-accept.py
"""
import ctypes, ctypes.wintypes, io, json, os, shutil, subprocess, sys, time

HERE = os.path.dirname(os.path.abspath(__file__))
UIA, BALL, SHOT = (os.path.join(HERE, n) for n in ('uia.ps1', 'ball.ps1', 'shot.ps1'))
EXE = os.path.expandvars(r'%LOCALAPPDATA%\Programs\QiangAssistant\QiangAssistant.exe')
SETTINGS = os.path.expandvars(r'%APPDATA%\QiangAssistant\settings.json')
HISTORY = os.path.expandvars(r'%APPDATA%\QiangAssistant\history.jsonl')
LOG = os.path.join(os.environ['LOCALAPPDATA'], 'QiangAssistant', 'logs',
                   'app-%s.log' % time.strftime('%Y%m%d'))
PS = ['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass']
TMP = os.path.join(os.environ['TEMP'], 'qiang-voice')
CMD = '截取这个视频的前10秒'
# 本轮新验的这条：只报动作，话里既没指代词（这个/它/刚才）也没类别词（视频）
CMD_PLAIN = '截取前10秒'
u = ctypes.windll.user32
# 上一轮的 src_clip_* 留着会让「新产物」判断假绿，这个目录是本脚本自己的临时区，整个重建
shutil.rmtree(TMP, ignore_errors=True)
os.makedirs(TMP, exist_ok=True)
fails = []


def check(name, ok, detail=''):
    print(('  OK   ' if ok else '  FAIL ') + name + (' ' + detail if detail else ''))
    if not ok:
        fails.append(name)
    return ok


def ps(*a):
    return subprocess.run(PS + list(a), capture_output=True, text=True).stdout.strip()


def log_lines(from_byte=0):
    with open(LOG, 'rb') as f:
        f.seek(from_byte)
        return f.read().decode('utf-8', errors='replace').splitlines()


def uia(action, *extra):
    return ps('-File', UIA, action, *extra)


def pid(launch_env=None):
    """确保装机的小秘在跑，返回 pid（多个取最大 = 最新那个）。"""
    p = running_pid()
    if p:
        return p
    subprocess.Popen([EXE], env=dict(os.environ, **(launch_env or {})), shell=False)
    for _ in range(40):
        time.sleep(0.5)
        p = running_pid()
        if p:
            return p
    raise SystemExit('小秘起不来')


def running_pid():
    out = ps('-Command', 'Get-Process QiangAssistant -ErrorAction SilentlyContinue | Select-Object -Expand Id')
    pids = [int(s) for s in out.split() if s.strip().isdigit()]
    return max(pids) if pids else None


def kill():
    ps('-Command', 'Get-Process QiangAssistant,qiang-agent -ErrorAction SilentlyContinue | Stop-Process -Force')
    time.sleep(2.0)


def rows(p):
    out = os.path.join(TMP, 'rows.csv')
    uia('rows', '-ProcId', str(p), '-Out', out)
    items = []
    try:
        with io.open(out, encoding='utf-8-sig') as f:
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


def move(x, y):
    for _ in range(20):
        u.SetCursorPos(int(x), int(y))
        time.sleep(0.04)
        pt = ctypes.wintypes.POINT()
        u.GetCursorPos(ctypes.byref(pt))
        if abs(pt.x - x) <= 2 and abs(pt.y - y) <= 2:
            return True
    return False


def click(x, y):
    move(x, y)
    time.sleep(0.1)
    u.mouse_event(0x0002, 0, 0, 0, ctypes.c_void_p(0))
    time.sleep(0.06)
    u.mouse_event(0x0004, 0, 0, 0, ctypes.c_void_p(0))


def press_release(x, y, hold=0.06):
    move(x, y)
    time.sleep(0.15)
    u.mouse_event(0x0002, 0, 0, 0, ctypes.c_void_p(0))
    time.sleep(hold)
    u.mouse_event(0x0004, 0, 0, 0, ctypes.c_void_p(0))


def ball_point(p, dx, dy):
    """小球 80x80 DIP；本机 1 DIP = 1 px，但仍按实际窗宽换算，缩放档位变了也不用改脚本。"""
    line = ps('-File', BALL, 'QiangAssistant').splitlines()[0]
    left, top, w, h = (int(v) for v in line.split(','))
    s = w / 80.0
    return left + dx * s, top + dy * s


def shot(tag):
    out = os.path.join(TMP, f'{tag}.png')
    ps('-File', SHOT, '-Out', out)
    return out


def history_rows():
    out = []
    if os.path.exists(HISTORY):
        with io.open(HISTORY, encoding='utf-8') as f:
            for line in f:
                if line.strip():
                    out.append(json.loads(line))
    return out


def wait_history(n_before, pred, timeout=40):
    t0 = time.time()
    while time.time() - t0 < timeout:
        rows_now = history_rows()[n_before:]
        for r in rows_now:
            if pred(r):
                return r
        time.sleep(0.5)
    return None


def open_panel_and_type(p, text):
    """快速按一下球的上半部 → 指令面板（与语音同一条 RunTextCommandAsync(text)）→ ValuePattern 写字。"""
    press_release(*ball_point(p, 30, 40))       # DIP(30,40)：上半部、不在叶片区、也不在红点上
    edit = None
    for _ in range(20):
        time.sleep(0.4)
        edits = [r for k, n, r in rows(p) if k.endswith('.Edit')]
        if len(edits) == 1:
            edit = edits[0]
            break
        if len(edits) > 1:
            raise SystemExit(f'进程里有 {len(edits)} 个输入框，分不清要给哪个写字，先关掉多余的窗')
    if not edit:
        raise SystemExit('等不到指令面板的输入框（面板没弹出？）')
    tf = os.path.join(TMP, 'cmd.txt')
    with io.open(tf, 'w', encoding='utf-8', newline='') as f:
        f.write(text)
    got = uia('settext', '-Control', 'edit', '-ProcId', str(p), '-TextFile', tf)
    if not got.startswith('set:'):
        raise SystemExit(f'写不进输入框：{got}')
    return got, edit


def submit(p):
    return uia('invoke', '-Name', 'confirm', '-ProcId', str(p))


def hand_over(p, src):
    """QIANG_DEMO_MENU 把文件交给小秘（与真拖放同一个 ShowFileMenu 入口），再把菜单收起。
    登记最近文件就发生在 ShowFileMenu 里，所以收起菜单不影响这条路径。"""
    cancels = [r for k, n, r in rows(p) if k.endswith('.Button') and n == '取消']
    if len(cancels) == 1:
        x, y, w, h = cancels[0]
        click(x + w / 2, y + h / 2)
        time.sleep(1.0)
    else:
        raise SystemExit(f'拖入菜单的「取消」不唯一（{len(cancels)} 个），没法确定点哪个')
    check('拖入菜单已收起', not [1 for k, n, r in rows(p) if k.endswith('.Button') and n == '取消'])


def positive_run(p, cmd, src, log_token):
    """先拖文件、再说一句话，必须真的切出片段。log_token 是这一轮认领该留下的日志记号。"""
    stem = os.path.splitext(os.path.basename(src))[0]
    log_mark = os.path.getsize(LOG)
    n0 = len(history_rows())
    got, edit = open_panel_and_type(p, cmd)
    print(f'  面板输入框 {edit} 写入 {got}')
    print('  提交:', submit(p))
    out_dir = os.path.join(TMP, f'{stem}_橙子')
    art = None
    t0 = time.time()
    while time.time() - t0 < 120:
        if os.path.isdir(out_dir):
            new = [f for f in os.listdir(out_dir) if f.startswith(f'{stem}_clip_') and f.endswith('.mp4')]
            if new:
                art = os.path.join(out_dir, sorted(new)[0])
                break
        time.sleep(1.0)
    tail = log_lines(log_mark)
    # 认领有两条路都算数：路由前的「指代消解/路由补位」把文件带进 filesForRouter，
    # 执行时目标本来就有；路由没接上时才落到执行侧的「指代消解·执行 / 补位·执行」。
    hit = [l for l in tail if log_token in l]
    check(f'日志里按「{log_token}」认领到了文件', bool(hit), hit[0][:90] if hit else '')
    check('真产物存在', bool(art), art or '')
    row = wait_history(n0, lambda r: r.get('userCommand') == cmd, timeout=10)
    if row and art:
        check('history 成功且带产物', row.get('success') is True and bool(row.get('outputFiles')),
              row.get('toolId'))
    elif not row:
        check('有 history 行', False)
    if art:
        probe = subprocess.run(['ffprobe', '-v', 'error', '-show_entries', 'format=duration',
                                '-of', 'csv=p=0', art], capture_output=True, text=True).stdout.strip()
        check('产物时长在 10 秒上下（流复制会贴到关键帧）',
              probe and 2.0 < float(probe) < 12.0, f'{probe}s')
    print('  日志尾部:')
    for l in tail[-6:]:
        print('   ', l[:110])
    return art


def main():
    print(f'exe={EXE}')
    if not os.path.exists(EXE):
        raise SystemExit('没装小秘')

    # 素材：拿一条真录屏的副本，别在用户的 Desktop/Videos 里留产物。
    # 挑长的（>=40s）：LLM 把「前10秒」解析成 startSec=10 还是 0 并不稳定（11:17 那次就给了 10），
    # 源片太短会让 trim 报「开始时间超出时长」，那是路由的脾气，不是这条指代路径要验的东西。
    vids_dir = os.path.join(os.environ['USERPROFILE'], 'Videos', 'QiangAssistant')
    best, best_dur = None, 0.0
    for f in sorted(os.listdir(vids_dir)):
        if not f.endswith('.mp4'):
            continue
        path = os.path.join(vids_dir, f)
        d = subprocess.run(['ffprobe', '-v', 'error', '-show_entries', 'format=duration',
                            '-of', 'csv=p=0', path], capture_output=True, text=True).stdout.strip()
        try:
            dur = float(d)
        except ValueError:
            continue          # 半截文件（moov 没写完）ffprobe 直接报错，跳过
        if dur > best_dur:
            best, best_dur = path, dur
    if not best or best_dur < 40:
        raise SystemExit(f'{vids_dir} 里没有够长的 mp4 当素材（最长 {best_dur:.1f}s）')
    src = os.path.join(TMP, 'src.mp4')
    shutil.copyfile(best, src)
    print(f'素材（{os.path.basename(best)} {best_dur:.1f}s 的副本）: {src}')

    # 把按住阈值临时调大，免得 60ms 的按下没赶上窗口期去打输入法的 ctrl+win
    raw = io.open(SETTINGS, encoding='utf-8').read()
    cfg = json.loads(raw)
    orig_hold = cfg.get('voiceHoldMs')
    cfg['voiceHoldMs'] = 4000
    with io.open(SETTINGS, 'w', encoding='utf-8', newline='') as f:
        f.write(json.dumps(cfg, ensure_ascii=False))
    print(f'voiceHoldMs {orig_hold} -> 4000（跑完写回）')

    try:
        kill()

        # ---- 反例：小秘手上什么都没有，不该硬猜，也不该说「类型不匹配」 ----
        print('\n=== 反例：没有最近文件 ===')
        p = pid()
        time.sleep(2.0)
        for phrase, tag in ((CMD, '带指代'), (CMD_PLAIN, '只报动作')):
            n0 = len(history_rows())
            got, edit = open_panel_and_type(p, phrase)
            print(f'  [{tag}] 面板输入框 {edit} 写入 {got}')
            shot(f'neg-{tag}-typed')
            print('  提交:', submit(p))
            row = wait_history(n0, lambda r: r.get('userCommand') == phrase, timeout=40)
            if row:
                check(f'[{tag}] history 记下了这条指令', True, row.get('toolId'))
                check(f'[{tag}] 失败原因写成「没有可用的目标文件」',
                      row.get('result') == '没有可用的目标文件', repr(row.get('result')))
                check(f'[{tag}] 没有产物', row.get('success') is False and not row.get('outputFiles'))
            else:
                check(f'[{tag}] 反例有 history 行', False)
        shot('neg-99-after')

        # ---- 正例 1：先把文件交给小秘（真拖放同一个入口），再说带指代词的一句话 ----
        print('\n=== 正例1：拖给过小秘，再说「这个视频」 ===')
        kill()
        p = pid({'QIANG_DEBUG': '1', 'QIANG_DEMO_MENU': src})
        time.sleep(3.0)
        hand_over(p, src)
        positive_run(p, CMD, src, '指代消解')

        # ---- 正例 2：话里没有任何指代词，也没有「视频」二字（本轮修的这条）----
        # 真实失败（2026-09-30T11:36）：拖入 数字人口播_20260920_120237.mp4（文件名就印在菜单上），
        # 说「截取前10秒」→ 路由全对（file.video.trim {startSec:0,durationSec:10}），
        # 执行时却因为话里没有指代词而回「得先知道处理哪个文件」。
        print('\n=== 正例2：拖给过小秘，只说动作「截取前10秒」 ===')
        kill()
        plain = os.path.join(TMP, 'plain.mp4')
        shutil.copyfile(best, plain)
        p = pid({'QIANG_DEBUG': '1', 'QIANG_DEMO_MENU': plain})
        time.sleep(3.0)
        hand_over(p, plain)
        positive_run(p, CMD_PLAIN, plain, '补位·执行')
        shot('pos2-03-done')
    finally:
        with io.open(SETTINGS, 'w', encoding='utf-8', newline='') as f:
            f.write(raw)
        print(f'\nvoiceHoldMs 已写回 {orig_hold}')
        kill()
        subprocess.Popen([EXE], env={k: v for k, v in os.environ.items()
                                     if k not in ('QIANG_DEBUG', 'QIANG_DEMO_MENU', 'QIANG_DUMP_VF')},
                         shell=False)
        time.sleep(3.0)
        print('小秘已按正常环境重启')

    print('\n' + ('ALL PASS' if not fails else 'FAILURES: ' + ', '.join(fails)))
    print('截图目录：', TMP)
    return 0 if not fails else 1


if __name__ == '__main__':
    sys.exit(main())
