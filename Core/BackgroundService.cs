using System.IO;

namespace Vermilune.Core;

public static class BackgroundService
{
    private static readonly string[] Extensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".mp4", ".webm", ".mkv", ".mov", ".m4v" };

    public static string Folder
    {
        get
        {
            var own = Path.Combine(AppPaths.DataDir, "Pictures");
            Directory.CreateDirectory(own);
            return own;
        }
    }

    public static void EnsureFolder()
    {
        var folder = Folder;
        Directory.CreateDirectory(folder);
        var readme = Path.Combine(folder, "README.txt");
        if (!File.Exists(readme))
            File.WriteAllText(readme, "将背景图片或视频放入此文件夹，然后在设置中点击「刷新背景」，或重启启动器。\n支持的格式：png、jpg、jpeg、bmp、gif、webp、mp4、webm、mkv、mov。\n");
    }

    public static string? PickLatest()
    {
        try
        {
            EnsureFolder();
            return Directory.EnumerateFiles(Folder)
                .Where(f => Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Select(f => f.FullName)
                .FirstOrDefault();
        }
        catch { return null; }
    }

    public static string? PickRandom(string? exclude = null)
    {
        try
        {
            EnsureFolder();
            var files = Directory.EnumerateFiles(Folder)
                .Where(f => Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .ToList();
            if (files.Count == 0) return null;
            if (files.Count > 1 && !string.IsNullOrWhiteSpace(exclude))
                files = files.Where(f => !string.Equals(f, exclude, StringComparison.OrdinalIgnoreCase)).ToList();
            return files[Random.Shared.Next(files.Count)];
        }
        catch { return null; }
    }

    public static bool IsImage(string path) =>
        File.Exists(path) && new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" }
            .Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static bool IsVideo(string path) =>
        File.Exists(path) && new[] { ".mp4", ".webm", ".mkv", ".mov", ".m4v" }
            .Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
}
