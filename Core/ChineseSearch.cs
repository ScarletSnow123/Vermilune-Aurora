using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Vermilune.Core;

/// <summary>
/// 中文 Mod 名到英文搜索词的映射。
/// 搜索接口本身只按英文标题匹配，这里做一层常用中文别名转换。
/// </summary>
public static class ChineseSearch
{
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["输入法冲突修复"] = "IMBlocker",
        ["输入法冲突"] = "IMBlocker",
        ["输入法"] = "IMBlocker",
        ["物品管理器"] = "JEI",
        ["配方查看器"] = "REI",
        ["苹果皮"] = "AppleSkin",
        ["旅行地图"] = "JourneyMap",
        ["小地图"] = "Xaero's Minimap",
        ["世界地图"] = "Xaero's World Map",
        ["鼠标手势"] = "Mouse Tweaks",
        ["机械动力"] = "Create",
        ["通用机械"] = "Mekanism",
        ["沉浸工程"] = "Immersive Engineering",
        ["热力膨胀"] = "Thermal Expansion",
        ["植物魔法"] = "Botania",
        ["匠魂"] = "Tinkers' Construct",
        ["更多箱子"] = "Iron Chests",
        ["背包"] = "Traveler's Backpack",
        ["饰品栏"] = "Curios",
        ["帕秋莉手册"] = "Patchouli",
        ["玉"] = "Jade",
        ["连接纹理"] = "Continuity",
        ["高清修复"] = "OptiFine",
        ["钠"] = "Sodium",
        ["锂"] = "Lithium",
        ["磷"] = "Phosphor",
        ["铟"] = "Indium",
        ["钠附加"] = "Sodium Extra",
        ["自动钓鱼"] = "AutoFish",
        ["中文字体修复"] = "Smooth Font",
        ["光影前置"] = "Iris Shaders",
        ["光影"] = "Iris Shaders",
        ["优化"] = "Sodium",
        ["家具"] = "MrCrayfish's Furniture Mod",
        ["农业"] = "Farming",
        ["暮色森林"] = "Twilight Forest",
        ["虚无世界"] = "Advent of Ascension",
        ["星系"] = "Galacticraft",
        ["工业时代"] = "Industrial Craft",
        ["建筑"] = "BuildCraft",
        ["铁路"] = "Railcraft",
        ["林业"] = "Forestry",
        ["神秘时代"] = "Thaumcraft",
        ["血魔法"] = "Blood Magic",
        ["交错次元"] = "The Betweenlands",
        ["深渊国度"] = "AbyssalCraft",
        ["游戏内信息"] = "WTHIT",
        ["信息显示"] = "Jade",
        ["耐久显示"] = "Durability Viewer",
        ["伤害显示"] = "ToroHealth",
        ["血量显示"] = "Health Overlay",
        ["战利品"] = "Lootr",
        ["任务"] = "FTB Quests",
        ["商店"] = "Shop",
        ["经济"] = "Economy",
        ["是史蒂夫"] = "Yes Steve Model",
        ["是史蒂芙"] = "Yes Steve Model",
        ["是史蒂夫模型"] = "Yes Steve Model",
        ["是史蒂芙模型"] = "Yes Steve Model",
        ["是的史蒂夫"] = "Yes Steve Model",
        ["史蒂夫模型"] = "Yes Steve Model",
        ["yesstevemodel"] = "Yes Steve Model",
        ["ysm"] = "Yes Steve Model",
    };

    // ---------- PCL 的 WikiEntries 数据（运行时下载并缓存） ----------

    private const string WikiCommit = "fd7b722346523d9574678a8a4a02928d31cd1e0c";
    private const string WikiFileUrl =
        "https://raw.githubusercontent.com/Meloong-Git/PCL/" + WikiCommit + "/PCLCS/Resource/WikiEntries.txt";

    private static Dictionary<string, string>? _wikiEntries;
    private static readonly SemaphoreSlim WikiLock = new(1, 1);
    private static bool _wikiTried;

    /// <summary>Aurora 用小写，Legacy 写的是大写，两边共用数据目录时都要认。</summary>
    public static string[] WikiCacheFiles => new[]
    {
        Path.Combine(AppPaths.DataDir, "wiki-entries.txt"),
        Path.Combine(AppPaths.DataDir, "WikiEntries.txt")
    };

    public static string WikiCachePath
    {
        get
        {
            foreach (var file in WikiCacheFiles)
                if (File.Exists(file)) return file;
            return WikiCacheFiles[0];
        }
    }

    /// <summary>确保 WikiEntries 已经在本地（供中文名展示等场景预热）。</summary>
    public static async Task EnsureWikiDataAsync(CancellationToken ct = default)
    {
        try { await GetWikiEntriesAsync(ct); }
        catch (Exception ex) { Log.Warn("预热中文名库失败：" + ex.Message); }
    }

    /// <summary>中文名（去后缀）→ 英文搜索词。</summary>
    private static async Task<Dictionary<string, string>?> GetWikiEntriesAsync(CancellationToken ct)
    {
        if (_wikiEntries is not null) return _wikiEntries;
        if (_wikiTried && _wikiEntries is null) return null;

        await WikiLock.WaitAsync(ct);
        try
        {
            if (_wikiEntries is not null) return _wikiEntries;

            // 1) 数据目录里的更新版优先（用户手动更新/自动更新过）
            var cached = LoadFromFile();
            if (cached is not null)
            {
                _wikiEntries = cached;
                Log.Info($"中文名库已加载：{cached.Count} 条（数据目录）");
                return cached;
            }

            // 2) 内置快照（随 exe 分发，离线可用）
            var embedded = LoadEmbedded();
            if (embedded is not null)
            {
                _wikiEntries = embedded;
                Log.Info($"内置中文名库已加载：{embedded.Count} 条");
                return embedded;
            }

            // 3) 都没有才联网下载
            var (ok, _) = await DownloadWikiAsync(ct);
            _wikiTried = true;
            return ok ? _wikiEntries : null;
        }
        finally
        {
            WikiLock.Release();
        }
    }

    private static Dictionary<string, string>? LoadFromFile()
    {
        try
        {
            if (!File.Exists(WikiCachePath) || new FileInfo(WikiCachePath).Length < 100_000) return null;
            var parsed = ParseWikiEntries(File.ReadAllText(WikiCachePath));
            return parsed.Count > 1000 ? parsed : null;
        }
        catch { return null; }
    }

    private static Dictionary<string, string>? LoadEmbedded()
    {
        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            var resourceName = assembly.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("WikiEntries.txt", StringComparison.OrdinalIgnoreCase));
            if (resourceName is null) return null;
            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream is null) return null;
            using var reader = new StreamReader(stream);
            var parsed = ParseWikiEntries(reader.ReadToEnd());
            return parsed.Count > 1000 ? parsed : null;
        }
        catch (Exception ex)
        {
            Log.Warn("读取内置中文名库失败：" + ex.Message);
            return null;
        }
    }

    private static IEnumerable<string> WikiSourceUrls()
    {
        const string main = "https://raw.githubusercontent.com/Meloong-Git/PCL/main/PCLCS/Resource/WikiEntries.txt";
        yield return main;
        yield return WikiFileUrl; // 固定版本，防止 main 结构变动
        yield return "https://cdn.jsdelivr.net/gh/Meloong-Git/PCL@main/PCLCS/Resource/WikiEntries.txt";
        yield return "https://ghfast.top/" + main;
        yield return "https://gh-proxy.com/" + main;
        yield return "https://ghproxy.net/" + main;
        yield return "https://raw.gitmirror.com/Meloong-Git/PCL/main/PCLCS/Resource/WikiEntries.txt";
    }

    private static async Task<(bool Ok, string Message)> DownloadWikiAsync(CancellationToken ct)
    {
        foreach (var url in WikiSourceUrls())
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                var text = await HttpService.GetStringAsync(url, timeout.Token);
                if (string.IsNullOrWhiteSpace(text) || text.Length < 100_000) continue;

                var parsed = ParseWikiEntries(text);
                if (parsed.Count < 1000) continue;

                try
                {
                    Directory.CreateDirectory(AppPaths.DataDir);
                    await File.WriteAllTextAsync(WikiCachePath, text, timeout.Token);
                }
                catch { }

                _wikiEntries = parsed;
                _wikiTried = false;
                Log.Info($"中文名库已更新：{parsed.Count} 条（{url}）");
                return (true, $"更新完成，共 {parsed.Count} 条");
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                Log.Warn("下载中文名库失败（" + url + "）：" + ex.Message);
            }
        }

        return (false, "所有下载源均不可用，继续使用现有数据（内置或上次更新）");
    }

    /// <summary>手动/自动更新中文名库，成功后覆盖数据目录里的版本。</summary>
    public static async Task<(bool Ok, string Message)> UpdateWikiDataAsync(CancellationToken ct = default)
    {
        await WikiLock.WaitAsync(ct);
        try { return await DownloadWikiAsync(ct); }
        finally { WikiLock.Release(); }
    }

    /// <summary>丢掉数据目录里的更新版，回到内置快照。</summary>
    public static void ClearWikiCache()
    {
        foreach (var file in WikiCacheFiles)
        {
            try { if (File.Exists(file)) File.Delete(file); } catch { }
        }
        _wikiEntries = null;
        _wikiTried = false;
    }

    public static bool HasUpdatedData => File.Exists(WikiCachePath);

    public static string WikiSourceText => HasUpdatedData ? "数据目录版本" : "内置数据";

    public static int WikiEntryCount => _wikiEntries?.Count ?? 0;

    /// <summary>启动时后台检查：30 天没更新过就悄悄试一次，失败无所谓。</summary>
    public static async Task MaybeAutoUpdateAsync()
    {
        try
        {
            var need = !File.Exists(WikiCachePath) ||
                       DateTime.UtcNow - File.GetLastWriteTimeUtc(WikiCachePath) > TimeSpan.FromDays(30);
            if (!need) return;

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var (ok, message) = await UpdateWikiDataAsync(cts.Token);
            Log.Info("中文名库自动更新：" + (ok ? message : "跳过（" + message + "）"));
        }
        catch { }
    }
    private static Dictionary<string, string> ParseWikiEntries(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var lines = text.Replace("\r\n", "\n").Split('\n');
        foreach (var line in lines)
        {
            if (line.Length == 0 || !line.Contains('|')) continue; // 最后一行是热度，没有 |

            foreach (var entry in line.Split('¨'))
            {
                var parts = entry.Split('|');
                if (parts.Length < 2) continue;

                var slugs = parts[0];
                var chinese = parts[^1].Trim();
                if (chinese.Length == 0) continue;

                var english = DeriveEnglishName(slugs, chinese);
                if (string.IsNullOrWhiteSpace(english)) continue;

                chinese = chinese.TrimEnd('*').Trim();
                var baseName = chinese;
                var paren = chinese.IndexOf(" (", StringComparison.Ordinal);
                if (paren < 0) paren = chinese.IndexOf("（", StringComparison.Ordinal);
                if (paren > 0) baseName = chinese[..paren].Trim();

                if (baseName.Length > 0)
                {
                    if (!map.TryGetValue(baseName, out var existing) || english.Length < existing.Length)
                        map[baseName] = english;
                }
                map[chinese] = english;
            }
        }
        return map;
    }

    private static string DeriveEnglishName(string slugs, string chinese)
    {
        // 优先用中文名末尾括号里的英文（且不能是嵌套括号）
        var match = Regex.Match(chinese, @"\((?:[^()]*)\)\s*$");
        if (match.Success)
        {
            var inner = match.Value.Trim('(', ')', ' ').Trim();
            if (inner.Length > 1 && inner.All(c => c < 128) && Regex.IsMatch(inner, "[A-Za-z]"))
                return inner;
        }

        // 否则从 slug 还原：cf@modrinth / @modrinth / cf@ / cf
        var slug = slugs;
        if (slug.Contains('@'))
        {
            var split = slug.Split('@');
            var mr = split.Length > 1 ? split[^1].Trim() : "";
            slug = mr.Length > 0 ? mr : split[0].Trim();
        }
        if (slug.Length == 0) return "";

        var words = slug.Replace('-', ' ').Replace('_', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", words.Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
    }

    private static string CleanSuffix(string text)
    {
        var cleaned = text
            .Replace("模组", "", StringComparison.OrdinalIgnoreCase)
            .Replace("整合包", "", StringComparison.OrdinalIgnoreCase)
            .Replace("mod", "", StringComparison.OrdinalIgnoreCase)
            .Trim();
        return cleaned.Length > 0 ? cleaned : text;
    }

    /// <summary>中文查询归一化：去掉空白和常见标点，便于“是！史蒂夫 / 是，史蒂夫”这类写法命中。</summary>
    private static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text.Trim())
        {
            if (char.IsWhiteSpace(ch)) continue;
            if (ch is '，' or ',' or '。' or '.' or '！' or '!' or '、' or '；' or ';' or '：' or ':' or '？' or '?'
                or '（' or '(' or '）' or ')' or '【' or '】' or '[' or ']' or '《' or '》' or '<' or '>' or '“' or '”'
                or '‘' or '’' or '"' or '\'' or '·' or '—' or '-' or '_' or '/' or '\\') continue;
            sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }

    private static string StripGeneric(string text)
    {
        var t = text;
        foreach (var suffix in new[] { "模组", "整合包", "模型", "mod" })
        {
            if (t.Length > suffix.Length && t.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return t[..^suffix.Length];
        }
        return t;
    }

    private static int EditDistance(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    private static string? LookupWiki(string query)
    {
        var entries = _wikiEntries;
        if (entries is null) return null;

        var text = (query ?? "").Trim();
        if (text.Length == 0) return null;

        if (entries.TryGetValue(text, out var exact)) return exact;

        var cleaned = CleanSuffix(text);
        if (entries.TryGetValue(cleaned, out var cleanedHit)) return cleanedHit;

        var norm = Normalize(cleaned);
        if (norm.Length < 2) return null;
        var queryBase = StripGeneric(norm);

        string? best = null;
        var bestScore = int.MaxValue;
        var bestLen = int.MaxValue;
        foreach (var kv in entries)
        {
            if (kv.Key.Length < 2) continue;
            var key = Normalize(kv.Key);
            if (key.Length < 2) continue;
            var keyBase = StripGeneric(key);
            if (key == norm || keyBase == queryBase) return kv.Value;

            var score = int.MaxValue;
            if (keyBase.Length >= 2 && queryBase.Length >= 2 &&
                (keyBase.Contains(queryBase, StringComparison.Ordinal) ||
                 queryBase.Contains(keyBase, StringComparison.Ordinal)))
            {
                score = 0;
            }
            else if (queryBase.Length >= 2 && keyBase.Length >= 2 &&
                     Math.Abs(keyBase.Length - queryBase.Length) <= 1)
            {
                var d = EditDistance(queryBase, keyBase);
                if (d <= 1) score = 1 + d;
            }
            if (score == int.MaxValue) continue;
            if (score < bestScore || (score == bestScore && keyBase.Length < bestLen))
            {
                best = kv.Value;
                bestScore = score;
                bestLen = keyBase.Length;
            }
        }
        return best;
    }
    /// <summary>
    /// 返回一组候选英文搜索词：精确别名、内置库的精确/包含匹配、mcmod 解析结果，最后附原词。
    /// 调用方按顺序尝试，谁先搜到结果就用谁，解决“不打全名搜不到”的问题。
    /// </summary>
    public static async Task<List<string>> ResolveCandidatesAsync(string query, CancellationToken ct = default)
    {
        var result = new List<string>();
        void Add(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            value = value.Trim();
            if (value.Length < 2) return;
            if (!result.Contains(value, StringComparer.OrdinalIgnoreCase)) result.Add(value);
        }

        var text = (query ?? "").Trim();
        if (text.Length == 0) return result;

        // 别名/精确命中优先；原词放到最后，避免中文长句先拿原词去撞 Modrinth/CurseForge
        var expanded = Expand(text);
        if (!string.Equals(expanded, text, StringComparison.OrdinalIgnoreCase)) Add(expanded);

        try
        {
            await EnsureWikiDataAsync(ct);
            if (_wikiEntries is not null)
            {
                Add(LookupWiki(text));

                var cleaned = CleanSuffix(text);
                var qNorm = Normalize(cleaned);
                var qBase = StripGeneric(qNorm);
                var matches = _wikiEntries
                    .Where(kv =>
                    {
                        if (kv.Key.Length < 2 || qNorm.Length < 2) return false;
                        var key = Normalize(kv.Key);
                        if (key.Length < 2) return false;
                        var keyBase = StripGeneric(key);
                        if (key.Contains(qNorm, StringComparison.Ordinal) || qNorm.Contains(key, StringComparison.Ordinal)) return true;
                        if (keyBase.Length >= 2 && qBase.Length >= 2 &&
                            (keyBase.Contains(qBase, StringComparison.Ordinal) || qBase.Contains(keyBase, StringComparison.Ordinal))) return true;
                        if (qBase.Length >= 2 && keyBase.Length >= 2 &&
                            Math.Abs(keyBase.Length - qBase.Length) <= 1 && EditDistance(qBase, keyBase) <= 1) return true;
                        return false;
                    })
                    .OrderBy(kv => Math.Abs(StripGeneric(Normalize(kv.Key)).Length - qBase.Length))
                    .ThenBy(kv => StripGeneric(Normalize(kv.Key)).Length)
                    .Select(kv => kv.Value)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(8);
                foreach (var match in matches) Add(match);
            }
        }
        catch { }

        // 本地库都没命中时才去 MC 百科解析，避免网络拖慢已有结果
        if (result.Count <= 1)
        {
            try { Add(await ResolveAsync(text, ct)); }
            catch { }
        }

        Add(text);
        return result;
    }
    public static string Expand(string query)
    {
        var text = (query ?? "").Trim();
        if (text.Length == 0) return text;

        if (Aliases.TryGetValue(text, out var exact)) return exact;

        // 去掉“模组 / mod / 整合包”等后缀再匹配。
        var cleaned = text
            .Replace("模组", "", StringComparison.OrdinalIgnoreCase)
            .Replace("整合包", "", StringComparison.OrdinalIgnoreCase)
            .Replace("mod", "", StringComparison.OrdinalIgnoreCase)
            .Trim();
        if (cleaned.Length > 0 && Aliases.TryGetValue(cleaned, out var cleanedMatch)) return cleanedMatch;

        // 忽略标点/空格，并兼容“是！史蒂夫 / 是，史蒂夫 / 是史蒂芙”等写法。
        var norm = Normalize(text);
        if (norm.Length > 0)
        {
            foreach (var pair in Aliases)
                if (Normalize(pair.Key) == norm) return pair.Value;
        }
        var cleanedNorm = Normalize(cleaned);
        if (cleanedNorm.Length > 0 && cleanedNorm != norm)
        {
            foreach (var pair in Aliases)
                if (Normalize(pair.Key) == cleanedNorm) return pair.Value;
        }

        return text;
    }

    public static bool HasAlias(string query) =>
        Aliases.ContainsKey((query ?? "").Trim());

    private static readonly ConcurrentDictionary<string, string> Resolved = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 先查本地别名；未收录的中文名再去 MC 百科搜索一次，提取括号里的英文名。
    /// 这样不需要把 PCL 的整份 WikiEntries 数据库打进程序。
    /// </summary>
    public static async Task<string> ResolveAsync(string query, CancellationToken ct = default)
    {
        var text = (query ?? "").Trim();
        if (text.Length == 0) return text;

        var local = Expand(text);
        if (!string.Equals(local, text, StringComparison.OrdinalIgnoreCase)) return local;

        if (!Regex.IsMatch(text, @"[\u4e00-\u9fbb]")) return text;
        if (Resolved.TryGetValue(text, out var cached)) return cached;

        // 1) PCL 的 WikiEntries 本地数据库（最全）
        try
        {
            var wiki = await GetWikiEntriesAsync(ct);
            var wikiHit = wiki is null ? null : LookupWiki(text);
            if (!string.IsNullOrWhiteSpace(wikiHit))
            {
                Resolved[text] = wikiHit!;
                return wikiHit!;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("中文名库查询失败：" + ex.Message);
        }

        using var aliasTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        aliasTimeout.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            var url = "https://search.mcmod.cn/s?key=" + Uri.EscapeDataString(text);
            var html = await HttpService.GetStringAsync(url, aliasTimeout.Token);
            foreach (Match match in Regex.Matches(html,
                         @"<a[^>]+href=""https://www\.mcmod\.cn/class/\d+\.html""[^>]*>(.*?)</a>",
                         RegexOptions.Singleline))
            {
                var title = Regex.Replace(match.Groups[1].Value, "<.*?>", "");
                title = WebUtility.HtmlDecode(title).Trim();
                if (title.Length == 0) continue;

                var english = Regex.Match(title, @"\(([^()]*)\)\s*$");
                if (!english.Success) continue;
                var candidate = english.Groups[1].Value.Trim();
                if (candidate.Length <= 1 || !candidate.All(c => c < 128)) continue;

                // 标题里的中文部分最好和查询对得上，优先取第一条
                var chinesePart = title[..title.LastIndexOf('(')].Trim();
                if (chinesePart.Length > 0 && !chinesePart.Contains(text) && !text.Contains(chinesePart)) continue;

                Resolved[text] = candidate;
                return candidate;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Log.Warn("中文名解析超时，回退原词。");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Warn("中文名解析失败：" + ex.Message);
        }

        Resolved[text] = text;
        return text;
    }
}
