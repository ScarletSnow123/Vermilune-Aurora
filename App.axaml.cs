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
            // 启动画面也要用当前主题的配色，所以先把设置读出来套一遍
            try
            {
                var preview = SettingsStore.Load();
                preview.Normalize();
                ThemeService.Apply(preview);
            }
            catch (Exception ex) { Log.Warn("预读主题失败：" + ex.Message); }

            // 先上一张启动画面，把该预热的东西预热完再开主窗口
            var splash = new SplashWindow();
            desktop.MainWindow = splash;
            base.OnFrameworkInitializationCompleted();

            if (Environment.GetCommandLineArgs().Any(a => a == "--shot-splash"))
            {
                Dispatcher.UIThread.Post(async () =>
                {
                    await Task.Delay(1200);
                    try { splash.SaveShot(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ava-splash.png")); }
                    catch (Exception ex) { Console.WriteLine("splash shot failed: " + ex.Message); }
                    desktop.Shutdown();
                });
                return;
            }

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
            ThemeService.RestoreCustomBackupIfNeeded();
            ThemeService.Apply();
            AccentService.Apply(LauncherApp.I.Settings.Accent);
            _ = ChineseSearch.MaybeAutoUpdateAsync();
            FontService.Apply(LauncherApp.I.Settings.UiFont);

            splash.SetStatus("正在找 Java…");
            await Task.WhenAny(LauncherApp.I.EnsureJavaAsync(), Task.Delay(TimeSpan.FromSeconds(2)));


            splash.SetStatus("正在准备下载列表…");
            if (!quickStart)
            {
                try
                {
                    await Task.WhenAny(
                        LauncherApp.I.Downloads.GetVersionManifestAsync(false, default),
                        Task.Delay(TimeSpan.FromSeconds(3)));
                }
                catch (Exception ex) { Log.Warn("预热下载列表失败：" + ex.Message); }

            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "启动初始化失败");
        }

        // 别让启动画面一闪而过，看着像闪屏
        var minimum = TimeSpan.FromMilliseconds(quickStart ? 300 : 700);
        var elapsed = DateTime.UtcNow - started;
        if (elapsed < minimum) await Task.Delay(minimum - elapsed);

        try
        {
            splash.SetStatus("就快好了…");
            await Task.Delay(1);

            // 首屏动画先压住，等主窗口渲染出第一帧、关掉启动画面后再播
            PageReveal.SuppressNext = true;
            var main = new MainWindow();
            desktop.MainWindow = main;

            main.Show();


            // 把所有页先建好、各挂一遍，页面数据加载也在这里完成
            await main.PrewarmPagesAsync();


            // 等主窗口真正画出第一帧，避免“先卡住一帧再突然开始动画”
            for (var i = 0; i < 2; i++)
            {
                var frame = new TaskCompletionSource<bool>();
                main.RequestAnimationFrame(_ => frame.TrySetResult(true));
                await Task.WhenAny(frame.Task, Task.Delay(500));
            }

            splash.Close();
            main.RevealNow();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "打开主窗口失败");
            splash.SetStatus("初始化出问题了：" + ex.Message);
        }
    }
}
