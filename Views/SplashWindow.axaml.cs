using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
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
    }

    /// <summary>初始化进度的小字，给用户一点“在动”的感觉。</summary>
    public void SetStatus(string text) => Dispatcher.UIThread.Post(() =>
    {
        StatusText.Text = text;
        UpdateSteps(text);
    });

    private void UpdateSteps(string status)
    {
        void Set(TextBlock block, string state, bool done, bool active)
        {
            block.Text = done ? "完成" : active ? "进行中" : "待命";
            block.Foreground = done
                ? (IBrush?)Application.Current?.FindResource("SplashTextBrush")
                : active
                    ? (IBrush?)Application.Current?.FindResource("AccentBrush")
                    : (IBrush?)Application.Current?.FindResource("SplashTextBrush");
        }

        var s = status ?? "";
        if (s.Contains("就快好了") || s.Contains("失败") || s.Contains("问题"))
        {
            Set(Step1State, "", !s.Contains("失败") && !s.Contains("问题"), false);
            Set(Step2State, "", !s.Contains("失败") && !s.Contains("问题"), false);
            Set(Step3State, "", !s.Contains("失败") && !s.Contains("问题"), false);
            return;
        }
        if (s.Contains("Java")) { Set(Step1State, "", true, false); Set(Step2State, "", false, true); Set(Step3State, "", false, false); }
        else if (s.Contains("下载")) { Set(Step1State, "", true, false); Set(Step2State, "", true, false); Set(Step3State, "", false, true); }
        else { Set(Step1State, "", false, true); Set(Step2State, "", false, false); Set(Step3State, "", false, false); }
    }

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
