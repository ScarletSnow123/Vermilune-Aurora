using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views.Dialogs;

public partial class UpdateDialog : Window
{
    private UpdateInfo? _info;

    public UpdateDialog()
    {
        InitializeComponent();
        UiMotion.AttachDialog(this);
        WindowDragHelper.Enable(this);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }

    public static UpdateDialog Create(UpdateInfo info)
    {
        var dialog = new UpdateDialog { _info = info };
        // 文案短一点，像随口提醒
        dialog.TitleText.Text = $"有新版本 {info.Version} 了";
        dialog.BodyText.Text = "前往「更多」页面下载。";
        return dialog;
    }

    /// <summary>贴在主窗口左上方弹出，不是模态；看完自己关。</summary>
    public static UpdateDialog? ShowNotification(Window? owner, UpdateInfo info)
    {
        if (owner is null) return null;
        var dialog = Create(info);
        dialog.Show(owner);
        try
        {
            var pos = owner.PointToScreen(new Point(76, 56));
            dialog.Position = new PixelPoint((int)pos.X, (int)pos.Y);
        }
        catch { }
        return dialog;
    }

    private void Open_Click(object? sender, RoutedEventArgs e)
    {
        if (_info is { Url.Length: > 0 })
        {
            try { Shell.OpenUrl(_info.Url); } catch { }
        }
        Close();
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
