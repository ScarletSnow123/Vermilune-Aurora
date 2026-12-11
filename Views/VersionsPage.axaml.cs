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

    public VersionsPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            Reload();
            // 页面只挂载一次，之后靠事件在实例列表变化时刷新
            LauncherApp.I.VersionsChanged += Reload;
        };
    }

    private void Reload()
    {
        var app = LauncherApp.I;
        if (app.Initialized) app.Versions.Refresh();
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
        Add("官方启动器文件夹", System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft"));
        Add("启动器旁边的 .minecraft", System.IO.Path.Combine(AppPaths.ExeDir, ".minecraft"));
        Add("上级目录的 .minecraft", System.IO.Path.Combine(System.IO.Path.GetDirectoryName(AppPaths.ExeDir) ?? AppPaths.ExeDir, ".minecraft"));
        Add("当前使用的目录", current);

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
            (TopLevel.GetTopLevel(this) as MainWindow)?.ShowToast("游戏目录", dir);
        }
        catch (Exception ex)
        {
            StatusText.Text = "切换目录失败：" + ex.Message;
        }
    }

    private async void NewFolder_Click(object? sender, RoutedEventArgs e)
    {
        var parent = await PickFolderAsync("选一个位置，在里面新建 .minecraft");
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
        var folder = await PickFolderAsync("选一个已有的 .minecraft 文件夹");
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
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选一个整合包",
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
            StatusText.Text = $"整合包「{result.Name}」导入好了，共 {result.Files} 个文件。";
        }
        catch (Exception ex) { StatusText.Text = "导入失败：" + ex.Message; }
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

        var rows = items.Select(v => new VersionRow(v)
        {
            Icon = _versionIcons.TryGetValue(v.Id, out var icon) ? icon : null
        }).ToList();
        VersionList.ItemsSource = rows;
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
        DetailPane.IsVisible = true;
    }
    private void Search_Changed(object? sender, TextChangedEventArgs e) => ApplyFilter(SearchBox.Text ?? "");

    private void List_SelectionChanged(object? sender, SelectionChangedEventArgs e) => ShowDetail((VersionList.SelectedItem as VersionRow)?.Version);

    private void VersionList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (VersionList.SelectedItem is VersionRow) DetailPane.IsVisible = true;
    }

    private void RowDetails_Click(object? sender, RoutedEventArgs e)
    {
        if (RowVersion(sender) is not { } version) return;
        var rows = VersionList.ItemsSource as IEnumerable<VersionRow>;
        var row = rows?.FirstOrDefault(r => string.Equals(r.Version.Id, version.Id, StringComparison.OrdinalIgnoreCase));
        if (row is not null) VersionList.SelectedItem = row;
        DetailPane.IsVisible = true;
    }

    private void CloseDetails_Click(object? sender, RoutedEventArgs e) => DetailPane.IsVisible = false;

    private void ShowDetail(VersionInfo? version)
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
            return;
        }

        TitleText.Text = string.IsNullOrWhiteSpace(version.DisplayName) ? version.Id : version.DisplayName;
        SubText.Text = version.SubLine;
        var java = version.JavaMajor > 0 ? $" · 建议 Java {version.JavaMajor}" : "";
        MetaText.Text = $"{version.Id} · {version.MinecraftVersion} · {version.LoaderName} · {version.ModCount} 个 Mod{java}\n" +
                        $"最后修改 {version.LastWriteUtc.ToLocalTime():yyyy-MM-dd HH:mm}";
        LoadMods(version);
    }

    private void LoadMods(VersionInfo version)
    {
        try
        {
            var app = LauncherApp.I;
            var instance = app.Versions.GetInstance(version.Id);
            var gameDir = app.Versions.GetGameDir(version.Id, instance, app.Settings.VersionIsolation);

            if (_resourceKind == "mods")
            {
                _modsDir = app.Versions.GetModsDir(version.Id, instance, app.Settings.VersionIsolation);
                Directory.CreateDirectory(_modsDir);
                var report = ModScanner.Scan(_modsDir, version.Loader, version.MinecraftVersion);

                _mods.Clear();
                foreach (var mod in report.Mods.Where(m => !m.Bundled))
                {
                    var name = string.IsNullOrWhiteSpace(mod.Name) ? mod.FileName : mod.Name;
                    var sub = string.IsNullOrWhiteSpace(mod.Version) ? mod.FileName : mod.Version;
                    _mods.Add(new EntryRow(name, sub, mod.Enabled ? "启用中" : "已禁用",
                        mod.FilePath, false, mod));
                }
                ModList.ItemsSource = _mods;
                _ = LoadIconsAsync(_mods.ToList());
                ModsText.Text = report.DisabledCount > 0
                ? $"{report.EnabledCount} 启用 · {report.DisabledCount} 禁用"
                : $"{report.EnabledCount} 启用";
                ModStatus.Text = report.Issues.Count > 0 ? $"扫出 {report.Issues.Count} 个问题" : "";
                return;
            }

            _modsDir = Path.Combine(gameDir, _resourceKind);
            Directory.CreateDirectory(_modsDir);
            _mods.Clear();
            foreach (var file in Directory.EnumerateFiles(_modsDir))
            {
                if (file.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)) continue;
                _mods.Add(new EntryRow(Path.GetFileName(file), FormatSize(new FileInfo(file).Length), "", file, false, null));
            }
            foreach (var dir in Directory.EnumerateDirectories(_modsDir))
                _mods.Add(new EntryRow(Path.GetFileName(dir), "文件夹", "", dir, true, null));

            ModList.ItemsSource = _mods;
            _ = LoadIconsAsync(_mods.ToList());
            ModsText.Text = $"{_mods.Count} 个";
            ModStatus.Text = _mods.Count == 0 ? "空空如也。" : "";
        }
        catch (Exception ex)
        {
            ModStatus.Text = "读目录出错了：" + ex.Message;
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
                var bytes = await Task.Run(() => ReadIconBytes(row, kind));
                if (bytes is null) continue;
                row.Icon = DecodeIcon(bytes);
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
                Title = "给「" + _selected.DisplayName + "」换张图标",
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
            StatusText.Text = "换图标失败：" + ex.Message;
        }
    }

    private void ResetIcon_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        InstanceIconService.ClearCustom(_selected.Id);
        ReloadIcon(_selected);
        StatusText.Text = "图标恢复成默认了。";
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
                    var bytes = await Task.Run(() => ReadVersionIconBytes(version));
                    if (bytes is not null) bitmap = DecodeIcon(bytes);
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
        ModStatus.Text = row.Name + " · " + row.Sub;
    }

    private void ToggleMod_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null || ModList.SelectedItem is not EntryRow { Mod: { } info } row)
        {
            ModStatus.Text = "先在 MODS 里挑一个。";
            return;
        }

        var (ok, error, _) = ModScanner.Toggle(info.FilePath, !info.Enabled);
        if (!ok)
        {
            ModStatus.Text = "改不动：" + error;
            return;
        }

        var action = info.Enabled ? "禁用" : "启用";
        var name = row.Name;
        LoadMods(_selected);
        ModStatus.Text = $"已经{action}：{name}";
    }

    private async void DeleteMod_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null || ModList.SelectedItem is not EntryRow row) return;
        var owner = TopLevel.GetTopLevel(this) as Window;
        var confirmed = await Dialogs.MessageDialog.ShowAsync(owner, "删掉",
            $"真把「{row.Name}」删了？删完得重新下。", "删", "算了", danger: true);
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
        catch (Exception ex) { StatusText.Text = "打开目录失败：" + ex.Message; }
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
        if (saved) StatusText.Text = "实例设置存好了。";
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
        if (saved) StatusText.Text = "实例设置存好了。";
    }

    private void Copy_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        var newId = _selected.Id + "-copy";
        var index = 2;
        while (LauncherApp.I.Versions.VersionExists(newId)) newId = $"{_selected.Id}-copy{index++}";

        var (ok, error) = LauncherApp.I.Versions.Copy(_selected.Id, newId);
        StatusText.Text = ok ? $"复制好了：{newId}" : "复制失败：" + error;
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
        var confirmed = await Dialogs.MessageDialog.ShowAsync(owner, "删实例",
            $"真要删「{id}」？会连同存档和 Mod 一起进回收站，删完别哭。",
            "删除", "取消", danger: true);
        if (!confirmed) return;

        var (ok, error) = LauncherApp.I.Versions.Delete(id);
        StatusText.Text = ok ? $"删掉了 {id}（在回收站里）" : "删除失败：" + error;
        if (ok) _selected = null;
        Reload();
    }
    private async void Rename_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        var oldId = _selected.Id;
        var owner = TopLevel.GetTopLevel(this) as Window;
        var newId = await Dialogs.InputDialog.ShowAsync(owner, "改个名",
            $"给「{oldId}」换个名字（只能用字母、数字和 . _ -）：", oldId,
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
        StatusText.Text = ok ? $"改好了：{newId}" : "重命名失败：" + error;
        Reload();
    }

    private void Refresh_Click(object? sender, RoutedEventArgs e)
    {
        Reload();
        StatusText.Text = $"刷新完了，一共 {_all.Count} 个";
    }
}
