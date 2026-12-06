using System;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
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
            try
            {
                AppPaths.EnsureInitialized();
                // 先把 Core 初始化好，页面打开时就能直接读设置与实例列表。
                LauncherApp.I.InitializeAsync().GetAwaiter().GetResult();
                AccentService.Apply(LauncherApp.I.Settings.Accent);
                FontService.Apply(LauncherApp.I.Settings.UiFont);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "启动初始化失败");
            }

            desktop.MainWindow = new MainWindow();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
