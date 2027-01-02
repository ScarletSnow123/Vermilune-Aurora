using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Vermilune.Core;

namespace Vermilune.Avalonia;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // 开发/调试：允许把数据目录指到别处（--data-dir <path> 或 VERMILUNE_DATA_DIR）
        var dataDir = args.SkipWhile(a => a != "--data-dir").Skip(1).FirstOrDefault()
                      ?? Environment.GetEnvironmentVariable("VERMILUNE_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(dataDir)) AppPaths.UseDataDir(Path.GetFullPath(dataDir));

        if (args.Contains("--icon-test"))
        {
            IconTest().GetAwaiter().GetResult();
            return;
        }
        if (args.Contains("--pack-test"))
        {
            PackTest().GetAwaiter().GetResult();
            return;
        }
        if (args.Contains("--server-test"))
        {
            ServerTest().GetAwaiter().GetResult();
            return;
        }
        if (args.Contains("--modsearch-test"))
        {
            ModSearchTest().GetAwaiter().GetResult();
            return;
        }
        if (args.Contains("--selftest"))
        {
            SelfTest();
            return;
        }
        if (args.Contains("--update-download-test"))
        {
            var di = Array.IndexOf(args, "--update-download-test");
            var dest = di + 1 < args.Length && !args[di + 1].StartsWith("--", StringComparison.Ordinal)
                ? args[di + 1]
                : Path.Combine(Path.GetTempPath(), "Vermilune_Aurora.update-test.exe");
            AppPaths.EnsureInitialized();
            try
            {
                var info = UpdateService.CheckAsync(default, "1.1.0").GetAwaiter().GetResult();
                if (info is null || !info.CanSelfUpdate) { Console.WriteLine("no update asset"); Environment.Exit(2); }
                UpdateService.DownloadUpdateAsync(info, dest, null, default).GetAwaiter().GetResult();
                Console.WriteLine($"downloaded {info.Version} {new FileInfo(dest).Length} bytes asset={info.AssetName} digest={info.AssetDigest}");
                Environment.Exit(0);
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL " + ex.GetType().Name + ": " + ex.Message);
                Environment.Exit(2);
            }
        }

        if (args.Contains("--update-test"))
        {
            var idx = Array.IndexOf(args, "--update-test");
            var overrideVersion = idx + 1 < args.Length && !args[idx + 1].StartsWith("--", StringComparison.Ordinal)
                ? args[idx + 1]
                : null;
            AppPaths.EnsureInitialized();
            try
            {
                var info = UpdateService.CheckAsync(default, overrideVersion).GetAwaiter().GetResult();
                Console.WriteLine(info is null
                    ? $"no update (current {overrideVersion ?? UpdateService.CurrentVersion})"
                    : $"update: {info.Version} | {info.Title} | {info.Url} | asset={info.AssetName} size={info.AssetSize} selfUpdate={info.CanSelfUpdate}");
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL " + ex.GetType().Name + ": " + ex.Message);
                Environment.Exit(2);
            }
            Environment.Exit(0);
        }

        // 正常启动只允许一个启动器；带测试/调试参数或指定数据目录时允许并行，方便隔离验证
        var testLaunch = !string.IsNullOrWhiteSpace(dataDir)
                         || args.Any(a => a == "--page" || a == "--anim-test" || a == "--toast-test" || a == "--task-test"
                                          || a.StartsWith("--shot", StringComparison.OrdinalIgnoreCase));
        if (!testLaunch && !SingleInstance.TryAcquire())
        {
            SingleInstance.ShowAlreadyRunning();
            return;
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>验证 modrinth 的 webp 图标能不能下下来并解码。</summary>
    private static async Task IconTest()
    {
        AppPaths.EnsureInitialized();
        await LauncherApp.I.InitializeAsync();
        var results = await LauncherApp.I.Modrinth.SearchAsync(ResourceType.Modpack, "", null, null, 0, default);
        foreach (var project in results.Take(5))
        {
            try
            {
                var bytes = await HttpService.GetBytesAsync(project.IconUrl, default);
                using var sk = SkiaSharp.SKBitmap.Decode(bytes);
                Console.WriteLine($"{project.Slug}: bytes={bytes.Length} skia={(sk is null ? "null" : $"{sk.Width}x{sk.Height}")}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"{project.Slug}: FAIL {ex.GetType().Name} {ex.Message}");
            }
        }
        Environment.Exit(0);
    }

    /// <summary>真装一个整合包，验证下载 + 解压 + 建实例整条链路。</summary>
    private static async Task PackTest()
    {
        AppPaths.EnsureInitialized();
        await LauncherApp.I.InitializeAsync();
        Console.WriteLine("data dir: " + AppPaths.DataDir);
        // 测试用独立的游戏目录，别碰真实 .minecraft
        var testGameDir = Path.Combine(AppPaths.DataDir, "test-game");
        Directory.CreateDirectory(testGameDir);
        LauncherApp.I.Settings.MinecraftDir = testGameDir;
        Console.WriteLine("minecraft dir: " + LauncherApp.I.MinecraftDir);

        try
        {
            var before = LauncherApp.I.Versions.Versions.Count;
        var results = await LauncherApp.I.Modrinth.SearchAsync(ResourceType.Modpack, "Sodium Plus", null, null, 0, default);
        var project = results.FirstOrDefault() ?? throw new InvalidOperationException("搜不到整合包");
        Console.WriteLine($"project: {project.DisplayTitle} ({project.Slug})");

        var files = await LauncherApp.I.Modrinth.GetFilesAsync(project, null, null, default);
        var file = files.FirstOrDefault() ?? throw new InvalidOperationException("没有文件");
        Console.WriteLine($"file: {file.FileName} ({file.Size / 1024 / 1024} MB)");

        var progress = new Progress<DownloadProgress>(p =>
        {
            if (!string.IsNullOrEmpty(p.Detail) && p.Total > 0 && p.Current % 20 == 0)
                Console.WriteLine($"  {p.Stage} {p.Current}/{p.Total} {p.Detail}");
        });

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = await LauncherApp.I.Modrinth.InstallModpackAsync(project, file, progress, default);
        sw.Stop();
        Console.WriteLine($"installed: id={result.Id} name={result.Name} files={result.Files} path={result.Path}");
        LauncherApp.I.Versions.Refresh();
        var after = LauncherApp.I.Versions.Versions.Count;
        Console.WriteLine($"versions: {before} -> {after} in {sw.Elapsed.TotalSeconds:0}s");
            Console.WriteLine(after > before ? "PASS" : "FAIL: 没有新增实例");
            Environment.Exit(after > before ? 0 : 3);
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL " + ex.GetType().Name + ": " + ex.Message);
            Console.WriteLine(ex.StackTrace);
            Environment.Exit(2);
        }
    }

    /// <summary>真开一次服：起进程、等 Ready、再关掉。</summary>
    private static async Task ServerTest()
    {
        AppPaths.EnsureInitialized();
        await LauncherApp.I.InitializeAsync();
        await LauncherApp.I.EnsureJavaAsync();

        var version = LauncherApp.I.Versions.Versions
            .FirstOrDefault(v => v.Loader is LoaderKind.Vanilla or LoaderKind.Fabric);
        if (version is null) { Console.WriteLine("fail: 没有原版实例"); Environment.Exit(2); }

        Console.WriteLine($"using {version.Id} / java {LauncherApp.I.Java.All.Count} 个");
        var ready = new TaskCompletionSource<bool>();
        LauncherApp.I.Server.Ready += () => ready.TrySetResult(true);
        LauncherApp.I.Server.LogReceived += line =>
        {
            if (line.Contains("Done") || line.Contains("完成") || line.Contains("For help"))
                Console.WriteLine("LOG " + line);
        };

        var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try
        {
            await LauncherApp.I.Server.StartAsync(version, 1024, 25566, true, false, null, cts.Token);
            Console.WriteLine("started, waiting ready…");
            var done = await Task.WhenAny(ready.Task, Task.Delay(TimeSpan.FromSeconds(90)));
            Console.WriteLine($"ready={ready.Task.IsCompleted} running={LauncherApp.I.Server.IsRunning} " +
                              $"local={LauncherApp.I.Server.LocalAddress}");
            Console.WriteLine("port test: " + await LauncherApp.I.Server.TestLocalPortAsync());
            await LauncherApp.I.Server.StopAsync();
            Console.WriteLine("stopped, running=" + LauncherApp.I.Server.IsRunning);
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL " + ex.Message);
        }
        Environment.Exit(0);
    }

    private static async Task ModSearchTest()
    {
        AppPaths.EnsureInitialized();
        await LauncherApp.I.InitializeAsync();
        try
        {
            var results = await LauncherApp.I.Modrinth.SearchAsync(Vermilune.Core.ResourceType.Mod,
                "sodium", "1.21.1", "fabric", 0, System.Threading.CancellationToken.None);
            Console.WriteLine($"results={results.Count}");
            foreach (var r in results.Take(3))
            {
                var files = await LauncherApp.I.Modrinth.GetFilesAsync(r, "1.21.1", "fabric", System.Threading.CancellationToken.None);
                Console.WriteLine($"- {r.DisplayTitle} files={files.Count} first={files.FirstOrDefault()?.FileName}");
            }
        }
        catch (Exception ex) { Console.WriteLine("fail: " + ex.Message); }
        Environment.Exit(0);
    }

    /// <summary>无界面自检：确认移植过来的 Core 能在 Avalonia 宿主里跑起来。</summary>
    private static void SelfTest()
    {
        var failures = 0;
        void Check(string name, bool ok, string detail = "")
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {name}{(detail.Length > 0 ? " — " + detail : "")}");
            if (!ok) failures++;
        }

        AppPaths.EnsureInitialized();
        Check("数据目录", Directory.Exists(AppPaths.DataDir), AppPaths.DataDir);

        var settings = SettingsStore.Load();
        Check("设置读取", settings is not null, $"HomeLayout={settings.HomeLayout}, 内存={settings.MemoryMb}MB");

        AnimationFps.Initialize(settings.UiFrameRate);
        Check("动画帧率", AnimationFps.Ui is 30 or 60, $"{AnimationFps.Ui} fps");

        var skinDir = Path.Combine(AppPaths.DataDir, "Skins");
        var skin = Directory.Exists(skinDir)
            ? Directory.GetFiles(skinDir, "*.png").FirstOrDefault()
            : null;
        if (skin is not null)
        {
            // 皮肤校验要解码位图，得有图形平台；无界面自检时按跳过处理。
            if (global::Avalonia.Application.Current is null)
            {
                Console.WriteLine("skip 皮肤校验 — 没有图形平台");
            }
            else
            {
                var valid = SkinService.ValidateSkin(skin, out var error);
                Check("皮肤校验", valid, valid ? Path.GetFileName(skin) : error);
            }
        }
        Console.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAILED");
        Environment.Exit(failures == 0 ? 0 : 1);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
