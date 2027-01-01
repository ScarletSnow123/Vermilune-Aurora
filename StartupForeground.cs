using System;
using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace Vermilune.Avalonia;

/// <summary>启动时把启动画面/主窗口带到前台；只做一次性激活，不常驻置顶。</summary>
public static class StartupForeground
{
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    public static void Activate(Window window)
    {
        try
        {
            if (!window.IsVisible) window.Show();
            window.Activate();
            var hwnd = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (hwnd == IntPtr.Zero) return;

            // Windows 会拦截后台进程抢占前台；轻按一次 Alt 解除前台锁，再切到窗口
            keybd_event(0x12, 0, 0, UIntPtr.Zero);
            keybd_event(0x12, 0, 2, UIntPtr.Zero);
            ShowWindow(hwnd, 9); // SW_RESTORE
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);

            // 短暂置顶再取消，避免被别的窗口压住；不会常驻置顶
            window.Topmost = true;
            window.Topmost = false;
            window.Activate();
        }
        catch { }
    }
}
