using System.IO;
using System.Drawing;
using QiangAssistant.Core;
using QiangAssistant.Windows.Native;
using FlaUI.Core.Definitions;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;

namespace QiangAssistant.Windows;

/// <summary>Level 2：UI Automation（FlaUI UIA3）。含通用条件查询（IUiQueryAutomation）。</summary>
public sealed class UiAutomationService : IUiAutomation, IUiQueryAutomation, IDisposable
{
    private readonly UIA3Automation _automation = new();
    private readonly InputService _input = new();
    private readonly IntPtr _selfHwnd;
    private readonly ILog _log;

    public UiAutomationService(IntPtr selfHwnd, ILog log)
    {
        _selfHwnd = selfHwnd;
        _log = log;
    }

    public TargetContext? ElementFromPoint(int x, int y)
    {
        FlaUI.Core.AutomationElements.AutomationElement? el;
        try { el = _automation.FromPoint(new Point(x, y)); }
        catch (Exception ex) { _log.Debug($"UIA FromPoint 失败: {ex.Message}"); return null; }
        if (el is null) return null;

        try
        {
            // 命中自己的进程 → 跳过（例如小秘自己的控件）
            var processId = el.Properties.ProcessId.Value;
            using var p = System.Diagnostics.Process.GetProcessById((int)processId);
            if (p.MainWindowHandle == _selfHwnd) return null;

            var rect = el.Properties.BoundingRectangle.Value;
            var name = el.Properties.Name.Value ?? "";
            var controlType = el.Properties.ControlType.Value;
            var automationId = el.Properties.AutomationId.Value ?? "";
            var isEnabled = el.Properties.IsEnabled.Value;

            var ctx = new TargetContext
            {
                Source = "uia",
                UiaName = string.IsNullOrWhiteSpace(name) ? null : name,
                UiaControlType = controlType.ToString(),
                AutomationId = string.IsNullOrWhiteSpace(automationId) ? null : automationId,
                UiaIsEnabled = isEnabled,
                ScreenRect = rect.Width > 0 ? new RectI((int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height) : default,
                Confidence = 0.85,
            };

            // 控件基本等于整窗（无边距）→ 归类为窗口而不是控件
            var winRect = ScreenCaptureWindowRect(el);
            bool isWholeWindow = ctx.ScreenRect.IsEmpty ||
                                 (winRect.Width > 0 &&
                                  ctx.ScreenRect.Width >= winRect.Width - 6 &&
                                  ctx.ScreenRect.Height >= winRect.Height - 6);

            if (isWholeWindow)
            {
                ctx.TargetType = TargetType.Window;
                ctx.UiaName = null;
                ctx.UiaControlType = null;
            }
            else
            {
                ctx.TargetType = TargetType.UiElement;
            }
            return ctx;
        }
        catch (Exception ex)
        {
            _log.Debug($"UIA 元素解析失败: {ex.Message}");
            return null;
        }
    }

    private RectI ScreenCaptureWindowRect(FlaUI.Core.AutomationElements.AutomationElement el)
    {
        try
        {
            var win = GetTopLevel(el) ?? el;
            var r = win.Properties.BoundingRectangle.Value;
            return r.Width > 0 ? new RectI((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height) : default;
        }
        catch { return default; }
    }

    private FlaUI.Core.AutomationElements.AutomationElement? GetTopLevel(FlaUI.Core.AutomationElements.AutomationElement el)
    {
        FlaUI.Core.AutomationElements.AutomationElement? cur = el;
        FlaUI.Core.AutomationElements.AutomationElement? last = null;
        int depth = 0;
        while (cur is not null && depth++ < 32)
        {
            last = cur;
            try
            {
                cur = _automation.TreeWalkerFactory.GetRawViewWalker().GetParent(cur);
                if (cur is not null && cur.Properties.ControlType.Value == ControlType.Window) return cur;
            }
            catch { break; }
        }
        return last;
    }

    public bool ClickElement(TargetContext target)
    {
        try
        {
            var el = FindByRect(target);
            if (el is null) return false;

            try
            {
                if (el.Patterns.Invoke.IsSupported) { el.Patterns.Invoke.Pattern.Invoke(); return true; }
                if (el.Patterns.Toggle.IsSupported) { el.Patterns.Toggle.Pattern.Toggle(); return true; }
            }
            catch { /* 回退中心点击 */ }

            var r = el.Properties.BoundingRectangle.Value;
            if (r.Width > 0)
            {
                _input.Click((int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2));
                return true;
            }
            return false;
        }
        catch (Exception ex)
        {
            _log.Warn($"ClickElement 失败: {ex.Message}");
            return false;
        }
    }

    public bool InputText(TargetContext target, string text)
    {
        try
        {
            FlaUI.Core.AutomationElements.AutomationElement? el = FindByRect(target);
            if (el is null)
            {
                var cx = target.ScreenRect.X + target.ScreenRect.Width / 2;
                var cy = target.ScreenRect.Y + target.ScreenRect.Height / 2;
                el = _automation.FromPoint(new Point(cx, cy));
            }
            if (el is null) return false;

            // 优先 ValuePattern（确定性写入，不发键击）
            try
            {
                if (el.Patterns.Value.IsSupported)
                {
                    el.Patterns.Value.Pattern.SetValue(text);
                    return true;
                }
            }
            catch { /* 只读控件 → 聚焦后键入 */ }

            try { el.Focus(); } catch { }
            var r = el.Properties.BoundingRectangle.Value;
            if (r.Width > 0) _input.Click((int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2));
            Thread.Sleep(120);
            _input.TypeText(text);
            return true;
        }
        catch (Exception ex)
        {
            _log.Warn($"InputText 失败: {ex.Message}");
            return false;
        }
    }

    public string? GetElementText(TargetContext target)
    {
        try
        {
            var el = FindByRect(target);
            if (el is null) return null;
            if (el.Patterns.Value.IsSupported)
            {
                var v = el.Patterns.Value.Pattern.Value;
                if (!string.IsNullOrEmpty(v)) return v;
            }
            return el.Properties.Name.Value;
        }
        catch { return null; }
    }

    public bool FocusWindow(long hwnd)
    {
        try
        {
            var h = new IntPtr(hwnd);
            if (NativeMethods.IsIconic(h)) NativeMethods.ShowWindow(h, NativeMethods.SW_RESTORE);
            return NativeMethods.SetForegroundWindow(h);
        }
        catch { return false; }
    }

    /// <summary>
    /// 读取浏览器（Edge/Chrome）窗口地址栏的 URL。
    /// 策略：遍历窗口内 Edit 控件，取 ValuePattern 值以 http 开头者（Edge 地址栏 AutomationId 是动态的，
    /// 实测 ControlType=Edit + ValuePattern 最可靠；Chrome 兼容 OmniboxViewTextBox）。
    /// </summary>
    public string? TryReadBrowserUrl(long hwnd)
    {
        if (hwnd == 0) return null;
        try
        {
            var win = _automation.FromHandle(new IntPtr(hwnd));
            if (win is null) return null;

            FlaUI.Core.AutomationElements.AutomationElement? el = null;
            foreach (var id in new[] { "OmniboxViewTextBox", "OmniboxView" })
            {
                try { el = win.FindFirstDescendant(cf => cf.ByAutomationId(id)); } catch { }
                if (el is not null) break;
            }
            if (el is null)
            {
                var edits = win.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Edit));
                foreach (var e in edits)
                {
                    try
                    {
                        var v = e.AsTextBox().Text;
                        if (v.StartsWith("http", StringComparison.OrdinalIgnoreCase) || v.StartsWith("edge:", StringComparison.OrdinalIgnoreCase))
                        { el = e; break; }
                    }
                    catch { }
                }
            }
            if (el is null) return null;
            var text = el.AsTextBox().Text;
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }
        catch (Exception ex)
        {
            _log.Debug($"读取地址栏失败: {ex.Message}");
            return null;
        }
    }

    public string? GetWindowProcessName(long hwnd)
    {
        _ = NativeMethods.GetWindowThreadProcessId(new IntPtr(hwnd), out var pid);
        var path = NativeMethods.QueryProcessPath(pid);
        return string.IsNullOrEmpty(path) ? null : Path.GetFileNameWithoutExtension(path);
    }

    private FlaUI.Core.AutomationElements.AutomationElement? FindByRect(TargetContext target)
    {
        if (target.ScreenRect.IsEmpty) return null;
        var cx = target.ScreenRect.X + target.ScreenRect.Width / 2;
        var cy = target.ScreenRect.Y + target.ScreenRect.Height / 2;
        try
        {
            var el = _automation.FromPoint(new Point(cx, cy));
            if (el is not null && BelongsToWindow(el, target.Hwnd)) return el;

            // 目标被遮挡（中心点命中了别的窗口）→ 把目标窗口拉回前台再定位一次
            _log.Warn("目标中心点被其他窗口遮挡，尝试将目标窗口拉回前台后重试");
            FocusWindow(target.Hwnd);
            Thread.Sleep(300);
            el = _automation.FromPoint(new Point(cx, cy));
            return el is not null && BelongsToWindow(el, target.Hwnd) ? el : null;
        }
        catch { return null; }
    }

    /// <summary>校验命中的元素确实属于目标窗口，防止对被遮挡目标误操作到别的窗口。</summary>
    private bool BelongsToWindow(FlaUI.Core.AutomationElements.AutomationElement el, long hwnd)
    {
        if (hwnd == 0) return true;
        try
        {
            var native = el.Properties.NativeWindowHandle.Value;
            if (native != IntPtr.Zero)
                return NativeMethods.GetAncestor(native, NativeMethods.GA_ROOT) == new IntPtr(hwnd);

            // 无 native 句柄（网页内容等）→ 退化为进程比对
            _ = NativeMethods.GetWindowThreadProcessId(new IntPtr(hwnd), out var targetPid);
            var elPid = el.Properties.ProcessId.Value;
            return elPid == targetPid;
        }
        catch { return false; }
    }

    public void Dispose() => _automation.Dispose();

    // ================= 通用条件查询（IUiQueryAutomation） =================

    private const int MaxWalkNodes = 2500; // 子树遍历硬上限，防卡死

    public IReadOnlyList<UiElementInfo> FindElements(long hwnd, UiElementQuery query)
    {
        var root = RootElementOf(hwnd);
        if (root is null) return [];
        var max = Math.Clamp(query.MaxResults, 1, 100);
        var hits = new List<UiElementInfo>();
        var visited = 0;
        Walk(root, el =>
        {
            if (visited++ > MaxWalkNodes) return false;
            if (!MatchesQuery(el, query)) return true;
            var info = ToInfo(el);
            if (info is not null) hits.Add(info);
            return hits.Count < max;
        });
        return hits;
    }

    public IReadOnlyList<UiElementInfo> Inspect(long hwnd, int maxNodes = 120)
    {
        var root = RootElementOf(hwnd);
        if (root is null) return [];
        var list = new List<UiElementInfo>();
        var visited = 0;
        maxNodes = Math.Clamp(maxNodes, 1, 400);
        Walk(root, el =>
        {
            if (visited++ > MaxWalkNodes || list.Count >= maxNodes) return false;
            var info = ToInfo(el);
            if (info is not null) list.Add(info);
            return true;
        });
        return list;
    }

    public bool ClickUiElement(long hwnd, UiElementInfo element)
    {
        var el = FindElementByInfo(hwnd, element);
        if (el is null) return false;
        try
        {
            if (el.Patterns.Invoke.IsSupported) { el.Patterns.Invoke.Pattern.Invoke(); return true; }
            if (el.Patterns.Toggle.IsSupported) { el.Patterns.Toggle.Pattern.Toggle(); return true; }
            if (el.Patterns.SelectionItem.IsSupported) { el.Patterns.SelectionItem.Pattern.Select(); return true; }
        }
        catch { /* 回退中心点击 */ }
        if (element.Bounds.Width > 0)
        {
            _input.Click(element.Bounds.X + element.Bounds.Width / 2, element.Bounds.Y + element.Bounds.Height / 2);
            return true;
        }
        return false;
    }

    public bool TypeInto(long hwnd, UiElementInfo element, string text)
    {
        var el = FindElementByInfo(hwnd, element);
        if (el is null) return false;
        try
        {
            if (el.Patterns.Value.IsSupported)
            {
                el.Patterns.Value.Pattern.SetValue(text);
                return true;
            }
        }
        catch { /* 只读控件 → 聚焦后键入 */ }
        try
        {
            el.Focus();
            if (element.Bounds.Width > 0)
                _input.Click(element.Bounds.X + element.Bounds.Width / 2, element.Bounds.Y + element.Bounds.Height / 2);
            Thread.Sleep(120);
            _input.TypeText(text);
            return true;
        }
        catch (Exception ex)
        {
            _log.Warn($"TypeInto 失败: {ex.Message}");
            return false;
        }
    }

    public bool SelectUiItem(long hwnd, UiElementInfo element, string? itemText)
    {
        var el = FindElementByInfo(hwnd, element);
        if (el is null) return false;
        // 目标本身是列表项/组合框项 → 直接选中
        try
        {
            if (el.Patterns.SelectionItem.IsSupported) { el.Patterns.SelectionItem.Pattern.Select(); return true; }
        }
        catch { }
        // 目标是组合框 → 展开后在其子树中找名字匹配的项
        if (!string.IsNullOrWhiteSpace(itemText))
        {
            try
            {
                if (el.Patterns.ExpandCollapse.IsSupported) el.Patterns.ExpandCollapse.Pattern.Expand();
                Thread.Sleep(150);
                var item = el.FindFirstDescendant(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.ListItem)
                    .And(cf.ByName(itemText)));
                if (item is not null)
                {
                    item.Patterns.SelectionItem.Pattern.Select();
                    return true;
                }
            }
            catch { }
        }
        // 回退：点击
        if (element.Bounds.Width > 0)
        {
            _input.Click(element.Bounds.X + element.Bounds.Width / 2, element.Bounds.Y + element.Bounds.Height / 2);
            return true;
        }
        return false;
    }

    public string? GetUiValue(long hwnd, UiElementInfo element)
    {
        var el = FindElementByInfo(hwnd, element);
        if (el is null) return null;
        try
        {
            if (el.Patterns.Value.IsSupported)
            {
                var v = el.Patterns.Value.Pattern.Value;
                if (!string.IsNullOrEmpty(v)) return v;
            }
            return el.Properties.Name.Value;
        }
        catch { return null; }
    }

    // ---------- 内部 ----------

    private FlaUI.Core.AutomationElements.AutomationElement? RootElementOf(long hwnd)
    {
        if (hwnd == 0) return null;
        try
        {
            var el = _automation.FromHandle(new IntPtr(hwnd));
            if (el is null && NativeMethods.IsIconic(new IntPtr(hwnd)))
            {
                NativeMethods.ShowWindow(new IntPtr(hwnd), NativeMethods.SW_RESTORE);
                Thread.Sleep(200);
                el = _automation.FromHandle(new IntPtr(hwnd));
            }
            return el;
        }
        catch (Exception ex)
        {
            _log.Debug($"UIA FromHandle({hwnd}) 失败: {ex.Message}");
            return null;
        }
    }

    /// <summary>有界深度优先遍历；回调返回 false 时停止。</summary>
    private void Walk(FlaUI.Core.AutomationElements.AutomationElement root, Func<FlaUI.Core.AutomationElements.AutomationElement, bool> visit)
    {
        try { if (!visit(root)) return; } catch { return; }
        FlaUI.Core.AutomationElements.AutomationElement[] children;
        try { children = root.FindAllChildren(); }
        catch { return; }
        foreach (var child in children)
            Walk(child, visit);
    }

    private bool MatchesQuery(FlaUI.Core.AutomationElements.AutomationElement el, UiElementQuery query)
    {
        try
        {
            var p = el.Properties;
            if (query.ControlType is { Length: > 0 } ct &&
                !string.Equals(p.ControlType.Value.ToString(), ct, StringComparison.OrdinalIgnoreCase)) return false;
            if (query.AutomationId is { Length: > 0 } aid &&
                !string.Equals(p.AutomationId.Value ?? "", aid, StringComparison.OrdinalIgnoreCase)) return false;
            if (query.ClassName is { Length: > 0 } cn &&
                !string.Equals(p.ClassName.Value ?? "", cn, StringComparison.OrdinalIgnoreCase)) return false;
            var name = p.Name.Value ?? "";
            if (query.Name is { Length: > 0 } n && !name.Equals(n, StringComparison.OrdinalIgnoreCase)) return false;
            if (query.NameContains is { Length: > 0 } nc && !name.Contains(nc, StringComparison.OrdinalIgnoreCase)) return false;
            if (query.RequireVisible && p.IsOffscreen.Value) return false; // IsOffscreen=在屏幕外
            if (query.RequireEnabled && !p.IsEnabled.Value) return false;
            if (query.ValueContains is { Length: > 0 } vc)
            {
                string value = "";
                try { if (el.Patterns.Value.IsSupported) value = el.Patterns.Value.Pattern.Value ?? ""; } catch { }
                if (value.Length == 0) value = name;
                if (!value.Contains(vc, StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }
        catch { return false; }
    }

    private UiElementInfo? ToInfo(FlaUI.Core.AutomationElements.AutomationElement el)
    {
        try
        {
            var p = el.Properties;
            var rect = p.BoundingRectangle.Value;
            string? value = null;
            try { if (el.Patterns.Value.IsSupported) value = el.Patterns.Value.Pattern.Value; } catch { }
            if (string.IsNullOrEmpty(value)) value = null;
            else if (value.Contains('\u25CF')) value = "•••"; // 密码型值不外泄
            var parentPath = "";
            try
            {
                var parent = _automation.TreeWalkerFactory.GetControlViewWalker().GetParent(el);
                parentPath = parent is null ? "" : $"{parent.Properties.ControlType.Value}:{(parent.Properties.Name.Value ?? "")[^Math.Min(24, (parent.Properties.Name.Value ?? "").Length)..]}";
            }
            catch { }
            return new UiElementInfo(
                p.Name.Value ?? "",
                p.ControlType.Value.ToString(),
                p.AutomationId.Value ?? "",
                p.ClassName.Value ?? "",
                !p.IsOffscreen.Value,
                p.IsEnabled.Value,
                rect.Width > 0 ? new RectI((int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height) : default,
                value,
                parentPath);
        }
        catch { return null; }
    }

    /// <summary>按信息快照回找实时元素：Bounds 中心点 FromPoint 命中且同窗口，失败再按 (类型+名+Id) 在子树里找。</summary>
    private FlaUI.Core.AutomationElements.AutomationElement? FindElementByInfo(long hwnd, UiElementInfo info)
    {
        if (info.Bounds.Width > 0)
        {
            try
            {
                var cx = info.Bounds.X + info.Bounds.Width / 2;
                var cy = info.Bounds.Y + info.Bounds.Height / 2;
                var el = _automation.FromPoint(new System.Drawing.Point(cx, cy));
                if (el is not null) return el;
            }
            catch { }
        }
        var root = RootElementOf(hwnd);
        if (root is null) return null;
        FlaUI.Core.AutomationElements.AutomationElement? found = null;
        var visited = 0;
        Walk(root, el =>
        {
            if (visited++ > MaxWalkNodes) return false;
            try
            {
                var p = el.Properties;
                if (string.Equals(p.AutomationId.Value ?? "", info.AutomationId, StringComparison.Ordinal)
                    && string.Equals(p.ControlType.Value.ToString(), info.ControlType, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(p.Name.Value ?? "", info.Name, StringComparison.Ordinal))
                {
                    found = el;
                    return false;
                }
            }
            catch { }
            return true;
        });
        return found;
    }
}
