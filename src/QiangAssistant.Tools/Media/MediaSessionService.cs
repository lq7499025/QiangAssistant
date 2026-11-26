using Windows.Media.Control;

namespace QiangAssistant.Tools.Media;

/// <summary>
/// Windows 系统媒体会话（SMTC / GlobalSystemMediaTransportControls）：查询「现在真的在播放什么」。
/// 播放类任务的完成验证必须以它为准——OCR 全屏验证会被搜索框里残留的关键词欺骗，
/// 把「没播放」误判成「已播放」（真实发生过）。网易云/QQ音乐等主流播放器都接入了 SMTC。
/// </summary>
public static class MediaSessionService
{
    public sealed record NowPlaying(bool Playing, string Title, string Artist, string AppId)
    {
        public static readonly NowPlaying None = new(false, "", "", "");
    }

    /// <summary>返回当前系统媒体会话。优先返回「正在播放」的会话；全部暂停时返回第一个会话（Playing=false）。</summary>
    public static async Task<NowPlaying> GetNowPlayingAsync()
    {
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var sessions = manager.GetSessions();
            if (sessions.Count == 0) return NowPlaying.None;

            var target = sessions.FirstOrDefault(s =>
                s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing);
            if (target is null)
            {
                var paused = sessions[0];
                var p0 = await paused.TryGetMediaPropertiesAsync();
                return new NowPlaying(false, p0.Title ?? "", p0.Artist ?? "", paused.SourceAppUserModelId ?? "");
            }
            var props = await target.TryGetMediaPropertiesAsync();
            return new NowPlaying(
                true,
                props.Title ?? "",
                props.Artist ?? "",
                target.SourceAppUserModelId ?? "");
        }
        catch
        {
            // WinRT 不可用（低版本 Windows / 投影失败）→ 返回 None，上层走 OCR 兜底
            return NowPlaying.None;
        }
    }

    /// <summary>会话是否来自指定播放器进程（AppUserModelId 一般含进程/厂商名，如 NetEase…CloudMusic）。</summary>
    public static bool IsFromApp(NowPlaying np, string procName) =>
        np.AppId.Contains(procName, StringComparison.OrdinalIgnoreCase)
        || (procName.Equals("cloudmusic", StringComparison.OrdinalIgnoreCase)
            && np.AppId.Contains("netease", StringComparison.OrdinalIgnoreCase));
}
