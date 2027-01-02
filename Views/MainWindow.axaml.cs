using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views;

public partial class MainWindow : Window
{
    private LaunchPage? _launchPage;
    private ThemePreviewPage? _previewPage;
    private SettingsPage? _settingsPage;
    private VersionsPage? _versionsPage;
    private DownloadPage? _downloadPage;
    private MultiplayerPage? _multiplayerPage;
    private SyncPage? _syncPage;
    private ErrorPage? _errorPage;
    private MorePage? _morePage;

    private static readonly string[] PageKeys = { "launch", "settings", "download", "versions", "multiplayer", "sync", "error", "more" };
    private string _page = "launch";
    private string? _backdropPath;
    private double _backdropAlpha = 0.34;
    private double _backdropFilter = 0.70;
    private double _backdropRightFilter = 0.40;
    private int _backdropGeneration;

    public MainWindow()
    {
        InitializeComponent();
        _backdropFilter = Math.Clamp(LauncherApp.I.Settings.BackgroundFilterOpacity, 0, 100) / 100.0;
        _backdropRightFilter = Math.Clamp(LauncherApp.I.Settings.BackgroundFilterRightOpacity, 0, 100) / 100.0;
        Opened += OnOpened;
        KeyDown += OnKeyDown;
        Opened += (_, _) =>
        {
            ApplyRailTheme();
            ApplyBackdrop();
            ApplyHomeChrome();
        };
        Opened += (_, _) => CheckUpdatesAsync();
        TaskCenter.Changed += OnTasksChanged;
        Closed += (_, _) => TaskCenter.Changed -= OnTasksChanged;
        LauncherApp.I.Toast += OnNotifyToast;
        Closed += (_, _) => LauncherApp.I.Toast -= OnNotifyToast;
        Closed += (_, _) => StopWebWallpaper();
        Closed += (_, _) => Dispatcher.UIThread.Post(() => { try { Environment.Exit(0); } catch { } }, DispatcherPriority.Background);
        TitleVersionLabel.Text = "v" + UpdateService.CurrentVersion;
        RailVersionLabel.Text = "v" + UpdateService.CurrentVersion;
        PageHost.Content = _pageLayer;
        ShowPage("launch");

        // 拖文件进窗口：自动识别 mod / 光影 / 资源包 / 整合包 / 存档
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnWindowDragOver, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, OnWindowDrop, RoutingStrategies.Bubble, handledEventsToo: true);
    }


    private bool _dropBusy;

    private static readonly string[] LoaderSuffixesForDrop = { ".jar", ".zip", ".mrpack", ".rar", ".mcpack", ".mcaddon", ".mcworld" };

    private void OnWindowDragOver(object? sender, DragEventArgs e)
    {
        var files = e.Data.GetFiles()?.Select(f => f.Path.LocalPath).Where(File.Exists).ToList();
        var supported = files is not null && files.Any(f =>
            LoaderSuffixesForDrop.Any(ext => f.EndsWith(ext, StringComparison.OrdinalIgnoreCase)));
        e.DragEffects = supported && !_dropBusy ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private static bool IsBedrockPackage(string path)
        => path.EndsWith(".mcpack", StringComparison.OrdinalIgnoreCase)
           || path.EndsWith(".mcaddon", StringComparison.OrdinalIgnoreCase)
           || path.EndsWith(".mcworld", StringComparison.OrdinalIgnoreCase);

    private static (string Kind, string Label) InspectDropFile(string path)
    {
        if (path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            return ("mod", "Mod");
        // 基岩版的包：Java 版用不了，单独提示
        if (IsBedrockPackage(path))
            return ("bedrock", "基岩版包");

        if (!ArchiveHelper.IsSupported(path))
            return ("unknown", "");

        try
        {
            var entries = ArchiveHelper.ListEntries(path);
            if (entries.Count == 0) return ("unknown", "");

            // 允许外面套任意层文件夹
            bool HasFile(string name) => entries.Any(e =>
                string.Equals(e, name, StringComparison.OrdinalIgnoreCase) ||
                e.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase));
            bool HasShaders() => entries.Any(e =>
                e.StartsWith("shaders/", StringComparison.OrdinalIgnoreCase) ||
                e.Contains("/shaders/", StringComparison.OrdinalIgnoreCase));

            if (HasFile("manifest.json") || HasFile("modrinth.index.json"))
                return ("modpack", "整合包");
            if (HasFile("level.dat"))
                return ("save", "存档");
            if (HasFile("pack.mcmeta"))
                return ("resourcepack", "资源包");
            if (HasShaders())
                return ("shader", "光影");
        }
        catch (Exception ex)
        {
            Log.Warn("识别拖入文件失败：" + ex.Message);
        }
        return ("unknown", "");
    }

    private async void OnWindowDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_dropBusy) return;

        var paths = e.Data.GetFiles()?.Select(f => f.Path.LocalPath)
            .Where(File.Exists).ToList();
        if (paths is null || paths.Count == 0) return;

        var items = paths.Select(p => (Path: p, Kind: InspectDropFile(p))).ToList();
        var recognized = items.Where(x => x.Kind.Kind != "unknown").ToList();
        var bedrock = recognized.Where(x => x.Kind.Kind == "bedrock").ToList();
        recognized = recognized.Where(x => x.Kind.Kind != "bedrock").ToList();

        if (bedrock.Count > 0)
        {
            await Dialogs.MessageDialog.InfoAsync(this, "无法安装基岩版内容",
                "以下文件是基岩版（手机、主机）的资源包或存档，Java 版 Minecraft 无法安装：\n" +
                string.Join("\n", bedrock.Select(x => Path.GetFileName(x.Path))));
        }

        if (recognized.Count == 0) return;

        var target = LauncherApp.I.CurrentVersion;
        var needGameDir = recognized.Any(x => x.Kind.Kind is not ("modpack" or "bedrock"));
        if (needGameDir && target is null)
        {
            await Dialogs.MessageDialog.InfoAsync(this, "未选择实例", "请先在主页选择一个实例。");
            return;
        }

        var summary = string.Join("\n", recognized
            .GroupBy(x => x.Kind.Label)
            .Select(g => $"{g.Key} {g.Count()} 个"));
        var where = target is null ? "" : $"\n\n装到实例「{target.DisplayName}」里。";
        if (!await Dialogs.MessageDialog.ShowAsync(this, "安装拖入的文件",
                summary + where + "\n\n是否安装？", "安装", "取消"))
            return;

        _dropBusy = true;
        try
        {
            var count = 0;
            foreach (var item in recognized)
            {
                switch (item.Kind.Kind)
                {
                    case "modpack":
                        await InstallDroppedModpackAsync(item.Path);
                        count++;
                        break;
                    case "mod":
                    case "resourcepack":
                    case "shader":
                    case "save":
                        InstallDroppedSmallFile(item.Path, item.Kind.Kind, target!);
                        count++;
                        break;
                }
            }

            if (count > 0 && !recognized.Any(x => x.Kind.Kind == "modpack"))
                ShowToast("安装完成", $"{count} 个文件已复制到实例「{target!.DisplayName}」");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "拖入文件安装失败");
            await Dialogs.MessageDialog.ShowAsync(this, "安装失败", ex.Message, "确定", "", danger: true);
        }
        finally
        {
            _dropBusy = false;
        }
    }

    private void InstallDroppedSmallFile(string path, string kind, VersionInfo target)
    {
        var app = LauncherApp.I;
        var gameDir = app.Versions.GetGameDir(target.Id, app.Versions.GetInstance(target.Id), app.Settings.VersionIsolation);
        var fileName = Path.GetFileName(path);

        switch (kind)
        {
            case "mod":
            {
                var dir = Path.Combine(gameDir, "mods");
                Directory.CreateDirectory(dir);
                File.Copy(path, Path.Combine(dir, fileName), true);
                break;
            }
            case "resourcepack":
            {
                var dir = Path.Combine(gameDir, "resourcepacks");
                Directory.CreateDirectory(dir);
                var prefix = ArchiveHelper.FindFilePrefix(path, "pack.mcmeta");
                // 根目录的 zip 游戏能直接读；嵌套/rar 就解成文件夹
                if ((prefix is null || prefix.Length == 0) &&
                    !path.EndsWith(".rar", StringComparison.OrdinalIgnoreCase))
                    File.Copy(path, Path.Combine(dir, fileName), true);
                else
                    ArchiveHelper.ExtractUnderPrefix(path, Path.Combine(dir, Path.GetFileNameWithoutExtension(path)), prefix ?? "");
                break;
            }
            case "shader":
            {
                var dir = Path.Combine(gameDir, "shaderpacks");
                Directory.CreateDirectory(dir);
                var prefix = ArchiveHelper.FindShadersPrefix(path);
                if ((prefix is null || prefix.Length == 0) &&
                    !path.EndsWith(".rar", StringComparison.OrdinalIgnoreCase))
                    File.Copy(path, Path.Combine(dir, fileName), true);
                else
                    ArchiveHelper.ExtractUnderPrefix(path, Path.Combine(dir, Path.GetFileNameWithoutExtension(path)), prefix ?? "");
                break;
            }
            case "save":
            {
                var dir = Path.Combine(gameDir, "saves");
                Directory.CreateDirectory(dir);
                var prefix = ArchiveHelper.FindFilePrefix(path, "level.dat") ?? "";
                var folderName = prefix.Length > 0
                    ? prefix.TrimEnd('/').Split('/')[^1]
                    : Path.GetFileNameWithoutExtension(path);
                ArchiveHelper.ExtractUnderPrefix(path, Path.Combine(dir, folderName), prefix);
                break;
            }
        }

        Log.Info($"拖入安装：{kind} {fileName} -> {target.Id}");
        app.Versions.Refresh();
    }

    private async Task InstallDroppedModpackAsync(string archive)
    {
        var name = Path.GetFileNameWithoutExtension(archive);
        var task = TaskCenter.Begin("装整合包 " + name);
        var progress = new Progress<DownloadProgress>(p =>
        {
            task.Report(p);
        });

        try
        {
            var zipPath = ArchiveHelper.EnsureZip(archive);
            var result = await LocalModpackService.InstallAsync(zipPath, name, progress, CancellationToken.None);
            task.Done();
            LauncherApp.I.Versions.Refresh();
            ShowToast("整合包已导入", $"「{result.Name}」已创建，共 {result.Files} 个文件");
            Log.Info($"拖入整合包安装完成：{result.Name}（{result.Files} 个文件）");
        }
        catch (Exception ex)
        {
            task.Fail(ex.Message);
            throw;
        }
    }
    /// <summary>最近一次检查到的更新；没有就是 null。</summary>
    public UpdateInfo? LatestUpdate { get; private set; }

    private Dialogs.UpdateDialog? _updateDialog;

    private readonly Grid _pageLayer = new();
    private Control? _currentPage;

    public void CheckUpdatesNow() => CheckUpdatesAsync();

    /// <summary>显示更新对话框（启动检查、设置检查、更多页都会走这里）。</summary>
    public void ShowUpdateDialog(UpdateInfo info)
    {
        LatestUpdate = info;
        if (_updateDialog is { IsVisible: true })
        {
            _updateDialog.Activate();
            return;
        }
        _updateDialog = Dialogs.UpdateDialog.ShowNotification(this, info);
    }

    /// <summary>设置里改了头像样式，通知缓存的首页刷新。</summary>
    public void RefreshAvatarShape() => _launchPage?.ApplyAvatarShape();

    /// <summary>首屏动画被压住时，由启动流程在窗口显示后手动补播。</summary>
    public void RevealNow()
    {
        // 主页有自己的逐块淡入；再叠一层 PageReveal 只会重复动画、拖首屏
        if (_page == "launch") return;
        PageReveal.Play(_currentPage);
    }

    /// <summary>开发者旧版风格切换后刷新蓝图层、选中块和侧栏。</summary>
    public void ApplyLegacyStyle()
    {
        _launchPage?.ApplyStyleMode();
        RefreshThemeVisuals();
    }

    /// <summary>主题换色后强制重画整棵树（含缓存但隐藏的页面）。</summary>
    public void RefreshThemeVisuals()
    {
        try
        {
            ApplyRailTheme();
            ApplyHomeChrome();
            this.GetLogicalDescendants().OfType<Control>().ToList().ForEach(c => c.InvalidateVisual());
            InvalidateVisual();
        }
        catch { }
    }

    /// <summary>左侧渐变过渡位置（0-100）。</summary>
    public void SetBackdropFilter(double percent)
    {
        _backdropFilter = Math.Clamp(percent, 0, 100) / 100.0;
        ApplyHomeChrome();
    }

    /// <summary>右侧渐变过渡位置（0-100），0 靠右、100 靠左。</summary>
    public void SetBackdropRightFilter(double percent)
    {
        _backdropRightFilter = Math.Clamp(percent, 0, 100) / 100.0;
        ApplyHomeChrome();
    }

    /// <summary>每个页面同时铺左右两条黑色渐变；滑条是各自的过渡位置，拖动时当前页面实时更新。</summary>
    private void ApplyHomeChrome()
    {
        var leftPos = Math.Clamp(_backdropFilter, 0, 1);
        var rightPos = Math.Clamp(_backdropRightFilter, 0, 1);
        if (HomeScrim is not null) HomeScrim.IsVisible = true;
        if (RightScrim is not null) RightScrim.IsVisible = true;
        // 渐变层负责遮罩；不再用固定深色蒙版把非主页的背景盖住
        if (BackdropTint is not null) BackdropTint.Opacity = 0.0;

        var legacy = false;
        try { legacy = LauncherApp.I.Settings.LegacyEndfieldUi; } catch { }
        // 遮罩自动跟随边栏颜色：深色=墨黑、浅色=浅灰、自定义=自定义边栏背景色
        var maskHex = legacy ? "#0C0D0E" : ThemeService.RailColors.Background;
        var c = TryColor(maskHex, "#0C0D0E");
        byte Alpha(double a) => (byte)Math.Round(255 * Math.Clamp(a, 0, 1));

        // 导轨最宽 200px；左遮罩在导轨下方保持实底，避免边栏/遮罩接缝和展开时内容忽然变亮
        var guard = Bounds.Width > 300 ? Math.Clamp(200.0 / Bounds.Width, 0.0, 0.9) : 0.16;
        HomeScrim?.SetValue(Border.BackgroundProperty, leftPos <= 0.001 ? Brushes.Transparent : BuildLeftMask(leftPos, guard, c, Alpha));
        RightScrim?.SetValue(Border.BackgroundProperty, rightPos <= 0.001 ? Brushes.Transparent : BuildRightMask(rightPos, c, Alpha));
    }

    private static LinearGradientBrush BuildLeftMask(double pos, double guard, Color c, Func<double, byte> alpha)
    {
        // 从最左一路缓慢过渡到滑条位置，避免先实底再突然渐隐的生硬分界
        var solidEnd = Math.Min(pos, Math.Max(guard, Math.Min(pos * 0.1, 0.06)));
        var mid = solidEnd + (pos - solidEnd) * 0.55;
        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops = new GradientStops
            {
                new GradientStop(Color.FromArgb(alpha(0.93), c.R, c.G, c.B), 0.0),
                new GradientStop(Color.FromArgb(alpha(0.93), c.R, c.G, c.B), solidEnd),
                new GradientStop(Color.FromArgb(alpha(0.56), c.R, c.G, c.B), mid),
                new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), pos),
                new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1.0)
            }
        };
    }

    private static LinearGradientBrush BuildRightMask(double pos, Color c, Func<double, byte> alpha)
    {
        // 与左侧镜像：右边缘最黑，向左逐渐透明
        var tail = 1.0 - pos;
        var head = Math.Min(pos * 0.1, 0.06);
        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops = new GradientStops
            {
                new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 0.0),
                new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), tail),
                new GradientStop(Color.FromArgb(alpha(0.56), c.R, c.G, c.B), 1.0 - pos * 0.58),
                new GradientStop(Color.FromArgb(alpha(0.93), c.R, c.G, c.B), 1.0 - head),
                new GradientStop(Color.FromArgb(alpha(0.93), c.R, c.G, c.B), 1.0)
            }
        };
    }

    /// <summary>当前页高亮：整块信号黄，不再用左边一条指示条或右侧刻度轨。</summary>
    private void UpdateNavState(string key)
    {
        foreach (var child in NavItemsStack.Children)
        {
            if (child is not Button { Tag: string tag } button) continue;
            if (tag == key) button.Classes.Add("active");
            else button.Classes.Remove("active");
        }
    }

    private async void CheckUpdatesAsync()
    {
        try
        {
            var info = await UpdateService.CheckAsync();
            LatestUpdate = info;
            if (info is not null) ShowUpdateDialog(info);
        }
        catch (Exception ex) { Log.Warn("检查更新失败：" + ex.Message); }
    }

    private readonly System.Collections.ObjectModel.ObservableCollection<ToastItem> _toasts = new();
    private readonly Queue<ToastItem> _pendingToasts = new();
    private const int MaxToasts = 4;

    /// <summary>右上角提示条：最多叠 4 条，多的排队并在下面显示 +N，每条底部有倒计时条。</summary>
    public void ShowToast(string title, string body)
    {
        if (ToastStack.ItemsSource is null) ToastStack.ItemsSource = _toasts;

        var item = new ToastItem(title, body);
        if (_toasts.Count(x => !x.Leaving) < MaxToasts)
        {
            _toasts.Insert(0, item);
            StartToastTimer(item);
        }
        else
        {
            _pendingToasts.Enqueue(item);
            UpdateToastOverflow();
        }
    }

    /// <summary>提示条挂进可视树后再淡入 + 弹出来；先挂载再置 1，避免创建瞬间就完整显示。</summary>
    private void ToastItem_Loaded(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control control || control.DataContext is not ToastItem item || item.Animated) return;
        item.Animated = true;
        item.OpacityValue = 1;
        UiMotion.PopToast(control);
    }

    private void StartToastTimer(ToastItem item)
    {
        var started = DateTime.UtcNow;
        var lifetime = TimeSpan.FromSeconds(3.4);

        // 跟着渲染帧走：每帧算一次剩余比例，进度条和刷新率同步，而不是每 50ms 跳一格
        void Frame(TimeSpan _)
        {
            if (!_toasts.Contains(item)) return;

            var left = 1 - (DateTime.UtcNow - started).TotalMilliseconds / lifetime.TotalMilliseconds;
            if (left <= 0)
            {
                FadeOutToast(item);
                return;
            }

            item.Remaining = Math.Clamp(left * 100, 0, 100);
            RequestAnimationFrame(Frame);
        }

        RequestAnimationFrame(Frame);
    }

    /// <summary>先淡出，再把排队的那条补进来，避免“啪”一下换人。</summary>
    private void FadeOutToast(ToastItem item)
    {
        if (item.Leaving) return;
        item.Leaving = true;
        item.OpacityValue = 0;

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _toasts.Remove(item);
            if (_pendingToasts.Count > 0)
            {
                var next = _pendingToasts.Dequeue();
                _toasts.Add(next);
                StartToastTimer(next);
            }
            UpdateToastOverflow();
        };
        timer.Start();
    }
    private DispatcherTimer? _toastChipTimer;

    private void UpdateToastOverflow()
    {
        _toastChipTimer?.Stop();
        if (_pendingToasts.Count > 0)
        {
            var wasVisible = ToastOverflowChip.IsVisible && ToastOverflowChip.Opacity > 0.05;
            ToastOverflowText.Text = "+" + _pendingToasts.Count;
            ToastOverflowChip.IsVisible = true;
            ToastOverflowChip.Opacity = 1;
            if (!wasVisible) UiMotion.PopChip(ToastOverflowChip);
            return;
        }

        // 队列空了：先淡出，再撤掉
        ToastOverflowChip.Opacity = 0;
        _toastChipTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _toastChipTimer.Tick += (_, _) =>
        {
            _toastChipTimer?.Stop();
            if (_pendingToasts.Count == 0) ToastOverflowChip.IsVisible = false;
        };
        _toastChipTimer.Start();
    }

    private sealed class ToastItem : System.ComponentModel.INotifyPropertyChanged
    {
        private double _remaining = 100;

        public ToastItem(string title, string body)
        {
            Title = title;
            Body = body;
        }

        public string Title { get; }
        public string Body { get; }
        public bool Leaving { get; set; }
        public bool Animated { get; set; }

        private double _opacity;
        public double OpacityValue
        {
            get => _opacity;
            set
            {
                if (Math.Abs(_opacity - value) < 0.001) return;
                _opacity = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(OpacityValue)));
            }
        }

        public double Remaining
        {
            get => _remaining;
            set
            {
                _remaining = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Remaining)));
            }
        }

        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    }

    /// <summary>底部任务条：有下载任务时显示当前任务与进度。</summary>
    private DispatcherTimer? _taskCleanupTimer;

    private void OnNotifyToast(string title, string message)
    {
        Dispatcher.UIThread.Post(() => ShowToast(title, message));
    }

    private void OnTasksChanged()
    {
        Dispatcher.UIThread.Post(UpdateTaskBar);
        if (TaskCenter.Tasks.Any(t => t.IsRunning)) return;

        // 跑完的都留一会儿给人看，6 秒后自动清掉，不然底部一直挂着“N 个任务”
        _taskCleanupTimer?.Stop();
        _taskCleanupTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _taskCleanupTimer.Tick += (_, _) =>
        {
            _taskCleanupTimer?.Stop();
            if (TaskCenter.Tasks.Any(t => t.IsRunning)) return;
            foreach (var task in TaskCenter.Tasks.Where(t => !t.IsRunning).ToList())
                TaskCenter.Tasks.Remove(task);
            UpdateTaskBar();
        };
        _taskCleanupTimer.Start();
    }

    private void UpdateTaskBar()
    {
        var running = TaskCenter.Tasks.FirstOrDefault(t => t.IsRunning);
        var count = TaskCenter.Tasks.Count(t => t.IsRunning);
        TaskBarButton.IsVisible = TaskCenter.Tasks.Count > 0;
        if (running is null)
        {
            TaskBarProgress.IsVisible = false;
            TaskSummary.Text = TaskCenter.Tasks.Count > 0
                ? $"{TaskCenter.Tasks.Count} 个任务已完成"
                : "就绪";
            TaskBarButton.Content = "任务";
            return;
        }

        TaskBarProgress.IsVisible = true;
        TaskBarProgress.Value = running.BarValue;
        TaskSummary.Text = (count > 1 ? $"{count} 个任务在跑，" : "") + running.Title +
                           (string.IsNullOrEmpty(running.PercentText) ? "" : "，" + running.PercentText);
        TaskBarButton.Content = "任务";
    }

    private Dialogs.TaskListWindow? _taskWindow;

    public void OpenTaskWindow() => OpenTasks_Click(null, new RoutedEventArgs());

    private void OpenTasks_Click(object? sender, RoutedEventArgs e)
    {
        if (_taskWindow is { IsVisible: true })
        {
            _taskWindow.Activate();
            return;
        }

        _taskWindow = new Dialogs.TaskListWindow();
        _taskWindow.Closed += (_, _) => _taskWindow = null;
        _taskWindow.Show(this);
    }

    /// <summary>丢掉缓存重建当前页，用来重放进入动画。</summary>
    public void ReplayCurrentPage()
    {
        switch (_page)
        {
            case "launch": _launchPage = null; break;
            case "settings": _settingsPage = null; break;
            case "versions": _versionsPage = null; break;
            case "download": _downloadPage = null; break;
            case "multiplayer": _multiplayerPage = null; break;
            case "sync": _syncPage = null; break;
            case "error": _errorPage = null; break;
            case "more": _morePage = null; break;
            default: _previewPage = null; break;
        }
        ShowPage(_page);
    }

    /// <summary>拖亮度滑条时只改不透明度，不重新解码整张图。</summary>
    public void SetBackdropOpacity(double opacity)
    {
        _backdropAlpha = Math.Clamp(opacity <= 0 ? 0.34 : opacity, 0.05, 1);
        Backdrop.Opacity = _backdropAlpha;
    }

    /// <summary>按设置给左侧导航栏上色：背景不透明度、文字色、图标色。导航高亮仍固定走信号黄。</summary>
    public void ApplyRailTheme()
    {
        var legacy = false;
        try { legacy = LauncherApp.I.Settings.LegacyEndfieldUi; } catch { }
        var (railBg, railText, railIcon, railOpacity) = legacy
            ? ("#0C0D0E", "#F2F1EA", "#F2F1EA", 1.0)
            : ThemeService.RailColors;

        var bg = TryColor(railBg, "#171819");
        var alpha = (byte)Math.Round(Math.Clamp(railOpacity, 0.2, 1.0) * 255);
        NavRail.Background = new SolidColorBrush(Color.FromArgb(alpha, bg.R, bg.G, bg.B));

        SetResourceColor("RailTextBrush", railText, "#F5F5F3");
        SetResourceColor("RailIconBrush", railIcon, "#F5F5F3");
        // 当前项用侧栏同色系的轻微抬升块 + 底部强调色细线，不再反白或整块铺色
        var railColor = TryColor(railBg, "#171819");
        var railDark = (0.2126 * railColor.R + 0.7152 * railColor.G + 0.0722 * railColor.B) / 255.0 < 0.55;
        SetResourceColor("RailBorderBrush", railDark ? "#26FFFFFF" : "#26000000", "#26FFFFFF");
        if (legacy)
        {
            // 旧版终末地风格：当前项恢复信号黄整块
            SetResourceColor("RailActiveBgBrush", "#FFEF00", "#FFEF00");
            SetResourceColor("RailActiveFgBrush", "#171819", "#171819");
        }
        else
        {
            SetResourceColor("RailActiveBgBrush", railDark ? "#26FFFFFF" : "#1F000000", "#26FFFFFF");
            SetResourceColor("RailActiveFgBrush", railDark ? "#F5F5F3" : "#171819", "#F5F5F3");
        }
        if (BlueprintLayer is not null) BlueprintLayer.IsVisible = legacy;
        RailVersionLabel.Foreground = new SolidColorBrush(TryColor(railText, "#F5F5F3"));
        // 遮罩颜色跟随边栏；边栏取色后同步刷新遮罩
        ApplyHomeChrome();
    }

    private static void SetResourceColor(string key, string hex, string fallback)
    {
        if (Application.Current is null) return;
        if (!Application.Current.Resources.TryGetResource(key, null, out var value) || value is not SolidColorBrush brush) return;
        brush.Color = TryColor(hex, fallback);
    }

    private static Color TryColor(string? text, string fallback)
        => Color.TryParse(string.IsNullOrWhiteSpace(text) ? fallback : text, out var c) ? c : Color.Parse(fallback);

    /// <summary>设置页换背景时调这个，先把旧的清掉再按新设置加载。</summary>
    public void RefreshBackdrop()
    {
        _backdropGeneration++;
        try { StopWebWallpaper(); } catch { }
        try
        {
            _backdropTimer?.Stop();
            _animated?.Dispose();
            _animated = null;
        }
        catch { }
        Backdrop.Source = null;
        Backdrop.IsVisible = false;
        _backdropPath = null;
        ApplyBackdrop();
    }

    /// <summary>背景：自定义图片或 Wallpaper Engine 当前壁纸，取不到就保持纯色。</summary>
    private void ApplyBackdrop()
    {
        var settings = LauncherApp.I.Settings;
        if (settings.BackgroundMode == "custom")
        {
            // 数据目录搬过家时旧路径会失效，按文件名去 Pictures 里捞一次
            var stored = settings.BackgroundImage;
            if (!string.IsNullOrWhiteSpace(stored) && stored != "none" && !File.Exists(stored))
            {
                var byName = Path.Combine(BackgroundService.Folder, Path.GetFileName(stored));
                if (File.Exists(byName))
                {
                    settings.BackgroundImage = byName;
                    LauncherApp.I.Save();
                }
            }

            var missing = string.IsNullOrWhiteSpace(settings.BackgroundImage) ||
                          settings.BackgroundImage == "none" ||
                          !File.Exists(settings.BackgroundImage);
            var picked = settings.RandomCustomBackground || missing ? BackgroundService.PickRandom() : null;
            if (string.IsNullOrEmpty(picked) && missing) picked = BackgroundService.PickLatest();
            if (!string.IsNullOrEmpty(picked))
            {
                settings.BackgroundImage = picked;
                LauncherApp.I.Save();
            }
        }

        _ = LoadBackdropAsync(settings.BackgroundMode, settings.BackgroundImage, settings.BackgroundImageOpacity,
            _backdropGeneration);
    }

    private async Task LoadBackdropAsync(string mode, string customPath, double opacity, int generation)
    {
        string? path = null;
        try
        {
            if (mode == "custom" && !string.IsNullOrWhiteSpace(customPath) && customPath != "none" && File.Exists(customPath))
                path = customPath;
            else if (mode == "wallpaper")
                path = await Task.Run(WallpaperEngineService.GetCurrentWallpaper);
        }
        catch (Exception ex) { Console.WriteLine("backdrop: " + ex.Message); }

        if (generation != _backdropGeneration) return;
        if (string.IsNullOrEmpty(path) || path == _backdropPath) return;
        try
        {
            if (path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".htm", StringComparison.OrdinalIgnoreCase))
            {
                StartWebWallpaper(path, opacity, generation);
                _backdropPath = path;
                return;
            }

            _backdropAlpha = Math.Clamp(opacity <= 0 ? 0.34 : opacity, 0.05, 1);

            // 视频壁纸（Wallpaper Engine 的 mp4/webm 项目或自定义视频）：用 WebView2 播放并抓帧
            if (BackgroundService.IsVideo(path) && !AnimatedBackdrop.LooksAnimated(path))
            {
                StopAnimatedBackdrop();
                // 先显示同目录预览图，WebView2 第一帧到达后会替换；播放失败也不至于只剩黑屏
                var preview = WallpaperEngineService.FindPreviewFor(path);
                if (!string.IsNullOrWhiteSpace(preview))
                {
                    try
                    {
                        var still = await Task.Run(() => new Bitmap(preview));
                        if (generation != _backdropGeneration) { still.Dispose(); return; }
                        StopWebWallpaper();
                        Backdrop.Source = still;
                        Backdrop.IsVisible = true;
                        Backdrop.Opacity = _backdropAlpha;
                    }
                    catch { }
                }
                if (generation != _backdropGeneration) return;
                var html = CreateVideoWallpaperHtml(path);
                StartWebWallpaper(html, opacity, generation);
                _backdropPath = path;
                return;
            }

            if (AnimatedBackdrop.LooksAnimated(path))
            {
                StopWebWallpaper();
                var animated = await Task.Run(() => AnimatedBackdrop.Load(path));
                if (generation != _backdropGeneration)
                {
                    animated?.Dispose();
                    return;
                }
                if (animated is not null)
                {
                    StopAnimatedBackdrop();
                    _animated = animated;
                    Backdrop.Source = animated.Current;
                    Backdrop.IsVisible = true;
                    Backdrop.Opacity = Math.Clamp(opacity <= 0 ? 0.34 : opacity, 0.05, 1);
                    StartAnimatedBackdrop();
                    _backdropPath = path;
                    return;
                }
            }

            // 切回静态图时停掉之前的动图/网页/视频播放器，避免旧帧继续覆盖
            StopWebWallpaper();
            StopAnimatedBackdrop();
            // 大图解码挪到线程池；9MB 的壁纸在主线程解码会直接卡住首帧
            var bitmap = await Task.Run(() => new Bitmap(path));
            if (generation != _backdropGeneration)
            {
                bitmap.Dispose();
                return;
            }
            Backdrop.Source = bitmap;
            Backdrop.IsVisible = true;
            Backdrop.Opacity = Math.Clamp(opacity <= 0 ? 0.34 : opacity, 0.05, 1);
            _backdropPath = path;
        }
        catch (Exception ex)
        {
            Console.WriteLine("backdrop load: " + ex.Message);
        }
    }

    /// <summary>生成一个本地 HTML，用 WebView2 的 video 播放 mp4/webm 等视频壁纸。</summary>
    private static string CreateVideoWallpaperHtml(string videoPath)
    {
        var dir = Path.Combine(AppPaths.CacheDir, "WallpaperPreviews", "Video");
        Directory.CreateDirectory(dir);
        var stamp = File.Exists(videoPath) ? File.GetLastWriteTimeUtc(videoPath).Ticks : 0;
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(videoPath + "|" + stamp)))[..12].ToLowerInvariant();
        var html = Path.Combine(dir, "video-" + key + ".html");
        var src = new Uri(videoPath).AbsoluteUri;
        var content = "<!doctype html><html><head><meta charset=\"utf-8\">" +
                      "<style>html,body{margin:0;padding:0;width:100%;height:100%;background:#000;overflow:hidden}" +
                      "video{position:fixed;inset:0;width:100%;height:100%;object-fit:cover;background:#000}</style></head><body>" +
                      "<video id=\"v\" src=\"" + src + "\" autoplay loop muted playsinline preload=\"auto\"></video>" +
                      "<script>const v=document.getElementById('v');v.muted=true;v.play().catch(()=>{});v.addEventListener('canplay',()=>v.play().catch(()=>{}));</script>" +
                      "</body></html>";
        File.WriteAllText(html, content, new System.Text.UTF8Encoding(false));
        return html;
    }

    private Vermilune.WebHost.WebWallpaperHost? _webWallpaper;

    private static int WallpaperFps()
    {
        var s = LauncherApp.I.Settings;
        // 原生档：不按 15/30/60 限制；视频/网页按 60 帧抓帧，尽量保留源帧率
        return s.WallpaperFrameRateNative ? 60 : Math.Clamp(s.WallpaperFrameRate, 5, 60);
    }

    /// <summary>设置里切换动态壁纸帧率时立即应用到正在播放的视频/网页壁纸。</summary>
    public void ApplyWallpaperFrameRate() => _webWallpaper?.SetFps(WallpaperFps());

    private void StartWebWallpaper(string htmlPath, double opacity, int generation)
    {
        StopWebWallpaper();
        var host = new Vermilune.WebHost.WebWallpaperHost(WallpaperFps(),
            (int)Math.Max(640, ClientSize.Width), (int)Math.Max(360, ClientSize.Height));
        var alpha = Math.Clamp(opacity <= 0 ? 0.34 : opacity, 0.05, 1);
        host.FrameReady += bytes => _ = Task.Run(() =>
        {
            try
            {
                using var stream = new MemoryStream(bytes);
                var frame = new Bitmap(stream);
                Dispatcher.UIThread.Post(() =>
                {
                    if (generation != _backdropGeneration) return;
                    Backdrop.Source = frame;
                    Backdrop.IsVisible = true;
                    Backdrop.Opacity = _backdropAlpha;
                });
            }
            catch { }
        });
        host.Start(htmlPath);
        _webWallpaper = host;
    }

    private void StopWebWallpaper()
    {
        _webWallpaper?.Dispose();
        _webWallpaper = null;
    }

    private AnimatedBackdrop? _animated;
    private DispatcherTimer? _backdropTimer;

    private void StartAnimatedBackdrop()
    {
        if (_animated is null) return;
        _backdropTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_animated.CurrentDelay) };
        _backdropTimer.Tick += (_, _) =>
        {
            if (_animated is null) return;
            if (UiAnimationGate.Busy) return;
            if (!_animated.Advance()) return;
            Backdrop.Source = _animated.Current;
            if (_backdropTimer is not null)
                _backdropTimer.Interval = TimeSpan.FromMilliseconds(_animated.CurrentDelay);
        };
        _backdropTimer.Start();
    }

    private void StopAnimatedBackdrop()
    {
        _backdropTimer?.Stop();
        _backdropTimer = null;
        _animated?.Dispose();
        _animated = null;
    }

    /// <summary>调试：验证动图背景的帧是否在推进。</summary>
    private async Task AnimTestAsync()
    {
        await Task.Delay(300);
        var settings = LauncherApp.I.Settings;
        var path = settings.BackgroundImage;
        var anim = AnimatedBackdrop.Load(path);
        Console.WriteLine($"frames={(anim?.FrameCount ?? 0)}");
        if (anim is not null)
        {
            var seen = new HashSet<string>();
            for (var i = 0; i < 12; i++)
            {
                anim.Advance();
                seen.Add(anim.CurrentDelay + ":" + (anim.Current?.Size.Width ?? 0) + "x" + (anim.Current?.Size.Height ?? 0));
                await Task.Delay(60);
            }
            Console.WriteLine($"distinct={seen.Count} first={anim.CurrentDelay}");
            anim.Dispose();
        }
        Close();
    }

    private async Task ShotUpdateAsync(UpdateInfo info)
    {
        var dialog = Dialogs.UpdateDialog.Create(info);
        dialog.Show(this);
        try
        {
            var pos = this.PointToScreen(new Point(76, 56));
            dialog.Position = new PixelPoint((int)pos.X, (int)pos.Y);
        }
        catch { }
        await Task.Delay(900);
        try
        {
            var scaling = RenderScaling;
            var w = (int)Math.Round(dialog.ClientSize.Width * scaling);
            var h = (int)Math.Round(dialog.ClientSize.Height * scaling);
            var bmp = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96 * scaling, 96 * scaling));
            bmp.Render(dialog);
            bmp.Save(Path.Combine(Path.GetTempPath(), "ava-update.png"));
        }
        catch (Exception ex) { Console.WriteLine("update shot failed: " + ex.Message); }
        Close();
    }

    /// <summary>调试：截一张账户对话框的图。</summary>
    private async Task ShotAccountAsync()
    {
        var dialog = new Dialogs.AccountDialog();
        _ = dialog.ShowDialog(this);
        await Task.Delay(800);
        try
        {
            var scaling = RenderScaling;
            var w = (int)Math.Round(dialog.ClientSize.Width * scaling);
            var h = (int)Math.Round(dialog.ClientSize.Height * scaling);
            var bmp = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96 * scaling, 96 * scaling));
            bmp.Render(dialog);
            bmp.Save(Path.Combine(Path.GetTempPath(), "ava-account.png"));
        }
        catch (Exception ex) { Console.WriteLine("account shot failed: " + ex.Message); }
        dialog.Close();
        Close();
    }

    /// <summary>调试：截一张 Mod 搜索对话框的图。</summary>
    private async Task ShotModSearchAsync()
    {
        var version = LauncherApp.I.Versions.Versions.FirstOrDefault();
        var dialog = version is null
            ? new Dialogs.ModSearchDialog(new VersionInfo { Id = "demo", MinecraftVersion = "1.21.1", Loader = LoaderKind.Fabric })
            : new Dialogs.ModSearchDialog(version);
        _ = dialog.ShowDialog(this);
        await Task.Delay(700);
        try
        {
            var scaling = RenderScaling;
            var w = (int)Math.Round(dialog.ClientSize.Width * scaling);
            var h = (int)Math.Round(dialog.ClientSize.Height * scaling);
            var bmp = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96 * scaling, 96 * scaling));
            bmp.Render(dialog);
            bmp.Save(Path.Combine(Path.GetTempPath(), "ava-modsearch.png"));
        }
        catch (Exception ex) { Console.WriteLine("modsearch shot failed: " + ex.Message); }
        dialog.Close();
        Close();
    }

    /// <summary>调试：截一张调试面板的图。</summary>
    private async Task ShotDebugAsync()
    {
        var dialog = new Dialogs.DebugDialog();
        _ = dialog.ShowDialog(this);
        await Task.Delay(700);
        try
        {
            var scaling = RenderScaling;
            var w = (int)Math.Round(dialog.ClientSize.Width * scaling);
            var h = (int)Math.Round(dialog.ClientSize.Height * scaling);
            var bmp = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96 * scaling, 96 * scaling));
            bmp.Render(dialog);
            bmp.Save(Path.Combine(Path.GetTempPath(), "ava-debug.png"));
        }
        catch (Exception ex) { Console.WriteLine("debug shot failed: " + ex.Message); }
        dialog.Close();
        Close();
    }

    /// <summary>调试：截一张实例设置对话框的图。</summary>
    private async Task ShotInstanceAsync()
    {
        var version = LauncherApp.I.Versions.Versions.FirstOrDefault();
        var dialog = version is null
            ? new Dialogs.InstanceSettingsDialog("demo", "演示实例")
            : new Dialogs.InstanceSettingsDialog(version.Id, version.DisplayName);
        _ = dialog.ShowDialog<bool>(this);
        await Task.Delay(800);
        try
        {
            var scaling = RenderScaling;
            var w = (int)Math.Round(dialog.ClientSize.Width * scaling);
            var h = (int)Math.Round(dialog.ClientSize.Height * scaling);
            var bmp = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96 * scaling, 96 * scaling));
            bmp.Render(dialog);
            bmp.Save(Path.Combine(Path.GetTempPath(), "ava-instance.png"));
        }
        catch (Exception ex) { Console.WriteLine("instance shot failed: " + ex.Message); }
        dialog.Close(false);
        Close();
    }

    /// <summary>调试：截一张微软登录对话框的图。</summary>
    private async Task ShotLoginAsync()
    {
        var dialog = new Dialogs.LoginDialog();
        _ = dialog.ShowDialog<bool>(this);
        await Task.Delay(4500);
        try
        {
            var scaling = RenderScaling;
            var w = (int)Math.Round(dialog.ClientSize.Width * scaling);
            var h = (int)Math.Round(dialog.ClientSize.Height * scaling);
            var bmp = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96 * scaling, 96 * scaling));
            bmp.Render(dialog);
            bmp.Save(Path.Combine(Path.GetTempPath(), "ava-login.png"));
        }
        catch (Exception ex) { Console.WriteLine("login shot failed: " + ex.Message); }
        dialog.Close(false);
        Close();
    }

    /// <summary>调试：截一张安装对话框的图。</summary>
    private async Task ShotInstallAsync()
    {
        var dialog = new Dialogs.InstallDialog();
        _ = dialog.ShowDialog<bool>(this);
        await Task.Delay(4000);
        try
        {
            var scaling = RenderScaling;
            var w = (int)Math.Round(dialog.ClientSize.Width * scaling);
            var h = (int)Math.Round(dialog.ClientSize.Height * scaling);
            var bmp = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96 * scaling, 96 * scaling));
            bmp.Render(dialog);
            bmp.Save(Path.Combine(Path.GetTempPath(), "ava-install.png"));
        }
        catch (Exception ex) { Console.WriteLine("install shot failed: " + ex.Message); }
        dialog.Close(false);
        Close();
    }

    /// <summary>调试：截一张皮肤选择对话框的图。</summary>
    private async Task ShotGameFolderAsync()
    {
        var dialog = new Dialogs.GameFolderDialog();
        _ = dialog.ShowDialog<bool>(this);
        await Task.Delay(1200);
        try
        {
            var scaling = RenderScaling;
            var w = (int)Math.Round(dialog.ClientSize.Width * scaling);
            var h = (int)Math.Round(dialog.ClientSize.Height * scaling);
            var bmp = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96 * scaling, 96 * scaling));
            bmp.Render(dialog);
            bmp.Save(Path.Combine(Path.GetTempPath(), "ava-gamefolder.png"));
        }
        catch (Exception ex) { Console.WriteLine("gamefolder shot failed: " + ex.Message); }
        dialog.Close(false);
        Close();
    }

    private async Task ShotCapeAsync()
    {
        var dialog = new Dialogs.CapeDialog();
        _ = dialog.ShowDialog<bool>(this);
        await Task.Delay(1800);
        try
        {
            var scaling = RenderScaling;
            var w = (int)Math.Round(dialog.ClientSize.Width * scaling);
            var h = (int)Math.Round(dialog.ClientSize.Height * scaling);
            var bmp = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96 * scaling, 96 * scaling));
            bmp.Render(dialog);
            bmp.Save(Path.Combine(Path.GetTempPath(), "ava-cape.png"));
        }
        catch (Exception ex) { Console.WriteLine("cape shot failed: " + ex.Message); }
        dialog.Close(false);
        Close();
    }

    private async Task ShotSkinAsync()
    {
        var dialog = new Dialogs.SkinDialog();
        _ = dialog.ShowDialog<bool>(this);
        await Task.Delay(900);
        try
        {
            var scaling = RenderScaling;
            var w = (int)Math.Round(dialog.ClientSize.Width * scaling);
            var h = (int)Math.Round(dialog.ClientSize.Height * scaling);
            var bmp = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96 * scaling, 96 * scaling));
            bmp.Render(dialog);
            bmp.Save(Path.Combine(Path.GetTempPath(), "ava-skin.png"));
        }
        catch (Exception ex) { Console.WriteLine("skin shot failed: " + ex.Message); }
        dialog.Close(false);
        Close();
    }

    /// <summary>调试：截一张对话框的图。</summary>
    private async Task ShotDialogAsync()
    {
        var dialog = new Dialogs.MessageDialog();
        dialog.TitleText.Text = "删除实例";
        dialog.BodyText.Text = "确定删除「YSMMM」？\n实例目录会移入回收站，存档和 Mod 会一并移走。";
        dialog.OkButton.Content = "删除";
        dialog.OkButton.Classes.Add("danger");
        dialog.CancelButton.Content = "取消";
        _ = dialog.ShowDialog<bool?>(this);
        await Task.Delay(700);
        try
        {
            var scaling = RenderScaling;
            var w = (int)Math.Round(dialog.ClientSize.Width * scaling);
            var h = (int)Math.Round(dialog.ClientSize.Height * scaling);
            var bmp = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96 * scaling, 96 * scaling));
            bmp.Render(dialog);
            bmp.Save(Path.Combine(Path.GetTempPath(), "ava-dialog.png"));
        }
        catch (Exception ex) { Console.WriteLine("dialog shot failed: " + ex.Message); }
        dialog.Close(false);
        Close();
    }

    /// <summary>切换页面。没移植完成的页面暂时落在主题预览页上。</summary>
    /// <summary>打开版本页并选中某个实例，看它的 MODS/资源。</summary>
    public void ShowInstanceResources(string versionId)
    {
        ShowPage("versions");
        var page = _pageLayer.Children.OfType<VersionsPage>().FirstOrDefault();
        page?.SelectInstance(versionId);
    }
    public void ShowPage(string key)
    {
        var page = CreatePage(key);

        // 页面只挂一次，之后靠 IsVisible 切换：避免每次切页都重跑 Loaded 里的加载逻辑
        if (!ReferenceEquals(page.Parent, _pageLayer)) _pageLayer.Children.Add(page);
        foreach (var child in _pageLayer.Children)
            if (child is Control control) control.IsVisible = ReferenceEquals(control, page);

        _currentPage = page;
        _page = key;
        UpdateNavState(key);
        if (key == "launch") _launchPage?.RefreshVersionsFromApp();
        ApplyHomeChrome();
        if (page is SettingsPage sett && Environment.GetCommandLineArgs().Contains("--advanced"))
            Dispatcher.UIThread.Post(sett.ShowAdvanced, DispatcherPriority.Loaded);
        if (page is DownloadPage di && Environment.GetCommandLineArgs().Contains("--installer-tab"))
            Dispatcher.UIThread.Post(di.ShowInstallerTab, DispatcherPriority.Loaded);
        if (page is DownloadPage dl && Environment.GetCommandLineArgs().Contains("--community"))
            Dispatcher.UIThread.Post(dl.ShowCommunityTab, DispatcherPriority.Loaded);
        if (page is DownloadPage dlt && Environment.GetCommandLineArgs().Contains("--community-test"))
        {
            Dispatcher.UIThread.Post(dlt.ShowCommunityTab, DispatcherPriority.Loaded);
            dlt.RunCommunityTest();
        }
        // 报错页再次切回来时重新扫一遍，已经修掉的 Mod 问题不该继续挂着
        if (page is ErrorPage errorPage && errorPage.IsLoaded)
            Dispatcher.UIThread.Post(errorPage.RefreshOnShow, DispatcherPriority.Background);

        // 切页后整页内容逐块淡入，见 PageReveal；启动首屏等主窗口显示后再播
        PageHost.Opacity = 1;
        if (PageReveal.ConsumeSuppress()) return;
        Dispatcher.UIThread.Post(() => PageReveal.Play(_currentPage), DispatcherPriority.Loaded);
    }

    private Control CreatePage(string key) => key switch
    {
        "launch" => _launchPage ??= new LaunchPage(),
        "settings" => _settingsPage ??= new SettingsPage(),
        "versions" => _versionsPage ??= new VersionsPage(),
        "download" => _downloadPage ??= new DownloadPage(),
        "multiplayer" => _multiplayerPage ??= new MultiplayerPage(),
        "sync" => _syncPage ??= new SyncPage(),
        "error" => _errorPage ??= new ErrorPage(),
        "more" => _morePage ??= new MorePage(),
        _ => _previewPage ??= new ThemePreviewPage()
    };

    /// <summary>启动时先把各页的 XAML 建好（不挂载，避免触发 Loaded 里的数据加载），切页时省掉解析开销。</summary>
    public async Task PrewarmPagesAsync()
    {
        foreach (var key in new[] { "settings", "versions", "download", "multiplayer", "sync", "error", "more" })
        {
            try { CreatePage(key); }
            catch (Exception ex) { Log.Warn("预热页面失败：" + key + "：" + ex.Message); }
            // 每建一页让出一帧，别把首屏动画整个卡住
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        // 截图时锁定主页，避免鼠标/按键把页面切走
        if (ShotLockHome) return;
        // 页面快捷键：用户正在输入时不能抢键（比如搜 jk 或输数字）。
        if (e.Handled) return;
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (IsTextInputFocused()) return;

        var token = Shortcuts.Token(e.Key);
        if (token is null) return;
        var app = LauncherApp.I;
        if (app.Settings is null) return;
        var settings = app.Settings;

        var index = Math.Max(0, Array.IndexOf(PageKeys, _page));
        if (Shortcuts.Matches(settings, "next", token) || Shortcuts.Matches(settings, "nextArrow", token))
            index = Math.Min(PageKeys.Length - 1, index + 1);
        else if (Shortcuts.Matches(settings, "prev", token) || Shortcuts.Matches(settings, "prevArrow", token))
            index = Math.Max(0, index - 1);
        else
        {
            var direct = -1;
            for (var i = 0; i < PageKeys.Length; i++)
            {
                if (Shortcuts.Matches(settings, "page:" + PageKeys[i], token))
                {
                    direct = i;
                    break;
                }
            }
            if (direct < 0) return;
            index = direct;
        }

        e.Handled = true;
        ShowPage(PageKeys[index]);
    }

    private bool IsTextInputFocused()
    {
        try
        {
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            for (var current = focused as Visual; current is not null; current = current.GetVisualParent())
            {
                if (current is TextBox or AutoCompleteBox or NumericUpDown or ComboBox) return true;
            }
            return focused is TextBox or AutoCompleteBox or NumericUpDown or ComboBox;
        }
        catch { return false; }
    }

    private static bool ShotLockHome => Environment.GetCommandLineArgs().Contains("--shot-lock-home");

    private void Nav_Click(object? sender, RoutedEventArgs e)
    {
        if (ShotLockHome) return;
        if (sender is Button { Tag: string key }) ShowPage(key);
    }

    private bool _screenFitted;

    /// <summary>窗口按屏幕工作区自适应：默认 1200x760 放不下就直接最大化，避免下半截落在屏幕外。</summary>
    private void FitWindowToScreen()
    {
        if (_screenFitted) return;
        _screenFitted = true;
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null) return;
        var area = screen.WorkingArea;
        var scale = screen.Scaling > 0 ? screen.Scaling : 1.0;
        var availW = area.Width / scale;
        var availH = area.Height / scale;
        if (availW >= Width && availH >= Height) return;

        var w = Math.Min(1200, Math.Max(640, availW - 16));
        var h = Math.Min(760, Math.Max(400, availH - 16));
        MinWidth = Math.Min(880, w);
        MinHeight = Math.Min(560, h);
        Width = w;
        Height = h;
        WindowState = WindowState.Maximized;
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        FitWindowToScreen();
        var args = Environment.GetCommandLineArgs();
        if (args.Contains("--font-test"))
        {
            var timer0 = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            timer0.Tick += (_, _) =>
            {
                timer0.Stop();
                FontService.Apply(FontService.Presets[3].Family);
            };
            timer0.Start();
        }
        var pageIndex = Array.IndexOf(args, "--page");
        if (pageIndex >= 0 && pageIndex + 1 < args.Length) ShowPage(args[pageIndex + 1]);
        if (args.Contains("--shot-dialog"))
        {
            _ = ShotDialogAsync();
            return;
        }
        if (args.Contains("--anim-test"))
        {
            _ = AnimTestAsync();
            return;
        }
        if (args.Contains("--shot-account"))
        {
            _ = ShotAccountAsync();
            return;
        }
        if (args.Contains("--shot-modsearch"))
        {
            _ = ShotModSearchAsync();
            return;
        }
        if (args.Contains("--shot-debug"))
        {
            _ = ShotDebugAsync();
            return;
        }
        if (args.Contains("--shot-instance"))
        {
            _ = ShotInstanceAsync();
            return;
        }
        if (args.Contains("--shot-login"))
        {
            _ = ShotLoginAsync();
            return;
        }
        if (args.Contains("--shot-install"))
        {
            _ = ShotInstallAsync();
            return;
        }
        if (args.Contains("--shot-update"))
        {
            var fake = new UpdateInfo("9.9.9", "Vermilune Aurora 9.9.9", "https://github.com/ScarletSnow123/Vermilune-Aurora/releases",
                "更新说明示例：修了一堆小问题\n边栏动画更顺\n皮肤列表去重\n同步页自动识别可同步目录",
                "https://github.com/ScarletSnow123/Vermilune-Aurora/releases/download/v9.9.9/Vermilune_Aurora.exe", 31101795,
                null, "Vermilune_Aurora.exe");
            _ = ShotUpdateAsync(fake);
            return;
        }
        if (args.Contains("--shot-gamefolder"))
        {
            _ = ShotGameFolderAsync();
            return;
        }
        if (args.Contains("--shot-cape"))
        {
            _ = ShotCapeAsync();
            return;
        }
        if (args.Contains("--shot-skin"))
        {
            _ = ShotSkinAsync();
            return;
        }
        if (!args.Any(a => a.StartsWith("--shot", StringComparison.OrdinalIgnoreCase))) return;
        if (args.Contains("--task-test"))
        {
            var fake = TaskCenter.Begin("测试任务");
            var cancelTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            cancelTimer.Tick += (_, _) =>
            {
                cancelTimer.Stop();
                fake.Cancel();
            };
            cancelTimer.Start();
        }

        if (args.Contains("--toast-test"))
        {
            for (var i = 1; i <= 6; i++) ShowToast($"通知 {i}", "连续显示 6 条通知，检查堆叠。");
        }

        if (args.Contains("--bg-alpha-test"))
        {
            var alphaTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            alphaTimer.Tick += (_, _) =>
            {
                alphaTimer.Stop();
                SetBackdropOpacity(0.95);
            };
            alphaTimer.Start();
        }

        if (args.Contains("--bg-switch-test"))
        {
            var ticker = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
            var steps = 0;
            ticker.Tick += (_, _) =>
            {
                steps++;
                LauncherApp.I.Settings.BackgroundMode = steps % 2 == 0 ? "custom" : "default";
                RefreshBackdrop();
                if (steps >= 20) ticker.Stop();
            };
            ticker.Start();
        }

        if (args.Contains("--shot-open") && this.FindControl<Border>("NavRail") is { } rail)
        {
            rail.Classes.Add("open");
            Dispatcher.UIThread.Post(() => Console.WriteLine($"rail width = {rail.Bounds.Width}"), DispatcherPriority.Background);
        }

        var delayMs = 2600;
        var delayIndex = Array.IndexOf(args, "--shot-delay");
        if (delayIndex >= 0 && delayIndex + 1 < args.Length && int.TryParse(args[delayIndex + 1], out var custom))
            delayMs = custom;

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(delayMs) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            try
            {
                var scaling = RenderScaling;
                var w = (int)Math.Round(ClientSize.Width * scaling);
                var h = (int)Math.Round(ClientSize.Height * scaling);
                var bmp = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96 * scaling, 96 * scaling));
                bmp.Render(this);
                var path = Path.Combine(Path.GetTempPath(), "ava-shot.png");
                bmp.Save(path);
                Console.WriteLine("shot " + path);
            }
            catch (Exception ex)
            {
                Console.WriteLine("shot failed: " + ex);
            }
            Close();
        };
        timer.Start();
    }

    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.Source is Button) return;
        BeginMoveDrag(e);
    }

    private void Rail_PointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is Control rail) rail.Classes.Add("open");
    }

    private void Rail_PointerExited(object? sender, PointerEventArgs e)
    {
        if (sender is Control rail) rail.Classes.Remove("open");
    }

    private void Minimize_Click(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object? sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
