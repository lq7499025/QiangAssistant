# 轻量 GUI 自动化助手（SendInput）
# 用法:
#   gui.ps1 click <x> <y> [right|double]
#   gui.ps1 drag <x1> <y1> <x2> <y2>
#   gui.ps1 move <x> <y>
#   gui.ps1 type <text>
#   gui.ps1 key <combo>        例: win+h / ctrl+v / esc / return
#   gui.ps1 hold <x> <y> <ms>  按住不放（语音/叶片长按）
param(
    [Parameter(Mandatory=$true)][string]$Action,
    [int]$x1, [int]$y1, [int]$x2, [int]$y2,
    [string]$Text, [string]$Mode
)
$ErrorActionPreference = "Stop"
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class Gui {
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint dx, uint dy, uint data, UIntPtr extra);
    [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] public static extern uint SendInput(uint n, INP[] inputs, int size);
    [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] public struct KEYBDINPUT { public ushort vk, scan; public uint flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Explicit)] public struct IU { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] public struct INP { public uint type; public IU u; }
    public const uint MOVED=0x0001, LDOWN=0x0002, LUP=0x0004, RDOWN=0x0008, RUP=0x0010, ABS=0x8000, VIRT=0x4000, WHEEL=0x0800;
    public const uint KEYUP=0x0002, UNICODE=0x0004;
    public static void TypeText(string s) {
        foreach (char c in s) {
            var down = new INP { type = 1 }; down.u.ki.scan = c; down.u.ki.flags = UNICODE;
            var up = new INP { type = 1 }; up.u.ki.scan = c; up.u.ki.flags = UNICODE | KEYUP;
            SendInput(2, new INP[]{ down, up }, Marshal.SizeOf(typeof(INP)));
        }
    }
    public static ushort Vk(string k) {
        k = k.ToLowerInvariant();
        switch (k) {
            case "ctrl": case "control": return 0x11;
            case "alt": return 0x12;
            case "shift": return 0x10;
            case "win": return 0x5B;
            case "enter": case "return": return 0x0D;
            case "tab": return 0x09;
            case "esc": case "escape": return 0x1B;
            case "space": return 0x20;
            case "backspace": return 0x08;
            case "delete": case "del": return 0x2E;
            case "home": return 0x24; case "end": return 0x23;
            case "up": return 0x26; case "down": return 0x28; case "left": return 0x25; case "right": return 0x27;
        }
        if (k.Length == 1 && char.IsLetterOrDigit(k[0])) return (ushort)char.ToUpper(k[0]);
        if (k.Length >= 2 && k[0]=='f') { int f; if (int.TryParse(k.Substring(1), out f) && f>=1 && f<=12) return (ushort)(0x6F + f); }
        return 0;
    }
    public static void Hotkey(string combo) {
        var keys = combo.Split('+');
        foreach (var k in keys) { ushort vk = Vk(k.Trim()); keybd_event((byte)vk, 0, 0, UIntPtr.Zero); System.Threading.Thread.Sleep(40); }
        for (int i = keys.Length - 1; i >= 0; i--) { ushort vk = Vk(keys[i].Trim()); keybd_event((byte)vk, 0, KEYUP, UIntPtr.Zero); System.Threading.Thread.Sleep(40); }
    }
}
"@

function Move-To([int]$x, [int]$y) { [Gui]::SetCursorPos($x, $y) | Out-Null }
function Click-At([int]$x, [int]$y, [string]$kind) {
    Move-To $x $y; Start-Sleep -Milliseconds 120
    if ($kind -eq "right") { [Gui]::mouse_event([Gui]::RDOWN,0,0,0,[UIntPtr]::Zero); Start-Sleep -Milliseconds 40; [Gui]::mouse_event([Gui]::RUP,0,0,0,[UIntPtr]::Zero) }
    else {
        [Gui]::mouse_event([Gui]::LDOWN,0,0,0,[UIntPtr]::Zero); Start-Sleep -Milliseconds 50; [Gui]::mouse_event([Gui]::LUP,0,0,0,[UIntPtr]::Zero)
        if ($kind -eq "double") { Start-Sleep -Milliseconds 70; [Gui]::mouse_event([Gui]::LDOWN,0,0,0,[UIntPtr]::Zero); Start-Sleep -Milliseconds 40; [Gui]::mouse_event([Gui]::LUP,0,0,0,[UIntPtr]::Zero) }
    }
}
function Drag-To([int]$ax, [int]$ay, [int]$bx, [int]$by) {
    Move-To $ax $ay; Start-Sleep -Milliseconds 200
    [Gui]::mouse_event([Gui]::LDOWN,0,0,0,[UIntPtr]::Zero); Start-Sleep -Milliseconds 150
    $steps = [Math]::Max(20, [Math]::Abs($bx-$ax) + [Math]::Abs($by-$ay)) / 12
    $steps = [Math]::Min(120, [int]$steps)
    for ($i = 1; $i -le $steps; $i++) {
        $nx = $ax + [int](($bx-$ax) * $i / $steps); $ny = $ay + [int](($by-$ay) * $i / $steps)
        Move-To $nx $ny; Start-Sleep -Milliseconds 12
    }
    Start-Sleep -Milliseconds 150
    [Gui]::mouse_event([Gui]::LUP,0,0,0,[UIntPtr]::Zero)
}

switch ($Action) {
    "click" { Click-At $x1 $y1 $Mode; Write-Output "clicked $x1,$y1 $Mode" }
    "move"  { Move-To $x1 $y1; Write-Output "moved $x1,$y1" }
    "drag"  { Drag-To $x1 $y1 $x2 $y2; Write-Output "dragged ($x1,$y1)->($x2,$y2)" }
    "type"  { Start-Sleep -Milliseconds 150; [Gui]::TypeText($Text); Write-Output "typed" }
    "key"   { [Gui]::Hotkey($Text); Write-Output "hotkey $Text" }
    "hold"  { Move-To $x1 $y1; Start-Sleep -Milliseconds 150; [Gui]::mouse_event([Gui]::LDOWN,0,0,0,[UIntPtr]::Zero); Start-Sleep -Milliseconds $y2; [Gui]::mouse_event([Gui]::LUP,0,0,0,[UIntPtr]::Zero); Write-Output "held $y2 ms" }
    default { throw "未知动作 $Action" }
}
