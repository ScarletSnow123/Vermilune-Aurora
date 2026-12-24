using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace Vermilune.Core;

/// <summary>MC 百科搜索结果条目（供下载页社区资源展示）。</summary>
public sealed class McmodResult
{
    public string Title { get; init; } = "";
    public string Url { get; init; } = "";
    public string Meta { get; init; } = "";
    public string Summary { get; init; } = "";
    public string KindText { get; init; } = "";
}

/// <summary>
/// 把 Mod 名解析成 MC 百科的 class 详情页，并为社区搜索提供 MC 百科结果。
/// MC 百科没有公开 API，这里只读解析搜索页 HTML；系统兼顾搜索页里的模组/整合包/教程条目，
/// 并对前 3 条模组/整合包补抓一次详情页，尽量带上分类、MC 版本和加载器（UI 最多展示 3 条）。
/// 所有请求带全局限流（约 1 秒一次）、单次 8 秒超时与 10 分钟内存缓存；
/// 解析失败、非 200、超时、空结果都只记日志并返回空列表，不向 UI 抛异常。
/// </summary>
public static class McmodService
{
    private const string SiteBase = "https://www.mcmod.cn";
    private const string SearchBase = "https://search.mcmod.cn/s?key=";
    private const int MaxResults = 6;
    private const int EnrichTopCount = 3; // 只补全前 3 条（UI 最多展示 3 条），其余保留搜索页 Meta，控制首查耗时。
    private const int MaxSummaryChars = 160;

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan MinRequestInterval = TimeSpan.FromSeconds(1);
    // 从发起到返回的总预算：1 次搜索 + 前 3 条详情（约 1 秒/次限流）正常 4~5 秒内完成；慢网时到点即降级返回。
    private static readonly TimeSpan SearchBudget = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);
    // 用 Aurora 实际版本号（Assembly 版本 1.1.1），不再沿用 Legacy 的 HttpService.UserAgent（1.3.13）。
    private static readonly string McmodUserAgent =
        "Vermilune Aurora/" + UpdateService.CurrentVersion + " (mcmod.cn read-only search)";

    // 原有的 class 详情页地址缓存（key: 标题）。
    private static readonly ConcurrentDictionary<string, string> Cache = new(StringComparer.OrdinalIgnoreCase);
    // 搜索结果缓存（key: kind + 查询词），10 分钟过期。
    private static readonly ConcurrentDictionary<string, CachedSearch> SearchCache = new(StringComparer.OrdinalIgnoreCase);

    // 全局限流：任何两个请求的开始时间至少间隔 1 秒（时间戳 + 锁，避免 SemaphoreSlim 排队时把等待算进单次请求超时）。
    private static readonly object RateLock = new();
    private static long _nextRequestAtMs;

    // 搜索页里的主分类（class="c_N"），用于搜索页直接给出「分类」Meta。
    private static readonly IReadOnlyDictionary<int, string> ModCategoryNames = new Dictionary<int, string>
    {
        [1] = "科技", [2] = "魔法", [3] = "冒险", [4] = "农业", [5] = "装饰",
        [6] = "安全", [7] = "LIBMOD", [8] = "资源", [9] = "世界", [10] = "群系",
        [11] = "生物", [12] = "能源", [13] = "存储", [14] = "物流", [15] = "道具",
        [16] = "红石", [17] = "食物", [18] = "模型", [19] = "指南", [20] = "破坏",
        [21] = "魔改", [22] = "Meme", [23] = "实用", [24] = "辅助", [25] = "中式",
        [26] = "日式", [27] = "西式", [28] = "恐怖", [29] = "建材", [30] = "生存",
        [31] = "指令", [32] = "优化", [33] = "国创", [34] = "关卡", [35] = "结构"
    };

    private static readonly Regex ResultItemRegex = new(@"<div\s+class=[""']result-item[""'][^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HeadOpenRegex = new(@"<div\b[^>]*\bclass\s*=\s*[""'][^""']*\bhead\b[^""']*[""'][^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex BodyOpenRegex = new(@"<div\b[^>]*\bclass\s*=\s*[""'][^""']*\bbody\b[^""']*[""'][^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex FootOpenRegex = new(@"<div\b[^>]*\bclass\s*=\s*[""'][^""']*\bfoot\b[^""']*[""'][^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // 只认 class / modpack / post 详情页；资料、物品、作者、用户等链接直接忽略。
    private static readonly Regex DetailLinkRegex = new(
        @"href\s*=\s*[""'](?:(?:https?:)?//(?:www\.)?mcmod\.cn)?/(class|modpack|post)/(\d+)\.html[""']",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CategoryMarkerRegex = new(@"class\s*=\s*[""'][^""']*\bc_(\d+)\b[^""']*[""']",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ScriptStyleRegex = new(@"<(script|style)\b[^>]*>.*?</\1>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    // 块级标签替换为空格，避免相邻段落/表格单元格粘在一起；行内标签直接删掉，保留「<em>机械</em><em>动力</em>」→「机械动力」。
    private static readonly Regex BlockTagRegex = new(
        @"</?(?:p|div|li|ul|ol|dl|dt|dd|tr|td|th|table|thead|tbody|h[1-6]|section|article|blockquote|pre|br|hr)\b[^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TagRegex = new(@"<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);
    // 百科正文摘要里的 [h1=标题]、[mark:title_menu]、[ban:title_menu] 等标记，只清理这些，保留 [AE2] 这类模组缩写。
    private static readonly Regex SummaryMarkupRegex = new(@"\[(?:h[1-6]|mark|ban)[^\]]*\]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>把 Mod 名解析成 MC 百科的 class 详情页；找不到时退回搜索页地址。</summary>
    public static async Task<string> GetDetailOrSearchAsync(string title, CancellationToken ct = default)
    {
        var key = (title ?? "").Trim();
        if (key.Length == 0) return "https://www.mcmod.cn/";
        if (Cache.TryGetValue(key, out var cached)) return cached;

        var search = "https://search.mcmod.cn/s?key=" + Uri.EscapeDataString(key);
        try
        {
            var html = await FetchHtmlAsync(search, RequestTimeout, ct).ConfigureAwait(false);
            if (html is not null)
            {
                var match = Regex.Match(html, @"https?://www\.mcmod\.cn/class/(\d+)\.html", RegexOptions.IgnoreCase);
                if (match.Success)
                {
                    var url = "https://www.mcmod.cn/class/" + match.Groups[1].Value + ".html";
                    Cache[key] = url;
                    return url;
                }
            }
        }
        catch (Exception ex) { Log.Warn("MC 百科详情解析失败：" + ex.Message); }
        return search;
    }

    /// <summary>
    /// 搜索 MC 百科。kind 支持 "mod" / "modpack" / "resourcepack" / "shader" / "all"；
    /// 百科以模组、整合包为主，资源包/光影直接返回空列表；未知 kind 按 "all" 处理。
    /// 最多返回 6 条（模组 / 整合包 / 教程），按 URL 与标题去重；任何失败都返回空列表。
    /// </summary>
    public static async Task<IReadOnlyList<McmodResult>> SearchAsync(string query, string kind = "all", CancellationToken ct = default)
    {
        var queryKey = NormalizeQuery(query);
        var normalizedKind = NormalizeKind(kind);
        if (queryKey.Length == 0) return Array.Empty<McmodResult>();
        // MC 百科不收录资源包/光影，按约定直接返回空，不发请求也不记警告。
        if (normalizedKind is "resourcepack" or "shader") return Array.Empty<McmodResult>();
        if (ct.IsCancellationRequested) return Array.Empty<McmodResult>();

        var cacheKey = normalizedKind + "\u001f" + queryKey;
        if (SearchCache.TryGetValue(cacheKey, out var cached))
        {
            if (cached.ExpiresAtMs > Environment.TickCount64) return cached.Results;
            SearchCache.TryRemove(cacheKey, out _);
        }

        var clock = Stopwatch.StartNew();
        try
        {
            var searchUrl = BuildSearchUrl(queryKey, normalizedKind);
            var html = await FetchHtmlAsync(searchUrl, RequestTimeout, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return Array.Empty<McmodResult>();
            if (html is null) return Array.Empty<McmodResult>();

            var results = ParseSearchResults(html, normalizedKind);
            if (results.Count == 0)
            {
                if (html.Contains("没有找到", StringComparison.Ordinal))
                {
                    // 站点明确说没有结果：缓存空结果，避免反复打扰站点。
                    StoreCache(cacheKey, Array.Empty<McmodResult>());
                    Log.Warn($"MC 百科搜索无结果：{queryKey}");
                }
                else if (ResultItemRegex.IsMatch(html))
                {
                    // 页面上有结果条目，但没有可用的模组/整合包/教程（或结构变化导致没解析出来）：
                    // 不缓存空结果，避免把一时的解析异常固化 10 分钟。
                    Log.Warn($"MC 百科搜索无可用条目：{queryKey}（{normalizedKind}）");
                }
                else
                {
                    // 连结果容器都没有，多半是页面结构变化或被临时拦截；不缓存，下次还能重试。
                    Log.Warn($"MC 百科搜索解析失败，页面结构可能已变化：{queryKey}");
                }
                return Array.Empty<McmodResult>();
            }

            var remaining = SearchBudget - clock.Elapsed;
            if (remaining > TimeSpan.FromMilliseconds(500))
                await EnrichAsync(results, remaining, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return Array.Empty<McmodResult>();

            // 返回只读集合，避免调用方改动缓存内容。
            var frozen = Array.AsReadOnly(results.ToArray());
            StoreCache(cacheKey, frozen);
            return frozen;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Array.Empty<McmodResult>();
        }
        catch (Exception ex)
        {
            Log.Warn("MC 百科搜索失败：" + ex.Message);
            return Array.Empty<McmodResult>();
        }
    }

    // ── 抓取与限流 ────────────────────────────────────────────────────────────

    /// <summary>等待全局请求槽位，保证任意两次请求的开始时间至少间隔约 1 秒。</summary>
    private static async Task WaitRequestSlotAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        while (true)
        {
            long waitMs;
            lock (RateLock)
            {
                var now = Environment.TickCount64;
                if (now >= _nextRequestAtMs)
                {
                    _nextRequestAtMs = now + (long)MinRequestInterval.TotalMilliseconds;
                    return;
                }
                waitMs = _nextRequestAtMs - now;
            }
            await Task.Delay((int)Math.Min(waitMs + 15, 2000), ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 单次 GET 取 HTML。返回 null 表示失败（非 200、网络异常、超时或调用方取消），
    /// 失败原因已记日志；绝不向外抛异常。
    /// 实测搜索页/详情页响应头均为 text/html; charset=UTF-8，ReadAsStringAsync 按 charset 解码，
    /// 与 HttpService.GetStringAsync 的处理方式一致，中文不会乱码。
    /// </summary>
    private static async Task<string?> FetchHtmlAsync(string url, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            await WaitRequestSlotAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return null; }
        if (ct.IsCancellationRequested) return null;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", McmodUserAgent);
            request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml;q=0.9,*/*;q=0.8");
            request.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");

            using var response = await HttpService.Client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                Log.Warn($"MC 百科请求失败：HTTP {(int)response.StatusCode} {url}");
                return null;
            }
            return await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return null; // 调用方主动取消，不算错误，不记警告。
        }
        catch (OperationCanceledException)
        {
            Log.Warn($"MC 百科请求超时（{timeout.TotalSeconds:0.#} 秒）：{url}");
            return null;
        }
        catch (Exception ex)
        {
            Log.Warn($"MC 百科请求失败：{url} - {ex.Message}");
            return null;
        }
    }

    // ── 搜索结果解析 ──────────────────────────────────────────────────────────

    private static string NormalizeQuery(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return "";
        return WhitespaceRegex.Replace(query.Trim(), " ");
    }

    private static string NormalizeKind(string kind)
    {
        return (kind ?? "").Trim().ToLowerInvariant() switch
        {
            "mod" => "mod",
            "modpack" => "modpack",
            "resourcepack" => "resourcepack",
            "shader" => "shader",
            _ => "all"
        };
    }

    private static string BuildSearchUrl(string query, string kind)
    {
        // MC 百科搜索页的筛选：filter=1 模组，filter=2 整合包，filter=0 全部（混合模组/整合包/教程/资料）。
        var filter = kind switch { "mod" => 1, "modpack" => 2, _ => 0 };
        return SearchBase + Uri.EscapeDataString(query) + "&filter=" + filter;
    }

    private static List<McmodResult> ParseSearchResults(string html, string kind)
    {
        var results = new List<McmodResult>();
        var region = ExtractResultListRegion(html);
        if (region.Length == 0) return results;

        var markers = ResultItemRegex.Matches(region);
        var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < markers.Count && results.Count < MaxResults; i++)
        {
            var start = markers[i].Index + markers[i].Length;
            var end = i + 1 < markers.Count ? markers[i + 1].Index : region.Length;
            if (end <= start) continue;

            var result = ParseResultItem(region[start..end], kind);
            if (result is null) continue;
            if (!seenUrls.Add(result.Url)) continue;
            var titleKey = TitleKey(result.Title);
            if (titleKey.Length > 0 && !seenTitles.Add(titleKey)) continue;
            results.Add(result);
        }
        return results;
    }

    /// <summary>截取搜索结果列表容器；结构轻微变化时退化为整页扫描 result-item（仍只接受真实详情链接）。</summary>
    private static string ExtractResultListRegion(string html)
    {
        const string marker = "<div class=\"search-result-list\">";
        var start = html.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
            return ResultItemRegex.IsMatch(html) ? html : "";
        var contentStart = start + marker.Length;
        // 列表之后紧跟第二个 search-result-pages（分页）或页脚；第一个分页在列表之前。
        var end = html.IndexOf("<div class=\"search-result-pages\">", contentStart, StringComparison.OrdinalIgnoreCase);
        if (end < 0) end = html.IndexOf("<footer", contentStart, StringComparison.OrdinalIgnoreCase);
        if (end < 0) end = html.Length;
        return end > contentStart ? html[contentStart..end] : "";
    }

    private static McmodResult? ParseResultItem(string chunk, string kind)
    {
        var headStart = FindDivContentStart(chunk, HeadOpenRegex);
        var bodyStart = FindDivContentStart(chunk, BodyOpenRegex);
        if (headStart < 0 || bodyStart < 0 || bodyStart <= headStart) return null;

        var footStart = FindDivContentStart(chunk, FootOpenRegex);
        var head = chunk[headStart..bodyStart];
        var body = footStart > bodyStart ? chunk[bodyStart..footStart] : chunk[bodyStart..];
        var summary = BuildSummary(body);

        // 资料/物品/作者/用户等链接不匹配 DetailLinkRegex，会被直接过滤。
        // head 里若同时有图标空链接和标题链接，跳过空标题继续找。
        foreach (Match link in DetailLinkRegex.Matches(head))
        {
            var type = link.Groups[1].Value.ToLowerInvariant();
            var id = link.Groups[2].Value;
            if (kind == "mod" && type != "class") continue;
            if (kind == "modpack" && type != "modpack") continue;

            var kindText = type switch { "class" => "模组", "modpack" => "整合包", "post" => "教程", _ => "" };
            if (kindText.Length == 0) continue;

            // 取该详情链接锚点的内部文本作为标题（搜索页高亮用 <em> 包裹，CleanText 会去掉）。
            var tagClose = head.IndexOf('>', link.Index + link.Length);
            if (tagClose < 0) continue;
            var anchorClose = head.IndexOf("</a>", tagClose + 1, StringComparison.OrdinalIgnoreCase);
            if (anchorClose < 0) continue;
            var title = CleanText(head[(tagClose + 1)..anchorClose]);
            if (title.Length == 0) continue;

            return new McmodResult
            {
                Title = title,
                Url = $"{SiteBase}/{type}/{id}.html",
                Meta = BuildFallbackMeta(head, type),
                Summary = summary,
                KindText = kindText
            };
        }
        return null;
    }

    private static int FindDivContentStart(string html, Regex openTagRegex)
    {
        var match = openTagRegex.Match(html);
        return match.Success ? match.Index + match.Length : -1;
    }

    /// <summary>搜索页能直接拿到的 Meta：模组用主分类，整合包用类型，教程用个人/社区前缀。</summary>
    private static string BuildFallbackMeta(string head, string type)
    {
        switch (type)
        {
            case "class":
                var category = CategoryMarkerRegex.Match(head);
                if (category.Success && int.TryParse(category.Groups[1].Value, out var categoryId)
                    && ModCategoryNames.TryGetValue(categoryId, out var categoryName))
                    return categoryName;
                return "模组";
            case "modpack":
                return "整合包";
            case "post":
                var prefix = Regex.Match(head, @"\((个人教程|社区教程|教程)\)");
                return prefix.Success ? prefix.Groups[1].Value : "教程";
            default:
                return "";
        }
    }

    private static string BuildSummary(string body)
    {
        var text = CleanText(body);
        text = SummaryMarkupRegex.Replace(text, " ");
        text = WhitespaceRegex.Replace(text, " ").Trim();
        return Truncate(text, MaxSummaryChars);
    }

    private static string CleanText(string html)
    {
        if (string.IsNullOrEmpty(html)) return "";
        var text = ScriptStyleRegex.Replace(html, " ");
        text = BlockTagRegex.Replace(text, " ");
        text = TagRegex.Replace(text, "");
        text = WebUtility.HtmlDecode(text);
        text = text.Replace('\u00A0', ' ');
        text = WhitespaceRegex.Replace(text, " ").Trim();
        return text;
    }

    private static string Truncate(string text, int maxChars)
    {
        if (text.Length <= maxChars) return text;
        var cut = maxChars;
        if (cut > 0 && char.IsHighSurrogate(text[cut - 1])) cut--;
        return text[..cut].TrimEnd() + "…";
    }

    private static string TitleKey(string title)
    {
        var key = new string(title.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        return key.Length > 0 ? key : title.Trim().ToLowerInvariant();
    }

    // ── 详情页 Meta 补全 ──────────────────────────────────────────────────────

    /// <summary>
    /// 只对搜索结果的前 3 条模组/整合包补抓详情页，尽量补上「分类，MC 版本，加载器」；
    /// 第 4~6 条保留搜索页的 fallback Meta，不再发详情请求。
    /// 受总预算控制：预算不够或抓取失败时保留搜索页已有的 Meta，不影响结果返回。
    /// </summary>
    private static async Task EnrichAsync(List<McmodResult> results, TimeSpan budget, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < results.Count && i < EnrichTopCount; i++)
        {
            if (ct.IsCancellationRequested) return;
            var item = results[i];
            var type = KindFromUrl(item.Url);
            if (type != "class" && type != "modpack") continue; // 教程页不抓详情

            var remaining = budget - clock.Elapsed;
            if (remaining < TimeSpan.FromMilliseconds(500)) break;
            var timeout = remaining < RequestTimeout ? remaining : RequestTimeout;

            var html = await FetchHtmlAsync(item.Url, timeout, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;
            if (html is null) continue;
            try
            {
                var meta = BuildDetailMeta(html, type, item.Meta);
                if (!string.IsNullOrWhiteSpace(meta) && !string.Equals(meta, item.Meta, StringComparison.Ordinal))
                {
                    results[i] = new McmodResult
                    {
                        Title = item.Title,
                        Url = item.Url,
                        Meta = meta,
                        Summary = item.Summary,
                        KindText = item.KindText
                    };
                }
            }
            catch (Exception ex)
            {
                Log.Warn("MC 百科详情解析失败：" + ex.Message);
            }
        }
    }

    private static string BuildDetailMeta(string html, string type, string fallback)
    {
        var loaders = ExtractLoaders(html);
        var versions = ExtractVersions(html);
        var versionText = versions.Count > 0 ? "MC " + FormatVersions(versions) : "";

        List<string>? packCategories = null;
        string category;
        string packType;
        if (type == "modpack")
        {
            packCategories = ExtractModpackCategories(html);
            category = FormatCategories(packCategories, compress: false);
            packType = ExtractPackType(html);
        }
        else
        {
            category = fallback;
            if (string.IsNullOrWhiteSpace(category) || category == "模组")
            {
                var detailCategory = ExtractModMainCategory(html);
                if (detailCategory.Length > 0) category = detailCategory;
            }
            packType = "";
        }

        var meta = ComposeMeta(category, versionText, FormatLoaders(loaders, compress: false), packType);
        // Meta 是单行小字，太长会被省略号切掉：先收加载器（「Forge 等 4 种」），再收整合包分类（「科技、魔法等 5 类」），
        // 还是太长就把整合包类型（「原生整合」这类）让位；只压缩列出来的名字，数量不丢。
        if (MetaWidth(meta) > MetaWidthBudget && loaders.Count > 2)
            meta = ComposeMeta(category, versionText, FormatLoaders(loaders, compress: true), packType);
        if (MetaWidth(meta) > MetaWidthBudget && packCategories is { Count: > 3 })
        {
            category = FormatCategories(packCategories, compress: true);
            meta = ComposeMeta(category, versionText, FormatLoaders(loaders, compress: true), packType);
        }
        if (MetaWidth(meta) > MetaWidthBudget && packType.Length > 0)
            meta = ComposeMeta(category, versionText, FormatLoaders(loaders, compress: true), "");

        if (meta.Length > 0) return meta;
        if (!string.IsNullOrWhiteSpace(fallback)) return fallback;
        return type == "modpack" ? "整合包" : "模组";
    }

    // 按显示宽度估算 Meta：中文按 1 个字宽、半角按 0.6 个字宽，预算约 285px（9.5px 小字，留出右侧摘要的位置）。
    private const double MetaWidthBudget = 30.0;

    private static double MetaWidth(string text)
    {
        double width = 0;
        foreach (var c in text) width += c >= 0x2E80 ? 1.0 : 0.6;
        return width;
    }

    private static string ComposeMeta(string category, string versionText, string loaders, string packType)
    {
        var parts = new List<string>(4);
        if (!string.IsNullOrWhiteSpace(category)) parts.Add(category);
        if (versionText.Length > 0) parts.Add(versionText);
        if (loaders.Length > 0) parts.Add(loaders);
        if (packType.Length > 0) parts.Add(packType);
        return string.Join("，", parts);
    }

    private static string FormatLoaders(List<string> loaders, bool compress)
    {
        if (loaders.Count == 0) return "";
        if (!compress || loaders.Count <= 2) return string.Join("、", loaders);
        return loaders[0] + $" 等 {loaders.Count} 种";
    }

    private static string FormatCategories(List<string> categories, bool compress)
    {
        if (categories.Count == 0) return "";
        if (categories.Count <= 3) return string.Join("、", categories);
        var shown = compress ? categories.Take(2) : categories.Take(3);
        return string.Join("、", shown) + $"等 {categories.Count} 类";
    }

    private static string KindFromUrl(string url)
    {
        if (url.Contains("/modpack/", StringComparison.OrdinalIgnoreCase)) return "modpack";
        if (url.Contains("/post/", StringComparison.OrdinalIgnoreCase)) return "post";
        if (url.Contains("/class/", StringComparison.OrdinalIgnoreCase)) return "class";
        return "";
    }

    private static string FormatVersions(List<string> versions)
    {
        // 版本按从新到旧排序：最多 3 个时逐个列，更多时用「最新 到 最旧」概括，保持 Meta 简短。
        if (versions.Count <= 3) return string.Join("、", versions);
        return versions[0] + " 到 " + versions[^1];
    }

    private static string ExtractModMainCategory(string html)
    {
        var match = Regex.Match(html,
            @"<div\s+class=""common-class-category""[^>]*>.*?href=""/modlist\.html\?category=(\d+)""",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (match.Success && int.TryParse(match.Groups[1].Value, out var id)
            && ModCategoryNames.TryGetValue(id, out var name))
            return name;
        return "";
    }

    private static List<string> ExtractModpackCategories(string html)
    {
        var categories = new List<string>();
        var block = Regex.Match(html, @"<div\s+class=""class-category""[^>]*>(.*?)</div>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (!block.Success)
        {
            // 少数整合包页可能复用模组的 common-class-category 结构，兜底再找一次。
            block = Regex.Match(html, @"<div\s+class=""common-class-category""[^>]*>(.*?)</div>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
        }
        if (!block.Success) return categories;

        foreach (Match anchor in Regex.Matches(block.Groups[1].Value, @"<a[^>]*>(.*?)</a>",
                     RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            var name = CleanText(anchor.Groups[1].Value);
            if (name.Length > 0 && !categories.Contains(name, StringComparer.OrdinalIgnoreCase))
                categories.Add(name);
        }
        return categories;
    }

    private static string ExtractPackType(string html)
    {
        var match = Regex.Match(html, @"<li[^>]*>\s*整合包类型\s*[:：]\s*(.*?)</li>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        return match.Success ? CleanText(match.Groups[1].Value) : "";
    }

    private static List<string> ExtractLoaders(string html)
    {
        var loaders = new List<string>();
        var match = Regex.Match(html, @"<li[^>]*>\s*运作方式\s*[:：]\s*(.*?)</li>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (!match.Success) return loaders;

        var raw = match.Groups[1].Value;
        foreach (Match anchor in Regex.Matches(raw, @"<a[^>]*>(.*?)</a>",
                     RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            var name = CleanText(anchor.Groups[1].Value);
            if (name.Length > 0 && !loaders.Contains(name, StringComparer.OrdinalIgnoreCase))
                loaders.Add(name);
        }

        if (loaders.Count == 0)
        {
            // 没有链接时退化为纯文本拆分（例如 "Forge, Fabric"）。
            var text = CleanText(raw);
            foreach (var part in text.Split(new[] { ',', '，', '、', '/', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var name = part.Trim();
                if (name.Length > 0 && !loaders.Contains(name, StringComparer.OrdinalIgnoreCase))
                    loaders.Add(name);
            }
        }
        return loaders;
    }

    private static List<string> ExtractVersions(string html)
    {
        var versions = new List<string>();
        var marker = html.IndexOf("支持的MC版本", StringComparison.Ordinal);
        if (marker < 0) return versions;

        // 只截取「支持的MC版本」所在的区块，避免把页面其他地方（如相关链接）的 mcver 参数算进来。
        var start = html.LastIndexOf("<li", marker, StringComparison.OrdinalIgnoreCase);
        if (start < 0 || marker - start > 400) start = marker;
        var end = html.IndexOf("<li class=\"col-lg-12 author", marker, StringComparison.OrdinalIgnoreCase);
        if (end < 0) end = html.IndexOf("<div class=\"class-info-right\"", marker, StringComparison.OrdinalIgnoreCase);
        if (end < 0) end = Math.Min(html.Length, marker + 16000);
        if (end <= start) end = Math.Min(html.Length, start + 16000);

        var section = html[start..end];
        foreach (Match match in Regex.Matches(section, @"mcver=([^""&'<>\s]+)"))
        {
            var version = WebUtility.HtmlDecode(match.Groups[1].Value).Trim();
            if (Regex.IsMatch(version, @"^\d+(?:\.\d+)+$") && !versions.Contains(version))
                versions.Add(version);
        }

        if (versions.Count == 0)
        {
            // 兜底：只显示折叠按钮（如 1.18.x）而没有具体版本链接时，用按钮文字。
            foreach (Match match in Regex.Matches(section, @"<button[^>]*class=""mcver-btn[^""]*""[^>]*>([^<]+)"))
            {
                var version = Regex.Match(match.Groups[1].Value, @"\d+(?:\.\d+)+x?").Value;
                if (version.Length > 0 && !versions.Contains(version)) versions.Add(version);
            }
        }

        versions.Sort(CompareVersionsDescending);
        return versions;
    }

    private static int CompareVersionsDescending(string left, string right)
    {
        if (Version.TryParse(left, out var lv) && Version.TryParse(right, out var rv))
        {
            var compared = rv.CompareTo(lv);
            if (compared != 0) return compared;
        }
        return string.CompareOrdinal(right, left);
    }

    // ── 缓存 ──────────────────────────────────────────────────────────────────

    private static void StoreCache(string key, IReadOnlyList<McmodResult> results)
    {
        var now = Environment.TickCount64;
        SearchCache[key] = new CachedSearch(results, now + (long)CacheTtl.TotalMilliseconds);
        if (SearchCache.Count < 64) return;
        foreach (var pair in SearchCache)
        {
            if (pair.Value.ExpiresAtMs <= now) SearchCache.TryRemove(pair.Key, out _);
        }
    }

    private sealed class CachedSearch
    {
        public CachedSearch(IReadOnlyList<McmodResult> results, long expiresAtMs)
        {
            Results = results;
            ExpiresAtMs = expiresAtMs;
        }

        public IReadOnlyList<McmodResult> Results { get; }
        public long ExpiresAtMs { get; }
    }
}
