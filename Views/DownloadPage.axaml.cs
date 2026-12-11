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
    private int _mrOffset;
    private int _cfOffset;
    private bool _mrExhausted;
    private bool _cfExhausted;
    private bool _sawModrinth;
    private bool _sawCurseForge;
    private bool _communityLoading;
    private string _communityQuery = "";
    private List<ResourceFileInfo> _communityFiles = new();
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
            ApplyInstallerTabVisibility();
            try { LauncherApp.I.SettingsChanged += () => Dispatcher.UIThread.Post(ApplyInstallerTabVisibility); } catch { }
            FillTargets();
            _ = EnsureManifestAsync();
        };
        Unloaded += (_, _) => TaskCenter.Changed -= OnChanged;
        _ready = true;
    }

    public void ShowCommunityTab() => CommunityTab.IsChecked = true;

    public void ShowInstallerTab()
    {
        InstallerTab.IsVisible = true;
        InstallerTab.IsChecked = true;
    }

    private void ApplyInstallerTabVisibility()
    {
        var show = LauncherApp.I.Settings.ShowInstallerTab ||
                   Environment.GetCommandLineArgs().Contains("--installer-tab");
        InstallerTab.IsVisible = show;
        if (!show && InstallerTab.IsChecked == true) CommunityTab.IsChecked = true;
    }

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
            if (loader is 1 or 4 or 8 or 9)
            {
                var names = new[] { "", "OptiFine", "", "", "Cleanroom", "", "", "", "LabyMod", "LiteLoader" };
                RefreshLoaderAvailability();
                throw new InvalidOperationException($"{names[loader]} 没接自动装，自己去官网下安装器吧；装好了版本列表里就有。");
            }

            if (loader > 0)
            {
                StatusText.Text = "先把原版装上…";
                await app.Downloads.EnsureVanillaAsync(remote.Id, app.MinecraftDir, progress, _cts.Token);

                string installed;
                switch (loader)
                {
                    case 5:
                        StatusText.Text = "加 Fabric Loader…";
                        installed = await app.Downloads.InstallFabricAsync(remote.Id, null, app.MinecraftDir, progress, _cts.Token);
                        break;
                    case 6:
                        StatusText.Text = "加 Legacy Fabric Loader…";
                        installed = await app.Downloads.InstallLegacyFabricAsync(remote.Id, null, app.MinecraftDir, progress, _cts.Token);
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
                        StatusText.Text = "找 NeoForge 版本…";
                        var neo = await app.Forge.GetNeoForgeVersionsAsync(remote.Id, _cts.Token);
                        var pick = neo.FirstOrDefault(v => v.Latest) ?? neo.FirstOrDefault();
                        if (pick is null) throw new InvalidOperationException("这个版本没有可用的 NeoForge");
                        await app.EnsureJavaAsync();
                        var java = app.Java.All.OrderByDescending(j => j.Major).FirstOrDefault();
                        if (java is null) throw new InvalidOperationException("没有可用的 Java，先装一个");
                        installed = await app.Forge.InstallNeoForgeAsync(remote.Id, pick.ForgeVersion, app.MinecraftDir, java.Path, progress, _cts.Token);
                        break;
                    }
                    case 7:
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
        McSidePanel.IsVisible = tag == "mc";
        if (tag == "community" && _community.Count == 0 && _ready) _ = CommunitySearchAsync();
    }

    private async Task LoadCommunityFilesAsync(ResourceProject project)
    {
        try
        {
            var app = LauncherApp.I;
            var target = app.Versions.Versions.FirstOrDefault(v => v.Id == TargetBox.SelectedItem as string);
            var mcVersion = project.Type == ResourceType.Mod ? target?.MinecraftVersion : null;
            var loader = project.Type == ResourceType.Mod ? LoaderTag(target?.Loader) : null;

            List<ResourceFileInfo> files;
            if (project.Source == ResourceSource.CurseForge)
                files = await app.CurseForge.GetFilesAsync(project, mcVersion, loader, CancellationToken.None);
            else
                files = await app.Modrinth.GetFilesAsync(project, mcVersion, loader, CancellationToken.None);

            if (CommunityList.SelectedItem is not CommunityEntry current || current.Project.Id != project.Id) return;
            _communityFiles = files;
            CommunityVersionBox.ItemsSource = files.Select(f => f.Display).ToList();
            CommunityVersionBox.SelectedIndex = files.Count > 0 ? 0 : -1;
            if (files.Count == 0) CommunityStatus.Text = "这个实例/加载器下没有可用文件。";
        }
        catch (Exception ex)
        {
            Log.Warn("拉取可选版本失败：" + ex.Message);
        }
    }
    private void CommunityOpenWebsite_Click(object? sender, RoutedEventArgs e)
    {
        if (CommunityList.SelectedItem is not CommunityEntry entry) return;
        if (string.IsNullOrWhiteSpace(entry.Project.WebsiteUrl))
        {
            CommunityStatus.Text = "这个项目没给主页地址。";
            return;
        }
        Shell.OpenUrl(entry.Project.WebsiteUrl);
    }

    private async void CommunityOpenMcmod_Click(object? sender, RoutedEventArgs e)
    {
        if (CommunityList.SelectedItem is not CommunityEntry entry) return;
        var title = string.IsNullOrWhiteSpace(entry.Project.ChineseTitle)
            ? entry.Project.Title
            : entry.Project.ChineseTitle;
        CommunityStatus.Text = "去 MC 百科找一下…";
        try
        {
            var url = await McmodService.GetDetailOrSearchAsync(title);
            Shell.OpenUrl(url);
            CommunityStatus.Text = "已经在浏览器里打开了。";
        }
        catch (Exception ex)
        {
            CommunityStatus.Text = "MC 百科没找到：" + ex.Message;
        }
    }
    private void LoaderList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        InstallLoaderButton.IsEnabled = LoaderList.SelectedItem is ListBoxItem;
    }

    private async void InstallLoader_Click(object? sender, RoutedEventArgs e)
    {
        if (LoaderList.SelectedItem is not ListBoxItem item) return;
        if (!int.TryParse(item.Tag?.ToString(), out var index)) return;

        var owner = TopLevel.GetTopLevel(this) as Window;
        var installed = await Dialogs.InstallDialog.ShowAsync(owner, index);
        if (installed)
        {
            LauncherApp.I.Versions.Refresh();
            _loadedManifest = false;
            await LoadManifestAsync();
        }
    }

    private void RefreshLoaderAvailability()
    {
        if (LoaderBox.SelectedItem is not ComboBoxItem item) return;
        if (!int.TryParse(item.Tag?.ToString(), out _)) return;
    }

    private void LoaderBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        if (LoaderBox.SelectedItem is not ComboBoxItem item) return;
        if (int.TryParse(item.Tag?.ToString(), out var index) && index is 1 or 4 or 8 or 9)
        {
            var names = new[] { "", "OptiFine", "", "", "Cleanroom", "", "", "", "LabyMod", "LiteLoader" };
            StatusText.Text = names[index] + " 没接自动装，先自己装一下再说。";
        }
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

    private bool CanUseCurseForge => LauncherApp.I.CurseForge.HasKey;

    private async Task<List<ResourceProject>> SearchCommunityAsync(string source, string query, ResourceType type,
        string? mcVersion, string? loader, int offset)
    {
        if (source == "curseforge")
        {
            if (!CanUseCurseForge) return new List<ResourceProject>();
            return await LauncherApp.I.CurseForge.SearchAsync(type, query, mcVersion, loader, offset, CancellationToken.None);
        }
        return await LauncherApp.I.Modrinth.SearchAsync(type, query, mcVersion, loader, offset, CancellationToken.None);
    }

    /// <summary>同时问 Modrinth 和 CurseForge，合并去重后一起显示（PCL 的做法）。</summary>
    private async Task<List<ResourceProject>> SearchMergedPageAsync(string query, ResourceType type,
        string? mcVersion, string? loader, bool reset)
    {
        if (reset)
        {
            _mrOffset = 0;
            _cfOffset = 0;
            _mrExhausted = false;
            _cfExhausted = false;
            _sawModrinth = false;
            _sawCurseForge = false;
        }

        async Task<List<ResourceProject>?> Try(string source, int offset)
        {
            try { return await SearchCommunityAsync(source, query, type, mcVersion, loader, offset); }
            catch (Exception ex)
            {
                Log.Warn($"{source} 搜索失败：" + ex.Message);
                return null;
            }
        }

        var mrTask = _mrExhausted ? Task.FromResult<List<ResourceProject>?>(new()) : Try("modrinth", _mrOffset);
        var cfTask = !CanUseCurseForge || _cfExhausted
            ? Task.FromResult<List<ResourceProject>?>(new())
            : Try("curseforge", _cfOffset);
        await Task.WhenAll(mrTask, cfTask);

        var mr = mrTask.Result ?? new List<ResourceProject>();
        var cf = cfTask.Result ?? new List<ResourceProject>();

        if (!_mrExhausted)
        {
            _mrOffset += mr.Count;
            if (mr.Count > 0) _sawModrinth = true;
            if (mr.Count < 20) _mrExhausted = true;
        }
        if (!_cfExhausted)
        {
            _cfOffset++;
            if (cf.Count > 0) _sawCurseForge = true;
            if (cf.Count < 20) _cfExhausted = true;
        }

        return MergeProjects(mr, cf);
    }

    private static List<ResourceProject> MergeProjects(IEnumerable<ResourceProject> modrinth, IEnumerable<ResourceProject> curseforge)
    {
        static string Key(ResourceProject p)
        {
            var chars = p.Title.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray();
            return new string(chars);
        }

        var map = new Dictionary<string, ResourceProject>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in modrinth.Concat(curseforge))
        {
            var key = Key(project);
            if (key.Length == 0) key = project.Id;
            if (!map.TryGetValue(key, out var existing) || project.Downloads > existing.Downloads)
                map[key] = project;
        }

        return map.Values.OrderByDescending(p => p.Downloads).ToList();
    }

    private async Task CommunitySearchAsync(bool append = false)
    {
        if (_communityLoading) return;
        _communityLoading = true;
        try
        {
            var rawQuery = CommunitySearchBox.Text?.Trim() ?? "";
            var type = (CommunityTypeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "modpack";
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

            List<ResourceProject> results;
            if (append)
            {
                results = await SearchMergedPageAsync(_communityQuery, resourceType, mcVersion, loaderTag, reset: false);
            }
            else
            {
                _community.Clear();
                _communityExhausted = false;
                _communityQuery = "";

                // 中文候选词：每个候选都同时搜两个源，谁先出结果用谁
                var candidates = await ChineseSearch.ResolveCandidatesAsync(rawQuery);
                if (candidates.Count == 0) candidates.Add(rawQuery);

                results = new List<ResourceProject>();
                var tried = 0;
                foreach (var candidate in candidates.Take(5))
                {
                    tried++;
                    CommunityStatus.Text = tried == 1 ? "两边一起找着呢…" : $"没找到，换「{candidate}」再试试…";
                    results = await SearchMergedPageAsync(candidate, resourceType, mcVersion, loaderTag, reset: true);
                    if (results.Count > 0)
                    {
                        _communityQuery = candidate;
                        break;
                    }
                }

                if (string.IsNullOrWhiteSpace(_communityQuery)) _communityQuery = rawQuery;
            }

            var entries = results.Select(r => new CommunityEntry(r)).ToList();
            _communityExhausted = _mrExhausted && (!CanUseCurseForge || _cfExhausted);
            foreach (var entry in entries) _community.Add(entry);

            var sources = new List<string>();
            if (_sawModrinth) sources.Add("Modrinth");
            if (_sawCurseForge) sources.Add("CurseForge");
            var sourceText = sources.Count == 0 ? "" : " · " + string.Join(" + ", sources);

            CommunityCountText.Text = $"{_community.Count} 个";
            CommunityHint.Text = _community.Count == 0 ? "" : $"已显示 {_community.Count} 个{sourceText}";
            LoadMoreButton.IsVisible = false;
            CommunityStatus.Text = _community.Count == 0
                ? "两个地方都没搜到。中文名可能不在库里，试试英文名。"
                : "挑一个，右边看详情。";
            if (!append && _community.Count > 0) CommunityList.SelectedIndex = 0;

            foreach (var entry in entries) _ = LoadIconAsync(entry);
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
            CommunityVersionBox.ItemsSource = null;
            _communityFiles = new();
            return;
        }

        var project = entry.Project;
        DetailTitle.Text = project.DisplayTitle;
        DetailMeta.Text = (entry.HasChinese ? project.Title + " · " : "") +
                          (project.Source == ResourceSource.CurseForge ? "CurseForge · " : "") +
                          (string.IsNullOrWhiteSpace(project.Author) ? "作者不明" : project.Author) +
                          " · 下载 " + FormatDownloads(project.Downloads);
        DetailSummary.Text = project.Summary;
        DetailIcon.Source = entry.Icon;
        SetBranches(project.Loaders);
        if (project.Loaders.Count <= 1) _ = LoadBranchesAsync(project);
        _ = LoadCommunityFilesAsync(project);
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
            var files = project.Source == ResourceSource.CurseForge
                ? await LauncherApp.I.CurseForge.GetFilesAsync(project, null, null, CancellationToken.None)
                : await LauncherApp.I.Modrinth.GetFilesAsync(project, null, null, CancellationToken.None);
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
            var isCurseForge = project.Source == ResourceSource.CurseForge;
            List<ResourceFileInfo> files;
            if (isCurseForge)
            {
                files = await app.CurseForge.GetFilesAsync(project, target?.MinecraftVersion,
                    type == ResourceType.Mod ? LoaderTag(target?.Loader) : null, CancellationToken.None);
            }
            else
            {
                files = await app.Modrinth.GetFilesAsync(project, target?.MinecraftVersion,
                    type == ResourceType.Mod ? LoaderTag(target?.Loader) : null, CancellationToken.None);
            }
            var picked = CommunityVersionBox.SelectedIndex;
            var file = (picked >= 0 && picked < files.Count ? files[picked] : null)
                       ?? files.FirstOrDefault()
                       ?? throw new InvalidOperationException("这个项目没有可下载的文件。");

            var result = type switch
            {
                ResourceType.Modpack => isCurseForge
                    ? await app.CurseForge.InstallModpackAsync(project, file, progress, CancellationToken.None)
                    : await app.Modrinth.InstallModpackAsync(project, file, progress, CancellationToken.None),
                ResourceType.Mod => isCurseForge
                    ? await app.CurseForge.InstallModAsync(project, file, target!, progress, CancellationToken.None)
                    : await app.Modrinth.InstallModAsync(project, file, target!, progress, CancellationToken.None),
                _ => isCurseForge
                    ? await app.CurseForge.InstallResourceAsync(project, file, target!, type, progress, CancellationToken.None)
                    : await app.Modrinth.InstallResourceAsync(project, file, target!, type, progress, CancellationToken.None)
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
        public string SourceLabel => Project.Source == ResourceSource.CurseForge ? "CurseForge" : "Modrinth";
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
