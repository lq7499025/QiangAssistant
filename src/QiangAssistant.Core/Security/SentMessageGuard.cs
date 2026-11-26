using System.Security.Cryptography;
using System.Text;

namespace QiangAssistant.Core;

/// <summary>
/// 发送类动作的幂等守卫（进程内）：同一「目标+内容」在时间窗内只允许发送一次，
/// 防止重试/重复执行造成重复消息。线程安全；只存哈希，不存原文。
/// </summary>
public static class SentMessageGuard
{
    private static readonly object Lock = new();
    private static string? _lastHash;
    private static DateTime _lastAt = DateTime.MinValue;

    /// <summary>尝试占位：与上一次完全相同的 contact+text 在窗口期内将被拒绝。</summary>
    public static bool TryAcquire(string contact, string text, DateTimeOffset now, TimeSpan window, out string reason)
    {
        var hash = Hash(contact, text);
        lock (Lock)
        {
            if (_lastHash == hash && (now - _lastAt) < window)
            {
                reason = "同样的收件人与内容刚刚发送过（防重复发送保护）。如确需重发，请修改内容或稍后再试。";
                return false;
            }
            _lastHash = hash;
            _lastAt = now.UtcDateTime;
            reason = "";
            return true;
        }
    }

    /// <summary>当前占位是否属于同一内容（发送后验证阶段用）。</summary>
    public static bool IsSameAsLast(string contact, string text) => _lastHash == Hash(contact, text);

    public static string Hash(string contact, string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{contact}\n{text}"));
        return Convert.ToHexString(bytes)[..32];
    }

    public static void Reset()
    {
        lock (Lock) { _lastHash = null; _lastAt = DateTime.MinValue; }
    }
}
