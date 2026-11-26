using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using QiangAssistant.Core;

namespace QiangAssistant.App.UI;

public partial class HistoryWindow : Window
{
    /// <summary>
    /// 一行产物。历史活得比文件久，所以存在性在装载时算一次：文件没了就把链接灰掉并写明「已删除」，
    /// 而不是让用户点一下换来系统那句「Windows 找不到文件」。
    /// </summary>
    internal sealed class OutputLine
    {
        public string FullPath { get; init; } = "";
        public bool Exists { get; init; }
        /// <summary>true = 这一行指向文件夹（多于三个产物时的「打开所在文件夹」），不是文件。</summary>
        public bool IsFolder { get; init; }
        public string Label { get; init; } = "";
    }

    private const int MaxLines = 3;

    private readonly TaskHistoryStore _history;
    private readonly Services.TaskExecutor? _executor;
    private List<TaskRecord> _all = new();

    public HistoryWindow(TaskHistoryStore history, Services.TaskExecutor? executor = null)
    {
        InitializeComponent();
        _history = history;
        _executor = executor;
        MenuRerun.Visibility = executor is null ? Visibility.Collapsed : Visibility.Visible;
        Reload();
    }

    /// <summary>重读历史文件。窗口是复用的（App 里留着实例），所以再次从菜单点开时必须显式刷一次，
    /// 否则用户看到的是上一次打开时的快照——刚录完的那条根本不在里面。</summary>
    public void Reload()
    {
        _all = _history.LoadRecent(300);
        ApplyFilter();
    }

    /// <summary>按筛选条件把记录挂到列表。匿名行里带上原始记录，重跑时取用。</summary>
    private void ApplyFilter()
    {
        var tag = (CmbFilter.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag?.ToString() ?? "all";
        var rows = tag switch
        {
            "ok" => _all.Where(r => r.Success),
            "fail" => _all.Where(r => !r.Success),
            _ => _all,
        };
        List.ItemsSource = rows.Select(r => new
        {
            TimeText = r.Time.ToString("MM-dd HH:mm:ss"),
            r.UserCommand,
            r.Target,
            r.ToolName,
            // 进程类任务（打开网页、锁屏、发微信）没有产物，这一列空着，状态就是这行唯一的交代。
            ResultText = r.Success ? "已完成" : "失败",
            DurationText = $"{r.DurationMs / 1000.0:F1}s",
            Outputs = BuildOutputs(r.OutputFiles),
            Record = r,
        }).ToList();
    }

    private void OnFilterChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => ApplyFilter();

    /// <summary>右键「重新执行这条指令」：把当时的原话再跑一遍。对话类指令照样能跑，文件类最好配合指代。</summary>
    private void OnRerun(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is null || _executor is null) return;
        var record = (TaskRecord)List.SelectedItem.GetType().GetProperty("Record")!.GetValue(List.SelectedItem)!;
        var text = record.UserCommand;
        if (string.IsNullOrWhiteSpace(text) || text == "录屏")
        {
            MessageBox.Show("这条记录没有可重跑的原始指令。", "强哥小秘", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        Close();
        _ = _executor.RunTextCommandAsync(text);
    }

    private static List<OutputLine> BuildOutputs(List<string> files)
    {
        var lines = files.Take(MaxLines).Select(p => new OutputLine
        {
            FullPath = p,
            Exists = File.Exists(p),
            Label = File.Exists(p) ? p : Path.GetFileName(p) + "（已删除）",
        }).ToList();
        if (files.Count <= MaxLines) return lines;
        var dir = Path.GetDirectoryName(files[0]) ?? "";
        lines.Add(new OutputLine
        {
            IsFolder = true,
            Exists = Directory.Exists(dir),
            FullPath = dir,
            Label = $"…共 {files.Count} 个，打开所在文件夹",
        });
        return lines;
    }

    private void OnOpenOutput(object sender, RoutedEventArgs e)
    {
        if (sender is not Hyperlink { DataContext: OutputLine o }) return;
        e.Handled = true;
        if (!o.Exists) return;
        try
        {
            // UseShellExecute 让它走系统的关联程序：文档用默认阅读器、视频用播放器、文件夹用资源管理器。
            Process.Start(new ProcessStartInfo { FileName = o.FullPath, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"打不开：{ex.Message}", "强哥小秘", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// 右键菜单：定位到产物所在的文件夹。左点那一下是"打开这个文件"，看完文件想回去翻旁边几个
    /// 产物就得自己开资源管理器一层层找——用户要的就是这一下。带 <c>/select</c> 把它在窗口里高亮出来，
    /// 那才是资源管理器「打开文件位置」的读法；那一行本来就是文件夹（产物多于三行的兜底）就直接开。
    /// explorer 即使成功也常返回非 0，所以不判退出码。
    /// </summary>
    private void OnRevealFolder(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { DataContext: OutputLine o }) return;
        var dir = o.IsFolder ? o.FullPath : Path.GetDirectoryName(o.FullPath);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
        {
            MessageBox.Show("所在文件夹已经不在了", "强哥小秘", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            var select = !o.IsFolder && o.Exists;
            Process.Start(new ProcessStartInfo("explorer.exe",
                select ? $"/select,\"{o.FullPath}\"" : $"\"{dir}\"") { UseShellExecute = false });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"打不开：{ex.Message}", "强哥小秘", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnClear(object sender, RoutedEventArgs e)
    {
        _history.Clear();
        Reload();
    }
}
