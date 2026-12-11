using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace Vermilune.Avalonia.Views.Dialogs;

/// <summary>
/// 无边框窗口的拖动：只有按在空白/标题区域才拖窗口。
/// 按在按钮、列表、输入框、3D 预览这些控件上时不抢指针，否则按钮会点不动、拖拽会失效。
/// </summary>
public static class WindowDragHelper
{
    public static void Enable(Window window)
    {
        window.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(window).Properties.IsLeftButtonPressed) return;
            if (e.Source is Visual source && IsInteractive(source)) return;
            window.BeginMoveDrag(e);
        };
    }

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