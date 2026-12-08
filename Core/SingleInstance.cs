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
                "已经有一个 Vermilune 在跑，而且它用的是同一个数据目录。\n" +
                "先把那个关掉再开这个，不然两边会互相覆盖 launcher.json（自定义头像就是这么没的）。",
                "Vermilune", 0x40);
        }
        catch { }
    }

}