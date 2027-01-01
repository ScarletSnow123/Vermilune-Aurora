using System;
using Avalonia;
using Avalonia.Media;
using Vermilune.Core;

namespace Vermilune.Avalonia;

/// <summary>把设置里的强调色写进应用资源，所有 DynamicResource 会即时刷新。</summary>
public static class AccentService
{
    public static void Apply(string hex)
    {
        if (Application.Current is null) return;
        try { if (LauncherApp.I.Settings.LegacyEndfieldUi) hex = "#FFEF00"; } catch { }
        if (!Color.TryParse(string.IsNullOrWhiteSpace(hex) ? "#8FD6B4" : hex, out var color)) return;

        var resources = Application.Current.Resources;
        resources["AccentColor"] = color;
        resources["AccentBrush"] = new SolidColorBrush(color);
        resources["AccentHoverBrush"] = new SolidColorBrush(Lighten(color, 0.18));
        resources["AccentPressedBrush"] = new SolidColorBrush(Lighten(color, -0.20));
        resources["AccentSoftBrush"] = new SolidColorBrush(Color.FromArgb(30, color.R, color.G, color.B));

        // 主操作与选中标线不再固定黄色，统一跟随用户强调色；文字颜色按强调色明暗自动选墨黑或纸白
        resources["SignalBrush"] = new SolidColorBrush(color);
        resources["SignalHoverBrush"] = new SolidColorBrush(Lighten(color, 0.18));
        resources["SignalPressedBrush"] = new SolidColorBrush(Lighten(color, -0.20));
        resources["SignalSoftBrush"] = new SolidColorBrush(Color.FromArgb(30, color.R, color.G, color.B));
        var onSignal = (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0 > 0.55
            ? Color.Parse("#171819")
            : Color.Parse("#F5F5F3");
        resources["OnSignalBrush"] = new SolidColorBrush(onSignal);

        // Fluent 自带的 Slider / ToggleSwitch / CheckBox / ColorPicker 用 SystemAccentColor，跟着用户强调色走
        resources["SystemAccentColor"] = color;
        resources["SystemAccentColorLight1"] = Lighten(color, 0.12);
        resources["SystemAccentColorLight2"] = Lighten(color, 0.24);
        resources["SystemAccentColorLight3"] = Lighten(color, 0.36);
        resources["SystemAccentColorDark1"] = Lighten(color, -0.12);
        resources["SystemAccentColorDark2"] = Lighten(color, -0.24);
        resources["SystemAccentColorDark3"] = Lighten(color, -0.36);
    }

    private static Color Lighten(Color color, double amount)
    {
        byte Mix(byte value) => (byte)Math.Clamp(value + (amount > 0 ? (255 - value) * amount : value * amount), 0, 255);
        return Color.FromArgb(color.A, Mix(color.R), Mix(color.G), Mix(color.B));
    }
}
