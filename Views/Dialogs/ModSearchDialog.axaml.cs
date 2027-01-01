using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views.Dialogs;

public partial class ModSearchDialog : Window
{
    private readonly VersionInfo _target;
    private readonly ResourceType _type;
    private List<ResourceProject> _results = new();
    private CancellationTokenSource? _cts;
    private int _searchVersion;
    private int _fileVersion;
    private bool _suppressSelection;
    private bool _closed;

    public ModSearchDialog() : this(new VersionInfo(), ResourceType.Mod) { }

    public ModSearchDialog(VersionInfo target, ResourceType type = ResourceType.Mod)
    {
        InitializeComponent();
        UiMotion.AttachDialog(this);
        _target = target;
        _type = type;
        HeaderTitle.Text = TitleFor(type);
        var loader = target.Loader == LoaderKind.Vanilla ? "" : VersionService.LoaderDisplay(target.Loader);
        var where = type == ResourceType.Modpack || string.IsNullOrWhiteSpace(target.Id) ? "" : $"实例「{target.Id}」";
        var mc = string.IsNullOrWhiteSpace(target.MinecraftVersion) ? "" : $"MC {target.MinecraftVersion}";
        TargetText.Text = string.Join("，", new[] { where, mc, loader }
            .Where(x => !string.IsNullOrWhiteSpace(x)));
        WindowDragHelper.Enable(this);
        Closed += (_, _) =>
        {
            _closed = true;
            _cts?.Cancel();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        };
    }

    public static async Task ShowAsync(Window? owner, VersionInfo target, ResourceType type = ResourceType.Mod)
    {
        if (owner is null) return;
        var dialog = new ModSearchDialog(target, type);
        await dialog.ShowDialog(owner);
    }

    private static string TitleFor(ResourceType type) => type switch
    {
        ResourceType.ResourcePack => "安装资源包",
        ResourceType.Shader => "安装光影",
        ResourceType.Modpack => "安装整合包",
        _ => "安装 Mod"
    };

    private static string LoaderName(LoaderKind kind) => kind switch
    {
        LoaderKind.Fabric => "fabric",
        LoaderKind.Forge => "forge",
        LoaderKind.NeoForge => "neoforge",
        LoaderKind.Quilt => "quilt",
        _ => ""
    };

    private async void Search_Click(object? sender, RoutedEventArgs e) => await SearchAsync();

    private async void Search_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) await SearchAsync();
    }

    private async Task SearchAsync()
    {
        var rawQuery = SearchBox.Text?.Trim() ?? "";
        if (rawQuery.Length == 0) return;

        var version = ++_searchVersion;
        _fileVersion++;
        var query = rawQuery;
        ResultEmpty.IsVisible = false;
        ResultLoading.IsVisible = true;
        StatusText.Text = "搜索中…";

        try
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(rawQuery, @"[\u4e00-\u9fbb]"))
            {
                StatusText.Text = "正在解析中文名…";
                try { query = await ChineseSearch.ResolveAsync(rawQuery); }
                catch { query = rawQuery; }
            }
            if (version != _searchVersion || _closed) return;

            StatusText.Text = "搜索中…";
            _cts?.Cancel();
            _cts = new CancellationTokenSource();

            var candidates = await ChineseSearch.ResolveCandidatesAsync(rawQuery, _cts.Token);
            if (candidates.Count == 0) candidates.Add(query);
            if (version != _searchVersion || _closed) return;

            var results = new List<ResourceProject>();
            foreach (var candidate in candidates.Take(5))
            {
                StatusText.Text = $"搜索「{candidate}」…";
                try
                {
                    results = await LauncherApp.I.Modrinth.SearchAsync(_type, candidate,
                        _target.MinecraftVersion, LoaderName(_target.Loader), 0, _cts.Token);
                }
                catch (Exception ex) { Log.Warn("Modrinth 搜索失败：" + ex.Message); }
                if (version != _searchVersion || _closed) return;
                if (results.Count > 0) break;

                if (LauncherApp.I.CurseForge.HasKey)
                {
                    try
                    {
                        results = await LauncherApp.I.CurseForge.SearchAsync(_type, candidate,
                            _target.MinecraftVersion, LoaderName(_target.Loader), 0, _cts.Token);
                    }
                    catch (Exception ex) { Log.Warn("CurseForge 搜索失败：" + ex.Message); }
                    if (version != _searchVersion || _closed) return;
                    if (results.Count > 0) break;
                }
            }

            _results = results;
            ResultList.ItemsSource = _results;
            ResultLoading.IsVisible = false;
            var isEmpty = _results.Count == 0;
            ResultEmpty.IsVisible = isEmpty;
            if (isEmpty)
            {
                EmptyTitle.Text = "未找到结果";
                EmptyHint.Text = "试试英文名。";
            }
            _ = FillChineseTitlesAsync(_results, version);
            StatusText.Text = isEmpty ? "未找到结果，试试英文名。" : $"找到 {_results.Count} 个结果";
            FileList.ItemsSource = null;
            FileSkeleton.IsVisible = false;
            SelectedText.Text = "未选择项目";
            InstallButton.IsEnabled = false;
        }
        catch (OperationCanceledException)
        {
            if (version == _searchVersion && !_closed) ResultLoading.IsVisible = false;
        }
        catch (Exception ex)
        {
            if (version != _searchVersion || _closed) return;
            ResultLoading.IsVisible = false;
            ResultEmpty.IsVisible = ResultList.ItemCount == 0;
            if (ResultList.ItemCount == 0)
            {
                EmptyTitle.Text = "搜索失败";
                EmptyHint.Text = "查看下方状态后重试。";
            }
            StatusText.Text = "搜索失败：" + ex.Message;
        }
    }

    private async Task FillChineseTitlesAsync(List<ResourceProject> projects, int searchVersion)
    {
        try { await ChineseNames.EnsureLoadedAsync(); }
        catch { return; }

        var changed = false;
        foreach (var project in projects)
        {
            if (!string.IsNullOrWhiteSpace(project.ChineseTitle)) continue;
            var chinese = ChineseNames.Find(project.Title, project.Slug);
            if (string.IsNullOrWhiteSpace(chinese)) continue;
            project.ChineseTitle = chinese!;
            changed = true;
        }

        if (!changed || _closed || searchVersion != _searchVersion) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed || searchVersion != _searchVersion) return;
            // 只刷新显示，不触发重新拉文件列表；选中项尽量保留。
            var selected = ResultList.SelectedItem as ResourceProject;
            _suppressSelection = true;
            try
            {
                ResultList.ItemsSource = null;
                ResultList.ItemsSource = projects;
                if (selected is not null && projects.Contains(selected)) ResultList.SelectedItem = selected;
            }
            finally
            {
                _suppressSelection = false;
            }
            if (selected is not null && string.IsNullOrWhiteSpace(selected.Summary))
                SelectedText.Text = selected.DisplayTitle;
        });
    }

    private async void Result_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection) return;
        if (ResultList.SelectedItem is not ResourceProject project)
        {
            SelectedText.Text = "未选择项目";
            return;
        }

        var version = ++_fileVersion;
        SelectedText.Text = string.IsNullOrWhiteSpace(project.Summary) ? project.DisplayTitle : project.Summary;
        StatusText.Text = "正在获取文件列表…";
        FileList.ItemsSource = null;
        FileSkeleton.IsVisible = true;
        InstallButton.IsEnabled = false;

        try
        {
            var files = project.Source == ResourceSource.CurseForge
                ? await LauncherApp.I.CurseForge.GetFilesAsync(project, _target.MinecraftVersion, LoaderName(_target.Loader), CancellationToken.None)
                : await LauncherApp.I.Modrinth.GetFilesAsync(project, _target.MinecraftVersion, LoaderName(_target.Loader), CancellationToken.None);
            if (version != _fileVersion || _closed) return;

            FileSkeleton.IsVisible = false;
            FileList.ItemsSource = files;
            FileList.SelectedIndex = files.Count > 0 ? 0 : -1;
            InstallButton.IsEnabled = files.Count > 0;
            StatusText.Text = files.Count == 0 ? "没有可用文件。" : $"{files.Count} 个文件";

            var summary = string.IsNullOrWhiteSpace(project.Summary) ? project.DisplayTitle : project.Summary;
            var branches = files.SelectMany(f => f.Loaders)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(ResourceText.LoaderName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (branches.Count > 1)
                summary += "\n加载器：" + string.Join("、", branches);
            SelectedText.Text = summary;
        }
        catch (Exception ex)
        {
            if (version != _fileVersion || _closed) return;
            FileSkeleton.IsVisible = false;
            StatusText.Text = "获取文件列表失败：" + ex.Message;
        }
    }

    private async void Install_Click(object? sender, RoutedEventArgs e)
    {
        if (ResultList.SelectedItem is not ResourceProject project)
        {
            StatusText.Text = "请先选择项目。";
            return;
        }
        if (FileList.SelectedItem is not ResourceFileInfo file)
        {
            StatusText.Text = "请先选择文件。";
            return;
        }

        InstallButton.IsEnabled = false;
        var task = TaskCenter.Begin($"安装 {project.DisplayTitle}");
        var progress = new Progress<DownloadProgress>(p =>
        {
            task.Report(p);
            Dispatcher.UIThread.Post(() => StatusText.Text = p.Stage + (string.IsNullOrEmpty(p.Detail) ? "" : "，" + p.Detail));
        });

        try
        {
            var isCurseForge = project.Source == ResourceSource.CurseForge;
            var result = _type == ResourceType.Mod
                ? (isCurseForge
                    ? await LauncherApp.I.CurseForge.InstallModAsync(project, file, _target, progress, CancellationToken.None)
                    : await LauncherApp.I.Modrinth.InstallModAsync(project, file, _target, progress, CancellationToken.None))
                : (isCurseForge
                    ? await LauncherApp.I.CurseForge.InstallResourceAsync(project, file, _target, _type, progress, CancellationToken.None)
                    : await LauncherApp.I.Modrinth.InstallResourceAsync(project, file, _target, _type, progress, CancellationToken.None));
            task.Done();
            StatusText.Text = $"已安装：{result.Name}";
            var where = string.IsNullOrWhiteSpace(_target.Id) ? "" : $"到「{_target.Id}」";
            (Owner as MainWindow)?.ShowToast("已安装", $"{result.Name} 已安装{where}。");
        }
        catch (Exception ex)
        {
            task.Fail(ex.Message);
            StatusText.Text = "安装失败：" + ex.Message;
        }
        finally
        {
            InstallButton.IsEnabled = FileList.SelectedItem is not null;
        }
    }

    private async void OpenMcmod_Click(object? sender, RoutedEventArgs e)
    {
        if (ResultList.SelectedItem is not ResourceProject project) return;
        var title = string.IsNullOrWhiteSpace(project.ChineseTitle) ? project.Title : project.ChineseTitle;
        StatusText.Text = "正在查找 MC 百科…";
        try
        {
            var url = await McmodService.GetDetailOrSearchAsync(title);
            try { Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }); }
            catch (Exception ex) { StatusText.Text = "无法打开浏览器：" + ex.Message; return; }
            StatusText.Text = "已在浏览器打开。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "MC 百科未找到：" + ex.Message;
        }
    }

    private void OpenPage_Click(object? sender, RoutedEventArgs e)
    {
        if (ResultList.SelectedItem is not ResourceProject project) return;
        var url = string.IsNullOrWhiteSpace(project.WebsiteUrl)
            ? "https://modrinth.com/mod/" + project.Slug
            : project.WebsiteUrl;
        try { Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }); }
        catch (Exception ex) { StatusText.Text = "无法打开网页：" + ex.Message; }
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
