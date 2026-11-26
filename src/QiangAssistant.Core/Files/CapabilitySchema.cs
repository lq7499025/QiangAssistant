namespace QiangAssistant.Core;

/// <summary>参数控件类型。比例不设独立类型——用 Choice 存 "16:9"，由工具端自行解析。</summary>
public enum ParamKind { Int, Double, Bool, Text, Choice }

public sealed record ParamChoice(string Value, string Label);

/// <summary>
/// 文件菜单参数层的一个输入项。Schema 非空的动作点击后在面板内展开控件，
/// 本地确定性执行，不经过自然语言/大模型通道。
/// </summary>
public sealed record ParamField(
    string Key,
    string Label,
    ParamKind Kind,
    string? Default = null,
    double? Min = null,
    double? Max = null,
    string? Unit = null,
    IReadOnlyList<ParamChoice>? Choices = null,
    string? Placeholder = null)
{
    /// <summary>整数输入（像素、KB、dB…）。0 常用作「自动/不指定」；null 表示留空且不下发该参数。</summary>
    public static ParamField Int(string key, string label, int? @default, string unit = "", double? min = null, double? max = null) =>
        new(key, label, ParamKind.Int, @default?.ToString(System.Globalization.CultureInfo.InvariantCulture), min, max, unit);

    public static ParamField Double(string key, string label, double? @default, string unit = "", double? min = null, double? max = null) =>
        new(key, label, ParamKind.Double, @default?.ToString(System.Globalization.CultureInfo.InvariantCulture), min, max, unit);

    public static ParamField Flag(string key, string label, bool @default = true) =>
        new(key, label, ParamKind.Bool, @default ? "true" : "false");

    public static ParamField Text(string key, string label, string placeholder = "", string? @default = null) =>
        new(key, label, ParamKind.Text, @default, Placeholder: placeholder);

    /// <summary>单选。选项少时渲染成一排 chip，多时渲染成下拉。</summary>
    public static ParamField Choice(string key, string label, string @default, params (string Value, string Label)[] options) =>
        new(key, label, ParamKind.Choice, @default,
            Choices: options.Select(o => new ParamChoice(o.Value, o.Label)).ToList());
}
