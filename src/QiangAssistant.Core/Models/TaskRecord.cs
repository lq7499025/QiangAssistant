namespace QiangAssistant.Core;

/// <summary>一条任务历史记录。绝不记录 API Key / 密码 / 敏感 Token。</summary>
public sealed class TaskRecord
{
    public DateTime Time { get; set; } = DateTime.Now;
    public string UserCommand { get; set; } = "";
    public string Target { get; set; } = "";
    public string ToolId { get; set; } = "";
    public string ToolName { get; set; } = "";
    public bool Success { get; set; }
    public string Result { get; set; } = "";
    public double DurationMs { get; set; }
    public List<string> OutputFiles { get; set; } = new();
}
