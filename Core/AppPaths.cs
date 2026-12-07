using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Vermilune.Core;

/// <summary>便携优先的路径约定。任何写入失败都会回退到 LocalAppData，避免 Program Files 下无法保存。</summary>
public static class AppPaths
{
    public static string ExeDir { get; } = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
    public static string ExePath { get; } = Environment.ProcessPath ?? Path.Combine(ExeDir, "Vermilune_Aurora.exe");
    public static string RefuseDir { get; } = Path.Combine(ExeDir, "Vermilune");
    public static string DataDir { get; private set; } = Path.Combine(ExeDir, "Vermilune");
    public static string SettingsFile => Path.Combine(DataDir, "launcher.json");
    public static string InstanceSettingsDir => Path.Combine(DataDir, "instances");
    public static string CacheDir => Path.Combine(DataDir, "cache");
    public static string LogDir => Path.Combine(DataDir, "logs");
    public static string CrashDir => Path.Combine(DataDir, "reports");
    public static string SkinCacheDir => Path.Combine(CacheDir, "skins");
    public static bool IsPortable { get; private set; } = true;
    private static bool _dataDirChosen;

    /// <summary>开发/测试用：在 <see cref="EnsureInitialized"/> 之前切换数据目录。</summary>
    public static void UseDataDir(string dir)
    {
        if (!string.IsNullOrWhiteSpace(dir))
        {
            DataDir = dir;
            _dataDirChosen = true;
        }
    }

    public static void EnsureInitialized()
    {
        // 没显式指定数据目录时：exe 就放在启动器目录里（有 launcher.json）就直接用这个目录，
        // 这样把单独的 exe 丢进旧版目录就能直接跑。
        if (!_dataDirChosen)
        {
            string? found = null;
            if (File.Exists(Path.Combine(ExeDir, "launcher.json")))
                found = ExeDir;
            else if (File.Exists(Path.Combine(ExeDir, "Vermilune", "launcher.json")))
                found = Path.Combine(ExeDir, "Vermilune");

            // 往上翻三层：从 _build\xxx 直接启动时也能找到 1.16.5forge\Vermilune 这种现有数据
            var probe = ExeDir;
            for (var depth = 0; depth < 3 && found is null; depth++)
            {
                var parent = Path.GetFullPath(Path.Combine(probe, ".."));
                if (string.Equals(parent, probe, StringComparison.OrdinalIgnoreCase)) break;
                if (File.Exists(Path.Combine(parent, "launcher.json")))
                {
                    found = parent;
                    break;
                }
                if (File.Exists(Path.Combine(parent, "Vermilune", "launcher.json")))
                {
                    found = Path.Combine(parent, "Vermilune");
                    break;
                }
                probe = parent;
            }

            if (found is not null)
            {
                DataDir = found;
                _dataDirChosen = true;
            }
        }

        try
        {
            Directory.CreateDirectory(DataDir);
            var probe = Path.Combine(DataDir, ".write-test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            IsPortable = true;
        }
        catch
        {
            DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vermilune");
            IsPortable = false;
        }

        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(InstanceSettingsDir);
        Directory.CreateDirectory(CacheDir);
        Directory.CreateDirectory(LogDir);
        Directory.CreateDirectory(CrashDir);
        Directory.CreateDirectory(SkinCacheDir);
        CleanupLegacyHashedCache();
    }

    /// <summary>旧版的图标/壁纸预览缓存用整串哈希命名，改成可读名后顺手清掉这批残留。</summary>
    private static void CleanupLegacyHashedCache()
    {
        try
        {
            var icons = Path.Combine(CacheDir, "icons");
            if (Directory.Exists(icons))
                foreach (var file in Directory.EnumerateFiles(icons))
                {
                    var name = Path.GetFileNameWithoutExtension(file);
                    if (name.Length == 64 && name.All(Uri.IsHexDigit)) File.Delete(file);
                }

            var previews = Path.Combine(CacheDir, "WallpaperPreviews");
            if (Directory.Exists(previews))
                foreach (var dir in Directory.EnumerateDirectories(previews))
                {
                    var name = Path.GetFileName(dir);
                    if (name.Length == 16 && name.All(Uri.IsHexDigit)) Directory.Delete(dir, true);
                }
        }
        catch { }
    }

    public static string DefaultMinecraftDir()
    {
        var local = Path.Combine(ExeDir, ".minecraft");
        if (Directory.Exists(local)) return local;
        var parent = Path.GetFullPath(Path.Combine(ExeDir, ".."));
        var parentMc = Path.Combine(parent, ".minecraft");
        if (Directory.Exists(parentMc)) return parentMc;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft");
    }

    public static string VersionsDir(string mcDir) => Path.Combine(mcDir, "versions");
    public static string LibrariesDir(string mcDir) => Path.Combine(mcDir, "libraries");
    public static string AssetsDir(string mcDir) => Path.Combine(mcDir, "assets");

    /// <summary>把任意文本转成可安全用作文件名/目录名的一段（不保证唯一）。</summary>
    public static string SafeFilePart(string? text, int max = 40)
    {
        if (string.IsNullOrWhiteSpace(text)) return "item";
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(text.Length);
        foreach (var c in text) sb.Append(invalid.Contains(c) ? '_' : c);
        var s = sb.ToString().Trim().TrimEnd('.');
        if (s.Length > max) s = s[..max].TrimEnd('.', ' ');
        return s.Length == 0 ? "item" : s;
    }

    /// <summary>把任意版本名转换为可安全用作文件名的形式，并保证稳定。</summary>
    public static string SafeKey(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "unnamed";
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (var c in name) sb.Append(invalid.Contains(c) ? '_' : c);
        var s = sb.ToString().Trim().TrimEnd('.');
        if (s.Length == 0) s = "unnamed";
        if (s.Length > 90)
        {
            var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(name)))[..8];
            s = s[..72] + "-" + hash;
        }
        return s;
    }

    public static string InstanceSettingsFile(string versionId) =>
        Path.Combine(InstanceSettingsDir, SafeKey(versionId) + ".json");

    public static string ToDisplayPath(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home) && full.StartsWith(home, StringComparison.OrdinalIgnoreCase))
                return "~" + full[home.Length..];
            return full;
        }
        catch { return path; }
    }
}
