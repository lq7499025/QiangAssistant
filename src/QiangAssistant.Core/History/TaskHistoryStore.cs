using System.Text;

namespace QiangAssistant.Core;

/// <summary>
/// 任务历史：JSONL 追加写。按 HistoryKeepDays 自动清理。
/// 调用方负责不写入敏感字段（API Key / 密码 / Token）。
/// </summary>
public sealed class TaskHistoryStore
{
    private readonly string _file;
    private readonly int _keepDays;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public TaskHistoryStore(string? file = null, int keepDays = 30)
    {
        _file = file ?? Paths.HistoryFile;
        _keepDays = keepDays;
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        Prune();
    }

    public void Add(TaskRecord record)
    {
        try
        {
            Gate.Wait();
            try { File.AppendAllText(_file, QiangAssistant.Core.Json.SerializeCompact(record) + Environment.NewLine, new UTF8Encoding(false)); }
            finally { Gate.Release(); }
        }
        catch { /* 历史写入失败不影响任务 */ }
    }

    public List<TaskRecord> LoadRecent(int max = 200)
    {
        try
        {
            if (!File.Exists(_file)) return new List<TaskRecord>();
            var lines = File.ReadAllLines(_file, Encoding.UTF8);
            var list = new List<TaskRecord>();
            foreach (var line in lines.Reverse())
            {
                if (list.Count >= max) break;
                var r = QiangAssistant.Core.Json.Deserialize<TaskRecord>(line);
                if (r is not null) list.Add(r);
            }
            return list;
        }
        catch { return new List<TaskRecord>(); }
    }

    public void Clear()
    {
        try { Gate.Wait(); try { File.Delete(_file); } finally { Gate.Release(); } } catch { }
    }

    private void Prune()
    {
        try
        {
            if (!File.Exists(_file)) return;
            var cutoff = DateTime.Now.AddDays(-_keepDays);
            var keep = new StringBuilder();
            foreach (var line in File.ReadLines(_file, Encoding.UTF8))
            {
                var r = QiangAssistant.Core.Json.Deserialize<TaskRecord>(line);
                if (r is null || r.Time < cutoff) continue;
                keep.Append(line).Append('\n');
            }
            File.WriteAllText(_file, keep.ToString(), new UTF8Encoding(false));
        }
        catch { }
    }
}
