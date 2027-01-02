using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views.Dialogs;

public partial class UpdateDialog : Window
{
    private UpdateInfo? _info;
    private bool _updating;

    public UpdateDialog()
    {
        InitializeComponent();
        UiMotion.AttachDialog(this);
        WindowDragHelper.Enable(this);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !_updating) Close();
        };
    }

    public static UpdateDialog Create(UpdateInfo info)
    {
        var dialog = new UpdateDialog { _info = info };
        dialog.TitleText.Text = $"新版本 {info.Version}";
        dialog.BodyText.Text = info.CanSelfUpdate
            ? "可直接在启动器内下载更新，完成后会自动重启。"
            : "从 GitHub 获取安装包与更新说明。";
        dialog.UpdateButton.IsVisible = info.CanSelfUpdate;
        dialog.OpenButton.Content = info.CanSelfUpdate ? "打开发布页" : "打开更新页面";
        return dialog;
    }

    /// <summary>贴在主窗口左上方弹出，不是模态；看完自己关。</summary>
    public static UpdateDialog? ShowNotification(Window? owner, UpdateInfo info)
    {
        if (owner is null) return null;
        var dialog = Create(info);
        dialog.Show(owner);
        try
        {
            var pos = owner.PointToScreen(new Point(76, 56));
            dialog.Position = new PixelPoint((int)pos.X, (int)pos.Y);
        }
        catch { }
        return dialog;
    }

    private async void Update_Click(object? sender, RoutedEventArgs e)
    {
        if (_info is null || !_info.CanSelfUpdate || _updating) return;
        _updating = true;
        UpdateButton.IsEnabled = false;
        OpenButton.IsEnabled = false;
        CloseButton.IsEnabled = false;
        UpdateProgress.IsVisible = true;
        UpdateProgress.Value = 0;
        UpdateStatus.IsVisible = true;
        UpdateStatus.Text = "正在下载更新…";
        try
        {
            Directory.CreateDirectory(UpdateInstaller.UpdateDirectory);
            var newExe = Path.Combine(UpdateInstaller.UpdateDirectory, "Vermilune_Aurora.exe");
            try
            {
                if (File.Exists(newExe)) File.Delete(newExe);
                if (File.Exists(newExe + ".part")) File.Delete(newExe + ".part");
            }
            catch { }

            var progress = new Progress<double>(p =>
            {
                UpdateProgress.Value = p * 100;
                UpdateStatus.Text = $"正在下载更新… {(int)Math.Round(p * 100)}%";
            });
            await UpdateService.DownloadUpdateAsync(_info, newExe, progress, default);

            UpdateProgress.Value = 100;
            UpdateStatus.Text = "下载完成，正在重启并安装更新…";
            var target = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(target)) target = Path.Combine(AppPaths.ExeDir, "Vermilune_Aurora.exe");
            UpdateInstaller.Launch(newExe, target!);
            await Task.Delay(500);
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            _updating = false;
            UpdateButton.IsEnabled = true;
            OpenButton.IsEnabled = true;
            CloseButton.IsEnabled = true;
            UpdateProgress.IsVisible = false;
            UpdateStatus.IsVisible = true;
            UpdateStatus.Text = "更新失败：" + ex.Message;
            Log.Warn("启动器内更新失败：" + ex.Message);
        }
    }

    private void Open_Click(object? sender, RoutedEventArgs e)
    {
        if (_updating) return;
        if (_info is { Url.Length: > 0 })
        {
            try { Shell.OpenUrl(_info.Url); } catch { }
        }
        Close();
    }

    private void Close_Click(object? sender, RoutedEventArgs e)
    {
        if (_updating) return;
        Close();
    }
}
