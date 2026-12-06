using Avalonia.Controls;
using Avalonia.Threading;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views;

public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
        VersionText.Text = "v" + UpdateService.CurrentVersion;
    }

    /// <summary>初始化进度的小字，给用户一点“在动”的感觉。</summary>
    public void SetStatus(string text) => Dispatcher.UIThread.Post(() => StatusText.Text = text);
}
