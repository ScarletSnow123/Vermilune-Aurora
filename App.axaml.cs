using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Vermilune.Avalonia.Views;
using Vermilune.Core;

namespace Vermilune.Avalonia;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // 先上一张启动画面，把该预热的东西预热完再开主窗口
            var splash = new SplashWindow();
            desktop.MainWindow = splash;
            base.OnFrameworkInitializationCompleted();

            Dispatcher.UIThread.Post(async () => await WarmUpAsync(splash, desktop));
            return;
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static async Task WarmUpAsync(SplashWindow splash, IClassicDesktopStyleApplicationLifetime desktop)
    {
        var started = DateTime.UtcNow;
        var quickStart = Environment.GetCommandLineArgs().Any(a => a.StartsWith("--shot", StringComparison.OrdinalIgnoreCase));

        try
        {
            splash.SetStatus("正在读设置和实例…");
            AppPaths.EnsureInitialized();
            await LauncherApp.I.InitializeAsync();
            AccentService.Apply(LauncherApp.I.Settings.Accent);
            FontService.Apply(LauncherApp.I.Settings.UiFont);

            splash.SetStatus("正在找 Java…");
            await Task.WhenAny(LauncherApp.I.EnsureJavaAsync(), Task.Delay(TimeSpan.FromSeconds(3)));

            splash.SetStatus("正在准备下载列表…");
            if (!quickStart)
            {
                try
                {
                    await Task.WhenAny(
                        LauncherApp.I.Downloads.GetVersionManifestAsync(false, default),
                        Task.Delay(TimeSpan.FromSeconds(5)));
                }
                catch (Exception ex) { Log.Warn("预热下载列表失败：" + ex.Message); }
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "启动初始化失败");
        }

        // 别让启动画面一闪而过，看着像闪屏
        var minimum = TimeSpan.FromMilliseconds(quickStart ? 300 : 900);
        var elapsed = DateTime.UtcNow - started;
        if (elapsed < minimum) await Task.Delay(minimum - elapsed);

        try
        {
            var main = new MainWindow();
            desktop.MainWindow = main;
            main.Show();
            splash.Close();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "打开主窗口失败");
            splash.SetStatus("初始化出问题了：" + ex.Message);
        }
    }
}
