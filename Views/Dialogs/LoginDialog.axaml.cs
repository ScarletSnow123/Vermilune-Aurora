using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views.Dialogs;

/// <summary>
/// 微软设备码登录窗。生产流程已内联进 AccountDialog；这里保留给调试截图和单独调用。
/// </summary>
public partial class LoginDialog : Window
{
    private readonly CancellationTokenSource _cts = new();
    private string _verificationUri = "https://www.microsoft.com/link";
    private bool _completed;
    private bool _closed;
    private bool _hasCode;

    public LoginDialog()
    {
        InitializeComponent();
        UiMotion.AttachDialog(this);
        WindowDragHelper.Enable(this);
        Opened += async (_, _) => await RunAsync();
        Closed += (_, _) =>
        {
            _closed = true;
            if (!_completed) _cts.Cancel();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || _completed) return;
            e.Handled = true;
            Cancel_Click(this, new RoutedEventArgs());
        };
    }

    public static async Task<bool> ShowAsync(Window? owner)
    {
        if (owner is null) return false;
        var dialog = new LoginDialog();
        return await dialog.ShowDialog<bool>(owner);
    }

    private async Task RunAsync()
    {
        CodeText.Text = "------";
        CopyButton.IsEnabled = false;
        OpenPageButton.IsEnabled = false;
        StatusText.Text = "正在获取设备码…";

        var deviceCode = new Progress<DeviceCodeInfo>(code =>
        {
            if (_closed || _completed) return;
            _hasCode = true;
            if (!string.IsNullOrWhiteSpace(code.UserCode)) CodeText.Text = code.UserCode;
            if (!string.IsNullOrWhiteSpace(code.VerificationUri)) _verificationUri = code.VerificationUri;
            CopyButton.IsEnabled = true;
            OpenPageButton.IsEnabled = true;
            StatusText.Text = "设备码已获取，等待浏览器确认。";
        });
        var status = new Progress<string>(_ =>
        {
            if (_closed || _completed) return;
            StatusText.Text = "等待浏览器确认。";
        });

        try
        {
            var profile = await LauncherApp.I.Auth.LoginMicrosoftAsync(deviceCode, status, _cts.Token);
            var account = new AccountSettings();
            AccountService.ApplyProfile(account, profile);
            account.Type = "microsoft";
            LauncherApp.I.RememberAccount(account);
            LauncherApp.I.Save();
            LauncherApp.I.RaiseSettingsChanged();
            _completed = true;
            StatusText.Text = "已登录：" + profile.Name;
            Close(true);
        }
        catch (OperationCanceledException)
        {
            if (!_closed) StatusText.Text = "已取消。";
        }
        catch (Exception ex)
        {
            if (!_closed) StatusText.Text = "登录失败：" + ex.Message;
        }
    }

    private async void Copy_Click(object? sender, RoutedEventArgs e)
    {
        if (!_hasCode) return;
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                StatusText.Text = "复制失败：剪贴板不可用。";
                return;
            }
            await clipboard.SetTextAsync(CodeText.Text ?? "");
            StatusText.Text = "已复制设备码。";
        }
        catch (Exception ex) { StatusText.Text = "复制失败：" + ex.Message; }
    }

    private void OpenPage_Click(object? sender, RoutedEventArgs e)
    {
        if (!_hasCode) return;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = _verificationUri, UseShellExecute = true });
            StatusText.Text = "已打开登录页。";
        }
        catch (Exception ex) { StatusText.Text = "无法打开登录页：" + ex.Message; }
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e)
    {
        _cts.Cancel();
        Close(false);
    }
}
