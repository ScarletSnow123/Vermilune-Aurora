using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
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
    private bool _manifestLoading;
    private int _manifestGen;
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
    private List<McmodEntry> _mcmodResults = new();
    private int _mcmodVersion;
    private CancellationTokenSource? _mcmodCts;
    private string? _pendingCommunityQuery;
    private List<ResourceFileInfo> _communityAllFiles = new();
    private List<TargetOption> _targetOptionsAll = new();
    private bool _suppressTargetReload;
    private bool _communitySearchPending;
    private string? _detailProjectId;
    private CancellationTokenSource? _depCts;
    private int _depVersion;
    private string _depKey = "";
    private List<DependencyEntry> _depEntries = new();
    private readonly Dictionary<string, string> _depOverrides = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _depExpanded = new(StringComparer.OrdinalIgnoreCase);
    private string _depFileKey = "";
    private string _depTargetId = "";

    public DownloadPage()
    {
        InitializeComponent();
        CommunityList.ItemsSource = _community;
        CommunityList.AddHandler(ScrollViewer.ScrollChangedEvent, Community_ScrollChanged, RoutingStrategies.Bubble, handledEventsToo: true);
        TaskList.ItemsSource = TaskCenter.Tasks;
        TaskCenter.Changed += OnChanged;
        SizeChanged += (_, _) => ApplyNarrowLayout();
        Loaded += (_, _) =>
        {
            ApplyInstallerTabVisibility();
            try { LauncherApp.I.SettingsChanged += () => Dispatcher.UIThread.Post(ApplyInstallerTabVisibility); } catch { }
            ApplyNarrowLayout();
            FillTargets();
            Refresh();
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
        // 隐藏调试参数：`--community-test --community-mcmod-test` 跑「模组 + 中文词」，
        // 用来截图/回归 MC 百科建议区（现有 --community-test 最后切到资源包，按约定百科返回空）。
        // 再加 `--community-mcmod-reuse` 会等建议区出来后点一次第一条的「搜这个词」，验证换词重搜。
        var args = Environment.GetCommandLineArgs();
        if (args.Contains("--community-mcmod-test"))
        {
            // 先填词：社区页首次显示时自动发起的那次搜索就会直接搜这个词
            CommunitySearchBox.Text = Environment.GetEnvironmentVariable("VERMILUNE_TEST_QUERY") ?? "机械动力";
            var typeEnv = Environment.GetEnvironmentVariable("VERMILUNE_TEST_TYPE");
            if (!string.IsNullOrWhiteSpace(typeEnv))
            {
                var ti = 0;
                foreach (var item in CommunityTypeBox.Items)
                {
                    if (item is ComboBoxItem { Tag: string tag } && string.Equals(tag, typeEnv, StringComparison.OrdinalIgnoreCase))
                    {
                        CommunityTypeBox.SelectedIndex = ti;
                        break;
                    }
                    ti++;
                }
            }
            if (args.Contains("--community-mcmod-reuse")) _ = ClickFirstMcmodReuseAsync();
            return;
        }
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

    /// <summary>隐藏调试参数用：等百科建议区冒出来，再点一次第一条的「搜这个词」。</summary>
    private async Task ClickFirstMcmodReuseAsync()
    {
        for (var i = 0; i < 400; i++)
        {
            var shown = false;
            await Dispatcher.UIThread.InvokeAsync(() => shown = McmodPanel.IsVisible);
            if (shown) break;
            await Task.Delay(50);
        }
        await Task.Delay(350);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var button = McmodList.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(b => (b.Content as string) == "搜这个词");
            if (button is not null) McmodUse_Click(button, new RoutedEventArgs());
        });
    }

    private void Refresh()
    {
        var tasks = TaskCenter.Tasks;
        var running = tasks.Count(t => t.IsRunning);
        var done = tasks.Count(t => t.State == DownloadTaskState.Done);
        SummaryText.Text = $"任务 {tasks.Count}，进行中 {running}，完成 {done}" +
                           (DownloadGate.IsPaused ? "，已暂停" : "");
        if (GateButton is not null) GateButton.Content = DownloadGate.IsPaused ? "继续全部" : "暂停全部";
    }

    /// <summary>窄窗下收窄右侧栏和详情列，保证列表区不被压扁；所有控件仍在原位可用。</summary>
    private void ApplyNarrowLayout()
    {
        var narrow = Bounds.Width > 0 && Bounds.Width < 960;
        if (McSidePanel is not null)
        {
            var side = narrow ? 260 : 320;
            if (double.IsNaN(McSidePanel.Width) || Math.Abs(McSidePanel.Width - side) > 0.5)
                McSidePanel.Width = side;
        }
        if (DetailCard is not null)
        {
            var detail = narrow ? 260 : 310;
            if (double.IsNaN(DetailCard.Width) || Math.Abs(DetailCard.Width - detail) > 0.5)
                DetailCard.Width = detail;
        }
    }

    private async Task EnsureManifestAsync()
    {
        if (_loadedManifest) return;
        _loadedManifest = true;
        await LoadManifestAsync();
    }

    private async Task LoadManifestAsync()
    {
        // 版本清单加载：骨架、空态、失败态都在这里收口；并发刷新时只认最后一次。
        var gen = ++_manifestGen;
        _manifestLoading = true;
        ManifestText.Text = "版本清单加载中";
        CountText.Text = "—";
        VersionSkeleton.IsVisible = true;
        VersionList.IsVisible = false;
        VersionEmpty.IsVisible = false;
        try
        {
            var manifest = await LauncherApp.I.Downloads.GetVersionManifestAsync(false, CancellationToken.None);
            if (gen != _manifestGen) return;
            _manifest = manifest;
            var installed = LauncherApp.I.Versions.Versions
                .Select(v => v.MinecraftVersion)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var remote in _manifest) remote.Installed = installed.Contains(remote.Id);
            _manifestLoading = false;
            VersionSkeleton.IsVisible = false;
            VersionList.IsVisible = true;
            ApplyFilter();
        }
        catch (Exception ex)
        {
            if (gen != _manifestGen) return;
            ManifestText.Text = "版本清单加载失败：" + ex.Message;
            CountText.Text = "—";
            if (_manifest.Count == 0 && VersionEmptyText is not null)
            {
                VersionEmptyText.Text = "版本清单加载失败";
                VersionEmpty.IsVisible = true;
            }
        }
        finally
        {
            if (gen == _manifestGen)
            {
                _manifestLoading = false;
                VersionSkeleton.IsVisible = false;
                VersionList.IsVisible = true;
            }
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
        if (SearchBox is null || VersionList is null || _manifestLoading) return;
        var keyword = SearchBox.Text?.Trim() ?? "";
        var type = (TypeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";
        var items = _manifest
            .Where(v => type == "all" || v.Type == type)
            .Where(v => keyword.Length == 0 || v.Id.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            .Take(300)
            .ToList();

        VersionList.ItemsSource = items;
        CountText.Text = $"{items.Count} 个";
        ManifestText.Text = $"共 {_manifest.Count} 个，已安装 {_manifest.Count(v => v.Installed)} 个";
        UpdateVersionEmptyState(items.Count);
        if (items.Count > 0 && (_selected is null || !items.Contains(_selected)))
            VersionList.SelectedIndex = 0;
    }

    private void UpdateVersionEmptyState(int count)
    {
        if (VersionEmpty is null || VersionEmptyText is null) return;
        if (count > 0 || _manifestLoading)
        {
            VersionEmpty.IsVisible = false;
            return;
        }
        var keyword = SearchBox?.Text?.Trim() ?? "";
        var type = (TypeBox?.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";
        VersionEmptyText.Text = _manifest.Count == 0
            ? "版本清单为空"
            : (keyword.Length > 0 || type != "all" ? "没有匹配的版本" : "版本清单为空");
        VersionEmpty.IsVisible = true;
    }

    private void Version_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        _selected = VersionList.SelectedItem as RemoteVersion;
        if (_selected is null)
        {
            SelectedTitle.Text = "未选择版本";
            SelectedSub.Text = "—";
            InstallButton.IsEnabled = false;
            return;
        }

        SelectedTitle.Text = $"Minecraft {_selected.Id}";
        SelectedSub.Text = $"{_selected.DisplayType}，{_selected.ReleaseDateText}" +
                           (_selected.Installed ? "，已安装" : "");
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
                StatusText.Text = p.Stage + (string.IsNullOrEmpty(p.Detail) ? "" : "：" + p.Detail);
            });
        });

        try
        {
            var loader = LoaderBox.SelectedIndex;
            if (loader is 1 or 4 or 8 or 9)
            {
                var names = new[] { "", "OptiFine", "", "", "Cleanroom", "", "", "", "LabyMod", "LiteLoader" };
                RefreshLoaderAvailability();
                throw new InvalidOperationException($"{names[loader]} 暂不支持自动安装。请手动安装，装好后会出现在版本列表。");
            }

            if (loader > 0)
            {
                StatusText.Text = "安装原版…";
                await app.Downloads.EnsureVanillaAsync(remote.Id, app.MinecraftDir, progress, _cts.Token);

                string installed;
                switch (loader)
                {
                    case 5:
                        StatusText.Text = "安装 Fabric…";
                        installed = await app.Downloads.InstallFabricAsync(remote.Id, null, app.MinecraftDir, progress, _cts.Token);
                        break;
                    case 6:
                        StatusText.Text = "安装 Legacy Fabric…";
                        installed = await app.Downloads.InstallLegacyFabricAsync(remote.Id, null, app.MinecraftDir, progress, _cts.Token);
                        break;
                    case 2:
                    {
                        StatusText.Text = "获取 Forge 版本…";
                        var forge = await app.Forge.GetVersionsAsync(remote.Id, _cts.Token);
                        var pick = forge.FirstOrDefault(v => v.Recommended) ?? forge.FirstOrDefault();
                        if (pick is null) throw new InvalidOperationException("该版本没有可用的 Forge");
                        await app.EnsureJavaAsync();
                        var java = app.Java.All.OrderByDescending(j => j.Major).FirstOrDefault();
                        if (java is null) throw new InvalidOperationException("未找到可用的 Java，请先安装");
                        installed = await app.Forge.InstallAsync(remote.Id, pick.ForgeVersion, app.MinecraftDir, java.Path, progress, _cts.Token);
                        break;
                    }
                    case 3:
                    {
                        StatusText.Text = "获取 NeoForge 版本…";
                        var neo = await app.Forge.GetNeoForgeVersionsAsync(remote.Id, _cts.Token);
                        var pick = neo.FirstOrDefault(v => v.Latest) ?? neo.FirstOrDefault();
                        if (pick is null) throw new InvalidOperationException("该版本没有可用的 NeoForge");
                        await app.EnsureJavaAsync();
                        var java = app.Java.All.OrderByDescending(j => j.Major).FirstOrDefault();
                        if (java is null) throw new InvalidOperationException("未找到可用的 Java，请先安装");
                        installed = await app.Forge.InstallNeoForgeAsync(remote.Id, pick.ForgeVersion, app.MinecraftDir, java.Path, progress, _cts.Token);
                        break;
                    }
                    case 7:
                    {
                        StatusText.Text = "获取 Quilt 版本…";
                        var quilt = await app.Quilt.GetVersionsAsync(remote.Id, _cts.Token);
                        var pick = quilt.FirstOrDefault(v => v.Latest) ?? quilt.FirstOrDefault();
                        if (pick is null) throw new InvalidOperationException("该版本没有可用的 Quilt");
                        await app.EnsureJavaAsync();
                        var java = app.Java.All.OrderByDescending(j => j.Major).FirstOrDefault();
                        if (java is null) throw new InvalidOperationException("未找到可用的 Java，请先安装");
                        installed = await app.Quilt.InstallAsync(remote.Id, pick.ForgeVersion, app.MinecraftDir, java.Path, progress, _cts.Token);
                        break;
                    }
                    default:
                        throw new InvalidOperationException("不支持的加载器");
                }

                task.Done();
                app.Versions.Refresh();
                StatusText.Text = $"已安装：{installed}";
            }
            else
            {
                await app.Downloads.InstallVanillaAsync(remote, app.MinecraftDir, progress, _cts.Token);
                task.Done();
                app.Versions.Refresh();
                StatusText.Text = $"已安装：Minecraft {remote.Id}";
            }

            remote.Installed = true;
            ApplyFilter();
        }
        catch (OperationCanceledException)
        {
            task.Cancelled();
            StatusText.Text = "已取消";
        }
        catch (Exception ex)
        {
            task.Cancel();
            StatusText.Text = "安装失败：" + ex.Message;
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
            // 一次把全部文件拿回来，本地再挑「哪个实例能用」和对应文件；
            // 否则实例是原版、或本体没跟上目标版本时，只剩一部分文件可选。
            List<ResourceFileInfo> all;
            if (project.Source == ResourceSource.CurseForge)
                all = await app.CurseForge.GetFilesAsync(project, null, null, CancellationToken.None);
            else
                all = await app.Modrinth.GetFilesAsync(project, null, null, CancellationToken.None);

            if (CommunityList.SelectedItem is not CommunityEntry current || current.Project.Id != project.Id) return;
            _communityAllFiles = all;
            if (project.Type == ResourceType.Mod) AutoPickTarget(all);
            ApplyTargetFilter(project);
        }
        catch (Exception ex)
        {
            Log.Warn("拉取可选版本失败：" + ex.Message);
            if (CommunityList.SelectedItem is CommunityEntry still && still.Project.Id == project.Id)
            {
                FileVersionSkeleton.IsVisible = false;
                CommunityVersionBox.IsVisible = false;
                CommunityStatus.Text = "文件加载失败：" + ex.Message;
            }
        }
    }

    /// <summary>这个文件能不能装进这个实例：加载器对得上，MC 版本也对得上。</summary>
    private static bool FileMatchesTarget(ResourceFileInfo file, VersionInfo target)
    {
        var tag = LoaderTag(target.Loader);
        if (tag is null) return false;
        var loaders = file.Loaders.Select(x => (x ?? "").Trim().ToLowerInvariant()).Where(x => x.Length > 0).ToList();
        var loaderOk = loaders.Contains(tag) || (tag == "quilt" && loaders.Contains("fabric"));
        if (!loaderOk) return false;
        return file.GameVersions.Any(v => string.Equals(v, target.MinecraftVersion, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>按这个项目实际提供的加载器/版本，自动挑一个最合适的已装实例（能精确匹配文件就优先）。</summary>
    private void AutoPickTarget(List<ResourceFileInfo> all)
    {
        if (TargetBox.ItemsSource is not IEnumerable<TargetOption> raw) return;
        var options = raw.ToList();
        if (options.Count == 0 || all.Count == 0) return;

        var fileLoaders = all.SelectMany(f => f.Loaders)
            .Select(x => (x ?? "").Trim().ToLowerInvariant())
            .Where(x => x.Length > 0)
            .ToHashSet();

        bool LoaderHit(VersionInfo v)
        {
            var tag = LoaderTag(v.Loader);
            return tag is not null &&
                   (fileLoaders.Contains(tag) || (tag == "quilt" && fileLoaders.Contains("fabric")));
        }

        int Score(VersionInfo v)
        {
            if (all.Any(f => FileMatchesTarget(f, v))) return 10;
            var score = LoaderHit(v) ? 4 : 0;
            if (all.Any(f => f.GameVersions.Any(g => string.Equals(g, v.MinecraftVersion, StringComparison.OrdinalIgnoreCase))))
                score += 2;
            return score;
        }

        var currentId = SelectedTarget?.Id;
        TargetOption? best = null;
        var bestScore = -1;
        foreach (var option in options)
        {
            var score = Score(option.Version);
            if (score > bestScore ||
                (score == bestScore && string.Equals(option.Version.Id, currentId, StringComparison.OrdinalIgnoreCase)))
            {
                best = option;
                bestScore = score;
            }
        }

        if (best is null || bestScore <= 0) return;
        if (string.Equals(best.Version.Id, currentId, StringComparison.OrdinalIgnoreCase)) return;
        _suppressTargetReload = true;
        TargetBox.SelectedItem = best;
        _suppressTargetReload = false;
    }

    /// <summary>按当前实例筛出可选文件；筛不到就退回全部版本并说清楚。</summary>
    private void ApplyTargetFilter(ResourceProject project)
    {
        if (CommunityList.SelectedItem is not CommunityEntry current || current.Project.Id != project.Id) return;
        var all = _communityAllFiles;
        var target = SelectedTarget;
        var files = all;
        var relaxed = false;
        var loaderMissing = false;

        if (project.Type == ResourceType.Mod && target is not null && all.Count > 0)
        {
            var matched = all.Where(f => FileMatchesTarget(f, target)).ToList();
            if (matched.Count > 0) files = matched;
            else
            {
                relaxed = true;
                var tag = LoaderTag(target.Loader);
                loaderMissing = tag is not null && !all.SelectMany(f => f.Loaders)
                    .Any(x => string.Equals(x, tag, StringComparison.OrdinalIgnoreCase));
            }
        }
        else if (project.Type is ResourceType.ResourcePack or ResourceType.Shader && target is not null && all.Count > 0)
        {
            // 资源包和光影不看加载器，但 MC 版本还是对一下；对不上再退回全部版本。
            var matched = all.Where(f => f.GameVersions.Any(v => string.Equals(v, target.MinecraftVersion, StringComparison.OrdinalIgnoreCase))).ToList();
            if (matched.Count > 0) files = matched;
            else relaxed = true;
        }

        _communityFiles = files;
        CommunityVersionBox.ItemsSource = files.Select(f => f.DisplayFor(target?.MinecraftVersion)).ToList();
        CommunityVersionBox.SelectedIndex = files.Count > 0 ? 0 : -1;
        CommunityVersionBox.IsVisible = files.Count > 0;
        FileVersionSkeleton.IsVisible = false;
        _ = LoadDependenciesAsync(project, files.Count > 0 ? files[0] : null);

        var status = "";
        if (files.Count == 0) status = "没有可下载的文件";
        else if (project.Type == ResourceType.Mod && target is null)
            status = "需要带加载器的实例，请先在版本页创建。";
        else if (target is null && project.Type != ResourceType.Modpack)
            status = "暂无可用实例，请先在版本页创建。";
        else if (relaxed && loaderMissing && target is not null && target.Loader == LoaderKind.Vanilla)
            status = "原版实例不能装 Mod。以下列出全部版本。";
        else if (relaxed && loaderMissing && target is not null)
            status = $"没有 {target.LoaderName} 版本。以下列出全部版本，请自行确认适配。";
        else if (relaxed)
            status = project.Type == ResourceType.Mod
                ? $"未适配 MC {target?.MinecraftVersion} 的 {target?.LoaderName} 版本。以下列出全部版本，请自行确认适配。"
                : $"未标注适配 MC {target?.MinecraftVersion}。以下列出全部版本，请自行确认适配。";
        else if (target is not null && project.Type == ResourceType.Mod)
            status = "自动匹配 Mod 加载器版本。";
        else if (project.Type == ResourceType.Modpack)
            status = "整合包会新建实例。";
        else if (target is not null)
            status = "选择版本后安装。";
        CommunityStatus.Text = status;

        CommunityInstallButton.IsEnabled = !_busy && files.Count > 0 &&
            (project.Type == ResourceType.Modpack || target is not null);

        // 自动选实例时 ComboBox 可能把详情滚到中间，这里拉回顶部；不然标题会被滚出去。
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (DetailScroll is not null && string.Equals(_detailProjectId, project.Id, StringComparison.Ordinal))
                    DetailScroll.Offset = default;
            }
            catch { }
        }, DispatcherPriority.Background);
    }
    private void ResetDependencies()
    {
        _depVersion++;
        try { _depCts?.Cancel(); } catch { }
        _depCts = null;
        _depKey = "";
        _depEntries.Clear();
        _depOverrides.Clear();
        _depExpanded.Clear();
        _depFileKey = "";
        _depTargetId = "";
        if (DependencyPanel is null) return;
        DependencyPanel.IsVisible = false;
        RequiredDepList.ItemsSource = null;
        OptionalDepList.ItemsSource = null;
        IncompatibleDepList.ItemsSource = null;
        RequiredDepBlock.IsVisible = false;
        OptionalDepBlock.IsVisible = false;
        IncompatibleDepBlock.IsVisible = false;
    }

    private void CommunityVersion_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        if (CommunityList.SelectedItem is not CommunityEntry entry) return;
        var idx = CommunityVersionBox.SelectedIndex;
        if (idx >= 0 && idx < _communityFiles.Count)
            _ = LoadDependenciesAsync(entry.Project, _communityFiles[idx]);
    }

    /// <summary>按当前文件 + 目标实例解析前置；会递归展开必要前置，可选/不兼容/内置也列出来。</summary>
    private async Task LoadDependenciesAsync(ResourceProject project, ResourceFileInfo? file, bool keepVisible = false)
    {
        if (project.Type != ResourceType.Mod || file is null)
        {
            ResetDependencies();
            return;
        }
        var target = SelectedTarget;
        var targetId = target?.Id ?? "";
        var fileKey = project.Id + "|" + file.Id;
        if (!string.Equals(fileKey, _depFileKey, StringComparison.Ordinal) ||
            !string.Equals(targetId, _depTargetId, StringComparison.Ordinal))
        {
            // 换了本体版本或目标实例，之前手动挑的前置版本不再作数
            _depOverrides.Clear();
            _depExpanded.Clear();
            _depFileKey = fileKey;
            _depTargetId = targetId;
        }
        var key = $"{project.Id}|{file.Id}|{targetId}";
        if (key == _depKey) return;
        _depKey = key;
        _depVersion++;
        var version = _depVersion;
        try { _depCts?.Cancel(); } catch { }
        var cts = new CancellationTokenSource();
        _depCts = cts;
        if (!keepVisible && DependencyPanel is not null) DependencyPanel.IsVisible = false;

        try
        {
            var app = LauncherApp.I;
            var deps = project.Source == ResourceSource.CurseForge
                ? await app.CurseForge.ResolveDependenciesAsync(project, file, target, cts.Token, _depOverrides)
                : await app.Modrinth.ResolveDependenciesAsync(project, file, target, cts.Token, _depOverrides);
            if (version != _depVersion || cts.IsCancellationRequested) return;
            var entries = deps.Select(d => BuildDependencyEntry(d, target)).ToList();
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (version != _depVersion) return;
                ApplyDependencyEntries(entries);
            });
            foreach (var entry in entries)
            {
                if (!string.IsNullOrWhiteSpace(entry.Dep.Project.IconUrl))
                    _ = LoadDependencyIconAsync(entry, version, cts.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _depKey = "";
            Log.Warn("解析前置失败：" + ex.Message);
        }
    }

    private DependencyEntry BuildDependencyEntry(ResolvedDependency dep, VersionInfo? target)
    {
        var parts = new List<string>();
        if (dep.File is not null)
            parts.Add(dep.File.DisplayFor(target?.MinecraftVersion));
        parts.Add("来自 " + (dep.Source == ResourceSource.CurseForge ? "CurseForge" : "Modrinth"));
        if (dep.Transitive && !string.IsNullOrWhiteSpace(dep.RequiredBy))
            parts.Add("为「" + dep.RequiredBy + "」的前置");
        var detail = string.Join("，", parts);

        var state = dep.Kind switch
        {
            "incompatible" => "不可同时安装",
            "embedded" => "已内置",
            "tool" => "工具前置",
            "optional" => "可选",
            _ => target is null ? "选择实例后确定"
                : !dep.FitsTarget ? "未找到适配版本"
                : dep.File is null ? "未找到"
                : IsDependencyInstalled(target, dep.File) ? "已安装"
                : "随主文件安装"
        };
        return new DependencyEntry(dep, detail, state, target, _depExpanded.Contains(dep.ProjectId));
    }

    private static bool IsDependencyInstalled(VersionInfo target, ResourceFileInfo file)
    {
        try
        {
            var instance = LauncherApp.I.Versions.GetInstance(target.Id);
            var gameDir = LauncherApp.I.Versions.GetGameDir(target.Id, instance, LauncherApp.I.Settings.VersionIsolation);
            return File.Exists(Path.Combine(gameDir, "mods", Path.GetFileName(file.FileName)));
        }
        catch { return false; }
    }

    private void ApplyDependencyEntries(List<DependencyEntry> entries)
    {
        _depEntries = entries;
        var required = entries.Where(e => e.Dep.Kind == "required").ToList();
        var optional = entries.Where(e => e.Dep.Kind is "optional" or "embedded" or "tool").ToList();
        var incompatible = entries.Where(e => e.Dep.Kind == "incompatible").ToList();
        RequiredDepList.ItemsSource = required;
        OptionalDepList.ItemsSource = optional;
        IncompatibleDepList.ItemsSource = incompatible;
        RequiredDepBlock.IsVisible = required.Count > 0;
        OptionalDepBlock.IsVisible = optional.Count > 0;
        IncompatibleDepBlock.IsVisible = incompatible.Count > 0;
        DependencyPanel.IsVisible = entries.Count > 0;
    }

    private void DependencyToggle_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: DependencyEntry entry }) return;
        entry.IsExpanded = !entry.IsExpanded;
        if (entry.IsExpanded) _depExpanded.Add(entry.Dep.ProjectId);
        else _depExpanded.Remove(entry.Dep.ProjectId);
    }

    private async void DependencyVersion_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: DependencyCandidate candidate }) return;
        var owner = candidate.Owner;
        var pid = owner.Dep.ProjectId;
        if (string.IsNullOrEmpty(pid)) return;
        _depOverrides[pid] = candidate.File.Id;
        _depExpanded.Add(pid);
        if (CommunityList.SelectedItem is not CommunityEntry entry) return;
        var idx = CommunityVersionBox.SelectedIndex;
        if (idx < 0 || idx >= _communityFiles.Count) return;
        _depKey = "";
        await LoadDependenciesAsync(entry.Project, _communityFiles[idx], keepVisible: true);
    }
    private async Task LoadDependencyIconAsync(DependencyEntry entry, int version, CancellationToken ct)
    {
        try
        {
            var bytes = await HttpService.GetBytesAsync(entry.Dep.Project.IconUrl, ct);
            if (bytes.Length == 0 || version != _depVersion) return;
            var bitmap = DecodeIcon(bytes);
            if (bitmap is null) return;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (version == _depVersion) entry.Icon = bitmap;
            });
        }
        catch { }
    }
    private void CommunityOpenWebsite_Click(object? sender, RoutedEventArgs e)
    {
        if (CommunityList.SelectedItem is not CommunityEntry entry) return;
        if (string.IsNullOrWhiteSpace(entry.Project.WebsiteUrl))
        {
            CommunityStatus.Text = "此项目没有主页地址";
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
        CommunityStatus.Text = "正在打开 MC 百科…";
        try
        {
            var url = await McmodService.GetDetailOrSearchAsync(title);
            Shell.OpenUrl(url);
            CommunityStatus.Text = "已在浏览器打开";
        }
        catch (Exception ex)
        {
            CommunityStatus.Text = "MC 百科未找到：" + ex.Message;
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
            StatusText.Text = names[index] + " 暂不支持自动安装，请手动安装。";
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
        _targetOptionsAll = LauncherApp.I.Versions.Versions.Select(v => new TargetOption(v)).ToList();
        var entry = CommunityList.SelectedItem as CommunityEntry;
        ApplyTargetOptions(entry?.Project.Type);
    }

    /// <summary>按当前资源类型刷新「装到哪个实例」：装 Mod 时原版实例没意义，直接不列；资源包/光影仍可选原版。</summary>
    private void ApplyTargetOptions(ResourceType? type)
    {
        var options = type == ResourceType.Mod
            ? _targetOptionsAll.Where(o => o.Version.Loader != LoaderKind.Vanilla).ToList()
            : _targetOptionsAll.ToList();
        var previous = SelectedTarget?.Id ?? LauncherApp.I.Settings.LastVersion;
        _suppressTargetReload = true;
        TargetBox.ItemsSource = options;
        TargetBox.SelectedItem = options.FirstOrDefault(o => string.Equals(o.Version.Id, previous, StringComparison.OrdinalIgnoreCase))
                                 ?? options.FirstOrDefault();
        TargetBox.IsVisible = options.Count > 0;
        TargetEmpty.IsVisible = options.Count == 0;
        _suppressTargetReload = false;
    }

    private async void Target_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressTargetReload || !_ready) return;
        if (CommunityList.SelectedItem is not CommunityEntry entry || _communityAllFiles.Count == 0) return;
        ApplyTargetFilter(entry.Project);
        await Task.CompletedTask;
    }

    private async void CommunitySearch_Click(object? sender, RoutedEventArgs e) => await CommunitySearchAsync();

    private void CommunityType_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        _ = CommunitySearchAsync();
    }

    private void LoadMore_Click(object? sender, RoutedEventArgs e) => _ = CommunitySearchAsync(append: true);

    /// <summary>新搜索回到列表顶部，别因为选中第一项把首行滚出卡片。</summary>
    private void ResetCommunityScroll()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var viewer = CommunityList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            if (viewer is not null) viewer.Offset = new global::Avalonia.Vector(0, 0);
        }, DispatcherPriority.Background);
    }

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

        return MergeProjects(mr, cf, query);
    }

    // 搜索词拆词用的分隔符：空白 + 常见的冒号/逗号/顿号/斜杠/竖线/间隔号/连字符。
    private static readonly char[] QueryTokenSeparators =
        { ' ', '\t', '\r', '\n', '\u3000', ':', '：', ',', '，', '、', '/', '|', '·', '-' };

    /// <summary>把搜索词按空白和标点拆成小写词（至少 2 个字；中文整段也算一个词）。</summary>
    private static List<string> TokenizeQuery(string query)
    {
        var tokens = new List<string>();
        foreach (var part in (query ?? "").Trim().ToLowerInvariant()
                     .Split(QueryTokenSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Length >= 2 && !tokens.Contains(part, StringComparer.Ordinal)) tokens.Add(part);
        }
        return tokens;
    }

    /// <summary>单条结果和搜索词的相关度：标题命中 3 分，slug 命中 2 分，摘要只是在边角蹭到 1 分，没沾边 0 分。</summary>
    private static int RelevanceScore(ResourceProject project, string query, IReadOnlyList<string> tokens)
    {
        var full = (query ?? "").Trim().ToLowerInvariant();
        if (full.Length == 0) return 0;

        static bool Hit(string? text, string fullQuery, IReadOnlyList<string> parts)
        {
            if (string.IsNullOrEmpty(text)) return false;
            var fullIsChinese = fullQuery.Any(c => c >= '\u4e00' && c <= '\u9fff');
            if (fullIsChinese ? text.Contains(fullQuery, StringComparison.Ordinal) : ContainsToken(text, fullQuery))
                return true;
            return parts.Any(token => ContainsToken(text, token));
        }

        // 英文词按整词匹配：World2Create 不该算命中 Create（否则搜「机械动力」会混进「别创建新世界！」）；
        // 中文没有词边界，直接按子串。
        static bool ContainsToken(string text, string token)
        {
            if (token.Length == 0) return false;
            if (token.Any(c => c >= '\u4e00' && c <= '\u9fff')) return text.Contains(token, StringComparison.Ordinal);
            var index = 0;
            while ((index = text.IndexOf(token, index, StringComparison.Ordinal)) >= 0)
            {
                var leftOk = index == 0 || !char.IsLetterOrDigit(text[index - 1]);
                var right = index + token.Length;
                var rightOk = right >= text.Length || !char.IsLetterOrDigit(text[right]);
                if (leftOk && rightOk) return true;
                index += token.Length;
            }
            return false;
        }

        if (Hit(project.Title?.ToLowerInvariant(), full, tokens)) return 3;
        if (Hit(project.Slug?.ToLowerInvariant(), full, tokens)) return 2;
        if (Hit(project.Summary?.ToLowerInvariant(), full, tokens)) return 1;
        return 0;
    }

    /// <summary>
    /// 合并 Modrinth 和 CurseForge：先按标题去重（同一个项目保留下载量高的那条），再按相关度排。
    /// 只按下载量排的话，搜 "Create" 时 Xaero's Minimap 这种大热项目光凭摘要里的 "create waypoints" 就能冲到第一；
    /// 所以改成「标题/slug 命中 > 摘要命中 > 不沾边」：有标题/slug 命中时就只留这些，
    /// 一条标题/slug 都没命中才退而看摘要，全都不沾边（纯语义/标签类查询）就保留全部、按下载量排。
    /// 分页（再多拉点）每一页都走同一套逻辑。
    /// </summary>
    private static List<ResourceProject> MergeProjects(IEnumerable<ResourceProject> modrinth, IEnumerable<ResourceProject> curseforge, string query)
    {
        static string Key(ResourceProject p)
        {
            var chars = p.Title.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray();
            return new string(chars);
        }

        // 先照旧去重：标题 key 一样就算同一个项目，留下 Downloads 更高的那条。
        var groups = new Dictionary<string, List<ResourceProject>>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in modrinth.Concat(curseforge))
        {
            var key = Key(project);
            if (key.Length == 0) key = project.Id;
            if (!groups.TryGetValue(key, out var group)) groups[key] = group = new List<ResourceProject>();
            group.Add(project);
        }

        var tokens = TokenizeQuery(query);
        var scored = groups.Values
            .Select(group => (
                Project: group.OrderByDescending(p => p.Downloads).First(),
                // group 里取最高分：两个源只要有任意一条的标题/slug 命中，这一组就算命中。
                Score: group.Max(p => RelevanceScore(p, query, tokens))))
            .ToList();

        // 有标题/slug 命中时，只留标题/slug 命中的（摘要蹭词的也收掉）；只有摘要命中时收掉 0 分；全 0 就都留着。
        var topScore = scored.Count == 0 ? 0 : scored.Max(x => x.Score);
        var minKeep = topScore >= 2 ? 2 : topScore >= 1 ? 1 : 0;

        return scored
            .Where(x => x.Score >= minKeep)
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Project.Downloads)
            .Select(x => x.Project)
            .ToList();
    }

    private async Task CommunitySearchAsync(bool append = false)
    {
        // 正在搜的时候又切了类型/点了搜索：记下来，等这次收尾后补搜，别把新请求丢掉。
        if (_communityLoading)
        {
            _communitySearchPending = true;
            return;
        }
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
            // 搜索不按当前实例的 MC 版本/加载器过滤：否则目标实例是个新快照时，本体没跟上就只剩附属 Mod 了。
            // 版本/加载器只在右边拉文件列表时再筛（没筛到会退回全部版本）。
            string? mcVersion = null;
            string? loaderTag = null;

            // 新搜索：保留旧结果与旧详情直到新结果落地，列表区先显示骨架，避免清空后长时间空白。
            if (!append)
            {
                _detailProjectId = null;
                _communityExhausted = false;
                _communityQuery = "";
                ResetMcmod(); // 新搜索先把上一轮的百科建议藏掉，并作废还在路上的旧请求
                CommunitySkeleton.IsVisible = true;
                CommunityList.IsVisible = false;
                CommunityEmpty.IsVisible = false;
                CommunityCountText.Text = "";
                CommunityHint.Text = "";
                CommunityStatus.Text = "正在搜索…";
            }

            List<ResourceProject> results;
            if (append)
            {
                results = await SearchMergedPageAsync(_communityQuery, resourceType, mcVersion, loaderTag, reset: false);
            }
            else
            {
                // 中文候选词：每个候选都同时搜两个源，谁先出结果用谁
                var candidates = await ChineseSearch.ResolveCandidatesAsync(rawQuery);
                if (candidates.Count == 0) candidates.Add(rawQuery);

                // MC百科中文资料：单独起请求，不参与主搜索的等待链，也不拖慢 Modrinth / CurseForge
                var mcmodQuery = PickMcmodQuery(rawQuery, candidates);
                if (mcmodQuery.Length > 0) StartMcmodSearch(mcmodQuery, type);

                results = new List<ResourceProject>();
                var tried = 0;
                foreach (var candidate in candidates.Take(5))
                {
                    tried++;
                    CommunityStatus.Text = tried == 1 ? "正在搜索…" : $"没有结果，尝试「{candidate}」…";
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
            if (!append) _community.Clear();
            foreach (var entry in entries) _community.Add(entry);

            var sources = new List<string>();
            if (_sawModrinth) sources.Add("Modrinth");
            if (_sawCurseForge) sources.Add("CurseForge");
            var sourceText = sources.Count == 0 ? "" : "来自 " + string.Join("、", sources);

            CommunityCountText.Text = $"{_community.Count} 个";
            CommunityHint.Text = _community.Count == 0 ? "" : sourceText;
            CommunitySkeleton.IsVisible = false;
            CommunityList.IsVisible = true;
            CommunityEmpty.IsVisible = _community.Count == 0;
            if (_community.Count == 0) CommunityEmptyText.Text = "未找到结果，可试试英文名";
            LoadMoreButton.IsVisible = false;

            if (!append)
            {
                if (_community.Count == 0)
                {
                    CommunityStatus.Text = "";
                    CommunityList.SelectedIndex = -1;
                    ClearCommunityDetail();
                }
                else
                {
                    CommunityList.SelectedIndex = 0;
                    ResetCommunityScroll();
                    // 新结果里第一条可能仍是“下标 0”，SelectionChanged 不一定再触发；这里显式刷一次详情。
                    if (CommunityList.SelectedItem is CommunityEntry first)
                    {
                        if (!string.Equals(_detailProjectId, first.Project.Id, StringComparison.Ordinal))
                            ShowCommunityDetail(first);
                        else if (_communityAllFiles.Count > 0)
                            ApplyTargetFilter(first.Project);
                        else
                            CommunityStatus.Text = "正在加载文件…";
                    }
                }
            }

            foreach (var entry in entries) _ = LoadIconAsync(entry);
            _ = FillChineseTitlesAsync(entries);
        }
        catch (Exception ex)
        {
            CommunitySkeleton.IsVisible = false;
            CommunityList.IsVisible = true;
            if (_community.Count == 0)
            {
                CommunityEmpty.IsVisible = true;
                CommunityEmptyText.Text = "搜索失败，可重试";
            }
            CommunityStatus.Text = "搜索失败：" + ex.Message;
            Log.Error(ex, "社区资源搜索失败");
        }
        finally
        {
            _communityLoading = false;
            // 「搜这个词」是在主搜索还没收尾时点的：等这边一结束就补搜，别被上面的防重入挡掉
            if (_pendingCommunityQuery is not null)
            {
                _pendingCommunityQuery = null;
                _communitySearchPending = false;
                _ = CommunitySearchAsync();
            }
            else if (_communitySearchPending)
            {
                _communitySearchPending = false;
                _ = CommunitySearchAsync();
            }
        }
    }

    /// <summary>清掉当前百科建议、隐藏区块，并作废还在路上的请求（generation + CTS 双保险）。</summary>
    private void ResetMcmod()
    {
        _mcmodVersion++;
        try { _mcmodCts?.Cancel(); } catch { }
        _mcmodCts = null;
        _mcmodResults = new();
        if (McmodPanel is null) return;
        McmodPanel.IsVisible = false;
        McmodList.ItemsSource = null;
        McmodList.IsVisible = true;
        McmodToggleButton.Content = "收起";
        McmodToggleButton.IsVisible = false;
        McmodHintText.Text = "—";
    }

    /// <summary>
    /// MC百科中文资料：独立异步请求，只更新自己的建议区；失败 / 空结果 / 过期结果一律静默隐藏，
    /// 不等待、不阻塞 Modrinth + CurseForge 主搜索。
    /// </summary>
    private void StartMcmodSearch(string query, string kind)
    {
        ResetMcmod();
        query = string.Join(" ", (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (query.Length > 40) query = query[..40].Trim();
        if (query.Length == 0) return;

        var version = _mcmodVersion;
        var cts = new CancellationTokenSource();
        _mcmodCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                var results = await McmodService.SearchAsync(query, kind, cts.Token);
                if (cts.IsCancellationRequested || version != _mcmodVersion) return;
                var top = (results ?? Array.Empty<McmodResult>())
                    .Where(r => r is not null && (!string.IsNullOrWhiteSpace(r.Title) || !string.IsNullOrWhiteSpace(r.Url)))
                    .Take(3)
                    .ToList();
                if (top.Count == 0) return;

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (cts.IsCancellationRequested || version != _mcmodVersion) return;
                    _mcmodResults = top.Select(r => new McmodEntry(r)).ToList();
                    McmodList.ItemsSource = _mcmodResults;
                    McmodList.IsVisible = true;
                    McmodHintText.Text = $"{top.Count} 条";
                    McmodToggleButton.Content = "收起";
                    McmodToggleButton.IsVisible = true;
                    McmodToggleButton.SetValue(ToolTip.TipProperty, "收起结果");
                    McmodPanel.IsVisible = true;
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Warn("MC 百科搜索失败：" + ex.Message); }
        });
    }

    /// <summary>MC百科是中文站：输入里带中文就直接用原词，纯英文才用候选词里的第一个。</summary>
    private static string PickMcmodQuery(string rawQuery, IReadOnlyList<string> candidates)
    {
        var raw = (rawQuery ?? "").Trim();
        if (raw.Length == 0) return "";
        if (raw.Any(c => c >= '\u4e00' && c <= '\u9fff')) return raw;
        var first = candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c));
        return string.IsNullOrWhiteSpace(first) ? raw : first.Trim();
    }

    private void McmodToggle_Click(object? sender, RoutedEventArgs e)
    {
        // 建议区做成覆盖层，展开/收起不改变结果列表高度；条上的按钮始终可再打开。
        var expanded = McmodPanel.IsVisible;
        McmodPanel.IsVisible = !expanded;
        McmodToggleButton.Content = expanded ? "展开" : "收起";
        McmodToggleButton.SetValue(ToolTip.TipProperty, expanded ? "展开结果" : "收起结果");
    }
    private void McmodOpen_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: McmodEntry entry }) return;
        if (!_mcmodResults.Contains(entry) || string.IsNullOrWhiteSpace(entry.Url)) return;
        Shell.OpenUrl(entry.Url);
    }

    private async void McmodUse_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: McmodEntry entry }) return;
        if (!_mcmodResults.Contains(entry)) return;
        var title = (entry.Title ?? "").Trim();
        if (title.Length == 0) return;

        CommunitySearchBox.Text = title;
        // 立刻收起旧建议（新搜索先隐藏旧内容）；真正发请求时还会再 reset 一次
        ResetMcmod();
        // 主搜索还在跑时先记下，等它收尾再搜，避免被 _communityLoading 直接挡掉
        if (_communityLoading)
        {
            _pendingCommunityQuery = title;
            return;
        }
        await CommunitySearchAsync();
    }

    private sealed class DependencyCandidate
    {
        public DependencyEntry Owner { get; init; } = null!;
        public ResourceFileInfo File { get; init; } = null!;
        public string Display { get; init; } = "";
        public string Mark { get; init; } = "";
    }

    private sealed class DependencyEntry : INotifyPropertyChanged
    {
        private bool _expanded;

        public DependencyEntry(ResolvedDependency dep, string detail, string state, VersionInfo? target, bool expanded)
        {
            Dep = dep;
            Detail = detail;
            State = state;
            _expanded = expanded;
            var chosenId = dep.File?.Id;
            Candidates = dep.Kind == "required"
                ? dep.Candidates.Select(f => new DependencyCandidate
                {
                    Owner = this,
                    File = f,
                    Display = f.DisplayFor(target?.MinecraftVersion),
                    Mark = string.Equals(f.Id, chosenId, StringComparison.OrdinalIgnoreCase) ? "正在用" : ""
                }).ToList()
                : new();
        }

        public ResolvedDependency Dep { get; }
        public string Title => Dep.Project.DisplayTitle;
        public string Detail { get; }
        public string State { get; }
        public List<DependencyCandidate> Candidates { get; }
        public bool CanChoose => Dep.Kind == "required" && Candidates.Count > 1;
        public string ToggleText => _expanded ? "收起" : "换版本";

        public bool IsExpanded
        {
            get => _expanded;
            set
            {
                if (_expanded == value) return;
                _expanded = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ToggleText)));
            }
        }

        private Bitmap? _icon;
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
    private sealed class TargetOption
    {
        public TargetOption(VersionInfo version) => Version = version;
        public VersionInfo Version { get; }
        public string Display => Version.Loader == LoaderKind.Vanilla
            ? $"{Version.DisplayName}（原版）"
            : $"{Version.DisplayName}（{Version.LoaderName}，{Version.MinecraftVersion}）";
        public override string ToString() => Display;
    }

    private VersionInfo? SelectedTarget => (TargetBox.SelectedItem as TargetOption)?.Version;
    /// <summary>百科建议条目：包一层，空字段在界面上直接收起来，保持紧凑。</summary>
    private sealed class McmodEntry
    {
        public McmodEntry(McmodResult result)
        {
            Title = (result.Title ?? "").Trim();
            Url = (result.Url ?? "").Trim();
            Meta = (result.Meta ?? "").Trim();
            Summary = (result.Summary ?? "").Trim();
        }

        public string Title { get; }
        public string Url { get; }
        public string Meta { get; }
        public string Summary { get; }
        public bool HasMeta => Meta.Length > 0;
        public bool HasSummary => Summary.Length > 0;
        public bool HasDetail => HasMeta || HasSummary;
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
            ClearCommunityDetail();
            return;
        }

        ShowCommunityDetail(entry);
    }

    /// <summary>清掉右侧旧详情，搜索结果为空时不能继续挂着上一次的项目。</summary>
    private void ClearCommunityDetail()
    {
        _detailProjectId = null;
        CommunityInstallButton.IsEnabled = false;
        DetailTitle.Text = "未选择项目";
        DetailMeta.Text = "—";
        DetailSummary.Text = "";
        DetailIcon.Source = null;
        DetailBranches.Text = "";
        DetailBranches.IsVisible = false;
        CommunityVersionBox.ItemsSource = null;
        CommunityVersionBox.IsVisible = false;
        FileVersionSkeleton.IsVisible = false;
        _communityFiles = new();
        _communityAllFiles = new();
        ResetDependencies();
        TargetPanel.IsVisible = false;
        ApplyTargetOptions(null);
        CommunityStatus.Text = "";
    }

    private void ShowCommunityDetail(CommunityEntry entry)
    {
        var project = entry.Project;
        if (string.Equals(_detailProjectId, project.Id, StringComparison.Ordinal)) return;
        _detailProjectId = project.Id;
        ResetDependencies();
        DetailTitle.Text = project.DisplayTitle;
        DetailMeta.Text = BuildDetailMeta(entry);
        DetailSummary.Text = project.Summary;
        DetailIcon.Source = entry.Icon;
        SetBranches(project.Loaders);
        if (project.Loaders.Count <= 1) _ = LoadBranchesAsync(project);
        TargetPanel.IsVisible = project.Type != ResourceType.Modpack &&
                               (project.Type != ResourceType.Mod || LauncherApp.I.Versions.Versions.Any(v => v.Loader != LoaderKind.Vanilla));
        ApplyTargetOptions(project.Type);
        _communityFiles = new();
        _communityAllFiles = new();
        CommunityVersionBox.ItemsSource = null;
        CommunityVersionBox.IsVisible = false;
        FileVersionSkeleton.IsVisible = true;
        CommunityInstallButton.IsEnabled = false;
        CommunityStatus.Text = "正在加载文件…";
        _ = LoadCommunityFilesAsync(project);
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
                DetailMeta.Text = BuildDetailMeta(selected);
            }
        });
    }

    /// <summary>详情元信息：英文名（有中文名时）、作者、来源与下载量，一行一项。</summary>
    private static string BuildDetailMeta(CommunityEntry entry)
    {
        var project = entry.Project;
        var source = project.Source == ResourceSource.CurseForge ? "CurseForge" : "Modrinth";
        var author = string.IsNullOrWhiteSpace(project.Author) ? "未注明作者" : "作者 " + project.Author.Trim();
        var title = entry.HasChinese ? project.Title + "\n" : "";
        return $"{title}{author}\n{source}，下载 {FormatDownloads(project.Downloads)} 次";
    }

    private void SetBranches(List<string> loaders)
    {
        if (loaders.Count > 1)
        {
            DetailBranches.Text = "支持 " + string.Join("、",
                loaders.Select(ResourceText.LoaderName).Distinct(StringComparer.OrdinalIgnoreCase));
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
        var target = type == ResourceType.Modpack ? null : SelectedTarget;

        if (type != ResourceType.Modpack && target is null)
        {
            CommunityStatus.Text = "请先选择实例";
            return;
        }

        // 直接装列表里当前选中的那个文件，不再按实例重新拉一遍，避免界面和实际装的对不上。
        var displayedFiles = _communityFiles;
        var picked = CommunityVersionBox.SelectedIndex;
        var file = (picked >= 0 && picked < displayedFiles.Count ? displayedFiles[picked] : null)
                   ?? displayedFiles.FirstOrDefault();
        if (file is null)
        {
            CommunityStatus.Text = "没有可安装的文件";
            return;
        }

        if (type == ResourceType.Mod && target is not null && !FileMatchesTarget(file, target))
        {
            var owner = TopLevel.GetTopLevel(this) as Window;
            var confirmed = await Dialogs.MessageDialog.ShowAsync(owner, "版本不匹配",
                $"该文件不适用于当前实例「{target.DisplayName}」（{target.MinecraftVersion}，{target.LoaderName}）。仍要安装？",
                "仍然安装", "取消");
            if (!confirmed) return;
        }

        _busy = true;
        CommunityInstallButton.IsEnabled = false;
        var task = TaskCenter.Begin($"安装 {project.DisplayTitle}");
        var progress = new Progress<DownloadProgress>(p =>
        {
            task.Report(p);
            Dispatcher.UIThread.Post(() => CommunityStatus.Text = p.Stage +
                (string.IsNullOrEmpty(p.Detail) ? "" : "：" + p.Detail));
        });

        try
        {
            CommunityStatus.Text = "正在安装…";
            var isCurseForge = project.Source == ResourceSource.CurseForge;

            var result = type switch
            {
                ResourceType.Modpack => isCurseForge
                    ? await app.CurseForge.InstallModpackAsync(project, file, progress, CancellationToken.None)
                    : await app.Modrinth.InstallModpackAsync(project, file, progress, CancellationToken.None),
                ResourceType.Mod => isCurseForge
                    ? await app.CurseForge.InstallModAsync(project, file, target!, progress, CancellationToken.None, _depOverrides)
                    : await app.Modrinth.InstallModAsync(project, file, target!, progress, CancellationToken.None, _depOverrides),
                _ => isCurseForge
                    ? await app.CurseForge.InstallResourceAsync(project, file, target!, type, progress, CancellationToken.None)
                    : await app.Modrinth.InstallResourceAsync(project, file, target!, type, progress, CancellationToken.None)
            };

            task.Done();
            var warning = result.Warnings.Count > 0
                ? $"；{result.Warnings.Count} 个前置未安装：" + string.Join("、", result.Warnings.Take(2)) + (result.Warnings.Count > 2 ? " 等" : "")
                : "";
            CommunityStatus.Text = $"已安装：{result.Name}" + (result.Files > 0 ? $"（{result.Files} 个文件）" : "") + warning;
            if (type == ResourceType.Modpack)
            {
                app.Versions.Refresh();
                FillTargets();
            }
            else if (type == ResourceType.Mod)
            {
                // 前置状态刷新一下（装好的显示「已装」）
                var entryNow = CommunityList.SelectedItem as CommunityEntry;
                var idx = CommunityVersionBox.SelectedIndex;
                if (entryNow is not null && idx >= 0 && idx < _communityFiles.Count)
                {
                    _depKey = "";
                    _ = LoadDependenciesAsync(entryNow.Project, _communityFiles[idx]);
                }
            }
        }
        catch (Exception ex)
        {
            task.Cancel();
            CommunityStatus.Text = "安装失败：" + ex.Message;
            Log.Error(ex, "社区资源安装失败");
        }
        finally
        {
            _busy = false;
            CommunityInstallButton.IsEnabled = CommunityList.SelectedItem is CommunityEntry && _communityFiles.Count > 0 &&
                ((CommunityList.SelectedItem as CommunityEntry)?.Project.Type == ResourceType.Modpack || SelectedTarget is not null);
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
                Title = "选择整合包",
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
                    (string.IsNullOrEmpty(p.Detail) ? "" : "：" + p.Detail));
            });

            var result = await LocalModpackService.InstallAsync(path, Path.GetFileNameWithoutExtension(path),
                progress, CancellationToken.None);
            task.Done();
            LauncherApp.I.Versions.Refresh();
            FillTargets();
            StatusText.Text = $"已导入整合包：{result.Name}" + (result.Files > 0 ? $"（{result.Files} 个文件）" : "");
            _loadedManifest = false;
            await LoadManifestAsync();
        }
        catch (Exception ex)
        {
            StatusText.Text = "整合包导入失败：" + ex.Message;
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
            StatusText.Text = "已取消：" + item.Title;
        }
    }

    private void ToggleGate_Click(object? sender, RoutedEventArgs e)
    {
        DownloadGate.Toggle();
        StatusText.Text = DownloadGate.IsPaused ? "已暂停全部任务" : "已恢复任务";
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
        StatusText.Text = $"已取消 {count} 个任务";
    }

    private void Clear_Click(object? sender, RoutedEventArgs e)
    {
        var finished = TaskCenter.Tasks.Where(t => !t.IsRunning).ToList();
        foreach (var task in finished) TaskCenter.Tasks.Remove(task);
        StatusText.Text = $"已清除 {finished.Count} 个已完成任务";
        Refresh();
    }
}
