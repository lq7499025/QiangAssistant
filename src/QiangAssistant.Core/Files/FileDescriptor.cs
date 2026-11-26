namespace QiangAssistant.Core;

public sealed record FileDescriptor(
    string Path,
    bool IsDirectory,
    FileCategory Category,
    string Format,
    string MimeType,
    long Size,
    DateTimeOffset LastWriteTime,
    double Confidence,
    string? Warning);

public interface IFileInspector
{
    FileDescriptor Inspect(string path);
    IReadOnlyList<FileDescriptor> InspectMany(IEnumerable<string> paths);
}
