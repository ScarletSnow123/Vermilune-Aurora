using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Vermilune.Core;

namespace Vermilune.Avalonia;

/// <summary>切页后让页面里的内容一块块淡入，别整页硬切。</summary>
public static class PageReveal
{
    private sealed class Item
    {
        public Control Target = null!;
        public TranslateTransform Transform = null!;
        public double Delay;
        public double OffsetY;
    }

    private static DispatcherTimer? _timer;
    private static List<Item> _items = new();
    private static DateTime _start;
    private static double _duration;

    /// <summary>启动时先压住首屏动画，等主窗口真正显示出来再播。</summary>
    public static bool SuppressNext { get; set; }

    public static bool ConsumeSuppress()
    {
        if (!SuppressNext) return false;
        SuppressNext = false;
        return true;
    }

    public static void Play(Control? content)
    {
        if (content is null) return;

        var mode = LauncherApp.I.Settings.AnimationMode;
        if (string.Equals(mode, "off", StringComparison.OrdinalIgnoreCase))
        {
            Stop();
            Clear(content);
            return;
        }

        var fancy = !string.Equals(mode, "smooth", StringComparison.OrdinalIgnoreCase);
        var targets = Collect(content, fancy ? 12 : 8);
        if (targets.Count == 0) targets.Add(content);

        Stop();

        // 一个计时器驱动全部元素，别再每个元素开一个 16ms 定时器
        var step = fancy ? 0.035 : 0.024;
        var offsetY = fancy ? 8.0 : 6.0;
        _duration = fancy ? 0.32 : 0.24;

        _items = new List<Item>(targets.Count);
        for (var i = 0; i < targets.Count; i++)
        {
            var control = targets[i];
            var transform = new TranslateTransform(0, offsetY);
            control.RenderTransform = transform;
            control.Opacity = 0;
            _items.Add(new Item
            {
                Target = control,
                Transform = transform,
                Delay = i * step,
                OffsetY = offsetY
            });
        }

        _start = DateTime.UtcNow;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += (_, _) => Step();
        _timer.Start();
    }

    private static void Step()
    {
        var elapsed = (DateTime.UtcNow - _start).TotalSeconds;
        var allDone = true;

        foreach (var item in _items)
        {
            var local = elapsed - item.Delay;
            if (local <= 0)
            {
                allDone = false;
                continue;
            }

            var t = Math.Clamp(local / _duration, 0, 1);
            var eased = 1 - Math.Pow(1 - t, 3); // easeOutCubic

            item.Target.Opacity = eased;
            item.Transform.Y = item.OffsetY * (1 - eased);

            if (t < 1) allDone = false;
            else
            {
                item.Target.Opacity = 1;
                item.Transform.Y = 0;
            }
        }

        if (allDone) Stop();
    }

    private static void Stop()
    {
        _timer?.Stop();
        _timer = null;
    }

    private static void Clear(Control content)
    {
        content.Opacity = 1;
        content.RenderTransform = null;
    }

    /// <summary>把页面拆成几大块：只剥单孩子的空壳，然后整块整块地淡入。</summary>
    private static List<Control> Collect(Control content, int limit)
    {
        var node = content;
        for (var depth = 0; depth < 6; depth++)
        {
            var kids = ChildrenOf(node).Where(c => c is not null && c.IsVisible).ToList();
            if (kids.Count == 1)
            {
                node = kids[0];
                continue;
            }
            if (kids.Count > 1)
            {
                // 页面主体：整列 / 整块一起进场，别只动画半边
                return kids.Take(limit).ToList();
            }
            break;
        }
        return new List<Control> { node };
    }
    private static IEnumerable<Control> ChildrenOf(Control control)
    {
        switch (control)
        {
            case ScrollViewer { Content: Control sc }:
                yield return sc;
                break;
            case ContentControl { Content: Control cc }:
                yield return cc;
                break;
            case Border { Child: Control bc }:
                yield return bc;
                break;
            case Panel panel:
                foreach (var child in panel.Children)
                    if (child is Control c) yield return c;
                break;
        }
    }
}
