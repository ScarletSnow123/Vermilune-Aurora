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

    private readonly List<FolderItem> _items = new();
    private string? _selected;
    private bool _busy;

    public static string? SourcePath { get; private set; }

    public GameFolderDialog()
    {
        InitializeComponent();
        Opened += (_, _) => Reload();
    }

    public static async Task<bool> ShowAsync(Window? owner)
    {
        if (owner is null) return false;
        var dialog = new GameFolderDialog();
        return await dialog.ShowDialog<bool>(owner);
    }

    private void Reload(string? select = null)
    {
        var current = LauncherApp.I.MinecraftDir;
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

        Add("官方启动器文件夹", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft"));
        Add("启动器旁边的 .minecraft", Path.Combine(AppPaths.ExeDir, ".minecraft"));
        Add("上级目录的 .minecraft", Path.Combine(Path.GetDirectoryName(AppPaths.ExeDir) ?? AppPaths.ExeDir, ".minecraft"));
        Add("当前使用的目录", current);

        _items.Clear();
        foreach (var (name, path) in candidates)
        {
            _items.Add(new FolderItem
            {
                Name = name,
                Path = path,
                IsCurrent = string.Equals(Path.GetFullPath(path), Path.GetFullPath(current), StringComparison.OrdinalIgnoreCase)
            });
        }

        FolderList.ItemsSource = null;
        FolderList.ItemsSource = _items;
        var target = _items.FirstOrDefault(i => string.Equals(i.Path, select, StringComparison.OrdinalIgnoreCase))
                     ?? _items.FirstOrDefault(i => i.IsCurrent)
                     ?? _items.FirstOrDefault();
        FolderList.SelectedItem = target;
    }

    private void FolderList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        _selected = (FolderList.SelectedItem as FolderItem)?.Path;
        ApplyButton.IsEnabled = _selected is not null && !_busy;
        if (_selected is not null) StatusText.Text = Directory.Exists(_selected) ? "" : "这个目录不存在。";
    }

    private async void FolderList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ApplyButton.IsEnabled) await ApplyAsync();
    }

    private async Task ApplyAsync()
    {
        if (_selected is null) return;
        try
        {
            LauncherApp.I.SetMinecraftDir(_selected);
            (TopLevel.GetTopLevel(this) as MainWindow)?.ShowToast("游戏目录切好了", _selected);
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
        var parent = await PickFolderAsync("选一个位置，在里面新建 .minecraft");
        if (string.IsNullOrWhiteSpace(parent)) return;
        try
        {
            var target = string.Equals(Path.GetFileName(parent.TrimEnd('\\', '/')), ".minecraft", StringComparison.OrdinalIgnoreCase)
                ? parent
                : Path.Combine(parent, ".minecraft");
            Directory.CreateDirectory(target);
            Reload(target);
            StatusText.Text = "建好了，点「用这个」切过去。";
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
            var child = Path.Combine(folder, ".minecraft");
            if (!string.Equals(Path.GetFileName(folder.TrimEnd('\\', '/')), ".minecraft", StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(child) &&
                !Directory.Exists(Path.Combine(folder, "versions")))
                chosen = child;
            Reload(chosen);
            StatusText.Text = "加进来了，点「用这个」切过去。";
        }
        catch (Exception ex) { StatusText.Text = "添加失败：" + ex.Message; }
    }

    private async void ImportModpack_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null || _busy) return;
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null) return;

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选一个整合包",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("整合包") { Patterns = new[] { "*.mrpack", "*.zip", "*.rar" } }
            }
        });
        var archive = files.FirstOrDefault()?.Path.LocalPath;
        if (string.IsNullOrWhiteSpace(archive)) return;

        _busy = true;
        BusyOverlay.IsVisible = true;
        BusyText.Text = "正在导入整合包…";
        try
        {
            LauncherApp.I.SetMinecraftDir(_selected);
            var result = await LocalModpackService.InstallAsync(archive!, Path.GetFileNameWithoutExtension(archive!),
                new Progress<DownloadProgress>(p => BusyText.Text = p.Stage + "  " + (int)Math.Round(p.Fraction * 100) + "%"),
                CancellationToken.None);
            LauncherApp.I.Versions.Refresh();
            StatusText.Text = $"整合包「{result.Name}」导入好了，共 {result.Files} 个文件。";
            _busy = false;
            Reload();
            BusyOverlay.IsVisible = false;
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