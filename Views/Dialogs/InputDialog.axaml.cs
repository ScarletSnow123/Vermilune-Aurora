using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Vermilune.Avalonia.Views.Dialogs;

public partial class InputDialog : Window
{
    private Func<string, string?>? _validate;

    public InputDialog()
    {
        InitializeComponent();
        PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
        };
    }

    /// <summary>显示输入框；取消时返回 null。validate 返回错误文案表示不通过。</summary>
    public static async Task<string?> ShowAsync(Window? owner, string title, string message,
        string initial = "", string okText = "确定", string cancelText = "取消",
        Func<string, string?>? validate = null)
    {
        var dialog = new InputDialog();
        dialog.TitleText.Text = title;
        dialog.BodyText.Text = message;
        dialog.ValueBox.Text = initial;
        dialog._validate = validate;
        if (dialog.FindControl<Button>("OkButton") is { } ok) ok.Content = okText;

        if (owner is null) return null;

        var result = await dialog.ShowDialog<string?>(owner);
        return result;
    }

    private void Ok_Click(object? sender, RoutedEventArgs e) => Submit();

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);

    private void Value_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Submit();
        else if (e.Key == Key.Escape) Close(null);
    }

    private void Submit()
    {
        var value = (ValueBox.Text ?? "").Trim();
        var error = _validate?.Invoke(value);
        if (!string.IsNullOrEmpty(error))
        {
            ErrorText.Text = error;
            ErrorText.IsVisible = true;
            return;
        }
        Close(value);
    }
}
