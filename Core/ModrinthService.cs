using System.IO;
using System.IO.Compression;
using System.Text.Json.Nodes;

namespace Vermilune.Core;

public sealed class ModrinthService
{
    private const string Base = "https://api.modrinth.com/v2";

    private static readonly string[] KnownLoaders = { "fabric", "forge", "neoforge", "quilt", "liteloader", "rift" };

    private static List<string> ReadLoaders(JsonObject project)
    {
        var result = new List<string>();
        if (project["categories"] is not JsonArray categories) return result;
        foreach (var node in categories)
        {
            var value = node?.GetValue<string>() ?? "";
            if (!KnownLoaders.Contains(value, StringComparer.OrdinalIgnoreCase)) continue;
            if (!result.Contains(value, StringComparer.OrdinalIgnoreCase)) result.Add(value);
        }
        return result;
    }

    public async Task<List<ResourceProject>> SearchAsync(ResourceType type, string query, string? mcVersion,
        string? loader, int offset, CancellationToken ct)
    {
        var facets = new List<string> { $"[\"project_type:{TypeName(type)}\"]" };
        if (!string.IsNullOrWhiteSpace(mcVersion)) facets.Add($"[\"versions:{mcVersion}\"]");
        if (!string.IsNullOrWhiteSpace(loader) && type is ResourceType.Mod or ResourceType.Modpack)
            facets.Add($"[\"categories:{loader}\"]");
        var url = $"{Base}/search?limit=20&offset={Math.Max(0, offset)}&index=relevance" +
                  $"&query={Uri.EscapeDataString(query ?? "")}" +
                  $"&facets={Uri.EscapeDataString("[" + string.Join(",", facets) + "]")}";
        var json = await HttpService.GetStringAsync(url, ct);
        var root = JsonNode.Parse(json) as JsonObject;
        var result = new List<ResourceProject>();
        if (root?["hits"] is JsonArray hits)
        {
            foreach (var node in hits)
            {
                if (node is not JsonObject o) continue;
                var id = o["project_id"]?.GetValue<string>() ?? o["slug"]?.GetValue<string>() ?? "";
                if (string.IsNullOrEmpty(id)) continue;
                result.Add(new ResourceProject
                {
                    Source = ResourceSource.Modrinth,
                    Id = id,
                    Slug = o["slug"]?.GetValue<string>() ?? id,
                    Title = o["title"]?.GetValue<string>() ?? id,
                    Summary = o["description"]?.GetValue<string>() ?? "",
                    Author = o["author"]?.GetValue<string>() ?? "",
                    IconUrl = o["icon_url"]?.GetValue<string>() ?? "",
                    Downloads = o["downloads"]?.GetValue<long>() ?? 0,
                    Type = type,
                    WebsiteUrl = "https://modrinth.com/" + TypeName(type) + "/" + (o["slug"]?.GetValue<string>() ?? id),
                    Loaders = ReadLoaders(o)
                });
            }
        }
        return result;
    }

    public async Task<List<ResourceFileInfo>> GetFilesAsync(ResourceProject project, string? mcVersion,
        string? loader, CancellationToken ct)
    {
        var query = new List<string>();
        if (!string.IsNullOrWhiteSpace(mcVersion)) query.Add("game_versions=" + Uri.EscapeDataString("[\"" + mcVersion + "\"]"));
        if (!string.IsNullOrWhiteSpace(loader) && project.Type is ResourceType.Mod or ResourceType.Modpack)
            query.Add("loaders=" + Uri.EscapeDataString("[\"" + loader + "\"]"));
        var url = $"{Base}/project/{Uri.EscapeDataString(project.Id)}/version" + (query.Count > 0 ? "?" + string.Join("&", query) : "");
        var json = await HttpService.GetStringAsync(url, ct);
        var arr = JsonNode.Parse(json) as JsonArray ?? new JsonArray();
        var list = new List<ResourceFileInfo>();
        foreach (var node in arr)
        {
            if (node is not JsonObject o) continue;
            var files = o["files"] as JsonArray ?? new JsonArray();
            JsonObject? primary = null;
            foreach (var f in files.OfType<JsonObject>())
            {
                if (f["primary"]?.GetValue<bool>() == true) { primary = f; break; }
            }
            primary ??= files.OfType<JsonObject>().FirstOrDefault();
            if (primary is null) continue;
            var deps = new List<ResourceDependency>();
            if (o["dependencies"] is JsonArray da)
            {
                foreach (var d in da.OfType<JsonObject>())
                    deps.Add(new ResourceDependency
                    {
                        ProjectId = d["project_id"]?.GetValue<string>() ?? "",
                        VersionId = d["version_id"]?.GetValue<string>() ?? "",
                        Kind = d["dependency_type"]?.GetValue<string>() ?? ""
                    });
            }
            list.Add(new ResourceFileInfo
            {
                Id = o["id"]?.GetValue<string>() ?? "",
                ProjectId = o["project_id"]?.GetValue<string>() ?? project.Id,
                Name = o["name"]?.GetValue<string>() ?? "",
                VersionNumber = o["version_number"]?.GetValue<string>() ?? "",
                FileName = primary["filename"]?.GetValue<string>() ?? "",
                Url = primary["url"]?.GetValue<string>() ?? "",
                Sha1 = primary["hashes"]?["sha1"]?.GetValue<string>() ?? "",
                Size = primary["size"]?.GetValue<long>() ?? 0,
                Published = DateTime.TryParse(o["date_published"]?.GetValue<string>(), out var dt) ? dt : DateTime.MinValue,
                GameVersions = (o["game_versions"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0).ToList() ?? new(),
                Loaders = (o["loaders"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0).ToList() ?? new(),
                Dependencies = deps
            });
        }
        return list.OrderByDescending(x => x.Published).ToList();
    }

    public async Task<string?> InstallFabricApiAsync(string mcVersion, string gameDir,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        try
        {
            var folder = Path.Combine(gameDir, "mods");
            Directory.CreateDirectory(folder);
            var existing = Directory.EnumerateFiles(folder, "fabric-api*.jar").FirstOrDefault();
            if (existing is not null) return Path.GetFileName(existing);

            progress?.Report(new DownloadProgress { Stage = "挑个 Fabric API", Detail = mcVersion });
            var project = new ResourceProject
            {
                Source = ResourceSource.Modrinth,
                Id = "fabric-api",
                Slug = "fabric-api",
                Title = "Fabric API",
                Type = ResourceType.Mod
            };
            var files = await GetFilesAsync(project, mcVersion, "fabric", ct);
            var file = files.FirstOrDefault(f => f.GameVersions.Contains(mcVersion) && f.Loaders.Contains("fabric"))
                       ?? files.FirstOrDefault();
            if (file is null || string.IsNullOrWhiteSpace(file.Url))
            {
                Log.Warn("没有找到与 Minecraft " + mcVersion + " 匹配的 Fabric API。");
                return null;
            }
            var target = Path.Combine(folder, Path.GetFileName(file.FileName));
            progress?.Report(new DownloadProgress { Stage = "把 Fabric API 下下来", Detail = file.FileName });
            await HttpService.DownloadFileAsync(file.Url, target, file.Sha1, null, ct);
            return Path.GetFileName(target);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn("Fabric API 自动安装失败：" + ex.Message);
            return null;
        }
    }

    private async Task<ResourceFileInfo?> GetFileByIdAsync(string versionId, CancellationToken ct)
    {
        try
        {
            var json = await HttpService.GetStringAsync($"{Base}/version/{Uri.EscapeDataString(versionId)}", ct);
            var o = JsonNode.Parse(json) as JsonObject;
            if (o is null) return null;
            var projectId = o["project_id"]?.GetValue<string>() ?? "";
            var files = o["files"] as JsonArray ?? new JsonArray();
            var primary = files.OfType<JsonObject>().FirstOrDefault(f => f["primary"]?.GetValue<bool>() == true)
                          ?? files.OfType<JsonObject>().FirstOrDefault();
            if (primary is null) return null;
            var deps = new List<ResourceDependency>();
            if (o["dependencies"] is JsonArray da)
            {
                foreach (var d in da.OfType<JsonObject>())
                    deps.Add(new ResourceDependency
                    {
                        ProjectId = d["project_id"]?.GetValue<string>() ?? "",
                        VersionId = d["version_id"]?.GetValue<string>() ?? "",
                        Kind = d["dependency_type"]?.GetValue<string>() ?? ""
                    });
            }
            return new ResourceFileInfo
            {
                Id = versionId,
                ProjectId = projectId,
                Name = o["name"]?.GetValue<string>() ?? "",
                VersionNumber = o["version_number"]?.GetValue<string>() ?? "",
                FileName = primary["filename"]?.GetValue<string>() ?? "",
                Url = primary["url"]?.GetValue<string>() ?? "",
                Sha1 = primary["hashes"]?["sha1"]?.GetValue<string>() ?? "",
                Size = primary["size"]?.GetValue<long>() ?? 0,
                GameVersions = (o["game_versions"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0).ToList() ?? new(),
                Loaders = (o["loaders"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0).ToList() ?? new(),
                Dependencies = deps
            };
        }
        catch { return null; }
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

        await DownloadModJarAsync(file, folder, progress, installed, ct, "把 Mod 下下来");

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
                await DownloadModJarAsync(dep.File, folder, progress, installed, ct, "把前置下下来");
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

    private static async Task DownloadModJarAsync(ResourceFileInfo file, string folder,
        IProgress<DownloadProgress>? progress, List<string> installed, CancellationToken ct, string stage)
    {
        if (string.IsNullOrWhiteSpace(file.Url))
            throw new InvalidOperationException("这个文件没给下载地址：" + file.FileName);
        var targetPath = Path.Combine(folder, Path.GetFileName(file.FileName));
        var exists = File.Exists(targetPath) && (file.Size <= 0 || new FileInfo(targetPath).Length == file.Size);
        if (!exists)
        {
            progress?.Report(new DownloadProgress { Stage = stage, Detail = file.FileName });
            await HttpService.DownloadFileAsync(file.Url, targetPath, file.Sha1, null, ct);
        }
        if (!installed.Contains(file.FileName, StringComparer.OrdinalIgnoreCase)) installed.Add(file.FileName);
    }

    private static readonly Dictionary<string, (ResourceProject Project, DateTime Time)> ProjectCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object ProjectCacheLock = new();

    private static ResourceType ProjectType(string? type) => (type ?? "").Trim().ToLowerInvariant() switch
    {
        "modpack" => ResourceType.Modpack,
        "resourcepack" => ResourceType.ResourcePack,
        "shader" => ResourceType.Shader,
        _ => ResourceType.Mod
    };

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
            var json = await HttpService.GetStringAsync($"{Base}/project/{Uri.EscapeDataString(id)}", ct);
            if (JsonNode.Parse(json) is not JsonObject o) return null;
            var type = ProjectType(o["project_type"]?.GetValue<string>());
            var slug = o["slug"]?.GetValue<string>() ?? id;
            var project = new ResourceProject
            {
                Source = ResourceSource.Modrinth,
                Id = o["id"]?.GetValue<string>() ?? id,
                Slug = slug,
                Title = o["title"]?.GetValue<string>() ?? id,
                Summary = o["description"]?.GetValue<string>() ?? "",
                IconUrl = o["icon_url"]?.GetValue<string>() ?? "",
                Type = type,
                WebsiteUrl = $"https://modrinth.com/{TypeName(type)}/{slug}",
                Loaders = ReadLoaders(o)
            };
            lock (ProjectCacheLock) ProjectCache[id] = (project, DateTime.UtcNow);
            return project;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn("读取 Modrinth 项目信息失败：" + id + " " + ex.Message);
            return null;
        }
    }

    private static string NormalizeDepKind(string? kind) => (kind ?? "").Trim().ToLowerInvariant() switch
    {
        "required" => "required",
        "optional" => "optional",
        "incompatible" => "incompatible",
        "embedded" => "embedded",
        _ => "optional"
    };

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
        return LoaderMatches(file.Loaders, ResourceText.LoaderTag(target.Loader));
    }

    private async Task<(ResourceFileInfo? File, bool Fits, List<ResourceFileInfo> Candidates, bool Truncated)> PickDependencyFileAsync(
        string projectId, ResourceFileInfo? pinned, string? overrideFileId, VersionInfo? target, CancellationToken ct)
    {
        var dummy = new ResourceProject { Id = projectId, Type = ResourceType.Mod, Source = ResourceSource.Modrinth };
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

        // 用户手动选过的版本优先
        if (!string.IsNullOrEmpty(overrideFileId))
        {
            chosen = pool.FirstOrDefault(f => string.Equals(f.Id, overrideFileId, StringComparison.OrdinalIgnoreCase));
            if (chosen is null)
            {
                var fetched = await GetFileByIdAsync(overrideFileId, ct);
                if (fetched is not null && (target is null || FileFitsTarget(fetched, target)))
                {
                    chosen = fetched;
                    pool = new List<ResourceFileInfo> { fetched }
                        .Concat(pool.Where(f => !string.Equals(f.Id, fetched.Id, StringComparison.OrdinalIgnoreCase)))
                        .ToList();
                }
            }
        }

        // 作者钉的版本，能用就用
        if (chosen is null && pinned is not null && (target is null || FileFitsTarget(pinned, target)))
        {
            chosen = pool.FirstOrDefault(f => string.Equals(f.Id, pinned.Id, StringComparison.OrdinalIgnoreCase)) ?? pinned;
            if (!pool.Any(f => string.Equals(f.Id, chosen.Id, StringComparison.OrdinalIgnoreCase))) pool.Insert(0, chosen);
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
    /// <summary>
    /// 解析一个文件的前置：必要前置会递归展开，可选/不兼容/内置只列出来；
    /// 版本按目标实例的 MC 和加载器挑，挑不到才退回最新版并标记 FitsTarget=false。
    /// </summary>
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
                ResourceFileInfo? pinned = null;
                if (!string.IsNullOrEmpty(dep.VersionId))
                {
                    pinned = await GetFileByIdAsync(dep.VersionId, ct);
                    if (string.IsNullOrEmpty(pid) && pinned is not null) pid = pinned.ProjectId;
                }
                if (string.IsNullOrEmpty(pid)) continue;
                if (kind is "required" or "optional")
                {
                    if (!seen.Add(pid)) continue;
                }
                else
                {
                    if (!seenOthers.Add(pid)) continue;
                }

                var info = await GetProjectInfoAsync(pid, ct);
                if (info is null)
                    info = new ResourceProject { Source = ResourceSource.Modrinth, Id = pid, Title = "前置项目 " + pid, Type = ResourceType.Mod };
                else
                {
                    try
                    {
                        var cn = ChineseNames.Find(info.Title, info.Slug);
                        if (!string.IsNullOrWhiteSpace(cn)) info.ChineseTitle = cn!;
                    }
                    catch { }
                }

                ResourceFileInfo? chosen = null;
                var fits = true;
                var candidates = new List<ResourceFileInfo>();
                var truncated = false;
                if (kind is "required" or "optional")
                {
                    string? overrideId = null;
                    overrides?.TryGetValue(pid, out overrideId);
                    var picked = await PickDependencyFileAsync(pid, pinned, overrideId, target, ct);
                    chosen = picked.File;
                    fits = picked.Fits;
                    candidates = picked.Candidates;
                    truncated = picked.Truncated;
                }

                var entry = new ResolvedDependency
                {
                    ProjectId = pid,
                    VersionId = dep.VersionId,
                    Kind = kind,
                    Source = ResourceSource.Modrinth,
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
        var kindName = type == ResourceType.Shader ? "光影" : "资源包";
        progress?.Report(new DownloadProgress { Stage = $"把{kindName}下下来", Detail = file.FileName });
        await HttpService.DownloadFileAsync(file.Url, targetPath, file.Sha1,
            new Progress<(long Done, long Total)>(p => progress?.Report(new DownloadProgress
            {
                Stage = $"把{kindName}下下来", Current = p.Done, Total = p.Total, Detail = file.FileName
            })), ct);
        return new ResourceInstallResult { Id = target.Id, Name = file.FileName, Path = targetPath, Files = 1 };
    }

    private async Task InstallFileRecursiveAsync(ResourceFileInfo file, string folder, HashSet<string> seenProjects,
        IProgress<DownloadProgress>? progress, CancellationToken ct, List<string> installed, int depth = 0)
    {
        if (depth > 5 || string.IsNullOrWhiteSpace(file.Url)) return;
        var targetPath = Path.Combine(folder, Path.GetFileName(file.FileName));
        if (!File.Exists(targetPath))
        {
            progress?.Report(new DownloadProgress { Stage = "把 Mod 下下来", Detail = file.FileName });
            await HttpService.DownloadFileAsync(file.Url, targetPath, file.Sha1, null, ct);
        }
        installed.Add(file.FileName);

        foreach (var dep in file.Dependencies.Where(d => d.Kind == "required"))
        {
            string projectKey = string.IsNullOrEmpty(dep.ProjectId) ? dep.VersionId : dep.ProjectId;
            if (string.IsNullOrEmpty(projectKey) || !seenProjects.Add(projectKey)) continue;
            ResourceFileInfo? depFile = null;
            if (!string.IsNullOrEmpty(dep.VersionId))
                depFile = await GetFileByIdAsync(dep.VersionId, ct);
            if (depFile is null && !string.IsNullOrEmpty(dep.ProjectId))
            {
                var dummy = new ResourceProject { Id = dep.ProjectId, Type = ResourceType.Mod };
                var versions = await GetFilesAsync(dummy, null, null, ct);
                depFile = versions.FirstOrDefault();
            }
            if (depFile is not null)
                await InstallFileRecursiveAsync(depFile, folder, seenProjects, progress, ct, installed, depth + 1);
        }
    }

    public async Task<ResourceInstallResult> InstallModpackAsync(ResourceProject project, ResourceFileInfo file,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var dir = Path.Combine(AppPaths.CacheDir, "modpacks");
        Directory.CreateDirectory(dir);
        var archive = Path.Combine(dir, AppPaths.SafeKey(project.Slug + "-" + file.FileName));
        if (!File.Exists(archive) || new FileInfo(archive).Length < 1024)
        {
            progress?.Report(new DownloadProgress { Stage = "把整合包下下来", Detail = file.FileName });
            await HttpService.DownloadFileAsync(file.Url, archive, file.Sha1, null, ct);
        }

        using var zip = ZipFile.OpenRead(archive);
        var indexEntry = zip.GetEntry("modrinth.index.json")
                         ?? throw new InvalidOperationException("这不像个 Modrinth 整合包，里面没有 modrinth.index.json。");
        string indexText;
        using (var reader = new StreamReader(indexEntry.Open()))
            indexText = await reader.ReadToEndAsync(ct);
        var index = JsonNode.Parse(indexText) as JsonObject ?? throw new InvalidOperationException("整合包索引没看懂，文件可能坏了。");
        var name = index["name"]?.GetValue<string>() ?? project.Title;
        var mcVersion = index["dependencies"]?["minecraft"]?.GetValue<string>()
                        ?? throw new InvalidOperationException("整合包没写自己要哪个 Minecraft 版本。");
        var deps = index["dependencies"] as JsonObject ?? new JsonObject();
        var fabric = deps["fabric-loader"]?.GetValue<string>();
        var forge = deps["forge"]?.GetValue<string>();
        var quilt = deps["quilt-loader"]?.GetValue<string>();
        var neo = deps["neoforge"]?.GetValue<string>();

        progress?.Report(new DownloadProgress { Stage = "先把加载器备好", Detail = mcVersion });
        string loaderId;
        if (!string.IsNullOrEmpty(fabric))
            loaderId = await ModpackInstaller.EnsureFabricLoaderAsync(mcVersion, fabric, progress, ct);
        else if (!string.IsNullOrEmpty(forge))
            loaderId = await ModpackInstaller.EnsureForgeAsync(mcVersion, forge, progress, ct);
        else if (!string.IsNullOrEmpty(neo))
            loaderId = await ModpackInstaller.EnsureNeoForgeAsync(mcVersion, neo, progress, ct);
        else if (!string.IsNullOrEmpty(quilt))
            throw new InvalidOperationException("Quilt 整合包还没法一键装，先自己配好 Quilt 再装吧。");
        else
            throw new InvalidOperationException("整合包没写用哪个加载器，没法往下装。");

        var id = ModpackInstaller.UniqueInstanceId(name);
        var gameDir = ModpackInstaller.CreateVersion(LauncherApp.I.MinecraftDir, id, loaderId, mcVersion, name);
        await ModpackInstaller.SaveIconAsync(project.IconUrl, gameDir, ct);
        progress?.Report(new DownloadProgress { Stage = "建个新实例", Detail = id });

        var packFiles = new List<PackFile>();
        if (index["files"] is JsonArray files)
        {
            foreach (var node in files.OfType<JsonObject>())
            {
                var env = node["env"] as JsonObject;
                var client = env?["client"]?.GetValue<string>() ?? "required";
                var downloads = node["downloads"] as JsonArray;
                var url = downloads?.FirstOrDefault()?.GetValue<string>() ?? "";
                if (string.IsNullOrEmpty(url)) continue;
                packFiles.Add(new PackFile
                {
                    Path = node["path"]?.GetValue<string>() ?? "",
                    Url = url,
                    Sha1 = node["hashes"]?["sha1"]?.GetValue<string>() ?? "",
                    Size = node["fileSize"]?.GetValue<long>() ?? 0,
                    ClientSupported = client != "unsupported"
                });
            }
        }
        var count = await ModpackInstaller.DownloadFilesAsync(packFiles, gameDir, progress, ct);
        var overrides = ModpackInstaller.ExtractOverrides(zip, gameDir, "overrides", "client-overrides");
        progress?.Report(new DownloadProgress { Stage = "整合包装好了", Current = 1, Total = 1, Detail = name });
        Log.Info($"Modrinth 整合包安装完成：{name} → {id}，文件 {count}，覆盖 {overrides}");
        return new ResourceInstallResult { Id = id, Name = name, Path = gameDir, Files = count + overrides };
    }

    public async Task<ResourceInstallResult> InstallLocalModpackAsync(string archive, string? fallbackName,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        await using var stream = File.OpenRead(archive);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var indexEntry = zip.GetEntry("modrinth.index.json")
                         ?? throw new InvalidOperationException("这不像个 Modrinth 整合包，里面没有 modrinth.index.json。");
        string indexText;
        using (var reader = new StreamReader(indexEntry.Open()))
            indexText = await reader.ReadToEndAsync(ct);
        var index = JsonNode.Parse(indexText) as JsonObject ?? throw new InvalidOperationException("整合包索引没看懂，文件可能坏了。");
        var name = index["name"]?.GetValue<string>() ?? fallbackName ?? Path.GetFileNameWithoutExtension(archive);
        var mcVersion = index["dependencies"]?["minecraft"]?.GetValue<string>()
                        ?? throw new InvalidOperationException("整合包没写自己要哪个 Minecraft 版本。");
        var deps = index["dependencies"] as JsonObject ?? new JsonObject();
        var fabric = deps["fabric-loader"]?.GetValue<string>();
        var forge = deps["forge"]?.GetValue<string>();
        var neo = deps["neoforge"]?.GetValue<string>();
        var quilt = deps["quilt-loader"]?.GetValue<string>();

        progress?.Report(new DownloadProgress { Stage = "先把加载器备好", Detail = mcVersion });
        string loaderId;
        if (!string.IsNullOrEmpty(fabric))
            loaderId = await ModpackInstaller.EnsureFabricLoaderAsync(mcVersion, fabric, progress, ct);
        else if (!string.IsNullOrEmpty(forge))
            loaderId = await ModpackInstaller.EnsureForgeAsync(mcVersion, forge, progress, ct);
        else if (!string.IsNullOrEmpty(neo))
            loaderId = await ModpackInstaller.EnsureNeoForgeAsync(mcVersion, neo, progress, ct);
        else if (!string.IsNullOrEmpty(quilt))
            throw new InvalidOperationException("Quilt 整合包还没法一键装，先自己配好 Quilt 再装吧。");
        else
            throw new InvalidOperationException("整合包没写用哪个加载器，没法往下装。");

        var id = ModpackInstaller.UniqueInstanceId(name);
        var gameDir = ModpackInstaller.CreateVersion(LauncherApp.I.MinecraftDir, id, loaderId, mcVersion, name);
        progress?.Report(new DownloadProgress { Stage = "建个新实例", Detail = id });

        var packFiles = new List<PackFile>();
        if (index["files"] is JsonArray files)
        {
            foreach (var node in files.OfType<JsonObject>())
            {
                var env = node["env"] as JsonObject;
                var client = env?["client"]?.GetValue<string>() ?? "required";
                var downloads = node["downloads"] as JsonArray;
                var url = downloads?.FirstOrDefault()?.GetValue<string>() ?? "";
                if (string.IsNullOrEmpty(url)) continue;
                packFiles.Add(new PackFile
                {
                    Path = node["path"]?.GetValue<string>() ?? "",
                    Url = url,
                    Sha1 = node["hashes"]?["sha1"]?.GetValue<string>() ?? "",
                    Size = node["fileSize"]?.GetValue<long>() ?? 0,
                    ClientSupported = client != "unsupported"
                });
            }
        }
        var count = await ModpackInstaller.DownloadFilesAsync(packFiles, gameDir, progress, ct);
        var overrides = ModpackInstaller.ExtractOverrides(zip, gameDir, "overrides", "client-overrides");
        progress?.Report(new DownloadProgress { Stage = "整合包装好了", Current = 1, Total = 1, Detail = name });
        Log.Info($"本地 Modrinth 整合包安装完成：{name} → {id}，文件 {count}，覆盖 {overrides}");
        return new ResourceInstallResult { Id = id, Name = name, Path = gameDir, Files = count + overrides };
    }

    private static string TypeName(ResourceType type) => type switch
    {
        ResourceType.Modpack => "modpack",
        ResourceType.ResourcePack => "resourcepack",
        ResourceType.Shader => "shader",
        _ => "mod"
    };
}
