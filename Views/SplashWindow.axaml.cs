using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views;

public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
        VersionText.Text = "v" + UpdateService.CurrentVersion;
        try
        {
            // “FIELD TERMINAL” 只在旧版终末地模式显示；默认模式保持干净
            FieldTerminalText.IsVisible = SettingsStore.Load().LegacyEndfieldUi;
        }
        catch { FieldTerminalText.IsVisible = false; }
    }

    /// <summary>初始化进度的小字，给用户一点“在动”的感觉。</summary>
    public void SetStatus(string text) => Dispatcher.UIThread.Post(() => StatusText.Text = text);

    public void SaveShot(string path)
    {
        var scaling = RenderScaling;
        var w = (int)Math.Round(ClientSize.Width * scaling);
        var h = (int)Math.Round(ClientSize.Height * scaling);
        var bmp = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96 * scaling, 96 * scaling));
        bmp.Render(this);
        bmp.Save(path);
    }
}
