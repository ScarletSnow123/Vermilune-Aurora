using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views.Dialogs;

/// <summary>
/// 账户对话框：看当前是谁，换离线号、登微软、登外置皮肤站、退出登录。
/// 所有操作点完就落盘，没有「保存」按钮；报错都写在窗口里的红字，不再弹第二个窗。
/// </summary>
public partial class AccountDialog : Window
{
    private bool _busy;
    private bool _closed;
    private bool _changed;

    public AccountDialog()
    {
        InitializeComponent();
        UiMotion.AttachDialog(this);
        // 密码框遮成「●」，在代码里设免得 XAML 编译器和 char 较劲。
        YggPasswordBox.PasswordChar = '\u25CF';
        WindowDragHelper.Enable(this);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !_busy)
            {
                e.Handled = true;
                Close(_changed);
            }
        };
        // 离线昵称框里回车 = 直接换号，省得再去摸鼠标。
        OfflineNameBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                ApplyOffline();
            }
        };
        Opened += (_, _) =>
        {
            RefreshCurrent();
            ClearMessages();
        };
        Closed += (_, _) => _closed = true;
    }

    /// <summary>模态打开；返回 true 表示账号动过了，调用方可以顺手刷新一下界面。</summary>
    public static async Task<bool> ShowAsync(Window? owner)
    {
        if (owner is null) return false;
        var dialog = new AccountDialog();
        return await dialog.ShowDialog<bool>(owner);
    }

    // ================= 顶部：当前账号 =================

    private void RefreshCurrent()
    {
        var account = LauncherApp.I.Settings.Account;
        var name = string.IsNullOrWhiteSpace(account.Name) ? "Player" : account.Name;

        CurrentTypeText.Text = TypeLabel(account);
        CurrentNameText.Text = name;

        var detail = "皮肤模型：" + SkinModelLabel(account);
        if (!string.IsNullOrWhiteSpace(account.Uuid)) detail += "，UUID " + ShortUuid(account.Uuid);
        if (!string.IsNullOrWhiteSpace(account.CapeUrl)) detail += "，有披风";
        CurrentDetailText.Text = detail;
        SavedDetailText.Text = $"{name}（{TypeLabel(account)}），{detail}";

        LogoutButton.IsEnabled = account.IsOnline && !_busy;
        OfflineNameBox.Text = account.IsOnline ? "" : name;

        if (account.IsYggdrasil)
        {
            YggServerBox.Text = account.YggdrasilServer;
            YggUserBox.Text = account.YggdrasilLoginName;
        }
        else if (string.IsNullOrWhiteSpace(YggServerBox.Text))
        {
            // 跟 WPF 版一样，地址先帮忙填好，省得每次找。
            YggServerBox.Text = YggdrasilService.DefaultServer;
        }
    }

    private static string TypeLabel(AccountSettings account) =>
        account.IsMicrosoft ? "微软" :
        account.IsYggdrasil ? "外置" :
        account.IsNide ? "通行证" : "离线";

    private static string SkinModelLabel(AccountSettings account) =>
        string.Equals(account.SkinModel, "slim", StringComparison.OrdinalIgnoreCase) ? "纤细" : "经典";

    private static string ShortUuid(string uuid)
    {
        var compact = uuid.Replace("-", "");
        return compact.Length <= 8 ? compact : compact[..8] + "…";
    }

    // ================= 离线账号 =================

    private void Offline_Click(object? sender, RoutedEventArgs e) => ApplyOffline();

    private void ApplyOffline()
    {
        if (_busy) return;
        ClearMessages();

        var name = (OfflineNameBox.Text ?? "").Trim();
        if (!AccountService.IsValidOfflineName(name))
        {
            SetError(string.IsNullOrWhiteSpace(name)
                ? "名字不能是空的，起一个吧。"
                : name.Length > 64
                    ? "名字不能这么长，64 个字符封顶。"
                    : "名字里夹了控制字符，换一个吧。");
            OfflineNameBox.Focus();
            return;
        }

        // 1.20.3 起游戏端只认 16 个字符，提前拦住，别等启动才报错。
        var mcVersion = LauncherApp.I.CurrentVersion?.MinecraftVersion ?? "";
        if (Version.TryParse(mcVersion, out var version) && version >= new Version(1, 20, 3) && name.Length > 16)
        {
            SetError("1.20.3 以后最多 16 个字符，这名字塞不进去。");
            return;
        }

        var account = new AccountSettings
        {
            Type = "offline",
            Name = name,
            Uuid = AccountService.OfflineUuid(name)
        };
        LauncherApp.I.RememberAccount(account);
        LauncherApp.I.Save();
        LauncherApp.I.RaiseSettingsChanged();

        _changed = true;
        RefreshCurrent();
        SetStatus($"换好了，现在叫 {name}。");
    }

    // ================= 微软账号 =================

    private async void Microsoft_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;
        ClearMessages();
        SetBusy(true);
        try
        {
            // LoginDialog 自己会记住账号、保存并关窗，这边只负责刷新显示。
            var ok = await LoginDialog.ShowAsync(this);
            if (!ok) return; // 取消的话 LoginDialog 自己已经说过「取消了」，这边不啰嗦。

            _changed = true;
            RefreshCurrent();
            SetStatus("微软账号换好了，皮肤和披风会自己跟上。");
        }
        catch (Exception ex)
        {
            SetError("微软登录炸了：" + ex.Message);
        }
        finally
        {
            if (!_closed) SetBusy(false);
        }
    }

    // ================= 外置登录（Yggdrasil） =================

    private async void YggLogin_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;
        ClearMessages();

        var serverText = (YggServerBox.Text ?? "").Trim();
        var user = (YggUserBox.Text ?? "").Trim();
        var password = YggPasswordBox.Text ?? "";
        if (string.IsNullOrWhiteSpace(user))
        {
            SetError("用户名得填，邮箱也行。");
            YggUserBox.Focus();
            return;
        }
        if (string.IsNullOrEmpty(password))
        {
            SetError("密码呢？空着可进不去。");
            YggPasswordBox.Focus();
            return;
        }

        string server;
        try
        {
            server = YggdrasilService.NormalizeServer(serverText);
        }
        catch (Exception ex)
        {
            SetError(ex.Message);
            YggServerBox.Focus();
            return;
        }

        SetBusy(true);
        YggLoginButton.Content = "正在登…";
        try
        {
            var profile = await YggdrasilService.AuthenticateAsync(server, user, password);
            var account = new AccountSettings();
            YggdrasilService.Apply(account, profile);
            // 顺手把皮肤站上的皮肤、披风读下来，顶部那行才好显示。
            await YggdrasilService.UpdateTexturesAsync(account);
            LauncherApp.I.RememberAccount(account);
            LauncherApp.I.Save();
            LauncherApp.I.RaiseSettingsChanged();

            _changed = true;
            YggPasswordBox.Text = "";
            RefreshCurrent();
            SetStatus(profile.Characters.Count > 1
                ? $"登进去了：{profile.Name}。皮肤站里有 {profile.Characters.Count} 个角色，多角色选择这套还没搬，先用排头那个。"
                : $"登进去了：{profile.Name}。皮肤会自己去皮肤站拿。");
        }
        catch (OperationCanceledException)
        {
            SetError("等太久了，服务器没回话，再试一次。");
        }
        catch (Exception ex)
        {
            SetError("外置登录没成：" + ex.Message);
        }
        finally
        {
            if (!_closed)
            {
                YggLoginButton.Content = "登进去";
                SetBusy(false);
            }
        }
    }

    // ================= 退出登录 =================

    private void Logout_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;
        ClearMessages();

        var app = LauncherApp.I;
        var current = app.Settings.Account;
        if (!current.IsOnline)
        {
            SetError("现在就是离线号，没什么可退的。");
            return;
        }

        // 当前账号连同令牌一起从已保存列表里摘掉，然后回到默认离线 Player。
        app.Settings.Accounts ??= new List<AccountSettings>();
        app.Settings.Accounts.RemoveAll(a =>
            string.Equals(a.Id, current.Id, StringComparison.OrdinalIgnoreCase));
        app.Settings.Account = new AccountSettings
        {
            Type = "offline",
            Name = "Player",
            Uuid = AccountService.OfflineUuid("Player")
        };
        app.Save();
        app.RaiseSettingsChanged();

        _changed = true;
        RefreshCurrent();
        SetStatus("退了，令牌清干净了，现在是默认离线 Player。");
    }

    // ================= 公共小工具 =================

    private void SetBusy(bool busy)
    {
        _busy = busy;
        OfflineButton.IsEnabled = !busy;
        MicrosoftButton.IsEnabled = !busy;
        YggLoginButton.IsEnabled = !busy;
        LogoutButton.IsEnabled = !busy && LauncherApp.I.Settings.Account.IsOnline;
        CloseButton.IsEnabled = !busy;
        FooterCloseButton.IsEnabled = !busy;
    }

    private void ClearMessages()
    {
        ErrorText.Text = "";
        ErrorText.IsVisible = false;
        ErrorNotice.IsVisible = false;
        StatusText.Text = "";
        StatusText.IsVisible = false;
        StatusNotice.IsVisible = false;
    }

    private void SetError(string message)
    {
        StatusText.IsVisible = false;
        StatusNotice.IsVisible = false;
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
        ErrorNotice.IsVisible = true;
    }

    private void SetStatus(string message)
    {
        ErrorText.IsVisible = false;
        ErrorNotice.IsVisible = false;
        StatusText.Text = message;
        StatusText.IsVisible = true;
        StatusNotice.IsVisible = true;
    }

    private void Tab_Checked(object? sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tag }) return;
        PanelSaved.IsVisible = tag == "saved";
        PanelMicrosoft.IsVisible = tag == "microsoft";
        PanelOffline.IsVisible = tag == "offline";
        PanelYgg.IsVisible = tag == "ygg";
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close(_changed);
}
