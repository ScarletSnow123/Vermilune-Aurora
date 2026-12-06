using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Vermilune.Avalonia.Views.Dialogs;

public partial class MessageDialog : Window
{
    public MessageDialog()
    {
        InitializeComponent();
        PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
        };
    }

    /// <summary>显示一个确认框；返回 true 表示点了确定。</summary>
    public static async Task<bool> ShowAsync(Window? owner, string title, string message,
        string okText = "行", string cancelText = "算了", bool danger = false)
    {
        var dialog = new MessageDialog();
        dialog.TitleText.Text = title;
        dialog.BodyText.Text = message;
        dialog.OkButton.Content = okText;
        dialog.CancelButton.Content = cancelText;
        dialog.CancelButton.IsVisible = !string.IsNullOrEmpty(cancelText);
        if (danger) dialog.OkButton.Classes.Add("danger");

        if (owner is null)
        {
            dialog.Show();
            return false;
        }

        var result = await dialog.ShowDialog<bool?>(owner);
        return result == true;
    }

    /// <summary>只有确定按钮的提示框。</summary>
    public static Task<bool> InfoAsync(Window? owner, string title, string message, string okText = "知道了")
        => ShowAsync(owner, title, message, okText, "");

    private void Ok_Click(object? sender, RoutedEventArgs e) => Close(true);

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);
}
