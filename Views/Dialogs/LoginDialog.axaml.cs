using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views.Dialogs;

public partial class LoginDialog : Window
{
    private readonly CancellationTokenSource _cts = new();
    private string _verificationUri = "https://www.microsoft.com/link";
    private bool _completed;

    public LoginDialog()
    {
        InitializeComponent();
        PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
        };
        Opened += async (_, _) => await RunAsync();
        Closed += (_, _) => { if (!_completed) _cts.Cancel(); };
    }

    public static async Task<bool> ShowAsync(Window? owner)
    {
        if (owner is null) return false;
        var dialog = new LoginDialog();
        return await dialog.ShowDialog<bool>(owner);
    }

    private async Task RunAsync()
    {
        var deviceCode = new Progress<DeviceCodeInfo>(code =>
        {
            CodeText.Text = code.UserCode;
            if (!string.IsNullOrWhiteSpace(code.VerificationUri)) _verificationUri = code.VerificationUri;
            StatusText.Text = "码已经拿到了，去浏览器里输一下。";
        });
        var status = new Progress<string>(text => StatusText.Text = text);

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
            StatusText.Text = "登录成功，欢迎回来：" + profile.Name;
            Close(true);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "取消了。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "登录失败：" + ex.Message;
        }
    }

    private async void Copy_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null) await clipboard.SetTextAsync(CodeText.Text ?? "");
            StatusText.Text = "复制好了，去浏览器里粘贴。";
        }
        catch (Exception ex) { StatusText.Text = "复制失败：" + ex.Message; }
    }

    private void OpenPage_Click(object? sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo { FileName = _verificationUri, UseShellExecute = true }); }
        catch (Exception ex) { StatusText.Text = "打开失败：" + ex.Message; }
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e)
    {
        _cts.Cancel();
        Close(false);
    }
}
