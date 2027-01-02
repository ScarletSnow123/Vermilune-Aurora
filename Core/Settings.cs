using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vermilune.Core;

public sealed class AccountSettings
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "offline"; // offline | microsoft | yggdrasil
    public string Name { get; set; } = "Player";
    public string Uuid { get; set; } = "";
    public string SkinUrl { get; set; } = "";
    public string CapeUrl { get; set; } = "";
    public bool CapeEnabled { get; set; }
    public string SkinModel { get; set; } = "classic";
    public DateTime LastSkinUploadUtc { get; set; }
    public string Xuid { get; set; } = "";
    public string YggdrasilServer { get; set; } = "";
    public string YggdrasilLoginName { get; set; } = "";
    public string NideServer { get; set; } = "";
    public string NideLoginName { get; set; } = "";
    public List<YggdrasilCharacter> YggdrasilCharacters { get; set; } = new();
    public string RefreshTokenProtected { get; set; } = "";
    public string ClientTokenProtected { get; set; } = "";
    public string AccessTokenProtected { get; set; } = "";
    public DateTime AccessTokenExpiresUtc { get; set; }
    public DateTime LastLoginUtc { get; set; }

    [JsonIgnore] public bool IsMicrosoft => string.Equals(Type, "microsoft", StringComparison.OrdinalIgnoreCase);
    [JsonIgnore] public bool IsYggdrasil => string.Equals(Type, "yggdrasil", StringComparison.OrdinalIgnoreCase);
    [JsonIgnore] public bool IsNide => string.Equals(Type, "nide", StringComparison.OrdinalIgnoreCase);
    [JsonIgnore] public bool IsOnline => IsMicrosoft || IsYggdrasil || IsNide;
    [JsonIgnore] public bool HasCachedSession => IsMicrosoft && !string.IsNullOrEmpty(RefreshTokenProtected);

    public AccountSettings Clone() => (AccountSettings)MemberwiseClone();
}

public sealed class RecentEntry
{
    public string Id { get; set; } = "";
    public DateTime LastPlayedUtc { get; set; }
}

public sealed class HomeCardOffset
{
    public double X { get; set; }
    public double Y { get; set; }
}

public sealed class HomeCardStyle
{
    public double Rotation { get; set; }
    public double Scale { get; set; } = 1;
    public double FontScale { get; set; } = 1;
    public double Opacity { get; set; } = 1;
}

public sealed class HomeWidgetConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Type { get; set; } = "clock";
    public double X { get; set; } = 420;
    public double Y { get; set; } = 120;
    public double Width { get; set; } = 280;
    public string Data { get; set; } = "";
    public bool Visible { get; set; } = true;
}

public sealed class AppSettings
{
    public string MinecraftDir { get; set; } = "";
    public string LastVersion { get; set; } = "";
    public string Accent { get; set; } = "#8FD6B4";
    /// <summary>界面字体族；空表示用默认（Segoe UI Variable Display + 微软雅黑）。</summary>
    public string UiFont { get; set; } = "";
    /// <summary>左侧导航栏的不透明度，0.2 - 1。</summary>
    public double RailOpacity { get; set; } = 1;
    /// <summary>导航栏背景色。</summary>
    public string RailBackground { get; set; } = "#0E1013";
    /// <summary>导航栏文字颜色。</summary>
    public string RailTextColor { get; set; } = "#9AA8B0";
    /// <summary>导航栏图标颜色。</summary>
    public string RailIconColor { get; set; } = "#9AA8B0";
    /// <summary>头像渲染风格：minimal（正面）或 side（侧面）。</summary>
    public string AvatarStyle { get; set; } = "minimal";
    /// <summary>界面底色不透明度，0.25 - 1.0。</summary>
    public double UiOpacity { get; set; } = 0.96;
    public string MultiplayerRoom { get; set; } = "";
    public string MultiplayerSecret { get; set; } = "";
    public string MultiplayerIp { get; set; } = "10.126.126.1";
    public string MultiplayerPublicNode { get; set; } = "tcp://easytier-us.slarker.me:11010,tcp://225284.xyz:11010";
    public int ServerMemoryMb { get; set; } = 2048;
    public int ServerPort { get; set; } = 25565;
    public bool UseFrp { get; set; }
    public string FrpProvider { get; set; } = "openfrp";
    public string OpenFrpToken { get; set; } = "";
    public string OpenFrpTunnelId { get; set; } = "";
    public string OpenFrpAddress { get; set; } = "";
    public string FrpServer { get; set; } = "";
    public int FrpServerPort { get; set; } = 7000;
    public string FrpToken { get; set; } = "";
    public int FrpRemotePort { get; set; } = 25565;

    public string BackgroundMode { get; set; } = "default"; // default | custom | wallpaper
    public string BackgroundImage { get; set; } = "";
    public double BackgroundImageOpacity { get; set; } = 0.34;
    /// <summary>左侧黑色渐变的过渡位置（0-100），0 靠左、100 靠右。</summary>
    public double BackgroundFilterOpacity { get; set; } = 70;
    /// <summary>右侧黑色渐变的过渡位置（0-100），0 靠右、100 靠左。</summary>
    public double BackgroundFilterRightOpacity { get; set; } = 40;
    public bool RandomCustomBackground { get; set; } = true;
    /// <summary>场景类壁纸是否播放自带的低清 preview.gif；关闭时使用拆包高清静帧。</summary>
    public bool WallpaperSceneAnimated { get; set; }

    /// <summary>启动游戏前自动把源实例的数据同步到当前实例。</summary>
    public bool AutoSyncData { get; set; }
    public string SyncSourceVersionId { get; set; } = "";
    public int SyncOptionsScope { get; set; } = (int)GameSettingsScope.Keybinds;
    public bool SyncXaero { get; set; }
    public bool SyncJourneyMap { get; set; }
    public bool SyncShaderpacks { get; set; }
    public List<string> SyncCustomPaths { get; set; } = new();
    /// <summary>自动检测出来、并且勾选要同步的相对路径。</summary>
    public List<string> SyncDetectedPaths { get; set; } = new();
    /// <summary>动画强度：off / smooth / fancy。</summary>
    public string AnimationMode { get; set; } = "smooth";

    /// <summary>页面切换时使用 BitmapCache / 模糊等高级效果；默认关闭以降低显存和内存占用。</summary>
    public bool EnableVisualEffects { get; set; }
    /// <summary>高级模糊过渡时长，0 - 1000ms，默认 420ms。</summary>
    public int BlurDelayMs { get; set; } = 420;

    /// <summary>界面动画帧率：30 / 60 / 120，重启后生效（WPF 动画时钟上限，高于屏幕刷新率没有意义）。</summary>
    public int UiFrameRate { get; set; } = 60;

    /// <summary>动态壁纸帧率：15（省电）/ 30 / 60；原生档不受这三个值限制。</summary>
    public int WallpaperFrameRate { get; set; } = 30;
    /// <summary>动态壁纸帧率选择“原生”：视频/网页壁纸按抓帧上限运行，默认开启。</summary>
    public bool WallpaperFrameRateNative { get; set; } = true;

    /// <summary>性能模式：关闭窗口透明/圆角，让 WPF 走硬件合成，动画更顺；重启后生效。</summary>
    public bool PerformanceMode { get; set; }
    /// <summary>调试设置：是否在下载页显示「安装器」页签，默认藏起来。</summary>
    public bool ShowInstallerTab { get; set; }
    /// <summary>开发者选项：恢复旧版黄黑终末地风格（固定黄色、黄色选中块、蓝图网格）。</summary>
    public bool LegacyEndfieldUi { get; set; }
    public string FeaturedImage { get; set; } = "";
    public string FeaturedTitle { get; set; } = "Vermilune 1.3分支";
    public string FeaturedSubtitle { get; set; } = "这卡片随便改，想写啥写啥";
    public string FeaturedTitleColor { get; set; } = "";
    public string FeaturedSubtitleColor { get; set; } = "";
    public bool ShowHomeQuick { get; set; } = true;
    public bool ShowHomeRecent { get; set; } = true;
    public bool ShowHomeSkin { get; set; } = true;
    public bool ShowHomeLog { get; set; } = true;
    public bool ShowHomeFeatured { get; set; } = true;
    public bool ShowHomeStats { get; set; } = true;
    public bool ShowHome3D { get; set; } = true;
    public string HomeLayout { get; set; } = "modern";
    public bool ShowCardBorders { get; set; } = true;
    public Dictionary<string, HomeCardOffset> HomeOffsets { get; set; } = new();
    public List<HomeWidgetConfig> HomeWidgets { get; set; } = new();
    public Dictionary<string, HomeCardStyle> HomeStyles { get; set; } = new();
    public string JavaPath { get; set; } = "";
    public int MemoryMb { get; set; } = 4096;
    public bool VersionIsolation { get; set; } = true;
    public bool CloseAfterLaunch { get; set; }
    public string GameWindowTitle { get; set; } = "";
    public string CustomInfo { get; set; } = "";
    public string LauncherVisibility { get; set; } = "keep";
    public string ProcessPriority { get; set; } = "normal";
    public string WindowSize { get; set; } = "default";
    public string IpProtocol { get; set; } = "default";
    public bool ShowLogPanel { get; set; } = true;
    public bool OptimizeJvm { get; set; } = true;
    public string DownloadSource { get; set; } = "auto"; // auto | official | bmclapi
    public string CurseForgeApiKey { get; set; } = "";
    /// <summary>镜像请求是否绕过系统代理。开着 Clash / V2Ray 时关闭可能返回 502。</summary>
    public bool CurseForgeMirrorBypassProxy { get; set; } = true;
    public string CurseForgeProxyUrl { get; set; } = "";
    public string CurseForgeProxyToken { get; set; } = "";
    public const string DefaultMicrosoftClientId = "c36a9fb6-4f2a-41ff-90bd-ae7cc92031eb";
    public string MicrosoftClientId { get; set; } = Environment.GetEnvironmentVariable("VERMILUNE_MS_CLIENT_ID") ?? DefaultMicrosoftClientId;
    public string SkinPath { get; set; } = "";
    public string CapePath { get; set; } = "";
    public bool SkinSlim { get; set; }
    public bool? SkinModelOverride { get; set; }
    public string UiThemeMode { get; set; } = "dark";
    public bool ThemeCustomSeeded { get; set; }
    /// <summary>主页头像框样式：circle / square / rounded / custom。</summary>
    public string HomeAvatarShape { get; set; } = "circle";
    /// <summary>“圆角”时的圆角半径，按头像尺寸的百分比 0-50。</summary>
    public double HomeAvatarRadius { get; set; } = 20;
    /// <summary>自定义头像图片的文件名（数据目录 avatars 下），空表示还没选。</summary>
    public string HomeAvatarImage { get; set; } = "";
    /// <summary>自定义头像的 base64 备份，文件丢了也能恢复。</summary>
    public string HomeAvatarImageData { get; set; } = "";
    /// <summary>自定义头像的框形：circle / square。</summary>
    public string HomeAvatarCustomShape { get; set; } = "square";

    // 自定义主题：默认就是浅色模式那一套颜色，切到“自定义”时才生效
    public string CustomWindowBg { get; set; } = "#F4F6F7";
    public string CustomSurface { get; set; } = "#FFFFFF";
    public string CustomSurface2 { get; set; } = "#EEF1F3";
    public string CustomSurface3 { get; set; } = "#E3E8EB";
    public string CustomStroke { get; set; } = "#22000000";
    public string CustomStrokeStrong { get; set; } = "#3D000000";
    public string CustomBarBg { get; set; } = "#FFFFFF";
    public string CustomTopBarBg { get; set; } = "#ECEBE5";
    public string CustomBackdropTint { get; set; } = "#B3FFFFFF";
    public string CustomTitleText { get; set; } = "#1B2126";
    public string CustomSubText { get; set; } = "#566269";
    public string CustomBodyText { get; set; } = "#24292D";
    public string CustomMutedText { get; set; } = "#7C8991";
    public string CustomLogBg { get; set; } = "#F7F9FA";
    public string CustomLogText { get; set; } = "#2C3438";
    public string CustomSplashBg { get; set; } = "#FFFFFF";
    public string CustomSplashTitle { get; set; } = "#1B2126";
    public string CustomSplashText { get; set; } = "#5A666E";
    public bool AutoAnalyzeCrash { get; set; } = true;
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 800;
    public bool Maximized { get; set; }
    public bool FirstRun { get; set; } = true;
    /// <summary>仅个人内部构建显示提醒，不影响公开分发包。</summary>
    public List<RecentEntry> Recent { get; set; } = new();
    /// <summary>主窗口快捷键；没写的键用默认值，空字符串表示用户清掉了。</summary>
    public Dictionary<string, string> ShortcutKeys { get; set; } = new();
    public List<AccountSettings> Accounts { get; set; } = new();
    public AccountSettings Account { get; set; } = new();

    private static string ColorOr(string? value, string fallback)
        => !string.IsNullOrWhiteSpace(value) && value.StartsWith('#') ? value : fallback;

    public void Normalize()
    {
        ShortcutKeys ??= new();
        if (string.IsNullOrWhiteSpace(MinecraftDir)) MinecraftDir = AppPaths.DefaultMinecraftDir();
        if (string.IsNullOrWhiteSpace(Accent) || !Accent.StartsWith('#')) Accent = "#8FD6B4";
        if (UiFont is null) UiFont = "";
        RailOpacity = Math.Clamp(RailOpacity <= 0 ? 1 : RailOpacity, 0.2, 1.0);
        if (string.IsNullOrWhiteSpace(RailBackground) || !RailBackground.StartsWith('#')) RailBackground = "#0E1013";
        if (string.IsNullOrWhiteSpace(RailTextColor) || !RailTextColor.StartsWith('#')) RailTextColor = "#9AA8B0";
        if (string.IsNullOrWhiteSpace(RailIconColor) || !RailIconColor.StartsWith('#')) RailIconColor = "#9AA8B0";

        UiThemeMode = UiThemeMode is "light" or "custom" ? UiThemeMode : "dark";
        HomeAvatarShape = HomeAvatarShape is "square" or "rounded" or "custom" ? HomeAvatarShape : "circle";
        HomeAvatarCustomShape = HomeAvatarCustomShape is "circle" ? "circle" : "square";
        HomeAvatarRadius = Math.Clamp(HomeAvatarRadius, 0, 50);
        CustomWindowBg = ColorOr(CustomWindowBg, "#F4F6F7");
        CustomSurface = ColorOr(CustomSurface, "#FFFFFF");
        CustomSurface2 = ColorOr(CustomSurface2, "#EEF1F3");
        CustomSurface3 = ColorOr(CustomSurface3, "#E3E8EB");
        CustomStroke = ColorOr(CustomStroke, "#22000000");
        CustomStrokeStrong = ColorOr(CustomStrokeStrong, "#3D000000");
        CustomBarBg = ColorOr(CustomBarBg, "#FFFFFF");
        CustomTopBarBg = ColorOr(CustomTopBarBg, "#ECEBE5");
        CustomBackdropTint = ColorOr(CustomBackdropTint, "#B3FFFFFF");
        CustomTitleText = ColorOr(CustomTitleText, "#1B2126");
        CustomSubText = ColorOr(CustomSubText, "#566269");
        CustomBodyText = ColorOr(CustomBodyText, "#24292D");
        CustomMutedText = ColorOr(CustomMutedText, "#7C8991");
        CustomLogBg = ColorOr(CustomLogBg, "#F7F9FA");
        CustomLogText = ColorOr(CustomLogText, "#2C3438");
        CustomSplashBg = ColorOr(CustomSplashBg, "#FFFFFF");
        CustomSplashTitle = ColorOr(CustomSplashTitle, "#1B2126");
        CustomSplashText = ColorOr(CustomSplashText, "#5A666E");
        if (FeaturedTitle == "Vermilune 1.2分支") FeaturedTitle = "Vermilune 1.3分支";
        if (AnimationMode is not ("off" or "smooth" or "fancy")) AnimationMode = "smooth";
        if (string.IsNullOrWhiteSpace(AvatarStyle)) AvatarStyle = "minimal";
        if (!string.Equals(AvatarStyle, "side", StringComparison.OrdinalIgnoreCase)) AvatarStyle = "minimal";
        // Aurora 只使用现代主页；保留旧版写入的 classic/modern，避免双端共用配置时把旧版主页布局改掉
        if (string.IsNullOrWhiteSpace(HomeLayout)) HomeLayout = "modern";
        HomeOffsets ??= new();
        HomeWidgets ??= new();
        HomeStyles ??= new();
        UiOpacity = Math.Clamp(UiOpacity, 0.25, 1.0);
        if (BackgroundMode is not ("default" or "custom" or "wallpaper"))
            BackgroundMode = string.IsNullOrWhiteSpace(BackgroundImage) || BackgroundImage == "none" ? "default" : "custom";
        // 选了「自定义」但还没指定图片时不打回默认，交给主窗口从背景文件夹里挑一张
        ServerMemoryMb = Math.Clamp(ServerMemoryMb, 1024, 16384);
        ServerPort = Math.Clamp(ServerPort, 1024, 65535);
        SyncOptionsScope = Math.Clamp(SyncOptionsScope, 0, (int)GameSettingsScope.All);
        SyncCustomPaths ??= new List<string>();
        SyncDetectedPaths ??= new List<string>();
        SyncDetectedPaths = SyncDetectedPaths.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        SyncCustomPaths = SyncCustomPaths
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim().Replace('/', '\\').TrimStart('\\'))
            .Where(x => !x.Contains("..", StringComparison.Ordinal))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(80)
            .ToList();
        FrpServerPort = Math.Clamp(FrpServerPort, 1, 65535);
        FrpRemotePort = Math.Clamp(FrpRemotePort, 1, 65535);
        BackgroundImageOpacity = Math.Clamp(BackgroundImageOpacity, 0.0, 1.0);
        BackgroundFilterOpacity = Math.Clamp(BackgroundFilterOpacity, 0.0, 100.0);
        BackgroundFilterRightOpacity = Math.Clamp(BackgroundFilterRightOpacity, 0.0, 100.0);
        CurseForgeApiKey = (CurseForgeApiKey ?? "").Trim();
        // 公开构建不再使用内部中转；清掉旧配置，避免残留地址返回 502。
        CurseForgeProxyUrl = "";
        CurseForgeProxyToken = "";
        MemoryMb = Math.Clamp(MemoryMb, 512, 65536);
        WindowWidth = Math.Clamp(WindowWidth, 880, 4096);
        WindowHeight = Math.Clamp(WindowHeight, 560, 2400);
        FeaturedTitle = (FeaturedTitle ?? "").Trim();
        if (FeaturedTitle.Length > 48) FeaturedTitle = FeaturedTitle[..48];
        FeaturedSubtitle = (FeaturedSubtitle ?? "").Trim();
        if (FeaturedSubtitle.Length > 96) FeaturedSubtitle = FeaturedSubtitle[..96];
        // 兼容旧的默认卡片，换成新的 Vermilune 默认文案。
        if (FeaturedTitle == "←----觉真可爱" && FeaturedImage == "")
        {
            FeaturedTitle = "Vermilune 1.3分支";
            FeaturedSubtitle = "这卡片随便改，想写啥写啥";
            FeaturedTitleColor = "";
            FeaturedSubtitleColor = "";
        }
        FeaturedTitleColor = NormalizeColor(FeaturedTitleColor, "");
        FeaturedSubtitleColor = NormalizeColor(FeaturedSubtitleColor, "");
        BlurDelayMs = Math.Clamp(BlurDelayMs, 360, 1000);
        if (UiFrameRate is not (30 or 60)) UiFrameRate = 60;   // WPF 上限 60，120 档已下线
        if (WallpaperFrameRate is not (15 or 30 or 60)) WallpaperFrameRate = 30;
        GameWindowTitle = (GameWindowTitle ?? "").Trim();
        if (GameWindowTitle.Length > 64) GameWindowTitle = GameWindowTitle[..64];
        CustomInfo = (CustomInfo ?? "").Trim();
        if (CustomInfo.Length > 64) CustomInfo = CustomInfo[..64];
        LauncherVisibility = LauncherVisibility switch
        {
            "hide" => "hide",
            "close" => "close",
            _ => "keep"
        };
        ProcessPriority = ProcessPriority switch
        {
            "high" => "high",
            "below" => "below",
            _ => "normal"
        };
        WindowSize = WindowSize switch
        {
            "1280x720" or "1600x900" or "1920x1080" => WindowSize,
            _ => "default"
        };
        IpProtocol = IpProtocol switch
        {
            "ipv4" => "ipv4",
            "ipv6" => "ipv6",
            _ => "default"
        };
        if (CloseAfterLaunch && LauncherVisibility == "keep") LauncherVisibility = "close";
        if (Recent is null) Recent = new();
        if (Recent.Count > 24) Recent = Recent.OrderByDescending(r => r.LastPlayedUtc).Take(24).ToList();
        Account ??= new AccountSettings();
        if (string.IsNullOrEmpty(Account.Id)) Account.Id = Guid.NewGuid().ToString("N");
        if (Accounts is null) Accounts = new();
        foreach (var saved in Accounts)
            if (string.IsNullOrEmpty(saved.Id)) saved.Id = Guid.NewGuid().ToString("N");
        if (Accounts.Count == 0) Accounts.Add(Account.Clone());
        else if (Accounts.All(a => !string.Equals(a.Id, Account.Id, StringComparison.OrdinalIgnoreCase)))
            Accounts.Add(Account.Clone());
    }

    private static string NormalizeColor(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        var text = value.Trim();
        if (!text.StartsWith('#')) text = "#" + text;
        if (text.Length is not (7 or 9)) return fallback;
        return text.Skip(1).All(Uri.IsHexDigit) ? text.ToUpperInvariant() : fallback;
    }

    public void TouchRecent(string versionId)
    {        Recent.RemoveAll(r => string.Equals(r.Id, versionId, StringComparison.OrdinalIgnoreCase));
        Recent.Insert(0, new RecentEntry { Id = versionId, LastPlayedUtc = DateTime.UtcNow });
        if (Recent.Count > 24) Recent.RemoveRange(24, Recent.Count - 24);
    }
}

public static class SettingsStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    private static readonly object SaveLock = new();
    private static System.Threading.Timer? _debounce;

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
            {
                var json = File.ReadAllText(AppPaths.SettingsFile);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    loaded.Normalize();
                    return loaded;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "读取配置失败，已使用默认配置");
            try { File.Copy(AppPaths.SettingsFile, AppPaths.SettingsFile + ".broken", true); } catch { }
        }

        var settings = new AppSettings();
        settings.Normalize();
        return settings;
    }

    public static void Save(AppSettings settings)
    {
        lock (SaveLock)
        {
            try
            {
                settings.Normalize();
                Directory.CreateDirectory(AppPaths.DataDir);
                var tmp = AppPaths.SettingsFile + ".tmp";
                // 旧版/新版共用 launcher.json：保留对方才认识的字段，别互相覆盖掉
                var node = JsonSerializer.SerializeToNode(settings, JsonOptions) as System.Text.Json.Nodes.JsonObject;
                try
                {
                    if (node is not null && File.Exists(AppPaths.SettingsFile))
                    {
                        var old = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(AppPaths.SettingsFile)) as System.Text.Json.Nodes.JsonObject;
                        if (old is not null) MergeMissing(node, old);
                    }
                }
                catch { }
                var json = node?.ToJsonString(JsonOptions) ?? JsonSerializer.Serialize(settings, JsonOptions);
                File.WriteAllText(tmp, json);
                File.Move(tmp, AppPaths.SettingsFile, true);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "保存配置失败");
            }
        }
    }

    private static void MergeMissing(System.Text.Json.Nodes.JsonObject target, System.Text.Json.Nodes.JsonObject old)
    {
        foreach (var pair in old)
        {
            if (!target.ContainsKey(pair.Key))
            {
                target[pair.Key] = pair.Value?.DeepClone();
                continue;
            }
            if (target[pair.Key] is System.Text.Json.Nodes.JsonObject t && pair.Value is System.Text.Json.Nodes.JsonObject o)
                MergeMissing(t, o);
        }
    }

    public static void SaveDebounced(AppSettings settings, int delayMs = 350)
    {
        _debounce?.Dispose();
        _debounce = new System.Threading.Timer(_ => Save(settings), null, delayMs, Timeout.Infinite);
    }
}
