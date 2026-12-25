using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Input;

namespace Vermilune.Core;

public sealed record ShortcutAction(string Id, string Label, string Hint, string DefaultKey);

/// <summary>
/// 主窗口的翻页和跳页快捷键。存单个键（不区分大小写），空字符串表示清掉不用。
/// </summary>
public static class Shortcuts
{
    public static readonly IReadOnlyList<ShortcutAction> All = new List<ShortcutAction>
    {
        new("next", "下一页", "翻到右边那一页", "J"),
        new("prev", "上一页", "翻回左边那一页", "K"),
        new("nextArrow", "下一页（方向键）", "方向键往下也能翻", "Down"),
        new("prevArrow", "上一页（方向键）", "方向键往上也能翻", "Up"),
        new("page:launch", "启动页", "直接跳到主页", "1"),
        new("page:settings", "设置页", "直接跳到设置", "2"),
        new("page:download", "下载页", "直接跳到下载", "3"),
        new("page:versions", "版本页", "直接跳到版本", "4"),
        new("page:multiplayer", "联机页", "直接跳到联机", "5"),
        new("page:sync", "同步页", "直接跳到同步", "6"),
        new("page:error", "报错页", "直接跳到报错", "7"),
        new("page:more", "更多页", "直接跳到更多", "8"),
    };

    public static string DefaultKey(string id)
        => All.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.Ordinal))?.DefaultKey ?? "";

    public static string LabelFor(string id)
        => All.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.Ordinal))?.Label ?? id;

    /// <summary>取当前生效的键；没存过用默认，存了空字符串表示用户清掉了。</summary>
    public static string Get(AppSettings settings, string id)
    {
        if (settings.ShortcutKeys is not null && settings.ShortcutKeys.TryGetValue(id, out var value))
            return (value ?? "").Trim();
        return DefaultKey(id);
    }

    public static void ResetDefaults(AppSettings settings)
    {
        // 逐个写回默认键，而不是清空字典：launcher.json 保存时会把旧字段合并回来，
        // 空字典会被旧值重新填上，恢复默认就失效了。
        settings.ShortcutKeys ??= new();
        foreach (var action in All) settings.ShortcutKeys[action.Id] = action.DefaultKey;
    }

    /// <summary>把物理按键转成存储用的记号；不是可绑定的键就返回 null。</summary>
    public static string? Token(Key key)
    {
        if (key >= Key.A && key <= Key.Z) return key.ToString();
        if (key >= Key.D0 && key <= Key.D9) return ((int)key - (int)Key.D0).ToString();
        if (key >= Key.F1 && key <= Key.F12) return key.ToString();
        if (key >= Key.NumPad0 && key <= Key.NumPad9) return "Num" + ((int)key - (int)Key.NumPad0);
        return key switch
        {
            Key.Up => "Up",
            Key.Down => "Down",
            Key.Left => "Left",
            Key.Right => "Right",
            Key.Home => "Home",
            Key.End => "End",
            Key.PageUp => "PageUp",
            Key.PageDown => "PageDown",
            _ => null
        };
    }

    public static string? Capture(Key key, KeyModifiers modifiers, out string error)
    {
        error = "";
        if ((modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) != 0)
        {
            error = "不支持 Ctrl、Alt 这类组合键，单个键就行。";
            return null;
        }
        var token = Token(key);
        if (token is null)
        {
            error = "这个键不行，换个字母、数字、方向键或者 F1 到 F12。";
            return null;
        }
        return token;
    }

    public static string Display(string? token)
    {
        var value = (token ?? "").Trim();
        if (value.Length == 0) return "未设置";
        var known = value switch
        {
            "Down" => "↓",
            "Up" => "↑",
            "Left" => "←",
            "Right" => "→",
            "Home" => "Home",
            "End" => "End",
            "PageUp" => "PageUp",
            "PageDown" => "PageDown",
            _ when value.StartsWith("Num", StringComparison.Ordinal) && value.Length > 3 => "小键盘 " + value[3..],
            _ => value.ToUpperInvariant()
        };
        return known;
    }

    public static bool Matches(AppSettings settings, string id, string? token)
    {
        if (string.IsNullOrEmpty(token)) return false;
        var bound = Get(settings, id);
        return bound.Length > 0 && string.Equals(bound, token, StringComparison.OrdinalIgnoreCase);
    }
}