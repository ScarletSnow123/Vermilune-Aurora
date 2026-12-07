using System.IO;
using System.IO.Compression;
using System.Linq;
using SharpCompress.Archives;

namespace Vermilune.Core;

/// <summary>拖入文件的压缩包工具：zip / mrpack 用系统库，rar 用 SharpCompress。</summary>
public static class ArchiveHelper
{
    public static bool IsSupported(string path)
        => path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
           || path.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase)
           || path.EndsWith(".rar", StringComparison.OrdinalIgnoreCase);

    private static bool IsRar(string path) => path.EndsWith(".rar", StringComparison.OrdinalIgnoreCase);

    public static List<string> ListEntries(string path)
    {
        var result = new List<string>();
        if (IsRar(path))
        {
            using var archive = ArchiveFactory.Open(path);
            foreach (var entry in archive.Entries)
            {
                if (entry.IsDirectory) continue;
                var key = (entry.Key ?? "").Replace('\\', '/').TrimStart('/');
                if (key.Length > 0) result.Add(key);
            }
        }
        else
        {
            using var zip = ZipFile.OpenRead(path);
            foreach (var entry in zip.Entries)
            {
                var key = entry.FullName.Replace('\\', '/').TrimStart('/');
                if (key.Length > 0) result.Add(key);
            }
        }
        return result;
    }

    public static string? CommonTopFolder(IReadOnlyList<string> entries)
    {
        if (entries.Count == 0) return null;
        var first = entries[0].Split('/')[0];
        if (entries.Any(e => !e.StartsWith(first + "/", StringComparison.OrdinalIgnoreCase))) return null;
        return first;
    }

    public static bool HasRootEntry(string archivePath, string entry)
    {
        var entries = ListEntries(archivePath);
        if (entries.Count == 0) return false;
        var top = CommonTopFolder(entries);
        var normalized = entry.Replace('\\', '/').TrimEnd('/');
        return entries.Any(e =>
            string.Equals(e, normalized, StringComparison.OrdinalIgnoreCase) ||
            e.StartsWith(normalized + "/", StringComparison.OrdinalIgnoreCase) ||
            (top is not null && (string.Equals(e, top + "/" + normalized, StringComparison.OrdinalIgnoreCase) ||
                                 e.StartsWith(top + "/" + normalized + "/", StringComparison.OrdinalIgnoreCase))));
    }

    public static void Extract(string archivePath, string targetDir, bool stripSingleTopFolder)
    {
        var entries = ListEntries(archivePath);
        var top = stripSingleTopFolder ? CommonTopFolder(entries) : null;
        Directory.CreateDirectory(targetDir);
        var root = Path.GetFullPath(targetDir) + Path.DirectorySeparatorChar;

        if (IsRar(archivePath))
        {
            using var archive = ArchiveFactory.Open(archivePath);
            foreach (var entry in archive.Entries)
            {
                if (entry.IsDirectory) continue;
                var name = (entry.Key ?? "").Replace('\\', '/').TrimStart('/');
                if (top is not null && name.StartsWith(top + "/", StringComparison.OrdinalIgnoreCase))
                    name = name[(top.Length + 1)..];
                if (string.IsNullOrWhiteSpace(name)) continue;

                var destination = Path.GetFullPath(Path.Combine(targetDir, name));
                if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                using var input = entry.OpenEntryStream();
                using var output = File.Create(destination);
                input.CopyTo(output);
            }
            return;
        }

        using var zip = ZipFile.OpenRead(archivePath);
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (top is not null && name.StartsWith(top + "/", StringComparison.OrdinalIgnoreCase))
                name = name[(top.Length + 1)..];
            if (string.IsNullOrWhiteSpace(name)) continue;
            if (entry.FullName.EndsWith("/"))
            {
                var dirPath = Path.GetFullPath(Path.Combine(targetDir, name));
                if (dirPath.StartsWith(root, StringComparison.OrdinalIgnoreCase)) Directory.CreateDirectory(dirPath);
                continue;
            }

            var destination = Path.GetFullPath(Path.Combine(targetDir, name));
            if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, true);
        }
    }

    /// <summary>整合包装载器只认 zip：rar 先解到缓存再打成一个临时 zip。</summary>
    public static string EnsureZip(string archivePath)
    {
        if (!IsRar(archivePath)) return archivePath;

        var tempDir = Path.Combine(AppPaths.CacheDir, "dropped",
            AppPaths.SafeKey(Path.GetFileNameWithoutExtension(archivePath) + "-" + Guid.NewGuid().ToString("N")[..8]));
        Extract(archivePath, tempDir, false);

        var zipPath = tempDir + ".zip";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
            if (File.Exists(zipPath)) File.Delete(zipPath);
            ZipFile.CreateFromDirectory(tempDir, zipPath, CompressionLevel.Fastest, false);
        }
        catch
        {
            return archivePath;
        }
        return zipPath;
    }
}