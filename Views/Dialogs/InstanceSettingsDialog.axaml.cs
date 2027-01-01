using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views.Dialogs;

public partial class InstanceSettingsDialog : Window
{
    private readonly string _versionId;

    public InstanceSettingsDialog() : this(string.Empty, string.Empty) { }

    public InstanceSettingsDialog(string versionId, string displayName)
    {
        InitializeComponent();
        UiMotion.AttachDialog(this);
        _versionId = versionId;
        InstanceText.Text = string.IsNullOrWhiteSpace(displayName) ? versionId : displayName;
        WindowDragHelper.Enable(this);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close(false);
            }
        };
        Opened += (_, _) =>
        {
            Load();
            MemoryBox.Focus();
        };
    }

    public static async Task<bool> ShowAsync(Window? owner, VersionInfo version)
    {
        if (owner is null) return false;
        var dialog = new InstanceSettingsDialog(version.Id,
            string.IsNullOrWhiteSpace(version.DisplayName) ? version.Id : version.DisplayName);
        return await dialog.ShowDialog<bool>(owner);
    }

    private void Load()
    {
        var settings = InstanceStore.Load(_versionId);
        MemoryBox.Text = settings.MemoryMb?.ToString() ?? "";
        WidthBox.Text = settings.Width > 0 ? settings.Width.ToString() : "";
        HeightBox.Text = settings.Height > 0 ? settings.Height.ToString() : "";
        FullscreenCheck.IsChecked = settings.Fullscreen;
        JavaBox.Text = settings.JavaPath;
        AutoJavaCheck.IsChecked = settings.AutoJava;
        OptimizeCheck.IsChecked = settings.OptimizeJvm ?? LauncherApp.I.Settings.OptimizeJvm;
        JvmBox.Text = settings.JvmArgs;
        ArgsBox.Text = settings.GameArgs;
    }

    private void Save_Click(object? sender, RoutedEventArgs e)
    {
        ErrorText.IsVisible = false;
        var settings = InstanceStore.Load(_versionId);

        if (string.IsNullOrWhiteSpace(MemoryBox.Text)) settings.MemoryMb = null;
        else if (int.TryParse(MemoryBox.Text.Trim(), out var memory) && memory >= 512) settings.MemoryMb = memory;
        else { ErrorText.Text = "内存需为不少于 512 的整数。"; ErrorText.IsVisible = true; MemoryBox.Focus(); return; }

        settings.Width = int.TryParse(WidthBox.Text?.Trim(), out var w) && w > 0 ? w : 0;
        settings.Height = int.TryParse(HeightBox.Text?.Trim(), out var h) && h > 0 ? h : 0;
        settings.Fullscreen = FullscreenCheck.IsChecked == true;
        settings.JavaPath = JavaBox.Text?.Trim() ?? "";
        settings.AutoJava = AutoJavaCheck.IsChecked == true;
        settings.OptimizeJvm = OptimizeCheck.IsChecked == true;
        settings.JvmArgs = JvmBox.Text?.Trim() ?? "";
        settings.GameArgs = ArgsBox.Text?.Trim() ?? "";
        settings.LastModifiedUtc = DateTime.UtcNow;

        InstanceStore.Save(_versionId, settings);
        Close(true);
    }

    private async void BrowseJava_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            ErrorText.IsVisible = false;
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择 javaw.exe",
                AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("Java") { Patterns = new[] { "javaw.exe", "java.exe" } } }
            });
            var file = files.FirstOrDefault();
            var path = file?.TryGetLocalPath();
            if (!string.IsNullOrEmpty(path))
            {
                JavaBox.Text = path;
                AutoJavaCheck.IsChecked = false;
            }
        }
        catch (Exception ex) { ErrorText.Text = "选择失败：" + ex.Message; ErrorText.IsVisible = true; }
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);
}
