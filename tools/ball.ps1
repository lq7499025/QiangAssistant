# 找到小秘悬浮球（或任意进程）的窗口位置，打印 x,y,w,h。多窗口时按面积升序取最小的那个（球只有 80x80）。
# 用法: ball.ps1 [进程名]     例: ball.ps1 QiangAssistant
param([string]$Proc = "QiangAssistant")
$ErrorActionPreference = "Stop"
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Collections.Generic;
public static class Win {
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out Rect r);
    public struct Rect { public int Left, Top, Right, Bottom; }
    public static List<string> Visible(int pid) {
        var list = new List<string>();
        EnumWindows((h, l) => {
            int p; GetWindowThreadProcessId(h, out p);
            if (p == pid && IsWindowVisible(h)) {
                Rect r; GetWindowRect(h, out r);
                list.Add(string.Format("{0},{1},{2},{3}", r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top));
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }
}
"@
$pids = (Get-Process -Name $Proc -ErrorAction SilentlyContinue).Id
if (-not $pids) { Write-Output "NO-PROCESS"; exit 1 }
$rects = @()
foreach ($procId in $pids) { $rects += [Win]::Visible($procId) }
if ($rects.Count -eq 0) { Write-Output "NO-WINDOW"; exit 1 }
$smallest = $rects | Sort-Object { [int](($_ -split ',')[2]) * [int](($_ -split ',')[3]) } | Select-Object -First 1
Write-Output $smallest
Write-Output "all:"; $rects | ForEach-Object { Write-Output $_ }
