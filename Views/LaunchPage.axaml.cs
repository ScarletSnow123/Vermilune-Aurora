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
using Avalonia.Threading;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views;

public partial class LaunchPage : UserControl, INotifyPropertyChanged
{
    private bool _loaded;
    private bool _revealed;
    private VersionInfo? _selected;
    private string _instanceTitle = "还没选实例";
    private string _instanceSub = "先挑个实例，就能开";
    private string _meta = "";
    private string _accountName = "Player";
    private string _accountSub = "离线号";
    private string _status = "";
    private string _javaLabel = "";
    private string _indexText = "—";
    private string _launchSub = "先挑个实例";
    private string _dateText = "";
    private string _greeting = "";
    private string _metaVersion = "";
    private string _metaLoader = "";
    private string _metaMods = "";
    private string _metaMemory = "";
    private bool _hasSelection;
    private string _launchButtonText = "启动游戏";
    private bool _launchEnabled = true;
    private double _launchProgress;
    private bool _launchProgressVisible;
    private bool _launchBusy;
    private bool _gameRunning;
    private bool _launchHooked;
    private DispatcherTimer? _javaTimer;

    public LaunchPage()
    {
        InitializeComponent();
        DataContext = this;
        Loaded += async (_, _) => { ApplyAvatarShape(); await LoadAsync(); };
        SizeChanged += (_, _) => ApplyCompactLayout();
    }

    public ObservableCollection<VersionInfo> Versions { get; } = new();

    /// <summary>窗口偏窄或侧栏展开时收一下账号区、标题和启动按钮，避免内容被挤掉。</summary>
    private void ApplyCompactLayout()
    {
        var narrow = Bounds.Width > 0 && Bounds.Width < 840;
        if (HomeBody?.ColumnDefinitions.Count > 1)
        {
            var target = narrow ? 260 : 284;
            if (Math.Abs(HomeBody.ColumnDefinitions[1].Width.Value - target) > 0.5)
                HomeBody.ColumnDefinitions[1].Width = new GridLength(target);
        }
        if (VersionSelector is not null)
        {
            var min = narrow ? 240 : 300;
            if (Math.Abs(VersionSelector.MinWidth - min) > 0.5) VersionSelector.MinWidth = min;
        }
        if (TitleBlock is not null)
        {
            var size = narrow ? 44 : 56;
            if (Math.Abs(TitleBlock.FontSize - size) > 0.5) TitleBlock.FontSize = size;
        }
        if (LaunchButton is not null)
        {
            var width = narrow ? 260 : 340;
            if (Math.Abs(LaunchButton.Width - width) > 0.5) LaunchButton.Width = width;
        }
        if (AccountNameText is not null)
        {
            var size = narrow ? 16 : 18;
            if (Math.Abs(AccountNameText.FontSize - size) > 0.5) AccountNameText.FontSize = size;
        }
        if (HomeBody is not null)
        {
            var gap = narrow ? 16 : 24;
            if (Math.Abs(HomeBody.ColumnSpacing - gap) > 0.5) HomeBody.ColumnSpacing = gap;
        }
        if (HeroCard is not null)
        {
            HeroCard.Padding = narrow ? new Thickness(16, 14) : new Thickness(22, 20);
            var cardWidth = narrow ? 300 : 420;
            if (Math.Abs(HeroCard.Width - cardWidth) > 0.5) HeroCard.Width = cardWidth;
        }
        if (MetaChips is not null)
            MetaChips.Margin = narrow ? new Thickness(0, 10, 0, 0) : new Thickness(0, 14, 0, 0);
        if (LaunchBlock is not null)
            LaunchBlock.Margin = narrow ? new Thickness(0, 14, 0, 0) : new Thickness(0, 20, 0, 0);
    }

    /// <summary>主页皮肤预览框的圆角样式，设置里一改就跟着变。</summary>
    public void ApplyAvatarShape()
    {
        if (DollFrame is null) return;
        var settings = LauncherApp.I.Settings;
        const double size = 76;
        var customImage = settings.HomeAvatarShape == "custom" && AvatarImageService.Exists();
        if (customImage)
        {
            // 每次都重新读图：换第二张头像时不能用 ??= 留旧图
            var bitmap = AvatarImageService.Load();
            if (bitmap is null) customImage = false;
            else CustomAvatarImage.Source = bitmap;
        }
        else
        {
            CustomAvatarImage.Source = null;
        }

        DollPreview.IsVisible = !customImage;
        CustomAvatarImage.IsVisible = customImage;

        var radius = settings.HomeAvatarShape switch
        {
            "square" => 0,
            "rounded" => size * (Math.Clamp(settings.HomeAvatarRadius, 0, 50) / 100.0),
            "custom" => settings.HomeAvatarCustomShape == "circle"
                ? size / 2
                : size * (Math.Clamp(settings.HomeAvatarRadius, 0, 50) / 100.0),
            _ => size / 2
        };
        DollFrame.CornerRadius = new global::Avalonia.CornerRadius(radius);
        DollFrame.ClipToBounds = radius > 0;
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
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string JavaLabel { get => _javaLabel; private set => Set(ref _javaLabel, value); }
    public string IndexText { get => _indexText; private set => Set(ref _indexText, value); }
    public string LaunchSub { get => _launchSub; private set => Set(ref _launchSub, value); }
    public string DateText { get => _dateText; private set => Set(ref _dateText, value); }
    public string Greeting { get => _greeting; private set => Set(ref _greeting, value); }
    public string MetaVersion { get => _metaVersion; private set => Set(ref _metaVersion, value); }
    public string MetaLoader { get => _metaLoader; private set => Set(ref _metaLoader, value); }
    public string MetaMods { get => _metaMods; private set => Set(ref _metaMods, value); }
    public string MetaMemory { get => _metaMemory; private set => Set(ref _metaMemory, value); }
    public bool HasSelection { get => _hasSelection; private set => Set(ref _hasSelection, value); }

    private async Task LoadAsync()
    {
        if (_loaded) return;
        _loaded = true;

        var app = LauncherApp.I;
        try
        {
            Status = "看看有哪些实例…";
            if (!app.Initialized) await app.InitializeAsync();
        }
        catch (Exception ex)
        {
            Status = "初始化没成：" + ex.Message;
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
        UpdateGreeting();
        Status = Versions.Count == 0 ? "一个版本都没装，先去下载页装一个" : "随时可以开";
        if (app.Launch.IsRunning)
        {
            _gameRunning = true;
            LaunchButtonText = "游戏运行中";
            LaunchEnabled = false;
            LaunchSub = "开着了，先玩吧";
            Status = "游戏在跑着";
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
                    Duration = TimeSpan.FromMilliseconds(320),
                    Easing = new CubicEaseOut()
                }
            };
        }

        for (var i = 0; i < items.Length; i++)
        {
            await Task.Delay(35);
            items[i].Opacity = 1;
        }
    }

    private void UpdateInfo()
    {
        if (_selected is null)
        {
            InstanceTitle = "还没选实例";
            InstanceSub = "先挑个实例，就能开";
            Meta = "";
            MetaVersion = "";
            MetaLoader = "";
            MetaMods = "";
            MetaMemory = "";
            HasSelection = false;
            if (!_launchBusy && !_gameRunning) LaunchSub = "先挑个实例";
            return;
        }

        var version = _selected;
        InstanceTitle = string.IsNullOrWhiteSpace(version.DisplayName) ? version.Id : version.DisplayName;
        InstanceSub = version.SubLine;
        if (!_launchBusy && !_gameRunning) LaunchSub = $"{version.MinecraftVersion}，{version.LoaderName}";
        var memory = LauncherApp.I.Initialized ? LauncherApp.I.Settings.MemoryMb : 0;
        Meta = $"{version.MinecraftVersion}，{version.LoaderName}，{version.ModCount} 个 Mod" +
               (memory > 0 ? $"，内存 {memory} MB" : "");
        MetaVersion = version.MinecraftVersion;
        MetaLoader = version.LoaderName;
        MetaMods = $"{version.ModCount} 个 Mod";
        MetaMemory = memory > 0 ? $"内存 {memory} MB" : "";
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
                ? $"Java {javas.Max(j => j.Major)}，找到 {javas.Count} 个"
                : (LauncherApp.I.JavaScanning ? "正在找 Java…" : "没找到 Java");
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
                    LaunchSub = "开着了，先玩吧";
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
                ? "游戏退出了"
                : "游戏异常退出，退出码 " + code + (string.IsNullOrEmpty(crash) ? "" : "，崩溃报告已经生成了");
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
        catch (Exception ex) { Status = "目录没打开：" + ex.Message; }
    }

    private async void EditInstance_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            Status = "先挑个实例再改。";
            return;
        }

        var owner = TopLevel.GetTopLevel(this) as Window;
        try
        {
            var changed = await Dialogs.InstanceSettingsDialog.ShowAsync(owner, _selected);
            if (changed)
            {
                LauncherApp.I.Versions.Refresh();
                Status = "实例设置改好了。";
            }
        }
        catch (Exception ex) { Status = "实例设置没打开：" + ex.Message; }
    }

    private void OpenInstanceResources_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            Status = "先挑个实例再看资源。";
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
        (TopLevel.GetTopLevel(this) as MainWindow)?.ShowToast("登录好了", "皮肤和披风会跟着账号走。");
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
        UpdateGreeting();
    }

    /// <summary>按时间段给一句问候，名字跟着当前账号走。</summary>
    private void UpdateGreeting()
    {
        var hour = DateTime.Now.Hour;
        var part = hour < 5 ? "夜深了" : hour < 11 ? "早上好" : hour < 13 ? "中午好" : hour < 18 ? "下午好" : "晚上好";
        Greeting = $"{part}，{AccountName}";
    }

    private async void SwitchSkin_Click(object? sender, RoutedEventArgs e)
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        var changed = await Dialogs.SkinDialog.ShowAsync(owner);
        if (changed)
        {
            Status = "皮肤换成「" + LauncherApp.I.Skins.ActiveSkinName + "」了";
            var account = LauncherApp.I.Settings.Account;
            (TopLevel.GetTopLevel(this) as MainWindow)?.ShowToast("换好了",
                account.IsMicrosoft ? "已经传到 Microsoft 账号，进游戏就能看到。" : "下次启动就用这张皮肤。");
            await LoadDollAsync();
        }
    }

    private async void SwitchCape_Click(object? sender, RoutedEventArgs e)
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        var app = LauncherApp.I;
        if (app.Settings.Account.IsMicrosoft && !await app.EnsureAccountReadyAsync())
        {
            await Dialogs.MessageDialog.InfoAsync(owner, "登录过期了", "得重新登一下 Microsoft 账号。");
            return;
        }

        // 离线账号也能打开：本地披风只影响预览
        var changed = await Dialogs.CapeDialog.ShowAsync(owner);
        if (changed)
        {
            Status = app.Settings.Account.CapeEnabled ? "披风换好了" : "披风摘了";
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
            LaunchSub = "开着了，先玩吧";
            Status = "游戏已经在跑了，先玩这一把吧";
            return;
        }
        if (_selected is null)
        {
            Status = "没实例可开，先去装一个";
            return;
        }

        var version = _selected;
        _launchBusy = true;
        _gameRunning = false;
        LaunchEnabled = false;
        LaunchButtonText = "正在准备…";
        LaunchSub = "先别急，在准备了";
        LaunchFraction = 0;
        LaunchProgressVisible = true;
        Status = "先看看环境齐不齐…";
        try
        {
            await app.EnsureJavaAsync();
            var java = app.Java.All.FirstOrDefault(j => j.Major >= version.JavaMajor && version.JavaMajor > 0)
                       ?? app.Java.All.FirstOrDefault();
            if (java is null)
            {
                Status = "没找着能用的 Java，去设置里指一个";
                return;
            }

            var resolved = app.Versions.Resolve(version.Id);
            if (resolved is null)
            {
                Status = "版本文件缺东西，解析不了";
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
                        Status = "先把源实例的数据同步过来…";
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
            Status = "开起来了，去玩吧";
        }
        catch (Exception ex)
        {
            Status = "游戏没开起来：" + ex.Message;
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
                LaunchSub = "开着了，先玩吧";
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
