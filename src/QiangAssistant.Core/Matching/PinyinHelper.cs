using System.Runtime.InteropServices;
using System.Text;

namespace QiangAssistant.Core;

/// <summary>
/// 汉字→拼音（无声调小写），基于 Windows IME 反查（imm32.ImmGetConversionList），零第三方依赖。
/// 关键实现细节：测试宿主/控制台线程的默认键盘布局常是英文，必须**枚举全部布局**优先选简体中文
/// （0x0804）做反查（真实踩坑：默认布局反查全空，拼音层整体失效）。
/// 无中文 IME 时 Available=false，调用方（ContactFuzzyMatcher）退化为编辑距离，不影响其他功能。
/// </summary>
public static class PinyinHelper
{
    private const uint GCL_REVERSECONVERSION = 0x0002;
    private static readonly Dictionary<char, string> Cache = new();
    private static readonly Dictionary<char, List<string>> CacheAll = new();
    private static IntPtr _context;
    private static IntPtr _bestLayout;
    private static int _available; // 0=未探测 1=可用 -1=不可用

    /// <summary>探测过程详情（诊断用）。</summary>
    public static string LastProbeDetail { get; private set; } = "";

    public static bool Available
    {
        get
        {
            if (_available == 0) Probe();
            return _available == 1;
        }
    }

    private static void Probe()
    {
        // ① 注入表（测试/外部直接灌数据）已在缓存 → 直接可用
        if (CacheAll.Count > 0)
        {
            _available = 1;
            return;
        }
        // ② 磁盘缓存（上次从 Agent 拉取的全量表）——秒级加载，Agent 不在线也能用
        if (LoadDiskTable())
        {
            LastProbeDetail += $"; disk_table={CacheAll.Count}字";
            _available = 1;
            return;
        }
        // ③ Windows IME 反查（零依赖，但 MS 拼音在非交互线程反查常返回空——尽力而为）
        var layouts = EnumLayouts();
        LastProbeDetail = $"layouts={layouts.Count}";
        var ordered = layouts.OrderByDescending(l => ((l.ToInt64() >> 16) & 0xFFFF) == 0x0804).ToList();
        foreach (var hkl in ordered)
        {
            var reading = ImmLookup(hkl, '中');
            var norm = Normalize(reading);
            LastProbeDetail += $"; 0x{hkl.ToInt64():X}→「{reading}」";
            if (norm == "zhong")
            {
                _bestLayout = hkl;
                _available = 1;
                return;
            }
        }
        // ④ Python Agent 全量拼音表（pypinyin，可选依赖）——主用路径，一次拉全表并落盘
        try
        {
            if (TableProvider?.Invoke() is { } table && table.Count > 500)
            {
                foreach (var (ch, readings) in table)
                    if (readings is { Count: > 0 })
                        CacheAll[ch] = readings.ToList();
                LastProbeDetail += $"; agent_table={CacheAll.Count}字";
                if (CacheAll.Count > 0)
                {
                    SaveDiskTable();
                    _available = 1;
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            LastProbeDetail += $"; table_error={ex.Message}";
        }
        _available = -1;
    }

    /// <summary>拼音表磁盘缓存（LocalData/pinyin_table.json）：跨进程秒加载，Agent 不在线也可用。</summary>
    private static string DiskTablePath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "QiangAssistant", "pinyin_table.json");

    private static bool LoadDiskTable()
    {
        try
        {
            if (!System.IO.File.Exists(DiskTablePath)) return false;
            var json = System.IO.File.ReadAllText(DiskTablePath);
            var raw = Json.Deserialize<Dictionary<string, List<string>>>(json);
            if (raw is null || raw.Count < 500) return false;
            foreach (var (s, readings) in raw)
                if (s.Length == 1 && readings is { Count: > 0 })
                    CacheAll[s[0]] = readings;
            return CacheAll.Count > 500;
        }
        catch { return false; }
    }

    private static void SaveDiskTable()
    {
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(DiskTablePath)!);
            var raw = CacheAll.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value);
            System.IO.File.WriteAllText(DiskTablePath, Json.SerializeCompact(raw));
        }
        catch { }
    }

    /// <summary>
    /// 拼音表提供者（组合根注入：从 Agent 的 /pinyin/table 拉全量拼音表，pypinyin 可选依赖）。
    /// 未设置或拉取失败 → 退化为 Windows IME 反查 → 再退化为编辑距离。
    /// </summary>
    public static Func<Dictionary<char, List<string>>>? TableProvider { get; set; }

    /// <summary>直接注入拼音表（单元测试用），注入后即视为可用。</summary>
    public static void InjectTable(IReadOnlyDictionary<char, IReadOnlyList<string>> table)
    {
        foreach (var (ch, readings) in table)
            CacheAll[ch] = readings.ToList();
        _available = 1;
    }

    private static List<IntPtr> EnumLayouts()
    {
        var buf = new IntPtr[32];
        try
        {
            var n = (int)GetKeyboardLayoutList(buf.Length, buf);
            return buf.Take(n).Where(l => l != IntPtr.Zero).ToList();
        }
        catch { return []; }
    }

    /// <summary>反查单字全部读音（用探测出的中文布局）。</summary>
    private static string ImmLookup(IntPtr hkl, char ch) => ImmReverseAll(hkl, ch).FirstOrDefault() ?? "";

    private static IntPtr PickLayout() => _bestLayout != IntPtr.Zero ? _bestLayout : GetKeyboardLayout(0);

    private static string Normalize(string? reading) =>
        new((reading ?? "").ToLowerInvariant().Where(char.IsAsciiLetter).ToArray());

    /// <summary>整串拼音（ASCII 原样小写，汉字逐字反查，查不到的字符跳过）。</summary>
    public static string GetPinyin(string text)
    {
        var sb = new StringBuilder(text.Length * 6);
        foreach (var ch in text)
        {
            if (char.IsAsciiLetterOrDigit(ch)) { sb.Append(char.ToLowerInvariant(ch)); continue; }
            sb.Append(Lookup(ch));
        }
        return sb.ToString();
    }

    /// <summary>单字拼音（带缓存，多音字取第一个读音）。非汉字/查不到返回空串。</summary>
    public static string Lookup(char ch) => LookupAll(ch).FirstOrDefault() ?? "";

    /// <summary>
    /// 单字全部读音（多音字，如 长=chang/zhang、曾=ceng/zeng、仔=zai/zi）。
    /// 最多取 4 个；非汉字/查不到返回空列表。模糊匹配用「任一读音对上即可」。
    /// </summary>
    public static List<string> LookupAll(char ch)
    {
        if (CacheAll.TryGetValue(ch, out var cachedAll)) return cachedAll;
        List<string> all;
        if (ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9')
            all = [char.ToLowerInvariant(ch).ToString()];
        else
            all = Available ? ImmReverseAll(PickLayout(), ch) : [];
        Cache[ch] = all.Count > 0 ? all[0] : ""; // Lookup 语义 = IME 返回的第一个读音
        CacheAll[ch] = all;
        return all;
    }

    /// <summary>逐字读音矩阵（用于拼出不同多音字组合的搜索变体）。</summary>
    public static List<List<string>> GetReadings(string text)
    {
        var result = new List<List<string>>();
        foreach (var ch in text)
        {
            if (char.IsAsciiLetterOrDigit(ch)) { result.Add([char.ToLowerInvariant(ch).ToString()]); continue; }
            var all = LookupAll(ch);
            if (all.Count > 0) result.Add(all);
        }
        return result;
    }

    /// <summary>
    /// 拼出第 variant 个读音组合的全拼（多音字：variant 超出某字读音数时循环取模）。
    /// variant=0 取每字第一读音，variant=1 取第二读音…… 用于搜索变体（仔=zai/zi 两版都搜）。
    /// </summary>
    public static string GetPinyinVariant(string text, int variant)
    {
        var sb = new StringBuilder(text.Length * 6);
        foreach (var readings in GetReadings(text))
            sb.Append(readings[variant % readings.Count]);
        return sb.ToString();
    }

    /// <summary>某字的不同读音数（用于决定要生成几个全拼变体）。</summary>
    public static int MaxVariantCount(string text) =>
        GetReadings(text).Count == 0 ? 1 : GetReadings(text).Max(r => r.Count);

    private static List<string> ImmReverseAll(IntPtr hkl, char ch)
    {
        try
        {
            EnsureImc();
            if (_imc == IntPtr.Zero) return [];
            uint size = ImmGetConversionList(hkl, _imc, ch.ToString(), null, 0, GCL_REVERSECONVERSION);
            if (size == 0 || size > 65536) return [];
            var buf = new byte[size];
            if (ImmGetConversionList(hkl, _context, ch.ToString(), buf, size, GCL_REVERSECONVERSION) == 0)
                return [];
            int count = BitConverter.ToInt32(buf, 0);
            if (count <= 0) return [];
            // 缓冲区布局：DWORD dwCount + REGISTERWORDW[count]（{lpReading, lpWord} 指针，偏移自缓冲区起点）+ 字符串
            int ptrSize = IntPtr.Size;
            int offReading = 4 + (ptrSize - 4); // x64=8, x86=4
            var result = new List<string>();
            for (int i = 0; i < Math.Min(count, 4); i++)
            {
                var reading = Normalize(ReadWStr(buf, offReading + i * ptrSize * 2));
                if (reading.Length > 0 && !result.Contains(reading, StringComparer.OrdinalIgnoreCase))
                    result.Add(reading);
            }
            return result;
        }
        catch
        {
            return [];
        }
    }

    private static string ReadWStr(byte[] buf, int offset)
    {
        if (offset < 0 || offset + 2 > buf.Length) return "";
        var sb = new StringBuilder();
        for (int i = offset; i + 1 < buf.Length; i += 2)
        {
            var w = BitConverter.ToUInt16(buf, i);
            if (w == 0) break;
            sb.Append((char)w);
        }
        return sb.ToString().Trim();
    }

    // ---------- 输入上下文（MS 拼音要求 IMC 关联到真实窗口，否则反查返回空——真实踩坑） ----------

    private static IntPtr _msgHwnd; // 本进程的消息窗口
    private static IntPtr _imc;     // 关联后的输入上下文

    private static void EnsureImc()
    {
        if (_imc != IntPtr.Zero) return;
        try
        {
            if (_context == IntPtr.Zero) _context = ImmCreateContext();
            var hwnd = EnsureMessageWindow();
            if (hwnd == IntPtr.Zero) return;
            _ = ImmAssociateContext(hwnd, _context);
            var effective = ImmGetContext(hwnd);
            _imc = effective != IntPtr.Zero ? effective : _context;
            _ = ImmSetOpenStatus(_imc, true);
            _ = ImmSetConversionStatus(_imc, 0x0001, 0); // IME_CMODE_NATIVE，句子模式
        }
        catch { }
    }

    private static IntPtr EnsureMessageWindow()
    {
        if (_msgHwnd != IntPtr.Zero) return _msgHwnd;
        try
        {
            const string className = "QIANG_PINYIN_MSGWND";
            var classNamePtr = Marshal.StringToHGlobalUni(className);
            var user32 = GetModuleHandleW("user32.dll");
            var defProc = GetProcAddress(user32, "DefWindowProcW");
            if (defProc == IntPtr.Zero) return IntPtr.Zero;
            var wc = new WNDCLASSW
            {
                lpfnWndProc = defProc,
                lpszClassName = classNamePtr,
                hInstance = Marshal.GetHINSTANCE(typeof(PinyinHelper).Module),
            };
            _ = RegisterClassW(ref wc);
            // 顶层隐藏窗口（MS 拼音的反查对 HWND_MESSAGE 消息窗口不生效——实测）
            _msgHwnd = CreateWindowExW(0, classNamePtr, IntPtr.Zero, 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
            return _msgHwnd;
        }
        catch { return IntPtr.Zero; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSW
    {
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public IntPtr lpszMenuName;
        public IntPtr lpszClassName;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassW(ref WNDCLASSW wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint exStyle, IntPtr className, IntPtr windowName, uint style,
        int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("imm32.dll")] private static extern IntPtr ImmAssociateContext(IntPtr hWnd, IntPtr hIMC);
    [DllImport("imm32.dll")] private static extern IntPtr ImmGetContext(IntPtr hWnd);
    [DllImport("imm32.dll")] private static extern bool ImmSetOpenStatus(IntPtr hIMC, bool open);
    [DllImport("imm32.dll")] private static extern bool ImmSetConversionStatus(IntPtr hIMC, uint conversion, uint sentence);

    [DllImport("imm32.dll")] private static extern IntPtr ImmCreateContext();
    [DllImport("user32.dll")] private static extern uint GetKeyboardLayoutList(int nBuff, IntPtr[] lpList);
    [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint idThread);
    [DllImport("imm32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ImmGetConversionList(IntPtr hKL, IntPtr hIMC, string lpSrc, byte[]? lpBuf, uint uBufLen, uint uFlag);
}
