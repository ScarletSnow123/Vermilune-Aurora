using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace Vermilune.Avalonia.Views.Dialogs;

/// <summary>头像裁剪：拖动 + 缩放，方框里的画面保存成 256px 方形 PNG。</summary>
public partial class CropAvatarDialog : Window
{
    private readonly ScaleTransform _scale = new();
    private readonly TranslateTransform _translate = new();
    private double _zoom = 1;
    private double _offsetX;
    private double _offsetY;
    private bool _dragging;
    private Point _dragStart;
    private double _dragOriginX;
    private double _dragOriginY;

    public CropAvatarDialog()
    {
        InitializeComponent();
        Preview.RenderTransform = new TransformGroup { Children = { _scale, _translate } };
        Stage.PointerPressed += OnPressed;
        Stage.PointerMoved += OnMoved;
        Stage.PointerReleased += OnReleased;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(null); };
    }

    public static async Task<byte[]?> ShowAsync(Window? owner, byte[] image)
    {
        if (owner is null) return null;
        var dialog = new CropAvatarDialog();
        try
        {
            using var stream = new MemoryStream(image);
            dialog.Preview.Source = new Bitmap(stream);
        }
        catch { return null; }
        return await dialog.ShowDialog<byte[]?>(owner);
    }

    private void ApplyTransform()
    {
        var max = 384 * (_zoom - 1) / 2;
        _offsetX = Math.Clamp(_offsetX, -max, max);
        _offsetY = Math.Clamp(_offsetY, -max, max);
        _scale.ScaleX = _zoom;
        _scale.ScaleY = _zoom;
        _translate.X = _offsetX;
        _translate.Y = _offsetY;
    }

    private void Zoom_Changed(object? sender, RangeBaseValueChangedEventArgs e)
    {

        _zoom = Math.Clamp(ZoomSlider.Value, 1, 4);
        ApplyTransform();
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(Stage).Properties.IsLeftButtonPressed) return;
        _dragging = true;
        _dragStart = e.GetPosition(Stage);
        _dragOriginX = _offsetX;
        _dragOriginY = _offsetY;
        e.Pointer.Capture(Stage);
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (!_dragging) return;
        var now = e.GetPosition(Stage);
        _offsetX = _dragOriginX + (now.X - _dragStart.X);
        _offsetY = _dragOriginY + (now.Y - _dragStart.Y);
        ApplyTransform();
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        _dragging = false;
        e.Pointer.Capture(null);
    }

    private void Save_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var size = (int)Math.Round(Stage.Bounds.Width);
            if (size <= 0) size = 384;
            var scale = RenderScaling;
            var render = new RenderTargetBitmap(
                new PixelSize((int)Math.Round(size * scale), (int)Math.Round(size * scale)),
                new Vector(96 * scale, 96 * scale));
            render.Render(Stage);

            using var ms = new MemoryStream();
            render.Save(ms);
            ms.Position = 0;

            using var source = SKBitmap.Decode(ms.ToArray());
            if (source is null) { Close(null); return; }

            const int target = 256;
            using var square = new SKBitmap(target, target, SKColorType.Rgba8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(square))
            {
                canvas.Clear(SKColors.Transparent);
                using var paint = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High };
                canvas.DrawBitmap(source, new SKRect(0, 0, source.Width, source.Height),
                    new SKRect(0, 0, target, target), paint);
            }

            using var encoded = SKImage.FromBitmap(square).Encode(SKEncodedImageFormat.Png, 100);
            Close(encoded.ToArray());
        }
        catch
        {
            Close(null);
        }
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);
}
