using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.ComponentModel;
using System.IO.Compression;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using System.Threading;
using System.Threading.Tasks;
using Vermilune.Core;
using Vermilune.Avalonia.Views.Dialogs;

namespace Vermilune.Avalonia.Views;

public partial class VersionsPage : UserControl
{
    private sealed class EntryRow : INotifyPropertyChanged
    {
        private Bitmap? _icon;

        public EntryRow(string name, string sub, string state, string path, bool isDir, ModInfo? mod)
        {
            Name = name;
            Sub = sub;
            State = state;
            Path = path;
            IsDir = isDir;
            Mod = mod;
        }

        public string Name { get; }
        public string Sub { get; }
        public string State { get; }
        public string Path { get; }
        public bool IsDir { get; }
        public ModInfo? Mod { get; }

        public string Initial => string.IsNullOrEmpty(Name) ? "?" : Name[..1].ToUpperInvariant();

        public Bitmap? Icon
        {
            get => _icon;
            set
            {
                _icon = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed class VersionRow : INotifyPropertyChanged
    {
        private Bitmap? _icon;

        public VersionRow(VersionInfo version) => Version = version;

        public VersionInfo Version { get; }
        public string DisplayName => Version.DisplayName;
        public string SubLine => Version.SubLine;
        public bool ShowGlyph => _icon is null;
        /// <summary>是不是上次启动的实例，列表里用无框 mono 小字标「上次」。</summary>
        public bool IsCurrent { get; init; }

        public string Initial => Version.Loader switch
        {
            LoaderKind.Fabric => "F",
            LoaderKind.Forge => "Fo",
            LoaderKind.NeoForge => "N",
            LoaderKind.Quilt => "Q",
            _ => "V"
        };

        /// <summary>不同图形的视觉重心不一样，单独挪一两像素，别看着歪。</summary>
        public ITransform IconOffset => Version.Loader switch
        {
            LoaderKind.Forge or LoaderKind.NeoForge => new TranslateTransform(0, 2),
            LoaderKind.Vanilla => new TranslateTransform(1.5, 0),
            _ => new TranslateTransform(0, 0)
        };

        public Geometry? IconGeometry => Application.Current?.TryGetResource(Version.Loader switch
        {
            LoaderKind.Fabric => "LoaderIconFabric",
            LoaderKind.Forge => "LoaderIconForge",
            LoaderKind.NeoForge => "LoaderIconNeoForge",
            LoaderKind.Quilt => "LoaderIconQuilt",
            _ => "LoaderIconMinecraft"
        }, null, out var value) == true ? value as Geometry : null;

        public Bitmap? Icon
        {
            get => _icon;
            set
            {
                _icon = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowGlyph)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed class FolderRow
    {
        public string Name { get; init; } = "";
        public string Path { get; init; } = "";
        public bool IsCurrent { get; init; }
    }

    private readonly List<FolderRow> _folders = new();
    private bool _suppressFolderEvent;

    private List<VersionInfo> _all = new();
    private readonly Dictionary<string, Bitmap?> _versionIcons = new();
    private readonly System.Collections.ObjectModel.ObservableCollection<EntryRow> _mods = new();
    private VersionInfo? _selected;
    private string _modsDir = "";
    private string _resourceKind = "mods";
    private int _reloadGen;
    private int _modsGen;
    private string _modsKey = "";
    private string _modsNote = "";
    private bool _waitingForVersions;

    // 实例详情浮层：拖动偏移（相对默认位置），以及拖动起点
    private Vector _detailOffset;
    private bool _detailDragging;
    private Point _detailDragOrigin;
    private Vector _detailDragStartOffset;
    private Point _detailBasePos;
    private bool _detailResizing;
    private bool _detailMaximized;
    private bool _detailUserSized;
    private string _detailResizeEdge = "";
    private Point _detailResizeOrigin;
    private double _detailStartW, _detailStartH, _detailStartLeft, _detailStartTop;
    private double _detailRestoreW, _detailRestoreH, _detailRestoreLeft, _detailRestoreTop;
    private Window? _detailWindow;
    private Window? _detailHostWindow;

    /// <summary>弹窗的 owner：优先挂在仍可见的详情窗口上，避免页面切走后 owner 为空导致模态框卡死/崩溃。</summary>
    private Window? DialogOwner => _detailWindow is { IsVisible: true } ? _detailWindow
        : (_detailHostWindow ?? TopLevel.GetTopLevel(this) as Window);

    private TopLevel? DialogTopLevel => _detailWindow is { IsVisible: true } ? _detailWindow
        : (_detailHostWindow ?? TopLevel.GetTopLevel(this));

    public VersionsPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _detailHostWindow ??= TopLevel.GetTopLevel(this) as Window;
            // 初始化时已经扫过实例列表了；首次打开直接拿来用，别在 UI 线程再扫一遍
            Reload(false);
            // 页面只挂载一次，之后靠事件在实例列表变化时刷新（事件触发前列表已刷新）
            LauncherApp.I.VersionsChanged += () => Reload(false);
        };
    }

    private async void Reload(bool refresh = true) => await ReloadCoreAsync(refresh);

    private async Task ReloadCoreAsync(bool refresh)
    {
        var gen = ++_reloadGen;
        var app = LauncherApp.I;
        _waitingForVersions = !app.Initialized;
        if (refresh && app.Initialized)
            await Task.Run(() => app.Versions.Refresh());
        if (gen != _reloadGen) return;
        _waitingForVersions = !app.Initialized;
        _all = app.Initialized ? app.Versions.Versions.ToList() : new List<VersionInfo>();
        RefreshFolders();
        ApplyFilter(SearchBox.Text ?? "");
    }

    private void RefreshFolders()
    {
        var current = LauncherApp.I.MinecraftDir;
        var candidates = new List<(string Name, string Path)>();
        void Add(string name, string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            path = System.IO.Path.GetFullPath(path);
            if (candidates.Any(c => string.Equals(System.IO.Path.GetFullPath(c.Path), path, StringComparison.OrdinalIgnoreCase))) return;
            if (!Directory.Exists(path)) return;
            candidates.Add((name, path));
        }
        Add("官方启动器的 .minecraft", System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft"));
        Add("启动器旁的 .minecraft", System.IO.Path.Combine(AppPaths.ExeDir, ".minecraft"));
        Add("上级目录的 .minecraft", System.IO.Path.Combine(System.IO.Path.GetDirectoryName(AppPaths.ExeDir) ?? AppPaths.ExeDir, ".minecraft"));
        Add("当前目录", current);

        _folders.Clear();
        foreach (var (name, path) in candidates)
            _folders.Add(new FolderRow
            {
                Name = name,
                Path = path,
                IsCurrent = string.Equals(System.IO.Path.GetFullPath(path), System.IO.Path.GetFullPath(current), StringComparison.OrdinalIgnoreCase)
            });

        _suppressFolderEvent = true;
        FolderList.ItemsSource = null;
        FolderList.ItemsSource = _folders;
        FolderList.SelectedItem = _folders.FirstOrDefault(f => f.IsCurrent) ?? _folders.FirstOrDefault();
        _suppressFolderEvent = false;
    }

    private void Folder_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressFolderEvent) return;
        if (FolderList.SelectedItem is not FolderRow row) return;
        if (string.Equals(System.IO.Path.GetFullPath(row.Path), System.IO.Path.GetFullPath(LauncherApp.I.MinecraftDir), StringComparison.OrdinalIgnoreCase))
            return;
        SwitchDir(row.Path);
    }

    private void SwitchDir(string dir)
    {
        try
        {
            LauncherApp.I.SetMinecraftDir(dir);
            RefreshFolders();
            Reload();
            (TopLevel.GetTopLevel(this) as MainWindow)?.ShowToast("已切换目录", dir);
        }
        catch (Exception ex)
        {
            StatusText.Text = "切换失败：" + ex.Message;
        }
    }

    private async void NewFolder_Click(object? sender, RoutedEventArgs e)
    {
        var parent = await PickFolderAsync("选择目录以新建 .minecraft");
        if (string.IsNullOrWhiteSpace(parent)) return;
        try
        {
            var target = string.Equals(System.IO.Path.GetFileName(parent.TrimEnd('\\', '/')), ".minecraft", StringComparison.OrdinalIgnoreCase)
                ? parent
                : System.IO.Path.Combine(parent, ".minecraft");
            Directory.CreateDirectory(target);
            SwitchDir(target);
        }
        catch (Exception ex) { StatusText.Text = "新建失败：" + ex.Message; }
    }

    private async void AddFolder_Click(object? sender, RoutedEventArgs e)
    {
        var folder = await PickFolderAsync("选择现有 .minecraft 文件夹");
        if (string.IsNullOrWhiteSpace(folder)) return;
        try
        {
            var chosen = folder;
            var child = System.IO.Path.Combine(folder, ".minecraft");
            if (!string.Equals(System.IO.Path.GetFileName(folder.TrimEnd('\\', '/')), ".minecraft", StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(child) && !Directory.Exists(System.IO.Path.Combine(folder, "versions")))
                chosen = child;
            SwitchDir(chosen);
        }
        catch (Exception ex) { StatusText.Text = "添加失败：" + ex.Message; }
    }

    private async void ImportModpack_Click(object? sender, RoutedEventArgs e)
    {
        var top = DialogTopLevel;
        if (top?.StorageProvider is null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择整合包",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("整合包") { Patterns = new[] { "*.mrpack", "*.zip", "*.rar" } } }
        });
        var archive = files.FirstOrDefault()?.Path.LocalPath;
        if (string.IsNullOrWhiteSpace(archive)) return;
        try
        {
            StatusText.Text = "正在导入整合包…";
            var result = await LocalModpackService.InstallAsync(archive!, System.IO.Path.GetFileNameWithoutExtension(archive!),
                new Progress<DownloadProgress>(p => StatusText.Text = p.Stage + "  " + (int)Math.Round(p.Fraction * 100) + "%"),
                CancellationToken.None);
            LauncherApp.I.Versions.Refresh();
            Reload();
            StatusText.Text = $"已导入「{result.Name}」，{result.Files} 个文件。";
        }
        catch (Exception ex) { StatusText.Text = "导入失败：" + ex.Message; }
    }

    private async Task<string?> PickFolderAsync(string title)
    {
        var top = DialogTopLevel;
        if (top?.StorageProvider is null) return null;
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return folders.FirstOrDefault()?.Path.LocalPath;
    }

    private void ApplyFilter(string keyword)
    {
        var items = string.IsNullOrWhiteSpace(keyword)
            ? _all
            : _all.Where(v => v.Id.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                              || v.DisplayName.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                              || v.MinecraftVersion.Contains(keyword, StringComparison.OrdinalIgnoreCase)).ToList();

        var currentId = LauncherApp.I.Settings.LastVersion;
        var rows = items.Select(v => new VersionRow(v)
        {
            Icon = _versionIcons.TryGetValue(v.Id, out var icon) ? icon : null,
            IsCurrent = !string.IsNullOrEmpty(currentId) && string.Equals(v.Id, currentId, StringComparison.OrdinalIgnoreCase)
        }).ToList();
        VersionList.ItemsSource = rows;

        var empty = rows.Count == 0;
        var initializing = _waitingForVersions && _all.Count == 0;
        EmptyState.IsVisible = empty && !initializing;
        VersionList.IsVisible = !empty;
        VersionSkeleton.IsVisible = initializing;
        ListCountText.Text = initializing ? "" : $"{rows.Count} 个";
        EmptyTitle.Text = _all.Count > 0 ? "未找到" : "暂无实例";
        EmptyHint.Text = _all.Count > 0
            ? "更换关键词或清空搜索。"
            : "导入整合包，或在左侧新建 .minecraft。";

        if (items.Count == 0) ShowDetail(null);
        else
        {
            var current = _selected is null ? null : rows.FirstOrDefault(r => r.Version.Id == _selected.Id);
            VersionList.SelectedItem = current ?? rows[0];
        }
        _ = LoadVersionIconsAsync(items);
    }

    /// <summary>从主页「资源」跳过来：选中指定实例并回到 MODS 页签。</summary>
    public void SelectInstance(string versionId)
    {
        if (string.IsNullOrWhiteSpace(versionId)) return;
        if (LauncherApp.I.Initialized) LauncherApp.I.Versions.Refresh();
        _all = LauncherApp.I.Initialized ? LauncherApp.I.Versions.Versions.ToList() : new List<VersionInfo>();
        SearchBox.Text = "";
        ApplyFilter("");
        ModsTab.IsChecked = true;
        var rows = VersionList.ItemsSource as IEnumerable<VersionRow>;
        var row = rows?.FirstOrDefault(r => string.Equals(r.Version.Id, versionId, StringComparison.OrdinalIgnoreCase));
        if (row is not null) VersionList.SelectedItem = row;
        PrepareDetailOpen();
        if (row is not null) ShowDetail(row.Version, forceLoad: true);
        ResetDetailScroll();
    }
    private void Search_Changed(object? sender, TextChangedEventArgs e) => ApplyFilter(SearchBox.Text ?? "");

    private void List_SelectionChanged(object? sender, SelectionChangedEventArgs e) => ShowDetail((VersionList.SelectedItem as VersionRow)?.Version);

    private void VersionList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (RowFromSource(e.Source) is { } row) OpenDetail(row);
    }

    /// <summary>整个实例行都是“打开详情”的点击区；行内按钮交给按钮自己处理。</summary>
    private void VersionList_Tapped(object? sender, TappedEventArgs e)
    {
        if (RowFromSource(e.Source) is { } row) OpenDetail(row);
    }

    private static VersionRow? RowFromSource(object? source)
    {
        if (source is not Control control) return null;
        if (control is Button || control.FindAncestorOfType<Button>(includeSelf: true) is not null) return null;
        return control.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as VersionRow;
    }

    private void RowDetails_Click(object? sender, RoutedEventArgs e)
    {
        if (RowVersion(sender) is not { } version) return;
        var rows = VersionList.ItemsSource as IEnumerable<VersionRow>;
        var row = rows?.FirstOrDefault(r => string.Equals(r.Version.Id, version.Id, StringComparison.OrdinalIgnoreCase));
        if (row is not null) OpenDetail(row);
    }

    private void OpenDetail(VersionRow row)
    {
        VersionList.SelectedItem = row;
        PrepareDetailOpen();
        ShowDetail(row.Version, forceLoad: true);
        ResetDetailScroll();
    }

    private void CloseDetails_Click(object? sender, RoutedEventArgs e)
    {
        CloseDetailWindow();
    }

    // ---------- 实例详情浮层拖动 ----------
    /// <summary>详情放在独立模型窗口里：可以拖出主窗口、切换页面不消失，也不阻塞主窗口。</summary>
    private void PrepareDetailOpen()
    {
        EnsureDetailWindow();
        if (_detailWindow is { } win && !win.IsVisible)
        {
            var host = DialogOwner;
            if (host is not null) win.Show(host); else win.Show();
        }
    }

    private void EnsureDetailWindow()
    {
        if (_detailWindow is not null) return;
        if (DetailPane.Parent is Panel parent) parent.Children.Remove(DetailPane);

        DetailPane.Width = double.NaN;
        DetailPane.Height = double.NaN;
        DetailPane.HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Stretch;
        DetailPane.VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Stretch;
        DetailPane.Margin = new Thickness(10);
        DetailPane.IsVisible = true;

        var win = new Window
        {
            Title = "实例详情",
            Width = 500,
            Height = 660,
            MinWidth = 380,
            MinHeight = 320,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            CanResize = true,
            SystemDecorations = SystemDecorations.None,
            TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent },
            Background = Brushes.Transparent,
            Content = DetailPane,
        };
        WindowDragHelper.Enable(win);
        win.Closing += (_, _) =>
        {
            // 关闭按钮只隐藏窗口；Alt+F4/主窗口退出时让窗口真正关闭，避免主窗口退出被详情窗卡住
            if (DetailPane.Parent is Panel p) p.Children.Remove(DetailPane);
            _detailWindow = null;
            DetailPane.IsVisible = false;
            _detailMaximized = false;
            _detailUserSized = false;
        };
        _detailWindow = win;
        _detailHostWindow ??= TopLevel.GetTopLevel(this) as Window;
    }

    private void HideDetailWindow()
    {
        if (_detailWindow is { IsVisible: true } win) win.Hide();
    }

    private void CloseDetailWindow() => HideDetailWindow();

    private Rect DetailWorkspace()
    {
        if (DetailPane.Parent is Visual parent && parent.Bounds.Width > 0 && parent.Bounds.Height > 0)
        {
            var origin = parent.TranslatePoint(new Point(0, 0), this) ?? new Point(0, 0);
            return new Rect(origin, parent.Bounds.Size);
        }
        return new Rect(0, 0, Math.Max(400, Bounds.Width), Math.Max(300, Bounds.Height));
    }

    /// <summary>按目标左上角和宽高摆放浮层；改变宽度时右侧锚点不动，所以同步修正拖动偏移。</summary>
    private void SetDetailBounds(double width, double height, double left, double top)
    {
        var oldW = DetailPane.Width;
        var basePos = GetDetailBasePosition();
        DetailPane.Width = width;
        DetailPane.Height = height;
        var newBaseX = basePos.X - (width - oldW);
        ApplyDetailOffset(new Vector(left - newBaseX, top - basePos.Y));
    }

    private void OnDetailPageResized()
    {
        if (!DetailPane.IsVisible) return;
        var ws = DetailWorkspace();
        if (_detailMaximized)
        {
            SetDetailBounds(Math.Max(320, ws.Width - 16), Math.Max(240, ws.Height - 16), ws.Left + 8, ws.Top + 8);
            return;
        }
        double newW = DetailPane.Width, newH = DetailPane.Height;
        if (!_detailUserSized) newH = Math.Max(300, ws.Height - 6);
        newW = Math.Max(340, newW);
        newH = Math.Max(260, newH);
        if (Math.Abs(newW - DetailPane.Width) > 0.5 || Math.Abs(newH - DetailPane.Height) > 0.5)
        {
            var basePos = GetDetailBasePosition();
            var left = basePos.X + _detailOffset.X;
            var top = basePos.Y + _detailOffset.Y;
            SetDetailBounds(newW, newH, left, top);
        }
    }

    private void UpdateDetailMaxUi()
    {
        // 窗口模式下由 WindowDragHelper 提供最大化按钮和缩放边框，内联手柄保持隐藏
        if (DetailGrips is not null) DetailGrips.IsVisible = false;
        if (DetailMaxButton is not null) DetailMaxButton.IsVisible = false;
    }

    private void ToggleDetailMaximize()
    {
        if (_detailWindow is { } host)
        {
            host.WindowState = host.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }
        if (!DetailPane.IsVisible) return;
        var ws = DetailWorkspace();
        if (!_detailMaximized)
        {
            var basePos = GetDetailBasePosition();
            _detailRestoreW = DetailPane.Width;
            _detailRestoreH = DetailPane.Height;
            _detailRestoreLeft = basePos.X + _detailOffset.X;
            _detailRestoreTop = basePos.Y + _detailOffset.Y;
            _detailMaximized = true;
            SetDetailBounds(Math.Max(320, ws.Width - 16), Math.Max(240, ws.Height - 16), ws.Left + 8, ws.Top + 8);
        }
        else
        {
            _detailMaximized = false;
            SetDetailBounds(_detailRestoreW, _detailRestoreH, _detailRestoreLeft, _detailRestoreTop);
        }
        UpdateDetailMaxUi();
    }

    private void DetailMax_Click(object? sender, RoutedEventArgs e)
    {
        ToggleDetailMaximize();
        e.Handled = true;
    }

    private void DetailResize_Start(object? sender, PointerPressedEventArgs e)
    {
        if (!DetailPane.IsVisible || _detailMaximized) return;
        if (sender is not Control { Tag: string edge } grip) return;
        if (!e.GetCurrentPoint(DetailPane).Properties.IsLeftButtonPressed) return;
        var basePos = GetDetailBasePosition();
        _detailResizing = true;
        _detailResizeEdge = edge;
        _detailResizeOrigin = e.GetPosition(this);
        _detailStartW = DetailPane.Width;
        _detailStartH = DetailPane.Height;
        _detailStartLeft = basePos.X + _detailOffset.X;
        _detailStartTop = basePos.Y + _detailOffset.Y;
        _detailUserSized = true;
        e.Pointer.Capture(grip);
        e.Handled = true;
    }

    private void DetailResize_Move(object? sender, PointerEventArgs e)
    {
        if (!_detailResizing) return;
        var delta = e.GetPosition(this) - _detailResizeOrigin;
        const double minW = 340, minH = 260;
        var w = _detailStartW;
        var h = _detailStartH;
        var left = _detailStartLeft;
        var top = _detailStartTop;
        if (_detailResizeEdge.Contains("W")) w = _detailStartW - delta.X;
        if (_detailResizeEdge.Contains("E")) w = _detailStartW + delta.X;
        if (_detailResizeEdge.Contains("N")) h = _detailStartH - delta.Y;
        if (_detailResizeEdge.Contains("S")) h = _detailStartH + delta.Y;
        w = Math.Max(minW, w);
        h = Math.Max(minH, h);
        if (_detailResizeEdge.Contains("W")) left = _detailStartLeft + (_detailStartW - w);
        if (_detailResizeEdge.Contains("N")) top = _detailStartTop + (_detailStartH - h);
        SetDetailBounds(w, h, left, top);
        e.Handled = true;
    }

    private void DetailResize_End(object? sender, PointerReleasedEventArgs e)
    {
        if (!_detailResizing) return;
        _detailResizing = false;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void DetailResize_CaptureLost(object? sender, PointerCaptureLostEventArgs e) => _detailResizing = false;

    private void ApplyDetailOffset(Vector offset)
    {
        _detailOffset = offset;
        if (DetailPane.RenderTransform is not TranslateTransform transform)
        {
            transform = new TranslateTransform();
            DetailPane.RenderTransform = transform;
        }
        transform.X = offset.X;
        transform.Y = offset.Y;
    }

    private Point GetDetailBasePosition()
    {
        var visual = DetailPane.TranslatePoint(new Point(0, 0), this) ?? new Point(0, 0);
        return visual - _detailOffset;
    }

    private Vector ClampDetailOffset(Vector desired, Point basePos) => desired;

    private void ClampDetailPosition()
    {
        if (!DetailPane.IsVisible) return;
        if (_detailOffset.X == 0 && _detailOffset.Y == 0) return; // 没拖过就保持默认贴右，别在布局阶段误挪
        var basePos = GetDetailBasePosition();
        var clamped = ClampDetailOffset(_detailOffset, basePos);
        if (Math.Abs(clamped.X - _detailOffset.X) > 0.5 || Math.Abs(clamped.Y - _detailOffset.Y) > 0.5)
            ApplyDetailOffset(clamped);
    }

    private void DetailDrag_Start(object? sender, PointerPressedEventArgs e)
    {
        if (!DetailPane.IsVisible || _detailMaximized) return;
        if (!e.GetCurrentPoint(DetailPane).Properties.IsLeftButtonPressed) return;
        if (e.Source is Control source &&
            (source is Button || source.FindAncestorOfType<Button>(includeSelf: true) is not null)) return;
        _detailDragging = true;
        _detailDragOrigin = e.GetPosition(this);
        _detailDragStartOffset = _detailOffset;
        _detailBasePos = GetDetailBasePosition();
        e.Pointer.Capture(DetailHeader);
        e.Handled = true;
    }

    private void DetailDrag_Move(object? sender, PointerEventArgs e)
    {
        if (!_detailDragging) return;
        var delta = e.GetPosition(this) - _detailDragOrigin;
        ApplyDetailOffset(_detailDragStartOffset + delta);
        e.Handled = true;
    }

    private void DetailDrag_End(object? sender, PointerReleasedEventArgs e)
    {
        if (!_detailDragging) return;
        _detailDragging = false;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void DetailDrag_CaptureLost(object? sender, PointerCaptureLostEventArgs e) => _detailDragging = false;

    private void DetailHeader_DoubleTapped(object? sender, TappedEventArgs e)
    {
        ToggleDetailMaximize();
        e.Handled = true;
    }

    private void ShowDetail(VersionInfo? version, bool forceLoad = false)
    {
        _selected = version;
        if (version is null)
        {
            TitleText.Text = "未选择实例";
            SubText.Text = "";
            MetaText.Text = "";
            ModsText.Text = "";
            _mods.Clear();
            ModList.ItemsSource = _mods;
            ModList.IsVisible = true;
            ModSkeleton.IsVisible = false;
            ToggleButton.Content = "启用";
            ModStatus.Text = "";
            ToolTip.SetTip(ModStatus, null);
            // 没有实例可看（搜空了或删光了）就把详情窗口关掉
            CloseDetailWindow();
            return;
        }

        TitleText.Text = string.IsNullOrWhiteSpace(version.DisplayName) ? version.Id : version.DisplayName;
        SubText.Text = version.SubLine;
        var java = version.JavaMajor > 0 ? $"，建议 Java {version.JavaMajor}" : "";
        var head = string.Equals(version.Id, version.MinecraftVersion, StringComparison.OrdinalIgnoreCase)
            ? version.Id
            : $"{version.Id}，{version.MinecraftVersion}";
        MetaText.Text = $"{head}，{version.LoaderName}，{version.ModCount} 个 Mod{java}\n" +
                        $"最后修改 {version.LastWriteUtc.ToLocalTime():yyyy-MM-dd HH:mm}";
        // 详情没打开时不要扫 Mods：首次打开列表、搜索实例都会自动选第一行，之前每次都白扫一遍
        if (_detailWindow?.IsVisible == true || forceLoad) LoadMods(version);
        ResetDetailScroll();
    }

    /// <summary>每次打开或切换详情都回到顶部，别停在上一份实例的滚动位置。</summary>
    private void ResetDetailScroll()
    {
        global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (DetailScroll is not null) DetailScroll.Offset = new Vector(0, 0);
        }, global::Avalonia.Threading.DispatcherPriority.Background);
    }

    private async void LoadMods(VersionInfo version)
    {
        var gen = ++_modsGen;
        var kind = _resourceKind;
        var key = version.Id + "|" + kind;
        var note = _modsNote;
        _modsNote = "";
        if (_modsKey != key)
        {
            _modsKey = key;
            _mods.Clear();
            ModList.ItemsSource = _mods;
            ModsText.Text = "";
            ModSkeleton.IsVisible = true;
            ModList.IsVisible = false;
            ToggleButton.Content = "启用";
        }
        else
        {
            // 同一实例/同一页签的刷新保留旧行，只在真没有行时显示骨架
            ModSkeleton.IsVisible = _mods.Count == 0;
            ModList.IsVisible = _mods.Count > 0;
        }
        ModStatus.Text = "读取中";
        ToolTip.SetTip(ModStatus, null);
        try
        {
            var app = LauncherApp.I;
            var instance = app.Versions.GetInstance(version.Id);
            var gameDir = app.Versions.GetGameDir(version.Id, instance, app.Settings.VersionIsolation);
            var modsDir = kind == "mods"
                ? app.Versions.GetModsDir(version.Id, instance, app.Settings.VersionIsolation)
                : Path.Combine(gameDir, kind);

            // 扫描 jar / 目录大小都放后台，详情打开时界面不卡
            var result = await Task.Run(() =>
            {
                Directory.CreateDirectory(modsDir);
                var rows = new List<EntryRow>();
                string modsText;
                string status;
                if (kind == "mods")
                {
                    var report = ModScanner.Scan(modsDir, version.Loader, version.MinecraftVersion);
                    foreach (var mod in report.Mods.Where(m => !m.Bundled))
                    {
                        var name = string.IsNullOrWhiteSpace(mod.Name) ? mod.FileName : mod.Name;
                        var sub = string.IsNullOrWhiteSpace(mod.Version) ? mod.FileName : mod.Version;
                        // 启用是常态，不占一列；只有停用才标出来
                        rows.Add(new EntryRow(name, sub, mod.Enabled ? "" : "已停用",
                            mod.FilePath, false, mod));
                    }
                    modsText = report.DisabledCount > 0
                        ? $"{report.EnabledCount} 个启用，{report.DisabledCount} 个停用"
                        : $"{report.EnabledCount} 个启用";
                    status = report.Issues.Count > 0 ? $"{report.Issues.Count} 个问题" : "";
                }
                else
                {
                    foreach (var file in Directory.EnumerateFiles(modsDir))
                    {
                        if (file.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)) continue;
                        rows.Add(new EntryRow(Path.GetFileName(file), FormatSize(new FileInfo(file).Length), "", file, false, null));
                    }
                    foreach (var dir in Directory.EnumerateDirectories(modsDir))
                        rows.Add(new EntryRow(Path.GetFileName(dir), "文件夹", "", dir, true, null));
                    modsText = $"{rows.Count} 个";
                    status = rows.Count == 0 ? "暂无内容" : "";
                }
                return (Rows: rows, ModsText: modsText, Status: status);
            });

            if (gen != _modsGen || _selected?.Id != version.Id || kind != _resourceKind) return;
            _modsDir = modsDir;
            _mods.Clear();
            foreach (var row in result.Rows) _mods.Add(row);
            ModList.ItemsSource = _mods;
            ModSkeleton.IsVisible = false;
            ModList.IsVisible = true;
            ToggleButton.Content = "启用";
            ModsText.Text = result.ModsText;
            ModStatus.Text = string.IsNullOrWhiteSpace(note) ? result.Status : note;
            _ = LoadIconsAsync(result.Rows.ToList());
        }
        catch (Exception ex)
        {
            if (gen == _modsGen)
            {
                ModSkeleton.IsVisible = false;
                ModList.IsVisible = true;
                ModStatus.Text = "读取失败：" + ex.Message;
            }
        }
    }

    /// <summary>从 jar / zip / 文件夹里找封面图：Mod 找 assets 下的 icon.png，资源包/存档/光影找 pack.png / icon.png。</summary>
    private async Task LoadIconsAsync(List<EntryRow> rows)
    {
        var kind = _resourceKind;
        foreach (var row in rows)
        {
            try
            {
                var bitmap = await Task.Run(() =>
                {
                    var bytes = ReadIconBytes(row, kind);
                    return bytes is null ? null : DecodeIcon(bytes);
                });
                if (bitmap is not null) row.Icon = bitmap;
            }
            catch { /* 图标只是锦上添花，失败就算了 */ }
        }
    }

    private static byte[]? ReadVersionIconBytes(VersionInfo version)
    {
        try
        {
            var candidates = new List<string>();
            try { candidates.Add(Path.Combine(GameDataSyncService.GameDir(version), "icon.png")); } catch { }
            try
            {
                var versionDir = Path.GetDirectoryName(version.JsonPath);
                if (!string.IsNullOrWhiteSpace(versionDir)) candidates.Add(Path.Combine(versionDir, "icon.png"));
            }
            catch { }

            var icon = candidates.FirstOrDefault(File.Exists);
            if (icon is null) return null;
            var info = new FileInfo(icon);
            if (info.Length <= 0 || info.Length > 4 * 1024 * 1024) return null;
            return File.ReadAllBytes(icon);
        }
        catch { return null; }
    }

    private async void ChangeIcon_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        var top = DialogTopLevel;
        if (top?.StorageProvider is null)
        {
            StatusText.Text = "无法打开文件选择器。";
            return;
        }

        try
        {
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择「" + _selected.DisplayName + "」的图标",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("图片")
                    {
                        Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp" }
                    }
                }
            });
            var file = files.FirstOrDefault();
            if (file is null) return;

            await using var stream = await file.OpenReadAsync();
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            if (!InstanceIconService.SaveCustom(_selected.Id, memory.ToArray(), out var error))
            {
                StatusText.Text = error;
                return;
            }

            ReloadIcon(_selected);
            StatusText.Text = "图标已更新。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "图标更新失败：" + ex.Message;
        }
    }

    private void ResetIcon_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        InstanceIconService.ClearCustom(_selected.Id);
        ReloadIcon(_selected);
        StatusText.Text = "已恢复默认图标。";
    }

    private void ReloadIcon(VersionInfo version)
    {
        _versionIcons.Remove(version.Id);
        if (VersionList.ItemsSource is IEnumerable<VersionRow> rows)
        {
            var row = rows.FirstOrDefault(r => r.Version.Id == version.Id);
            if (row is not null) row.Icon = null;
        }
        _ = LoadVersionIconsAsync(new List<VersionInfo> { version });
    }
    /// <summary>图标可能是 webp / 特殊 png，先让 Skia 解一遍再转 Avalonia 位图。</summary>
    private static Bitmap? DecodeIcon(byte[] bytes)
    {
        try
        {
            using var skBitmap = SkiaSharp.SKBitmap.Decode(bytes);
            if (skBitmap is null) return null;
            using var image = SkiaSharp.SKImage.FromBitmap(skBitmap);
            using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            using var ms = new MemoryStream(data.ToArray());
            return new Bitmap(ms);
        }
        catch { return null; }
    }
    private static byte[]? ReadIconBytes(EntryRow row, string kind)
    {
        const int maxBytes = 1024 * 1024;

        static byte[]? FromZip(string path, string kind)
        {
            using var zip = ZipFile.OpenRead(path);
            string? best = null;
            var bestScore = int.MaxValue;
            var bestLength = int.MaxValue;

            foreach (var entry in zip.Entries)
            {
                if (entry.Length <= 0 || entry.Length > maxBytes) continue;
                var name = entry.FullName.Replace('\\', '/');
                var lower = name.ToLowerInvariant();
                var fileName = lower[(lower.LastIndexOf('/') + 1)..];

                if (kind == "mods")
                {
                    // 常见命名：assets/<modid>/icon.png、根目录 icon.png、xxx_logo.png；
                    // 最后才退回 pack.png（有些 Mod 自带示例资源包）
                    var isImage = fileName.EndsWith(".png") || fileName.EndsWith(".webp")
                                  || fileName.EndsWith(".jpg") || fileName.EndsWith(".jpeg");
                    if (!isImage) continue;

                    var isPack = fileName == "pack.png";
                    var hasBrand = fileName.Contains("icon") || fileName.Contains("logo") || isPack;
                    if (!hasBrand) continue;

                    var score = isPack
                        ? (name.Contains('/') ? 6 : 4)
                        : fileName == "icon.png"
                            ? (name.Contains('/') ? 1 : 0)
                            : fileName == "logo.png"
                                ? (name.Contains('/') ? 2 : 1)
                                : (name.Contains('/') ? 3 : 2);
                    if (score > bestScore || (score == bestScore && name.Length >= bestLength)) continue;
                    best = name;
                    bestScore = score;
                    bestLength = name.Length;
                }
                else
                {
                    // 资源包 / 光影 / 存档：只认根目录那一张
                    var isRootPack = fileName == "pack.png";
                    var isRootIcon = fileName == "icon.png";
                    var isRootBrand = !name.Contains('/') && (fileName.Contains("icon") || fileName.Contains("logo"))
                                      && (fileName.EndsWith(".png") || fileName.EndsWith(".jpg") || fileName.EndsWith(".jpeg"));
                    if (!isRootPack && !isRootIcon && !isRootBrand) continue;
                    var score = isRootIcon ? 0 : isRootBrand ? 1 : 2;
                    if (score > bestScore || (score == bestScore && name.Length >= bestLength)) continue;
                    best = name;
                    bestScore = score;
                    bestLength = name.Length;
                }
            }
            if (best is null) return null;
            using var entryStream = zip.GetEntry(best)!.Open();
            using var memory = new MemoryStream();
            entryStream.CopyTo(memory);
            return memory.ToArray();
        }

        if (!row.IsDir)
        {
            if (!row.Path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                !row.Path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) return null;
            try { return FromZip(row.Path, kind); }
            catch { return null; }
        }

        var candidates = kind switch
        {
            "saves" => new[] { "icon.png" },
            "resourcepacks" or "shaderpacks" => new[] { "pack.png", "icon.png" },
            _ => new[] { "icon.png", "pack.png" }
        };
        foreach (var candidate in candidates)
        {
            var file = Path.Combine(row.Path, candidate);
            try
            {
                if (!File.Exists(file)) continue;
                var info = new FileInfo(file);
                if (info.Length <= 0 || info.Length > maxBytes) continue;
                return File.ReadAllBytes(file);
            }
            catch { }
        }
        return null;
    }
    private static Bitmap? _defaultInstanceIcon;
    private static bool _defaultInstanceIconTried;

    private static Bitmap? DefaultInstanceIcon()
    {
        if (_defaultInstanceIconTried) return _defaultInstanceIcon;
        _defaultInstanceIconTried = true;
        try
        {
            using var stream = global::Avalonia.Platform.AssetLoader.Open(
                new Uri("avares://Vermilune_Aurora/Assets/instance-default.png"));
            _defaultInstanceIcon = new Bitmap(stream);
        }
        catch { _defaultInstanceIcon = null; }
        return _defaultInstanceIcon;
    }

    /// <summary>实例封面：整合包安装时会往游戏目录写 icon.png，没有就用默认草方块。</summary>
    private async Task LoadVersionIconsAsync(List<VersionInfo> versions)
    {
        foreach (var version in versions)
        {
            if (_versionIcons.ContainsKey(version.Id)) continue;
            _versionIcons[version.Id] = null; // 标记已尝试，避免反复读盘

            try
            {
                // 优先级：用户自定义 > 实例自带 icon.png；都没有就用列表里的矢量图标
                var bitmap = InstanceIconService.LoadCustom(version.Id);
                if (bitmap is null)
                {
                    bitmap = await Task.Run(() =>
                    {
                        var bytes = ReadVersionIconBytes(version);
                        return bytes is null ? null : DecodeIcon(bytes);
                    });
                }
                // 没有自定义/实例图标就用官方 logo；原版没有 logo，继续用立方体矢量图标
                bitmap ??= InstanceIconService.LoadBrand(version.Loader);
                if (bitmap is null) continue;
                _versionIcons[version.Id] = bitmap;

                if (VersionList.ItemsSource is IEnumerable<VersionRow> rows)
                {
                    var row = rows.FirstOrDefault(r => r.Version.Id == version.Id);
                    if (row is not null) row.Icon = bitmap;
                }
            }
            catch { }
        }
    }
    private static string FormatSize(long bytes)
        => bytes > 1024 * 1024 ? $"{bytes / 1024.0 / 1024.0:0.0} MB" : $"{Math.Max(1, bytes / 1024)} KB";

    private void ResTab_Checked(object? sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string kind }) return;
        _resourceKind = kind;
        if (ToggleButton is null || DownloadButton is null) return;
        ToggleButton.IsVisible = kind == "mods";
        DownloadButton.IsVisible = kind != "saves";
        DownloadButton.Content = kind switch { "resourcepacks" => "安装资源包…", "shaderpacks" => "安装光影…", _ => "安装 Mod…" };
        if (_selected is not null) LoadMods(_selected);
    }

    private void RefreshResources_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is not null) LoadMods(_selected);
    }

    private void Mod_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ModList.SelectedItem is not EntryRow row) return;
        ToggleButton.Content = row.Mod is { Enabled: false } ? "启用" : "停用";
        if (row.Mod is { } info)
        {
            var detail = string.IsNullOrWhiteSpace(info.Description) ? info.FileName : info.Description;
            ModStatus.Text = detail.Length > 160 ? detail[..160] + "…" : detail;
            ToolTip.SetTip(ModStatus, detail);
            return;
        }
        ModStatus.Text = row.Name + "，" + row.Sub;
        ToolTip.SetTip(ModStatus, null);
    }

    private void ToggleMod_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null || ModList.SelectedItem is not EntryRow { Mod: { } info } row)
        {
            ModStatus.Text = "先选择一个 Mod。";
            return;
        }

        var (ok, error, _) = ModScanner.Toggle(info.FilePath, !info.Enabled);
        if (!ok)
        {
            ModStatus.Text = "操作失败：" + error;
            return;
        }

        var done = info.Enabled ? "已停用" : "已启用";
        var name = row.Name;
        _modsNote = $"{done}：{name}";
        LoadMods(_selected);
    }

    private async void DeleteMod_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null || ModList.SelectedItem is not EntryRow row) return;
        var owner = DialogOwner;
        var prompt = row.Mod is null ? $"删除「{row.Name}」？" : $"删除「{row.Name}」？删除后需重新下载。";
        var confirmed = await Dialogs.MessageDialog.ShowAsync(owner, "删除 Mod？", prompt, "删除", "取消", danger: true);
        if (!confirmed) return;

        try
        {
            if (row.Mod is { } info)
            {
                var (deleted, error) = ModScanner.Delete(info.FilePath);
                if (!deleted) { ModStatus.Text = "删除失败：" + error; return; }
            }
            else if (row.IsDir) Directory.Delete(row.Path, true);
            else File.Delete(row.Path);
        }
        catch (Exception ex)
        {
            ModStatus.Text = "删除失败：" + ex.Message;
            return;
        }

        var name = row.Name;
        _modsNote = "已删除：" + name;
        LoadMods(_selected);
    }

    private async void InstallMod_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        var owner = DialogOwner;
        var type = _resourceKind switch
        {
            "resourcepacks" => ResourceType.ResourcePack,
            "shaderpacks" => ResourceType.Shader,
            _ => ResourceType.Mod
        };
        await Dialogs.ModSearchDialog.ShowAsync(owner, _selected, type);
        LoadMods(_selected);
    }

    private void OpenModsDir_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (string.IsNullOrEmpty(_modsDir)) return;
            Directory.CreateDirectory(_modsDir);
            Process.Start(new ProcessStartInfo { FileName = _modsDir, UseShellExecute = true });
        }
        catch (Exception ex) { ModStatus.Text = "打开失败：" + ex.Message; }
    }

    private void QuickFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        var tag = (sender as Button)?.Tag as string ?? "";
        try
        {
            var root = LauncherApp.I.Versions.GetGameDir(_selected.Id);
            var path = string.IsNullOrEmpty(tag) ? root : Path.Combine(root, tag);
            Directory.CreateDirectory(path);
            Shell.OpenFolder(path);
        }
        catch (Exception ex)
        {
            StatusText.Text = "打开失败：" + ex.Message;
        }
    }

    private void OpenDir_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is not null) OpenDirFor(_selected);
    }

    private void OpenDirFor(VersionInfo version)
    {
        try
        {
            var dir = LauncherApp.I.Versions.GetGameDir(version.Id);
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch (Exception ex) { StatusText.Text = "打开失败：" + ex.Message; }
    }

    private VersionInfo? RowVersion(object? sender) =>
        sender is Button { Tag: string id } ? _all.FirstOrDefault(v => v.Id == id) : null;

    private void RowOpenDir_Click(object? sender, RoutedEventArgs e)
    {
        if (RowVersion(sender) is { } version) OpenDirFor(version);
    }

    private async void RowSettings_Click(object? sender, RoutedEventArgs e)
    {
        if (RowVersion(sender) is not { } version) return;
        var owner = DialogOwner;
        var saved = await Dialogs.InstanceSettingsDialog.ShowAsync(owner, version);
        if (saved) StatusText.Text = "已保存。";
    }

    private async void RowDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (RowVersion(sender) is { } version) await DeleteFor(version);
    }
    private async void InstanceSettings_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        var owner = DialogOwner;
        var saved = await Dialogs.InstanceSettingsDialog.ShowAsync(owner, _selected);
        if (saved) StatusText.Text = "已保存。";
    }

    private void Copy_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        var newId = _selected.Id + "-copy";
        var index = 2;
        while (LauncherApp.I.Versions.VersionExists(newId)) newId = $"{_selected.Id}-copy{index++}";

        var (ok, error) = LauncherApp.I.Versions.Copy(_selected.Id, newId);
        StatusText.Text = ok ? $"已复制为 {newId}" : "复制失败：" + error;
        if (ok) { LauncherApp.I.ReloadVersions(); Reload(); }
    }

    private async void Delete_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is not null) await DeleteFor(_selected);
    }

    private async Task DeleteFor(VersionInfo version)
    {
        var id = version.Id;
        var owner = DialogOwner;
        var confirmed = await Dialogs.MessageDialog.ShowAsync(owner, "删除实例？",
            $"删除「{id}」？存档与 Mod 会移入回收站。",
            "删除", "取消", danger: true);
        if (!confirmed) return;

        var (ok, error) = LauncherApp.I.Versions.Delete(id);
        StatusText.Text = ok ? $"已删除 {id}，已移入回收站。" : "删除失败：" + error;
        if (ok)
        {
            _selected = null;
            CloseDetailWindow();
            LauncherApp.I.ReloadVersions();
        }
        Reload();
    }
    private async void Rename_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        var oldId = _selected.Id;
        var owner = DialogOwner;
        var newId = await Dialogs.InputDialog.ShowAsync(owner, "重命名",
            $"重命名「{oldId}」，仅支持字母、数字和 . _ -", oldId,
            validate: value =>
            {
                if (string.IsNullOrWhiteSpace(value)) return "请输入名称";
                if (!VersionService.IsValidName(value)) return "只能使用字母、数字和 . _ -";
                if (value == oldId) return "名称没有变化";
                if (LauncherApp.I.Versions.VersionExists(value)) return "名称已存在";
                return null;
            });
        if (string.IsNullOrEmpty(newId)) return;

        var (ok, error) = LauncherApp.I.Versions.Rename(oldId, newId);
        StatusText.Text = ok ? $"已重命名为 {newId}" : "重命名失败：" + error;
        if (!ok) return;

        if (string.Equals(LauncherApp.I.Settings.LastVersion, oldId, StringComparison.OrdinalIgnoreCase))
        {
            LauncherApp.I.Settings.LastVersion = newId;
            LauncherApp.I.SaveDebounced();
        }
        LauncherApp.I.ReloadVersions();
        await ReloadCoreAsync(false);
        var renamed = LauncherApp.I.Versions.Versions.FirstOrDefault(v => v.Id == newId);
        if (renamed is not null)
        {
            var rows = VersionList.ItemsSource as IEnumerable<VersionRow>;
            var row = rows?.FirstOrDefault(r => string.Equals(r.Version.Id, newId, StringComparison.OrdinalIgnoreCase));
            if (row is not null) VersionList.SelectedItem = row;
            _selected = renamed;
            ShowDetail(renamed);
        }
    }

    private async void Refresh_Click(object? sender, RoutedEventArgs e)
    {
        await ReloadCoreAsync(true);
        StatusText.Text = $"已刷新，共 {_all.Count} 个实例";
    }
}
