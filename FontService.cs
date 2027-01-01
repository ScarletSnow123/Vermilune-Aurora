using Avalonia;
using Avalonia.Media;

namespace Vermilune.Avalonia;

/// <summary>把设置里的字体族写进应用资源，DisplayFont / UiFont 都是动态引用，改完立刻生效。</summary>
public static class FontService
{
    public const string DefaultFamily = "Segoe UI Variable Display, Microsoft YaHei UI, Segoe UI";

    public static readonly (string Name, string Family)[] Presets =
    {
        ("默认（终端展示字）", DefaultFamily),
        ("Segoe UI", "Segoe UI, Microsoft YaHei UI"),
        ("微软雅黑", "Microsoft YaHei UI, Segoe UI"),
        ("Bahnschrift（机械感）", "Bahnschrift, Microsoft YaHei UI, Segoe UI"),
        ("等线（细）", "DengXian, Microsoft YaHei UI, Segoe UI"),
        ("等宽（Cascadia）", "Cascadia Mono, Consolas, Microsoft YaHei UI")
    };

    /// <summary>展示字（Anybody 终端字）只负责拉丁字母和数字，中文与正文继续用用户在设置里选定的字体。</summary>
    public const string DisplayFamily = "avares://Vermilune_Aurora/Assets/Fonts#Anybody, Microsoft YaHei UI, Segoe UI";

    public static void Apply(string? family)
    {
        if (Application.Current is null) return;
        var text = string.IsNullOrWhiteSpace(family) ? DefaultFamily : family;
        Application.Current.Resources["UiFont"] = new FontFamily(text);
        Application.Current.Resources["DisplayFont"] = new FontFamily(DisplayFamily + ", " + text);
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
