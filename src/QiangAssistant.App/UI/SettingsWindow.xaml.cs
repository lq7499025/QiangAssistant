using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QiangAssistant.App.Services;
using QiangAssistant.Core;
using QiangAssistant.Tools.Media;
using QiangAssistant.Tools.Office;
using QiangAssistant.Tools.Tools;

namespace QiangAssistant.App.UI;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly SettingsStore _store;
    private readonly DpapiSecretStore _secrets;
    private readonly AgentClient _agent;
    private readonly ILog _log;
    private readonly DiagnosticService _diagnostics;
    /// <summary>Load() 期间的 SelectionChanged 不算用户操作：那时候按预设回写会把用户刚存的自定义配置盖掉。</summary>
    private bool _loading = true;
    private string? _diagFile;

    public SettingsWindow(AppSettings settings, SettingsStore store, DpapiSecretStore secrets,
        AgentClient agent, ILog log, TaskHistoryStore history)
    {
        InitializeComponent();
        _settings = settings;
        _store = store;
        _secrets = secrets;
        _agent = agent;
        _log = log;
        _diagnostics = new DiagnosticService(settings, secrets, agent, history, log);
        foreach (var v in LlmVendor.All)
            CmbVendor.Items.Add(new ComboBoxItem { Content = v.Name, Tag = v.Tag });
        CmbVendor.Items.Add(new ComboBoxItem { Content = LlmVendor.Custom.Name, Tag = LlmVendor.Custom.Tag });
        Load();
        LoadMemory();
    }

    private void Load()
    {
        SldBallSize.Value = Math.Clamp(_settings.BallSizeDip, SldBallSize.Minimum, SldBallSize.Maximum);
        ChkSnap.IsChecked = _settings.SnapToEdge;
        ChkAutostart.IsChecked = _settings.StartWithWindows;
        ChkZoom.IsChecked = _settings.RecordingZoom;
        SelectTag(CmbRecFps, _settings.RecordingFps.ToString());
        SelectTag(CmbZoomStyle, _settings.RecordingZoomStyle);
        SelectTag(CmbFrameStyle, _settings.RecordingFrameStyle);
        SldZoom.Value = Math.Clamp(_settings.RecordingZoomLevel, SldZoom.Minimum, SldZoom.Maximum);
        SldLead.Value = Math.Clamp(_settings.RecordingLeadSec, SldLead.Minimum, SldLead.Maximum);
        ChkBlur.IsChecked = _settings.RecordingMotionBlur;
        ChkExport4K.IsChecked = _settings.RecordingExport4K;
        SldTilt.Value = Math.Clamp(_settings.RecordingTiltPercent, SldTilt.Minimum, SldTilt.Maximum);
        TxtRecDir.Text = _settings.RecordingOutputDir;
        TxtBaseUrl.Text = _settings.LlmBaseUrl;
        TxtModel.Text = _settings.LlmModel;
        TxtVisionModel.Text = _settings.VisionModel;
        ChkUseLlm.IsChecked = _settings.UseLlmRouter;
        foreach (ComboBoxItem it2 in CmbVoiceTrigger.Items)
            if ((string)it2.Tag! == _settings.VoiceTriggerMode) CmbVoiceTrigger.SelectedItem = it2;
        foreach (ComboBoxItem it in CmbVoiceMode.Items)
            if ((string)it.Tag! == _settings.VoiceMode) CmbVoiceMode.SelectedItem = it;
        TxtVoiceHotkey.Text = _settings.VoiceHotkey;
        TxtVoiceHold.Text = _settings.VoiceHoldMs.ToString();
        TxtFFmpeg.Text = _settings.FFmpegPath;
        TxtSevenZip.Text = _settings.SevenZipPath;
        TxtLibreOffice.Text = _settings.LibreOfficePath;
        TxtGhostscript.Text = _settings.GhostscriptPath;
        ChkUploadShot.IsChecked = _settings.AllowUploadScreenshots;
        TxtHistoryDays.Text = _settings.HistoryKeepDays.ToString();
        TxtPort.Text = _settings.AgentPort.ToString();
        var vendor = LlmVendor.Match(_settings.LlmBaseUrl, _settings.LlmModel, _settings.VisionModel);
        SelectTag(CmbVendor, vendor.Tag);
        TxtVendorHint.Text = vendor.Hint;
        _loading = false;
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        _settings.BallSizeDip = (int)Math.Round(SldBallSize.Value);
        _settings.SnapToEdge = ChkSnap.IsChecked == true;
        _settings.StartWithWindows = ChkAutostart.IsChecked == true;
        _settings.RecordingZoom = ChkZoom.IsChecked == true;
        _settings.RecordingFps = int.TryParse((CmbRecFps.SelectedItem as ComboBoxItem)?.Tag as string, out var fps) ? fps : 60;
        _settings.RecordingZoomStyle = (CmbZoomStyle.SelectedItem as ComboBoxItem)?.Tag as string ?? "2d";
        _settings.RecordingFrameStyle = (CmbFrameStyle.SelectedItem as ComboBoxItem)?.Tag as string ?? "blur";
        _settings.RecordingZoomLevel = Math.Round(SldZoom.Value, 2);
        _settings.RecordingLeadSec = Math.Round(SldLead.Value, 2);
        _settings.RecordingMotionBlur = ChkBlur.IsChecked == true;
        _settings.RecordingExport4K = ChkExport4K.IsChecked == true;
        _settings.RecordingTiltPercent = Math.Round(SldTilt.Value, 1);
        _settings.RecordingOutputDir = TxtRecDir.Text.Trim();
        _settings.LlmBaseUrl = TxtBaseUrl.Text.Trim();
        _settings.LlmModel = TxtModel.Text.Trim();
        _settings.VisionModel = TxtVisionModel.Text.Trim();
        _settings.UseLlmRouter = ChkUseLlm.IsChecked == true;
        _settings.VoiceMode = (CmbVoiceMode.SelectedItem as ComboBoxItem)?.Tag as string ?? "windows";
        _settings.VoiceTriggerMode = (CmbVoiceTrigger.SelectedItem as ComboBoxItem)?.Tag as string ?? "press_hold";
        _settings.VoiceHotkey = TxtVoiceHotkey.Text.Trim();
        if (int.TryParse(TxtVoiceHold.Text, out var hold)) _settings.VoiceHoldMs = Math.Clamp(hold, 150, 3000);
        _settings.FFmpegPath = TxtFFmpeg.Text.Trim();
        _settings.SevenZipPath = TxtSevenZip.Text.Trim();
        _settings.LibreOfficePath = TxtLibreOffice.Text.Trim();
        _settings.GhostscriptPath = TxtGhostscript.Text.Trim();
        _settings.AllowUploadScreenshots = ChkUploadShot.IsChecked == true;
        if (int.TryParse(TxtHistoryDays.Text, out var days)) _settings.HistoryKeepDays = Math.Clamp(days, 1, 365);
        if (int.TryParse(TxtPort.Text, out var port)) _settings.AgentPort = Math.Clamp(port, 1024, 65535);
        _store.Save(_settings);
        App.GlobalSnapToEdge = _settings.SnapToEdge;
        App.GlobalVoiceHoldMs = _settings.VoiceHoldMs;
        App.GlobalBallSize = _settings.BallSizeDip;
        App.ApplyBallSize?.Invoke(_settings.BallSizeDip);
        SetAutostart(_settings.StartWithWindows);
        MessageBox.Show("设置已保存。", "强哥小秘", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>拖动滑块即时预览图标大小，不必等到点保存。</summary>
    private void OnBallSizeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        App.ApplyBallSize?.Invoke((int)Math.Round(SldBallSize.Value));
    }

    /// <summary>右键菜单/滚轮改了尺寸时，把设置页滑块同步过来（不触发即时预览回调）。</summary>
    public void SyncBallSize(int dip)
    {
        if (Math.Abs(SldBallSize.Value - dip) < 1) return;
        var prev = _loading;
        _loading = true;
        SldBallSize.Value = Math.Clamp(dip, SldBallSize.Minimum, SldBallSize.Maximum);
        _loading = prev;
    }

    private static void SelectTag(ComboBox box, string tag)
    {
        foreach (ComboBoxItem it in box.Items)
            if ((string)it.Tag! == tag) { box.SelectedItem = it; return; }
    }

    /// <summary>
    /// 选厂商 = 覆盖式填好那三行，并且当场落盘。落盘而不是等右下角「保存」，是因为这一页的常规动线是
    /// 选厂商 → 贴 Key → 点「保存密钥」，那三个框用户全程不用碰；只在内存里改会让「测试连接」和实际调用打两个地址。
    /// 自定义只解锁输入框，不覆盖用户已经填好的东西。
    /// </summary>
    private void OnVendorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var vendor = LlmVendor.Find((CmbVendor.SelectedItem as ComboBoxItem)?.Tag as string);
        TxtVendorHint.Text = vendor.Hint;
        if (vendor.Tag == LlmVendor.Custom.Tag) return;
        TxtBaseUrl.Text = vendor.BaseUrl;
        TxtModel.Text = vendor.Model;
        TxtVisionModel.Text = vendor.VisionModel;
        _settings.LlmBaseUrl = vendor.BaseUrl;
        _settings.LlmModel = vendor.Model;
        _settings.VisionModel = vendor.VisionModel;
        _store.Save(_settings);
    }

    private void OnSaveKey(object sender, RoutedEventArgs e)
    {
        var key = TxtApiKey.Password.Trim();
        if (key.Length == 0) { TxtTestResult.Text = "密钥为空"; return; }
        _secrets.SetSecret("llm_key", key);
        TxtApiKey.Clear();
        TxtTestResult.Text = "密钥已加密保存";
    }

    private void OnTest(object sender, RoutedEventArgs e)
    {
        TxtTestResult.Text = "测试中…";
        // 测的是框里当前那份配置，不是上次保存的：选完厂商直接点测试，不该还在打旧地址。
        var (baseUrl, model) = (TxtBaseUrl.Text.Trim(), TxtModel.Text.Trim());
        Task.Run(async () =>
        {
            var (ok, msg) = await _agent.TestLlmAsync(baseUrl, model);
            Dispatcher.Invoke(() =>
            {
                TxtTestResult.Text = msg;
                TxtTestResult.Foreground = new SolidColorBrush(ok ? Color.FromRgb(0x2E, 0x7D, 0x32) : Color.FromRgb(0xC6, 0x28, 0x28));
            });
        });
    }

    private void OnDetect(object sender, RoutedEventArgs e)
    {
        var ffmpeg = new FFmpegService(_settings, _log);
        if (ffmpeg.Detect() is { } f) TxtFFmpeg.Text = f;
        var office = new OfficeService(_settings, _log);
        if (office.DetectLibreOffice() is { } lo) TxtLibreOffice.Text = lo;
        var pdfSvc = new Tools.Pdf.PdfService(_settings, _log);
        if (pdfSvc.DetectGhostscript() is { } gs) TxtGhostscript.Text = gs;
        var archive = new Tools.Archive.ArchiveService(_settings, _log);
        if (archive.DetectSevenZip() is { } sz) TxtSevenZip.Text = sz;
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// 生成要探一遍引擎、问一次 agent 健康，最坏三四秒，不能站在 UI 线程上等。
    /// 做完顺手在资源管理器里把文件选出来：下一步就是把它拖进聊天窗口发出去，
    /// 只给一行路径等于让人自己翻三层目录。
    /// </summary>
    private void OnDiagnostic(object sender, RoutedEventArgs e)
    {
        BtnDiag.IsEnabled = false;
        TxtDiag.Text = "正在收集机器信息和日志…";
        Task.Run(() =>
        {
            string? file = null;
            try { file = _diagnostics.Generate(); }
            catch (Exception ex) { _log.Error("生成诊断文档失败", ex); }
            Dispatcher.Invoke(() =>
            {
                BtnDiag.IsEnabled = true;
                if (file is null) { TxtDiag.Text = "生成失败，详情见日志目录。"; return; }
                _diagFile = file;
                TxtDiag.Text = $"已生成：{file}";
                Reveal(file);
            });
        });
    }

    private void OnDiagnosticOpen(object sender, RoutedEventArgs e) => Reveal(_diagFile ?? Paths.DiagnosticsDir);

    private static void Reveal(string path)
    {
        var explorer = new ProcessExplorerLauncher();
        if (System.IO.Directory.Exists(path)) explorer.OpenDirectory(path);
        else explorer.SelectFile(path);
    }

    /// <summary>
    /// 录屏目录用系统自带的文件夹选择框（.NET 8 WPF 的 OpenFolderDialog，不引 WinForms）。
    /// 只填进文本框，不落盘——保存按钮才是唯一的写入口，取消设置时不该留下半个目录。
    /// </summary>
    private void OnPickRecordingDir(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择录屏保存位置",
            InitialDirectory = System.IO.Directory.Exists(TxtRecDir.Text.Trim())
                ? TxtRecDir.Text.Trim() : Paths.RecordingsDir,
        };
        if (dlg.ShowDialog(this) == true) TxtRecDir.Text = dlg.FolderName;
    }

    private static void SetAutostart(bool enable)
    {
        try
        {
            const string keyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(keyPath, true);
            if (key is null) return;
            if (enable) key.SetValue("QiangAssistant", $"\"{Environment.ProcessPath}\"");
            else if (key.GetValue("QiangAssistant") is not null) key.DeleteValue("QiangAssistant");
        }
        catch { /* 注册表失败忽略 */ }
    }

    // ---------------- 记忆管理 ----------------

    private void LoadMemory()
    {
        try
        {
            TxtMemory.Text = AssistantMemory.Facts();
            var hist = System.IO.File.Exists(AssistantMemory.ChatHistoryFile);
            TxtMemoryHint.Text = hist
                ? "已有长期记忆与最近对话。改完点「保存记忆」立即生效。"
                : "还没有记忆。平时跟小秘多聊几次，它就开始记事了。";
        }
        catch { TxtMemory.Text = ""; }
    }

    private void OnSaveMemory(object sender, RoutedEventArgs e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(AssistantMemory.MemoryDir);
            System.IO.File.WriteAllText(AssistantMemory.FactsFile, TxtMemory.Text, new System.Text.UTF8Encoding(false));
            AssistantMemory.InvalidateFactsCache();
            TxtMemoryHint.Text = "已保存。下次对话生效。";
        }
        catch (Exception ex) { TxtMemoryHint.Text = $"保存失败：{ex.Message}"; }
    }

    private void OnOpenMemoryFile(object sender, RoutedEventArgs e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(AssistantMemory.MemoryDir);
            if (!System.IO.File.Exists(AssistantMemory.FactsFile))
                System.IO.File.WriteAllText(AssistantMemory.FactsFile, TxtMemory.Text, new System.Text.UTF8Encoding(false));
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AssistantMemory.FactsFile) { UseShellExecute = true });
        }
        catch (Exception ex) { MessageBox.Show($"打不开：{ex.Message}", "强哥小秘", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void OnClearChatHistory(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("清空最近聊天上下文？小秘会忘掉最近聊的内容（长期记忆不受影响）。",
                "强哥小秘", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        try
        {
            if (System.IO.File.Exists(AssistantMemory.ChatHistoryFile)) System.IO.File.Delete(AssistantMemory.ChatHistoryFile);
            TxtMemoryHint.Text = "聊天上下文已清空。";
        }
        catch (Exception ex) { TxtMemoryHint.Text = $"清空失败：{ex.Message}"; }
    }
}
