using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Vermilune.Core;

/// <summary>
/// VoxLink CLI 的房间码联机封装。CLI 负责打洞、TURN 回退和本地桥接；
/// 它返回的 127.0.0.1 地址就是 Minecraft 要连接的地址。
/// </summary>
public sealed class VoxLinkService : IDisposable
{
    private Process? _process;
    private TaskCompletionSource<bool>? _ready;
    private bool _isHost;

    // 换 VoxLink 版本时把这三处一起改：版本号、哈希、下载地址。哈希来自官方 SHA256SUMS。
    public const string CliVersion = "1.0.4";
    private const string CliSha256 = "676AC61E08005F617DFCF6C6477A975D57D2FF1A6D085E11F5A5BC04D3B5C2B8";
    private const string CliUrl = "https://github.com/AUGUHDAR/VoxLink-app/releases/download/1.0.4/VoxLink-CLI-windows-amd64-v1.0.4.exe";
    private const string CliMirrorUrl = "https://ghproxy.net/https://github.com/AUGUHDAR/VoxLink-app/releases/download/1.0.4/VoxLink-CLI-windows-amd64-v1.0.4.exe";

    public bool IsRunning => _process is { HasExited: false };
    public bool IsHostRoom => _isHost;
    public string? RoomCode { get; private set; }
    public string? BridgeAddress { get; private set; }
    public string? Status { get; private set; }
    public string? LastError { get; private set; }
    public event Action? Changed;
    public event Action<string>? LogReceived;

    public string ToolDirectory => Path.Combine(AppPaths.DataDir, "Tools", "VoxLink");

    public async Task StartHostAsync(string roomName, int localPort,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var args = new[]
        {
            "room", "create",
            "--name", roomName,
            "--port", localPort.ToString(),
            "--client-tag", "Vermilune",
            "--events", "ndjson",
            "--timeout", "0"
        };
        await StartAsync(args, true, progress, ct);
    }

    public async Task JoinAsync(string code,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var args = new[]
        {
            "room", "join",
            "--code", code,
            "--modsync", "off",
            "--events", "ndjson",
            "--timeout", "0"
        };
        await StartAsync(args, false, progress, ct);
    }

    private async Task StartAsync(string[] args, bool host,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        Stop();
        RoomCode = null;
        BridgeAddress = null;
        LastError = null;
        Status = "正在准备";
        _isHost = host;
        var exe = await EnsureInstalledAsync(progress, ct);
        Directory.CreateDirectory(ToolDirectory);
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = ToolDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        _ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        process.OutputDataReceived += (_, e) => HandleLine(e.Data);
        process.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            LogReceived?.Invoke(e.Data);
        };
        process.Exited += (_, _) =>
        {
            if (ReferenceEquals(_process, process))
            {
                Status = "已停止";
                if (LastError is null) LastError = $"VoxLink 已退出，退出码 {process.ExitCode}";
                _ready?.TrySetException(new InvalidOperationException(LastError));
                Changed?.Invoke();
            }
        };
        if (!process.Start()) throw new InvalidOperationException("VoxLink CLI 启动失败。");
        _process = process;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await _ready.Task.WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            LastError = "VoxLink 连接超时，请检查网络或更换房间码。";
            Stop();
            throw new InvalidOperationException(LastError);
        }
        catch
        {
            Stop();
            throw;
        }
    }

    private void HandleLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        LogReceived?.Invoke(line);
        try
        {
            var node = JsonNode.Parse(line) as JsonObject;
            if (node is null) return;
            if (node["ok"]?.GetValue<bool>() == false)
            {
                var message = node["message"]?.GetValue<string>() ?? node["error"]?.GetValue<string>() ?? "VoxLink 返回错误，未提供原因。";
                if (message.Contains("forcibly closed", StringComparison.OrdinalIgnoreCase) ||
                    node["code"]?.GetValue<string>() == "NETWORK")
                    message = "VoxLink 服务端拒绝了该客户端（CLI 可能版本过旧或文件不完整；请删除 Tools\\VoxLink 中的旧文件后重试）。可改用 OpenFrp 或 FRP。\n原始错误：" + message;
                LastError = message;
                Status = "失败";
                _ready?.TrySetException(new InvalidOperationException(LastError));
                Changed?.Invoke();
                return;
            }
            var data = node["data"] as JsonObject;
            var dataRoom = data?["room"] as JsonObject;
            var dataCode = dataRoom?["code"]?.GetValue<string>() ?? dataRoom?["roomCode"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(dataCode))
            {
                RoomCode = dataCode;
                Status = "房间已创建";
                if (_isHost) _ready?.TrySetResult(true);
                Changed?.Invoke();
            }
            var eventName = node["event"]?.GetValue<string>();
            if (eventName == "session:state")
            {
                Status = node["state"]?.GetValue<string>() ?? Status;
                var room = node["room"] as JsonObject;
                var code = room?["code"]?.GetValue<string>() ?? room?["roomCode"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(code))
                {
                    RoomCode = code;
                    if (_isHost) _ready?.TrySetResult(true);
                }
                Changed?.Invoke();
            }
            else if (eventName == "conn:state")
            {
                var address = node["address"]?.GetValue<string>();
                var status = node["status"]?.GetValue<string>();
                if (status == "success" && !string.IsNullOrWhiteSpace(address))
                {
                    BridgeAddress = address;
                    Status = "已连接";
                    _ready?.TrySetResult(true);
                }
                else if (status == "failed")
                {
                    LastError = node["detail"]?.GetValue<string>() ?? "P2P 连接失败";
                    Status = "连接失败";
                }
                Changed?.Invoke();
            }
            else if (eventName == "net:log")
            {
                var state = node["msg"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(state)) LogReceived?.Invoke(state);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("解析 VoxLink 输出失败：" + ex.Message);
        }
    }

    /// <summary>本地 CLI 是不是当前版本（按官方 SHA256 校验，旧版或被改坏的都会判 false）。</summary>
    public static bool IsHelperValid(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length < 1_000_000) return false;
            using var stream = File.OpenRead(path);
            var hash = Convert.ToHexString(SHA256.HashData(stream));
            return string.Equals(hash, CliSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private async Task<string> EnsureInstalledAsync(IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var exe = Path.Combine(ToolDirectory, "voxlink-cli.exe");
        if (IsHelperValid(exe)) return exe;

        var hadOld = File.Exists(exe);
        if (hadOld) Log.Warn($"VoxLink CLI 不是 {CliVersion}（或文件不完整），准备重新下载");
        Directory.CreateDirectory(ToolDirectory);
        progress?.Report(new DownloadProgress { Stage = "正在下载 VoxLink", Detail = "voxlink-cli " + CliVersion });
        var temp = exe + ".new";
        Exception? last = null;
        foreach (var url in new[] { CliUrl, CliMirrorUrl })
        {
            try
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                await HttpService.DownloadFileAsync(url, temp, "", null, ct, 2);
                if (IsHelperValid(temp))
                {
                    File.Move(temp, exe, true);
                    return exe;
                }
                last = new InvalidOperationException("VoxLink CLI 校验失败，文件可能不完整。");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                last = ex;
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }

        // 下载失败时，旧版 CLI 能跑就先用着；服务端要是拒绝，错误提示里会说清楚。
        if (hadOld && File.Exists(exe))
        {
            Log.Warn("VoxLink CLI 更新失败，先用旧版：" + (last?.Message ?? ""));
            return exe;
        }
        throw new InvalidOperationException("VoxLink CLI 下载失败：" + (last?.Message ?? "原因未知"));
    }

    public void Stop()
    {
        var process = _process;
        _process = null;
        _ready = null;
        if (process is not null)
        {
            try { if (!process.HasExited) process.Kill(true); } catch { }
            try { process.Dispose(); } catch { }
        }
        RoomCode = null;
        BridgeAddress = null;
        Status = "已停止";
        Changed?.Invoke();
    }

    public void Dispose() => Stop();
}
