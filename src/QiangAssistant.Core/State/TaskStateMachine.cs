using System.Collections.Concurrent;

namespace QiangAssistant.Core;

/// <summary>任务状态机状态（全局统一，动作级与任务级共用）。</summary>
public enum QiangTaskState
{
    Received,
    AppLocated,
    TargetResolved,
    ActionPrepared,
    WaitingConfirmation,
    Executing,
    Verifying,
    Completed,
    Failed,
    Cancelled,
    NeedsUserInput,
}

public sealed record TaskStateEntry(string TaskId, QiangTaskState State, string? Detail, DateTime At);

/// <summary>
/// 任务状态存储（进程内）：记录每个任务的状态流转（含操作前/后状态与验证结果摘要），
/// 供气泡、历史与排障查询。失败任务不允许无限重试——由调用方依据状态决定。
/// </summary>
public sealed class TaskStateStore
{
    public static TaskStateStore Instance { get; } = new();

    private readonly ConcurrentDictionary<string, List<TaskStateEntry>> _tasks = new();
    private readonly ConcurrentQueue<TaskStateEntry> _recent = new();
    private const int RecentCapacity = 200;

    public void Transition(string taskId, QiangTaskState state, string? detail = null)
    {
        var entry = new TaskStateEntry(taskId, state, detail, DateTime.Now);
        var list = _tasks.GetOrAdd(taskId, _ => []);
        lock (list)
        {
            list.Add(entry);
            // 每个任务最多保留 40 条流转记录
            if (list.Count > 40) list.RemoveRange(0, list.Count - 40);
        }
        _recent.Enqueue(entry);
        while (_recent.Count > RecentCapacity && _recent.TryDequeue(out _)) { }
    }

    public List<TaskStateEntry> HistoryOf(string taskId) =>
        _tasks.TryGetValue(taskId, out var list) ? [.. list] : [];

    public QiangTaskState? Current(string taskId)
    {
        if (!_tasks.TryGetValue(taskId, out var list)) return null;
        lock (list) return list.Count > 0 ? list[^1].State : null;
    }

    public List<TaskStateEntry> Recent(int count = 20)
    {
        return [.. _recent.TakeLast(count)];
    }

    /// <summary>是否处于「可继续推进」的中间态（供暂停/恢复判断）。</summary>
    public static bool IsTransient(QiangTaskState state) =>
        state is QiangTaskState.Received or QiangTaskState.AppLocated or QiangTaskState.TargetResolved
            or QiangTaskState.ActionPrepared or QiangTaskState.Executing or QiangTaskState.Verifying;
}
