using System.Runtime.InteropServices;

namespace QiangAssistant.Tools.Media;

/// <summary>
/// 读系统默认输出设备的实时音频峰值（WASAPI IAudioMeterInformation）。
/// 播放验证的物理级证据：peak &gt; 0 = 真的有声音在输出；暂停/无声 = 0。
/// SMTC 元数据可能滞后（网易云默认不同步）、截图可能被搜索框残词欺骗，只有声卡不会说谎。
/// </summary>
internal static class AudioPeak
{
    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid clsid, IntPtr unk, uint clsCtx, ref Guid iid, out IntPtr obj);

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr reserved, uint coInit);

    private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IID_IMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid IID_IAudioMeterInformation = new("C02216F6-8C67-4B5B-9D00-D008E73E0064");

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDefaultAudioEndpointFn(IntPtr self, int dataFlow, int role, out IntPtr device);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ActivateFn(IntPtr self, ref Guid iid, uint clsCtx, IntPtr activationParams, out IntPtr iface);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetPeakValueFn(IntPtr self, out float peak);

    /// <summary>
    /// 单次采样系统输出峰值（0..1）。失败返回 -1（未知状态，调用方不要据此判负）。
    /// 瞬时值可能恰好落在静音段（歌曲间隙），调用方应多次采样取最大。
    /// </summary>
    public static float SampleOnce()
    {
        IntPtr enumerator = IntPtr.Zero, device = IntPtr.Zero, meter = IntPtr.Zero;
        try
        {
            _ = CoInitializeEx(IntPtr.Zero, 0x2); // COINIT_APARTMENTTHREADED；已初始化时返回码忽略
            var clsid = CLSID_MMDeviceEnumerator;
            var iidEnm = IID_IMMDeviceEnumerator;
            if (CoCreateInstance(ref clsid, IntPtr.Zero, 1, ref iidEnm, out enumerator) != 0) return -1;

            // vtable: IUnknown(0..2) + EnumAudioEndpoints(3) + GetDefaultAudioEndpoint(4)
            var getDefault = Marshal.GetDelegateForFunctionPointer<GetDefaultAudioEndpointFn>(
                Marshal.ReadIntPtr(Marshal.ReadIntPtr(enumerator, 0), 4 * IntPtr.Size));
            const int eRender = 0, eMultimedia = 1;
            if (getDefault(enumerator, eRender, eMultimedia, out device) != 0) return -1;

            // IMMDevice vtable: IUnknown(0..2) + Activate(3)
            var iidMeter = IID_IAudioMeterInformation;
            var activate = Marshal.GetDelegateForFunctionPointer<ActivateFn>(
                Marshal.ReadIntPtr(Marshal.ReadIntPtr(device, 0), 3 * IntPtr.Size));
            if (activate(device, ref iidMeter, 1, IntPtr.Zero, out meter) != 0) return -1;

            // IAudioMeterInformation vtable: IUnknown(0..2) + GetPeakValue(3)
            var getPeak = Marshal.GetDelegateForFunctionPointer<GetPeakValueFn>(
                Marshal.ReadIntPtr(Marshal.ReadIntPtr(meter, 0), 3 * IntPtr.Size));
            if (getPeak(meter, out var peak) != 0) return -1;
            return peak;
        }
        catch
        {
            return -1;
        }
        finally
        {
            TryRelease(meter);
            TryRelease(device);
            TryRelease(enumerator);
        }
    }

    /// <summary>多次采样取最大值（跨过歌曲静音段）。全部失败返回 -1。</summary>
    public static async Task<float> SampleMaxAsync(int times = 5, int intervalMs = 150, CancellationToken ct = default)
    {
        var max = -1f;
        for (int i = 0; i < times; i++)
        {
            if (i > 0) await Task.Delay(intervalMs, ct);
            var v = SampleOnce();
            if (v < 0) continue;
            max = Math.Max(max, v);
        }
        return max;
    }

    private static void TryRelease(IntPtr p)
    {
        if (p != IntPtr.Zero)
        {
            try { _ = Marshal.Release(p); } catch { }
        }
    }
}
