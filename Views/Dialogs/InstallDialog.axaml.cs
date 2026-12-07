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
        PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
        };
        Opened += async (_, _) => await LoadManifestAsync();
        Closed += (_, _) => _cts?.Cancel();
    }

    public static async Task<bool> ShowAsync(Window? owner, int presetLoader = 0, string? presetMcVersion = null)
    {
        if (owner is null) return false;
        var dialog = new InstallDialog();
        if (presetLoader >= 0 && presetLoader < dialog.LoaderBox.ItemCount) dialog.LoaderBox.SelectedIndex = presetLoader;
        dialog._presetMcVersion = presetMcVersion;
        return await dialog.ShowDialog<bool>(owner);
    }

    private string? _presetMcVersion;

    private async Task LoadManifestAsync()
    {
        StatusText.Text = "正在拉版本清单…";
        try
        {
            _manifest = await LauncherApp.I.Downloads.GetVersionManifestAsync(false, CancellationToken.None);
            ApplyFilter();
            StatusText.Text = $"一共 {_manifest.Count} 个版本，慢慢挑。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "获取版本清单失败：" + ex.Message;
            HintText.Text = "网断了？重开这个窗口再试试";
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
            SelectedText.Text = "还没选版本";
            InstallButton.IsEnabled = false;
            return;
        }

        SelectedText.Text = $"Minecraft {_selected.Id}";
        SelectedSub.Text = $"{_selected.DisplayType} · 发布于 {_selected.ReleaseTime.ToLocalTime():yyyy-MM-dd}";
        InstallButton.IsEnabled = !_busy;
    }

    private async void Install_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;

        // 选择事件偶尔没赶上时兜底：直接看列表当前项/第一项
        _selected ??= VersionList.SelectedItem as RemoteVersion ?? (VersionList.ItemsSource as System.Collections.IEnumerable)?.Cast<RemoteVersion>().FirstOrDefault();
        if (_selected is null)
        {
            StatusText.Text = "先挑一个版本再装。";
            return;
        }
        var remote = _selected;

        // PCL 列表里这些先占位：还没接自动化安装
        if (LoaderBox.SelectedIndex is 1 or 4 or 8 or 9)
        {
            var names = new[] { "OptiFine", "", "", "", "Cleanroom", "", "", "", "LabyMod", "LiteLoader" };
            var name = names[LoaderBox.SelectedIndex];
            StatusText.Text = $"{name} 还没接自动化安装：去官网下安装器装好，版本会出现在左边列表里。";
            HintText.Text = "只接入了原版 / Forge / NeoForge / Fabric / Legacy Fabric / Quilt";
            return;
        }

        InstallButton.Content = "正在安装…";
        HintText.Text = "正在下载，点「取消」可以停掉";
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
                StatusText.Text = p.Stage + (string.IsNullOrEmpty(p.Detail) ? "" : " · " + p.Detail);
                HintText.Text = $"正在安装 {(int)(p.Fraction * 100)}%，点「取消」可以停掉";
            });
        });

        try
        {
            if (LoaderBox.SelectedIndex > 0)
            {
                StatusText.Text = "先把原版装上…";
                await app.Downloads.EnsureVanillaAsync(remote.Id, app.MinecraftDir, progress, _cts.Token);

                string installed;
                switch (LoaderBox.SelectedIndex)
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
                _busy = false;
                Close(true);
                return;
            }

            await app.Downloads.InstallVanillaAsync(remote, app.MinecraftDir, progress, _cts.Token);
            task.Done();
            app.Versions.Refresh();
            StatusText.Text = $"装好了：Minecraft {remote.Id}";
            _busy = false;
            Close(true);
        }
        catch (OperationCanceledException)
        {
            task.Cancelled();
            StatusText.Text = "取消了，没装成。";
        }
        catch (Exception ex)
        {
            task.Fail(ex.Message);
            StatusText.Text = "安装失败：" + ex.Message;
            Log.Error(ex, "安装原版失败");
        }
        finally
        {
            _busy = false;
            InstallButton.IsEnabled = true;
            InstallButton.Content = "开始安装";
            HintText.Text = "任务会写进下载页的任务列表";
        }
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        Close(false);
    }
}
