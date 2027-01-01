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
            dialog.DialogSubtitle.Text = $"安装 {LoaderNames[dialog._loaderIndex]}，选择版本与安装位置。";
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
        StatusText.Text = "等会儿，在拉版本清单…";
        try
        {
            _manifest = await LauncherApp.I.Downloads.GetVersionManifestAsync(false, CancellationToken.None);
            ApplyFilter();
            if (!string.IsNullOrWhiteSpace(_presetMcVersion))
            {
                var match = (VersionList.ItemsSource as System.Collections.IEnumerable)?.Cast<RemoteVersion>()
                    .FirstOrDefault(v => v.Id == _presetMcVersion);
                if (match is not null) VersionList.SelectedItem = match;
            }
            StatusText.Text = $"共 {_manifest.Count} 个版本。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "版本清单没拉到：" + ex.Message;
            HintText.Text = "检查网络后重试。";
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

        VersionList.ItemsSource = items;
        CountText.Text = $"{items.Count} 个版本";
        if (items.Count > 0 && (_selected is null || !items.Contains(_selected))) VersionList.SelectedIndex = 0;
        InstallButton.IsEnabled = items.Count > 0 && !_busy;
    }

    private void Version_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        _selected = VersionList.SelectedItem as RemoteVersion;
        if (_selected is null)
        {
            SelectedText.Text = "未选择版本";
            InstallButton.IsEnabled = false;
            return;
        }

        SelectedText.Text = $"Minecraft {_selected.Id}";
        SelectedSub.Text = $"{_selected.DisplayType}，{_selected.ReleaseTime.ToLocalTime():yyyy-MM-dd} 发布";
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
            StatusText.Text = "先挑个版本啊。";
            return;
        }
        var remote = _selected;

        // PCL 列表里这些先占位：还没接自动化安装
        if (_loaderIndex is 1 or 4 or 8 or 9)
        {
            var name = LoaderNames[_loaderIndex];
            StatusText.Text = $"{name} 不支持自动安装，请从官网下载；安装后将显示在左侧列表。";
            HintText.Text = "自动安装仅支持原版、Forge、NeoForge、Fabric、Legacy Fabric、Quilt。";
            return;
        }

        InstallButton.Content = "装着…";
        HintText.Text = "下载中，可点击「算了」停止。";
        var app = LauncherApp.I;

        _busy = true;
        InstallButton.IsEnabled = false;
        InstallBar.Value = 0;
        _cts = new CancellationTokenSource();
        var task = TaskCenter.Begin($"装 Minecraft {remote.Id}");
        var progress = new Progress<DownloadProgress>(p =>
        {
            task.Report(p);
            Dispatcher.UIThread.Post(() =>
            {
                InstallBar.Value = p.Fraction * 100;
                StatusText.Text = p.Stage + (string.IsNullOrEmpty(p.Detail) ? "" : "，" + p.Detail);
                HintText.Text = $"安装进度 {(int)(p.Fraction * 100)}%，可点击「算了」停止。";
            });
        });

        try
        {
            if (_loaderIndex > 0)
            {
                StatusText.Text = "先把原版装上…";
                await app.Downloads.EnsureVanillaAsync(remote.Id, _mcDir, progress, _cts.Token);

                string installed;
                switch (_loaderIndex)
                {
                    case 5:
                        StatusText.Text = "在加 Fabric…";
                        installed = await app.Downloads.InstallFabricAsync(remote.Id, null, _mcDir, progress, _cts.Token);
                        break;
                    case 6:
                        StatusText.Text = "在加 Legacy Fabric…";
                        installed = await app.Downloads.InstallLegacyFabricAsync(remote.Id, null, _mcDir, progress, _cts.Token);
                        break;
                    case 2:
                    {
                        StatusText.Text = "翻 Forge 版本…";
                        var forge = await app.Forge.GetVersionsAsync(remote.Id, _cts.Token);
                        var pick = forge.FirstOrDefault(v => v.Recommended) ?? forge.FirstOrDefault();
                        if (pick is null) throw new InvalidOperationException("这个版本没有能用的 Forge");
                        await app.EnsureJavaAsync();
                        var java = app.Java.All.OrderByDescending(j => j.Major).FirstOrDefault();
                        if (java is null) throw new InvalidOperationException("找不到能用的 Java，先装一个");
                        installed = await app.Forge.InstallAsync(remote.Id, pick.ForgeVersion, _mcDir, java.Path, progress, _cts.Token);
                        break;
                    }
                    case 3:
                    {
                        StatusText.Text = "翻 NeoForge 版本…";
                        var neo = await app.Forge.GetNeoForgeVersionsAsync(remote.Id, _cts.Token);
                        var pick = neo.FirstOrDefault(v => v.Latest) ?? neo.FirstOrDefault();
                        if (pick is null) throw new InvalidOperationException("这个版本没有能用的 NeoForge");
                        await app.EnsureJavaAsync();
                        var java = app.Java.All.OrderByDescending(j => j.Major).FirstOrDefault();
                        if (java is null) throw new InvalidOperationException("找不到能用的 Java，先装一个");
                        installed = await app.Forge.InstallNeoForgeAsync(remote.Id, pick.ForgeVersion, _mcDir, java.Path, progress, _cts.Token);
                        break;
                    }
                    case 7:
                    {
                        StatusText.Text = "翻 Quilt 版本…";
                        var quilt = await app.Quilt.GetVersionsAsync(remote.Id, _cts.Token);
                        var pick = quilt.FirstOrDefault(v => v.Latest) ?? quilt.FirstOrDefault();
                        if (pick is null) throw new InvalidOperationException("这个版本没有能用的 Quilt");
                        await app.EnsureJavaAsync();
                        var java = app.Java.All.OrderByDescending(j => j.Major).FirstOrDefault();
                        if (java is null) throw new InvalidOperationException("找不到能用的 Java，先装一个");
                        installed = await app.Quilt.InstallAsync(remote.Id, pick.ForgeVersion, _mcDir, java.Path, progress, _cts.Token);
                        break;
                    }
                    default:
                        throw new InvalidOperationException("这加载器我不认识");
                }

                installed = ApplyInstanceName(installed);
                task.Done();
                app.Versions.Refresh();
                StatusText.Text = $"装好了：{installed}";
                _busy = false;
                Close(true);
                return;
            }

            await app.Downloads.InstallVanillaAsync(remote, _mcDir, progress, _cts.Token);
            task.Done();
            app.Versions.Refresh();
            StatusText.Text = $"装好了：Minecraft {remote.Id}";
            _busy = false;
            Close(true);
        }
        catch (OperationCanceledException)
        {
            task.Cancelled();
            StatusText.Text = "算了算了，没装上。";
        }
        catch (Exception ex)
        {
            task.Fail(ex.Message);
            StatusText.Text = "没装成：" + ex.Message;
            Log.Error(ex, "安装原版失败");
        }
        finally
        {
            _busy = false;
            InstallButton.IsEnabled = true;
            InstallButton.Content = "开装";
            HintText.Text = "可在下载页查看进度。";
        }
    }

    private async void BrowseDir_Click(object? sender, RoutedEventArgs e)
    {
        var owner = TopLevel.GetTopLevel(this);
        if (owner is null) return;
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new global::Avalonia.Platform.Storage.FolderPickerOpenOptions
        {
            Title = "挑个 Minecraft 游戏目录",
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
