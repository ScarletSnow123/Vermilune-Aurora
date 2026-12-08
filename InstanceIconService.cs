using System;
using System.Collections.Generic;
using System.IO;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;
using Vermilune.Core;

namespace Vermilune.Avalonia;

/// <summary>
/// 实例图标：优先用户自定义（数据目录 icons/instances 下），其次实例目录的 icon.png，
/// 再不行按加载器给一张内置默认图。模仿 PCL 的“每个版本一张可替换图标”。
/// </summary>
public static class InstanceIconService
{
    private static readonly Dictionary<string, Bitmap?> CustomCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<LoaderKind, Bitmap?> DefaultCache = new();

    public static string Dir => Path.Combine(AppPaths.DataDir, "icons", "instances");

    public static string CustomPath(string versionId)
        => Path.Combine(Dir, AppPaths.SafeKey(versionId) + ".png");

    /// <summary>用户自己设的图标，没有就是 null。</summary>
    public static Bitmap? LoadCustom(string versionId)
    {
        if (CustomCache.TryGetValue(versionId, out var cached)) return cached;

        Bitmap? bitmap = null;
        var path = CustomPath(versionId);
        if (File.Exists(path))
        {
            try { bitmap = Decode(File.ReadAllBytes(path)); }
            catch { bitmap = null; }
        }
        CustomCache[versionId] = bitmap;
        return bitmap;
    }

    /// <summary>保存用户选的图（自动裁成正方形、缩到 128）。</summary>
    public static bool SaveCustom(string versionId, byte[] image, out string error)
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

            const int target = 128;
            var side = Math.Min(source.Width, source.Height);
            var left = (source.Width - side) / 2;
            var top = (source.Height - side) / 2;

            using var square = new SKBitmap(target, target, SKColorType.Rgba8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(square))
            {
                canvas.Clear(SKColors.Transparent);
                var src = new SKRect(left, top, left + side, top + side);
                var dst = new SKRect(0, 0, target, target);
                using var paint = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High };
                canvas.DrawBitmap(source, src, dst, paint);
            }

            using var encoded = SKImage.FromBitmap(square).Encode(SKEncodedImageFormat.Png, 100);
            Directory.CreateDirectory(Dir);
            File.WriteAllBytes(CustomPath(versionId), encoded.ToArray());
            CustomCache.Remove(versionId);
            return true;
        }
        catch (Exception ex)
        {
            error = "保存图标失败：" + ex.Message;
            return false;
        }
    }

    public static void ClearCustom(string versionId)
    {
        try
        {
            var path = CustomPath(versionId);
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
        CustomCache.Remove(versionId);
    }

    /// <summary>没有自定义、也没有整合包封面时，按加载器给一张内置默认图。</summary>
    public static Bitmap? LoadDefault(LoaderKind loader)
    {
        if (DefaultCache.TryGetValue(loader, out var cached)) return cached;

        var name = loader switch
        {
            LoaderKind.Fabric => "fabric",
            LoaderKind.Forge => "forge",
            LoaderKind.NeoForge => "neoforge",
            LoaderKind.Quilt => "quilt",
            LoaderKind.Vanilla => "vanilla",
            _ => "unknown"
        };

        Bitmap? bitmap = null;
        try
        {
            using var stream = AssetLoader.Open(new Uri($"avares://Vermilune_Aurora/Assets/icons/{name}.png"));
            bitmap = new Bitmap(stream);
        }
        catch { bitmap = null; }

        DefaultCache[loader] = bitmap;
        return bitmap;
    }

    private static readonly Dictionary<LoaderKind, Bitmap?> BrandCache = new();

    /// <summary>官方 logo（从各项目公开头像取的小图），比自绘线性图标更接近大家的印象。</summary>
    public static Bitmap? LoadBrand(LoaderKind loader)
    {
        if (BrandCache.TryGetValue(loader, out var cached)) return cached;

        var name = loader switch
        {
            LoaderKind.Fabric => "fabric",
            LoaderKind.Forge => "forge",
            LoaderKind.NeoForge => "neoforge",
            LoaderKind.Quilt => "quilt",
            _ => null
        };

        Bitmap? bitmap = null;
        if (name is not null)
        {
            try
            {
                using var stream = AssetLoader.Open(new Uri($"avares://Vermilune_Aurora/Assets/icons/brands/{name}.png"));
                bitmap = new Bitmap(stream);
            }
            catch { bitmap = null; }
        }
        BrandCache[loader] = bitmap;
        return bitmap;
    }
    private static Bitmap? Decode(byte[] bytes)
    {
        try
        {
            using var sk = SKBitmap.Decode(bytes);
            if (sk is null) return null;
            using var data = SKImage.FromBitmap(sk).Encode(SKEncodedImageFormat.Png, 100);
            using var ms = new MemoryStream(data.ToArray());
            return new Bitmap(ms);
        }
        catch { return null; }
    }
}
