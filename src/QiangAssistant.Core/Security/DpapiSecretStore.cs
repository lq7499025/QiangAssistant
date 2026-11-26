using System.Runtime.InteropServices;
using System.Text;

namespace QiangAssistant.Core;

/// <summary>
/// 用 Windows DPAPI（CurrentUser）加密保存 API Key 等敏感信息。
/// 落盘文件为加密 base64，禁止明文写入源码/Git/日志。
/// </summary>
public sealed class DpapiSecretStore
{
    private readonly string _file;
    private readonly Dictionary<string, string> _cache = new();

    public DpapiSecretStore(string? file = null)
    {
        _file = file ?? Paths.SecretsFile;
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
    }

    public void SetSecret(string name, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (string.IsNullOrWhiteSpace(value)) return;
        var all = LoadRaw();
        all[name] = Convert.ToBase64String(Protect(Encoding.UTF8.GetBytes(value)));
        File.WriteAllText(_file, QiangAssistant.Core.Json.Serialize(all));
        _cache[name] = value;
    }

    public string? GetSecret(string name)
    {
        if (_cache.TryGetValue(name, out var cached)) return cached;
        var all = LoadRaw();
        if (!all.TryGetValue(name, out var b64)) return null;
        try
        {
            var plain = Unprotect(Convert.FromBase64String(b64));
            var val = Encoding.UTF8.GetString(plain);
            _cache[name] = val;
            return val;
        }
        catch { return null; }
    }

    public bool HasSecret(string name) => LoadRaw().ContainsKey(name);

    private Dictionary<string, string> LoadRaw()
    {
        try
        {
            if (!File.Exists(_file)) return new Dictionary<string, string>();
            return QiangAssistant.Core.Json.Deserialize<Dictionary<string, string>>(File.ReadAllText(_file)) ?? new();
        }
        catch { return new Dictionary<string, string>(); }
    }

    // ---- DPAPI (crypt32) ----
    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DATA_BLOB pDataIn, string? szDataDescr, IntPtr pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptDescr, int dwFlags, out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DATA_BLOB pDataIn, IntPtr ppszDataDescr, IntPtr pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptDescr, int dwFlags, out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    private static byte[] Protect(byte[] data)
    {
        var pin = AllocBlob(data);
        try
        {
            if (!CryptProtectData(ref pin, "QiangAssistant", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out var outBlob))
                throw new InvalidOperationException("DPAPI 加密失败");
            return ReadBlobAndFree(outBlob);
        }
        finally { FreeBlob(pin); }
    }

    private static byte[] Unprotect(byte[] data)
    {
        var pin = AllocBlob(data);
        try
        {
            if (!CryptUnprotectData(ref pin, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out var outBlob))
                throw new InvalidOperationException("DPAPI 解密失败");
            return ReadBlobAndFree(outBlob);
        }
        finally { FreeBlob(pin); }
    }

    private static DATA_BLOB AllocBlob(byte[] data)
    {
        var ptr = Marshal.AllocHGlobal(data.Length);
        Marshal.Copy(data, 0, ptr, data.Length);
        return new DATA_BLOB { cbData = data.Length, pbData = ptr };
    }

    private static byte[] ReadBlobAndFree(DATA_BLOB blob)
    {
        var arr = new byte[blob.cbData];
        Marshal.Copy(blob.pbData, arr, 0, blob.cbData);
        LocalFree(blob.pbData);
        return arr;
    }

    private static void FreeBlob(DATA_BLOB blob)
    {
        if (blob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(blob.pbData);
    }
}
