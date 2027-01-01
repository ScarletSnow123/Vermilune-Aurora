using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Vermilune.Core;

namespace Vermilune.Avalonia;

/// <summary>
/// 提示条、队列角标和对话框统一的“弹出”节奏：淡入 + 轻缩放，默认模式带一点回弹。
/// 受设置里的动画模式控制：关 = 不动，流畅 = 短促，华丽 = 回弹。
/// </summary>
public static class UiMotion
{
    private sealed class Runner
    {
        public DispatcherTimer Timer = null!;
        public DateTime Start;
        public double Duration;
    }

    private static readonly Dictionary<Control, Runner> Active = new();

    private static string Mode
    {
        get
        {
            try { return LauncherApp.I?.Settings.AnimationMode ?? "smooth"; }
            catch { return "smooth"; }
        }
    }

    private static bool Off => string.Equals(Mode, "off", StringComparison.OrdinalIgnoreCase);
    private static bool Fancy => !string.Equals(Mode, "smooth", StringComparison.OrdinalIgnoreCase);

    private static double EaseOutCubic(double t) => 1 - Math.Pow(1 - t, 3);

    /// <summary>对话框显示前先把内容压成“小一号、往下一点、透明”，避免第一帧闪出完整尺寸。</summary>
    public static void AttachDialog(Window window)
    {
        if (window.Content is not Control root) return;

        if (!Off)
        {
            var (scale, move) = EnsureTransform(root, new RelativePoint(0.5, 0.5, RelativeUnit.Relative));
            var p = DialogPose();
            root.Opacity = 0;
            scale.ScaleX = scale.ScaleY = p.Scale;
            move.X = 0;
            move.Y = p.OffsetY;
        }

        window.Opened += (_, _) => PlayDialog(window);
        window.Closed += (_, _) => Stop(root);
    }

    public static void PlayDialog(Window window)
    {
        if (window.Content is not Control root) return;

        if (Off)
        {
            Stop(root);
            root.Opacity = 1;
            root.RenderTransform = null;
            return;
        }

        var (scale, move) = EnsureTransform(root, new RelativePoint(0.5, 0.5, RelativeUnit.Relative));
        var p = DialogPose();
        root.Opacity = 0;
        scale.ScaleX = scale.ScaleY = p.Scale;
        move.X = 0;
        move.Y = p.OffsetY;

        Run(root, p.Duration, t =>
        {
            var eased = EaseOutCubic(t);
            var s = p.Scale + (1 - p.Scale) * eased + p.Bump * Math.Sin(Math.PI * t);
            scale.ScaleX = scale.ScaleY = s;
            move.Y = p.OffsetY * (1 - eased);
            root.Opacity = eased;
        });
    }

    /// <summary>右上角新来的提示条：从右上角弹出来（透明度渐变仍交给现有绑定/过渡）。</summary>
    public static void PopToast(Control target)
    {
        if (Off)
        {
            target.RenderTransform = null;
            return;
        }

        var (scale, move) = EnsureTransform(target, new RelativePoint(1, 0, RelativeUnit.Relative));
        var fancy = Fancy;
        var from = fancy ? 0.86 : 0.96;
        var offsetY = fancy ? -10.0 : -4.0;
        var bump = fancy ? 0.022 : 0.0;
        var duration = fancy ? 0.28 : 0.16;

        scale.ScaleX = scale.ScaleY = from;
        move.X = 0;
        move.Y = offsetY;

        Run(target, duration, t =>
        {
            var eased = EaseOutCubic(t);
            var s = from + (1 - from) * eased + bump * Math.Sin(Math.PI * t);
            scale.ScaleX = scale.ScaleY = s;
            move.Y = offsetY * (1 - eased);
        });
    }

    /// <summary>“+N”队列角标：从右侧小弹一下，别只是淡入。</summary>
    public static void PopChip(Control target)
    {
        if (Off)
        {
            target.RenderTransform = null;
            return;
        }

        var (scale, move) = EnsureTransform(target, new RelativePoint(1, 0.5, RelativeUnit.Relative));
        var fancy = Fancy;
        var from = fancy ? 0.68 : 0.9;
        var bump = fancy ? 0.08 : 0.0;
        var duration = fancy ? 0.26 : 0.15;

        scale.ScaleX = scale.ScaleY = from;
        move.X = 0;
        move.Y = 0;

        Run(target, duration, t =>
        {
            var eased = EaseOutCubic(t);
            var s = from + (1 - from) * eased + bump * Math.Sin(Math.PI * t);
            scale.ScaleX = scale.ScaleY = s;
        });
    }

    private static (double Duration, double Scale, double OffsetY, double Bump) DialogPose()
        => Fancy ? (0.26, 0.90, 10.0, 0.014) : (0.15, 0.97, 4.0, 0.0);

    private static (ScaleTransform Scale, TranslateTransform Move) EnsureTransform(Control target, RelativePoint origin)
    {
        target.RenderTransformOrigin = origin;
        if (target.RenderTransform is TransformGroup group &&
            group.Children.Count >= 2 &&
            group.Children[0] is ScaleTransform scale &&
            group.Children[1] is TranslateTransform move)
        {
            return (scale, move);
        }

        scale = new ScaleTransform(1, 1);
        move = new TranslateTransform(0, 0);
        var created = new TransformGroup();
        created.Children.Add(scale);
        created.Children.Add(move);
        target.RenderTransform = created;
        return (scale, move);
    }

    private static void Run(Control target, double duration, Action<double> apply)
    {
        Stop(target);

        var runner = new Runner { Start = DateTime.UtcNow, Duration = duration };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        runner.Timer = timer;

        timer.Tick += (_, _) =>
        {
            if (!Active.TryGetValue(target, out var current) || !ReferenceEquals(current, runner))
            {
                timer.Stop();
                return;
            }

            var t = Math.Clamp((DateTime.UtcNow - runner.Start).TotalSeconds / duration, 0, 1);
            apply(t);
            if (t >= 1) Stop(target);
        };

        Active[target] = runner;
        apply(0);
        timer.Start();
    }

    private static void Stop(Control target)
    {
        if (!Active.TryGetValue(target, out var runner)) return;
        runner.Timer.Stop();
        Active.Remove(target);
    }
}
