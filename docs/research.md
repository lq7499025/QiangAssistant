# 参考项目调研笔记（编码前完成）

> 原则：研究架构 ≠ 复制代码。以下只保留对本项目「Tool > DOM > UIA > Vision」分层设计有用的要点。

## 1. bytedance/UI-TARS-desktop
- 核心抽象：`GUIAgent<T extends Operator>` + Operator 只需实现 `screenshot()` / `execute()` 两方法 —— 我们据此设计了 `IComputerVisionAgent`（Observe/Plan/ExecuteAction/Evaluate）与 python `/vision/step`（每步一决策，C# 执行）。
- Agent Loop：截图(base64+物理分辨率) → 指令+action space+最近 5 帧截图 → 模型输出 `click(start_box='(x,y)')` → operator.execute → 直到 finish（默认 max 25 步）。
- **坐标 0-1000 归一化**，执行时经 `factors × devicePixelRatio` 映射回物理像素 —— 与屏幕缩放解耦是关键设计；`/vision/step` 采用了同样的归一化约定。
- 输出三段式：reflection / thought / action，Parser 同时给原始串与结构化结果。

## 2. microsoft/UFO
- 双 Agent：HostAgent（选应用/编排）+ AppAgent（应用内 ReAct）。
- **UIA+Vision 混合**：优先 UIA/Win32/COM 拿控件清单（类型/名称/bbox）注入 prompt，视觉只兜底非标准控件 —— 与我们「DOM/UIA 优先、视觉兜底」同构。
- 控件清单注入 prompt 让模型引用控件而非猜坐标；执行也优先原生 API，退化才模拟点击。

## 3. microsoft/OmniParser（参考）
- 纯视觉：截图 → YOLO 图标检测 bbox → caption 模型给每个元素描述 → 输出「编号化元素清单」，LLM 按 id 引用（"click element 7"）。
- 启示：Vision 层输出**带编号的可交互元素表**而非裸坐标，与 UIA 层动作语法保持同构。

## 4. browser-use/browser-use
- BrowserSession 对象模型 + Tool/Action 注册 + agent loop；页面交互元素序列化后供 LLM 决策。
- 我们取其「session 常驻 + 可登录」思路：Playwright persistent profile（可登录网站），能力以 REST 暴露给 C#。

## 5. microsoft/playwright-mcp
- 用 **accessibility tree 快照**（ref/role/name）而非截图操作浏览器，click/type 用 ref 引用。
- 我们取其「结构化引用」思想：`element_at_point` 返回唯一 CSS selector + 文本 + 层级路径，
  `click_dom` 支持 selector 或可见文本两种引用。

## 6. RapidAI/RapidOCR
- 最小调用：`from rapidocr_onnxruntime import RapidOCR; result, elapse = engine(img_bytes)`
- 返回 `[box(四点), text, score]`，支持 bytes/numpy/路径 —— `/ocr/region` 直接映射为
  `{text, score, box}` 列表；本地推理，图片不出本机。

## 7. FlaUI
- `automation.FromPoint(System.Drawing.Point)`；`element.Properties.BoundingRectangle`（System.Drawing.Rectangle）；
  模式：`el.Patterns.Value.Pattern.SetValue(text)`、`Invoke/Toggle`；TreeWalker 经 `automation.TreeWalkerFactory.GetRawViewWalker()`。
- 注意：Win11 新版记事本（WinUI3）窗口级可用、控件树枚举受限；ValuePattern 写入与焦点+键入的兜底都要做。

## 8. FFmpeg
- 压缩：CRF 恒定质量 或 目标体积（码率 = MB×8192/时长 - 音频 128k，maxrate 1.45x）。
- 录屏：`-f gdigrab -framerate 30 -i desktop -c:v libx264 -preset veryfast -crf 23 -pix_fmt yuv420p -movflags +faststart`；stdin 写 'q' 优雅停止。
- 子进程管道必须持续排空 stdout/stderr（否则缓冲写满卡死、并挂住父进程）。

## 9. 微信输入法（WeType）语音
- Windows 版语音输入 = **按住 Ctrl+Win 说话**（可在其设置改键）。
- 据此把语音 Provider 做成「按住式」：长按小秘 → 按下并保持组合键；松开小秘 → 松开组合键；
  转写文字由输入法直接键入我们的采集框。
