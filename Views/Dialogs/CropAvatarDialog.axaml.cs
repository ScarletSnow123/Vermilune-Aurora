using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace Vermilune.Avalonia.Views.Dialogs;

/// <summary>头像裁剪：拖动 + 缩放，方框里的画面保存成 256px 方形 PNG。</summary>
public partial class CropAvatarDialog : Window
{
    private const double StageSize = 384;
    private double _fitWidth;
    private double _fitHeight;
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
        UiMotion.AttachDialog(this);
        WindowDragHelper.Enable(this);
        // 用隧道事件在 Window 上抓指针，避免拖动被图片/滑条截走
        AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(null); };
    }

    public static async Task<byte[]?> ShowAsync(Window? owner, byte[] image)
    {
        if (owner is null) return null;
        var dialog = new CropAvatarDialog();
        if (!dialog.LoadImage(image)) return null;
        return await dialog.ShowDialog<byte[]?>(owner);
    }

    /// <summary>先按“适应方框”的比例显示整张图。</summary>
    public bool LoadImage(byte[] image)
    {
        try
        {
            using var stream = new MemoryStream(image);
            var bitmap = new Bitmap(stream);
            Preview.Source = bitmap;

            var w = bitmap.PixelSize.Width;
            var h = bitmap.PixelSize.Height;
            if (w <= 0 || h <= 0) return false;
            var fit = Math.Min(StageSize / w, StageSize / h);
            _fitWidth = w * fit;
            _fitHeight = h * fit;
            ApplyLayout();
            return true;
        }
        catch { return false; }
    }
    private void ApplyLayout()
    {
        var fitW = _fitWidth > 0 ? _fitWidth : StageSize;
        var fitH = _fitHeight > 0 ? _fitHeight : StageSize;
        var displayW = fitW * _zoom;
        var displayH = fitH * _zoom;

        var maxX = Math.Max(0, (displayW - StageSize) / 2);
        var maxY = Math.Max(0, (displayH - StageSize) / 2);
        _offsetX = Math.Clamp(_offsetX, -maxX, maxX);
        _offsetY = Math.Clamp(_offsetY, -maxY, maxY);

        Preview.Width = displayW;
        Preview.Height = displayH;
        Canvas.SetLeft(Preview, (StageSize - displayW) / 2 + _offsetX);
        Canvas.SetTop(Preview, (StageSize - displayH) / 2 + _offsetY);
    }

    private void Zoom_Changed(object? sender, RangeBaseValueChangedEventArgs e)
    {

        _zoom = Math.Clamp(ZoomSlider.Value, 1, 4);
        ApplyLayout();
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(Stage).Properties.IsLeftButtonPressed) return;
        var point = e.GetPosition(Stage);
        // 只认落在裁剪框里的按下，别和下面的缩放缓条抢
        if (point.X < 0 || point.Y < 0 || point.X > StageSize || point.Y > StageSize) return;
        // 拦住冒泡，避免 WindowDragHelper 把框内拖动当成拖窗口。
        e.Handled = true;
        _dragging = true;
        _dragStart = point;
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
        ApplyLayout();
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        e.Pointer.Capture(null);
    }

    private void Save_Click(object? sender, RoutedEventArgs e)
    {
        ErrorText.IsVisible = false;
        try
        {
            // 没放大到填满方框的话，保存时自动按“填满”来裁，避免出现空边
            var displayW = _fitWidth > 0 ? _fitWidth : StageSize;
            var displayH = _fitHeight > 0 ? _fitHeight : StageSize;
            var coverZoom = Math.Max(StageSize / displayW, StageSize / displayH);
            if (_zoom < coverZoom)
            {
                _zoom = coverZoom;
                ZoomSlider.Value = coverZoom;
                ApplyLayout();
            }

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
            if (source is null)
            {
                ErrorText.Text = "保存失败：无法读取截图。";
                ErrorText.IsVisible = true;
                return;
            }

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
            var bytes = encoded?.ToArray();
            if (bytes is null || bytes.Length == 0)
            {
                ErrorText.Text = "保存失败：图片编码失败。";
                ErrorText.IsVisible = true;
                return;
            }
            Close(bytes);
        }
        catch (Exception ex)
        {
            ErrorText.Text = "保存失败：" + ex.Message;
            ErrorText.IsVisible = true;
        }
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);
}
