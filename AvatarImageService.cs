using System;
using System.IO;
using Avalonia.Media.Imaging;
using SkiaSharp;
using Vermilune.Core;

namespace Vermilune.Avalonia;

/// <summary>主页自定义头像：用户自己扔一张图，裁成正方形存在数据目录里。</summary>
public static class AvatarImageService
{
    public const string FileName = "home.png";

    public static string Dir => Path.Combine(AppPaths.DataDir, "avatars");
    public static string FullPath => Path.Combine(Dir, FileName);

    public static bool Exists()
    {
        try
        {
            if (File.Exists(FullPath)) return true;
            return !string.IsNullOrWhiteSpace(BackupData());
        }
        catch { return false; }
    }

    /// <summary>
    /// 设置被别的版本覆盖后（HomeAvatar* 字段丢失）自愈：
    /// 只要头像文件还在，就认回"自定义头像"并补上 base64 备份。
    /// </summary>
    public static void RecoverIfNeeded(AppSettings settings)
    {
        try
        {
            if (!File.Exists(FullPath)) return;

            var shape = settings.HomeAvatarShape ?? "";
            var hasBackup = !string.IsNullOrWhiteSpace(settings.HomeAvatarImageData);

            if (string.Equals(shape, "custom", StringComparison.OrdinalIgnoreCase) && hasBackup) return;

            // 用户明确选了圆形/方形/圆角，头像文件与记录也都在：保留其选择，别强行改回自定义
            var hasImageInfo = !string.IsNullOrWhiteSpace(settings.HomeAvatarImage) || hasBackup;
            if (shape is "circle" or "square" or "rounded" && hasImageInfo) return;

            settings.HomeAvatarShape = "custom";
            settings.HomeAvatarImage = FileName;
            if (!hasBackup)
            {
                var bytes = File.ReadAllBytes(FullPath);
                if (bytes.Length > 8) settings.HomeAvatarImageData = Convert.ToBase64String(bytes);
            }
            SettingsStore.Save(settings);
            Log.Info("检测到头像文件还在但设置丢了，已恢复自定义头像。");
        }
        catch (Exception ex) { Log.Warn("恢复自定义头像失败：" + ex.Message); }
    }

    /// <summary>设置里的 base64 备份（防止更新/搬迁时头像文件丢失）。</summary>
    public static string BackupData()
    {
        try { return LauncherApp.I.Settings.HomeAvatarImageData ?? ""; }
        catch { return ""; }
    }

    public static void SetBackup(byte[] image)
    {
        try { LauncherApp.I.Settings.HomeAvatarImageData = Convert.ToBase64String(image); }
        catch { }
    }

    private static bool RestoreFromBackup()
    {
        try
        {
            var data = BackupData();
            if (string.IsNullOrWhiteSpace(data)) return false;
            var bytes = Convert.FromBase64String(data);
            if (bytes.Length < 8) return false;
            Directory.CreateDirectory(Dir);
            File.WriteAllBytes(FullPath, bytes);
            return true;
        }
        catch { return false; }
    }

    public static Bitmap? Load()
    {
        try
        {
            if (!File.Exists(FullPath) && !RestoreFromBackup()) return null;
            using var sk = SKBitmap.Decode(File.ReadAllBytes(FullPath));
            if (sk is null) return null;
            return ToAvalonia(sk);
        }
        catch { return null; }
    }

    public static bool Save(byte[] image, out string error)
    {
        error = "";
        try
        {
            using var source = SKBitmap.Decode(image);
            if (source is null)
            {
                error = "这张图解码不了，换一张试试。";
                return false;
            }

            const int target = 256;
            var side = Math.Min(source.Width, source.Height);
            var left = (source.Width - side) / 2;
            var top = (source.Height - side) / 2;

            using var square = new SKBitmap(target, target, SKColorType.Rgba8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(square))
            {
                canvas.Clear(SKColors.Transparent);
                using var paint = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High };
                canvas.DrawBitmap(source, new SKRect(left, top, left + side, top + side), new SKRect(0, 0, target, target), paint);
            }

            using var encoded = SKImage.FromBitmap(square).Encode(SKEncodedImageFormat.Png, 100);
            Directory.CreateDirectory(Dir);
            File.WriteAllBytes(FullPath, encoded.ToArray());
            return true;
        }
        catch (Exception ex)
        {
            error = "保存头像失败：" + ex.Message;
            return false;
        }
    }

    public static void Clear()
    {
        try { if (File.Exists(FullPath)) File.Delete(FullPath); } catch { }
    }

    private static Bitmap? ToAvalonia(SKBitmap sk)
    {
        using var data = SKImage.FromBitmap(sk).Encode(SKEncodedImageFormat.Png, 100);
        using var ms = new MemoryStream(data.ToArray());
        return new Bitmap(ms);
    }
}