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
            "内存不足",
            "游戏内存分配失败，通常因需求超过 -Xmx 上限。",
            "请在版本「修改」中调大内存，确认使用 64 位 Java。8G 仍溢出时，请排查内存泄漏 Mod。",
            @"OutOfMemoryError|Java heap space");

        AddPattern(findings, all, "JAVA_VERSION", ModIssueSeverity.Critical,
            @"UnsupportedClassVersionError|class file version \d+|requires Java \d+|Java \d+ .*not supported|Only Java \d+",
            "Java 版本不匹配",
            "当前 Java 无法运行此 Minecraft、加载器或 Mod。",
            "请在版本「修改」中切换 Java：1.16.5 及以下用 Java 8，1.17 用 16 或 17，1.18 至 1.20.4 用 17，1.20.5 起用 21。",
            @"UnsupportedClassVersionError|class file version|requires Java");

        AddDependencyFindings(findings, all, loader);
        AddPattern(findings, all, "MOD_DUPLICATE", ModIssueSeverity.Critical,
            @"Duplicate mods|duplicate mod|Found duplicate mods|DuplicateModsFoundException|duplicate Mod ID",
            "Mod 重复安装",
            "同一 Mod 或 Mod ID 存在多个文件，加载器将拒绝启动。",
            "打开 mods 文件夹，仅保留一个版本；核对 .jar 与 .jar.disabled 是否同时存在。",
            @"Duplicate mods|DuplicateModsFoundException|duplicate mod");

        AddPattern(findings, all, "MIXIN", ModIssueSeverity.Critical,
            @"Mixin apply failed|MixinApplyError|Critical injection failure|MixinTransformerError|org\.spongepowered\.asm\.mixin.*(?:failed|error)",
            "Mixin 注入失败",
            "某 Mod 的 Mixin 与游戏或其他 Mod 冲突，常因版本不匹配或同时安装两个优化 Mod。",
            "请先移除最近安装的 Mod，核对它与 Minecraft 及加载器版本是否匹配；不要混装 OptiFine 与 Sodium。",
            @"Mixin apply failed|Critical injection failure|MixinApplyError");

        // Mixin 的 "Error loading class: xxx (ClassNotFoundException)" 是可选兼容类的正常探测，游戏照常启动，不能算调用了坏类
        var linkageText = Regex.Replace(all, @"(?m)^.*Error loading class:.*$", "");
        AddPattern(findings, linkageText, "LINKAGE", ModIssueSeverity.Critical,
            @"NoSuchMethodError|NoClassDefFoundError|ClassNotFoundException|IncompatibleClassChangeError|AbstractMethodError|NoSuchFieldError",
            "调用了不存在的类或方法",
            "某 Mod 调用了不存在的类或方法，通常因 Mod 与游戏、加载器或前置版本不匹配。",
            "请根据下方堆栈定位该 Mod，更新或移除；核对前置 Mod 与游戏版本是否匹配。",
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
                Title = "运行库文件缺失",
                Detail = "启动器加入 classpath 的库文件不存在。\n" +
                         (path.Length > 0 ? "缺失路径：" + path + "\n" : "") +
                         "通常因 Forge 库被删除、被杀毒软件隔离或未下载完整。",
                Suggestion = "请在版本「修改」中重装或修复 Forge，并核对 libraries 下该文件。将 .minecraft 与 Java 加入杀毒白名单。",
                Evidence = path.Length > 400 ? path[..400] : path
            });
        }
        else
        {
            AddPattern(findings, all, "MISSING_LIBRARY", ModIssueSeverity.Critical,
                @"Invalid paths argument|contained no existing paths|No existing paths",
                "运行库文件缺失",
                "启动时在 classpath 中找不到库文件，通常因 Forge 库缺失或被隔离。",
                "重装或修复 Forge，核对 libraries 目录，并将 .minecraft 加入杀毒白名单。",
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
                Title = "Mod 模块导出包冲突",
                Detail = $"模块 {a} 与 {b} 均向 {target} 导出包 {package}，Java 模块系统拒绝启动。\n" +
                         "此问题通常出现在 Forge 通过 Sinytra Connector 加载 Fabric 渲染 Mod 时。",
                Suggestion = $"请在 mods 文件夹中找到并移除模块 {target} 对应的 Mod（可能为 Sinytra Connector 加载的 Fabric Mod）。\n" +
                             "若目标模块为 sodium、embeddium 或 sodiumextras，仅保留一个渲染器；否则移除后重试。\n" +
                             "若仍报错，请移除 Sinytra Connector 及依赖它的 Fabric Mod，或改用 Forge 原生版。" +
                             (connector
                                 ? "\n检测到 Sinytra Connector：若移除后仍有模块冲突，多为 Connector 整体不兼容；建议移除 Connector 及依赖它的 Fabric Mod，或改用 Fabric 实例。"
                                 : ""),
                Evidence = $"模块 {a} 和 {b} 重复导出 {package}；目标模块：{target}"
            });
        }
        else
        {
            AddPattern(findings, all, "MODULE_CONFLICT", ModIssueSeverity.Critical,
                @"java\.lang\.module\.ResolutionException|export package .* to module",
                "Mod 模块冲突",
                "多个 Mod 或加载器模块同时导出同一 Java 包，模块系统拒绝启动。",
                "请先移除最近安装的渲染类 Mod；在 Forge 搭配 Sinytra Connector 时，核对 Sodium Extras、Embeddium 与 Sodium 是否混装。",
                @"java\.lang\.module\.ResolutionException|export package .* to module");
        }

        AddPattern(findings, all, "GRAPHICS", ModIssueSeverity.Warning,
            @"GLFW error|Failed to create window|Pixel format not accelerated|The driver does not appear to support OpenGL|EXCEPTION_ACCESS_VIOLATION|OpenGL (?:error|failed)|Failed to (?:initialize|create|start).*OpenGL|Could not initialize OpenGL",
            "显卡或 OpenGL 初始化失败",
            "无法创建窗口或图形上下文，可能因显卡驱动、远程桌面、双显卡或渲染 Mod。",
            "请更新显卡驱动，笔记本切换独显，避免使用远程桌面；暂时禁用 OptiFine、Sodium 等渲染 Mod。",
            @"GLFW error|EXCEPTION_ACCESS_VIOLATION|Pixel format not accelerated");

        AddPattern(findings, all, "CORRUPT_JAR", ModIssueSeverity.Critical,
            @"ZipException|invalid CEN header|Error reading zip|zip END header not found|Invalid signature file",
            "Mod 或运行库文件损坏",
            "某 jar 下载不完整或已损坏，Java 无法读取。",
            "请重新下载对应 Mod 或运行库，并检查磁盘空间与杀毒软件隔离区。",
            @"ZipException|invalid CEN header|Error reading zip");

        AddPattern(findings, all, "ACCESS", ModIssueSeverity.Warning,
            @"AccessDeniedException|Permission denied|拒绝访问|The process cannot access the file",
            "文件被占用或无写入权限",
            "游戏无法读写配置、日志或 Mod 文件，通常因杀毒软件、同步盘或只读目录。",
            "请将游戏目录移出 OneDrive 等同步盘，勿置于 Program Files 下；将启动器与 .minecraft 加入杀毒白名单。",
            @"AccessDeniedException|Permission denied|The process cannot access the file");

        AddPattern(findings, all, "FABRIC_INCOMPAT", ModIssueSeverity.Critical,
            @"Incompatible mod set!|A potential solution has been determined|incompatible mods|which is missing!",
            "Fabric 检测到 Mod 不兼容",
            "Fabric Loader 检测到缺失前置或版本冲突，具体 Mod 通常列于日志中。",
            "请按日志列出的 Mod 名称核对版本，先更新 Fabric API，再逐一排查最近安装的 Mod。",
            @"Incompatible mod set!|A potential solution has been determined");

        AddPattern(findings, all, "FORGE_DEP", ModIssueSeverity.Critical,
            @"Missing or unsupported mandatory dependencies|Missing dependencies|Mod ID: '",
            "Forge 检测到缺失必需前置",
            "Forge 加载时检测到某 Mod 的必需依赖未安装。",
            "请按日志中的 Mod ID 安装对应前置，或移除依赖它的 Mod。",
            @"Missing or unsupported mandatory dependencies|Missing dependencies");

        AddPattern(findings, all, "FORGE_MOD_LOAD", ModIssueSeverity.Critical,
            @"ModLoadingException|Mod loading has failed|Loading errors encountered|InvalidModFileException|Invalid mod file|not a valid mod file|Missing coremod|Coremod .* (?:missing|failed)",
            "Forge 加载 Mod 失败",
            "Forge 加载时检测到 jar 无效、缺失 coremod 或加载器版本不匹配。",
            "请先移除最近安装的 Mod，确认其为 Forge 版而非 Fabric 版，并核对 mods.toml 或 neoforge.mods.toml 是否完整。",
            @"ModLoadingException|Mod loading has failed|InvalidModFileException|not a valid mod file|Missing coremod");

        AddPattern(findings, all, "NATIVE_LIB", ModIssueSeverity.Critical,
            @"UnsatisfiedLinkError|no [\w.-]+ in java\.library\.path|Failed to locate library|Native library .* already loaded|java\.lang\.UnsatisfiedLinkError",
            "本地运行库或 Java 架构不匹配",
            "加载 LWJGL、OpenGL 等本地库失败，通常因 32 位 Java、natives 缺失或混用启动器运行库。",
            "请确认使用 64 位 Java，在版本「修改」中补全运行库，勿混用不同启动器的 natives 目录。",
            @"UnsatisfiedLinkError|java\.library\.path|Failed to locate library");

        AddPattern(findings, all, "MOD_CONFIG", ModIssueSeverity.Critical,
            @"ConfigException|Failed to load config|Could not load config|NightConfig|Error loading config|TOML.*(?:parse|config)|JsonParseException.*config",
            "Mod 配置文件损坏",
            "某 Mod 的配置文件无法读取，通常因版本更新后格式不兼容。",
            "请移除 config 中对应 Mod 的配置文件后重启；建议先备份，由游戏重新生成。",
            @"ConfigException|Failed to load config|NightConfig|Error loading config");

        AddPattern(findings, all, "DATAPACK", ModIssueSeverity.Warning,
            @"Failed to load datapack|Couldn't parse pack\.mcmeta|pack\.mcmeta|Invalid pack format|DataPack.*(?:error|failed)|Failed to load pack",
            "数据包或资源包格式不匹配",
            "pack.mcmeta 的 pack_format 与当前 Minecraft 版本不匹配，或数据包内容损坏。",
            "请移除最近添加的数据包或资源包，核对 pack_format 与游戏版本，或更换适配版本。",
            @"Failed to load datapack|pack\.mcmeta|Invalid pack format|Failed to load pack");

        AddPattern(findings, all, "WORLD_CORRUPT", ModIssueSeverity.Critical,
            @"Region file .* is missing|Chunk .* is missing|Exception reading .*\.mca|RegionFile|corrupt chunk|Failed to load world|Level .* (?:corrupt|missing)|Error loading world",
            "存档或区域文件损坏",
            "存档的区域文件缺失或损坏，游戏无法读取该区块。",
            "请先从 backups 恢复存档，勿直接删除 region 文件；若仅在 Mod 更新后出现，请回退该 Mod。",
            @"Region file .* is missing|Chunk .* is missing|Exception reading .*\.mca|Failed to load world");

        AddPattern(findings, all, "NETWORK", ModIssueSeverity.Warning,
            @"UnknownHostException|ConnectException|SSLHandshakeException|Connection refused|Failed to connect|Connection timed out",
            "网络连接失败",
            "连接登录服务超时或被拒绝，可能因服务器离线、DNS、代理或防火墙拦截。",
            "请核对服务器地址与端口，关闭代理或 VPN 后重试，并确认防火墙未拦截 Java。",
            @"UnknownHostException|ConnectException|SSLHandshakeException|Connection refused|Connection timed out");

        AddPattern(findings, all, "AUTH_SESSION", ModIssueSeverity.Warning,
            @"AuthenticationException|Invalid session|Failed to login: Invalid session|Multiplayer login failed|Failed to verify username",
            "登录状态已过期",
            "账号令牌或会话已失效，可能因切换账号、久未启动或服务端正版验证。",
            "请重新登录账号后启动，并确认服务端 online-mode 与客户端账号类型匹配。",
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

        // 记一下日志本身有没有扫出东西：没有崩溃、也没有日志报错时，就不必把“日志里出现过名字的 Mod”当成提示挂上去
        var logFindingCount = findings.Count;

        // Mod 目录扫描
        ModScanReport? mods = null;
        if (includeMods)
        {
            try
            {
                mods = ModScanner.Scan(Path.Combine(gameDir, "mods"), loader, mcVersion);
                foreach (var issue in mods.Issues.Where(i => i.Severity == ModIssueSeverity.Critical).Take(20))
                {
                    if (findings.Any(f => f.Title == issue.Title && f.Detail == issue.Detail)) continue;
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
        if (suspected.Count > 0 && (hasCrash || logFindingCount > 0))
        {
            findings.Insert(0, new CrashFinding
            {
                Severity = ModIssueSeverity.Info,
                Code = "SUSPECTED_MODS",
                Title = hasCrash ? "崩溃信息涉及的 Mod" : "日志涉及的 Mod",
                Detail = string.Join("、", suspected),
                Suggestion = "这些 Mod 与日志相关，请优先排查。"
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
                        Detail = f.Detail + "（日志中有相关记录，但本次未生成崩溃报告，可能已被 Mod 捕获。）",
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
                Title = "崩溃原因未识别",
                Detail = string.IsNullOrEmpty(description) ? "崩溃报告未包含可识别的描述。" : description,
                Suggestion = "请查看崩溃报告首个 Caused by；移除最近安装的 Mod 后重试，或附日志向社区求助。",
                Files = crashFile is null ? new List<string>() : new List<string> { crashFile }
            });
        }

        // 同一问题可能从日志和 Mod 扫描各来一遍，按内容再兜底去重一次
        findings = findings.GroupBy(f => (f.Code, f.Title, f.Detail)).Select(g => g.First()).ToList();

        var summary = hasCrash
            ? (findings.FirstOrDefault(f => f.Severity == ModIssueSeverity.Critical)?.Title ?? "已确认崩溃，原因未识别")
            : (findings.FirstOrDefault(f => f.Severity == ModIssueSeverity.Critical)?.Title
               ?? findings.FirstOrDefault(f => f.Severity == ModIssueSeverity.Warning)?.Title
               ?? "未找到崩溃记录");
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
            ? "日志中的前置 Mod ID：" + string.Join("、", ids)
            : "日志显示某 Mod 缺失必需前置。";
        list.Add(new CrashFinding
        {
            Severity = ModIssueSeverity.Critical,
            Code = fabricOnForge ? "FABRIC_ON_FORGE" : "MISSING_DEPENDENCY",
            Title = fabricOnForge ? "Fabric Mod 缺失 Connector 或 Fabric API" : "前置 Mod 未安装",
            Detail = fabricOnForge
                ? detail + "\n当前运行的是 Forge，但日志中的 Mod 需要 Fabric API 或 Sinytra Connector。"
                : detail,
            Suggestion = fabricOnForge
                ? "这些是 Fabric Mod，仅放入 Forge 的 mods 文件夹无法运行。\n" +
                  "请移除对应的 Fabric Mod（例如 Continuity），或安装版本匹配的 Sinytra Connector 与 Fabric API；也可改用 Fabric 实例。"
                : "请安装版本匹配的前置；若已安装，请核对是否被禁用或版本范围不符。",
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
