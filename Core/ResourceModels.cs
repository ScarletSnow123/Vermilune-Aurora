using System.IO;
using System.IO.Compression;
using System.Text.Json.Nodes;

namespace Vermilune.Core;

public enum ResourceType { Modpack, Mod, ResourcePack, Shader }
public enum ResourceSource { Modrinth, CurseForge }

public sealed class ResourceProject
{
    public ResourceSource Source { get; init; }
    public string Id { get; init; } = "";
    public string Slug { get; init; } = "";
    public string Title { get; init; } = "";
    public string ChineseTitle { get; set; } = "";
    public string DisplayTitle => string.IsNullOrWhiteSpace(ChineseTitle) ? Title : ChineseTitle;
    public string EnglishTitle => string.IsNullOrWhiteSpace(ChineseTitle) ? "" : Title;
    public bool HasChinese => !string.IsNullOrWhiteSpace(ChineseTitle);
    public string Summary { get; init; } = "";
    public string Author { get; init; } = "";
    public string IconUrl { get; init; } = "";
    public long Downloads { get; init; }
    public ResourceType Type { get; init; }
    public string WebsiteUrl { get; init; } = "";
    /// <summary>项目支持的分支/加载器（Fabric、Forge…），用于详情里的“能跑在：”。</summary>
    public List<string> Loaders { get; init; } = new();
    public string Initial => string.IsNullOrEmpty(DisplayTitle) ? "?" : DisplayTitle[..1].ToUpperInvariant();
    public string DownloadsText
    {
        get
        {
            if (Downloads >= 100_000_000) return (Downloads / 100_000_000.0).ToString("0.#") + " 亿次下载";
            if (Downloads >= 10_000) return (Downloads / 10_000.0).ToString("0") + " 万次下载";
            return Downloads + " 次下载";
        }
    }
}

/// <summary>资源展示用的小工具：把 Modrinth / CurseForge 里的加载器代号写成给人看的名字。</summary>
public static class ResourceText
{
    /// <summary>版本加载器 → Modrinth / CurseForge 用的加载器代号。</summary>
    public static string? LoaderTag(LoaderKind loader) => loader switch
    {
        LoaderKind.Fabric => "fabric",
        LoaderKind.Forge => "forge",
        LoaderKind.Quilt => "quilt",
        LoaderKind.NeoForge => "neoforge",
        _ => null
    };

    public static string LoaderName(string? loader)
    {
        var raw = (loader ?? "").Trim();
        return raw.ToLowerInvariant() switch
        {
            "fabric" => "Fabric",
            "forge" => "Forge",
            "neoforge" => "NeoForge",
            "quilt" => "Quilt",
            "liteloader" => "LiteLoader",
            "legacyfabric" => "Legacy Fabric",
            "rift" => "Rift",
            "iris" => "Iris",
            "optifine" => "OptiFine",
            "minecraft" => "Minecraft",
            _ => raw
        };
    }
}

public sealed class ResourceDependency
{
    public string ProjectId { get; init; } = "";
    public string VersionId { get; init; } = "";
    public string Kind { get; init; } = ""; // required / optional / embedded / incompatible
}

/// <summary>解析后的前置依赖：项目信息、挑好的文件和关系，详情页和安装器共用。</summary>
public sealed class ResolvedDependency
{
    public string ProjectId { get; init; } = "";
    public string VersionId { get; init; } = "";
    public string Kind { get; init; } = "required"; // required / optional / embedded / incompatible / tool
    public ResourceSource Source { get; init; }
    public ResourceProject Project { get; init; } = new();
    public ResourceFileInfo? File { get; init; }
    /// <summary>传递前置的上一级名字；直接前置为空。</summary>
    public string RequiredBy { get; init; } = "";
    public bool Transitive { get; init; }
    public bool FitsTarget { get; init; } = true;
    /// <summary>可选版本（已按目标实例筛选，当前选中的排第一）。</summary>
    public List<ResourceFileInfo> Candidates { get; init; } = new();
    public bool CandidatesTruncated { get; init; }
}

public sealed class ResourceFileInfo
{
    public string Id { get; init; } = "";
    public string ProjectId { get; init; } = "";
    public string Name { get; init; } = "";
    public string VersionNumber { get; init; } = "";
    public string FileName { get; init; } = "";
    public string Url { get; init; } = "";
    public string Sha1 { get; init; } = "";
    public long Size { get; init; }
    public DateTime Published { get; init; }
    public List<string> GameVersions { get; init; } = new();
    public List<string> Loaders { get; init; } = new();
    public List<ResourceDependency> Dependencies { get; init; } = new();
    public string Display => DisplayFor(null);

    /// <summary>下拉里的显示名；传了目标 MC 版本时，把它排在最前面，免得看到「MC 26.3、26.2」以为不适配 1.21.1。</summary>
    public string DisplayFor(string? preferredMc)
    {
        {
            var title = string.IsNullOrEmpty(VersionNumber) ? Name : VersionNumber;
            var versions = GameVersions;
            if (!string.IsNullOrWhiteSpace(preferredMc) &&
                versions.Any(v => string.Equals(v, preferredMc, StringComparison.OrdinalIgnoreCase)))
                versions = versions.OrderByDescending(v => string.Equals(v, preferredMc, StringComparison.OrdinalIgnoreCase)).ToList();
            var mc = versions.Count == 0 ? "" : "，MC " + string.Join("、", versions.Take(2));
            // 版本号里已经带了加载器（CurseForge 的 displayName 常这样）就不再重复；
            // minecraft 只是“原版可跑”的标记，有 MC 版本就够了，不单独列出来。
            var extraLoaders = Loaders
                .Where(x => !x.Equals("minecraft", StringComparison.OrdinalIgnoreCase))
                .Where(x => !title.Contains(ResourceText.LoaderName(x), StringComparison.OrdinalIgnoreCase))
                .Select(ResourceText.LoaderName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var loader = extraLoaders.Count == 0 ? "" : "，" + string.Join("、", extraLoaders);
            return title + mc + loader;
        }
    }
}

public sealed class ResourceInstallResult
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public int Files { get; init; }
    /// <summary>装完了但有前置没装上时，把前置名字带回来给界面提示。</summary>
    public List<string> Warnings { get; init; } = new();
}

public sealed class PackFile
{
    public string Path { get; init; } = "";
    public string Url { get; init; } = "";
    public string Sha1 { get; init; } = "";
    public long Size { get; init; }
    public bool ClientSupported { get; init; } = true;
}

public static class ModpackInstaller
{
    public static string SanitizeRelativePath(string path)
    {
        path = path.Replace('\\', '/').TrimStart('/');
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var safe = new List<string>();
        foreach (var part in parts)
        {
            if (part == "." || part == "..") continue;
            if (part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
            safe.Add(part);
        }
        return string.Join(Path.DirectorySeparatorChar, safe);
    }

    public static string UniqueInstanceId(string name)
    {
        var baseId = AppPaths.SafeKey(string.IsNullOrWhiteSpace(name) ? "Modpack" : name);
        var id = baseId;
        var n = 2;
        while (Directory.Exists(Path.Combine(LauncherApp.I.MinecraftDir, "versions", id)))
            id = baseId + " (" + n++ + ")";
        return id;
    }

    public static string CreateVersion(string mcDir, string id, string loaderId, string mcVersion, string displayName = "")
    {
        var dir = Path.Combine(mcDir, "versions", id);
        Directory.CreateDirectory(dir);
        var json = new JsonObject
        {
            ["id"] = id,
            ["inheritsFrom"] = loaderId,
            ["type"] = "release",
            ["clientVersion"] = mcVersion,
            ["time"] = DateTime.UtcNow.ToString("s"),
            ["releaseTime"] = DateTime.UtcNow.ToString("s")
        };
        var path = Path.Combine(dir, id + ".json");
        File.WriteAllText(path, json.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        InstanceStore.Save(id, new InstanceSettings { Isolate = true, AutoJava = true, DisplayName = displayName });
        return dir;
    }

    public static async Task<int> DownloadFilesAsync(IEnumerable<PackFile> files, string gameDir,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var list = files.Where(f => f.ClientSupported && !string.IsNullOrWhiteSpace(f.Url)).ToList();
        if (list.Count == 0) return 0;
        var done = 0;
        var failed = 0;
        var semaphore = new SemaphoreSlim(8);
        progress?.Report(new DownloadProgress { Stage = "下整合包里的文件", Current = 0, Total = list.Count, Detail = $"总共 {list.Count} 个文件" });
        var tasks = list.Select(async f =>
        {
            await semaphore.WaitAsync(ct);
            try
            {
                var rel = SanitizeRelativePath(f.Path);
                if (string.IsNullOrEmpty(rel)) return;
                var target = Path.Combine(gameDir, rel);
                if (File.Exists(target) && (f.Size <= 0 || new FileInfo(target).Length == f.Size)) return;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await HttpService.DownloadFileAsync(f.Url, target, f.Sha1, null, ct, 3);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Interlocked.Increment(ref failed); Log.Warn("整合包文件下载失败：" + f.Path + " " + ex.Message); }
            finally
            {
                var d = Interlocked.Increment(ref done);
                semaphore.Release();
                if (d % 4 == 0 || d == list.Count)
                    progress?.Report(new DownloadProgress { Stage = "下整合包里的文件", Current = d, Total = list.Count, Detail = $"下了 {d} 个，总共 {list.Count} 个" });
            }
        });
        await Task.WhenAll(tasks);
        if (failed > 0) Log.Warn($"整合包有 {failed} 个文件下载失败，启动时会提示/可重新安装。");
        return list.Count - failed;
    }

    public static int ExtractOverrides(ZipArchive zip, string gameDir, params string[] prefixes)
    {
        var count = 0;
        foreach (var entry in zip.Entries)
        {
            var prefix = prefixes.FirstOrDefault(p => entry.FullName.StartsWith(p + "/", StringComparison.OrdinalIgnoreCase));
            if (prefix is null || entry.FullName.EndsWith('/')) continue;
            var rel = SanitizeRelativePath(entry.FullName[prefix.Length..]);
            if (string.IsNullOrEmpty(rel)) continue;
            var target = Path.Combine(gameDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, true);
            count++;
        }
        return count;
    }

    public static async Task SaveIconAsync(string url, string gameDir, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            var png = Path.Combine(gameDir, "icon.png");
            if (File.Exists(png)) return;
            Directory.CreateDirectory(gameDir);
            await HttpService.DownloadFileAsync(url, png, "", null, ct, 2);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn("整合包图标下载失败：" + ex.Message);
        }
    }

    public static async Task<string> EnsureFabricLoaderAsync(string mc, string loaderVersion, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var existing = Directory.Exists(Path.Combine(LauncherApp.I.MinecraftDir, "versions", $"fabric-loader-{loaderVersion}-{mc}"));
        if (existing) return $"fabric-loader-{loaderVersion}-{mc}";
        return await LauncherApp.I.Downloads.InstallFabricAsync(mc, loaderVersion, LauncherApp.I.MinecraftDir, progress, ct);
    }

    public static async Task<string> EnsureForgeAsync(string mc, string forgeVersion, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var baseDir = Path.Combine(LauncherApp.I.MinecraftDir, "versions", mc);
        var baseExisted = File.Exists(Path.Combine(baseDir, mc + ".json"));
        await LauncherApp.I.Downloads.EnsureVanillaAsync(mc, LauncherApp.I.MinecraftDir, progress, ct);
        if (!baseExisted)
        {
            try { File.WriteAllText(Path.Combine(baseDir, ".vermilune-hidden"), "forge dependency"); } catch { }
        }
        await LauncherApp.I.EnsureJavaAsync();
        var major = VersionResolver.InferJavaMajor(mc, "");
        var java = LauncherApp.I.Java.Pick(major, LauncherApp.I.Settings.JavaPath)
                   ?? throw new InvalidOperationException($"装 Forge 得先有 Java {major}。");
        return await LauncherApp.I.Forge.InstallAsync(mc, forgeVersion, LauncherApp.I.MinecraftDir, java.Path, progress, ct);
    }

    public static async Task<string> EnsureNeoForgeAsync(string mc, string neoVersion, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var baseDir = Path.Combine(LauncherApp.I.MinecraftDir, "versions", mc);
        var baseExisted = File.Exists(Path.Combine(baseDir, mc + ".json"));
        await LauncherApp.I.Downloads.EnsureVanillaAsync(mc, LauncherApp.I.MinecraftDir, progress, ct);
        if (!baseExisted)
        {
            try { File.WriteAllText(Path.Combine(baseDir, ".vermilune-hidden"), "neoforge dependency"); } catch { }
        }
        await LauncherApp.I.EnsureJavaAsync();
        var major = VersionResolver.InferJavaMajor(mc, "");
        var java = LauncherApp.I.Java.Pick(major, LauncherApp.I.Settings.JavaPath)
                   ?? throw new InvalidOperationException($"装 NeoForge 得先有 Java {major}。");
        return await LauncherApp.I.Forge.InstallNeoForgeAsync(mc, neoVersion, LauncherApp.I.MinecraftDir, java.Path, progress, ct);
    }
}
