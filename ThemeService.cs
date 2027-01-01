using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Vermilune.Core;

namespace Vermilune.Avalonia;

/// <summary>
/// 全局主题：深色 / 浅色 / 自定义。调色板里的画刷是同一批实例，
/// 改色时直接改 SolidColorBrush.Color，StaticResource / DynamicResource 都会跟着变。
/// </summary>
public static class ThemeService
{
    public sealed record Palette(
        string WindowBg, string Surface, string Surface2, string Surface3,
        string Stroke, string StrokeStrong, string BarBg, string BackdropTint,
        string TitleText, string SubText, string BodyText, string MutedText,
        string LogBg, string LogText, string SplashBg, string SplashTitle, string SplashText);

    public static readonly Palette Dark = new(
        "#0A0C0D", "#111518", "#171D21", "#1E262B",
        "#1EFFFFFF", "#33FFFFFF", "#0E1013", "#99000000",
        "#E6EDF0", "#9AA8B0", "#E6EDF0", "#66757E",
        "#0B0E10", "#C6D2D8", "#111518", "#E6EDF0", "#9AA8B0");

    public static readonly Palette Light = new(
        "#F4F6F7", "#FFFFFF", "#EEF1F3", "#E3E8EB",
        "#22000000", "#3D000000", "#FFFFFF", "#B3FFFFFF",
        "#1B2126", "#566269", "#24292D", "#7C8991",
        "#F7F9FA", "#2C3438", "#FFFFFF", "#1B2126", "#5A666E");

    public static AppSettings Current => LauncherApp.I.Settings;

    public static string Mode => Current.UiThemeMode is "light" or "custom" ? Current.UiThemeMode : "dark";

    public static bool IsLightVariant => Mode switch
    {
        "light" => true,
        "custom" => Luminance(Current.CustomWindowBg) > 0.55,
        _ => false
    };

    public static Palette EffectivePalette => Mode switch
    {
        "light" => Light,
        "custom" => CustomPalette(),
        _ => Dark
    };

    private static Palette CustomPalette() => new(
        Current.CustomWindowBg, Current.CustomSurface, Current.CustomSurface2, Current.CustomSurface3,
        Current.CustomStroke, Current.CustomStrokeStrong, Current.CustomBarBg, Current.CustomBackdropTint,
        Current.CustomTitleText, Current.CustomSubText, Current.CustomBodyText, Current.CustomMutedText,
        Current.CustomLogBg, Current.CustomLogText,
        Current.CustomSplashBg, Current.CustomSplashTitle, Current.CustomSplashText);

    /// <summary>边栏配色：深/浅模式用固定值，自定义模式用用户配的。</summary>
    public static (string Background, string Text, string Icon, double Opacity) RailColors => Mode switch
    {
        "light" => ("#F0F3F5", "#46545C", "#56636B", 1.0),
        "custom" => (Current.RailBackground, Current.RailTextColor, Current.RailIconColor, Current.RailOpacity),
        _ => ("#0E1013", "#9AA8B0", "#9AA8B0", 1.0)
    };

    public static void Apply(AppSettings? settings = null)
    {
        var app = Application.Current;
        if (app is null) return;

        if (settings is not null)
        {
            // 启动早期只加载了设置、还没初始化 LauncherApp 时用这条路径
            ApplyPalette(settings.UiThemeMode switch
            {
                "light" => Light,
                "custom" => new Palette(
                    settings.CustomWindowBg, settings.CustomSurface, settings.CustomSurface2, settings.CustomSurface3,
                    settings.CustomStroke, settings.CustomStrokeStrong, settings.CustomBarBg, settings.CustomBackdropTint,
                    settings.CustomTitleText, settings.CustomSubText, settings.CustomBodyText, settings.CustomMutedText,
                    settings.CustomLogBg, settings.CustomLogText,
                    settings.CustomSplashBg, settings.CustomSplashTitle, settings.CustomSplashText),
                _ => Dark
            });
            app.RequestedThemeVariant = settings.UiThemeMode switch
            {
                "light" => ThemeVariant.Light,
                "custom" => Luminance(settings.CustomWindowBg) > 0.55 ? ThemeVariant.Light : ThemeVariant.Dark,
                _ => ThemeVariant.Dark
            };
            return;
        }

        EnsureCustomSeeded();
        ApplyPalette(EffectivePalette);
        app.RequestedThemeVariant = IsLightVariant ? ThemeVariant.Light : ThemeVariant.Dark;
        if (Mode == "custom") SaveCustomBackup();
        RefreshMainWindow();
    }

    private static void RefreshMainWindow()
    {
        try
        {
            if (Application.Current?.ApplicationLifetime is global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime
                { MainWindow: global::Vermilune.Avalonia.Views.MainWindow window })
            {
                global::Avalonia.Threading.Dispatcher.UIThread.Post(window.RefreshThemeVisuals);
            }
        }
        catch { }
    }

    /// <summary>第一次切到“自定义”时，用浅色那套颜色打底。</summary>
    public static bool EnsureCustomSeeded()
    {
        var s = Current;
        if (s.UiThemeMode != "custom" || s.ThemeCustomSeeded) return false;

        s.ThemeCustomSeeded = true;
        s.RailBackground = "#F0F3F5";
        s.RailTextColor = "#46545C";
        s.RailIconColor = "#56636B";
        s.RailOpacity = 1.0;
        LauncherApp.I.Save();
        return true;
    }

    public static void ResetCustomToLight()
    {
        var s = Current;
        var d = Light;
        s.CustomWindowBg = d.WindowBg;
        s.CustomSurface = d.Surface;
        s.CustomSurface2 = d.Surface2;
        s.CustomSurface3 = d.Surface3;
        s.CustomStroke = d.Stroke;
        s.CustomStrokeStrong = d.StrokeStrong;
        s.CustomBarBg = d.BarBg;
        s.CustomBackdropTint = d.BackdropTint;
        s.CustomTitleText = d.TitleText;
        s.CustomSubText = d.SubText;
        s.CustomBodyText = d.BodyText;
        s.CustomMutedText = d.MutedText;
        s.CustomLogBg = d.LogBg;
        s.CustomLogText = d.LogText;
        s.CustomSplashBg = d.SplashBg;
        s.CustomSplashTitle = d.SplashTitle;
        s.CustomSplashText = d.SplashText;
        s.RailBackground = "#F0F3F5";
        s.RailTextColor = "#46545C";
        s.RailIconColor = "#56636B";
        s.RailOpacity = 1.0;
        s.ThemeCustomSeeded = true;
        LauncherApp.I.Save();
    }

    private static void ApplyPalette(Palette p)
    {
        SetBrush("WindowBgBrush", p.WindowBg);
        SetBrush("SurfaceBrush", p.Surface);
        SetBrush("Surface2Brush", p.Surface2);
        SetBrush("Surface3Brush", p.Surface3);
        SetBrush("SurfaceHoverBrush", IsLightVariant ? "#12000000" : "#12FFFFFF");
        SetBrush("HomeCardBrush", IsLightVariant ? "#D9FFFFFF" : "#B3111518");
        SetBrush("HomeCardBorderBrush", IsLightVariant ? "#1F000000" : "#26FFFFFF");
        SetBrush("StrokeBrush", p.Stroke);
        SetBrush("StrokeStrongBrush", p.StrokeStrong);
        SetBrush("BarBgBrush", p.BarBg);
        SetBrush("BackdropTintBrush", p.BackdropTint);
        SetBrush("TextTitleBrush", p.TitleText);
        SetBrush("TextSubBrush", p.SubText);
        SetBrush("TextBrush", p.BodyText);
        SetBrush("TextMutedBrush", p.MutedText);
        SetBrush("LogBgBrush", p.LogBg);
        SetBrush("LogTextBrush", p.LogText);
        SetBrush("SplashBgBrush", p.SplashBg);
        SetBrush("SplashTitleBrush", p.SplashTitle);
        SetBrush("SplashTextBrush", p.SplashText);
        SetBrush("TrackBrush", IsLightVariant ? "#22000000" : "#22FFFFFF");
        SetBrush("ScrollThumbBrush", IsLightVariant ? "#40000000" : "#40FFFFFF");
        SetBrush("OverlayBrush", IsLightVariant ? "#33000000" : "#66000000");
        SetBrush("DangerTextBrush", IsLightVariant ? "#C23B3B" : "#F07A7A");
        SetBrush("WarnTextBrush", IsLightVariant ? "#9A5B00" : "#F0C86A");
        SetBrush("InfoTextBrush", IsLightVariant ? "#2F6FB0" : "#7FB5F0");
    }

    private static void SetBrush(string key, string hex)
    {
        if (Application.Current is null) return;
        if (!Application.Current.Resources.TryGetResource(key, null, out var value) || value is not SolidColorBrush brush) return;
        if (Color.TryParse(hex, out var color)) brush.Color = color;
    }

    private static double Luminance(string hex)
    {
        if (!Color.TryParse(hex, out var c)) return 0.5;
        return (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
    }

    /// <summary>自定义配色的备份：切走再切回来、或者配置被重置时还能找回。</summary>
    private static string BackupPath => Path.Combine(AppPaths.DataDir, "custom-theme.json");

    public static void SaveCustomBackup()
    {
        try
        {
            var s = Current;
            Directory.CreateDirectory(AppPaths.DataDir);
            var data = new Dictionary<string, string>
            {
                ["windowBg"] = s.CustomWindowBg, ["surface"] = s.CustomSurface,
                ["surface2"] = s.CustomSurface2, ["surface3"] = s.CustomSurface3,
                ["stroke"] = s.CustomStroke, ["strokeStrong"] = s.CustomStrokeStrong,
                ["barBg"] = s.CustomBarBg, ["backdropTint"] = s.CustomBackdropTint,
                ["titleText"] = s.CustomTitleText, ["subText"] = s.CustomSubText,
                ["bodyText"] = s.CustomBodyText, ["mutedText"] = s.CustomMutedText,
                ["logBg"] = s.CustomLogBg, ["logText"] = s.CustomLogText,
                ["splashBg"] = s.CustomSplashBg, ["splashTitle"] = s.CustomSplashTitle,
                ["splashText"] = s.CustomSplashText,
                ["railBackground"] = s.RailBackground, ["railText"] = s.RailTextColor,
                ["railIcon"] = s.RailIconColor, ["railOpacity"] = s.RailOpacity.ToString("0.##")
            };
            File.WriteAllText(BackupPath, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Log.Warn("备份自定义主题失败：" + ex.Message); }
    }

    public static void RestoreCustomBackupIfNeeded()
    {
        try
        {
            if (!File.Exists(BackupPath)) return;
            var s = Current;
            if (s.ThemeCustomSeeded) return;
            var data = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(BackupPath));
            if (data is null) return;

            string Get(string key, string fallback) => data.TryGetValue(key, out var v) && v.StartsWith('#') ? v : fallback;
            s.CustomWindowBg = Get("windowBg", s.CustomWindowBg);
            s.CustomSurface = Get("surface", s.CustomSurface);
            s.CustomSurface2 = Get("surface2", s.CustomSurface2);
            s.CustomSurface3 = Get("surface3", s.CustomSurface3);
            s.CustomStroke = Get("stroke", s.CustomStroke);
            s.CustomStrokeStrong = Get("strokeStrong", s.CustomStrokeStrong);
            s.CustomBarBg = Get("barBg", s.CustomBarBg);
            s.CustomBackdropTint = Get("backdropTint", s.CustomBackdropTint);
            s.CustomTitleText = Get("titleText", s.CustomTitleText);
            s.CustomSubText = Get("subText", s.CustomSubText);
            s.CustomBodyText = Get("bodyText", s.CustomBodyText);
            s.CustomMutedText = Get("mutedText", s.CustomMutedText);
            s.CustomLogBg = Get("logBg", s.CustomLogBg);
            s.CustomLogText = Get("logText", s.CustomLogText);
            s.CustomSplashBg = Get("splashBg", s.CustomSplashBg);
            s.CustomSplashTitle = Get("splashTitle", s.CustomSplashTitle);
            s.CustomSplashText = Get("splashText", s.CustomSplashText);
            s.RailBackground = Get("railBackground", s.RailBackground);
            s.RailTextColor = Get("railText", s.RailTextColor);
            s.RailIconColor = Get("railIcon", s.RailIconColor);
            if (data.TryGetValue("railOpacity", out var opacity) && double.TryParse(opacity, out var o))
                s.RailOpacity = Math.Clamp(o, 0.2, 1);
            s.ThemeCustomSeeded = true;
            LauncherApp.I.Save();
        }
        catch (Exception ex) { Log.Warn("恢复自定义主题备份失败：" + ex.Message); }
    }
}
