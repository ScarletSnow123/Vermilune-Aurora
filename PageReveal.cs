using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Vermilune.Core;

namespace Vermilune.Avalonia;

/// <summary>切页后让页面里的内容一块块淡入，别整页硬切。</summary>
public static class PageReveal
{
    public static void Play(Control? content)
    {
        if (content is null) return;

        var mode = LauncherApp.I.Settings.AnimationMode;
        if (string.Equals(mode, "off", StringComparison.OrdinalIgnoreCase))
        {
            Clear(content);
            return;
        }

        var targets = Collect(content, mode == "fancy" ? 18 : 10);
        if (targets.Count == 0)
        {
            targets.Add(content);
        }

        var step = mode == "fancy" ? 42 : 26;
        var duration = mode == "fancy" ? TimeSpan.FromMilliseconds(300) : TimeSpan.FromMilliseconds(200);
        var offsetY = mode == "fancy" ? 10.0 : 6.0;

        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            var transform = new TranslateTransform(0, offsetY);
            target.RenderTransform = transform;
            target.Opacity = 0;

            var delay = TimeSpan.FromMilliseconds(i * step);
            var index = i;
            var scale = 1.0;
            var eased = new CubicEaseOut();

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            var start = DateTime.UtcNow + delay;
            timer.Tick += (_, _) =>
            {
                var elapsed = (DateTime.UtcNow - start).TotalMilliseconds;
                if (elapsed < 0) return;
                var progress = duration.TotalMilliseconds <= 0 ? 1 : Math.Clamp(elapsed / duration.TotalMilliseconds, 0, 1);
                var easedProgress = eased.Ease(progress);
                target.Opacity = easedProgress;
                transform.Y = offsetY * (1 - easedProgress);
                if (progress >= 1 || index < 0)
                {
                    target.Opacity = 1;
                    transform.Y = 0;
                    timer.Stop();
                }
            };
            timer.Start();
        }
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
        if (result.Count == 0)
        {
            if (content is Panel panel)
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

        // 单孩子容器（ScrollViewer、ContentControl、Border）继续往下找
        foreach (var child in ChildrenOf(control))
        {
            if (Find(child, result, limit, depth + 1)) return true;
        }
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
