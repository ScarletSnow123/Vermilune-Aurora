namespace Vermilune.Core;

/// <summary>
/// 界面正在做动画（导航栏展开、页面切换等）时置位：
/// 动态壁纸这类后台渲染会主动让路，避免在动画的 200ms 里抢 UI 线程和合成资源。
/// </summary>
public static class UiAnimationGate
{
    private static int _count;

    public static bool Busy => System.Threading.Volatile.Read(ref _count) > 0;

    public static void Enter() => System.Threading.Interlocked.Increment(ref _count);

    public static void Exit() => System.Threading.Interlocked.Decrement(ref _count);
}
