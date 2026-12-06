namespace Vermilune.Core;

/// <summary>
/// 全局下载闸门：任务列表里的“暂停”就是关掉它。
/// 传输在每个分块之间检查闸门，暂停时保留 .part 文件，继续后按 Range 从断点续传。
/// </summary>
public static class DownloadGate
{
    private static readonly object Sync = new();
    private static TaskCompletionSource<bool> _resume = Completed();
    private static volatile bool _paused;

    public static bool IsPaused => _paused;

    public static event Action? Changed;

    public static void Pause()
    {
        lock (Sync)
        {
            if (_paused) return;
            _paused = true;
            _resume = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        Changed?.Invoke();
    }

    public static void Resume()
    {
        TaskCompletionSource<bool>? pending;
        lock (Sync)
        {
            if (!_paused) return;
            _paused = false;
            pending = _resume;
        }
        pending.TrySetResult(true);
        Changed?.Invoke();
    }

    public static void Toggle()
    {
        if (_paused) Resume();
        else Pause();
    }

    /// <summary>暂停期间在这里等待；取消令牌触发时抛出 OperationCanceledException。</summary>
    public static async Task WaitIfPausedAsync(CancellationToken ct)
    {
        while (true)
        {
            Task wait;
            lock (Sync)
            {
                if (!_paused) return;
                wait = _resume.Task;
            }
            await wait.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    private static TaskCompletionSource<bool> Completed()
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        tcs.SetResult(true);
        return tcs;
    }
}
