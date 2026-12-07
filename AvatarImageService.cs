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
        try { return File.Exists(FullPath); }
        catch { return false; }
    }

    public static Bitmap? Load()
    {
        try
        {
            if (!File.Exists(FullPath)) return null;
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