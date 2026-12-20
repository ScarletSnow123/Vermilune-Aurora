using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace Vermilune.Core;

public static class HttpService
{
    public const string UserAgent = "Vermilune/1.3.13";
    public static readonly HttpClient Client = CreateClient();
    public static string Source { get; set; } = "auto"; // auto | official | bmclapi

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            MaxConnectionsPerServer = 64,
            AllowAutoRedirect = true
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        client.DefaultRequestHeaders.Accept.ParseAdd("*/*");
        return client;
    }

    public static string MapToBmcl(string url)
    {
        if (string.IsNullOrEmpty(url)) return url;
        return url
            .Replace("https://launchermeta.mojang.com", "https://bmclapi2.bangbang93.com", StringComparison.OrdinalIgnoreCase)
            .Replace("https://piston-meta.mojang.com", "https://bmclapi2.bangbang93.com", StringComparison.OrdinalIgnoreCase)
            .Replace("https://piston-data.mojang.com", "https://bmclapi2.bangbang93.com", StringComparison.OrdinalIgnoreCase)
            .Replace("https://launcher.mojang.com", "https://bmclapi2.bangbang93.com", StringComparison.OrdinalIgnoreCase)
            .Replace("https://libraries.minecraft.net", "https://bmclapi2.bangbang93.com/maven", StringComparison.OrdinalIgnoreCase)
            .Replace("https://resources.download.minecraft.net", "https://bmclapi2.bangbang93.com/assets", StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<string> CandidateUrls(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return Array.Empty<string>();
        var bmcl = MapToBmcl(url);
        return Source switch
        {
            "bmclapi" => new[] { bmcl },
            "official" => new[] { url },
            _ => bmcl == url ? new[] { url } : new[] { url, bmcl }
        };
    }

    public static async Task<string> GetStringAsync(string url, CancellationToken ct = default)
    {
        Exception? last = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            foreach (var candidate in CandidateUrls(url))
            {
                try
                {
                    using var response = await Client.GetAsync(candidate, HttpCompletionOption.ResponseHeadersRead, ct);
                    if (!response.IsSuccessStatusCode)
                    {
                        last = new HttpRequestException($"{candidate} 返回了 {(int)response.StatusCode}");
                        continue;
                    }
                    return await response.Content.ReadAsStringAsync(ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    last = ex;
                }
            }
            if (attempt < 2) await Task.Delay(350 * (attempt + 1), ct);
        }
        throw last ?? new HttpRequestException("网络请求挂了：" + url);
    }

    public static async Task<byte[]> GetBytesAsync(string url, CancellationToken ct = default)
    {
        Exception? last = null;
        foreach (var candidate in CandidateUrls(url))
        {
            try
            {
                using var response = await Client.GetAsync(candidate, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!response.IsSuccessStatusCode)
                {
                    last = new HttpRequestException($"{candidate} 返回了 {(int)response.StatusCode}");
                    continue;
                }
                return await response.Content.ReadAsByteArrayAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                last = ex;
            }
        }
        throw last ?? new HttpRequestException("网络请求挂了：" + url);
    }

    public static async Task DownloadFileAsync(string url, string destination, string expectedSha1,
        IProgress<(long Done, long Total)>? progress, CancellationToken ct, int retries = 3)
    {
        await DownloadFileAsync(CandidateUrls(url), destination, expectedSha1, progress, ct, retries);
    }

    public static async Task DownloadFileAsync(IReadOnlyList<string> urls, string destination, string expectedSha1,
        IProgress<(long Done, long Total)>? progress, CancellationToken ct, int retries = 3)
    {
        if (urls.Count == 0) throw new HttpRequestException("一个能用的下载地址都没有。");
        var parent = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        // 同一目标可能被两个下载任务同时请求（例如两条启动检查撞在一起），
        // 用固定 .part 名会互相覆盖，这里每次取唯一临时名；暂停续传时沿用同一个临时文件。
        var temp = destination + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
        Exception? last = null;
        for (var attempt = 0; attempt < retries; attempt++)
        {
            foreach (var url in urls)
            {
                try
                {
                    if (!await TryTransferAsync(url, temp, progress, ct))
                    {
                        last = new HttpRequestException($"{url} 返回了错误状态");
                        continue;
                    }

                    if (!string.IsNullOrEmpty(expectedSha1))
                    {
                        var actual = Sha1OfFile(temp);
                        if (!actual.Equals(expectedSha1, StringComparison.OrdinalIgnoreCase))
                        {
                            last = new InvalidDataException("文件校验没过：" + destination);
                            TryDelete(temp);
                            continue;
                        }
                    }
                    File.Move(temp, destination, true);
                    return;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    last = new TimeoutException("下了半天没动静，超时了。");
                    TryDelete(temp);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    last = ex;
                    TryDelete(temp);
                }
            }
            if (attempt + 1 < retries) await Task.Delay(400 * (attempt + 1), ct);
        }
        throw last ?? new HttpRequestException("没下下来：" + destination);
    }

    /// <summary>
    /// 单地址传输。返回 false 表示 HTTP 状态不是成功。
    /// 暂停时把已收到的内容留在 .part 里，继续后从文件长度处发 Range 请求接着下。
    /// </summary>
    private static async Task<bool> TryTransferAsync(string url, string temp,
        IProgress<(long Done, long Total)>? progress, CancellationToken ct)
    {
        while (true)
        {
            await DownloadGate.WaitIfPausedAsync(ct);

            var offset = File.Exists(temp) ? new FileInfo(temp).Length : 0;
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);

            using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
            idle.CancelAfter(TimeSpan.FromSeconds(45));
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, idle.Token);
            if (!response.IsSuccessStatusCode) return false;

            // 服务器不认 Range，返回的是整份文件：丢掉已下载的部分从头来。
            if (offset > 0 && response.StatusCode != HttpStatusCode.PartialContent) offset = 0;

            var total = response.Content.Headers.ContentRange?.Length
                        ?? (response.Content.Headers.ContentLength is { } length ? length + offset : 0);

            var paused = false;
            await using (var input = await response.Content.ReadAsStreamAsync(idle.Token))
            await using (var output = new FileStream(temp, offset > 0 ? FileMode.Append : FileMode.Create,
                             FileAccess.Write, FileShare.None, 1024 * 128, true))
            {
                var buffer = new byte[1024 * 128];
                long done = offset;
                if (progress is not null && total > 0) progress.Report((done, total));
                while (true)
                {
                    if (DownloadGate.IsPaused) { paused = true; break; }
                    var read = await input.ReadAsync(buffer.AsMemory(), idle.Token);
                    if (read <= 0) break;
                    await output.WriteAsync(buffer.AsMemory(0, read), idle.Token);
                    idle.CancelAfter(TimeSpan.FromSeconds(45));
                    done += read;
                    if (progress is not null && total > 0) progress.Report((done, total));
                }
                await output.FlushAsync(ct);
            }

            if (paused) continue;   // 回到循环开头，按新的断点重新请求
            return true;
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    public static bool VerifySha1(string path, string expected)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var hash = SHA1.HashData(stream);
            return Convert.ToHexString(hash).Equals(expected, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static string Sha1OfFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA1.HashData(stream));
    }
}
