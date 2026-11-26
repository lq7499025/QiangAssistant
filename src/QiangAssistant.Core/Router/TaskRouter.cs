using System.Text.RegularExpressions;

namespace QiangAssistant.Core;

/// <summary>
/// 规则版 Task Router：离线兜底，覆盖 MVP 高频指令。
/// LLM 路由在 Agent 服务可用时优先使用（见 App 的 TaskExecutor），本类始终保留。
/// </summary>
public sealed partial class TaskRouter
{
    private readonly ToolRegistry _tools;

    public TaskRouter(ToolRegistry tools) => _tools = tools;

    public ParsedIntent? Parse(string? text, List<TargetContext> targets, List<string> files)
    {
        text = text?.Trim() ?? "";
        var firstFile = files.Count > 0 ? files[0] : targets.Select(t => t.FilePath).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));
        var category = firstFile is null ? (FileCategory?)null : FileTypes.Detect(firstFile);

        ParsedIntent? intent = null;

        // ===== 带目标的动作 =====
        if (files.Count > 0 || firstFile is not null)
            intent = ParseWithFile(text, firstFile!, category!.Value, files);
        intent ??= ParseWithScreenTarget(text, targets);

        // ===== 浏览器 / 系统指令（无文件） =====
        intent ??= ParseBrowserCommand(text, targets);
        intent ??= ParseSystemCommand(text);
        intent ??= ParseAssistantCommand(text);

        if (intent is null) return null;
        intent.ToolId = _tools.TryGet(intent.ToolId) is null ? "" : intent.ToolId;
        if (intent.ToolId == "") return null;

        intent.Say = BuildSay(intent, targets, firstFile, files);
        return intent;
    }

    // ---------- 有文件参与 ----------

    private ParsedIntent? ParseWithFile(string text, string file, FileCategory cat, List<string> files)
    {
        var sizeMb = MatchSizeMb(text);
        var multi = files.Count > 1;
        var name = Path.GetFileName(file);

        // 解压
        if (IsMatch(text, @"解压|解压缩|提取压缩包|unzip"))
        {
            var sub = IsMatch(text, @"新文件夹|子文件夹|新目录");
            return new ParsedIntent
            {
                ToolId = sub ? "file.unzip.subfolder" : "file.unzip.here",
                Parameters = new() { ["files"] = files },
            };
        }

        // 打包
        if (cat == FileCategory.Folder && IsMatch(text, @"打包|压缩包|zip")) return new() { ToolId = "file.zip", Parameters = new() { ["files"] = files } };

        // 重命名
        if (IsMatch(text, @"重命名|rename"))
        {
            var pattern = MatchRenamePattern(text) ?? "{原名}_{序号}";
            return new() { ToolId = "file.batch.rename", Parameters = new() { ["files"] = files, ["pattern"] = pattern } };
        }

        // 提取音频
        if (IsMatch(text, @"提取(音频|声音|音乐)|音频提取")) return new() { ToolId = "file.video.extract_audio", Parameters = new() { ["file"] = file } };

        // ===== 音频：变速 → 音量 → 压缩 → 转格式（顺序即优先级） =====
        if (cat is FileCategory.Audio)
        {
            var audioSpeed = System.Text.RegularExpressions.Regex.Match(text, @"(\d+(?:\.\d+)?)\s*倍(速)?");
            if (audioSpeed.Success && IsMatch(text, @"倍速|加速|放慢|变快|变慢|调(快|慢)"))
                return new() { ToolId = "file.audio.speed", Parameters = new() { ["file"] = file, ["speed"] = audioSpeed.Groups[1].Value } };

            if (IsMatch(text, @"降噪|去噪|消除.{0,4}噪|背景噪声|底噪"))
            {
                var st = System.Text.RegularExpressions.Regex.Match(text, @"降噪.{0,4}(\d{2})");
                return new()
                {
                    ToolId = "file.audio.denoise",
                    Parameters = new() { ["file"] = file, ["strength"] = st.Success ? st.Groups[1].Value : null },
                };
            }

            // 音频语境下不需要主语：「太小了」只可能是音量（视频里它可能是分辨率，所以那边不这么写）
            if (IsMatch(text, VolumeSayPattern) || IsMatch(text, @"太(小|轻|响)"))
            {
                var p = new Dictionary<string, object?> { ["file"] = file };
                if (MatchGainDb(text) is { } g) p["gainDb"] = g;
                else p["normalize"] = true;
                return new() { ToolId = "file.audio.volume", Parameters = p };
            }

            if (IsMatch(text, @"压缩|压小|压到|减小体积|瘦身"))
                return new()
                {
                    ToolId = "file.audio.compress",
                    Parameters = new() { ["file"] = file, ["targetKB"] = MatchAudioTargetKB(text) },
                };

            var afmt = MatchAudioFormat(text);
            if (afmt is not null)
            {
                var kb = System.Text.RegularExpressions.Regex.Match(text, @"(\d{2,3})\s*k(?:bps)?\b");
                return new()
                {
                    ToolId = "file.audio.convert",
                    Parameters = new()
                    {
                        ["file"] = file,
                        ["format"] = afmt,
                        ["bitrateKbps"] = kb.Success ? kb.Groups[1].Value : null,
                    },
                };
            }
        }

        // ===== 视频复合处理：两个以上操作 → 一次执行（如「降噪然后加大音量再压缩到100M」） =====
        if (cat is FileCategory.Video)
        {
            var ops = ParseVideoOps(text);
            if (ops.Count >= 2)
            {
                return new()
                {
                    ToolId = "file.video.process",
                    Parameters = new() { ["file"] = file, ["ops"] = System.Text.Json.JsonSerializer.SerializeToElement(ops, Json.Compact) },
                    Say = $"组合处理 {ops.Count} 项操作，一次完成。",
                };
            }

            // 旋转/镜像
            if (IsMatch(text, @"旋转|翻转|镜像|竖屏|横屏(变|转)?竖"))
            {
                var mode = IsMatch(text, "镜像|水平翻") ? "hflip"
                    : IsMatch(text, "垂直翻|上下翻") ? "vflip"
                    : IsMatch(text, "180") ? "180"
                    : IsMatch(text, "逆时针|左转|向左") ? "ccw90"
                    : "cw90"; // 旋转/顺时针/右转 默认顺时针90
                return new() { ToolId = "file.video.rotate", Parameters = new() { ["file"] = file, ["mode"] = mode } };
            }

            // 单项分辨率/帧率调整（复合已由上面接管）
            var singleScale = System.Text.RegularExpressions.Regex.Match(text, @"(360|480|720|1080|1440|2160)\s*p|(分辨率|尺寸).{0,6}(360|480|720|1080|1440|2160)");
            var singleFps = System.Text.RegularExpressions.Regex.Match(text, @"(\d{2})\s*帧|(帧率).{0,4}(\d{2})");
            if (singleScale.Success || singleFps.Success)
            {
                var ops2 = new List<Dictionary<string, object?>>();
                if (singleScale.Success)
                {
                    var hs = System.Text.RegularExpressions.Regex.Matches(singleScale.Value, @"(360|480|720|1080|1440|2160)");
                    if (hs.Count > 0) ops2.Add(new() { ["action"] = "scale", ["height"] = hs[0].Groups[1].Value });
                }
                if (singleFps.Success)
                {
                    var m = System.Text.RegularExpressions.Regex.Match(singleFps.Value, @"(\d{2})");
                    if (m.Success) ops2.Add(new() { ["action"] = "fps", ["fps"] = m.Groups[1].Value });
                }
                if (ops2.Count > 0)
                    return new()
                    {
                        ToolId = "file.video.process",
                        Parameters = new() { ["file"] = file, ["ops"] = System.Text.Json.JsonSerializer.SerializeToElement(ops2, Json.Compact) },
                    };
            }
        }

        // 截取：「截取前 15 秒」「从 10 秒到 30 秒」「00:30 到 01:15」「去掉前 5 秒」「去掉最后 10 秒」（视频与音频同一套说法）
        if (cat is FileCategory.Video or FileCategory.Audio && IsMatch(text, @"截取|裁剪|剪(辑|出|一段)|切出|(去掉|删(掉|除)|剪掉)\s*(前|开头|最后|结尾|末尾)?\s*(\d+(?:\.\d+)?\s*秒|\d{1,2}:\d{2}(:\d{2})?)"))
        {
            var p = new Dictionary<string, object?>();
            var fromTo = System.Text.RegularExpressions.Regex.Match(text, @"(?:从\s*)?([\d:．.]+)\s*秒?\s*到\s*([\d:．.]+)");
            var dropLast = System.Text.RegularExpressions.Regex.Match(text, @"(?:去掉|删(?:掉|除)|剪掉)\s*(?:最后|结尾|末尾)\s*(\d+(?:\.\d+)?)\s*秒");
            var dropPrefix = System.Text.RegularExpressions.Regex.Match(text, @"(?:去掉|删(?:掉|除)|剪掉)\s*前?\s*(\d+(?:\.\d+)?)\s*秒");
            var firstN = System.Text.RegularExpressions.Regex.Match(text, @"(?:^|[^\d:.])(前|开头)\s*(\d+(?:\.\d+)?)\s*秒");
            if (fromTo.Success)
            {
                p["file"] = file;
                p["startSec"] = ParseTimeSeconds(fromTo.Groups[1].Value)?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? fromTo.Groups[1].Value;
                p["endSec"] = ParseTimeSeconds(fromTo.Groups[2].Value)?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? fromTo.Groups[2].Value;
            }
            else if (dropLast.Success)
            {
                p["file"] = file;
                p["trimEndSec"] = dropLast.Groups[1].Value;
            }
            else if (dropPrefix.Success)
            {
                p["file"] = file;
                p["startSec"] = dropPrefix.Groups[1].Value;
            }
            else if (firstN.Success)
            {
                p["file"] = file;
                p["durationSec"] = firstN.Groups[2].Value;
            }
            else
            {
                p["file"] = file; // 有了触发词但没有时间 → 工具内给出友好的用法提示
            }
            if (cat is FileCategory.Video && IsMatch(text, @"精确|帧级")) p["accurate"] = true;
            return new() { ToolId = cat is FileCategory.Audio ? "file.audio.trim" : "file.video.trim", Parameters = p };
        }

        // 视频降噪
        if (cat is FileCategory.Video && IsMatch(text, @"降噪|去噪|消除.{0,4}噪(音|声)|背景(音)?噪声"))
            return new() { ToolId = "file.video.denoise", Parameters = new() { ["file"] = file } };

        // 视频音量/响度（在压缩规则之前，防「大」被误路由）
        if (cat is FileCategory.Video && IsMatch(text, VolumeSayPattern))
        {
            var normalize = IsMatch(text, @"(音量|响度)(标准化|统一|均衡)");
            var p = new Dictionary<string, object?> { ["file"] = file, ["normalize"] = normalize };
            if (!normalize && MatchGainDb(text) is { } g) p["gainDb"] = g;
            return new() { ToolId = "file.video.volume", Parameters = p };
        }

        // 视频压缩（含目标体积）
        if ((cat is FileCategory.Video && IsMatch(text, @"压缩|压小|压到|压至|减小体积")) || IsMatch(text, @"压缩.{0,12}(视频|mp4|mov|mkv)"))
            return new() { ToolId = "file.video.compress", Parameters = new() { ["file"] = file, ["targetSizeMB"] = sizeMb } };

        // 图片压缩（无损优先：提到「无损/不损画质/保持画质」时走无损）
        // 「压缩成图片」这种带格式字样的说法不分文件类型，但 PDF 说这句话的意思是「整本转图片再压」，
        // 得让给下面的 PDF 分支——图片工具解不开 PDF，接了必然失败。
        var notPdf = cat is not FileCategory.Pdf;
        var losslessRequested = IsMatch(text, @"无损|不损失?画质|保持画质|不降低画质");
        if (notPdf && (cat is FileCategory.Image && losslessRequested || IsMatch(text, @"无损压缩.{0,10}(图片|图|png|webp)")))
            return new() { ToolId = "file.image.compress.lossless", Parameters = new() { ["files"] = files } };
        if (notPdf && ((cat is FileCategory.Image && IsMatch(text, @"压缩|压小|减小|瘦身")) || IsMatch(text, @"压缩.{0,10}(图片|图|jpg|jpeg|png|webp)")))
            return new() { ToolId = "file.image.compress", Parameters = new() { ["files"] = files, ["quality"] = MatchPercent(text) ?? 75 } };

        // 图片转格式
        var fmt = MatchImageFormat(text);
        if (fmt is not null && cat is FileCategory.Image or FileCategory.Other)
            return new() { ToolId = $"file.image.convert.{fmt}", Parameters = new() { ["files"] = files } };

        // 视频/文件转格式
        var vfmt = MatchVideoFormat(text);
        if (vfmt is not null && cat is FileCategory.Video)
            return new() { ToolId = "file.video.convert", Parameters = new() { ["file"] = file, ["format"] = vfmt } };

        // ===== 电子书：只有 EPUB 能本机解析，mobi/azw3/fb2 不给假路由（菜单里是灰显行） =====
        if (cat is FileCategory.Ebook &&
            string.Equals(Path.GetExtension(file), ".epub", StringComparison.OrdinalIgnoreCase))
        {
            if (IsMatch(text, @"信息|简介|出版社|作者|谁写|多少章|多少字|字数|几章"))
                return new() { ToolId = "file.ebook.info", Parameters = new() { ["file"] = file } };
            if (IsMatch(text, @"每章|一章一|分章|按章|逐章"))
                return new() { ToolId = "file.epub_to_txt", Parameters = new() { ["file"] = file, ["split"] = "chapters" } };
            if (IsMatch(text, @"(转|存|导出|输出|变成|改|抽)\s*(成|为|到|取)?\s*(txt|文本|纯文本|文字版)|转文本|提取文字"))
                return new() { ToolId = "file.epub_to_txt", Parameters = new() { ["file"] = file, ["split"] = "single" } };
            if (IsMatch(text, @"pdf"))
                return new() { ToolId = "file.epub_to_pdf", Parameters = new() { ["file"] = file } };
        }

        // 长图
        if (IsMatch(text, @"长图"))
            return new()
            {
                ToolId = cat is FileCategory.Pdf ? "file.pdf_to_long_image" : "file.word_to_long_image",
                Parameters = new() { ["file"] = file },
            };

        // CSV ↔ Excel（.csv 归在 Excel 类别里，先按扩展名分诊，否则会被「转 pdf」之外的规则漏掉）
        var isCsv = string.Equals(Path.GetExtension(file), ".csv", StringComparison.OrdinalIgnoreCase);
        if (cat is FileCategory.Excel && isCsv && IsMatch(text, @"转\s*(成|为|到)?\s*(xlsx|excel|表格)|生成\s*excel"))
            return new() { ToolId = "file.csv_to_xlsx", Parameters = new() { ["file"] = file } };
        if (cat is FileCategory.Excel && !isCsv && IsMatch(text, @"转\s*(成|为|到)?\s*csv|导出\s*csv"))
            return new() { ToolId = "file.excel_to_csv", Parameters = new() { ["file"] = file } };

        // Word/PPT/Excel → PDF
        if (cat is FileCategory.Word or FileCategory.Ppt or FileCategory.Excel && IsMatch(text, @"转?\s*(成|为|到)?\s*pdf"))
            return new()
            {
                ToolId = cat is FileCategory.Word ? "file.word_to_pdf" : "file.office_to_pdf",
                Parameters = new() { ["file"] = file },
            };

        // PDF → Word
        if (cat is FileCategory.Pdf && IsMatch(text, @"word|docx"))
            return new() { ToolId = "file.pdf_to_word", Parameters = new() { ["file"] = file } };

        // PDF 页级操作（阶段 3-A）：话术里的页码写法交给 PdfOps.ResolvePages 解释
        if (cat is FileCategory.Pdf)
        {
            var pages = MatchPageSpec(text);
            // 极速工具箱要排在通用「水印」「压缩」规则前面，否则会被加水印/普通压缩吃掉
            if (IsMatch(text, @"拉伸|铺满|放大铺满"))
                return new() { ToolId = "file.pdf.fast.stretch", Parameters = new() { ["file"] = file } };
            if (IsMatch(text, @"去水印|去掉水印|去除水印|水印.{0,3}(去掉|去除|清除)"))
                return new() { ToolId = "file.pdf.fast.watermark", Parameters = new() { ["file"] = file } };
            if (IsMatch(text, @"解除密码|去除密码|去掉密码|解锁密码|所有者密码|权限密码"))
                return new() { ToolId = "file.pdf.fast.unlock", Parameters = new() { ["file"] = file } };
            if (IsMatch(text, @"压缩|压小|瘦身") && IsMatch(text, @"图片|栅格|图像"))
                return new() { ToolId = "file.pdf.fast.compress", Parameters = new() { ["file"] = file } };
            // 「拆成」单独不算——「拆成图片」是转图，不是按页拆；同理「逐页存成图片」也不该拆成 N 个 PDF
            if (!IsMatch(text, @"图|png|jpg|jpeg|webp")
                && IsMatch(text, @"拆分|拆开|拆页|逐页|分成?单页|每页(一|1)个|一页一|拆成\s*(单页|多页|几页|\d+\s*页)"))
                return new() { ToolId = "file.pdf_split", Parameters = new() { ["file"] = file } };
            if (pages is not null && IsMatch(text, @"删除|删掉|去掉|移除|不要"))
                return new()
                {
                    ToolId = "file.pdf_remove_pages",
                    Parameters = new() { ["file"] = file, ["pages"] = pages },
                };
            if (pages is not null && IsMatch(text, @"提取|抽出|只要|只留|单独|挑出"))
                return new()
                {
                    ToolId = "file.pdf_extract_pages",
                    Parameters = new() { ["file"] = file, ["pages"] = pages },
                };
            if (IsMatch(text, @"页码"))
                return new() { ToolId = "file.pdf_page_numbers", Parameters = new() { ["file"] = file } };
            if (IsMatch(text, @"水印"))
                return new()
                {
                    ToolId = "file.pdf_watermark",
                    Parameters = new() { ["file"] = file, ["text"] = MatchWatermarkText(text) },
                };
            if (IsMatch(text, @"(转|存|导出|输出|变成)\s*(成|为|到)?\s*(图|图片|png|jpg|jpeg|webp)|(每页|逐页).{0,6}图"))
                return new()
                {
                    ToolId = "file.pdf_to_images",
                    Parameters = new() { ["file"] = file, ["pages"] = pages ?? "" },
                };
        }

        // PDF 压缩
        if (cat is FileCategory.Pdf && IsMatch(text, @"压缩|压小"))
            return new() { ToolId = "file.pdf_compress", Parameters = new() { ["file"] = file, ["targetSizeMB"] = sizeMb } };

        // 打开
        if (IsMatch(text, @"^打开(文件|它|这个)"))
            return new() { ToolId = "file.open_file", Parameters = new() { ["file"] = file } };
        if (IsMatch(text, @"打开(所在)?(目录|文件夹)"))
            return new() { ToolId = "file.open_folder", Parameters = new() { ["file"] = file } };

        // 仅拖入文件无指令 → 让 UI 弹菜单（返回 null）
        return null;
    }

    // ---------- 屏幕目标 ----------

    private ParsedIntent? ParseWithScreenTarget(string text, List<TargetContext> targets)
    {
        var target = targets.Count > 0 ? targets[0] : null;

        // 输入文字到控件/窗口
        var input = MatchInputText(text);
        if (input is not null)
        {
            if (target?.TargetType == TargetType.BrowserElement || target?.DomTag is not null)
                return new() { ToolId = "browser.input_dom", Parameters = new() { ["text"] = input }, TargetIndex = 0 };
            return new() { ToolId = "win.input_text", Parameters = new() { ["text"] = input }, TargetIndex = 0 };
        }

        // OCR 读取
        if (IsMatch(text, @"读取.{0,6}?文字|识别.{0,6}?文字|读一下|ocr"))
            return new()
            {
                ToolId = target?.TargetType == TargetType.Window ? "ocr.read_window_text" : "ocr.read_region_text",
                TargetIndex = 0,
            };

        // 点击
        if (IsMatch(text, @"点击|单击|点一下"))
        {
            if (target?.TargetType == TargetType.BrowserElement || (target?.ProcessName is "chrome" or "msedge" && target?.DomTag is null))
                return new() { ToolId = "browser.click_dom", TargetIndex = 0 };
            if (target is not null)
                return new() { ToolId = "win.click_element", TargetIndex = 0 };
        }

        // 下载图片
        if (IsMatch(text, @"下载(这张|这个|该)?(图片|图)|把(这张|这个)图(片)?下载"))
            return new() { ToolId = "browser.download_image", TargetIndex = 0 };

        // 关闭/聚焦窗口
        if (IsMatch(text, @"^(聚焦|激活|切到|切换到|前台)") && target is not null)
            return new() { ToolId = "win.focus_window", TargetIndex = 0 };

        return null;
    }

    // ---------- 浏览器 ----------

    private ParsedIntent? ParseBrowserCommand(string text, List<TargetContext> targets)
    {
        var url = MatchUrl(text);
        if (url is not null)
            return new() { ToolId = "browser.open_url", Parameters = new() { ["url"] = url } };

        var q = MatchSearch(text);
        if (q is not null)
            return new() { ToolId = "browser.open_url", Parameters = new() { ["url"] = $"https://www.bing.com/search?q={Uri.EscapeDataString(q)}" } };

        if (IsMatch(text, @"找(到)?(页面|网页)?(里|中|上)?(的)?(所有|全部)?图片|列出(页面)?图片"))
            return new() { ToolId = "browser.find_images", Parameters = new() { ["limit"] = 50 } };

        if (IsMatch(text, @"打开 ?(ai ?浏览器|ai浏览器)")) return new() { ToolId = "browser.open_url", Parameters = new() { ["url"] = "about:blank" } };
        if (IsMatch(text, @"(返回|后退)(一?页)?")) return new() { ToolId = "browser.back" };
        if (IsMatch(text, @"(前进)(一?页)?")) return new() { ToolId = "browser.forward" };
        if (IsMatch(text, @"新(建)?(标签页|tab)")) return new() { ToolId = "browser.new_tab" };

        if (IsMatch(text, @"读取(页面|网页|正文|内容)|总结(这个)?页面"))
            return new() { ToolId = "browser.extract_text" };

        return null;
    }

    // ---------- 系统 ----------

    private ParsedIntent? ParseSystemCommand(string text)
    {
        if (LocalFolderCommandParser.TryParse(text) is { } folderPath)
            return new ParsedIntent
            {
                ToolId = "file.open_folder",
                Parameters = new() { ["path"] = folderPath },
                Say = $"准备打开文件夹 {folderPath}。",
            };

        // ===== 桌面 Agent 规则（在应用启动与视觉复合规则之前） =====
        var agentIntent = ParseAgentCommand(text);
        if (agentIntent is not null) return agentIntent;

        if (IsMatch(text, @"停止录屏|结束录屏|stop recording")) return new() { ToolId = "win.stop_recording" };
        if (IsMatch(text, @"开始录屏|启动录屏|录屏")) return new() { ToolId = "win.start_recording" };
        if (IsMatch(text, @"截图|截屏")) return new() { ToolId = "win.screenshot" };

        // ---- 网页域复合任务 → DOM 快车道（一次快照一次规划，本地连着做）----
        // 排在应用名匹配之前：「打开抖音网页版，播放罗永浩最新的视频」里也带应用名，
        // 走 app 分支会被判成桌面视觉循环、每步都截图重算——用户嫌慢就是这个原因。
        // 发布/发送/提交那一下由 browser_agent 的工具层硬拦，所以这里不必把这类词排除。
        var webSite = IsMatch(text, @"浏览器|网页|网站|网址|https?://|douyin\.com|bilibili\.com|b站|哔哩|抖音|小红书|微博|知乎|优酷|腾讯视频|爱奇艺|淘宝|京东");
        var webMultiStep = IsMatch(text, @"(然后|再|接着|并|之后|顺便)|((搜索|搜|找|点开|点击|打开|播放|放|看|输入|填|翻页).{1,30})");
        if (webSite && webMultiStep && !IsMatch(text, @"客户端|电脑版|桌面版|软件|删除|卸载|支付|转账|格式化|重装"))
            return new()
            {
                ToolId = "browser.run_steps",
                Parameters = new() { ["task"] = text },
                Say = $"准备在内置浏览器里连着做：{text}",
            };

        var app = MatchAppName(text);
        if (app is null && IsMatch(text, @"^(打开|启动|开一下|开个?)\s*\S{1,12}[。.，,！!]?$"))
        {
            // 目录化应用：别名（微信/网易云/WPS…）命中 AppCatalog → 走 app.launch（启动+等窗+激活+验证）
            var m2 = Regex.Match(text, @"^(?:打开|启动|开一下|开个?)\s*(?<name>[\w\u4e00-\u9fa5·]{1,12}?)(?:浏览器|应用|软件)?[。.，,！!]?$");
            var desc = m2.Success ? AppCatalog.Find(m2.Groups["name"].Value.Trim()) : null;
            if (desc is not null)
                return new() { ToolId = "app.launch", Parameters = new() { ["app"] = desc.AppId }, Say = $"准备启动 {desc.DisplayName}。" };
        }
        if (app is not null)
        {
            // 复合任务（打开应用后还要搜索/播放/输入等）→ 视觉 Agent 顺序执行
            var compound = IsMatch(text, @"(然后|再|接着|并|之后|顺便)|((放|播放|搜|搜索|找|输入|写).{1,24})");
            if (compound && IsMatch(text, @"(放|播放|搜|搜索|找|点|输入|写)"))
                return new() { ToolId = "vision.agent", Parameters = new() { ["task"] = text }, Say = $"准备顺序执行：{text}" };
            return new() { ToolId = "win.launch_app", Parameters = new() { ["app"] = app } };
        }

        // 播放/搜索类复合任务
        if (IsMatch(text, @"((打开|启动|开).{0,16}(抖音|浏览器|b站|哔哩|网易云音乐|网易云|qq音乐|优酷|腾讯视频|爱奇艺).{0,30}(播放|放|搜|找|看))")
            || (IsMatch(text, @"(播放|放)一?[首支个]?.{1,30}") && !IsMatch(text, @"删除|卸载|支付|转账|格式化"))
            || IsMatch(text, @"(搜索|搜一下|找).{1,24}(并|然后|再)?(播放|打开)"))
            return new() { ToolId = "vision.agent", Parameters = new() { ["task"] = text }, Say = $"准备顺序执行：{text}" };

        return null;
    }

    /// <summary>
    /// 桌面 Agent 指令：网易云确定性播放 Skill、微信（发送 HIGH）、WPS 文档、抖音只读、找文件/文件夹。
    /// 金钱类词（红包/转账/支付）一律不匹配微信规则；抖音只读不含任何发布类路由。
    /// </summary>
    internal ParsedIntent? ParseAgentCommand(string text)
    {
        // ---- 「播放X」未点名应用 → 默认网易云确定性流程（真实事故：走 vision.agent 把整句任务打进搜索框）----
        var bare = Regex.Match(text, @"^(?:帮我|给我|我想|我要|来)?(?:播放|放|听)(?:一?首|一下)?\s*(?<q>[\w\u4e00-\u9fa5·]{2,30})$");
        if (bare.Success)
        {
            var q = bare.Groups["q"].Value.Trim();
            var isGenericWord = q is "音乐" or "歌曲" or "歌" or "这个" or "那个" or "一下";
            if (!isGenericWord && !IsMatch(text, @"抖音|b站|哔哩|视频|MV|电影"))
                return new() { ToolId = "netmusic.play", Parameters = new() { ["task"] = text }, Say = $"准备搜索并播放「{q}」（识别歌手与歌名，唯一强匹配自动播放）…" };
        }

        // ---- 网易云：确定性 Skill 优先于视觉循环（同域 QQ 音乐仍走 vision.agent 配方） ----
        if (IsMatch(text, @"网易云") && IsMatch(text, @"播放|放一?首|搜|找"))
            return new() { ToolId = "netmusic.play", Parameters = new() { ["task"] = text }, Say = "准备用确定性流程在网易云搜索并播放…" };

        // ---- 微信（涉及钱的一律不接） ----
        if (IsMatch(text, @"微信|给.{1,12}(发|告诉|回复)|确认发送") && !IsMatch(text, @"红包|转账|支付|退款|收款|打款"))
        {
            // 第二段确认：确认发送 / 确认发送给X（模糊匹配后用户核对过人名）
            var confirm = Regex.Match(text, @"^确认发送(?:给\s*(?<c>[\w\u4e00-\u9fa5·]{1,12}))?[。.！!]*$");
            if (confirm.Success)
            {
                var p2 = new Dictionary<string, object?> { ["confirmed"] = true };
                var c0 = CleanContact(confirm.Groups["c"].Success ? confirm.Groups["c"].Value : "");
                if (c0.Length > 0) p2["contact"] = c0;
                return new()
                {
                    ToolId = "wechat.send_message",
                    Parameters = p2,
                    Say = "准备发送已准备好的消息（HIGH：将真实发送）。",
                };
            }

            // 倒序句式：发消息给<c>：内容（默认只输入，按 Enter 由用户亲自发送；明确说"发送"才代发）
            var rev = Regex.Match(text, @"发(?:一?条)?(?:消息|信息)(?:给|发给)\s*(?<c>[\w\u4e00-\u9fa5·]{1,12})\s*[:：,，]?\s*(?<t>.*)$");
            if (rev.Success)
            {
                var c = CleanContact(rev.Groups["c"].Value);
                var t = CleanMessage(rev.Groups["t"].Value);
                if (c.Length > 0 && !IsMatch(c, @"^(我|你|他|她|它)$"))
                {
                    var sendIntent = IsMatch(text, @"并发送|直接发送|帮我发(出去|送)|发出去");
                    return WechatMessageIntent(c, t, sendIntent);
                }
            }

            // 正序句式（三级）：告诉<c>：内容 ｜ 给<c>发消息+内容（动词锚定）｜ 告诉<c>内容（无分隔启发式）
            var tell = Regex.Match(text,
                @"(?:微信.{0,8})?(?:(?:告诉|告诉一下)\s*(?<c1>[\w\u4e00-\u9fa5·]{1,12})\s*[:：,，]\s*(?<t1>[\w\u4e00-\u9fa5].{1,200})|给\s*(?<c2>[\w\u4e00-\u9fa5·]{1,12})(?=\s*(?:发|回复|说))\s*(?:发(?:一?条)?(?:消息|信息)|回复|说)\s*[:：,，]?\s*(?<t2>[\w\u4e00-\u9fa5].{1,200})?|(?:告诉|告诉一下)\s*(?<c3>[\w\u4e00-\u9fa5·]{2,12}?)(?<t3>[\w\u4e00-\u9fa5][\w\u4e00-\u9fa5，。！？…]{1,198}))$");
            if (tell.Success)
            {
                var c = CleanContact(
                    tell.Groups["c1"].Success ? tell.Groups["c1"].Value
                    : tell.Groups["c2"].Success ? tell.Groups["c2"].Value
                    : tell.Groups["c3"].Value);
                var t = CleanMessage(
                    tell.Groups["t1"].Success ? tell.Groups["t1"].Value
                    : tell.Groups["t2"].Success ? tell.Groups["t2"].Value
                    : tell.Groups["t3"].Success ? tell.Groups["t3"].Value : "");
                if (c.Length > 0 && !IsMatch(c, @"^(我|你|他|她|它|大家)$"))
                {
                    if (t.Length > 0)
                    {
                        var sendIntent2 = IsMatch(text, @"并发送|直接发送|帮我发(出去|送)|发出去");
                        return WechatMessageIntent(c, t, sendIntent2);
                    }
                    // 无内容 → 先找联系人，让用户补充内容
                    return new()
                    {
                        ToolId = "wechat.find_contact",
                        Parameters = new() { ["contact"] = c },
                        Say = $"先找「{c}」；找到后对我说「发消息给{c}：内容」。",
                    };
                }
            }
            // 「打开微信，问小乐要买鞋子干什么」：口语里的「问/告诉 + 人 + 内容」就是要发的那条消息。
            // 这句以前没人接，掉给 LLM 后它挑了 open_chat——聊天框打开了、话一个字没输入，
            // 用户看到的效果等于「微信发消息这个功能坏了」。规则层必须自己兜住。
            // 显式要求句中有微信：否则「问一下这个文件怎么转」会被误伤成发消息。
            if (IsMatch(text, @"微信"))
            {
                var ask = Regex.Match(text,
                    @"(?:微信[,，]?\s*)?(?:询问|问|告诉)(?:一下|下)?\s*(?<c>[\w\u4e00-\u9fa5·]{2,12}?)(?<t>[\w\u4e00-\u9fa5].{1,200})$");
                var askContact = ask.Success ? CleanContact(ask.Groups["c"].Value) : "";
                var askText = ask.Success ? ask.Groups["t"].Value.Trim() : "";
                // 中文没有分隔符，惰性匹配只能猜两字人名；猜错也只会让 prepare_message 搜不到人而诚实报错，
                // 不会发错对象（它只输入草稿，Enter 由用户自己按）。
                if (askContact.Length >= 2 && askText.Length >= 2
                    && !IsMatch(askContact, @"^(我们|你们|大家|一下|这个|那个|今天|明天|晚上|什么|怎么)$")
                    && !IsMatch(askContact, @"^(我|你|他|她|它)$"))
                    return WechatMessageIntent(askContact, askText,
                        IsMatch(text, @"并发送|直接发送|帮我发(出去|送)|发出去"));
            }
            // 「微信输入：内容」→ 对当前打开的聊天输入（配合搜索失败后的手动开聊天指引）
            var inputOnly = Regex.Match(text, @"微信(?:里)?输入[:：]?\s*(?<t>[\w一-龥].{1,200})$");
            if (inputOnly.Success && inputOnly.Groups["t"].Value.Trim().Length > 0)
                return new()
                {
                    ToolId = "wechat.prepare_message",
                    Parameters = new() { ["contact"] = "", ["text"] = inputOnly.Groups["t"].Value.Trim() },
                    Say = "准备把消息输入到当前打开的聊天（按 Enter 前请核对对象）。",
                };

            // 找联系人
            var find = Regex.Match(text, @"微信.{0,6}(?:搜索|查找|找)(?:一下|个)?\s*(?<c>[\w\u4e00-\u9fa5·]{1,16})");
            if (find.Success)
                return new() { ToolId = "wechat.find_contact", Parameters = new() { ["contact"] = CleanContact(find.Groups["c"].Value) }, Say = $"正在微信搜索「{find.Groups["c"].Value.Trim()}」…" };
            // 打开聊天
            var open = Regex.Match(text, @"微信.{0,6}(?:找|打开|切到)(?:一下)?\s*(?<c>[\w\u4e00-\u9fa5·]{1,16}?)(?:的)?(?:聊天|对话框|窗口)");
            if (open.Success)
                return new() { ToolId = "wechat.open_chat", Parameters = new() { ["contact"] = CleanContact(open.Groups["c"].Value) }, Say = $"准备打开与「{open.Groups["c"].Value.Trim()}」的聊天…" };
            // 准备消息（输入不发送）
            var prep = Regex.Match(text, @"微信.{0,8}(?:准备|输入|草拟)(?:一?条)?(?:消息|信息)?(?:给)?\s*(?<c>[\w\u4e00-\u9fa5·]{1,12})?\s*[，,：:]?\s*(?<t>[\w\u4e00-\u9fa5].{1,200})$");
            if (prep.Success && prep.Groups["t"].Value.Trim().Length > 0)
                return new()
                {
                    ToolId = "wechat.prepare_message",
                    Parameters = new()
                    {
                        ["contact"] = prep.Groups["c"].Success ? CleanContact(prep.Groups["c"].Value) : "",
                        ["text"] = prep.Groups["t"].Value.Trim(),
                    },
                    Say = "准备消息（只输入不发送，发送需另行确认）。",
                };
        }

        // ---- WPS/Word 文档 ----
        if (IsMatch(text, @"新建.{0,6}(word|文档|wps)"))
        {
            var content = Regex.Match(text, @"(?:新建.{0,6}(?:word|文档|wps)).{0,6}(?:写|输入|内容[:：])?\s*(?<t>.{1,400})$");
            var p = new Dictionary<string, object?>();
            var t = content.Success ? content.Groups["t"].Value.Trim() : "";
            if (t.Length > 0 && !IsMatch(t, @"^(文档|word|wps)$")) p["text"] = t;
            return new() { ToolId = "wps.new_word", Parameters = p, Say = "准备新建 Word 文档（COM）…" };
        }

        // ---- 抖音网页版（只读）：只接单步；句中带「然后/再」的多段命令交给 DOM 快车道 ----
        if (IsMatch(text, @"^打开抖音(网页版)?[。.，,！!]?$"))
            return new() { ToolId = "douyin.open", Say = "准备打开抖音网页版（只读浏览）。" };
        // 判据是「这句还要不要做第二件事」，不是有没有「然后」：用户说「搜索罗永浩，播放他的最新视频」
        // 不带连接词，落到 douyin.search 就只剩搜索，播放那半截还会被当成关键词打进搜索框。
        var dy = Regex.Match(text, @"抖音.{0,6}(?:搜索|搜)(?:一下)?[:：,，]?\s*(?<q>[^然再并之顺]{1,24})$");
        if (dy.Success && dy.Groups["q"].Value.Trim().Length > 0
            && !IsMatch(text, @"然后|再|接着|之后|顺便|播放|点开|打开|观看|看一?下|放"))
            return new() { ToolId = "douyin.search", Parameters = new() { ["query"] = dy.Groups["q"].Value.Trim() }, Say = $"准备在抖音搜索「{dy.Groups["q"].Value.Trim()}」…" };

        // ---- 找文件/文件夹（Everything 优先）。「最大的N个文件/占空间/清理」留给 file.find_large ----
        if (IsMatch(text, @"找(?:一下|个)?\s*.{1,24}?的?文件夹") && !IsMatch(text, @"打开|播放"))
        {
            var m = Regex.Match(text, @"找(?:一下|个)?\s*(?<q>.+?)\s*的?文件夹");
            var q = CleanSearchName(m.Groups["q"].Value);
            if (q.Length > 0)
                return new() { ToolId = "file.find_folder", Parameters = new() { ["name"] = q }, Say = $"正在查找文件夹「{q}」（找到多个会列出来让你选）…" };
        }
        if (IsMatch(text, @"找(?:一下|个)?.{1,24}?文件(?!夹)") && !IsMatch(text, @"打开|播放")
            && !IsMatch(text, @"最大|占空间|占的?空间|磁盘|空间满|清理"))
        {
            var m = Regex.Match(text, @"找(?:一下|个)?\s*(?<q>.+?)\s*的?(?:这个)?文件(?!夹)");
            var ext = Regex.Match(text, @"(\*\.[A-Za-z0-9]{1,5}|\.[A-Za-z0-9]{2,5})(?:\s|$|的|文件)");
            var q = CleanSearchName(m.Groups["q"].Value);
            var p = new Dictionary<string, object?>();
            if (ext.Success && (q.Length == 0 || q == ext.Groups[1].Value)) p["pattern"] = ext.Groups[1].Value;
            else if (q.Length > 0) p["query"] = q;
            else if (ext.Success) p["pattern"] = ext.Groups[1].Value;
            if (p.Count > 0)
                return new() { ToolId = "file.search", Parameters = p, Say = $"正在搜索文件（只查看，不打开不删除）…" };
        }

        return null;
    }

    private static string CleanSearchName(string raw)
    {
        var q = raw.Trim().Trim('"', '“', '”', '「', '」', '，', '。', '？', '?');
        foreach (var stop in new[] { "帮我", "一下", "那个", "这个", "我想" })
            q = q.Replace(stop, "");
        return q.Trim();
    }

    /// <summary>
    /// 微信消息句式的统一出口：默认**只输入草稿**（用户按 Enter 亲自发送 = 天然的人工确认）；
    /// 明确说「并发送/直接发送/发出去」才由小秘代发（send_message，HIGH 两段确认）。
    /// 内容做口语清理（「了，问他下班了没有」→「下班了没有」）。
    /// </summary>
    private ParsedIntent WechatMessageIntent(string contact, string rawText, bool sendIntent)
    {
        var t = CleanMessage(rawText);
        if (sendIntent)
            t = System.Text.RegularExpressions.Regex.Replace(t, @"(?:并发送|直接发送|帮我发(?:出去|送)|发出去)\s*[。.！!]*$", "").Trim();
        if (t.Length == 0) t = rawText.Trim();
        if (sendIntent)
            return new()
            {
                ToolId = "wechat.send_message",
                Parameters = new() { ["contact"] = contact, ["text"] = t },
                Say = $"准备给「{contact}」发送消息：{TruncSay(t, 40)}（发送前会再次确认）。",
            };
        return new()
        {
            ToolId = "wechat.prepare_message",
            Parameters = new() { ["contact"] = contact, ["text"] = t },
            Say = $"准备把消息输入到「{contact}」的聊天框：{TruncSay(t, 40)}。输入完成后你按 Enter 发送即可。",
        };
    }

    /// <summary>消息内容口语清理：剥掉「了，问他/告诉我」这类转发前缀。</summary>
    private static string CleanMessage(string raw) =>
        System.Text.RegularExpressions.Regex.Replace(
            raw.TrimStart(),
            @"^(?:了|一下|然后)?[\s，,]*?(?:问问他|问问她|问问他|问他|问她|问问|问下|告诉他|告诉她)\s*[:：,，]?\s*",
            "").Trim();

    /// <summary>联系人名清理：剥掉「联系人/好友/同学」等称谓后缀（「给某某联系人发消息」里的"联系人"不是名字）。</summary>
    private static string CleanContact(string raw) =>
        System.Text.RegularExpressions.Regex.Replace(raw.Trim(), @"(联系人|好友|同学|同事|老师)$", "").Trim();

    private static string TruncSay(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    // ---------- 管家指令（剪贴板 AI / 屏幕问答 / 音量媒体 / 找大文件） ----------

    private ParsedIntent? ParseAssistantCommand(string text)
    {
        // 剪贴板 AI：「把刚复制的润色一下」「翻译剪贴板这段话」
        var clipboard = IsMatch(text, @"剪贴板|刚(才|刚)?复制的?|复制的内容|这段(话|文字|内容)");
        var aiVerb = IsMatch(text, @"润色|翻译|总结|概括|改写|扩写|缩写|纠错|校对|解释一下|续写|换个说法|英译|中译");
        if (clipboard && aiVerb || IsMatch(text, @"^(帮我把)?刚(才)?复制的"))
            return new() { ToolId = "clip.ask", Parameters = new() { ["instruction"] = text.Trim() }, Say = "准备处理剪贴板内容（结果会复制回剪贴板）。" };

        // 屏幕问答：「这个报错是什么意思」「这个页面是什么」「为什么报错」
        if (IsMatch(text, @"^(这个|这|屏幕|页面|界面|弹窗)|报错|错误提示|什么意思|是怎么回事|下一步(应该|该怎么)?(点|做|操作)"))
        {
            var question = text.Trim();
            if (IsMatch(text, @"^(打开|启动|关闭|点击|输入|搜索)")) return null; // 动作类指令不是提问
            return new() { ToolId = "screen.ask", Parameters = new() { ["question"] = question }, Say = "让我看看屏幕…" };
        }

        // 音量：「声音小一点」「音量调到 30%」「静音」
        if (IsMatch(text, @"音量|声音(大|小|高|低)|静音|(调|开|关|升|降)(大|小|高|低|响)"))
        {
            var p = new Dictionary<string, object?>();
            var pct = MatchPercent(text);
            if (pct is not null && IsMatch(text, @"调?到|设(置)?为?|%"))
            {
                p["action"] = "set";
                p["percent"] = pct;
            }
            else if (IsMatch(text, "静音")) p["action"] = "mute";
            else if (IsMatch(text, @"大|高|升")) p["action"] = "up";
            else p["action"] = "down";
            return new() { ToolId = "sys.volume", Parameters = p, Say = "好的。" };
        }

        // 媒体：「下一首」「暂停音乐」「继续播放」
        if (IsMatch(text, @"下一?首|上一?首|切歌|暂停(音乐|播放|一下)?$|继续播放|停止播放|播放音乐"))
        {
            var action = IsMatch(text, @"下一?首|切歌") ? "next"
                : IsMatch(text, @"上一?首") ? "prev"
                : IsMatch(text, "停止") ? "stop"
                : "play_pause";
            return new() { ToolId = "sys.media", Parameters = new() { ["action"] = action }, Say = "好的。" };
        }

        // 找大文件：「找出最大的 20 个文件」「哪些文件占空间」「磁盘快满了」
        if (IsMatch(text, @"最大的?\s*\d*\s*个?文件|哪些?文件(占|最大)|(磁盘|空间|C盘).{0,8}(满|不足|不够|清理)|清理.{0,6}(空间|磁盘)"))
        {
            var limit = System.Text.RegularExpressions.Regex.Match(text, @"(\d{1,3})\s*个");
            var p = new Dictionary<string, object?>();
            if (limit.Success && int.TryParse(limit.Groups[1].Value, out var n)) p["limit"] = Math.Clamp(n, 1, 50);
            return new() { ToolId = "file.find_large", Parameters = p, Say = "正在扫描大文件（只查看，不删除）…" };
        }

        return null;
    }

    // ---------- say 文案 ----------

    private string BuildSay(ParsedIntent intent, List<TargetContext> targets, string? file, List<string> files)
    {
        var name = file is null ? "" : Path.GetFileName(file);
        var count = files.Count > 0 ? files.Count : targets.Count;
        var p = intent.Parameters;
        return intent.ToolId switch
        {
            "file.video.compress" => $"准备压缩 {name}，目标约 {p.GetValueOrDefault("targetSizeMB", 0)}MB。",
            "file.image.compress" => files.Count > 1 ? $"准备批量压缩 {count} 张图片。" : $"准备压缩图片 {name}。",
            "file.image.convert.jpg" or "file.image.convert.png" or "file.image.convert.webp" =>
                files.Count > 1 ? $"准备把 {count} 张图片转为 {intent.ToolId.Split('.').Last().ToUpper()}。" : $"准备把 {name} 转为 {intent.ToolId.Split('.').Last().ToUpper()}.",
            "file.batch.rename" => $"准备重命名 {count} 个文件，规则：{p.GetValueOrDefault("pattern", "{原名}_{序号}")}。",
            "file.word_to_pdf" => $"准备把 {name} 转成 PDF。",
            "file.office_to_pdf" => files.Count > 1 ? $"准备把 {count} 个文档转成 PDF。" : $"准备把 {name} 转成 PDF。",
            "file.excel_to_csv" => $"准备把 {name} 导出为 CSV（每个工作表单独成一个文件）。",
            "file.csv_to_xlsx" => $"准备把 {name} 转成 Excel 表格。",
            "file.pdf_to_word" => $"准备把 {name} 转成 Word（文字、表格与图片按版面还原）。",
            "file.pdf_to_long_image" => $"准备把 {name} 拼接为长图。",
            "file.word_to_long_image" => $"准备把 {name} 先转 PDF 再拼接为长图。",
            "file.pdf_compress" => $"准备压缩 PDF {name}。",
            // PDF 工具箱（阶段 3-A）：话术里要把「会改变原件性质」的代价先说清楚
            "file.pdf_to_images" => p.GetValueOrDefault("pages") is string tip && tip.Trim().Length > 0
                ? $"准备把 {name} 的第 {tip} 页导出为 {(p.GetValueOrDefault("format", "png") ?? "png").ToString()!.ToUpperInvariant()} 图片。"
                : $"准备把 {name} 逐页导出为 {(p.GetValueOrDefault("format", "png") ?? "png").ToString()!.ToUpperInvariant()} 图片。",
            "file.ppt_to_images" => $"准备把 {name} 每页存成图片。",
            "file.pdf_split" => $"准备把 {name} 每页拆成一个单独的 PDF。",
            "file.pdf_extract_pages" => $"准备从 {name} 抽出第 {p.GetValueOrDefault("pages", "")} 页，存成新 PDF。",
            "file.pdf_remove_pages" => $"准备删掉 {name} 的第 {p.GetValueOrDefault("pages", "")} 页，其余存成新 PDF。",
            "file.pdf_merge" => $"准备把 {count} 本 PDF 按拖入顺序合并成一个。",
            "file.pdf_watermark" => $"准备给 {name} 每页叠上文字水印「{p.GetValueOrDefault("text", "")}」。",
            "file.pdf_page_numbers" => $"准备在 {name} 每页页边写上页码。",
            "file.pdf.fast.watermark" => $"正在本地去除 {name} 的水印，成品存入「_小秘」文件夹。",
            "file.pdf.fast.compress" => $"正在本地压缩 {name}，成品存入「_小秘」文件夹。",
            "file.pdf.fast.stretch" => $"正在本地把 {name} 拉伸铺满，成品存入「_小秘」文件夹。",
            "file.pdf.fast.unlock" => $"正在本地解除 {name} 的密码限制，成品存入「_小秘」文件夹。",
            // 电子书：TXT 是纯文字，排版和图片会丢掉，这句话要在执行前就说清楚
            "file.epub_to_txt" => p.GetValueOrDefault("split") as string == "chapters"
                ? $"准备把 {name} 按章节导出成多个 TXT（只保留正文文字）。"
                : $"准备把 {name} 的正文抽成一个 TXT（只保留正文文字）。",
            "file.ebook.info" => $"准备读取 {name} 的书名、作者与章节数。",
            // 转 PDF 是重排版不是打包：插图进不去，这句话要在执行前说清楚，否则用户会以为书被转坏了
            "file.epub_to_pdf" => $"准备把 {name} 排成一本自动分页的文字版 PDF（文字可选中，书里的插图不会带过去）。",
            "file.unzip.here" => files.Count > 1 ? $"准备把 {count} 个压缩包分别解压到各自的 _小秘 目录。" : $"准备把 {name} 解压到同级的 {Path.GetFileNameWithoutExtension(name)}_小秘 目录。",
            "file.unzip.subfolder" => files.Count > 1 ? $"准备把 {count} 个压缩包解压到各自 _小秘 目录内的同名子文件夹。" : $"准备把 {name} 解压到 _小秘 目录下的同名子文件夹。",
            "file.zip" => $"准备打包 {count} 个项目为 ZIP。",
            "file.video.convert" => $"准备把 {name} 转为 {p.GetValueOrDefault("format", "mp4")}。",
            "file.video.extract_audio" => $"准备从 {name} 提取音频。",
            "file.audio.convert" => $"准备把 {name} 转成 {p.GetValueOrDefault("format", "mp3")}。",
            "file.audio.compress" => p.GetValueOrDefault("targetKB") is { } kb && kb.ToString()!.Length > 0
                ? $"准备把 {name} 压到约 {kb}KB。" : $"准备压缩音频 {name}（需要先知道压到多大）。",
            "win.input_text" => $"准备输入：{p.GetValueOrDefault("text", "")}",
            "browser.input_dom" => $"准备在网页输入：{p.GetValueOrDefault("text", "")}",
            "browser.download_image" => "准备下载这张图片。",
            "browser.open_url" => $"准备打开 {p.GetValueOrDefault("url", "")}",
            "browser.find_images" => "准备查找页面图片。",
            "browser.click_dom" => "准备点击网页元素。",
            "win.launch_app" => $"准备启动 {p.GetValueOrDefault("app", "")}。",
            "app.launch" => $"准备启动应用并等待窗口出现。",
            "file.search" => $"正在搜索文件「{p.GetValueOrDefault("query", p.GetValueOrDefault("pattern", ""))}」（只查看）。",
            "file.find_folder" => $"正在查找文件夹「{p.GetValueOrDefault("name", "")}」。",
            "netmusic.play" => "准备在网易云搜索并播放（唯一强匹配自动播，多个候选会让你选）。",
            "netmusic.search" => "准备在网易云搜索候选（不自动播放）。",
            "wps.new_word" => "准备新建 Word 文档（COM）。",
            "douyin.open" => "准备打开抖音网页版（只读）。",
            "douyin.search" => $"准备在抖音搜索「{p.GetValueOrDefault("query", "")}」。",
            "wechat.send_message" => "准备发送微信消息（HIGH：发送前需确认，发送后有验证）。",
            "wechat.prepare_message" => "准备微信消息（只输入不发送）。",
            _ => $"准备执行：{_tools.TryGet(intent.ToolId)?.Name ?? intent.ToolId}。",
        };
    }

    // ---------- 正则工具 ----------

    /// <summary>
    /// 音量类说法，视频与音频共用一份。动词在前在后都要认（「提高音量」和「音量提高」）：
    /// 只写一种时，另一种会从文件规则漏到 <c>sys.volume</c>，用户想调录音音量却把整机音量改了。
    /// </summary>
    private const string VolumeSayPattern =
        @"(提高|增大|加大|调高|调大|降低|减小|调低|调小)(一?点)?(一?下)?(音量|声音)"
        + @"|(音量|声音)(提高|降低|升|降|调|大|小|加|减|统)"
        + @"|把音量(调|加|开)?(大|高|小|低)"
        + @"|(声音|音量)太?(小|低|轻|响)"
        + @"|(声音|音量)(大|小|高|低)一点|响(一|一)点|大点声|(音量|响度)(标准化|统一|均衡)";

    private static bool IsMatch(string text, string pattern) =>
        Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase);

    /// <summary>
    /// 话术里的页码写法 → 交给 <c>PdfOps.ResolvePages</c> 解释的字符串；识别不到返回 null。
    /// 认「前 3 页」「1-3 页」「2,5」「第 2 页」。
    /// </summary>
    private static string? MatchPageSpec(string text)
    {
        // 「后 3 页」「最后 3 页」是倒着数，规格里没有倒数写法。裸抓那个数字会变成「第 3 页」，
        // 正好把用户想留的删了——这种歧义宁可退回菜单，让他自己写「8-10」。
        if (Regex.IsMatch(text, @"(后|最后|末尾|末)\s*(\d+|[一二两三四五六七八九十])\s*[页面]")) return null;
        var m = Regex.Match(text, @"前\s*(\d+)\s*页");
        if (m.Success) return $"1-{m.Groups[1].Value}";
        m = Regex.Match(text, @"(\d+)\s*[-~至]\s*(\d+)\s*页?");
        if (m.Success) return $"{m.Groups[1].Value}-{m.Groups[2].Value}";
        m = Regex.Match(text, @"(\d+(?:\s*[,，、]\s*\d+)+)\s*页?");
        if (m.Success) return m.Groups[1].Value.Replace(" ", "");
        m = Regex.Match(text, @"(?:第\s*)?(\d+)\s*(?:页|面)");
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>「加水印：内部资料」→「内部资料」；没说就留空，由工具给出「请先填写水印文字」。</summary>
    private static string MatchWatermarkText(string text)
    {
        var m = Regex.Match(text, @"水印\s*[:：为]?\s*(.+)$");
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }

    /// <summary>分贝增益：「+6dB」「6 分贝」「-3db」→ 数值。用户手打的 dB 大小写混着来，这里必须忽略大小写。</summary>
    private static double? MatchGainDb(string text)
    {
        var m = Regex.Match(text, @"([+-]?\d+(?:\.\d+)?)\s*(?:db|分贝)", RegexOptions.IgnoreCase);
        return m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var g) ? g : null;
    }

    /// <summary>时间词转秒：「90」→90、「01:15」→75、「1:02:03」→3723。解析失败返回 null。</summary>
    public static double? ParseTimeSeconds(string raw)
    {
        var s = raw.Trim().Replace('：', ':').Replace("．", ".");
        if (s.Contains(':'))
        {
            var parts = s.Split(':');
            if (parts.Length is 2 or 3 && parts.All(p => p.Length == 0 || double.TryParse(p, System.Globalization.CultureInfo.InvariantCulture, out _)))
            {
                double total = 0;
                foreach (var p in parts) total = total * 60 + (double.TryParse(p, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0);
                return total;
            }
            return null;
        }
        return double.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out var sec) ? sec : null;
    }

    /// <summary>
    /// 复合视频操作解析：把「降噪然后加大音量再压缩到100M」拆成 ops 列表。
    /// 返回的 ops 交给 file.video.process 一条 FFmpeg 命令完成（滤镜链串联）。
    /// </summary>
    internal static List<Dictionary<string, object?>> ParseVideoOps(string text)
    {
        var ops = new List<Dictionary<string, object?>>();
        var segments = Regex.Split(text, @"然后|接着|之后|再|并且|同时|，|。|；|;");
        var sizeMb = MatchSizeMb(text);
        foreach (var raw in segments)
        {
            var seg = raw.Trim();
            if (seg.Length == 0) continue;

            if (IsMatch(seg, @"降噪|去噪"))
                ops.Add(new() { ["action"] = "denoise" });
            else if (IsMatch(seg, @"响度(标准化|统一|均衡)"))
                ops.Add(new() { ["action"] = "loudnorm" });
            else if (IsMatch(seg, @"(提高|增大|加大|调高|调大)(一?点)?(一?下)?音量|把音量(调|加|开)?(大|高)|音量太?(小|低)|(声音|音量)(大|小)一点"))
            {
                var op = new Dictionary<string, object?> { ["action"] = "volume" };
                var db = Regex.Match(seg, @"([+-]?\d+(?:\.\d+)?)\s*(?:db|分贝)", RegexOptions.IgnoreCase);
                if (db.Success && double.TryParse(db.Groups[1].Value, out var g)) op["gainDb"] = g;
                ops.Add(op);
            }
            else if (IsMatch(seg, @"压缩|压小|压到|压至|减小体积"))
            {
                var op = new Dictionary<string, object?> { ["action"] = "compress" };
                if (MatchSizeMb(seg) is { } mb) op["targetSizeMB"] = mb;
                else if (sizeMb is { } gmb) op["targetSizeMB"] = gmb;
                ops.Add(op);
            }
            else if (Regex.IsMatch(seg, @"(360|480|720|1080|1440|2160)\s*p", RegexOptions.IgnoreCase))
            {
                var h = Regex.Match(seg, @"(360|480|720|1080|1440|2160)").Groups[1].Value;
                ops.Add(new() { ["action"] = "scale", ["height"] = h });
            }
            else if (Regex.IsMatch(seg, @"(\d{2})\s*帧"))
            {
                ops.Add(new() { ["action"] = "fps", ["fps"] = Regex.Match(seg, @"(\d{2})\s*帧").Groups[1].Value });
            }
            else if (IsMatch(seg, @"旋转|翻转|镜像"))
            {
                var mode = IsMatch(seg, "镜像|水平翻") ? "hflip"
                    : IsMatch(seg, "垂直翻|上下翻") ? "vflip"
                    : IsMatch(seg, "180") ? "180"
                    : IsMatch(seg, "逆时针|左转|向左") ? "ccw90"
                    : "cw90";
                ops.Add(new() { ["action"] = "rotate", ["mode"] = mode });
            }
            else if (IsMatch(seg, @"截取|裁剪|剪掉|(去掉|删除)(前|最后)"))
            {
                var op = new Dictionary<string, object?> { ["action"] = "trim" };
                var ft = Regex.Match(seg, @"(?:从\s*)?([\d:．.]+)\s*秒?\s*到\s*([\d:．.]+)");
                var dp = Regex.Match(seg, @"(?:去掉|删(?:掉|除)|剪掉)\s*前?\s*(\d+(?:\.\d+)?)\s*秒");
                var dl = Regex.Match(seg, @"(?:去掉|删(?:掉|除)|剪掉)\s*(?:最后|结尾|末尾)\s*(\d+(?:\.\d+)?)\s*秒");
                var fn = Regex.Match(seg, @"前\s*(\d+(?:\.\d+)?)\s*秒");
                if (ft.Success)
                {
                    op["startSec"] = ParseTimeSeconds(ft.Groups[1].Value)?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? ft.Groups[1].Value;
                    op["endSec"] = ParseTimeSeconds(ft.Groups[2].Value)?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? ft.Groups[2].Value;
                }
                else if (dp.Success) op["startSec"] = dp.Groups[1].Value;
                else if (dl.Success) op["trimEndSec"] = dl.Groups[1].Value;
                else if (fn.Success) op["durationSec"] = fn.Groups[1].Value;
                ops.Add(op);
            }
        }
        return ops;
    }

    public static double? MatchSizeMb(string text)
    {
        var m = Regex.Match(text, @"(\d+(?:\.\d+)?)\s*(?:m|mb|兆|m\b)", RegexOptions.IgnoreCase);
        return m.Success && double.TryParse(m.Groups[1].Value, out var v) ? v : null;
    }

    public static int? MatchPercent(string text)
    {
        var m = Regex.Match(text, @"(\d{1,3})\s*%|质量\s*(\d{1,3})");
        if (!m.Success) return null;
        var s = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
        return int.TryParse(s, out var v) ? Math.Clamp(v, 10, 95) : null;
    }

    private static string? MatchImageFormat(string text)
    {
        var m = Regex.Match(text, @"转\s*(成|为|到|作)?\s*(jpg|jpeg|png|webp|bmp|tiff|tif)", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        var f = m.Groups[2].Value.ToLowerInvariant();
        return f switch
        {
            "jpeg" or "jpg" => "jpg",
            "tif" or "tiff" => "tiff",
            _ => f,
        };
    }

    private static string? MatchVideoFormat(string text)
    {
        var m = Regex.Match(text, @"转\s*(成|为|到|作)?\s*(mp4|mov|mkv|webm|avi|flv|ts|m4v)", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[2].Value.ToLowerInvariant() : null;
    }

    private static string? MatchAudioFormat(string text)
    {
        var m = Regex.Match(text, @"转\s*(成|为|到|作)?\s*(mp3|m4a|aac|wav|flac|ogg|opus)", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[2].Value.ToLowerInvariant() : null;
    }

    /// <summary>音频压缩按 KB 计（MB/兆 换算过来）；MatchSizeMb 只认 MB，音频用不上。</summary>
    private static string? MatchAudioTargetKB(string text)
    {
        var kb = Regex.Match(text, @"(\d+(?:\.\d+)?)\s*(?:kb|千字节|k(?![a-z]))", RegexOptions.IgnoreCase);
        if (kb.Success && double.TryParse(kb.Groups[1].Value, out var k)) return Kb(k);
        var mb = MatchSizeMb(text);
        return mb is { } m2 ? Kb(m2 * 1024) : null;

        static string Kb(double v) => Math.Round(v).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string? MatchRenamePattern(string text)
    {
        // 「格式：产品图_{序号}」「命名为 产品图_001」等
        var m = Regex.Match(text, @"(?:(?:格式|规则)[:：为]?|命名为|命名成)\s*([^\s，。]+)");
        if (m.Success)
        {
            var p = m.Groups[1].Value;
            p = p.Replace("001", "{序号}").Replace("_01", "_{序号}").Replace("1", "{序号}");
            if (p.Contains("{序号}")) return p;
            return p + "_{序号}";
        }
        return null;
    }

    private static string? MatchInputText(string text)
    {
        var m = Regex.Match(text, @"^输入[:：]?\s*(.+)$", RegexOptions.Singleline);
        if (m.Success) return m.Groups[1].Value.Trim();
        m = Regex.Match(text, @"(?:输入|写)(?:入|上)?[:：]?\s*(.+?)(?:到|进|至).{0,20}$", RegexOptions.Singleline);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    /// <summary>
    /// 规则层这次是不是**真的从话里读出了参数**（不只是撞上触发词）。
    /// 是的话就不该再让大模型改判：「截取前10秒」规则给 durationSec=10 且刻意不填 startSec
    /// （不填＝从 0 起），大模型同句话两次解成 startSec=10，把「前 10 秒」听成「从第 10 秒起」。
    /// 只命中动作、没读出数字的（「提取音频」「剪一小段」）不在这里拦，照旧问大模型。
    /// </summary>
    public static bool RuleReadParams(ParsedIntent? intent) =>
        intent is not null
        && intent.ToolId.StartsWith("file.", StringComparison.OrdinalIgnoreCase)
        // file/files 只是"处理哪个文件"的指针，不算从话里读出来的参数
        && intent.Parameters.Any(kv => kv.Key is not ("file" or "files") && kv.Value is not null);

    private static string? MatchUrl(string text)
    {
        var m = Regex.Match(text, @"(https?://[^\s，。""']+|www\.[^\s，。""']+)", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        var u = m.Groups[1].Value;
        return u.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? u : "https://" + u;
    }

    private static string? MatchSearch(string text)
    {
        var m = Regex.Match(text, @"^(?:帮我)?搜索[:：]?\s*(.+)$|^(?:帮我)?查一下[:：]?\s*(.+)$");
        if (!m.Success) return null;
        return m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
    }

    private static string? MatchAppName(string text)
    {
        var m = Regex.Match(text, @"打开\s*(记事本|计算器|画图|画板|任务管理器|资源管理器|word|excel|ppt|powerpoint|chrome|谷歌浏览器|edge|浏览器)", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        return m.Groups[1].Value.ToLowerInvariant() switch
        {
            "记事本" => "notepad",
            "计算器" => "calc",
            "画图" or "画板" => "mspaint",
            "任务管理器" => "taskmgr",
            "资源管理器" => "explorer",
            "word" => "winword",
            "excel" => "excel",
            "ppt" or "powerpoint" => "powerpnt",
            "chrome" or "谷歌浏览器" => "chrome",
            "edge" or "浏览器" => "msedge",
            _ => null,
        };
    }
}
