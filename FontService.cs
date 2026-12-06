using Avalonia;
using Avalonia.Media;

namespace Vermilune.Avalonia;

/// <summary>把设置里的字体族写进应用资源，DisplayFont / UiFont 都是动态引用，改完立刻生效。</summary>
public static class FontService
{
    public const string DefaultFamily = "Segoe UI Variable Display, Microsoft YaHei UI, Segoe UI";

    public static readonly (string Name, string Family)[] Presets =
    {
        ("默认（圆滑粗体）", DefaultFamily),
        ("Segoe UI", "Segoe UI, Microsoft YaHei UI"),
        ("微软雅黑", "Microsoft YaHei UI, Segoe UI"),
        ("Bahnschrift（机械感）", "Bahnschrift, Microsoft YaHei UI, Segoe UI"),
        ("等线（细）", "DengXian, Microsoft YaHei UI, Segoe UI"),
        ("等宽（Cascadia）", "Cascadia Mono, Consolas, Microsoft YaHei UI")
    };

    public static void Apply(string? family)
    {
        if (Application.Current is null) return;
        var text = string.IsNullOrWhiteSpace(family) ? DefaultFamily : family;
        var font = new FontFamily(text);
        Application.Current.Resources["DisplayFont"] = font;
        Application.Current.Resources["UiFont"] = font;
    }

    public static int IndexOf(string? family)
    {
        if (string.IsNullOrWhiteSpace(family)) return 0;
        for (var i = 0; i < Presets.Length; i++)
            if (string.Equals(Presets[i].Family, family, System.StringComparison.OrdinalIgnoreCase))
                return i;
        return 0;
    }
}
