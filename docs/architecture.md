# 架构说明

## 1. 总体形态

```
┌────────────────────────── Windows 桌面 ───────────────────────────┐
│  悬浮球(WPF, 76px, 置顶)                                            │
│   ├── 命令面板 / 文件菜单 / 气泡(状态+确认) / 设置 / 历史            │
│   ├── 叶片 → TargetPickerController → PickerOverlay(WS_EX_TRANSPARENT)│
│   └── 语音采集窗 → IVoiceInputProvider（微信输入法按住 Ctrl+Win 等） │
│                                                                     │
│  QiangAssistant.exe (net8.0-windows, PerMonitorV2)                 │
│   Core ← Windows(Win32/FlaUI/截图/SendInput) + Tools(FFmpeg/图片/   │
│          PDF/Office/压缩包 + 35 个 Tool) — 依赖全部走接口           │
└───────────────┬─────────────────────────────────────────────────────┘
                │ HTTP 127.0.0.1:17777（仅本机）
┌───────────────┴─────────────────────────────────────────────────────┐
│  Python Agent Service (FastAPI)                                     │
│   /llm/intent   LLM 意图路由（Key 随请求头传入，不落盘）              │
│   /browser/*    Playwright Chromium（AI 浏览器，DOM 优先）            │
│   /ocr/region   RapidOCR 本地识别                                    │
│   /doc/*        PDF→DOCX                                            │
│   /vision/step  视觉 Agent 单步（P2，UI-TARS 风格 0-1000 归一化）     │
│   /tests/*      静态托管测试页                                        │
└─────────────────────────────────────────────────────────────────────┘
```

## 2. 关键决策

### 2.1 一切能力都是 Tool
`IQiangTool`（Id/Name/Description/AcceptedTargetTypes/Risk/CanExecute/ExecuteAsync）。
UI 与 Router 只按 Id 调 `ToolRegistry`，不感知具体实现 → 换模型、换 OCR、加工具零侵入。

### 2.2 统一 Target 模型
叶片选中的任何对象都归一化为 `TargetContext`（targetType/process/hwnd/filePath/screenRect/uia*/dom*/ocrText/confidence/source）。
AI 只看 TargetContext，不关心它是哪一层识别出来的。

### 2.3 分层识别（TargetIdentifier）
L1 Win32（WindowFromPoint→GA_ROOT→进程/标题/DWM 矩形）→ L3 DOM（仅小秘自己的 Chromium，进程名匹配 + `Chrome_RenderWidgetHostHWND` 渲染子窗口矩形标定物理↔CSS 比例，不依赖任何 DPI 假设）→ L2 UIA（FlaUI UIA3 FromPoint，控件 rect≈整窗时归为窗口级）→ 桌面/任务栏 → ScreenRegion（交给 OCR）。
Overlay 窗口带 `WS_EX_TRANSPARENT`，对 WindowFromPoint/UIA 完全穿透，不会自己挡住目标。

### 2.4 执行优先级（产品原则的代码化）
TaskRouter（规则）与 LLM 路由都只能输出 ToolRegistry 里注册的工具；
浏览器工具全部走 DOM（selector/可见文本），桌面工具优先 UIA ValuePattern/InvokePattern，
SendInput 只是最后兜底。OCR/视觉只在 ScreenRegion 或用户明确要求时使用。

### 2.5 安全确认
`SafetyChecker.EvaluateRisk`：工具基础风险 + 参数升级（overwrite/delete/send）+ 类别升级（pay/publish→CRITICAL）。
`BallController.Confirm` → 非激活气泡按钮（确认执行/取消，120s 超时=取消）。
TaskExecutor 是唯一执行入口：解析 → 风险 → 确认 → 执行(进度) → 结果气泡(打开文件/文件夹) → 历史。

### 2.6 进程模型与可靠性
- 单实例 Mutex；Agent 服务由 App 自动拉起（找不到 python/server.py 时优雅降级并记录）。
- Playwright 上下文死亡自动重建（`get_context` 探活）。
- FFmpeg 录屏进程：stdout/stderr 持续排空（防缓冲写满卡死、防继承管道挂住调用方），停止用 stdin 'q' + 超时强杀。
- 所有工具输出新文件 + 唯一名（FileNameGenerator），批量重命名先全量规划再执行。

### 2.7 密钥与日志
API Key 只存 DPAPI(`CryptProtectData`, CurrentUser)。日志统一走 FileLogger：
注册过的密钥自动打码、Authorization/Bearer 正则打码、保留 7 天。历史记录不含密钥字段。

## 3. GUI 细节备忘
- 悬浮球命中分区：叶(右上 42..80,0..36)＞上半(语音)＞球体(移动/面板)；拖动阈值 8 物理像素。
- 面板/气泡定位：优先小秘右侧，溢出左移；面板打开时气泡放另一侧防重叠；用 DesiredSize 兜底未显示窗口的测量。
- 命令面板与目标面板均不随失焦关闭（避免输入中途丢指令），Esc/提交关闭。
- 输入到窗口：先按中心点 FromPoint 命中元素并**校验属于目标窗口**（native handle root 或进程比对），
  被遮挡时自动把目标窗口拉回前台重试——防止把文字写进别的应用（GUI 验收中发现的真实问题）。

## 4. 测试策略
- 单元：路由规则、文件类型、TargetContext、风险、文件名、批量重命名、ToolRegistry、FFmpeg 参数、设置/历史/日志。
- CLI 冒烟：`scripts/test.ps1`（真实执行图片/视频/解压/长图）。
- GUI 验收：`tools/gui.ps1`（SendInput）+ Cli `win.screenshot` 截图比对；18 项结果见 README。
