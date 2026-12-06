using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Vermilune.Avalonia.Controls;

/// <summary>
/// 纸娃娃式皮肤预览：只取贴图的正面区域拼出头、身体、四肢，不做真正的 3D。
/// 比整张贴图更像“人物”，又不需要在 Avalonia 里写光栅化。
/// </summary>
public class SkinPreview : Control
{
    public static readonly StyledProperty<Bitmap?> SkinProperty =
        AvaloniaProperty.Register<SkinPreview, Bitmap?>(nameof(Skin));

    public static readonly StyledProperty<bool> SlimProperty =
        AvaloniaProperty.Register<SkinPreview, bool>(nameof(Slim));

    public static readonly StyledProperty<bool> FullBodyProperty =
        AvaloniaProperty.Register<SkinPreview, bool>(nameof(FullBody));

    public SkinPreview()
    {
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.None);
    }

    static SkinPreview()
    {
        AffectsRender<SkinPreview>(SkinProperty, SlimProperty, FullBodyProperty);
    }

    public Bitmap? Skin
    {
        get => GetValue(SkinProperty);
        set => SetValue(SkinProperty, value);
    }

    public bool Slim
    {
        get => GetValue(SlimProperty);
        set => SetValue(SlimProperty, value);
    }

    public bool FullBody
    {
        get => GetValue(FullBodyProperty);
        set => SetValue(FullBodyProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var skin = Skin;
        if (skin is null) return;

        var size = skin.PixelSize;
        if (!FullBody)
        {
            var side = Math.Min(Bounds.Width, Bounds.Height);
            var x = (Bounds.Width - side) / 2;
            var y = (Bounds.Height - side) / 2;
            DrawPart(context, skin, new Rect(8, 8, 8, 8), new Rect(x, y, side, side));
            DrawPart(context, skin, new Rect(40, 8, 8, 8), new Rect(x, y, side, side), skipTransparent: true);
            return;
        }

        if (size.Width < 64 || size.Height < 64)
        {
            // 旧版 64x32 皮肤只画头，避免贴图越界。
            DrawPart(context, skin, new Rect(8, 8, 8, 8), new Rect(Bounds.Width / 2 - 24, 8, 48, 48));
            return;
        }

        const double designWidth = 16;
        const double designHeight = 32;
        var unit = Math.Min(Bounds.Width / designWidth, Bounds.Height / designHeight);
        var offsetX = (Bounds.Width - designWidth * unit) / 2;
        var offsetY = (Bounds.Height - designHeight * unit) / 2;

        Rect Dst(double x, double y, double w, double h) =>
            new(offsetX + x * unit, offsetY + y * unit, w * unit, h * unit);

        // 腿 → 身体 → 手臂 → 头，后画的盖住先画的
        DrawPart(context, skin, new Rect(4, 20, 4, 12), Dst(4, 20, 4, 12));
        DrawPart(context, skin, new Rect(20, 52, 4, 12), Dst(8, 20, 4, 12));
        DrawPart(context, skin, new Rect(20, 20, 8, 12), Dst(4, 8, 8, 12));
        // 纤细模型的手臂是 3 像素宽，位置也往里收 1 像素
        if (Slim)
        {
            DrawPart(context, skin, new Rect(44, 20, 3, 12), Dst(1, 8, 3, 12));
            DrawPart(context, skin, new Rect(36, 52, 3, 12), Dst(12, 8, 3, 12));
        }
        else
        {
            DrawPart(context, skin, new Rect(44, 20, 4, 12), Dst(0, 8, 4, 12));
            DrawPart(context, skin, new Rect(36, 52, 4, 12), Dst(12, 8, 4, 12));
        }
        DrawPart(context, skin, new Rect(8, 8, 8, 8), Dst(4, 0, 8, 8));

        // 帽子/外层：有内容才盖上去
        DrawPart(context, skin, new Rect(40, 8, 8, 8), Dst(4, 0, 8, 8), skipTransparent: true);
    }

    private static void DrawPart(DrawingContext context, Bitmap skin, Rect source, Rect destination, bool skipTransparent = false)
    {
        if (skipTransparent && !HasPixels(source, skin)) return;
        context.DrawImage(skin, source, destination);
    }

    /// <summary>粗略判断外层区域是否有不透明像素，避免画出全透明的黑块。</summary>
    private static bool HasPixels(Rect source, Bitmap skin)
    {
        try
        {
            var stride = (int)source.Width * 4;
            var length = stride * (int)source.Height;
            var buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(length);
            try
            {
                skin.CopyPixels(new PixelRect((int)source.X, (int)source.Y, (int)source.Width, (int)source.Height),
                    buffer, length, stride);
                for (var i = 3; i < length; i += 4)
                    if (System.Runtime.InteropServices.Marshal.ReadByte(buffer, i) > 16) return true;
                return false;
            }
            finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer); }
        }
        catch { return true; }
    }
}
