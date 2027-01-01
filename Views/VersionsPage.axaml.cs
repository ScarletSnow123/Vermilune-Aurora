using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Avalonia;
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
        /// <summary>是不是上次玩的那个实例，列表里给个「正在用」徽标。</summary>
        public bool IsCurrent { get; init; }

        public string Initial => Version.Loader switch
        {
            LoaderKind.Fabric => "F",
            LoaderKind.Forge => "Fo",
            LoaderKind.NeoForge => "N",
            LoaderKind.Quilt => "Q",
            _ => "V"
        };

        public IBrush TileBrush => Version.Loader switch
        {
            LoaderKind.Fabric => new SolidColorBrush(Color.Parse("#26D9B36C66")),
            LoaderKind.Forge => new SolidColorBrush(Color.Parse("#26D9534F")),
            LoaderKind.NeoForge => new SolidColorBrush(Color.Parse("#26E08A3C")),
            LoaderKind.Quilt => new SolidColorBrush(Color.Parse("#26B48CFF")),
            _ => new SolidColorBrush(Color.Parse("#2674B36B"))
        };

        public IBrush IconBrush => Version.Loader switch
        {
            LoaderKind.Fabric => new SolidColorBrush(Color.Parse("#D9B36C")),
            LoaderKind.Forge => new SolidColorBrush(Color.Parse("#E0716C")),
            LoaderKind.NeoForge => new SolidColorBrush(Color.Parse("#F0A45C")),
            LoaderKind.Quilt => new SolidColorBrush(Color.Parse("#BFA0FF")),
            _ => new SolidColorBrush(Color.Parse("#8FD08A"))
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

    // 实例详情浮层：拖动偏移（相对默认位置），以及拖动起点
    private Vector _detailOffset;
    private bool _detailDragging;
    private Point _detailDragOrigin;
    private Vector _detailDragStartOffset;
    private Point _detailBasePos;

    public VersionsPage()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Dispatcher.UIThread.Post(ClampDetailPosition, DispatcherPriority.Background);
        Loaded += (_, _) =>
        {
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
        if (refresh && app.Initialized)
            await Task.Run(() => app.Versions.Refresh());
        if (gen != _reloadGen) return;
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
            (TopLevel.GetTopLevel(this) as MainWindow)?.ShowToast("目录换了", dir);
        }
        catch (Exception ex)
        {
            StatusText.Text = "没切过去：" + ex.Message;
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
        catch (Exception ex) { StatusText.Text = "没建起来：" + ex.Message; }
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
        catch (Exception ex) { StatusText.Text = "没加上：" + ex.Message; }
    }

    private async void ImportModpack_Click(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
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
            StatusText.Text = "等会儿，在导整合包…";
            var result = await LocalModpackService.InstallAsync(archive!, System.IO.Path.GetFileNameWithoutExtension(archive!),
                new Progress<DownloadProgress>(p => StatusText.Text = p.Stage + "  " + (int)Math.Round(p.Fraction * 100) + "%"),
                CancellationToken.None);
            LauncherApp.I.Versions.Refresh();
            Reload();
            StatusText.Text = $"「{result.Name}」导进来了，一共 {result.Files} 个文件。";
        }
        catch (Exception ex) { StatusText.Text = "没导进来：" + ex.Message; }
    }

    private async Task<string?> PickFolderAsync(string title)
    {
        var top = TopLevel.GetTopLevel(this);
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
        EmptyState.IsVisible = empty;
        VersionList.IsVisible = !empty;
        ListCountText.Text = $"{rows.Count} 个";
        EmptyTitle.Text = _all.Count > 0 ? "未找到" : "暂无实例";
        EmptyHint.Text = _all.Count > 0
            ? "请更换关键词或清空搜索。"
            : "请导入整合包，或在左侧新建 .minecraft。";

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
        if (VersionList.SelectedItem is VersionRow row)
        {
            PrepareDetailOpen();
            ShowDetail(row.Version, forceLoad: true);
        }
        ResetDetailScroll();
    }

    private void RowDetails_Click(object? sender, RoutedEventArgs e)
    {
        if (RowVersion(sender) is not { } version) return;
        var rows = VersionList.ItemsSource as IEnumerable<VersionRow>;
        var row = rows?.FirstOrDefault(r => string.Equals(r.Version.Id, version.Id, StringComparison.OrdinalIgnoreCase));
        if (row is not null) VersionList.SelectedItem = row;
        PrepareDetailOpen();
        ShowDetail(version, forceLoad: true);
        ResetDetailScroll();
    }

    private void CloseDetails_Click(object? sender, RoutedEventArgs e)
    {
        DetailPane.IsVisible = false;
        ApplyDetailOffset(new Vector(0, 0));
    }

    // ---------- 实例详情浮层拖动 ----------
    /// <summary>详情从收起状态打开时回到默认位置；已经开着切换实例就保持当前位置。</summary>
    private void PrepareDetailOpen()
    {
        if (!DetailPane.IsVisible) ApplyDetailOffset(new Vector(0, 0));
        DetailPane.IsVisible = true;
    }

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

    private Vector ClampDetailOffset(Vector desired, Point basePos)
    {
        var pageW = Bounds.Width;
        var pageH = Bounds.Height;
        var paneW = DetailPane.Bounds.Width;
        var paneH = DetailPane.Bounds.Height;
        if (pageW <= 0 || paneW <= 0) return desired;

        const double edge = 8;
        var maxLeft = Math.Max(edge, pageW - paneW - edge);
        var left = Math.Clamp(basePos.X + desired.X, edge, maxLeft);

        // 纵向允许整窗在页面内移动；窗比页面还高时至少保证标题栏和收起按钮留在画面里
        var maxTop = paneH + 2 * edge <= pageH ? pageH - paneH - edge : pageH - 80;
        maxTop = Math.Max(edge, maxTop);
        var top = Math.Clamp(basePos.Y + desired.Y, edge, maxTop);
        return new Vector(left - basePos.X, top - basePos.Y);
    }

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
        if (!DetailPane.IsVisible) return;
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
        var desired = _detailDragStartOffset + delta;
        ApplyDetailOffset(ClampDetailOffset(desired, _detailBasePos));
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
        ApplyDetailOffset(new Vector(0, 0));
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
            ModsText.Text = "—";
            _mods.Clear();
            ModList.ItemsSource = _mods;
            ModStatus.Text = "";
            // 没有实例可看（搜空了或删光了）就把详情收起来，别压住空状态提示。
            DetailPane.IsVisible = false;
            ApplyDetailOffset(new Vector(0, 0));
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
        if (DetailPane.IsVisible || forceLoad) LoadMods(version);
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
        if (_modsKey != key)
        {
            _modsKey = key;
            _mods.Clear();
            ModList.ItemsSource = _mods;
        }
        ModStatus.Text = "正在读取…";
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
                        rows.Add(new EntryRow(name, sub, mod.Enabled ? "启用中" : "已停用",
                            mod.FilePath, false, mod));
                    }
                    modsText = report.DisabledCount > 0
                        ? $"{report.EnabledCount} 个启用，{report.DisabledCount} 个停用"
                        : $"{report.EnabledCount} 个启用";
                    status = report.Issues.Count > 0 ? $"扫出 {report.Issues.Count} 个问题" : "";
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
                    status = rows.Count == 0 ? "暂无内容。" : "";
                }
                return (Rows: rows, ModsText: modsText, Status: status);
            });

            if (gen != _modsGen || _selected?.Id != version.Id || kind != _resourceKind) return;
            _modsDir = modsDir;
            _mods.Clear();
            foreach (var row in result.Rows) _mods.Add(row);
            ModList.ItemsSource = _mods;
            ModsText.Text = result.ModsText;
            ModStatus.Text = result.Status;
            _ = LoadIconsAsync(result.Rows.ToList());
        }
        catch (Exception ex)
        {
            if (gen == _modsGen) ModStatus.Text = "目录读不出来：" + ex.Message;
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
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null)
        {
            StatusText.Text = "这边打不开文件选择器。";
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
            StatusText.Text = "图标换好了，下次启动也还在。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "图标没换成：" + ex.Message;
        }
    }

    private void ResetIcon_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        InstanceIconService.ClearCustom(_selected.Id);
        ReloadIcon(_selected);
        StatusText.Text = "图标换回默认了。";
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
        ToggleButton.IsVisible = kind == "mods";
        DownloadButton.IsVisible = kind != "saves";
        DownloadButton.Content = kind switch { "resourcepacks" => "装资源包…", "shaderpacks" => "装光影…", _ => "装 Mod…" };
        if (_selected is not null) LoadMods(_selected);
    }

    private void RefreshResources_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is not null) LoadMods(_selected);
    }

    private void Mod_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ModList.SelectedItem is not EntryRow row) return;
        if (row.Mod is { } info)
        {
            var detail = string.IsNullOrWhiteSpace(info.Description) ? info.FileName : info.Description;
            ModStatus.Text = detail.Length > 160 ? detail[..160] + "…" : detail;
            return;
        }
        ModStatus.Text = row.Name + "，" + row.Sub;
    }

    private void ToggleMod_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null || ModList.SelectedItem is not EntryRow { Mod: { } info } row)
        {
            ModStatus.Text = "请先在列表中选择。";
            return;
        }

        var (ok, error, _) = ModScanner.Toggle(info.FilePath, !info.Enabled);
        if (!ok)
        {
            ModStatus.Text = "改不动：" + error;
            return;
        }

        var done = info.Enabled ? "关掉了" : "开起来了";
        var name = row.Name;
        LoadMods(_selected);
        ModStatus.Text = $"{done}：{name}";
    }

    private async void DeleteMod_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null || ModList.SelectedItem is not EntryRow row) return;
        var owner = TopLevel.GetTopLevel(this) as Window;
        var confirmed = await Dialogs.MessageDialog.ShowAsync(owner, "删了它？",
            $"确认删除「{row.Name}」？删除后需重新下载。", "删", "算了", danger: true);
        if (!confirmed) return;

        try
        {
            if (row.Mod is { } info)
            {
                var (deleted, error) = ModScanner.Delete(info.FilePath);
                if (!deleted) { ModStatus.Text = "删不掉：" + error; return; }
            }
            else if (row.IsDir) Directory.Delete(row.Path, true);
            else File.Delete(row.Path);
        }
        catch (Exception ex)
        {
            ModStatus.Text = "删不掉：" + ex.Message;
            return;
        }

        var name = row.Name;
        LoadMods(_selected);
        ModStatus.Text = "删掉了：" + name;
    }

    private async void InstallMod_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        var owner = TopLevel.GetTopLevel(this) as Window;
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
        catch (Exception ex) { ModStatus.Text = "打不开：" + ex.Message; }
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
            StatusText.Text = "打不开这个文件夹：" + ex.Message;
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
        catch (Exception ex) { StatusText.Text = "打不开目录：" + ex.Message; }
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
        var owner = TopLevel.GetTopLevel(this) as Window;
        var saved = await Dialogs.InstanceSettingsDialog.ShowAsync(owner, version);
        if (saved) StatusText.Text = "改好了，存上了。";
    }

    private async void RowDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (RowVersion(sender) is { } version) await DeleteFor(version);
    }
    private async void InstanceSettings_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        var owner = TopLevel.GetTopLevel(this) as Window;
        var saved = await Dialogs.InstanceSettingsDialog.ShowAsync(owner, _selected);
        if (saved) StatusText.Text = "改好了，存上了。";
    }

    private void Copy_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        var newId = _selected.Id + "-copy";
        var index = 2;
        while (LauncherApp.I.Versions.VersionExists(newId)) newId = $"{_selected.Id}-copy{index++}";

        var (ok, error) = LauncherApp.I.Versions.Copy(_selected.Id, newId);
        StatusText.Text = ok ? $"复制好了：{newId}" : "没复制成：" + error;
        if (ok) Reload();
    }

    private async void Delete_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is not null) await DeleteFor(_selected);
    }

    private async Task DeleteFor(VersionInfo version)
    {
        var id = version.Id;
        var owner = TopLevel.GetTopLevel(this) as Window;
        var confirmed = await Dialogs.MessageDialog.ShowAsync(owner, "删了这个实例？",
            $"确认删除「{id}」？存档与 Mod 将一并移入回收站。",
            "删", "算了", danger: true);
        if (!confirmed) return;

        var (ok, error) = LauncherApp.I.Versions.Delete(id);
        StatusText.Text = ok ? $"删掉了 {id}，回收站里找得到。" : "没删成：" + error;
        if (ok) _selected = null;
        Reload();
    }
    private async void Rename_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        var oldId = _selected.Id;
        var owner = TopLevel.GetTopLevel(this) as Window;
        var newId = await Dialogs.InputDialog.ShowAsync(owner, "改个名",
            $"为「{oldId}」重命名，仅支持字母、数字和 . _ -", oldId,
            validate: value =>
            {
                if (string.IsNullOrWhiteSpace(value)) return "名字总得有一个吧";
                if (!VersionService.IsValidName(value)) return "有不能用的字符";
                if (value == oldId) return "这不没改吗";
                if (LauncherApp.I.Versions.VersionExists(value)) return "重名了，换一个";
                return null;
            });
        if (string.IsNullOrEmpty(newId)) return;

        var (ok, error) = LauncherApp.I.Versions.Rename(oldId, newId);
        StatusText.Text = ok ? $"改好了：{newId}" : "没改成：" + error;
        Reload();
    }

    private async void Refresh_Click(object? sender, RoutedEventArgs e)
    {
        await ReloadCoreAsync(true);
        StatusText.Text = $"刷新完了，一共 {_all.Count} 个实例";
    }
}
