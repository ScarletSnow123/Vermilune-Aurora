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
        var step = fancy ? 0.04 : 0.026;
        var offsetY = fancy ? 10.0 : 6.0;
        _duration = fancy ? 0.42 : 0.30;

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

    /// <summary>找到一组值得逐条淡入的子元素：优先第一层容器里 3 个以上孩子的面板。</summary>
    private static List<Control> Collect(Control content, int limit)
    {
        var result = new List<Control>();
        Find(content, result, limit, 0);
        if (result.Count == 0 && content is Panel panel)
        {
            foreach (var child in panel.Children)
                if (child is Control control) result.Add(control);
        }
        return result;
    }

    private static bool Find(Control control, List<Control> result, int limit, int depth)
    {
        if (depth > 4) return false;

        var panels = new List<Panel>();
        if (control is Panel p) panels.Add(p);
        if (control is ContentControl { Content: Panel cp }) panels.Add(cp);
        if (control is ScrollViewer { Content: Panel sp }) panels.Add(sp);

        foreach (var panel in panels)
        {
            if (panel.Children.Count >= 3)
            {
                foreach (var child in panel.Children)
                {
                    if (child is Control c) result.Add(c);
                    if (result.Count >= limit) return true;
                }
                return result.Count > 0;
            }
        }

        foreach (var child in ChildrenOf(control))
            if (Find(child, result, limit, depth + 1)) return true;
        return false;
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
