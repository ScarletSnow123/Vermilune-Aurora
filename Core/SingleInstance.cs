using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace Vermilune.Core;

/// <summary>同一用户会话只允许一个启动器；旧窗口拦下新进程并把它带到前台，避免多开/覆盖配置。</summary>
public static class SingleInstance
{
    private static Mutex? _mutex;
    private static bool _held;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);

    public static bool TryAcquire()
    {
        try
        {
            // 全局单实例：不管从哪个目录/数据目录启动，都只保留一个启动器
            _mutex = new Mutex(true, @"Local\Vermilune.Aurora.SingleInstance", out var created);
            _held = created;
            return created;
        }
        catch { return true; }
    }

    public static void Release()
    {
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
                    if (!string.Equals(process.MainWindowTitle, "Vermilune Aurora", StringComparison.Ordinal)) continue;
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
                "Vermilune Aurora 已经在运行。\n请切换到已打开的窗口。",
                "Vermilune Aurora", 0x40);
        }
        catch { }
    }

}