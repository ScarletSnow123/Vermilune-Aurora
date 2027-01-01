using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views.Dialogs;

public partial class InstallDialog : Window
{
    private List<RemoteVersion> _manifest = new();
    private RemoteVersion? _selected;
    private CancellationTokenSource? _cts;
    private bool _busy;

    public InstallDialog()
    {
        InitializeComponent();
        UiMotion.AttachDialog(this);
        WindowDragHelper.Enable(this);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Cancel_Click(this, new RoutedEventArgs());
            }
        };
        Opened += async (_, _) =>
        {
            PathText.Text = _mcDir;
            SearchBox.Focus();
            await LoadManifestAsync();
        };
        Closed += (_, _) => _cts?.Cancel();
    }

    public static async Task<bool> ShowAsync(Window? owner, int presetLoader = 0, string? presetMcVersion = null)
    {
        if (owner is null) return false;
        var dialog = new InstallDialog();
        dialog._loaderIndex = Math.Clamp(presetLoader, 0, 9);
        dialog._presetMcVersion = presetMcVersion;
        if (dialog._loaderIndex > 0)
            dialog.DialogSubtitle.Text = "加载器 " + LoaderNames[dialog._loaderIndex];
        return await dialog.ShowDialog<bool>(owner);
    }

    private string? _presetMcVersion;
    private int _loaderIndex;
    private string _mcDir = LauncherApp.I.MinecraftDir;
    private bool _nameEdited;

    private static readonly string[] LoaderNames =
        { "Minecraft", "OptiFine", "Forge", "NeoForge", "Cleanroom", "Fabric", "Legacy Fabric", "Quilt", "LabyMod", "LiteLoader" };

    private string BuildInstanceName(string mcVersion)
    {
        if (_loaderIndex <= 0) return mcVersion;
        var suffix = LoaderNames[_loaderIndex].Replace(" ", "", StringComparison.Ordinal);
        return mcVersion + "-" + suffix;
    }

    private async Task LoadManifestAsync()
    {
        VersionSkeleton.IsVisible = true;
        VersionEmpty.IsVisible = false;
        CountText.Text = "…";
        StatusText.Text = "正在获取版本清单…";
        try
        {
            _manifest = await LauncherApp.I.Downloads.GetVersionManifestAsync(false, CancellationToken.None);
            VersionSkeleton.IsVisible = false;
            ApplyFilter();
            if (!string.IsNullOrWhiteSpace(_presetMcVersion))
            {
                var match = (VersionList.ItemsSource as System.Collections.IEnumerable)?.Cast<RemoteVersion>()
                    .FirstOrDefault(v => v.Id == _presetMcVersion);
                if (match is not null) VersionList.SelectedItem = match;
            }
            StatusText.Text = "";
        }
        catch (Exception ex)
        {
            VersionSkeleton.IsVisible = false;
            VersionEmpty.IsVisible = false;
            CountText.Text = "…";
            StatusText.Text = "获取版本清单失败：" + ex.Message;
        }
    }

    private void Search_Changed(object? sender, TextChangedEventArgs e) => ApplyFilter();

    private void Filter_Changed(object? sender, RoutedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        var showSnapshots = SnapshotCheck.IsChecked == true;
        var keyword = SearchBox.Text ?? "";
        var items = _manifest
            .Where(v => showSnapshots || v.Type == "release")
            .Where(v => string.IsNullOrWhiteSpace(keyword) || v.Id.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var previous = _selected;
        VersionList.ItemsSource = items;
        CountText.Text = $"{items.Count} 个";
        VersionEmpty.IsVisible = items.Count == 0 && !VersionSkeleton.IsVisible;
        if (items.Count == 0)
        {
            _selected = null;
            SelectedText.Text = "未选择版本";
            SelectedSub.Text = "";
            InstallButton.IsEnabled = false;
            return;
        }

        // 过滤后尽量保留原来的选中项，不在结果里就落到第一项。
        var index = previous is null ? -1 : items.IndexOf(previous);
        VersionList.SelectedIndex = index >= 0 ? index : 0;
        InstallButton.IsEnabled = !_busy;
    }

    private void Version_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        _selected = VersionList.SelectedItem as RemoteVersion;
        if (_selected is null)
        {
            SelectedText.Text = "未选择版本";
            SelectedSub.Text = "";
            InstallButton.IsEnabled = false;
            return;
        }

        SelectedText.Text = "Minecraft " + _selected.Id;
        SelectedSub.Text = $"{_selected.DisplayType}，{_selected.ReleaseTime.ToLocalTime():yyyy-MM-dd}";
        if (!_nameEdited) InstanceNameBox.Text = BuildInstanceName(_selected.Id);
        InstallButton.IsEnabled = !_busy;
    }

    private async void Install_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;

        // 选择事件偶尔没赶上时兜底：直接看列表当前项/第一项
        _selected ??= VersionList.SelectedItem as RemoteVersion ?? (VersionList.ItemsSource as System.Collections.IEnumerable)?.Cast<RemoteVersion>().FirstOrDefault();
        if (_selected is null)
        {
            StatusText.Text = "请先选择版本。";
            return;
        }
        var remote = _selected;

        // 这些加载器还没接自动化安装
        if (_loaderIndex is 1 or 4 or 8 or 9)
        {
            var name = LoaderNames[_loaderIndex];
            StatusText.Text = $"{name} 暂不支持自动安装，请从官网下载后手动安装。";
            return;
        }

        InstallButton.Content = "安装中…";
        HintText.Text = "下载中，可点「取消」停止。";
        var app = LauncherApp.I;

        _busy = true;
        InstallButton.IsEnabled = false;
        InstallBar.Value = 0;
        _cts = new CancellationTokenSource();
        var task = TaskCenter.Begin($"安装 Minecraft {remote.Id}");
        var progress = new Progress<DownloadProgress>(p =>
        {
            task.Report(p);
            Dispatcher.UIThread.Post(() =>
            {
                InstallBar.Value = p.Fraction * 100;
                StatusText.Text = p.Stage + (string.IsNullOrEmpty(p.Detail) ? "" : "，" + p.Detail);
            });
        });

        try
        {
            if (_loaderIndex > 0)
            {
                StatusText.Text = "安装原版…";
                await app.Downloads.EnsureVanillaAsync(remote.Id, _mcDir, progress, _cts.Token);

                string installed;
                switch (_loaderIndex)
                {
                    case 5:
                        StatusText.Text = "安装 Fabric…";
                        installed = await app.Downloads.InstallFabricAsync(remote.Id, null, _mcDir, progress, _cts.Token);
                        break;
                    case 6:
                        StatusText.Text = "安装 Legacy Fabric…";
                        installed = await app.Downloads.InstallLegacyFabricAsync(remote.Id, null, _mcDir, progress, _cts.Token);
                        break;
                    case 2:
                    {
                        StatusText.Text = "获取 Forge 版本…";
                        var forge = await app.Forge.GetVersionsAsync(remote.Id, _cts.Token);
                        var pick = forge.FirstOrDefault(v => v.Recommended) ?? forge.FirstOrDefault();
                        if (pick is null) throw new InvalidOperationException("此版本没有可用的 Forge。");
                        await app.EnsureJavaAsync();
                        var java = app.Java.All.OrderByDescending(j => j.Major).FirstOrDefault();
                        if (java is null) throw new InvalidOperationException("找不到可用 Java，请先安装 Java。");
                        installed = await app.Forge.InstallAsync(remote.Id, pick.ForgeVersion, _mcDir, java.Path, progress, _cts.Token);
                        break;
                    }
                    case 3:
                    {
                        StatusText.Text = "获取 NeoForge 版本…";
                        var neo = await app.Forge.GetNeoForgeVersionsAsync(remote.Id, _cts.Token);
                        var pick = neo.FirstOrDefault(v => v.Latest) ?? neo.FirstOrDefault();
                        if (pick is null) throw new InvalidOperationException("此版本没有可用的 NeoForge。");
                        await app.EnsureJavaAsync();
                        var java = app.Java.All.OrderByDescending(j => j.Major).FirstOrDefault();
                        if (java is null) throw new InvalidOperationException("找不到可用 Java，请先安装 Java。");
                        installed = await app.Forge.InstallNeoForgeAsync(remote.Id, pick.ForgeVersion, _mcDir, java.Path, progress, _cts.Token);
                        break;
                    }
                    case 7:
                    {
                        StatusText.Text = "获取 Quilt 版本…";
                        var quilt = await app.Quilt.GetVersionsAsync(remote.Id, _cts.Token);
                        var pick = quilt.FirstOrDefault(v => v.Latest) ?? quilt.FirstOrDefault();
                        if (pick is null) throw new InvalidOperationException("此版本没有可用的 Quilt。");
                        await app.EnsureJavaAsync();
                        var java = app.Java.All.OrderByDescending(j => j.Major).FirstOrDefault();
                        if (java is null) throw new InvalidOperationException("找不到可用 Java，请先安装 Java。");
                        installed = await app.Quilt.InstallAsync(remote.Id, pick.ForgeVersion, _mcDir, java.Path, progress, _cts.Token);
                        break;
                    }
                    default:
                        throw new InvalidOperationException("不支持的加载器。");
                }

                installed = ApplyInstanceName(installed);
                task.Done();
                app.Versions.Refresh();
                StatusText.Text = $"安装完成：{installed}";
                _busy = false;
                Close(true);
                return;
            }

            await app.Downloads.InstallVanillaAsync(remote, _mcDir, progress, _cts.Token);
            task.Done();
            app.Versions.Refresh();
            StatusText.Text = $"安装完成：Minecraft {remote.Id}";
            _busy = false;
            Close(true);
        }
        catch (OperationCanceledException)
        {
            task.Cancelled();
            StatusText.Text = "已取消安装。";
        }
        catch (Exception ex)
        {
            task.Fail(ex.Message);
            StatusText.Text = "安装失败：" + ex.Message;
            Log.Error(ex, "安装失败");
        }
        finally
        {
            _busy = false;
            InstallButton.IsEnabled = _selected is not null;
            InstallButton.Content = "开始安装";
            HintText.Text = "";
        }
    }

    private async void BrowseDir_Click(object? sender, RoutedEventArgs e)
    {
        var owner = TopLevel.GetTopLevel(this);
        if (owner is null) return;
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new global::Avalonia.Platform.Storage.FolderPickerOpenOptions
        {
            Title = "选择 Minecraft 游戏目录",
            AllowMultiple = false
        });
        var folder = folders.FirstOrDefault()?.Path.LocalPath;
        if (string.IsNullOrWhiteSpace(folder)) return;
        _mcDir = folder!;
        PathText.Text = _mcDir;
    }

    private void InstanceName_Changed(object? sender, TextChangedEventArgs e)
    {
        if (InstanceNameBox.IsFocused) _nameEdited = true;
    }

    private string ApplyInstanceName(string installedId)
    {
        var desired = (InstanceNameBox.Text ?? "").Trim();
        if (desired.Length == 0 || string.Equals(desired, installedId, StringComparison.OrdinalIgnoreCase))
            return installedId;

        try
        {
            var versionsDir = Path.Combine(_mcDir, "versions");
            var from = Path.Combine(versionsDir, installedId);
            var target = Path.Combine(versionsDir, SanitizeName(desired));
            if (!Directory.Exists(from) || Directory.Exists(target)) return installedId;

            Directory.Move(from, target);
            var oldJson = Path.Combine(target, installedId + ".json");
            var newJson = Path.Combine(target, Path.GetFileName(target) + ".json");
            if (!File.Exists(oldJson)) return Path.GetFileName(target);

            var text = File.ReadAllText(oldJson)
                .Replace($"\"id\": \"{installedId}\"", $"\"id\": \"{Path.GetFileName(target)}\"");
            File.WriteAllText(newJson, text);
            if (!string.Equals(newJson, oldJson, StringComparison.OrdinalIgnoreCase)) File.Delete(oldJson);
            return Path.GetFileName(target);
        }
        catch (Exception ex)
        {
            Log.Warn("改实例名失败：" + ex.Message);
            return installedId;
        }
    }

    private static string SanitizeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Where(c => !invalid.Contains(c)).ToArray()).Trim();
        return cleaned.Length == 0 ? "instance" : cleaned;
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        Close(false);
    }
}
