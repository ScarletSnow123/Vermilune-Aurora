using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views.Dialogs;

public partial class GameFolderDialog : Window
{
    private sealed class FolderItem
    {
        public string Name { get; init; } = "";
        public string Path { get; init; } = "";
        public bool IsCurrent { get; init; }
    }

    private sealed class InstanceItem
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public string SubLine { get; init; } = "";
        public bool IsCurrent { get; init; }
    }

    private readonly List<FolderItem> _folders = new();
    private List<InstanceItem> _instances = new();
    private string? _selectedFolder;
    private InstanceItem? _selectedInstance;
    private bool _busy;

    public GameFolderDialog()
    {
        InitializeComponent();
        UiMotion.AttachDialog(this);
        Opened += (_, _) =>
        {
            Reload();
            FolderList.Focus();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !_busy)
            {
                e.Handled = true;
                Cancel_Click(this, new RoutedEventArgs());
            }
        };
    }

    public static async Task<bool> ShowAsync(Window? owner)
    {
        if (owner is null) return false;
        var dialog = new GameFolderDialog();
        return await dialog.ShowDialog<bool>(owner);
    }

    private void Reload(string? selectFolder = null)
    {
        var currentDir = LauncherApp.I.MinecraftDir;
        var currentVersion = LauncherApp.I.Settings.LastVersion;
        var candidates = new List<(string Name, string Path)>();

        void Add(string name, string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            path = Path.GetFullPath(path);
            if (candidates.Any(c => string.Equals(Path.GetFullPath(c.Path), path, StringComparison.OrdinalIgnoreCase)))
                return;
            if (!Directory.Exists(path)) return;
            candidates.Add((name, path));
        }

        Add("官方启动器的 .minecraft", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft"));
        Add("启动器旁边的 .minecraft", Path.Combine(AppPaths.ExeDir, ".minecraft"));
        Add("上一层目录的 .minecraft", Path.Combine(Path.GetDirectoryName(AppPaths.ExeDir) ?? AppPaths.ExeDir, ".minecraft"));
        Add("现在用的这个", currentDir);

        _folders.Clear();
        foreach (var (name, path) in candidates)
        {
            _folders.Add(new FolderItem
            {
                Name = name,
                Path = path,
                IsCurrent = string.Equals(Path.GetFullPath(path), Path.GetFullPath(currentDir), StringComparison.OrdinalIgnoreCase)
            });
        }

        FolderList.ItemsSource = null;
        FolderList.ItemsSource = _folders;
        var target = _folders.FirstOrDefault(f => string.Equals(f.Path, selectFolder, StringComparison.OrdinalIgnoreCase))
                     ?? _folders.FirstOrDefault(f => f.IsCurrent)
                     ?? _folders.FirstOrDefault();
        FolderList.SelectedItem = target;
        _ = currentVersion; // 实例的“当前”标记在 LoadInstances 里处理
    }

    private void FolderList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        _selectedFolder = (FolderList.SelectedItem as FolderItem)?.Path;
        SelectedFolderText.Text = _selectedFolder ?? "未选择文件夹";
        _selectedInstance = null;
        UpdateBottom();
        LoadInstances();
    }

    private void LoadInstances()
    {
        _instances = new List<InstanceItem>();
        if (_selectedFolder is not null && Directory.Exists(_selectedFolder))
        {
            try
            {
                var vs = new VersionService(_selectedFolder);
                var currentVersion = LauncherApp.I.Settings.LastVersion;
                var isCurrentFolder = string.Equals(
                    Path.GetFullPath(_selectedFolder),
                    Path.GetFullPath(LauncherApp.I.MinecraftDir),
                    StringComparison.OrdinalIgnoreCase);
                _instances = vs.Refresh()
                    .OrderByDescending(v => v.LastWriteUtc)
                    .Select(v => new InstanceItem
                    {
                        Id = v.Id,
                        Name = string.IsNullOrWhiteSpace(v.DisplayName) ? v.Id : v.DisplayName,
                        SubLine = $"{v.MinecraftVersion}，{v.LoaderName}" +
                                  (v.ModCount > 0 ? $"，{v.ModCount} 个 Mod" : ""),
                        IsCurrent = isCurrentFolder && string.Equals(v.Id, currentVersion, StringComparison.OrdinalIgnoreCase)
                    })
                    .ToList();
            }
            catch (Exception ex)
            {
                InstanceHint.Text = "实例读不出来：" + ex.Message;
            }
        }

        ApplyInstanceFilter();
    }

    private void ApplyInstanceFilter()
    {
        var query = SearchBox.Text?.Trim() ?? "";
        var list = string.IsNullOrWhiteSpace(query)
            ? _instances
            : _instances.Where(i =>
                i.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                i.Id.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                i.SubLine.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        InstanceList.ItemsSource = null;
        InstanceList.ItemsSource = list;
        InstanceEmpty.IsVisible = list.Count == 0 && _instances.Count == 0;
        InstanceCount.Text = string.IsNullOrWhiteSpace(query)
            ? $"{_instances.Count} 个"
            : $"找到 {list.Count} 个，一共 {_instances.Count} 个";
        InstanceHint.Text = _selectedFolder is not null && _instances.Count > 0 && list.Count == 0
            ? "未找到匹配项，请更换关键词。"
            : "";
    }

    private void InstanceList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        _selectedInstance = InstanceList.SelectedItem as InstanceItem;
        UpdateBottom();
    }

    private void Search_Changed(object? sender, TextChangedEventArgs e) => ApplyInstanceFilter();

    private async void InstanceList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (InstanceList.SelectedItem is InstanceItem) await ApplyAsync();
    }

    private void UpdateBottom()
    {
        ApplyButton.Content = _selectedInstance is not null ? "就玩这个" : "就用这个文件夹";
        ApplyButton.IsEnabled = !_busy && (_selectedInstance is not null || _selectedFolder is not null);
    }

    private async Task ApplyAsync()
    {
        if (_selectedFolder is null) return;
        try
        {
            var app = LauncherApp.I;
            app.SetMinecraftDir(_selectedFolder);
            if (_selectedInstance is not null)
            {
                app.Settings.LastVersion = _selectedInstance.Id;
                app.Save();
            }
            var target = TopLevel.GetTopLevel(this) as MainWindow;
            target?.ShowToast("搞定", _selectedInstance is not null
                ? "切到「" + _selectedInstance.Name + "」了"
                : "游戏目录换好了");
            Close(true);
        }
        catch (Exception ex)
        {
            StatusText.Text = "没切过去：" + ex.Message;
        }
    }

    private async void Apply_Click(object? sender, RoutedEventArgs e) => await ApplyAsync();

    private async void NewFolder_Click(object? sender, RoutedEventArgs e)
    {
        var parent = await PickFolderAsync("选个地方，在里面新建 .minecraft");
        if (string.IsNullOrWhiteSpace(parent)) return;
        try
        {
            var target = string.Equals(Path.GetFileName(parent.TrimEnd('\\', '/')), ".minecraft", StringComparison.OrdinalIgnoreCase)
                ? parent
                : Path.Combine(parent, ".minecraft");
            Directory.CreateDirectory(target);
            Reload(target);
            StatusText.Text = "建好了。往里丢个整合包，或者直接点「就用这个文件夹」。";
        }
        catch (Exception ex) { StatusText.Text = "没建起来：" + ex.Message; }
    }

    private async void AddFolder_Click(object? sender, RoutedEventArgs e)
    {
        var folder = await PickFolderAsync("挑一个现成的 .minecraft 文件夹");
        if (string.IsNullOrWhiteSpace(folder)) return;
        try
        {
            var chosen = folder;
            var child = Path.Combine(folder, ".minecraft");
            if (!string.Equals(Path.GetFileName(folder.TrimEnd('\\', '/')), ".minecraft", StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(child) &&
                !Directory.Exists(Path.Combine(folder, "versions")))
                chosen = child;
            Reload(chosen);
            StatusText.Text = "加进来了，右边挑一个。";
        }
        catch (Exception ex) { StatusText.Text = "没加上：" + ex.Message; }
    }

    private async void ImportModpack_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedFolder is null || _busy) return;
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null) return;

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "挑个整合包",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("整合包") { Patterns = new[] { "*.mrpack", "*.zip", "*.rar" } }
            }
        });
        var archive = files.FirstOrDefault()?.Path.LocalPath;
        if (string.IsNullOrWhiteSpace(archive)) return;

        _busy = true;
        UpdateBottom();
        BusyOverlay.IsVisible = true;
        BusyText.Text = "等会儿，在导整合包…";
        try
        {
            LauncherApp.I.SetMinecraftDir(_selectedFolder);
            var result = await LocalModpackService.InstallAsync(archive!, Path.GetFileNameWithoutExtension(archive!),
                new Progress<DownloadProgress>(p => BusyText.Text = p.Stage + "  " + (int)Math.Round(p.Fraction * 100) + "%"),
                CancellationToken.None);
            LauncherApp.I.Versions.Refresh();
            Reload(_selectedFolder);
            StatusText.Text = $"「{result.Name}」导进来了，一共 {result.Files} 个文件。";
            Close(true);
        }
        catch (Exception ex)
        {
            StatusText.Text = "没导进来：" + ex.Message;
        }
        finally
        {
            _busy = false;
            BusyOverlay.IsVisible = false;
            UpdateBottom();
        }
    }

    private async Task<string?> PickFolderAsync(string title)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null) return null;
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false
        });
        return folders.FirstOrDefault()?.Path.LocalPath;
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);

    private void Header_Pressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
    }
}