using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Vermilune.Avalonia.Controls;

/// <summary>
/// 纸面上的测绘网格：细网格、十字定位点和四角定位括号。
/// 只做背景层的结构提示，不参与命中，也不抢内容。
/// </summary>
public class BlueprintLayer : Control
{
    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 1 || h <= 1) return;

        var light = ThemeService.IsLightVariant;
        var ink = light ? Color.FromRgb(23, 24, 25) : Color.FromRgb(242, 241, 234);
        var fine = new Pen(new SolidColorBrush(Color.FromArgb(light ? (byte)18 : (byte)14, ink.R, ink.G, ink.B)), 1);
        var mark = new Pen(new SolidColorBrush(Color.FromArgb(light ? (byte)56 : (byte)44, ink.R, ink.G, ink.B)), 1);
        // 标记线跟随用户强调色，不再固定黄色
        var accent = Color.FromRgb(242, 160, 181);
        if (Application.Current?.Resources.TryGetResource("AccentColor", null, out var accentValue) == true &&
            accentValue is Color accentColor)
            accent = accentColor;
        var accentPen = new Pen(new SolidColorBrush(accent), 2);

        const double step = 48;
        for (var x = step; x < w; x += step)
            context.DrawLine(fine, new Point(x, 0), new Point(x, h));
        for (var y = step; y < h; y += step)
            context.DrawLine(fine, new Point(0, y), new Point(w, y));

        // 十字定位点，每 4 格一个
        const double major = step * 4;
        for (var x = major; x < w; x += major)
        {
            for (var y = major; y < h; y += major)
            {
                context.DrawLine(mark, new Point(x - 5, y), new Point(x + 5, y));
                context.DrawLine(mark, new Point(x, y - 5), new Point(x, y + 5));
            }
        }

        // 四角定位括号
        const double len = 14;
        var edge = 18.0;
        var corners = new[]
        {
            (new Point(edge, edge), 1.0, 1.0),
            (new Point(w - edge, edge), -1.0, 1.0),
            (new Point(edge, h - edge), 1.0, -1.0),
            (new Point(w - edge, h - edge), -1.0, -1.0)
        };
        foreach (var (p, sx, sy) in corners)
        {
            context.DrawLine(mark, p, new Point(p.X + len * sx, p.Y));
            context.DrawLine(mark, p, new Point(p.X, p.Y + len * sy));
        }

        // 左上角一小段强调色标尺，像图纸的装订标记
        context.DrawLine(accentPen, new Point(edge, edge + 26), new Point(edge + 26, edge + 26));
        context.DrawLine(accentPen, new Point(edge, edge + 26), new Point(edge, edge + 40));
    }
}
