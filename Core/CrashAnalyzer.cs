using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Vermilune.Core;

public sealed class CrashFinding
{
    public ModIssueSeverity Severity { get; init; }
    public string Code { get; init; } = "";
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public string Suggestion { get; init; } = "";
    public string Evidence { get; init; } = "";
    public List<string> Files { get; init; } = new();
    public List<string> ModIds { get; init; } = new();
}

public sealed class CrashAnalysis
{
    public string VersionId { get; init; } = "";
    public bool HasCrash { get; init; }
    public string? CrashFile { get; init; }
    public string? LogFile { get; init; }
    public string Summary { get; init; } = "";
    public string Description { get; init; } = "";
    public List<CrashFinding> Findings { get; init; } = new();
    public ModScanReport? Mods { get; init; }
    public DateTime AnalyzedAt { get; init; } = DateTime.Now;
    public int CriticalCount => Findings.Count(f => f.Severity == ModIssueSeverity.Critical);
    public bool IsHealthy => CriticalCount == 0 && (Mods?.CriticalCount ?? 0) == 0;
}

public static class CrashAnalyzer
{
    public static string MinecraftDir { get; set; } = "";

    public static string? FindLatestCrashReport(string gameDir, DateTime sinceUtc)
    {
        try
        {
            var dir = Path.Combine(gameDir, "crash-reports");
            if (!Directory.Exists(dir)) return null;
            var files = Directory.EnumerateFiles(dir, "crash-*.txt")
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList();
            var recent = files.FirstOrDefault(f => f.LastWriteTimeUtc >= sinceUtc.AddSeconds(-5));
            return (recent ?? files.FirstOrDefault())?.FullName;
        }
        catch { return null; }
    }

    public static CrashAnalysis Analyze(string versionId, string gameDir, LoaderKind loader, string mcVersion,
        bool includeMods = true, DateTime? sinceUtc = null)
    {
        var findings = new List<CrashFinding>();
        var logFile = FindLatestLog(gameDir);
        var crashFile = FindCrashFile(gameDir, sinceUtc);
        var crashText = ReadTail(crashFile, 512 * 1024);
        var logText = ReadTail(logFile, 768 * 1024);
        var all = (crashText ?? "") + "\n" + (logText ?? "");
        var hasCrash = !string.IsNullOrEmpty(crashText) && crashFile is not null;

        string description = "";
        if (hasCrash)
        {
            var m = Regex.Match(crashText!, @"Description:\s*(.+)");
            if (m.Success) description = m.Groups[1].Value.Trim();
            if (string.IsNullOrEmpty(description))
            {
                var f = Regex.Match(crashText!, @"Failure message:\s*(.+)");
                if (f.Success) description = f.Groups[1].Value.Trim();
            }
        }

        AddPattern(findings, all, "OOM", ModIssueSeverity.Critical,
            @"OutOfMemoryError|Java heap space|GC overhead limit exceeded|insufficient memory",
            "内存不够用了",
            "游戏要内存没要到，一般是整合包吃的内存超过了 -Xmx 给的那点。",
            "去版本「修改」里把内存调大点，顺便确认用的是 64 位 Java；要是已经给了 8G 还爆，那就查查是不是装了会漏内存的 Mod。",
            @"OutOfMemoryError|Java heap space");

        AddPattern(findings, all, "JAVA_VERSION", ModIssueSeverity.Critical,
            @"UnsupportedClassVersionError|class file version \d+|requires Java \d+|Java \d+ .*not supported|Only Java \d+",
            "Java 版本对不上",
            "当前这个 Java 跑不动这份 Minecraft、加载器或者 Mod。",
            "去版本「修改」里换成这个版本要的 Java：1.16.5 及以下一般用 Java 8，1.17 用 16 或 17，1.18 到 1.20.4 用 17，1.20.5 往后用 21。",
            @"UnsupportedClassVersionError|class file version|requires Java");

        AddDependencyFindings(findings, all, loader);
        AddPattern(findings, all, "MOD_DUPLICATE", ModIssueSeverity.Critical,
            @"Duplicate mods|duplicate mod|Found duplicate mods|DuplicateModsFoundException|duplicate Mod ID",
            "同一个 Mod 装了两份",
            "同一个 Mod（或者同一个 Mod ID）冒出好几个文件，加载器直接不干了。",
            "打开 mods 文件夹，只留一个版本；顺便看看 .jar 和 .jar.disabled 是不是同时躺在那儿。",
            @"Duplicate mods|DuplicateModsFoundException|duplicate mod");

        AddPattern(findings, all, "MIXIN", ModIssueSeverity.Critical,
            @"Mixin apply failed|MixinApplyError|Critical injection failure|MixinTransformerError|org\.spongepowered\.asm\.mixin.*(?:failed|error)",
            "Mixin 注入没成功",
            "某个 Mod 的 Mixin 跟游戏或者别的 Mod 的代码撞车了，多半是版本对不上，或者同时装了两个优化 Mod。",
            "先卸掉最近装的 Mod，或者看看它跟当前 Minecraft 和加载器版本合不合；OptiFine 和 Sodium 这类别混着装。",
            @"Mixin apply failed|Critical injection failure|MixinApplyError");

        AddPattern(findings, all, "LINKAGE", ModIssueSeverity.Critical,
            @"NoSuchMethodError|NoClassDefFoundError|ClassNotFoundException|IncompatibleClassChangeError|AbstractMethodError|NoSuchFieldError",
            "Mod 调用了不存在的类或方法",
            "某个 Mod 去调一个根本不存在的类或方法，多半是 Mod 版本和游戏、加载器或前置版本对不上。",
            "顺着下面的堆栈找到那个 Mod，更新或者删掉；顺便确认所有前置 Mod 跟游戏版本对得上。",
            @"NoSuchMethodError|NoClassDefFoundError|ClassNotFoundException|IncompatibleClassChangeError");

        var missingLibrary = Regex.Match(all,
            @"(?:Invalid paths argument, contained no existing paths|contained no existing paths)[:\s]*\[?([^\]\r\n]+)");
        if (missingLibrary.Success)
        {
            var raw = missingLibrary.Groups[1].Value.Trim();
            var path = raw.Split(',')[0].Trim().Trim('"', '[', ']');
            findings.Add(new CrashFinding
            {
                Code = "MISSING_LIBRARY",
                Severity = ModIssueSeverity.Critical,
                Title = "运行库文件不见了",
                Detail = "启动器往 classpath 里塞了个库，可对应的文件根本不在。\n" +
                         (path.Length > 0 ? "缺失路径：" + path + "\n" : "") +
                         "一般是 Forge 库被删了、被杀毒软件隔离了，或者压根没下完。",
                Suggestion = "去版本「修改」里重装或修一下 Forge；看看 libraries 下那个文件在不在；再把 .minecraft 和 Java 加进杀毒白名单。",
                Evidence = path.Length > 400 ? path[..400] : path
            });
        }
        else
        {
            AddPattern(findings, all, "MISSING_LIBRARY", ModIssueSeverity.Critical,
                @"Invalid paths argument|contained no existing paths|No existing paths",
                "运行库文件不见了",
                "游戏启动时在 classpath 里找不到某个库文件，一般是 Forge 库缺了，或者被杀毒软件隔离了。",
                "重装或修一下 Forge，翻翻 libraries 目录，再把 .minecraft 加进杀毒白名单。",
                @"Invalid paths argument|contained no existing paths");
        }

        var moduleConflict = Regex.Match(all,
            @"java\.lang\.module\.ResolutionException:\s*Modules?\s+([^\s]+)\s+and\s+([^\s]+)\s+export package\s+([^\s]+)\s+to module\s+([^\s]+)");
        if (moduleConflict.Success)
        {
            var a = moduleConflict.Groups[1].Value;
            var b = moduleConflict.Groups[2].Value;
            var package = moduleConflict.Groups[3].Value;
            var target = moduleConflict.Groups[4].Value;
            var connector = all.Contains("Connector-", StringComparison.OrdinalIgnoreCase) ||
                            all.Contains("Sinytra", StringComparison.OrdinalIgnoreCase);
            findings.Add(new CrashFinding
            {
                Code = "MODULE_CONFLICT",
                Severity = ModIssueSeverity.Critical,
                Title = "两个 Mod 模块抢着导同一个包",
                Detail = $"模块 {a} 和 {b} 都往 {target} 里导了同一个包 {package}，Java 模块系统直接拒绝启动。\n" +
                         "这种情况通常出在 Forge 上用 Sinytra Connector 加载 Fabric 渲染 Mod 的时候。",
                Suggestion = $"先在 mods 文件夹里找到并删掉跟模块 {target} 对应的 Mod（它可能是走 Sinytra Connector 加载的 Fabric Mod）。\n" +
                             "如果目标模块是 sodium、embeddium 或 sodiumextras，就只留一个渲染器；不然就直接把它删了再试。\n" +
                             "还报错的话，把 Sinytra Connector 和依赖它的 Fabric Mod 一起拿掉，或者换成 Forge 原生版本。" +
                             (connector
                                 ? "\n日志里看到 Sinytra Connector 了：要是删完一个 Mod 又冒出另一个模块冲突，那多半是 Connector 整体不兼容，建议直接把 Connector 和依赖它的 Fabric Mod 都删了，或者换个 Fabric 实例。"
                                 : ""),
                Evidence = $"模块 {a} 和 {b} 重复导出 {package}；目标模块：{target}"
            });
        }
        else
        {
            AddPattern(findings, all, "MODULE_CONFLICT", ModIssueSeverity.Critical,
                @"java\.lang\.module\.ResolutionException|export package .* to module",
                "Mod 模块撞车了",
                "好几个 Mod 或加载器模块同时导出同一个 Java 包，模块系统不干了。",
                "先删最近装的渲染类 Mod；Forge 加 Sinytra Connector 的环境里，先看看 Sodium Extras、Embeddium、Sodium 是不是混着装在一起了。",
                @"java\.lang\.module\.ResolutionException|export package .* to module");
        }

        AddPattern(findings, all, "GRAPHICS", ModIssueSeverity.Warning,
            @"GLFW error|Failed to create window|Pixel format not accelerated|The driver does not appear to support OpenGL|EXCEPTION_ACCESS_VIOLATION|nvoglv|atio6axx|ig\d+icd|OpenGL (?:error|failed|context)",
            "显卡或 OpenGL 没初始化起来",
            "游戏开不出窗口，或者建不了图形上下文，可能是显卡驱动、远程桌面、双显卡切换，或者渲染 Mod 搞的。",
            "更新显卡驱动；笔记本切到独显；把 OptiFine、Sodium 这类渲染 Mod 先关了再试；尽量别在远程桌面里启动。",
            @"GLFW error|EXCEPTION_ACCESS_VIOLATION|Pixel format not accelerated");

        AddPattern(findings, all, "CORRUPT_JAR", ModIssueSeverity.Critical,
            @"ZipException|invalid CEN header|Error reading zip|zip END header not found|Invalid signature file",
            "Mod 或运行库文件坏了",
            "某个 jar 没下完整或者已经坏了，Java 读不出来。",
            "把对应的 Mod 或运行库重新下一次；顺便看看磁盘空间够不够、杀毒软件隔离区里有没有它。",
            @"ZipException|invalid CEN header|Error reading zip");

        AddPattern(findings, all, "ACCESS", ModIssueSeverity.Warning,
            @"AccessDeniedException|Permission denied|拒绝访问|The process cannot access the file",
            "文件被占着，或者没权限写",
            "游戏读不了或写不了配置、日志、Mod 文件，一般是杀毒软件、同步盘或者只读目录干的。",
            "把游戏目录挪出 OneDrive 这类同步盘；把启动器和 .minecraft 加进杀毒白名单；别放在 Program Files 底下跑。",
            @"AccessDeniedException|Permission denied|The process cannot access the file");

        AddPattern(findings, all, "FABRIC_INCOMPAT", ModIssueSeverity.Critical,
            @"Incompatible mod set!|A potential solution has been determined|incompatible mods|which is missing!",
            "Fabric 说这堆 Mod 凑不到一起",
            "Fabric Loader 发现缺前置或者版本冲突，一般会把具体是哪个 Mod 列在日志里。",
            "照着日志里列出的 Mod 名字对版本；先把 Fabric API 更新了，再一个个排查最近装的 Mod。",
            @"Incompatible mod set!|A potential solution has been determined");

        AddPattern(findings, all, "FORGE_DEP", ModIssueSeverity.Critical,
            @"Missing or unsupported mandatory dependencies|Missing dependencies|Mod ID: '",
            "Forge 发现缺了必须装的前置",
            "Forge 加载的时候发现某个 Mod 的 mandatory 依赖根本没装。",
            "按日志里的 Mod ID 把对应前置装上，或者把要它的那个 Mod 删了。",
            @"Missing or unsupported mandatory dependencies|Missing dependencies");

        AddPattern(findings, all, "FORGE_MOD_LOAD", ModIssueSeverity.Critical,
            @"ModLoadingException|Mod loading has failed|Loading errors encountered|InvalidModFileException|Invalid mod file|not a valid mod file|Missing coremod|Coremod .* (?:missing|failed)",
            "Forge 加载 Mod 没成功",
            "Forge 整理 Mod 列表时发现某个 jar 不像个有效 Mod、缺 coremod，或者加载器版本对不上。",
            "先把最近装的 Mod 拿掉；确认它是 Forge 版不是 Fabric 版；再翻翻 mods.toml 或 neoforge.mods.toml 完不完整。",
            @"ModLoadingException|Mod loading has failed|InvalidModFileException|not a valid mod file|Missing coremod");

        AddPattern(findings, all, "NATIVE_LIB", ModIssueSeverity.Critical,
            @"UnsatisfiedLinkError|no [\w.-]+ in java\.library\.path|Failed to locate library|Native library .* already loaded|java\.lang\.UnsatisfiedLinkError",
            "本地运行库或 Java 架构对不上",
            "游戏加载 LWJGL、OpenGL 或别的本地库时失败了，一般是 32 位 Java、natives 缺失，或者跟别的启动器混用了运行库。",
            "确认用的是 64 位 Java；去版本「修改」里把运行库补全；别把不同启动器的 natives 目录混着用。",
            @"UnsatisfiedLinkError|java\.library\.path|Failed to locate library");

        AddPattern(findings, all, "MOD_CONFIG", ModIssueSeverity.Critical,
            @"ConfigException|Failed to load config|Could not load config|NightConfig|Error loading config|TOML.*(?:parse|config)|JsonParseException.*config",
            "Mod 的配置文件坏了",
            "某个 Mod 的配置文件读不了，一般是版本更新后旧配置格式跟不上了。",
            "把 config 里对应 Mod 的配置文件删了再重启；不放心就先备份一份，让游戏重新生成。",
            @"ConfigException|Failed to load config|NightConfig|Error loading config");

        AddPattern(findings, all, "DATAPACK", ModIssueSeverity.Warning,
            @"Failed to load datapack|Couldn't parse pack\.mcmeta|pack\.mcmeta|Invalid pack format|DataPack.*(?:error|failed)|Failed to load pack",
            "数据包或资源包格式对不上",
            "pack.mcmeta 里的 pack_format 跟当前 Minecraft 版本对不上，或者数据包内容坏了。",
            "把最近加的数据包或资源包拿掉；确认 pack_format 跟游戏版本一致，或者换一个适配当前版本的。",
            @"Failed to load datapack|pack\.mcmeta|Invalid pack format|Failed to load pack");

        AddPattern(findings, all, "WORLD_CORRUPT", ModIssueSeverity.Critical,
            @"Region file .* is missing|Chunk .* is missing|Exception reading .*\.mca|RegionFile|corrupt chunk|Failed to load world|Level .* (?:corrupt|missing)|Error loading world",
            "存档或区域文件坏了",
            "存档里的区域文件缺了或者坏了，游戏读不了那个区块。",
            "先从 backups 里恢复存档；别直接删 region 文件；要是只在某个 Mod 更新后才出现，把那个 Mod 退回去，或者新建个世界试试。",
            @"Region file .* is missing|Chunk .* is missing|Exception reading .*\.mca|Failed to load world");

        AddPattern(findings, all, "NETWORK", ModIssueSeverity.Warning,
            @"UnknownHostException|ConnectException|SSLHandshakeException|Connection refused|Failed to connect|Connection timed out",
            "网连不上",
            "游戏或者登录服务连超时了、被拒了，可能是服务器离线，也可能是 DNS、代理或防火墙在拦。",
            "看看服务器地址和端口填对没有；把代理或 VPN 关了再试；确认防火墙没拦 Java。",
            @"UnknownHostException|ConnectException|SSLHandshakeException|Connection refused|Connection timed out");

        AddPattern(findings, all, "AUTH_SESSION", ModIssueSeverity.Warning,
            @"AuthenticationException|Invalid session|Failed to login: Invalid session|Multiplayer login failed|Failed to verify username",
            "登录状态过期了",
            "账号令牌或者会话已经失效了，常见于切过账号、很久没启动，或者服务端开了正版验证。",
            "重新登一下账号再启动；确认服务端的 online-mode 跟客户端账号类型对得上。",
            @"Invalid session|Failed to login: Invalid session|AuthenticationException");

        // 从崩溃报告里提取 Suspected Mods
        var suspected = new List<string>();
        if (hasCrash)
        {
            var sm = Regex.Match(crashText!, @"Suspected Mods:\s*(.+)");
            if (sm.Success)
            {
                foreach (var part in sm.Groups[1].Value.Split(','))
                {
                    var name = part.Trim();
                    if (name.Length > 0 && !name.Equals("unknown", StringComparison.OrdinalIgnoreCase)) suspected.Add(name);
                }
            }
        }

        // Mod 目录扫描
        ModScanReport? mods = null;
        if (includeMods)
        {
            try
            {
                mods = ModScanner.Scan(Path.Combine(gameDir, "mods"), loader, mcVersion);
                foreach (var issue in mods.Issues.Where(i => i.Severity == ModIssueSeverity.Critical).Take(20))
                {
                    if (findings.Any(f => f.Code == issue.Code && f.Title == issue.Title)) continue;
                    findings.Add(new CrashFinding
                    {
                        Severity = issue.Severity,
                        Code = "MODS_" + issue.Code,
                        Title = issue.Title,
                        Detail = issue.Detail,
                        Suggestion = issue.Suggestion,
                        Files = issue.Files,
                        ModIds = issue.ModIds
                    });
                }
            }
            catch (Exception ex) { Log.Warn("扫描 Mod 失败：" + ex.Message); }
        }

        // 堆栈中出现的 Mod 文件名 / ID
        if (mods is not null)
        {
            foreach (var mod in mods.Mods.Where(m => m.Enabled && !m.Bundled))
            {
                var stem = Path.GetFileNameWithoutExtension(mod.FileName);
                if (stem.Length >= 4 && all.Contains(stem, StringComparison.OrdinalIgnoreCase))
                    suspected.Add(mod.Display);
            }
        }
        suspected = suspected.Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList();
        if (suspected.Count > 0)
        {
            findings.Insert(0, new CrashFinding
            {
                Severity = ModIssueSeverity.Info,
                Code = "SUSPECTED_MODS",
                Title = hasCrash ? "崩溃信息里点名的 Mod" : "日志里点名的 Mod",
                Detail = string.Join("、", suspected),
                Suggestion = "这些 Mod 跟日志脱不了干系，排查先从它们下手。"
            });
        }

        // 没有崩溃报告时，latest.log 里的 LinkageError / Mixin 报错可能被 Mod 捕获，不应全部标记为致命。
        if (!hasCrash)
        {
            findings = findings.Select(f =>
                f.Severity == ModIssueSeverity.Critical && f.Code is "LINKAGE" or "MIXIN" or "FABRIC_INCOMPAT"
                    ? new CrashFinding
                    {
                        Severity = ModIssueSeverity.Warning,
                        Code = f.Code,
                        Title = f.Title,
                        Detail = f.Detail + "（日志里看到了，但这次没生成崩溃报告，可能早被 Mod 自己吃掉了。）",
                        Suggestion = f.Suggestion,
                        Evidence = f.Evidence,
                        Files = f.Files,
                        ModIds = f.ModIds
                    }
                    : f).ToList();
        }

        if (hasCrash && findings.Count == 0)
        {
            findings.Add(new CrashFinding
            {
                Severity = ModIssueSeverity.Critical,
                Code = "CRASH_UNKNOWN",
                Title = "游戏崩了，但没对上号",
                Detail = string.IsNullOrEmpty(description) ? "崩溃报告里没留下能看懂的描述。" : description,
                Suggestion = "打开崩溃报告看第一个 Caused by；把最近装的 Mod 拿掉试试，或者把日志发到社区让人帮忙看看。",
                Files = crashFile is null ? new List<string>() : new List<string> { crashFile }
            });
        }

        var summary = hasCrash
            ? (findings.FirstOrDefault(f => f.Severity == ModIssueSeverity.Critical)?.Title ?? "确实崩了，但没看出个所以然")
            : (findings.Count > 0 ? findings[0].Title : "没找到崩溃记录");
        if (hasCrash && !string.IsNullOrEmpty(description)) summary = description;

        return new CrashAnalysis
        {
            VersionId = versionId,
            HasCrash = hasCrash,
            CrashFile = crashFile,
            LogFile = logFile,
            Summary = summary,
            Description = description,
            Findings = findings,
            Mods = mods
        };
    }

    private static string? FindCrashFile(string gameDir, DateTime? sinceUtc)
    {
        try
        {
            var dir = Path.Combine(gameDir, "crash-reports");
            if (!Directory.Exists(dir)) return null;
            var files = Directory.EnumerateFiles(dir, "crash-*.txt")
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList();
            if (sinceUtc is not null)
                return files.FirstOrDefault(f => f.LastWriteTimeUtc >= sinceUtc.Value.AddSeconds(-5))?.FullName;
            return files.FirstOrDefault()?.FullName;
        }
        catch { return null; }
    }

    private static string? FindLatestLog(string gameDir)
    {
        try
        {
            var latest = Path.Combine(gameDir, "logs", "latest.log");
            if (File.Exists(latest)) return latest;
            var dir = Path.Combine(gameDir, "logs");
            if (!Directory.Exists(dir)) return null;
            return Directory.EnumerateFiles(dir, "*.log")
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault()?.FullName;
        }
        catch { return null; }
    }

    private static string? ReadTail(string? path, int maxBytes)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = fs.Length;
            var take = (int)Math.Min(maxBytes, length);
            fs.Seek(-take, SeekOrigin.End);
            var buffer = new byte[take];
            var read = 0;
            while (read < take)
            {
                var n = fs.Read(buffer, read, take - read);
                if (n <= 0) break;
                read += n;
            }
            var text = Encoding.UTF8.GetString(buffer, 0, read);
            if (text.Contains('\uFFFD'))
            {
                try { text = Encoding.GetEncoding(936).GetString(buffer, 0, read); } catch { }
            }
            return text;
        }
        catch { return null; }
    }

    private static void AddPattern(List<CrashFinding> list, string text, string code, ModIssueSeverity severity,
        string pattern, string title, string detail, string suggestion, string evidencePattern)
    {
        if (string.IsNullOrEmpty(text)) return;
        Match m;
        try { m = Regex.Match(text, pattern, RegexOptions.IgnoreCase | RegexOptions.Multiline); }
        catch { return; }
        if (!m.Success) return;
        var evidence = ExtractEvidence(text, evidencePattern);
        list.Add(new CrashFinding
        {
            Severity = severity,
            Code = code,
            Title = title,
            Detail = detail,
            Suggestion = suggestion,
            Evidence = evidence
        });
    }

    private static void AddDependencyFindings(List<CrashFinding> list, string text, LoaderKind loader)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (!Regex.IsMatch(text, @"Missing or unsupported mandatory dependencies|requires .* which is missing|Missing dependency",
                RegexOptions.IgnoreCase)) return;
        var ids = Regex.Matches(text, @"Mod ID:\s*'?([A-Za-z0-9_\-\.]+)'?")
            .Select(m => m.Groups[1].Value)
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(6).ToList();
        var fabricOnForge = (loader is LoaderKind.Forge or LoaderKind.NeoForge) &&
                            ids.Any(id => id.Equals("fabric_api", StringComparison.OrdinalIgnoreCase) ||
                                          id.Equals("connectormod", StringComparison.OrdinalIgnoreCase) ||
                                          id.Equals("fabricloader", StringComparison.OrdinalIgnoreCase));
        var detail = ids.Count > 0
            ? "日志里点到的前置 Mod ID：" + string.Join("、", ids)
            : "日志里说某个 Mod 缺了必须装的前置。";
        list.Add(new CrashFinding
        {
            Severity = ModIssueSeverity.Critical,
            Code = fabricOnForge ? "FABRIC_ON_FORGE" : "MISSING_DEPENDENCY",
            Title = fabricOnForge ? "Fabric Mod 缺了 Connector 或 Fabric API" : "前置 Mod 没装",
            Detail = fabricOnForge
                ? detail + "\n现在跑的是 Forge，可日志里的 Mod 要的是 Fabric API 或 Sinytra Connector。"
                : detail,
            Suggestion = fabricOnForge
                ? "这些是 Fabric Mod，光把 jar 丢进 Forge 的 mods 文件夹可不行。\n" +
                  "要么把对应的 Fabric Mod 删掉（比如 Continuity），要么装好版本对得上的 Sinytra Connector 和 Fabric API；更省心的办法是干脆用 Fabric 实例。"
                : "把对应前置装上（注意跟游戏、加载器版本对得上）；要是已经装了，看看是不是被禁用了，或者版本范围对不上。",
            Evidence = ExtractEvidence(text, @"Missing or unsupported mandatory dependencies|Mod ID: '"),
            ModIds = ids
        });
    }

    private static string ExtractEvidence(string text, string pattern)
    {
        try
        {
            var m = Regex.Match(text, pattern, RegexOptions.IgnoreCase | RegexOptions.Multiline);
            if (!m.Success) return "";
            var start = Math.Max(0, text.LastIndexOf('\n', m.Index) + 1);
            var end = text.IndexOf('\n', m.Index);
            if (end < 0) end = Math.Min(text.Length, start + 300);
            var line = text[start..end].Trim();
            return line.Length > 400 ? line[..400] : line;
        }
        catch { return ""; }
    }
}
