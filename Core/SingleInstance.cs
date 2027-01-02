using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Vermilune.Core;

/// <summary>同一用户会话只允许一个启动器；旧窗口拦下新进程并把它带到前台，避免多开/覆盖配置。</summary>
public static class SingleInstance
{
    private static Mutex? _mutex;
    private static Mutex? _dataMutex;
    private static bool _held;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);

    public static bool TryAcquire()
    {
        try
        {
            AppPaths.EnsureInitialized();
            // 全局单实例：不管从哪个目录/数据目录启动，都只保留一个新版启动器
            _mutex = new Mutex(true, @"Local\Vermilune.Aurora.SingleInstance", out var created);
            if (!created)
            {
                _mutex.Dispose();
                _mutex = null;
                return false;
            }
            _held = true;

            // 双端共用数据目录：旧版 Vermilune 用同一个锁，避免两边同时写 launcher.json / 缓存
            var key = AppPaths.DataDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToLowerInvariant();
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
            _dataMutex = new Mutex(true, @"Local\Vermilune.Data." + hash, out var dataCreated);
            if (!dataCreated)
            {
                _dataMutex.Dispose();
                _dataMutex = null;
                try { _mutex.ReleaseMutex(); } catch { }
                _mutex.Dispose();
                _mutex = null;
                _held = false;
                return false;
            }
            return true;
        }
        catch { return true; }
    }

    public static void Release()
    {
        try { if (_dataMutex is not null) _dataMutex.ReleaseMutex(); } catch { }
        _dataMutex?.Dispose();
        _dataMutex = null;
        try { if (_held) _mutex?.ReleaseMutex(); } catch { }
        _mutex?.Dispose();
        _mutex = null;
        _held = false;
    }

    public static void ShowAlreadyRunning()
    {
        try
        {
            // 已有窗口就激活它，不再弹模态提示，也避免看起来像“没反应”
            foreach (var process in Process.GetProcesses())
            {
                try
                {
                    if (process.Id == Environment.ProcessId) continue;
                    // 旧版/新版进程名不同，按窗口标题找（Vermilune / Vermilune Aurora）
                    if (string.IsNullOrWhiteSpace(process.MainWindowTitle) ||
                        !process.MainWindowTitle.Contains("Vermilune", StringComparison.OrdinalIgnoreCase)) continue;
                    var hwnd = process.MainWindowHandle;
                    if (hwnd == IntPtr.Zero) continue;
                    ShowWindow(hwnd, 9); // SW_RESTORE
                    SetForegroundWindow(hwnd);
                    return;
                }
                catch { }
                finally { process.Dispose(); }
            }

            MessageBoxW(IntPtr.Zero,
                "已经有一个 Vermilune（新版或旧版）在运行，或正在使用同一数据目录。\n" +
                "请先关闭它再启动，避免两边同时写入 launcher.json 和缓存。",
                "Vermilune", 0x40);
        }
        catch { }
    }

}