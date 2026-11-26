using System.Diagnostics;
using System.IO.Compression;
using QiangAssistant.Core;

namespace QiangAssistant.Tools.Archive;

/// <summary>ZIP（系统自带）+ 7-Zip Adapter（7Z/RAR 检测本机 7z.exe）。</summary>
public sealed class ArchiveService
{
    private readonly AppSettings _settings;
    private readonly ILog _log;

    public ArchiveService(AppSettings settings, ILog log) { _settings = settings; _log = log; }

    // ---------- ZIP ----------

    /// <summary>解压 ZIP 到目标目录（含 zip-slip 防护）。返回解压出的顶层条目数。</summary>
    public int ExtractZip(string zipPath, string destDir)
    {
        Directory.CreateDirectory(destDir);
        using var archive = ZipFile.OpenRead(zipPath);
        int count = 0;
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name) && entry.FullName.EndsWith('/')) continue;
            var targetPath = Path.GetFullPath(Path.Combine(destDir, entry.FullName));
            if (!targetPath.StartsWith(Path.GetFullPath(destDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                !targetPath.Equals(Path.GetFullPath(destDir), StringComparison.OrdinalIgnoreCase))
            {
                _log.Warn($"跳过可疑压缩包条目(zip-slip): {entry.FullName}");
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            if (entry.Name.Length == 0) continue;
            entry.ExtractToFile(targetPath, true);
            count++;
        }
        return count;
    }

    /// <summary>
    /// 文件头是不是真 ZIP。扩展名不能信：下载站把 RAR 改名成 .zip 很常见，
    /// 拿 ZipFile 去开只会抛一句「归档损坏」，用户以为文件坏了，其实换个引擎就能开。
    /// </summary>
    public static bool HasZipMagic(string path)
    {
        try
        {
            using var fs = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Span<byte> head = stackalloc byte[4];
            if (fs.Read(head) < 4) return false;
            // PK\03\04 有内容；PK\05\06 是空包；PK\07\08 是分卷的第一片
            return (head[0], head[1], head[2], head[3]) switch
            {
                (0x50, 0x4B, 0x03, 0x04) or (0x50, 0x4B, 0x05, 0x06) or (0x50, 0x4B, 0x07, 0x08) => true,
                _ => false,
            };
        }
        catch (IOException) { return false; }
    }

    /// <summary>打包文件/文件夹（保留文件夹内部结构）为 ZIP。</summary>
    public string CreateZip(IEnumerable<string> paths, string outZip)
    {
        outZip = FileNameGenerator.Unique(outZip);
        using var fs = File.Create(outZip);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var p in paths)
        {
            if (Directory.Exists(p))
            {
                var rootName = Path.GetFileName(p.TrimEnd(Path.DirectorySeparatorChar));
                foreach (var f in Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.Combine(rootName, Path.GetRelativePath(p, f));
                    zip.CreateEntryFromFile(f, rel, CompressionLevel.Optimal);
                }
            }
            else if (File.Exists(p))
            {
                zip.CreateEntryFromFile(p, Path.GetFileName(p), CompressionLevel.Optimal);
            }
        }
        return outZip;
    }

    // ---------- 7-Zip Adapter ----------

    public string? DetectSevenZip()
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(_settings.SevenZipPath)) candidates.Add(_settings.SevenZipPath);
        var bundled = BundledTools.Find("7zip", "7z.exe");
        if (bundled is not null) candidates.Add(bundled);
        candidates.AddRange(new[]
        {
            @"C:\Program Files\7-Zip\7z.exe",
            @"C:\Program Files (x86)\7-Zip\7z.exe",
        });
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        candidates.AddRange(pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(d => Path.Combine(d.Trim(), "7z.exe")));
        foreach (var c in candidates)
            if (File.Exists(c)) return c;
        return null;
    }

    /// <summary>
    /// 用 7-Zip 解压（按文件内容识别格式，RAR/RAR5/7z/tar/gz 都行）。
    /// 返回 null 有两种原因，调用方必须分开告诉用户：没找到 7z.exe，和引擎在但这个包解不开（加密、分卷缺片、不是压缩包）。
    /// </summary>
    public string? ExtractWith7z(string archivePath, string destDir, CancellationToken ct = default, int timeoutSeconds = 1800)
    {
        var seven = DetectSevenZip();
        if (seven is null) return null;
        Directory.CreateDirectory(destDir);
        var psi = new ProcessStartInfo
        {
            FileName = seven,
            Arguments = $"x \"{archivePath}\" -o\"{destDir}\" -y -bso0 -bsp0",
            UseShellExecute = false,
            CreateNoWindow = true,
            // 加密包会让 7z 在标准输入上等密码。不管住它，进程就一直不退出，界面表现为「解压中」卡到超时
            // （实测：拖一个带密码的 rar 进去，25 分钟才报错）。接管后立刻关掉 = 发 EOF，
            // 7z 按「密码错误」马上退出，走调用方那句实话。
            RedirectStandardInput = true,
        };
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        p.ExitOrKill(ct, timeoutSeconds, "7-Zip 解压");
        return p.ExitCode == 0 ? destDir : null;
    }
}
