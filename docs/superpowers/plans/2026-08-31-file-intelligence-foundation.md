# File Intelligence Foundation Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Replace extension-only, static file menus with content-aware file descriptors and a capability-driven menu while preserving the existing deterministic tool execution layer.

**Architecture:** `FileInspector` identifies files from signatures and lightweight OpenXML inspection. `FileCapabilityCatalog` maps homogeneous or mixed targets to registered `IQiangTool` actions, and `FileMenuModelBuilder` gives WPF a presentation-ready model whose buttons forward exact tool IDs and parameters to `TaskExecutor`.

**Tech Stack:** C# 12, .NET 8, WPF, `System.IO.Compression`, xUnit 2.9.2.

**Spec:** `docs/superpowers/specs/2026-08-31-file-capability-engine-design.md`

## Global Constraints

- Windows 10/11 x64 and .NET 8 remain the runtime baseline.
- Keep `IQiangTool` and `ToolRegistry` as the deterministic execution layer.
- File contents remain local; this plan adds no cloud upload.
- Do not add ordinary single-file rename, move, copy, delete, open, or properties actions to the qiang menu.
- Default behavior never overwrites a source file.
- Catalog actions must reference registered tool IDs exactly; synthetic IDs such as `file.video.convert.mp4` are forbidden.
- New behavior follows test-first red-green-refactor cycles.
- Existing user files and generated fixtures are never deleted by setup or verification commands.

---

## File Map

- Create `src/QiangAssistant.Core/Files/FileDescriptor.cs`: immutable inspection result and inspector interface.
- Create `src/QiangAssistant.Core/Files/FileInspector.cs`: signature, OpenXML, extension fallback, and mismatch warning logic.
- Create `src/QiangAssistant.Core/Files/FileCapability.cs`: action state and exact execution payload.
- Create `src/QiangAssistant.Core/Files/FileCapabilityCatalog.cs`: declarative target-to-action matching and ranking.
- Create `src/QiangAssistant.Core/Files/FileMenuModel.cs`: presentation model shared by WPF and tests.
- Modify `src/QiangAssistant.Core/Util/FileTypes.cs`: keep extension fallback; retire the static menu mapping.
- Modify `src/QiangAssistant.App/UI/FileActionWindow.cs`: render dynamic actions and execute exact tool IDs.
- Modify `src/QiangAssistant.App/Services/BallController.cs` and `src/QiangAssistant.App/App.xaml.cs`: inject dependencies.
- Modify `src/QiangAssistant.Tools/QiangAssistant.Tools.csproj`: align PDFtoImage with 5.2.0.
- Create `tests/QiangAssistant.Tests/FileInspectorTests.cs` and `FileCapabilityCatalogTests.cs`.
- Create `.gitignore` and initialize version control before production edits.

### Task 1: Establish a Reproducible Baseline

**Files:**
- Create: `.gitignore`
- Modify: `src/QiangAssistant.Tools/QiangAssistant.Tools.csproj`
- Verify: `QiangAssistant.sln`

**Interfaces:**
- Consumes: current unversioned source and the PDFtoImage 5.1.6 resolution warning.
- Produces: a Git baseline and an exact PDFtoImage 5.2.0 dependency.

- [ ] **Step 1: Record the pre-change baseline**

Run:

```powershell
dotnet test QiangAssistant.sln --configuration Debug --no-restore --verbosity minimal
```

Expected: 111 tests pass and output contains `NU1603` for PDFtoImage.

- [ ] **Step 2: Add repository exclusions**

Create `.gitignore`:

```gitignore
**/bin/
**/obj/
.vs/
.idea/
*.user
*.suo
agent/.venv/
agent/__pycache__/
**/__pycache__/
*.pyc
*.log
artifacts/
publish/
TestResults/
tests/fixtures/*_compressed.*
tests/fixtures/*_converted.*
tests/fixtures/*_audio.*
tests/fixtures/*_extracted/
```

- [ ] **Step 3: Align the package version**

Replace:

```xml
<PackageReference Include="PDFtoImage" Version="5.1.6" />
```

with:

```xml
<PackageReference Include="PDFtoImage" Version="5.2.0" />
```

- [ ] **Step 4: Verify restore and tests**

Run:

```powershell
dotnet restore QiangAssistant.sln
dotnet test QiangAssistant.sln --configuration Debug --no-restore --verbosity minimal
```

Expected: restore exits 0 without `NU1603` and all 111 tests pass.

- [ ] **Step 5: Initialize and commit the source baseline**

Run:

```powershell
git init
git add .gitignore Directory.Build.props QiangAssistant.sln README.md HANDOFF.md docs scripts src tests tools agent
git commit -m "chore: establish QiangAssistant source baseline"
```

Expected: `git status --short` is empty. If Git identity is unavailable, preserve staged files and report the exact error without inventing an identity.

### Task 2: Detect Real File Formats

**Files:**
- Create: `src/QiangAssistant.Core/Files/FileDescriptor.cs`
- Create: `src/QiangAssistant.Core/Files/FileInspector.cs`
- Test: `tests/QiangAssistant.Tests/FileInspectorTests.cs`

**Interfaces:**
- Consumes: `FileCategory` and `FileTypes.Detect(string path)` as the extension fallback.
- Produces: `IFileInspector.Inspect(string path)`, `InspectMany(IEnumerable<string>)`, and immutable `FileDescriptor` values.

- [ ] **Step 1: Write failing inspection tests**

Create `FileInspectorTests.cs`:

```csharp
using System.IO.Compression;
using QiangAssistant.Core;
using Xunit;

namespace QiangAssistant.Tests;

public sealed class FileInspectorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "qiang_inspect_" + Guid.NewGuid().ToString("N"));
    public FileInspectorTests() => Directory.CreateDirectory(_dir);

    [Fact]
    public void PngSignatureWinsOverTxtExtension()
    {
        var path = Path.Combine(_dir, "renamed.txt");
        File.WriteAllBytes(path, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var result = new FileInspector().Inspect(path);
        Assert.Equal(FileCategory.Image, result.Category);
        Assert.Equal("png", result.Format);
        Assert.Equal("image/png", result.MimeType);
        Assert.Equal(1.0, result.Confidence);
        Assert.Contains("扩展名", result.Warning);
    }

    [Fact]
    public void OpenXmlContentTypeDistinguishesDocxFromZip()
    {
        var path = Path.Combine(_dir, "report.bin");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("[Content_Types].xml");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("<Types><Override ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
        }
        var result = new FileInspector().Inspect(path);
        Assert.Equal(FileCategory.Word, result.Category);
        Assert.Equal("docx", result.Format);
    }

    [Fact]
    public void UnknownContentFallsBackToExtension()
    {
        var path = Path.Combine(_dir, "notes.md");
        File.WriteAllText(path, "# 小秘");
        var result = new FileInspector().Inspect(path);
        Assert.Equal(FileCategory.Text, result.Category);
        Assert.Equal("md", result.Format);
        Assert.Equal(0.65, result.Confidence);
        Assert.Null(result.Warning);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }
}
```

- [ ] **Step 2: Verify RED**

Run:

```powershell
dotnet test tests/QiangAssistant.Tests/QiangAssistant.Tests.csproj --no-restore --filter FullyQualifiedName~FileInspectorTests
```

Expected: compilation fails because `FileInspector` and `FileDescriptor` do not exist.

- [ ] **Step 3: Add the descriptor contract**

Create `FileDescriptor.cs`:

```csharp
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
```

- [ ] **Step 4: Implement bounded content inspection**

Create `FileInspector.cs` with:

```csharp
using System.IO.Compression;
using System.Text;

namespace QiangAssistant.Core;

public sealed class FileInspector : IFileInspector
{
    public IReadOnlyList<FileDescriptor> InspectMany(IEnumerable<string> paths) =>
        paths.Distinct(StringComparer.OrdinalIgnoreCase).Select(Inspect).ToList();

    public FileDescriptor Inspect(string path)
    {
        var full = Path.GetFullPath(path);
        if (Directory.Exists(full))
        {
            var d = new DirectoryInfo(full);
            return new(full, true, FileCategory.Folder, "folder", "inode/directory",
                0, d.LastWriteTimeUtc, 1.0, null);
        }
        if (!File.Exists(full)) throw new FileNotFoundException("文件不存在。", full);
        var info = new FileInfo(full);
        var fallback = FileTypes.Detect(full);
        var ext = info.Extension.TrimStart('.').ToLowerInvariant();
        var detected = DetectContent(full);
        var category = detected?.Category ?? fallback;
        var format = detected?.Format ?? (ext.Length == 0 ? "unknown" : ext);
        var mime = detected?.Mime ?? MimeFromCategory(category);
        var warning = detected is not null && fallback != FileCategory.Other && fallback != category
            ? $"文件内容是 {format.ToUpperInvariant()}，与扩展名 .{ext} 不一致。" : null;
        return new(full, false, category, format, mime, info.Length,
            info.LastWriteTimeUtc, detected is null ? 0.65 : 1.0, warning);
    }

    private static (FileCategory Category, string Format, string Mime)? DetectContent(string path)
    {
        Span<byte> header = stackalloc byte[16];
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var count = stream.Read(header);
        var h = header[..count];
        if (h.StartsWith([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])) return (FileCategory.Image, "png", "image/png");
        if (h.StartsWith([0xFF, 0xD8, 0xFF])) return (FileCategory.Image, "jpeg", "image/jpeg");
        if (h.StartsWith("GIF87a"u8) || h.StartsWith("GIF89a"u8)) return (FileCategory.Image, "gif", "image/gif");
        if (h.StartsWith("%PDF-"u8)) return (FileCategory.Pdf, "pdf", "application/pdf");
        if (h.StartsWith([0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C])) return (FileCategory.Archive, "7z", "application/x-7z-compressed");
        if (h.StartsWith([0x52, 0x61, 0x72, 0x21, 0x1A, 0x07])) return (FileCategory.Archive, "rar", "application/vnd.rar");
        if (h.StartsWith("fLaC"u8)) return (FileCategory.Audio, "flac", "audio/flac");
        if (h.StartsWith("OggS"u8)) return (FileCategory.Audio, "ogg", "audio/ogg");
        if (h.StartsWith("ID3"u8)) return (FileCategory.Audio, "mp3", "audio/mpeg");
        if (count >= 12 && Encoding.ASCII.GetString(h[8..12]) == "WAVE") return (FileCategory.Audio, "wav", "audio/wav");
        if (count >= 12 && Encoding.ASCII.GetString(h[4..8]) == "ftyp") return (FileCategory.Video, "mp4", "video/mp4");
        if (h.StartsWith([0x50, 0x4B, 0x03, 0x04])) return DetectZipFamily(path);
        return null;
    }

    private static (FileCategory, string, string) DetectZipFamily(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.GetEntry("[Content_Types].xml");
            if (entry is null) return (FileCategory.Archive, "zip", "application/zip");
            using var reader = new StreamReader(entry.Open());
            var xml = reader.ReadToEnd();
            if (xml.Contains("wordprocessingml.document.main+xml", StringComparison.Ordinal))
                return (FileCategory.Word, "docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document");
            if (xml.Contains("spreadsheetml.sheet.main+xml", StringComparison.Ordinal))
                return (FileCategory.Excel, "xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
            if (xml.Contains("presentationml.presentation.main+xml", StringComparison.Ordinal))
                return (FileCategory.Ppt, "pptx", "application/vnd.openxmlformats-officedocument.presentationml.presentation");
            return (FileCategory.Archive, "zip", "application/zip");
        }
        catch (InvalidDataException)
        {
            return (FileCategory.Archive, "zip", "application/zip");
        }
    }

    private static string MimeFromCategory(FileCategory category) => category switch
    {
        FileCategory.Image => "image/*",
        FileCategory.Video => "video/*",
        FileCategory.Audio => "audio/*",
        FileCategory.Pdf => "application/pdf",
        FileCategory.Word => "application/msword",
        FileCategory.Excel => "application/vnd.ms-excel",
        FileCategory.Ppt => "application/vnd.ms-powerpoint",
        FileCategory.Text => "text/plain",
        _ => "application/octet-stream",
    };
}
```

- [ ] **Step 5: Verify GREEN and commit**

Run:

```powershell
dotnet test tests/QiangAssistant.Tests/QiangAssistant.Tests.csproj --no-restore --filter FullyQualifiedName~FileInspectorTests
dotnet test QiangAssistant.sln --configuration Debug --no-restore --verbosity minimal
git add src/QiangAssistant.Core/Files tests/QiangAssistant.Tests/FileInspectorTests.cs
git commit -m "feat: inspect real file formats"
```

Expected: inspection tests and the full suite pass.

### Task 3: Build the Capability-Driven Menu Model

**Files:**
- Create: `src/QiangAssistant.Core/Files/FileCapability.cs`
- Create: `src/QiangAssistant.Core/Files/FileCapabilityCatalog.cs`
- Create: `src/QiangAssistant.Core/Files/FileMenuModel.cs`
- Test: `tests/QiangAssistant.Tests/FileCapabilityCatalogTests.cs`

**Interfaces:**
- Consumes: `FileDescriptor`, `IQiangTool.Id`, and existing exact tool IDs.
- Produces: `GetActions(IReadOnlyList<FileDescriptor>, IReadOnlyCollection<IQiangTool>)` and `Build(IEnumerable<string>, IReadOnlyCollection<IQiangTool>)`.

- [ ] **Step 1: Write failing catalog policy tests**

Create `FileCapabilityCatalogTests.cs`:

```csharp
using QiangAssistant.Core;
using Xunit;

namespace QiangAssistant.Tests;

public sealed class FileCapabilityCatalogTests
{
    private static FileDescriptor D(FileCategory category, string format = "bin") =>
        new(@"C:\fixture." + format, false, category, format, "application/octet-stream",
            10, DateTimeOffset.UnixEpoch, 1.0, null);

    [Fact]
    public void SingleImageOmitsExplorerBasics()
    {
        var actions = FileCapabilityCatalog.CreateDefault().GetActions(
            [D(FileCategory.Image, "png")], Tools("file.image.compress", "file.image.convert.png"));
        Assert.Contains(actions, a => a.ToolId == "file.image.compress");
        Assert.DoesNotContain(actions, a => a.ToolId is "file.open_file" or "file.open_folder"
            or "file.move" or "file.delete" or "file.rename");
    }

    [Fact]
    public void MultiImageAddsAiBatchRename()
    {
        var actions = FileCapabilityCatalog.CreateDefault().GetActions(
            [D(FileCategory.Image, "png"), D(FileCategory.Image, "jpeg")],
            Tools("file.image.compress", "file.batch.rename"));
        Assert.Contains(actions, a => a.ToolId == "file.batch.rename" && a.Label == "按规则批量重命名");
    }

    [Fact]
    public void VideoConversionUsesRegisteredGenericId()
    {
        var actions = FileCapabilityCatalog.CreateDefault().GetActions(
            [D(FileCategory.Video, "mov")], Tools("file.video.convert"));
        var mp4 = Assert.Single(actions, a => a.Label == "转 MP4");
        Assert.Equal("file.video.convert", mp4.ToolId);
        Assert.Equal("mp4", mp4.Parameters["format"]);
    }

    [Fact]
    public void UnregisteredActionsExplainUnavailability()
    {
        var actions = FileCapabilityCatalog.CreateDefault().GetActions([D(FileCategory.Pdf, "pdf")], []);
        Assert.All(actions, a => Assert.Equal(FileCapabilityState.Unavailable, a.State));
        Assert.All(actions, a => Assert.Equal("工具未注册", a.UnavailableReason));
    }

    private static IReadOnlyCollection<IQiangTool> Tools(params string[] ids) =>
        ids.Select(id => (IQiangTool)new FakeTool(id)).ToList();

    private sealed class FakeTool(string id) : IQiangTool
    {
        public string Id => id;
        public string Name => id;
        public string Description => id;
        public TargetType[] AcceptedTargetTypes => [TargetType.File, TargetType.Folder];
        public RiskLevel Risk => RiskLevel.Low;
        public bool CanExecute(ToolRequest request) => true;
        public Task<ToolResult> ExecuteAsync(ToolRequest request, IProgress<ToolProgress>? progress, CancellationToken ct) =>
            Task.FromResult(ToolResult.Ok("ok"));
    }
}
```

- [ ] **Step 2: Verify RED**

Run:

```powershell
dotnet test tests/QiangAssistant.Tests/QiangAssistant.Tests.csproj --no-restore --filter FullyQualifiedName~FileCapabilityCatalogTests
```

Expected: compilation fails because capability types do not exist.

- [ ] **Step 3: Add capability records**

Create `FileCapability.cs`:

```csharp
namespace QiangAssistant.Core;

public enum FileCapabilityState { Ready, NeedsInput, Unavailable }

public sealed record FileCapabilityAction(
    string ToolId,
    string Label,
    FileCapabilityState State,
    int Score,
    IReadOnlyDictionary<string, object?> Parameters,
    string? Prefill = null,
    string? UnavailableReason = null);
```

- [ ] **Step 4: Implement the declarative catalog**

Create `FileCapabilityCatalog.cs`. The private definitions must include these exact mappings:

```csharp
namespace QiangAssistant.Core;

public sealed class FileCapabilityCatalog
{
    private sealed record Definition(FileCategory Category, bool Multiple, string ToolId,
        string Label, int Score, Dictionary<string, object?> Parameters, string? Prefill);

    private readonly IReadOnlyList<Definition> _definitions;
    private FileCapabilityCatalog(IReadOnlyList<Definition> definitions) => _definitions = definitions;
    public static FileCapabilityCatalog CreateDefault() => new(BuildDefinitions());

    public IReadOnlyList<FileCapabilityAction> GetActions(
        IReadOnlyList<FileDescriptor> files, IReadOnlyCollection<IQiangTool> tools)
    {
        if (files.Count == 0) return [];
        var registered = tools.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var mixed = files.Select(f => f.Category).Distinct().Count() > 1;
        var category = mixed ? FileCategory.Other : files[0].Category;
        var multiple = files.Count > 1;
        return _definitions
            .Where(d => (d.Category == category || d.Category == FileCategory.Other) && (!d.Multiple || multiple))
            .GroupBy(d => new { d.ToolId, d.Label })
            .Select(g => g.OrderByDescending(d => d.Score).First())
            .Select(d =>
            {
                var state = registered.Contains(d.ToolId)
                    ? d.Prefill is null ? FileCapabilityState.Ready : FileCapabilityState.NeedsInput
                    : FileCapabilityState.Unavailable;
                return new FileCapabilityAction(d.ToolId, d.Label, state, d.Score, d.Parameters,
                    d.Prefill, state == FileCapabilityState.Unavailable ? "工具未注册" : null);
            })
            .OrderBy(a => a.State == FileCapabilityState.Unavailable)
            .ThenByDescending(a => a.Score)
            .ToList();
    }

    private static IReadOnlyList<Definition> BuildDefinitions()
    {
        static Definition D(FileCategory c, string id, string label, int score,
            bool multiple = false, string? prefill = null,
            params (string Key, object? Value)[] values) =>
            new(c, multiple, id, label, score,
                values.ToDictionary(x => x.Key, x => x.Value), prefill);

        return
        [
            D(FileCategory.Image, "file.image.compress", "压缩图片", 100),
            D(FileCategory.Image, "file.image.compress.lossless", "无损压缩", 95),
            D(FileCategory.Image, "file.image.convert.jpg", "转 JPG", 80),
            D(FileCategory.Image, "file.image.convert.png", "转 PNG", 79),
            D(FileCategory.Image, "file.image.convert.webp", "转 WebP", 78),
            D(FileCategory.Image, "file.batch.rename", "按规则批量重命名", 72, true),
            D(FileCategory.Video, "file.video.trim", "截取片段…", 100, false, "截取前 "),
            D(FileCategory.Video, "file.video.compress", "压缩视频", 95),
            D(FileCategory.Video, "file.video.extract_audio", "提取音频", 90),
            D(FileCategory.Video, "file.video.denoise", "降噪", 85),
            D(FileCategory.Video, "file.video.volume", "响度标准化", 84, false, null, ("normalize", true)),
            D(FileCategory.Video, "file.video.rotate", "顺时针旋转 90°", 82, false, null, ("mode", "cw90")),
            D(FileCategory.Video, "file.video.convert", "转 MP4", 80, false, null, ("format", "mp4")),
            D(FileCategory.Video, "file.video.convert", "转 MKV", 76, false, null, ("format", "mkv")),
            D(FileCategory.Video, "file.video.transcribe", "转文字", 75),
            D(FileCategory.Video, "file.video.concat", "拼接成一个视频", 98, true),
            D(FileCategory.Video, "file.batch.rename", "按规则批量重命名", 70, true),
            D(FileCategory.Pdf, "file.pdf_to_word", "转 Word", 100),
            D(FileCategory.Pdf, "file.pdf_to_long_image", "转长图", 95),
            D(FileCategory.Pdf, "file.pdf_compress", "压缩 PDF", 90),
            D(FileCategory.Word, "file.word_to_pdf", "转 PDF", 100),
            D(FileCategory.Word, "file.word_to_long_image", "转长图", 90),
            D(FileCategory.Excel, "file.word_to_pdf", "转 PDF", 100),
            D(FileCategory.Ppt, "file.word_to_pdf", "转 PDF", 100),
            D(FileCategory.Archive, "file.unzip.subfolder", "解压到新文件夹", 100),
            D(FileCategory.Archive, "file.unzip.here", "解压并归档到提取目录", 90),
            D(FileCategory.Folder, "file.zip", "打包为 ZIP", 100),
            D(FileCategory.Other, "file.zip", "打包为 ZIP", 60, true),
            D(FileCategory.Other, "file.batch.rename", "按规则批量重命名", 55, true),
        ];
    }
}
```

- [ ] **Step 5: Add the menu model**

Create `FileMenuModel.cs`:

```csharp
namespace QiangAssistant.Core;

public sealed record FileMenuModel(string Title, string Hint,
    IReadOnlyList<FileDescriptor> Files, IReadOnlyList<FileCapabilityAction> Actions);

public sealed class FileMenuModelBuilder(IFileInspector inspector, FileCapabilityCatalog catalog)
{
    public FileMenuModel Build(IEnumerable<string> paths, IReadOnlyCollection<IQiangTool> tools)
    {
        var files = inspector.InspectMany(paths);
        if (files.Count == 0) throw new ArgumentException("至少需要一个文件目标。", nameof(paths));
        var title = files.Count == 1 ? Path.GetFileName(files[0].Path) : $"已放入 {files.Count} 个项目";
        var hint = files[0].Category switch
        {
            FileCategory.Video => "对它说一句话，如：截取前 15 秒",
            FileCategory.Image => "对它说一句话，如：无损压缩",
            FileCategory.Pdf => "对它说一句话，如：转成 Word",
            FileCategory.Audio => "对它说一句话，如：转成 MP3",
            FileCategory.Text => "对它说一句话，如：转为 UTF-8",
            _ => "对这些文件说一句话…",
        };
        return new(title, hint, files, catalog.GetActions(files, tools));
    }
}
```

- [ ] **Step 6: Verify GREEN and commit**

Run:

```powershell
dotnet test tests/QiangAssistant.Tests/QiangAssistant.Tests.csproj --no-restore --filter FullyQualifiedName~FileCapabilityCatalogTests
dotnet test QiangAssistant.sln --configuration Debug --no-restore --verbosity minimal
git add src/QiangAssistant.Core/Files tests/QiangAssistant.Tests/FileCapabilityCatalogTests.cs
git commit -m "feat: add file capability catalog"
```

Expected: catalog tests and the full suite pass.

### Task 4: Replace the Static WPF File Menu

**Files:**
- Modify: `src/QiangAssistant.App/UI/FileActionWindow.cs`
- Modify: `src/QiangAssistant.App/Services/BallController.cs`
- Modify: `src/QiangAssistant.App/App.xaml.cs`
- Modify: `src/QiangAssistant.Core/Util/FileTypes.cs`
- Modify: `tests/QiangAssistant.Tests/ModelTests.cs`
- Modify: `tests/QiangAssistant.Tests/TaskRouterTests.cs`
- Test: `tests/QiangAssistant.Tests/FileCapabilityCatalogTests.cs`

**Interfaces:**
- Consumes: `FileMenuModelBuilder.Build(paths, registry.All)` and `FileCapabilityAction`.
- Produces: a dynamic WPF menu that executes registered tool IDs without suffix normalization.

- [ ] **Step 1: Add a failing menu-model integration test**

Append:

```csharp
[Fact]
public void MenuModelUsesInspectedContent()
{
    var path = Path.Combine(Path.GetTempPath(), "qiang_menu_" + Guid.NewGuid().ToString("N") + ".txt");
    try
    {
        File.WriteAllBytes(path, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var model = new FileMenuModelBuilder(new FileInspector(), FileCapabilityCatalog.CreateDefault())
            .Build([path], Tools("file.image.compress"));
        Assert.Equal(FileCategory.Image, model.Files[0].Category);
        Assert.Contains(model.Actions, a => a.ToolId == "file.image.compress");
        Assert.Contains("扩展名", model.Files[0].Warning);
    }
    finally
    {
        if (File.Exists(path)) File.Delete(path);
    }
}
```

- [ ] **Step 2: Verify the integration test**

Run:

```powershell
dotnet test tests/QiangAssistant.Tests/QiangAssistant.Tests.csproj --no-restore --filter FullyQualifiedName~MenuModelUsesInspectedContent
```

Expected: test passes only after Tasks 2 and 3 are complete.

- [ ] **Step 3: Inject dependencies**

Change `BallController` constructor to accept `ToolRegistry registry` and `FileMenuModelBuilder fileMenus`. Store both fields. Replace menu creation with:

```csharp
var model = _fileMenus.Build(files, _registry.All);
_fileMenu = new FileActionWindow(files, model, Executor);
```

Catch `FileNotFoundException` and show `文件已不存在，请重新拖入。`. Log other inspection exceptions and show `无法读取文件信息：{ex.Message}`.

In `App.xaml.cs`, immediately after registry creation add:

```csharp
var fileMenus = new FileMenuModelBuilder(
    new FileInspector(),
    FileCapabilityCatalog.CreateDefault());
```

Pass `_registry` and `fileMenus` to `BallController` while preserving all existing initializer properties.

- [ ] **Step 4: Render exact capability actions**

Change the `FileActionWindow` constructor to:

```csharp
public FileActionWindow(List<string> files, FileMenuModel model, TaskExecutor executor)
```

Use `model.Title` and `model.Hint`. Replace the `FileTypes.MenuActions` loop with:

```csharp
foreach (var action in model.Actions.Where(a => a.State != FileCapabilityState.Unavailable))
{
    var captured = action;
    var btn = new Button
    {
        Content = captured.Label,
        Style = (Style)Application.Current.TryFindResource("ChipButton")!,
        HorizontalContentAlignment = HorizontalAlignment.Left,
        Margin = new Thickness(0, 0, 0, 6),
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };
    btn.Click += (_, _) =>
    {
        if (captured.State == FileCapabilityState.NeedsInput &&
            !string.IsNullOrWhiteSpace(captured.Prefill) && _inputBox is not null)
        {
            placeholder.Visibility = Visibility.Collapsed;
            _inputBox.Text = captured.Prefill;
            _inputBox.CaretIndex = _inputBox.Text.Length;
            _inputBox.Focus();
            return;
        }
        Close();
        Execute(captured.ToolId, _targets,
            captured.Parameters.ToDictionary(kv => kv.Key, kv => kv.Value));
    };
    buttonHost.Children.Add(btn);
}
```

Delete `DirectTools` and the `file.video.convert.*` synthetic-ID normalization branch. Add a non-blocking amber warning below the title when `model.Files` contains inspection warnings.

- [ ] **Step 5: Retire static menu code and tests**

Delete `FileTypes.MenuActions` but retain `FileCategory`, the extension map, `Detect`, `IsImage`, and `IsVideo`.

Delete only these tests:

- `图片菜单包含压缩与转格式`
- `多图菜单包含批量操作`
- `视频菜单包含提取音频`
- `FileMenuTests.视频菜单包含全部快捷操作`
- `FileMenuTests.多视频菜单含拼接`

Do not alter natural-language routing tests.

- [ ] **Step 6: Build and test**

Run:

```powershell
dotnet build QiangAssistant.sln --configuration Debug --no-restore
dotnet test QiangAssistant.sln --configuration Debug --no-restore --verbosity minimal
src\QiangAssistant.Cli\bin\Debug\net8.0-windows10.0.19041.0\QiangAssistant.Cli.exe tools list
```

Expected: build exits 0, tests pass, and CLI output includes `file.video.convert`.

- [ ] **Step 7: Perform desktop smoke verification**

Start:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\dev.ps1
```

Using disposable copies in a temporary directory:

1. Drag a PNG renamed to `.txt`; it is identified as an image with an extension warning.
2. Drag one PNG; compression and conversion actions appear.
3. Drag two PNG files; `按规则批量重命名` appears.
4. Drag a MOV; `转 MP4` routes to `file.video.convert` with `format=mp4`.
5. Ordinary single-file rename, move, copy, delete, open, and properties do not appear.

Stop only processes started by this verification. Preserve generated outputs and report their paths.

- [ ] **Step 8: Commit the product increment**

Run:

```powershell
git add src/QiangAssistant.App src/QiangAssistant.Core/Util/FileTypes.cs tests/QiangAssistant.Tests
git commit -m "feat: drive file menus from capabilities"
git status --short
```

Expected: commit succeeds and status is clean.

## Plan Boundary and Follow-on Plans

After this increment passes desktop verification, continue the approved specification with separate plans:

1. `FileJobRunner`: cancellation, progress leases, process termination, and output verification.
2. `FileOperationPlan`: preview, conflict handling, recycle-bin deletion, journal, and undo.
3. `AudioAndTextCapabilities`: conversion, trim, merge, encoding, split, format, and validation.
4. `OfficeAndPdfCapabilities`: rename `file.word_to_pdf` to `office.to_pdf`, PDF merge/split/page operations, and OCR extraction.
5. `CapabilityDependencyHealth`: dependency probes and unavailable explanations in “更多操作”.
