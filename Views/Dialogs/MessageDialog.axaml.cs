using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Vermilune.Avalonia.Views.Dialogs;

public partial class MessageDialog : Window
{
    private bool _danger;

    public MessageDialog()
    {
        InitializeComponent();
        UiMotion.AttachDialog(this);
        WindowDragHelper.Enable(this);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close(false);
            }
        };
        // 危险确认默认落在「算了」上，普通提示落在「行」上，回车就能接着走。
        Opened += (_, _) =>
        {
            if (_danger && CancelButton.IsVisible) CancelButton.Focus();
            else OkButton.Focus();
        };
    }

    /// <summary>显示一个确认框；返回 true 表示点了确定。</summary>
    public static async Task<bool> ShowAsync(Window? owner, string title, string message,
        string okText = "确定", string cancelText = "取消", bool danger = false)
    {
        var dialog = new MessageDialog();
        dialog.TitleText.Text = title;
        dialog.BodyText.Text = message;
        dialog.BodyText.IsVisible = !string.IsNullOrWhiteSpace(message);
        dialog.OkButton.Content = okText;
        dialog.CancelButton.Content = cancelText;
        dialog.CancelButton.IsVisible = !string.IsNullOrEmpty(cancelText);
        dialog.KickerText.Text = danger ? "CONFIRM" : (string.IsNullOrEmpty(cancelText) ? "NOTICE" : "CONFIRM");
        if (danger)
        {
            dialog._danger = true;
            dialog.OkButton.Classes.Add("danger");
        }

        if (owner is null)
        {
            dialog.Show();
            return false;
        }

        var result = await dialog.ShowDialog<bool?>(owner);
        return result == true;
    }

    /// <summary>只有确定按钮的提示框。</summary>
    public static Task<bool> InfoAsync(Window? owner, string title, string message, string okText = "确定")
        => ShowAsync(owner, title, message, okText, "");

    private void Ok_Click(object? sender, RoutedEventArgs e) => Close(true);

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);
}
