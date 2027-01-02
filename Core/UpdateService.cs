using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Vermilune.Core;

public sealed record UpdateInfo(string Version, string Title, string Url, string Notes,
    string? AssetUrl = null, long AssetSize = 0, string? AssetDigest = null, string? AssetName = null)
{
    public bool CanSelfUpdate => !string.IsNullOrWhiteSpace(AssetUrl) && AssetSize > 0;
}

public static class UpdateService
{
    private const string Repo = "ScarletSnow123/Vermilune-Aurora";

    // 没有本地代理时，GitHub 可能连不上；按顺序尝试直连和几个 GitHub 加速镜像
    private static readonly string[] Mirrors =
    {
        "https://gh-proxy.com/",
        "https://ghfast.top/",
        "https://github.moeyy.xyz/",
        "https://ghproxy.net/"
    };

    private static IEnumerable<string> WithMirrors(string url)
    {
        yield return url;
        foreach (var mirror in Mirrors) yield return mirror + url;
    }

    public static string CurrentVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
            return $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default, string? currentOverride = null)
    {
        var current = ParseVersion(currentOverride ?? CurrentVersion);
        var releaseUrls = WithMirrors($"https://api.github.com/repos/{Repo}/releases/latest").ToArray();
        var release = await FetchJsonAsync(releaseUrls, ct) as JsonObject;
        if (release is not null)
        {
            var tag = release["tag_name"]?.GetValue<string>() ?? "";
            var latest = ParseVersion(tag);
            if (latest is not null && current is not null && latest > current)
            {
                string? assetUrl = null, assetDigest = null, assetName = null;
                long assetSize = 0;
                if (release["assets"] is JsonArray assets)
                {
                    foreach (var node in assets)
                    {
                        if (node is not JsonObject asset) continue;
                        var name = asset["name"]?.GetValue<string>() ?? "";
                        var url = asset["browser_download_url"]?.GetValue<string>() ?? "";
                        if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(url)) continue;
                        var exact = string.Equals(name, "Vermilune_Aurora.exe", StringComparison.OrdinalIgnoreCase);
                        if (assetUrl is not null && !exact) continue;
                        assetName = name;
                        assetUrl = url;
                        assetSize = ReadLong(asset["size"]);
                        assetDigest = asset["digest"]?.GetValue<string>();
                        if (exact) break;
                    }
                }
                return new UpdateInfo(
                    latest.ToString(3),
                    release["name"]?.GetValue<string>() ?? tag,
                    release["html_url"]?.GetValue<string>() ?? $"https://github.com/{Repo}/releases",
                    release["body"]?.GetValue<string>() ?? "",
                    assetUrl, assetSize, assetDigest, assetName);
            }
        }

        // 仓库可能只打了 tag 还没建 Release，退回到 tag 列表。
        var tagUrls = WithMirrors($"https://api.github.com/repos/{Repo}/tags?per_page=1").ToArray();
        if (await FetchJsonAsync(tagUrls, ct) is JsonArray tags && tags.Count > 0 && tags[0] is JsonObject tagNode)
        {
            var tag = tagNode["name"]?.GetValue<string>() ?? "";
            var latest = ParseVersion(tag);
            if (latest is not null && current is not null && latest > current)
                return new UpdateInfo(latest.ToString(3), "Vermilune " + tag,
                    $"https://github.com/{Repo}/releases/tag/{tag}", "");
        }
        return null;
    }

    private static long ReadLong(JsonNode? node)
    {
        if (node is null) return 0;
        try { return node.GetValue<long>(); }
        catch
        {
            try { return node.GetValue<int>(); }
            catch { return 0; }
        }
    }

    /// <summary>下载更新包并校验大小与 SHA-256；返回下载后的本地 exe 路径。</summary>
    public static async Task DownloadUpdateAsync(UpdateInfo info, string targetPath, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (!info.CanSelfUpdate) throw new InvalidOperationException("这个版本没有可下载的更新包。");
        var assetUrl = info.AssetUrl!;
        var urls = WithMirrors(assetUrl).ToList();

        var dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        Exception? last = null;
        foreach (var url in urls)
        {
            var part = targetPath + ".part";
            try
            {
                if (File.Exists(part)) File.Delete(part);
                using var handler = new SocketsHttpHandler
                {
                    AllowAutoRedirect = true,
                    AutomaticDecompression = DecompressionMethods.All,
                    ConnectTimeout = TimeSpan.FromSeconds(12)
                };
                using var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(2) };
                client.DefaultRequestHeaders.UserAgent.ParseAdd("Vermilune/" + CurrentVersion);
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!response.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)response.StatusCode}");
                var total = info.AssetSize > 0 ? info.AssetSize : (response.Content.Headers.ContentLength ?? 0);
                await using var input = await response.Content.ReadAsStreamAsync(ct);
                await using var output = File.Create(part);
                using var sha = SHA256.Create();
                var buffer = new byte[81920];
                long read = 0;
                var lastPct = -1;
                int n;
                while ((n = await input.ReadAsync(buffer, ct)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, n), ct);
                    sha.TransformBlock(buffer, 0, n, null, 0);
                    read += n;
                    if (progress is not null && total > 0)
                    {
                        var pct = (int)Math.Clamp(read * 100 / total, 0, 100);
                        if (pct != lastPct) { lastPct = pct; progress.Report(pct / 100.0); }
                    }
                }
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                await output.FlushAsync(ct);
                await output.DisposeAsync();
                if (info.AssetSize > 0 && read != info.AssetSize)
                    throw new InvalidDataException($"更新包大小不符（{read} / {info.AssetSize} 字节）");
                if (!string.IsNullOrWhiteSpace(info.AssetDigest))
                {
                    var expected = info.AssetDigest!.Trim();
                    if (expected.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) expected = expected[7..];
                    var actual = Convert.ToHexString(sha.Hash ?? Array.Empty<byte>()).ToLowerInvariant();
                    if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("更新包校验失败（SHA-256 不一致）");
                }
                if (File.Exists(targetPath)) File.Delete(targetPath);
                File.Move(part, targetPath);
                progress?.Report(1.0);
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                try { if (File.Exists(part)) File.Delete(part); } catch { }
                throw;
            }
            catch (Exception ex)
            {
                last = ex;
                try { if (File.Exists(part)) File.Delete(part); } catch { }
                Log.Warn("下载更新包失败（" + url + "）：" + ex.Message);
            }
        }
        throw new InvalidOperationException("更新包下载失败：" + (last?.Message ?? "未知错误"), last);
    }

    private static async Task<JsonNode?> FetchJsonAsync(IEnumerable<string> urls, CancellationToken ct)
    {
        foreach (var url in urls)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.UserAgent.ParseAdd("Vermilune/" + CurrentVersion);
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                using var response = await HttpService.Client.SendAsync(request, timeout.Token);
                if (!response.IsSuccessStatusCode) continue;
                var text = await response.Content.ReadAsStringAsync(timeout.Token);
                var node = JsonNode.Parse(text);
                if (node is not null) return node;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            catch (Exception ex) { Log.Warn("检查更新失败（" + url + "）：" + ex.Message); }
        }
        return null;
    }

    private static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var value = text.Trim().TrimStart('v', 'V');
        var dash = value.IndexOf('-');
        if (dash >= 0) value = value[..dash];
        return Version.TryParse(value, out var version) ? version : null;
    }
}
