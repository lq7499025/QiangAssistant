# 小秘助手（QiangAssistant）· 开发交接文档

> 写给下一个接手的对话/开发者。读完这一份即可继续开发，无需原会话上下文。
> 最后更新：2026-09-30 下午（路由-3，见 3.69：规则从话里读出数字时不再被大模型改判；17777 收归装机版自带 agent；build 25 装机实证 + 安装包 zip）
> **隐私说明**：本文（以及单测 fixture）里出现的微信联系人名字是**脱敏后的假名**——真机验证用的是用户登录态微信里的真实联系人，公开前统一替换。替换时保持了同音/多音结构等价（假名这组用「小乐」，乐 = le/yue 两读，晓/勒 提供同音变体），所以拼音直搜变体、模糊分数、匹配行为这些实测结论仍然成立。

---

## 0. 一分钟速览

- **是什么**：Windows 桌面「_小秘」悬浮球 AI 助手。悬浮球 = AI 入口 + 文件处理 + 语音 + 屏幕目标选择器（叶片）+ AI 浏览器 + 桌面顺序操作。
- **代码位置**：`C:\Users\Administrator\.zcode\workspace\default\QiangAssistant`
- **启动**：桌面已有「小秘助手.lnk」；或 `powershell -File scripts\dev.ps1`（拉起 agent + 悬浮球）
- **当前状态**：2026-09-30 下午 **762/762 单测通过**，装机版 = build 25（`.pack\out\QiangAssistant-Setup-0.9.0.exe` 442,960,005B，压缩包同目录 `QiangAssistant-Setup-0.9.0.zip`，SHA256 见 3.69）。文件侧已对标格式工厂：图片/视频/音频/PDF/电子书/压缩包六类拖入即出两列菜单（分类点开在右列、参数层内联、缺引擎灰显给原因），转格式**无损优先**（能换封装就 `-c copy`），输出统一落 `<原名>_小秘/`；录屏这一轮补齐了 60 帧、镜头提前 0.40 秒到位、2D/3D 运镜与倍率滑块（设置「录屏」页），红点改成纯指示灯，**3D 倾角按 FocuSee 参考片重做了一遍**（推得多近、看向哪边决定倾多少，全景段严格为 0，见 3.44）；语音输入、AI 浏览器、桌面顺序操作照常。图标与悬浮球换新美术，**八个状态各有各的动法**（听/想/执行/待确认/成功/失败/录制/静，见 3.62），设置里新增「诊断」页签——**一键在本地出一份能直接发回来的报错文档**（机型 + 组件状态 + 最近 7 天报错 + 失败任务，不写 Key、不上传）。最新一轮：查清"成功没反应"是 `finally` 那句 `SetStatus(Idle)` 零毫秒掐掉一次性动效，修在 UI 层（延后归位），并给成功加了一圈**星芒礼花**（独立点击穿透层，见 3.63）。**再最新一轮（3.68）修的是语音认目标**：把文件拖进小秘后只说「截取前10秒」（话里一个指代词都没有）现在会直接剪它——补位判据从"话里有没有指代词"换成"这个工具在声明表里收不收得下最近交给小秘的那类文件"，认领不到才回「得先知道处理哪个文件」。待用户手测：真拖放、长按说话、**3D 档观感**、抖音上传配方（见第六节「没法替你验的三件」），外加**状态动效观感**、**诊断文档够不够定位问题**、**成功那一下的礼花够不够"放了一个小烟花"**。
- **技术栈**：.NET 8 WPF（C#）+ Python FastAPI（127.0.0.1:17777）+ Playwright Chromium + RapidOCR + 智谱 LLM

---

## 1. 启动 / 构建 / 测试 速查

```powershell
# 环境（已装好，重装才需要）：.NET SDK 8.0.424、Python 3.12、FFmpeg(winget)、LibreOffice、Playwright Chromium
# 注意：PATH 里 dotnet 在旧会话可能取不到 → 脚本里有回退；bash 里手动 export PATH="$PATH:/c/Program Files/dotnet"

cd C:\Users\Administrator\.zcode\workspace\default\QiangAssistant

# 构建（必须先停掉运行中的 QiangAssistant.exe，否则 DLL 被锁）
powershell -Command "Stop-Process -Name QiangAssistant -Force -ErrorAction SilentlyContinue"
dotnet build QiangAssistant.sln -v q --nologo

# 单元测试（当前 729 个）
dotnet test tests/QiangAssistant.Tests/QiangAssistant.Tests.csproj --nologo

# 录屏装机验收（会真开右键菜单、真录三段屏、跑逐帧 PSNR，约 4 分钟；跑完自动还原 settings.json 并重开 App）
PYTHONIOENCODING=utf-8 python -u tools/rec-accept.py          # 全量：2D → lead=0 差分 → 3D 双胞胎，16 条断言
PYTHONIOENCODING=utf-8 python -u tools/rec-accept.py --single # 只按当前设置录一遍
# GUI 助手（一律走 UIA pattern，别按坐标点被挡的窗口，见坑 53）
powershell -File tools/ball.ps1 QiangAssistant               # 悬浮球/窗口外框 x,y,w,h
powershell -File tools/uia.ps1 invoke rec-stop                 # InvokePattern；别名见脚本头
powershell -File tools/uia.ps1 select 录屏 -Within settings-win # 页签：不吃前台焦点
powershell -File tools/uia.ps1 rows -Out .pack/rows.csv        # 整桌面元素导表（含空矩形）
PYTHONIOENCODING=utf-8 python -u tools/brand-accept.py --all   # 八个状态动效逐帧差分 + 拼图（--exe 指装机版就在装机版上验）
PYTHONIOENCODING=utf-8 python -u tools/diag-accept.py --installed # 真点「设置→诊断→生成」，把文档全文打出来并按章节断言
PYTHONIOENCODING=utf-8 python -u tools/success-e2e.py           # 成功礼花：走真任务（点菜单→压缩→确认），只量球外环带连续帧差 + 真产物
PYTHONIOENCODING=utf-8 python -u tools/orbit-notch.py           # 星环缺角：量珠子压窗边那两条带子的相邻帧亮度变化（--a 改前 --b 改后）
PYTHONIOENCODING=utf-8 python -u tools/meteor-accept.py --seconds 50  # 随机流星：20ms 扫该进程 220×220 特效窗 HWND，记出现/消失跨度（真等随机时钟，不走后门）

# 启动：先 Agent（127.0.0.1:17777，仅本机）
cd agent ; ./.venv/Scripts/python.exe server.py --port 17777 ; cd ..
# 再悬浮球
src\QiangAssistant.App\bin\Debug\net8.0-windows10.0.19041.0\QiangAssistant.exe
# 或一键：powershell -File scripts\dev.ps1

# CLI 工具 runner（验收自动化主要靠它）
$cli = "src\QiangAssistant.Cli\bin\Debug\net8.0-windows10.0.19041.0\QiangAssistant.Cli.exe"
$cli tools list                        # 全部 37 个工具
$cli run file.video.compress --target a.mp4 --params '{\"targetSizeMB\":50}'
$cli run vision.agent --params '{\"task\": \"打开网易云音乐播放邓紫棋的唯一\"}'
$cli record --seconds 5                # 录屏
$cli make-fixtures --out tests\fixtures
$cli set-key <apiKey>                  # DPAPI 加密保存 LLM Key
$cli edge-url                          # 读 Edge 地址栏 → AI 浏览器打开同页

# 冒烟（单元测试 + 文件工具真实执行）
powershell -File scripts\test.ps1
```

运行时数据：设置 `%APPDATA%\QiangAssistant\settings.json`（无密钥）；API Key `%APPDATA%\QiangAssistant\secrets.bin`（DPAPI）；历史 `history.jsonl`；日志 `%LOCALAPPDATA%\QiangAssistant\logs`（7 天）；诊断文档 `%LOCALAPPDATA%\QiangAssistant\diagnostics`（手动点「设置 → 诊断 → 生成」才写）；AI 浏览器 profile `%LOCALAPPDATA%\QiangAssistant\chromium-profile`。环境开关：`QIANG_DEBUG=1`（调试日志，也是两个 GUI 后门的总开关）、`QIANG_DEMO_STATE=<BallState>`（把小球打到某个状态量动效）、`QIANG_DEMO_MENU=<文件路径>`（启动即弹该文件的拖入菜单）、`QIANG_FFMPEG_PATH`（强制指定/模拟缺失）、`QIANG_API_KEY`（首次注入 Key）。

---

## 2. 架构速览（含数据流）

```
QiangAssistant.exe (WPF, PerMonitorV2, 单实例 Mutex)
  App.xaml.cs = 组合根：日志/DPAPI/设置/AgentClient/截图/输入/UIA/录屏 → ToolServices → ToolRegistry(37 工具)
  悬浮球 UI：QiangBallWindow（叶=TargetPicker、上半长按=语音、单击=面板、拖拽=文件菜单）
  TaskExecutor：指令 → [路由] → SafetyChecker(确认) → Tool 执行(进度) → 气泡 → 历史
  TargetPickerController + PickerOverlay(WS_EX_TRANSPARENT 穿透层)
  分层识别：L1 Win32 → Shell 本地路径(桌面/Explorer) → L3 DOM(仅 Playwright Chromium) → L2 UIA(FlaUI) → L4 本地OCR
  语音：VoiceController + IVoiceInputProvider（微信输入法=按住 Ctrl+Win；Win+H 备选）
  顺序操作：VisionAgentTool（OCR-first 决策 + 视觉兜底 + 防幻觉 finish 验证 + 网易云确定性流程）
       │ HTTP 127.0.0.1:17777
agent/ (FastAPI)：/llm/intent（LLM 路由，Key 走请求头 X-Api-Key）
                 /ocr/region（RapidOCR 本地）  /browser/*（Playwright，DOM 优先）
                 /doc/pdf_to_word  /vision/step(视觉单步)  /vision/ocr_step(OCR 清单决策)  /tests/*(静态)
```

**铁律（写在产品原则里，改代码别破坏）**：确定性 Tool > 系统 API > DOM > UIA > OCR/视觉 > 坐标模拟；所有转换输出新文件不覆盖，且一律经 `Core/Files/OutputPlanner.cs` 落到源文件旁的 `<原名>_小秘/` 目录（新工具别自己 `Path.Combine` 拼输出路径）；MEDIUM 以上风险必须确认；Key 只存 DPAPI；UI 层不拼 FFmpeg 命令、AI 不直接动鼠标（都经 Tool）。

关键文件地图：

| 模块 | 文件 |
|---|---|
| 统一模型/Tool/路由/安全 | `src/QiangAssistant.Core/`（Models/Tools/Router/Safety/Settings/History/Logging/Security） |
| Win32/UIA/截图/输入/分层识别 | `src/QiangAssistant.Windows/`（Native/NativeMethods.cs、UiAutomationService.cs、TargetIdentifier.cs） |
| 媒体/文档服务 + 全部工具 | `src/QiangAssistant.Tools/`（Media/FFmpegService.cs、Image/ImageService.cs、Pdf/PdfService.cs、Office/OfficeService.cs、Tools/*.cs） |
| 悬浮球与全部 UI | `src/QiangAssistant.App/UI/`、`App/Picker/TargetPickerController.cs`、`App/Voice/`、`App/Services/TaskExecutor.cs`、`App/Services/AgentClient.cs`（在 Core！） |
| Agent 服务 | `agent/server.py`、`browser_agent.py`、`llm.py`、`router.py`、`ocr.py`、`vision.py`、`docproc.py` |
| 测试/验收 | `tests/QiangAssistant.Tests/`、`tests/test-page.html`、`tools/gui.ps1`（SendInput 自动化助手）、`tools/make-shortcut.ps1` |

---

## 3. 当前状态（2026-08-30 凌晨）

### 已验证可用 ✅
- 悬浮球：拖动/吸边/位置记忆/重启恢复/右键菜单/单击面板/叶片 TargetPicker 全流程
- 文件工具（CLI 真实执行验证）：图片压缩、转 JPG/PNG/WebP、无损压缩（PNG/WebP 像素不变，JPG 诚实拒绝）、批量重命名（产品图_001）、视频压缩（目标体积码率估算）、提取音频（无音轨有友好提示）、解压 ZIP、Word→PDF（LibreOffice）、PDF→长图（分块）、PDF 拆分、录屏（可播放 MP4）
- Target Picker：Win32/DOM/UIA 三层 + OCR 兜底；AI 浏览器内图片（含 `<area>` 热区映射回 IMG）、视频元素识别与下载（真实落盘）
- 浏览器：open/click(DOM)/input/extract/find_images/download_image/download_resource、Edge 地址栏读取 → 「用 AI 浏览器打开此页」桥接
- 语音：微信输入法「按住 Ctrl+Win」方案已接（长按小秘上半部 350ms 触发，采集窗 Win32 强制前台）；用户实测语音文字已能进路由
- 顺序操作（vision.agent）：记事本任务完整成功（点图标→启动→输入文字）；网易云确定性流程已通到「搜索完成」（歌名提取正确）
- 防幻觉：finish 需屏幕 OCR 关键词验证；open_app 有进程确认
- 61→67 单元测试（路由/文件类型/TargetContext/风险/文件名/重命名/注册表/FFmpeg 参数/设置/历史/日志打码/无损压缩/复合路由）

### 已知问题与待办（按优先级）

### 3.5 视觉 Agent 性能重构（2026-08-30 下午，针对「复合任务慢」的专项优化）

**改造前**：复合任务 → vision.agent 逐步循环（观察→LLM→动 1 步→固定等 1.8s→再来），LLM 调用 6~8 次、白等 18s+。
**改造后**：三级递进 —— ① 确定性 App 捷径（网易云/QQ音乐，不变）→ ② **Planner**：一次观察+一次规划，确定性动作本地连跑 → ③ 观察循环（**动作批**：一次决策执行 2~5 个动作；**条件等待**：帧差检测画面稳定，替代固定 1.8s）。

| 改动 | 位置 |
|---|---|
| Planner（一次规划整段计划，`observe` 占位处回到观察循环） | `agent/vision.py plan_step` + `server.py /vision/plan` + `VisionAgentTool.TryRunPlanAsync` |
| 动作批（决策器一次输出 2~5 个动作） | `vision.py ocr_step`（`actions` 数组）+ `VisionAgentTool.ExtractActions` |
| 条件等待（`WaitUiSettleAsync`：轮询截图帧差，变化后安静即继续；`FrameDiff` 96x54 采样平均通道差） | `VisionAgentTool.cs` |
| ROI OCR（前台窗口矩形优先，OCR 更快更准；顺带修复多显示器 OCR 坐标缺 offset 的隐患） | `VisionAgentTool.GetOcrRegion / ObserveOnce` |
| click_text 动作（Planner 按 OCR 文字定位点击，无需坐标） | `VisionAgentTool.FindTextTarget` |
| stuck/重复拦截：同坐标点击需「画面无变化 或 8 条内重复≥3 次」才拒；type/hotkey/open_url 8 条窗口内同内容≥3 次拦截 | `CountRecentRepeats / CountRecentClicksAt` |
| 无进展快速失败（8 条内被拒≥4 → 立即止损，不再跑满 14 轮） | `VisionAgentTool.ExecuteAsync` 主循环 |
| open_app 强制前台（AttachThreadInput）+ 前台校验（焦点被占会反馈决策器） | `VisionAgentTool.ForceForeground / WaitForProcessWindowAsync` |
| LaunchAppTool 中文别名表（记事本/计算器/画图/任务管理器/word/excel/ppt…） | `WindowsTools.cs`（此前「记事本」根本启动不了） |

**顺手修掉的隐藏 bug**：`SetForegroundWindowNative` P/Invoke 缺 `EntryPoint="SetForegroundWindow"`——原网易云捷径里「激活窗口」从未生效过（异常被 catch 吞掉）。

**第二批修复（2026-08-30 下午，用户实测反馈）**：
1. **「打开微信/豆包」弹出卸载确认框**——根因在文件系统层：开始菜单同时存在 `微信.lnk` 与 `卸载微信.lnk`（豆包/网易云同理），`FindStartMenuShortcut` 用 Contains+FirstOrDefault 命中了卸载器。已修：过滤「卸载/uninstall/帮助/官网」类 lnk + 精确匹配 > 前缀 > 包含、名字短者胜（`WindowsTools.FindStartMenuShortcut`）。实测「打开豆包」已启动 Doubao 本体。
2. **网易云捷径从「未找到条目」到「假阳性已播放」再到真修通**——逐层问题：
   - 关键词整段匹配 vs OCR 空格分隔 → 按虚词（的/了/一首…）拆段一并匹配；
   - **验证假阳性**（用户抓到：报「已在播放条上」实际没播）——全屏 OCR 被搜索框残留词欺骗 + 定位点到综合页首屏的视频/歌单卡片。修：定位只在网易云窗口矩形内、排除顶部 150px 搜索区、排除「歌单/专辑/MV…」分类卡片；验证改**三重**：SMTC 媒体会话（只作确认不作否决——网易云默认不同步、信息滞后，曾把「正在播」误判成失败）→ 底部播放条关键词（歌加载对了；搜索框残词在顶部污染不到底部条）→ **声卡音频峰值**（WASAPI `IAudioMeterInformation` COM interop，`Tools/Media/AudioPeak.cs`，峰值>0 = 物理上真在出声）。「歌名对 + 声卡在响」才算成功；
   - Ctrl+F 快捷键在网易云无效（Qt 应用不响应，输入整段丢失）→ OCR 找搜索框占位「搜索」直接点击，占位小字漏识别时按窗口几何点击（顶部中央约 38% 宽处），输入前 Ctrl+A+Delete 清空残留词，输入后验证搜索词出现、丢失才 Ctrl+F 重试；
   - **「播放全部」快车道**：搜完直接点综合页单曲分区的「播放」（全部）按钮（单曲列表第一首即最佳匹配），避开首屏视频卡片；
   - 实测：`打开网易云音乐播放邓紫棋的唯一` **17.6s 真实播放成功**（验证证据：声卡峰值 0.38）。
3. **TFM 升级**：4 个 C# 项目改为 `net8.0-windows10.0.19041.0`（解锁 WinRT/SMTC）。**注意 CLI/App 输出目录已变为 `bin/Debug/net8.0-windows10.0.19041.0/`**，旧 `net8.0-windows/` 目录下是过期副本，跑 CLI 冒烟务必用新路径。
4. **建议用户**：在网易云右上角提示条点「去设置」开启「播放信息同步到系统菜单栏」（SMTC）——开启后验证走 SMTC 快路径，更快更稳。

**第三批修复（2026-08-30 傍晚，语音要点两遍）**：
- **根因是时序颠倒**：`VoiceCaptureWindow.FocusInput` 内部用 `Dispatcher.BeginInvoke` 异步排队，而 `BeginListening` 的 `Thread.Sleep(250)` 阻塞 UI 线程 → 排队的「抢前台+聚焦」回调根本没执行，`HoldHotkey(Ctrl+Win)` 先发给了旧窗口，微信输入法没挂上焦点 → 第一次永远无效、第二次才成功。
- 修：FocusInput 改同步执行；Trigger 前轮询确认 `IsForeground`（最多 600ms，未就位记警告）；`InputService.HoldHotkey/ReleaseHotkey` 键间加 60ms 间隔（拟人化按住，瞬时同时注入的组合键可能被输入法当误触）。改动：`VoiceController.cs / VoiceController(VoiceCaptureWindow).cs / InputService.cs`。待用户实测：长按小秘上半部一次即应触发微信输入法语音，松开上屏并执行。

**第四批新增（2026-08-30 晚，「AI 管家」能力，全部实测通过）**：
| 工具 | 一句话示例 | 实测 |
|---|---|---|
| `clip.ask` 剪贴板 AI | 「把我刚复制的润色/翻译/总结」 | 4.3s，结果自动写回剪贴板可直接粘贴 |
| `screen.ask` 屏幕问答 | 「这个报错什么意思」「下一步点哪里」 | 2.4s，截前台窗口→glm-4v-flash 回答 |
| `sys.volume` 音量 | 「声音小一点」「音量调到 30%」「静音」 | 媒体音量键（每键 2%），零 LLM 秒级 |
| `sys.media` 媒体控制 | 「下一首」「暂停音乐」 | 系统媒体键，播放器通用 |
| `file.find_large` 找大文件 | 「找出最大的 20 个文件」 | 已修 junction 循环链接去重（跳过 ReparsePoint），只查看不删除 |
| RecentContext 指代消解 | 「把刚才那个视频再压一下」 | `Core/Recent/RecentContextStore.cs`，TaskExecutor 成功任务登记源+输出文件，指令含「它/刚才/那个文件」时按类别匹配最近文件 |

- 新端点：`/llm/chat`（通用对话）、`/vision/ask`（截图问答）；ParamAliases 补 instruction/question/action/limit/dir。
- 路由新规则在 `TaskRouter.ParseAssistantCommand`；注意「动作类指令（打开/点击…）」优先于屏幕问答，防误判（有单测锁定）。
- 路由测试 75→90；工具 37→42。Tools 项目开了 `UseWPF`（剪贴板需要 STA 线程读取，见 `ClipboardAiTool`），WindowsDesktop SDK 会把 System.IO 移出隐式 using——csproj 已显式 `<Using Include="System.IO" />` 加回。
- 未做（有意）：微信/QQ 自动发送（产品原则禁止）、演示录制生成 Skill（下阶段）、音量百分比精确设置（媒体键近似 2% 步进）。

**第五批新增（2026-08-30 晚，视频剪辑三件套，全部实测通过）**：
| 工具 | 一句话示例 | FFmpeg 方案 | 实测 |
|---|---|---|---|
| `file.video.trim` 截取 | 「截取前 15 秒」「从 10 秒到 30 秒」「去掉前 5 秒」 | 快路径 `-ss` 前置 seek + `-c copy`（秒级无损，终点关键帧对齐误差<2s）；`accurate=true` 重编码帧级精确 | 10s 测试视频：前 5s→5.0s、3-7s→4.0s ✓ |
| `file.video.denoise` 降噪 | 「帮我降噪」「消除背景噪声」 | `afftdn=nf=-25` FFT 降噪，视频流 copy 不重编码 | 时长不变 ✓ |
| `file.video.volume` 音量/响度 | 「视频声音太小了」「响度标准化」 | `volume=+8dB` 增益 / `loudnorm`（EBU R128 -16 LUFS），视频流 copy | 两种模式 ✓ |

- 路由在 `TaskRouter.ParseWithFile`（带文件时优先于 `sys.volume`——「声音小一点」拖了视频就是改文件，没拖就是调系统音量）；参数 startSec/durationSec/endSec/gainDb/accurate，`AgentClient.ParamAliases` 已补（start/duration/end/db/精确 等别名）。
- **坑**：`ToolRequest.GetParam<double?>` 因 `Convert.ChangeType` 不支持 Nullable 永远返回 null——视频工具里用局部 `GetDouble` 解析；「把音量加大」这种动词后置说法要单独覆盖（有单测）。
- 测试 90→98（路由+工具数）；**拖拽路径**：文件拖到小秘 → 弹出菜单。
- **第六批修复（拖拽链路）**：拖放本身通（AllowDrop+OnDrop），但断在菜单——`FileTypes.MenuActions` 没有新工具、也没有指令入口。已修：
  - 视频菜单加「截取片段…（在下方输入）／降噪／加大音量」；
  - `FileActionWindow` 顶部加**「对它说一句话」输入框**（回车=完整指令管线 RunTextCommandAsync 带文件目标，支持一切指令含 LLM 路由）；「截取片段」按钮点击后自动预填「截取前 」到输入框，用户补时间回车即可；
  - **两个 WPF 前台坑**：① 菜单窗口不能加 `WS_EX_NOACTIVATE`（输入框打不了字）；② 拖放释放后前台是资源管理器，普通 `Activate()` 被前台锁拒绝 → 必须用 AttachThreadInput 强制抢前台（与语音采集窗同一方案，`FileActionWindow.Loaded`）；
  - `OnDrop` 时登记 `RecentContextStore`——拖完再长按小秘说「把这个视频截取前15秒」（含指代词）也能接上文件。

**第七批新增（2026-08-30 深夜，视频工具箱全量扩展 + 复合处理 + 转文字，全部实测）**：
| 能力 | 工具 | 说明 |
|---|---|---|
| 旋转/镜像 | `file.video.rotate` | 「旋转90度」「水平镜像」→ transpose/hflip，mode=cw90/ccw90/180/hflip/vflip |
| 转格式扩展 | `file.video.convert` | 新增 AVI（mpeg4+mp3 最兼容）/FLV（aac 44.1k）/TS（mpegts）；WebM 的 VP9 加 deadline/cpu-used 提速 |
| 压缩增强 | `file.video.compress` | 加 `scaleHeight`（720p…）与 `fps` 参数（分辨率/帧率可与目标体积/CRF 组合） |
| 截取时间格式 | `file.video.trim` | 「截取 00:30 到 01:15」→ `ParseTimeSeconds` 统一转秒；新增 `trimEndSec`（「去掉最后10秒」） |
| **复合处理** | `file.video.process` | 「降噪然后加大音量再压缩到100M」→ `TaskRouter.ParseVideoOps` 拆 ops → **一条 FFmpeg 命令**（音频滤镜链 afftdn,volume 串联+码率重编码），每条流按需编解码。实测 0.6s 完成 3 合 1 |
| 视频拼接 | `file.video.concat` | concat demuxer+copy（秒级无损）→ 失败自动回退 concat filter 重编码 → 再失败按无声处理 |
| ~~**视频转文字**~~ | ~~`file.video.transcribe`~~ | 提取 16k wav → Agent `/video/transcribe`（faster-whisper small int8 **本地**，语音不出机）→ 带时间戳 TXT。**2026-09-24 已整体下线**，原因与恢复代价见 §7 第 8 条 |

- **既有 bug 修复**：文件菜单「转 MP4」按钮 toolId=`file.video.convert.mp4` 但注册表 Id 是 `file.video.convert` → 点击抛「未注册的工具」（拖拽菜单从未测过的又一佐证）。`FileActionWindow.Execute` 已做 Id→format 参数转换。
- 坑：`UseWPF` 后需显式 `using System.Text`（StringBuilder）；测试 stub 是嵌套私有类时跨测试类不可见。
- 路由测试 98→109（复合解析/时间格式/旋转/转文字/格式扩展均有单测锁定）；工具 45→49。
- Whisper 模型缓存于 `%USERPROFILE%\.cache\huggingface`；`FileTypes.MenuActions` 视频多文件菜单加「拼接成一个视频/批量压缩/批量转文字」。

**第八批（2026-08-30 深夜，拖拽菜单全量展示）**：
- `FileTypes.MenuActions` 签名改为三元组 `(ToolId, Label, Params)`：Params 可含 `__prefill`（点击后预填指令输入框，用于需要用户补参数的操作，如「截取片段…」→预填「截取前 」）或直接透传工具参数（旋转的 mode、响度标准化的 normalize）——**每个类别能做到的操作全部列出**：
  - 视频（17 项）：截取片段/去掉片尾（预填）、旋转90°/水平镜像/旋转翻转…（一键+预填）、降噪、加大音量、响度标准化、缩放到720p、压缩、压缩到指定大小…（预填）、转文字、转 MP4/MKV/WebM/AVI、提取音频
  - 图片：压缩/指定质量压缩…（预填）/无损/转三格式/重命名；PDF/Word 加「打开文件」；多视频：拼接/批量压缩/批量转文字
- `FileActionWindow`：按钮区加 ScrollViewer（MaxHeight 430，选项多不撑爆屏幕）；预填机制；Execute 支持 extra 参数合并。
- `VideoCompressTool`/`VideoTranscribeTool` 批量化（此前多文件只处理第一个）；`VideoProcessTool` 的 ops 兼容字符串/JsonElement 双形态（路由传后者、菜单传前者）。
- 坑：bash heredoc 里 `\\n` 会被吃成真实换行写坏 C# 字符串（再次踩，长补丁一律 Write/Edit 工具，交接文档第 4 节第 1 条是真理）；测试 stub 嵌套私有类跨测试类不可见。
- 测试 109→111（FileMenuTests 锁定菜单完整性）。

**实测结论（诚实记录）**：Planner 正常出计划（3 步：open_app→type→finish）、open_app 成功、快速失败止损生效（55s 止损，原来 2m17s 空转）。**但「打字进应用」在共享桌面场景不可靠**：测试时用户正在操作电脑，ForceForeground 被真实用户的焦点抢占，SendInput 文字落进了浏览器地址栏。CLI 盲测已按环境干扰原则停止——**待用户空闲时自测**：「打开记事本输入你好」（应 5~10s 完成）与「打开微信搜索联系人打开聊天」。后续方向：AppSkill 化（把网易云捷径推广成通用应用技能库）、按任务类型的 Verifier（如播放类用 Windows Media Session 验证代替 OCR 关键词）。

1. **顺序操作决策质量受限于免费模型**：glm-4-flash 决策器在复杂 UI 上会乱选编号。出路：设置→AI 模型→模型换成更强的（用户 key 余额不足，需充值）。**「视觉独立端点 + 独立 Key」那两个配置项已于 2026-09-27 删掉**（见 3.42）——视觉模型现在固定走主模型的 Base URL 和 Key，只想留一个模型名 `VisionModel`；接 UI-TARS 这类独立端点的路线随之不再可用，除非把那两个字段加回来。
2. **网易云确定性流程最后一步待用户实测**：启动→Ctrl+F→输入→回车已验证；OCR 定位搜索结果条目→双击的最终确认因共享桌面环境被打断，代码已就绪。
3. **语音焦点修复待用户实测**（需真实麦克风+微信输入法环境）：采集窗已用 AttachThreadInput 强制前台。
4. GUI 拖文件到小秘的菜单交互未自动化验证（见下「环境干扰」），Drop→菜单→执行代码链路就绪。
5. blob:/加密视频：`browser.download_resource` 对流媒体会失败，目前报 HTTP/下载错误——可加专门提示「流媒体建议用录屏」。
6. 多显示器混合 DPI 是近似换算；Win11 新版记事本（WinUI3）UIA 只有窗口级+ValuePattern 可用。
7. LLM 路由的参数名归一化表在 `AgentClient.NormalizeParams`（别名→targetSizeMB/file/files/pattern/quality/url/text/selector/combo/app/contact/query/…），新工具参数要同步补别名。**注意 name→app 别名与 file.find_folder 的冲突已用「app 也作为名称来源兜底」消化。**
8. **环境干扰（重要）**：这台机器上用户另开了一个 AI 会话（Codex/橙光Lab，也在做桌面自动化）。GUI 测试会互相抢前台——自动化验证尽量用 CLI/curl；截图验证用 `$cli run win.screenshot` 后 Read 图片；鼠标键盘操作用 `tools/gui.ps1`（SendInput）。**不要长时间盲操作桌面，会干扰用户真实工作**。

### 3.9 第九批（2026-09-05，桌面 Agent 能力升级）

> 本批完整设计与机制说明见 **docs/architecture/desktop-agent-architecture.md**（22 节）；审计基线见 docs/audit-2026-09-05.md。

**新增（全部编译通过 + 自动化测试通过；真实桌面链路见下方人工冒烟清单）**：
| 模块 | 工具 | 说明 |
|---|---|---|
| 应用管理 | app.list / app.find / app.launch / app.activate / app.focus / app.window_state / app.close | `Core/Apps`（AppCatalog 12 应用，进程+标题+类名综合识别）+ `Windows/AppManagement`（WindowManager/ApplicationResolver）。托盘态兜底（微信 4.x 缩托盘返回 hwnd=0 实例并自动唤出）；标题关键字不抢其他应用窗口（修过 WPS 误命中 Chrome 标签页的真实 bug）；结构化错误 APP_NOT_FOUND/AMBIGUOUS/… |
| 通用 UIA | ui.inspect / ui.find / ui.click / ui.type / ui.select / ui.scroll / ui.hotkey / ui.wait / ui.verify | `IUiQueryAutomation`（独立接口不破坏旧 IUiAutomation）；条件查询有界遍历；**多候选 AMBIGUOUS 停止**；操作前抢前台；ui.wait 可取消超时 |
| 文件检索 | file.verify_path / file.find_folder / file.search | Everything(es.exe) 优先 + 托管回退（有界 20 万项/20s，可取消）；AllowedSearchRoots 白名单；多候选不猜；返回 backend/query/result_count/duration/warnings |
| 浏览器快照 | browser.snapshot / browser.find / browser.click_ref / browser.fill_ref / browser.scroll / browser.verify | `agent/browser_agent.py` 新 5 端点：ref 90s 有效 + URL 跳转校验（REF_EXPIRED/PAGE_CHANGED 必须重新快照）+ 密码/token 元素剔除 + iframe + 部分失败；C# 侧二次校验有效期（可单测） |
| 网易云 Skill | netmusic.search / netmusic.play / netmusic.pause / netmusic.next / netmusic.verify_playing | 配方抽成 `NeteaseFlow`（vision.agent 委托同一实现，含「播放全部」快车道与三重播放验证）；**唯一强候选才自动播，否则返回候选**（LOW 不弹确认） |
| WPS Skill | wps.new_word / wps.open_document / wps.insert_text / wps.save_document / wps.export_pdf / wps.verify_document | Word COM 优先回退 KWPS；进程内会话；**覆盖拒绝在 COM 启动前**（OVERWRITE_REFUSED 可无 COM 单测）；写后读回验证；内容不落日志；无宏 |
| 微信 Skill | wechat.find_contact / wechat.open_chat / wechat.prepare_message / wechat.preview_message / wechat.send_message / wechat.verify_message_sent | 登录墙/验证码检测（NEEDS_ATTENTION 暂停）；候选不唯一必须停；send_message=**HIGH**：确认气泡展示完整消息 + `SentMessageGuard` 幂等（同内容 120s 拒绝，只存哈希）+ 发送后聊天记录验证，未验证通过不自动重发 |
| 抖音只读 | douyin.open / douyin.search / douyin.play / douyin.verify_playing | 走浏览器 snapshot/ref；douyin.play 必须带候选 ref（**不默认播第一个**）+ video_playing 验证；**发布/删除/点赞/关注类工具不存在**（单测锁定 + SafetyChecker 防御性 CRITICAL） |
| OpenCLI | opencli.status | 只读探测客户端（默认关；白名单 get_url/read_page/list_tabs/screenshot；ArgumentList；不猜命令格式；Apache-2.0 已注明）；未安装不影响任何功能 |
| 状态机 | TaskStateStore | 11 态流转记录接入 TaskExecutor（Received/WaitingConfirmation/Executing/Completed/Failed/Cancelled…） |

**路由/安全接线**：TaskRouter 新增 `ParseAgentCommand`（网易云→netmusic.play 先于 vision.agent；微信发消息→wechat.send_message（红包/转账类词一律不接）；找文件夹/文件→file.search/find_folder（避开 find_large 的「最大的N个」）；新建 word→wps.new_word；打开抖音/抖音搜索；打开X→AppCatalog 命中走 app.launch）；BuildSay 补新工具；AgentClient.ParamAliases 扩充（contact/query/keyword/timeout 等，注意 name→app 别名与 find_folder 的冲突处理）；SafetyChecker 抖音发布类防御。
**组合根**：App 与 CLI 的 ToolServices 注入 WindowManager / ApplicationResolver / UiQuery / SearchBackends。
**测试**：139→**178**（+39：应用识别/托盘/未运行/窗口枚举/搜索命中/通配/取消/回退/白名单/路径/多候选/快照有效期/查找/网易云候选/幂等/微信 HIGH/WPS 覆盖/OpenCLI/状态机/UiQuery/路由新规则/抖音防御/发布类不存在）。

**人工冒烟清单（2026-09-05 续跑后状态：①②③⑤已真实验证 ✅，④⑥待用户）**：
1. ✅ ~~网易云搜索~~ **已真实验证**（search-only，未播放）：`netmusic.search 邓紫棋 唯一` → 启动→搜索框→输入→回车→OCR 候选「唯一(cover:邓紫棋)」强命中。**播放动作**（netmusic.play）仍待用户确认时机后自测。
2. ✅ ~~WPS COM~~ **已真实验证**：`wps.new_word`（KWPS.Application）新建文档+写入 14 字符+SaveAs 落盘 10231 字节，docx XML 内容读回验证一致。insert/export 跨 CLI 进程受会话限制（App 常驻无此问题），待 App 模式补测。
3. 微信全链路待用户陪测（涉及真实发送，属 HIGH 风险，不由自动化代测）。
4. ✅ ~~浏览器 snapshot/ref~~ **已真实验证**（本地测试页）：snapshot 8 元素带 ref；fill_ref 写入+快照回读 value 一致；click_ref 点击生效（页面日志出现「下载按钮被点击」）；verify 正例通过/反例正确失败；**页面跳转后旧 ref 正确报 PAGE_CHANGED**。真实外网页面待用户日常使用检验。
5. 抖音端到端待真实页面（snapshot/ref 机制本身已由 4 验证）。
6. 安装 Everything 后 `找 合同 文件夹` 走 es.exe 秒回。

**本轮冒烟修复的 3 个真实 bug**：
1. `browser_agent.py` XPath 构造在祖先带 id 时产生非法 `///` 前缀 → click_ref/fill_ref 全挂（快照照常）。已修：首段以 `//` 开头不再补 `/`。
2. C# 读 Agent 返回的 JSON 布尔：装箱 `JsonElement` 对 `is true` 永远 false → verify 通过被判失败。已修：`Json.IsTrue` 统一判真（BrowserVerifyTool/DouyinPlayTool/DouyinVerifyTool 三处）。
3. WPS `SaveAs2` 调度偶发 0x8001010A（服务忙）→ 新增 `ComRetry`（忙时重试）+ SaveAs 回退（`WordComSession.SaveDocument`）。

### 3.10 播放幻觉治理（2026-09-05 晚，用户截图实测反馈）

用户实测「播放邓紫棋的唯一」出现三类幻觉：整句任务被打进搜索框；没播却说播了（finish 验证被搜索框回声自证）；搜到 cover 翻唱当成本尊。三个根因三个修复：

| 根因（截图证据） | 修复 |
|---|---|
| **路由被 LLM 覆盖**：指令「播放邓紫棋的唯一」没点名网易云 → 旧规则落到 vision.agent；即使规则命中 netmusic.play 也会被 LLM 路由改判（执行轨迹显示走了 Planner） | ① TaskRouter 新增「播放X/放一首X」默认规则（泛称「音乐/歌曲」与抖音/视频语境除外）→ netmusic.play；② TaskExecutor 新增 `IsDeterministicSkill`：规则命中 netmusic./wechat./douyin./wps./file.search/file.find_folder/app.launch 一律**不被 LLM 重判** |
| **finish 验证自证**：搜索框里是任务原文「…播放邓紫棋的唯一」，全屏 OCR 扫到关键词 → 「验证：屏幕出现『播放邓紫棋的唯一』」，实际底部播放条是别的歌 | `VisionAgentTool.CheckFinishEvidence` 改为只 OCR **前台窗口底部 65%**（搜索框/地址栏在顶部，回声污染不到）；配合 netmusic 流程本就有的「底部播放条+声卡峰值」物理验证 |
| **歌手-歌名语义缺失**：整段当搜索词；「唯一(cover:邓紫棋)」「稻香(原唱：周杰伦)」因文字含歌手名被当强命中 | `NeteaseFlow.ParseSongQuery`：「邓紫棋的唯一」→ 搜索词「**唯一 邓紫棋**」+ 歌名/歌手关键词分离；`FindCandidates` 把 cover/原唱/翻唱括号段剔除后再判歌手命中；**纵向行合并**（网易云把歌名和「歌手-专辑」排成上下两行 OCR，12~42px 纵相邻行合并成同一候选，稻香 周杰伦 真实冒烟验证）；唯一「歌名+歌手全命中」才自动播，否则列候选让用户选 |

**真实验证**：`netmusic.search 播放周杰伦的稻香` → 搜索框为「稻香 周杰伦」（非整句）→ 合并出「歌名+歌手全命中」唯一强候选。测试 178→**183**。

### 3.11 播放幻觉治理·第二轮（2026-09-06，用户实测「搜索完不点击」）

用户实测：搜索词已正确（「唯一 邓紫棋」）但不点击播放。三个新根因三个修复：

| 根因 | 修复 |
|---|---|
| **跨列误合并**：综合页双列布局，右列「唯一(cover:邓紫棋)」纵向合并时吸到左列下方 25px 的「G.E.M.邓紫棋」→ 出现两个假强候选 → 误判 AMBIGUOUS 停下来不播放 | 合并的 x 邻接收紧为 `min(窗口宽 25%, 300px)`（原半屏宽），右列标题与左列歌手行相距 ~460px 被正确拒绝（有双列布局回归测试） |
| **短歌名 OCR 漏识别**：抓真实屏幕 OCR 发现左列标题「唯一」两个字 RapidOCR 根本没输出 → 精确候选路径无从合并 | `netmusic.play` 主路径改为**「播放全部」快车道**（点单曲分区「播放」按钮，第一首即网易云相关性最佳匹配——原配方验证过 17.6s 的路径），点击后三重验证，未通过才回退精确候选。快车道识别抽成 `IsPlayAllButton`（可单测） |
| **托盘/前台丢失盲跑**：网易云缩托盘时窗口起不来，旧代码对着错误窗口区域 OCR/打字照跑不误 | `EnsureAppAsync` 重写：拉起后轮询等**真实主窗口**（≤12s）→ `ForceForeground` 三级策略（AttachThreadInput → TOPMOST 切换 → SwitchToThisWindow，先还原最小化）→ 前台确认 3 次重试 → **仍失败则带 WINDOW_NOT_FOUND 结构化错误提前止损**，绝不盲跑 |

**真实验证（CLI 端到端）**：`netmusic.play 播放邓紫棋的唯一` → 激活并确认前台 → 搜索「唯一 邓紫棋」→ 点「播放」全部 → **底部播放条显示「唯一」且声卡峰值 0.38（真实出声）** ✅。测试 183→**184**。

### 3.12 微信发消息·错别字与模糊音（2026-09-06，用户新需求）

用户要求：「打开微信给某某联系人发消息」要能执行，且容忍**错别字与模糊音**（语音输入同音字是主要错误源）。实现（全部编译+自动化测试通过）：

| 模块 | 内容 |
|---|---|
| **PinyinHelper**（Core/Matching） | 汉字→拼音，基于 Windows IME 反查（imm32.ImmGetConversionList），**零第三方依赖**；无中文 IME 自动退化（Available=false）。带缓存，多音字取首读音 |
| **ContactFuzzyMatcher**（Core/Matching） | 评分：全等 1.0 > 备注包含 > 逐字拼音全同 0.95（同音错别字，语音输入典型错误）> **模糊音归并** 0.85（zh/z、ch/c、sh/s、h/f、l/n、iang/ian、uang/uan、ang/an、eng/en、ing/in）> 拼音编辑距离 > 原文编辑距离。`IsUniquePick`：top≥0.75 且领先第二名 ≥0.15 才允许自动操作 |
| **候选收集改造** | **不再按「包含子串」过滤**——微信自己的搜索按拼音匹配同音错字，把结果面板条目**全量读回**（UIA Inspect 优先、OCR 左栏兜底）再模糊排序；候选带 score/exact/source |
| **ResolveContact** | 精确同名唯一→直接用；模糊唯一领先→选用并标 `note=fuzzy`；分数咬住/同名多个→AMBIGUOUS 列候选，**绝不猜** |
| **发送安全（两段确认）** | `send_message`：精确同名 → 确认气泡后发送（原有流程）；**模糊匹配 → 只输入草稿并停下**（NEEDS_CONFIRM），要求用户说「确认发送给XX」（resolved 名）才真正发送——防止确认时看到的名字和实际发送对象不一致。第二段命令也支持「确认发送」（草稿直发当前聊天） |
| **路由** | 正序（给X发消息+内容/告诉X：内容/告诉X内容无分隔启发式）、倒序（发消息给X：内容）、无内容→先找联系人、剥「联系人/好友」后缀、`确认发送给X` 第二段确认。修掉旧懒惰正则两个缺陷：名字被截成单字；内容吞掉「发消息」三个字 |
| **应用识别加固** | 微信 4.x 窗口类名实测 `Qt51514QWindowIcon`（Qt 版本相关，写死必失效）→ 进程命中后「类名命中 **或** 标题关键字命中」即接受；托盘态 `Launch` 改为**从运行中进程反查 exe 路径**（`QueryProcessPath`）唤出，再退回开始菜单 lnk |
| **登录墙检测** | UIA AutomationId 含 `login`（微信 4.x 登录窗 `login_layout_`）+ OCR 关键词双路 → NEEDS_ATTENTION，不代填账密 |

**测试**：184→**204**（+20：模糊音归并/评分/唯一性/ResolveContact 四态/路由七句式+涉及钱不接）。

### 3.13 拼音直搜（2026-09-06，用户方案采纳）

用户拍板：**直接用拼音字母搜微信**——微信搜索按拼音匹配，搜「xiaole」不管联系人是小乐/晓乐/小勒都能中，错别字/模糊音在搜索层直接消失。落地：

| 项 | 内容 |
|---|---|
| **搜索变体序列** | `BuildSearchAttempts`：① **全拼字母优先**（多音字出多版：乐=le/yue → xiaole/xiaoyue 都搜）；② 原词兜底；③ 前两字。每轮之间全量读候选+模糊排序，命中即停 |
| **拼音数据源三级链** | `PinyinHelper`：① 注入表（单测确定性）；② Windows IME 反查（imm32，**MS 拼音在非交互线程反查常返回空**——布局枚举/消息窗口/顶层窗口都试过，保留尽力而为）；③ **Agent `/pinyin/table` 全量拼音表**（pypinyin 可选依赖，BMP 2 万字一次拉全缓存，`requirements.txt` 已加）。全不可用 → 编辑距离退化 |
| **组合根** | App 与 CLI 均注入 `PinyinHelper.TableProvider`（Agent 不在线/pypinyin 缺失自动降级，不影响其他功能） |
| **安全不变** | 模糊匹配到的人**不直接发送**：输入草稿 → 用户说「确认发送给XX」→ 才发送（两段确认） |

**测试**：204→**211**（拼音反查诊断/多音字全读音/小乐同音变体/多音任一读音/搜索变体序列/多音变体/纯字母直搜，用注入表确定性运行）。
**待用户实测**：登录微信后说「打开微信给小乐发消息…」（含故意错字/说拼音字母两种方式）。

### 3.14 微信链路真机修复（2026-09-06 午后，用户实测截图反馈）

用户实测暴露：微信登录后 3 轮搜索全部「读到 0 个条目」；幂等守卫误拦失败后的重试；疑虑 WPS 弹窗。定位与修复：

| 根因 | 修复 |
|---|---|
| **激活不可靠**：WindowManager.Activate 只有 AttachThreadInput 一招，后台进程常抢不到前台 → Ctrl+F/打字全打进别的窗口、OCR 对着错误区域 | Activate 升级三级策略（AttachThreadInput → TOPMOST 切换 → SwitchToThisWindow，先还原最小化），与 NeteaseFlow 同款 |
| **微信 4.x Qt 的 UIA 暴露极不稳定**（登录后主窗口 Inspect 常读 0 节点），旧逻辑「UIA 有结果就不跑 OCR」→ 面板候选全靠 OCR 却被跳过 | SearchContactsAsync 改为 **UIA 与 OCR 恒定并行**合并去重 |
| **多窗口选错**：主窗+残留登录窗并存时 FirstOrDefault 可能选中登录窗 | `AppToolHelpers.PickBestWindow`：normal/maximized 优先于 hidden |
| **打开聊天核验可被跳过**（旧代码「UIA/OCR 都读不到标题→放行」）→ 存在向错误聊天输入/发送的风险 | OpenChatAsync **强制核验聊天对象**（UIA 顶部文本/OCR 顶部条）：Match 才继续；Mismatch/Unreadable 一律停止——宁停勿错，发错人的代价远大于多问一句 |
| **幂等守卫误拦重试**：搜索失败的前置尝试也占用 120s 防重窗口（用户看到莫名其妙的 DUPLICATE_SEND_BLOCKED） | TryAcquire 挪到**真正点击发送之前**，前置失败不占窗口 |

**真实验证（CLI，登录态微信）**：`find_contact 小乐` → 拼音直搜命中真实联系人「小乐」（模糊 0.95，唯一领先自动选中，second=xiaole 0.75）✅。发送动作仍留待用户亲自两段确认。**历史核查**：此前聊天里出现的「好的」并非小秘发送（任务历史无任何成功发送记录，当时搜索失败直接退出）。
**WPS 弹窗说明**：小秘代码无任何启动 WPS 的路径（历史仅 11:11 一次冒烟打开过 WPS 文字）；「老是弹 WPS」最大可能是 WPS 自带「热点」推广弹窗，建议 WPS 设置里关闭；另 11:13 一次 vision.agent 盲点可能误开过程序——微信类指令现已全部走确定性路由，不再进视觉循环。

### 3.15 交互简化（2026-09-06，用户拍板）

用户明确期望流程：**「给小乐发消息，问他下班了没有」→ 拉起微信搜人 → 核验 → 输入草稿 → 用户自己按 Enter**——按 Enter 这个动作就是人工确认，不需要确认气泡、不需要第二段口令。落地：

- **默认「给X发消息+内容」→ `wechat.prepare_message`**（搜人 → 强制核验聊天对象 → 输入草稿 → 停下）；风险降为 **LOW**（核验强制 + Enter 由人手按，安全性内建）。
- **明确说「并发送/直接发送/发出去」才由小秘代发**（`wechat.send_message`，HIGH + 两段确认保留）；「确认发送给X」第二段口令保留。
- **口语清理**：`CleanMessage` 剥「了，问他/告诉他/问问」等转发前缀（「给小乐发消息了，问他下班了没有」→ 联系人=小乐、内容=下班了没有）；代发时剥尾部「并发送」。
- 测试 211→**213**（prepare 默认/代发变体/口语清理/倒序/告诉句式全链用例）。

### 3.16 微信链路真机迭代（2026-09-06 下午，PrintWindow/草稿/幂等修复）

用户实测推进中暴露的连环问题与修复（自动化 GUI 测试因与用户争抢前台按纪律停止，余下验证由用户悬浮球实测）：

| 问题（证据） | 修复 |
|---|---|
| 浮层压标题导致核验误判（搜一搜面板叠在右侧，OCR 读成「那会# +#6微信文件助」） | `VerifyChatTitleAsync` 多条带（左中/中央/**全宽**）+ `TitleContains` 部分可见容错（连续 ≥60% 子串，有单测）；prepare 模式核验失败**降级为告警放行**（用户按 Enter 前亲眼核对=人工确认）；send 代发模式保持强制阻断 |
| **PrintWindow 改造**：CopyFromScreen 截的是屏幕，微信被遮挡/非前台时读到桌面图标/WPS 首页（候选池出现「夸克网盘/LibreOffice」实锤） | `ScreenCaptureService`：`CaptureWindowPng` 改 PrintWindow（PW_RENDERFULLCONTENT=2，Qt 可用）；新增 `CaptureWindowSubPng(hwnd, 相对区域)`；微信全部 OCR 路径（读候选/标题/草稿/登录墙/最后消息）改为**窗口自身内容**截取，不受遮挡影响 |
| **假矩形**：GetWindowRect 在 DWM 失败时回退 (0,0,800,600) 假矩形，截到桌面区 | 改为最小化/离屏一律返回空 + 调用方优雅跳过或先激活重试 |
| 草稿读回失败（读到空）但**草稿其实输入成功**（聊天列表出现「[草稿]下班了没有」实锤） | `ReadDraftAsync` 改整窗截图 + 输入区横带过滤（y∈0.66~0.92H, x∈0.18~0.95W，按坐标排序拼接），对裁剪偏移免疫 |
| 幂等守卫误拦：前置失败也占 120s 防重窗口 | TryAcquire 挪到真正发送前 |
| 单击只选中不打开会话（PrintWindow 证据：列表高亮但面板是占位符） | 点击后补**双击**；核验未过补 **Enter**（打开高亮会话，此时输入框无内容无副作用） |
| **焦点竞争**：CLI 控制台附加瞬间抢前台，键击打进别的窗口（Ctrl+F 打进浏览器） | `EnsureForegroundAsync` 增加**前台确认-重试×3-诚实失败**；用户主动使用电脑时自动化应停止（纪律重申） |
| 多音字搜索变体顺序 | `GetPinyinVariant`（首/末读音组合），乐=le/yue 两版都搜 |
| 微信 4.x Qt 类名 | 实测 `Qt51514QWindowIcon`，识别规则改「类名或标题命中」；UIA 树整体为空 → 微信一切读取以 **PrintWindow+OCR** 为主 |

**真实验证状态**：搜人（小乐→小乐 0.95、小海辉→小海海 0.95）✅；托盘唤起 ✅；登录墙拦截 ✅；标题核验+浮层容错 ✅（单测）；**草稿输入 ✅**（微信列表「[草稿]下班了没有」实锤，此前读回失败是读取端问题，已改横带过滤）；完整 prepare 流程待用户在悬浮球实测（自动化与用户争前台已停）。
**用户须知**：测试时微信输入框里可能残留「下班了没有」草稿（小海海会话），手动清空即可；自动化期间别的同时操作焦点即可获得最佳效果。

### 3.17 微信搜人链路打通（2026-09-06 傍晚，全链真机验证 ✅）

用户连续实测推进，最终打通。**根因链**（每环都有截图/日志实锤）：

| # | 根因 | 修复 |
|---|---|---|
| 1 | **微信 4.x 的搜索是独立弹窗**（368x573，class=Qt51514QWindowToolSaveBits），不是主窗口里的输入框——旧版全部在对主窗口打字 | Ctrl+F 后 `FindSearchPopup` 定位弹窗（ListProcessWindows 无样式过滤枚举 + 进程/尺寸判定），输入/读候选/点候选全部对准弹窗 |
| 2 | 搜索框**忽略合成 Unicode 键击**（聊天输入框却接受——Qt 怪癖） | 主路径改**剪贴板粘贴**（Ctrl+V），TypeText 兜底；输入后 OCR 验证框内确有文字 |
| 3 | 搜索框位置固定几何点偏上 20px，焦点没进框 | `LocateSearchBox`：OCR 自定位「搜索」占位符取中心（自适应布局/缩放） |
| 4 | 结果下拉也是独立浮层，读主窗口只能读到聊天列表 | 候选读取优先 `FindSearchPopup` 浮层（PrintWindow 子图），主窗口列表兜底 |
| 5 | 打开会话时 Esc 重试会把刚点开的会话取消回占位符 | 移除核验失败后的 Esc 重试；双击兜底也移除（坐标失效时双击会误开桌面图标——用户报「弹 WPS」的可疑来源，防御性删除） |
| 6 | 草稿读回横带扫到对话历史消息（【兔喜生活】…）误报失败 | 横带收紧到输入行（y∈0.74~0.91H，x∈0.45~0.96W） |
| 7 | 前台被占用时键击打进别的窗口（曾打进用户 IDE 查找栏） | EnsureForegroundAsync 前台确认-重试×3-诚实失败 |

**全链真机验证 ✅（2026-09-06 傍晚）**：`find_contact 小乐` → 小乐（精确）/包含小乐群/xiaole 三候选 ✅；`prepare_message 小乐+下班了没有` → 搜索框确认输入 → 点弹窗候选 → 打开小乐聊天 → **草稿「下班了没有」进入输入框、发送按钮激活（PrintWindow 截图实锤）** → 等用户按 Enter。唯一残留：草稿读回验证在该窗口尺寸下可能误报（横带已收紧，待复测）。

### 3.18 拼音直搜三联系人全通（2026-09-06 晚，用户验收轮）

用户给三个拼音实测：xiaohaihui / malin / xiaole → **三连全通 ✅**（prepare 模式：搜人→弹窗点击→打开聊天→输入草稿→读回验证通过，等用户按 Enter）：

| 拼音 | 匹配到 | 通道 |
|---|---|---|
| xiaohaihui | 弹窗行「xiaohaihui」精确 | PostMessage 直投点击 + UIA 输入（读回验证通过） |
| malin | 「王五」（拼音前缀命中，模糊 0.75，提示用户核对） | 弹窗点击 + UIA 输入 |
| xiaole | 「小乐」精确（之前 [草稿] 复测亦通过） | 弹窗点击 + 几何输入 |

本轮新增/修复：① FindSearchPopup 改用 ListProcessWindows（无标题栏样式过滤——搜索弹窗是无 caption 的 Qt 工具窗）；② 弹窗行点击 **PostMessage 直投**（主窗遮挡弹窗时真实点击全打在主窗上——截图实锤）+ 弹窗消失检测 + 真实鼠标兜底；③ 弹窗行 **PostMessage 后以「弹窗是否关闭」为成功信号**；④ TypeMessage 几何路径加 ctrl+a+delete 清空防串字；⑤ ReadDraft 横带 x∈[0.35,0.97]W、y∈[0.72,0.91]H；⑥ 无 contact 的 prepare = 对当前打开聊天只输入（搜索失败时的保证路径，路由「微信输入：内容」）。
**已知残留**：草稿读回偶发空（已缓解待复测）；用户手滑清空草稿即可重测。测试后三个聊天框各留一条「下班了没有」草稿待用户处理。

**3.18 追加修复（晚间）**：① TypeMessage 重输兜底补 ctrl+a+delete（旧版追加导致「下班了没有下班了没有」串字——截图实锤）；② ReadDraft 的 PrintWindow 对 Qt 偶发空白帧 → 抓两次取非空；③ 草稿读回横带按 PrintWindow 实测定为 y∈[0.74,0.88]H、x∈[0.35,0.62]W。
**自动化与用户争前台说明**：所有微信流程带前台确认守卫——检测到微信不在前台会重试 3 次后诚实失败（不盲打）。因此**自动化 CLI 测试只能在用户不用电脑时跑**；用户测试请走悬浮球（无焦点竞争）。
**WPS 弹窗追加核查（日志实证）**：全天日志中小秘启动过的外部程序只有：上午 3 次 WPS COM 冒烟（KWPS.Application）+ 1 次托盘唤起微信（Weixin.exe）——**没有任何微信流程会启动 WPS**。「发消息就弹 WPS」为 WPS 自带推广弹窗（wps.exe/wpscloudsvr 常驻定时推送），建议 WPS 配置关闭；防御性移除了 OpenChat 的双击兜底（坐标失效时双击可能误开桌面图标）。
**真实桌面验证状态**：托盘唤起 ✅（进程反查 Weixin.exe）、窗口识别 ✅（类名/标题规则）、**登录墙拦截 ✅**（实测微信弹出登录界面被正确拦截并诚实提示）。模糊搜索全链路（搜索→全量候选→模糊排序→草稿→确认发送）待用户**登录微信后**按下方命令实测。

**已知边界**：微信 4.x 自绘界面 UIA 受限（OCR 兜底）；WordComSession 跨进程（CLI 单命令）不延续，App 常驻无此问题；es.exe 存在但 Everything 服务未运行时返回空+警告（不自动回退，已记录）；「发送」独立指令需在一条指令里给全 contact+text（对话级状态存储未做）。

### 3.19 全能格式转换改造（2026-09-18 起，对标格式工厂）

目标：拖文件进小秘 → 按类型给出「能对它做什么」，媒体全家桶优先，**现有功能（尤其语音输入）一律不变**。做法不是新搭框架——`OnDrop → BallController.ShowFileMenu → FileMenuModelBuilder(FileInspector, FileCapabilityCatalog)` 这条链早就在了，本轮工作是**补能力行 + 补工具 + 补参数层**。

**阶段 0（地基）**：`FileCapabilityAction` 加 `Schema/ConfirmTemplate/Requires/UnavailableHint`（全部可选参数，老调用点不炸）；`Core/Files/OutputPlanner.cs` 统一输出到源文件旁 `<原名>_小秘/`（18 处出口收编，二次拖入不产生 `_小秘_小秘`）；`ToolFactory.CreateEngineProbe` 让 catalog 知道引擎在不在——**缺引擎的行不再被过滤掉，而是灰显 + 说明 + 「复制安装命令」**；参数层是 chip 后内联展开的一小块（**不关窗**，所以 `FileActionWindow` 的 `AttachThreadInput` 抢前台方案必须保留，否则 TextBox 拿不到键盘焦点＝语音输入那套东西）。同时修掉 `TaskExecutor` 拿 `CancellationToken.None` 跑工具 + 120s 假超时的问题（音视频/Office 类 `TimeoutSeconds => 1800`，真 token 传下去，取消时子进程会被 Kill）。

**阶段 1（图片，全进程内零安装）**：`file.image.resize/crop/rotate/compress.target/watermark/to_pdf/merge_pdf/stitch/convert(tiff·bmp)`。TIFF/BMP 走 WPF 自带 WIC，不新增 NuGet 包。
**阶段 2（音频 + 视频，引擎 = 系统 ffmpeg）**：音频原先**零工具**（`FileMenuModel` 的 Hint 早就写着「转成 MP3」，属于文案与能力不一致）——补齐 `file.audio.convert/compress/trim/volume/denoise/speed/transcribe/info`；视频补 `resize/crop/frame/to_gif/watermark/speed`，并给 `extract_audio` 加格式选项（默认仍 m4a/AAC 160k）。**新增视频行一律 score<80**，现网「常用」那几个字一个字没动（`FileCapabilityCatalogTests.NewVideoRowsStayBelowTheCommonCutSoTheCurrentMenuIsUnchanged` 锁着）。

**本轮挖出的三个真 bug（都影响现网，不是新代码引入的）**：
1. **`FFmpegService.Q()` 给路径手动加引号**——所有 `Build*Args` 返回的是 argv 数组、逐元素进 `ArgumentList`，引号不会被 shell 剥掉，反而变成文件名的一部分：**任何带空格的路径，全部 ffmpeg 工具都失败**（「Error opening input files: Invalid argument」）。已全面移除 `Q`，类注释写明不变量；`psi.Arguments` 字符串形式的调用点（GetDuration/ArchiveService/OfficeService/PdfService）仍自己带引号，别一起删。
2. **`a.Add("-c:a copy")`**——flag 和值塞进同一个 argv 元素，ffmpeg 当成一个参数。join 成字符串的断言看不出差别，所以 `FFmpegMediaArgsTests` 改成**逐元素断言**，外加一条「参数对不会被塞进同一个 argv 元素」的全量扫描。
3. **dB 提取用 `Regex.Match` 没带 `IgnoreCase`**——「音量提高 6dB」大小写混排时解析失败，静默退化成响度标准化；且音频侧原先的音量词表只认「音量加/大/小…」动词在后，**「音量提高 6dB」会穿过文件规则落到 `sys.volume`，用户想调录音音量结果改了整机音量**。现在视频/音频共用一份 `VolumeSayPattern`（动词在前在后都认），dB 走 `MatchGainDb`。

**阶段 3-B（Office 分流）**：catalog 的 Excel/Ppt 行不再蹭 `file.word_to_pdf`（那条继续注册着，供 router/命令面板/老调用点用），新增 `file.office_to_pdf`（Word/Excel/PPT/ODF/RTF 一把抓）、`file.excel_to_csv`、`file.csv_to_xlsx`。`.csv` 在 `FileTypes` 里归 **Excel 类别**，所以同一类别内部要按扩展名分流：`Definition` 加了 `OnlyExt`，`GetActions` 用它过滤——否则拖 CSV 会看见「转 CSV」、拖 XLSX 会看见「转 Excel」，都是点了必然失败的按钮。CSV↔XLSX 两侧都必须显式带 `--infilter="Text - txt - csv (StarCalc):44,34,76,…"`：LibreOffice 导入时自己猜编码，**无 BOM 的 UTF-8 中文 CSV 直接变乱码**（本机 LibreOffice 26.8，支持 `--infilter`）。

**阶段 3-B 挖出的 bug：LibreOffice 自己决定输出文件名**。`--convert-to csv` 写的不是 `stem.csv` 而是 **`stem-工作表名.csv`，每个工作表一个文件**（临时目录里实测：`Writing sheet sample -> sample-sample.csv`）。原来的 `LibreOfficeConvert` 按 `stem.csv` 找成品，找不到就抛「转换失败（退出码 0）」——退出码是对的，纯找错文件。现在 `LibreOfficeConvert` 返回 `List<string>`，`Harvest` 扫临时目录把所有目标格式产物搬进 `_小秘/`：单产物不加冗余后缀，多产物用工作表名做后缀（`TailAfter`），一个也没有才报「没有生成任何输出文件」。退出码检查和「有没有产物」检查分开写，别再把「LibreOffice 拒绝了这个文件」说成「退出码 0 失败」。`OfficeBatchTool.ConvertOne` 相应改成 `IReadOnlyList<string>`，话术按**源文件数**报成功率（`已转 CSV 1 个（共 2 个文件）`），否则一个双表工作簿会被读成只出了一张表。顺带修正了「多工作表只导出第一个」这句错的 Description/confirm/Say。

**阶段 3-A（PDF 工具箱，全进程内零安装）**：`file.pdf_to_images/split/merge/extract_pages/remove_pages/watermark/page_numbers/compress.image` + `file.ppt_to_images`。新文件只有两个：`Tools/Pdf/PdfOps.cs`（PdfSharp 改结构、PDFtoImage 渲染）和 `Tools/Tools/PdfTools.cs`（`PdfToolShell` 壳：单文件、低风险、`InvalidOperationException.Message` 直接当用户话术）。**没有新增任何 NuGet 包**。分两半是刻意的：壳只管「取参数 + 报结果」，页码写法/贴图/栅格化全在 `PdfOps`，所以单测能直接测后者而不必造 `ToolRequest`。

文本叠加（水印、页码）**一律 Skia 先画进透明 PNG 再 `XGraphics.DrawImage` 贴**，不走 PdfSharp 的 `XFont`——PdfSharp 6 在 .NET 上只带 `PdfSharp.WPFonts.dll`（拉丁字形），中文会**静默画成空白**：工具报成功、用户打开一看什么也没有，比报错更难查。`PdfOpsTests.中文水印真的画进了成品而不是静默空白` 就是钉这个的：空白 PDF 渲染出 0 个有墨像素 → 加水印 → 逐页数像素，两页都得有墨。页码同理，另断言「上三分之一必须干净」，防贴角算错跑到页面中间。水印整本只嵌**一张**共用图层（按首页尺寸渲染），三百页也不会按页线性撑大文件；页码反过来必须逐页一张（文字不同），所以只渲染那一小块、`SmallStampScale=3` 保证小字号不糊。`Overlay` 类存在的唯一理由：PdfSharp 要到 `Save` 才真正写图，`MemoryStream`/`XImage` 提前 Dispose 就丢图。

三条判断值得记：① **`ResolvePages` 先纠正写反的端点、再截到实际页数**——反过来的话「5-9」在 3 页文档上会变成 `from=5,to=3` 再交换，悄悄只留末页，用户以为删了中间几页；现在整段超出直接报「在这份 PDF 里没有对应的页（它一共 3 页）」。② **路由层拒绝「后 3 页」**——规格里没有倒数写法，而裸抓数字的兜底正则会把「后3页」认成「第 3 页」，正好删掉用户想留的；这种歧义宁可返回 null 退回菜单，让他自己写「8-10」。③ **`file.pdf.compress.image` 变大时不许说「压缩完成」**——以文字为主的 PDF 栅格化必然变大（fixture 实测 3KB→29KB），话术改成「成品反而从 3KB 涨到 29KB…只能算另存了一份」，并始终提醒文字不能再选中复制。

顺带修掉一条**现网路由冲突**：`压缩.{0,10}(图片|图|jpg|…)` 这条图片压缩规则不分文件类型，拖 PDF 说「压缩成图片」会被 `file.image.compress` 抢走——图片工具解不开 PDF，点了必失败。现在两条图片压缩规则都带 `cat is not FileCategory.Pdf`，PDF 的说法让给 `file.pdf.compress.image`。`file.pdf_split` 的话术也补了「拆开/拆成单页/逐页/一页一」，同时**要求句子里不出现「图」**，否则「逐页存成图片」会被当成按页拆。

**阶段 3-A GUI 手工验收（2026-09-22）**：拖放没法自动化，所以在 `App.OnStartup` 末尾加了一条只在 `QIANG_DEBUG=1` 下生效的后门 `QIANG_DEMO_MENU=<文件路径>` → 启动后直接弹该文件的拖入菜单；它走的正是真实拖放的同一个 `BallController.ShowFileMenu`，所以菜单渲染从此可复现。**这一趟抓到一个必崩 bug**：「更多功能 (N) ▾」的展开回调写的是 `RemoveAt(at)` 之后 `Insert(++at, …)`，而 chip 恒为 `_buttonHost` 的最后一个子项——`RemoveAt` 后 `Count == at`，插 `at+1` 越界，`VisualCollection.Insert` 抛 `ArgumentOutOfRangeException`，**整个 App 进程当场消失**（Windows 应用程序日志 Id 1026/1000，App 日志连「小秘助手退出」都来不及写）。这条从阶段 0-F 起就没被点过。改成 `Insert(at++, …)` 后全部通过：菜单按 catalog 顺序渲染（常用 6 行 + `更多功能 (4) ▾`）、灰显的「压缩 PDF」沉底且点开给出 Ghostscript 安装命令 + 「复制安装命令」、展开后窗口 380→486 且「取消」仍在屏内、参数层内联展开（格式 PNG/JPG/WebP + 清晰度 + 页码，列表出滚动条，**不关窗**）、「收起」能缩回 380、GUI 里填 `1,3` 点「开始」→ `任务成功: file.pdf_extract_pages 耗时 31ms`，产物 `验收 报告_p1_3.pdf`（`/Count 2`），源 PDF md5 未变。验收靠 UIA（`UIAutomationClient`）读按钮矩形再点，比按截图猜坐标可靠得多；**SendKeys 在中文 IME 下会吞字符**（`1,3` 只进去 `1,`），写文本框要改用 `ValuePattern.SetValue`。

顺带记一条**现网菜单定位缺陷（非本轮引入，未修）**：`BallController.RepositionNearBall` 的四个候选点 x 都取球的 `Left`，而 `Fits` 要求 `x >= dipVx + 4`——球吸在**最左/最右边缘**时（x=0 或 x=屏宽-80）四个候选全被判「放不下」，掉进兜底分支，菜单跳到**对角**（实测球在左下 (0,990) → 菜单跑到右上 (1652,4)）。不崩、不出屏、不遮球，只是离球很远。修法是把候选坐标先 `Clamp` 进视口再测相交（两行），但这条路径同时服务进度/确认气泡，动它要连带回归语音流程，所以留给人来定。

**验证口径**：`dotnet test`（当前基线 **455 通过**，不需要关 App）→ 新工具一律再用 CLI 端到端跑一遍：
`src/QiangAssistant.Cli/bin/Debug/net8.0-windows10.0.19041.0/QiangAssistant.Cli.exe run <toolId> --target tests\fixtures\<file> --params "{json}"`
（**路径必须带 `10.0.19041.0`**，`bin/Debug/net8.0-windows/` 那棵是旧的，跑它只会报「未注册的工具」）。降级验证用 `QIANG_FFMPEG_PATH` 指向假路径。**`dotnet test` 不会重建 CLI**，改了工具代码要单独 build CLI。
**未做/待办**：阶段 3-A 的 GUI 手工验收**已做完**（见上），拖放侧只剩一条要人耳/人眼确认的回归：**长按小秘上半部语音输入照常**（`FileActionWindow` 的抢前台方案没动过，但它和语音共用同一套 `AttachThreadInput`）。图片/音频/Office 的菜单渲染同样可以直接用这条后门复现（把路径换成对应文件）。参考量级：拖一本 PDF 现在有 **10 行**（多本时 11 行，多一条「多本合并成一个」），常用区 6 行、更多区 4 行，其中 6 行是 `NeedsInput`（转为图片/提取/删除/加水印/加页码/瘦身，都因为带一个可留空的 Text 字段）；`file.ppt_to_images` 同样 NeedsInput。**阶段 3-A 有意没做**：① `file.pdf_merge` 不给自然语言规则（多文件话术不在本轮范围，菜单里多本一起拖就有这一行）；② 不支持「后 N 页/倒数第几页」，要加就先给 `ResolvePages` 加倒数语法，别在路由层硬翻；③ 电子书与阶段 4 = LLM 提示预算（工具数从 ~60 涨到 ~105，`AgentClient.SetCatalog` 要拆 `_routerCatalog`/`_menuCatalog`）+ 把 `faster_whisper`/`av`/`Pillow`/`lxml`/`numpy` 补进 `agent/requirements.txt`（现在新克隆机器上 `/video/transcribe` 是坏的）。

### 3.20 三个输入界面统一补「确定」（2026-09-22）

用户反馈：拖进来的文件没有合心的快捷项时（实测 `epub` 一条动作都没有），只能在顶部输入框打字，而面板底部**只有「取消」**——提交入口全靠记得按 Enter。要求：任何有文字/语音输入的页面，取消旁边都要有确定。

- **`FileActionWindow`**：底部改成「确定 / 取消」并排（各占一半），确定走新抽的 `SubmitText()`——和 Enter 同一条出口（`Close()` → `RunTextCommandAsync(text, _targets[0])`），别另写一份免得两条路漂移。输入框为空时确定 `IsEnabled=false`。
- **`CommandPanelWindow`**：输入框正下方加同样的「确定 / 取消」，确定直接复用已有的 `Submit()`。
- **`VoiceCaptureWindow` + `VoiceController.FinishListening`**：行为变更（用户明确选的）——**松手不再自动执行**。文字稳定后调 `capture.AwaitConfirm(onConfirm, onCancel)`，小窗停在原地（状态改「确认后执行」，提示改「可以直接改文字，改完点确定」），点确定或按 Enter 才 `RunTextCommandAsync`，点取消只关窗并提示「已取消，没有执行。」。原来的 `finally { _capture?.Close(); _capture = null; }` 必须删掉——它就是「松手即执行」的另一半。`BeginListening` 里加 `_capture?.Close()`：上一轮停在等确定没点，新一轮开始当作丢弃，否则屏幕上会挂两个采集窗。听写阶段 Enter 不接管（输入法正用它上屏），只有按钮行可见时才算提交。
- **`App.xaml`**：`ChipButton/PrimaryButton/DangerButton` 三个模板各补 `IsEnabled=False → bd.Opacity=0.4`。**自定义了 Template 就吃不到系统自带的置灰**，不加这条，灰掉的「确定」看着和能点的一模一样。

**验证**：`dotnet build` 0 错误、`dotnet test` 455 通过；GUI 用 `QIANG_DEMO_MENU=<epub>` 复现用户场景（自建 `测试 书本.epub`：zip 里 `mimetype` + `META-INF/container.xml` 两个条目就能被 `FileInspector` 认成 Ebook），菜单只有输入框 + 「确定 / 取消」（134px 高，没有任何动作行），确定初始是淡的，UIA 写入「转成TXT格式」后变实心橙，点下去气泡出「思考中…」（epub→TXT 还没有工具，落到大模型管线，符合预期）。**语音那条改动只能真人实测**，本轮没验。

### 3.21 阶段 4：电子书（EPUB）工具箱（2026-09-23）

用户拿真书 `少年王 (抚琴的人)…epub`（13.6MB）在桌面端拖进小秘说「转成TXT格式」，结果被要求「输入别的命令」、甚至推荐视频压缩，于是怀疑**电子书识别不到位**。实测结论相反：**识别一直是对的**——`FileInspector.DetectZipFamily` 认出 `Ebook/epub`，菜单标题就写着「电子书 · 少年王…」；真正的洞是 **`FileCapabilityCatalog` 里 `FileCategory.Ebook` 一行都没有**（阶段 4 当时被有意推后），所以菜单只有输入框，而 `TaskRouter` 也没有电子书规则，「转成TXT格式」只能落到大模型管线（`history.jsonl` 里三条 `(未解析)` / 「指令未能解析为工具」就是它）。`FileMenuModel` 给电子书的 Hint 还写着「转成 PDF」——那条能力根本没有，纯空头文案。

补的东西（**零新 NuGet、零安装、全进程内**）：

- **`Tools/Ebooks/EbookOps.cs`**：zip → `META-INF/container.xml` → OPF → **spine 顺序**读 XHTML，`HtmlToParagraphs` 先剥 script/style/注释、块级标签转换行、其余标签整体删掉，**最后**才 `WebUtility.HtmlDecode`（顺序反了会把正文里的 `&lt;` 当标签吃掉）。元数据走 `LocalName` 匹配，不绑命名空间前缀。章节名优先取 NCX 的 `navLabel`，取不到才退回正文第一个短标题。`PlainText` 里标题若在正文第一段出现过就不重复印（真书里 h1 常被拆成「第1章」+「章名」两行，会看着像重印）。
- **`Tools/Tools/EbookTools.cs`**：`file.epub_to_txt`（`split=single|chapters`）与 `file.ebook.info`，共用 `EbookToolShell`（和 `PdfToolShell` 一个套路：`InvalidOperationException.Message` 直接当用户话术）。TXT **带 BOM 写**——无 BOM 的 UTF-8 中文在记事本/WPS 里会被猜成 GBK 乱码。非 epub 一律在壳里直接拒（不给假按钮）。
- **catalog 五行**：epub 三行可点（转 TXT 100 / 一章一个文件 96 / 查看书籍信息 88），另两行 `转 TXT（非 epub 格式）`、`转 PDF` 是 **`unsupported: true` + `Requires: Calibre` 的诚实灰显**（永久灰显，`ToolFactory.CreateEngineProbe` 早就把 Calibre 写死 `false`）。
- **`Definition` 新增 `Unsupported`**：判定顺序改成「本版本不接 → 未注册 → 引擎缺失 → 待填参数 → 就绪」。**这类行压根不该注册工具**（注册了就是能点但必然失败的假按钮），所以必须先于「工具未注册」判掉，否则灰显原因会显示成那句用户看不懂的话。`_ => true` 的探针也点不亮它，`EbookCatalogTests.mobi只给诚实灰显不给假按钮` 钉的就是这条。
- **`TaskRouter`**：电子书块（`.epub` 才进）——问信息 → `file.ebook.info`；「每章/逐章/分章」→ `split=chapters`；「转成 TXT/文本/纯文本/文字版」→ `split=single`；并补 `BuildSay` 两句（话术里就写清「只保留正文文字」）。`.mobi/.azw3` 不给路由，只给灰显行。
- **`FileMenuModel`** 电子书的 Hint：「转成 PDF」→「转成 TXT」。

**验证**：`dotnet test` **476 通过**（基线 455 + 新增 21：`EbookTests.cs` 15 条 + 电子书路由 6 条）。真书 CLI 端到端（临时副本，不动用户桌面上的原件）：`file.ebook.info` → `书名：少年王 / 作者：抚琴的人 / 语言：zh / 章节：1147 节 / 正文：约 5,130,457 字`（180ms）；整本 TXT → 15.5MB、97639 行、`grep` 残留标签与实体 **0 处**、结尾是「—全书完—」；`split=chapters` → 1147 个 `001 简介.txt … 1147 第1146章 ….txt`。**GUI 验收（2026-09-23 19:08–19:10，`QIANG_DEMO_MENU` 指向真书副本，非用户桌面上的原件）**：菜单窗从 0 行的 264x134 变成 264x275，四行齐活——「转 TXT」「转 TXT（一章一个文件）」「查看书籍信息」+ 折叠 chip「更多功能 (1) ▾」，展开后是**灰显**的「转 PDF」（截图 `Temp/qiang_gui/crop31.png`）。两条入口都跑通：① 点「转 TXT」→ `history.jsonl` 记 `toolId=file.epub_to_txt / success=true / 216ms / 已导出 1 个 TXT（1147 章、约 5,130,457 字）`，产物 `少年王_小秘\少年王.txt` 15,513,128 字节、BOM `EF BB BF`、残留标签 0；② 在输入框打「转成TXT格式」点新加的「确定」（打字前 `IsEnabled=false`，TextChanged 后置灰解除）→ 同一 toolId、246ms、同一产物。**用户报的原症状（回一句要别的命令 / 建议视频压缩）就此消失。** 源 epub 两轮后大小与 mtime 均未变；验收完已用 `normal.ps1` 清掉 `QIANG_DEBUG`/`QIANG_DEMO_MENU` 正常重启，只剩 80x80 悬浮球。**真人拖放（而非后门）仍未验。**

**刻意没做**：epub → PDF（需要真 HTML 排版引擎或 Calibre，进程内没有干净路子，宁可灰显）；`.mobi/.azw3/.fb2` 解析（前两个涉 DRM 与私有格式，fb2 是真能做的，留待后话）；DRM 书只拒绝、不试任何解密。

---

### 3.22 老功能回归 + 失败呈现 + 候选续选 + 设置里的使用教程（2026-09-23）

用户反馈「以前做好的功能反而失效了：打开网易云放歌、给微信某个人发消息」，要求跑全量测试、修 bug、并在设置里加一个教程。**没有 git 历史可比**（`feat/file-intelligence-foundation` 至今 0 commit），所以回归不是靠 diff 找的，是靠 `history.jsonl` + `%LOCALAPPDATA%\QiangAssistant\logs` 的真实失败记录找的——接手时记住这点，别再试图 `git log`。

**根因不是"功能被改坏了"，是三处一直存在的呈现/接续缺陷在用户眼里等于坏了**：

1. **错误码被当文案端给用户**（`ToolResult` 有两套书写约定：`Fail(text)` 把文本塞 `Error`；带结构化码的失败把人类话术放 `Message`、码放 `Error`）。`TaskExecutor` 只读 `Error`，于是网易云那句长长的「搜索…有 N 个候选…」整段丢失，用户在气泡里只看到 **AMBIGUOUS** 七个字母。修法是 Core 加 `ToolResult.FailureText()`（`Message` 优先，退回 `Error`，再兜底一句"没有任何输出信息"），`TaskExecutor` 三个结果点全部改用它，并另记一行 `失败详情 {id}: code={Error} {Message}` 到日志。
2. **"列候选让用户选"这个设计全代码库没有接续机制**——小秘报了候选列表之后，用户回「第 2 个」没人接。新建 **`Core/Recent/PendingChoiceStore.cs`**（单例 + 5 分钟 TTL 兜底）：工具在 AMBIGUOUS 时 `Record(PendingChoice{ToolId, BaseParameters, Options})`，`TaskExecutor.TryParseIntent` 开头先 `TryResolve(text)`，命中就带着合并后的参数直接执行（`Source="choice"`），**说别的话立刻 `Clear()`**（换话题即作废，不等 TTL）。序号识别支持阿拉伯/中文数字和「第 X 个 / 播放 X / 就 X 那个」尾缀，一次性的（选完即清）。接入点：`netmusic.play` 与微信 `open_chat`/`prepare_message`/`send_message` 三处（后者抽成 `WeChatToolBase.AmbiguousContact`，顺手消掉三段重复的 AMBIGUOUS 构造）。网易云同时补 `Data["trace"]`，下次真机复现能在日志里看到候选是怎么匹配上的。
3. **「微信问某人…」这类口语没人接**：`TaskRouter` 里没有 `(?:询问|问|告诉)+联系人+内容` 的规则，这句掉给 LLM，LLM 挑了 `open_chat`——聊天框打开了、一个字没输入，用户看到的就是"发消息功能坏了"。补了规则（**要求句中出现"微信"二字**，否则「问一下这个文件怎么转」会被误伤），并加反向用例钉住。

另外把 `SummarizeFfmpegError` 的两条硬骨头翻译成人话：`Illegal byte sequence`（→ 改名/挪目录再拖）与 `Invalid data found`（→ 文件本身不像有效音视频）。**这条 bug 本身没能复现**：中文名、带空格、emoji、引号、方括号文件名逐个 CLI 单跑全部成功；之前 bash 循环里报的失败是 shell 引号产物，不是产品缺陷——别再追。

**设置 → 使用教程**：`SettingsWindow.xaml` 新增第一个 TabItem（放在最前是有意的，新拿到小秘的人不该去找教程）。六节：四种叫它的方式（拖 / 轻点上半部 / 按住上半部说 / 拖右上角叶子指）、拖文件能做什么（按 catalog 实际行数逐类核对，不写没有的功能）、成品落 `原名_小秘/` 且源文件不动、让它操作电脑（网易云点播 + 微信默认只打不发）、它不会做什么（发出去/删除/花钱必问、不碰 Cookie、DRM 不解）、卡住了看哪里。零术语。顺带修了 `EngineHints` 里「设置 → 外部引擎」这个不存在的页签名（实际叫「工具路径」）。

**验证**：`dotnet test` **514 通过 / 0 失败**（476 → 483 → 489 → 514；本轮新增 `PendingChoiceStoreTests.cs` 14 条 + `ToolResultFailureTextTests` 4 条 + 路由/序号/错误翻译若干）。`QiangAssistant.Core.csproj` 补了 `<InternalsVisibleTo Include="QiangAssistant.Tests"/>`（原先只有 Tools 有，`ChineseNumber` 测不到）。**App 项目编不动时**：运行中的 `QiangAssistant.exe` 锁着 `bin/Debug/.../*.dll`，只想验 XAML 能不能编就用 `dotnet build -p:OutputPath=bin//TempBuild//`（跑完删掉临时目录）。

**GUI 验收（2026-09-23 20:11–20:14，用户同意后关旧进程 → rebuild → 重启，新 pid 3760）**：右键小球 (1840,168) → UIA 枚举到 6 个 MenuItem（含「设置」）→ Invoke → 设置窗打开且**「使用教程」是第一个 Tab 并处于选中态**（Tab 条 8 页齐全）。整页 45 个文本元素，顶部与滚到底（截图 `Temp/qiang_gui/view43.png` / `view44.png`）都无截断、无溢出，六节齐全，`保存`/`关闭` 仍在右下角；点「关闭」后桌面只剩 80x80 悬浮球。**用户报「打开 app 没看到教程页」的原因是进程里跑的是 19:03 的旧构建**（教程 19:46 才写进 XAML），不是页面没做出来。

**顺带一条验收工具链事实**：WPF 的 `ContextMenu` 弹层用 `Graphics.CopyFromScreen` 截出来是**空白**（分层窗口），但 UIA 能正常枚举和 Invoke——菜单类的一律走 UIA，别拿截图判断它没弹。另外含中文的 ps1 **必须带 UTF-8 BOM**（第 N 次踩：`-like "*设置*"` 在无 BOM 脚本里永远匹配不上，UIA 明明已经找到了那个 MenuItem）。

**仍待**：候选续选（「第 2 个」）与网易云假强候选的真机复现——日志现在会带 trace。

### 3.23 网易云「一步到位播放」真机定位（2026-09-23 晚，接 3.22）

用户复测后仍报：「打开网易云音乐，播放邓紫棋的唯一」还要反问播哪首，而以前是一步播完。这次拿到了真机 trace（`QiangAssistant.Cli.exe run netmusic.play --params '{"task":"…"}'`，CLI 的 `ToolServices` 已接好 Capture/Input/Agent，见 `src/QiangAssistant.Cli/Program.cs:53-60`），三个连环原因全部有截图/日志佐证：

1. **回车被搜索联想下拉吃掉**（3.22 已修，本轮确认生效）：`EnsureResultsPageAsync` 补敲回车后确实进了结果页。
2. **结果页"页签先到、列表后到"**：截图 `Temp/qiang_gui/after.png` 显示已经进入 `唯一 邓紫棋` 结果页（综合/单曲/歌单… 页签齐全），但内容区还在转圈。旧流程此时已经开始 OCR。
3. **底部常驻播放条冒充候选**：整屏唯一读得到的就是上一首歌的 `唯一` / `G.E.M.邓紫棋`，于是它成了"唯一弱候选"→ AMBIGUOUS。双击那条什么都不会发生。

**改法**（都在 `NeteaseFlow`）：
- `EnsureResultsPageAsync` 变成**轮询等渲染**：每轮一次 OCR（`ScanResults`），见到「播放全部」或列表里有关键词行才算就绪。**页签一旦出现就再也不敲回车**——搜索框里的回车等于重新搜索，第一版没加这个 latch，结果 6 轮补回车把刚要渲染的列表一次次打断，20s 后仍然空白（21:26 trace 实录）。回车最多补 2 次，只用于离开联想层。
- 新增 `InListBand`：可读带 = 顶部搜索区之下、**底部播放条之上**（`Y+Height-100`，窗口高 <400 时不裁）。`FindCandidates`、`MergeAdjacentRows`、`ScanResults` 三处统一走它，别再各写一份 topLimit。
- `ScanResults` 还认网易云自己的 **「网络似乎有问题」/「网络诊断」** 错误页，直接短路并把它写进 trace——否则用户只会看到莫名其妙的「OCR 没有命中候选」。

**测试**：529 通过 / 0 失败（新增 `网易云_底部播放条不当作搜索结果`）。

**本轮 CLI/工具链事实**：
- `run` 现在会把 `result.Data` 一起打出来（trace 就在里面）；不加这个只能看到半句话。
- PowerShell 5.1 把参数传给原生命令时**会吃掉内嵌双引号**，JSON 参数得先 `.Replace('"','\"')`。
- 含中文的参数**不要走 argv**：写到 UTF-8 文件里，脚本 `ReadAllText(..., UTF8)` 读出来再传。
- 捕获 CLI 的 UTF-8 stdout 用 `Start-Process -RedirectStandardOutput <file>`（直接管道会被 GBK 解码成乱码）。
- 新增脚本（Temp 会被清，按契约重写即可）：`netmusic_run.ps1`（读 params 文件跑一次播放）、`shot.ps1`（全屏截图 + 窗口列表落 `winlist.txt`）、`fg.ps1`（当前前台窗口 pid+标题）、`mouse.ps1`（裸坐标点击）。

**真机验证没走完，卡在环境上，不是代码**：最后一轮 `shot.ps1` 抓到网易云页面正中就是「网络似乎有问题」错误页（`Temp/qiang_gui/after3.png`），列表根本不可能出来；同时用户正在用这台机器（Chrome 下载中、Wan2GP 终端、飞书文档轮流抢前台），`EnsureAppAsync` 的前台守卫**正确地**拒绝操作并回报 `WINDOW_NOT_FOUND`——这个守卫别为了"跑通验收"而放宽，它是防止对着别人的窗口点击的最后一道闸。

### 3.24 网易云真机跑通：前台守卫的判据换掉（2026-09-24 早，接 3.23）

3.23 记的"环境卡住"里其实藏着一个真 bug。重启后复跑，网易云窗口明明已经置顶在屏幕上（`winlist.txt` 里它就在第 4 层、矩形正常），`EnsureAppAsync` 却连着报 `WINDOW_NOT_FOUND`——因为守卫判的是 **`GetForegroundWindow()` 的进程名**，而 Qoder/ChatGPT 这类应用会在 `ForceForeground` 之后立刻把**键盘焦点**抢回去。焦点被抢走 ≠ 不能操作：OCR 与点击真正依赖的只是"这块像素确实是那个窗口"。

**改法**（`NeteaseFlow`）：
- `EnsureAppAsync` 的判据改成 `hasFocus || IsTopmostAt(winRect, hwnd)`。新增 `IsTopmostAt`：拿窗口矩形中心做 `WindowFromPoint` + `GetAncestor(GA_ROOT)`，命中根窗口才放行——**这是收紧不是放宽**，焦点在别处但窗口被遮挡的情况照样会被拒。
- 矩形不再取自前台窗口，改用 `WindowRectOf(proc.MainWindowHandle, …)`（`GetForegroundWindowRectOrDefault` 现在只是它的一层薄封装）。拿不到屏幕位置（缩托盘/最小化）单独报错，不再和"被别的窗口占用"混成一句话。
- 句柄在重试循环里会重读（应用可能重建主窗口）。

**真机结果（2026-09-24 08:00，`netmusic_run.ps1`，17.0s 一步播完）**：
`success=true`，`已播放「唯一 邓紫棋」`，trace = `键盘焦点被别的应用抢走，但目标窗口已置顶可见，按窗口位置继续` → `点击搜索框几何位置 (838,185)` → `搜索「唯一 邓紫棋」` → `点击「播放」全部 (780,468)` → `底部播放条显示「唯一」且系统有声音输出（峰值 0.34）`。截图 `Temp/qiang_gui/played_crop.png` 核对过：单曲列表已渲染，正在播的是第一行「唯一 — G.E.M.邓紫棋」，**不是**右列那首「唯一（cover：邓紫棋）小鲤知语」——快车道点的「播放」是单曲分区按钮，天然避开翻唱。验收后已把播放暂停回原状。

**测试**：529 通过 / 0 失败。整解决方案 0 错误，App 已用最终构建重启。

**教训**：`EnsureAppAsync` 这类"确认真的在前台"的守卫，判据要贴着**它真正要防的事故**（对错误的窗口 OCR/点击）来写，而不是贴着一个更方便写的代理指标（键盘焦点）。代理指标在别的机器/别的时刻会假阴性，用户看到的就是"功能又坏了"。

### 3.25 浏览器多段命令走 DOM 快车道（2026-09-25，接用户「过分慢」的反馈）

用户原话：让它「打开浏览器 → 打开抖音网页版 → 播放罗永浩最新的抖音视频」，结果**每一步都要截图识别元素再决定下一步点击**，"有点过分慢"。随后拍板：「算了吧，那还是内置浏览器吧，然后保存用户的登录状态就行。」

**结构**（新工具 `browser.run_steps`，`Tools/BrowserRunSteps.cs`；Risk.High、240s、注册在 `ToolFactory`、`TaskExecutor.IsDeterministicSkill` 放行）：
一次 DOM 快照 → 一次 LLM 规划（`/browser/plan`）→ 本地按引用号确定性连跑 `open/click_ref/fill_ref/wait` → 只在 `observe`、`open`、页面真跳转、引用号失效时回炉重新快照+规划；≤5 轮、≤24 个动作；截图/视觉只在快照读不出节点时兜底（`FallbackToVisionAsync` → `vision.agent`）。路由插在 `TaskRouter` 的**应用名匹配之前**，否则「打开抖音网页版播放…」带着应用名会被判成桌面视觉循环——那正是慢的那条路。

**五个真机踩点（每一个都足以把快车道打回逐轮截图）**：
1. **空白页冷启动**：新标签页零元素，Python 侧 `if not refs: fallback` 让 DOM 路永远进不去 → 认 `cold_start`，那一轮只允许排一句 `open`。
2. **模型在 JSON 里写 `//` 注释**（glm-4-flash 实测）：整份计划作废甚至冒 HTTP 500 → `llm.strip_json_noise()`（字符串态扫描，`https://` 里的 `//` 不会被误删）+ 提示词第 6 条「只输出 JSON」。`/plan` 里再包一层，坏输出收敛成 `fallback` 而不是 500。
3. **query 抖动被当成换页**：Bing 每点一下都重写 `cvid`，按整串 URL 比就是每个动作一次 `PAGE_CHANGED` → 重新快照+规划，5 轮全烧光。判据改成 **origin+path**（Python `_page_key` 与 C# `BrowserRunFlow.Navigated` 必须同一判据，否则两边互相"我以为没变"）。真正的 query 内跳转（换关键词/翻页）由「元素还在不在」兜住（`loc.count()==0` → `REF_EXPIRED`）。`open` 的重复判定另用 `AlreadyOn`：目标 URL 的每个 query 参数都得在当前页成立，所以 `/search?q=小秘` 算已到、`/search?q=苹果` 不算。
4. **`target=_blank` 的搜索结果**：`click_ref` 返回的是被点那页的 URL，新标签页晚零点几秒才出现 → 本地以为没跳转，下一个动作才发现换页，白烧一轮。新增 `_settle_after_click`：最多等 1.2s 认新标签页（跳过还是 `about:blank` 的），并等它 `domcontentloaded`，把真正该看的页面 URL 回给本地。
5. **规划器不肯收束**：到了目标页还会把整份计划从头念一遍（提示词第 7 条 + 少样本示例都压不住）。`RestartsFromScratch`（新计划第一句是 `open`、目标是**已去过且已离开**的站）触发时不再执行它，改问 `/browser/judge`——只看「当前页面 + 已执行动作」判"做完了没"，一句话 token，判成就收、判不成说实话，**绝不拿"我点过了"冒充"做到了"**。轮数烧完那一步同样先问 judge 再下结论。附带：空值 `fill_ref` 在 Playwright 里是**清空输入框**，计划闸直接挡掉并回报。

**红线不动**：`click_ref`/`irreversible_hit`/`fill_ref submit` 在工具层硬拦发布/发送/提交/付款，被拦就是预期结局（`Result(success=false)` + 「请自己点最后一下」），不靠提示词。离线自测：`python agent/test_browser_guard.py`（判定表 38/38、计划闸 12/12、JSON 容错、页面身份判定）。

**真机结果（2026-09-25，dev agent 17788）**：`browser.run_steps("打开 https://cn.bing.com 搜索 小秘助手，然后点开第一条搜索结果")` → `success=true`，4 轮 / 3 个动作 / **0 次截图** / 约 30s，最后停在点开的答案页（`www.pcsoft.com.cn/soft/177054.html`），过程日志照实回显。对照重构前的视觉链路：27 次截图步 + 8 次模型调用。**测试 547 通过 / 0 失败。**

**还没做**：① 抖音播放/创作者中心配方**没在真机测过**——注意 `browser.run_steps` 的降级会调 `vision.agent` 真点桌面，多段抖音命令别在 CLI 里跑，要在安装版里当着用户测；② `/browser/shutdown` 尚未接进 App 退出路径（现在靠进程退出刷 cookie）；③ 装包要重新 `pack\freeze-agent.ps1`（Playwright 已入包，冻结产物 400.9MB，见 §7 第 3/5 条）；④ 环境变量 `QIANG_BROWSER_PROXY=direct`（境内代理把 douyin 掐断时用）、`QIANG_BROWSER_NAV_TIMEOUT_MS`、`QIANG_BROWSER_CHANNEL`（默认 msedge，不下载 Chromium）、`QIANG_BROWSER_PATH`。

### 3.26 「打开了一个莫名其妙的网站」：DOM 快车道第二轮真机修补（2026-09-25 下午，接 3.25）

用户第二次跑同一句「打开抖音网页端，搜索罗永浩并播放罗永浩的最新视频」，结果 Edge 停在**博客园的搜索页**上弹人机验证。查下来是两个 bug 叠在一起，外加一条 3.25 没暴露出来的瘫功能路径。改完 562 测试全绿、`test_browser_guard.py` 六道自测全绿。

1. **路由把多段命令喂给了单步技能**。`TaskRouter` 的 `douyin.search` 正则只看有没有「抖音+搜索」，「搜索罗永浩，播放他的最新视频」不带"然后"也被判成单步 → 落进 `douyin.search`，后半截「播放他的最新视频」还会被当关键词打进搜索框。判据换成**这句还要不要做第二件事**：正则排除 `然后|再|接着|…|播放|点开|打开|观看|看` 这类后续动词（`TaskRouter.cs:612`），网页多段规则（`:431`）才拿得到它。口语里不带连接词是常态，别拿连接词当多段的证据。
2. **`douyin.search` 会在任何页面上动手**（真正的"莫名其妙"）。它拿当前活动页的快照直接填搜索框——浏览器当时停在 `zzk.cnblogs.com`，于是往别人的搜索框打字。新增站点闸 `DouyinFlow.IsDouyin(url)`：不在抖音就先 `browser/open` 到 `douyin.com`，导航回来仍不是抖音就直接拒绝（「不在别人的站点上替你搜索」），快照晚 2.5s 等首页渲染出搜索框。**凡是名字里承诺了站点的技能，动手前先自证在不在那个站点上。** 那个 cnblogs 标签页本身是我 13:46 验收时留下的，已当面说明。
3. **用户把浏览器窗口点掉 = 功能整体瘫掉**。Playwright 的 persistent context 在窗口关掉后**不抛异常也不为 None**，只是底层 `browser` 断连，于是 `/browser/open`、`/browser/snapshot` 全 500；而 FastAPI 默认错误体是 `{"detail": …}`，C# 端只认 `error` 键，用户就看到 `'I' is an invalid start of a value` 这种天书。两处收口：`_context_alive(ctx)`（探 `pages` + `browser.is_connected()`）让 `get_context()` 认出死 context 并重拉（profile 里的登录态保留）；`server.py` 加全局 `exception_handler`，漏到框架外的一律收敛成 `{"error": "类型: 摘要"}`。
4. **引擎长错误不再直给用户**：`BrowserRunFlow.Shorten()`（折叠空白 + 160 字截断）套在 `AgentFail` 上；`fill_ref` 撞登录浮层时 Playwright 回的是「intercepts pointer events」，现在按 `LooksLikeLoginWall` 认出来，回一句人话：**需要在那个窗口里自己登录/点验证，我不碰账号密码也不过验证码**，并且这类原因**禁止降级到桌面视觉**（否则 AI 会去真点用户的任务栏）。
5. **模型写元素名不写引用号**：实测 `click_ref「最新视频」`。`_resolve_by_name` 在清单里唯一命中才认领，多命中/长得像引用号（`e12`、`#3`）都不猜。本次顺手修了 trace 自身的坑：`ref` 在拼消息前就被换掉了，日志打成「e15」认领了「e15」，看不出模型原话——现在先记 trace 再换。
6. **xpath 过期但元素还在**（3.25 遗留的最后一厘米）：抖音主页的作品网格在快照之后整块重建，DOM 路径全变，`click_ref` 连报三次「目标元素已不在页面上」，27s 内一轮也推不动。新增 `_relocate_by_name(frame, rec)`：`get_by_role(role, name)` 命中唯一才用，退到 `get_by_text(name, exact=True)` 同样只认唯一，多命中一律维持 `REF_EXPIRED` 让上层重新快照——**猜错的那一下可能不可逆，所以宁可少做一步**。前提：`refs` 里得存 `role`（原来只存 xpath/tag/name/bounds）。另一半是**xpath 还解析得动但已经指向别的卡**：网格中间插一张卡，`div[3]/a[2]` 就换人了，这比 count==0 更阴——用 `_name_stale(快照名, 实时 inner_text)` 认出张冠李戴，认出后同样只接受唯一同名重定位，判不动（名字短于 4 字）就照原样点。点前那次实时文本复核（不可逆闸）在两种情况下都对**最终**那个元素生效。
7. **播放类任务要有客观闸门**：模型和 `/browser/judge` 都一度把「已进入罗永浩主页」判成完成。现在所有成功出口都过 `PlayingGate`——任务像"播放"就必查 `browser/verify {"video_playing": true}`，读不到或在放都照实说；`MaxRounds` 5→7（抖音实测 5 轮不够，7 轮约 70s，仍在 120s 硬超时内）。

**真机测量**：E2E 用**源码 agent + 独立 LOCALAPPDATA**（`%TEMP%\qiang-e2e-lad`，端口 17799）跑，避免和用户那台在跑的 App 抢 `chromium-profile` 这把文件锁。全新 profile 等于收件人首启：5 轮 / 9 个动作 / 49.99s，最后诚实停在登录墙（抖音没登录就是不给看，这是预期结局，不是回归）。已登录 profile 的上一轮（27s / 3 次 `REF_EXPIRED`）正是第 6 条要治的对象，**只能在安装版里当着用户验**——见下。

**部署侧的两个坑（这次真的验过，别再靠猜）**：① `grep -a browser.run_steps 某个.dll` 永远是 0 命中——.NET 字符串字面量存的是 UTF-16LE（#US 堆），要按 Unicode 解码再数；另外 apphost `QiangAssistant.exe` 里本来就没有工具字符串，代码在 `QiangAssistant.Tools.dll` / `.Core.dll`。② `pack/freeze-agent.ps1` 现在会拿 `agent/*.py|*.txt` 与 spec 的最新 mtime 和冻结产物比，**旧了自动重冻**并打印改动文件——3.25 那轮"改了没生效"的根因就是忘了这一步。


### 3.27 抖音这次真的播起来了：DOM 快车道第三轮（2026-09-25 傍晚，接 3.26）

同一句话跑到第 6 次，结局从「停在搜索结果页、说没检测到播放」变成 **14,992ms / 2 步 / 0 次截图，视频在放**（`browser/verify` 回 `paused:false, t:9.3, dur:389`，截图 `AppData\Local\QiangAssistant\shots\browser_1790325174.png`）。中间是五个各自独立的原因，全部由真机日志倒推：

1. **快照只认标签，抖音的结果卡片就没有标签**（这一条最致命）。`SNAPSHOT_JS` 原本只收 `a/button/input/[role=…]`，抖音综合搜索结果页整屏卡片是 `<div onclick>`，快照回来**只有 10 个节点**（搜索框、页脚那排链接）。规划器看不见结果，就一轮一轮回去填搜索框——用户看到的"点了 5 次什么都没发生"。现在加第二遍收集：`cursor:pointer` 且尺寸够大的 div/span/li/img 也算，role 记 `clickable`。三条收敛规则缺一不可：**只留最外层容器**（里面的标题 div 没有 pointer，收最深层会收到封面上的时长角标，卡片全叫「00:31 2953」）、**名字取最长的一行**（第一行是点赞数/时长，截断后标题就没了）、**和已收集的名字去重**（同一入口往往既有一条 `<a>` 又有一层 div，抖音左导航整排重复，把清单挤满噪音反而盖住结果卡片）。Bing 那种规范页面这条不会多收（实测 61 节点、clickable 0 条）。
2. **没有名字的节点整个不进清单**。模型面对一条 `「」` 只能瞎猜，实测连着点两次空名字链接，每次点击都"成功"、页面没动，三轮就这么烧掉。
3. **模型把 `e33` 写成 `33`**（漏前缀），`filter_plan_steps` 判成"清单里没有这个引用号"，那一轮只排了一步、直接空转。`_resolve_by_name` 现在对纯数字补一次 `e` 前缀，补不上仍算没命中，**不会退回去按名字猜**。
4. **抖音首页的搜索框是个陷阱**：填了跳 `/jingxuan`（另一个页面），再填才到 `/jingxuan/search/…`，每跳一次就得重快照，实测 5 轮在路上。结果页有稳定网址，于是加了 `_SITE_HINTS` + `_site_hint()`：任务原文或当前 URL 里点名「抖音」，就把 `https://www.douyin.com/search/<关键词>` 连同"别走搜索框"一起写进这轮的用户消息。**提示要在冷启动那一步就给**——等进了错页面再说已经晚了。
5. **`open` 返回得太早**：`_goto` 等 `domcontentloaded` 就回，而抖音的结果区是之后用 XHR 渲染的，此刻快照只有页脚那排链接，模型照着页脚点了「网络谣言曝光台」。追加 `wait_for_load_state("networkidle", timeout=3000)`（等不到就算了，不卡住）。
6. **`video_playing` 只看了第一条 `<video>`**：抖音 DOM 里同时挂着当前这条和预加载的下一条，`querySelector('video')` 拿到的常是没在播的那条——视频明明在放，校验回 `paused:true, t:0`，整轮被判失败（3.26 第 7 条那个闸门自己就是假阴的来源）。改成逐条看（最多 8 条），**有一条在播或已播到中途就算成**，并把每条的 `w/h/t/dur` 回传进 `detail` 以便下次再猜。
7. **模型说 finish 而闸门没过时，先反馈再重来一轮**：抖音实测它点了个筛选标签就 `finish`。`finish` 分支现在若判定是播放类任务且 `Playing()` 为假，把「页面检查：还没有视频在播放，要点真正的视频卡片」塞进 history 并重新规划（`playbackNudged` 只给一次机会，不会来回拉锯）。

另外补了 3.26 之后的两条：历史里的引用号现在带标注（`e29（旧清单的号，已作废）` / `e5=罗永浩 的主页`），模型抄旧号这件事在提示词第 2 条里明令禁止；整页人机验证（抖音「验证码中间页」，DOM 0 元素）由 `_is_challenge` + `BrowserRunFlow.IsChallenge` 在快照这一步就停手，6.7s 说实话，不再空转到轮数烧光。

**还差的那一厘米**：点的是综合排序的第一张卡片，不保证是「最新」那条——要真按时间排序得点「视频」页签或筛选项，这是规划器该学会的一步，不是快照的问题。**安装版里还没有这一批**（装的是 3.26 那轮），要落地必须重冻 agent + 重出安装包。测试：`dotnet test` 563 全绿，`agent/test_browser_guard.py` 九道自测全绿。

#### 3.27.1 同一句话再跑五遍，又倒推出五个独立的原因（同日更晚）

上面那句验收并不稳：换一次跑就换一种死法。逐个倒推，五个都是独立的 bug，且**每一个都会把已经做成的事报成失败**：

1. **判定器会把正在播放的弹层说成「搜索结果页」**（dy20）。`/browser/judge` 回 `done:false`，同一时刻 `/browser/verify` 回 `paused:false, t:24.6, w:1912, h:864`——DOM 说有、判定器说没有。以前只拿判定器的话当事实，于是用户面前在放视频、小秘回一句「还没到目标」。现在四个失败出口（`RestartsFromScratch`、`IsStuck`、轮数烧完的两条）之前都加 `PlayingProvesDone`：播放类任务以 DOM 真在播为第二证据，判成完成并写清「判定器说没完成，但页面里确有视频在播」。
2. **`intercepts pointer events` 被当成登录墙**（dy21）。这一句只说明"有东西盖住了这一层"：抖音的登录面板是这种，**视频弹层挡住背后的搜索卡片也是这种**。照它报登录墙就把用户支去登录一个根本没让他登录的页面（那次截图里视频正在放，屏幕上没有任何登录框）。现在 `LooksLikeLoginWall` 只认登录/扫码/验证码字样，`intercepts pointer events` 单独出现改判 `BlockedByOverlay` → 重新快照再规划。
3. **`new_tab` 从 Python 一路传到 C#，却没人接**。抖音搜索结果卡片是 `target=_blank`，新标签页里视频已经在播，而 URL 的 origin+path 一模一样（只多了 `modal_id` 查询串），`Navigated()` 只看 origin+path 所以判「没跳转」——规划器以为那一下点空了，连着换三张卡片、各开一个标签页。现在 `new_tab:true` 直接重规划。
4. **点完之后的空快照当场报失败**。新标签页刚冒出来还没渲染，快照 0 节点，旧代码在 `actionsRun > 0` 时立刻回「页面在后续步骤读不出结构」——那一步其实已经做成了。现在只要做过动作就先等 1.2s 重拍，最多三次（`retry_after_ms` 沿用组件建议时长），读到东西就把预算还回去。
5. **弹层过滤自己把自己判空**（改 3 时踩的）。给 `SNAPSHOT_JS` 加「只收铺满视口那一层」之后，抖音视频弹层里只有一个**没名字的 `<video>`**，被 `if (!name) continue` 全丢掉 → 整页清单变成 0 节点，`Frame.evaluate` 甚至因为漏写 `return` 直接抛 `Cannot read properties of undefined`。现在收集包成 `collect(scopeRoot)`：弹层内不足 3 个可点元素就不启用过滤，过滤后仍收出 0 条就退回整页重收一遍。**教训：改快照必须真机跑一次 `curl /browser/snapshot` 看 `node_count` 和 `snapshot_errors`，语法能过不等于能收到东西。**

另外把抖音结果页的坑写进了 `_SITE_HINTS`（按 URL 命中，只在 `/search/` 页给）：名字带时长（`01:16 …`）的 link 才是视频卡片，`综合/视频/用户/时长` 那排是筛选标签，顶部人物卡会跳去百科——实测 glm-4-flash 三样都点错过，写给它之后它开始自己点「最新发布」。

**测到的最好成绩**：弹层已经开着的情况下重跑同一句 **16,601ms / 1 步 / 0 截图**，走的是新加的 DOM 事实收束；干净冷启动仍会因规划器把卡片认成相关搜索而失败（49,978ms，最后停在 `search/罗永浩多宝鱼`）——这是模型选点的问题，不是车道的问题。测试：`dotnet test` **565** 全绿（新增登录墙负例 + 浮层重规划两例），`test_browser_guard.py` 九道自测全绿（站点提示多一条结果页断言）。

#### 3.27.2 冷启动终于稳定：又倒推出七个原因（2026-09-25 深夜～09-26）

3.27.1 那句"干净冷启动仍会失败"这一轮被跑穿了。最终验收：**同一句话冷启动 59,854ms / 7 步 / 0 次截图 / `dom_lane:true` / `success:true`**，截图 `shots\browser_1790404531.png` 里弹层确实播放着罗永浩的视频（URL 带 `?modal_id=7688783139217078970`）——DOM 事实收束这次是**真阳性**。中间七个原因，全部独立：

1. **快照收了"有盒子但点不动"的节点**（dy 第 7 次跑）。抖音结果列表里没滚到的卡片被 `content-visibility:auto` 整棵跳过：节点自己的 `getBoundingClientRect()` 有尺寸、computed `visibility` 也正常，快照照收，`click_ref` 却等满 8 秒报 `element is not visible`。现在 `SNAPSHOT_JS` 用 Playwright 的同一判据 `el.checkVisibility({contentVisibilityAuto:true})` 过滤（交互标签遍和 `cursor:pointer` 遍都过滤）。C# 侧 `BlockedByOverlay` 同时认这句，判成"重新读页面"而不是失败。
2. **规划器一次排 8～31 条 `click_ref`，重放就一路点穿结果页**。抖音卡片是 in-page 弹层，`Navigated()` 只看 origin+path，只多个 `?modal_id=` 判不出来 → 前面排的第二、三条点击继续拿**旧清单**去点第二、三张卡片。两道修：`BrowserRunFlow.ClickMoved(before, after)`（点击后网址**任何**变化都算动了页面，立刻重规划；网址完全没动的展开菜单/切 tab 仍留在快车道连着执行，不折返快照）+ `filter_plan_steps` 里一轮最多 2 次 `click_ref`。
3. **`max_tokens` 砍断了计划 JSON，整句话当场失败**。以前 `extract_json` 直接 `raise ValueError("JSON 未闭合")`。新增 `_salvage_truncated`：扫字符串/括号栈，只在"某个成员刚好写完"的位置截，补上闭合括号，取**最靠后**的可截断点（保住最多步骤），半截字符串不猜。`plan()` 仍保持 `max_tokens=500`——8 步闸门在那儿，长计划本来就没用。
4. **我自己写的站点提示就是那个死循环的起因**。提示里写了「先点筛选里的『最新发布』」，模型就在 `?type=general` ↔ `?type=video` 之间来回切了 4 轮。删掉这句，改成直接 `open https://www.douyin.com/search/<关键词>?type=video` 一步到视频结果页，并把「一轮只排一张卡片」「那一排是筛选标签别点」「名字以时长开头才是视频卡片」写进结果页提示。**教训：给模型的提示要么给能直接 open 的网址，要么别给；给一个需要它自己点出来的路径，就是在给循环发许可证。**
5. **看得见的节点没排在前面**。抖音结果页清单前 30 条里有 16 条是页脚备案/协议链接（挂在文档最底下、屏幕上根本看不见），模型从上往下读，就把"第一条视频卡片"对到人物卡的「关注」按钮上。`collect` 结尾按视口分区（`onScreen` 优先，**不丢节点**——表单里没滚到的输入框照样要点，只是排后面）。
6. **慢的跨站新标签页检测不到**。`_settle_after_click` 的 6×0.2s 循环遇到"标签页已经存在但 URL 还是空"就直接放弃，于是 `✓ click_ref` 报"没跳转"，而 baike.com 其实几秒后开了。现在记下 `pending`，额外做一次**有界**的 `wait_for_load_state("domcontentloaded", timeout=6000)` 再返回 `new_tab`。快的普通点击路径没动，不多付延迟。
7. **端口/settings 被上一轮调试留下的 agent 劫持**（复确认，见 3.26）。`chromium-profile` 是单实例的：**换 agent 之前必须先 `POST /browser/shutdown`、再杀掉残留 msedge**，否则新 agent 起不来、旧 agent 拿着旧代码答题，看起来像"改了没生效"。`kill-ai-browser.ps1` 就是干这个的。

顺手两条环境坑（这一轮又踩）：CLI 的 `--params` JSON 用 PS 5.1 拼字符串会被吞（`JsonException: 't' is an invalid start of a property name`），必须走 `ProcessStartInfo` + `\"` 转义；子进程 stdout **必须显式设 `StandardOutputEncoding = UTF8`**，否则 PowerShell 按 GBK 解码，把乱码认成一个根本不存在的错误码 `AGENT_UNREACHABLE`（为此白 grep 了半仓库）。反过来，PyInstaller 的 PYZ 是 zlib 压缩的，**对 `tools\agent` 做字节 grep 证明不了任何事**；要验证安装版里的 .NET 侧改动，用 UTF-16 串搜 `QiangAssistant.Tools.dll` 加上行为证据。测试：`dotnet test` **570** 全绿（新增 `ClickMoved` 5 例、"element is not visible" 归入浮层重规划），`test_browser_guard.py` 判定表 38/38 + 计划闸 19/19 全绿（新增截断救援、2 次点击上限、站点提示三条断言）。

**留下的那一厘米**：第 2 轮点 `e19` 报了 `✓` 但弹层没开（抖音第一次点卡片有时只选中），第 4～5 轮才靠 DOM 事实收束——多花两轮，但没点穿。

#### 3.27.3 这批改动已经装进安装版（2026-09-26 下午）

重冻 agent + 重出包（`.pack\out\QiangAssistant-Setup-0.9.0.exe`，403.7MB，SHA256 `81C0CCEA…9156B5`），关闭旧实例后静默安装、重启，**在安装版里当着页面事实重跑同一句**：`success:true` / **56,130ms / 6 步 / 0 次截图 / `dom_lane:true`**，`/browser/verify` 回 `url=…?modal_id=7685302266043433097&type=video`、`paused:false, t:23.4, dur:229, 1912x864`，截图 `shots\browser_1790405266.png` 里是 @餐观局Pro 那条罗永浩相关视频在 00:29/03:49 播放——**安装版真做到了，不是源码构建的功劳**。日志里这一批的新字符串都在（`在页面上点不动（被浮层挡住或已经不在原位）`、`判定器说没完成，但页面里确有视频在播`），端口 17777 由随包的 `tools\agent\qiang-agent.exe` 持有。

三条回归同时过：
- **语音输入照常**：`tools\gui.ps1 hold <x> <y> 0 700`（注意 hold 的毫秒是第 4 个位置参数 `$y2`，写成三个参数会 `held 0 ms`）按住小秘上半部 → 日志出 `语音输入开始（外部输入法按住说话（保持 ctrl+win））`，UIA 里 328x208 的采集窗带「确定/取消」和「按住小秘上半部说话」提示，点「取消」干净关掉，没有执行任何命令。`voiceMode/voiceHotkey/voiceTriggerMode` 三个键随 `settings.json` 原样保留（安装前后 SHA256 一致），包内 `faster_whisper`/`ctranslate2` 残渣 0 个文件。
- **源文件字节不变**：4 个靶子（jpg/zip/mp4/docx）各转两遍，SHA256 前后全一致。
- **二次拖入不产生 `_小秘_小秘`**：输出目录只有 `X_小秘/`，第二遍落在里面叫 `… (2).ext`。

另外两条实测事实值得记：`/browser/shutdown` 在**空闲**的 agent 上 0.2s 就回 `{"closed":true}`（3.27.2 那次 60s 不返是因为当时有任务在跑）——#42 接进退出路径时别按 60s 等，给 3～5s 足够。这台机器的系统代理当前 `ProxyEnable=0`（直连 douyin 200/0.5s，走 7890 失败），所以用户双击启动不需要 `QIANG_BROWSER_PROXY=direct`；验收完要用**不带任何环境变量**的方式把 App 重新拉起来，别把自己脚本里的 env 留在用户机器上。

### 3.28 微信全屏（最大化）两连修：字进不了输入框 + 多结果不再停下（2026-09-26，用户点名两个名字复现）

用户报两条：**①「全屏状态下明明搜到了人，文字却没打在输入框」（给了 张三 / 李四 两个靶子）；②一个名字搜出多个联系人时应默认最上面那条（微信按「最常使用」排序），同名多人（如 王五）也不该再停来说「匹配到多个联系人」**。两条都已真机过。

根因不在输入，在**读回**——三条都是「左列/输入面板是固定像素，任何按窗口宽/高算的带在全屏时整体错位」：

| 证据（PrintWindow+OCR 实测，1920x1032 客户区） | 修复（`WeChatSkill.cs`） |
|---|---|
| 聊天标题「张三」x=321~357，而核验条带左界写死 `0.245W`=474 → 标题永远在带外 → Unreadable → 「核验不过绝不输入」 | `ChatColumnLeftRel(winW, searchCxRel)`：以**搜索框占位符中心 x**（实测 111，它就在固定宽的左列里，天然抗 DPI/抗拉伸）为锚，取 `min(锚×2.6, 旧比例)`；无锚点时数值与旧行为一字不变。`OpenChatAsync` 把已经算过的锚点透传给 `VerifyChatTitle` |
| 输入面板贴**窗底**固定高（实测输入框 y=900~985，工具条 1010），旧点位 `0.81H`=849 点在空白消息区 | `InputPanelBandRel` / `InputClickYs`：底部锚定为主、旧比例降为兜底点位，**每个点完立刻读回，读到字才算写进去**，三个点全空就存档截图并诚实报「未确认写入」 |
| 草稿「验收测试：这行字不会发送」实测 x=327~502（中心 **0.216W**）、y=908~928、conf 1.00 —— 截图里明明白白在框内，`ReadDraftAsync` 却读回空 | 两处：①`ReadDraftAsync(expect)` 先按**内容命中**在底部带内任意 x 找；②旧比例带左界同样换成锚点值（原来写死 0.25W，全屏会把左对齐草稿整个滤掉 → SendAsync 误报「已发送」） |
| **最阴的一条**：`ReadDraftAsync` 为排掉右下角「发送」按钮，滤掉**任何含「发送」二字**的文本行 —— 我的验收句子正好以「不会发送」结尾，于是三次点位的读回全被判空 | `IsSendButtonLabel(text, cxFrac)`：只有落在窗口右侧（≥0.85W，按钮实测 0.98W）的含「发送」文本才是按钮。有单测锁住 0.216W 的草稿与 0.98W 的按钮 |

多结果的取舍（②）：`SearchContactsAsync` 给每个候选带上浮层行序 `order`，`ResolveContact` 改为 **精确同名 > 唯一领先模糊 > 否则取 ≥0.6 里 order 最小（最上面）那条**，不再返回「匹配不唯一」；被代选的那条一律带 `note=fuzzy`（+`multi=N`），`MultiPickNote` 把「替你选了谁、为什么、按 Enter 前请核对」讲明白。**安全线没动**：非唯一精确同名一律停在 `NEEDS_CONFIRM`，发送那一下仍由人按。

真机验收（CLI，登录态微信，全屏 1936x1048）：`prepare_message 张三` ✅ 一次点位 `(864,919)` 读回通过；`prepare_message 李四` ✅ 同；`open_chat 王五` → 4 个候选，取**精确同名**那条（可选序号 4，按 3 次 ↓），核验详情带「按搜索框锚点定位聊天栏」，不再报「匹配到多个联系人」；`open_chat 王五094` 场景 → 3 候选取最上面并说明。窗口恢复为**用户原来的最大化状态**，两处测试草稿已用 `wx_clear_draft.py`（点输入框→Ctrl+A→Delete，绝不按 Enter）清空并 OCR 复核为「按住鼠标 语音输入文字」空占位符。窄窗口（896x644，状态=normal）同轮回归通过——锚点缺失时数值与旧实现一致。

顺带清掉一个隐患：`pick.GetValueOrDefault("note") == "fuzzy"` 是 `object` 与 `string` 的**引用比较**（CS0252，靠字符串驻留侥幸成立），三处统一换成 `IsFuzzyPick`。`VerifyChatTitleAsync` 实际无 await，改名 `VerifyChatTitle` 并去掉 async（消掉 CS1998）。测试 570→**575** 全绿（新增 5 例：聊天栏左界锚点、输入点位贴底、输入横带、发送按钮识别、以及 ②的三条解析用例）。

### 3.29 录屏动态缩放：点击/打字处微微放大 30%（2026-09-26，用户一句「能不能微微放大30%这样子」）

录屏原来是一条平铺的 1080p，观众根本看不见鼠标点了哪里。现在停录时**另存**一份 `录屏_…_缩放.mp4`，原片一个字节都不动（回归线：源文件不变）。

三段拆开，前两段是纯函数：

| 层 | 文件 | 干什么 |
|---|---|---|
| 采样 | `Media/InputEventSampler.cs` | 录制期间 30Hz 轮询 `GetAsyncKeyState` 取鼠标左/右/中键与「会打字的那些键」的**按下沿**，配 `GetCursorPos`，记成 `(秒, 类型, 画面内像素)`。**不用低级钩子**：钩子要消息泵、拖慢全系统输入，而放大只需要「哪一刻、哪个位置有动作」。坐标减掉录制区域左上角，副屏上的动作直接丢弃（`e.X<0||>=W` 不进规划） |
| 规划 | `Media/ZoomPathPlanner.cs` | 事件→关键帧：间隔 <1.5s 的动作并成一簇（连着打一串字只放大一次），每簇 1.0→1.3（0.25s 推入）→ 停 1.2s → 0.35s 退回全景；簇数超过 16 时**留最忙的几处而不是最早的几处**；再把关键帧序列化成 zoompan 的 `z/x/y` 三条**按 `on/30` 分段的线性插值表达式** |
| 执行 | `FFmpegService.BuildZoomArgs` + `FFmpegRecorder.BuildZoomAsync` | 二压一遍。`win.stop_recording` 里 await 它，进度条走的是 ffmpeg 的 `time=` |

三个必须记住的硬约束：

1. **滤镜只能整条内联走 `-vf`**。随包自带的 ffmpeg nightly（N-126782）已经不认 `-filter_script:v` / `-filter_complex_script`，报「Option not found」。于是整条滤镜是命令行参数，Windows 上限 32767 字符 —— 这就是簇数要封顶、且 `filter.Length > 24000` 时诚实放弃缩放（只交原片）的原因。
2. **`zoompan` 用 `on`（输出帧号）而不是 `t`**，配 `d=1:fps=30`，帧数一帧不少：真机 302→302 帧。窗口左上角 `x = clamp(cx - W/z/2, 0, W - W/z)`，倍率为 1 时恒等于 0，所以全景段看不见任何平移；贴底点击时 y 被夹住，任务条仍在画面里。
3. 缩放版的时长元数据会比原片短零点几秒（gdigrab 的容器时长本来就偏大），**以帧数为准**判等价。

真机验收两轮。**开发版 CLI**（`record --seconds 10`）：录制期间用 `drive_clicks.py` 在纯壁纸空白处点两下 + 桌面焦点下按 5 次退格，`t=1.0s` 全景与 `t=3.4s` 放大对照，橙球从 (1832,335) 落到预测的 (1806,170)，鼠标从静止位跟到点击点；`t=8.8s` 贴底点击 (700,960) → 画面右下被夹住、任务条保留。安装版再走一遍真实入口（重装后右键小球→开始录屏→同样三个动作→停止录屏）：气泡出「录屏已保存。缩放版把点击和打字的地方放大了。」，两份文件 1120→1120 帧，`settings.json` 仍是 805 字节、`recordingZoom` 不落盘即走代码默认 true。设置里「通用→录屏动态缩放」可关，关掉就完全退回旧行为。测试 575→**589** 全绿（`ZoomPathTests` 14 例：无动作不出片、太短不出片、合并、两段之间退回全景、越界夹取、副屏丢弃、留最忙不留最早、滤镜长度、除零、帧数不越片长）。

### 3.30 录屏缩放第二批：缓动、真锐化、以及一个把镜头拖慢 2.5 秒的丢帧 bug（2026-09-26）

用户反馈「缩放有点不太丝滑，画质有点太模糊」，并问要不要加动态模糊/框选跟随。先查市面做法（见 `memory/qiang-recording-camera-research.md`），结论是：**丝滑 = 分段缓动（两端速度为 0），清晰度 = 别把缩放段和全景段用同一套编码参数**；动态模糊要按层用速度驱动，框选该当「区域目标」而不是连续跟随 —— 这两件留给第二批，用户当时只批了第一批。

改了四处（全在 `Media/ZoomPathPlanner.cs` + `Media/FFmpegService.cs`，测试 589→**593**）：

1. **线性插值换余弦缓动**：`v0+(v1-v0)*0.5*(1-cos(PI*u))`，z/x/y 三条通道、每一段都换。选它是因为两端导数恰好为 0，段与段接起来不会「匀速冲进急停」—— 那正是旧版唯一的抖动来源。实测峰值加速度突变 28.6‰ → 12.7‰/帧²。代价是中段速度更高（同一段时间走同样的距离），所以推入/退出从 0.25/0.35s 放宽到 **0.35/0.45s**（缓动下这段只有 7~10 帧会显得「弹」）。
2. **终编 `veryfast`/crf23 → `medium`/crf18**。录屏那一路**不动**（实时采集不能冒丢帧的险，有单测钉住）。同一母带、同一组关键帧的真机 A/B：成品边缘能量从「理想值（同帧 crop+lanczos）」的 **93% 提到 103%**，与理想点的结构相关 0.997→0.999。
3. **门控 unsharp**：`…,unsharp=5:5:0.15:5:5:0.0:enable='between(t,a,b)+…'`。只锐化放大段 —— 全景段 zoompan 本来就是 1:1 拷贝，动它就是无中生有。`ZoomedWindows()` 负责算这些窗口。0.15 是实测拐点（0.1 恰好补平，0.3 起笔画发毛）。
4. **`fps=30` 前置（这条是挖出来的真 bug，也是「不丝滑」里最要命的一半）**：gdigrab 会丢帧，实测 55.7 秒的母带只有 1597 帧 = **28.65fps**；而 zoompan 的表达式一律按 `on/30` 当时间用。结果成片被压成 53.2 秒，**镜头比画面里的动作最多早 2.5 秒**，而且越往后越早。修法就是在串最前面挂一个 `fps=30` 把丢掉的帧复制回来。修完：母带与成片同为 81.067s，六个放大窗与六次点击的间隔（13/2/13/14s）逐一对齐到 0.05s 内。
   > **3.29 里「缩放版时长元数据会偏零点几秒，以帧数为准判等价」那句是错的** —— 不是元数据抖动，是真实的 4.5% 时间压缩，帧数相同恰恰是症状。

顺手否掉两个社区流传的做法（都实测过）：**「先放大再 zoompan」**（预放大 2×/4× 再走 zoompan）对清晰度没用，84.3%/84.0%，它治的是抖动不是糊；**超采样 zoompan 的输出**（`s=1440p/2160p` 再 lanczos 缩回）反而降到 80.4%。zoompan 内部重采样写死双线性、不暴露 `flags`，**它的天花板实测就是 88.9%**（qp0 无损时的相对清晰度），所以想再清楚只能换滤镜链，不是换参数。

耗时：12s 片子二压从 11× 实时降到 **6.2~7.4×** 实时（约 2 秒），停录后等得起。

真机验收（安装版覆盖安装，`QiangAssistant.Tools.dll` 里查到 `fps=`/`,zoompan=z=`/`unsharp` 三串确认装到了）：球右键→开始录屏→`drive3.py` 在四个远端坐标 + 一次停止时的右键，共 6 个动作→停止录屏。成品 2432 帧 / 81.067s / 17.9MB（母带 3.3MB），`history.jsonl` 两条 `win.stop_recording` 都带 `_缩放.mp4`。回归线：`settings.json` 仍 805 字节未变、源 png sha1 不变、二次转换只出 `样本_小秘/样本_rotated_rotated.png` 不出 `_小秘_小秘/`。留了一份样本在 `%USERPROFILE%\Videos\QiangAssistant\录屏_20260926_185235_缩放.mp4`，其余测试录屏已清。语音那条没动过代码路径，也没在无人值守时去点录音窗口的「确定」，**本轮未真机复测**。

### 3.31 录屏缩放第二批收尾：框选当区域目标 + 动态模糊（2026-09-26，`tmix` 门控会串色所以改走时域超采样）

3.30 结尾留的两件（动态模糊、框选跟随）这轮做完。测试 593→**600**。

**框选：区域目标，不是连续跟随。** `InputEventSampler` 原来只把左右键按下当一次点击，现在按住左键期间一路累积拖过的包围盒，松手时按位移判定：`max(w,h) >= DragMinPx(24)` 记一条 `InputEventKind.Selection(X,Y,X2,Y2)`（时间戳取**松手**那一刻，因为被框选的东西是松手才生效的），否则退回普通点击、且时间戳取**按下**时刻。点击的判定也顺手扩了：中键/右键和左右键的「按下边」都算（`InstantClickKeys`），松手不再重复记。`Finish()` 会把没收尾的悬空拖拽结算掉，避免停止录屏时最后一段框选丢失。规划侧 `ToCluster` 对框选取**多个框的并集**、镜头中心落在矩形中心而不是鼠标点，倍率由 `FitZoom` 反推：`min(宽/(w+2·pad), 高/(h+2·pad))` 夹在 `[1, MaxZoom]`，`pad = SelectionPaddingPx(48)`（贴边放大看着像裁切）。两条护栏：整屏框选其实是「全选」，算出来倍率≈1，`clusters.RemoveAll(c => c.Zoom <= 1.001)` 直接丢掉，白白占滤镜长度；`SelectionRect` 把坐标夹回本画面，跨边界的能救，整块落在副屏的直接不参与规划。

**动态模糊：本想给 `tmix` 挂 `enable`，结果撞上 ffmpeg 的 bug。** 计划是 `tmix=frames=N:enable='between(t,a,b)'` 只糊镜头在动的那零点几秒。实测这个 nightly（N-126782）**只要 tmix 带上时间线门控，输出帧直接串色 —— 均值 R15/G177/B8，门内门外一样坏**；不挂门控就完全正常。所以换成**整条时域超采样**：

```
fps=90,zoompan=z='…':x='…':y='…':d=1:s=1920x1080:fps=90,tmix=frames=3,fps=30,unsharp(门控)
```

`MotionBlurSamples=3`（2 太淡、5 会把推近途中的小字彻底抹掉；<2 即关闭，单测里用 `NoBlur` 走这条）。插值表达式的分母跟着换成 `on/90`。镜头停住的段落相邻子帧本来就一模一样，平均完仍是原帧 —— 实测 hold 帧逐像素相同，所以模糊**自己只出现在真正推近/退回的那段**，不需要门控。**诚实的代价：屏幕内容自己在动的时候也会被拖影**（比如 A 窗口在流式吐字、B 区域被放大），这跟 Screen Studio 的行为一致，但用户如果嫌糊就是这个原因，不是参数没调好。

耗时（81s 母带、10 个簇）：30p 12.4s（6.5× 实时）→ 90p+mix3 **20.4s（4.0× 实时）**，帧数不变（2432）。停录后多等 8 秒，可接受。

真机验收两轮，都过：① dev CLI（`录屏_20260926_194025`）跑一次真框选，成片放大窗左边缘落在 ≈36px，对应**区域中心 775**而不是**松手点 1100** —— 证明 Selection 真的被认成区域；② 安装版覆盖安装后走球菜单（UIA invoke「开始录屏」/「停止录屏」，`录屏_20260926_195620`）：母带 402 帧 / 13.967s，缩放版 419 帧 / 13.967s / 16.1MB，时长逐字对齐（3.30 的 `fps=30` 修复仍然有效），`history.jsonl` 气泡文案已是新的「缩放版放大了点击、打字和框选的地方，转场带一点动态模糊」。13.0s 那一帧在 contact sheet 上看着发虚，取全分辨率单帧核对后确认虚的只有正在流式更新的 Qoder 文本区，静态的菜单/标题栏/桌面图标边缘锐利 —— 就是上面那条「moving content also blurs」，不是 bug。UI 文案跟着改老实了：设置页勾选框、`WindowsTools` 的工具描述和气泡都写明「点击/打字/框选」+「转场模糊」。

回归线（本轮）：`settings.json` 仍 805 字节、mtime 停在 Aug 30；源 png `b0f80870-…png` 仍 1625211 字节 / sha1 `e73ab6df…6b165e50`；`_小秘_小秘` 那条由 `OutputPlannerTests.cs:71`、`ImageToolTests.cs:665`、`EbookTests.cs:195` 三处单测钉住（600 全绿）。**语音仍未真机复测**：`QiangBallWindow.xaml.cs` 的 100-131/171-178 状态机这轮没动过（已逐行核对），但无人值守时不能点录音窗口的「确定」，所以只能算代码路径未受影响，不算验收通过。样本留在 `录屏_20260926_195620_缩放.mp4`，194025 那对是 dev CLI 产物、已删。

### 3.32 拖入文件的菜单收成分组（2026-09-26 夜，用户：「选项有点过于多了，同类的合并为一类」）

拖一张 PNG 进去原本平铺 **18 个按钮**，改比例的、转格式的、压缩的全混在一列，用户找不到要的。现在按 `FileCapabilityAction.Group` 分桶：**一个分类一个入口，点开才把成员插回原位置**（`FileMenuLayout.Arrange` → `FileActionWindow.MakeGroupChip`）。PNG 首屏从 18 个变成 **6 个入口**（压缩 / 调整画面 / 转格式 / 合成导出 / 转 PDF / 更多功能），视频的 5 个旋转项收进「画面调整」，和它们同处的还有改尺寸、改比例、加文字水印。

> 「插回原位置」这条第二天就被用户否掉了，改成左右两列并排，见 3.36。`FileMenuLayout.Arrange` 的分桶规则没动，变的只是 `FileActionWindow` 怎么摆。

三条不显眼但会咬人的规则，都写成了单测：

1. **只有一个人的分类要摊平**（`group.Count() < 2` 就退回散项）。折叠的本意是省眼睛，一个按钮也要点两下就是纯亏。
2. **「更多功能」永远垫底**，其余按组内最高分排序 —— 所以视频的「剪辑·调整」（含 100 分的截取片段）排在 95 分的「压缩视频」之前，而不是所有分类堆到尾巴上。插入点用 `IndexOf(chip)` 先算再加，`Count` 会把成员插到「更多功能」后面。
3. **折叠不许丢动作**：`Arrange` 前后的 `ToolId|Label` 多重集必须一模一样（`折叠不丢动作` 用 Theory 覆盖 Image/Video/Audio/Pdf/Ebook 五类）。

顺手补了一条整表体检 `EveryCatalogRowPointsAtARegisteredTool`：以前只按类型翻菜单，`onlyExt` 那几行（`.xlsx` 的转 CSV、`.csv` 的转 Excel、`.epub` 的三个动作）永远翻不到 —— catalog 写错一个 toolId，用户点到的就是「未注册的工具」。现在直接翻 `FileCapabilityCatalog.Rows()`：跳过诚实灰显的行（`file.ebook.convert/to_pdf` 压根没注册工具，这是设计而不是 bug，见 3.21），其余按行自己的 `OnlyExt`/`Multiple` 造描述符，要求**既露得了面**（`GetActions` 里能按 ToolId+Label 唯一命中）**也点得动**（`UnavailableReason != "工具未注册"`）。测试 620→**621**。

### 3.33 录屏第五批：镜头不再「放大—弹回全屏」，清晰度拆掉 zoompan 天花板（2026-09-26 深夜）

用户实测反馈：「点击了一下，会放大，然后又变成全屏，然后再点击，又会放大，跟随效果不如主流的 FocusTime 这类」。对着 Screen Studio、FocusTime 的行为读完之后，问题不在曲线，在**语义**。

**① 会话（session）代替单次事件。** 原来每个点击都排一段「推近→停→退回 1.0」，两次点击之间哪怕只隔 1 秒也会完整弹回全屏，看着就像抽搐。现在：间隔 ≤ `MergeGapSec(1.5)` 的簇并成一簇（原有），间隔 ≤ `SessionGapSec(2.5)` 的簇属于**同一次操作**，共用一次进出 —— 段内换目标走**平移**（`Push(to.T0, from…)` 再 `Push(to.T0+PanSec(0.45), to…)`，倍率不变只挪中心），退出只由**空闲**触发（最后一次交互之后 `HoldSec(1.35)` + `RampOutSec(0.55)`），片尾再补一帧 1.0。所以「点 A、点 B、隔 8 秒点 C」= 一次推近、一次平移、一次退回，而不是两套完整的进出。

**② 三条通道全用五次缓动。** 原来只有 z 走 `smootherstep`，x/y 是段间线性插值 —— 平移的时候画面匀速横穿、到点急停，这就是「跟手感硬」的来源。现在 z/x/y 每条段都是 `6u⁵-15u⁴+10u³`（两端一阶二阶导数为 0，段间接得上）。表达式只写 `u` 一遍：`st(0,u)` 存变量、`pow(ld(0),2)` 取，否则 16 个簇 × 5 次幂 × 3 条通道会把 Windows 32767 的命令行上限直接撑爆（`PlanToFit` 在 24000 字符处收敛，折半 `MaxClusters`）。单测按「真正变化的段数」数 `st(0,` 和 `ld(0)` 的个数，少一个就说明有一段退化成了匀速直线。

**③ 清晰度：`zoompan` 整个换掉。** 之前 3.30 结论「先放大再 zoompan」撞到了硬天花板 —— **zoompan 的重采样器是写死的 bilinear**，不接受 `flags=spline`。在 1.3× 下实测它的边缘能量只有一遍 lanczos 的 **96.4%**，也就是说无论怎么调参都追不上「裁一块窗口、用 lanczos 放大回原尺寸」。换链子：

```
fps=90,scale=w='<按帧的分段缓动宽>':h=-2:flags=lanczos:eval=frame,crop=1920:1080:x='<取景框X*倍率>':y='<取景框Y*倍率>',tmix=frames=3,fps=30,unsharp=5:5:0.15:…:enable='<放大窗>'
```

取景框坐标乘回倍率，因为 `scale` 已经在放大后的坐标系里了。`h=-2` 保持长宽比且保证偶数（实测与显式偶数高的平均绝对差 ≈0.7，肉眼无感）。全景段（倍率 1.0）宽度表达式退化成常量 1920、取景框落在 0,0 —— **一个像素都不动**，有单测钉住。

实测（真实录屏母带）：21.6s / 16.1MB 的片段，编码 6.4s（比 zoompan 链更快），全景段落逐像素平均绝对差 0.15–0.74、帧数 650、时长逐字对齐；81s、10 簇的最坏情况 15.2s 编完、滤镜 2933 字符、2432 帧、81.066667s。整链收益：**边缘能量 +4.3%，编码时间 +34%**。锐化阈值也跟着新链子重测了一遍（0→0.15 边缘能量 +9%，文字明显更挺；0.25 起彩色标签的边开始发硬），所以 `SharpenAmount` 保持 0.15，注释改成新数字。

**试过并且否掉的**：动态尺寸的 `crop`（w/h 逐帧变 → `Failed to configure input pad on Parsed_crop_1`，ffmpeg 根本不允许）；预放大 + zoompan（等于没换，天花板还在）；让 zoompan 直接输出大尺寸再缩（80.4%，更差）。

### 3.34 全量端到端矩阵：catalog 每一行真跑一遍（2026-09-26 深夜）

用户的验收标准是「每加的一项功能都能正常跑通」，所以这次不靠单测的假注册表 —— 把 72 行声明表导出成 JSON（反射读 `_definitions`，连 `Parameters` 和每列默认值），逐行喂给真实 CLI `run <toolId> --target … --params …`，目标是真夹具（含临时造的 `sample.xlsx` / `sample.pptx`，用 LibreOffice 从 `sample.csv` / `sample.pdf` 转出来），产物落 `Temp\qiang_e2e\<行号>_<toolId>\`。

**70 行跑完：68 行一次通过，2 行需要用户填字才出活（正常）。** 具体：

- 图片 17 行、音频 7 行、视频 21 行、PDF 11 行、Office 6 行、EPUB 3 行、压缩包/文件夹/杂项 5 行全部产出真文件；输出目录统一 `<原名>_小秘/`，**没有一个目标文件被改写**（前后 md5 全等）。
- 「a 变体（照 GUI 默认，只带列默认值）没产物」的 10 行，逐条看错误文案都是**该问的没填**：`请先填写宽或高（至少一边）`、`请告诉我截取哪一段：例如「截取前 15 秒」`、`请先输入水印文字`、`请先填写要提取的页码，例如 1-3`。b 变体把这些字段填上之后 10/10 全部产出。这不是 bug，是对的：这些行在 GUI 里就是 `NeedsInput`，参数层的「开始」在这些字段为空时不该让人混过去。
- 唯一当时跑不通的是 **`file.pdf_compress`（压缩 PDF）要 Ghostscript**：本机没有、安装器默认不带。所以它在装机版里是灰的、在 CLI 里是明确报错，不会假装成功。（这条当晚就翻篇了，见 §3.35：gs 已进包。）

### 3.35 装机版 GUI 验收 + Ghostscript 进包（2026-09-27 凌晨，用户 08:00 验收）

这一轮的目标不是加功能，是把上面三批改动在**装好的那份**上真跑一遍，因为用户的话是「确保在这里面的每加的一项功能都能正常跑通」。

**装的是哪份**：`.pack/out/QiangAssistant-Setup-0.9.0.exe`（0.9.0，未压缩 1404.3MB → 403.7MB，SHA256 `13EF04E7…61EF`），静默覆盖安装到 `%LOCALAPPDATA%\Programs\QiangAssistant`。验收用 `QIANG_DEBUG=1` + `QIANG_DEMO_MENU=<现成文件>` 在启动时弹拖入菜单，再用 UIA 点（见 §7 的验收工具条目）。

- **菜单分组（图片）**：`图片.png` 18 个动作收成 4 个分类条 + 更多功能(1)；点「调整画面」在原位置插回 4 个成员；「旋转·翻转」参数层给的是 顺时针90° / 逆时针90° / 180° / 水平镜像 / 垂直镜像；跑「开始」产出 `图片_小秘/图片_rotated.png`，**源文件 md5 前后一致**。视频 18 个动作 → 5 条。
- **镜头跟随**：录一段 59.8s 的（点击→打字→框选拖拽→闲置→再点击）。母带 1718 帧，缩放产物 1794 帧 = 59.8×30，**两边时长都是 59.800000s**，21.4MB。4×7 缩略拼图 + 四条 1080p 全分辨率横带证明：相隔 1s 的两次点击之间镜头**停在放大态平移**，不再弹回全屏，只有过了 `SessionGapSec` 的空档才退出；动态模糊**只出现在过渡帧**（t=21.0），保持帧（16.5 / 18.5 / 23.5）是清晰的。
- **语音回归**：装机版设置窗「语音」页照常渲染（微信输入法 / 按住快捷键说话 / ctrl+win / 150ms），`settings.json` 仍是 805 字节那份，没被安装器动过。语音本身**没法无人值守测**——采集窗那个「确定」按下去就是真按键，绝对不代点。

**Ghostscript 进包**：`fetch-engines.ps1 -IncludeGhostscript` 缓存出 39.7MB 的 `.pack\engines\gs`，`qiang.iss` 的 `#if FileExists` 分支自动把它塞进 `tools\gs`，`build-installer.ps1` 的 plan 里也会多打一行。代价是安装包多约 30MB，换来「压缩 PDF」从诚实灰显变成真能点——按「跑得通就值得付这个体积」的取舍，值。

但真跑之后发现两个必须写下来的事实：

1. **gs 会把已经压到位的 PDF 压大。** 47 页 / 4.34MB 的图片型报告，`/ebook` 出来 6.13MB，`/screen` 和 `/prepress` 也各自涨到 4.54 / 4.56MB——里面那些 JPEG 本来就在低质量档，gs 重排对象只会变大。反过来，6 张截图拼的 37.6MB PDF，`/ebook` 3 秒压到 **1.47MB（-96%）**。所以 `PdfService.Compress` 现在在返回前比一次大小：**产物 ≥ 源文件就删掉产物、抛「这个 PDF 压不动了（4.1MB → 5.8MB）：里面的图片本来就已经高度压缩……」**，绝不把更大的文件当「压缩完成」交出去。
2. **gs 10.04.0 的 NSIS 包是平铺的**，解压目录本身就是 gs 根（老版本才套一层 `gs10.xx.x`）。`fetch-engines.ps1` 原来只找子目录，直接 `没在解压结果里找到 gswin64c.exe`。现在两种布局都认，并且顺手排掉 `man`/`doc`/`examples`/`$PLUGINSDIR` 和那个 25MB 的 `vcredist_x64.exe`——**注意**：不带 vcredist 意味着收件人机器若缺 VC 运行库，`gsdll64.dll` 可能起不来；本机没装 vcredist 也能跑，所以这条只算已知风险，没在别的机器上验证过。

### 3.36 拖入菜单改成左右两列（2026-09-27 上午，用户：「点开就在原来的菜单上直接展开成竖排，连点两次很乱」）

3.32 那版分组是**在原位插开**的：点「剪辑·调整」把 5 个成员塞回它下面，再点一个分类就再叠一摞，面板高度乱跳、用户找不到北。用户给的方案很具体：「点击某个大菜单之后，在右边展开竖向的一列显示这个菜单下面的具体选项；其他的大菜单的选项显示在左边」。

`FileActionWindow` 现在的骨架（窗口宽度**没变**，还是 264，用户明确说过它已经够宽）：

- 按钮区 = 一个横向 `StackPanel` 装两列：`_primaryHost`（大菜单：分类条 + 高频散项）和 `_detailHost`（当前分类的成员，`Collapsed` 时不占位）。左列单独展开时独占 236 净宽，一分类打开就变成 106 / 8 / 122——右列给得宽一点，因为动作名（`顺时针旋转 90°`、`拼接成一个视频`）比分类名长。
- `ShowGroup` 只做三件事：`_detailHost.Children.Clear()` 后整列换成员、把上一个分类条的橙色高亮摘掉、`ContentExpanded?.Invoke()` 让 `BallController.PositionNearBall` 按新尺寸重新贴边。**点别的分类是换内容，不是叠加**，再点当前分类 = `HideGroup` 收起。
- 参数层和引擎提示不再往列里插，改成常驻在两列**下方**的 `_layerHost`（`ToggleLayer` 只换 `Child` + `Visibility`）：106/122 的小列塞不下 `起点（秒）` 这种字段，铺满 236 才好用。收起/换分类都会关掉它。
- 分类条的箭头从 `▾` 改成 `▸`——它现在往右开，不是往下开。

真机验收（`QIANG_DEBUG=1` + `QIANG_DEMO_MENU`，UIA 点 + 截图）：mp4 开「剪辑·调整(5)」→ 右列 5 个成员、左列 5 个入口都在；切「画面调整(8)」→ 右列整列换成 8 个成员且**没有一个标签被截断**、上一个高亮自动摘掉、参数层自动关闭；png 开「转格式(6)」→ 右列 转 JPG/PNG/WebP/更多格式…/BMP/TIFF；pdf 开「页面处理(4)」→ 右列 按页拆分/提取指定页…/删除指定页…/加页码…。参数层单独测了 mp4 的「截取片段…」：两列下方浮出 起点/时长 + 开始/收起，窗口从 300 长到 452 并重新贴边。621 单测仍全绿。

### 3.37 转格式改成无损优先 + 删掉码率这个多余参数（2026-09-27 中午，用户：「转格式之后视频体积被压缩了一半」「提取音频还让填码率，差得都不大吧」）

两件事都成立，而且根因是同一个：**转格式这一步本来不该重新编码**。

- 视频转格式原来无条件 `-c:v libx264 -crf 23 -c:a aac -b:a 160k`，mp4→mkv 这种只是换包装盒的操作也被重编一遍，所以成品凭空小一半、画质掉一档。现在 `BuildConvertArgs` 收 ffprobe 探到的编码名，两条流都能装进目标容器就整条 `-c copy`（实测 469,774B 的 mp4 → 468,718B 的 mkv，147ms）；只有一条不兼容就只重编那一条（`-c:v copy` + `-c:a aac`）；确实要重编时改走 **crf 18**（原来是 23），webm 的 VP9 从 crf 34 → 30，avi 的 mpeg4 从 qscale 5 → 3。
- 判据是白名单，探不到编码（没装 ffprobe / 文件读不了）一律当"不能拷"重编码：宁可慢，也别赌出一个用户打不开的文件。`CanMuxVideo/CanMuxAudio` 里 **空串 = 探测成功但没有这条流**（比如纯音频文件），算可以直拷；null = 没探到，不算。老容器 avi/wmv 永远重编码。
- 提取音频同理：mp4 里的 AAC 抽成 M4A 是最常见的一条路，以前也重编码成 160k，现在 `-c:a copy` 原音轨直拷。`AudioCanCopy` 要对一张 ffprobe 码流名 ↔ 编码器名的别名表（`mp3`↔`libmp3lame`、`vorbis`↔`libvorbis`…），直接比字符串是比不中的。
- **`bitrateKbps` 从 `file.video.extract_audio` 和 `file.audio.convert` 的 schema 里删了**，菜单不再问这个字段；工具侧仍读这个参数（`r.GetParam("bitrateKbps", 0)`），因为语音说「转成 128kbps」是真需求（TaskRouter 那条路由和单测还在）。缺省码率 160k → 192k。
- 图片转格式查下来只有 WebP 有问题：PNG/BMP/TIFF 走的路子本来就是逐像素无损的（PNG 的 quality 参数 Skia 根本不认），JPG 有损是格式本身的天花板。所以只补一条：**源是无损格式（png/bmp/tiff/gif）时转 WebP 走 `SKWebpEncoderCompression.Lossless`**，源是 JPG 时仍按画质 95 走有损（照片转无损 WebP 只是白胖）。单测用噪声图卡死：PNG→PNG/WebP/TIFF 必须 `PixelsEqual`，转 JPG 必须**不**相等（不许假装无损）。
- 结果话术跟着改了：直拷时回「已转换为 MKV（直接换封装，画质音质都没动）」，重编时回「源编码装不进该容器，已按高画质重编码」——用户从消息就知道这次有没有掉画质，不用自己算体积。

纯函数全部单测覆盖（`CanMuxVideo/CanMuxAudio/ConvertsLosslessly/ParseCodecs/AudioCanCopy` + 三个 builder 的分支），646 全绿（+25）。

### 3.38 菜单里被截断的字 + 名字里的「…」，悬停说清楚（2026-09-27 下午，用户：「像这些有省略号的，鼠标悬停是不是应该显示完整内容？不然看不清楚」）

先把两种「省略号」分开，它们长得一样但意思完全不同：

- **真截断**：列宽只有 106/122px，`转 TXT（一章一个文件）`（133px）放不下，被 `TextTrimming` 切成 `转 TXT（一章一个…`。
- **目录里本来就带的「…」**：`提取指定页…`、`删除指定页…`、`加页码…`——这是「点开还要填一项」的菜单惯例，字根本没被切。用户把它们当成显示不全，所以这一类不能只补全名，得补**它到底要填什么**。

做法（全在 `FileActionWindow.cs`，UI 层，没动 catalog）：

- `ColumnChip(text, hint)` 在 `SizeChanged` 里量一次：`FormattedText` 不限宽排一遍这段字，比按钮可用宽度（`chip.ActualWidth - 14`，14 = 左右 padding 6+6 + 边框 1+1）宽才算截断。**截了才挂「完整名字」的 ToolTip**——显示全了还浮一行一模一样的字就是坑 37 那个假重复按钮。
- hint 是另一路：带参数层的动作一律给 `点开要填：页码` / `点开要填：格式、清晰度、页码`（取 `action.Fields` 的 Label），灰显的仍给 `UnavailableReason`。这类提示补的是名字之外的信息，所以不截断也挂。
- 分类条：`▸` 从截断区里挪出来（DockPanel 右侧固定），名字再长也不会把「点开还有子项」这个记号挤掉；ToolTip 写成员清单 `转 TXT（2 项）\n转 TXT、转 TXT（一章一个文件）`，不用点就知道里面有什么。
- 标题行（最容易看不全的一行，`少年王 (抚琴的人) (z-library.sk, 1lib…`）挂**完整路径**；多文件那行挂全部文件名。ToolTip 内容用 `TextBlock{TextWrapping=Wrap,MaxWidth=300}`，不然长路径会把浮窗撑得比菜单还宽。

装机版实测四张悬停截图（`Temp\qoder-cli\hover_*.png`）：分类条成员清单、截断成员全名、标题全路径、`提取指定页…` → `点开要填：页码`。两列布局与 UIA 名字回归正常（646 单测仍全绿，没跑任何文件工具，源文件字节不变）。

### 3.39 图片的「转 PDF」回到转格式组 + epub 转 PDF 真的能转（2026-09-27 下午，用户：「图片这里的转为PDF不也是转格式吗，不应该放在更多功能里面呀；电子书里面的转PDF为什么不受支持？要么让它支持，要么把这个选项整个删掉」）

两条抱怨是**同一个机制**造成的，先讲机制再讲改动，否则下次改 catalog 还会踩：

`FileMenuLayout.Arrange`（`FileCapability.cs:38-67`）有两条规则会联合吞掉一行：①**组内成员 `< 2` 就把这个组拍平**成散项；②**散项里分数 `< CommonScoreCut(80)` 的收进「更多功能」**；带 `Group` 的行绕过分数闸门。图片那行 `转为 PDF…` 原本挂在 `group: "合成导出"`、分数 74：单图时「合成导出」只剩它一个 → 被拍平 → 74 < 80 → 掉进「更多功能」。所以**「图片转 PDF 是转格式」这句用户判断，在代码里表现为它被塞进了一个只在多图才有意义的组**。改动只有一行组名 + 改名对齐同组的 `转 JPG`：

- `file.image.to_pdf` → `"转 PDF…"`、`group: "转格式"`、分数 74 不变。单图菜单从此没有「更多功能」这一列（`FileCapabilityCatalogTests.单张图片的菜单里没有藏起来的转PDF` 用真实 `Arrange` 卡住）。

电子书那条更直接：**「更多功能」里躺着一行灰显的 `转 PDF`，写着需要 Calibre**——这是假按钮（用户能看见、点不动、还给了个本机装了也没用的理由）。按既有原则（诚实灰显只留给「格式本身做不到」的 `.mobi/.azw3/.rar/HEIC`；**`.rar` 这条已于 3.60 撤销——随包 7-Zip 带 `Rar`/`Rar5` 解码器，解压做得到，只是不能创建**），要么真做出来，要么整行删掉。用户给的两个选项里选了前者，理由：epub 的本机解析链路（`EbookOps`）已经跑通，缺的只是排版。

- **引擎选型是量出来的，不是拍的**：先试进程内的 SkiaSharp PDF 后端——画 2 个汉字出 **12,459,768B**（整份 `msyh.ttc` 19MB 全塞进去，3.119 的 PDF 后端**不做子集化**），换 `simhei.ttf` 也要 5,003,616B；而且那是把微软字体分发进用户成品里，版权红线。改走随包已有的 **PyMuPDF Story**（MuPDF 会子集化内嵌开源中文字体），68k 字样本 ~4MB，整本 513 万字 39MB。没有新增依赖，AGPL 暴露面和 pdf2docx 那轮已接受的一样。
- **内容侧出 XHTML，排版侧管版式**：C# `EbookOps.ToXhtml(Book)` 只产结构（`.cover` 书名页 / 每章一个 `<h2>` / 每段一个 `<p>`，`WebUtility.HtmlEncode` 转义）；开本、字号、首行缩进、分页全在 `agent/docproc.py` 的 `_BOOK_CSS` 里。一条被踩出来的经验：**不要用 MuPDF 自带的 epub 读者**（`d[i].get_text('xhtml')`）——它把书里的图 base64 内联，少年王那本 8902 项吐出 **450MB**，所以正文必须由我们那个已过单测的 epub 解析器抽。
- 一本书几兆字塞进 JSON 会被转义成两三倍大，所以 `EpubToPdfTool` 落临时 `.xhtml` 文件、POST `/doc/html_to_pdf` 只传路径（和 `/doc/pdf_to_word` 同一套 `Agent.EnsureAlive()` + `error`/`output_path` 契约）；组件没起来时 `ToolResult.Fail` 说「请重启小秘助手」，不给异常栈。
- catalog：删掉旧的假行 `file.ebook.to_pdf`，换成 `file.epub_to_pdf` `"转 PDF…"` 分数 97、`onlyExt: ["epub"]`、参数只有 `pageSize`（A5/B5/A4）。**mobi/azw3 现在连灰显的转 PDF 都没有**（`EbookCatalogTests.mobi只给诚实灰显不给假按钮` 最后一句断言改成 `DoesNotContain`）：本机解析不了就是没有这件事，留一行灰的只会让人以为差一个开关。
- 语音侧 `TaskRouter` 加了 epub+「pdf」→ `file.epub_to_pdf`，且 `Say` 在执行前就讲清楚「插图不会带过去」——否则用户会以为书被转坏了。

**装机第一轮踩到的真 bug：`requires: EngineKind.PythonAgent` 是错的。** GUI 验收时点这一行弹出「需要小秘助手自带的识别组件，它当前未启动——重启小秘助手即可」，而 `/health` 明明是通的。根因不是网络也不是代理：菜单在 App 启动后 ~11 秒构建，agent 从被拉起至回答 health 要 12 秒左右，探针 `agent?.IsAlive()` 那一刻如实报了"没有"，菜单把这一行当灰显建出来了。**"重启小秘助手"这句话在这种情况下是纯粹的谎话**——什么都不用重启，等三秒就有。修法是把 `requires` 去掉：**随包自带、App 自己会拉起来的组件不是"用户可能没装的引擎"**，目录里其它走 agent 的行（PDF→Word 等）本来就不标 requires，交给工具自己的 `EnsureAlive()`（内含 15 秒等待 + 自动拉起）。既然全表再没有任何一行用 PythonAgent，就把它从枚举、`EngineHints`、探针三处一起删了，免得下次有人再往这行上写。回归测试 `探针说全灭时转PDF依然不灰显` 同时断言 `file.pdf_compress`（Ghostscript）在全灭探针下**仍然灰**——不然这条断言只是"探针根本没生效"的假绿。

真机端到端（少年王 epub，Temp 副本，没碰桌面原件）：1147 章 / 5,130,457 字 → 88.7s → **39.0MB、8219 页、1148 个书签**，书名页独占第 1 页，中文可选中可复制，渲染页目视检查版式正确。装机版重跑一遍：GUI 点「转 PDF…」（默认 A5）→ 103.5s → `book_小秘/book.pdf` 39,018,377B，源 epub SHA256 前后一致（`353f3f43…`），没有 `_小秘_小秘`。654 单测全绿（+8）。


### 3.40 录屏第六批：镜头提前量做对了、60 帧、2D/3D 与倍率进设置、红点改纯指示灯（2026-09-27 傍晚，用户一口气提了五件事）

用户原话（一次提完，先要计划书再动手）：「在鼠标点击之前它可能就需要放大，把焦点移过去，而不是鼠标点击了它才放大」「点击红点开始或者结束录屏其实并没有效果，干脆把这个红点只作为一个正在录屏的一个展示」「能不能改成 60 帧的，现在感觉帧率有点低，有点模糊」「能不能在设置里面调整，是 2D 缩放还是 3D 缩放」「能不能通过滑块来控制它的聚焦缩放的大小比例」「你先对比下目前的市面上的最优方案，然后给我一个计划书，我来拍板之后你再开始改」。

对照结论（Screen Studio / CleanShot X / Screenity 这一档的共同语义）：**镜头在动作之前到位**（不是"跟着光标跑"，是提前量 + 缓动）、**相邻动作 hold 住放大态直接平移**（3.33 已经做了）、**1080p 源用 1.5~2.0 倍**（超过就是糊）、**过渡段带一点运动模糊**。四个拍板：提前量 0.40s + 60fps、3D 走分段透视、倍率默认 1.5x 滑块 1.2~2.2、红点允许加一条早退。

**「还没点就放大了」的真根因不在提前量，在事件时钟的零点。** 这一句最反直觉，值得写清楚：镜头确实比动作早动，但早了 **1.0~1.5 秒**（用户看到的"太早"），而设置里的提前量只有 0.40 秒。差的这一秒来自录屏的事件时钟——采样器以「ffmpeg 报出第一帧」为零点（`FFmpegService.cs:519` 收到 `frame>=1` 才 `sampler.MarkZero()`），而 **x264 默认要把 rc-lookahead + 帧线程攒满才吐第一帧**：本机 1080p60/`veryfast` 实测，第一行 progress 上报时编码器已经压了 29 帧，加上 progress 默认 0.5 秒才打一行，零点比母带真正的第 0 帧晚 **1.046 秒**。所有事件时间一起被推早一秒，镜头就早动一秒。三处改动：`-tune zerolatency`（不缓冲）+ `-stats_period 0.02`（打点密）+ 零点只认第一次上报（`MarkZero` 幂等，反复上报无害）。**1.046s → 0.060s（3~4 帧）**，代价是静态桌面母带从 0.8MB/10s 涨到 1.5MB/10s。全局参数必须排在 `-i` 之前，写在后面 ffmpeg 会把输出文件名当输入去开（`Error opening input`）。

其余四项落点：

- **60 帧**：`RecordingFps` 默认 60（母带和成片同帧率），设置里留 30 档给采不满的机器。动态模糊的时域采样在 60fps 下从 3 降到 2（`fps=120 → tmix=frames=2 → fps=60`）：拖影要凑满一帧的快门，两个 1/60 秒子帧就够了，照抄 3 倍只是让整条离线链按 180fps 白渲染一遍。成片 60fps、时长与母带一致（丢帧由链头 `fps=` 补回，实测 13.1s / 母带 759 帧 / 成片 786 帧）。
- **设置页**（`SettingsWindow.xaml` 第 84-115 行的「录屏」页）：帧率下拉、`SldZoom` 1.2~2.2（默认 1.5）、`CmbZoomStyle` 2D/3D、`SldLead` 0~0.75s（默认 0.40）、动态模糊勾选。读写在 `SettingsWindow.xaml.cs:34-39 / 68-73` 两侧对称。**滑块的值不等于最终值**：`ZoomOptions.FromSettings` 会按录制宽度封顶倍率（≥3200 → 3.0、≥2200 → 2.2、其余 2.0），把提前量夹在 `[0, MergeGapSec/2]`（否则同一段操作里两下的平移会撞上上一段的到位时刻）。
- **3D = 分段透视**：`perspective` 的表达式里既没有 `t` 也没有 `n`（随包 nightly 实测报 `Undefined constant`），倾角**改不了逐帧**，所以只能在镜头移动的那零点几秒整段开、整段关，跳变藏在运动里就看不见。`BuildTilt` 按运动方向挂两路（横向移动收顶边、纵向移动收底边），四个角必须取在画面**之内**（默认 sense 是 source，角在画面外那一片直接填黑），倾角 `TiltPx = height*18/1080`（1080p 给 18px ≈ 1.7%，4K 等比放大）。**← 这一条的前提是错的**：角点表达式认 `on`（见坑 61），"整段开合"造成的头尾硬跳被用户判成「抽搐」，本系列第八批（3.42）已改成逐帧起伏。
- **红点改纯指示灯**：`QiangBallWindow.xaml.cs` 的 `OnMouseLeftButtonDown` 最前面加一条早退（用户破例授权只改这一处，语音状态机 `:100-131,171-178` 没碰）。以前落在红点上的按下会被当成点了球的上半部，于是"想停录屏却弹出指令框"——看起来就像红点没效果。文案三处一起对齐（开始录屏的提示气泡、设置页说明、「使用教程」），**别只改控件不改气泡**：装机版跑起来才发现 `WindowsTools.cs:261` 还写着「点击小秘上的红点…结束」。

**验收从"看一眼顺不顺"换成了能量化的东西**：`tools/rec-accept.py`（装机版专用，右键菜单 + UIA 驱动真 App 真录）。时间零点不靠反推——录屏开头把光标在左上角 24x24 取样框内外打三次方波，母带里 `signalstats` 的 YAVG 序列找出最后一次进入，误差 ≤1 帧；两侧用同一个 Python 单调时钟，把"菜单派发 / gdigrab 起进程 2~3 秒 / 停止等落盘"三段说不清的延迟一起消掉。镜头窗口用**逐帧 PSNR（成片 vs 同 `fps=` 重采样的母带）**，低于 35dB 即"这一帧被镜头动过"。3D 用**双胞胎渲染**：同一条母带、同一段日志里抠出来的 `-vf`，只去掉 `perspective` 段再渲一遍——段外两版逐帧一致（PSNR `inf`），段内 192/234 帧低于 30dB、最低 18.41dB，形变恰好只落在镜头移动的那几段。

装机版 16 条断言全绿（`结论: 全部通过`）：提前量绝对值 `click-1 -0.495s / select -0.418s`（要求 ±0.15）；把 `recordingLeadSec` 改 0 重录 → `-0.061s / -0.0s`，两版逐窗差 `+0.434 / +0.418`（正好是设置里那 0.40 秒，说明滑块真的通到了滤镜）；母带 60fps、成片 60fps、成片时长=母带时长；2D 链里一个 `perspective` 都没有；红点点击不多弹任何窗口、点上半部照常弹指令框（语音那条路没被挡住）。668 单测全绿（+1：`录制命令带着钉住零点的两个参数`）。装机版 = SHA256 `FA45BBB2…EFB23BB`（18:0x 装的那份），`QiangAssistant.Tools.dll` 与 `.pack/publish` 逐字节相同。

### 3.41 录屏第七批：3D 强度可调、录盘目录可选、任务历史能点开产物（2026-09-27 晚，用户三件事 + 一个「先别急着装」的 4K 问题）

用户原话：「刚才我已经在设置里面给它改成了3D效果的缩放，但是录屏出来的仍然是2D效果的」「应该在设置的录屏功能那里增加一个选择输出的文件夹的功能」「任务历史那里应该对每一次任务的输出的文件都有一个地址，用户直接点击就能看到该文件；如果是进程类的任务没有文件产生的，那就显示状态，比如已完成」。

**「3D 出来还是 2D」不是链路坏了，是量太小。** 装机版日志里 `perspective` 确实在挂、`x0='18'` 也确实写进了滤镜——18px 摊在 1920 宽上不到 1%，用户的判据是肉眼，判成"没效果"完全正确。修法不是回到 18px 的等比公式，而是**把这个强度交给用户**：新增 `AppSettings.RecordingTiltPercent`（画面高度的百分比，默认 8，夹在 `[0,20]`），`ZoomPathPlanner.cs:95` 的 `TiltPx = height × percent / 100`，设置页「3D 倾斜强度」滑块 0~16 直接读写。1080p 默认 86px（顶边收窄约 4.5% 宽），4K 等比 173px；再往上边缘拉伸就开始明显了，所以上限 20。

**录屏落盘目录**：`AppSettings.RecordingOutputDir`（空 = 默认 `视频\QiangAssistant`），消费端在 `FFmpegRecorder.RecordingsDir()`——建目录失败就退回默认并记一条日志，绝不让录屏因为一个坏路径起不来。缩放成片是从母带路径 `Path.ChangeExtension(input, null) + "_缩放.mp4"` 派生的（`FFmpegService.cs:607`），所以自定义目录自动带着走，不用改第二处。**只影响录屏**：文件转换仍然落在源文件旁边的「原名_小秘」，这是用户明确说不用改的那条逻辑。UI 侧 `BtnRecDir` 用 WPF .NET 8 的 `Microsoft.Win32.OpenFolderDialog`。

**任务历史**：窗口 760→1010 宽，「结果」列改叫「状态」（`已完成` / `失败`），新增「输出文件（点击打开）」列——每行一个 `Hyperlink`，`OnOpenOutput` 走 `Process.Start(UseShellExecute=true)`。文件已删则 `IsEnabled=False` + 标签后缀「（已删除）」，点了不会报错也不会打开别的东西；超过 3 个产物折成一行「…共 N 个，打开所在文件夹」。`OutputLine{FullPath,Exists,IsFolder,Label}` 在 `HistoryWindow.xaml.cs` 里现算（历史文件只存路径，存在性每次读的时候判）。

**4K 这一题的答案是"不能"，而且不是编码的锅**：采集走 `gdigrab -video_size {屏幕宽高}`（`FFmpegService.cs:338`），本机屏幕就是 1920x1080，源里没有的像素谁也造不出来。4K 导出实测体积 2.3 倍、多花 46s/51s、清晰度零增益。唯一真实的清晰度杠杆是母带的 `-crf 20`（降到 16 不改变实时率，11~12 倍仍是 4s 出片）——**用户听完直接砍掉了 4K/1080p 开关，crf 那一刀还没批，别自己动。**

装机真录验收（pid 26348，SHA256 `0D6FCD9A…D8D5DBA`）：① 右键小球「开始录屏」→ 5 次点击 + 1 次框选 →「停止录屏」，`录屏_20260927_191642.mp4`（4.4MB）和 `_缩放.mp4`（17.9MB）**都落在中文命名的临时目录** `…\Temp\小秘录屏测试`，日志 `开始录屏: C:\…\小秘录屏测试\…` 为证；② 滤镜链里 `perspective=x0='86'…x1='1834'`（推近收顶边）和 `x2='86'…x3='1834'`（退回收底边）两路都在，方向跟着平移走；③ 双胞胎渲染（同一条 3786 字符的 `-vf`，一次带 `perspective` 一次去掉）顶边 0-40 行 49.4% 的采样像素差 >12，四角无黑楔；④ 任务历史 18 个 `Hyperlink`，存在的文件 `enabled=True` 且标签是完整路径，已删的 `enabled=False` 带「（已删除）」，UIA Invoke 点中一条真的拉起 `Microsoft.Media.Player`（验完已关）。668 单测仍全绿（`透视档的倾角按画面高度等比` 改成断言 86/173/0/43/216）。

### 3.42 录屏第八批 + 两项体检：3D 不再抽搐、右键一次即开、AI 配置到底通不通（2026-09-27 深夜，用户：「3D 效果很差，就像在抽搐一样」「右键点设置和历史任务都要两次才能弹出」「检查 AI 大模型功能到底有没有用，GLM4V Flash 到底有没有用上，没用上就把冗余删掉」）

**抽搐的根因不是强度，是模型。** 上一版把 3D 写成「镜头移动的那零点几秒整段扣一个固定量、窗外完全平面」，因为文档里记着一条"事实"：`perspective` 的表达式没有 `t` 也没有 `n`，做不了逐帧。这条是错的——**角点表达式认的是 `on`（帧号），配上 `eval=frame` 就是每帧重算**；当初只试过 `t`，而 `n` 这个名字压根不存在，于是把"我的表达式没生效"记成了"滤镜不支持"。按窗开合的直接后果是：每个运动窗的头、尾各硬跳一次峰值幅度（1080p 下 86px），一秒里跳两回，用户的眼和 FocalSight 的参照都对上了——「像在抽搐」。强度加到 8% 是必要的，但换不来平滑，因为不连续在**时间**上而不在**幅度**上。

现在的写法（`ZoomPathPlanner.cs`）：`TiltPulses` 逐段把镜头速度换成四个方向的倾角脉冲，`Chain` 把同一方向的脉冲串成一棵 `if(between(on,a,b), Amp*pow(sin(PI*(on-a)/(b-a)),3), 上一条)` 的嵌套表达式，一个方向只挂**一个** `perspective` 节点。三处刻意：

- **曲线取 sin³**：两端严格为 0，而且一阶、二阶导数也是 0（三次方不是平方），所以起步/到位不会看出台阶，相邻段拼接处倾角必然经过 0。峰值在段中取 1。写成 `pow(sin(…))` 比等价的多项式短一半字符——一个串要挂几十个段，字符数直接决定命令行会不会爆。
- **速度→幅度是梯形而不是开关**：`屏/秒 = |v| / 该方向画面尺寸`，低于 `DeadZone=0.12` 屏/秒不倾（那是抖动来源，不是运镜），到 `FullTiltScreens=0.5` 给满幅，中间线性。原先按 1 屏/秒算满幅是估错了：`ViewportX/Y` 的上限夹逼（镜头不能推出画面）把真实位移截了顶，实测一次像样的推近峰值只到 0.58 屏/秒，按 1 折算就永远够不到高潮。**判据是夹逼之后的真实取景框速度，不是名义速度。**
- **时钟是 `fps` 不是 `rate`**：`on` 是 `perspective` 自己看到的帧号，它排在 `tmix,fps={fps}` 之后（见 `BuildZoomFilter` 里 `BuildTilt(…, fps, opt)` 那个参数）。用超采样的 `rate` 算帧号，窗会整体前移一半，段外就开始形变。

**逐帧量出来的曲线**（随包 ffmpeg + 一张 30s `drawgrid` 母带，顶边节点窗口 `on 696..720`、峰值 86px；判据是"带/不带滤镜同源帧逐帧 MAE"，坑 60/62 说明为什么不能用边缘位置）：`695:0.000 → 696:0.021 → 702:1.711 → 707/708:2.173（窗口正中）→ 镜像下降 → 718:0.021 → 719:0.000`，**窗内最大单帧跳变 0.52**；旧写法同样两个端点各跳 ~65。命令行预算：16 簇最坏情况整条 `-vf` 10955 字符（单测卡 <24000）。单测把 3 条按窗旧断言换成 4 条逐帧断言（脉冲只落在真在动的段上 / 一个方向一个节点且角点互补不越界 / 帧号跟着成片帧率 / 太慢不算运镜），669 全绿。装机版的重录验收见本节末「装机版三条腿全绿」。

**右键两次才弹出：前台锁，不是菜单丢事件。** 小球是 `WS_EX_NOACTIVATE`（点它不该抢走用户正在用的窗口的焦点），于是右键菜单派发「设置」时前台仍是**别的应用**，而 Windows 的前台锁会拒绝 `Show()/Activate()`——窗口真的开了，只是留在别人后面，看起来就是"没反应"，第二次点因为前台已经是它自己才弹出来。修法和 `FileActionWindow`、语音采集窗同一方案：`App.xaml.cs` 的 `ShowInForeground(win)` → `WindowManager.Activate(hwnd)`（`AttachThreadInput` + `SetForegroundWindow` + TOPMOST 抖一下 + `SwitchToThisWindow`），设置窗和历史窗两条路径各自的第一行都换过去。**别的窗口不要照抄 `Show()`**：凡是"从小球/托盘这类不激活的入口开出来的窗"都有同一个病，`tools/fore-accept.py settings|history` 是这件事的验收探针（它先把前台让给别的应用，再右键小球点一次，判据是"窗口 == 前台窗口"而不是"窗口存在"；退出码非 0 就是仍在复现）。

**AI 模型这一项的体检结论：模型确实在用，但设置页的两个框以前是假的。** 逐条对着代码核：`VisionModel`（默认 `glm-4v-flash`）真被两条路读走——`AssistantTools.cs:156`（问屏幕）和 `VisionAgentTool.cs:113`（视觉顺序操作），`AllowUploadScreenshots` 也真在 `AssistantTools.cs:131` 挡着没配 Key/没授权的情况。**但 `LlmBaseUrl` / `LlmModel` 以前只有「测试连接」按钮读**，八条真调用（`llm/intent`、`llm/chat`、`vision/plan`、`vision/ocr_step`、`vision/step`、`vision/ask`、`browser/plan`、`browser/judge`）全靠 `agent/*.py` 里硬编码的智谱默认值兜着。也就是说：用户填了自建端点、点了「测试连接」通过，实际每一条调用还在打智谱——这就是"设置到底有没有用上"的真实答案。修法放在唯一出口 `AgentClient.Post`：`LlmEndpoints` 表里的路径缺 `base_url` 就补配置的 Base URL，没带 `model` 就补主模型（视觉那条已由调用方显式传 `VisionModel`，不覆盖）。集中一处注入，比在 15 个调用点各传一遍可靠，也不会漏。

**顺手删掉的冗余**（判据是「有没有人真的读它」）：设置页的「视觉独立端点 / 视觉独立 Key」两个框及其 `VisionBaseUrl`/`VisionApiKey` 字段（从来只有写入没有读取，且删掉后 UI-TARS 那条路线诚实标记为不可用，见第 6 节第 1 条）、`BrowserRefTools` 里没人调的 GET 分支、`TargetContext.ScreenshotPath`（没有任何工具读它）。文档同步：`docs/licenses.md` 的 UI-TARS 行改为「未接入」，第 4 节坑 59~63 记下这一轮的三条新坑（`on` + `eval=frame`、yuv420p 的 `crop` 高度必须偶数、别拿输出字节数数帧）。

**装机版三条腿全绿（同晚，包 `QiangAssistant-Setup-0.9.0.exe` / SHA256 `34BEF635…F7A04533` 覆盖安装后）。** 装机版三个 DLL 与 `.pack/publish` 逐字节相同（`certutil` 比会因路径不存在而"空==空"，用 python `hashlib`）。

- **3D**：`tools/rec-accept.py --single` 真录 19.8s（60fps 母带、16 关键帧、3D、`-vf` 4192 字符）。成片时长 = 母带时长、镜头没动的段成片与母带 PSNR 中位 49.17dB、四个动作全都放大过、红点不误触、点上半部照常弹指令框。**注意 `--single` 只录一遍，那三条为「2D 档没有 perspective」「提前量正好 0.40 秒」写的断言必然红**——当前设置是 3D + `recordingLeadSec=0.5`，要看全绿得跑三遍全套。真正回答「还抽不抽搐」的是 `tools/tilt-smoothness.py`：它直接从 App 日志抠出那一条 `-vf`，把 9 个独立倾角段逐帧求值——**端点全部 0.000（和段外的平面接得上），最大单帧跳变 15.5px = 峰值的 15%**（改之前每段两头各硬跳一次、一跳就是整个峰值），而且峰值随镜头速度变（5/29/36/63/86/103px），说明速度→幅度那条斜坡真的进了链。
- **右键一次即开**：`python tools/fore-accept.py settings` 和 `… history` 各跑一次，都把前台先让给别的应用、只右键一次，判据"小秘窗口 == 前台窗口"两条都过。探针踩过的坑：`-Within hist-win`（不是 `history-win`，写错就漏关旧窗，`hwnd_of` 会匹配到上一次残留的窗而报假通过）、以及**别用坐标点菜单项**——第一次就是这么点的，静默没命中，改成 `tools/uia.ps1 invoke -ProcId <小秘 pid>` 才准（`uia.ps1` 这轮加了 `-ProcId`：右键菜单是进程自己的弹出根，不在小球那个窗口底下，按进程收才敢 invoke）。
- **AI 配置真的通了**：把设置里的 `llmBaseUrl` 临时指到本机一个假 OpenAI 端点（127.0.0.1:8123，只记路径 + body 里的 `model` + 字节数，**请求头里的 Key 一个字不落盘**，也不去解密 DPAPI 里的 Key），然后从小球的指令框提交一句话。装机版打出 `POST /v4/chat/completions`：`llm/intent` 带 `model=glm-4-flash`（body 18.9KB），规则路由到 `screen.ask` 后 `vision/ask` 带 `model=glm-4v-flash`（body 207KB = 那张截图）。App 日志那句 `LLM 路由失败: 输出中找不到 JSON: 探针应答` 就是应答确实来自假端点的旁证。**跑完把 `llmBaseUrl` 还原成 `https://open.bigmodel.cn/api/paas/v4`**（其余设置逐键 diff 过，只有这一个键变过）。触发指令框的探针：`%TEMP%\qiang_gui\panel_run.ps1`——按下-填字-点确定必须在同一个进程里连着做，因为**指令面板一失焦就自己关掉**，而且 WPF 按钮的 UIA peer 要 ~0.6 秒才建出来（第一次查按钮是空的，得重查几次）。


### 3.43 录屏第九批 + 任务历史：3D 倾角换到「停下来」那一段、历史产物支持右键（2026-09-27 深夜，用户：「还是有 bug，默认应该只有点击的前后有那种微微倾斜的效果，Zoom in 和 zoom out 的时候不会有 3D 倾斜」「任务历史那里应该能右键点开文件所在的文件夹，而不是只有点击了之后直接跳出来文件」）

**3.42 的方向整个反了。** 那一版把倾角做成"随镜头平移速度在运动窗上起伏"，用户看到的正是他点名不要的：推近途中画面在折、退回途中在折，而真正停在目标点上看清那一下点击的时候画面是平的。新语义一句话：**赶路全程平面，只有停下来聚焦的那段时间微微立起来**。

- **判"停下来"用关键帧状态，不用时间**。`ZoomPathPlanner.TiltPulses` 现在扫的是"相邻关键帧的倍率和中心点都一样、且倍率 >1.001"的极大连续段（`Plan()` 出来的序列里，推近/平移/退回都体现在相邻两帧之间，停留才是连续几帧同一状态）。**必须吃下整段同状态帧**：漏吃会把一扇窗拆成相邻两个脉冲，中间凭空折一下——就是 3.42 那个 bug 的翻版。全景静止段被倍率条件挡掉了，不会有倾角。
- **窗长天然够**：默认节奏下最短的停留是 `会话内相邻两下的间隔 - PanSec`，即 `MergeGapSec 1.5 - 0.45 = 1.05s`，最后一停是 `HoldSec 1.35`。所以不需要为了"看得见"去压窗长；短于 `MinHoldSec = 0.2s` 的异常停留直接跳过（零点几秒里一起一伏只会看成跳了一下）。
- **方向按"这次停留相对上次停留挪了多少"，且按夹逼后真正渲染出来的取景框中心算**（`ViewportX + width/zoom/2`），参照物开场取画面正中。往右挪过 → 右边是近边 → 收左边。死区 `AxisFloor = 2%`：小于这个位移分不清方向，让符号在两次停留之间翻来翻比整场不倾还难看。**原地推近正中央时不能干脆不倾**（用户要的是每次点击前后都有那一点点），取"收顶边"这个中性读法——平面往后倒。
- **峰值取设置值的一半**（`HoldScale = 0.5`，1080p 默认 8% 高度 → 86 上限 → 停留里 43px）。理由是语义变了：现在是"挂着不动保持一整段"而不是掠过一下，满幅会一直挂在屏幕上，那就不是"微微"。形状仍是 `sin³(πu)`，两端严格为 0，和赶路段自然衔接；按 60fps、1.35s 窗算，最大单帧跳变约 1.9px（3.42 那种 0.4s 运动窗是 13px/帧）。设置项、`AppSettings.RecordingTiltPercent`、设置页两行文案都跟着改了口径（"上限"、"实际只取一半"）。
- 单测改的是语义不是数字：`倾角脉冲只落在镜头真的在动的段上` → **`倾角只落在停在目标点上的聚焦段`**（逐脉冲回查两端关键帧必须同倍率同中心，且不许跨推近/平移/退回/全景间隙，一次停留只出一扇窗），`倾角按平移速度给太慢的不算运镜` → **`停留太短不算聚焦而正中央取中性方向`**。669 全绿（增删各一条，总数不变）。

**任务历史的右键：产物那一格挂 `ContextMenu`，不是给整行挂。** 一行可能有多个产物，"所在文件夹"必须跟着鼠标那一行走。三个细节：① `ContextMenu` 挂在另一棵视觉树上，继承不到这条产物的 `DataContext`，所以 `MenuItem` 显式 `{Binding PlacementTarget.DataContext, RelativeSource={RelativeSource AncestorType=ContextMenu}}`；② 那格里的 `TextBlock` 要给 `Background="Transparent"`，否则只有贴着字的那几像素才算命中，往右一点右键就没菜单；③ 开文件夹走 `explorer.exe /select,"<文件>"`（资源管理器"打开文件位置"的标准读法，会把文件高亮出来），那一行本来就是文件夹（产物多于三行的兜底）就直接开目录，且**不判 explorer 的退出码**（它成功也常返回非 0）。文件夹已被删时给一句"所在文件夹已经不在了"，而不是系统那句"Windows 找不到文件"。

**装机版验收（22:1x，包 `QiangAssistant-Setup-0.9.0.exe` / SHA256 `4D2DBBEC…96793680`，覆盖安装后 `QiangAssistant.dll 45461c129fb2 / Tools 24d209906f1a / Core 4ca1812d21f2` 与 `.pack/publish` 逐字节相同）。** 顺手把上一轮探针留下的两个非默认设置改回代码默认（`recordingLeadSec 0.5→0.4`、`recordingTiltPercent 9.5→8`，其余键不动，原件留在 `settings.json.bak_s2`）。

- **3D**：`tools/rec-accept.py --single` 真录 19.85s / 16 关键帧 / 1.5 倍 / 滤镜 3962 字符。除了按 `--single` 必然红的两条（那两条是给 2D 趟写的），其余全过：零点方波、60 帧母带、成片时长=母带、全景段 PSNR 中位 54.32dB、红点不误触、点上半部照常弹指令框、四个动作全放大过、提前量就是 0.40s。`tools/tilt-smoothness.py` 从日志里抠出这一条链逐帧求值：**5 个独立倾角段，峰值全是 43px（8% 高度的一半），端点全是 0.000，最差一帧只走 2.26px = 峰值的 5.2%**（上一版是 15.5px = 15%，更早的恒定版是每段两头各跳整个峰值）。换算成秒：段窗 `[4.733,6.633] [7.083,8.383] [11.817,13.683] [14.133,17.1] [18.683,19.833]`，对着 `放大窗 [4.367,8.9] [11.45,17.633] [18.317,19.85]` 和四个动作时刻看——**每扇倾角窗都严丝合缝落在一次停留里，推近段（如 4.367→4.733）和退回段（8.383→8.9）一片平地**，正是「只有点击前后微微立起来」。
- **任务历史右键**：新增 `tools/hist-accept.py`（右键真鼠标投递 + 菜单项走 UIA Invoke）。装机版上：右键产物那一格 → 菜单项 `打开所在文件夹` 出现在 `1358,361` → Invoke → 新开 `QiangAssistant - 文件资源管理器`，探针自己把它关掉。**这一条第一次是假失败**：历史窗被桌面上的 WeGame 窗盖住，右键落到了别人身上；探针于是加了 `raise_history` + `owner_at(落点)必须属于小秘 pid` 两道硬前置（判据从"菜单存在"升级为"那一下右键真的点在产品的格子上"）。第二个坑是 Win11 的资源管理器标题是「目录名 - 文件资源管理器」，只比 `== 目录名` 会把成功判成失败。

### 3.44 录屏第十批：照 FocuSee 的参考片把 3D 重做了一遍（2026-09-28 上午，用户：「`D:\software\focusee\录屏\ChatGPT 2026-09-17 12-11-06_1.mp4` 是 focusee 的录屏，感觉它的 3D 缩放就更丝滑一点……你可以抽帧学习一下，目前的 3D 效果还是有点呆」）

**"呆"这个判据是对的，而且能算出来差多少。** 3.43 那版只在停留窗里倾，峰值还按 `HoldScale=0.5` 对折一次：量出来顶/底边比 **0.92**，而参考片停在目标点上是 **0.831** —— 差的就是那对折的一倍。再叠上"赶路全程一个像素都不倾"，画面每停在目标上才突然立起来、一走开又躺平，读起来就是提线木偶。**语义整个推翻：倾角不再是"停留的奖励"，而是镜头状态（推得多近、看向哪边）的连续函数。**

**先把参考片量清楚再动手**（脚本在 `%TEMP%\focusee_probe\`，`geom2/geom3.py` 是最终能信的那版）。逐帧 SIFT 匹配 → `findHomography(RANSAC, 4.0)`；**归一化必须是 `diag([1/W,1/W,1]) @ H @ diag([W,W,1])` 再除 `Hn[2,2]`**（先按像素把单应换到屏幕坐标，最后一步才是齐次除法；写成 `Hn[:2] /= W` 会原地毁掉第三行，量出来 zoom 0.000）。然后只看**两组对边的长度比**：这个量对平移和缩放都免疫，只剩纯透视，所以拿它跟我们的滤镜对表是干净的。量到六条：
- 形变是**持续**的：停在目标点上那 1.3s 里四边形是冻住的（顶/底边比稳定在 0.83），不是掠过一下；
- **不跟镜头速度挂钩**（与平移/缩放速度的相关系数只有 0.20 / 0.39）——3.42 那版"按速度起伏"学的是错的对象；
- 只在取景框回到整屏中立时严格为 0；
- **俯仰从不反向**：顶边永远是远边（比值只落在 0.741~1.0001，从没收到过底边）；
- **偏航跟着水平瞄准走**：左/右边比 0.79~1.34，看向哪边哪边就是近边；
- 两轴**同时**在动，量级是 10~25% 的边长不对称（1080p 下约 110~170px）。

**新模型**（`ZoomPathPlanner.LeanSegments`，时间窗这个概念整个没有了）：
- `dev = clamp((zoom-1)/0.25, 0, 1)`（`FocusKnee`，推到 1.25 倍算完全聚焦）；
- 俯仰 `amp = dev × tiltPx × W/H`，**恒为收顶边**；
- 偏航 `yaw = dev × tiltPx × ox`，`ox` 取**夹逼后真正渲染出来的**取景框中心相对整屏中立的偏移，并按"这个倍率下最多能偏多少"`slack=(W-W/zoom)/2` 归一到 ±1（不按 slack 归一的话 1.5 倍时最大只有 0.23，偏航弱到看不见）。正 = 看右 = 近边在右 = **收左边**；
- 每对相邻关键帧一段，升余弦 `(1±cos(PI*(on-a)/N))/2` 缓动，两端一阶导为 0 ⇒ 接缝处速度不突变；停留的同状态帧在 `Add` 里直接续成一条常数段，所以"挂得住"且少写表达式；
- 倍率回 1 时 `dev=0` 且 `slack=0`，两轴同时严格归零 ⇒ **全景段不需要任何特判**；
- 平移跨过整屏中线的那一段会过零：按线性插值算出过零帧，两半分给左右两个节点，交点处两边都是 0，读起来是"平着转过去"而不是折一下。
- **删掉**：`TiltPulses`、`TiltPulse`、`HoldScale`、`MinHoldSec`、`AxisFloor`、`Same`、`Pulse`。`TiltPx` 不再对折，节点从"两路按方向"变成**三条通道**（收顶边 / 收左边 / 收右边；收底边在参考片里从未出现，挂着只白占命令行）。
- 换算不变量：`tiltPx = 百分比×H` 且收顶边按 `tiltPx×W/H` 落 → 顶/底边比 `= 1 - 2×百分比`，**与分辨率无关**。默认 8% ⇒ 153px ⇒ **0.841**，对上参考片的 0.831；偏航满幅 86px ⇒ 左/右边比同样 0.841。

**单测改的是语义**：`倾角只落在停在目标点上的聚焦段` → **`倾角跟着放大程度连续起伏而全景段严格为0`**（峰值 153/86、两处 ≥1.3s 的挂住、段接缝处幅值相等、幅值为 0 当且仅当 zoom≤1.001、8 秒那个全景间隙一段都不覆盖）+ 新增 **`偏航跟着水平瞄准走而俯仰从不反向`**（瞄准右角 → 86px 落在收左边那条通道、瞄准左角 → 落在收右边、俯仰两边同值；正中央 ⇒ 一条偏航段都不挂）和 **`平移跨过中线时倾角过零而拆给左右两个节点`**（右 86→0 与左 0→86 在 t=0.5 同一帧接上）。`一个方向一条perspective并且逐帧算角点`、`倾角的帧号时钟跟着成片帧率走`、`开了透视档滤镜串仍然装得下命令行` 按新文法重写。**670 全绿**（ZoomPathTests 44 条）。

**判据工具也会错**：`tools/tilt-smoothness.py` 第一版报"出窗 86px、途中硬跳 86px"，看着像真抽搐。实际是它只认 `A*ease`、`A*(1+cos)/2`、常数三种写法，漏了 `A+D*ease` / `A-D*ease` 这两条**两端都不为 0** 的段（一次停留后小平移：8 → 86），整段被读成 0，于是自己造了个台阶。补上正则后：**进窗全 0.00、途中最大单帧位移 9.6~10.4px（153px 峰值的 6.5%，发生在 0.2~0.4s 的推近斜坡中段，同期倍率也在走）**。另外把"出窗不为 0"从判据里摘出来单独处理：窗在片中间关着而画面还挂着倾角才是硬跳，关在整条链最后一扇窗的末尾是"录到停"（这条片子就停在聚焦状态上），没有下一帧可跳。

**装机版验收（包 `QiangAssistant-Setup-0.9.0.exe` / SHA256 `69D794E3…0311FE6A`，覆盖安装后 `QiangAssistant.Tools.dll` mtime 2026-09-28 10:21、三份产物哈希与 `.pack/publish` 逐字节相同）。** `tools/rec-accept.py --single` 真录 19.783s / 16 关键帧 / 1.5 倍 / 滤镜 4705 字符：**12 条全绿，结论"全部通过"**（顺手把两条永远红的判据按档位分岔：日志那条改成认 `2D`/`3D` 任一，透视节点那条在 3D 档改判"挂 1~3 条"）。零点方波 4 次进入摆幅 20.8、母带 60 帧、成片时长=母带、全景段 PSNR 中位 49.82dB、红点不误触、点上半部照常弹指令框、四个动作全放大过、提前量 −0.485/−0.388s。**几何复核**（把单测导出的那条 `-vf` 真渲一遍再量渲染帧）：全景间隙 zoom 1.000 / 两比 1.000（4597 内点，说明"全景严格为 0"不是空话）、第一处停留 tb 0.852 & lr 1.192、第二处停留 tb 0.852 & lr 0.839 —— 画出来的内缩和命令值差几个像素以内，而两处偏航**符号相反**正是"看向哪边哪边是近边"的实证。

**没量到的一件事，说清楚**：参考片推近时是否"冲过头再回落"（overshoot）没能证实——用光标面积反推倍率的那版（`cursor.py`）在 2D 参考片上报出 15 倍，判据直接不成立，弃了。这一条涉及的是 `Plan()` 的节奏而不是观感，用户点名的"呆"在倾角上，所以没动节奏。

### 3.45 任务历史第十一批：一次录屏只留一行，外加"复用窗口不重读"这个真 bug（2026-09-28 中午，用户：「任务历史这里不用写开始录屏或者停止录屏吧，已经录完屏了就写个录屏不就好了吗？产出物都是同一个，除非有错误吧」+「现在好像还是会存在需要右键两次才能点开设置，或者才能点开任务历史的情况」）

**用户对的那一半先说清楚。** 录屏在历史里原本是两行：`开始录屏`（durationMs≈20，产物=母带路径）和 `停止录屏`（durationMs=编码耗时，产物=母带+缩放版）。两行说的是同一件事，而**"停止"那行的耗时根本不是用户关心的时长**——实测 11:08:43 开始、11:09:44 停止（录了 61 秒），历史里写的却是 `30446ms`，那是缩放版重压的时间。改法（`TaskExecutor`，不动 `IRecorder`/Core）：加一个 `DateTime? _recordingStartedAt`；`win.start_recording` **成功**时只记起点、不写历史；`win.stop_recording` 成功时写一行 `ToolName/UserCommand = "录屏"`、`Time = 起点`、`DurationMs = 停止按下 − 起点`（= 真正录了多久）。**失败一律照旧单独成行**——用户自己就说了"除非有错误"，而没在录的时候按停止确实要留一行失败。`Record()` 因此多了两个可选参数 `DateTime? at` / `string? toolName`，别的调用点一行没改。

**判据落在 `history.jsonl` 上，不看界面**（`tools/hist-merge.py`，9 条）：真录一段 9.3 秒，停止前后各切一次文件。结果 `PASS 9/9`：开始不写行、整段只新增 1 行、`toolName='录屏'`、`userCommand='录屏'`、`durationMs=9293` 对上按停止−开始=9.3s、`time=11:43:19` 正是按下开始那一刻（不是写行的 11:43:28）、产物两个都还在、**没在录时按停止仍单独写一行 `('停止录屏', False)`**。顺带纠正一条旧记忆：`TaskRecord.Time` 落盘是带时区的 ISO8601（`2026-09-28T11:43:19.09+08:00`），不是 `System.Text.Json` 文档里那个 `09/28/2026` 默认串。

**"右键两次"这一半：仍然复现不出来，但把可疑的缝补上了。** 两条探针（`fore-accept.py` 走 UIA、`menu-2click.py` 走真鼠标右键 + 真鼠标点菜单项，且先把前台让给别的应用）在装机版上全绿，`menu-2click.py` 这一轮还多量一项：窗开出来后 `Topmost 还挂着=False`。既然现场量不到，就顺着"为什么第二次一定好用"倒推——**第一次要点的是新建窗口，第二次点的是复用实例**：`Show()` 只保证 HWND 建好，紧随其后的 ContextMenu 关闭动作还可能把刚拿到的前台又顶掉，而 `Activate()` 是按"按下那一瞬间 `GetForegroundWindow()==h`"报成败的。所以 `App.ShowInForeground` 改成：无论第一下报成功与否，都先挂 `Topmost`（这一步不需要前台权限，用户一定看得见），再在 `DispatcherPriority.ContextIdle`（菜单收干净、首轮排版跑完）**重确认一次**，随后立刻把 `Topmost` 还回去；抢不到前台时写一行 `未抢到前台，改挂 Topmost 顶出` / `延一拍后仍没抢到前台` 进 app 日志，用户下次报"又要点两次"时能查是哪一步。已装机的 3.44 包没有这两行日志，**下一轮排查先 grep 它**。

**截图替我们抓到一个更严重的 bug。** 为了给用户看"只剩一行"而截的整屏图里，最新一行停在 11:29:58，而探针刚在 11:43 又录了一段——原因是 `OnOpenHistory` 复用 `_historyWin` 实例时只 `ShowInForeground`，而 `Reload()` 只在构造函数里跑过。也就是说**用户录完屏打开任务历史，看到的是上一次打开时的快照**，这比两行更值得修。改法：`HistoryWindow.Reload()` 改公开，复用分支里先 `Reload()` 再置顶。**教训：验收判据是"文件里对不对"，但用户看的是窗口——窗口有实例复用，就必须连窗口一起验。**

**装机版复验（包 `QiangAssistant-Setup-0.9.0.exe` / SHA256 `9CE7AB5B…9BF56F2C`，含上面三处改动，pid 26936）。** `tools/hist-merge.py` 在新包上重跑：**9/9 全绿**，数字换成了 `durationMs=9298` 对 9.3s、`time=11:52:31`（开始）vs 停止 11:52:40、产物 `录屏_20260928_115231.mp4` + 缩放版，最后一条"没在录时按停止仍单独写失败行"新增 `[('停止录屏', False)]`。窗口那一半用截图闭环：`hist-before.png`（改前那次打开，最新行 11:43:39）→ 复用同一实例再开一次 → `hist-after.png` 顶部出现 `11:52:31 录屏 已完成 9.3s` 与 `11:52:51 停止录屏 失败`，两行正好是探针刚写进文件的，**说明 `Reload()` 在复用分支上真的跑了**。`menu-2click.py history` / `settings` 各一次：都是"第 1 次右键就开得出窗"、`Topmost 还挂着=False`；当天 app 日志里 `未抢到前台` **0 次**。所以"要点两次"在这台机器上依旧无法复现，只能等用户下次撞上时 grep 那两行日志。

### 3.46 录屏第十二批：按下「开始录屏」先问一句怎么录（2026-09-28 午后，用户：「模仿这个 focusee，当我打开小秘助手点击开始录屏之后，它先提示我需要全屏、还是要窗口录制、还是自定义区域？默认是全屏。另外，增加麦克风的收声功能，默认是不收声。收声功能就在……那个点击开始录屏的界面就可以调整。然后在录屏的设置里面，增加上鼠标的样式调整功能……而且在点击"开始录屏"界面之后，有快捷选项，可以让用户设置隐藏桌面图标、隐藏任务栏。当用户选择了窗口之后，模仿 focusee，增加一个背景边框。背景边框的样式，让用户可以在设置里面选择切换」+2 张 FocuSee 截图）

**用户拍板过的三条边界先钉住**：鼠标指针样式/大小**这轮不做**（「先不改指针样式」）；选窗口的方式是**鼠标点选——悬停高亮哪个就是哪个**（不是列窗口清单）；边框是**窗口模式另出一份 `_成片.mp4`**，母带保持纯窗口画面（换了边框样式还能重出，不必重录）。

**参数模型（`Core/Models/Recording.cs`）。** 新增 `RecordMode { Fullscreen, Window, Region }` + `RecordOptions`（模式、采集矩形、`Microphone`、`MicDevice`、`HideDesktopIcons`、`HideTaskbar`），默认值就是用户要的默认：**整块虚拟屏 + 不收声**。向导和工具之间只走基元参数表（`rec_mode/rec_x/rec_y/rec_w/rec_h/rec_mic/rec_mic_device/rec_hide_icons/rec_hide_taskbar`），`FromParameters` 反解回来；`Bl()` 特意同时认强类型 `bool` 和 `"true"/"1"` 字符串，因为参数表可能被序列化（`参数表被序列化成字符串_布尔照样认得`）。两个兜底值得记：一个参数都没给 = 整屏不收声；**区域缺宽高的半截参数退回整屏**，而不是录一个 `0x0` 让 ffmpeg 当场拒绝（`区域缺尺寸_退回整屏而不是录一个零宽高`）。`WantsFramedOutput => Mode == RecordMode.Window`——另两种模式录的就是整屏，包边框没意义。`IRecorder.Start` 从"给个屏幕矩形"改成"给一份 `RecordOptions`"，`RecorderSession.Options` 暴露出去，停止时才知道要不要出成片。桌面元素那件事单独一个接口 `IRecordingChrome { Apply / Restore / HealFromPreviousRun }`，实现放 Windows 层（见下）。

**向导窗（`App/UI/RecordPlanWindow.xaml`）。** 588×360，三张可点卡片（全屏 / 窗口 / 自定义区域，默认选中全屏，点谁谁变色）+ 三个勾选（收麦克风声音 / 隐藏桌面图标 / 隐藏任务栏）+ 一行模式说明 + 开始录制/取消。入口是小球右键菜单的「开始录屏」：`App.OnOpenRecordPlan()` 先在录中直接拒绝，再复用 `_planWin` 实例（`{ IsLoaded: true }` 才复用，且复用分支要重新 `Select` 一遍当前模式）。按下开始录制 → 藏掉向导 → 全屏直接 `_onStart`，窗口/区域先挂 `RecordPickOverlay` 拿到矩形再 `_onStart(opt)`，参数一路走 `_executor.RunToolDirectAsync("win.start_recording", …, opt.ToParameters(), …)`。**踩过的坑**：初版 `Height=330`，模式说明那行被裁掉半截——用户会以为卡片点错了，验收截图才发现。

**拾取层（`App/UI/RecordPickOverlay.cs`）不复用 `PickerOverlayWindow`**：那层是 `WS_EX_TRANSPARENT` 的点击穿透层（"叶片指目标"时不能挡住用户要点的东西），这里正相反——**必须挡住**，否则"点选窗口"会顺带把那个窗口里的按钮按一下。代价是 `WindowFromPoint` 只会量到我们自己，只能改用 `EnumWindows` 按 Z 序找（`WindowFinder.TopmostWindowAtPoint`，排 own hwnd + own pid）。悬停识别走 60ms `DispatcherTimer` + `GetCursorPos` 而不是 `MouseMove`：覆盖层拿到的鼠标坐标是 DIP，而窗口矩形是物理像素，取物理值最省事，**还顺带覆盖了"鼠标没动但下面的窗口被拖走了"**。区域模式拖框，小于 40×30 判成手抖、直接取消而不是录一条 8 像素的边。

**采集与收声（`Tools/Media/FFmpegService.cs`）。** 区域靠 gdigrab 自己的 `-offset_x/-offset_y/-video_size`，不需要裁剪滤镜。**`-draw_mouse 1` 必须排在 `-i desktop` 之前**：挂在 `-i` 后面时它其实落到"下一个输入"的上下文，单输入时静默失效（画面有光标只是因为 gdigrab 默认就画光标），加了麦克风后被塞给 dshow 就直接 `Option draw_mouse not found`、整个录制开不起来。麦克风是**第二个输入且排在 `-i desktop` 之后**（dshow 开设备要几百毫秒，放前面会让录制进程晚起步、事件时钟跟着漂），配显式 `-map 0:v -map 1:a -c:a aac`，于是"有麦收声"和"纯视频"共用一条命令；**不收声时命令里一个音频参数都不出现**（有单测锁）。`ResolveMic` 在指定设备名找不到时退回第一个音频输入设备并 warn，一个设备都没有时如实说"这台机器没有可用的麦克风"。

**三个真 bug 的根因，这才是本轮最值钱的部分。**
1. **装机版一勾收声就 `Error opening input files: I/O error`，日志里设备名是 `妤癸犳?(USB Audio)`**。不是 dshow、不是权限——`ListAudioDevices()` 用 `ffmpeg -f dshow -list_devices true -i dummy` 枚举设备名，而 **ffmpeg 往重定向管道里写的是 UTF-8，.NET 默认按系统 ANSI(936) 解 stderr**，"麦克风"三个字被解成三个乱码字，再原样传给 ffmpeg 就成了对不上的设备名。修法一行：`StandardErrorEncoding = Encoding.UTF8`。**这类"设备名变乱码"的错第一反应总是设备不存在，其实是我们自己把名字读坏了**；顺带这也解释了为什么 CLI 手敲同一条命令一直是好的（不经 .NET 解码）。失败呈现按 3.21 的规矩走：用户看到的是「录屏没能开始：… 请取消勾选「收麦克风声音」再录一次」，不是错误码。
2. **勾了"隐藏桌面图标"，桌面整个黑掉**。Win11 24H2 上 `SHELLDLL_DefView` **就是画壁纸的那一层**，`SW_HIDE` 它连壁纸一起没了。真正只画图标的是它下面那个 `SysListView32 "FolderView"` 子窗——只藏它，桌面剩纯壁纸，恢复后图标原样回来（`RecordingChromeService.IconLists()`）。同时纠正一条本轮早些时候的**假阴性**：我一度得出"藏任务栏没用"，因为截图是在 `Restore()` 之后截的；把隐藏和截图放进同一个进程里做，`chrome-01-tray-hide.png` 里任务栏干干净净地没了，`ShowWindow(Shell_TrayWnd, SW_HIDE)` 一直是有效的。另外试过给 DefView/Progman 发 `WM_COMMAND 0x727`（资源管理器自己的"查看→显示桌面图标"开关），在这版 shell 上什么都不做。**顺序是硬要求**：`Apply` 在 ffmpeg 起来之前、`Restore` 在 `Stop` 的 `finally`，否则隐藏/恢复这个动作本身会被录进画面；进程被硬杀时靠启动时的 `HealFromPreviousRun()` + 标记文件补回来。
3. **区域模式下「停止录屏」直接回一句 `Index was out of range (Parameter 'index')`**。只录了一块小区域、而所有点击都发生在区域外面时，规划器一个关键帧都给不出；`BuildZoomFilter([])` 走到分段插值取 `vals[^1]` 当场炸。可达的原因是调用顺序：`PlanToFit` 在 `BuildZoomAsync` 那道 `keys.Count < 2` 守卫**之前**就同时调了 `Plan` 和 `BuildZoomFilter`。修法是在 `BuildZoomFilter` 开头 `if (keys.Count == 0) return "";`（空滤镜串=不放大，本来就是正确答案），并补两条单测把"空 keys 不抛异常"和"动作全在区域外"锁住。

**背景边框成片（`WindowFrameComposer` + `BuildFramedAsync`）。** 用 Skia 现画两张 PNG（背景图 + 圆角/描边/阴影遮罩），ffmpeg 里 `overlay` 贴到画布正中，再和缩放版合成。**布局只缩不放、居中、边长取偶**（`FrameLayout.Fit`，1080p 屏幕贴 1920×1032 的窗口时上下各剩一条底图，仍是"包起来"的观感）。样式在设置「录屏」页一个 `ComboBox` 里换：`blur` 模糊壁纸（当前桌面壁纸虚化）/ `dark` 纯深灰（出片最快）/ `gradient` 深蓝到黑 / `none` 不出成片，存 `AppSettings.RecordingFrameStyle`，默认 `blur`。**一个必须记住的坑**：两张 `-loop 1` 的背景图是**无限流**，合成必须有母带时长收口——本机第一次跑就合出 128MB 还在长的文件（一段 3 秒的窗口录制）。现在 `GetDuration` 拿不到时长就跳过成片并 warn，宁可少出一份产物。

**装机版验收（包 `QiangAssistant-Setup-0.9.0.exe` / SHA256 `AFAB91FB…CAA83568` / 422MB，publish 13:32 晚于最后一处改动 13:31，坑 38 已核）。** 684 单测全绿（本轮新增 `RecordPlanTests.cs` 12 条 + `ZoomPathTests.cs` 2 条）。新探针 `tools/plan-accept.py`：右键小球 → `invoke rec-start` → 截向导 → 点卡片 → 勾三个复选框 → 点开始录制 → 拖框或点选 → 录制中截图 → 停止 → ffprobe 每一份新 mp4 → 打日志尾巴。**区域链路**：拖出 600×500，产物 `录屏_…mp4` 正是 `600x500` + `aac`，录制中的桌面截图只剩壁纸（图标已藏），停止后日志 `已恢复 2 个桌面元素`。**窗口链路**：点选到 1920×1032 的 Explorer 窗口，三份产物 `1920x1032` 母带 / `1920x1032` 缩放版 / `1920x1080` 成片，全部带 aac；日志 `动态缩放: …（13 个关键帧，1.6 倍，3D，提前 0.5s，滤镜 2922 字符）` + `背景边框成片: …（blur，1920x1032 贴在 1920x1080）`，`任务成功: win.stop_recording 耗时 18017ms`。成片第 6 秒抽帧确认近满屏时边框依然成立（圆角、亮边、阴影都在，只是底图只剩上下两条）。**探针自己的坑**：第一版拖框拖出来的区域偏成 390×325 且起点错了——`SetCursorPos` 是异步的，`mouse_event` 按下落在**上一个**光标位置，必须轮询 `GetCursorPos` 直到等于目标再按（坑 70）。

### 3.47 录屏第十三批：背景不动、卡片会转——把「点击边角出画」拆成三个根因（2026-09-28 下午，用户给两段 FocuSee 窗口录制参考片 `D:\software\focusee\录屏\ChatGPT 2026-09-28 15-02-54.mp4` / `_1.mp4`：「2D缩放和3D缩放方面好像他做的更好一点，包括背景方面，包括鼠标指针的跟手方面……尤其是在点击边角边缘的东西的时候，我们目前的效果还比它差一点点」+「我在桌面上已经打开了一个focusee，你可以看一下他选择窗口的原理」）

**先说结论：出画不是"边框留的余量不够"，是三层东西叠在一起，只补第一层没用。**
1. **`perspective` 的 `sense` 用错了，等于"把内容推出画面"而不是"把卡片转一下"**。默认 `sense=source`（官方文档：把源的四个角映射到一个内接梯形）的实际观感是**轮廓不变、内容被拉伸出去**——边角内容正好被推没。要的是 `sense=destination`：把源四角送到给定的四个点，**轮廓真的旋转，梯形外面全是透明**。
2. **滤镜挂错了层**。原来是先把卡片 `overlay` 到背景上、再对整张合成图做透视，于是**背景陪着卡片一起缩/转**（用户说的"背景方面他做的更好"就是这个观感差别：FocuSee 的壁纸阴影是钉住的）。现在 `BuildMatteZoomArgs` 的图是 `[lay]→{tilt}[card]→{camera}[camz]`，**透视和镜头都只作用在卡片层**，最后才 `[bg][camz]overlay=0:0`。
3. **相机取景框能走出卡片**。卡片只占画布 84%×87%，而 `crop` 的 x/y 是在整张画布上夹的，推到 1.3 倍看边角时取景窗直接吃进背景余量，画面里就出现大块空背景。**修法：给 `BuildCameraFilter` 加一个 `ViewportRange(X,Y,W,H)`**，夹在卡片的矩形里而不是画布里（`ZoomPathPlanner.ViewportX/Y`，默认参数下退化回全屏路径的老行为，字节级不变）。同时 `FrameLayout.Fit` 从"只缩不放"改成**允许放大到 `MaxUpscale = 1.6`**（在 `marginRatio = 0.03` 内），1322×800 的窗口现在贴成 1678×1016 @ (121,32)，边角内容推到极限也还在卡片里。

**阴影/描边搬到 plate 层，是"卡片真的在转"的关键。** `WindowFrameComposer` 现在画三张图：`backdrop`（只有壁纸/渐变，画布尺寸，**静态**）、`plate`（画布尺寸的透明 RGBA：阴影 + 2px `#FFFFFF` alpha-0x59 亮边，**按卡片尺寸和位置画**）、`mask`（内容尺寸的圆角白矩形，`CornerRadiusPx = clamp(contentHeight*0.008, 5, 26)`）。`plate` 和 `cut` 遮罩合成后**跟着卡片一起进透视**，所以旋转时阴影和圆角边一起转；`backdrop` 永远不动。

**`unsharp` 必须挂在最终 overlay 之后**（它会把 yuva420p 吃成 yuv420p，链路中间用就丢 alpha，坑 73）。锐化仍按镜头状态门控 `enable`，深推那一档才加。

**坐标换算收成一个入口**：`FFmpegService.PlanFilters(events, duration, winW, winH, fps, opt, matte, log)` → `FilterPlan(Keys, Camera, Tilt, Sharpen, Clusters)`，内部对同一个 `keys` 分**两套坐标**各算一段（`OnCanvas` 给相机和锐化、`OnCard` 给透视，倾角再乘 `layout.Scale` 才是画布上的像素），滤镜超 24000 就 `MaxClusters /= 2` 重划。录制器 `PlanToFit`、单测、离线探针现在共用这一份，不会再出现"测试绿的实现和真机跑的不是同一套换算"。

**离线渲是真看片定的型，不是猜的。** `%TEMP%\fs\rc\` 里一个临时控制台工程（STA `Main`，引用 Tools 项目）拿**真实母带** `录屏_20260928_145752.mp4`（1322×800 / 60fps / 39.23s）+ 一组人造边角事件（点右下 (1300,780)、点左上 (26,24)、点右上 (1298,30)、框选、键入），走 `FrameLayout.Fit → WindowFrameComposer.TryBuild → PlanFilters → BuildMatteZoomArgs → 随包 ffmpeg`。结果：19 个关键帧，滤镜 `3067+2855+108`＝6030 字符（预算 24000），30 秒渲完。`rc/sheet-3db.png` 抽帧确认——静态壁纸、卡片轮廓随推进旋转、圆角+亮边+阴影都在转、推到最大时卡片自己的边落在画面内，正是 FocuSee 参考片 `fs/a-6.png` 的观感。**这一轮全部视觉判据来自这条离线链**：不占用户桌面、可以任意重渲，比装机版重录十遍快得多。

**690 单测全绿**（本轮新增 3 条：`RecordPlanTests` 的 `边框先贴_镜头才走得进背景余量` / `透视只作用在卡片层_排在镜头之前`，`ZoomPathTests` 的 `取景框不许走出卡片`；重写 4 条过时的 4-input 图签名断言）。锁住两件事：matte 路径的 `Camera` 里**没有** `perspective`/`unsharp`、`Tilt` 里**有** `sense=destination`、`crop=1920:1080:`；纯全屏/区域路径的 `Camera` 里 `perspective`（source 语义）+`unsharp` 照旧、`crop=1322:800:`、`Tilt`/`Sharpen` 为空——**没录窗口模式的用户拿到的 `_缩放.mp4` 一个字节都没变**。

**装机版**：包 `QiangAssistant-Setup-0.9.0.exe` / SHA256 `642121E2…076ED` / 422MB。最后一处改动 15:50:32 < publish `QiangAssistant.Tools.dll` 15:51:01 < 出包 15:55，已装机 DLL 与 publish **同哈希**（`7ad00ff3…`），坑 38 已核。**窗口模式的用户点击验收还欠着**（跟手那半句也还没做，见下）。

**从桌面上那个 FocuSee 学到的（`.pack/uia-focusee.csv` / `-2.csv`，15:53 两次转储）。** 它的向导是一个**独立窗口**（`Window "FocuSee"`，1000×284 @ (460,374)，标题文本「请选择录制方式」），**四张带插图的卡片**：`全屏 / 自定义区域 / 窗口 / 设备`，每张 180×169、内含一张 140×79 的示意图；右边一列「设备&工具」把**摄像头状态（未检测到摄像头 + 进度条）、麦克风 ComboBox、提词器按钮**全放在选模式这一屏里。我们的向导是 3 张卡、无插图，麦克风是复选框、设备选择在设置页。**值得抄的两条**：① 卡片配图（"选哪种"最直接的判据就是图）；② 录制前那一屏就能选麦克风设备，不用跳设置。

**踩到的一条硬钉子（别再试）**：`tools/uia.ps1 invoke 窗口 -ProcId <focusee pid>` 报 "invoked"，但重转储 UIA 树**完全没变**——跨进程按名字的 InvokePattern 在它的框架上没用（坑 74）。而且那次操作**可能碰了用户自己的微信窗口**（转储差异里出现了微信的窗口行），之后我就停了这条线，没有继续在他的实例上做点击类实验。**结论：FocuSee 点「窗口」之后到底怎么呈现（是全屏蒙层还是逐窗口高亮）还没看清，这条要留给用户现场演示或者它自己的文档。**

**「鼠标指针跟手」这一半我拆成两个不同的问题，都还没做**：
- **镜头跟手**：FocuSee 是光标一路走镜头一路跟，我们只在点击/框选/键入处建关键帧，鼠标移动不进规划器。要做就得让 `InputEventSampler` 把它本来就在采的 ~30Hz `GetCursorPos` 流**留下来**当软目标（现在只用来判点击位置，采完即丢），并且要新增一种"跟随时低倍、点击时高倍"的分层倍率——风险很实在：关键帧数量上去后滤镜串会撞 24000 字符预算（本轮 19 帧已经 6030 字符）。
- **光标清晰度**：成片里光标是**烧在母带上的**，卡片放大 1.269 倍 + 始终挂着的 `tmix=frames=3`（180fps 亚帧混帧）会把固定像素的系统光标糊掉、放大。真要跟 FocuSee 一样清晰，得走"抠掉画面里的光标、按事件流重画矢量光标"那条路（`InputEvent` 里已经有 x/y，缺的只是渲染层），这是整轮新活，不该塞在这轮里顺手做。
**下一轮先问用户要哪一个**——两条的代价和收益完全不同，别自作主张挑清晰度那条。

### 3.48 录屏第十四批：上一轮是**退步**（7 分 → 5 分），根因是一个坐标基准错（2026-09-28 傍晚，用户给装机版成片 `C:\Users\Administrator\Videos\QiangAssistant\录屏_20260928_160750_成片.mp4`：「目前的这个3D缩放在斜角部分都有点抽拉的变形了，而且返回全屏时也有点抽搐，跟背景的配合也不是很好。这个背景也不好看，好像还不如上一个版本的好看……如果你之前做的那个3D缩放的版本，我打个7分的话，现在这个版本确实更激进了，但是也更抽搐了，失真的更多了，反而只能打个5分左右」）

**先记住这条教训：用户说"更激进了但更抽搐了"的时候，别再调参数，先怀疑实现。** 我上一轮把 3.47 的三个修复当成"还可以更狠一点"，把卡片撑到画幅 97%（`marginRatio` 0.03）并让透视挂满幅，结果三个症状（抽拉变形 / 返回全屏抽搐 / 背景不搭）全变严重了。**这一轮没有新想法，只有一个找出来的 bug。**

**一个 bug 解释三个症状：`perspective` 的角点基准不等于它所在那一帧的尺寸。** 3.47 把透视挪到卡片层以后，`BuildTiltFilter` 仍然被喂 `layout.ContentW/ContentH`（1678×1016）当"四个角点的跨度"，可它实际跑在**画布尺寸**的 `[lay]` 流上（1920×1080）。`perspective` 的 8 个角值是**相对被处理那一帧**的，于是即使倾角为 0，它也是一张**恒定的 87%×94% 左上角锚定的压缩图**：
- 倾角一开 → 在这个错误的基础上再叠 shear，观感就是"抽拉"（边角被拽长，且长得不对称）；
- `enable` 是硬门控 → 倾角归零那一帧画面**瞬间弹回**满幅，这就是"返回全屏时抽搐"；
- 压缩是以左上角为原点 → 卡片相对静态壁纸整个偏了，所以"跟背景的配合不好"。

**修法：让透视跑在真正的卡片层上，并且角点基准就是那张层的尺寸。** `FrameLayout` 新增三个量：`Pad`（四周给阴影和旋转留的一圈，`clamp(min(X,Y), 4, 88)`）、`CardW/CardH = ContentW/ContentH + 2*Pad`、`OnCard(k)`（取景中心换算到卡片坐标）。`WindowFrameComposer` 的 `plate` 从**画布尺寸改成卡片尺寸**（阴影画在 `Rect(Pad,Pad,vw,vh)` 上，`DrawShadow` 新增 `room` 参数，`reach = clamp(h*0.06, 10, Pad/2.4)`——底边要铺 2.4×reach，不按 pad 推就会切出一圈硬边）。`BuildMatteZoomArgs` 的图变成：
```
[1:v]scale=CW:CH,format=yuv420p[vc]; [3:v]format=gray[m]; [vc][m]alphamerge[cut];
[2:v]format=yuva420p[pl]; [pl][cut]overlay=Pad:Pad:shortest=1[card0];
[card0]fps,{tilt}[tiltc];                     ← 透视在 1686×1080 这张上转，基准就是它自己
[tiltc]pad=CANVAS_X:CANVAS_Y:color=black@0[lay];  ← 转完再补回画布位置
[lay]{camera}[camz]; [0:v]format=yuv420p[bg]; [bg][camz]overlay=0:0:shortest=1{sharpen}[vout]
```
`PlanFilters` 里对应改成 `BuildTiltFilter(ToCard(keys, m), m.CardW, m.CardH, fps, opt with { TiltPx = round(opt.TiltPx * m.Scale) }, destination: true)`。**倾角像素也要乘 `Scale`**，否则放大后的卡片在画布上看起来比设置值"斜得轻"。零倾角时现在产出的是**字面恒等**（`Add()` 丢掉全 0 段 → `[card0]null[tiltc]`，`Tilt` 是空串），这条被单测锁住了（坑 76 的判据）。

**背景退回上一版的观感：`marginRatio` 0.03 → 0.07。** 1322×800 的窗口现在贴成 **1534×928 @ (193,76)**（占画布宽 80%，`Pad = 76`，`CardW×CardH = 1686×1080`）。用户说的"背景不如上一版好看"本质是**卡片撑满画幅之后壁纸只剩边角一小条**，虚化的层次根本看不见；留出 7% 才有 FocuSee 那种"桌面上一张浮着的卡"。`MaxUpscale = 1.6` 保留（放大本身没错，撑太满才是）。

**证据链还是那条离线链，但这次先抽帧看了用户给的坏片。** `fs/sheet-1s.png`（用户的 `录屏_20260928_160750_成片.mp4`，1fps）里能直接看到过度剪切：卡片四边长比接近 0.6，壁纸被一起推歪。对比 `fs/fs-sheet-1s.png`（FocuSee 参考片同法抽帧）：**倾角很轻、边框很细、壁纸纹丝不动**。修复后的 `rc/sheet-fix.png`（8 个时间点，同一条 `%TEMP%\fs\rc` 离线链、同一组人造边角事件）里卡片是刚体在转、壁纸静止、圆角+亮边+阴影一起走，跟手那档 `n-4.6.png` 是回到中立的一帧——不弹、不缩。18 个关键帧，滤镜 6034 字符（预算 24000）。

**691 单测全绿**（净增 1）。改动/新增的锁：
- `ZoomPathTests.零倾角时透视必须是恒等`：平的关键帧 → `Assert.Equal("", BuildTiltFilter(flat, 1686, 1080, 60, …, destination:true))`；有倍率的关键帧 → 含 `sense=destination`、含 `1686-`、**不含 `1920`**。（这条一开始写成 `Contains("sense=destination")`，错了：全 0 段被 `Add()` 丢掉，字符串是空的。）
- `RecordPlanTests.规划入口按画布与卡片分两套坐标`：`Contains($"{layout.CardW}-", matte.Tilt)` + `DoesNotContain($"{layout.CanvasW}-", matte.Tilt)`——**这条就是本轮 bug 的回归锁**。
- `边框布局给卡片留出阴影和倾角转的余地`（原 `_把窗口放大到几乎占满画布_居中_边长取偶`，那个"97% 画幅"的断言本身是这轮要推翻的目标）：`ContentW/1920 ≥ 0.78`、`X/Y ≥ 48`、`Pad ≤ min(X,Y)`、`CardW ≤ CanvasW && CardH ≤ CanvasH`。
- `边框成片靠遮罩贴图且保住音轨`：`overlay={Pad}:{Pad}:shortest=1[card0]`、`pad={CanvasW}:{CanvasH}:{X-Pad}:{Y-Pad}`、`[card0]null[tiltc]`、`[lay]null[camz]`；`透视只作用在卡片层_排在镜头之前`：`[card0]fps=60,perspective` 且 perspective 在 `pad=1920:1080` 之前。

**2D 没被连带动**：`TiltPx = 0` 的离线路径渲出来 `perspective` 出现 0 次（`filters-2d.txt`），`[card0]null[tiltc]`；纯全屏/区域路径的图一个字节都没变。

**装机版**：包 `QiangAssistant-Setup-0.9.0.exe` / SHA256 `75FF55FF…0A11A5` / 422MB / 出包 18:33。三处改动最晚 16:53:23 < publish `QiangAssistant.Tools.dll` 17:05:22（坑 38：publish 保留编译产物 mtime，只要它晚于最后一次源码编辑就是新的）。已覆盖安装，装机 `QiangAssistant.Tools.dll` 与 publish **同哈希**（`37630d04…65930c`）。

**用户重录验收（`录屏_20260928_191711_成片.mp4`，30.8s/60fps/1080p，28 关键帧）：「我感觉没什么问题了」，并要我把三条症状逐条核。** 这次不靠眼睛，用两条可复现的量化判据（脚本 `%TEMP%\fs\v1917\{edges,analyze,bg3}.py`，都是 ffmpeg 解码成 rawvideo 走管道给 python，无第三方依赖）：
- **抽拉**：卡片内容近乎纯白、壁纸偏蓝，所以"白像素连续列/行"就是卡片的包围盒。满幅静止档量到卡片宽 **382px（480 缩略坐标），理论值 383.5** ⇒ 零倾角那一档不再被压缩（修复前是 87%×94%）。卡片完整可见的 494 帧里上下边左右错开 ≤4px（=画布 16px），95% 的帧为 0。
- **弹跳**：宽度时间序列**没有一次"相邻两帧方向反转且两端都 ≥6px"**（这就是肉眼看到的抖/弹）；最大单帧变化 16px 出现在开头 0.75–0.82s 的推进坡道上，且是 436→452→468 单调递增 = 缓动，不是硬跳。
- **背景**：取画布最左 117px（卡片阴影最远铺到 117，所以这条是纯壁纸）对首帧比，**MAD 中位 0.06/255** ⇒ 壁纸逐帧钉死。
**顺手排掉两个假信号（别再踩）**：① 逐帧哈希背景补丁得到"261 种内容"——那是 **x264 对静止区也逐帧重量化**，不是位移，判静止要用 MAD 不要用哈希；② 用"最左白列"量剪切，在镜头推进后量到的是**应用自己的深色侧栏**而不是卡片边，必须先按包围盒筛出"卡片完整可见"的帧。
**锐化没碰到背景，是构造上的巧合而不是设计**：`unsharp` 挂在最终 overlay 之后（坑 73 要求），但取景框被夹在卡片矩形内（坑 75），所以门控打开（深推）那一刻壁纸必然已被卡片铺满——两条修复互相兜住了。反过来说：**只要以后放宽取景框，背景就会开始被锐化**。**欠用户的一次窗口模式重录验收**——请直接拿同一个 ChatGPT 窗口点边角录 30 秒，看这三条是不是真的消了：斜角抽拉、返回全屏弹一下、背景配合。

### 3.49 清晰度第十五批 + 设置页文案统一（2026-09-28 晚，用户：「现在录屏缩放方面没有什么问题，但是清晰度方面有一种好像过度锐化的感觉。你还有什么办法可以让清晰度更高吗？录屏出来的画质更好。」→ 批定方案 2 时补一句「另外设置里面的参数，不要搞得太复杂了，尽量简单，让别人能够听懂。现在的介绍以及开关按钮感觉有点长且有点乱，或许需要统一一下这些开关按钮以及介绍的风格」）

**缩放已经不再被投诉，这一轮的两件事分别是"画质"和"看得懂"。** 清晰度那条我先算了几何，没有直接调旋钮——**边框成片的总放大倍率是 1.16（卡片贴画布）× 1.6（镜头深推）= 1.86 倍**，源是 1322×800 的窗口。1:1 以上的像素全是 lanczos 插值出来的，`unsharp` 救不回不存在的细节，只会把**插值振铃**和**母带的 x264 压缩环**一起抠硬——用户看到的"过度锐化"就是这么来的。

**改动一：`SharpenAmount` 0.15 → 0.05**（`ZoomPathPlanner.cs`）。留 0.05 而不是 0：静止档只有 1.16 倍，那一档的像素基本是真的，轻轻提一笔笔画还划算；深推档靠 `enable` 门控，0.05 的振铃已经看不出来。为什么不是 0——同一段文字按真实链路放大 1.86 倍做对比图（`%TEMP%\fs\v1917\crf-sharpen.png`），0.15 与 0 的差别本来就很小，代价却是笔画发硬发亮；0.05 落在"仍有一点挺括、没有白边"的位置。

**改动二：母带 `-crf` 20 → 16**（`FFmpegService.BuildRecordingArgs`，只改实时 gdigrab 那一条）。母带要拿去放大，压缩痕迹会被一起放大。数字是**一次采集、三路同时编码**量出来的（ffv1 无损参考 + crf20 + crf16 同一条 stdin）：**PSNR 45.72dB → 46.88dB，体积 367KB → 413KB（+13%），两档速度都是 20.9× 实时 ⇒ 零掉帧风险**。
**两种测法作废，别再踩**（细节在坑 78）：① 拿已压过的 crf20 母带再压一遍比两档 crf（54.77 vs 54.83，第一次生成已经把细节毁了，量不到差异）；② 分三次独立录屏再两两比 PSNR（48.36 vs 20.74，屏幕内容本身在变，时间上根本没对齐）。

**没选的两条**（用户明确不要加复杂度）：把母带录成 4K 再从 4K 下采样（本机屏幕只有 1080p，gdigrab 采不出真 4K，见 3.44）、深推时降倍率（直接和"看得清细节"冲突）。`BuildTrimArgs`/`BuildConcatReencodeArgs` 里的 `crf 20` 和最终成片的 `medium`/`crf 18` 都**故意没动**——那些不是"放大链路的源头"。

**单测**：`ZoomPathTests` 里两处跟着改（滤镜串断言 `unsharp=5:5:0.05:5:5:0.0`、`Assert.Equal("16", Flag(args, "-crf"))`）；`RecordPlanTests` 那两处是把 `"unsharp=5:5:0.15:0:0"` **当参数传进** `BuildMatteZoomArgs` 的，跟默认值无关，不用改。**691 全绿。**

#### 设置页：统一成"短标题 + 控件 + 一行灰字"

**先确认安全边界：`SettingsWindow.xaml.cs` 只按 `x:Name` 和 `ComboBoxItem.Tag` 读写，从不匹配 `Content` 文本**（`SelectTag()` / `(SelectedItem as ComboBoxItem)?.Tag`）。所以下拉项的文案是随便改的，而 `Tag` 一个都不能动。全部 33 个具名控件原样保留。

**新四种样式**（`Window.Resources`）：`Field`（12.5 SemiBold `#343A40`，`Margin 0,10,0,2`）= 一行短标题；`Hint`（11 `#868E96`，wrap）= 灰字解释；`HintBox`（Hint + 缩进 20）= 跟在勾选框下面、和勾选框的**文字**对齐而不是和边框对齐；`Box`/`Combo`/`Input` 把原来散在各处的 `Margin` 和 380/300 两种宽度统一成 **280**。长内容的输入框（Base URL、四个工具路径）不加 `Input`，保持整行拉伸。

**文案规则：标题只说"这是什么"，解释一律挪进灰字，不许留在标题括号里或下拉选项里。** 改前最狠的那条是「3D 倾斜强度（只在选了「3D 透视」时生效：镜头推到点击上并停住时，顶边向内收窄画面高度的百分之几，左右同理；推近退回时按比例缓入缓出，全景一个像素都不倾。0 = 等于 2D）」——现在标题是「3D 倾斜强度」，灰字是「只在选了 3D 时生效，数字越大越立体；填 0 就等于 2D」。同理：`60 帧（推荐：运镜看着才顺，本机实测能采满）` → `60 帧（推荐）`，`3D 透视：推到点击上停住时微微立起来（像显示器略微转过来）…` → `3D 透视` + 一行灰字；「本地 Whisper（未集成）」→「本地 Whisper（暂不支持）」；`启用 LLM 意图路由` → `让 AI 理解指令`；`允许把截图上传给视觉模型（…）` → 短标题 + 灰字。

**顺带两处结构**：① 红点那句（「小球上的红点只是正在录的指示，点它不会开始也不会停止」）原来在**教程和录屏页各写一遍**，现在只在教程留一份；② 教程里那条 200 字的「录屏：」大段落拆成独立的「五、录屏」三行（怎么开始 / 怎么停止 / 想调参数去哪），后面的编号跟着往后挪一位。

**这一轮的验收判据不是"没报错"而是"用户看得懂"**：装机版里逐页截图核对，重点看三件事——标题行有没有超过一行、灰字有没有把控件挤到下一屏、下拉项选中后 `Tag` 有没有真的落进设置。

**装机版**：包 `QiangAssistant-Setup-0.9.0.exe` / SHA256 `1CC1D77D…24E715F8` / 422MB / 出包 20:02。装机 `QiangAssistant.dll`（主程序集叫这个，坑 56）与 publish **同哈希** `ac16c040…`，`QiangAssistant.Tools.dll` 同哈希 `11183cd5…`，publish mtime 20:02:55 > XAML 最后一次编辑 20:01:54。
**七个页签逐页截图（`%TEMP%\x2-set.png` `x2-set2.png` `x3-{语音,工具路径,隐私与安全,ai,tut3}.png`，`tools/fore-accept.py settings` 一次弹出 + `uia.ps1 select <页签> -Within settings-win` + `.pack/shotwin.ps1`）全过**：① XAML 运行时能加载（`StaticResource` 写错就是开不出窗口，第一次 `Style={StaticResource Field}` 少半个引号就是这么发现的）；② **下拉项显示的正是新文案**（「60 帧（推荐）」「3D 透视」「微信输入法」「蓝白桌面（推荐）」），而 `Load()` 是按 `Tag` 选中的 ⇒ 改 `Content` 没有打断读写；③ 每个标题都只占一行，灰字最长两条（窗口背景、保存位置）换到第二行，没有把控件顶出可视区。
**两个探针坑**：`select` 页签名必须**带原文里的空格**（`AI 模型`，写成 `AI模型` 会静默 MISSING，截图还是上一页）；`select` 之后要 `sleep ≥1s` 再截，否则截到切换前的内容（第一次那批五张里三张是旧的）。滚动用 `SetCursorPos` 到窗口中心 + `mouse_event(MOUSEEVENTF_WHEEL)`，比找 ScrollViewer 的 ScrollPattern 省事得多。

**清晰度那一半（#111）到"进了装机版"为止是客观确定的**（哈希一致 + 单测锁住 `unsharp=5:5:0.05` 与 `-crf 16`），但"还锐不锐"只有用户重录一次能判——**没有跑 `tools/rec-accept.py`**：它会真录并大量移动光标，而用户当时正在微信里打字，这种探针不能插队。

### 3.50 清晰度第十六批：把"还是糊"拆成四道，量完发现只有一道值得动（2026-09-28 深夜，用户：「还有任何办法可以让它更清晰吗？我重新录了一下，感觉还是微微的有点糊呢。可能加了一点点的锐化，但感觉跟别的比就是不太一样，别的就是更清楚一点」）

**这一轮先换了方法。** 上一轮我调的是自己链路上的旋钮（锐化、crf），用户拿的是"跟别的比"的感觉——那就别猜"别的"是什么，直接量它。对照物就在本机：`D:\software\focusee\录屏` 里躺着 FocuSee 的**成对文件**（原始录制 + 它的导出，同一时间轴、同样帧数），加上今早那份 `focusee_camera.csv`（逐帧 zoom/center/persp/psnr）。四道候选逐个量，结果三负一正。

**① 编码码率——唯一确定的正收益，改了。**
- 母带 `BuildRecordingArgs`：`-crf 16 → 12`。同一判据（一次采集、六路同时编码，各自对 ffv1 无损参考量 PSNR，264 帧）：**50.84dB/1308KB → 54.31dB/1712KB（+31% 体积），编码耗时 1.566 → 1.593 秒（+2%）**。实时这一遍的瓶颈是 preset 不是 crf，veryfast 下 2.8× 实时的余量几乎没动 ⇒ 不丢帧。
- 两处终编（`BuildZoomArgs`、`BuildMatteZoomArgs`）：`medium/-crf 18 → 14`。判据换成了**用户自己那条 3541 字符的真实滤镜串**（从当天日志里捞的 `-vf`，12 秒），跑两遍与同一条链的 `-qp 0` 渲染比：**crf18 = 47.25dB/0.99691/6.6MB → crf14 = 50.68dB/0.99834/9.2MB(+39%) → crf10 = 54.12dB/12.4MB(+87%)**。拐点在 14，再往下是纯体积。
- `VideoEncodeArgs`（转格式那条通用 `crf 18`）**没动**——那是给用户压文件的，体积是它的 KPI，不是放大链路的源头。

**② 窗口模式卡片那 1.16 倍放大——量出来只有 4%，不值得改观感。** 拿用户 20:21 那段窗口母带（1322×800）离线合两张画布：现状（放大到 1534×928 贴 (193,76)）和"卡片按 1:1 贴 (299,140)"，在同一段文字块上量归一化边缘陡度。1:1 那张的 `mean|g|`=26.586 对源帧 26.515（**逐像素相同**）；1.16 倍那张 21.952，而纯几何稀释的预测值是 26.515/1.16=22.86 ⇒ **插值本身只额外吃掉约 4%**。也就是说"卡片铺满画布"这个观感只花了 4% 的锐度，把它改成 1:1 会让卡片明显变小、背景变宽（用户明确要求过留边）。**不改。**

**③ 静止档要不要加锐——不要，FocuSee 自己就没加。** 它的 csv 尾部（idx 308+）是 `zoom=1.0000 / cx=cy=0.4999 / persp=0.0000 / psnr 40→51dB`：静止档的导出对它自己的原始录制**几乎是逐帧直拷**。所以"给静止档补一笔全局锐化"会把我们往对照物的**反方向**推。这条假设被数据直接否掉了——幸好先量的。

**④ 它的放大档是不是更清楚——目视相反。** 把它的导出（3372×2160，放大档、带倾角）按 `1920/3372` 折算到"用户屏幕上同样大小"，和我们 20:32 全屏成片的 1.6 倍档取同样表观字号的文字块上下堆在一起看（`%TEMP%\q16\cmp_zoom2x.png`）：**FocuSee 那一半笔画更灰、边缘更软**。所以"糊"不是它的放大算法比我们好。

**"那就照抄它录 4K"——用户问「加了之后确实能更清晰吗？你预计」，于是把 4K 真量了一遍，结论是不要。** 判据仍是坑 78 那套（一次 `-t 6 gdigrab` 采集，同一进程里同时出 `ffv1` 无损参考 + 1080p/4:2:0/crf12（现状）+ 1080p/4:2:0/crf8 + 1080p/**4:4:4**/crf12 + 4K/4:2:0/crf12 + 4K/4:4:4/crf12），再对每一路跑真实的 1.6 倍镜头（`crop`+`scale`），对"无损参考做同一次放大"量 PSNR。取文字密集区 `crop=1200:670:480:240,scale=1920:1072`（**必须偶数**，见坑 83），终编按线上 `medium/crf14`：

| 母带 | y | u | v | avg |
|---|---|---|---|---|
| 1080p 4:2:0 crf12（**现状**） | 53.03 | 46.48 | 47.23 | 49.91 |
| 1080p 4:2:0 crf8 | — | — | — | 51.15（qp0 终编） |
| 1080p **4:4:4** crf12 | 53.02 | **58.05** | **58.78** | **54.19** |
| 4K 4:2:0 crf12 | 50.87 | 59.96 | 61.26 | 52.41 |
| 4K 4:4:4 crf12 | 52.42 | 60.38 | 61.73 | 53.89（qp0 终编） |

三个读法：① **糊的是色度，不是亮度也不是码率**——现状放大后 y 有 53dB、u/v 只有 46/47dB，而把母带从 crf12 提到 crf8 对 u/v **一点没动**（46.56/47.30 → 46.60/47.36），所以"再压得狠一点"这条彻底堵死；② **4K 买到的正是色度密度**（u/v 46→60），但**赔上亮度**（y 53→50.9，多出来的像素全是插值出来的，离无损放大更远），净收益 +2.5dB，代价是母带 3.7 倍体积 + 4K 滤镜链；③ **同样花 4:4:4 的钱买色度，1080p 比 4K 划算得多**：亮度不掉、色度反超、这次样本里母带反而更小（811KB vs 现状 1199KB）。静止档单独看也是同一结论：4K 对无损参考只有 y 36.8dB（1080p 是 53.9），放大→再缩回的往返损失是净亏。**所以 #114 的 4K 方案否掉**；上一段写的"剩下的唯一大杠杆 = 4K 采集"作废，真正的杠杆是**母带色度格式**。

**母带 `yuv444p` 的代价要单独判，不能拿上一轮那句"赌播放器"一句话带过。** 上一轮（3.49 的判断沿用下来）我在静止档用 `format=gbrp` 量到 4:4:4 略好，就因为"High 4:4:4 profile 用户播放器可能不解"直接否了——但那个风险只落在**用户会直接打开的那个文件**上：开了缩放时，母带只是中间产物（给用户看的是 `_成片`/缩放版，都是 yuv420p），4:4:4 白赚；**关掉缩放时母带就是交付物**，才需要保守。所以设计是"按 `recordingZoom` 分流 pix_fmt"，不是全局换。另一件必须真机验的事：放大链里 `fps/tmix/scale/perspective/overlay/alphamerge` 任一环节把 4:4:4 悄悄降成 4:2:0，收益就归零——线上命令跑一遍抽帧量 u/v 才知道。

**单测**：`ZoomPathTests` 两处跟着改（`Flag(args,"-crf")` = `14` / `12`，注释里带上本轮数字）。**691 全绿。**

**装机版**：`QiangAssistant-Setup-0.9.0.exe` / 422MB / SHA256 `FCE946AF…6044B` / 出包 21:26。`tools/reinstall.ps1` 安装退出码 0，装机 `QiangAssistant.Tools.dll` = `CEFA43270751936E…` **与 publish 同哈希**（这一轮的改动全在 Tools 里），主程序集 `QiangAssistant.dll` = `AC16C04066FDC004…`（与 3.49 那轮一致，本轮没碰 App）。`tools/launch.ps1` 起 pid=30140。**"还糊不糊"仍只有用户重录能判**——本轮没跑 `tools/rec-accept.py`（它会真录并移动光标）。

### 3.51 把 FocuSee 拆开看：它的"4K"是假的，真病因是 ClearType 被 4:2:0 吃掉（2026-09-28 深夜，用户：「你要不要研究一下 focusee 是如何实现的呢？他的录出来就是比你的稍微清晰一点」）

**先承认对不上。** 3.50 我写下"它的放大档按同表观字号目视比我们还软"，但用户的主观判断一直成立，说明我漏了一层——所以这轮不去调参，直接把它本机装的东西全拆开。

**它的实现（读文件读出来的，不是猜的）**：`D:\software\focusee\FocuSee\FFmpeg\` 里躺着它自带的 ffmpeg（`N-111327`，`--enable-libx264 --enable-nvenc --enable-amf --enable-libmfx`，shared 构建），旁边是 `CaptureDesktop.dll` / `SimpleCapture.dll` / `MultiMediaRecorder.dll` / **`D2dRender.dll`** / **`CameraToYUV.dll`** / `VideoFrameTool.dll` / `FFmpegShell.dll` / `GpuEncode.dll` ⇒ 管线是"采集 → **Direct2D 合成/缩放** → 自己写的 RGB→YUV → libx264"，跟我们一样是 ffmpeg/x264 家族，没有魔法。`DefaultSetting.json` 里是镜头与外观默认值（`cameraZoom 0.8`、`backgroundPadding 0.05`、`cursorSize 2`、`backgroundRound 0.04`），**没有任何画质/分辨率/码率字段**——画质决策在代码里。

**它的产物规格（`ffprobe` 七条成片）**：全部 `h264 / **Main profile / yuv420p** / level 5.1 / **30fps** / bt709 / tv range / 无 B 帧 / Lavf60.10.100`，分辨率 3840×2160（全屏）或 3372/3394×2160（自定义区域），码率 8.5~25Mbps。**注意它连母带都是 4:2:0**，所以它没有走"4:4:4"这条路。

**它的"4K"是 1080p 放大出来的——这条能证，而且它自己项目里的母带直接招了**：拿同样相对位置裁两块（它 3840×2160 的右下角 900×200，我们 1920×1080 的右下角 450×100，都是画面的 23.4%×9.3%），里面都是任务栏时钟，**同一个系统 UI 元素在它那一帧里正好大 2 倍** ⇒ 桌面按 1080p 渲染、帧按 4K 存，中间那 2 倍是插值的。更直接的证据在它的项目目录里：`D:\software\focusee\新建文件夹\*.focusee\recording\display-0.mp4` 实测是 **1010×762 / 1280×820 / yuv420p / Main / 30fps / 0.9~2.2Mbps**，`metadata.json` 里 `recordingScale: 1`。**也就是说 FocuSee 的母带比我们的还糊**（我们 crf12 1080p60，它 0.9Mbps 区域 4:2:0），4K 只出现在**导出那一步**（`fit-inside 3840×2160`：1280×820 → ×2.634 → 3372×2160，和文件名里的尺寸对得上）。3.50 结尾写的"它靠 4K 采集买到色度密度"因此也要打折——**它是在离线导出里放大的，采集端没有任何超能力**。

**那它到底赢在哪：导出那一遍的三件事，全都在离线、全都不用换采集规格。**
1. **输出文件的色度网格**：终片是 4K/4:2:0 ⇒ 色度 1920×1080；我们终片是 1080p/4:2:0 ⇒ 色度 960×540。在 1080p 屏上播，它等于满色度、我们是半色度。**这一维我们之前测的 `yuv444p 母带`（放大档 49.91 → 54.19dB）和它的"4K 导出"（→ 52.41dB）打的是同一个靶，但它的做法零格式风险**（终片仍是 Main/4:2:0，任何播放器都吃），我们的做法要赌母带播放器。
2. **`Renderer.Core.dll` 里有 `lumaSharpen` / `chromaSharpen` / `lumaGBlur` 和 `SWS_LANCZOS` / `SWS_SPLINE`**（二进制里扫字符串扫出来的，不是猜的）⇒ 它的渲染器是"lanczos/spline 放大 + **一个专门的亮度锐化核**"。旁证：同一段画面，它导出对自己母带的**每源像素平均梯度比 = 1.584**（纯几何放大应当是 1.00）——导出那一遍确实在加边缘能量，不是还原细节。这也解开了 3.49 那个死结（`unsharp` 0.15 嫌糙、0.05 没感觉）：**在 1080p 域锐化只有"过度"和"没有"两档；在 4K 域锐化、显示时降回 1080p，halo 会被平均掉，才有中间档。**
3. **光标是矢量重绘的**：`recording/` 里存着 `cursor.json`（32×32 PNG + 热点）和 `mousemoves-0.json`，母带帧里**没有光标**，成片里才有一个干净的箭头 ⇒ 它在输出分辨率上重画光标，所以放大时光标不糊；而且轨迹是独立通道，**跟手程度和光标清晰度可以分开调**。gdigrab 烧进来的光标做不到这一点（我们 #109 纠结的"跟手 vs 清晰度"二选一，在它那里不存在）。

**同一批数据里另外三条我试了、都不成立，别再试**：① **终编加码率** `crf14 → crf10`：49.91 → 50.37dB（+0.46dB，体积 +29%），u/v 纹丝不动；② **离线超采样**（`scale 2× lanczos → area 缩回`）：47.16dB，比现状差 2.7dB，源里没有多余细节时放大再平均是纯亏；③ **`-tune zerolatency` 的副作用**（它会把关键帧拉到 4.2~4.5s 一个、关掉 mbtree、启用滚动行内刷新，而 FocuSee 是 GOP 12 / 0.4s 一个）——听起来很像病因，实测**四档变体（现状 / `-g 12` / 去掉 zerolatency 换 `bframes=0:keyint=30:scenecut=40` / 再叠 4:4:4）在放大档全落在 0.13dB 以内**，静止档同样。所以长 GOP 不是我们糊的来源，别为它动录制端。

**没做完的**：FocuSee 官方文档只列导出档位"480P/720P/1080P/2K/4K 或原始分辨率"，没有画质增强/超分的说法；上面第 2 条的锐化强度、第 3 条的重绘细节只能从二进制符号和统计量推断，拿不到它的核参数。

### 3.52 录屏-X6 落地：设置里加「4K 导出」，把成片画布整幅翻倍（2026-09-28 深夜，用户：「在设置里增加一个录制4K的选项，然后你做好了之后，我先看看如果录制4K会不会更清楚」）

**做了什么**：`AppSettings.RecordingExport4K`（默认关）→ `FFmpegRecorder.RenderScale`（开 = 2）→ 只喂给**录完之后那两遍离线加工**：`FrameLayout.Fit(..., renderScale)` 把贴边框成片的画布翻倍，`PlanFilters(..., renderScale)` 把没有画布可贴的那一路（全屏/区域 `_缩放.mp4`）在「整幅 ×N」的坐标系里走。**采集端一个字没改**（3.50/3.51 已经把 4K 采集否掉了）。UI 在设置 →「录屏」页，「转场动态模糊」下面一个勾选框。

**四个必须一起翻、少翻一个就变味的地方**（这条最费脑子，改动前先看这段）：
1. `FrameLayout.MaxUpscale` 要乘 `renderScale`。只翻倍画布不翻倍放大上限，1322×800 的窗口就从"按上下边卡住（1.16 倍）"变成"撞 1.6 上限"，卡片占画幅的比例由 80% 掉到 55%——**用户会先看到"窗口变小了"而不是"更清楚了"**。
2. `FrameLayout.Pad`（阴影那圈边）的上限 88 是像素数，同理 ×rs；`WindowFrameComposer` 的圆角上下限 5/26、亮边 2px 笔宽也一样（它们当初都是按 1080p 定的）。
3. 全屏那一路 `TiltPx` 要 ×rs：倾角的单位是"画面高度的像素"，分母（渲染高度）翻了而分子不翻，收边比例就自己掉一半。窗口那一路不用管，`opt.TiltPx * m.Scale` 已经跟着画布走了。
4. `ZoomOptions.FromSettings(s, **母带**宽, 母带高)` 的参数**不能换成画布尺寸**——里面的 `cap = width >= 3200 ? 3.0 : ...` 会把 1080p 机器的倍率上限从 2.0 悄悄抬到 3.0。规划永远在母带坐标系里做，翻倍只发生在"落到滤镜上的那一刻"。

**实测（同一条镜头计划，t=21s 推到最深那一帧，全都折算回 1920×1080 的显示尺寸再量）**：
| | 亮度 y | 色度 u | 色度 v |
|---|---|---|---|
| 现档成片对自己那条无损链 | 50.28dB | 62.04dB | 62.25dB |
| 4K 成片（缩回 1080）对自己那条无损链 | **56.29dB** | **64.08dB** | **64.44dB** |

也就是同一张构图、同样 crf14，**显示尺寸上的编码损失少 6dB（亮度）/2dB（色度）**——这正好是 3.50 那句"色度密度买不到，只能换像素格式或换更大的容器"的兑现：4:2:0 的色度格子跟着画布一起翻倍了。色度边缘能量保留率从 90%/88% 抬到 **97%/95%**。亮度梯度能量 6.937 → **6.967**（不降反微升），所以"锐化挪到 4K 域会不会变软"这个担心不成立，3.49 那个"0.15 太糙 / 0.05 没感觉"的两档死结也确实被解开了一档。代价：29.5 秒的片子 22.7MB → 46.6MB（6.1 → 12.7Mbps），出片多花约一分钟。

**验证方式**：临时写了个探针测试，拿用户今天那条真母带（`录屏_20260928_202106.mp4`，1322×800/60fps/0.98Mbps）把 rs=1 和 rs=2 两条链各真跑一遍（三张 PNG 素材、滤镜长度、编码、ffprobe 尺寸），确认 4K 那路真出 3840×2160 yuv420p；跑完删掉。常规回归：`dotnet test` **695 绿**（新增 4 条：画布翻倍而版式比例不变 / 4K 成片的镜头走在翻倍画布上而计划不变 / 全屏那一路只是同一套镜头放大一倍 / 倾角随画布一起翻倍）。

**⚠️ 上面那张 PSNR 表把结论说过头了，看 3.53**：「成片对自己那条无损链」这个指标奖励模糊、惩罚锐化，所以它测出 +6dB 只能说明"编码失真小"，不能说明"看着更清楚"。第二天拿用户真录的那条 4K 成片在显示尺寸上直接量梯度，亮度反而**比 1080 档软 10%**——锐化核没跟着画布翻倍。

### 3.53 录屏-X7：4K 导出第二天复盘——真文件量下来亮度反而更软，病因是锐化核没跟着画布翻（2026-09-29 上午，用户：「你看一下昨晚的最新的录屏，跟之前的做一个对比，看看是不是有更清楚录的4K的那个」）

**先确认真的落地了**：`录屏_20260928_234551_成片.mp4` = 3840×2160 / High / yuv420p / 60fps / 24.03s / 33.1MB / 11.0Mbps，母带仍是 1322×800。日志那行也对：`渲染 2x2，窗口 1322x800 放大成 3068x1856（2.32 倍）贴在 3840x2160 上`。顺带排掉一个假 bug：同一晚 23:44 那条全屏录制日志是 `渲染 1x1`，不是全屏那一路漏了倍率，而是用户先把开关打开又录了第二条（`settings.json` 里 `recordingExport4K: true`，保存时间 23:45）。

**换了判据再量**（同一条真母带 t=15 那一帧，两条链各渲染一遍，4K 那路用 `scale=1534:928:flags=area` 模拟播放端降回 1080，量整张卡片的平均梯度）：
| 显示尺寸 | 亮度梯度 | 色度 u | 色度 v | PSNR y（对无损放大参考） |
|---|---|---|---|---|
| 母带原生 1322×800 | 14.41 | 0.374 | 0.356 | — |
| 什么都不做，只无损放大到显示尺寸 | 15.35 | 0.343 | 0.316 | — |
| **1080 档现状**（`unsharp=5:5:0.05`） | **15.83** | 0.167 | 0.153 | 40.26 |
| **4K 档沿用 5:5:0.05** | **14.29** | **0.281** | **0.253** | 40.37 |

⇒ **色度这一维是真的赢**：0.167 → 0.281，从"只剩参考的 49%"变成"保住 82%"，4K 导出把 ClearType 那层彩色边缘买回来了。**亮度这一维是输的**：14.29 连"什么都不做"的 15.35 都不如，比 1080 档低 10%。所以用户"没觉得更清楚"完全对得上——黑字的边软了一档，只是彩色边缘更实了。

**病因（一句话）**：`BuildSharpenFilter` 写死 `unsharp=5:5:…`，核尺寸是个**像素**常量，画布翻倍后它覆盖的空间频率只剩一半，最后再被 2:1 降采样平均掉，等于这一刀白挨。这一条正好是 3.52 那份"必须一起翻的量"清单**漏掉的第五个**——清单里翻了 `MaxUpscale`/`Pad`/圆角/笔宽/`TiltPx`，唯独没翻锐化核。

**扫了五档核找补**（同一帧，都折算回显示尺寸）：`9:9:0.25`→15.43、`11:11:0.15`→15.04、`5:5:0.35`→15.24、`11:11:0.30`→**15.91**、`7:7:0.50`→16.22，色度全都在 0.278/0.249 不动。取 **`11:11:0.30`**：亮度正好追平 1080 档的 15.83，色度保持翻倍，两个轴都不比现状差。落地成 `ZoomOptions.SharpenRenderScale`（核 `5*rs` 取奇数、强度 `×rs²×1.5`，rs=1 时一字不变，因为 0.05 是用户嫌"过度锐化"从 0.15 降下来的，不能顺手改他的档）。回归 **696 绿**（新增 `锐化核随画布翻倍而母带档一字不变`，同时断言贴边框那一路的 `Sharpen` 串）。装机版已重装，`QiangAssistant.Tools.dll` 里查到 `SharpenRenderScale`。

**没做完 / 存疑**：`PSNR y` 那一列反过来给 4K 档更高（40.37 vs 40.26）而色度 PSNR 明显更低（45.7 vs 47.0）——**对"同链无损参考"的 PSNR 不能当画质判据**，它只测大尺度偏差，锐化和真细节都会被它算成误差（见坑 90）。真正没量掉的仍是老问题：母带只有 1322×800，显示尺寸的天花板就是那一列"什么都不做"的 15.35 / 0.343，4K 导出只是把这条链的额外损失吃回去，不会凭空造细节。




### 3.54 录屏-X8：用户重录一条验证锐化修复——顺手把"4K 买到 4 倍色度"这句错话改掉（2026-09-29 中午，用户：「现在重新录屏了，你再看一下有没有更清楚」）

**先确认修的那版真在文件里**：`录屏_20260929_112004_成片.mp4` = 3840×2160 / yuv420p / 60fps / 26.68s / 15.4Mbps，日志 `渲染 2x2`、锐化段从昨晚的 85 字符涨到 143（`unsharp=11:11:0.3:11:11:0.0:enable=…`）。码率 3.6（1080 档）→ 11.0（昨晚 4K）→ **15.4Mbps**（今天 4K），高频确实有东西留下来了。

**第一次量法作废，别再抄**：拿两条不同录像各取 t=2/6/…/22，对各自母带算 PSNR + 比梯度——PSNR 只有 16~18dB，说明这些时刻全在放大态（新录像 26.7s 里塞了 24 个关键帧），卡片像素根本不对应母带同一块区域；而跨录像比梯度又被内容差异污染。**判"有没有更清楚"只能同源 A/B**：同一条真母带、同一个镜头，只换链。

**同源 A/B**（`%TEMP%\q4knight\ab2.py` + `ab3.py`，母带 t=14 那一帧=满屏小字的聊天窗口，镜头 1.6×，两档都折算回显示尺寸 1534×928 再量，编码都是 medium/crf14/yuv420p）：

| 链 | 亮度梯度 | 色度 u | 色度 v |
|---|---|---|---|
| A 1080 档 `5:5:0.05`（现状） | 15.62 | 0.024 | 0.017 |
| B 4K 档 `5:5:0.05`（昨晚那条） | 15.42 | 0.025 | 0.020 |
| **C 4K 档 `11:11:0.30`（今天这条）** | **16.59** | 0.025 | 0.020 |
| D 4K 档 不锐化 | 15.23 | 0.025 | 0.020 |
| E 1080 档 无损参考 | 15.65 | **0.033** | **0.026** |
| F 4K 档 11:11 无损参考 | 16.45 | 0.032 | 0.025 |

⇒ **3.53 那个 bug 确认修好**：亮度 15.42 → **16.59**，从"比 1080 档还软"变成"比 1080 档实 6%"，而且越过了自己的无损参考（16.45），说明这一档的锐化是有效受力而不是白加。
⇒ **但 3.52/3.53 那句"色度格子翻倍 ⇒ 4 倍色度采样"是错的，已经改掉**：E 与 F 的色度天花板一模一样（0.033/0.026 对 0.032/0.025）。母带本来就是 4:2:0，摊开画布不会凭空长出信息；4K 赚的只是**编码那一刀少切一点**——色度保留率 73%/65% → **78%/80%**。3.53 表里 0.167→0.281 那对数字方向没错，但那是"过编码器之后"的保留差，不是"信息多了 68%"，措辞要按这个来。
⇒ 所以给用户的话只能是**"清楚了一点，但天花板还是那条 1322×800 的母带"**：2× 放大后的字形对比图（`halo.png`）两档差别肉眼很勉强，没有白边振铃。真要抬天花板只剩 #115（母带改 `yuv444p`），那才是动信息量的一刀。

**测量本身的两个坑（都踩过一次）**：① `-f rawvideo` 必须显式带 `-pix_fmt yuv444p`，否则平面布局按 yuv420p 排，色度那一档会读成 0.000 还不报错；② 梯度的分母要按实际采样到的像素个数算，写成 `(w-2)` 会把所有值统一除以 2，跨脚本对比时就会得出"今天比昨天软一半"这种假结论。

**回归**：`dotnet test` 696 绿（3.53 新增的那条锐化测试仍然在守），本轮只改了 `AppSettings.RecordingExport4K` 的注释。



### 3.55 录屏-X5：4:4:4 母带做完又收回——真链量下来只涨 5%，短板已经不在母带（2026-09-29 下午，用户：「行，你再改动了，我试一下吧」）

**做了什么**：`BuildRecordingArgs` 的母带从 `yuv420p` 改 `yuv444p`，`BuildMatteZoomArgs` 的合成分整段改走 RGB（`rgb24`/`rgba`）以躲开一个真存在的坑——**这版 ffmpeg 的 `overlay` 格式表里没有 `yuva444p`**，两边都喂 yuva444p 它照样吐 yuva420p（showinfo 实测），合成那一下就把满密度打回 4:2:0；其余滤镜（scale/crop/tmix/fps/perspective/pad/unsharp/alphamerge）都原样透传 4:4:4，`perspective` 在 RGB 下走 `gbrap`。代码全写完、单测改到 697 绿，**然后按装机版真正发出的那条命令重放验证，量出来不值，全部收回**（源码现在与装机版行为一致，不用再打包）。

**为什么 3.54 那句"+31%/+49%"是高的**（`%TEMP%\q4knight\p44.py` 那条简化链）：它净放大 **2.3 倍**（1322→3840 再 1.6× crop 折回 1080p），母带的色度格子确实是短板。**真链净放大只有 1.5 倍**，而 4K 成片的 4:2:0 色度平面是 1920×1080 = **显示尺寸本身**，短板换成了成片这一刀：母带多出来的那些色度采样在 `scale=1920:1080:flags=area` 时被平均掉了。

**决定性的一组**（`%TEMP%\q4knight\realchain3.py`：母带无损裁成窗口真实尺寸 1322×800 → `chain.txt`（用一次性探针 `ChainDumpProbeTests` 从 `PlanFilters(..., renderScale: 2)` 里 dump 出来的**装机版原样命令**，含三张真实尺寸的合成 bg/底板/遮罩）→ `-t` 截到 2.4s 让镜头真推到 1.3× → 取 t=2.3 折回 1080p 量分平面平均梯度）：

| 链 / 母带 | 亮度 | 色度 u | 色度 v |
|---|---|---|---|
| 旧链 + 4:2:0（**装机现状**） | 7.37 | 1.006 | 0.473 |
| 新链（RGB）+ 4:2:0 | 7.39 | 1.006 | 0.489 |
| 新链（RGB）+ 4:4:4 | 7.36 | **1.060** | **0.504** |

⇒ 4:4:4 全部收益 = **u +5%、v +7%、亮度不动**，肉眼不可能看出来；代价是母带 profile 变 **High 4:4:4 Predictive**（硬件解码普遍不认，而母带是交给用户的成品）+ 体积 **+12.5%**（3.31 vs 2.94 Mbps）。RGB 承载那一路单独只涨 v 的 3%。**两个都收回**，理由记在 `BuildRecordingArgs` 的注释里（下次谁再想动 pix_fmt 会先看到这组数字）。

**顺带的结论（这条更重要）**：在 1080p 屏幕上看，**色度这条线已经量到顶了**——4K 导出把成片的色度平面抬到了正好等于显示尺寸，母带再密也会被折回时平均掉；亮度那侧的天花板是 1322×800 的母带本身，而屏幕只有 1080p，录不出更多。**清晰度到此为止，别再往色度密度上花钱**（#114 的"4K 采集否掉"和这条是同一件事的两端）。

**工具坑（都踩过）**：① 用 `-t 0.5` 截真链会落在镜头**中性段**（放大窗口从 t=1.6 才开始），量到"两版一模一样"是假阴性，必须渲到真正放大的那一段；② Windows 下文件名不能带 `:`，`real_4:2:0.mp4` 直接 `Invalid argument`；③ 从日志里抄命令重放不可行（日志把命令行截断成 `…`），要么用一次性 xunit 探针 dump argv，要么在 CLI 里打全串；④ `-ss` 放在成片上取帧没问题，但**绝不能**放在重放链的输入母带上——滤镜表达式靠 `on`/`n` 数帧，重新起算会让镜头对不上。

**回归**：`dotnet test` **696 绿**（回到 3.53 那条锐化测试的基线；新增的 444 断言随改动一起删掉了，不留守一个已被否掉的方案的测试）。

### 3.56 设置-Y1：AI 模型页加「厂商」下拉，选一家就把地址和模型填好，用户只贴 Key（2026-09-29 下午，用户：「你可能需要在设置里说清楚……选择对应厂商之后，默认把其他的什么 base URL 之类的填好，然后用户只需要填 API key 就行」）

**背景**：上一轮把 AI 的真实占用查清楚了（微信、网易云、文件转换、录屏全都**零 API**；本地 RapidOCR 负责读字，API 只负责"这句话该派哪个功能"和浏览器规划判断）。查完的结论是**这个 Key 不能删**，但那一页原来要用户手打四行（Base URL / 模型 / 视觉模型 / Key），普通人根本不知道该填什么。所以按用户说的改成选厂商。

**改动（四处，都在 C# 侧，Python agent 没动，不用重冻）**：
- `src/QiangAssistant.Core/Settings/LlmVendor.cs`（新）：`record LlmVendor(Tag, Name, BaseUrl, Model, VisionModel, Hint)` + `All`（智谱 / 阿里云百炼 / DeepSeek）+ `Custom`（全空，只用来表示"别覆盖"）+ `Find(tag)` / `Match(baseUrl, model, vision)`。放 Core 是为了能被单测跑到——纯 UI 的预设表没人验证，地址拼错要等到用户点"测试连接"才发现。
- `SettingsWindow.xaml` AI 模型页顶部加「厂商」`ComboBox` + 一行随选择变化的灰字提示；Base URL 那行提示改成「选厂商会自动填好，只有自建端点才需要动这三行」；API Key 提示改成「这一页只有这一行需要你填；Key 加密存在本机…」；「使用教程」第七条那句同步成"选个厂商、贴一个 Key"。
- `SettingsWindow.xaml.cs`：`OnVendorChanged` **覆盖式**填三个框并**当场 `_store.Save`**。为什么不等右下角「保存」：这一页的常规动线是 选厂商 → 贴 Key → 点「保存密钥」，那三个框用户全程不碰，只改内存会让「测试连接」和真正调用打两个地址。`_loading` 标志挡住 `Load()` 里那次 `SelectTag` 触发的 SelectionChanged——不挡的话打开设置就会把用户存的自定义配置盖成预设。打开窗口时用 `Match()` 反推该显示哪家（末尾斜杠和大小写都不算换家），对不上就落"自定义"。
- `OnTest`（测试连接）改读**框里当前**的 Base URL/模型（在 UI 线程取值再进 `Task.Run`，`TextBox.Text` 跨线程读会抛），所以选完厂商直接点测试就是测新地址。

**DeepSeek 这类没有视觉模型的厂商**：预设里 `VisionModel = ""`，`ScreenAskTool`（`AssistantTools.cs`，LlmConfigured 检查之后）当场失败并说明去哪改，**不再**把截图发给一个认不了图的文本模型——原来 `vision/ask` 的 Python 侧默认 `glm-4v-flash`，空模型名会被 `or` 顶成这个默认值，打到 DeepSeek 地址上就是一段没有意义的报错。浏览器规划、话术理解、剪贴板 AI 走的是文本模型，DeepSeek 照常能用。

**回归**：`dotnet test` **705 绿**（新增 `LlmVendorTests` 9 条：出厂默认必须落在某家预设上、尾斜杠/大小写不换家、对不上=自定义、自定义不覆盖任何值、只有 DeepSeek 没视觉、地址不能自带 `/chat/completions`——`agent/llm.py` 拼的是 `base_url + "/chat/completions"`）。UI 的验收还是用户自己点：设置 → AI 模型 → 换厂商看那三行有没有跟着变、贴 Key、点测试连接。

### 3.57 文件-Y1/Y2：用户填的「目标体积」在参数层里静默消失，压完还报成功（2026-09-29 下午，用户：「视频压缩目标体积我填了10兆，结果压缩出来的文件是23兆，那么这个填写还有什么意义呢」）

根因两条，缺一不可：

- **`ToolRequest.GetParam<T>`（`Core/Models/ToolModels.cs:24`）对可空类型静默返回默认值**：解析分支按 `typeof(T)` 判断，`T` 写成 `double?` 时一个都不命中，最后 `Convert.ChangeType(string, typeof(double?))` 抛异常被 catch 吞掉。而参数值的来源有三种、都不是工具声明的那个类型：FileActionWindow 把数字校验完**仍以字符串**下发、CLI 下发 JsonElement、LLM 路由归一化后下发 long。修法是先用 `Nullable.GetUnderlyingType` 拿到底层类型再按 int/double/bool/string 解析。
- **就算参数进来了，一遍编码也不算数**：`file.video.compress` 只做「按目标反推码率、压一遍」，x264 统计偏了不管，消息还写「目标约 10MB」——把核对工作推回给用户。

改成两遍编码 + 按实测判定：

- `FFmpegService.VideoKbpsForTarget(targetMB, durationSec, audioKbps)`：`MB×8192 ÷ 秒 − 音轨码率`，钳到 80–100000 kbps 并回 `atFloor`。
- `BuildCompressTwoPassArgs`：pass1 `-pass 1 -passlogfile <目录>/x264_2pass -an -f null NUL`，pass2 带 `-c:a aac -b:a …k -movflags +faststart`。**不许加 `-maxrate/-bufsize`**：那是上限不是目标，只会让成品永远压不到预算。`-passlogfile` 的目录必须事先存在，ffmpeg 不自己建。
- `CompressToTargetAsync`：一遍偏大 8% 以上就按「目标/实际」比例修正码率重跑一遍（x264 在场景剧变时仍会偏，一次修正在 1080p 短片上比让用户自己试值便宜）。达标只看实测体积，不看码率下限——事先按估算喊「做不到」会在明明做出来的时候给假警告。
- 消息一律报实测：`视频压缩完成：59.0MB → 10.2MB（目标 10MB）`；真到下限还超标才追加 `UnreachableNote`（说清是「时长 vs 体积」的矛盾，给出填大一点/降分辨率帧率两条出路）。
- 没音轨时音频预算给 0，否则 128kbps 白白浪费、画面更糊。

### 3.58 文件-Y3：把「办公+日常几乎所有格式」做成一台可重复的矩阵，真跑出 91 行产物（2026-09-29 下午，用户：「再做一个文件相关的全量测试，确保办公中或者日常状态下用的几乎所有的文档格式都能被转换……还有如果需要用户填写数据的时候，尽量做得简单一点」）

`tools/format-matrix.ps1`（91 行，必须留 UTF-8 BOM）：

```
powershell -NoProfile -ExecutionPolicy Bypass -File tools/format-matrix.ps1
```

每行是 `T/F/P/E`：F=夹具（竖线分隔多文件）、P=参数 JSON、E=`product`（必须出**能被解码器认**的产物）或 `refuse`（必须给一句实话）。图片用 `System.Drawing` 验、媒体用 ffprobe、PDF/epub/zip 用 PdfSharp/EPUB/`ZipFile`；Office 转 PDF 靠随包 LibreOffice，PDF 压缩靠随包 Ghostscript。

harness 自己踩的坑（都已修，接手别退回）：

- **`runs/` 每轮必须清空**：产物是按「目录里出现了新文件」认领的，`-KeepFixtures` 只保夹具不清产物，会把上一轮的成品算到这一行头上 → 假 PASS。
- **stdout / stderr 必须分开收**：CLI 的错误走 stderr（`未注册的工具: X`、`工具拒绝执行：目标类型不匹配`），混进 stdout 会把好好的 JSON 顶成「没回 JSON」的假失败。
- **`--params` 里的引号要先把已转义的补够反斜杠再整体转义**（脚本里那行 `-replace` 别改）：PowerShell 会吃掉传给原生 exe 的双引号，而 `file.video.process` 是「JSON 里套 JSON」，少补一层就拆成非法转义。
- **仓库 Debug 的 CLI 只在自己目录找 `tools\`**：不设 `$env:QIANG_TOOLS_DIR = <装机版>\tools`，`file.pdf_compress` 和 `.7z` 会假报「引擎未安装」——注意这会掩盖真问题，别当成引擎缺失去改探测代码。
- **验 Office 需要真 Office 文件**：`New-Pptx` 手搓 12 个 part 的最小合法 pptx。`Compress-Archive` 写出来的条目名是**反斜杠**，OOXML 读取器不认，必须用 `[IO.Compression.ZipFile]::Open` + `CreateEntryFromFile(…, 'ppt/slides/slide1.xml')`。
- **解码器要选对，否则矩阵在骗你**：ffmpeg 写出的 TIFF 是平面存储（planar），SkiaSharp 和 WIC 都解不动 → `fx.tiff` 在矩阵里归 `refuse`（不许假装转成功），另用 GDI+ 存一张 baseline `fx-gdi.tif` 走 `product`。WebP 反过来：GDI+ 解不了（报「内存不足」），改用 ffprobe 认。

矩阵跑出来两个**真 bug**（不是夹具问题）：

1. **音频降噪/音量转 mp3 全挂**：`BuildAudioFilterArgs` 把编码器写死成 aac，容器是 `.mp3` 时 ffmpeg 报的是 muxer 那句「Exactly one MP3 audio stream is required」，根因完全看不出来。改成按输出容器挑编码器：`AudioCodecOrNullFor` 只列纯音频容器（mp3/m4a/aac/wav/flac/ogg/opus），mp4/mkv/webm 的音频编码仍由 `AudioEncodeArgs` 按视频容器定；wav/flac 是无损容器，不能带 `-b:a`。
2. **`file.video.process` 快捷按钮点了没反应**：菜单传的 `ops` 是 JSON **字符串**，路由传的是数组，而 CLI/Agent 的参数会先整体反序列化成 JsonElement，于是字符串形态进来是 `JsonValueKind.String`——旧代码只认 Array，用户看到一句莫名其妙的「没有可执行的视频操作」。现在三种形态都收，解不动回 null 走如实拒绝。

结果：**91 行全绿（PASS 91 / FAIL 0 / SKIP 0）**，明细在 `<临时>\qiang-matrix\matrix.json`。诚实灰显、不给假按钮的：`.mobi/.azw3`（catalog 里 `unsupported: true`，根本到不了工具）、平面 TIFF 当输入。顺带实测出**随包 7-Zip 25.01 真能解 `.rar/.rar5`**（按内容嗅探，改名骗不过它）——「.rar 不能解压」这条老限制已经站不住，要不要停止灰显由用户拍板。

### 3.59 文件-Y4：参数体检——没真读者的删掉，能填的必须真的算数

拿 catalog 全部 39 个 `ParamField` 的 key 逐个去 `src/QiangAssistant.Tools` 找字符串引用：**零个空转**（这条已写成单测，改名会立刻红）。真正要改的还是「填了达不到」那一类：

- `file.pdf_compress`：语音「压到 5MB」由 `Router/TaskRouter.cs:328` 下发 `targetSizeMB`，工具以前根本不读，只跑 `/ebook` 就报「压缩完成：XKB → YKB」。现在 `PdfService.Compress(…, double? targetMB)` 沿 **/ebook（150dpi）→ /screen（72dpi）** 逐档下压，到达标或退到最低档为止；**每档先写临时文件**（跑坏的那一档会把目标路径上的文件一起写坏，不能把上一档的成品搭进去），两档都变大才如实抛「压不动了」。不达标但确实变小的成品照给，由工具按实测体积回话：`压缩完成：2.5MB → 0.6MB，没到目标 0.1MB——已经压到最小档（72dpi）……可以试「瘦身（转图片）」`。没填目标就只跑常用档——没人愿意白拿一张 72dpi 的糊版。
- **菜单不给这行加参数层**：试过一次加 `schema`，两条锁死 PDF 菜单的单测立刻红（`压缩 PDF=Ready` 变成 `压缩 PDF…=NeedsInput`）——用户每点一次压缩都得先填一个多数人不想填的数字。保持一键，目标体积只从语音/Agent 走。
- 小 PDF 一律按 MB 报会变成「0.0MB → 0.0MB」，看不出压没压动 → `PdfService.Mb()` 和工具里的 `SizeText()` 在 1MB 以下改 KB。
- 早就做对的样板：`file.audio.compress` 一直是「按目标反推码率 + 报实测 + 本来就在目标以内的文件不重编码」（`AudioTools.cs:167` 那段注释值得读）。
- 剩下的数字框（秒、dB、dpi、JPG 质量、宽高 px）都有明确物理含义、留空即默认，改成下拉反而会让语音下发的非常见值被静默丢掉，所以没动。

**回归**：`dotnet test` **718 绿**（新增 `音频滤镜按输出容器挑编码器`、`只有纯音频容器才在AudioCodecFor里回答`、`TargetSizeFieldKeysMatchWhatToolsRead`）。矩阵 91/91。

### 3.60 文件-Z1：RAR 解压——用户说"停止灰显"，但代码里从来没有灰显，真正卡住它的是按扩展名选引擎（2026-09-29 下午，用户：「停止灰显，把RAR解压开放出来」）

**先纠正我上一轮的说法**：`.rar` 在菜单里**从来没被灰掉过**。灰显只有两个来源，都在 `FileCapabilityCatalog`——行上的 `onlyExt`（不在白名单就灰）和 `unsupported: true`（明确不支持）。Archive 那两行 `file.unzip.here` / `file.unzip.subfolder` 两个都没传，全类别一律放行；唯一 `unsupported: true` 的是 `file.ebook.convert`（mobi/azw3/fb2）。所以"停止灰显"没有东西要停，写这段是为了不让下一个人再去搜一遍灰显逻辑。

真正让 RAR 解压难用的是两处：

1. **`UnzipTool` 按扩展名选引擎**：`ext == ".zip"` 走 `System.IO.Compression`，其它全走 7z。后果不是"rar 解不了"（7z 能解），而是**下载站把 RAR 改名成 `.zip` 很常见**——这种文件进了 `ZipFile.OpenRead` 只会抛一句 `InvalidDataException`「归档已损坏」，用户以为文件坏了，其实换个引擎就能开。
2. **失败话术把两种完全不同的原因合并成一条**：`ExtractWith7z` 在「找不到 7z.exe」和「7z 退出码非 0」两种情况下**都返回 null**，工具一律报「需要本机安装 7-Zip……请安装 7-Zip 或在设置中配置路径」。而 7-Zip 是随包自带的（`tools/7zip/7z.exe`），于是真被加密包、缺分卷挡住的被告知去装软件。

**改法**：

- 新增 `ArchiveService.HasZipMagic(path)`——只认 `PK\x03\x04`（有内容）、`PK\x05\x06`（空包）、`PK\x07\x08`（分卷首片）三种签名，读 4 字节，`IOException` 按 false 处理。工具侧变成 `if (ext == ".zip" && HasZipMagic(zip))` 才用 `ZipFile`，**其余一律交给随包 7-Zip 按内容嗅探**。
- 三层错误分开：`DetectSevenZip() is null` → 「小秘助手是自带它的，这里却没找到——重新运行一次安装程序（选"修复"）」；`ExtractWith7z` 返回 null → 「7-Zip 没能解开它。可能是设了密码（目前没地方输密码，先用 WinRAR/7-Zip 解出明文再拖进来）、分卷缺了其它几本，或者这文件本身不是压缩包」；`ZipFile` 抛 `InvalidDataException` → 「读到一半就断了（常见于没下载完），解出来的部分在 `xxx_小秘` 里，但整包不完整」。
- 两个解压工具的 `Description` 补上「ZIP/RAR/7z/tar/gz 都行」，让用户在小菜单上看得到能力边界。
- 引擎能力证据：`7z i` 列出的 handler 里有 `Rar`（`Rar!\x1A\x07\x00`，即 rar4）和 `Rar5`（`Rar!\x1A\x07\x01\x00`）——**解压两种都行，创建不行**（rar 压缩算法是专有许可），所以只做入口不做出口。

**验证**：矩阵 94/94。`fx.rar` 是真 zip 改名——7-Zip 按内容认出 zip 照样解出 2 个产物；`rar头装成zip.zip` 是真 RAR 文件头 + `.zip` 后缀，必须**不进 ZipFile**、走 7-Zip、然后诚实拒绝（那 10 字节不是完整 rar），断言的是 `E='refuse'` 而非产物。
后两行是**真 RAR5**：本机装了 WinRAR，用 `C:\Program Files\WinRAR\Rar.exe a` 造了一个明文包和一个 `-p123` 加密包，再 base64 内联进 `format-matrix.ps1`（这样没有 WinRAR 的机器也能跑同一批断言）。明文包 `E='product'` 真出 `data.csv`，加密包 `E='refuse'` 且**必须秒回**。**单测 719 绿**（新增 `Zip签名只认PK那三种`，覆盖三种真签名 + RAR 头 + 2 字节截断 + 不存在的路径）。

**顺手抓到并修掉一个卡死**（这条比 rar 支持本身更要紧）：加密 rar 第一次实测时 CLI 直接挂住不动。`7z.exe` 碰到带密码的包会在**标准输入上问密码**，而 `ExtractWith7z` 用的是默认 `psi`（不接管 stdin），于是子进程永远不退出，`ExitOrKill` 的 1800 秒超时把它转成「解压中…转半小时才报错」。下载站的 rar 十个里九个带密码，这条会是最常撞到的一路。修法：`RedirectStandardInput = true` + 启动后 `p.StandardInput.Close()` 发 EOF，7z 立刻按密码错误退出 → 走上面那句实话。**耗时从 25 分钟变 25 毫秒。**

### 3.61 品牌-1～4：换图标 + 悬浮球新美术 + 思考时星环转起来（2026-09-29 傍晚，用户给两张 1254×1254 原图：「以后这个软件统一叫 lumi，我给你新的图标 桌面端的logo，你可以从第一张里面去截取 悬浮球展示的是第二张图片，然后在他思考的时候，可以让上面的星环转起来，或者你给他加一些合适的动效」→ 随后收回：「算了，名字暂时不改吧，只做图标更新」「不用再改名字了，只需要更新图标」）

**范围按用户最后一句话收窄**：只换图，不改名。产品名、`<原名>_小秘/` 输出目录、`QiangAssistant.exe`、安装目录、`_小秘` 后缀全部原样，**不要因为看到 "lumi" 就去改名**——那是被明确撤回的需求。

**产物**（`src/QiangAssistant.App/Assets/`，只有这两个品牌资源，全仓再无第二处 logo）：

- `qiang.ico`：从第一张图裁出来的方形 logo，6 档尺寸 256/48/32/24/16（+中间一档），PNG/RGBA 内嵌。`csproj` 的 `<ApplicationIcon>` 和 `pack/qiang.iss:52` 的 `SetupIconFile` 都指它，所以桌面快捷方式（`IconLocation` 为空 → 取目标 exe 的图标）、开始菜单、任务栏、安装器本体共用这一份。
- `ball.png`：第二张图（带叶子的小秘 + 一条被果体挡住一半的倾斜光环），320×320，作为 `<Resource>` 嵌进程序集，`QiangBallWindow.xaml:64` 用 `/Assets/ball.png` 铺满 80×80 DIP。

**热区不用改**：新美术的果体圆心/半径和旧矢量小秘刻意对齐在同一组数字上（果圆 `centre (38,48) r 29.8`、叶子判定 `p.X>42 && p.Y<36`、红点 `HitRecDot (19.5,27.5) r≤9`、`InBall r=30`、`InUpperHalf y<48`）。以后**再换图必须按这组数字构图**，否则鼠标点叶片会掉进球体、点红点会当成点球。

**思考动效**（`OrbitSpin` 故事板）：一颗白色亮珠带两颗渐小尾珠沿光环轨道跑圈（椭圆 a=40 b=15 倾角 −7.6° 中心 (39.7,44.5)，两端点就是美术里光环露出果体的两个尖，一圈约 180 DIP，1.9s 一圈）。`Canvas.Clip` 把「果圆内 + 中线以上」挖掉，珠子绕到果子背后时消失、从两侧探出来、下半圈压在果子上——和图里那条环的遮挡关系一致。

- **为什么不用 `StrokeDashOffset`**：这条属性改了值、重绘照旧、光带一动不动（本机 WPF 实测），只能走 `DoubleAnimationUsingPath`。
- **两个只有截图能发现的 bug**（编译、719 单测、离屏渲染、程序日志全都报"正常"）：
  1. `Source="Assets/ball.png"` 少了前导斜杠。XAML 里的相对 URI 是**按声明它的那个文件自己的目录**解析的，`UI/QiangBallWindow.xaml` 会去找 `ui/assets/ball.png`；取不到**不抛异常**，`Image.Source` 静默为 null。这个窗口是 `AllowsTransparency=True` 且唯一有像素的东西就是那张图，结果小球变成一整块透明+点击穿透的隐形窗——日志里还写着「初始化完成，悬浮球已显示」。DWM 的 `CLOAKED=0`、`IsWindowVisible=True`、`GetDpiForWindow=96` 全都看不出问题，**`WindowFromPoint` 能看出来**（分层窗按 alpha 命中测试，这个点直接穿到 explorer 的桌面上）。
  2. 三颗珠子的 `Canvas.Top` 写成了轨道起点 y（48.09/47.29/46.39）。`DoubleAnimationUsingPath` 的 `Source="X"/"Y"` 是把**路径上的绝对坐标**直接写进 `TranslateTransform`，等于把起点又叠了一遍，珠子画到窗口下方 46 DIP 处，屏幕上永远看不见。`Canvas.Left/Top` 只能放**半个自身尺寸取负**（把珠子自己的中心挪到原点）。
- **顺带撤掉的一层**：Thinking/Executing 原本还会亮一圈 76 DIP 的实心 `StatusRing`。旧美术是个纯小秘，那圈颜色有用；新图自带一条倾斜光环，再套一圈正圆就成了两个对不上的环，观感很廉价。现在这两种状态只跑珠子，实心环留给 WaitingConfirm/Success/Failed/Recording（它们没有动效、需要颜色表态）。
- **`SetOrbit(false)` 先淡出再 `Stop`**：反过来会让亮珠在淡出途中瞬间跳回轨道起点闪一下。

**验收方式（动效唯一可信的判据）**：`tools/brand-accept.py`。它按 pid+尺寸+`WS_EX_LAYERED` 找到小球窗口，用 PowerShell `Graphics.CopyFromScreen` 截那块屏幕矩形（**`PrintWindow` 对这种 WPF 分层窗返回纯黑**，别用），连拍约 11 帧、逐帧和空闲态做 Pillow 差分，打印 `diff_px` 与变化中心，再拼 `filmstrip.png`。修好之后装机版的差分中心沿轨道走满一圈：`(7,39)→(34.5,36)→(40,39)→(34,48)→(25,50)→(14.5,50.5)→(4,42.5)→回位`。
配套后门：`QIANG_DEBUG=1` + `QIANG_DEMO_ORBIT=1` → 启动后直接把小球打到 Thinking 态（`App.xaml.cs`，走的是 `TaskExecutor` 同一句 `SetStatus`，动画/裁剪/内嵌资源全是原样）。真跑一个任务要等好几秒且随时会失败，量动效不划算。
**还有一条**：控制台小程序引用 WPF 工程时，它自己就是 `Application.ResourceAssembly`，程序的 pack 资源在那儿一律解析成 null——所以离屏渲染能证几何与动画，**永远证不了资源加载**，别拿它替代真机截图。

**状态**：装机版（422.4MB 安装器）已覆盖到这份源码，空闲态截图是新美术，`--spin` 差分确认星环在转，桌面图标从安装后的 exe 里抽出来是新 logo。**没验的**：桌面快捷方式在资源管理器里的实际渲染（图标缓存按 exe 的 mtime 失效，覆盖安装通常会自己更新，但本机桌面上没有枚举到该图标项，没截到图）。

### 3.62 品牌-5 + 诊断-1：八个状态各有各的动法，设置里一键出一份能直接发回来的报错文档（2026-09-29 晚，用户：「能不能给桌子上面的小秘的运动增加更多的动效 比如他在听人说话的时候，他在处理任务的时候，以及他处理失败的时候 矗立成功的时候等等 另外，我想在后台增加一个专属于小秘助手的报错日志的位置」→ 后半句被收窄：「先不做联网吧，做一个集中在本地的设置里面的，它会记录下来机型以及错误日志，包括整个错误的全过程后续的话，用户只需要发送这个文档就可以我继续修改」）

**收窄的两条要记住**：① 诊断**不联网、不上传**，只在 `%LOCALAPPDATA%\QiangAssistant\diagnostics\` 落一个 txt，用户自己拖走发人；② 动效只做"看得懂的状态差别"，不加新状态机。

#### 动效（`QiangBallWindow.xaml.cs`，全在 `SetStatus` 一个入口里）

| 状态 | 动作 | 为什么是这一手 |
| --- | --- | --- |
| Idle | 什么都不做（差分 0 px，实测确认） | 常驻动画会让人以为它在忙 |
| Listening | 3.2% 呼吸缩放 + 同周期 2 DIP 上浮（700ms 一来回） | 光有缩放截图上读不出来，配上浮才像"屏息在听"；幅度封顶 3.2% 是因为再大轨道环两端会被 80 的窗口切掉，只往上不往下是果子下缘本来就贴着 y≈78 |
| Thinking | 星环一圈 1.9s | 上一版已有 |
| Executing | 星环一圈 1.9s + 轨道对面多点亮第二颗珠 | **故意不改速度**：换速度要换故事板，切换那一瞬亮珠会瞬移到轨道起点。只用"两颗珠 vs 一颗珠"区分想事情和动手 |
| WaitingConfirm | 橙环亮起 + 缓慢明暗 | 要人点头的事得一直挂着 |
| Success | 绿环弹一下再淡出 + 果体小跳 | 一次性，1.5s 归位 |
| Failed | 红环**闪两下**再淡出 + 横向抖动 | 见下面那条 0.2 秒平台的坑 |
| Recording | 红环常亮 0.9 + 红点脉动 | 红点仍是纯指示灯，点它不启停（#72 的结论没变） |

**写法上的三条硬规定**（都是踩出来的）：
- 一律 `target.BeginAnimation(prop, anim)` 直接打在具名变换上，**不走 Storyboard**：目标是 `ScaleTransform`/`TranslateTransform` 这种 Freezable 时，Storyboard 要靠 NameScope 的 PropertyPath 找它，写错一个括号就是"静默不动画"，编译器和日志都不报。
- `BeginAnimation` 在 `UIElement` 和 `Animatable` 上各有一份、没有共同接口，局部函数又不能重载 → 类级别两个 `Clear(...)` 重载，`StopStateFx()` 里把每个用过的属性都撤一遍（包括 `ShakeX` 的 Y，呼吸动效复用它）。
- 换环的颜色用不带 opacity 的 `SetRing(color)` 重载：Success/Failed 的明暗由自己的关键帧管，`SetStatus` 再补一个淡入动画就是和它们抢同一个属性。

**验收**：`python tools/brand-accept.py --all`（`--exe` 指装机版路径就在装机版上验）。它按状态各起一次进程（`QIANG_DEBUG=1` + `QIANG_DEMO_STATE=<状态名>`，走的是 `TaskExecutor` 同一句 `SetStatus`），连拍约 2.4 秒、逐帧和该状态首帧做差分，最后拼一张 `states.png` 首帧/峰值对照图。装机版实测：Idle 差分 0 px（该静的真静了），Listening 峰值 1325 px 且中心上下挪，Thinking/Executing 的差分中心沿轨道扫一圈，Success 峰值 3150 px（绿环+跳），Failed 2611 px，Recording 684 px 常亮。

**这个探针本身修掉的两个假阴性**（很重要，不然下次又怀疑动效没做）：
1. 截图必须等小球位置**稳定**再拍。进程刚起来那一拍，窗还在 XAML 默认位（本机是 (26,26)/(52,52) 这种），`RestorePosition` 之后才挪到边上。截到空桌面差分恒为 0，输出看着就像"这个状态根本不动"。现在 `launch_and_find` 要求连续两次采样同一个矩形才开工。
2. 一次性动作（Success/Failed）靠 `App.xaml.cs` 里那个 2.2 秒的 `DispatcherTimer` 重播撑住采样窗口——**星环那两个态绝不能重播**，`SetStatus` 每次都会重启动画，亮珠会被打回轨道起点。

**GDI 抓屏的三个坑（一次踩全，`capture()` 里已写死）**：`PrintWindow` 对这种 WPF 分层窗返回纯黑；`BitBlt` 必须带 `CAPTUREBLT` 才截得到分层窗；DIB 必须 **32 位**，用 24 位时行要补齐到 4 字节，80px 宽的窗会整幅斜切成条纹。另外进程要 `SetProcessDPIAware()`，否则缩放 >100% 时矩形对不上。采样走 ctypes 直连（约 0.09s/帧），别用每次起一个 PowerShell 的老办法——半秒一跳根本抓不到 0.42 秒的抖动。

**还有一条只有逐帧截图能发现的**：失败红环原来写成 0.16 秒的尖峰，数学上"闪了两下"，屏幕上什么都看不见。闪要读得出来得有 ≥0.2 秒的**平台**，现在是 `(0,1)(0.2,1)(0.32,0.12)(0.46,1)(0.66,1)(1.25,0)`。

#### 诊断文档（三层，按 TFM 摆）

- `src/QiangAssistant.Core/Diagnostics/DiagnosticReport.cs` —— **纯拼装**，不碰注册表不碰进程（Core 是 `net8.0`）。六个章节：版本与运行位置 / 机器与系统 / 随包组件 / AI 配置 / 目录 / 最近 7 天的报错与警告 / 最近失败的任务。可单测的就是这一层（`DiagnosticReportTests.cs`，10 条）。
- `src/QiangAssistant.Windows/Diagnostics/MachineFacts.cs` —— 机型/内存/显卡/DPI/是否管理员。**没有 `System.Management` 依赖**，所以全走注册表 + P/Invoke（`HKLM\HARDWARE\DESCRIPTION\System\BIOS` 的 `SystemManufacturer`/`SystemProductName`、`CurrentVersion` 的 `DisplayVersion`/`UBR`、`GlobalMemoryStatusEx`、`EnumDisplayDevices`、`GetSystemMetrics`、`GetDpiForSystem`）。每读一项单独 try 一次：一项读不出来不能把整份文档带走。注册表要用 `RegistryKey.OpenBaseKey(CurrentUser/LocalMachine, RegistryView.Registry64)`，不然 32 位视角下读不到 `CurrentVersion` 的新字段。
- `src/QiangAssistant.App/Services/DiagnosticService.cs` —— 把上面两层拼起来落盘，文件名 `小秘助手-诊断-yyyyMMdd-HHmmss.txt`（UTF8 无 BOM）。引擎状态复用了设置页「自动检测」那四个 `Detect()`，所以文档里的"可用"和用户点出来的行为一定一致；路径再和 `BundledTools.Root` 比一下，分成「随包自带」/「系统里的」/「缺失」。

**密钥的三道防线**（用户会把这个文件发出去，这是唯一真正致命的点）：① AI 那一节只写 `API Key：已配置（值不写出）`，值从头到尾不进字符串；② `Redact` 传的是 `FileLogger.Redact`，日志里出现过的密钥按注册表打码；③ `Build()` 最后对**整份文档**再跑一遍 `Mask()`（`sk-…` 和 32 位以上连续 token），逐段打码迟早漏一段，日志和失败任务记录就是最容易漏的那两段。单测里 `SkStyleKeyIsMaskedEvenWithoutARegisteredRedactor` 专门盯第三道。

**"整个错误的全过程"怎么落**：`ErrorBlocks()` 摘 ERROR/WARN 时按**条目**而不是按行取上下文——一条异常在文件里占好几行（消息 + 堆栈），按行取会把堆栈切成两半；前后各带 2 条，相邻块自动合并。`Entries()` 就是干这个的：有时间戳前缀的算新条目，其余挂到上一条。

**GUI**：设置里最后一个页签「诊断」，两个按钮（生成 / 打开所在文件夹）+ 一行灰字说明「只在本机生成，不上传任何东西」。生成要探引擎、问一次 agent 健康，最坏三四秒，所以 `Task.Run` 里跑；做完顺手 `ProcessExplorerLauncher.SelectFile` 把文件在资源管理器里选出来——下一步就是拖进聊天窗口发出去，只给一行路径等于让人自己翻三层目录。「使用教程」页也补了第八节（要找人帮你看的时候 → 生成诊断文档），因为这条路径的价值全在"用户知道有这个东西"。

**验收**：`python tools/diag-accept.py`（`--installed` 用正在跑的装机版）。它真右键小球 → UIA 点「设置」→ `select` 诊断页签 → `invoke` 生成按钮 → 等文件出现 → 把文档全文打出来，再按章节断言（六个章节 + 机型五项 + 密钥没泄），并截页签图。装机版实测：`运行方式：安装版`、7-Zip/Ghostscript 显示「可用（随包自带）」、agent 在跑且 browser/ocr/doc 全绿、机型是 `BATTLE-AX B850M-E WIFI / Ryzen 5 9600X / 31.1 GB / Windows 10 Pro 24H2`，文档约 96 KB（7 天日志里的报错块 + 20 条失败任务）。

**收口的那一版包**：`.pack\out\QiangAssistant-Setup-0.9.0.exe` / 422.5MB / SHA256 `864D7D6B…AF9219F2`（只是把教程第八节重复的那句删掉后重出的）。装机版上复验两件事：① `diag-accept.py --installed` 仍 `PASS: 文档六个章节齐全、机型在、密钥没泄`；② 教程页签滚到底的截图（`Temp\qiang-diag\guide-bottom.png`）里「八、要找人帮你看的时候」只剩一条。文案是否重复这种事，二进制里也能查：主程序集是 `QiangAssistant.dll`（坑 56），BAML 里的中文字符串按 **UTF-8** 存，`data.count(s.encode('utf-8'))` 数得出一句话出现几次——被删掉那句计数为 0、留着那句为 1，比猜"装的到底是哪份"快。

### 3.63 品牌-6：成功那一下为什么"没反应"，以及礼花怎么放的（2026-09-29 深夜，用户：「成功的时候好像没有什么状态效果呀，目前呼吸和微浮的是能看到的，他在执行的时候的星环的旋转也是能看到的，其他的动效就基本没有了。你看看他成功做完一个任务的时候，能不能变成那种星星炸开在他周围，就像放一个小礼花那样的」）

**根因不在美术，在收尾那一行**：`TaskExecutor` 的 `finally` 里 `SetStatus(Success)` 之后**零毫秒**就 `SetStatus(Idle)`（`RunToolDirectAsync`/`RunTextCommandAsync` 各一处），而 `SetStatus` 每次进来先 `StopStateFx()`——绿环、跳一下、礼花在第一帧还没画出来就被撤干净了。所以"呼吸/星环看得见、成功失败看不见"不是错觉：常驻态没人打断，一次性态全被这句归位掐死。**改在 UI 层而不是删掉那句 Idle**：小球是常驻顶置窗，任务结束后必须归位，删不得。于是 `QiangBallWindow` 记 `_oneShot`/`_idleQueued`——一次性动效播放中收到的 `Idle` 先记账、不放行，`OneShot(1.35)` 的定时器到点再补归位。这样每条成功/失败路径都受益，不用逐个调用点小心。

**礼花是独立一层窗**（`UI/BallBurstWindow.cs`，220×220、Topmost、`ShowActivated=false`、`WS_EX_NOACTIVATE|TOOLWINDOW|TRANSPARENT` 点击穿透，1.3 秒自关）。为什么不直接把小球窗放大：小球窗的矩形同时被热区判定（`InBall` r=30）、贴边吸附、锚点、探针的 80×80 过滤四处用着，放大它等于把交互全改了一遍。星形用 `StreamGeometry` 四尖芒（内径 0.34），14 颗按 360/14 均分再抖 ±11°，每条 `TransformGroup{move,spin,scale}` + 同色 `DropShadow` 发光，`BeginAnimation` 逐条打（Freezable 用 Storyboard 不生效，见坑 55）。**读得出"炸开"靠两个细节**：① 后段 `Y` 再多坠 16 DIP——只往外不往下是"扩散"；② 那圈闪光环笔宽 1.2 而不是 3——`RenderTransform` 把描边一起放大，3 DIP 撑到 3.6 倍就是屏幕上"给小秘画了个圈"。

**顺手挖出来的第二个真 bug**：`BallController.SyncRecordingState` 每 500ms 把录制态**重推一遍**，于是红点那 900ms 的脉动永远跑不完一轮（屏幕上每半秒抖一下）、录制中那圈常亮环反复淡入。改成只在真翻面时推（`_recShown`）。同一个原因也解释了探针量到的"录制没动"：`RecDot` 平时是 `Collapsed`，`QIANG_DEMO_STATE=Recording` 只打状态不打显示，那是**探针的假阴性**——所以后门里对 Recording 连 `SetRecording(true)` 一起打，验的才是用户看到的那一幕。

**验"成功那一下"必须走真任务**：`QIANG_DEMO_STATE=Success` 那条路是后门直接调 `SetStatus`，它**永远不经过** `finally` 里那句 `Idle`，也就是说它对这次要修的 bug 是盲的。新增 `tools/success-e2e.py`：装机版 + `QIANG_DEMO_MENU=<临时 png>` → 真点「压缩 (3) ▸」→「无损压缩」→（后台线程盯着）「确认执行」→ 连拍 12 秒 → 只统计**球外环带**（果心 DIP 半径 42..112）上相邻帧的差异像素，判据是"连续 ≥4 帧都有差异"（菜单收起、气泡弹出都只改一帧，礼花会连着亮 1 秒）+ 真产物落盘。实测 `frames=240 peak_ring=4313px 连续9帧 产物=['shot_lossless.png'] PASS`，逐帧图 `Temp\qiang-e2e\e2e-strip.png` 里 f005 起绿环+星芒、f011 收干净、f012 之后已归位。按钮定位为什么不用 `uia.ps1 find -Name`：菜单按钮的真名是「压缩 (3) ▸」这种带数量和箭头的串，精确匹配永远 MISSING，只能 `rows -ProcId` 导出来按包含关系挑（顺手给 `rows` 加了 `-ProcId`，全桌面 Descendants 又慢又会混进别人应用的元素）。

**这一轮的包**：`.pack\out\QiangAssistant-Setup-0.9.0.exe` / 422.4MB / SHA256 `8063D505…E2A2B61A`，静默覆盖安装后装机版复验：`QiangAssistant.dll`（21:54）里 `BallBurstWindow`/`_idleQueued`/`_recShown` 各命中 1 次（证明装的就是这一版），`success-e2e.py` 在装机版上 PASS。装机版八状态回归（`brand-accept.py --all --exe <装机版>`）：Idle **0px**（该静的必须真是 0）、Listening 1315、Thinking 118 / Executing 213（峰值小但中心沿轨道扫了整圈，珠子细本来就差不出大面积）、WaitingConfirm 589、**Success 6338**（上一版没有礼花时是 3100）、Failed 2645、Recording 98 且中心正落在红点 (19.5, 27.5)。逐帧拼图 `Temp\qiang-brand\states.png`。

### 3.64 品牌-7/8：星环右边的缺角是"珠子被窗边削平"，流星是"在球外面另开一层画"（2026-09-29 深夜，用户：「星环在转圈的时候，在右边有个小缺角 可以修复吗 另外我希望增加一个随机的流星效果，在随机的时候它会有流星划过，怎么样」）

**缺角不是美术图的锅，是 80 DIP 的窗在切珠子**。轨道那两个尖实测落在 x=0.05 和 x=79.35，而亮珠本体半径 3.4、外面还包一层 `BlurRadius=10` 的辉光——珠子走到尖上时是**沿切线**过的，横向只按 `s²/53` 往里收（椭圆 a=40/b=15，尖点曲率半径 ρ=a²/b=26.7），所以它必然压过窗边：**本体越界 ±0.13 秒、辉光越界 ±0.24 秒**。这就是屏幕上那道"圆环右侧被削平一块"。

三条路里只有一条能动：缩轨道 → 珠子就不在美术图那条环上了（星环是画在 `ball.png` 里的，动画珠子必须压着它走）；扩窗 → 热区判定（`InBall` r=30 / 叶片热区）、吸边、气泡锚点、验收脚本里"60~110px 才是小球"的筛选全要跟着改。**能动的只有珠子自己**：让它在两个尖附近淡下去。于是 `QiangBallWindow.xaml` 给珠子挂一条 11 关键帧的 `Opacity`——尖点处全灭、两头各留 0.08 秒全灭、再各 0.16 秒淡入淡出，正好盖住本体那一段，辉光最外圈那一点本来就是糊的、切看不出来。**第二个必要改动**：`OrbitMid`/`OrbitFar` 的 `BeginTime` 从 0.07/0.14 收到 0.06/0.12——它们是拖在头珠后面的，相位差 0.14 秒正好落在头珠的灭窗口**外面**，收到 0.12 才让三颗珠子的越界时段整体落进同一个灭窗口里。（第一版只改了淡入淡出没改相位，量出来右尖还剩 37px，查下来就是尾珠还在亮。）

**判据不能走绝对亮度**：小球是透明分层窗，左右两条 8×80 边带里果子占不到的部分透的是桌面，本机左侧正好压着一个白窗口，带子直接饱和到 610/640——珠子再亮也加不上去。桌面和美术环在两帧之间都不动，所以 `tools/orbit-notch.py` 量的是**相邻帧在该带内的亮度变化**。改前/改后各跑一遍（美术图完全相同）：右尖峰值 **66px → 23px、均值 12.0 → 1.9**，左尖 6 → 0。放大 6 倍的边带裁图 `Temp\qiang-notch\{A,B}-右-zoom.png` 里，改前是一块**齐刷刷切平的白方**，改后是圆过去的环尖。

**流星必须和礼花共用一层窗**：小球窗只有 80×80，果子半径 29.8，一条几十 DIP 的尾巴画在里面一定被切。上一轮的 `BallBurstWindow` 已经是"220×220、Topmost、`ShowActivated=false`、`WS_EX_NOACTIVATE|TOOLWINDOW|TRANSPARENT` 点击穿透、放完自关"的通用特效层，只是名字和工厂方法写死了礼花。于是把它改名 **`BallFxWindow`**，拆成 `Burst(centre)` 与 `Meteor(centre)` 两个工厂——**新增一层窗的成本是零，而两层窗会让 Topmost 互相争、探针也没法分辨哪个是特效层**。

**尾巴是多边形不是"一条线加粗"**：线没有锥形收口，看着像根筷子。渐变按绝对坐标铺在"头→尾"那一段（`BrushMappingMode.Absolute`），头白尾透，转方向时不用重算笔刷。

**流星的三个数是互相咬住的，第一版没算所以错了两次**（`BallFxWindow.Meteor` 上方注释里就是这段推导）：① 尾巴朝圆外拖 `len·cosδ`，所以头起点 R=60、尾最长 54、偏角 δ≥35° 时尾端最远到 60+49=109，**正好贴着半边 110 不被切**——第一版 R=104/len=84，尾巴被层边切出一道硬痕；② 同一条 δ≥35° 保证到圆心最近距离 `R·sinδ=34`，**刚好擦过果子（29.8）外面**——第一版 δ=±30°，流星正正穿过果子脸，看着像屏幕上划了一道子；③ 起点只取上半圈（180°~360°，y 轴朝下）再往"对着小秘"那一侧偏，它才一定从球上方掠过而不是贴着桌面走。

**第四件事是截图替我们抓出来的**：加辉光之前，流星划过小球左半边时**只剩一个头点亮**——小球左边常压着一个白色窗口，纯白的流星在白底上等于没画。给尾巴的 `Polygon` 补一圈暖橙 `DropShadow`（`BlurRadius=7 / ShadowDepth=0 / Opacity=0.8 / #FFA726`）才读得出"有一道东西过去了"；阴影是按 alpha 生成的，尾巴淡到 0 时它跟着淡，不会留一圈脏边。

**触发**：`StartMeteorClock()` 挂在 `Init` 末尾（小球窗从不隐藏，所以挂在 Init 里安全），`DispatcherTimer` 每 `NextMeteorGap()` = **8~18 秒**随机响一次；`OnMeteorTick` 先查"当前是 Idle 且没有一次性动效在放"再放，放完重新排下一次。`OnClosed` 里停表并关掉 `_meteor`。

**验"随机"必须真等随机时钟，不能走 `QIANG_DEMO_STATE`**：要验的那件事恰恰是"小球静止在 Idle、且没有一次性动效在放"，用后门打状态反而把前提破坏了。`tools/meteor-accept.py` 第一版数的是**环带像素差分**，跑出 3 个"事件"看着挺绿——点开峰值帧才发现小球左边那个信息流窗口在**自己动**（点赞数在跳），事件里混着假阳性。改成**枚举该进程 ~220×220 的顶层 HWND**（watcher 线程 20ms 一扫）：特效层只在放的那 0.8 秒存在，出现/消失时刻一清二楚，再回头取跨度中点那一帧放大。装机版实测 50 秒内出现 **4 次**，时长 0.76~0.79 秒，间隔 **15.4 / 11.3 / 9.5 秒**（不是常数、也不是每帧闪）→ PASS。逐帧胶片 `Temp\qiang-meteor\inst1.png`（4 列、2 倍放大）里能看清头亮尾淡斜着掠过球上方。

**这一轮的包**：`.pack\out\QiangAssistant-Setup-0.9.0.exe` / 422.5MB / SHA256 `6347DCB2…ECF0805C`，静默覆盖安装后装机版三个 DLL 与 `.pack\publish` 逐字节相同（`d60d52bd01d1 / 4ef171fede79 / 4a92c7fb71b0`），`QiangAssistant.dll` 里 `BallFxWindow`/`Meteor`/`StartMeteorClock` 均命中、`BallBurstWindow` **0 次**（证明装的就是这一版、旧类真没了）。装机版复验四条全绿：`meteor-accept.py` 4 次 / 间隔 ≥9.5s PASS；`orbit-notch.py` 拿 Debug 与装机版对跑，两边都是修复后签名（16px vs 21px，改前是 66px）；`brand-accept.py --all` 八状态与上一轮同量级（Success 6000、Idle 0）；`success-e2e.py` 礼花连续 9 帧 + 真产物 `shot_lossless (3).png`。729 单测全绿（这一轮没动 Core/Tools，无新增用例）。

### 3.65 录屏-Z1~Z5：四角真的拍得到了、节奏照 FocuSee 放慢、用户那句「好像回退了」量出来是真的（2026-09-30 凌晨，用户：「当点击边角的时候，比如说窗口的左上左下、右上右下这样的极端场景……会出现完全录制不到鼠标点击的场景。另外感觉过渡还是有些抽搐，不够丝滑」「之前有些版本好像还稍微好一点……甚至感觉好像还回退了一些一样」+ 五部参考片 `D:\software\focusee\录屏\{Custom recording 2026-09-17 12-39-46, ChatCut_Desktop 2026-09-17 13-05-37, ChatGPT 2026-09-17 12-11-06_1, ChatGPT 2026-09-28 15-02-54, ChatGPT 2026-09-28 15-02-54_1}.mp4`）

**边角录不到的根因是取景夹子的合法区间反向**（#138）：窗口档把内容贴在 1920×1080 画布中央一张卡片上（1452×928，左右各 234px、上下各 76px 边），镜头在**画布**上走，而老代码把取景框夹在「卡片内容矩形」里面。低倍率下合法区间算出来是 x[193,127] 这种**反向**区间，夹子直接把镜头钉死在卡片左上角——于是点右下角时画布上放的是卡片中间，正是用户描述的「放大的其实是屏幕偏中间区域的画面」。全屏那一档没有这圈夹子，所以只在窗口档翻车。修法：`ViewportX/ViewportY` 改成在**整幅画面**上走，只给目标点留 `EdgeMarginRatio = 0.08` 的画布边距（`ZoomPathPlanner.cs:343`）。8% 是照参考片量的：FocuSee 停在目标点上时角上留的也是这个量级。

**判据换了地基**（#141）：原来靠「母带里的光标方波」定时钟，实测 gdigrab 在这一台机器上**一个光标像素都拍不到**，方波量的是不存在的东西。现在反过来吃 App 自己贴进成片的那个品牌橙高亮环——它第几帧亮起来就是第几秒点了一下，**判据和时钟是同一个信号**，两条时间轴对齐的活儿整个没有了。`tools/card-corner-accept.py` 每一击问两件事：① 成片里环在不在、圆不圆、离画框边多远；② 母带那一角的内容按一串倍率放大后，钉在环心底下算归一化互相关（NCC），再把锚点朝画布中心挪 260px 钉第二次。**「钉得住」只是必要条件**——整片纯色的角在哪儿都能凑出 0.6，所以真位置必须明显赢过假位置（gain 下限卡住）。第一版方向是反的（先满画面自由搜内容、再拿环心去对），结果纯色角到处冒 0.8 的假峰、3D 档四个角全被误判。

**装机版实证**（安装版真录，产物侧读数，不读代码不读滤镜串）：build 18 上 2D+3D **8/8**，build 19 上 2D 4/4、3D 4/4。最新这一趟 3D 档（`录屏_20260930_041147_成片.mp4`，1920×1080/60，982 帧）四段环干净落在 2.47 / 5.57 / 8.67 / 11.73 秒（间距 3.10/3.10/3.07s，正是脚本自己按 2.9 秒打的点）：

| 角 | 环心（画布坐标） | 环离画框边 | 角内容 NCC | 挪开 260px | 差 |
|---|---|---|---|---|---|
| tl | (677, 238) | 237.5px | 0.562 | 0.183 | 0.379 |
| tr | (1239, 238) | 238.2px | 0.509 | 0.185 | 0.324 |
| bl | (538, 864) | 215.8px | 0.677 | 0.223 | 0.454 |
| br | (1377, 864) | 215.8px | 0.453 | 0.220 | 0.233 |

**节奏照 FocuSee 的读数重定**（#142，`ZoomPathPlanner.cs` 的 `ZoomOptions`）：`RampInSec 0.75` / `LeadSec 0.75`（到位正好落在动作那一刻，早于动作起推）/ `HoldSec 1.35` / `RampOutSec 0.80` / `MergeGapSec 1.50` / `SessionGapSec 5.00`（同一段操作只进一次只出一次）/ `PanSec 0.90`。四条通道（倍率、取景 x、y、3D 倾角）**共用同一条五次缓动** `6u⁵-15u⁴+10u³`——之前是 sin³ 脉冲和半余弦混着，两端二阶导不为 0，镜头停稳那刻倾角还在拐弯，那就是「抽搐」。装机重录复量（`.pack/transitions.py` 把曲线切成镜头 episode）：episode 时长中位 **0.83s**（参考片 0.70~1.33s）、峰值加速度中位 9.9~10.0 / 最大 21.6（参考片 ≤53）、聚焦/停留占比 **72%**（改前 48%，剩下的 28% 是这条测试片首尾的空白时间，不是多出来的来回缩放）、>2.5s 的空档 0 个。

**五部参考片在同一把尺上的读数**（#140。为什么两边都只吃像素：FocuSee 的片子只有画面没有滤镜串，而「日志说镜头到了哪」和「画面真的到了哪」中间隔着取景夹子、fps 重采样和编码；尺子先量过自己——`--selftest` 用解析式曲线造一段片子，上一版就是没过这一步把平移乘错了单位，五部的表整个作废）：

| 参考片 | zoom_max | speed_median | speed_max | accel_median | accel_p99 | accel_max | accel_ratio |
|---|---|---|---|---|---|---|---|
| `Custom recording 12-39-46` | 1.000 | 7.04 | 58.12 | 1.30 | 22.20 | 25.04 | 19.3 |
| `ChatCut_Desktop 13-05-37` | 1.205 | 7.24 | 70.74 | 0.89 | 26.67 | 31.83 | 35.7 |
| `ChatGPT 12-11-06_1` | 1.842 | 6.11 | 62.13 | 0.65 | 26.76 | 29.79 | 45.8 |
| `ChatGPT 15-02-54` | 2.275 | 9.03 | 100.29 | 2.43 | 40.77 | 53.53 | 22.0 |
| `ChatGPT 15-02-54_1` | 1.503 | 11.25 | 121.55 | 2.66 | 34.58 | 74.23 | 27.9 |

读数落在 speed_max 58~122、accel_max 25~74 这个带里，本轮装机的 3D 片两项是 103.65 / 20.58——**加速度比五部参考片全都低，平移速度落在带内**。`.pack/transitions.py` 再把曲线切成镜头 episode 做形状对表：参考片 episode 时长 0.70~1.33s，我们中位 0.83s。

**「回退了」不是一句感觉**（同一把尺 `tools/motion-profile.py` 量同一套四角场景的历史产物）：

| 那一趟（同一把尺） | accel_median | accel_p99 | accel_max | speed_max | accel_ratio |
|---|---|---|---|---|---|
| `录屏_20260928_202106_成片` | 6.66 | 67.29 | 69.12 | 99.05 | 10.4 |
| `录屏_20260929_235154_成片` | 9.13 | 53.78 | 66.55 | 95.61 | 6.5 |
| **`录屏_20260930_025839_成片`** | **13.41** | **132.14** | **147.89** | **207.49** | 11.0 |
| build 19 3D 本轮 `录屏_20260930_041147_成片` | **6.33** | **18.01** | **20.58** | 103.65 | **3.3** |
| FocuSee `15-02-54` / `_1` | 2.43 / 2.66 | 40.77 / 34.58 | 53.53 / 74.23 | 100.29 / 121.55 | 22.0 / 27.9 |

用户直觉是对的：02:58 那一版**确实比 09-28/09-29 的两版差一倍以上**（max 147.89 vs 69/67，speed_max 207.49 更是参考片最高值的 1.7 倍），新包把它压到 20.58，比参考片自己的峰值加速度（53~74）还低一档。另一个方向性读数是 `accel_ratio`（峰值/中位）：我们 **3.3**，参考片 22.0 / 27.9——FocuSee 的镜头是「长时间匀速 + 偶尔猛一下」，我们是均匀起伏，所以人眼读起来我们更不跳。峰值倍率本轮 1.892（参考片 1.503 / 2.275，老几版 1.406~1.977），`MaxZoom 1.30` 这个设置上限在这条链上被卡片净放大倍率抬到了这个数。

**判据的输入源先坏了，这是本轮最花时间的一件事**：`tilt-smoothness.py` 和 `rec-accept.py` 的双胞胎比对都是从**日志**里抠那条 `-vf`，而 `FFmpegService.cs:856` 只打 `args.Take(12)`——窗口档的 `-vf` 恰好排在第 12 个参数之后，于是日志里 `grep perspective` = 0，判据直接 `IndexError`（不是曲线坏了，是尺子没读数了）。修法是给 App 加一个只在验收环境生效的落盘钩子 `FFmpegService.DumpFilterChain`：设了 `QIANG_DUMP_VF` 才把真正跑过的那条链一次一行写到 `<dir>/vf.log`（用户的诊断文档不该被两万字符的表达式灌满，所以默认不落盘），三个脚本改吃这个文件、开跑先清空。**这条判据现在读的是装机版真正跑过的那条链**：4895 字符、3 个 `perspective` 节点，逐帧求值 → 进窗 0.00px / 出窗 0.00px、**台阶判据 0.00px**、途中最大单帧位移 3.71 / 4.16px（峰值 89 / 60px 的 ≈4.7%）、停留窗里 635 帧真的挂住不变、顶底对边比 **0.889**。想和参考片那 0.831 完全对齐就把设置里的倾角从 6.5% 调到 8%（滑块值，不是代码默认）。

**两个坑值得单记**：① **别用 `grep -c` 验 .NET DLL 里的字符串**——字面量在 `#US` 堆里是 UTF-16，`grep -c QIANG_DUMP_VF` 永远报 0，看着像「没编进去」。要验就 `b'XXX'.encode('utf-16-le') in dll_bytes`。② **App 自己的录屏提示卡会污染判据**：那张卡上「打开文件」那颗胶囊用的就是品牌橙 `#FF963C`，build 19 头一回跑 3D 档时它整趟盖在靶子右上角（画布 x1586-1640, y235-247），环检测于是多出三段假环、间距 `[0.6, 3.17, 3.0]`，配对判据按设计**宁可报错也不瞎配**，整趟崩掉。查清靠的是把成片帧裁出来目检（`.pack/card-corner/whatis.png`），不是靠数字。**悬浮球不是元凶**（它在 (1765,230)，靶子外）。修法：`tools/card-corner-accept.py:clear_overlay()` 每一下点击前扫一遍与靶子矩形相交、标题带「_小秘」的顶层窗，`SetWindowPos` **挪走而不是关掉**（关掉会连带丢掉 App 那条录屏记录，验收脚本不该顺手做破坏性动作）。

**这一轮的包**：build 18 `.pack\out\QiangAssistant-Setup-0.9.0.exe` / SHA256 `6A4AF0A8…`（边角 8/8 那一版），build 19 同路径 422.4MB / SHA256 `83CD9283…F264`（只比 build 18 多了上面那个日志落盘钩子，滤镜链生成代码一行没动——所以 3D 档重跑一次就够，不必重跑 2D）。静默覆盖安装后装机版 `QiangAssistant.Tools.dll` 与 `.pack\publish` **逐字节相同**（571,904B / `02ddad172856…`）。单测 743/743 全绿（`scripts\test.ps1`）。

### 3.66 录屏-Z6：进度气泡把小球顶掉了，验收连续两次判成「停不下来」；build 21 把 3.65 的判据在装机版上重新跑绿（2026-09-30 凌晨）

**上一轮那条「录制中不弹气泡」的补丁自己漏了一颗**（#143）：拦气泡靠的是 `Recorder?.IsRecording`，而「开始录屏…」那颗**进度气泡**是在录制真正打开之前几十毫秒弹的——那一刻 `IsRecording` 还是 false，拦不住。进度气泡的兜底定时又是 60 秒，于是它整趟挂在屏幕上：既进了视频（用户看到的正是「录屏里怎么有个小秘的框」），又挡住了小球。修法两处（`BallController.cs`）：① `SyncRecordingState()` 在录制翻成 true 的那一刻顺手 `HideBubble()`，把已经挂在那儿的收掉；② `SuppressedWhileRecording()` 拦下新弹出的时候也 `HideBubble()`——只挡新的等于把上一颗留在视频里。

**`HideBubble()` 必须避开待确认那一颗**：确认气泡和信息气泡是**同一个窗**，顺手一 `Hide()` 就把没人回答的确认框变没了，任务直接僵死。所以照现有状态判 `_ball.LastState != BallState.WaitingConfirm`，不要新加状态字段（第一版我加了 `LastConfirmPending`，多余的，已回退）。

**「小球位置」不能再按最小窗找**：`tools/ball.ps1` 返回的是本进程**面积最小的可见窗**，而那颗「开始录屏…」气泡是 91×45，比 80×80 的小球还小。于是右键点在气泡上，菜单根本不弹，`stop_recording()` 三次都拿不到「停止录屏」，整趟验收报 `RuntimeError: 停不下来：右键菜单里三次都没有停止录屏`——build 20 就是这么翻的两次，**看着像产品坏了，其实是尺子的输入源被产品的 UI 顶掉了**。排查靠 `.pack/card-corner/probe-stop.py`（逐步打印本进程所有可见窗 + `ball.ps1` 当前认为的小球），不是靠猜。修法：`tools/card-corner-accept.py:ball_center()` 改成按标题精确找（`BALL_TITLE = "小秘助手"`，App 其它窗都带「 · xxx」后缀），找不到就 `raise`，绝不退回最小窗启发式。

**build 21 装机版实证**（真录，产物侧读数）：2D 4/4 + 3D 4/4，`run-build21-both2.log` 结尾「全部四角都录到了」，两段高亮环恰好 **4 段**、间距 3.13s（= 脚本自己打的点）——**环的段数就是"我们自己的 UI 有没有进片"的判据**：多一段就是多一张橙色的卡。

| 档 | 角 | 环心 | 离边 | 半径 | NCC | 挪开 260px | 差 | 倍率 |
|---|---|---|---|---|---|---|---|---|
| 2D | tl | (499.6, 251.7) | 251.7 | 76.0 | 0.749 | 0.179 | 0.570 | 2.24 |
| 2D | tr | (1415.7, 251.6) | 251.6 | 75.9 | 0.753 | 0.229 | 0.524 | 2.24 |
| 2D | bl | (499.6, 891.7) | 188.3 | 75.9 | 0.838 | 0.192 | 0.647 | 2.24 |
| 2D | br | (1415.7, 891.7) | 188.3 | 76.0 | 0.872 | 0.140 | 0.731 | 2.24 |
| 3D | tl | (676.8, 237.5) | 237.5 | 71.8 | 0.562 | 0.176 | 0.385 | 2.00 |
| 3D | tr | (1238.8, 238.2) | 238.2 | 71.8 | 0.453 | 0.167 | 0.286 | 2.00 |
| 3D | bl | (537.6, 864.2) | 215.8 | 83.2 | 0.615 | 0.185 | 0.430 | 2.36 |
| 3D | br | (1377.0, 864.1) | 215.9 | 83.1 | 0.465 | 0.204 | 0.260 | 2.48 |

3D 档 NCC 比 2D 低是**预期**的：透视把那角翻了、相似配准不建模翻转，判据靠的是「真位置明显赢过假位置」那一条（gain 全 ≥0.26，下限卡 0.12）。App 日志同步印证：`录制中，不弹结果气泡：开始录屏（窗口）…`、`录制中，不弹进度气泡：停止录屏…`。

**上一趟 2D 档那个「查不清的白窗」查清了，而且它逼出一条更硬的判据**（这是本轮第二次「尺子比产品先坏」）：`.pack/card-corner/sheet-build21.png` 上排能看到靶子右半边压着一个带绿色块的白窗。`foreign_over()` 把它点名了——**是用户自己的「聊小智」（pythonw.exe，pid 14528，矩形 (912,205)-(1928,964)）**，不是我们的 UI，也不是 App 自动开的设置页（`App.xaml.cs` 里根本没有那条路径）。`clear_overlay()` 按 pid 只挪我们自己的窗，别人的窗它不碰，这没错；**错在判据压根没问过"这一下点到了谁"**：母带录的是屏幕那块区域，压在上面的是谁都照样拍得到，所以 NCC 4/4 全绿也能是在给别人录像。补上 `assert_point_on_target()`：每一下点击前 `WindowFromPoint`→`GetAncestor(GA_ROOT)`，命中的不是靶子就**当场炸掉这一趟**，宁可重跑不交假绿。顺带量出一个巧合——靶子的 `INSET=14` 让上/下两下正好落在那个窗的上沿之外（y195<205）和下沿之外（y967>964），所以旧那趟的八下**确实都点在靶子上**，结论没有被污染，只是当时没人证明过。

**丝滑度在 build 21 自己那条链上重量**（`.pack/tilt-build21b.log`、`.pack/motion-build21b.log`，吃的是上面那趟 05:23/05:24 的成片）：接缝台阶 **0.00px**、途中最大单帧位移 3.71（顶底）/ 4.16（左右）px、对边长比 **0.889**（FocuSee 0.831，倾角滑块 6.5%；想对齐就调到 8%）；像素侧 2D accel_max **17.21**、3D **21.59**，`accel_ratio` **3.1 / 3.9**，speed_max 93.13 / 99.55——五部参考片的带子是 accel_max 25~74、speed_max 58~122，两档都落在带内偏软（3D 那 21.59 比参考片最低值还低），而 02:58 那版回退到的 147.89 没有复发。

**这一轮的包**：build 21 `.pack\out\QiangAssistant-Setup-0.9.0.exe` / **442,986,178B** / 04:59:21。装机版 `QiangAssistant.dll` 与 `.pack\publish` **sha256 逐字节相同**（`cda8e625b1a1135d…194709d`）。单测 743/743 全绿，文件工具冒烟 5/5。

### 3.67 语音-1：说「截取这个视频的前10秒」为什么永远接不上，以及那句「目标类型不匹配」为什么是假提示（2026-09-30 上午，用户：「检查一下刚才的语音输入的任务有失败，看看是什么原因，并修复这个问题」）

**证据是留档，不是推测**。`history.jsonl` 第 2026-09-30T10:00:09 行：`userCommand=截取这个视频的前10秒`、`target=""`、`toolId=file.video.trim`、`success=false`、`result=目标类型不匹配`；同一天日志里 `10:00:02 语音识别文本: 截取这个视频的前10秒` → `10:00:09 路由(LLM): file.video.trim {startSec:"0", durationSec:"10"}`。也就是说**识别、路由两步全对**，死在第三步：`VideoTrimTool.CanExecute(r) => r.FirstFilePath() is not null`（`Tools/FileTools.cs:391`），而 `FirstFilePath()` 只看 `Targets`（`Core/Models/ToolModels.cs:45`）。

**三层叠在一起才让它非坏不可**：① 语音那条路 `VoiceController` 最终只调 `_executor.RunTextCommandAsync(confirmed)`——**一个目标都不带**（用户说话时手上没有文件，文件是先前拖进小秘的）；② 指代消解**只喂了路由器**：它把最近文件塞进 `filesForRouter`，而那变量只参与"选哪个工具"，`ExecuteIntentAsync` 建 `ToolRequest` 时用的还是外面传进来的 `files`（空的）；③ 触发表里压根没有「这个视频」——旧写法只列了「这个文件/它」这类，`[这那]\s*[个条段张本首份只些]` 这一条是本轮补的，而「量词 + 类别名」恰恰是说话时最自然的形式。另外还有一处**登记漏口**：`RecentContextStore.Record` 只在 `QiangBallWindow.OnDrop` 里调用，叶片选中那条入口根本不登记——所以把登记挪进三条入口共用的 `BallController.ShowFileMenu()`（拖放、叶片、`QIANG_DEMO_MENU` 后门都从这儿走）。

**为什么写在 Core 而不是 TaskExecutor**：测试工程只引用 Core/Tools/Windows，写在 App 里这一整套 `ResolveReferred/GuessCategory/LatestMatching` 就永远只有 GUI 能验。落点是 `Core/Recent/RecentContextStore.cs`（`ReferredHint` 正则 + 按类别认领 + `File.Exists` 现读现判），TaskExecutor 只剩两处各三行的调用。执行侧那处的补位条件刻意收成**「一个目标都没有，并且因此被工具拒绝」**——`打开微信，问他刚才那条消息` 这种本来不碰文件的任务不能顺手塞一个 mp4 进去；类别对不上（`这个文件转成 PDF`，而 PDF 是想要的结果不是当前文件）时 `ResolveReferred` 返回 null，**宁可不猜**。

**假提示单独算一处修复**：一个目标都没有时，"类型"根本还没轮到判断，旧文案却写「当前目标类型不适合「截取视频片段」」——把用户支使去换文件，而真正缺的是"告诉小秘处理哪个文件"。现在按 `request.Targets.Count == 0` 分流成「得先知道处理哪个文件：把文件拖到小秘上，或在指令里写清文件名。」，history 同步写 `没有可用的目标文件`。顺手把进度气泡改成带文件名（`截取视频片段：src.mp4…`），**认错了文件用户当场能看见**。

**build 22 装机版实证**（`.pack/voice-accept2.log`，`tools/voice-anaphora-accept.py`，全绿；包 = `.pack\out\QiangAssistant-Setup-0.9.0.exe` / **442,968,504B** / 11:09，Setup SHA256 `8A6E7F1A…C941FD`，装机版 `QiangAssistant.dll` 与 `.pack\publish` **sha256 逐字节相同**（`61ec9555…fcb2e42a`）；单测 756/756）：
| 判据 | 结果 | 读数 |
|---|---|---|
| 反例：手上什么都没有 | ✅ | history 新行 `result=没有可用的目标文件`（不再是「目标类型不匹配」），`outputFiles` 空 |
| 正例：先交给小秘再说同一句指代 | ✅ | 日志 `11:20:15 指代消解：使用最近文件 …\src.mp4` + `11:20:21 指代消解·执行：file.video.trim 用最近文件 …\src.mp4` |
| 真产物 | ✅ | `Temp\qiang-voice\src_小秘\src_clip_10-20.mp4`，ffprobe 时长 10.13s |
| 走的是不是语音那条路 | ✅ | 指令面板（快速按一下球上半部 `Mode.VoicePending → OpenCommandPanel()`）提交的就是同一句 `RunTextCommandAsync(text)`，同样零目标 |
| 机器状态还原 | ✅ | `voiceHoldMs` 150→4000→**150**（脚本 `finally` 写回原文），小秘按无后门环境重启 |

工具侧新增：`uia.ps1` 有了 `settext`（ValuePattern，文本走 `-TextFile` 不走命令行）和 `-Control edit|button|text|window`，别名补 `confirm=确定`——**全程没有 SendKeys**。

**顺带撞见一个不是本轮范围的毛病（没修，等拍板）**：同一句话在 LLM 路由下参数会抖——`10:00:02` 与 `11:17:03` 两次给 `{"startSec":"0","durationSec":"10"}`，而 `11:17:19`、`11:20:15` 两次给 `{startSec:10, durationSec:10}`，「前10秒」被理解成"从第 10 秒起"。规则路由本来是对的（`TaskRouterTests.截取前15秒` 断言 `startSec` 为空 = 从 0 起），但 `file.video.trim` 不在 `IsDeterministicSkill` 名单里，所以 LLM 的结果直接覆盖规则。第一趟验收就是被它咬的（素材只有 5.1s，报「开始时间（10s）超出了视频时长」）。**要么把"规则已经给出带参数的文件工具"也纳入规则优先，要么在 LLM prompt 里钉死「前 N 秒 = 从 0 起」**，两条都会动全局路由，先问一句再动。

### 3.68 语音-2：文件就印在菜单上，说「截取前10秒」还是认不到（2026-09-30 中午，用户：「现在的问题是我都把视频贴到拖到这个小秘里面了，然后告诉他截取前10秒，但是他却做不到。他说不知道该处理哪个文件，这个文件的名字都已经显示在上面了」+ 拖入菜单截图）

**3.67 那一版修得不够，因为它把"用户已经把文件交出去了"翻译成"话里要有指代词"**。日志留档：`11:36` 那次 `语音识别文本: 截取前10秒` → `路由(LLM): file.video.trim {startSec:0, durationSec:10}`——识别、路由两步依然全对，死因和 3.67 同一层（`CanExecute` 拿不到目标），但这次 `ReferredHint` 那条正则（`它|他|她|刚才|刚刚|上次|该|[这那]\s*[个条段张本首份只些]`）在「截取前10秒」里一个字都命中不了，于是 `ResolveReferred` 返回 null，用户听到「得先知道处理哪个文件」。而用户的判断是对的：他把 mp4 拖上了小球，**文件名就印在菜单标题上**，输入框的占位符甚至写着「对它说一句话，如：截取前 15 秒」。所以正确的判据不是"话里有没有指代词"，而是**"这个工具收不收得下最近交给小秘的这类文件"**。

**三处改动**：
1. **补位判据从"话"换成"类别"**——`FileCapabilityCatalog.CategoriesFor(toolId)`（`Core/Files/FileCapabilityCatalog.cs`）反查声明表：`file.video.trim → [Video]`、`file.zip → [Folder, Other]`；`Unsupported` 的灰显行**排除在外**（把文件塞进一条点了必失败的路，比不塞更坏）。`RecentContextStore.ResolveForTool(accepted)` → `LatestMatching(IReadOnlyList<FileCategory>)`：新的在前，逐个 `File.Exists` 现读现判，类别对不上就继续往后找，**空集合直接返回 null**。执行侧（`TaskExecutor.cs:216-235`）的条件仍是「零目标 **且** 工具已拒绝」，先按类别认领，认领不到才退回按话里的指代词/线索认领（3.67 那条路保留，`打开微信，问他刚才那条消息` 依旧不会被塞 mp4）。日志 token 从 `指代消解·执行` 改成 `补位·执行`（两个词都真实出现过，见下表）。
2. **路由层也补一次**（`TaskExecutor.cs:133-153`）：只报动作、既不报文件也不报类别的说法在规则层进不了 `ParseWithFile`，于是 `ruleFirst is null && filesForRouter.Count == 0` 时拿最近文件再跑一遍 `_router.Parse`，**只有真解析得出工具才算数**（`路由补位` 日志）。这一条是给"没装 Key / LLM 路由关掉"的机器兜底的，规则层对「前 N 秒」的判断比 LLM 稳（`startSec` 留空 = 从 0 起）。
3. **`QIANG_DEMO_TEXT` 后门**（`App.xaml.cs`）：见下面"为什么不点鼠标"。

**验收改成不碰鼠标**：本轮原来的判据 `tools/voice-anaphora-accept.py` 是按小球、抢前台、`settext` 填指令面板的，而跑之前枚举前台窗口发现用户正在 **League of Legends（pid 12724）** 里——按坑 3.66/105 那类事故的教训，坐标与按键一律不能动，于是新增 `QIANG_DEBUG=1 + QIANG_DEMO_TEXT=<一句话>`：启动后原样走 `_executor.RunTextCommandAsync(text)`（一个目标都不带，和语音/指令面板同一条路），和 `QIANG_DEMO_MENU=<文件>` 同时设就是用户真实的用法——**拖入菜单还开着、文件名还在屏上，话只说了动作**。这比点鼠标更贴事故现场。新判据 `tools/no-anaphora-accept.py`（无头，跑完按正常环境重启小秘，不动 `settings.json`）。

**build 24 装机版实证**（包 = `.pack\out\QiangAssistant-Setup-0.9.0.exe` / **442,993,497B**（12:04）/ Setup SHA256 `14ACEC79CC469A1C…B4D23758`；装机版 `QiangAssistant.dll` 410,624B 与 `.pack\publish` **sha256 逐字节相同**（`B5E35B35820D6F41…F4156B0B`）；单测 **761/761** 全绿，新增 `RecentContextTests` 4 条 + `FileCapabilityCatalogTests.CategoriesFor` 1 条；`.pack/noanaphora-accept.log` = **ALL PASS**）：

| 判据 | 结果 | 读数（`app-20260930.log` 行号 344 起） |
|---|---|---|
| 只报动作「截取前10秒」认领到刚拖入的文件 | ✅ | `12:06:55.926 路由补位：带上最近文件 …\plain.mp4 才解析出 file.video.trim` → `12:07:00.074 补位·执行：file.video.trim 用最近文件 …\plain.mp4` |
| 真产物 + 时长 | ✅ | `…\qiang-noanaphora\plain_小秘\plain_clip_0-10.mp4`，ffprobe **10.066667s**；`任务成功: file.video.trim 耗时 230ms`；history `success=true result='已截取 0-10 秒片段，时长 10.1s。'` |
| 3.67 的指代词那条路没被改掉（回归） | ✅ | 「截取这个视频的前10秒」→ `12:07:06.914 指代消解：使用最近文件 …\src.mp4` + `补位·执行`；`src_clip_0-10.mp4` 10.07s |
| 手上真没文件时仍然诚实失败 | ✅ | history `result=没有可用的目标文件`，`outputFiles` 空，`_小秘\` 不产出 |
| 类别对不上时不乱塞 | ✅ | 只有 `a.pdf` 在手上、却说「截取前10秒」：`toolId=file.video.trim success=False result='没有可用的目标文件'`，**没有** `a_clip_*.mp4` |
| 机器状态还原 | ✅ | 单一可见窗＝小球；`voiceHoldMs` 仍是 150（新脚本不改设置）；小秘按无后门环境重启 |

### 3.69 路由-3：规则读出数字就不再问大模型；端口收回给装机版自带的 agent（2026-09-30 下午，用户：「两条一起做吧 然后打包一个小秘助手的安装包压缩包」）

**判据收在"规则这次到底从话里读出了什么"**，不是收在工具名单上。`TaskRouter.RuleReadParams(intent)`：`file.` 开头 **且** 存在一个键不是 `file`/`files`、值不为 null 的参数——即"数字来自用户自己的用词"（`durationSec=10`、`targetSizeMB=50`、`speed=1.5`、`mode=cw90`、`pattern=…`）。命中就直接采用规则结果并记 `路由(规则·参数)`，大模型不再参与；**只撞上触发词、没读出数字的照旧问大模型**（「提取音频」「截取一段」——后者说「剪个十秒左右」时规则读不出来，大模型是唯一希望），**非 `file.` 的工具一律不动**（`wechat./netmusic./douyin.` 那些已经在 `IsDeterministicSkill` 里，浏览器/视觉那条也保持原样）。写在 Core 是坑 104 的延续：App 层不测试，判据落在 `TaskExecutor` 就永远只有 GUI 能碰。

**为什么这样就把「前10秒」钉死了**：规则分支里 `startSec` 是**刻意不填**的（不填＝从 0 起，`TaskRouterTests.截取前15秒` 早就在断言这件事），而大模型同句话四次里两次给 `startSec:10`。之前 LLM 的结果整体覆盖规则，所以"时对时错"；现在规则带着 `durationSec` 就已经赢了，`startSec` 没有第二次机会被添进来。验收判据也跟着升级：正例除了产物，还断言**日志里有 `路由(规则·参数)`、且整趟没有 `路由(LLM)`**，产物文件名必须正好是 `<原名>_clip_0-10.mp4`（叫成 `_clip_10-20` 就是又听错了一遍）。

**端口那件事**：调试用的 `python agent\server.py`（pid 18144，9-29 19:14 起）按用户同意停掉了，`17777` 空出来后装机版自己拉起了 `tools\agent\qiang-agent.exe`（现 pid 19344）。**内置那份没坏**：这一趟两个反例里的 `路由(LLM): file.video.trim {startSec:0,durationSec:10}` 就是它答的（反例本来规则读不出东西，仍走大模型）。从此验收读到的 LLM 行为和收件人一致。

**build 25 装机版实证**（包 = `.pack\out\QiangAssistant-Setup-0.9.0.exe` / **442,960,005B**（13:22）/ Setup SHA256 `E26B800C6469CFAF…C7E9F6`；装机版 `QiangAssistant.dll` 410,624B 与 `.pack\publish` **sha256 逐字节相同**（`010724939631e8dd…`）；单测 **762/762**；`tools/no-anaphora-accept.py`（判据已加两条路由断言）→ `.pack/noanaphora-accept2.log` = **ALL PASS**，全程内置 agent 应答）：

| 判据 | 结果 | 读数 |
|---|---|---|
| 「截取前10秒」走规则、大模型插不上手 | ✅ | `13:25:18.311 路由(规则·参数): file.video.trim {…durationSec:10}` → `13:25:18.317 补位·执行`，同一趟日志**没有** `路由(LLM)` |
| 剪的就是开头 10 秒 | ✅ | `plain_小秘\plain_clip_0-10.mp4`（文件名断言 `_clip_0-10`），ffprobe 10.066667s，耗时 243ms |
| 「截取这个视频的前10秒」同一条路 | ✅ | `13:25:27.226 指代消解` + `13:25:27.234 路由(规则·参数)`，`src_clip_0-10.mp4` 10.07s，也无 `路由(LLM)` |
| 大模型仍然活着（反例靠它答） | ✅ | `13:25:40.341 / 13:25:54.959 路由(LLM): file.video.trim {startSec:0,durationSec:10}`，随后老实回 `没有可用的目标文件` |
| 类别对不上不乱塞 | ✅ | 只有 `a.pdf` 时 `success=False`，磁盘上没有 `a_clip_*.mp4` |

**交付物**：安装包连同 zip 都在 `.pack\out\`（zip 由 `.pack\zip-installer.ps1` 用 `Compress-Archive -CompressionLevel Fastest` 出的——Inno 已经把载荷压过一遍，Optimal 只多压不到 1% 却要多等几分钟，所以走 Fastest 当"能一批发出去的容器"）。

## 4. 踩过的坑（按价值排序，接手必读）

---

### 环境与工具链
1. **bash heredoc 传多行补丁不可靠**：`\\n` 会被处理成真实换行写进 C#/Python 文件（踩了 4 次）。长补丁一律用 Write/Edit 工具直接改文件。**但 Edit 工具匹配不到「行里含反斜杠+引号」的 C# 代码**（如 Ghostscript 拼参数那行的转义引号），连着踩了 3 次：别硬拼转义，把改动拆成几段、绕开那一行——需要改那行内容时用一段不含引号的短唯一子串（例如只替 `-dPDFSETTINGS=/ebook `）做定点替换。
2. **PowerShell 脚本必须 UTF-8 BOM**：无 BOM 的 ps1 含中文注释会解析错乱。`tools/`、`scripts/` 的 ps1 都已带 BOM；新建含中文的 ps1 记得加。
3. **PowerShell 5.1 限制**：老 C# 编译器（`out int f` 内联声明不行）；.NET 方法调用必须 `Type::Method($arg)` 带括号；`if -not (...)` 要写 `if (-not ...)`；`$args` 是保留变量。
4. **改代码后 build 前必须 `Stop-Process -Name QiangAssistant`**，否则 DLL/exe 被锁（踩了 6 次）。App 的 AgentClient 已移到 Core（CLI/App 共用）。
5. **`python3` 是 WindowsApps 假货（exit 49）**：`python`（PATH 里第一个）是真的 `Python311\python.exe`，别混用。**尤其别把 `python3 … 2>&1 | tail` 当成跑通了**：管道会把退出码换成 `tail` 的，于是 49 变 0、输出空文件看着像"还在跑"（本轮 `rec-accept.py` 就这么被"秒过"骗了一次）。要判成败就 `… | tail -30; echo ${PIPESTATUS[0]}`，或者别加管道。
6. Windows 桌面截图验证：`$cli run win.screenshot` → Read 返回的 png 路径。显示器 1920x1080。

### 依赖 API（版本相关，升级时注意）
7. **SkiaSharp 3.119**：PNG/WebP 带 options 的编码在 `SKBitmap.PeekPixels().Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossless, 100))`；`SKPngEncoderFilterFlags.AllFilters`（没有 `All`）；`Resize(SKImageInfo, SKFilterQuality)` 已过时（warning 可忽略）。
8. **PDFtoImage 5.2**：`Conversion.GetPageCount(bytes)`、`Conversion.ToImage(bytes, page, null, new RenderOptions(Width: n, WithAspectRatio: true))`——page 是 0 基（System.Index）。
9. **FlaUI 4**：元素在 `FlaUI.Core.AutomationElements` 命名空间；`_automation.FromPoint(System.Drawing.Point)`；快捷属性 `el.Name`（`el.Properties.Name.Value` 反而报错）；文本读取用 `el.AsTextBox().Text`；TreeWalker 用 `_automation.TreeWalkerFactory.GetRawViewWalker()`。
10. **PdfSharp 6**：无系统字体 resolver，画文本会抛异常——生成 PDF 夹具只画图形。
11. **JSONL 必须用 `Json.SerializeCompact`**（`WriteIndented=true` 的多行 JSON 会破坏逐行格式，踩过）。
12. LLM 参数名归一化：`AgentClient.NormalizeParams` + `ParamAliases` 表；prompt（agent/router.py）里也硬性要求参数名。新工具记得同步。

### 界面/自动化核心坑（都真实发生过）
13. **RapidOCR 的 box 是嵌套数组** `[[x1,y1],[x2,y2],...]`——C# 平铺解析全读成 0 → 鼠标永远点屏幕左上角（用户抓包的 bug）。现 python 端已拍平、C# 双格式兼容。
14. **Playwright Chromium 的 DPI/视口玄学**：必须 `no_viewport=True`（否则页面被钉在 1280x720 模拟视口、坐标全错）；物理↔CSS 换算用 Win32 渲染子窗口 `Chrome_RenderWidgetHostHWND` 的物理矩形 ÷ 页面 innerWidth 现场标定（`TargetPickerController.QueryBrowserElement`），不要信任何 DPI 假设。
15. **UIA 输入目标校验**：FromPoint 命中的元素必须校验属于目标窗口（native handle root 或进程比对），被遮挡时先把目标窗口拉回前台——否则文字会打进别的应用（真实发生过）。
16. **百度 logo 这类 `<img usemap>`+`<area>`**：elementFromPoint 命中 AREA，要映射回关联 IMG 才有图片地址（ELEMENT_INFO_JS 已处理）。
17. **OCR-first 顺序操作**：`/vision/ocr_step`（OCR 元素清单+文本模型决策，每步 ~2s）→ 无文字/失败才走 `/vision/step`（视觉模型）。finish 必须过 `CheckFinishEvidence`（屏幕 OCR 出现任务关键词）；open_app 后有进程确认。连续同坐标点击会被拒绝并反馈决策器。
18. **网易云是 Qt 应用，UIA 完全读不到**（枚举 0）——对它只能 OCR/快捷键。确定性播放流程：`TryPlayMusicRecipe`（启动→ActivateWindowOf→Ctrl+F→输入歌名→回车→OCR 定位→双击→屏幕验证），歌名提取用动词切分取最长片段。
19. **语音焦点**：小秘进程非前台时 WPF Activate() 被系统拒绝 → 采集窗用 AttachThreadInput 强制抢前台 + 250ms 后再触发快捷键（微信输入法=HoldHotkey("ctrl+win") 按住式，松开小秘 ReleaseHotkey）。
20. **面板定位**：候选位置「下方→右侧→左侧→上方」第一个完整放下且不与小秘相交的；窗口 `ContentRendered` 后二次校正（SizeToContent 首测高度偏小）。面板/气泡绝不遮挡叶片热区（球右上 42..80,0..36）。
21. **FFmpeg 录屏子进程**：stdout/stderr 必须持续排空（否则缓冲写满卡死且挂住调用方）；停止用 stdin 写 'q' + 6s 超时强杀。
22. 命令面板/目标面板**不随失焦自动关闭**（会丢用户输入中指令），Esc/提交关闭。
23. LLM 路由注意：复合任务（打开X并播放Y）规则**优先于 LLM**（TaskExecutor.TryParseIntent 先查 vision.agent 规则命中）；4 种说法有单测锁定。
24. 微信输入法语音=**按住 Ctrl+Win**（vision_provider press_hold 模式）；WeType 需为当前输入法。
25. **给 catalog 行加 `schema` 就等于把它从「一键」变成「先填参数」**：State 由 Ready 变 NeedsInput、标签自动挂「…」。两条单测（`PDF菜单列全工具箱且常用区没被顶爆`、`CatalogWithoutProbeBehavesAsBefore`）会把整条 PDF 菜单的顺序/标签/状态锁死，加字段前先想清楚这个动作值不值得每次多点一下——`压缩 PDF` 最后决定不加参数层，目标体积只从语音/Agent 下发。

### 录屏 / ffmpeg 滤镜（随包 nightly N-126782）
25. **`tmix` 一挂 `enable` 就串色**：`tmix=frames=3:enable='between(t,a,b)'` 输出的帧均值 R15/G177/B8，**门内门外一起坏**，不挂门控完全正常。所以「只想在某段加模糊」在这条链上不能靠门控，只能整条时域超采样（`fps=90` → scale/crop → `tmix=frames=3` → `fps=30`）让它自我限制。`unsharp` 的门控是好的，别把这条经验推广。
26. **`-ss` 放在 `-i` 前面会把滤镜时钟归零**：门控表达式（`between(t,…)` / `lt(on,…)`）静默永不触发，看起来像滤镜没生效。抽帧验证时 `-ss` 要写在 `-vf` 之后。同理 `ffprobe` 别用 `path.replace("ffmpeg","ffprobe")` 拼（目录名里也有 ffmpeg），直接取同目录下的 `ffprobe.exe`。
27. **gdigrab 丢帧 → 母带是准 VFR**，而滤镜表达式按帧号当时间用（现在是 `on/90`，3.33 之后），不先把 `fps=90` 摆在链头就会把成片压掉 4.5% 时长、镜头比动作最多早 2.5 秒（详见 3.30）。判等价看帧数，别只看时长元数据。
28. **`crop` 的 w/h 不允许逐帧变**：写成表达式就 `Failed to configure input pad on Parsed_crop_1`，ffmpeg 直接拒绝配置输入 pad。要做「视口尺寸随时间变化」的放大，只有两条路：放大 `scale`（尺寸可变、`eval=frame`）+ 固定尺寸 `crop`（起点可变），或者 zoompan。我们选了前者，因为见 29。
29. **`zoompan` 的重采样器写死 bilinear**，`flags=spline`/`lanczos` 一律不认。实测 1.3× 下它的边缘能量只有一遍 lanczos 的 96.4%（让 zoompan 输出大尺寸再缩更差，80.4%）。**要用高质量重采样就得离开 zoompan**：`scale=w='<表达式>':h=-2:flags=lanczos:eval=frame,crop=W:H:x='<…>*z':y='<…>*z'`。注意 `scale` 的表达式变量是 `n`/`t`（`on` 是 `crop`/`zoompan` 那边的），`h=-2` 顺手保证偶数。
30. **`curl` 从 GitHub release 断点续传会撞 HTTP/2 流重置**（`curl: (92) HTTP/2 stream was reset … INTERNAL_ERROR`，Ghostscript 那次停在 9.2MB）。解法不是重试，是 `--http1.1 -C -`；`-OJ` 在这种 URL 下会把 `.part` 写歪，用 `-o` 给死路径。
31. **Bash 工具的 shell 状态不跨调用保留**（`export` 也一样）。给需要环境变量的测试/CLI 传参必须写在同一条命令里：`export QIANG_TOOLS_DIR=… && dotnet test …`。否则测试会走「没设变量就提前 return」的分支，**照样报 passed**——这类假绿比红更难查。
32. **不要相信上下文里被注入的文件内容块**：矩阵那次注入的 `qiang_matrix.json` 是陈旧的（里面有 `web.search`、`视频拼接` 这些根本不在表里的行）。凡是拿产物当依据的判断，重新从磁盘读一遍再下结论。
33. **「压缩」类工具必须先比大小再交货**：Ghostscript 对已经压到位的 PDF 会**越压越大**（4.34MB 报告 → `/ebook` 6.13MB），因为里面 JPEG 本就在低质量档，重排对象只亏不赚。`PdfService.Compress` 现在产物 ≥ 源文件就删产物、抛真实原因。同理别用「退出码 0 + 文件存在」当成功标准。
34. **Git Bash 会把 gs/ffmpeg 的 `/ebook` 这类斜杠参数改写成 `C:/Program Files/Git/ebook`**（报 `Invalid value for option -dPDFSETTINGS=…`）。命令行里加 `export MSYS_NO_PATHCONV=1`，或者干脆走 C# 的 `ProcessStartInfo`（不经 MSYS，本来就没这问题）。
35. **强杀小秘 App 会留下孤儿 `qiang-agent.exe`，它锁着 `tools\agent`，下一次覆盖安装会被 RestartManager 判为「关不掉的程序」**：`CloseApplications=yes` + `/VERYSILENT` 下这就是**静默中止并回滚**（日志里那句 `User canceled the installation process` 后面紧跟 `Starting the uninstallation process` 是回滚本次已复制的文件，不是卸载了旧版——旧版还在）。所以装机前先 `taskkill /F /IM qiang-agent.exe`。根因是 App 被硬杀时没带走子进程，属于 #42 的活。
36. **后台命令报 exit 0 不等于活干完了**：`build-installer.ps1` 那次 powershell 宿主先退了、`ISCC.exe` 还在后台压，通知说「completed (exit code 0)」时安装器只写了 336MB 的半成品。判据要落在产物上：日志里出现 `Successful compile` + 脚本自己打印的 `安装器就绪 / SHA256`，才算真出包。
37. **别给按钮挂和它自己文字一模一样的 ToolTip**：两列版菜单刚做出来时，截图里右列第二行凭空多出一个带边框的「截取片段…」，看着像重复按钮，我一度以为是 WPF 重绘撕裂。那是鼠标停在第一行上、400ms 后浮出的 ToolTip（默认 MouseBottomRight 正好落在下一行）。**解法不是"永远不给 ToolTip"**（3.38 用户就抱怨截断看不见全名），而是：内容跟按钮文字一模一样的提示只在**真的截断了**才挂；不截断只挂"名字之外的信息"（成员清单、要点开填哪些项、完整路径）。
38. **后台跑 `build-installer.ps1` 时，最后一次改源码必须早于 publish**：脚本先 `dotnet publish`、再让 ISCC 压几分钟，中间改的代码根本不在 `.pack/publish` 里，装完还说"源码即装机版"是假话。判据是比时间戳：`stat -c '%y %n' src/... .pack/publish/QiangAssistant.exe`，publish 早于任何一处改动就重跑一次出包。
39. **Button 的 Content 一旦不是字符串，UIA Name 就变空**：3.38 把分类条改成 DockPanel（文字 + 右侧固定 `▸`）之后，`dump_menu_names.ps1` 里那两行名字直接没了，验收脚本按名字找按钮全找不到，读屏也念不出来。给 `AutomationProperties.SetName(chip, "…")` 补一份就恢复了。**改按钮内容的呈现结构后要重跑一次 UIA dump**，这是免费的回归探针。
40. **`SizeChanged` 触发时子元素的 `ActualWidth` 可能是 0**：在按钮的 SizeChanged 里读内部 TextBlock 的 ActualWidth 判"有没有截断"，会把每个按钮都判成截断。要么量按钮自己（`chip.ActualWidth - padding - border`），要么先挡 `<=0`。WPF 的 TextBlock 没有 `IsTextTrimmed`（那是 UWP/WinUI 的），只能自己用 `FormattedText` 量。
41. **PyMuPDF 1.28 的 Story 排版没有 `write_as_pdf`，也没有 `fitz.Writer`**（网上老例子都失效）。可用的是 `fitz.Story(html=<字符串>, user_css=…, em=11)` + `fitz.DocumentWriter(path)` + `story.write(writer, rectfn, positionfn)`；**`rectfn` 每被调一次就开一页**，返回 `(mediabox, where, fitz.Matrix(1,1))`；`html=` 直接传 epub 路径会把路径当正文排成 1 页；书签要先 `story.add_header_ids()`，`positionfn` 才拿得到 `heading`/`text`/`page_num`（`open_close==1` 是开标签），事后用 `set_toc` + `save(incremental=True, encryption=PDF_ENCRYPT_KEEP)` 补，不必重写 39MB；`fitz.TOOLS.mupdf_display_errors(False)` 必须关，epub 的 css 引用了没随书的字体时会刷几百行错误把真实输出淹掉。
42. **SkiaSharp 3.119 的 PDF 后端不做字体子集化**：两个汉字 → 12,459,768B 的 PDF（整份 `msyh.ttc`），`FromFile` 和 `MatchFamily` 一样，换 `simhei.ttf` 也要 5MB。**别用它生成中文文档**，除了体积还有把微软字体分发进用户成品的版权风险；`SKCanvas.DrawText` 是 5 参数重载 `(text, x, y, font, paint)`。
43. **`FileMenuLayout.Arrange` 里「组内 `< 2` 就拍平」和「散项 `< 80` 进更多功能」会联手吞行**：一行既不是常用、又被放进了单文件时只剩一项的组，就会掉进「更多功能」，用户只看到"我的转格式选项不见了"。**改 catalog 的 `group`/分数后要跑一遍 `FileMenuLayout.Arrange` 的真实结果**（`单张图片的菜单里没有藏起来的转PDF`、`epub菜单的转PDF是能点的那一行` 两个测试就是这么写的），只看 `GetActions` 的清单看不出差。
44. **`requires` 只能写"用户可能没装的外部引擎"，不能写随包自带、App 自己会拉起来的东西**：`EngineKind.PythonAgent` 让 epub 转 PDF 在开机头十几秒被灰显成「重启小秘助手即可」，而 health 接口是通的、重启也不解决任何事——agent 冷启动要 12 秒，探针那一刻如实说"没有"。单测拦不住这类问题：`CreateDefault()` 的探针是 null（null = 全部可用），只有装机版 + 真启动节奏才暴露。同理 `CreateEngineProbe` 里 `var agent = services.Agent` 是**建探针时**取的，改动 `_services.Agent` 的时机就会永久灰显。
45. **验收脚本会在 App 启动后固定 sleep 再读菜单**，等于专门撞冷启动窗口。凡是依赖进程内子系统的灰显判断，装机验收要**再等 30 秒重开一次菜单**对照，两次不一样就是竞态（本轮就是这么发现 PythonAgent 的）。
46. **录屏事件时钟的零点不能取「ffmpeg 报出第一帧」那一刻的原样**：x264 默认要把 rc-lookahead + 帧线程攒满才吐第一帧，`veryfast/1080p60` 实测报第一行 progress 时已经压了 29 帧，而 progress 默认 0.5 秒才打一行 —— 零点比母带第 0 帧晚 **1.046 秒**，于是"提前 0.40 秒"变成"提前 1.4 秒"（用户看到的正是这个）。解法是 `-tune zerolatency` + `-stats_period 0.02`（→ 0.060 秒），代价母带体积涨八成。**这两个是全局参数，必须排在 `-i` 之前**，写在后面 ffmpeg 会把输出文件名当输入去开（`Error opening input`）。
47. **给管道行打时间戳的那个线程不能正在 sleep**：`.pack` 那版实验脚本主线程先 `sleep` 再 `readline`，读到的是一堆积压行里最旧的一行，编出 3.67 秒的假延迟，差点据此去改编码器。接收 `-progress` 必须一条后台线程边到边打戳。
48. **`psnr` 的 `stats_file=` 不接受绝对路径**（盘符里的冒号被当成滤镜参数分隔符，报得还像语法错），给相对路径 + `cwd=`；统计行里的键是 `psnr_avg:`，两帧完全一致时它是 **`inf`** 而不是数字，断言和打印都要按"无穷好"分支处理。
49. **编码没结束就别 ffprobe 产物**：母带/成片的 `nb_frames` 在写完 moov 之前读出来是半成品，用它算时长会得出"成片比母带短"的假结论。等文件 size 稳定（`wait_final`）再探。
50. **母带的 `duration` 不是墙钟时间**：gdigrab 丢帧使母带准 VFR，容器里的 duration 是 `nb_frames ÷ 标称 fps`。任何"事件发生在视频第几秒"的换算都必须走自己钉的零点（坑 46/51），别拿时长反推。
51. **提前量只对"开启一个放大窗的那个动作"有意义**：zoom hold（3.33）会把相邻动作并成一个窗口，窗内第二个点击的 `start_offset` 天然是 -2.8 秒这种大数，拿它断言会一路红。验收脚本按窗打 `starts_window` 标记，只比开窗那一个。
52. **用"桌面上窗口数变没变"判红点有没有效果会被提示气泡骗**：开始/停止录屏各弹一条气泡，窗口数就变了。判据改成单调的「点红点没多出窗口」+「点上半部多出了窗口」。
53. **UIA 按名字全桌面搜会点到别人的按钮**：`关闭` 在 Edge 的标签页上就有，一次 `invoke 关闭` 差把关掉用户的网页。查找要收进目标窗口子树（`tools/uia.ps1` 加了 `-Within`）；同理**别按坐标点被挡住的窗口**——设置窗在微信后面时，点它"关闭按钮的坐标"实际点进了微信输入框（本轮真发生了一次，输入框是空的、`发送` 灰着，没发出去任何东西）。`InvokePattern` / `SelectionItemPattern` 不吃 z-order，页签用 `select`、按钮用 `invoke`，别用鼠标。
54. **`AutomationElement.Current.BoundingRectangle` 可能是 NaN 或 ∞**：`[int]$r.X` 当场抛异常，整份 UIA 导出白写。导表格前先判 `IsNaN/IsInfinity`。
55. **`tools/gui.ps1 click <x> <y> right` 的 `right` 会被位置参数绑进 `$x2`**（int 转换报错），要写 `-Mode right`。含中文的 ps1 依旧必须带 UTF-8 BOM（坑 2 复发一次）。
56. **App 主程序集叫 `QiangAssistant.dll`，不是 `QiangAssistant.App.dll`**：拿 `certutil -hashfile` 比装机版和 `.pack/publish` 时，路径不存在它只吐一行错误、`if ($a -eq $b)` 两边都是空串照样报"一致"——**假绿**。比对哈希用 python `hashlib`，并且先确认文件真的存在。
57. **滚轮不在录屏事件采样器眼里**：`InputEventSampler` 只轮询 `GetAsyncKeyState`（鼠标左/右键 + 文本键）和 `GetCursorPos`，滚轮消息它一条都读不到。所以"我一边滚网页一边录，结果一点缩放都没有"是**真话不是幻觉**——镜头压根没被滚轮触发。用户报"没效果"时先问清他当时做的是什么动作，别先去怀疑滤镜链。
58. **WPF `OpenFolderDialog` 的确认按钮在 UIA 里叫「保存」**（不是「打开」），而且它挂着的时候 `shotwin.ps1` 抓"进程最大的可见窗口"会抓到它——本轮就被一张 960x540 的对话框截图骗了一次，以为设置窗还开着。这种 `#32770` 原生对话框里用 UIA 找「取消」会 `MISSING`，无损退出是给它 `PostMessage WM_CLOSE`（等于按 X，不会选中任何目录）。
59. **离线复现录屏滤镜链时不能加 `-ss`**：链里的时间靠帧号 `on` 表达，`-ss` 之后 `n/on` 从 0 重新数，而 `perspective` 的门控 `enable` 用的是 `t`（它不跟着 `-ss` 平移），两者一错开，"带透视"和"去掉透视"两版渲染逐像素相同，看起来像滤镜根本没生效。正确做法是从头解码 + 链尾 `select='between(t\,a\,b)'` 取帧（`,` 在滤镜参数里要转义）。另外 `-vsync` 在 ffmpeg 7/8 已删，换 `-fps_mode passthrough`；随包 nightly 和 winget 版同为 `avcodec-63/avfilter-12`，离线验证可互换。
60. **`perspective` 的角点取在画面**之内**时不会留黑，但形变是整幅单应**：所以"有没有生效"不能靠看四角有没有黑边判断（永远没有），要么比"带/不带"两版的逐行像素差，要么量顶边相对底边的横向压缩。倾角 18px 那一版就是这么被误判成"链路坏了"的——它在，只是太小。**量顶边的横向压缩这条路后来也废了**：`crop=1920:…` 取前几行时，压上去的顶边 0-4 行整片被拉成白，量出来恒为 0。可靠的判据只有一个——把带/不带滤镜的同源帧取出来逐帧算 MAE（`tilt_curve.py`）。
61. **`perspective` 的角点表达式里有 `on`（帧号），配 `eval=frame` 就是逐帧的**——之前记的"既没有 `t` 也没有 `n`、只能整段开合"是错的：当时只试了 `t`，而 `n` 这个名字不存在（正确是 `on`）。误判的直接后果就是把 3D 做成了"窗内恒定、窗外平面"，每次推近头尾各硬跳一次峰值（1080p 下 86px），用户判为「像在抽搐」。修法见 3.42。
62. **yuv420p 下 `crop` 的高度不能是奇数**：`crop=1920:1:0:2` 直接 `Invalid too big or non positive size for width '1920' or height '0'`（1 行被凑成 0）。取样行要偶数，多取一行丢掉即可。
63. **`select` 数帧别用输出字节数推**：本轮据此得出"701/725 帧、select 坏了"的假结论，`showinfo` 一跑就证伪了（`between(n,692,724)` 正好 33 帧、首帧 pts_time 11.533）。数帧就用 `showinfo`，或者干脆别在中间加 `-frames:v 1` 逐帧起 ffmpeg——那也会让两版测量出现虚假不对称。
64. **逐帧单应要按屏幕坐标归一，顺序错了会量出"zoom 0.000"**：`findHomography` 吃的是像素、吐的也是像素，但要看"倍率/透视"必须先各向同性地除掉画面尺寸。唯一正确的写法是 `Hn = diag([1/W,1/W,1]) @ H @ diag([W,W,1])`，最后再 `Hn /= Hn[2,2]`。写成 `Hn[:2] /= W` 会把第三行一起毁掉（numpy 广播），量出来的倍率恒为 0；只除 `H[2,2]` 则 4K 和 1080p 不可比。对边长度比（顶/底、左/右）对平移缩放都免疫，是这条链上唯一干净的透视判据。
65. **别拿画面内容反推录屏的倍率**（`cursor.py` 那版）：用光标外接框面积当"尺度计"，在 2D（完全不缩放）的参考片上报出 15 倍——光标本身会被系统重绘成固定像素，跟画面缩放毫无关系，判据根本不成立。要么渲一版同参数的静态合成图样（`geom3.py` 用自造方块+网格），要么渲"双胞胎"（同一条链摘掉 perspective 再渲一遍）做逐帧差，别在真实录屏内容上找几何不变量。
66. **判据脚本的语法必须跟着生成器一起改，否则它自己造出台阶**：`tilt-smoothness.py` 只认 `A*ease`、`A*(1+cos)/2`、常数三种写法，漏了"两端都不为 0"的 `A+D*ease` / `A-D*ease`，整段被读成 0，于是报出根本不存在的 86px 硬跳——差点把对的实现改坏。同理，`rec-accept.py --single` 里那两条按 2D 写的断言（日志含 `2D`、滤镜无 `perspective`）在 3D 档永远红，已经改成按日志里的档位分岔；看到"未通过"先分清是产品没做到还是判据写窄了。
67. **`.NET` 读 ffmpeg 的 stderr 必须显式 `StandardErrorEncoding = Encoding.UTF8`**：ffmpeg 重定向到管道时吐 UTF-8，而 .NET 按系统 ANSI(936) 解，中文设备名"麦克风"被解成"妤癸箑"，再传回给 dshow 就成了对不上的设备名，报错还写成 `Error opening input files: I/O error`（3.46）。**这类"设备名变乱码"的第一反应总是设备不存在，其实是我们自己把名字读坏了**；判据：手敲同一条命令是好的（不经 .NET 解码）就基本能确诊。枚举类子进程一律走这条路，别只给 `RunAsync` 设。
68. **Win11 24H2 上 `SHELLDLL_DefView` 就是画壁纸的那一层**：`SW_HIDE` 它 → 桌面全黑。只画图标的是它下面那个 `SysListView32 "FolderView"` 子窗，藏它才是"只剩壁纸"。`Shell_TrayWnd` 用 `SW_HIDE` 是真有效的；给 DefView/Progman 发 `WM_COMMAND 0x727`（资源管理器的"显示桌面图标"开关）在这版 shell 上什么都不做。**另一半教训**：我一度得出"藏任务栏没用"，因为截图是在 `Restore()` 之后截的——**验证临时状态必须把"改"和"看"放进同一个进程**。
69. **`-loop 1` 的图片输入是无限流，合成必须有时长收口**：背景边框成片第一次跑，一段 3 秒的窗口录制合出了 128MB 还在长的文件。凡是命令里有 `-loop 1`，先 `GetDuration` 探到母带时长再挂 `-t`/`-shortest`，探不到就跳过这份产物并 warn——**少出一份产物远好于写满磁盘**。
70. **`SetCursorPos` 是异步的**：紧接着 `mouse_event(MOUSEEVENTF_LEFTDOWN)` 会落在**上一个**光标位置。本轮拖框探针因此拖出 390×325（要的是 600×500），看起来像坐标换算错了，其实是按下早了一步。解法：轮询 `GetCursorPos` 直到等于目标（最多 20 次）再按。
71. **gdigrab 自己的选项（`-draw_mouse` 等）必须排在 `-i desktop` 之前**：挂在 `-i` 后面时它落进"下一个输入"的上下文——只有一个输入时静默失效（画面仍有光标，因为 gdigrab 本来就默认画光标，于是这个 bug 藏了很久），加了麦克风之后它被塞给 dshow，直接 `Option draw_mouse not found`、整个录制起不来。**"看起来正常"的参数丢了第二个输入才炸，是最难查的一类顺序错**。
72. **`perspective` 的默认 `sense=source` 不是"转卡片"，是"把内容推出画面"**：source 语义把源的四个角映射到一个**内接**梯形——轮廓固定、内容往里收/被推出去，点边角时内容直接出画（3.47）。要"卡片本身旋转、梯形外全透明"必须写 `sense=destination`。**另一半更值钱**：透视/缩放**绝不能挂在"已经贴上背景的合成图"上**，否则静态壁纸陪着卡片一起缩一起转，观感立刻掉一档；正确分层是「背景静态 → 卡片层做透视 → 镜头 crop → 最后 overlay 背景」。判据是抽帧看壁纸的纹理在推进过程中有没有位移。
73. **`unsharp` 是这条链上唯一吃不掉 alpha 的滤镜**：`perspective`/`tmix`/`scale:eval=frame`/`crop`/`pad`/`alphamerge`/`overlay` 都保 `yuva420p`，只有 `unsharp` 会把输入降成 `yuv420p`，于是卡片透明的四角变成黑块。锐化（以及任何会丢 alpha 的滤镜）**必须排在最终 `overlay` 之后**、直接输出 `[vout]`。有单测锁这条顺序。
74. **跨进程按名字的 UIA Invoke 既不可靠也没礼貌**：`tools/uia.ps1 invoke 窗口 -ProcId <别人的 pid>` 回报 "invoked"，重转储树却一点没变（连模式都没切）；而同一轮转储里**用户自己的微信窗口行变了**——按名字在整个桌面上匹配，很可能命中了别人家的窗。**对别的进程只做只读的 dump/截图，不要 invoke**；要看它的交互就请用户现场演示或查文档（3.47）。
75. **带边框成片时，相机 `crop` 的取景框要夹在卡片矩形里，不是画布里**：卡片只占画布 84%×87%，而 `viewport = frame/zoom`、`x = c - viewport/2` 是在画布上夹的，zoom>1 推到边角时取景窗会走到卡片外面，画面里出现大块空背景（内容"出画"）。给 `BuildCameraFilter` 传 `ViewportRange(卡片 X, Y, 内容 W, H)`，让取景窗最多贴到卡片自己的边。**默认参数（`span<=0` 退化成整帧）必须保持老路径字节级不变**，否则全屏/区域录制会被这个修复连带改了行为。
76. **`perspective` 的角点基准必须等于它所在那一帧的尺寸，判据是"零倾角时必须字面恒等"**：滤镜的 8 个角值是**相对被处理的那一帧**的。把 1678×1016 的跨度写在 1920×1080 的流上，倾角为 0 时仍是一张恒定的 87%×94% 左上角锚定压缩图——`enable` 一开立刻缩、一关立刻弹（用户观感：「返回全屏时也有点抽搐」「斜角部分抽拉的变形」，而且压缩以左上为原点让卡片相对静态壁纸整体偏移，就是「跟背景的配合不好」）。**改滤镜挂在谁身上，就必须同时改它的跨度参数**：透视现在跑在卡片层（`overlay=Pad:Pad` 之后、`pad=` 回画布之前），跨度是 `CardW/CardH`，倾角像素还要乘 `layout.Scale`。写单测锁这条：平的关键帧 → `Assert.Equal("", BuildTiltFilter(...))`（全 0 段会被 `Add()` 丢掉，所以是空串，别断言 `Contains("perspective")`）；有倍率的关键帧 → 含 `{CardW}-`、**不含画布宽那串数字**。
77. **"更激进"不等于"更好"：用户报退步时先怀疑实现，不要接着调参**：3.47 那轮我把三个修复当成"还能更狠"，顺手把卡片撑到画幅 97%（`marginRatio` 0.03）并让透视挂满幅，评分从 7 掉到 5——三个症状全变严重，而壁纸被挤成边角一小条、虚化层次完全看不见（「这个背景也不好看，好像还不如上一个版本的好看」）。**窗口录制的观感来自"桌面上一张浮着的卡"，7% 的边是内容而不是浪费**；`marginRatio` 回到 0.07（1322×800 → 1534×928 @ (193,76)）。下次用户说"更 X 了但也更 Y 了"，Y 是副作用时，先把 Y 的**几何/坐标级根因**找出来（这里就是坑 76），再谈幅度。
78. **编码器 A/B 必须"一次采集、同时多路编码"，两种省力测法都量不出差别**（3.49）：① **拿已压过的母带再压一遍比 crf**（crf20 母带 → 分别 crf20/crf16）得到 54.77 vs 54.83dB——细节在第一次生成时就毁了，第二代编码只看到同一堆残骸；② **分三次独立录屏再两两比 PSNR** 得到 48.36 vs 20.74——屏幕内容本身在变，两段时间轴根本没对齐，量到的是"内容不同"不是"编码不同"。正确做法：一条 `-f gdigrab` 输入喂给一个 ffmpeg 进程，同时输出 `ffv1`(无损参考) + 各档 `crf`，再用 `-lavfi psnr` 拿每一档对参考。PSNR 绝对值别当画质分看，只看同一条参考下的差值（这里 +1.16dB 换 +13% 体积）。
79. **改设置页文案前先确认代码怎么读控件**：`SettingsWindow.xaml.cs` 全程按 `x:Name` + `ComboBoxItem.Tag` 读写（`SelectTag()`、`(SelectedItem as ComboBoxItem)?.Tag`），**从不匹配 `Content`**——所以选项文字随便改，`Tag` 一个都不能动。反过来说，把解释塞进 `Content` 里（「60 帧（推荐：运镜看着才顺，本机实测能采满）」）除了让人看不懂没有任何作用：**下拉项只有一行能看见，被选中的那句解释恰恰是最不该长的地方**。解释归 `Hint`，标题归 `Field`。
80. **"别的软件更清楚"是规格差，不是滤镜差——先量对照物的文件本身**（3.50）：对照物 FocuSee 在这台 **1920×1080@100%** 的机器上录出来的文件是 **3840×2160**（`ffprobe` 一眼看穿，文件名还带着显示器型号 `VG249QE5A`）。**规格差是真的，但"差在哪一维"必须再量一层**：我第一版据此写下"4:2:0 的 4K = 1080p 的 4:4:4 色度密度，这一层后期造不回来，所以要做 4K 采集"，把分辨率当成了病因；真量下来（见坑 83 的那张表）病因是**色度采样密度**，而 4K 只是买色度的一种**贵法**——1080p 换 `yuv444p` 买得更便宜还更多（放大档 avg 49.91 → 54.19dB，而 4K/4:2:0 只有 52.41，且它亮度反而掉 2dB）。同一批测量也否掉三条想当然：它的**静止档导出对自己原始录制 PSNR 40~51dB**（没做增强，别去加全局锐化）、它的**放大档按同表观字号目视比我们还软**（别去抄它的锐化）、我们卡片 1.16 倍放大只值 4% 锐度（别为它改观感）。**主观印象不能当规格；规格也不能直接当病因——从"对方文件是 4K"到"所以我要录 4K"之间还差一次分平面测量。**
83. **A/B 里的 `crop` 宽高必须是偶数，否则 yuv420p 会悄悄改掉缩放比例，量出 25dB 的假病因**（3.50）：我拿文字块做放大判据时写了 `crop=1200:675`（**奇数高**），结果现状 1080p/4:2:0 路对无损放大参考只剩 **y 28.2dB**，而 4K 路和 4:4:4 路都是 52dB——看起来像"4:2:0 母带被放大摧毁了亮度"，还差点让我把结论写成"crf 提到 8 也没用（两档都是 28.16dB）⇒ 亮度不是码率问题"。真相是 4:2:0 的色度平面高度 = 675/2 不是整数，ffmpeg 把裁剪尺寸调整后，`scale=1920:1080` 的实际纵向比例从 1.6 变成 1.6024，对参考产生**逐行递增的位移**（底部偏 1.6px），高对比文字上位移就是 PSNR 崩塌（同坑 78 那个 13.32dB 的假数字）。改成 `crop=1200:670,scale=1920:1072` 后现状路立刻回到 y 56.3dB，结论完全反转。**判据：一次几何实验里，如果某个变量（分辨率/像素格式）"改善"了 20dB 以上，先怀疑参考与两路的采样网格是否严格同倍率，再怀疑被测对象。**
84. **"某参数没差别"要在正确的量纲上说"没差别"**（3.50）：母带 crf12 → crf8 在放大档的 **u/v 上 0.04dB 都没动**（46.56/47.30 → 46.60/47.36），这条"加码率无用"的结论是真的；但同一批数据里它的 **y 从 56.34 涨到 58.34**——所以正确说法是"色度密度这一维码率买不到"，不是"码率没用"。上一轮我据此把 crf 从 16 推到 12 是对的，别被这条结论反向说服。**分层报数（y/u/v 分开）比只报 avg 更能防止这种过度推广。**
85. **对手文件写着 4K 不等于它有 4K 的细节——量一个"已知物理尺寸的 UI 元素占画面的比例"就能证伪**（3.51）：FocuSee 在 1920×1080@100% 的机器上录出 3840×2160，我第一反应是"它拿到了我们没有的细节"。其实只要从它那一帧和我们的一帧里各裁**同样相对位置、同样相对大小**的一块（右下角 23.4%×9.3%，都含任务栏时钟），比较同一个系统 UI 元素的像素高度：**正好大 2 倍 ⇒ 桌面按 1080p 渲染、帧按 4K 存储，中间 2 倍是它自己插值的**；若它真把显示模式切到 4K，时钟只会占画面的 1/4 高、字会明显更小。这条判据 30 秒、不用问厂商、不用装任何东西，而且直接决定了后面该往哪投钱（结果：它的"4K"没有真实细节；真正买到的是色度密度。**落地时选的是 4K 导出而不是 `yuv444p` 母带**——3.52 量下来同样把色度保留率拉到 97%/95%，而终片仍是 High/yuv444→420p 之外的标准 4:2:0，任何播放器都吃；`yuv444p` 母带那一版 PSNR 数字更好看，但要赌用户的播放链，那条路留在 #115 没批）。**反面教训：我上一轮据此写下的"4K 是唯一大杠杆"被自己下一轮的测量推翻，浪费了一整轮——从"对方规格更高"跳到"所以我要照抄这个规格"之间，必须先证明那个规格是真的。**
86. **"放大再平均回去"在源本身没有多余细节时是纯亏**（3.51）：想着"离线渲染时先 2 倍放大、最后 `area` 缩回 1080p，就能像 FocuSee 那样靠降采样把编码噪声平均掉"，实测放大档 **47.16dB vs 现状 49.91dB**（亮度 53.0 → 47.4）。因为 `lanczos 放大 → area 缩小` 不是恒等变换，它先抹掉高频再平均，抹掉的正是唯一的收益来源。**只有当放大前真的存在超出目标分辨率的信息时（真 4K 源、或矢量重绘），超采样才划算。**
87. **对照物的规格要归因到具体的那一步：它的 4K 在导出端，不在采集端——抄错了端就白付实时代价**（3.51）：我连着两轮把 FocuSee 的"4K"当成**采集**规格（3.50 写"唯一大杠杆 = 4K 采集"，本轮开头又据此否掉 4:4:4），直到翻它项目目录里的 `recording/display-0.mp4` 才发现它母带是 **1280×820 / 4:2:0 / 0.9Mbps**，比我们还糙，4K 完全是离线导出时 `fit-inside` 放大出来的。**后果差别很大**：采集端 4K = 实时编码余量、母带体积、gdigrab 全链 4 倍像素；导出端 4K = 只花离线渲染时间，终片仍是 Main/4:2:0，播放器零风险。**取证顺序应该是：先找它的中间产物/项目目录（母带、光标通道、metadata.json、日志），再看安装目录的二进制符号（`strings` 扫 `lumaSharpen`/`SWS_LANCZOS` 这种内核名），最后才看它的成片规格**——只看成片会必然把"导出端的处理"误读成"采集端的能力"。
88. **随包这版 ffmpeg 对「crop 比输入帧宽」直接段错误退出（139），不给任何错误信息**（3.52）：手拼一条全屏 4K 链时 `scale` 到 3072 宽却 `crop=3840`，进程回来的是 exit 139 而不是"Invalid argument"——看起来像崩溃、像二进制坏了，容易误判成产品问题。**这不是我们代码里的路径**（真实管线里 crop 永远 ≤ scale 出来的那一帧），但意味着任何一次性探针脚本都要先核对"裁剪矩形在缩放后的尺寸之内"，否则一次 139 会把整轮实验的节奏带偏。**判据：ffmpeg 非零退出里没有 stderr 文字时，先怀疑自己的滤镜几何，别怀疑引擎。**
89. **画布翻倍不是改一个数字：五个跟着比例走的量必须同时翻倍，否则构图变了而 PSNR 看不出来**（3.52）：`FrameLayout.Fit` 里 `renderScale` 一改，`MaxUpscale`(1.6)、`Pad` 上限(88)、`WindowFrameComposer.CornerRadiusPx` 的收边(5/26)、边框描线(2px)、非蒙太奇那一路的 `TiltPx` 全都要乘同一倍率——它们是"像素"单位而设置给的是百分比/相对量，不翻倍的后果是小窗只占画面一半、圆角看起来变小、倾角减半，**而分平面 PSNR 对这种整体几何变化反而不敏感**（两路都比自己那一路的参考）。另有一条相反方向的坑：**`ZoomOptions.FromSettings` 必须继续吃母带宽度**，它的 `cap = width >= 3200 ? 3.0 : …` 是按真实屏幕分辨率定的档，喂 4K 宽度会把最大变焦悄悄抬到 3.0。**定规矩：加"渲染倍率"这类参数时，把命令里每一个像素常量列成清单逐个判定该不该翻，再让单测断言两版的比例一致（`RecordPlanTests` 那四条 4K 用例断的就是这个，不是断画质）。**——但这份清单本身漏了一个：锐化核。见坑 90。**
90. **"对同一条链的无损渲染算 PSNR"会奖励模糊、惩罚锐化，不能当"看着更清楚"的判据**（3.53）：3.52 我用它量出 4K 档比 1080 档好 6dB，据此写下"缩回后不软，反而略实"，第二天拿真文件在显示尺寸上量平均梯度，结论直接反过来——4K 档亮度 **14.29 < 什么都不做的无损放大 15.35 < 1080 档 15.83**（锐化核 `5:5` 没随画布翻倍，被 2:1 降采样平均掉了），而色度确实从 0.167 涨到 0.281。同一批数据里 PSNR 给 4K 档的 y 还更高（40.37 vs 40.26）、u/v 更低（45.7 vs 47.0）：PSNR 是逐像素大尺度偏差，**锐化的过冲和真细节都会被它记成误差，模糊反而最"像"参考**。**判据：画质问题按"显示尺寸上的分平面梯度能量"排序，再用 PSNR 单独看编码失真；两个指标打架时信梯度那个，因为它才是眼睛看的量。**顺带一条：**"必须一起翻的量"这种清单要包括所有像素单位的常量**——`MaxUpscale`/`Pad`/圆角/笔宽都翻了，写死在 `BuildSharpenFilter` 里的 `unsharp=5:5` 漏了，而它恰好是唯一一个"翻错了会直接影响观感好坏"的。
81. **`psnr`/`ssim` 会先把两路转成 yuv420 再比——量色度格式差异时必须先 `format=gbrp`**（3.50）：直接 `-lavfi psnr` 比 `yuv420p` 与 `yuv444p` 两路编码，得到的 54.92 vs 50.84dB 把 4:4:4 的优势吃掉一大半（比较本身就在 4:2:0 域做）。正确写法：`[0:v]format=gbrp[a];[1:v]format=gbrp[b];[a][b]psnr=stats_file=-`，读 `psnr_r` / `psnr_b`（gbrp 三平面 = G,B,R），色度损失才会显形。同理，`-lavfi "psnr,ssim"` 串在一条链里会**静默什么都不输出**，两个滤镜分开跑。**补一条 3.52 踩到的**：想按 y/u/v 三个平面报数就用 `format=yuv444p`（ffmpeg 打印顺序固定是 `PSNR y:.. u:.. v:.. average:..`，`average` 在最后，正则按"average 在前"写会一条都匹配不上）；`gbrp` 报的是 r/g/b，别混用两套标签。
82. **一次采集多路编码时，`-t` 要挂在输入前面**：`-f gdigrab -i desktop … -t 6` 里的 `-t` 只约束它前面那一个输出，其余几路会把整段屏幕一直编下去（本机实测：五路输出跑到 151MB 还在长，只能 kill 进程）。做"一输入多输出"的实验就写成 `-f gdigrab -framerate 60 -t 6 -i desktop`。
91. **任何外部进程都要假定它可能在 stdin 上问话——不接管并关掉，用户看到的就是"转圈到超时"**（3.60）：`ExtractWith7z` 的 `psi` 以前不设 `RedirectStandardInput`，于是带密码的 rar 让 `7z.exe` 停在"Enter password"上**永远不退出**；`ExitOrKill(ct, 1800)` 会把这次交互变成**半小时的假「解压中」**。下载站的 rar 绝大多数带密码，这不是边角。修法是 `RedirectStandardInput = true` + 启动后立刻 `p.StandardInput.Close()`（发 EOF，让引擎按密码错误马上退出，实测 25 分钟 → 25 毫秒）。**这条的通用形式：加任何引擎调用时，先问"它有没有可能向我要输入"（7z 的密码、ffmpeg 的 overwrite 确认、gs 的报错交互），一律接管 stdin 并关闭，或者显式给 `-y`；然后必须用"最坏输入"（加密包、截断包、改名包）跑一次，而不是只用干净样本跑一次。**

92. **截图式验收的三个"假阴性"来源，每一个都会让你以为功能没做**（3.62）：① **DIB 位深**——GDI 抓屏用 24 位时行要补齐到 4 字节，80px 宽的窗会整幅斜切成条纹，看起来像渲染坏了；必须 32 位 + `BGRX` 解包，`BitBlt` 还要带 `CAPTUREBLT` 才截得到分层窗（`PrintWindow` 对 WPF 分层窗直接回纯黑）。② **采样点太稀**——一次性动作（失败抖动 0.42 秒）用"每帧起一个 PowerShell"采（约 0.5 秒一跳）永远拍不到，必须 ctypes 直连 GDI（约 0.09 秒）。③ **窗口还没停稳就开截**——进程刚起来那一拍小球窗还在 XAML 默认位（本机是 (26,26)/(52,52) 这种），`RestorePosition` 之后才挪到屏幕边上；截到空桌面的差分恒为 0，输出长得和"这个状态根本不动"一模一样。**判据：差分恒为 0 时先怀疑截错了地方，再怀疑没动画。**要求连续两次采样拿到同一个矩形才开工。
93. **"闪一下"要有平台期，尖峰在屏幕上等于没闪**（3.62）：失败态的红环原来写成关键帧尖峰 `(0,1)(0.16,0.12)(0.32,1)`，数学上明暗了两轮，逐帧截图验下来根本撞不上亮的时刻，用户看到的就是"点了没反应"。改成每段 ≥0.2 秒的平台 `(0,1)(0.2,1)(0.32,0.12)(0.46,1)(0.66,1)(1.25,0)` 才读得出"闪两下"。**通用形式：任何用关键帧写的"闪烁/提示"，最短亮态要长于人眼可采样的一帧序列密度，且必须用逐帧截图验收，不能只看代码里的曲线。**
94. **呼吸类循环动效：光有缩放读不出来，得配一个同周期的位移**（3.62）：Listening 先只写 3.2% 的 `ScaleTransform` 呼吸（幅度已被 80 DIP 窗口封顶，再大轨道环两端会被切掉），截图对比和 Idle 几乎无差别；加一个同周期 2 DIP 的**只向上**平移（果体下缘本来就贴着 y≈78，往下会切底）才立刻读得出"它在动"。**小尺寸元素上，位移比缩放更值钱。**
95. **透明分层窗上"越界了多少"只能量相邻帧差，不能量绝对亮度**（3.64）：星环缺角的判据先按"珠子压到窗边那 8 列有多亮"写，跑出来左带 610/640 饱和——小球是 `AllowsTransparency` 的分层窗，果子占不到的像素透的是**桌面**，而本机小球左边正好压着一个白窗口，珠子再亮也加不上去。改成"同一条带内相邻帧的亮度变化"（桌面和美术图两帧之间都不动，差的正是那颗跑过去的珠子），一次就分开了 66px 与 23px。**通用形式：判据里凡是混进了"背景"这一项的量，先问背景会不会自己动；会动就用差分，被饱和就用相对量。**
96. **给一组错相位的元素写"灭窗口"，窗口长度必须盖住最大相位差，否则尾元素照样越界**（3.64）：三颗珠子 `BeginTime` 0 / 0.07 / 0.14，只给头珠写了 ±0.24 秒的淡出，量下来右尖还剩 37px 亮——尾珠比头珠晚 0.14 秒到尖，正好落在灭窗口**外面**。修法是把相位收到 0 / 0.06 / 0.12 让三段越界整体落进同一个窗口，而不是把窗口拉长（拉长会连正常弧段一起灭掉）。**凡是"多个元素沿同一路径错相跑 + 按时间做的可见性开关"，先算最大相位差再定窗口宽度。**
97. **验"随机触发的动效"要数特效窗的 HWND，不要数像素差分**（3.64）：`meteor-accept.py` 第一版沿用礼花那套环带差分，50 秒报 3 个事件、间隔 12~17 秒，看着完全绿——点开峰值帧才发现小球左边的信息流窗口**自己在动**（点赞数在跳），事件里混着假阳性。特效层是一个尺寸固定的独立分层窗、**只在放的那 0.8 秒存在**，于是 `EnumWindows` + `GetWindowThreadProcessId` 按 pid 扫 220×220 的窗，出现/消失时刻精确到 20ms，判据从"桌面上好像有什么在动"变成"它自己那一层真的开过一次"。**同时：验随机时钟本身不能走 `QIANG_DEMO_STATE` 后门**——要验的触发条件恰恰是"在 Idle 且没有一次性动效在放"，后门打状态会把前提破坏掉。
98. **白底上的白色特效等于没画：给发光体补一圈**与背景对比**的暖橙辉光，而不是把主体调暗**（3.64）：流星第一版尾巴是"头白→尾淡金"的渐变，划过小球左边那个白色窗口时截图上**只剩一个头点亮**，用户视角就是"没效果"。补 `DropShadowEffect{BlurRadius=7, ShadowDepth=0, Opacity=0.8, #FFA726}` 之后白底和深色壁纸上都能读出一道拖痕。阴影是按 alpha 生成的，尾巴淡到 0 时它跟着淡，所以不会在尾巴末端留一圈脏边——**这类"给特效加对比"的需求优先加外发光，别去动主体渐变本身**（调暗主体只会让深色背景上看不见）。
99. **`tools/reinstall.ps1` 会在打包失败之后照样装一个旧安装器**（3.66，本轮最贵的一脚空）：`build-installer.ps1` 编译报错（CS0111）退出码非 0，链式跑下去的 `reinstall.ps1` 仍旧把 `.pack/out` 里**上一轮**留下的 Setup.exe 静默装上，还回一句 `installer exit=0`。于是"改了代码 → 装机验收 → 行为没变"整条链都在跑旧包，人会开始怀疑自己的代码。**拼这条链必须先判打包退出码**；装完再核对 Setup.exe 的体积/时间戳，并 `sha256sum .pack/publish/QiangAssistant.dll` 与 `~/AppData/Local/Programs/QiangAssistant/QiangAssistant.dll` **逐字节对齐**，才算装上了本轮那版。
100. **验收脚本不能把「本进程最小的可见窗」当悬浮球**（3.66）：`tools/ball.ps1` 就是这个启发式，而 App 在录制打开前会先冒一颗 91×45 的「开始录屏…」进度气泡——比 80×80 的小球还小。右键于是点在了气泡上，菜单根本不弹，`stop_recording()` 三次拿不到「停止录屏」，整趟验收报 `停不下来`，看着像产品坏了。**根因是产品的 UI 顶掉了尺子的输入源**，这类失败的排查方式是当场枚举本进程所有可见窗（`.pack/card-corner/probe-stop.py`）并把脚本认定的小球一起打印出来，而不是猜产品。修法：按标题精确找（`小秘助手`，其它窗都带「 · xxx」后缀），找不到就 `raise`，**绝不退回启发式**。
101. **`Hide()` 一个共用的气泡窗会顺手关掉没人回答的确认框**（3.66）：确认气泡和信息气泡是**同一个 `BubbleWindow`**，所以任何"清理气泡"的路径（录制开始、抑制新弹出）都必须先判 `_ball.LastState != BallState.WaitingConfirm`——一 `Hide` 就把待确认的任务变没了，用户点不到"同意"，任务僵死。同类教训：隐藏式清理要认**状态**而不是认"这是不是一颗气泡"。
102. **只喂路由的"消解"等于没修，而且比没修更坏**（3.67）：`TaskExecutor` 里那段指代消解把最近文件写进 `filesForRouter`，看着"修过了"——工具确实选对了（日志 `路由(LLM): file.video.trim`），但 `ExecuteIntentAsync` 建 `ToolRequest` 用的是外面传进来的 `files`，那个变量从头到尾没被读过第二次。于是用户看到的是"选对了工具再告诉我它干不了"，比直接选错更难解释。**通用形式：加一个中间产物（候选、上下文、缓存）之后，必须顺着读到它的最后一处为止走一遍——只在"决策"处生效的补丁，执行处照样坏。**
103. **零目标时报「目标类型不匹配」是把用户支使去换文件**（3.67）：`CanExecute` 里"有没有目标"和"目标是什么类型"是两个问题，旧文案只报了后者。history 里那条 `result=目标类型不匹配`（target 字段是**空串**）在日志上留了整整一小时的假线索。**凡是"门"有多层的报错路径，文案要说清卡在第几层**：这里用 `request.Targets.Count == 0` 分流成「得先知道处理哪个文件…」，并让 `Record(...)` 写同一个原因，别只改气泡不改留档。
104. **共享的解析逻辑要放在能被单测够到的项目里**（3.67）：测试工程只引用 Core/Tools/Windows，**不引用 App**；写在 `TaskExecutor` 里的规则（指代正则、类别猜测）永远只能靠 GUI 验收脚本碰。`ResolveReferred/GuessCategory/LatestMatching` 挪进 `Core/Recent/RecentContextStore.cs` 之后，13 条口语说法（第2个/那段音频/这张图片/给它…）一次跑绿。**App 层只留"在哪一步调用"，"怎么判断"下沉到 Core。**
105. **验收脚本自己会引入时序与素材两类假失败**（3.67）：① 打开指令面板要在按住阈值（`max(200, VoiceHoldMs)`）内松手，把按下压在 60ms 上随时会翻成"真去听写"，误触还会往用户当前窗口打输入法热键——跑之前把 `settings.json` 的 `voiceHoldMs` 临时调大、`finally` 里**原样写回原文**，比让脚本赌时序稳；② 素材长度要够：LLM 把「前10秒」解析成 `startSec=10` 是抖动的（同句话两次给 0、两次给 10），5.1s 的素材直接报"开始时间超出时长"，看着像修复无效。挑 ≥40s 的源片，判据只认"多出来的那个文件"。另：`uia.ps1` 新加的 `settext` 走 ValuePattern + `-TextFile`（中文绝不过命令行），指令面板的输入框**没有 Name/AutomationId**，只能按 `-Control edit` 认领。
106. **"用户已经把手上的文件交给我了"不能靠指代词判断**（3.68）：3.67 用 `ReferredHint`（它/这个/刚才…）当认领的开关，逻辑上等价于"只有明确说'那个'我才认"，可用户拖完文件只会顺口说动作——「截取前10秒」一个字都不沾，于是路由对了、执行回「得先知道处理哪个文件」，而他刚把那个文件的**名字印在了菜单上**。通用形式：**判据要落在"世界状态"上（最近登记过、类别与工具声明对得上、文件现在还在盘上），落在"话术"上的认领规则一定会被新的说法绕过**。话术只配当补充线索（`ResolveReferred` 保留为兜底），主判据是 `CategoriesFor(toolId)`。同类前科：坑 102。
107. **改日志 token 前先 grep 谁在断言它**（3.68）：把 `指代消解·执行` 改名成 `补位·执行` 之前，`tools/voice-anaphora-accept.py` 正拿前者当"认领成功"的判据；判据一改就变成"修复无效"的假失败。正确顺序是：grep token → 脚本改成两个词都认（这一趟两条路都真跑过，日志里也确实两种都出现了）→ 再改代码。
108. **用户人在桌面前，验收就不许动鼠标**（3.68）：跑 GUI 判据前用 `ctypes` 枚举前台窗口，这次撞上 `League of Legends (TM) Client`（pid 12724），任何按小球/坐标点击都会打在他的游戏上。修法不是"等他不在"，是**给产品留一个无头入口**：`QIANG_DEMO_TEXT=<一句话>` 直接走 `RunTextCommandAsync(text)`，与语音那条路同一个函数、同样零目标，还顺带把"拖入菜单还开着"的现场用 `QIANG_DEMO_MENU` 复现出来——**比点鼠标更贴事故现场**。桌面宠物类 App 的 GUI 验收优先考虑这个模式（见项目记忆 `qiang-gui-acceptance.md`）。
109. **"查谁占着端口"的脚本必须只读**（3.69）：`.pack/freeport.ps1` 是"查到就 Stop-Process"写的，第一次用它收掉调试 python agent 是对的，**第二次当状态查询再跑一遍，就把装机版自己拉起来的 `tools\agent\qiang-agent.exe` 当成调试服务杀了**——现象是端口突然 17777 free、`qiang-agent not running`，看着像产品拉不起来。恢复只需重启 App（`StartAgentIfNeeded` 会重新拉起）。通用形式：**探测与处置分成两个脚本**，探测脚本里不许出现 Stop-Process/Remove Item；处置脚本用完就删，别留在 `.pack\` 里当"顺手可用的小工具"。
110. **新写的测试要跑全量才算绿**（3.69）：我把 `规则读出参数时不再问大模型_…` 用 `[Fact] public void 从10秒到30秒()` 当锚点插进去，结果它落进了同一文件里的 **`VideoEditRouterTests`** 类；`dotnet test --filter FullyQualifiedName~TaskRouterTests` 62 条全过时**这条新测试根本没被执行**。全量跑才暴露一句 `从 10 秒到 30 秒` 缺"截取"触发词、规则层压根不路由到 trim（那是路由的正常脾气，不是判据写错）。按类名/文件名 filter 只是加速手段，**加完测试的最后一遍必须不过滤**。

---

## 5. 功能清单对照（原始需求）

已实现：悬浮球（拖动/吸边/记忆/叶/语音区/右键菜单）、文件拖放菜单、全部文件 Tool（37 个注册）、Target Picker 四层识别、Windows UIA 控制、Task Router（规则+LLM 双路+参数归一化）、安全确认、日志打码、AI 浏览器（Playwright DOM 优先）、图片/视频下载、RapidOCR 本地识别、录屏（开始录屏先弹取景向导：全屏/窗口点选/自定义区域拖框，可勾收麦克风+隐藏桌面图标/任务栏；60 帧 + 动态缩放，帧率/倍率/2D-3D/提前量/动态模糊五项在设置「录屏」页，窗口录制另出带背景边框的成片、边框样式四选一）、语音（微信输入法按住式/Win+H）、顺序操作（OCR-first+视觉兜底+确定性播放流程）、无损图片压缩、设置（9 页）、任务历史、DPAPI 密钥、单实例、桌面快捷方式。

P2 已到接口/实验级：视觉 Agent 的 UI-TARS 接入（配置即用）、微信/QQ 能力框架（ MessagingAgent 预留、不自动发送）。未做（规格明确不做）：DRM 破解、浏览器注入、支付自动确认、账号系统、移动端。

## 6. 验收测试结果（历史）

18 项 MVP 验收：16 项 GUI/CLI 实测 PASS；2 项（GUI 拖文件、网易云最终播放确认）因共享桌面干扰转为用户手测——链路代码均已就绪。明细在 README.md 第八节。

### 2026-09-27 凌晨这一轮（08:00 验收用，一眼看结论）

装机版 = `.pack\out\QiangAssistant-Setup-0.9.0.exe`，422MB，SHA256 `552292E1F96B57CB784286539B0C3CFAEC8F27064B2E51E7A3DD27437E75924A`（2026-09-27 10:32 那次，带两列版拖入菜单；上一份 `16028A73…9EAA60` 只有 3.35 的内容）。单测 621 全绿。

| 项 | 结论 | 证据 |
|---|---|---|
| 拖入菜单分组（用户：「选项过于多」） | ✅ 装机版实测 | 图片 18 动作 → 4 条 + 更多功能；视频 18 → 5 条；PDF 6 条；**分类条点开在右边另起一列**（见 3.36），装机版点「降噪」真跑出 `sample_小秘/sample_denoised.mp4`（6.0s，源文件没动） |
| 旋转·翻转给常用档 | ✅ | 顺时针90° / 逆时针90° / 180° / 水平镜像 / 垂直镜像；跑完产出 `图片_小秘/图片_rotated.png` |
| 镜头不「放大—弹回全屏」 | ✅ | 59.8s 片段，母带 1718 帧 / 产物 1794 帧，两边时长都 59.800000s；4×7 拼图 + 4 条 1080p 横带 |
| 录屏更清晰 | ✅ | 拆掉 zoompan 的 bilinear 天花板，改 `scale(…lanczos:eval=frame)` + 固定 `crop`，终编 crf18/medium；动态模糊只在过渡帧 |
| 压缩 PDF（原来灰着） | ✅ 新能力 | gs 10.04.0 进 `tools\gs`；装机版 GUI 点出来「压缩完成：36,709KB → 1,438KB」，磁盘上 6 页 1438KB 真文件 |
| 压不动时不骗人 | ✅ | 4.34MB 报告 → 报「这个 PDF 压不动了（4.1MB → 5.8MB）…」，产物已删，`_小秘/` 目录空的 |
| 语音输入照常 | ✅ 渲染层 | 装机版设置「语音」页四行参数与提示文案都在；`settings.json` 仍是 805 字节那份 |
| 源文件字节不变 | ✅ | 全程 md5 前后一致（矩阵 70 行 + 今晚旋转/压缩两条） |
| 二次拖入不产生 `_小秘_小秘` | ✅ | `OutputPlannerTests.cs:71` + 矩阵重跑 |

**没法替你验的三件**（不是没做完，是必须人来点）：① 真实拖放文件进悬浮球（自动化走的是同一个 `ShowFileMenu`，但拖放本身模拟不了）；② 长按说话——采集窗那个「确定」按下去就是真按键，我不代点；③ 抖音创作者中心上传配方，要你的登录态，且我只会停在「发布」之前。

### 2026-09-27 中午这一轮（转格式无损优先，见 3.37）

装机版 = `.pack\out\QiangAssistant-Setup-0.9.0.exe`，422MB，SHA256 `F2A51CE0F39B47F8C21B8B3F5BCB57E85724E1F4449655E5672E150D2C76C0C4`（11:2x 那次；同一份源码中途改过一次，按坑 38 重出了一遍包，publish 时间戳晚于所有源码改动才算）。单测 646 全绿（+25）。

| 项 | 结论 | 证据 |
|---|---|---|
| 视频转格式不再掉画质 | ✅ | mp4(h264+aac)→MKV 走 `-c copy`：**469,774B → 468,718B / 147ms**（原来 crf23 重编码才会小一半）；用装机自带的 `tools\ffmpeg\ffmpeg.exe` 原样跑一遍构建器产出的 argv，exit 0；→WebM 这种真装不进去的才重编码，且消息里说明原因 |
| 提取音频不再问码率、能直拷就直拷 | ✅ | 菜单 schema 里 `码率` 字段删掉（装机 `QiangAssistant.Core.dll` 里已搜不到这个标签）；mp4→M4A 走 `-c:a copy`，音频转格式 mp3→mp3 成品 79,518B 与源同大小；语音「转成 128kbps」仍生效（TaskRouter 那条单测还在） |
| 图片转格式无损 | ✅ | 噪声图 PNG→PNG/WebP/TIFF 全部 `PixelsEqual` 通过（WebP 现在走 `SKWebpEncoderCompression.Lossless`）；转 JPG 断言**必须不相等**，不许假装无损 |
| 两列菜单在装机版照常 | ✅ 截图 | 用户自己拖入 `数字人口播_20260921_175019.mp4`：左列 5 条分类 106px、右列成员 122px、参数层铺满下方 452 高，没被这次改动弄坏 |
| 语音/引擎照常 | ✅ | 装机版起来后 `/health` 回 `browser:true / ocr:true / doc:true (pdf2docx)` |

**留给你点的一下**：装机版 GUI 里「转 MKV」这一下我没替你点——当时你的菜单正开着在截片段，不去动你的窗口。你随手点一次看成品体积就知道（应该和原片几乎一样大，消息里写「直接换封装，画质音质都没动」）。

### 2026-09-27 下午这一轮（悬停提示，见 3.38）

装机版 = `.pack\out\QiangAssistant-Setup-0.9.0.exe`，422MB，SHA256 `172A63649C92300DDC987D993770D569F3875A281E1ED2E0DAA742B3E2BB0FC9`（14:17 那次；同一天上一份 `656D5F5B…947278D3` 少了坑 39 的 UIA 名字修复，别拿它当验收对象）。单测 646 全绿（这轮没加测试：改动全在 WPF 布局判断，测试工程不引用 App 项目）。

| 项 | 结论 | 证据 |
|---|---|---|
| 截断的名字悬停给全名 | ✅ 装机版悬停截图 | 右列 `转 TXT（一章一个…` → 浮出 `转 TXT（一章一个文件）`（`hover_member.png`） |
| 名字里的「…」不再被当成显示不全 | ✅ 截图 | `提取指定页…` → `点开要填：页码`；`转为图片…` → `点开要填：格式、清晰度、页码`（`hover_pages.png` / `hover_param.png`） |
| 分类条悬停给成员清单，`▸` 不再被挤掉 | ✅ 截图 | `转 TXT (2) ▸` → `转 TXT（2 项）` + 两个成员名（`hover_group.png`） |
| 标题行给完整路径 | ✅ 截图 | `少年王 (抚琴的人) (z-library.sk, 1lib…` → 浮出 `C:\Users\…\少年王 (抚琴的人) (z-library.sk, 1lib.sk).epub`，长路径自动换行（`hover_title.png`） |
| 两列菜单没被弄坏 | ✅ UIA dump | epub：左列 3 条 106px + 右列 2 条 122px；pdf：左 6 右 4，菜单尺寸 264x233 / 264x333 与改动前一致 |
| UIA 名字回归 | ✅ 坑 39 | dump 里 `转 TXT (2) ▸`、`页面处理 (4) ▸` 名字齐全（补 SetName 前是空串） |
| 语音/引擎照常 | ✅ | `/health` 回 `browser:true / ocr:true / doc:true (pdf2docx)`；没碰语音状态机 |
| 源文件字节不变 | ✅ | 这轮只悬停和点开分类，没执行任何文件工具，没点过「确定」 |

### 2026-09-27 傍晚这一轮（图片转 PDF 归位 + epub 真能转 PDF，见 3.39）

装机版 = `.pack\out\QiangAssistant-Setup-0.9.0.exe`，422MB，**SHA256 `570CADAE43394B6A8757D2E58625481310A6069CFF1838CE118995AB44F3837D`**（15:33 装的那份，验收对象是它）。
上一份 `6B3748A4EAACF35C9BBAA1B8C978796F2CF27FEF87AA5F8C94B68FB20013BCC0` 已被推翻：功能都对，但开机头十几秒点「转 PDF…」会灰成「重启小秘助手即可」（坑 44），别拿它当交付。单测 654 全绿（+8）。

| 项 | 结论 | 证据 |
|---|---|---|
| 图片的「转 PDF…」进了「转格式」 | ✅ 装机版 UIA dump | 单张 png 的菜单里不再出现「更多功能」，右列是 `转格式 (7)`，`转 PDF…` 在组内（`group: "转格式"`，见 3.39 的 Arrange 机制） |
| 图片转 PDF 真出产物 | ✅ | `imgtest/pic_小秘/pic.pdf` **176,388B**，日志 `任务成功: file.image.to_pdf 耗时 61ms` |
| epub 的假行整个删了，换成真行 | ✅ | `file.ebook.to_pdf`（Calibre、灰显）已从 catalog 删除；`file.epub_to_pdf` 走自带 MuPDF 排版，点开给「开本 A5/B5/A4」 |
| epub → PDF 装机版端到端 | ✅ | 15:36:00 `任务成功: file.epub_to_pdf 耗时 77345ms`；成品 `book_小秘/book.pdf` **38,096,084B / 6108 页**；选 B5 后 mediabox `(0,0,499.0,709.0)` pt 证明参数真的透传下去了；书签 1148 条；`ebook/gui_b5_p1.png`、`gui_b5_p2.png` 是成品页渲染，排版正常、文字可选中 |
| 冷启动不再灰显 | ✅ 坑 44 | 删掉 `requires: EngineKind.PythonAgent`（随包组件不属于「用户可能没装的引擎」），连枚举项、`EngineHints` 文案、`ToolFactory` 探测臂一起清干净；回归测试「探针说全灭时转PDF依然不灰显」同时断言 Ghostscript 那行**仍然**是 Unavailable，防止测试只是"探针没生效"的假绿 |
| mobi/azw3 不给假按钮 | ✅ | 这两种格式的菜单里没有「转 PDF」任何一行，只留诚实灰显的 `转 TXT（需 Calibre）` |
| 冻结产物真的收进了 pymupdf | ✅ 坑 41 | `pack/freeze-agent.ps1` 加了冒烟：用一段**带中文**的 XHTML 真跑 `/doc/html_to_pdf`，产物 <1KB 就 throw——漏收依赖时 `/health` 照样是 ok，只有点下去才炸 |
| 语音/源文件/二次拖入 | ✅ | 源哈希 `353f3f43c8cbda37`(epub)、`6704b0e1a6ed0e7f`(png) 转完不变；第二次拖同一张图写的是 `pic_小秘/pic (2).pdf`，没有出现 `_小秘_小秘`；语音相关文件没动，4 次干净启动 |

**新接口**：agent `POST /doc/html_to_pdf`（`agent/docproc.py`），入参 `html_path` / `out_path` / `page_size`；C# 侧 `EpubToPdfTool` 先把 epub 抽成临时 XHTML（`EbookOps.ToXhtml`）再 POST，`finally` 删临时文件，`TimeoutSeconds => 900`。

**留给你点的一下**：真实拖放（自动化走的是同一个 `ShowFileMenu`，模拟不了拖放本身）；以及开机后立刻拖一个 epub 进去，看「转 PDF…」是不是可直接点——那是我按坑 45 复现冷启动窗口时唯一没法用脚本伪造的时序。

### 2026-09-27 傍晚这一轮（录屏第六批：提前量 / 60 帧 / 2D-3D / 滑块 / 红点，见 3.40）

装机版 = `.pack\out\QiangAssistant-Setup-0.9.0.exe`，422MB，**SHA256 `FA45BBB2891EC8C0AEBAD5CA21418BA1BC7C05D3EF3490D51A449FDB5EFB23BB`**（18:00 装的那份，验收对象是它；`QiangAssistant.Tools.dll` / `Core.dll` / `QiangAssistant.dll` 三个哈希与 `.pack\publish` 逐字节相同）。单测 668 全绿（+1）。装机真录跑 `tools\rec-accept.py`：**16 条断言全绿，`结论: 全部通过`**。

| 项 | 结论 | 证据 |
|---|---|---|
| 镜头在点击**之前**到位，且只提前设置里那 0.40 秒 | ✅ 装机版逐帧量 | 光标方波钉零点（±1 帧），开窗动作的 `start_offset` = `click-1 -0.495s`、`select -0.418s`（阈值 ±0.15）；上一版是 -1.478/-1.417，根因是编码器把零点推晚 1.046 秒（坑 46） |
| 提前量滑块真的通到滤镜 | ✅ 差分 | 把 `recordingLeadSec` 改 0 重录 → `-0.061s / -0.0s`；两版同一窗差 `+0.434 / +0.418`，正好 0.40 秒 |
| 60 帧、不再糊 | ✅ | 母带 `r_frame_rate=60.0`、成片 1197 帧 / 19.95s @60fps；成片时长 = 母带时长（丢帧由链头 `fps=` 补回）；终编 `crf18/medium` + lanczos + 门控 unsharp |
| 2D 档不碰透视 | ✅ | 日志报「1.5 倍，2D」，滤镜链 2441 字符里 `perspective` 出现 0 次 |
| 3D 档只在镜头移动的那几段形变 | ✅ 双胞胎渲染 | 同母带同 `-vf` 去掉 `perspective` 再渲一遍：段外 PSNR `inf`（逐帧一致），段内 192/234 帧 <30dB、最低 18.41dB；链长 2441 → 2836 字符 |
| 红点是纯指示灯 | ✅ | 点红点后桌面窗口数没变（判据改成单调比较，坑 52）；点上半部照常弹指令框 |
| 设置「录屏」页在装机版长这样 | ✅ PrintWindow 截图 | `帧率 60 帧` / `放大倍率 1.50×` / `运镜风格 2D 平面` / `镜头提前量 0.40秒` / 动态模糊勾选 / 红点说明，九页签齐全、无截断（`.pack/settings-rec-tab2x.png`） |
| 语音输入照常 | ✅ | 红点那条早退只在按下事件最前面判一次，`QiangBallWindow.xaml.cs:100-131,171-178` 状态机一行没动；装机版点上半部弹指令框正常 |
| 新装机版能出产物 | ✅ 冒烟 | 18:04 起停各一次：母带 786,480B / 13.1s / 60fps，成片 `_缩放.mp4` 786 帧，`history.jsonl` 两条 `success:true`，气泡文案已是新的「…结束时右键小球选「停止录屏」，小球上的红点只是指示。」 |

**留给你点的一下**：① 3D 档"好不好看"——脚本能证明形变恰好落在移动段，但顺不顺眼只能人眼看；② 真实拖放与长按说话照旧（自动化模拟不了）。

**本轮一次操作事故，说明白**：为了关掉自己打开的设置窗，按坐标点了它的「关闭」位置，而那个位置当时被你的微信窗口盖住 —— 落点成了微信输入框。已当场核对：输入框是空的、`发送` 是灰的，**没有发出也没有存下任何内容**，你的聊天没被动过。这也是坑 53 的由来：后续一律走 UIA pattern，不再按坐标猜。

### 2026-09-27 晚这一轮（录屏第七批：3D 强度 / 录屏目录 / 历史产物可点，见 3.41）

装机版 = `.pack\out\QiangAssistant-Setup-0.9.0.exe`，**SHA256 `0D6FCD9A9E3A8DE841CE56CD6BC7447C640200A25B2F304FD1E25D220D8D5DBA`**（19:08 装的那份，`QiangAssistant.dll` 与 `.pack\publish` 同为 `eae3bb41c03b4633`）。单测 668 全绿。

| 项 | 结论 | 证据 |
|---|---|---|
| 3D 倾角跟着设置走，且肉眼看得见 | ✅ 装机真录 | 日志 `-vf` 里 `perspective=x0='86'…x1='1834'`（推近收顶边）与 `x2='86'…x3='1834'`（退回收底边）两路都在，86 = 1080×8%；方向随平移而变 |
| 形变是真的，不是"看着像" | ✅ 双胞胎渲染 | 同一条 3786 字符 `-vf` 带/不带 `perspective` 各渲一版同一帧：顶边 0-40 行 49.4% 的采样点差 >12、上部 40-200 行 29.0%；四角无黑楔（逐行量黑边，全 0） |
| 录屏落盘目录可改（中文路径） | ✅ 端到端 | 设置里填 `…\Temp\小秘录屏测试` 保存 → `settings.json` 的 `recordingOutputDir` 落盘 → 真录一次，母带 4,375,040B 与 `_缩放.mp4` 17,909,816B **都在该目录**，日志两行路径为证；验收后已把设置清回默认 |
| 「浏览…」选择器 | ✅ | 对话框标题就是自定义的「选择录屏保存位置」；确认按钮在 UIA 里叫「保存」（坑 58） |
| 任务历史：状态列 + 可点产物 | ✅ UIA + 真点 | 窗口 1010 宽；18 个 `Hyperlink`，存在的 `enabled=True` 标签=完整路径，已删的 `enabled=False` 带「（已删除）」；`InvokePattern` 点中一条真的拉起 `Microsoft.Media.Player`（验完已关，桌面恢复原状）；`状态` 列全部显示「已完成」 |
| 4K / 帧率开关 | ⛔ 用户砍掉 | 采集跟屏幕走（`gdigrab -video_size 屏幕宽高`），本机 1080p 屏录不出 4K；4K 导出实测 2.3 倍体积 + 46s/51s 且零增益。设置里只保留已有的帧率下拉，没加分辨率开关 |
| 语音输入 / 源文件 / 二次拖入 | ✅ 未回归 | 本轮没碰 `QiangBallWindow.xaml.cs` 的状态机；录屏产物在临时目录，源文件不涉及 |

**待你拍板的两件事**：① 母带 `-crf 20 → 16`（实测不改变 11~12 倍实时的编码速度，是唯一真实的清晰度杠杆）；② 滚轮要不要接成镜头触发（坑 57，现在滚动页面镜头完全不动）。另外验收期间在 `视频\QiangAssistant` 攒了 49 个文件 / 694MB 的测试录屏，要清就说一句，我不自己删。

### 2026-09-30 凌晨这一轮（录屏 Z1~Z6：极端边角 + 不抽搐 + 录制中不弹气泡，见 3.65/3.66）

装机版 = `.pack\out\QiangAssistant-Setup-0.9.0.exe`，build 21 / **442,986,178B**（04:59:21），装机版 `QiangAssistant.dll` 与 `.pack\publish` **sha256 逐字节相同**（`cda8e625b1a1135d…194709d`）。单测 743/743 全绿，文件工具冒烟 5/5。

| 项 | 结论 | 证据（全部来自装机版真录的产物，不读代码不读滤镜串） |
|---|---|---|
| 点窗口四个极端角真的拍到 | ✅ 2D 4/4 + 3D 4/4 | `card-corner-accept.py`「全部四角都录到了」：2D NCC 0.749/0.753/0.838/0.872（假位置 ≤0.229，差 ≥0.524），3D 0.562/0.453/0.615/0.465（差 ≥0.260）；环离画框边 251.7/251.6/188.3/188.3（2D）、237.5/238.2/215.8/215.9（3D）；**每一击前 `WindowFromPoint` 断言命中的就是靶子**，八击全过 |
| 镜头不抽搐 | ✅ | `tilt-smoothness.py` 吃装机版真跑过的那条 `-vf`：**接缝台阶 0.00px**，进/出窗 0.00px，途中最大单帧位移 3.71（顶底）/4.16（左右）px；`motion-profile.py`：2D accel_max **17.21**、3D **21.59**，`accel_ratio` 3.1/3.9，speed_max 93.13/99.55——五部 FocuSee 参考片的带子是 accel_max 25~74、speed_max 58~122，两档都落在带内偏软；02:58 那版回退到的 147.89 没有复发 |
| 3D 形变的方向和强度对得上参考片 | ✅ | 对边长比 **0.889**（FocuSee 0.831，差的是设置里倾角滑块 6.5% vs 参考片 ≈8%，不是代码默认值的问题） |
| 我们自己的 UI 不再进片 | ✅ | 高亮环恰好 **4 段**、间距 3.13s（多一段就是多一张橙卡）；App 日志 `录制中，不弹结果气泡：开始录屏（窗口）…`、`录制中，不弹进度气泡：停止录屏…` |
| 待确认气泡没被误杀 | ✅ 代码路径 + 单测 | `HideBubble()` 判 `LastState != WaitingConfirm`（坑 101） |

**上一趟压在靶子上的那个白窗也归因完了**：是用户自己的「聊小智」（pythonw.exe，(912,205)-(1928,964)），不是我们的窗、也不是 App 自动开的设置页。它逼出一条新判据——点击前必须用 `WindowFromPoint` 证明"这一下点的就是靶子"，否则 NCC 全绿也可能是在给别人录像（见 3.66）。

### 2026-09-30 上午这一轮（语音-1：那句「这个视频」终于接上了文件，见 3.67）

装机版 = build 22，`.pack\out\QiangAssistant-Setup-0.9.0.exe` / **442,968,504B**（11:09）/ Setup SHA256 `8A6E7F1A…C941FD`；装机版 `QiangAssistant.dll` 与 `.pack\publish` **sha256 逐字节相同**（`61ec9555…fcb2e42a`）。单测 **756/756** 全绿（新增 `RecentContextTests`：13 条口语说法）。

| 项 | 结论 | 证据（`tools/voice-anaphora-accept.py` → `.pack/voice-accept2.log`） |
|---|---|---|
| 语音/指令面板那条零目标的路能认领到刚拖入的文件 | ✅ | 日志两行都在：`11:20:15 指代消解：使用最近文件 …\src.mp4`、`11:20:21 指代消解·执行：file.video.trim 用最近文件 …\src.mp4`；产物 `Temp\qiang-voice\src_小秘\src_clip_10-20.mp4`，ffprobe **10.13s** |
| 那句假提示改对了 | ✅ | 反例（小秘手上没有文件）history 新行 `result=没有可用的目标文件`（旧值「目标类型不匹配」），`outputFiles` 空 |
| 没给不碰文件的任务顺手塞文件 | ✅ 代码路径 + 单测 | 补位条件 = 「零目标 **且** 工具已拒绝」；类别对不上时 `ResolveReferred` 返回 null（`这个文件转成 PDF` 断言不认领） |
| 机器状态还原 | ✅ | `voiceHoldMs` 150→4000→**150**（脚本 `finally` 写回原文），小秘按无后门环境重启 |

**没修、等你拍板**：LLM 路由把「前10秒」的 `startSec` 解成 10 是抖的（同句话两次给 0、两次给 10），而 `file.video.trim` 不在规则优先名单里，规则本来对的结果被覆盖（坑 105）。要么扩 `IsDeterministicSkill`，要么在 prompt 里钉死「前 N 秒 = 从 0 起」——两条都动全局路由，所以先问一句。

### 2026-09-30 中午这一轮（语音-2：拖了文件只说动作，终于认得那是目标，见 3.68）

装机版 = build 24，`.pack\out\QiangAssistant-Setup-0.9.0.exe` / **442,993,497B**（12:04）/ Setup SHA256 `14ACEC79CC469A1C…B4D23758`；装机版 `QiangAssistant.dll` 410,624B 与 `.pack\publish` **sha256 逐字节相同**（`B5E35B35820D6F41…F4156B0B`）。单测 **761/761** 全绿（`RecentContextTests` +4、`FileCapabilityCatalogTests.CategoriesFor` +1）。判据 `tools/no-anaphora-accept.py` → `.pack/noanaphora-accept.log` = **ALL PASS**（无头：`QIANG_DEMO_MENU` 拖入 + `QIANG_DEMO_TEXT` 说话，全程没动鼠标——当时前台是用户的《英雄联盟》，见坑 108）。

| 项 | 结论 | 证据 |
|---|---|---|
| 「截取前10秒」（无指代词、无类别词）认领刚拖入的 mp4 | ✅ | `12:06:55 路由补位：带上最近文件 …\plain.mp4 才解析出 file.video.trim` → `12:07:00 补位·执行` → `plain_小秘\plain_clip_0-10.mp4`，ffprobe **10.066667s**，history `success=true`、耗时 230ms |
| 指代词那条老路没回归 | ✅ | 「截取这个视频的前10秒」→ `12:07:06 指代消解：使用最近文件 …\src.mp4`，`src_clip_0-10.mp4` 10.07s |
| 手上真没文件 → 仍然诚实失败，不乱造 | ✅ | `result=没有可用的目标文件`，无产物 |
| 类别对不上 → 不把 PDF 剪成视频 | ✅ | 只有 `a.pdf` 时说「截取前10秒」：`success=False`、`没有可用的目标文件`，磁盘上没有 `a_clip_*.mp4` |
| 机器状态还原 | ✅ | 只剩小球一个可见窗；`voiceHoldMs` 保持 150（本轮脚本不改设置）；小秘按无后门环境重启 |

**没修、等你拍板（两件）**：① `startSec` 抖动同上；② 17777 端口被开发用的 `python agent\server.py`（pid 18144）占着，验收时的 LLM 路由其实是它在答——要不要收掉它、让装机版自带的 qiang-agent.exe 起来，得你点头才动（本轮没碰）。

### 2026-09-30 下午这一轮（路由-3：数字由用户说了算 + 端口收归装机版，见 3.69）

装机版 = build 25，`.pack\out\QiangAssistant-Setup-0.9.0.exe` / **442,960,005B**（13:22）/ Setup SHA256 `E26B800C6469CFAF…C7E9F6`；装机版 `QiangAssistant.dll` 410,624B 与 `.pack\publish` **sha256 逐字节相同**（`010724939631e8dd…`）。单测 **762/762** 全绿。判据 `tools/no-anaphora-accept.py`（这轮加了"走没走规则、大模型有没有插手、产物文件名对不对"三条断言）→ `.pack/noanaphora-accept2.log` = **ALL PASS**。

| 项 | 结论 | 证据 |
|---|---|---|
| 「前10秒」不再被大模型改成「从第10秒起」 | ✅ | 两条正例都是 `路由(规则·参数): file.video.trim {…durationSec:10}`，整趟日志**零** `路由(LLM)`；产物文件名断言 `_clip_0-10`，ffprobe 10.066667s / 10.07s |
| 规则只撞触发词时仍然问大模型 | ✅ 单测 | `提取音频`、`截取一段` → `RuleReadParams` 为 false（`file.audio.compress` 带 null `targetKB` 同样不算读出来） |
| 大模型这条路由装机版自带的 agent 应答 | ✅ | `17777` 现由 `%LOCALAPPDATA%\Programs\QiangAssistant\tools\agent\qiang-agent.exe`（pid 19344）持有；两个反例的 `路由(LLM)` 就是它答的 |
| 认领路径没退化 | ✅ | 无指代词那句仍 `补位·执行`；手上没文件仍 `没有可用的目标文件`；只有 PDF 时不剪 PDF |
| 交付件 | ✅ | `.pack\out\QiangAssistant-Setup-0.9.0.zip`（**442,600,056B**，SHA256 `B316FDDF6436A019…BB4111F`）：整包 CRC 逐字节读通（`declared=read=442,960,005`） |

**中午留的两件事都关掉了**：① `startSec` 抖动 → 规则优先（方案 A）；② 调试 `python agent\server.py` → 已停，端口归内置 agent（过程中把只读探测与处置写在一个脚本里，误杀过一次内置 agent，见坑 109）。

## 7. 打包发布（发给别人的安装版）

目标：收件人双击一个 .exe 装完就能用，**不需要另外安装任何转换工具**。

```powershell
winget install --id JRSoftware.InnoSetup -e --scope user   # 只有编译机需要
pack\build-installer.ps1                    # 引擎下载 → agent 冻结 → publish → 编译安装器
pack\build-installer.ps1 -SkipEngines -SkipAgent   # 素材已在 .pack\ 里时（快得多，约 3 分钟）
```

产物：`.pack\out\QiangAssistant-Setup-<版本>.exe`（脚本末尾打印大小与 SHA256）。版本号只认 `Directory.Build.props` 的 `<Version>`。
所有中间产物在 `.pack\`（已 gitignore），`QIANG_PACK_ROOT` 可挪盘。

装完的目录布局（`tools\` 就是探测顺序里的「自带」那一级）：

| 内容 | 装到哪 | 来源 |
|---|---|---|
| 程序本体（self-contained win-x64，不用装 .NET） | `{app}\` | `dotnet publish` |
| FFmpeg（BtbN GPL shared，含 ffprobe） | `{app}\tools\ffmpeg\` | GitHub Releases |
| LibreOffice（去掉 help/gallery/多余扩展） | `{app}\tools\libreoffice\` | 本机 `%QIANG_LIBREOFFICE_SRC%` 或 `C:\Program Files\LibreOffice` |
| 7-Zip（`msiexec /a` 解出来的，不装系统） | `{app}\tools\7zip\` | 7-zip.org |
| 冻结后的识别/文档组件（PyInstaller onedir，无 Python） | `{app}\tools\agent\` | `pack\freeze-agent.ps1` |
| 第三方许可原文（安装向导第一屏也用它） | `{app}\licenses\` | `pack\licenses\THIRD-PARTY.txt` |

要点（改任何一条前先读懂为什么）：

1. **探测顺序统一**：设置里手填路径 → 安装目录 `tools\`（`QIANG_TOOLS_DIR` 可整包改道，验收用） → PATH → 常见安装目录。见 `Core/Util/BundledTools.cs`，四个服务各自插入同一级候选。
2. **Ghostscript 现在默认进包**（2026-09-27 起）：`build-installer.ps1 -IncludeGhostscript` → `fetch-engines.ps1` 缓存出 `.pack\engines\gs`（39.7MB），`qiang.iss` 里那句 `#if FileExists(Engines + "\\gs\\bin\\gswin64c.exe")` 自动把它塞进 `tools\gs`。**不加这个开关就没有 gs**，「压缩 PDF」于是诚实灰显并给出真实原因——两种状态都不给假按钮。
3. **Playwright 入包、浏览器本体不入包**（2026-09-25 改）：`qiang-agent.spec` 里 `collect_submodules('playwright')` + `collect_data_files('playwright')` 是必需的——driver 靠子进程起 node，漏收时 `import playwright` 照样成功、只在真正开浏览器那一刻炸，所以 `freeze-agent.ps1` 的冒烟会专门核这条。**只有那 150MB 的 ms-playwright Chromium 不收**：launch 走 `channel=msedge`（`QIANG_BROWSER_CHANNEL`/`QIANG_BROWSER_PATH` 可改道），用系统里现成的 Edge，收进来只会让装机验收卡在境内下不动的下载上。代价：收件人机器上没有 Edge/Chrome 时只有浏览器类功能降级，`/health` 报 `browser:false`，OCR/文档照常。
4. `pack/qiang.iss` 的宏全部由脚本传入，不要在里面写死路径；简体中文向导包按 Inno **版本标签**取（`main` 分支是 Inno 7 的 .isl，6.x 编译会报错），下不到就退回英文向导，安装功能不受影响。
5. 最新一轮实测（2026-09-27 00:32，带 gs）：未压缩 1444MB（应用 190 / ffmpeg 198.9 / libreoffice 612 / 7zip 2.4 / agent 401 / **gs 39.7**）→ 安装器 **422MB**，ISCC 编译 190s。上一轮不带 gs 是 1404.3MB → 403.7MB，所以 gs 那 39.7MB 压完只贵 18.4MB。装好的包内 ffmpeg 转码、LibreOffice docx→pdf、`qiang-agent.exe` 的 `/ocr/region` 与 `/doc/pdf_to_word`、以及 `tools\gs` 的 `file.pdf_compress` 都跑过真件验证。
6. 验收工具：`QiangAssistant.Cli.exe engines` 打印每个引擎命中的是 `[自带]` 还是 `[系统]`。注意开发机自己的 `settings.json` 里往往手填了路径，会合法地盖住自带那份——要模拟新机器就把 `%APPDATA%\QiangAssistant\settings.json` 临时挪走再跑。
7. **PDF→Word 走 pdf2docx（版面/表格/图片还原），底层是 PyMuPDF**：
   - `/health` 的 `capabilities.doc_engine` 必须是 `pdf2docx`；`freeze-agent.ps1` 的冒烟会当场为此报错。冻结产物里漏收 PyMuPDF 不会崩，只会静默退回纯文本，用户在 Word 里看到的就是「图片和排版全没了」——这是最难发现的一类退化，别把这层校验删掉。
   - `qiang-agent.spec` 里 `collect_data_files('pymupdf')` 和 `collect_submodules('pdf2docx'/'fitz')` 是必需的，去掉就复现上述退化。
   - **授权代价**：PyMuPDF 是 AGPL-3.0/商业双许可，且被冻结进同一个可执行体，所以对外发安装包即按 AGPL 分发，须提供完整对应源码（详见 `docs/licenses.md` 与包内 `licenses\THIRD-PARTY.txt` 第 5 条）。这是产品决定，不是技术细节。
   - 装 pdf2docx 用 `pip install --no-deps pdf2docx`：它的依赖表要点 `opencv-python-headless`，会覆盖 venv 里 RapidOCR 用的 `opencv-python`（而那份 dll 常被运行中的 agent 占住，硬装会 `WinError 5`）。
8. **音频/视频「转文字」已于 2026-09-24 整体下线**（工具、catalog 行、路由规则、Agent `/video/transcribe` 全删，菜单里不留灰显行）。原因不是代码而是体积：`WhisperModel("small")` 的声学模型不在冻结产物里，它从 `%USERPROFILE%\.cache\huggingface` 取（464MB），收件人第一次点就得连 huggingface.co 下载——境内基本下不动，等于发出去的功能必然失败。`qiang-agent.spec` 的 `excludes` 里 `faster_whisper`/`ctranslate2`/`av` 是**防回潮**的：开发机 venv 里这三个包还在，哪天有人重新 import 就会被 PyInstaller 收进包里。**不要改成灰显留着**——用户明确要的是「干脆不要这个功能」。语音输入（微信输入法 / Win+H）与此无关，照常。
9. **安装版真机验收（2026-09-24 晚，卸掉残留的 `D:\QiangAssistant` 后重装）**：379.6MB 安装器（SHA256 `F5517E85…8323ACDA`，装完 1307.9MB）装到 `%LOCALAPPDATA%\Programs\QiangAssistant`，桌面快捷方式已指向它。用 `QIANG_DEMO_MENU` 后门 + UIA 点击逐个菜单核对：视频 7 常用 + 11 更多、音频 6 + 1、PDF 6 + 4、Word 2 行，**四个菜单里都没有「转文字」**；语音设置页原样不动（微信输入法 / 触发方式 / 快捷键 / 长按毫秒四项俱在，截图 `Temp/qiang_gui/voice_tab2_crop.png`）。三个内置引擎均在安装版里跑通（`history.jsonl` 实锤）：`file.video.rotate` 201ms，640x360 旋成 360x640；`file.office_to_pdf` 30.8s → 222,620 字节 PDF；`file.pdf_to_word` 44.0s → 25,659,639 字节、92 张图的 docx。**验收前必须确认 17777 端口归谁**：这一轮第一次「转 Word」只出 68KB 纯文本 docx 且耗时 1.7s，因为早上开的一个开发态 `python agent/server.py --port 17777` 占了端口，安装版就不再拉自带的 `tools\agent\qiang-agent.exe`（旧 agent 没 pdf2docx，却照样报 `success:true`）。死了那个进程后重启安装版，自带 agent 自动起来、结果才对。**同时提醒：开发时想用自己的 `server.py`，得先退出安装版或给它 `QIANG_AGENT_PORT`，否则对话的是安装包里那份冻结 agent。**

## 8. 给接手者的建议路线

1. 先跑一遍：`scripts\test.ps1` + 手动启动悬浮球把玩 5 分钟（右键菜单/叶片/面板/语音）。
2. 读 `docs/architecture.md` + 本文档第 2/4 节。
3. 若要提升顺序操作成功率：把主模型换 glm-4-plus（用户需充值智谱）或接 UI-TARS（火山引擎），在设置里即可，无需改代码。
4. 常见改动入口：加工具 → `Tools/` 写类 + `ToolFactory` 注册 + （可选）`AgentClient.ParamAliases` 补参数别名 + 单测；改决策 prompt → `agent/vision.py`；改识别层级 → `TargetIdentifier.cs`。
5. 用户偏好：直接动手少提问；结果导向；**诚实汇报（不做假功能、失败了说真原因）**；交流用中文。
6. **公开发布（用户已说要放 GitHub）之前必须做的一件事**：包里 `tools\agent` 进程内链接了 PyMuPDF（AGPL-3.0，见 `docs/licenses.md` 第 56-60 行），发安装包=按 AGPL 分发，得同时给出完整对应源码。仓库建好之后把真实 URL 填进 `pack/licenses/THIRD-PARTY.txt` 第 5 条和 `docs/licenses.md`，不要留空口承诺。在那之前**不要对外发安装包**。
7. 仓库现状（2026-09-27）：分支 `feat/file-intelligence-foundation` **一个 commit 都没有**，52 条 `??` 全是这几个阶段新增的真源码/测试，`.gitignore` 已经把 `bin/ obj/ *.log .pack/` 和 `tests/fixtures/` 里那些生成产物挡掉了——所以首次 `git add -A` 之前不用担心把垃圾提交进去，但也**没人替你 commit**，这一步留给用户。
