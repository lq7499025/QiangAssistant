using System.Runtime.InteropServices;
using QiangAssistant.Core;
using QiangAssistant.Windows.Native;
using static QiangAssistant.Windows.Native.NativeMethods;

namespace QiangAssistant.Windows;

/// <summary>SendInput 鼠标键盘模拟（AI 鼠标 / 快捷键 / 兜底输入）。</summary>
public sealed class InputService : IInputService
{
    public void MoveTo(int x, int y) => MouseEvent(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK, ToAbsoluteX(x), ToAbsoluteY(y));

    public void Click(int x, int y, bool right = false, bool doubleClick = false)
    {
        MoveTo(x, y);
        Thread.Sleep(30);
        uint down = right ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_LEFTDOWN;
        uint up = right ? MOUSEEVENTF_RIGHTUP : MOUSEEVENTF_LEFTUP;
        MouseEvent(down, 0, 0);
        MouseEvent(up, 0, 0);
        if (doubleClick)
        {
            Thread.Sleep(60);
            MouseEvent(down, 0, 0);
            MouseEvent(up, 0, 0);
        }
    }

    public void Drag(int x1, int y1, int x2, int y2, int stepDelayMs = 8)
    {
        MoveTo(x1, y1);
        Thread.Sleep(120);
        MouseEvent(MOUSEEVENTF_LEFTDOWN, 0, 0);
        Thread.Sleep(80);
        var steps = Math.Max(12, Math.Min(120, Math.Max(Math.Abs(x2 - x1), Math.Abs(y2 - y1)) / 12));
        for (int i = 1; i <= steps; i++)
        {
            var x = x1 + (x2 - x1) * i / steps;
            var y = y1 + (y2 - y1) * i / steps;
            MoveTo(x, y);
            Thread.Sleep(stepDelayMs);
        }
        Thread.Sleep(80);
        MouseEvent(MOUSEEVENTF_LEFTUP, 0, 0);
    }

    public void Scroll(int x, int y, int wheelDelta)
    {
        MoveTo(x, y);
        MouseEvent(MOUSEEVENTF_WHEEL, 0, 0, unchecked((uint)wheelDelta));
    }

    public void TypeText(string text)
    {
        foreach (var ch in text)
        {
            var down = new INPUT { type = INPUT_KEYBOARD, u = new INPUTUNION { ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE } } };
            var up = new INPUT { type = INPUT_KEYBOARD, u = new INPUTUNION { ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP } } };
            Send([down, up]);
        }
    }

    public void SendHotkey(string combo)
    {
        var vks = ParseCombo(combo);
        if (vks.Length == 0) throw new ArgumentException($"无法解析快捷键: {combo}");
        foreach (var vk in vks) SendKey(vk, up: false);
        foreach (var vk in vks.Reverse()) SendKey(vk, up: true);
    }

    public void HoldHotkey(string combo)
    {
        // 键间 60ms 间隔：模拟真人按住（瞬时同时注入的组合键会被微信输入法等当误触忽略——
        // 语音「按住 Ctrl+Win」第一次常常无响应的原因之一）
        foreach (var vk in ParseCombo(combo))
        {
            SendKey(vk, up: false);
            Thread.Sleep(60);
        }
    }

    public void ReleaseHotkey(string combo)
    {
        foreach (var vk in ParseCombo(combo).Reverse())
        {
            SendKey(vk, up: true);
            Thread.Sleep(60);
        }
    }

    private static ushort[] ParseCombo(string combo)
    {
        var vks = combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(ParseVk).Where(v => v != 0).ToArray();
        if (vks.Length == 0) throw new ArgumentException($"无法解析快捷键: {combo}");
        return vks;
    }

    // ---------- 内部 ----------

    private static int _vx0, _vy0, _vw, _vh;
    private static void EnsureVirtualScreen()
    {
        if (_vw == 0)
        {
            var r = DpiHelper.GetVirtualScreenRect();
            _vx0 = r.X; _vy0 = r.Y; _vw = r.Width; _vh = r.Height;
        }
    }

    private static int ToAbsoluteX(int x) { EnsureVirtualScreen(); return (int)((x - _vx0) * 65535.0 / Math.Max(_vw - 1, 1)); }
    private static int ToAbsoluteY(int y) { EnsureVirtualScreen(); return (int)((y - _vy0) * 65535.0 / Math.Max(_vh - 1, 1)); }

    private static void MouseEvent(uint flags, int dx, int dy, uint data = 0)
    {
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            u = new INPUTUNION { mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags } },
        };
        Send([input]);
    }

    private static void SendKey(ushort vk, bool up)
    {
        var input = new INPUT { type = INPUT_KEYBOARD, u = new INPUTUNION { ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? KEYEVENTF_KEYUP : 0 } } };
        Send([input]);
    }

    private static void Send(INPUT[] inputs)
    {
        var sent = NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent != inputs.Length) throw new InvalidOperationException("SendInput 被系统拒绝（可能被提权窗口拦截）。");
    }

    private static ushort ParseVk(string key)
    {
        var k = key.ToLowerInvariant();
        return k switch
        {
            "ctrl" or "control" => 0x11,
            "alt" => 0x12,
            "shift" => 0x10,
            "win" or "windows" => 0x5B,
            "enter" or "return" => 0x0D,
            "tab" => 0x09,
            "esc" or "escape" => 0x1B,
            "space" => 0x20,
            "backspace" or "back" => 0x08,
            "delete" or "del" => 0x2E,
            "home" => 0x24, "end" => 0x23,
            "pageup" or "pgup" => 0x21, "pagedown" or "pgdn" => 0x22,
            "up" => 0x26, "down" => 0x28, "left" => 0x25, "right" => 0x27,
            _ when k.Length == 1 && char.IsLetterOrDigit(k[0]) => (ushort)char.ToUpperInvariant(k[0]),
            _ when k.Length == 2 && k[0] == 'f' && char.IsDigit(k[1]) && ushort.TryParse(k[1..], out var f) && f is >= 1 and <= 12 => (ushort)(0x6F + f),
            _ => 0,
        };
    }
}
