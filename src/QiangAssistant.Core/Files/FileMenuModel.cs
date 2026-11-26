namespace QiangAssistant.Core;

public sealed record FileMenuModel(
    string Title,
    string Hint,
    IReadOnlyList<FileDescriptor> Files,
    IReadOnlyList<FileCapabilityAction> Actions);

public sealed class FileMenuModelBuilder(
    IFileInspector inspector,
    FileCapabilityCatalog catalog)
{
    public FileMenuModel Build(
        IEnumerable<string> paths,
        IReadOnlyCollection<IQiangTool> tools)
    {
        var files = inspector.InspectMany(paths);
        if (files.Count == 0)
            throw new ArgumentException("至少需要一个文件目标。", nameof(paths));

        var title = files.Count == 1
            ? Path.GetFileName(files[0].Path)
            : $"已放入 {files.Count} 个项目";
        var hint = files[0].Category switch
        {
            FileCategory.Video => "对它说一句话，如：截取前 15 秒",
            FileCategory.Image => "对它说一句话，如：无损压缩",
            FileCategory.Pdf => "对它说一句话，如：转成 Word",
            FileCategory.Audio => "对它说一句话，如：转成 MP3",
            FileCategory.Word => "对它说一句话，如：转成 PDF",
            FileCategory.Excel => "对它说一句话，如：转成 PDF",
            FileCategory.Ppt => "对它说一句话，如：转成 PDF",
            FileCategory.Ebook => "对它说一句话，如：转成 TXT",
            FileCategory.Text => "对它说一句话，如：转为 UTF-8",
            _ => "对这些文件说一句话…",
        };

        return new(title, hint, files, catalog.GetActions(files, tools));
    }
}
