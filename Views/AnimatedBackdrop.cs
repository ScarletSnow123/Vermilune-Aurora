using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace Vermilune.Avalonia.Views;

/// <summary>
/// 用 SkiaSharp 解 GIF / 动态 WebP 的帧，转成 Avalonia 位图逐帧播放。
/// 只在壁纸是动图时启用，静态图仍然直接 <c>new Bitmap(path)</c>。
/// </summary>
public sealed class AnimatedBackdrop : IDisposable
{
    private readonly List<(Bitmap Frame, int Delay)> _frames = new();
    private int _index;

    public IReadOnlyList<(Bitmap Frame, int Delay)> Frames => _frames;
    public int FrameCount => _frames.Count;
    public int CurrentDelay => _frames.Count == 0 ? 100 : _frames[_index].Delay;
    public Bitmap? Current => _frames.Count == 0 ? null : _frames[_index].Frame;

    public bool Advance()
    {
        if (_frames.Count <= 1) return false;
        _index = (_index + 1) % _frames.Count;
        return true;
    }

    public static bool LooksAnimated(string path)
    {
        var ext = Path.GetExtension(path);
        return string.Equals(ext, ".gif", StringComparison.OrdinalIgnoreCase)
               || string.Equals(ext, ".webp", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>解码动图；不是多帧图片时返回 null，调用方回退到静态图。</summary>
    public static AnimatedBackdrop? Load(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var codec = SKCodec.Create(stream);
            if (codec is null || codec.FrameCount <= 1) return null;

            var info = codec.Info;
            var total = codec.FrameCount;

            // 帧太多或太大就抽帧，避免一张壁纸吃掉几百 MB。
            var step = 1;
            while ((long)info.Width * info.Height * (total / step) > 220_000_000L && step < 8) step++;
            var maxEdge = 1920.0;
            var scale = Math.Min(1.0, maxEdge / Math.Max(info.Width, info.Height));
            var width = Math.Max(1, (int)Math.Round(info.Width * scale));
            var height = Math.Max(1, (int)Math.Round(info.Height * scale));

            var result = new AnimatedBackdrop();
            var codecInfo = new SKImageInfo(info.Width, info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);

            for (var i = 0; i < total; i += step)
            {
                using var raw = new SKBitmap(codecInfo);
                var options = new SKCodecOptions(i, i > 0 ? i - 1 : i);
                var decode = codec.GetPixels(codecInfo, raw.GetPixels(), options);
                if (decode is not SKCodecResult.Success and not SKCodecResult.IncompleteInput) continue;

                using var scaled = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
                using (var canvas = new SKCanvas(scaled))
                {
                    canvas.Clear(SKColors.Transparent);
                    using var image = SKImage.FromBitmap(raw);
                    canvas.DrawImage(image, new SKRect(0, 0, width, height));
                }

                var frame = ToBitmap(scaled);
                var delay = 100;
                try { delay = Math.Clamp(codec.FrameInfo[i].Duration, 20, 1000); } catch { }
                result._frames.Add((frame, delay));
            }

            if (result._frames.Count <= 1)
            {
                result.Dispose();
                return null;
            }
            return result;
        }
        catch (Exception ex)
        {
            Console.WriteLine("animated backdrop failed: " + ex.Message);
            return null;
        }
    }

    private static unsafe Bitmap ToBitmap(SKBitmap source)
    {
        var width = source.Width;
        var height = source.Height;
        var target = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var buffer = target.Lock())
        {
            var sourceRow = source.RowBytes;
            var sourcePtr = source.GetPixels();
            for (var y = 0; y < height; y++)
            {
                var src = IntPtr.Add(sourcePtr, y * sourceRow);
                var dst = IntPtr.Add(buffer.Address, y * buffer.RowBytes);
                var bytes = Math.Min(sourceRow, buffer.RowBytes);
                CopyMemory(dst, src, bytes);
            }
        }
        return target;
    }

    private static unsafe void CopyMemory(IntPtr destination, IntPtr source, int length)
        => Buffer.MemoryCopy(source.ToPointer(), destination.ToPointer(), length, length);

    public void Dispose()
    {
        foreach (var (frame, _) in _frames) frame.Dispose();
        _frames.Clear();
    }
}
