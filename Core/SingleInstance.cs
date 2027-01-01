using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.IO;
using System.Text;
using System.Threading;

namespace Vermilune.Core;

/// <summary>同一个数据目录只能开一个启动器，避免旧版/新版互相覆盖 launcher.json。</summary>
public static class SingleInstance
{
    private static Mutex? _mutex;
    private static bool _held;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    public static bool TryAcquire()
    {
        try
        {
            AppPaths.EnsureInitialized();
            var key = AppPaths.DataDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToLowerInvariant();
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
            _mutex = new Mutex(true, @"Local\Vermilune.Data." + hash, out var created);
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
            MessageBoxW(IntPtr.Zero,
                "检测到另一个 Vermilune 正在使用同一数据目录。\n" +
                "请先关闭该进程后再启动，否则两个进程会互相覆盖 launcher.json。",
                "Vermilune", 0x40);
        }
        catch { }
    }

}