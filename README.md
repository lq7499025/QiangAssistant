# 小秘助手（QiangAssistant）

一个常驻 Windows 桌面的「_小秘」悬浮球 AI 助手。小秘本身就是入口：AI 命令面板、文件处理、语音输入、屏幕目标选择器（叶片）、AI 浏览器、电脑自动化。

> 核心理念：**让 AI 理解你要做什么，然后选择最可靠的执行方式。**
> 执行优先级永远是：确定性 Tool / 本地 API ＞ DOM(Playwright) ＞ Windows UIA ＞ OCR / 视觉 Agent ＞ 鼠标坐标模拟。

---

## 一、快速开始（新开发者）

环境要求：Windows 10 / 11 x64；.NET 8 SDK；Python 3.12；可选 FFmpeg（视频功能）、7-Zip（7z/rar 解压）、LibreOffice 或 Microsoft Word（文档转 PDF）、Ghostscript（压缩 PDF）。

```powershell
# 1. 安装依赖（自动检测/安装 .NET SDK、Python、构建、Python venv、Playwright Chromium、测试夹具）
powershell -ExecutionPolicy Bypass -File scripts\setup.ps1

# 2. 启动（先拉起 Python Agent 服务，再启动悬浮球）
powershell -ExecutionPolicy Bypass -File scripts\dev.ps1

# 3. 运行测试（单元测试 + 文件工具真实冒烟）
powershell -ExecutionPolicy Bypass -File scripts\test.ps1
```

启动后桌面上只出现一个约 76px 的橙色悬浮球（不占任务栏、置顶、可拖动、吸附左右边缘、重启恢复位置）。

### 配置 AI 模型（推荐，几秒钟）

右键小秘 → 设置 → AI 模型：
- Base URL 填 OpenAI 兼容地址（默认智谱 `https://open.bigmodel.cn/api/paas/v4`）
- 模型 `glm-4-flash`、视觉模型 `glm-4v-flash`
- 粘贴 API Key → **保存密钥**（Windows DPAPI 加密落盘，不写任何明文）→ 测试连接

不配置 Key 也**不影响**其他功能：文件工具、UIA、OCR、录屏全部本地可用，只是意图解析退回本地规则。

### 图片压缩与无损说明

- **压缩图片**：有损压缩（JPEG 质量 75 / PNG→WebP），适合明显减小体积。
- **无损压缩（画质不变）**：仅对 PNG / WebP——重新以最优方式编码，**像素逐位不变、只减小体积**；已是最优的 PNG 会明确告诉你「未改动」；**JPG 无法无损压缩**（它本身就是有损格式），会明确说明而不是假装成功。
- **转 JPG**：质量 95（JPG 是有损格式，转换后体积大幅变小属正常现象，尤其 PNG 截图/插画类内容）。
- 指令示例：「无损压缩这张图」「批量无损压缩」。

### 下载网页图片的正确姿势

在**小秘的 AI 浏览器**里（右键小秘 → 打开 AI 浏览器）：打开网页 → 拖叶片选中图片 → 「下载这张图片」。
你自己的 Chrome/Edge 第一版无法直接读取网页内容（有意不做注入），此时会得到明确的引导提示而不是错误。

### 语音（微信输入法方案）

默认已接入**微信输入法按住说话**：长按小秘上半部 → 弹出采集框并自动按住 `Ctrl+Win`（微信输入法语音键）→ 说话 → 文字实时落入采集框 → 松开小秘后**采集框停在原地等你点「确定」才执行**（这期间可以直接改文字，Enter 等同点确定，点「取消」则丢弃）。识别偶尔串字，所以不再松手就跑。

- 前提：微信输入法设为当前输入法，并在其设置里开启语音输入
- 若你改了微信输入法的语音快捷键：设置 → 语音 → 把「语音快捷键」改成一致即可（不硬编码）
- 也可切回 Windows 自带语音输入（Win+H）或选择「按一下触发」模式

---

## 二、交互方式

| 交互 | 行为 |
|---|---|
| 拖文件到小秘 | 按类型弹能力菜单（数据驱动，见 `FileCapabilityCatalog`）：图片（压缩/压到指定体积/改尺寸/裁剪改比例/旋转翻转/加水印/转 JPG·PNG·WebP·BMP·TIFF/转 PDF/多图合 PDF/拼长图）、音频（转格式/压到指定体积/截取/音量/降噪/变速/看信息）、视频（截取/拼接/压缩/提取音频/转格式/改尺寸/改比例/旋转/截帧/转 GIF/加水印/变速）、Word·Excel·PPT（转 PDF，Word 另可转长图、PPT 可每页存为图片）、表格（Excel 转 CSV·每个工作表单独成文件、CSV 转 Excel，按 UTF-8 读写不乱码）、PDF（转 Word/转长图/压缩 PDF/转为图片/按页拆分/提取·删除指定页/多本合并/加水印·加页码（中文可用）/去水印·极速压缩·拉伸铺满·解除密码（内置浏览器引擎后台直接执行，不经 Python agent），除压缩 PDF 外全部本机进程内完成、不装任何软件）、电子书（EPUB 转 TXT：整本一个文件或一章一个文件，按书的阅读顺序抽正文、带 BOM 不乱码，另可查书名·作者·章节数·字数；mobi/azw3 与转 PDF 诚实灰显说明需要 Calibre，DRM 加密书一律不接）、压缩包（解压/打包）。高分项排「常用」，其余收进「更多功能 (N) ▾」；需要真实参数的项目点开就在原位展开一小块输入层（填完点「开始」，本地确定性执行、不经过大模型）；缺引擎的项目灰显并说明缺什么、怎么装。没有合心选项时就在顶部输入框写一句话，底部「确定 / 取消」并排，「确定」把这句话交给完整指令管线（空着时确定是灰的） |
| 单击小秘 | 轻量命令面板：「想让我帮你做什么？」+ 常用快捷功能，输入框下方同样有「确定 / 取消」 |
| 长按小秘上半部（350ms） | 语音输入（微信输入法按住说话，见上） |
| 拖动右上角**绿叶** | Target Picker：实时识别鼠标下的目标并高亮，松开固定目标 →「想对它做什么？」 |
| 右键小秘 | 打开 AI 浏览器 / 开始/停止录屏 / 任务历史 / 设置 / 退出 |

### 叶片的分层识别（核心创新）

```
L1 Win32 窗口（WindowFromPoint/进程/标题/矩形）
  ↓ 桌面或文件资源管理器
Shell 文件目标（UIA 图标名 + 当前目录直接子项唯一匹配，返回真实本地路径）
  ↓ 命中小秘自己的 Playwright Chromium
L3 浏览器 DOM（document.elementFromPoint：IMG/VIDEO/A/BUTTON/INPUT/文本，含图片地址、唯一 selector）
  ↓ 其余应用
L2 Windows UI Automation（FlaUI/UIA3：控件类型、名称、AutomationId、矩形）
  ↓ 桌面/无 UIA 区域
L4 本地 OCR 兜底（RapidOCR，截图不出本机）
```

桌面或文件资源管理器中的图片、Excel、普通文件和文件夹会高亮单个图标，而不是整块屏幕；松开叶片后进入现有的内容感知文件菜单。Windows 隐藏扩展名时，只在文件名能唯一对应一个路径时命中，遇到同名 `.xlsx`/`.csv` 会安全回退，不猜测。

### 一句话打开本地目录

命令面板和语音均支持显式 Windows 路径，例如「打开 D 盘」「打开 D:\资料」「打开 D 盘的项目\合同文件夹」。目录会由资源管理器直接打开；文件路径会打开所在目录并选中文件。不存在或含糊的路径会明确失败，不递归搜索整块磁盘。

### 桌面 Agent 能力（2026-09 新增）

统一底座：**确定性 Tool/COM ＞ UIA ＞ DOM/ARIA 快照 ＞ OCR ＞ 视觉模型**；应用找不到、控件不唯一、路径不存在时一律返回结构化错误与候选，不猜、不盲点。详见 `docs/architecture/desktop-agent-architecture.md`。

| 能力 | 一句话示例 | 说明 |
|---|---|---|
| 应用管理 app.* | 「打开微信」「微信窗口状态」「关闭记事本」 | 进程+标题+类名综合识别；托盘应用可识别并唤出；启动后等窗口并验证 |
| 通用界面操控 ui.* | 「在微信里找『发送』按钮并点击」 | 按名称/类型/AutomationId 查找控件；多候选时列出让用户选；操作后可读回验证 |
| 文件检索 file.search | 「帮我找 合同 文件夹」「找 *.docx 文件」 | Everything 秒级优先（未装自动回退本地枚举）；只查看不删除；搜索范围受 AllowedSearchRoots 白名单保护 |
| 浏览器快照 browser.* | 「网页快照」→「点击 e12」 | 结构化快照 + 90 秒引用号，ref 失效/页面跳转必须重新快照；密码/token 字段永不输出 |
| 网易云 netmusic.* | 「播放邓紫棋的唯一」 | 确定性流程（非视觉模型）；唯一强匹配自动播，多候选让你选；声卡峰值级播放验证 |
| WPS/Word wps.* | 「新建 word 写会议纪要」「导出 PDF」 | COM 直连（Word→WPS 回退）；写后读回验证；保存默认拒绝覆盖 |
| 微信 wechat.* | 「给张三发消息明天开会」 | 联系人候选确认 → 消息预览 → **确认后发送（HIGH，幂等防重发）** → 聊天记录验证；验证码/登录墙自动暂停 |
| 抖音网页版 douyin.* | 「打开抖音」「抖音搜索罗永浩」 | 只读：打开/搜索/播放/验证；**无发布、删除、点赞、关注能力**（代码层不注册） |
| OpenCLI opencli.status | 「OpenCLI 状态」 | 可选外部后端探测（默认关闭，只读白名单；未安装不影响任何功能） |

### 执行优先级（写在代码里的规矩）

自然语言 → 意图解析（LLM 优先、规则兜底）→ 安全检查 → 确认 → 选择 Tool：
文件处理走本地工具（FFmpeg/SkiaSharp/PDFium/COM），网页走 DOM，桌面应用走 UIA，只有前三层都不可用才 OCR/视觉。UI 层永远不直接拼 FFmpeg 命令，AI 永远不直接动鼠标。

---

## 三、目录结构

```
QiangAssistant/
├── src/
│   ├── QiangAssistant.Core      # 统一模型（TargetContext/Tool/ParsedIntent/TaskRecord）、
│   │                             # TaskRouter 规则引擎、安全确认、设置、历史、DPAPI、日志
│   ├── QiangAssistant.Windows   # Win32/UIA(FlaUI)/截图/SendInput/TargetIdentifier 分层识别
│   ├── QiangAssistant.Tools     # FFmpeg/图片/压缩包/Office(COM+LibreOffice)/PDF 服务 + 全部 35 个 Tool
│   ├── QiangAssistant.App       # WPF：悬浮球/命令面板/气泡/文件菜单/TargetPicker/语音/设置/历史
│   └── QiangAssistant.Cli       # 命令行 runner（tools/run/record/make-fixtures/set-key）
├── agent/                        # Python Agent Service（127.0.0.1 only）
│   ├── server.py                 # FastAPI：/llm/intent /ocr/region /doc/* /vision/step /tests/*
│   ├── browser_agent.py          # Playwright Chromium（AI 浏览器，DOM 优先）
│   ├── llm.py / router.py        # OpenAI 兼容客户端 + LLM 意图路由
│   ├── ocr.py                    # RapidOCR（本地）
│   ├── vision.py                 # UI-TARS 风格视觉 Agent 单步（P2）
│   └── docproc.py                # PDF→DOCX
├── tests/
│   ├── QiangAssistant.Tests/    # xUnit 自动化测试（含路由、文件能力、Shell 目标解析）
│   ├── test-page.html            # 浏览器 Target Picker 测试页（本地，无需真实网站）
│   └── fixtures/                 # make-fixtures 生成的测试文件
├── scripts/                      # setup.ps1 / dev.ps1 / test.ps1
├── docs/                         # 架构说明 / 许可证 / 调研笔记 / 验收结果
└── tools/gui.ps1                 # 验收用 GUI 自动化小助手
```

---

## 四、CLI（自动化与验收）

```powershell
$cli = "src\QiangAssistant.Cli\bin\Debug\net8.0-windows10.0.19041.0\QiangAssistant.Cli.exe"
$cli tools list                                  # 列出全部工具
$cli run file.video.compress --target a.mp4 --params '{\"targetSizeMB\":50}'
$cli run file.batch.rename --target 1.jpg --target 2.jpg --params '{\"pattern\":\"产品图_{序号}\"}'
$cli record --seconds 5                          # 录屏 5 秒（单命令内开始→停止）
$cli make-fixtures --out tests\fixtures          # 生成测试夹具
$cli set-key <apiKey>                            # DPAPI 加密保存 LLM Key
```

模拟依赖缺失（诚实报错验证）：设置环境变量 `QIANG_FFMPEG_PATH=C:\nope\ffmpeg.exe` 后执行视频工具 → 明确提示「没有检测到 FFmpeg」。`QIANG_DEBUG=1` 打开调试日志（同时输出控制台）。

---

## 五、数据与隐私

| 内容 | 位置 | 说明 |
|---|---|---|
| 设置 | `%APPDATA%\QiangAssistant\settings.json` | 不含任何密钥 |
| API Key | `%APPDATA%\QiangAssistant\secrets.bin` | Windows DPAPI（当前用户）加密 |
| 任务历史 | `%APPDATA%\QiangAssistant\history.jsonl` | 按保存天数自动清理；不记录密钥/密码 |
| 日志 | `%LOCALAPPDATA%\QiangAssistant\logs` | 保留 7 天；自动打码 Authorization/已注册密钥 |
| AI 浏览器 profile | `%LOCALAPPDATA%\QiangAssistant\chromium-profile` | 可正常登录网站 |
| 下载/录屏 | `下载\QiangAssistant`、`视频\QiangAssistant` | |

Agent 服务**只监听 127.0.0.1**。OCR 在本机完成，截图默认不永久保留、不上传（视觉 Agent 需要在设置里显式开启「允许截图上传模型」）。

---

## 六、安全确认机制

风险分级 LOW/MEDIUM/HIGH/CRITICAL；MEDIUM 及以上执行前必须在小秘旁的气泡上点「确认执行」，**默认/超时/取消都不执行**。需要确认的典型操作：批量重命名（会改原文件名）、向应用/网页输入、点击网页元素、任何 send/付费/发布类。

所有转换类工具**输出新文件**，且统一落到源文件旁的 `<原名>_小秘/` 子目录（如 `sample_小秘\sample_compressed.mp4`），同目录重名自动追加 ` (2)`，从不覆盖源文件；把 `_小秘/` 里的成品再拖一次，输出仍落在同一个 `_小秘/` 目录，不会出现 `_小秘_小秘`。

不做的事：DRM 破解、绕过登录/付费墙、微信 QQ 注入协议、默认自动发送消息（未来 MessagingAgent 也必须「生成草稿→用户确认→发送」）。

---

## 七、已知限制（第一版如实说明）

- **GUI 拖放**：开发机上验证时桌面被另一并行自动化会话持续抢占前台，Explorer→小秘的 OLE 拖放未能自动化完成；Drop→菜单→执行的代码链路已就绪，文件工具本身已用 CLI 全部真实验证。建议人工拖一个文件确认体验。
- **Shell 文件命中**：只读取桌面或当前资源管理器目录的直接子项；“此电脑”、库、搜索结果、回收站等没有稳定本地路径的虚拟 Shell 项会回退到原有 UIA/OCR。隐藏扩展名且同名多格式时也会回退，避免选错文件。
- **普通浏览器下载**：本阶段按需求暂缓 Chrome/Edge 扩展与网页图片/视频下载增强；当前本地文件管理能力不依赖浏览器注入。
- **Word→PDF**：需要 Microsoft Word（COM）或 LibreOffice 之一；两者都没有时明确报错（不伪造成功）。
- **压缩 PDF**：依赖 Ghostscript，未安装时明确提示。
- **7z/RAR**：安装版随包自带 7-Zip，解压按**文件头**嗅探（ZIP/RAR/RAR5/tar/gz 都行，改扩展名骗不过它）；`.zip` 才走系统自带能力。**不能创建 RAR**（专有算法），**带密码的压缩包目前没有输入密码的地方**，会明确报错而不是假成功。
- **视觉 Agent（P2）**：接口、配置页、执行循环已建好（`/vision/step` + glm-4v-flash），实验性；未配置时明确显示「视觉 Agent 未配置」。
- **微信/QQ**：第一版只保证「识别窗口/截图/OCR/定位大致聊天区域」的能力框架，未做自动发送。
- **多显示器混合 DPI**：悬浮球/面板定位在主屏 DPI 一致的场景下精确；跨不同缩放的多屏场景为近似换算。
- **Win11 新版记事本**（WinUI3）：窗口级识别与 ValuePattern 输入可用，控件级树枚举受限（老版 notepad/常规 Win32 控件更完整）。
- **本地 Whisper 语音**：Provider 接口已留，未集成模型。

---

## 八、18 项 MVP 验收测试结果

| # | 测试 | 结果 | 验证方式 |
|---|---|---|---|
| 1 | 悬浮球：仅小秘/置顶/可拖/吸边/重启恢复 | ✅ PASS | GUI 实测（拖动→pos 持久化→重启恢复原位） |
| 2 | 拖 JPG→菜单→压缩出文件 | ✅ PASS(工具链) | CLI 真实执行生成 `sample_compressed.jpg`；GUI 拖放受共享桌面干扰未自动化 |
| 3 | 5 张图批量重命名 `产品图_{序号}` | ✅ PASS | CLI 真实执行 → `产品图_001/002/003.jpg` |
| 4 | MP4 压缩（FFmpeg） | ✅ PASS | CLI 真实执行，输出可播放（ffprobe 校验） |
| 5 | DOCX→PDF | ✅ PASS | LibreOffice Adapter 真实转换，输出唯一名不覆盖源文件 |
| 6 | PDF→长图 | ✅ PASS | 3 页 PDF → 纵向长图（超长自动分块 2 张，页序正确） |
| 7 | ZIP 解压 | ✅ PASS | 解压出 inside/a.txt、b.txt |
| 8 | 长按小秘上半部语音 | ✅ PASS | 按住 350ms 触发采集窗；微信输入法按住式 Ctrl+Win 已接线生效（日志+听写条） |
| 9 | 叶片识别记事本+高亮 | ✅ PASS | 拖到记事本 →「目标：notepad - Notepad」+ 高亮框 |
| 10 | UIA 输入「输入：你好，我是小秘助手。」 | ✅ PASS | 确认后 UIA 写入成功（记事本出现文字，历史 success） |
| 11 | 叶片拖到网页图片→BROWSER_ELEMENT/IMG | ✅ PASS | 「目标：网页图片」，elementFromPoint 命中 |
| 12 | 「下载这张图片」真实下载 | ✅ PASS | 测试页 SVG、百度真实 CDN PNG、百度 logo 均真实落盘 `下载\QiangAssistant`；在用户自己的 Chrome/Edge 里选图时会友好拒绝并引导用 AI 浏览器（能力边界，不假装能做） |
| 13 | 「找到页面里的下载按钮并点击」→ DOM 优先 | ✅ PASS | LLM 路由 browser.click_dom → 页面日志「下载按钮被点击 @ 时间」 |
| 14 | 截图→RapidOCR→文字 | ✅ PASS | 屏幕区域 → 本地 OCR 识别出 3 段真实文字（169ms） |
| 15 | 录屏开始/停止→MP4 | ✅ PASS | 4.1s MP4 生成，ffprobe 校验可播放 |
| 16 | FFmpeg 缺失不崩溃、明确提示 | ✅ PASS | 强制无效路径 → 「没有检测到 FFmpeg，请先在设置中配置」，进程正常 |
| 17 | 工具失败→FAILED+日志+可读原因 | ✅ PASS | PDF→Word 传错文件类型 → 明确错误；历史 FAILED；日志含堆栈 |
| 18 | 危险操作确认，默认取消 | ✅ PASS | 批量重命名/输入文字确认气泡；「取消/超时→用户取消不执行」「确认执行→执行」双路径均有真实记录 |

当前单元测试：**178/178 通过**（TaskRouter / 文件夹命令 / Shell 文件目标 / 文件内容识别 / TargetContext / RiskLevel / ToolRegistry / 文件与媒体工具 / 设置 / 历史 / 日志打码 / 应用识别与托盘 / 托管搜索与 Everything 回退 / 快照有效期 / AppSkill 纯逻辑 / 发送幂等守卫 / 任务状态机）。工具注册数：**96**。

---

## 九、第三方依赖与许可证

| 组件 | 用途 | 许可证 |
|---|---|---|
| .NET 8 / WPF | 桌面壳 | MIT |
| FlaUI.UIA3 | UI Automation | MIT |
| SkiaSharp | 图片编解码（含 WebP） | MIT |
| PDFtoImage (PDFium) | PDF 渲染/长图 | Apache-2.0 |
| PdfSharp | PDF 拆分/夹具 | MIT |
| FFmpeg（外部） | 视频/录屏 | LGPL/GPL（外部进程调用，不随程序分发） |
| FastAPI / uvicorn / httpx | Python 服务 | BSD/MIT |
| Playwright + Chromium | AI 浏览器 | Apache-2.0 |
| RapidOCR (onnxruntime) | 本地 OCR | Apache-2.0 |
| pypdf / python-docx | PDF→Word | BSD/MIT |
| 智谱 BigModel（可选） | LLM/视觉 | 云服务（用户自备 Key） |

详见 `docs/licenses.md`。所有第三方均为宽松许可证，无源码复制，均以依赖/外部进程方式使用。

---

## 十、后续扩展点

- `IVoiceInputProvider`：加本地 Whisper / 其他输入法
- `IAgentApi` + `agent/vision.py`：UI-TARS/OmniParser 视觉 Agent（接口与循环已就绪）
- `IBrowserBridge`（预留）：任意 Chrome 的 CDP attach / 扩展桥
- `MessagingAgent`（预留）：微信/QQ 草稿→确认→发送
- ToolRegistry 注册即扩展：新文件工具/新桌面能力零侵入接入 Task Router
