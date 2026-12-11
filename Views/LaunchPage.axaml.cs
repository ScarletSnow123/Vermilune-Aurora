using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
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
    private string _instanceTitle = "未选择实例";
    private string _instanceSub = "选择一个版本后即可启动";
    private string _meta = "";
    private string _accountName = "Player";
    private string _accountSub = "离线账号";
    private string _status = "";
    private string _javaLabel = "";
    private string _indexText = "—";
    private string _launchSub = "选择一个版本";
    private string _dateText = "";
    private DispatcherTimer? _javaTimer;

    public LaunchPage()
    {
        InitializeComponent();
        DataContext = this;
        Loaded += async (_, _) => { ApplyAvatarShape(); await LoadAsync(); };
    }

    public ObservableCollection<VersionInfo> Versions { get; } = new();

    /// <summary>主页皮肤预览框的圆角样式，设置里一改就跟着变。</summary>
    public void ApplyAvatarShape()
    {
        if (DollFrame is null) return;
        var settings = LauncherApp.I.Settings;
        const double size = 148;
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
                IndexText = $"{Versions.IndexOf(value) + 1:00} / {Versions.Count:00}";
                if (LauncherApp.I.Initialized)
                {
                    LauncherApp.I.Settings.LastVersion = value.Id;
                    LauncherApp.I.SaveDebounced();
                }
            }
        }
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
            Status = "初始化失败：" + ex.Message;
            await RevealAsync();
            return;
        }

        Versions.Clear();
        foreach (var version in app.Versions.Versions) Versions.Add(version);
        IndexText = $"{Versions.Count:00} INSTANCES";
        Selected = Versions.FirstOrDefault(v => v.Id == app.Settings.LastVersion) ?? Versions.FirstOrDefault();

        AccountName = string.IsNullOrWhiteSpace(app.Settings.Account.Name) ? "Player" : app.Settings.Account.Name;
        AccountSub = app.Settings.Account.Type switch
        {
            "microsoft" => "Microsoft 正版",
            "yggdrasil" => "外置登录",
            "nide" => "统一通行证",
            _ => "离线账号"
        };
        DateText = DateTime.Now.ToString("yyyy.MM.dd dddd");
        Status = Versions.Count == 0 ? "一个版本都没装，先去下载页装一个" : "随时可以开";

        await LoadDollAsync();
        app.Launch.ProgressChanged += OnProgress;
        StartJavaPolling();
        await RevealAsync();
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

        var items = new Control[] { TopBar, TitleBlock, RuleRow, SubText, VersionRow, DollFrame, AccountBlock, LaunchBlock, BottomBar };
        foreach (var control in items)
        {
            control.Transitions = new Transitions
            {
                new DoubleTransition
                {
                    Property = OpacityProperty,
                    Duration = TimeSpan.FromMilliseconds(460),
                    Easing = new CubicEaseOut()
                }
            };
        }

        for (var i = 0; i < items.Length; i++)
        {
            await Task.Delay(55);
            items[i].Opacity = 1;
        }
    }

    private void UpdateInfo()
    {
        if (_selected is null)
        {
            InstanceTitle = "未选择实例";
            InstanceSub = "选择一个版本后即可启动";
            Meta = "";
            LaunchSub = "选择一个版本";
            return;
        }

        var version = _selected;
        InstanceTitle = string.IsNullOrWhiteSpace(version.DisplayName) ? version.Id : version.DisplayName;
        InstanceSub = version.SubLine;
        LaunchSub = $"{version.MinecraftVersion} · {version.LoaderBadge}";
        var memory = LauncherApp.I.Initialized ? LauncherApp.I.Settings.MemoryMb : 0;
        Meta = $"{version.MinecraftVersion} · {version.LoaderName} · {version.ModCount} MODS" +
               (memory > 0 ? $" · {memory} MB" : "");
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
                ? $"JAVA {javas.Max(j => j.Major)} × {javas.Count}"
                : (LauncherApp.I.JavaScanning ? "SCANNING JAVA…" : "NO JAVA FOUND");
        };
        _javaTimer.Start();
    }

    private void OnProgress(LaunchProgress progress)
        => Dispatcher.UIThread.Post(() => Status = string.IsNullOrEmpty(progress.Stage) ? progress.State.ToString() : progress.Stage);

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
            Status = "先选个实例再改。";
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
        catch (Exception ex) { Status = "打开实例设置失败：" + ex.Message; }
    }

    private void OpenInstanceResources_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            Status = "先选个实例再看资源。";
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
            "microsoft" => "Microsoft 正版",
            "yggdrasil" => "外置登录",
            "nide" => "统一通行证",
            _ => "离线账号"
        };
    }

    private async void SwitchSkin_Click(object? sender, RoutedEventArgs e)
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        var changed = await Dialogs.SkinDialog.ShowAsync(owner);
        if (changed)
        {
            Status = "已应用皮肤：" + LauncherApp.I.Skins.ActiveSkinName;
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
        if (!app.Settings.Account.IsMicrosoft)
        {
            await Dialogs.MessageDialog.InfoAsync(owner, "没有披风",
                "披风只支持 Microsoft 正版账号；离线账号没有可切换的披风。");
            return;
        }
        if (!await app.EnsureAccountReadyAsync())
        {
            await Dialogs.MessageDialog.InfoAsync(owner, "登录已失效", "先重新登录 Microsoft 账号。");
            return;
        }

        var changed = await Dialogs.CapeDialog.ShowAsync(owner);
        if (changed)
        {
            Status = app.Settings.Account.CapeEnabled ? "披风换好了" : "披风关掉了";
            await LoadDollAsync();
        }
    }

    private async void Launch_Click(object? sender, RoutedEventArgs e)
    {
        var app = LauncherApp.I;
        if (_selected is null)
        {
            Status = "没实例可开，先去装一个";
            return;
        }

        var version = _selected;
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
            Status = "启动失败：" + ex.Message;
            Log.Error(ex, "Avalonia 启动失败");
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
