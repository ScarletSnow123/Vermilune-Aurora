using System;
using System.Threading.Tasks;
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
        PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }

    public static UpdateDialog Create(UpdateInfo info)
    {
        var dialog = new UpdateDialog { _info = info };
        dialog.TitleText.Text = "有新版本 " + info.Version;
        dialog.VersionText.Text = "当前 " + UpdateService.CurrentVersion + " · 最新 " + info.Version;
        dialog.SummaryText.Text = string.IsNullOrWhiteSpace(info.Title)
            ? "检测到新版本，点下面的按钮去下载。"
            : info.Title;
        dialog.NotesText.Text = string.IsNullOrWhiteSpace(info.Notes)
            ? "这次没写更新说明。"
            : info.Notes.Trim();
        return dialog;
    }

    public static async Task ShowAsync(Window? owner, UpdateInfo info)
    {
        if (owner is null) return;
        await Create(info).ShowDialog(owner);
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
