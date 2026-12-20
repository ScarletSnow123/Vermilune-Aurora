using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views;

public partial class MorePage : UserControl
{
    public MorePage()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            Refresh();
            await Task.Delay(2500);
            Refresh();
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

        var update = (TopLevel.GetTopLevel(this) as MainWindow)?.LatestUpdate;
        if (update is null)
        {
            UpdateText.Text = "已经最新了，或者还没查到。";
            UpdateButton.IsVisible = false;
            _updateUrl = null;
        }
        else
        {
            UpdateText.Text = $"有新版本 {update.Version} 了：{update.Title}";
            UpdateButton.IsVisible = true;
            _updateUrl = update.Url;
        }
    }

    private string? _updateUrl;

    private void OpenUpdate_Click(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_updateUrl)) return;
        try { Process.Start(new ProcessStartInfo { FileName = _updateUrl, UseShellExecute = true }); }
        catch (Exception ex) { StatusText.Text = "打不开：" + ex.Message; }
    }

    private void OpenData_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            Process.Start(new ProcessStartInfo { FileName = AppPaths.DataDir, UseShellExecute = true });
        }
        catch (Exception ex) { StatusText.Text = "打不开：" + ex.Message; }
    }

    private async void OpenDebug_Click(object? sender, RoutedEventArgs e)
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        await Dialogs.DebugDialog.ShowAsync(owner);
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
        catch (Exception ex) { StatusText.Text = "打不开：" + ex.Message; }
    }

    private async void ExportDiagnostics_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            StatusText.Text = "正在把诊断信息打个包…";
            var target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                $"vermilune-diag-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
            var (path, files) = await Task.Run(() => DiagnosticsService.ExportAsync(null, target));
            StatusText.Text = $"打包好了，{files} 个文件，放在 {path}";
        }
        catch (Exception ex) { StatusText.Text = "打包失败：" + ex.Message; }
    }
}
