# 桌面 Agent 架构（应用管理 · UIA · 浏览器快照 · AppSkill）

> 2026-09-05 新增。本文档描述小秘助手从「工具集合」升级为「通用桌面助手」的核心机制。
> 基线审计见 docs/audit-2026-09-05.md；总架构见 docs/architecture.md（仍然有效）。

## 1. 总体架构

新增能力严格挂在既有骨架上（IQiangTool / ToolRegistry / TaskRouter / TaskExecutor / SafetyChecker 全部保留）：

```
指令（面板/语音/文件菜单）
  → TaskRouter（规则区新增 ParseAgentCommand） / LLM 路由（AgentClient 参数别名扩充）
  → SafetyChecker（风险分级，MEDIUM+ 确认）
  → ToolRegistry（96 个工具 = 原 49 + 新 47）
       ├─ 应用管理层   app.*      （Windows/AppManagement）
       ├─ 通用 UIA 层  ui.*       （UiAutomationService 扩展 IUiQueryAutomation）
       ├─ 文件检索层   file.search / file.find_folder / file.verify_path
       ├─ 浏览器快照层 browser.snapshot / click_ref / fill_ref / verify（agent/browser_agent.py）
       ├─ AppSkill 层  netmusic.* / wps.* / wechat.* / douyin.*（确定性流程 + 验证）
       └─ 可选后端     opencli.status（默认关）
  → TaskExecutor（新增 TaskStateStore 状态流转记录）
```

执行优先级铁律不变：确定性 Tool/COM/API ＞ UIA ＞ DOM/ARIA 快照 ＞ OCR ＞ 视觉模型 ＞ 坐标模拟。
视觉模型只做兜底（UIA 读不到的 Canvas/自绘控件、OCR 失败、未知应用），且每个动作仍过 SafetyChecker。

## 2. 应用发现机制（app.*）

- **ApplicationDescriptor / AppCatalog**（Core/Apps）：12 个内置应用（微信/网易云/QQ音乐/WPS/Word/explorer/chrome/edge/记事本/计算器/画图/任务管理器），每个声明 进程名 + 窗口标题关键字 + 类名 + 可执行文件名 + 开始菜单关键词 + 别名。
- **识别规则**（ApplicationResolver.Matches，不只是进程名）：
  1. 进程名命中（声明类名时还需类名匹配，防同名子窗口）；
  2. 标题关键字兜底：类名已知则必须匹配，且该窗口不能已被目录中其他应用「认领」（防 WPS 的「文档」关键词误抢 Chrome 标签页——真实冒烟发现并已修复）；
  3. 窗口枚举不到但进程在运行 → 返回 hwnd=0 的**托盘态实例**（微信 4.x 缩托盘的真实场景），启动工具会拉起 exe 让单实例应用自己带出窗口，状态工具如实报 hidden。
- **工具**：app.list（目录+安装/运行状态）、app.find（结构化 APP_NOT_FOUND/APP_AMBIGUOUS + candidates）、app.launch（幂等：已运行→激活；启动→等窗口 12s→验证→激活）、app.activate / app.focus（AttachThreadInput 抢前台，focus 额外验证）、app.window_state、app.close（WM_CLOSE 优雅关闭，MEDIUM 风险需确认；未响应窗口拒绝硬关）。
- 失败一律返回结构化错误：`error_code` ∈ APP_NOT_FOUND / APP_AMBIGUOUS / APP_NOT_INSTALLED / WINDOW_NOT_FOUND / CLOSE_FAILED，附 candidates 列表；**不允许在应用未找到时继续盲目操作**。

## 3. UI Automation 机制（ui.*）

- `IUiQueryAutomation`（独立于既有 IUiAnimation 接口，不破坏旧实现），由 UiAutomationService 实现：
  FindElements（按 名称/名称包含/控件类型/AutomationId/类名/值包含 组合条件，深度与节点数有界 2500）、Inspect（导出控件树 ≤400 节点）、ClickUiElement（Invoke/Toggle/SelectionItem → 中心点点击）、TypeInto（ValuePattern → 聚焦+键入）、SelectUiItem（ExpandCollapse+SelectionItem）、GetUiValue、按信息快照回找实时元素。
- **工具**：ui.inspect / ui.find / ui.click / ui.type / ui.select / ui.scroll / ui.hotkey / ui.wait（轮询等待控件出现，可超时取消）/ ui.verify（ui_exists / ui_value_contains / window_title_contains）。
- **多候选原则**：匹配到多个控件且未指定 index → 返回 AMBIGUOUS + 候选列表，停止并请求用户选择；一个都没有 → ELEMENT_NOT_FOUND。
- 点击/输入前先把目标窗口拉到前台（防把文字打进别的窗口——沿用既有教训）；verify_value_contains 支持操作后读回校验。
- 控件结构字段：name / control_type / automation_id / class_name / is_visible / is_enabled / bounds / value / parent_path。密码型值以「•••」遮蔽，不外泄。

## 4. 浏览器 DOM/ARIA 机制（browser.snapshot/ref）

- 参考 microsoft/playwright-mcp 的「结构化快照 + 引用号」思想，自有实现于 agent/browser_agent.py（Playwright 1.62.0，已实测版本，不假定最新 API）：
  - `/browser/snapshot`：遍历所有 frame（主 frame 优先，单 frame 失败跳过——部分失败原则），收集交互元素（a/button/input/textarea/select/video + ARIA role），每元素分配 ref（e1、e2…），字段含 ref/role/accessible_name/text/visible/enabled/bounds/frame_url；节点上限 600、文本截断 80 字符；**password 型输入框与名称含 password/token/cookie/authorization/secret 的元素整行剔除，输入框 value 永不返回**。
  - ref 由服务端签发并存储：snapshot_id + created_at + **expires_at（90 秒）**，最多保留 20 份快照。
  - `/browser/click_ref` `/browser/fill_ref`：执行前校验 快照存在→未过期→ref 有效→**当前 URL 与快照 URL 一致（fragment 不计）**→元素仍存在；任何一环失败返回 REF_EXPIRED / REF_NOT_FOUND / PAGE_CHANGED，**要求重新快照，绝不盲点**。fill_ref 对文本控件 fill、其他控件点击聚焦，可 submit=true 回车。
  - `/browser/verify`：客观验证 url_contains / 正文包含 text / selector 存在 / **video_playing**（video 元素 !paused && !ended && currentTime>0）。
- C# 工具：browser.snapshot（LOW）/ browser.find（在快照里按关键词找候选 ref，LOW）/ browser.click_ref（MEDIUM）/ browser.fill_ref（MEDIUM）/ browser.scroll（LOW）/ browser.verify（LOW）。C# 侧对 expires_at 做二次校验（可单测）。
- 既有截图/OCR/坐标点击与 vision.agent 视觉兜底**全部保留**；本层不宣称「零幻觉」，ref 失效时诚实报错。

## 5. OCR 与 Vision 兜底

- RapidOCR 本地不变；vision.agent 三级递进不变（音乐配方已抽到 NeteaseFlow 共用）。
- 视觉模型仅用于：UIA 读不到的控件、Canvas/自绘、OCR 失败、页面结构异常、未知应用辅助定位。
- 每个视觉动作仍经过：SafetyChecker（HIGH + 截图上传开关）→ 执行器 → 验证（finish 需屏幕证据、防重复、8 条止损）。最大步数 14 / 每步超时 / CancellationToken / 预算（步数）限制均在 VisionAgentTool 主循环内。
- **finish 验证只看前台窗口底部 65%**（2026-09-05 修复）：搜索框/地址栏里的任务原文回声不再能自证完成——真实事故是搜索框含任务原文导致「验证通过」而实际在放别的歌。

## 6. AppSkill 机制

- Core/Skills：IAppSkill（SkillId/ApplicationId/DisplayName/Description/RiskLevel/ExecuteAsync）+ AppSkillRegistry + AppSkillContext（Task/Parameters/Progress/Ct/Services）+ AppSkillResult（**Candidates + NeedsUserInput** 为一等公民）。
- 统一调用流程：识别应用 → 前置条件（登录墙/安装）→ 读取界面 → 定位 → 执行 → **VerifyAsync/验证步骤** → 结构化结果。不让大模型每次从零猜流程。
- 每个 Skill 以独立 ToolId 注册进 ToolRegistry（路由/LLM/菜单都能直达），风险与验证规则见第 15 节。

## 7. 任务状态机

- QiangTaskState：Received → AppLocated → TargetResolved → ActionPrepared → WaitingConfirmation → Executing → Verifying → Completed / Failed / Cancelled / NeedsUserInput。
- TaskStateStore（进程内，每任务最多 40 条流转 + 全局最近 200 条）：TaskExecutor 在收到指令、需确认、执行、结束四个节点写入（含明细）。IsTransient 判断支持后续暂停/恢复扩展。
- 不存在无限重试：视觉 Agent 8 条内被拒 ≥4 即止损；wechat.send_message 幂等守卫拒绝重复发送；重试与否由状态+错误码决定。

## 8. ActionVerifier（验证体系）

- 统一模型（Core/Actions）：ActionStep（动作+风险+Verification+Timeout+MaxRetries）与 ActionResult（Success/State/ErrorCode/CanRetry/NeedsUserInput/EvidenceFiles）。
- 验证类型（VerificationStep.Type）：process_running / window_title_contains / ui_exists / ui_text_contains / file_exists / url_contains / element_playing / none。落地实现分散在各 Skill 内的 verify 工具（netmusic.verify_playing、douyin.verify_playing、wechat.verify_message_sent、wps.verify_document、ui.verify、browser.verify）——每个动作都有对应的客观验证器，失败不伪造成功。

## 9. 微信安全流程（HIGH 边界）

```
识别微信（进程 wechat/weixin/wechatapp；托盘态如实报告）
→ 登录墙检测（OCR「扫码登录/验证码/重新登录」→ NEEDS_ATTENTION 暂停，绝不代填验证码）
→ 搜索联系人（Ctrl+F → 输入 → UIA 列表项 / OCR 左侧面板兜底）
→ 展示候选（名字 + 来源；拿不到备注/头像时明说「来源:uia/ocr」）
→ 候选不唯一 → AMBIGUOUS 停止，不猜
→ 打开聊天 → 验证（顶部 UIA 文本 / OCR 顶部条含联系人名）
→ 输入消息（UIA 最下方 Edit → 几何兜底）→ 读回草稿验证
→ 发送（wechat.send_message：SafetyChecker HIGH → 确认气泡展示完整消息
        → SentMessageGuard 幂等（同收件人+内容 120s 内拒绝重发，只存哈希）
        → UIA「发送」按钮 → Ctrl+Enter 兜底）
→ 验证聊天记录出现该消息（UIA / OCR 聊天区）；未验证通过 → 诚实报 VERIFY_FAILED，不自动重发
```

工具与风险：wechat.find_contact LOW / wechat.open_chat LOW / wechat.prepare_message MEDIUM / wechat.preview_message LOW / wechat.send_message **HIGH**（id 含 send 由 SafetyChecker 自动升级）/ wechat.verify_message_sent LOW。
不做：批量发送、无确认发送、导出 Cookie、记录密码验证码、私有协议/逆向接口。聊天内容不写日志。

## 10. WPS COM 流程

- WordComSession：Microsoft Word COM（Word.Application）优先，回退 WPS 文字（KWPS.Application）；会话缓存在进程内供多工具复用；Quit(0) 不保存退出并释放 COM。
- wps.new_word（LOW）：新建→可选写入→可选另存（目标存在直接拒绝 OVERWRITE_REFUSED，覆盖必须显式 overwrite=true 且仍需确认）→验证窗口出现/文件落盘。
- wps.open_document（LOW）：先验证路径存在（PATH_NOT_FOUND 结构化错误）→COM 打开→验证文档名。
- wps.insert_text（MEDIUM）：写→读回内容验证（VERIFY_FAILED 诚实报）；内容不写日志。
- wps.save_document（MEDIUM）：另存唯一名默认；覆盖拒绝在 COM 启动**之前**完成（不 launch Word 也能拿到明确拒绝——可无 COM 单测）。
- wps.export_pdf（LOW）：ExportAsFixedFormat→验证 PDF 存在+大小。wps.verify_document（LOW）：活动文档名/内容包含验证。
- 不执行任何宏；COM 不可用时返回「未检测到 Microsoft Word 或 WPS 文字的 COM 接口」，不伪造。

## 11. 文件管理器流程

- file.verify_path（LOW）：规范化绝对路径 + 存在性 + 类型，不猜测。
- file.find_folder（LOW）：按名称搜文件夹（Everything 优先）→ 唯一命中返回/可选直接打开；**多候选 AMBIGUOUS + needs_user_input**；无命中 PATH_NOT_FOUND。
- file.search（LOW）：query/pattern/limit/include_files/include_dirs；返回 backend / query / result_count / duration / warnings / hits（提示词要求的字段）；遵守 AllowedSearchRoots 白名单（配置后白名单外的根一律拒绝，防全盘乱扫）。
- 后端：EverythingSearchBackend（es.exe 外部进程，ArgumentList 传参、超时即杀、服务未运行/未安装 → IsAvailable=false）→ ManagedSearchBackend 回退（20 万项 / 20 秒上限、跳过重解析点、可取消）。**Everything 缺失不影响任何其他功能**。
- 与既有 file.open_folder（含「打开 D 盘的X」解析）、FileOperationPlan（后续撤销体系）兼容。

## 12. 网易云播放流程（确定性，LOW）

```
netmusic.search / netmusic.play 共用 NeteaseFlow：
语义解析 ParseSongQuery：「播放邓紫棋的唯一」→ 搜索词「唯一 邓紫棋」+ 歌名/歌手关键词分离
  （杜绝把整句任务打进搜索框——真实事故）
启动/激活（前台校验+重试）→ 点搜索框（OCR 找「搜索」占位 → 几何兜底 → Ctrl+A 清残留 → 输入 → 回车
→ 顶部词验证失败则 Ctrl+F 重试）→ OCR 结果（窗口矩形内、排除顶部 150px 与歌单/专辑/MV 卡片）
→ 纵向行合并（歌名行+歌手行上下相邻 12~42px 合并成同一候选——网易云真实排布）
→ cover/原唱/翻唱括号段剔除后再判歌手命中（「唯一(cover:邓紫棋)」不是邓紫棋在唱）
→ 候选（强=歌名+歌手全命中）
play：唯一强候选 → 自动播放（LOW 不弹确认）；多个/仅弱候选 → 返回候选让用户选，不默认播第一个
  → 双击 → 三重验证（SMTC 只作确认 + 底部播放条关键词 + WASAPI 声卡峰值>0）
netmusic.pause/next：系统媒体键（LOW）；netmusic.verify_playing：三重验证单独暴露
vision.agent 的网易云/QQ音乐任务委托同一 NeteaseFlow.TryFullRecipeAsync（含「播放全部」快车道）。
路由保障：「播放X」默认走本 Skill（泛称与抖音/视频语境除外）；规则命中的 netmusic./wechat./
douyin./wps. 等确定性 Skill 不被 LLM 路由重判（TaskExecutor.IsDeterministicSkill）。
```

## 13. 抖音只读播放流程

- douyin.open（LOW）：AI 浏览器打开 douyin.com → 验证 URL 在抖音域。
- douyin.search（MEDIUM，输入需确认）：snapshot → 找搜索框（searchbox/textbox）→ fill_ref(submit) → 等渲染 → 新快照 → 视频候选（href 含 /video/ 去重）。
- douyin.play（LOW）：必须带 snapshot_id+ref（**不默认播放第一个**）→ click_ref → verify video_playing。
- douyin.verify_playing（LOW）：video 元素 paused/ended/currentTime 三条件。
- **不存在也不允许注册**：douyin.publish / delete / auto_like / auto_comment / follow / upload（ToolFactory 不创建 + 单测锁定 + SafetyChecker 对此类 id 直接拉 CRITICAL 防御）。不调用私有接口、不绕过风控。

## 14. OpenCLI 可选接入方式

- 位置：Tools/Tools/OpenCliBridge.cs（OpenCliClient + opencli.status 工具）。
- 默认关闭（OpenCliEnabled=false）：探测返回「未启用」的诚实说明，主程序零影响；未安装同样诚实报错。
- 第一阶段只允许只读白名单命令：get_url / read_page / list_tabs / screenshot / --version / --help；ArgumentList 传参；超时/取消/输出截断 8KB；日志只记命令名不记参数。
- 不猜测其命令格式、不把自然语言翻译成 OpenCLI 命令、不自动下载安装；`opencli.status` 先探测 `--version`。许可证 Apache-2.0（见 docs/licenses.md）。
- 配置：OpenCliEnabled / OpenCliExecutablePath / OpenCliProfile / OpenCliTimeoutSeconds / AllowedDomains / AllowedApplications。

## 15. 风险等级与确认规则（第十六节落地）

| 动作 | 风险 | 确认 |
|---|---|---|
| app.launch / app.activate / app.focus / app.list / app.find / app.window_state | LOW | 否 |
| app.close | MEDIUM | 是（可能丢未保存内容） |
| ui.click / ui.type / ui.select / ui.hotkey | MEDIUM | 是 |
| ui.inspect / ui.find / ui.scroll / ui.wait / ui.verify | LOW | 否 |
| file.search / file.find_folder / file.verify_path | LOW | 否 |
| browser.snapshot / browser.find / browser.scroll / browser.verify | LOW | 否 |
| browser.click_ref / browser.fill_ref | MEDIUM | 是 |
| netmusic.search / netmusic.play / netmusic.pause / netmusic.next / netmusic.verify_playing | LOW | 否 |
| wps.new_word / wps.open_document / wps.export_pdf / wps.verify_document | LOW | 否 |
| wps.insert_text / wps.save_document | MEDIUM | 是（保存默认拒绝覆盖，覆盖需显式 overwrite=true 再确认） |
| wechat.find_contact / wechat.open_chat / wechat.preview_message / wechat.verify_message_sent | LOW | 否 |
| wechat.prepare_message | MEDIUM | 是 |
| wechat.send_message | **HIGH** | 是（确认气泡展示完整消息；幂等守卫防重复） |
| douyin.open / douyin.play / douyin.verify_playing | LOW | 否 |
| douyin.search | MEDIUM | 是 |
| douyin.publish 等发布类 | **不存在** | SafetyChecker 防御：误注册也直接 CRITICAL |

截图上传默认沿用全局设置（视觉 Agent 才用，ui.* 与 OCR 不上传）；日志脱敏沿用 FileLogger；所有外部服务调用在工具描述中明示。

## 16. 外部依赖降级策略

| 依赖 | 缺失时 |
|---|---|
| Everything（es.exe） | 自动回退托管搜索（有界枚举），warnings 提示安装 |
| OpenCLI | 默认关；未安装→探测诚实报错；内置 Playwright 能力不受影响 |
| Word/WPS COM | wps.* 返回结构化错误；既有 LibreOffice 转 PDF 回退不受影响 |
| Python Agent | browser.* / netmusic.* / wechat.*（OCR 兜底部分）明确报「请运行 scripts/dev.ps1」；app.*/ui.*/file.* 纯本地不受影响 |
| 微信/网易云/抖音 本体 | APP_NOT_FOUND / NOT_PLAYING / 页面验证失败，诚实报错不伪装 |

## 17. 已实现（本次全部编译通过、自动化测试通过）

应用管理层 7 工具 + 识别/托盘兜底；通用 UIA 9 工具 + IUiQueryAutomation；文件检索 3 工具 + Everything/托管双后端 + AllowedSearchRoots；浏览器快照/ref 6 工具 + Python 5 端点（有效期/URL 校验/敏感遮蔽/iframe/部分失败）；netmusic 5 工具（NeteaseFlow 与 vision.agent 共用配方）；wps 6 工具（COM 会话/覆盖拒绝/读回验证）；wechat 6 工具（候选/幂等/登录墙/发送验证）；douyin 4 工具（只读）；opencli 1 工具（探测）；TaskStateStore + TaskExecutor 接线；TaskRouter 新规则区；AgentClient 参数别名扩充；SafetyChecker douyin 防御。

## 18. 未实现（明确说明）

- 微信身份信息（备注/头像/账号）展示依赖 UIA 可读性：4.x 自绘界面下只有 OCR 名称，**拿不到头像/账号，工具如实标注来源**。
- wps.* 的 WordComSession 是进程内缓存：CLI 单命令模式下 new_word 与 insert_text 是两个进程，跨进程会话不延续（App 常驻模式无此问题）；跨进程文档接续需 GetActiveObject 方案（.NET 8 已移除，未做）。
- 「发送」独立指令的上下文接续（prepare 后说「发送」自动带上联系人/内容）需要对话级状态存储，本版需在一条指令里给全 contact+text。
- 抖音「搜索结果不唯一返回候选」已实现，但 douyin.play 的候选 ref 来自上一次搜索的返回值，气泡菜单式点选 UI 未做。
- ActionStep/ActionResult 目前是契约模型，Skill 内部尚未全部改为通过统一 ActionExecutor 调度（各 Skill 内联执行+验证）。

## 19. 暂缓（按提示词 P2 与产品原则）

browser-use 等复杂网页兜底（P2）；OpenCLI 网站适配器；多账号浏览器配置；更复杂 Office 自动化；多平台内容准备；用户 Chrome/Edge CDP attach（IBrowserBridge 预留，需显式授权设计）。**永久不做**：抖音发布类、微信批量发送、支付/验证码自动化。

## 20. 已知问题

- 微信 4.x UIA 读不到内容时全部退化为 OCR + 几何定位，可靠性取决于主题/分辨率；发送按钮找不到时用 Ctrl+Enter 兜底，若用户改了发送热键行为会不同（发送后验证会暴露）。
- EverythingSearchBackend 依赖 es.exe 与 Everything 主服务同机运行；es.exe 存在但服务未运行 → 返回空结果 + warning（自动回退只在 IsAvailable=false 时发生，es.exe 存在但服务挂了的情况返回空 + 警告，已记录为已知边界）。
- browser.ref 的 XPath 在 SPA 重渲染后可能失效 → 一律 REF_EXPIRED 重新快照（设计行为，非性能 bug）。
- Title 关键字识别对「认领」规则敏感：新应用需在 AppCatalog 声明 ProcessNames 才能被正确隔离。

## 21. 测试方式

自动化：`dotnet build QiangAssistant.sln`（0 错误）+ `dotnet test`（**178/178**：原 139 + 新 39，覆盖 应用识别/托盘/未运行结构化错误/窗口枚举/托管搜索命中/通配/取消/Everything 回退/AllowedSearchRoots/路径校验/文件夹多候选/快照有效期/快照查找/网易云关键词与候选过滤/自动播放唯一性/抖音解析/发布类防御/幂等守卫/哈希不存原文/微信 HIGH 确认/WPS 覆盖拒绝/OpenCLI 默认关与白名单/任务状态机/UiQuery 参数/路由新规则）+ `python -m compileall agent`（通过）+ 浏览器路由注册检查（19 条路由含 snapshot/ref 全部在册）。

**真实桌面冒烟（2026-09-05 已执行）**：
- CLI 层：tools list 96 个；app.list（12 应用）；app.find 微信托盘态命中 / wps / chrome；file.verify_path 真实目录；file.search 真实临时目录（managed 后端命中）；ui.find 未运行应用结构化错误；opencli.status。
- **浏览器 snapshot/ref 全链路**（本地测试页）：snapshot 8 元素带 ref；fill_ref 写入并经快照回读 value 一致；click_ref 点击真实生效（页面出现「下载按钮被点击」）；browser.verify 正例通过/反例正确失败；页面跳转后旧 ref 正确返回 **PAGE_CHANGED**。冒烟修复 2 个真 bug（XPath `///` 非法前缀；C# 侧 JsonElement 布尔判真）。
- **WPS COM**：wps.new_word 经 KWPS.Application 新建文档+写入+保存落盘，docx XML 内容读回一致；冒烟中修复 SaveAs2 忙拒绝（ComRetry + SaveAs 回退）。
- **网易云（search-only，未播放）**：netmusic.search 真实启动应用→搜索框→输入→回车→OCR 候选「唯一(cover:邓紫棋)」强命中。

剩余人工项：netmusic.play 实际播放、微信全链路（涉及真实发送，HIGH）、抖音真实页面。

## 22. 状态词汇表（最终交付报告使用）

已实现 / 已编译 / 已通过自动化测试 / 已通过真实桌面测试 / 仅完成接口设计 / 暂缓实现 —— 含义与「接口存在 ≠ 功能可用」原则见最终交付报告。
