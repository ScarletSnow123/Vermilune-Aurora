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
        public string Index { get; init; } = "";
        public string Name { get; init; } = "";
        public string Path { get; init; } = "";
        public bool IsCurrent { get; init; }
    }

    private sealed class InstanceItem
    {
        public string Index { get; init; } = "";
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
    private bool _closed;
    private int _scanVersion;
    private string _instanceError = "";

    public GameFolderDialog()
    {
        InitializeComponent();
        UiMotion.AttachDialog(this);
        WindowDragHelper.Enable(this);
        Opened += (_, _) =>
        {
            Reload();
            FolderList.Focus();
        };
        Closed += (_, _) => _closed = true;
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
        var index = 0;
        foreach (var (name, path) in candidates)
        {
            _folders.Add(new FolderItem
            {
                Index = (++index).ToString("00"),
                Name = name,
                Path = path,
                IsCurrent = string.Equals(Path.GetFullPath(path), Path.GetFullPath(currentDir), StringComparison.OrdinalIgnoreCase)
            });
        }

        FolderList.ItemsSource = _folders;
        var target = _folders.FirstOrDefault(f => string.Equals(f.Path, selectFolder, StringComparison.OrdinalIgnoreCase))
                     ?? _folders.FirstOrDefault(f => f.IsCurrent)
                     ?? _folders.FirstOrDefault();
        FolderList.SelectedItem = target;
    }

    private void FolderList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        _selectedFolder = (FolderList.SelectedItem as FolderItem)?.Path;
        SelectedFolderText.Text = _selectedFolder ?? "未选择文件夹";
        _selectedInstance = null;
        UpdateBottom();
        LoadInstances();
    }

    private async void LoadInstances()
    {
        var scan = ++_scanVersion;
        _instances = new List<InstanceItem>();
        _selectedInstance = null;
        _instanceError = "";
        InstanceList.ItemsSource = null;
        InstanceSkeleton.IsVisible = true;
        InstanceEmpty.IsVisible = false;
        InstanceHint.Text = "";
        InstanceCount.Text = "…";
        UpdateBottom();

        var folder = _selectedFolder;
        if (folder is null || !Directory.Exists(folder))
        {
            FinishScan(scan, new List<InstanceItem>());
            return;
        }

        var currentVersion = LauncherApp.I.Settings.LastVersion;
        var isCurrentFolder = false;
        try
        {
            isCurrentFolder = string.Equals(Path.GetFullPath(folder), Path.GetFullPath(LauncherApp.I.MinecraftDir), StringComparison.OrdinalIgnoreCase);
        }
        catch { }

        List<InstanceItem> items;
        try
        {
            items = await Task.Run(() =>
            {
                var vs = new VersionService(folder);
                return vs.Refresh()
                    .OrderByDescending(v => v.LastWriteUtc)
                    .Select((v, i) => new InstanceItem
                    {
                        Index = (i + 1).ToString("00"),
                        Id = v.Id,
                        Name = string.IsNullOrWhiteSpace(v.DisplayName) ? v.Id : v.DisplayName,
                        SubLine = $"{v.MinecraftVersion}，{v.LoaderName}" +
                                  (v.ModCount > 0 ? $"，{v.ModCount} 个 Mod" : ""),
                        IsCurrent = isCurrentFolder && string.Equals(v.Id, currentVersion, StringComparison.OrdinalIgnoreCase)
                    })
                    .ToList();
            });
        }
        catch (Exception ex)
        {
            if (scan != _scanVersion || _closed) return;
            FinishScan(scan, new List<InstanceItem>(), "读取实例失败：" + ex.Message);
            return;
        }

        FinishScan(scan, items);
    }

    private void FinishScan(int scan, List<InstanceItem> items, string? error = null)
    {
        if (scan != _scanVersion || _closed) return;
        _instances = items;
        _instanceError = error ?? "";
        InstanceSkeleton.IsVisible = false;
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

        // 过滤时保留原选中项；它被筛掉时清掉，避免按钮作用在看不见的实例上。
        var previous = _selectedInstance;
        InstanceList.ItemsSource = list;
        if (previous is not null && list.Contains(previous))
        {
            InstanceList.SelectedItem = previous;
        }
        else
        {
            _selectedInstance = null;
        }

        InstanceEmpty.IsVisible = list.Count == 0 && _instances.Count == 0 &&
                                  string.IsNullOrEmpty(_instanceError) && !InstanceSkeleton.IsVisible;
        InstanceCount.Text = string.IsNullOrWhiteSpace(query)
            ? $"{_instances.Count} 个"
            : $"找到 {list.Count} 个，共 {_instances.Count} 个";
        InstanceHint.Text = !string.IsNullOrEmpty(_instanceError)
            ? _instanceError
            : (_selectedFolder is not null && _instances.Count > 0 && list.Count == 0
                ? "没有匹配的实例。"
                : "");
        UpdateBottom();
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
        ApplyButton.Content = _selectedInstance is not null ? "切换到该实例" : "使用此目录";
        ApplyButton.IsEnabled = !_busy && (_selectedInstance is not null || _selectedFolder is not null);
        ImportModpackButton.IsEnabled = !_busy && _selectedFolder is not null;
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
            target?.ShowToast("实例", _selectedInstance is not null
                ? "已切换到「" + _selectedInstance.Name + "」。"
                : "游戏目录已更新。");
            Close(true);
        }
        catch (Exception ex)
        {
            StatusText.Text = "切换失败：" + ex.Message;
        }
    }

    private async void Apply_Click(object? sender, RoutedEventArgs e) => await ApplyAsync();

    private async void NewFolder_Click(object? sender, RoutedEventArgs e)
    {
        var parent = await PickFolderAsync("选择新目录的位置");
        if (string.IsNullOrWhiteSpace(parent)) return;
        try
        {
            var target = string.Equals(Path.GetFileName(parent.TrimEnd('\\', '/')), ".minecraft", StringComparison.OrdinalIgnoreCase)
                ? parent
                : Path.Combine(parent, ".minecraft");
            Directory.CreateDirectory(target);
            Reload(target);
            StatusText.Text = "已新建目录。";
        }
        catch (Exception ex) { StatusText.Text = "新建失败：" + ex.Message; }
    }

    private async void AddFolder_Click(object? sender, RoutedEventArgs e)
    {
        var folder = await PickFolderAsync("选择 .minecraft 文件夹");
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
            StatusText.Text = "已添加目录。";
        }
        catch (Exception ex) { StatusText.Text = "添加失败：" + ex.Message; }
    }

    private async void ImportModpack_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedFolder is null || _busy) return;
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null) return;

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择整合包",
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
        BusyText.Text = "正在导入整合包…";
        BusyOverlay.IsVisible = true;
        try
        {
            LauncherApp.I.SetMinecraftDir(_selectedFolder);
            var result = await LocalModpackService.InstallAsync(archive!, Path.GetFileNameWithoutExtension(archive!),
                new Progress<DownloadProgress>(p => BusyText.Text = $"正在导入整合包 {(int)Math.Round(p.Fraction * 100)}%"),
                CancellationToken.None);
            LauncherApp.I.Versions.Refresh();
            Reload(_selectedFolder);
            StatusText.Text = $"已导入「{result.Name}」，{result.Files} 个文件。";
            Close(true);
        }
        catch (Exception ex)
        {
            StatusText.Text = "导入失败：" + ex.Message;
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
}
