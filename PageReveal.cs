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

        // onetake 那套思路：入场用弹簧而不是线性缓动，元素带一点回弹地归位
        var step = mode == "fancy" ? 44 : 28;
        var offsetY = mode == "fancy" ? 12.0 : 7.0;
        var stagger = step / 1000.0;
        var settle = 0.5;

        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            var transform = new TranslateTransform(0, offsetY);
            target.RenderTransform = transform;
            target.Opacity = 0;

            var delay = i * stagger;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            var start = DateTime.UtcNow.AddSeconds(delay);
            timer.Tick += (_, _) =>
            {
                var elapsed = (DateTime.UtcNow - start).TotalSeconds;
                if (elapsed < 0) return;

                var spring = Spring(elapsed);
                target.Opacity = Math.Clamp(spring, 0, 1);
                transform.Y = offsetY * (1 - spring);

                if (elapsed >= settle)
                {
                    target.Opacity = 1;
                    transform.Y = 0;
                    timer.Stop();
                }
            };
            timer.Start();
        }
    }

    /// <summary>欠阻尼弹簧：略有过冲，收尾干净。</summary>
    private static double Spring(double t)
    {
        const double omega = 16.0;
        const double zeta = 0.62;
        var wd = omega * Math.Sqrt(1 - zeta * zeta);
        return 1 - Math.Exp(-zeta * omega * t) * (Math.Cos(wd * t) + zeta * omega / wd * Math.Sin(wd * t));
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
