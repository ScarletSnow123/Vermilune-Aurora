namespace Vermilune.Core;

/// <summary>
/// 界面动画帧率（Avalonia 版）。
/// Avalonia 由渲染器自行跟随显示器刷新率，不存在 WPF 的动画时钟上限，所以这里只保留设置项与读数，
/// 让与 WPF 版共享的 Core / 设置结构保持同一套 API。
/// </summary>
public static class AnimationFps
{
    public static int Ui { get; private set; } = 60;

    public static void Initialize(int fps)
    {
        Ui = fps == 30 ? 30 : 60;
    }
}