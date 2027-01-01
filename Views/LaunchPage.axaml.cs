using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views;

public partial class LaunchPage : UserControl, INotifyPropertyChanged
{
    private bool _loaded;
    private bool _revealed;
    private VersionInfo? _selected;
    private string _instanceTitle = "未选择实例";
    private string _instanceSub = "";
    private string _meta = "";
    private string _accountName = "Player";
    private string _accountSub = "离线号";
    private string _status = "";
    private string _javaLabel = "";
    private string _indexText = "—";
    private string _launchSub = "未选择实例";
    private string _dateText = "";
    private string _launchButtonText = "启动游戏";
    private bool _launchEnabled = true;
    private double _launchProgress;
    private bool _launchProgressVisible;
    private bool _launchBusy;
    private bool _gameRunning;
    private bool _launchHooked;
    private bool _hasSelection;
    private bool _hasStatus;
    private string _metaVersion = "";
    private string _metaLoader = "";
    private string _metaMods = "";
    private string _metaMemory = "";
    private DispatcherTimer? _javaTimer;

    public LaunchPage()
    {
        InitializeComponent();
        ApplyStyleMode();
        LauncherApp.I.VersionsChanged += () => Dispatcher.UIThread.Post(RefreshVersionsFromApp);
        DataContext = this;
        Loaded += async (_, _) => { ApplyAvatarShape(); await LoadAsync(); };
        SizeChanged += (_, _) => ApplyCompactLayout();
    }

    public ObservableCollection<VersionInfo> Versions { get; } = new();

    /// <summary>窄窗或侧栏展开时收一下字号、按钮和右边操作员证。</summary>
    private double _accountScrimFilter = 0.70;

    /// <summary>背景遮罩滑块变化时，同步主页账号区渐隐垫层的浓度。</summary>
    public void SetAccountScrim(double filter)
    {
        _accountScrimFilter = Math.Clamp(filter, 0, 1);
        UpdateAccountScrim();
    }

    private void UpdateAccountScrim()
    {
        if (AccountScrim is null) return;
        var bg = ThemeService.EffectivePalette.WindowBg;
        if (!Color.TryParse(bg, out var c)) c = Color.FromRgb(17, 18, 19);
        byte Alpha(double a) => (byte)Math.Round(255 * Math.Clamp(a * _accountScrimFilter, 0, 1));
        AccountScrim.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops = new GradientStops
            {
                new GradientStop(Color.FromArgb(Alpha(0.0), c.R, c.G, c.B), 0.0),
                new GradientStop(Color.FromArgb(Alpha(0.55), c.R, c.G, c.B), 0.42),
                new GradientStop(Color.FromArgb(Alpha(0.90), c.R, c.G, c.B), 0.78),
                new GradientStop(Color.FromArgb(Alpha(0.94), c.R, c.G, c.B), 1.0)
            }
        };
    }

    /// <summary>旧版终末地模式：主页恢复操作员证名片；默认模式用独立头像。</summary>
    public void ApplyStyleMode()
    {
        var legacy = false;
        try { legacy = LauncherApp.I.Settings.LegacyEndfieldUi; } catch { }
        if (AccountBlock is not null) AccountBlock.IsVisible = !legacy;
        if (AccountScrim is not null) AccountScrim.IsVisible = !legacy;
        if (LegacyAccountCard is not null) LegacyAccountCard.IsVisible = legacy;
    }

    private void ApplyCompactLayout()
    {
        UpdateAccountScrim();
        var narrow = Bounds.Width > 0 && Bounds.Width < 840;
        if (HomeBody is not null)
        {
            if (HomeBody.ColumnDefinitions.Count > 1)
            {
                var target = narrow ? 280 : 360;
                if (Math.Abs(HomeBody.ColumnDefinitions[1].Width.Value - target) > 0.5)
                    HomeBody.ColumnDefinitions[1].Width = new GridLength(target);
            }
            var gap = narrow ? 20 : 32;
            if (Math.Abs(HomeBody.ColumnSpacing - gap) > 0.5) HomeBody.ColumnSpacing = gap;
            HomeBody.Margin = narrow ? new Thickness(28, 0, 28, 0) : new Thickness(40, 0, 40, 0);
        }
        if (VersionSelector is not null)
        {
            var width = narrow ? 220 : 300;
            if (Math.Abs(VersionSelector.Width - width) > 0.5) VersionSelector.Width = width;
        }
        if (TitleBlock is not null)
        {
            var size = narrow ? 60 : 88;
            if (Math.Abs(TitleBlock.FontSize - size) > 0.5) TitleBlock.FontSize = size;
            TitleBlock.Margin = narrow ? new Thickness(0, 10, 0, 0) : new Thickness(0, 12, 0, 0);
        }
        if (LaunchButton is not null)
        {
            var width = narrow ? 280 : 380;
            if (Math.Abs(LaunchButton.Width - width) > 0.5) LaunchButton.Width = width;
        }
        if (AccountNameText is not null)
        {
            var size = narrow ? 21 : 28;
            if (Math.Abs(AccountNameText.FontSize - size) > 0.5) AccountNameText.FontSize = size;
        }
        if (LegacyAccountNameText is not null)
        {
            var size = narrow ? 17 : 20;
            if (Math.Abs(LegacyAccountNameText.FontSize - size) > 0.5) LegacyAccountNameText.FontSize = size;
        }
        if (LegacyAccountCard is not null)
            LegacyAccountCard.Padding = narrow ? new Thickness(12) : new Thickness(16);
        if (TopBar is not null)
            TopBar.Margin = narrow ? new Thickness(28, 16, 28, 0) : new Thickness(40, 22, 40, 0);
        if (BottomBar is not null)
            BottomBar.Margin = narrow ? new Thickness(28, 0, 28, 14) : new Thickness(40, 0, 40, 18);
        if (MetaChips is not null)
            MetaChips.Margin = narrow ? new Thickness(0, 14, 0, 0) : new Thickness(0, 18, 0, 0);
        if (LaunchBlock is not null)
            LaunchBlock.Margin = narrow ? new Thickness(0, 16, 0, 0) : new Thickness(0, 22, 0, 0);
    }

    /// <summary>主页皮肤预览框的圆角样式，设置里一改就跟着变。</summary>
    public void ApplyAvatarShape()
    {
        if (DollFrame is null) return;
        var settings = LauncherApp.I.Settings;
        var customImage = settings.HomeAvatarShape == "custom" && AvatarImageService.Exists();
        if (customImage)
        {
            // 每次都重新读图：换第二张头像时不能用 ??= 留旧图
            var bitmap = AvatarImageService.Load();
            if (bitmap is null) customImage = false;
            else
            {
                CustomAvatarImage.Source = bitmap;
                if (LegacyCustomAvatarImage is not null) LegacyCustomAvatarImage.Source = bitmap;
            }
        }
        else
        {
            CustomAvatarImage.Source = null;
            if (LegacyCustomAvatarImage is not null) LegacyCustomAvatarImage.Source = null;
        }

        DollPreview.IsVisible = !customImage;
        CustomAvatarImage.IsVisible = customImage;
        if (LegacyDollPreview is not null) LegacyDollPreview.IsVisible = !customImage;
        if (LegacyCustomAvatarImage is not null) LegacyCustomAvatarImage.IsVisible = customImage;

        double RadiusFor(double size) => settings.HomeAvatarShape switch
        {
            "square" => 0,
            "rounded" => size * (Math.Clamp(settings.HomeAvatarRadius, 0, 50) / 100.0),
            "custom" => settings.HomeAvatarCustomShape == "circle"
                ? size / 2
                : size * (Math.Clamp(settings.HomeAvatarRadius, 0, 50) / 100.0),
            _ => size / 2
        };
        var radius = RadiusFor(160);
        DollFrame.CornerRadius = new global::Avalonia.CornerRadius(radius);
        DollFrame.ClipToBounds = radius > 0;
        if (LegacyDollFrame is not null)
        {
            var legacyRadius = RadiusFor(64);
            LegacyDollFrame.CornerRadius = new global::Avalonia.CornerRadius(legacyRadius);
            LegacyDollFrame.ClipToBounds = legacyRadius > 0;
        }
    }

    public VersionInfo? Selected
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(_selected, value)) return;
            _selected = value;
            OnPropertyChanged();
            UpdateInfo();
            if (value is not null)
            {
                IndexText = $"第 {Versions.IndexOf(value) + 1} 个，共 {Versions.Count} 个";
                if (LauncherApp.I.Initialized)
                {
                    LauncherApp.I.Settings.LastVersion = value.Id;
                    LauncherApp.I.SaveDebounced();
                }
            }
        }
    }

    public string LaunchButtonText
    {
        get => _launchButtonText;
        set => Set(ref _launchButtonText, value);
    }

    public bool LaunchEnabled
    {
        get => _launchEnabled;
        set => Set(ref _launchEnabled, value);
    }

    public double LaunchFraction
    {
        get => _launchProgress;
        set => Set(ref _launchProgress, value);
    }

    public bool LaunchProgressVisible
    {
        get => _launchProgressVisible;
        set => Set(ref _launchProgressVisible, value);
    }
    public string InstanceTitle { get => _instanceTitle; private set => Set(ref _instanceTitle, value); }
    public string InstanceSub { get => _instanceSub; private set => Set(ref _instanceSub, value); }
    public string Meta { get => _meta; private set => Set(ref _meta, value); }
    public string AccountName { get => _accountName; private set => Set(ref _accountName, value); }
    public string AccountSub { get => _accountSub; private set => Set(ref _accountSub, value); }
    public string Status
    {
        get => _status;
        private set
        {
            if (_status == value) return;
            _status = value;
            OnPropertyChanged();
            HasStatus = !string.IsNullOrWhiteSpace(value);
        }
    }
    public bool HasStatus { get => _hasStatus; private set => Set(ref _hasStatus, value); }
    public string JavaLabel { get => _javaLabel; private set => Set(ref _javaLabel, value); }
    public string IndexText { get => _indexText; private set => Set(ref _indexText, value); }
    public string LaunchSub { get => _launchSub; private set => Set(ref _launchSub, value); }
    public string DateText { get => _dateText; private set => Set(ref _dateText, value); }
    public string MetaVersion { get => _metaVersion; private set => Set(ref _metaVersion, value); }
    public string MetaLoader { get => _metaLoader; private set => Set(ref _metaLoader, value); }
    public string MetaMods { get => _metaMods; private set => Set(ref _metaMods, value); }
    public string MetaMemory { get => _metaMemory; private set => Set(ref _metaMemory, value); }
    public bool HasSelection { get => _hasSelection; private set => Set(ref _hasSelection, value); }

    /// <summary>实例重命名/复制/删除后，主页的实例下拉立即跟着变。</summary>
    public void RefreshVersionsFromApp()
    {
        if (!_loaded || !LauncherApp.I.Initialized) return;
        var app = LauncherApp.I;
        var keep = Selected?.Id;
        var rows = app.Versions.Versions.ToList();
        Versions.Clear();
        foreach (var version in rows) Versions.Add(version);
        IndexText = $"一共 {Versions.Count} 个实例";
        Selected = Versions.FirstOrDefault(v => v.Id == app.Settings.LastVersion)
            ?? Versions.FirstOrDefault(v => v.Id == keep)
            ?? Versions.FirstOrDefault();
        Status = Versions.Count == 0 ? "没有可用实例，先到下载页安装" : "";
    }

    private async Task LoadAsync()
    {
        if (_loaded) return;
        _loaded = true;

        var app = LauncherApp.I;
        try
        {
            Status = "";
            if (!app.Initialized) await app.InitializeAsync();
        }
        catch (Exception ex)
        {
            Status = "启动器初始化失败：" + ex.Message;
            await RevealAsync();
            return;
        }

        Versions.Clear();
        foreach (var version in app.Versions.Versions) Versions.Add(version);
        IndexText = $"一共 {Versions.Count} 个实例";
        Selected = Versions.FirstOrDefault(v => v.Id == app.Settings.LastVersion) ?? Versions.FirstOrDefault();

        AccountName = string.IsNullOrWhiteSpace(app.Settings.Account.Name) ? "Player" : app.Settings.Account.Name;
        AccountSub = app.Settings.Account.Type switch
        {
            "microsoft" => "微软正版",
            "yggdrasil" => "外置登录",
            "nide" => "统一通行证",
            _ => "离线号"
        };
        DateText = DateTime.Now.ToString("yyyy.MM.dd dddd");
        Status = Versions.Count == 0 ? "没有可用实例，先到下载页安装" : "";
        if (app.Launch.IsRunning)
        {
            _gameRunning = true;
            LaunchButtonText = "游戏运行中";
            LaunchEnabled = false;
            LaunchSub = "游戏运行中";
            Status = "";
        }

        await LoadDollAsync();
        if (!_launchHooked)
        {
            _launchHooked = true;
            app.Launch.ProgressChanged += OnProgress;
            app.Launch.Exited += OnGameExited;
        }
        StartJavaPolling();
        await RevealAsync();

        // 截图/回归用：假装正在启动，检查按钮反馈（不会真的拉游戏）
        if (Environment.GetCommandLineArgs().Contains("--shot-launching"))
        {
            _gameRunning = false;
            _launchBusy = true;
            LaunchEnabled = false;
            LaunchButtonText = "正在补文件…";
            LaunchSub = "补运行库，第 6 个，共 9 个";
            LaunchFraction = 0.64;
            LaunchProgressVisible = true;
            Status = "补运行库，第 6 个，共 9 个";
        }
    }

    /// <summary>错开进入动画：每个元素依次淡入，模仿参考站里逐个出现的效果。</summary>
    private async Task LoadDollAsync()
    {
        try
        {
            var skin = await LauncherApp.I.Skins.LoadSkinAsync();
            DollPreview.Skin = skin;
            DollPreview.Slim = LauncherApp.I.Skins.IsSlim;
            if (LegacyDollPreview is not null)
            {
                LegacyDollPreview.Skin = skin;
                LegacyDollPreview.Slim = LauncherApp.I.Skins.IsSlim;
            }
        }
        catch (Exception ex) { Log.Warn("读取皮肤预览失败：" + ex.Message); }
    }

    private async Task RevealAsync()
    {
        if (_revealed) return;
        _revealed = true;

        var items = new Control[] { TopBar, VersionRow, TitleBlock, RuleRow, MetaChips, LaunchBlock, AccountBlock, BottomBar };
        foreach (var control in items)
        {
            control.Transitions = new Transitions
            {
                new DoubleTransition
                {
                    Property = OpacityProperty,
                    Duration = TimeSpan.FromMilliseconds(300),
                    Easing = new CubicEaseOut()
                }
            };
        }

        for (var i = 0; i < items.Length; i++)
        {
            await Task.Delay(30);
            items[i].Opacity = 1;
        }
    }

    private void UpdateInfo()
    {
        if (_selected is null)
        {
            InstanceTitle = "未选择实例";
            InstanceSub = "";
            Meta = "";
            MetaVersion = "";
            MetaLoader = "";
            MetaMods = "";
            MetaMemory = "";
            HasSelection = false;
            if (!_launchBusy && !_gameRunning) LaunchSub = "未选择实例";
            return;
        }

        var version = _selected;
        InstanceTitle = string.IsNullOrWhiteSpace(version.DisplayName) ? version.Id : version.DisplayName;
        InstanceSub = version.SubLine;
        if (!_launchBusy && !_gameRunning) LaunchSub = $"{version.MinecraftVersion} / {version.LoaderName}";
        var memory = LauncherApp.I.Initialized ? LauncherApp.I.Settings.MemoryMb : 0;
        Meta = $"{version.MinecraftVersion}，{version.LoaderName}，{version.ModCount} 个 Mod" +
               (memory > 0 ? $"，内存 {memory} MB" : "");
        MetaVersion = version.MinecraftVersion;
        MetaLoader = version.LoaderName;
        MetaMods = $"{version.ModCount}";
        MetaMemory = memory > 0 ? $"{memory} MB" : "";
        HasSelection = true;
    }

    private void StartJavaPolling()
    {
        _javaTimer?.Stop();
        _javaTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        var ticks = 0;
        _javaTimer.Tick += (_, _) =>
        {
            ticks++;
            var javas = LauncherApp.I.Java.All;
            if (javas.Count > 0 || ticks > 8 || !LauncherApp.I.JavaScanning) _javaTimer?.Stop();
            JavaLabel = javas.Count > 0
                ? $"Java {javas.Max(j => j.Major)}，共 {javas.Count} 个"
                : (LauncherApp.I.JavaScanning ? "正在检测 Java…" : "未检测到 Java");
        };
        _javaTimer.Start();
    }

    private void OnProgress(LaunchProgress progress)
    {
        Dispatcher.UIThread.Post(() =>
        {
            Status = string.IsNullOrEmpty(progress.Stage) ? progress.State.ToString() : progress.Stage;
            if (!_launchBusy && !_gameRunning) return;
            switch (progress.State)
            {
                case LaunchState.Preparing:
                case LaunchState.Downloading:
                case LaunchState.Starting:
                    LaunchButtonText = progress.State switch
                    {
                        LaunchState.Preparing => "正在准备…",
                        LaunchState.Downloading => "正在补文件…",
                        LaunchState.Starting => "正在启动…",
                        _ => "启动中…"
                    };
                    LaunchProgressVisible = true;
                    if (!string.IsNullOrEmpty(progress.Stage)) LaunchSub = progress.Stage;
                    if (progress.Fraction is double f) LaunchFraction = Math.Clamp(f, 0, 1);
                    break;
                case LaunchState.Running:
                    _gameRunning = true;
                    LaunchButtonText = "游戏运行中";
                    LaunchEnabled = false;
                    LaunchFraction = 1;
                    LaunchProgressVisible = false;
                    LaunchSub = "游戏运行中";
                    Status = "";
                    break;
            }
        });
    }

    private void OnGameExited(int code, string? crash)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _gameRunning = false;
            _launchBusy = false;
            LaunchEnabled = true;
            LaunchButtonText = "启动游戏";
            LaunchProgressVisible = false;
            LaunchFraction = 0;
            UpdateInfo();
            Status = code == 0
                ? "游戏已退出"
                : "游戏异常退出，退出码 " + code + (string.IsNullOrEmpty(crash) ? "" : "，已生成崩溃报告");
        });
    }

    private void OpenDir_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        try
        {
            var dir = LauncherApp.I.Versions.GetGameDir(_selected.Id);
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch (Exception ex) { Status = "打开目录失败：" + ex.Message; }
    }

    private async void EditInstance_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            Status = "先选择一个实例";
            return;
        }

        var owner = TopLevel.GetTopLevel(this) as Window;
        try
        {
            var changed = await Dialogs.InstanceSettingsDialog.ShowAsync(owner, _selected);
            if (changed)
            {
                LauncherApp.I.Versions.Refresh();
                Status = "实例设置已保存";
            }
        }
        catch (Exception ex) { Status = "实例设置打开失败：" + ex.Message; }
    }

    private void OpenInstanceResources_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            Status = "先选择一个实例";
            return;
        }

        (TopLevel.GetTopLevel(this) as MainWindow)?.ShowInstanceResources(_selected.Id);
    }
    private async void SwitchAccount_Click(object? sender, RoutedEventArgs e)
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        var ok = await Dialogs.AccountDialog.ShowAsync(owner);
        if (!ok) return;
        RefreshAccount();
        await LoadDollAsync();
        (TopLevel.GetTopLevel(this) as MainWindow)?.ShowToast("账号已切换", "已加载该账号的皮肤和披风");
    }

    private void RefreshAccount()
    {
        var account = LauncherApp.I.Settings.Account;
        AccountName = string.IsNullOrWhiteSpace(account.Name) ? "Player" : account.Name;
        AccountSub = account.Type switch
        {
            "microsoft" => "微软正版",
            "yggdrasil" => "外置登录",
            "nide" => "统一通行证",
            _ => "离线号"
        };
    }

    private async void SwitchSkin_Click(object? sender, RoutedEventArgs e)
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        var changed = await Dialogs.SkinDialog.ShowAsync(owner);
        if (changed)
        {
            Status = "已切换皮肤：" + LauncherApp.I.Skins.ActiveSkinName;
            var account = LauncherApp.I.Settings.Account;
            (TopLevel.GetTopLevel(this) as MainWindow)?.ShowToast("皮肤已切换",
                account.IsMicrosoft ? "已同步到 Microsoft 账号" : "下次启动生效");
            await LoadDollAsync();
        }
    }

    private async void SwitchCape_Click(object? sender, RoutedEventArgs e)
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        var app = LauncherApp.I;
        if (app.Settings.Account.IsMicrosoft && !await app.EnsureAccountReadyAsync())
        {
            await Dialogs.MessageDialog.InfoAsync(owner, "登录已过期", "请重新登录 Microsoft 账号。");
            return;
        }

        // 离线账号也能打开：本地披风只影响预览
        var changed = await Dialogs.CapeDialog.ShowAsync(owner);
        if (changed)
        {
            Status = app.Settings.Account.CapeEnabled ? "披风已启用" : "披风已关闭";
            await LoadDollAsync();
        }
    }

    private async void Launch_Click(object? sender, RoutedEventArgs e)
    {
        var app = LauncherApp.I;
        if (_launchBusy) return;
        if (app.Launch.IsRunning)
        {
            _gameRunning = true;
            LaunchButtonText = "游戏运行中";
            LaunchEnabled = false;
            LaunchSub = "游戏运行中";
            Status = "";
            return;
        }
        if (_selected is null)
        {
            Status = "先选择一个实例";
            return;
        }

        var version = _selected;
        _launchBusy = true;
        _gameRunning = false;
        LaunchEnabled = false;
        LaunchButtonText = "正在准备…";
        LaunchSub = "正在检查环境";
        LaunchFraction = 0;
        LaunchProgressVisible = true;
        Status = "正在检查环境";
        try
        {
            await app.EnsureJavaAsync();
            var java = app.Java.All.FirstOrDefault(j => j.Major >= version.JavaMajor && version.JavaMajor > 0)
                       ?? app.Java.All.FirstOrDefault();
            if (java is null)
            {
                Status = "没有可用的 Java，请到设置里指定";
                return;
            }

            var resolved = app.Versions.Resolve(version.Id);
            if (resolved is null)
            {
                Status = "版本文件不完整，无法解析";
                return;
            }

            var instance = app.Versions.GetInstance(version.Id);
            var gameDir = app.Versions.GetGameDir(version.Id, instance, app.Settings.VersionIsolation);
            Directory.CreateDirectory(gameDir);

            var options = new LaunchOptions
            {
                Version = version,
                Resolved = resolved,
                Instance = instance,
                Account = app.Settings.Account,
                MinecraftDir = app.MinecraftDir,
                GameDir = gameDir,
                NativesDir = app.Versions.GetNativesDir(version.Id),
                JavaPath = !instance.AutoJava && !string.IsNullOrWhiteSpace(instance.JavaPath) && File.Exists(instance.JavaPath)
                    ? instance.JavaPath
                    : java.Path,
                MemoryMb = instance.MemoryMb ?? app.Settings.MemoryMb,
                Width = instance.Width > 0 ? instance.Width : 854,
                Height = instance.Height > 0 ? instance.Height : 480,
                Fullscreen = instance.Fullscreen,
                OptimizeJvm = instance.OptimizeJvm ?? app.Settings.OptimizeJvm,
                ExtraJvmArgs = instance.JvmArgs,
                ExtraGameArgs = instance.GameArgs,
                GameWindowTitle = app.Settings.GameWindowTitle,
                CustomInfo = app.Settings.CustomInfo,
                ProcessPriority = app.Settings.ProcessPriority,
                IpProtocol = app.Settings.IpProtocol,
                LauncherName = "Vermilune",
                LauncherVersion = UpdateService.CurrentVersion
            };

            // 启动前自动同步：把源实例的数据覆盖到当前实例
            if (app.Settings.AutoSyncData)
            {
                var source = app.Versions.Versions.FirstOrDefault(v => v.Id == app.Settings.SyncSourceVersionId)
                             ?? app.Versions.Versions.FirstOrDefault(v => v.Id != version.Id);
                if (source is not null && source.Id != version.Id)
                {
                    var customPaths = app.Settings.SyncDetectedPaths
                        .Concat(app.Settings.SyncCustomPaths)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    var selection = new DataSyncSelection(
                        (GameSettingsScope)app.Settings.SyncOptionsScope,
                        false,
                        false,
                        false,
                        customPaths);
                    try
                    {
                        Status = "正在同步源实例数据";
                        await Task.Run(() => GameDataSyncService.Apply(source, new[] { version }, selection));
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("启动前自动同步失败：" + ex.Message);
                    }
                }
            }

            await app.Launch.LaunchAsync(options, CancellationToken.None);
            app.Settings.LastVersion = version.Id;
            app.Save();
            Status = "";
        }
        catch (Exception ex)
        {
            Status = "启动失败：" + ex.Message;
            Log.Error(ex, "Avalonia 启动失败");
        }
        finally
        {
            _launchBusy = false;
            if (app.Launch.IsRunning)
            {
                _gameRunning = true;
                LaunchButtonText = "游戏运行中";
                LaunchEnabled = false;
                LaunchFraction = 1;
                LaunchProgressVisible = false;
                LaunchSub = "游戏运行中";
            }
            else
            {
                _gameRunning = false;
                LaunchEnabled = true;
                LaunchButtonText = "启动游戏";
                LaunchFraction = 0;
                LaunchProgressVisible = false;
                UpdateInfo();
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnPropertyChanged(name);
    }
}
