using QiangAssistant.Core;

namespace QiangAssistant.App.Voice;

/// <summary>语音输入 Provider 接口。Trigger 与 Release 必须配对调用。</summary>
public interface IVoiceInputProvider
{
    string Name { get; }
    /// <summary>开始语音输入（把焦点交给语音输入法/系统听写）。</summary>
    void Trigger();
    /// <summary>结束语音输入（按住式：松开组合键；其余模式可为空操作）。</summary>
    void Release();
}

/// <summary>Windows 自带语音输入（Win+H 听写，输入到当前聚焦文本框）。</summary>
public sealed class WindowsVoiceProvider : IVoiceInputProvider
{
    private readonly IInputService _input;
    public WindowsVoiceProvider(IInputService input) => _input = input;
    public string Name => "Windows 语音输入";
    public void Trigger() => _input.SendHotkey("win+h");
    public void Release() { /* 听写由系统侧结束 */ }
}

/// <summary>
/// 外部输入法语音（微信输入法等）。两种触发方式：
/// - press_hold：Trigger=按下组合键并保持（如微信输入法「按住 Ctrl+Win 说话」），Release=松开；
/// - toggle：Trigger=敲一下开始，Release 为空操作。
/// 快捷键来自用户设置，不硬编码。
/// </summary>
public sealed class ExternalImeVoiceProvider : IVoiceInputProvider
{
    private readonly IInputService _input;
    private readonly string _hotkey;
    private readonly string _triggerMode;

    public ExternalImeVoiceProvider(IInputService input, string hotkey, string triggerMode)
    {
        _input = input;
        _hotkey = string.IsNullOrWhiteSpace(hotkey) ? "ctrl+win" : hotkey;
        _triggerMode = string.IsNullOrWhiteSpace(triggerMode) ? "press_hold" : triggerMode;
    }

    public string Name => _triggerMode == "press_hold"
        ? $"外部输入法按住说话（保持 {_hotkey}）"
        : $"外部输入法语音（{_hotkey}）";

    public void Trigger()
    {
        if (_triggerMode == "press_hold") _input.HoldHotkey(_hotkey);
        else _input.SendHotkey(_hotkey);
    }

    public void Release()
    {
        if (_triggerMode == "press_hold") _input.ReleaseHotkey(_hotkey);
    }
}

/// <summary>本地 Whisper：接口预留，第一版未集成模型。</summary>
public sealed class LocalWhisperProvider : IVoiceInputProvider
{
    public string Name => "本地 Whisper（未集成）";
    public void Trigger() => throw new NotImplementedException("本地 Whisper 未在第一版集成。请使用微信输入法或 Windows 语音输入。");
    public void Release() { }
}

public static class VoiceProviderFactory
{
    public static IVoiceInputProvider Create(AppSettings settings, IInputService input) =>
        settings.VoiceMode switch
        {
            "external_ime" => new ExternalImeVoiceProvider(input, settings.VoiceHotkey, settings.VoiceTriggerMode),
            "whisper" => new LocalWhisperProvider(),
            _ => new WindowsVoiceProvider(input),
        };
}
