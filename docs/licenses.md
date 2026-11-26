# 第三方依赖与许可证说明

原则：只使用宽松许可证的组件；以 NuGet/pip 依赖或外部进程方式使用，**不复制任何第三方源码**进入本仓库。

## .NET 侧

| 组件 | 版本 | 许可证 | 用途 | 备注 |
|---|---|---|---|---|
| .NET 8 / WPF | 8.0 | MIT | 桌面壳 | |
| FlaUI.Core / FlaUI.UIA3 | 4.0.0 | MIT | Windows UI Automation（Level 2） | |
| System.Drawing.Common | 8.0.8 | MIT | GDI 截图 | |
| SkiaSharp | 3.119.1 | MIT | 图片压缩/转格式（JPG/PNG/WebP）、长图拼接 | |
| PDFtoImage | 5.2.0 | Apache-2.0 | PDF 渲染（内含 PDFium，Apache-2.0） | |
| PdfSharp | 6.2.0 | MIT | PDF 拆分、夹具生成 | 6.x 起为 MIT |
| xunit / runner / Test.Sdk | - | Apache-2.0 / MIT | 单元测试 | |

### 外部程序
安装版（`pack/build-installer.ps1`）会把下表标「随包」的程序放进安装目录的 `tools\` 子目录，
收件人不需要另外安装任何转换工具；开发时也可以继续用系统里已装的那份。
探测顺序统一为 **设置里手填的路径 → 随包自带（`<安装目录>\tools`，可用 `QIANG_TOOLS_DIR` 改） → PATH → 常见安装目录**。
逐条许可原文随包发布在 `pack/licenses/THIRD-PARTY.txt`（安装向导第一屏就是它）。

| 程序 | 许可证 | 用途 | 是否随包 | 缺失时的行为 |
|---|---|---|---|---|
| FFmpeg（BtbN win64 GPL shared 构建） | GPL-2.0-or-later | 视频转码/压缩/提取音频/录屏(gdigrab) | 是 → `tools\ffmpeg` | 明确提示「没有检测到 FFmpeg」 |
| LibreOffice | MPL-2.0 | Word/PPT/Excel→PDF | 是 → `tools\libreoffice`（去掉 help/gallery/多余扩展） | 未装 Word 时走它 |
| 7-Zip | LGPL-2.1（含 unRAR 条款） | 解压 7z/RAR | 是 → `tools\7zip` | ZIP 用系统自带 |
| Microsoft Word | 商业 | Word→PDF COM 首选 | 否（用户自己的软件） | 无则回退 LibreOffice |
| Ghostscript | AGPL-3.0 | 压缩 PDF | 是 → `tools\gs`（`-IncludeGhostscript`；不带 vcredist/man/doc） | 独立进程 `gswin64c.exe`，压不动时会删掉产物并说明原因 |
| Everything / ES | 免费软件 | 可选搜索后端 | 否 | 回退内置托管搜索 |

> GPL/AGPL 说明：三者都只以**独立外部进程**按命令行调用，未链接、未修改、未复制其源码进本仓库，
> 不构成衍生作品。随包分发 FFmpeg 二进制即承担 GPL 的源码提供义务——安装器里附了 BtbN 构建的来源说明，
> 并按 GPL 2.0 §3(c) 提供「向获取本程序者提供对应源码的书面承诺」（源码可从上游构建页取得，见 THIRD-PARTY.txt）。
> Ghostscript 也是 AGPL-3.0，但它不构成新的义务类别：PyMuPDF 那条已经让整个程序按 AGPL-3.0 条件
> 分发了（见下面 Python 侧），所以带不带 Ghostscript 都要公开同一份源码。真要精简体积，去掉它只是省 30MB，
> 省不掉 AGPL。

## Python 侧（agent/requirements.txt）

| 组件 | 许可证 | 用途 |
|---|---|---|
| FastAPI / starlette | BSD/MIT | HTTP 服务（仅 127.0.0.1） |
| uvicorn | BSD | ASGI 服务器 |
| httpx | BSD | LLM 客户端（OpenAI 兼容） |
| python-multipart | Apache-2.0 | multipart 解析 |
| playwright | Apache-2.0 | AI 浏览器；**其 Python 包与 node 驱动随冻结产物入包，约 150MB 的 Chromium for Testing 本体刻意不带**，启动时走系统里现成的 Edge/Chrome（channel=msedge）。收件机上两个都没有时，浏览器类功能诚实降级 |
| rapidocr-onnxruntime | Apache-2.0 | 本地 OCR |
| pypdf | BSD | PDF 文本提取 |
| python-docx | MIT | 生成 DOCX |
| pdf2docx | MIT | PDF → DOCX 版面还原（表格/图片/分栏） |
| **PyMuPDF** | **AGPL-3.0 或 Artifex 商业授权（双许可）** | pdf2docx 的底层解析，进程内链接 |
| onnxruntime / opencv-python / numpy / pypinyin / PyInstaller | MIT 及各自条款 | OCR 推理与打包工具链 |

> 上表随 `tools\agent\qiang-agent.exe`（PyInstaller onedir 冻结）一起分发，收件人不需要装 Python；
> 各库的 LICENSE 原文列在包内 `licenses\THIRD-PARTY.txt`。

> **PyMuPDF 是本仓库目前唯一的进程内 copyleft 依赖，也是唯一的真问题**：
> pdf2docx 直接 `import fitz`，两者被冻结进同一个可执行体。AGPL-3.0 的传染范围因此覆盖到
> 小秘助手整体 —— 对外发出安装包即等于按 AGPL 分发，必须同时提供完整对应源码（或向 Artifex 买商业授权）。
> 已随包的说明见 `pack/licenses/LICENSE-agpl-3.0.txt` 与 `pack/licenses/THIRD-PARTY.txt` 第 5 条。
> 想退出这个义务只有两条路：换掉版面引擎（pypdfium2 + 自研重建），或不发「PDF 转 Word」这一项。

## 云服务（可选，用户自备 Key）
- 智谱 BigModel（glm-4-flash / glm-4v-flash）：OpenAI 兼容 API；Key 由用户在设置中填入，DPAPI 加密存储，仅随本机请求头发送。

## 调研过的项目（未复制代码）
bytedance/UI-TARS-desktop、microsoft/UFO、microsoft/OmniParser、browser-use/browser-use、
microsoft/playwright-mcp、RapidAI/RapidOCR、FlaUI、FFmpeg —— 架构参考见 docs/research.md。

## 桌面 Agent 能力新增（2026-09-05）涉及的外部项目

| 项目 | 许可证 | 本项目的关系 |
|---|---|---|
| voidtools Everything / ES 命令行 | 免费软件（Everything 本体）/ ES SDK 分发需遵循其条款 | **可选**搜索后端：以外部进程调用 es.exe（ArgumentList 传参），不随程序分发、不复制其代码；未安装自动回退内置托管搜索 |
| jackwener/opencli | Apache-2.0 | **可选**只读桥接：仅实现探测客户端 + 白名单命令接口（OpenCliClient），默认关闭；未复制其源码，未验证其真实命令格式（接口按文档保守实现，不猜测参数） |
| microsoft/playwright-mcp | Apache-2.0 | 仅借鉴「无障碍树快照 + 短时效引用号」的设计思想，实现为自有代码（agent/browser_agent.py），未复制源码 |
| WJZ-P/douyin-upload-mcp-skill、cjccd/multi-platform-auto-upload、DaBaoAgent/douyin-auto-publish | **AGPL-3.0 / 未知** | 仅作调研参考，**未接入、未复制任何代码**。AGPL 代码未经法律评估不得进入闭源产品；且抖音发布类能力违反本项目产品原则（只读），永远不会接入 |
| 字节跳动 UI-TARS（火山引擎 doubao-1.5-ui-tars） | 云服务 | **未接入**。曾有的「视觉独立端点 + 独立 Key」配置项已删除（2026-09-27），项目内没有任何代码向该服务发请求；未分发其模型/代码 |
