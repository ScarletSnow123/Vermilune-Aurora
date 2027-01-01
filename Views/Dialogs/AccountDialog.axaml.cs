using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views.Dialogs;

/// <summary>
/// 账号对话框：看当前是谁，切换已保存账号，换离线号、登微软、登外置皮肤站、退出登录。
/// 所有操作点完就落盘，没有「保存」按钮；微软设备码登录也在这个窗里完成，报错都写在窗内状态槽。
/// </summary>
public partial class AccountDialog : Window
{
    private sealed class SavedAccountRow
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public string Detail { get; init; } = "";
        public bool IsCurrent { get; init; }
    }

    private bool _busy;
    private bool _closed;
    private bool _changed;
    private bool _msRunning;
    private bool _msHasCode;
    private string _msVerificationUri = "https://www.microsoft.com/link";
    private CancellationTokenSource? _msCts;

    public AccountDialog()
    {
        InitializeComponent();
        UiMotion.AttachDialog(this);
        // 密码框遮成「●」，在代码里设免得 XAML 编译器和 char 较劲。
        YggPasswordBox.PasswordChar = '\u25CF';
        WindowDragHelper.Enable(this);
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (_msRunning)
            {
                e.Handled = true;
                CancelMicrosoftLogin();
                return;
            }
            if (_busy) return;
            e.Handled = true;
            Close(_changed);
        };
        // 离线昵称框里回车 = 直接换号。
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
        Closed += (_, _) =>
        {
            _closed = true;
            try { _msCts?.Cancel(); } catch { }
        };
    }

    /// <summary>模态打开；返回 true 表示账号动过了，调用方可以顺手刷新一下界面。</summary>
    public static async Task<bool> ShowAsync(Window? owner)
    {
        if (owner is null) return false;
        var dialog = new AccountDialog();
        return await dialog.ShowDialog<bool>(owner);
    }

    // ================= 当前账号 / 已保存列表 =================

    private void RefreshCurrent()
    {
        var app = LauncherApp.I;
        var account = app.Settings.Account;
        var name = string.IsNullOrWhiteSpace(account.Name) ? "Player" : account.Name;

        CurrentTypeText.Text = TypeLabel(account);
        CurrentNameText.Text = name;
        CurrentDetailText.Text = DetailFor(account);

        if (_msRunning)
        {
            // 登录中不覆盖正在填的外置信息，也不动离线框。
            UpdateControls();
            return;
        }

        OfflineNameBox.Text = account.IsOnline ? "" : name;

        if (account.IsYggdrasil)
        {
            YggServerBox.Text = account.YggdrasilServer;
            YggUserBox.Text = account.YggdrasilLoginName;
        }
        else if (string.IsNullOrWhiteSpace(YggServerBox.Text))
        {
            YggServerBox.Text = YggdrasilService.DefaultServer;
        }

        UpdateSavedList(account);
        UpdateControls();
    }

    private static string DetailFor(AccountSettings account)
    {
        var detail = SkinModelLabel(account);
        if (!string.IsNullOrWhiteSpace(account.Uuid)) detail += "，UUID " + ShortUuid(account.Uuid);
        if (!string.IsNullOrWhiteSpace(account.CapeUrl)) detail += "，有披风";
        return detail;
    }

    private static string SavedDetailFor(AccountSettings account)
    {
        var detail = TypeLabel(account) + "，" + SkinModelLabel(account);
        if (!string.IsNullOrWhiteSpace(account.Uuid)) detail += "，UUID " + ShortUuid(account.Uuid);
        if (!string.IsNullOrWhiteSpace(account.CapeUrl)) detail += "，有披风";
        return detail;
    }

    private void UpdateSavedList(AccountSettings current)
    {
        var accounts = LauncherApp.I.Settings.Accounts ?? new List<AccountSettings>();
        var rows = new List<SavedAccountRow>();
        var hasCurrent = false;

        foreach (var account in accounts)
        {
            var isCurrent = IsSameAccount(account, current);
            if (isCurrent) hasCurrent = true;
            rows.Add(new SavedAccountRow
            {
                Id = account.Id ?? "",
                Name = string.IsNullOrWhiteSpace(account.Name) ? "Player" : account.Name,
                Detail = SavedDetailFor(account),
                IsCurrent = isCurrent
            });
        }

        // 当前账号还没写进已保存列表时，也给它留一行，保证列表里能看到自己。
        if (!hasCurrent)
        {
            rows.Insert(0, new SavedAccountRow
            {
                Id = current.Id ?? "",
                Name = string.IsNullOrWhiteSpace(current.Name) ? "Player" : current.Name,
                Detail = SavedDetailFor(current),
                IsCurrent = true
            });
        }

        SavedList.ItemsSource = rows;
        SavedCountText.Text = rows.Count.ToString();
        SavedEmptyText.IsVisible = rows.Count == 0;
    }

    private static bool IsSameAccount(AccountSettings a, AccountSettings b)
    {
        if (!string.IsNullOrEmpty(a.Id) && !string.IsNullOrEmpty(b.Id))
            return string.Equals(a.Id, b.Id, StringComparison.OrdinalIgnoreCase);
        if (!string.Equals(a.Type, b.Type, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase)) return false;
        return string.Equals(a.Uuid ?? "", b.Uuid ?? "", StringComparison.OrdinalIgnoreCase);
    }

    private void SavedAccount_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (sender is not Button { DataContext: SavedAccountRow row }) return;
        if (row.IsCurrent) return;

        ClearMessages();
        if (string.IsNullOrEmpty(row.Id))
        {
            SetError("切换失败：账号记录无效。");
            return;
        }

        if (!LauncherApp.I.SwitchAccount(row.Id))
        {
            SetError("切换失败：账号不存在。");
            return;
        }

        _changed = true;
        RefreshCurrent();
        SetStatus("已切换到 " + row.Name + "。");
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
                ? "昵称不能为空。"
                : name.Length > 64
                    ? "昵称最多 64 个字符。"
                    : "昵称含控制字符。");
            OfflineNameBox.Focus();
            return;
        }

        // 1.20.3 起游戏端只认 16 个字符，提前拦住，别等启动才报错。
        var mcVersion = LauncherApp.I.CurrentVersion?.MinecraftVersion ?? "";
        if (Version.TryParse(mcVersion, out var version) && version >= new Version(1, 20, 3) && name.Length > 16)
        {
            SetError("1.20.3 及以上最多 16 个字符。");
            OfflineNameBox.Focus();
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
        SetStatus("已切换到 " + name + "。");
    }

    // ================= 微软账号（设备码，内联） =================

    private async void Microsoft_Click(object? sender, RoutedEventArgs e)
    {
        if (_msRunning)
        {
            CancelMicrosoftLogin();
            return;
        }
        if (_busy) return;
        await RunMicrosoftLoginAsync();
    }

    private void CancelMicrosoftLogin()
    {
        try { _msCts?.Cancel(); } catch { }
    }

    private async Task RunMicrosoftLoginAsync()
    {
        ClearMessages();
        _msRunning = true;
        _msHasCode = false;
        _msVerificationUri = "https://www.microsoft.com/link";
        MsCodeText.Text = "------";
        _msCts = new CancellationTokenSource();
        _busy = true;
        UpdateControls();
        SetStatus("正在获取设备码…");

        var codeProgress = new Progress<DeviceCodeInfo>(code =>
        {
            if (_closed || !_msRunning) return;
            _msHasCode = true;
            if (!string.IsNullOrWhiteSpace(code.UserCode)) MsCodeText.Text = code.UserCode;
            if (!string.IsNullOrWhiteSpace(code.VerificationUri)) _msVerificationUri = code.VerificationUri;
            UpdateControls();
            SetStatus("设备码已获取，等待浏览器确认。");
        });
        var statusProgress = new Progress<string>(_ =>
        {
            if (_closed || !_msRunning) return;
            SetStatus("等待浏览器确认。");
        });

        try
        {
            var profile = await LauncherApp.I.Auth.LoginMicrosoftAsync(codeProgress, statusProgress, _msCts.Token);
            if (_closed) return;

            var account = new AccountSettings();
            AccountService.ApplyProfile(account, profile);
            account.Type = "microsoft";
            LauncherApp.I.RememberAccount(account);
            LauncherApp.I.Save();
            LauncherApp.I.RaiseSettingsChanged();

            _changed = true;
            _msRunning = false;
            _msHasCode = false;
            MsCodeText.Text = "------";
            RefreshCurrent();
            SetStatus("已登录：" + profile.Name);
        }
        catch (OperationCanceledException)
        {
            _msRunning = false;
            _msHasCode = false;
            MsCodeText.Text = "------";
            if (!_closed)
            {
                RefreshCurrent();
                SetStatus("已取消登录。");
            }
        }
        catch (Exception ex)
        {
            _msRunning = false;
            _msHasCode = false;
            MsCodeText.Text = "------";
            if (!_closed)
            {
                RefreshCurrent();
                SetError("登录失败：" + ex.Message);
            }
        }
        finally
        {
            _busy = false;
            _msRunning = false;
            _msHasCode = false;
            try { _msCts?.Dispose(); } catch { }
            _msCts = null;
            if (!_closed) UpdateControls();
        }
    }

    private async void MsCopy_Click(object? sender, RoutedEventArgs e)
    {
        if (!_msHasCode) return;
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                SetError("复制失败：剪贴板不可用。");
                return;
            }
            await clipboard.SetTextAsync(MsCodeText.Text ?? "");
            SetStatus("已复制设备码。");
        }
        catch (Exception ex) { SetError("复制失败：" + ex.Message); }
    }

    private void MsOpen_Click(object? sender, RoutedEventArgs e)
    {
        if (!_msHasCode) return;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = _msVerificationUri, UseShellExecute = true });
            SetStatus("已打开登录页。");
        }
        catch (Exception ex) { SetError("无法打开登录页：" + ex.Message); }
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
            SetError("请填写用户名或邮箱。");
            YggUserBox.Focus();
            return;
        }
        if (string.IsNullOrEmpty(password))
        {
            SetError("请填写密码。");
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

        _busy = true;
        YggLoginButton.Content = "登录中…";
        UpdateControls();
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
                ? $"已登录 {profile.Name}。该账号有 {profile.Characters.Count} 个角色，暂用第一个。"
                : $"已登录 {profile.Name}。");
        }
        catch (OperationCanceledException)
        {
            SetError("请求超时，请重试。");
        }
        catch (Exception ex)
        {
            SetError("外置登录失败：" + ex.Message);
        }
        finally
        {
            if (!_closed)
            {
                YggLoginButton.Content = "登录";
                _busy = false;
                UpdateControls();
            }
        }
    }

    // ================= 退出登录 =================

    private void Logout_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;
        ClearMessages();

        if (!LauncherApp.I.LogoutCurrentAccount())
        {
            SetError("当前是离线账号。");
            return;
        }

        _changed = true;
        RefreshCurrent();
        var current = LauncherApp.I.Settings.Account;
        var name = string.IsNullOrWhiteSpace(current.Name) ? "Player" : current.Name;
        SetStatus("已退出登录，当前账号：" + name + "。");
    }

    // ================= 公共小工具 =================

    private void UpdateControls()
    {
        var account = LauncherApp.I.Settings.Account;
        OfflineButton.IsEnabled = !_busy;
        YggLoginButton.IsEnabled = !_busy;
        LogoutButton.IsEnabled = !_busy && account.IsOnline;
        CloseButton.IsEnabled = !_busy;
        FooterCloseButton.IsEnabled = !_busy;
        TabSaved.IsEnabled = TabOffline.IsEnabled = TabYgg.IsEnabled = !_busy;
        TabMicrosoft.IsEnabled = _msRunning || !_busy;
        MicrosoftButton.IsEnabled = _msRunning || !_busy;
        MicrosoftButton.Content = _msRunning ? "取消登录" : "登录微软账号";
        MsCopyButton.IsEnabled = _msHasCode && (_msRunning || !_busy);
        MsOpenButton.IsEnabled = _msHasCode && (_msRunning || !_busy);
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

    // ================= 文案小工具 =================

    private static string TypeLabel(AccountSettings account) =>
        account.IsMicrosoft ? "微软" :
        account.IsYggdrasil ? "外置" :
        account.IsNide ? "通行证" : "离线";

    private static string SkinModelLabel(AccountSettings account) =>
        string.Equals(account.SkinModel, "slim", StringComparison.OrdinalIgnoreCase) ? "纤细模型" : "经典模型";

    private static string ShortUuid(string uuid)
    {
        var compact = uuid.Replace("-", "");
        return compact.Length <= 8 ? compact : compact[..8] + "…";
    }
}
