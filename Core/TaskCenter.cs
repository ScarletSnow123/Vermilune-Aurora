using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Vermilune.Core;

public enum DownloadTaskState
{
    Running,
    Done,
    Failed,
    Cancelled
}

/// <summary>
/// 一个“下载任务”。进度由各安装流程通过 DownloadProgress 汇报，按阶段折算成只增不减的整体进度。
/// </summary>
public sealed class DownloadTaskItem : INotifyPropertyChanged, IDisposable
{
    private readonly CancellationTokenSource? _parent;
    private readonly CancellationTokenSource _cts;
    private readonly Stopwatch _watch = Stopwatch.StartNew();
    private readonly SynchronizationContext? _ctx;
    private readonly IProgress<DownloadProgress> _marshaled;
    private string _stage = "准备中";
    private string _detail = "";
    private double _progress;
    private double _speed;
    private long _lastBytes = -1;
    private long _lastTicks;
    private int _stageIndex;
    private string _lastStage = "";
    private DownloadTaskState _state = DownloadTaskState.Running;

    public DownloadTaskItem(string title, CancellationTokenSource? parent)
    {
        Title = title;
        StartedUtc = DateTime.UtcNow;
        _parent = parent;
        _cts = new CancellationTokenSource();
        _ctx = SynchronizationContext.Current;
        _marshaled = new Progress<DownloadProgress>(Apply);
    }

    public string Title { get; }
    public DateTime StartedUtc { get; }
    public DateTime? FinishedUtc { get; private set; }

    public string Stage => _stage;
    public string Detail => _detail;

    public DownloadTaskState State
    {
        get => _state;
        private set
        {
            if (!Set(ref _state, value)) return;
            Raise(nameof(IsRunning));
            Raise(nameof(CanCancel));
            Raise(nameof(StateText));
            Raise(nameof(PercentText));
            Raise(nameof(BarValue));
        }
    }

    public bool IsRunning => _state == DownloadTaskState.Running;
    public bool CanCancel => IsRunning && !_cts.IsCancellationRequested;
    public double Progress => _progress;

    public double BarValue => _state == DownloadTaskState.Done ? 100 : Math.Clamp(_progress * 100, 0, 100);

    public string PercentText => _state switch
    {
        DownloadTaskState.Done => "100%",
        DownloadTaskState.Failed => "",
        DownloadTaskState.Cancelled => "",
        _ => _progress > 0.005 ? $"{_progress * 100:0}%" : ""
    };

    public string StateText => _state switch
    {
        DownloadTaskState.Done => "已完成",
        DownloadTaskState.Failed => "失败",
        DownloadTaskState.Cancelled => "已取消",
        _ => DownloadGate.IsPaused ? "已暂停" : "进行中"
    };

    public string DetailLine => string.IsNullOrWhiteSpace(_detail) ? _stage : _stage + " · " + _detail;

    public string ElapsedText
    {
        get
        {
            var t = _watch.Elapsed;
            return t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} 分 {t.Seconds} 秒" : $"{t.TotalSeconds:0} 秒";
        }
    }

    public string SpeedText => _speed > 0 ? FormatSpeed(_speed) : "";

    public void Report(DownloadProgress progress) => _marshaled.Report(progress);

    private void Apply(DownloadProgress p)
    {
        // 迟到的汇报仍然更新阶段文字（避免任务结束时还停在“准备中”），但不再推进进度。
        if (!string.IsNullOrEmpty(p.Stage) && p.Stage != _lastStage)
        {
            if (IsRunning) _stageIndex++;
            _lastStage = p.Stage;
            _stage = p.Stage;
            Raise(nameof(Stage));
            Raise(nameof(DetailLine));
        }
        if (!string.IsNullOrEmpty(p.Detail) && p.Detail != _detail)
        {
            _detail = p.Detail;
            Raise(nameof(Detail));
            Raise(nameof(DetailLine));
        }
        if (!IsRunning) return;
        // 只有字节级进度（大于 1MB 的总量，例如 client.jar）才计算速度，避免把“3/12 个文件”当字节。
        var now = Environment.TickCount64;
        if (p.Total > 1_000_000)
        {
            if (_lastBytes >= 0 && _lastTicks > 0 && now > _lastTicks)
            {
                var bytes = p.Current - _lastBytes;
                var seconds = (now - _lastTicks) / 1000.0;
                if (bytes > 0 && seconds > 0.15)
                {
                    var instant = bytes / seconds;
                    _speed = _speed <= 0 ? instant : _speed * 0.7 + instant * 0.3;
                    Raise(nameof(SpeedText));
                }
            }
            _lastBytes = p.Current;
            _lastTicks = now;
        }
        else
        {
            _lastBytes = -1;
            if (_speed > 0) { _speed = 0; Raise(nameof(SpeedText)); }
        }

        Advance(p.Total > 0 ? p.Fraction : 0);
    }

    private void Advance(double fraction)
    {
        // 阶段内进度折算为 (阶段号 + 阶段百分比) / (阶段号 + 2)：整体只增不减，
        // 阶段切换时不会出现进度条倒退，最后一步由 Done() 拉到 100%。
        var raw = (_stageIndex + Math.Clamp(fraction, 0, 1)) / (_stageIndex + 2.0);
        if (raw <= _progress) return;
        _progress = Math.Min(raw, 0.99);
        Raise(nameof(Progress));
        Raise(nameof(BarValue));
        Raise(nameof(PercentText));
    }

    /// <summary>供界面定时器刷新“已用时间/速度/暂停状态”文本。</summary>
    public void RefreshClock()
    {
        Raise(nameof(ElapsedText));
        Raise(nameof(StateText));
        if (_speed > 0) Raise(nameof(SpeedText));
    }

    public void Cancel()
    {
        if (!IsRunning) return;
        // 安装流程用的是页面/窗口自己的 CancellationTokenSource，
        // 这里一并取消，任务列表里的“取消”才能真的中断下载。
        try { _parent?.Cancel(); } catch (ObjectDisposedException) { }
        try { _cts.Cancel(); } catch { }

        // 有些下载流程不观察 Token，光"请求取消"会一直停在 Running；
        // 这里直接把状态标成已取消，界面上的取消/清理才会真的生效。
        Finish(DownloadTaskState.Cancelled, "");
    }

    public void Done() => Finish(DownloadTaskState.Done, "");
    public void Cancelled() => Finish(DownloadTaskState.Cancelled, "");
    public void Fail(string message) => Finish(DownloadTaskState.Failed, message);

    private void Finish(DownloadTaskState state, string message)
    {
        void ApplyFinish()
        {
            if (_state != DownloadTaskState.Running) return;
            if (state == DownloadTaskState.Done) _progress = 1;
            if (!string.IsNullOrWhiteSpace(message)) _detail = message;
            State = state;
            FinishedUtc = DateTime.UtcNow;
            _watch.Stop();
            Raise(nameof(Detail));
            Raise(nameof(DetailLine));
            Raise(nameof(ElapsedText));
            _speed = 0;
            Raise(nameof(SpeedText));
        }

        if (_ctx is not null && SynchronizationContext.Current != _ctx) _ctx.Post(_ => ApplyFinish(), null);
        else ApplyFinish();
        TaskCenter.NotifyChanged();
    }

    public void Dispose() => _cts.Dispose();

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }

    private static string FormatSpeed(double bytesPerSecond)
    {
        var mb = bytesPerSecond / 1024 / 1024;
        if (mb >= 1) return $"{mb:0.0} MB/s";
        var kb = bytesPerSecond / 1024;
        return kb >= 1 ? $"{kb:0} KB/s" : $"{bytesPerSecond:0} B/s";
    }
}

/// <summary>
/// 全局任务中心：所有“看得见进度”的下载/安装都登记到这里，供主页任务条与任务列表窗口使用。
/// </summary>
public static class TaskCenter
{
    public static ObservableCollection<DownloadTaskItem> Tasks { get; } = new();

    private static SynchronizationContext? _ui;

    public static event Action? Changed;

    internal static void NotifyChanged()
    {
        if (_ui is not null && SynchronizationContext.Current != _ui)
        {
            _ui.Post(_ => Changed?.Invoke(), null);
            return;
        }
        Changed?.Invoke();
    }

    public static DownloadTaskItem Begin(string title, CancellationTokenSource? parent = null)
    {
        _ui ??= SynchronizationContext.Current;
        var item = new DownloadTaskItem(title, parent);
        Tasks.Insert(0, item);
        // 只保留最近的 30 条，避免长时间开着启动器时列表无限增长。
        if (Tasks.Count > 30)
        {
            for (var i = Tasks.Count - 1; i >= 0 && Tasks.Count > 30; i--)
                if (!Tasks[i].IsRunning) Tasks.RemoveAt(i);
        }
        NotifyChanged();
        return item;
    }

    public static int RunningCount => Tasks.Count(t => t.IsRunning);

    public static DownloadTaskItem? Current => Tasks.FirstOrDefault(t => t.IsRunning);

    public static bool HasRecentActivity =>
        Tasks.Any(t => t.IsRunning) ||
        Tasks.Any(t => t.FinishedUtc is { } done && (DateTime.UtcNow - done).TotalSeconds < 4);

    public static void CancelAll()
    {
        foreach (var task in Tasks.Where(t => t.IsRunning).ToList()) task.Cancel();
    }

    public static void ClearFinished()
    {
        foreach (var task in Tasks.Where(t => !t.IsRunning).ToList()) Tasks.Remove(task);
        NotifyChanged();
    }
}
