using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views;

public partial class DownloadPage : UserControl
{
    private List<RemoteVersion> _manifest = new();
    private RemoteVersion? _selected;
    private CancellationTokenSource? _cts;
    private bool _busy;
    private bool _loadedManifest;
    private bool _ready;
    private readonly System.Collections.ObjectModel.ObservableCollection<CommunityEntry> _community = new();
    private int _communityOffset;
    private bool _communityLoading;
    private string _communityQuery = "";
    private bool _communityExhausted;

    public DownloadPage()
    {
        InitializeComponent();
        CommunityList.ItemsSource = _community;
        CommunityList.AddHandler(ScrollViewer.ScrollChangedEvent, Community_ScrollChanged, RoutingStrategies.Bubble, handledEventsToo: true);
        TaskList.ItemsSource = TaskCenter.Tasks;
        TaskCenter.Changed += OnChanged;
        Loaded += (_, _) =>
        {
            FillTargets();
            _ = EnsureManifestAsync();
        };
        Unloaded += (_, _) => TaskCenter.Changed -= OnChanged;
        _ready = true;
    }

    public void ShowCommunityTab() => CommunityTab.IsChecked = true;

    private void OnChanged() => Dispatcher.UIThread.Post(Refresh);

    public void RunCommunityTest()
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(1500);
            await Dispatcher.UIThread.InvokeAsync(() => CommunityTypeBox.SelectedIndex = 2); // 光影
            await Task.Delay(2500);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (LoadMoreButton.IsVisible) LoadMore_Click(null, new RoutedEventArgs());
            });
            await Task.Delay(2500);
            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                CommunitySearchBox.Text = "sodium";
                await CommunitySearchAsync();
            });
        });
    }

    private void Refresh()
    {
        var tasks = TaskCenter.Tasks;
        var running = tasks.Count(t => t.IsRunning);
        var done = tasks.Count(t => t.State == DownloadTaskState.Done);
        SummaryText.Text = $"{tasks.Count} 个任务 · 进行中 {running} · 完成 {done}" +
                           (DownloadGate.IsPaused ? " · 已暂停" : "");
    }

    private async Task EnsureManifestAsync()
    {
        if (_loadedManifest) return;
        _loadedManifest = true;
        await LoadManifestAsync();
    }

    private async Task LoadManifestAsync()
    {
        ManifestText.Text = "正在拉版本清单…";
        try
        {
            _manifest = await LauncherApp.I.Downloads.GetVersionManifestAsync(false, CancellationToken.None);
            var installed = LauncherApp.I.Versions.Versions
                .Select(v => v.MinecraftVersion)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var remote in _manifest) remote.Installed = installed.Contains(remote.Id);
            ApplyFilter();
        }
        catch (Exception ex)
        {
            ManifestText.Text = "版本清单没拉到：" + ex.Message;
        }
    }

    private void Search_Changed(object? sender, TextChangedEventArgs e)
    {
        if (_ready) ApplyFilter();
    }

    private void Type_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_ready) ApplyFilter();
    }

    private void ApplyFilter()
    {
        if (SearchBox is null || VersionList is null) return;
        var keyword = SearchBox.Text?.Trim() ?? "";
        var type = (TypeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";
        var items = _manifest
            .Where(v => type == "all" || v.Type == type)
            .Where(v => keyword.Length == 0 || v.Id.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            .Take(300)
            .ToList();

        VersionList.ItemsSource = items;
        CountText.Text = $"{items.Count} 个";
        ManifestText.Text = $"共 {_manifest.Count} 个版本 · 已装 {_manifest.Count(v => v.Installed)} 个";
        if (items.Count > 0 && (_selected is null || !items.Contains(_selected)))
            VersionList.SelectedIndex = 0;
    }

    private void Version_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        _selected = VersionList.SelectedItem as RemoteVersion;
        if (_selected is null)
        {
            SelectedTitle.Text = "没选版本";
            SelectedSub.Text = "左边挑一个";
            InstallButton.IsEnabled = false;
            return;
        }

        SelectedTitle.Text = $"Minecraft {_selected.Id}";
        SelectedSub.Text = $"{_selected.DisplayType} · {_selected.ReleaseDateText}" +
                           (_selected.Installed ? " · 已经装过" : "");
        InstallButton.IsEnabled = !_busy;
    }

    private async void Install_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null || _busy) return;
        var remote = _selected;
        var app = LauncherApp.I;

        _busy = true;
        InstallButton.IsEnabled = false;
        InstallBar.IsVisible = true;
        InstallBar.Value = 0;
        _cts = new CancellationTokenSource();
        var task = TaskCenter.Begin($"安装 Minecraft {remote.Id}");
        var progress = new Progress<DownloadProgress>(p =>
        {
            task.Report(p);
            Dispatcher.UIThread.Post(() =>
            {
                InstallBar.Value = p.Fraction * 100;
                StatusText.Text = p.Stage + (string.IsNullOrEmpty(p.Detail) ? "" : " · " + p.Detail);
            });
        });

        try
        {
            var loader = LoaderBox.SelectedIndex;
            if (loader > 0)
            {
                StatusText.Text = "先把原版装上…";
                await app.Downloads.EnsureVanillaAsync(remote.Id, app.MinecraftDir, progress, _cts.Token);

                string installed;
                switch (loader)
                {
                    case 1:
                        StatusText.Text = "加 Fabric Loader…";
                        installed = await app.Downloads.InstallFabricAsync(remote.Id, null, app.MinecraftDir, progress, _cts.Token);
                        break;
                    case 2:
                    {
                        StatusText.Text = "找 Forge 版本…";
                        var forge = await app.Forge.GetVersionsAsync(remote.Id, _cts.Token);
                        var pick = forge.FirstOrDefault(v => v.Recommended) ?? forge.FirstOrDefault();
                        if (pick is null) throw new InvalidOperationException("这个版本没有可用的 Forge");
                        await app.EnsureJavaAsync();
                        var java = app.Java.All.OrderByDescending(j => j.Major).FirstOrDefault();
                        if (java is null) throw new InvalidOperationException("没有可用的 Java，先装一个");
                        installed = await app.Forge.InstallAsync(remote.Id, pick.ForgeVersion, app.MinecraftDir, java.Path, progress, _cts.Token);
                        break;
                    }
                    case 3:
                    {
                        StatusText.Text = "找 Quilt 版本…";
                        var quilt = await app.Quilt.GetVersionsAsync(remote.Id, _cts.Token);
                        var pick = quilt.FirstOrDefault(v => v.Latest) ?? quilt.FirstOrDefault();
                        if (pick is null) throw new InvalidOperationException("这个版本没有可用的 Quilt");
                        await app.EnsureJavaAsync();
                        var java = app.Java.All.OrderByDescending(j => j.Major).FirstOrDefault();
                        if (java is null) throw new InvalidOperationException("没有可用的 Java，先装一个");
                        installed = await app.Quilt.InstallAsync(remote.Id, pick.ForgeVersion, app.MinecraftDir, java.Path, progress, _cts.Token);
                        break;
                    }
                    default:
                        throw new InvalidOperationException("未知的加载器");
                }

                task.Done();
                app.Versions.Refresh();
                StatusText.Text = $"装好了：{installed}";
            }
            else
            {
                await app.Downloads.InstallVanillaAsync(remote, app.MinecraftDir, progress, _cts.Token);
                task.Done();
                app.Versions.Refresh();
                StatusText.Text = $"装好了：Minecraft {remote.Id}";
            }

            remote.Installed = true;
            ApplyFilter();
        }
        catch (OperationCanceledException)
        {
            task.Cancelled();
            StatusText.Text = "取消了，没装成。";
        }
        catch (Exception ex)
        {
            task.Cancel();
            StatusText.Text = "装失败了：" + ex.Message;
            Log.Error(ex, "下载页安装失败");
        }
        finally
        {
            _busy = false;
            InstallBar.IsVisible = false;
            InstallButton.IsEnabled = _selected is not null;
            _cts?.Dispose();
            _cts = null;
            Refresh();
        }
    }

    private async void Refresh_Click(object? sender, RoutedEventArgs e)
    {
        _loadedManifest = false;
        await LoadManifestAsync();
    }

    private void Tab_Checked(object? sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tag }) return;
        VersionPanel.IsVisible = tag == "mc";
        CommunityPanel.IsVisible = tag == "community";
        InstallerPanel.IsVisible = tag == "installer";
        if (tag == "community" && _community.Count == 0 && _ready) _ = CommunitySearchAsync();
    }

    private void GoVersions_Click(object? sender, RoutedEventArgs e)
        => (TopLevel.GetTopLevel(this) as MainWindow)?.ShowPage("versions");

    private async void OpenWizard_Click(object? sender, RoutedEventArgs e)
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        var installed = await Dialogs.InstallDialog.ShowAsync(owner);
        if (installed)
        {
            LauncherApp.I.Versions.Refresh();
            _loadedManifest = false;
            await LoadManifestAsync();
        }
    }

    private void FillTargets()
    {
        var versions = LauncherApp.I.Versions.Versions;
        TargetBox.ItemsSource = versions.Select(v => v.Id).ToList();
        if (versions.Count > 0) TargetBox.SelectedIndex = 0;
    }

    private async void CommunitySearch_Click(object? sender, RoutedEventArgs e) => await CommunitySearchAsync();

    private void CommunityType_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        _ = CommunitySearchAsync();
    }

    private void LoadMore_Click(object? sender, RoutedEventArgs e) => _ = CommunitySearchAsync(append: true);

    /// <summary>滚到底自动接着拉，跟旧版一样一直往下滑。</summary>
    private void Community_ScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_communityLoading || _communityExhausted || _community.Count == 0) return;

        var viewer = e.Source as ScrollViewer
                     ?? CommunityList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (viewer is null) return;
        if (viewer.Offset.Y + viewer.Viewport.Height < viewer.Extent.Height - 240) return;

        _ = CommunitySearchAsync(append: true);
    }

    private async Task CommunitySearchAsync(bool append = false)
    {
        if (_communityLoading) return;
        _communityLoading = true;
        var rawQuery = CommunitySearchBox.Text?.Trim() ?? "";
        var type = (CommunityTypeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "modpack";

        // 中文关键词：先查本地别名（PCL 常用中文名），查不到再去 MC 百科解析一次
        var query = rawQuery;
        if (append)
        {
            // 翻页用上一次解析好的英文词，别又拿中文去搜
            if (_communityQuery.Length > 0) query = _communityQuery;
        }
        else
        {
            _communityQuery = rawQuery;
            if (rawQuery.Length > 0 && System.Text.RegularExpressions.Regex.IsMatch(rawQuery, @"[\u4e00-\u9fbb]"))
            {
                CommunityStatus.Text = "先把中文名翻一下…";
                try { query = await ChineseSearch.ResolveAsync(rawQuery); }
                catch { query = rawQuery; }
                _communityQuery = query;
            }
        }
        var offset = append ? _communityOffset : 0;
        var resourceType = type switch
        {
            "resourcepack" => ResourceType.ResourcePack,
            "shader" => ResourceType.Shader,
            "mod" => ResourceType.Mod,
            _ => ResourceType.Modpack
        };
        var targetVersion = LauncherApp.I.Versions.Versions.FirstOrDefault(v => v.Id == TargetBox.SelectedItem as string);
        var mcVersion = resourceType is ResourceType.Mod ? targetVersion?.MinecraftVersion : null;
        var loaderTag = resourceType is ResourceType.Mod ? LoaderTag(targetVersion?.Loader) : null;

        CommunityStatus.Text = "找着呢…";
        try
        {
            var results = await LauncherApp.I.Modrinth.SearchAsync(
                resourceType, query, mcVersion, loaderTag, offset, CancellationToken.None);

            var entries = results.Select(r => new CommunityEntry(r)).ToList();
            if (!append) { _community.Clear(); _communityExhausted = false; }
            _communityExhausted = results.Count < 20;
            foreach (var entry in entries) _community.Add(entry);
            _communityOffset = offset + results.Count;

            CommunityCountText.Text = $"{_community.Count} 个";
            CommunityHint.Text = _community.Count == 0 ? "" : $"已显示 {_community.Count} 个";
            LoadMoreButton.IsVisible = false; // 滚到底自动加载，按钮不用露脸
            CommunityStatus.Text = _community.Count == 0 ? "啥也没找到，换个词试试。" : "挑一个，右边看详情。";
            if (!append && _community.Count > 0) CommunityList.SelectedIndex = 0;

            // 图标、中文名单独拉，慢慢填，不挡列表
            foreach (var entry in entries)
            {
                _ = LoadIconAsync(entry);
            }
            _ = FillChineseTitlesAsync(entries);
        }
        catch (Exception ex)
        {
            CommunityStatus.Text = "搜索翻车了：" + ex.Message;
            Log.Error(ex, "社区资源搜索失败");
        }
        finally
        {
            _communityLoading = false;
        }
    }

    private async Task LoadIconAsync(CommunityEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Project.IconUrl)) return;
        try
        {
            var bytes = await HttpService.GetBytesAsync(entry.Project.IconUrl, CancellationToken.None);
            if (bytes.Length == 0) return;
            var bitmap = DecodeIcon(bytes);
            if (bitmap is null) return;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                entry.Icon = bitmap;
                if (ReferenceEquals(CommunityList.SelectedItem, entry)) DetailIcon.Source = bitmap;
            });
        }
        catch { }
    }

    /// <summary>Modrinth 的图标多是 webp，Avalonia 的 Bitmap 解不了，用 Skia 转一道。</summary>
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

    private void Community_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (CommunityList.SelectedItem is not CommunityEntry entry)
        {
            CommunityInstallButton.IsEnabled = false;
            DetailTitle.Text = "没选东西";
            DetailMeta.Text = "左边挑一个";
            DetailSummary.Text = "";
            DetailIcon.Source = null;
            DetailBranches.Text = "";
            DetailBranches.IsVisible = false;
            return;
        }

        var project = entry.Project;
        DetailTitle.Text = project.DisplayTitle;
        DetailMeta.Text = (entry.HasChinese ? project.Title + " · " : "") +
                          (string.IsNullOrWhiteSpace(project.Author) ? "作者不明" : project.Author) +
                          " · 下载 " + FormatDownloads(project.Downloads);
        DetailSummary.Text = project.Summary;
        DetailIcon.Source = entry.Icon;
        SetBranches(project.Loaders);
        if (project.Loaders.Count <= 1) _ = LoadBranchesAsync(project);
        CommunityInstallButton.IsEnabled = !_busy;
    }

    private readonly Dictionary<string, List<string>> _loaderCache = new(StringComparer.OrdinalIgnoreCase);

    private async Task FillChineseTitlesAsync(List<CommunityEntry> entries)
    {
        try { await ChineseNames.EnsureLoadedAsync(); }
        catch { return; }

        foreach (var entry in entries)
        {
            try
            {
                if (entry.HasChinese) continue;
                var chinese = ChineseNames.Find(entry.Project.Title, entry.Project.Slug);
                if (string.IsNullOrWhiteSpace(chinese)) continue;
                entry.Project.ChineseTitle = chinese!;
                entry.RaiseChanged(nameof(CommunityEntry.Title));
                entry.RaiseChanged(nameof(CommunityEntry.EnglishTitle));
                entry.RaiseChanged(nameof(CommunityEntry.HasChinese));
            }
            catch { }
        }

        // 当前选中的那条也要跟着刷
        Dispatcher.UIThread.Post(() =>
        {
            if (CommunityList.SelectedItem is CommunityEntry selected)
            {
                DetailTitle.Text = selected.Project.DisplayTitle;
                DetailMeta.Text = (selected.HasChinese ? selected.Project.Title + " · " : "") +
                                  (string.IsNullOrWhiteSpace(selected.Project.Author) ? "作者不明" : selected.Project.Author) +
                                  " · 下载 " + FormatDownloads(selected.Project.Downloads);
            }
        });
    }

    private void SetBranches(List<string> loaders)
    {
        if (loaders.Count > 1)
        {
            DetailBranches.Text = "分支：" + string.Join(" / ", loaders.Select(x => x.ToUpperInvariant()));
            DetailBranches.IsVisible = true;
        }
        else
        {
            DetailBranches.Text = "";
            DetailBranches.IsVisible = false;
        }
    }

    /// <summary>从该项目的文件列表里统计实际支持的分支。</summary>
    private async Task LoadBranchesAsync(ResourceProject project)
    {
        var key = project.Id + "|" + project.Type;
        if (_loaderCache.TryGetValue(key, out var cached))
        {
            if (CommunityList.SelectedItem is CommunityEntry current && current.Project.Id == project.Id)
                SetBranches(cached);
            return;
        }

        try
        {
            var files = await LauncherApp.I.Modrinth.GetFilesAsync(project, null, null, CancellationToken.None);
            var loaders = files.SelectMany(f => f.Loaders)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x.ToLowerInvariant())
                .Distinct()
                .ToList();
            _loaderCache[key] = loaders;
            Dispatcher.UIThread.Post(() =>
            {
                if (CommunityList.SelectedItem is CommunityEntry current && current.Project.Id == project.Id)
                    SetBranches(loaders);
            });
        }
        catch { }
    }

    private async void CommunitySearch_KeyDown(object? sender, global::Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key != global::Avalonia.Input.Key.Enter) return;
        e.Handled = true;
        await CommunitySearchAsync();
    }
    private static string? LoaderTag(LoaderKind? loader) => loader switch
    {
        LoaderKind.Fabric => "fabric",
        LoaderKind.Forge => "forge",
        LoaderKind.Quilt => "quilt",
        LoaderKind.NeoForge => "neoforge",
        _ => null
    };

    private static string FormatDownloads(long value)
    {
        if (value >= 100_000_000) return (value / 100_000_000.0).ToString("0.0") + " 亿";
        if (value >= 10_000) return (value / 10_000.0).ToString("0") + " 万";
        return value.ToString();
    }

    private async void CommunityInstall_Click(object? sender, RoutedEventArgs e)
    {
        if (CommunityList.SelectedItem is not CommunityEntry entry || _busy) return;
        var project = entry.Project;

        var app = LauncherApp.I;
        var type = project.Type;
        var target = type == ResourceType.Modpack
            ? null
            : app.Versions.Versions.FirstOrDefault(v => v.Id == TargetBox.SelectedItem as string);

        if (type != ResourceType.Modpack && target is null)
        {
            CommunityStatus.Text = "先选个实例再装。";
            return;
        }

        _busy = true;
        CommunityInstallButton.IsEnabled = false;
        var task = TaskCenter.Begin($"安装 {project.DisplayTitle}");
        var progress = new Progress<DownloadProgress>(p =>
        {
            task.Report(p);
            Dispatcher.UIThread.Post(() => CommunityStatus.Text = p.Stage +
                (string.IsNullOrEmpty(p.Detail) ? "" : " · " + p.Detail));
        });

        try
        {
            CommunityStatus.Text = "找文件…";
            var files = await app.Modrinth.GetFilesAsync(project, target?.MinecraftVersion,
                type == ResourceType.Mod ? LoaderTag(target?.Loader) : null, CancellationToken.None);
            var file = files.FirstOrDefault() ?? throw new InvalidOperationException("这个项目没有可下载的文件。");

            var result = type switch
            {
                ResourceType.Modpack => await app.Modrinth.InstallModpackAsync(project, file, progress, CancellationToken.None),
                ResourceType.Mod => await app.Modrinth.InstallModAsync(project, file, target!, progress, CancellationToken.None),
                _ => await app.Modrinth.InstallResourceAsync(project, file, target!, type, progress, CancellationToken.None)
            };

            task.Done();
            CommunityStatus.Text = $"装好了：{result.Name}" + (result.Files > 0 ? $" · {result.Files} 个文件" : "");
            if (type == ResourceType.Modpack)
            {
                app.Versions.Refresh();
                FillTargets();
            }
        }
        catch (Exception ex)
        {
            task.Cancel();
            CommunityStatus.Text = "装失败了：" + ex.Message;
            Log.Error(ex, "社区资源安装失败");
        }
        finally
        {
            _busy = false;
            CommunityInstallButton.IsEnabled = CommunityList.SelectedItem is CommunityEntry;
        }
    }

    private async void ImportPack_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var owner = TopLevel.GetTopLevel(this);
            if (owner is null) return;
            var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选整合包",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("整合包") { Patterns = new[] { "*.zip", "*.mrpack" } }
                }
            });
            var file = files.FirstOrDefault();
            var path = file?.TryGetLocalPath();
            if (string.IsNullOrEmpty(path)) return;

            var task = TaskCenter.Begin("导入整合包 " + Path.GetFileName(path));
            var progress = new Progress<DownloadProgress>(p =>
            {
                task.Report(p);
                Dispatcher.UIThread.Post(() => StatusText.Text = p.Stage +
                    (string.IsNullOrEmpty(p.Detail) ? "" : " · " + p.Detail));
            });

            var result = await LocalModpackService.InstallAsync(path, Path.GetFileNameWithoutExtension(path),
                progress, CancellationToken.None);
            task.Done();
            LauncherApp.I.Versions.Refresh();
            FillTargets();
            StatusText.Text = $"整合包装好了：{result.Name}" + (result.Files > 0 ? $" · {result.Files} 个文件" : "");
            _loadedManifest = false;
            await LoadManifestAsync();
        }
        catch (Exception ex)
        {
            StatusText.Text = "导入整合包失败：" + ex.Message;
            Log.Error(ex, "导入整合包失败");
        }
    }

    private sealed class CommunityEntry : INotifyPropertyChanged
    {
        public CommunityEntry(ResourceProject project) => Project = project;

        public ResourceProject Project { get; }
        public string Title => Project.DisplayTitle;
        public string EnglishTitle => HasChinese ? Project.Title : "";
        public bool HasChinese => !string.IsNullOrWhiteSpace(Project.ChineseTitle);
        public string Summary => Project.Summary;
        private Bitmap? _icon;
        public Bitmap? Icon
        {
            get => _icon;
            set { _icon = value; RaiseChanged(nameof(Icon)); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public void RaiseChanged(string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        public void RaiseChanged() => RaiseChanged(nameof(Icon));
    }

    private void CancelTask_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DownloadTaskItem item })
        {
            item.Cancel();
            StatusText.Text = "停了：" + item.Title;
        }
    }

    private void ToggleGate_Click(object? sender, RoutedEventArgs e)
    {
        DownloadGate.Toggle();
        StatusText.Text = DownloadGate.IsPaused ? "全暂停了" : "继续跑了";
        Refresh();
    }

    private void CancelAll_Click(object? sender, RoutedEventArgs e)
    {
        var count = 0;
        foreach (var task in TaskCenter.Tasks.Where(t => t.IsRunning).ToList())
        {
            task.Cancel();
            count++;
        }
        StatusText.Text = $"停了 {count} 个任务";
    }

    private void Clear_Click(object? sender, RoutedEventArgs e)
    {
        var finished = TaskCenter.Tasks.Where(t => !t.IsRunning).ToList();
        foreach (var task in finished) TaskCenter.Tasks.Remove(task);
        StatusText.Text = $"清掉了 {finished.Count} 个已经完事的";
        Refresh();
    }
}
