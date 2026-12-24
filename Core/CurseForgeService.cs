using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Vermilune.Core;

public sealed class CurseForgeService
{
    private const int GameId = 432;
    private const string MirrorBase = "https://mod.mcimirror.top/curseforge/v1";

    // 镜像在国内直连更稳定；不要让 Clash / V2Ray 的系统代理把它带走。
    private static readonly HttpClient MirrorClient = CreateMirrorClient();

    private static HttpClient CreateMirrorClient()
    {
        var handler = new HttpClientHandler
        {
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            MaxConnectionsPerServer = 16
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Vermilune/1.3.5");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return client;
    }

    private static string Proxy
    {
        get
        {
            var value = LauncherApp.I.Settings.CurseForgeProxyUrl.Trim().TrimEnd('/');
            return value.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? value[..^3] : value;
        }
    }

    private static bool UseProxy => !string.IsNullOrWhiteSpace(Proxy);
    private static bool UseMirror => !UseProxy && string.IsNullOrWhiteSpace(Key);

    private static string Base => UseProxy
        ? Proxy + "/v1"
        : UseMirror ? MirrorBase : "https://api.curseforge.com/v1";

    private static string Key
    {
        get
        {
            var configured = LauncherApp.I.Settings.CurseForgeApiKey;
            return string.IsNullOrWhiteSpace(configured) ? "" : configured.Trim();
        }
    }

    public bool HasKey => UseProxy || UseMirror || !string.IsNullOrWhiteSpace(Key);

    private static HttpRequestMessage Request(string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (UseProxy)
        {
            var token = LauncherApp.I.Settings.CurseForgeProxyToken.Trim();
            if (token.Length > 0) request.Headers.Add("x-vermilune-token", token);
        }
        else if (!UseMirror)
        {
            request.Headers.Add("x-api-key", Key);
        }
        request.Headers.Accept.ParseAdd("application/json");
        return request;
    }

    private async Task<JsonObject> GetJsonAsync(string url, CancellationToken ct)
    {
        if (!HasKey) throw new InvalidOperationException("CurseForge 得先有 API Key，去设置里的「下载」页填一个。");
        Exception? last = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var request = Request(url);
                var client = UseMirror && LauncherApp.I.Settings.CurseForgeMirrorBypassProxy
                    ? MirrorClient
                    : HttpService.Client;
                using var response = await client.SendAsync(request, ct);
                var text = await response.Content.ReadAsStringAsync(ct);
                if (response.IsSuccessStatusCode)
                    return JsonNode.Parse(text) as JsonObject ?? new JsonObject();
                last = new InvalidOperationException($"服务器回了 {(int)response.StatusCode}");
                if ((int)response.StatusCode is not (429 or 500 or 502 or 503 or 504)) break;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { last = ex; }
            if (attempt < 2) await Task.Delay(350 * (attempt + 1), ct);
        }
        throw new InvalidOperationException("CurseForge 那边现在连不上，过会儿再试试" +
            (last is null ? "" : "：" + last.Message));
    }

    public async Task<List<ResourceProject>> SearchAsync(ResourceType type, string query, string? mcVersion,
        string? loader, int offset, CancellationToken ct)
    {
        var classId = type switch
        {
            ResourceType.Modpack => 4471,
            ResourceType.ResourcePack => 12,
            ResourceType.Shader => 6552,
            _ => 6
        };
        var url = $"{Base}/mods/search?gameId={GameId}&classId={classId}&pageSize=20&index={Math.Max(0, offset)}" +
                  $"&searchFilter={Uri.EscapeDataString(query ?? "")}&sortField=2&sortOrder=desc";
        if (!string.IsNullOrWhiteSpace(mcVersion)) url += "&gameVersion=" + Uri.EscapeDataString(mcVersion);
        var loaderType = LoaderType(loader);
        if (loaderType > 0 && type is ResourceType.Mod or ResourceType.Modpack) url += "&modLoaderType=" + loaderType;
        var root = await GetJsonAsync(url, ct);
        var result = new List<ResourceProject>();
        if (root["data"] is JsonArray data)
        {
            foreach (var node in data.OfType<JsonObject>())
            {
                var id = node["id"]?.GetValue<int>() ?? 0;
                if (id <= 0) continue;
                var logo = node["logo"] as JsonObject;
                result.Add(new ResourceProject
                {
                    Source = ResourceSource.CurseForge,
                    Id = id.ToString(),
                    Slug = node["slug"]?.GetValue<string>() ?? id.ToString(),
                    Title = node["name"]?.GetValue<string>() ?? id.ToString(),
                    Summary = node["summary"]?.GetValue<string>() ?? "",
                    Author = (node["authors"] as JsonArray)?.FirstOrDefault()?["name"]?.GetValue<string>() ?? "",
                    IconUrl = logo?["thumbnailUrl"]?.GetValue<string>() ?? logo?["url"]?.GetValue<string>() ?? "",
                    Downloads = node["downloadCount"]?.GetValue<long>() ?? 0,
                    Type = type,
                    WebsiteUrl = node["links"]?["websiteUrl"]?.GetValue<string>() ?? ""
                });
            }
        }
        return result;
    }

    public async Task<List<ResourceFileInfo>> GetFilesAsync(ResourceProject project, string? mcVersion,
        string? loader, CancellationToken ct, int startIndex = 0, int maxPages = 10)
    {
        if (!int.TryParse(project.Id, out var modId)) return new();
        var result = new List<ResourceFileInfo>();
        var seen = new HashSet<int>();
        var loaderType = LoaderType(loader);
        for (var page = 0; page < maxPages; page++)
        {
            var index = startIndex + page * 50;
            if (index >= 500) break;
            var url = $"{Base}/mods/{modId}/files?pageSize=50&index={index}";
            if (!string.IsNullOrWhiteSpace(mcVersion)) url += "&gameVersion=" + Uri.EscapeDataString(mcVersion);
            if (loaderType > 0 && project.Type is ResourceType.Mod or ResourceType.Modpack) url += "&modLoaderType=" + loaderType;
            var root = await GetJsonAsync(url, ct);
            if (root["data"] is not JsonArray data || data.Count == 0) break;
            var added = 0;
            foreach (var node in data.OfType<JsonObject>())
            {
                var id = node["id"]?.GetValue<int>() ?? 0;
                var fileName = node["fileName"]?.GetValue<string>() ?? "";
                if (id <= 0 || string.IsNullOrEmpty(fileName) || !seen.Add(id)) continue;
                var deps = new List<ResourceDependency>();
                if (node["dependencies"] is JsonArray da)
                {
                    foreach (var d in da.OfType<JsonObject>())
                        deps.Add(new ResourceDependency
                        {
                            ProjectId = d["modId"]?.GetValue<int>().ToString() ?? "",
                            VersionId = d["fileId"]?.GetValue<int>().ToString() ?? "",
                            Kind = DependencyKind(d)
                        });
                }
                var (gameVersions, loaders) = ReadGameTags(node["gameVersions"] as JsonArray);
                result.Add(new ResourceFileInfo
                {
                    Id = id.ToString(),
                    ProjectId = project.Id,
                    Name = node["displayName"]?.GetValue<string>() ?? fileName,
                    VersionNumber = node["displayName"]?.GetValue<string>() ?? "",
                    FileName = fileName,
                    Url = node["downloadUrl"]?.GetValue<string>() ?? "",
                    Sha1 = node["hashes"] is JsonArray hashes
                        ? hashes.OfType<JsonObject>().FirstOrDefault(x => x["algo"]?.GetValue<int>() == 1)?["value"]?.GetValue<string>() ?? ""
                        : "",
                    Size = node["fileLength"]?.GetValue<long>() ?? 0,
                    Published = DateTime.TryParse(node["fileDate"]?.GetValue<string>(), out var date) ? date : DateTime.MinValue,
                    GameVersions = gameVersions,
                    Loaders = loaders,
                    Dependencies = deps
                });
                added++;
            }
            if (data.Count < 50 || added == 0) break;
        }
        return result.OrderByDescending(x => x.Published).ToList();
    }

    private async Task<ResourceFileInfo?> GetFileAsync(string modId, string fileId, CancellationToken ct)
    {
        var root = await GetJsonAsync($"{Base}/mods/{modId}/files/{fileId}", ct);
        if (root["data"] is not JsonObject o) return null;
        var fileName = o["fileName"]?.GetValue<string>() ?? "";
        var id = o["id"]?.GetValue<int>() ?? 0;
        if (id <= 0 || string.IsNullOrEmpty(fileName)) return null;
        var deps = new List<ResourceDependency>();
        if (o["dependencies"] is JsonArray da)
        {
            foreach (var d in da.OfType<JsonObject>())
                deps.Add(new ResourceDependency
                {
                    ProjectId = d["modId"]?.GetValue<int>().ToString() ?? "",
                    VersionId = d["fileId"]?.GetValue<int>().ToString() ?? "",
                    Kind = DependencyKind(d)
                });
        }
        var (gameVersions, loaders) = ReadGameTags(o["gameVersions"] as JsonArray);
        return new ResourceFileInfo
        {
            Id = id.ToString(),
            ProjectId = modId,
            Name = o["displayName"]?.GetValue<string>() ?? fileName,
            VersionNumber = o["displayName"]?.GetValue<string>() ?? "",
            FileName = fileName,
            Url = await ResolveDownloadUrlAsync(modId, fileId, fileName, o["downloadUrl"]?.GetValue<string>(), ct) ?? "",
            Sha1 = o["hashes"] is JsonArray hashes
                ? hashes.OfType<JsonObject>().FirstOrDefault(x => x["algo"]?.GetValue<int>() == 1)?["value"]?.GetValue<string>() ?? ""
                : "",
            Size = o["fileLength"]?.GetValue<long>() ?? 0,
            Published = DateTime.TryParse(o["fileDate"]?.GetValue<string>(), out var date) ? date : DateTime.MinValue,
            GameVersions = gameVersions,
            Loaders = loaders,
            Dependencies = deps
        };
    }

    public async Task<ResourceInstallResult> InstallModAsync(ResourceProject project, ResourceFileInfo file,
        VersionInfo target, IProgress<DownloadProgress>? progress, CancellationToken ct, IReadOnlyDictionary<string, string>? overrides = null)
    {
        var instance = LauncherApp.I.Versions.GetInstance(target.Id);
        var gameDir = LauncherApp.I.Versions.GetGameDir(target.Id, instance, LauncherApp.I.Settings.VersionIsolation);
        var folder = Path.Combine(gameDir, "mods");
        Directory.CreateDirectory(folder);
        var installed = new List<string>();
        var warnings = new List<string>();

        await InstallModJarAsync(file, folder, progress, installed, ct, "把 Mod 下下来");

        List<ResolvedDependency> deps;
        try { deps = await ResolveDependenciesAsync(project, file, target, ct, overrides); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn("解析前置失败：" + ex.Message);
            deps = new();
        }
        foreach (var dep in deps.Where(d => d.Kind == "required"))
        {
            if (dep.File is null || !dep.FitsTarget)
            {
                warnings.Add(dep.Project.DisplayTitle);
                Log.Warn($"前置没有适配版本：{dep.Project.Title}");
                continue;
            }
            try
            {
                await InstallModJarAsync(dep.File, folder, progress, installed, ct, "把前置下下来");
                Log.Info($"已装前置：{dep.Project.Title} {dep.File.FileName}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                warnings.Add(dep.Project.DisplayTitle);
                Log.Warn($"前置没装上：{dep.Project.Title}：{ex.Message}");
            }
        }

        progress?.Report(new DownloadProgress { Stage = "Mod 装好了", Current = 1, Total = 1, Detail = file.FileName });
        return new ResourceInstallResult { Id = target.Id, Name = file.FileName, Path = folder, Files = installed.Count, Warnings = warnings };
    }

    private async Task InstallModJarAsync(ResourceFileInfo file, string folder, IProgress<DownloadProgress>? progress,
        List<string> installed, CancellationToken ct, string stage)
    {
        if (!string.IsNullOrWhiteSpace(file.ProjectId) && !string.IsNullOrWhiteSpace(file.Id))
        {
            try
            {
                var resolved = await GetFileAsync(file.ProjectId, file.Id, ct);
                if (resolved is not null) file = resolved;
            }
            catch { }
        }
        if (string.IsNullOrWhiteSpace(file.FileName))
            throw new InvalidOperationException("这个文件没名字，装不了。");
        var targetPath = Path.Combine(folder, Path.GetFileName(file.FileName));
        var exists = File.Exists(targetPath) && (file.Size <= 0 || new FileInfo(targetPath).Length == file.Size);
        if (!exists)
        {
            var url = file.Url;
            if (string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(file.ProjectId) && !string.IsNullOrWhiteSpace(file.Id))
                url = await ResolveDownloadUrlAsync(file.ProjectId, file.Id, file.FileName, null, ct) ?? "";
            if (string.IsNullOrWhiteSpace(url))
                throw new InvalidOperationException($"CurseForge 没给 {file.FileName} 的自动下载地址，可能作者关了第三方下载，得手动下一份丢进 {folder}。");
            progress?.Report(new DownloadProgress { Stage = stage, Detail = file.FileName });
            await HttpService.DownloadFileAsync(url, targetPath, file.Sha1, null, ct);
        }
        if (!installed.Contains(file.FileName, StringComparer.OrdinalIgnoreCase)) installed.Add(file.FileName);
    }

    private static string DependencyKind(JsonObject d)
    {
        // CurseForge: 1 Embedded, 2 Optional, 3 Required, 4 Tool, 5 Incompatible, 6 Include
        var relation = d["relationType"]?.GetValue<int>() ?? 3;
        return relation switch
        {
            1 or 6 => "embedded",
            2 => "optional",
            4 => "tool",
            5 => "incompatible",
            _ => "required"
        };
    }

    private static string NormalizeDepKind(string? kind) => (kind ?? "").Trim().ToLowerInvariant() switch
    {
        "required" => "required",
        "optional" => "optional",
        "incompatible" => "incompatible",
        "embedded" => "embedded",
        "tool" => "tool",
        _ => "optional"
    };

    private static readonly Dictionary<string, (ResourceProject Project, DateTime Time)> ProjectCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object ProjectCacheLock = new();

    public async Task<ResourceProject?> GetProjectInfoAsync(string id, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (ProjectCacheLock)
        {
            if (ProjectCache.TryGetValue(id, out var cached) && DateTime.UtcNow - cached.Time < TimeSpan.FromMinutes(15))
                return cached.Project;
        }
        try
        {
            var root = await GetJsonAsync($"{Base}/mods/{id}", ct);
            if (root["data"] is not JsonObject o) return null;
            var classId = o["classId"]?.GetValue<int>() ?? 6;
            var type = classId switch
            {
                4471 => ResourceType.Modpack,
                12 => ResourceType.ResourcePack,
                6552 => ResourceType.Shader,
                _ => ResourceType.Mod
            };
            var slug = o["slug"]?.GetValue<string>() ?? id;
            var logo = o["logo"] as JsonObject;
            var authors = o["authors"] as JsonArray;
            var project = new ResourceProject
            {
                Source = ResourceSource.CurseForge,
                Id = o["id"]?.GetValue<int>().ToString() ?? id,
                Slug = slug,
                Title = o["name"]?.GetValue<string>() ?? id,
                Summary = o["summary"]?.GetValue<string>() ?? "",
                Author = authors?.OfType<JsonObject>().FirstOrDefault()?["name"]?.GetValue<string>() ?? "",
                IconUrl = logo?["thumbnailUrl"]?.GetValue<string>() ?? logo?["url"]?.GetValue<string>() ?? "",
                Downloads = o["downloadCount"]?.GetValue<long>() ?? 0,
                Type = type,
                WebsiteUrl = o["links"]?["websiteUrl"]?.GetValue<string>() ?? ""
            };
            lock (ProjectCacheLock) ProjectCache[id] = (project, DateTime.UtcNow);
            return project;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn("读取 CurseForge 项目信息失败：" + id + " " + ex.Message);
            return null;
        }
    }

    private static bool LoaderMatches(IReadOnlyList<string> loaders, string? tag)
    {
        if (tag is null) return true;
        var list = loaders.Select(x => (x ?? "").Trim().ToLowerInvariant()).ToList();
        if (tag == "quilt") return list.Contains("quilt") || list.Contains("fabric");
        return list.Contains(tag);
    }

    private static bool FileFitsTarget(ResourceFileInfo file, VersionInfo target)
    {
        if (!file.GameVersions.Any(v => string.Equals(v, target.MinecraftVersion, StringComparison.OrdinalIgnoreCase))) return false;
        var tag = ResourceText.LoaderTag(target.Loader);
        if (tag is null) return true;
        // CF 偶尔有文件没标加载器，先按 MC 版本放行，别把能用的前置直接判死。
        return file.Loaders.Count == 0 || LoaderMatches(file.Loaders, tag);
    }

    private async Task<(ResourceFileInfo? File, bool Fits, List<ResourceFileInfo> Candidates, bool Truncated)> PickDependencyFileAsync(
        string projectId, string? pinnedVersionId, string? overrideFileId, VersionInfo? target, CancellationToken ct)
    {
        var dummy = new ResourceProject { Id = projectId, Type = ResourceType.Mod, Source = ResourceSource.CurseForge };
        var compatible = new List<ResourceFileInfo>();
        var all = new List<ResourceFileInfo>();
        if (target is not null)
        {
            try
            {
                var filtered = await GetFilesAsync(dummy, target.MinecraftVersion, ResourceText.LoaderTag(target.Loader), ct);
                compatible = filtered.Where(f => FileFitsTarget(f, target)).ToList();
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warn("查前置版本失败：" + projectId + " " + ex.Message); }
            if (compatible.Count == 0)
            {
                try { all = await GetFilesAsync(dummy, null, null, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warn("查前置全部版本失败：" + projectId + " " + ex.Message); }
            }
        }
        else
        {
            try { all = await GetFilesAsync(dummy, null, null, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warn("查前置全部版本失败：" + projectId + " " + ex.Message); }
        }

        var pool = compatible.Count > 0 ? compatible : all;
        ResourceFileInfo? chosen = null;
        var targetFits = (ResourceFileInfo f) => target is null || FileFitsTarget(f, target);

        // 用户手动选过的版本优先
        if (!string.IsNullOrEmpty(overrideFileId))
        {
            chosen = pool.FirstOrDefault(f => string.Equals(f.Id, overrideFileId, StringComparison.OrdinalIgnoreCase));
            if (chosen is null)
            {
                try
                {
                    var fetched = await GetFileAsync(projectId, overrideFileId, ct);
                    if (fetched is not null && targetFits(fetched))
                    {
                        chosen = fetched;
                        pool = new List<ResourceFileInfo> { fetched }
                            .Concat(pool.Where(f => !string.Equals(f.Id, fetched.Id, StringComparison.OrdinalIgnoreCase)))
                            .ToList();
                    }
                }
                catch { }
            }
        }

        // 作者钉的版本，能用就用
        if (chosen is null && !string.IsNullOrEmpty(pinnedVersionId))
        {
            try
            {
                var pinned = await GetFileAsync(projectId, pinnedVersionId, ct);
                if (pinned is not null && targetFits(pinned))
                {
                    chosen = pool.FirstOrDefault(f => string.Equals(f.Id, pinned.Id, StringComparison.OrdinalIgnoreCase)) ?? pinned;
                    if (!pool.Any(f => string.Equals(f.Id, chosen.Id, StringComparison.OrdinalIgnoreCase))) pool.Insert(0, chosen);
                }
            }
            catch { }
        }

        chosen ??= pool.FirstOrDefault();
        var fits = target is null || (chosen is not null && FileFitsTarget(chosen, target));

        var ordered = new List<ResourceFileInfo>();
        if (chosen is not null) ordered.Add(chosen);
        ordered.AddRange(pool
            .Where(f => chosen is null || !string.Equals(f.Id, chosen.Id, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.Published));
        var truncated = ordered.Count > 12;
        return (chosen, fits, ordered.Take(12).ToList(), truncated);
    }
    /// <summary>递归解析前置：必要前置展开；可选/内置/不兼容只列出来。挑版本会按目标实例的 MC 和加载器来。</summary>
    public async Task<List<ResolvedDependency>> ResolveDependenciesAsync(ResourceProject project, ResourceFileInfo file,
        VersionInfo? target, CancellationToken ct, IReadOnlyDictionary<string, string>? overrides = null)
    {
        var required = new List<ResolvedDependency>();
        var optional = new List<ResolvedDependency>();
        var others = new List<ResolvedDependency>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { project.Id };
        var seenOthers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try { await ChineseNames.EnsureLoadedAsync(); } catch { }
        var queue = new Queue<(ResourceFileInfo File, string Parent, int Depth)>();
        queue.Enqueue((file, "", 0));

        while (queue.Count > 0 && required.Count + optional.Count + others.Count < 40)
        {
            var (current, parent, depth) = queue.Dequeue();
            foreach (var dep in current.Dependencies)
            {
                if (ct.IsCancellationRequested) break;
                var kind = NormalizeDepKind(dep.Kind);
                var pid = dep.ProjectId?.Trim() ?? "";
                if (string.IsNullOrEmpty(pid) && string.IsNullOrEmpty(dep.VersionId)) continue;
                var key = string.IsNullOrEmpty(pid) ? "v:" + dep.VersionId : pid;
                if (kind is "required" or "optional")
                {
                    if (!seen.Add(key)) continue;
                }
                else
                {
                    if (!seenOthers.Add(key)) continue;
                }

                ResourceFileInfo? chosen = null;
                var fits = true;
                var candidates = new List<ResourceFileInfo>();
                var truncated = false;
                if (kind is "required" or "optional" && !string.IsNullOrEmpty(pid))
                {
                    string? overrideId = null;
                    overrides?.TryGetValue(pid, out overrideId);
                    var picked = await PickDependencyFileAsync(pid, dep.VersionId, overrideId, target, ct);
                    chosen = picked.File;
                    fits = picked.Fits;
                    candidates = picked.Candidates;
                    truncated = picked.Truncated;
                }
                if (string.IsNullOrEmpty(pid)) pid = chosen?.ProjectId ?? "";
                if (string.IsNullOrEmpty(pid)) continue;

                var info = await GetProjectInfoAsync(pid, ct);
                if (info is null)
                    info = new ResourceProject { Source = ResourceSource.CurseForge, Id = pid, Title = "前置项目 " + pid, Type = ResourceType.Mod };
                else
                {
                    try
                    {
                        var cn = ChineseNames.Find(info.Title, info.Slug);
                        if (!string.IsNullOrWhiteSpace(cn)) info.ChineseTitle = cn!;
                    }
                    catch { }
                }

                var entry = new ResolvedDependency
                {
                    ProjectId = pid,
                    VersionId = dep.VersionId,
                    Kind = kind,
                    Source = ResourceSource.CurseForge,
                    Project = info,
                    File = chosen,
                    RequiredBy = parent,
                    Transitive = depth > 0,
                    FitsTarget = fits,
                    Candidates = candidates,
                    CandidatesTruncated = truncated
                };
                if (kind == "required")
                {
                    required.Add(entry);
                    if (chosen is not null && depth < 4) queue.Enqueue((chosen, info.DisplayTitle, depth + 1));
                }
                else if (kind == "optional") optional.Add(entry);
                else others.Add(entry);
            }
        }

        required.AddRange(optional);
        required.AddRange(others);
        return required;
    }
    public async Task<ResourceInstallResult> InstallResourceAsync(ResourceProject project, ResourceFileInfo file,
        VersionInfo target, ResourceType type, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var instance = LauncherApp.I.Versions.GetInstance(target.Id);
        var gameDir = LauncherApp.I.Versions.GetGameDir(target.Id, instance, LauncherApp.I.Settings.VersionIsolation);
        var folder = type == ResourceType.Shader ? Path.Combine(gameDir, "shaderpacks") : Path.Combine(gameDir, "resourcepacks");
        Directory.CreateDirectory(folder);
        var targetPath = Path.Combine(folder, Path.GetFileName(file.FileName));
        // 列表里的 downloadUrl 可能是空的，安装前再解析一次（有些文件只是 API 没给，CDN 还能下）。
        var url = file.Url;
        if (string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(file.ProjectId) && !string.IsNullOrWhiteSpace(file.Id))
            url = await ResolveDownloadUrlAsync(file.ProjectId, file.Id, file.FileName, null, ct) ?? "";
        if (string.IsNullOrWhiteSpace(url))
            throw new InvalidOperationException(
                $"CurseForge 没给这个文件自动下载地址，可能作者关了第三方下载。点「去项目主页」手动下一份，再放进 {folder} 就行。");
        try
        {
            await HttpService.DownloadFileAsync(url, targetPath, file.Sha1, null, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException(
                $"这个文件没下下来，可能作者关了自动下载，或者网络抽风。点「去项目主页」手动下一份，放进 {folder} 也行。", ex);
        }
        return new ResourceInstallResult { Id = target.Id, Name = file.FileName, Path = targetPath, Files = 1 };
    }

    public async Task<ResourceInstallResult> InstallModpackAsync(ResourceProject project, ResourceFileInfo file,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var dir = Path.Combine(AppPaths.CacheDir, "modpacks");
        Directory.CreateDirectory(dir);
        var archive = Path.Combine(dir, AppPaths.SafeKey(project.Slug + "-" + file.FileName));
        if (!File.Exists(archive) || new FileInfo(archive).Length < 1024)
        {
            var packUrl = file.Url;
            if (string.IsNullOrWhiteSpace(packUrl) && !string.IsNullOrWhiteSpace(file.ProjectId) && !string.IsNullOrWhiteSpace(file.Id))
                packUrl = await ResolveDownloadUrlAsync(file.ProjectId, file.Id, file.FileName, null, ct) ?? "";
            if (string.IsNullOrWhiteSpace(packUrl))
                throw new InvalidOperationException("CurseForge 没给这个整合包自动下载地址，可能作者关了第三方下载。点「去项目主页」手动下一份吧。");
            progress?.Report(new DownloadProgress { Stage = "把整合包下下来", Detail = file.FileName });
            await HttpService.DownloadFileAsync(packUrl, archive, file.Sha1, null, ct);
        }
        using var zip = ZipFile.OpenRead(archive);
        var manifestEntry = zip.GetEntry("manifest.json")
                            ?? throw new InvalidOperationException("这不像个 CurseForge 整合包，里面没有 manifest.json。");
        string manifestText;
        using (var reader = new StreamReader(manifestEntry.Open()))
            manifestText = await reader.ReadToEndAsync(ct);
        var manifest = JsonNode.Parse(manifestText) as JsonObject ?? throw new InvalidOperationException("整合包 manifest 没看懂，文件可能坏了。");
        var mc = manifest["minecraft"]?["version"]?.GetValue<string>()
                 ?? throw new InvalidOperationException("整合包没写自己要哪个 Minecraft 版本。");
        var name = manifest["name"]?.GetValue<string>() ?? project.Title;
        var loaderId = manifest["minecraft"]?["modLoaders"] as JsonArray;
        var primaryLoader = loaderId?.OfType<JsonObject>().FirstOrDefault(x => x["primary"]?.GetValue<bool>() == true)
                            ?? loaderId?.OfType<JsonObject>().FirstOrDefault();
        var loaderString = primaryLoader?["id"]?.GetValue<string>() ?? "";
        string installedLoader;
        if (loaderString.StartsWith("forge-", StringComparison.OrdinalIgnoreCase))
            installedLoader = await ModpackInstaller.EnsureForgeAsync(mc, loaderString["forge-".Length..], progress, ct);
        else if (loaderString.StartsWith("fabric-", StringComparison.OrdinalIgnoreCase))
            installedLoader = await ModpackInstaller.EnsureFabricLoaderAsync(mc, loaderString["fabric-".Length..], progress, ct);
        else if (loaderString.StartsWith("neoforge-", StringComparison.OrdinalIgnoreCase))
            installedLoader = await ModpackInstaller.EnsureNeoForgeAsync(mc, loaderString["neoforge-".Length..], progress, ct);
        else if (loaderString.StartsWith("quilt-", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Quilt 整合包还没法一键装，先自己配好 Quilt 再装吧。");
        else
            throw new InvalidOperationException("整合包没写用哪个加载器，或者写了个我们不认识的：" + loaderString);

        var id = ModpackInstaller.UniqueInstanceId(name);
        var gameDir = ModpackInstaller.CreateVersion(LauncherApp.I.MinecraftDir, id, installedLoader, mc, name);
        await ModpackInstaller.SaveIconAsync(project.IconUrl, gameDir, ct);
        var packFiles = new List<PackFile>();
        if (manifest["files"] is JsonArray files)
        {
            foreach (var node in files.OfType<JsonObject>())
            {
                var projectId = node["projectID"]?.GetValue<int>().ToString() ?? "";
                var fileId = node["fileID"]?.GetValue<int>().ToString() ?? "";
                if (string.IsNullOrEmpty(projectId) || string.IsNullOrEmpty(fileId)) continue;
                try
                {
                    var cfFile = await GetFileAsync(projectId, fileId, ct);
                    if (cfFile is null) continue;
                    packFiles.Add(new PackFile
                    {
                        Path = "mods/" + cfFile.FileName,
                        Url = cfFile.Url,
                        Sha1 = cfFile.Sha1,
                        Size = cfFile.Size
                    });
                }
                catch (Exception ex) { Log.Warn("CurseForge 整合包文件解析失败：" + projectId + "/" + fileId + " " + ex.Message); }
            }
        }
        var downloaded = await ModpackInstaller.DownloadFilesAsync(packFiles, gameDir, progress, ct);
        var overridesFolder = manifest["overrides"]?.GetValue<string>() ?? "overrides";
        var overrides = ModpackInstaller.ExtractOverrides(zip, gameDir, overridesFolder);
        progress?.Report(new DownloadProgress { Stage = "整合包装好了", Current = 1, Total = 1, Detail = name });
        return new ResourceInstallResult { Id = id, Name = name, Path = gameDir, Files = downloaded + overrides };
    }

    public async Task<ResourceInstallResult> InstallLocalModpackAsync(string archive, string? fallbackName,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        if (!HasKey)
            throw new InvalidOperationException("装 CurseForge 整合包得先在设置里填 CurseForge API Key。\n" +
                                                "也可以去资源页找个 Modrinth 整合包，或者自己解压后手动丢进实例。");
        await using var stream = File.OpenRead(archive);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var manifestEntry = zip.GetEntry("manifest.json")
                            ?? throw new InvalidOperationException("这不像个 CurseForge 整合包，里面没有 manifest.json。");
        string manifestText;
        using (var reader = new StreamReader(manifestEntry.Open()))
            manifestText = await reader.ReadToEndAsync(ct);
        var manifest = JsonNode.Parse(manifestText) as JsonObject ?? throw new InvalidOperationException("整合包 manifest 没看懂，文件可能坏了。");
        var mc = manifest["minecraft"]?["version"]?.GetValue<string>()
                 ?? throw new InvalidOperationException("整合包没写自己要哪个 Minecraft 版本。");
        var name = manifest["name"]?.GetValue<string>() ?? fallbackName ?? Path.GetFileNameWithoutExtension(archive);
        var loaderId = manifest["minecraft"]?["modLoaders"] as JsonArray;
        var primaryLoader = loaderId?.OfType<JsonObject>().FirstOrDefault(x => x["primary"]?.GetValue<bool>() == true)
                            ?? loaderId?.OfType<JsonObject>().FirstOrDefault();
        var loaderString = primaryLoader?["id"]?.GetValue<string>() ?? "";
        string installedLoader;
        if (loaderString.StartsWith("forge-", StringComparison.OrdinalIgnoreCase))
            installedLoader = await ModpackInstaller.EnsureForgeAsync(mc, loaderString["forge-".Length..], progress, ct);
        else if (loaderString.StartsWith("fabric-", StringComparison.OrdinalIgnoreCase))
            installedLoader = await ModpackInstaller.EnsureFabricLoaderAsync(mc, loaderString["fabric-".Length..], progress, ct);
        else if (loaderString.StartsWith("neoforge-", StringComparison.OrdinalIgnoreCase))
            installedLoader = await ModpackInstaller.EnsureNeoForgeAsync(mc, loaderString["neoforge-".Length..], progress, ct);
        else if (loaderString.StartsWith("quilt-", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Quilt 整合包还没法一键装，先自己配好 Quilt 再装吧。");
        else
            throw new InvalidOperationException("整合包没写用哪个加载器，或者写了个我们不认识的：" + loaderString);

        var id = ModpackInstaller.UniqueInstanceId(name);
        var gameDir = ModpackInstaller.CreateVersion(LauncherApp.I.MinecraftDir, id, installedLoader, mc, name);
        var packFiles = new List<PackFile>();
        if (manifest["files"] is JsonArray files)
        {
            foreach (var node in files.OfType<JsonObject>())
            {
                var projectId = node["projectID"]?.GetValue<int>().ToString() ?? "";
                var fileId = node["fileID"]?.GetValue<int>().ToString() ?? "";
                if (string.IsNullOrEmpty(projectId) || string.IsNullOrEmpty(fileId)) continue;
                try
                {
                    var cfFile = await GetFileAsync(projectId, fileId, ct);
                    if (cfFile is null) continue;
                    packFiles.Add(new PackFile
                    {
                        Path = "mods/" + cfFile.FileName,
                        Url = cfFile.Url,
                        Sha1 = cfFile.Sha1,
                        Size = cfFile.Size
                    });
                }
                catch (Exception ex) { Log.Warn("CurseForge 整合包文件解析失败：" + projectId + "/" + fileId + " " + ex.Message); }
            }
        }
        var downloaded = await ModpackInstaller.DownloadFilesAsync(packFiles, gameDir, progress, ct);
        var overridesFolder = manifest["overrides"]?.GetValue<string>() ?? "overrides";
        var overrides = ModpackInstaller.ExtractOverrides(zip, gameDir, overridesFolder);
        progress?.Report(new DownloadProgress { Stage = "整合包装好了", Current = 1, Total = 1, Detail = name });
        Log.Info($"本地 CurseForge 整合包安装完成：{name} → {id}，文件 {downloaded}，覆盖 {overrides}");
        return new ResourceInstallResult { Id = id, Name = name, Path = gameDir, Files = downloaded + overrides };
    }

    private async Task<string?> ResolveDownloadUrlAsync(string modId, string fileId, string fileName, string? apiUrl, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(apiUrl)) return apiUrl;
        try
        {
            var root = await GetJsonAsync($"{Base}/mods/{modId}/files/{fileId}/download-url", ct);
            var resolved = root["data"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(resolved)) return resolved;
        }
        catch { }

        if (!int.TryParse(fileId, out var id) || id <= 0 || string.IsNullOrWhiteSpace(fileName)) return null;
        var derived = $"https://edge.forgecdn.net/files/{id / 1000}/{id % 1000}/{Uri.EscapeDataString(fileName)}";
        try
        {
            // CurseForge 对可公开下载的文件会 302 到实际 CDN。不要直接下载，先探测。
            using var request = new HttpRequestMessage(HttpMethod.Head, derived);
            var client = UseMirror && LauncherApp.I.Settings.CurseForgeMirrorBypassProxy
                    ? MirrorClient
                    : HttpService.Client;
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            return (int)response.StatusCode is >= 200 and < 400 ? derived : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// CurseForge 的 gameVersions 把 MC 版本、加载器（Forge / Fabric…）和 Client、Server 环境标记混在一个数组里；
    /// 展示时拆开：MC 版本按新到旧排，加载器单独列，环境标记丢掉。
    /// </summary>
    private static (List<string> Versions, List<string> Loaders) ReadGameTags(JsonArray? tags)
    {
        var versions = new List<string>();
        var loaders = new List<string>();
        foreach (var node in tags ?? new JsonArray())
        {
            var value = node?.GetValue<string>() ?? "";
            if (value.Length == 0 || value is "Client" or "Server") continue;
            if (Regex.IsMatch(value, @"^\d+(?:\.\d+)+x?$"))
            {
                if (!versions.Contains(value)) versions.Add(value);
            }
            else if (!loaders.Contains(value, StringComparer.OrdinalIgnoreCase))
            {
                loaders.Add(value);
            }
        }
        versions.Sort(CompareVersionsDescending);
        return (versions, loaders);
    }

    private static int CompareVersionsDescending(string left, string right)
    {
        if (Version.TryParse(left.TrimEnd('x', 'X'), out var lv) && Version.TryParse(right.TrimEnd('x', 'X'), out var rv))
        {
            var compared = rv.CompareTo(lv);
            if (compared != 0) return compared;
        }
        return string.CompareOrdinal(right, left);
    }

    private static int LoaderType(string? loader) => loader?.ToLowerInvariant() switch
    {
        "forge" => 1,
        "fabric" => 4,
        "quilt" => 5,
        "neoforge" => 6,
        _ => 0
    };
}
