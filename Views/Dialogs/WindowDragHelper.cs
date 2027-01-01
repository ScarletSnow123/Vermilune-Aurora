using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Vermilune.Avalonia.Views.Dialogs;

/// <summary>
/// 无边框弹窗的窗口行为：拖动、四条边/四角缩放、双击标题栏或按钮最大化/还原。
/// 按在按钮、列表、输入框、3D 预览这些控件上时不抢指针。
/// </summary>
public static class WindowDragHelper
{
    public static void Enable(Window window)
    {
        window.CanResize = true;
        if (double.IsNaN(window.MinWidth) || window.MinWidth <= 0)
            window.MinWidth = Math.Min(double.IsNaN(window.Width) ? 520 : window.Width, 520);
        if (double.IsNaN(window.MinHeight) || window.MinHeight <= 0)
            window.MinHeight = Math.Min(double.IsNaN(window.Height) ? 360 : window.Height, 360);

        // 先把关闭按钮旁边插入一个最大化/还原按钮，再给内容套上边缘缩放手柄
        var maxButton = AddMaximizeButton(window);
        var resizeRoot = WrapWithResizeGrips(window);
        var content = resizeRoot?.Children.Count > 0 ? resizeRoot.Children[0] as Control : null;
        var normalMargin = content?.Margin ?? default;

        void UpdateMaximizedState()
        {
            var maximized = window.WindowState == WindowState.Maximized;
            if (content is not null) content.Margin = maximized ? default : normalMargin;
            if (resizeRoot is not null)
                foreach (var child in resizeRoot.Children)
                    if (child is Control { Name: "DialogResizeGrip" } grip) grip.IsVisible = !maximized;
            if (maxButton is not null)
            {
                maxButton.Content = maximized ? "▣" : "□";
                ToolTip.SetTip(maxButton, maximized ? "还原" : "最大化");
                AutomationProperties.SetName(maxButton, maximized ? "还原" : "最大化");
            }
        }

        window.PropertyChanged += (_, e) =>
        {
            if (e.Property.Name == nameof(Window.WindowState)) UpdateMaximizedState();
        };
        window.Opened += (_, _) => UpdateMaximizedState();

        window.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(window).Properties.IsLeftButtonPressed) return;
            var pos = e.GetPosition(window);
            var sourceVisual = e.Source as Visual;

            // 边框 10px 也算缩放热区（透明阴影区里的点击也能碰到窗口，不必精确压在手柄上）
            if (window.WindowState != WindowState.Maximized &&
                sourceVisual?.FindAncestorOfType<Button>(includeSelf: true) is null)
            {
                const double zone = 10;
                var cw = window.ClientSize.Width;
                var ch = window.ClientSize.Height;
                if (cw > 0 && ch > 0 && (pos.X <= zone || pos.X >= cw - zone || pos.Y <= zone || pos.Y >= ch - zone))
                {
                    var west = pos.X <= zone;
                    var east = pos.X >= cw - zone;
                    var north = pos.Y <= zone;
                    var south = pos.Y >= ch - zone;
                    var edge = north && west ? WindowEdge.NorthWest
                        : north && east ? WindowEdge.NorthEast
                        : south && west ? WindowEdge.SouthWest
                        : south && east ? WindowEdge.SouthEast
                        : north ? WindowEdge.North
                        : south ? WindowEdge.South
                        : west ? WindowEdge.West
                        : WindowEdge.East;
                    window.BeginResizeDrag(edge, e);
                    e.Handled = true;
                    return;
                }
            }

            if (sourceVisual is not null && IsInteractive(sourceVisual)) return;

            // 顶部标题区域双击最大化/还原；其余空白处仍然可以按住拖动窗口
            if (e.ClickCount == 2 && pos.Y <= 72)
            {
                ToggleMaximize(window);
                e.Handled = true;
                return;
            }
            if (window.WindowState == WindowState.Maximized) return;
            window.BeginMoveDrag(e);
        };
    }

    private static Button? AddMaximizeButton(Window window)
    {
        var close = window.GetLogicalDescendants().OfType<Button>()
            .FirstOrDefault(b => b.Name == "CloseButton" || b.Content is string s && (s == "×" || s == "关闭"));
        if (close?.Parent is not Panel parent) return null;

        var button = new Button
        {
            Classes = { "v2Icon" },
            Content = "□",
            FontSize = 14,
            VerticalAlignment = close.VerticalAlignment,
            HorizontalAlignment = close.HorizontalAlignment,
        };
        ToolTip.SetTip(button, "最大化");
        AutomationProperties.SetName(button, "最大化");
        button.Click += (_, _) => ToggleMaximize(window);

        var index = parent.Children.IndexOf(close);
        var stack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = close.VerticalAlignment,
            HorizontalAlignment = close.HorizontalAlignment,
            Margin = close.Margin,
        };
        Grid.SetColumn(stack, Grid.GetColumn(close));
        Grid.SetRow(stack, Grid.GetRow(close));
        parent.Children.Remove(close);
        close.Margin = default;
        parent.Children.Insert(Math.Clamp(index, 0, parent.Children.Count), stack);
        stack.Children.Add(button);
        stack.Children.Add(close);
        return button;
    }

    private static Grid? WrapWithResizeGrips(Window window)
    {
        if (window.Content is not Control content) return null;
        if (content is Grid { Name: "DialogResizeRoot" }) return null;

        var root = new Grid { Name = "DialogResizeRoot" };
        window.Content = null;
        // UiMotion 在 AttachDialog 里先把原内容根设成透明并挂上缩放变换；换成外层容器后动画只作用于新根，
        // 旧内容必须恢复可见，否则整个弹窗会“打开但看不见”。
        content.Opacity = 1;
        content.RenderTransform = null;
        root.Children.Add(content);

        void Grip(WindowEdge edge, StandardCursorType cursor, HorizontalAlignment ha, VerticalAlignment va,
                  double width, double height)
        {
            var grip = new Border
            {
                Name = "DialogResizeGrip",
                Width = width,
                Height = height,
                HorizontalAlignment = ha,
                VerticalAlignment = va,
                Margin = new Thickness(ha == HorizontalAlignment.Left ? 10 : 0, va == VerticalAlignment.Top ? 10 : 0,
                    ha == HorizontalAlignment.Right ? 10 : 0, va == VerticalAlignment.Bottom ? 10 : 0),
                Background = new SolidColorBrush(Color.FromArgb(1, 255, 255, 255)),
                Cursor = new Cursor(cursor),
                ZIndex = 10,
            };
            grip.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(window).Properties.IsLeftButtonPressed) return;
                window.BeginResizeDrag(edge, e);
                e.Handled = true;
            };
            root.Children.Add(grip);
        }

        // 四条边
        Grip(WindowEdge.North, StandardCursorType.SizeNorthSouth, HorizontalAlignment.Stretch, VerticalAlignment.Top, double.NaN, 6);
        Grip(WindowEdge.South, StandardCursorType.SizeNorthSouth, HorizontalAlignment.Stretch, VerticalAlignment.Bottom, double.NaN, 6);
        Grip(WindowEdge.West, StandardCursorType.SizeWestEast, HorizontalAlignment.Left, VerticalAlignment.Stretch, 6, double.NaN);
        Grip(WindowEdge.East, StandardCursorType.SizeWestEast, HorizontalAlignment.Right, VerticalAlignment.Stretch, 6, double.NaN);
        // 四个角
        Grip(WindowEdge.NorthWest, StandardCursorType.TopLeftCorner, HorizontalAlignment.Left, VerticalAlignment.Top, 14, 14);
        Grip(WindowEdge.NorthEast, StandardCursorType.TopRightCorner, HorizontalAlignment.Right, VerticalAlignment.Top, 14, 14);
        Grip(WindowEdge.SouthWest, StandardCursorType.BottomLeftCorner, HorizontalAlignment.Left, VerticalAlignment.Bottom, 14, 14);
        Grip(WindowEdge.SouthEast, StandardCursorType.BottomRightCorner, HorizontalAlignment.Right, VerticalAlignment.Bottom, 14, 14);

        window.Content = root;
        return root;
    }

    private static void ToggleMaximize(Window window)
        => window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private static bool IsInteractive(Visual source)
        => source.FindAncestorOfType<Button>(includeSelf: true) is not null
           || source.FindAncestorOfType<ListBox>(includeSelf: true) is not null
           || source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null
           || source.FindAncestorOfType<TextBox>(includeSelf: true) is not null
           || source.FindAncestorOfType<ComboBox>(includeSelf: true) is not null
           || source.FindAncestorOfType<ComboBoxItem>(includeSelf: true) is not null
           || source.FindAncestorOfType<CheckBox>(includeSelf: true) is not null
           || source.FindAncestorOfType<RadioButton>(includeSelf: true) is not null
           || source.FindAncestorOfType<Slider>(includeSelf: true) is not null
           || source.FindAncestorOfType<ScrollViewer>(includeSelf: true) is not null
           || source.FindAncestorOfType<Controls.SkinPreview3D>(includeSelf: true) is not null;
}
