using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views;

public partial class MultiplayerPage : UserControl
{
    private readonly List<string> _log = new();
    private readonly List<string> _versionIds = new();
    private CancellationTokenSource? _cts;
    private string _scheme = "server";
    private CancellationTokenSource? _frpCts;
    private CancellationTokenSource? _voxCts;
    private bool _frpBusy;
    private bool _voxBusy;
    private bool _initialized;

    public MultiplayerPage()
    {
        InitializeComponent();
        Loaded += (_, _) => Load();
        Unloaded += (_, _) => Detach();
        // 页面只挂一次、靠 IsVisible 切换：切回联机页时刷新实例下拉，保留当前选择
        PropertyChanged += OnPagePropertyChanged;
    }

    private LauncherApp App => LauncherApp.I;
    private MinecraftServerService Server => App.Server;

    private void OnPagePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.IsVisibleProperty && IsVisible) RefreshVersionBox(false);
    }

    private void OnVersionsChanged() => Dispatcher.UIThread.Post(() => RefreshVersionBox(false));

    private void RefreshVersionBox(bool force)
    {
        if (!_initialized || VersionBox is null) return;
        var versions = App.Initialized ? App.Versions.Versions : Array.Empty<VersionInfo>();
        var ids = versions.Select(v => v.Id).ToList();
        if (!force && ids.SequenceEqual(_versionIds))
        {
            if (VersionBox.SelectedItem is null && VersionBox.ItemCount > 0) VersionBox.SelectedIndex = 0;
            return;
        }

        var previousId = (VersionBox.SelectedItem as ServerTarget)?.Version.Id;
        var items = versions.Select(v => new ServerTarget(v)).ToList();
        _versionIds.Clear();
        _versionIds.AddRange(ids);
        VersionBox.ItemsSource = items;
        if (previousId is not null)
            VersionBox.SelectedItem = items.FirstOrDefault(t =>
                string.Equals(t.Version.Id, previousId, StringComparison.OrdinalIgnoreCase));
        if (VersionBox.SelectedItem is null && items.Count > 0) VersionBox.SelectedIndex = 0;
    }

    private void Load()
    {
        var settings = App.Settings;

        if (!_initialized)
        {
            _initialized = true;
            if (string.Equals(settings.FrpProvider, "custom", StringComparison.OrdinalIgnoreCase))
                FrpCustomRadio.IsChecked = true;
            else
                FrpOpenFrpRadio.IsChecked = true;
            VoxHostRadio.IsChecked = true;
        }

        PortBox.Text = settings.ServerPort.ToString();
        MemoryBox.Text = settings.ServerMemoryMb.ToString();

        RefreshVersionBox(true);

        FillIfEmpty(OpenFrpTokenBox, settings.OpenFrpToken);
        FillIfEmpty(OpenFrpTunnelBox, settings.OpenFrpTunnelId);
        FillIfEmpty(OpenFrpAddressBox, settings.OpenFrpAddress);
        FillIfEmpty(FrpServerBox, settings.FrpServer);
        FillIfEmpty(FrpTokenBox, settings.FrpToken);
        if (string.IsNullOrWhiteSpace(FrpPortBox.Text)) FrpPortBox.Text = settings.FrpServerPort.ToString();
        if (string.IsNullOrWhiteSpace(FrpRemotePortBox.Text)) FrpRemotePortBox.Text = settings.FrpRemotePort.ToString();
        if (string.IsNullOrWhiteSpace(VoxRoomNameBox.Text))
            VoxRoomNameBox.Text = App.CurrentVersion?.DisplayName ?? "Vermilune 房间";
        if (string.IsNullOrWhiteSpace(VoxPortBox.Text)) VoxPortBox.Text = settings.ServerPort.ToString();

        Detach();
        Server.LogReceived += OnLog;
        Server.Ready += OnReady;
        App.Frp.LogReceived += OnFrpLog;
        App.Vox.LogReceived += OnVoxLog;
        App.Vox.Changed += OnVoxChanged;
        App.VersionsChanged += OnVersionsChanged;

        UpdateScheme();
        UpdateFrpState();
        UpdateVoxState();
        StatusText.Text = Server.IsRunning
            ? "服务器运行中。"
            : App.Frp.IsRunning || App.Vox.IsRunning
                ? "中继或房间仍在运行，服务器已停止。"
                : "服务器未运行。";
    }

    private void Detach()
    {
        try
        {
            Server.LogReceived -= OnLog;
            Server.Ready -= OnReady;
        }
        catch { }
        try
        {
            App.Frp.LogReceived -= OnFrpLog;
            App.Vox.LogReceived -= OnVoxLog;
            App.Vox.Changed -= OnVoxChanged;
            App.VersionsChanged -= OnVersionsChanged;
        }
        catch { }
    }

    private static void FillIfEmpty(TextBox box, string? value)
    {
        if (string.IsNullOrWhiteSpace(box.Text)) box.Text = value ?? "";
    }

    private void OnLog(string line) => Dispatcher.UIThread.Post(() => Append(line));

    private void OnFrpLog(string line) => Dispatcher.UIThread.Post(() =>
    {
        Append(line);
        if (!App.Frp.IsRunning && !_frpBusy)
        {
            UpdateFrpState();
            if (App.Frp.LastError is { } error)
            {
                StatusText.Text = "FRP 中继已断开。";
                Log.Error("FRP 中继中断：" + error);
            }
        }
    });

    private void OnVoxLog(string line) => Dispatcher.UIThread.Post(() =>
    {
        Append(line);
        if (!App.Vox.IsRunning && !_voxBusy)
        {
            UpdateVoxState();
            if (App.Vox.LastError is { } error)
            {
                StatusText.Text = "VoxLink 房间已断开。";
                Log.Error("VoxLink 中断：" + error);
            }
        }
    });

    private void OnVoxChanged() => Dispatcher.UIThread.Post(UpdateVoxState);

    private void OnReady() => Dispatcher.UIThread.Post(() =>
    {
        StatusText.Text = $"已开服：本地 {Server.LocalAddress ?? "?"}" +
                          (string.IsNullOrEmpty(Server.PublicAddress) ? "" : $"，公网 {Server.PublicAddress}");
        VoxPortBox.Text = (Server.Port > 0 ? Server.Port : App.Settings.ServerPort).ToString();
        UpdateFrpState();
        UpdateVoxState();
    });

    private void Append(string line)
    {
        _log.Add(line);
        if (_log.Count > 400) _log.RemoveRange(0, _log.Count - 400);
        LogText.Text = string.Join(Environment.NewLine, _log);
    }

    // ===== 方案切换 =====

    private void Scheme_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;
        _scheme = tag;
        // 三张模式卡用普通按钮 + selected 类手动互斥，高亮与下方表单完全同步
        ModeServerButton.Classes.Set("selected", tag == "server");
        ModeFrpButton.Classes.Set("selected", tag == "frp");
        ModeVoxButton.Classes.Set("selected", tag == "vox");
        if (ServerPanel is null) return;
        UpdateScheme();
        UpdateFrpState();
        UpdateVoxState();
    }

    private void UpdateScheme()
    {
        if (ServerPanel is null) return;
        ServerPanel.IsVisible = _scheme == "server";
        FrpPanel.IsVisible = _scheme == "frp";
        VoxPanel.IsVisible = _scheme == "vox";
    }

    private void FrpProvider_Changed(object? sender, RoutedEventArgs e)
    {
        if (OpenFrpPanel is null || CustomFrpPanel is null || FrpStartButton is null) return;
        var custom = FrpCustomRadio.IsChecked == true;
        OpenFrpPanel.IsVisible = !custom;
        CustomFrpPanel.IsVisible = custom;
        if (!_frpBusy) UpdateFrpState();
    }

    private void VoxMode_Changed(object? sender, RoutedEventArgs e)
    {
        if (VoxHostPanel is null || VoxJoinPanel is null || VoxStartButton is null) return;
        var host = VoxHostRadio.IsChecked == true;
        VoxHostPanel.IsVisible = host;
        VoxJoinPanel.IsVisible = !host;
        VoxStartButton.Content = host ? "创建房间" : "加入房间";
        if (!_voxBusy) UpdateVoxState();
    }

    // ===== 自己开服 =====

    private async void Start_Click(object? sender, RoutedEventArgs e)
    {
        if (VersionBox.SelectedItem is not ServerTarget target)
        {
            StatusText.Text = "选择开服实例。";
            return;
        }

        if (!int.TryParse(PortBox.Text?.Trim(), out var port) || port is < 1 or > 65535)
        {
            StatusText.Text = "端口需为 1-65535。";
            return;
        }

        if (!int.TryParse(MemoryBox.Text?.Trim(), out var memory) || memory < 1024)
        {
            StatusText.Text = "内存至少 1024 MB。";
            return;
        }

        var eula = EulaCheck.IsChecked == true;
        if (!eula)
        {
            StatusText.Text = "需先同意 EULA。";
            return;
        }

        StartButton.IsEnabled = false;
        StatusText.Text = "正在准备服务端…";
        _log.Clear();
        LogText.Text = "暂无日志";
        _cts = new CancellationTokenSource();

        try
        {
            var task = TaskCenter.Begin($"开服 {target.Version.Id}");
            var progress = new Progress<DownloadProgress>(p =>
            {
                task.Report(p);
                Dispatcher.UIThread.Post(() => StatusText.Text = p.Stage + (string.IsNullOrEmpty(p.Detail) ? "" : "，" + p.Detail));
            });

            await App.Server.StartAsync(target.Version, memory, port, true,
                WhitelistCheck.IsChecked == true, progress, _cts.Token);
            task.Done();

            var settings = App.Settings;
            settings.ServerPort = port;
            settings.ServerMemoryMb = memory;
            App.Save();

            StopButton.IsEnabled = true;
            VoxPortBox.Text = port.ToString();
            StatusText.Text = $"已开服：本地 {Server.LocalAddress ?? "?"}";
            UpdateFrpState();
            UpdateVoxState();
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "已取消。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "开服失败：" + ex.Message;
            Log.Error(ex, "开服失败");
        }
        finally
        {
            StartButton.IsEnabled = true;
        }
    }

    private async void Stop_Click(object? sender, RoutedEventArgs e)
    {
        StopButton.IsEnabled = false;
        StatusText.Text = "正在停止服务器…";
        try
        {
            _cts?.Cancel();
            // 服都关了，中继和房间留着也没用，一起收掉。
            if (App.Frp.IsRunning) App.Frp.Stop();
            if (App.Vox.IsRunning) App.Vox.Stop();
            await Server.StopAsync();
            StatusText.Text = "服务器已停止。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "停止失败：" + ex.Message;
            Log.Error(ex, "关服失败");
        }
        finally
        {
            StopButton.IsEnabled = false;
            StartButton.IsEnabled = true;
            UpdateFrpState();
            UpdateVoxState();
        }
    }

    private async void Map_Click(object? sender, RoutedEventArgs e)
    {
        if (!int.TryParse(PortBox.Text?.Trim(), out var port) || port is < 1 or > 65535)
        {
            StatusText.Text = "端口需为 1-65535。";
            return;
        }

        StatusText.Text = "正在通过 UPnP 映射端口…";
        try
        {
            var (publicAddress, localAddress, status) = await App.Upnp.MapAsync(port, CancellationToken.None);
            StatusText.Text = status +
                              (string.IsNullOrEmpty(publicAddress) ? "" : "\n公网 " + publicAddress) +
                              (string.IsNullOrEmpty(localAddress) ? "" : "\n本地 " + localAddress);
        }
        catch (Exception ex)
        {
            StatusText.Text = "映射失败：" + ex.Message;
        }
    }

    // ===== FRP 中继 =====

    private string FrpAddress()
    {
        if (FrpCustomRadio.IsChecked == true)
        {
            var server = FrpServerBox.Text?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(server)) return "";
            var remote = FrpRemotePortBox.Text?.Trim() ?? "";
            return string.IsNullOrWhiteSpace(remote) ? server : server + ":" + remote;
        }
        return OpenFrpAddressBox.Text?.Trim() ?? "";
    }

    private string BuildFrpInfo()
    {
        if (!App.Frp.IsRunning) return "";
        var provider = FrpCustomRadio.IsChecked == true ? "自建 frps" : "OpenFrp";
        var address = FrpAddress();
        var localPort = Server.Port > 0 ? Server.Port : App.Settings.ServerPort;
        var head = string.IsNullOrWhiteSpace(address)
            ? $"{provider} 中继在线，地址看面板"
            : $"{provider} 中继在线，连接 {address}";
        return head + $"\n本机 127.0.0.1:{localPort} 已转发";
    }

    private void UpdateFrpState()
    {
        if (FrpStartButton is null || FrpStopButton is null || FrpInfoText is null) return;
        var running = App.Frp.IsRunning;
        FrpStartButton.IsEnabled = !running && !_frpBusy;
        FrpStopButton.IsEnabled = running && !_frpBusy;
        if (_frpBusy) return;

        var info = BuildFrpInfo();
        if (!string.IsNullOrWhiteSpace(info))
        {
            FrpInfoText.Text = info;
        }
        else if (App.Frp.LastError is { } error)
        {
            FrpInfoText.Text = "启动失败：" + error;
        }
        else
        {
            FrpInfoText.Text = "未启动";
        }
    }

    private async void StartFrp_Click(object? sender, RoutedEventArgs e)
    {
        if (_frpBusy) return;
        if (!Server.IsRunning)
        {
            StatusText.Text = "先开服再开始中继。";
            return;
        }

        var custom = FrpCustomRadio.IsChecked == true;
        var openFrpToken = OpenFrpTokenBox.Text?.Trim() ?? "";
        var openFrpTunnel = OpenFrpTunnelBox.Text?.Trim() ?? "";
        var frpServer = FrpServerBox.Text?.Trim() ?? "";
        var frpToken = FrpTokenBox.Text?.Trim() ?? "";
        if (!int.TryParse(FrpPortBox.Text?.Trim(), out var frpServerPort) || frpServerPort is < 1 or > 65535)
            frpServerPort = App.Settings.FrpServerPort;
        if (!int.TryParse(FrpRemotePortBox.Text?.Trim(), out var frpRemotePort) || frpRemotePort is < 1 or > 65535)
            frpRemotePort = App.Settings.FrpRemotePort;

        if (custom)
        {
            if (string.IsNullOrWhiteSpace(frpServer) || string.IsNullOrWhiteSpace(frpToken))
            {
                StatusText.Text = "填写 frps 地址和 Token。";
                return;
            }
        }
        else if (string.IsNullOrWhiteSpace(openFrpToken) || string.IsNullOrWhiteSpace(openFrpTunnel))
        {
            StatusText.Text = "填写 OpenFrp 访问密钥和隧道 ID。";
            return;
        }

        var settings = App.Settings;
        settings.UseFrp = true;
        settings.FrpProvider = custom ? "custom" : "openfrp";
        settings.OpenFrpToken = openFrpToken;
        settings.OpenFrpTunnelId = openFrpTunnel;
        settings.OpenFrpAddress = OpenFrpAddressBox.Text?.Trim() ?? "";
        settings.FrpServer = frpServer;
        settings.FrpServerPort = frpServerPort;
        settings.FrpToken = frpToken;
        settings.FrpRemotePort = frpRemotePort;
        App.Save();

        var localPort = Server.Port > 0 ? Server.Port : settings.ServerPort;
        _frpBusy = true;
        _frpCts = new CancellationTokenSource();
        UpdateFrpState();
        StatusText.Text = "正在连接 FRP 中继…";

        var task = TaskCenter.Begin(custom ? "FRP 中继（自建）" : "FRP 中继（OpenFrp）");
        var progress = new Progress<DownloadProgress>(p =>
        {
            task.Report(p);
            Dispatcher.UIThread.Post(() =>
                StatusText.Text = p.Stage + (string.IsNullOrEmpty(p.Detail) ? "" : "，" + p.Detail));
        });

        try
        {
            if (custom)
                await App.Frp.StartAsync(frpServer, frpServerPort, frpToken, localPort, frpRemotePort,
                    progress, _frpCts.Token);
            else
                await App.Frp.StartOpenFrpAsync(openFrpToken, openFrpTunnel, progress, _frpCts.Token);

            task.Done();
            StatusText.Text = "FRP 中继已启动。";
        }
        catch (OperationCanceledException)
        {
            task.Cancelled();
            StatusText.Text = "已取消。";
        }
        catch (Exception ex)
        {
            task.Fail(ex.Message);
            StatusText.Text = "FRP 启动失败。";
            FrpInfoText.Text = "启动失败：" + ex.Message;
            Log.Error(ex, "FRP 中继失败");
        }
        finally
        {
            _frpBusy = false;
            UpdateFrpState();
        }
    }

    private void StopFrp_Click(object? sender, RoutedEventArgs e)
    {
        if (_frpBusy) return;
        _frpBusy = true;
        try
        {
            _frpCts?.Cancel();
            App.Frp.Stop();
            StatusText.Text = "FRP 中继已停止。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "停止中继失败：" + ex.Message;
            Log.Error(ex, "停止 FRP 中继失败");
        }
        finally
        {
            _frpBusy = false;
            UpdateFrpState();
        }
    }

    // ===== VoxLink =====

    private string BuildVoxInfo()
    {
        var vox = App.Vox;
        if (!vox.IsRunning) return "";
        if (vox.IsHostRoom)
        {
            var port = Server.Port > 0 ? Server.Port : App.Settings.ServerPort;
            var head = string.IsNullOrWhiteSpace(vox.RoomCode) ? "等待房间号" : $"房间号 {vox.RoomCode}";
            return $"{head}；加入后连接 127.0.0.1:{port}";
        }
        if (!string.IsNullOrWhiteSpace(vox.BridgeAddress))
            return $"已加入房间，连接 {vox.BridgeAddress}";
        if (!string.IsNullOrWhiteSpace(vox.RoomCode))
            return $"房间号 {vox.RoomCode}，等待桥接地址";
        return string.IsNullOrWhiteSpace(vox.Status) ? "" : "VoxLink：" + vox.Status;
    }

    private void UpdateVoxState()
    {
        if (VoxStartButton is null || VoxStopButton is null || VoxInfoText is null) return;
        var vox = App.Vox;
        var running = vox.IsRunning;
        VoxStartButton.IsEnabled = !running && !_voxBusy;
        VoxStopButton.IsEnabled = running && !_voxBusy;
        if (_voxBusy) return;

        var info = BuildVoxInfo();
        if (!string.IsNullOrWhiteSpace(info))
        {
            VoxInfoText.Text = info;
        }
        else if (!string.IsNullOrWhiteSpace(vox.LastError))
        {
            VoxInfoText.Text = "启动失败：" + vox.LastError;
        }
        else
        {
            VoxInfoText.Text = "未创建";
        }
    }

    private async void StartVox_Click(object? sender, RoutedEventArgs e)
    {
        if (_voxBusy) return;
        var host = VoxHostRadio.IsChecked == true;
        var code = VoxCodeBox.Text?.Trim().ToUpperInvariant() ?? "";
        var localPort = Server.Port > 0 ? Server.Port : App.Settings.ServerPort;
        if (int.TryParse(VoxPortBox.Text?.Trim(), out var boxPort) && boxPort is >= 1 and <= 65535)
            localPort = boxPort;

        if (host)
        {
            if (!Server.IsRunning)
            {
                StatusText.Text = "先开服再创建房间。";
                return;
            }
        }
        else if (code.Length != 6)
        {
            StatusText.Text = "填写 6 位房间号。";
            return;
        }

        var roomName = VoxRoomNameBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(roomName)) roomName = "Vermilune 房间";

        _voxBusy = true;
        _voxCts = new CancellationTokenSource();
        UpdateVoxState();
        StatusText.Text = host ? "正在创建房间…" : "正在加入房间…";

        var task = TaskCenter.Begin(host ? "VoxLink 创建房间" : "VoxLink 加入房间");
        var progress = new Progress<DownloadProgress>(p =>
        {
            task.Report(p);
            Dispatcher.UIThread.Post(() =>
                StatusText.Text = p.Stage + (string.IsNullOrEmpty(p.Detail) ? "" : "，" + p.Detail));
        });

        try
        {
            if (host)
                await App.Vox.StartHostAsync(roomName, localPort, progress, _voxCts.Token);
            else
                await App.Vox.JoinAsync(code, progress, _voxCts.Token);

            task.Done();
            StatusText.Text = host ? "VoxLink 房间已创建。" : "已加入 VoxLink 房间。";
        }
        catch (OperationCanceledException)
        {
            task.Cancelled();
            StatusText.Text = "已取消。";
        }
        catch (Exception ex)
        {
            task.Fail(ex.Message);
            StatusText.Text = "VoxLink 启动失败。";
            VoxInfoText.Text = "启动失败：" + ex.Message;
            Log.Error(ex, "VoxLink 失败");
        }
        finally
        {
            _voxBusy = false;
            UpdateVoxState();
        }
    }

    private void StopVox_Click(object? sender, RoutedEventArgs e)
    {
        if (_voxBusy) return;
        _voxBusy = true;
        try
        {
            _voxCts?.Cancel();
            App.Vox.Stop();
            StatusText.Text = "VoxLink 房间已停止。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "停止房间失败：" + ex.Message;
            Log.Error(ex, "停止 VoxLink 失败");
        }
        finally
        {
            _voxBusy = false;
            UpdateVoxState();
        }
    }

    private sealed class ServerTarget
    {
        public ServerTarget(VersionInfo version) => Version = version;
        public VersionInfo Version { get; }
        public override string ToString()
            => $"{Version.Id}（{Version.MinecraftVersion}，{Version.LoaderBadge}）";
    }
}
