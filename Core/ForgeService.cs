using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Vermilune.Core;

public sealed class ForgeVersionInfo
{
    public string ForgeVersion { get; init; } = "";
    public bool Recommended { get; init; }
    public bool Latest { get; init; }
    public string Display => ForgeVersion +
        (Recommended && Latest ? "，推荐，最新" :
         Recommended ? "，推荐" :
         Latest ? "，最新" : "");
}

public sealed class ForgeService
{
    private static readonly Dictionary<string, (List<ForgeVersionInfo> List, DateTime Time)> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object CacheLock = new();

    public async Task<List<ForgeVersionInfo>> GetVersionsAsync(string mcVersion, CancellationToken ct)
    {
        lock (CacheLock)
        {
            if (Cache.TryGetValue(mcVersion, out var cached) && DateTime.UtcNow - cached.Time < TimeSpan.FromMinutes(20))
                return cached.List.ToList();
        }

        var result = new List<ForgeVersionInfo>();
        string? recommended = null;
        string? latest = null;
        try
        {
            var json = await HttpService.GetStringAsync("https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json", ct);
            var root = JsonNode.Parse(json) as JsonObject;
            if (root?["promos"] is JsonObject promos)
            {
                latest = promos[mcVersion + "-latest"]?.GetValue<string>();
                recommended = promos[mcVersion + "-recommended"]?.GetValue<string>();
            }
        }
        catch (Exception ex) { Log.Warn("Forge promotions 获取失败：" + ex.Message); }

        var all = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(recommended)) all.Add(recommended);
        if (!string.IsNullOrEmpty(latest)) all.Add(latest);

        // promotions 只给推荐/最新两个，完整列表从 Maven 拿。
        try
        {
            var xml = await HttpService.GetStringAsync("https://maven.minecraftforge.net/net/minecraftforge/forge/maven-metadata.xml", ct);
            foreach (Match m in Regex.Matches(xml, @"<version>([^<]+)</version>"))
            {
                var v = m.Groups[1].Value;
                if (!v.StartsWith(mcVersion + "-", StringComparison.OrdinalIgnoreCase)) continue;
                all.Add(v[(mcVersion.Length + 1)..]);
            }
        }
        catch (Exception ex) { Log.Warn("Forge maven 版本获取失败：" + ex.Message); }

        if (all.Count <= 2)
        {
            try
            {
                var bmcl = await HttpService.GetStringAsync(
                    $"https://bmclapi2.bangbang93.com/forge/minecraft/{Uri.EscapeDataString(mcVersion)}", ct);
                if (JsonNode.Parse(bmcl) is JsonArray versions)
                {
                    foreach (var node in versions.OfType<JsonObject>())
                    {
                        var fv = node["version"]?.GetValue<string>() ?? "";
                        if (!string.IsNullOrWhiteSpace(fv)) all.Add(fv);
                    }
                }
            }
            catch (Exception ex) { Log.Warn("BMCLAPI Forge 版本获取失败：" + ex.Message); }
        }

        foreach (var fv in all)
            result.Add(new ForgeVersionInfo
            {
                ForgeVersion = fv,
                Recommended = string.Equals(fv, recommended, StringComparison.OrdinalIgnoreCase),
                Latest = string.Equals(fv, latest, StringComparison.OrdinalIgnoreCase)
            });

        // Maven 返回顺序通常由旧到新，倒序以便展示最新
        result = result
            .OrderByDescending(x => x.Recommended)
            .ThenByDescending(x => ParseForgeVersion(x.ForgeVersion))
            .Take(64)
            .ToList();

        lock (CacheLock) Cache[mcVersion] = (result, DateTime.UtcNow);
        return result;
    }

    private static async Task DownloadFirstAsync(IEnumerable<string> urls, string target, CancellationToken ct)
    {
        Exception? last = null;
        foreach (var url in urls)
        {
            try
            {
                if (File.Exists(target)) File.Delete(target);
                await HttpService.DownloadFileAsync(url, target, "", null, ct, 2);
                if (File.Exists(target) && new FileInfo(target).Length > 1024 * 100) return;
            }
            catch (Exception ex)
            {
                last = ex;
                Log.Warn($"Forge 部署器下载失败（{url}）：{ex.Message}");
                try { if (File.Exists(target)) File.Delete(target); } catch { }
            }
        }
        throw new InvalidOperationException("Forge 安装器下载失败，官方源和 BMCLAPI 镜像均不可用" +
            (last is null ? "" : "：" + last.Message));
    }

    private static Version ParseForgeVersion(string v)
    {
        var m = Regex.Match(v, @"\d+(\.\d+)+");
        return m.Success && Version.TryParse(m.Value, out var parsed) ? parsed : new Version(0, 0);
    }

    public async Task<string> InstallAsync(string mcVersion, string forgeVersion, string mcDir, string javaPath,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        EnsureLauncherProfiles(mcDir);
        RotateExistingForgeVersion(mcDir, mcVersion, forgeVersion);
        var versionsDir = Path.Combine(mcDir, "versions");
        var before = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(versionsDir))
            foreach (var d in Directory.EnumerateDirectories(versionsDir))
                before.Add(Path.GetFileName(d));

        var installerUrl = $"https://maven.minecraftforge.net/net/minecraftforge/forge/{mcVersion}-{forgeVersion}/forge-{mcVersion}-{forgeVersion}-installer.jar";
        var dir = Path.Combine(AppPaths.CacheDir, "installers");
        Directory.CreateDirectory(dir);
        var installer = Path.Combine(dir, $"forge-{mcVersion}-{forgeVersion}-installer.jar");
        if (!File.Exists(installer) || new FileInfo(installer).Length < 1024 * 100)
        {
            progress?.Report(new DownloadProgress { Stage = "正在下载 Forge 安装器", Detail = $"Forge {forgeVersion}" });
            await DownloadFirstAsync(new[]
            {
                installerUrl,
                $"https://bmclapi2.bangbang93.com/maven/net/minecraftforge/forge/{mcVersion}-{forgeVersion}/forge-{mcVersion}-{forgeVersion}-installer.jar",
                $"https://files.minecraftforge.net/maven/net/minecraftforge/forge/{mcVersion}-{forgeVersion}/forge-{mcVersion}-{forgeVersion}-installer.jar"
            }, installer, ct);
        }

        installer = PrepareMirroredInstaller(installer, $"forge-{mcVersion}-{forgeVersion}");
        var start = DateTime.UtcNow;
        var runInstaller = await PrepareOfflineMappingsAsync(mcVersion, forgeVersion, mcDir, installer, progress, ct);
        progress?.Report(new DownloadProgress { Stage = "正在运行 Forge 安装器", Detail = "正在写入 libraries 和版本 JSON，可能需要几分钟" });
        var psi = new ProcessStartInfo
        {
            FileName = javaPath,
            WorkingDirectory = mcDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        psi.ArgumentList.Add("-jar");
        psi.ArgumentList.Add(runInstaller);
        psi.ArgumentList.Add("--installClient");
        psi.ArgumentList.Add(mcDir);

        using var process = new Process { StartInfo = psi };
        var log = new System.Text.StringBuilder();
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) { lock (log) log.AppendLine(e.Data); progress?.Report(new DownloadProgress { Stage = "正在运行 Forge 安装器", Detail = Trim(e.Data) }); } };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) { lock (log) log.AppendLine(e.Data); progress?.Report(new DownloadProgress { Stage = "正在运行 Forge 安装器", Detail = Trim(e.Data) }); } };
        if (!process.Start()) throw new InvalidOperationException("Forge 安装器启动失败。");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var cancelRegistration = ct.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(true); } catch { }
        });
        bool exited;
        try
        {
            exited = await Task.Run(() => process.WaitForExit(10 * 60 * 1000), ct);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(true); } catch { }
            CleanupNewForgeVersions(mcDir, before, mcVersion, forgeVersion);
            throw;
        }
        if (!exited)
        {
            try { process.Kill(true); } catch { }
            CleanupNewForgeVersions(mcDir, before, mcVersion, forgeVersion);
            throw new TimeoutException("Forge 安装器运行超过 10 分钟，已终止。");
        }
        if (process.ExitCode != 0)
        {
            CleanupNewForgeVersions(mcDir, before, mcVersion, forgeVersion);
            var detail = Tail(log.ToString());
            var installerLog = Path.Combine(mcDir, "installer.log");
            var logHint = File.Exists(installerLog) ? $"\n\n完整安装日志：{installerLog}" : "";
            if (detail.Contains("piston-data.mojang.com", StringComparison.OrdinalIgnoreCase) ||
                detail.Contains("UnknownHostException", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "无法连接 piston-data.mojang.com（Mojang 映射表服务器）。\n" +
                    "请更换下载源、DNS 或使用代理后重试；也可删除该 Forge 版本后重新安装。" +
                    logHint + "\n\n" + detail);
            }
            throw new InvalidOperationException("Forge 安装器异常退出，退出码 " + process.ExitCode + "：" + logHint + "\n" + detail);
        }

        var targetId = FindInstalledVersion(mcDir, mcVersion, forgeVersion, start);
        if (string.IsNullOrEmpty(targetId))
        {
            // 某些 Forge 版本使用不同的文件夹名，退而查找最新修改的 Forge 版本
            targetId = FindAnyNewForgeVersion(mcDir, start);
        }
        if (string.IsNullOrEmpty(targetId))
        {
            CleanupNewForgeVersions(mcDir, before, mcVersion, forgeVersion);
            throw new InvalidOperationException("Forge 安装器已结束，但未找到新生成的版本。请查看 versions 目录中的安装日志。");
        }

        // 部署器可能先写版本 JSON，再在下载映射表时失败；必须检查核心库是否完整。
        var universal = Path.Combine(mcDir, "libraries", "net", "minecraftforge", "forge",
            $"{mcVersion}-{forgeVersion}", $"forge-{mcVersion}-{forgeVersion}-universal.jar");
        var targetJson = Path.Combine(mcDir, "versions", targetId, targetId + ".json");
        if (!File.Exists(universal) || !File.Exists(targetJson))
        {
            CleanupNewForgeVersions(mcDir, before, mcVersion, forgeVersion);
            throw new InvalidOperationException(
                "Forge 安装不完整：缺少 forge-universal.jar 或版本 JSON。\n" +
                "通常是无法连接 piston-data.mojang.com，请更换下载源后重新安装。");
        }

        progress?.Report(new DownloadProgress { Stage = "Forge 安装完成", Current = 1, Total = 1, Detail = targetId });
        return targetId;
    }

    private static void CleanupNewForgeVersions(string mcDir, HashSet<string> before, string mcVersion, string forgeVersion)
    {
        try
        {
            var versions = Path.Combine(mcDir, "versions");
            if (!Directory.Exists(versions)) return;
            foreach (var dir in Directory.EnumerateDirectories(versions))
            {
                var name = Path.GetFileName(dir);
                if (before.Contains(name)) continue;
                if (!name.Contains("forge", StringComparison.OrdinalIgnoreCase)) continue;
                if (!name.Contains(mcVersion, StringComparison.OrdinalIgnoreCase)) continue;
                if (!name.Contains(forgeVersion, StringComparison.OrdinalIgnoreCase)) continue;
                try { Directory.Delete(dir, true); } catch (Exception ex) { Log.Warn("清理失败的 Forge 版本失败：" + ex.Message); }
            }
        }
        catch (Exception ex) { Log.Warn("清理失败的 Forge 版本失败：" + ex.Message); }
    }

    private static readonly Dictionary<string, (List<ForgeVersionInfo> List, DateTime Time)> NeoCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object NeoCacheLock = new();

    public async Task<List<ForgeVersionInfo>> GetNeoForgeVersionsAsync(string mcVersion, CancellationToken ct)
    {
        lock (NeoCacheLock)
        {
            if (NeoCache.TryGetValue(mcVersion, out var cached) && DateTime.UtcNow - cached.Time < TimeSpan.FromMinutes(20))
                return cached.List.ToList();
        }

        var mc = (mcVersion ?? "").Trim();
        // 1.20.1 的 NeoForge 还在 net.neoforged:forge 下，版本长这样：1.20.1-47.1.106；
        // 1.21.1 这类是 21.1.x；26.3 这类新版本号直接跟 MC 版本一致。
        var legacy = mc == "1.20.1";
        string prefix;
        if (legacy) prefix = "1.20.1-47.";
        else if (mc.StartsWith("1.", StringComparison.Ordinal))
        {
            var parts = mc.Split('.');
            prefix = parts.Length >= 3 ? parts[1] + "." + parts[2] + "." : parts.Length == 2 ? parts[1] + ".0." : "";
        }
        else prefix = mc + ".";
        if (prefix.Length == 0) return new();

        var result = new List<ForgeVersionInfo>();
        try
        {
            var artifact = legacy ? "forge" : "neoforge";
            var officialMeta = $"https://maven.neoforged.net/releases/net/neoforged/{artifact}/maven-metadata.xml";
            var mirrorMeta = $"https://bmclapi2.bangbang93.com/maven/net/neoforged/{artifact}/maven-metadata.xml";
            var urls = HttpService.Source == "official" ? new[] { officialMeta }
                : HttpService.Source == "bmclapi" ? new[] { mirrorMeta }
                : new[] { mirrorMeta, officialMeta };
            string? xml = null;
            foreach (var u in urls)
            {
                try
                {
                    // 单个源最多等 12 秒，避免官方连不上时在这卡到超时。
                    using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    attemptCts.CancelAfter(TimeSpan.FromSeconds(12));
                    xml = await HttpService.GetStringAsync(u, attemptCts.Token);
                    if (!string.IsNullOrWhiteSpace(xml)) break;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { Log.Warn("NeoForge maven 版本获取超时：" + u); }
                catch (Exception ex) { Log.Warn("NeoForge maven 版本获取失败：" + ex.Message); }
            }
            if (!string.IsNullOrWhiteSpace(xml))
            {
                foreach (Match match in Regex.Matches(xml, @"<version>([^<]+)</version>"))
                {
                    var version = match.Groups[1].Value.Trim();
                    if (!version.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    var display = legacy ? version[(mc + "-").Length..] : version;
                    if (!Version.TryParse(display, out _)) continue;
                    result.Add(new ForgeVersionInfo { ForgeVersion = display, Latest = result.Count == 0 });
                }
            }
        }
        catch (Exception ex) { Log.Warn("NeoForge 版本解析失败：" + ex.Message); }

        result = result.OrderByDescending(x => ParseForgeVersion(x.ForgeVersion)).Take(24).ToList();
        lock (NeoCacheLock) NeoCache[mcVersion] = (result, DateTime.UtcNow);
        return result;
    }
    public async Task<string> InstallNeoForgeAsync(string mcVersion, string neoVersion, string mcDir, string javaPath,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        EnsureLauncherProfiles(mcDir);
        var versionsDir = Path.Combine(mcDir, "versions");
        var before = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(versionsDir))
            foreach (var versionDir in Directory.EnumerateDirectories(versionsDir))
                before.Add(Path.GetFileName(versionDir));

        // 1.20.1 的 NeoForge 走 net.neoforged:forge，版本目录是 1.20.1-47.x；其他版本走 net.neoforged:neoforge。
        if (neoVersion.StartsWith(mcVersion + "-", StringComparison.OrdinalIgnoreCase))
            neoVersion = neoVersion[(mcVersion.Length + 1)..];
        var legacy = mcVersion == "1.20.1" || neoVersion.StartsWith("47.", StringComparison.OrdinalIgnoreCase);
        var artifact = legacy ? "forge" : "neoforge";
        var neoDir = legacy ? $"{mcVersion}-{neoVersion}" : neoVersion;
        var installerName = $"{artifact}-{neoDir}-installer.jar";
        var relPath = $"net/neoforged/{artifact}/{neoDir}/{installerName}";
        var existingId = legacy ? $"{mcVersion}-forge-{neoVersion}" : $"neoforge-{neoVersion}";
        if (File.Exists(Path.Combine(versionsDir, existingId, existingId + ".json")))
        {
            progress?.Report(new DownloadProgress { Stage = "NeoForge 已安装", Current = 1, Total = 1, Detail = existingId });
            return existingId;
        }

        var installerUrl = $"https://maven.neoforged.net/releases/{relPath}";
        var installerDir = Path.Combine(AppPaths.CacheDir, "installers");
        Directory.CreateDirectory(installerDir);
        var installer = Path.Combine(installerDir, installerName);
        if (!File.Exists(installer) || new FileInfo(installer).Length < 1024 * 100)
        {
            progress?.Report(new DownloadProgress { Stage = "正在下载 NeoForge 安装器", Detail = "NeoForge " + neoVersion });
            var mirrorUrl = $"https://bmclapi2.bangbang93.com/maven/{relPath}";
            var installerUrls = HttpService.Source == "official" ? new[] { installerUrl }
                : HttpService.Source == "bmclapi" ? new[] { mirrorUrl }
                : new[] { mirrorUrl, installerUrl };
            await DownloadFirstAsync(installerUrls, installer, ct);
        }

        installer = PrepareMirroredInstaller(installer, $"neoforge-{neoVersion}");
        var start = DateTime.UtcNow;
        progress?.Report(new DownloadProgress { Stage = "正在运行 NeoForge 安装器", Detail = "正在写入 libraries 和版本 JSON，可能需要几分钟" });
        var psi = new ProcessStartInfo
        {
            FileName = javaPath,
            WorkingDirectory = mcDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add("-jar");
        psi.ArgumentList.Add(installer);
        psi.ArgumentList.Add("--installClient");
        psi.ArgumentList.Add(mcDir);

        using var process = new Process { StartInfo = psi };
        var log = new StringBuilder();
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) { lock (log) log.AppendLine(e.Data); progress?.Report(new DownloadProgress { Stage = "正在运行 NeoForge 安装器", Detail = Trim(e.Data) }); } };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) { lock (log) log.AppendLine(e.Data); progress?.Report(new DownloadProgress { Stage = "正在运行 NeoForge 安装器", Detail = Trim(e.Data) }); } };
        if (!process.Start()) throw new InvalidOperationException("NeoForge 安装器启动失败。");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var cancelRegistration = ct.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch { } });
        var exited = await Task.Run(() => process.WaitForExit(15 * 60 * 1000), ct);
        if (!exited)
        {
            try { process.Kill(true); } catch { }
            throw new TimeoutException("NeoForge 安装器运行超过 15 分钟，已终止。");
        }
        if (process.ExitCode != 0)
        {
            var detail = Tail(log.ToString());
            throw new InvalidOperationException("NeoForge 安装器异常退出，退出码 " + process.ExitCode + "：\n" + detail);
        }

        var candidate = Directory.Exists(versionsDir)
            ? Directory.EnumerateDirectories(versionsDir)
                .Select(Path.GetFileName)
                .Where(name =>
                {
                    if (name is null || before.Contains(name)) return false;
                    var jsonPath = Path.Combine(versionsDir, name, name + ".json");
                    if (!File.Exists(jsonPath)) return false;
                    if (name.Contains("neoforge", StringComparison.OrdinalIgnoreCase)) return true;
                    try { return File.ReadAllText(jsonPath).Contains("neoforged", StringComparison.OrdinalIgnoreCase); }
                    catch { return false; }
                })
                .OrderByDescending(name => Directory.GetLastWriteTime(Path.Combine(versionsDir, name!)))
                .FirstOrDefault()
            : null;
        candidate ??= legacy ? $"{mcVersion}-forge-{neoVersion}" : $"neoforge-{neoVersion}";
        var json = Path.Combine(versionsDir, candidate, candidate + ".json");
        if (!File.Exists(json))
            throw new InvalidOperationException("NeoForge 安装器已结束，但未找到生成的版本 JSON。");
        progress?.Report(new DownloadProgress { Stage = "NeoForge 安装完成", Current = 1, Total = 1, Detail = candidate });
        return candidate;
    }

    private static string PrepareMirroredInstaller(string installer, string baseName)
    {
        try
        {
            var target = Path.Combine(Path.GetDirectoryName(installer)!, baseName + "-installer-mirror.jar");
            if (File.Exists(target) && new FileInfo(target).Length > 1024 * 100) return target;
            using var source = ZipFile.OpenRead(installer);
            using var output = ZipFile.Open(target, ZipArchiveMode.Create);
            foreach (var entry in source.Entries)
            {
                if (string.IsNullOrWhiteSpace(entry.Name)) continue;
                var newEntry = output.CreateEntry(entry.FullName, CompressionLevel.Fastest);
                using var input = entry.Open();
                using var dest = newEntry.Open();
                if (entry.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    using var reader = new StreamReader(input, Encoding.UTF8);
                    var text = reader.ReadToEnd();
                    text = text
                        .Replace("https://maven.minecraftforge.net", "https://bmclapi2.bangbang93.com/maven", StringComparison.OrdinalIgnoreCase)
                        .Replace("https://files.minecraftforge.net/maven", "https://bmclapi2.bangbang93.com/maven", StringComparison.OrdinalIgnoreCase)
                        .Replace("http://files.minecraftforge.net/maven", "https://bmclapi2.bangbang93.com/maven", StringComparison.OrdinalIgnoreCase)
                        .Replace("https://maven.neoforged.net/releases", "https://bmclapi2.bangbang93.com/maven", StringComparison.OrdinalIgnoreCase);
                    using var writer = new StreamWriter(dest, new UTF8Encoding(false));
                    writer.Write(text);
                }
                else input.CopyTo(dest);
            }
            return target;
        }
        catch (Exception ex)
        {
            Log.Warn("Forge 部署器镜像改写失败：" + ex.Message);
            return installer;
        }
    }

    private async Task<string> PrepareOfflineMappingsAsync(string mcVersion, string forgeVersion, string mcDir,
        string installer, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        try
        {
            using var read = ZipFile.OpenRead(installer);
            var profileEntry = read.GetEntry("install_profile.json");
            if (profileEntry is null) return installer;
            string profileJson;
            using (var stream = profileEntry.Open())
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                profileJson = await reader.ReadToEndAsync(ct);

            var profile = JsonNode.Parse(profileJson) as JsonObject;
            var raw = profile?["data"]?["MOJMAPS"]?["client"]?.GetValue<string>() ?? "";
            var match = Regex.Match(raw, @"\[([^:]+):([^:]+):([^:\]]+):mappings@txt\]");
            if (!match.Success) return installer;

            var group = match.Groups[1].Value.Replace('.', '/');
            var artifact = match.Groups[2].Value;
            var mappingVersion = match.Groups[3].Value;
            var mappingPath = Path.Combine(mcDir, "libraries", group, artifact, mappingVersion,
                $"{artifact}-{mappingVersion}-mappings.txt");

            if (!File.Exists(mappingPath) || new FileInfo(mappingPath).Length < 4096)
            {
                progress?.Report(new DownloadProgress { Stage = "正在下载 Mojang 映射表", Detail = mcVersion });
                try
                {
                    var metaJson = await HttpService.GetStringAsync(
                        $"https://bmclapi2.bangbang93.com/version/{Uri.EscapeDataString(mcVersion)}/json", ct);
                    var download = (JsonNode.Parse(metaJson) as JsonObject)?["downloads"]?["client_mappings"];
                    var officialUrl = download?["url"]?.GetValue<string>() ?? "";
                    var sha1 = download?["sha1"]?.GetValue<string>() ?? "";
                    var hash = officialUrl.Split('/').LastOrDefault() ?? "";
                    var mirrorUrl = string.IsNullOrWhiteSpace(hash)
                        ? ""
                        : $"https://bmclapi2.bangbang93.com/v1/objects/{hash}/client.txt";
                    Directory.CreateDirectory(Path.GetDirectoryName(mappingPath)!);
                    var failed = false;
                    if (!string.IsNullOrWhiteSpace(mirrorUrl))
                    {
                        try { await HttpService.DownloadFileAsync(mirrorUrl, mappingPath, sha1, null, ct, 3); }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            failed = true;
                            Log.Warn("BMCLAPI 映射表下载失败：" + ex.Message);
                        }
                    }
                    if (failed || !File.Exists(mappingPath) || new FileInfo(mappingPath).Length < 4096)
                    {
                        if (!string.IsNullOrWhiteSpace(officialUrl))
                            await HttpService.DownloadFileAsync(officialUrl, mappingPath, sha1, null, ct, 3);
                    }
                    if (File.Exists(mappingPath))
                    {
                        var head = new byte[2];
                        using var fs = File.OpenRead(mappingPath);
                        _ = fs.Read(head, 0, 2);
                        if (head[0] == (byte)'P' && head[1] == (byte)'K')
                        {
                            File.Delete(mappingPath);
                            Log.Warn("映射表下载结果不是文本，已丢弃");
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Warn("映射表准备失败：" + ex.Message);
                }
            }

            if (!File.Exists(mappingPath)) return installer;

            var patched = Path.Combine(Path.GetDirectoryName(installer)!, $"forge-{mcVersion}-{forgeVersion}-installer-nomojmaps.jar");
            File.Copy(installer, patched, true);
            using (var zip = ZipFile.Open(patched, ZipArchiveMode.Update))
            {
                var entry = zip.GetEntry("install_profile.json");
                if (entry is null) return installer;
                string json;
                using (var stream = entry.Open())
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    json = await reader.ReadToEndAsync(ct);
                var root = JsonNode.Parse(json) as JsonObject;
                if (root?["processors"] is JsonArray processors)
                {
                    for (var i = processors.Count - 1; i >= 0; i--)
                    {
                        if (processors[i]?.ToJsonString().Contains("DOWNLOAD_MOJMAPS", StringComparison.Ordinal) == true)
                            processors.RemoveAt(i);
                    }
                }
                entry.Delete();
                var replacement = zip.CreateEntry("install_profile.json", CompressionLevel.Optimal);
                using var output = replacement.Open();
                using var writer = new StreamWriter(output, new UTF8Encoding(false));
                writer.Write(root?.ToJsonString() ?? json);
            }
            Log.Info("已准备本地映射表，跳过 Forge 的 DownloadMojmaps");
            return patched;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn("准备离线映射表失败：" + ex.Message);
            return installer;
        }
    }

    private static void RotateExistingForgeVersion(string mcDir, string mcVersion, string forgeVersion)
    {
        try
        {
            var versions = Path.Combine(mcDir, "versions");
            if (!Directory.Exists(versions)) return;
            var candidates = Directory.EnumerateDirectories(versions)
                .Where(d =>
                {
                    var name = Path.GetFileName(d);
                    return name.Contains("forge", StringComparison.OrdinalIgnoreCase) &&
                           name.Contains(mcVersion, StringComparison.OrdinalIgnoreCase) &&
                           name.Contains(forgeVersion, StringComparison.OrdinalIgnoreCase);
                })
                .ToList();
            if (candidates.Count == 0) return;

            var backupRoot = Path.Combine(AppPaths.DataDir, "backup", "forge-versions");
            Directory.CreateDirectory(backupRoot);
            foreach (var existing in candidates)
            {
                var name = Path.GetFileName(existing);
                var backup = Path.Combine(backupRoot, name + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                try
                {
                    Directory.Move(existing, backup);
                    Log.Info("旧 Forge 版本已备份：" + backup);
                }
                catch
                {
                    try { Directory.Delete(existing, true); }
                    catch (Exception ex) { Log.Warn("移除旧 Forge 版本失败：" + ex.Message); }
                }
            }
        }
        catch (Exception ex) { Log.Warn("准备 Forge 安装目录失败：" + ex.Message); }
    }

    private static void EnsureLauncherProfiles(string mcDir)
    {
        try
        {
            Directory.CreateDirectory(mcDir);
            var path = Path.Combine(mcDir, "launcher_profiles.json");
            var valid = false;
            if (File.Exists(path) && new FileInfo(path).Length > 16)
            {
                try
                {
                    var root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
                    valid = root?["profiles"] is JsonObject;
                }
                catch { }
            }

            if (!valid)
            {
                try
                {
                    if (File.Exists(path))
                        File.Copy(path, path + ".bak", true);
                }
                catch { }
                File.WriteAllText(path, "{\"profiles\":{},\"settings\":{\"language\":\"zh_cn\"},\"version\":3}",
                    new UTF8Encoding(false));
            }
        }
        catch (Exception ex) { Log.Warn("创建 launcher_profiles.json 失败：" + ex.Message); }
    }

    private static string Trim(string s) => s.Length > 120 ? s[..120] : s;
    private static string Tail(string s) => s.Length > 1200 ? s[^1200..] : s;

    private static string FindInstalledVersion(string mcDir, string mc, string forge, DateTime start)
    {
        var versions = Path.Combine(mcDir, "versions");
        if (!Directory.Exists(versions)) return "";
        var candidates = Directory.EnumerateDirectories(versions)
            .Select(d => new DirectoryInfo(d))
            .Where(d => d.LastWriteTimeUtc >= start.AddMinutes(-2))
            .Where(d => d.Name.Contains("forge", StringComparison.OrdinalIgnoreCase) && d.Name.Contains(mc, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(d => d.LastWriteTimeUtc)
            .ToList();
        var exact = candidates.FirstOrDefault(d => d.Name.Contains(forge, StringComparison.OrdinalIgnoreCase));
        return (exact ?? candidates.FirstOrDefault())?.Name ?? "";
    }

    private static string FindAnyNewForgeVersion(string mcDir, DateTime start)
    {
        var versions = Path.Combine(mcDir, "versions");
        if (!Directory.Exists(versions)) return "";
        return Directory.EnumerateDirectories(versions)
            .Select(d => new DirectoryInfo(d))
            .Where(d => d.Name.Contains("forge", StringComparison.OrdinalIgnoreCase) && d.LastWriteTimeUtc >= start.AddMinutes(-2))
            .OrderByDescending(d => d.LastWriteTimeUtc)
            .Select(d => d.Name)
            .FirstOrDefault() ?? "";
    }
}
