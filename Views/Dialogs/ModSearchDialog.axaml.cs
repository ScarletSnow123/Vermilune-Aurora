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

    public ModSearchDialog() : this(new VersionInfo(), ResourceType.Mod) { }

    public ModSearchDialog(VersionInfo target, ResourceType type = ResourceType.Mod)
    {
        InitializeComponent();
        _target = target;
        _type = type;
        TargetText.Text = $"{TitleFor(type)} · {target.Id} · {target.MinecraftVersion} · {LoaderName(target.Loader)}";
        PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
        };
        Closed += (_, _) => _cts?.Cancel();
    }

    public static async Task ShowAsync(Window? owner, VersionInfo target, ResourceType type = ResourceType.Mod)
    {
        if (owner is null) return;
        var dialog = new ModSearchDialog(target, type);
        await dialog.ShowDialog(owner);
    }

    private static string TitleFor(ResourceType type) => type switch
    {
        ResourceType.ResourcePack => "装资源包",
        ResourceType.Shader => "装光影",
        ResourceType.Modpack => "装整合包",
        _ => "装 Mod"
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

        var query = rawQuery;
        if (System.Text.RegularExpressions.Regex.IsMatch(rawQuery, @"[\u4e00-\u9fbb]"))
        {
            StatusText.Text = "先把中文名翻一下…";
            try { query = await ChineseSearch.ResolveAsync(rawQuery); }
            catch { query = rawQuery; }
        }

        StatusText.Text = "搜着呢…";
        try
        {
            _cts?.Cancel();
            _cts = new CancellationTokenSource();

            var candidates = await ChineseSearch.ResolveCandidatesAsync(rawQuery, _cts.Token);
            if (candidates.Count == 0) candidates.Add(query);

            _results = new List<ResourceProject>();
            foreach (var candidate in candidates.Take(5))
            {
                StatusText.Text = $"搜「{candidate}」…";
                try
                {
                    _results = await LauncherApp.I.Modrinth.SearchAsync(_type, candidate,
                        _target.MinecraftVersion, LoaderName(_target.Loader), 0, _cts.Token);
                }
                catch (Exception ex) { Log.Warn("Modrinth 搜索失败：" + ex.Message); }
                if (_results.Count > 0) break;

                if (LauncherApp.I.CurseForge.HasKey)
                {
                    try
                    {
                        _results = await LauncherApp.I.CurseForge.SearchAsync(_type, candidate,
                            _target.MinecraftVersion, LoaderName(_target.Loader), 0, _cts.Token);
                    }
                    catch (Exception ex) { Log.Warn("CurseForge 搜索失败：" + ex.Message); }
                    if (_results.Count > 0) break;
                }
            }

            ResultList.ItemsSource = _results;
            _ = FillChineseTitlesAsync(_results);
            StatusText.Text = _results.Count == 0
                ? "啥也没搜到。换英文名再试，或到 CurseForge 网页搜。"
                : $"找到 {_results.Count} 个";
            FileList.ItemsSource = null;
            InstallButton.IsEnabled = false;
        }
        catch (Exception ex)
        {
            StatusText.Text = "搜索失败：" + ex.Message;
        }
    }

    private async Task FillChineseTitlesAsync(List<ResourceProject> projects)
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

        if (!changed) return;
        Dispatcher.UIThread.Post(() =>
        {
            var selected = ResultList.SelectedItem;
            ResultList.ItemsSource = null;
            ResultList.ItemsSource = projects;
            ResultList.SelectedItem = selected;
        });
    }
    private async void Result_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ResultList.SelectedItem is not ResourceProject project) return;
        SelectedText.Text = string.IsNullOrWhiteSpace(project.Summary) ? project.DisplayTitle : project.Summary;
        StatusText.Text = "找可选文件…";
        try
        {
            var files = project.Source == ResourceSource.CurseForge
                ? await LauncherApp.I.CurseForge.GetFilesAsync(project, _target.MinecraftVersion, LoaderName(_target.Loader), CancellationToken.None)
                : await LauncherApp.I.Modrinth.GetFilesAsync(project, _target.MinecraftVersion, LoaderName(_target.Loader), CancellationToken.None);
            FileList.ItemsSource = files;
            FileList.SelectedIndex = files.Count > 0 ? 0 : -1;
            InstallButton.IsEnabled = files.Count > 0;
            StatusText.Text = files.Count == 0 ? "这个版本没有匹配的文件。" : $"{files.Count} 个文件";

            SelectedText.Text = (string.IsNullOrWhiteSpace(project.Summary) ? project.DisplayTitle : project.Summary);
            var branches = files.SelectMany(f => f.Loaders)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x.ToUpperInvariant())
                .Distinct()
                .ToList();
            if (branches.Count > 1)
                SelectedText.Text += "\n分支：" + string.Join(" / ", branches);
        }
        catch (Exception ex)
        {
            StatusText.Text = "拉文件列表失败：" + ex.Message;
        }
    }

    private async void Install_Click(object? sender, RoutedEventArgs e)
    {
        if (ResultList.SelectedItem is not ResourceProject project) return;
        if (FileList.SelectedItem is not ResourceFileInfo file) return;

        InstallButton.IsEnabled = false;
        var task = TaskCenter.Begin($"装 Mod {project.DisplayTitle}");
        var progress = new Progress<DownloadProgress>(p =>
        {
            task.Report(p);
            Dispatcher.UIThread.Post(() => StatusText.Text = p.Stage + (string.IsNullOrEmpty(p.Detail) ? "" : " · " + p.Detail));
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
            StatusText.Text = $"装好了：{result.Name}";
            (Owner as MainWindow)?.ShowToast("Mod 装好了", $"{result.Name} 已经在 {_target.Id} 的 mods 里。");
        }
        catch (Exception ex)
        {
            task.Fail(ex.Message);
            StatusText.Text = "装失败了：" + ex.Message;
        }
        finally
        {
            InstallButton.IsEnabled = true;
        }
    }

    private async void OpenMcmod_Click(object? sender, RoutedEventArgs e)
    {
        if (ResultList.SelectedItem is not ResourceProject project) return;
        var title = string.IsNullOrWhiteSpace(project.ChineseTitle) ? project.Title : project.ChineseTitle;
        StatusText.Text = "去 MC 百科找一下…";
        try
        {
            var url = await McmodService.GetDetailOrSearchAsync(title);
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = url, UseShellExecute = true }); }
            catch (Exception ex) { StatusText.Text = "浏览器没打开：" + ex.Message; return; }
            StatusText.Text = "已经在浏览器里打开了。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "MC 百科没找到：" + ex.Message;
        }
    }
    private void OpenPage_Click(object? sender, RoutedEventArgs e)
    {
        if (ResultList.SelectedItem is not ResourceProject project) return;
        var url = string.IsNullOrWhiteSpace(project.WebsiteUrl)
            ? "https://modrinth.com/mod/" + project.Slug
            : project.WebsiteUrl;
        try { Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }); }
        catch (Exception ex) { StatusText.Text = "打开失败：" + ex.Message; }
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
