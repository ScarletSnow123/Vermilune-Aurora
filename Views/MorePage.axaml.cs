using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views;

public partial class MorePage : UserControl
{
    private string? _updateUrl;
    private bool _loaded;

    public MorePage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _loaded = true;
            Refresh();
            _ = RefreshUpdateLaterAsync();
        };
        // 页面是缓存复用的，Loaded 只触发一次；切回本页时重新读一遍版本与更新状态
        PropertyChanged += (_, change) =>
        {
            if (_loaded && change.Property == IsVisibleProperty && IsVisible)
            {
                Refresh();
                _ = RefreshUpdateLaterAsync();
            }
        };
    }

    private void Refresh()
    {
        var info = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var version = info ?? UpdateService.CurrentVersion;
        var plus = version.IndexOf('+');
        if (plus > 0) version = version[..plus];
        VersionText.Text = $"v{version}";
        RuntimeText.Text = $".NET {Environment.Version}，系统 {Environment.OSVersion.VersionString}";
        DataText.Text = AppPaths.DataDir;
        ExeText.Text = AppPaths.ExeDir;
        RefreshUpdate();
    }

    private void RefreshUpdate()
    {
        var update = (TopLevel.GetTopLevel(this) as MainWindow)?.LatestUpdate;
        if (update is null)
        {
            UpdateText.Text = "未发现新版本。";
            UpdateButton.IsVisible = false;
            _updateUrl = null;
        }
        else
        {
            UpdateText.Text = $"发现新版本 {update.Version}：{update.Title}";
            UpdateButton.IsVisible = true;
            UpdateButton.Content = update.CanSelfUpdate ? "更新" : "打开发布页";
            _updateUrl = update.Url;
        }
    }

    /// <summary>启动时的更新检查在后台跑，稍后补读一次更新行；只改更新行，不动状态槽，行高固定不会跳。</summary>
    private async Task RefreshUpdateLaterAsync()
    {
        await Task.Delay(2500);
        if (_loaded && IsVisible) RefreshUpdate();
    }

    private void OpenUpdate_Click(object? sender, RoutedEventArgs e)
    {
        var main = TopLevel.GetTopLevel(this) as MainWindow;
        if (main?.LatestUpdate is { } update)
        {
            main.ShowUpdateDialog(update);
            return;
        }
        if (string.IsNullOrWhiteSpace(_updateUrl)) return;
        try { Process.Start(new ProcessStartInfo { FileName = _updateUrl, UseShellExecute = true }); }
        catch (Exception ex) { StatusText.Text = "打开失败：" + ex.Message; }
    }

    private void OpenData_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            Process.Start(new ProcessStartInfo { FileName = AppPaths.DataDir, UseShellExecute = true });
        }
        catch (Exception ex) { StatusText.Text = "打开失败：" + ex.Message; }
    }

    private void OpenRepo_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "https://github.com/ScarletSnow123/Vermilune-Aurora",
                UseShellExecute = true
            });
        }
        catch (Exception ex) { StatusText.Text = "打开失败：" + ex.Message; }
    }

    private async void ExportDiagnostics_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button) button.IsEnabled = false;
        try
        {
            StatusText.Text = "正在打包诊断信息…";
            var target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                $"vermilune-diag-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
            var (path, files) = await Task.Run(() => DiagnosticsService.ExportAsync(null, target));
            StatusText.Text = $"已打包 {files} 个文件到 {path}";
        }
        catch (Exception ex) { StatusText.Text = "打包失败：" + ex.Message; }
        finally { if (sender is Button b) b.IsEnabled = true; }
    }
}
