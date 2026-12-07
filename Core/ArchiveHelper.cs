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

    /// <summary>找某个文件（如 pack.mcmeta）所在的目录前缀（含结尾 /）；顶层就是 ""，没找到 null。</summary>
    public static string? FindFilePrefix(string archivePath, string fileName)
    {
        var entries = ListEntries(archivePath);
        return FindFilePrefixFromEntries(entries, fileName);
    }

    public static string? FindFilePrefixFromEntries(IReadOnlyList<string> entries, string fileName)
    {
        var match = entries
            .Where(e => string.Equals(e, fileName, StringComparison.OrdinalIgnoreCase) ||
                        e.EndsWith("/" + fileName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.Count(c => c == '/'))
            .FirstOrDefault();
        if (match is null) return null;
        var index = match.LastIndexOf('/');
        return index < 0 ? "" : match[..(index + 1)];
    }

    /// <summary>找 shaders 文件夹所在目录前缀；返回 "" 表示在压缩包根目录。</summary>
    public static string? FindShadersPrefix(string archivePath)
    {
        var entries = ListEntries(archivePath);
        var match = entries.FirstOrDefault(e =>
            e.StartsWith("shaders/", StringComparison.OrdinalIgnoreCase) ||
            e.Contains("/shaders/", StringComparison.OrdinalIgnoreCase));
        if (match is null) return null;
        var index = match.IndexOf("/shaders/", StringComparison.OrdinalIgnoreCase);
        if (index < 0) return "";
        return match[..(index + 1)];
    }

    /// <summary>只解出指定前缀下的内容，并去掉这段前缀。</summary>
    public static void ExtractUnderPrefix(string archivePath, string targetDir, string prefix)
    {
        var entries = ListEntries(archivePath);
        Directory.CreateDirectory(targetDir);
        var root = Path.GetFullPath(targetDir) + Path.DirectorySeparatorChar;

        if (IsRar(archivePath))
        {
            using var archive = SharpCompress.Archives.ArchiveFactory.Open(archivePath);
            foreach (var entry in archive.Entries)
            {
                if (entry.IsDirectory) continue;
                var name = (entry.Key ?? "").Replace('\\', '/').TrimStart('/');
                if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                name = name[prefix.Length..];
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
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            name = name[prefix.Length..];
            if (string.IsNullOrWhiteSpace(name)) continue;
            if (entry.FullName.EndsWith("/")) continue;

            var destination = Path.GetFullPath(Path.Combine(targetDir, name));
            if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, true);
        }
    }
    /// <summary>整合包装载器只认根目录的清单：嵌套一层也归一化，rar 顺带转成临时 zip。</summary>
    public static string EnsureZip(string archivePath)
    {
        var entries = ListEntries(archivePath);
        var manifestPrefix = FindFilePrefixFromEntries(entries, "manifest.json")
                             ?? FindFilePrefixFromEntries(entries, "modrinth.index.json");

        // 普通 zip 且清单就在根目录：原样给它
        if (!IsRar(archivePath) && manifestPrefix == "") return archivePath;

        var tempDir = Path.Combine(AppPaths.CacheDir, "dropped",
            AppPaths.SafeKey(Path.GetFileNameWithoutExtension(archivePath) + "-" + Guid.NewGuid().ToString("N")[..8]));
        try
        {
            if (manifestPrefix is null)
                Extract(archivePath, tempDir, true);
            else
                ExtractUnderPrefix(archivePath, tempDir, manifestPrefix);

            var zipPath = tempDir + ".zip";
            Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
            if (File.Exists(zipPath)) File.Delete(zipPath);
            ZipFile.CreateFromDirectory(tempDir, zipPath, CompressionLevel.Fastest, false);
            return zipPath;
        }
        catch
        {
            return archivePath;
        }
    }
}
