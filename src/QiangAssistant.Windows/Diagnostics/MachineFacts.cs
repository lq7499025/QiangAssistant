using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

namespace QiangAssistant.Windows.Diagnostics;

/// <summary>
/// 机器与系统的实况。走注册表和几个 user32/kernel32 调用，不引 System.Management：
/// WMI 那个包在装机版上偶尔会因为服务被停掉而整个查询失败，而这份文档恰恰是在机器出问题时才生成的。
/// 每一项单独兜底——拿不到就少一行，不能因为读不到显卡名就整份文档出不来。
/// </summary>
public static class MachineFacts
{
    public static List<(string Label, string Value)> Collect()
    {
        var rows = new List<(string, string)>();
        Add(rows, "制造商 / 型号", $"{Read(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemManufacturer")} / " +
                                   $"{Read(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName")}");
        Add(rows, "CPU", $"{Read(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString")}（{Environment.ProcessorCount} 逻辑处理器）");
        Add(rows, "物理内存", TotalMemoryGb());
        Add(rows, "显卡", GpuName());
        Add(rows, "操作系统", WindowsName());
        Add(rows, "系统架构", Environment.Is64BitOperatingSystem ? "64 位" : "32 位");
        Add(rows, "屏幕", ScreenText());
        Add(rows, ".NET 运行时", Environment.Version.ToString());
        Add(rows, "界面语言", CultureInfo.CurrentUICulture.Name);
        Add(rows, "管理员权限运行", IsAdmin() ? "是" : "否");
        return rows;
    }

    private static void Add(List<(string, string)> rows, string label, string value)
    {
        if (!string.IsNullOrWhiteSpace(value)) rows.Add((label, value.Trim()));
    }

    /// <summary>固定按 64 位视图读：32 位视图下 HARDWARE\DESCRIPTION 会被重定向，读出来是空的。</summary>
    private static string Read(string path, string name)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(path);
            return key?.GetValue(name) as string ?? "";
        }
        catch { return ""; }
    }

    private static string TotalMemoryGb()
    {
        // 这个 P/Invoke 声明的是 ref，而结构体必须先把 dwLength 填成自身大小才认
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return GlobalMemoryStatusEx(ref m) && m.ullTotalPhys > 0
            ? $"{m.ullTotalPhys / 1024.0 / 1024.0 / 1024.0:0.#} GB" : "";
    }

    private static string GpuName()
    {
        var d = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
        return EnumDisplayDevices(null, 0, ref d, 0) ? d.DeviceString : "";
    }

    private static string ScreenText()
    {
        var w = Native.NativeMethods.GetSystemMetrics(0);
        var h = Native.NativeMethods.GetSystemMetrics(1);
        if (w <= 0 || h <= 0) return "";
        uint dpi = 96;
        try { dpi = GetDpiForSystem(); } catch { /* 老系统没有这个导出，按 96 记 */ }
        return $"{w}×{h} @ {dpi} DPI（{(dpi == 96 ? "100%" : $"{dpi * 100 / 96}%")}）";
    }

    private static string WindowsName()
    {
        var product = Read(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "ProductName");
        var release = Read(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion");
        var build = Read(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuild");
        var ubr = Read(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR");
        if (product.Length == 0) return Environment.OSVersion.VersionString;
        var tail = build.Length > 0 ? $"（Build {build}{(ubr.Length > 0 ? "." + ubr : "")}）" : "";
        return $"{product} {release}{tail}".Trim();
    }

    private static bool IsAdmin()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();
}
