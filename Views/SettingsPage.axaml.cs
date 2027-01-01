using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Avalonia.Media;
using Avalonia.Threading;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views;

public partial class SettingsPage : UserControl
{
    private bool _loading;
    private bool _ready;
    private bool _railPickerHooked;
    private string? _capturingShortcut;
    private string _shortcutError = "";
    private readonly Dictionary<string, Button> _shortcutButtons = new(StringComparer.Ordinal);

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += (_, _) => LoadSettings();
        AddHandler(KeyDownEvent, OnShortcutCaptureKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        SizeChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (ContentScroll is not null) ContentScroll.Offset = new Vector(0, 0);
        }, DispatcherPriority.Background);
    }

    private AppSettings Settings => LauncherApp.I.Settings;

    private void LoadSettings()
    {
        _loading = true;
        try
        {
            var radios = this.GetLogicalDescendants().OfType<RadioButton>().ToList();

            foreach (var tab in radios.Where(r => r.Tag is "classic" or "modern"))
                tab.IsChecked = string.Equals((string)tab.Tag!, Settings.HomeLayout, StringComparison.OrdinalIgnoreCase);

            foreach (var mode in radios.Where(r => r.Tag is "off" or "smooth" or "fancy"))
                mode.IsChecked = string.Equals((string)mode.Tag!, Settings.AnimationMode, StringComparison.OrdinalIgnoreCase);

            foreach (var wall in radios.Where(r => r.Tag is "15" or "30" or "60"))
                wall.IsChecked = (string)wall.Tag! == Settings.WallpaperFrameRate.ToString();

            foreach (var source in radios.Where(r => r.Tag is "auto" or "official" or "bmclapi"))
                source.IsChecked = string.Equals((string)source.Tag!, Settings.DownloadSource, StringComparison.OrdinalIgnoreCase);

            EffectsSwitch.IsChecked = Settings.EnableVisualEffects;
            PerformanceSwitch.IsChecked = Settings.PerformanceMode;
            IsolationSwitch.IsChecked = Settings.VersionIsolation;
        InstallerTabSwitch.IsChecked = Settings.ShowInstallerTab;

            MemorySlider.Value = Math.Clamp(Settings.MemoryMb, (int)MemorySlider.Minimum, (int)MemorySlider.Maximum);
            MemoryText.Text = $"{Settings.MemoryMb} MB";
            DataDirText.Text = AppPaths.DataDir;
        GameDirText.Text = LauncherApp.I.MinecraftDir;

            var accent = global::Avalonia.Media.Color.TryParse(Settings.Accent, out var c) ? c : global::Avalonia.Media.Color.Parse("#8FD6B4");
            RedSlider.Value = accent.R;
            GreenSlider.Value = accent.G;
            BlueSlider.Value = accent.B;
            UpdateColorPreview();

            FontBox.ItemsSource = FontService.Presets.Select(p => p.Name).ToList();
            FontBox.SelectedIndex = FontService.IndexOf(Settings.UiFont);

            BgOpacitySlider.Value = Math.Clamp(Settings.BackgroundImageOpacity * 100, 0, 100);
            BgOpacityText.Text = ((int)Math.Round(Settings.BackgroundImageOpacity * 100)) + "%";
            RandomBgCheck.IsChecked = Settings.RandomCustomBackground;
            SceneAnimatedCheck.IsChecked = Settings.WallpaperSceneAnimated;
            BgPathText.Text = string.IsNullOrWhiteSpace(Settings.BackgroundImage) || Settings.BackgroundImage == "none"
                ? "支持图片、GIF、WebP 与 HTML。"
                : System.IO.Path.GetFileName(Settings.BackgroundImage);

            AdvDataDirText.Text = AppPaths.DataDir;
            AdvCacheSizeText.Text = "当前 " + FormatSize(DirSize(AppPaths.CacheDir));
            UpdateWikiStatus();

            RailOpacitySlider.Value = Math.Clamp(Settings.RailOpacity * 100, 20, 100);
            RailOpacityText.Text = ((int)Math.Round(Settings.RailOpacity * 100)) + "%";
            RailBgBox.Text = Settings.RailBackground;
            RailTextBox.Text = Settings.RailTextColor;
            RailIconBox.Text = Settings.RailIconColor;
            RailBgPicker.Color = TryColor(Settings.RailBackground, "#0E1013");
            RailTextPicker.Color = TryColor(Settings.RailTextColor, "#9AA8B0");
            RailIconPicker.Color = TryColor(Settings.RailIconColor, "#9AA8B0");

            ThemeDarkRadio.IsChecked = Settings.UiThemeMode == "dark";
            ThemeLightRadio.IsChecked = Settings.UiThemeMode == "light";
            ThemeCustomRadio.IsChecked = Settings.UiThemeMode == "custom";
            PanelThemeCustom.IsVisible = Settings.UiThemeMode == "custom";
            SyncCustomPickers();
            SyncAvatarRadios();

            // 取色器在模板应用后可能再抛一次默认色，等加载完成后再挂事件并去重
            if (!_railPickerHooked)
            {
                RailBgPicker.ColorChanged += RailColor_Changed;
                RailTextPicker.ColorChanged += RailColor_Changed;
                RailIconPicker.ColorChanged += RailColor_Changed;
                _railPickerHooked = true;
            }

            BgDefaultRadio.IsChecked = Settings.BackgroundMode == "default";
            BgCustomRadio.IsChecked = Settings.BackgroundMode == "custom";
            BgWallpaperRadio.IsChecked = Settings.BackgroundMode == "wallpaper";

            EnsureShortcutRows();
            _capturingShortcut = null;
            _shortcutError = "";
            RefreshShortcutButtons();
        }
        finally
        {
            _loading = false;
            _ready = true;
        }
    }

    private void Save()
    {
        if (_loading) return;
        LauncherApp.I.Save();
    }

    // ---------- 快捷键 ----------

    private void EnsureShortcutRows()
    {
        if (ShortcutRows is null || _shortcutButtons.Count > 0) return;
        ShortcutRows.Children.Clear();
        _shortcutButtons.Clear();
        for (var i = 0; i < Shortcuts.All.Count; i++)
        {
            var action = Shortcuts.All[i];
            var row = new Border();
            row.Classes.Add("v2Row");
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            grid.ColumnSpacing = 16;
            var text = new StackPanel { Spacing = 2 };
            var title = new TextBlock { Text = action.Label };
            title.Classes.Add("v2SettingName");
            var hint = new TextBlock { Text = action.Hint };
            hint.Classes.Add("v2Caption");
            text.Children.Add(title);
            text.Children.Add(hint);
            var button = new Button
            {
                Tag = action.Id,
                MinWidth = 108,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            button.Classes.Add("v2Soft");
            button.Click += ShortcutKey_Click;
            grid.Children.Add(text);
            Grid.SetColumn(button, 1);
            grid.Children.Add(button);
            row.Child = grid;
            ShortcutRows.Children.Add(row);
            _shortcutButtons[action.Id] = button;
        }
        RefreshShortcutButtons();
    }

    private void RefreshShortcutButtons()
    {
        if (_shortcutButtons.Count == 0) return;
        foreach (var action in Shortcuts.All)
        {
            if (!_shortcutButtons.TryGetValue(action.Id, out var button)) continue;
            var capturing = string.Equals(_capturingShortcut, action.Id, StringComparison.Ordinal);
            button.Content = capturing
                ? (_shortcutError.Length > 0 ? "换个键" : "按一个键…")
                : Shortcuts.Display(Shortcuts.Get(Settings, action.Id));
            ToolTip.SetTip(button, capturing
                ? (_shortcutError.Length > 0 ? _shortcutError : "Esc 取消，Backspace 清除")
                : "点击修改按键");
        }
    }

    private void ShortcutKey_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        _capturingShortcut = string.Equals(_capturingShortcut, id, StringComparison.Ordinal) ? null : id;
        _shortcutError = "";
        RefreshShortcutButtons();
        if (sender is Button button) button.Focus();
        ShortcutStatusText.Text = _capturingShortcut is null
            ? "未修改。"
            : $"为「{Shortcuts.LabelFor(id)}」设置新键；Esc 取消，Backspace 清除。";
    }

    private void OnShortcutCaptureKey(object? sender, KeyEventArgs e)
    {
        if (_capturingShortcut is null) return;
        var id = _capturingShortcut;
        e.Handled = true;

        if (e.Key == Key.Escape)
        {
            _capturingShortcut = null;
            _shortcutError = "";
            RefreshShortcutButtons();
            ShortcutStatusText.Text = "未修改。";
            return;
        }
        if (e.Key is Key.Back or Key.Delete)
        {
            Settings.ShortcutKeys[id] = "";
            LauncherApp.I.Save();
            _capturingShortcut = null;
            _shortcutError = "";
            RefreshShortcutButtons();
            ShortcutStatusText.Text = $"「{Shortcuts.LabelFor(id)}」快捷键已清除并自动保存。";
            return;
        }

        _shortcutError = "";
        var token = Shortcuts.Capture(e.Key, e.KeyModifiers, out var error);
        if (token is null)
        {
            _shortcutError = error;
            RefreshShortcutButtons();
            ShortcutStatusText.Text = error;
            return;
        }
        var conflict = Shortcuts.All.FirstOrDefault(a =>
            !string.Equals(a.Id, id, StringComparison.Ordinal) &&
            string.Equals(Shortcuts.Get(Settings, a.Id), token, StringComparison.OrdinalIgnoreCase));
        if (conflict is not null)
        {
            _shortcutError = $"「{Shortcuts.Display(token)}」已经给「{conflict.Label}」用了，换一个，或者先把那边清掉。";
            RefreshShortcutButtons();
            ShortcutStatusText.Text = _shortcutError;
            return;
        }

        Settings.ShortcutKeys[id] = token;
        LauncherApp.I.Save();
        _capturingShortcut = null;
        _shortcutError = "";
        RefreshShortcutButtons();
        ShortcutStatusText.Text = $"「{Shortcuts.LabelFor(id)}」已设为 {Shortcuts.Display(token)}，自动保存。";
    }

    private void ResetShortcuts_Click(object? sender, RoutedEventArgs e)
    {
        Shortcuts.ResetDefaults(Settings);
        LauncherApp.I.Save();
        _capturingShortcut = null;
        _shortcutError = "";
        RefreshShortcutButtons();
        ShortcutStatusText.Text = "已恢复默认快捷键，自动保存。";
    }
    // ---------- 全局模式、自定义主题 ----------

    private static string GetCustom(AppSettings s, string tag) => tag switch
    {
        "CustomWindowBg" => s.CustomWindowBg,
        "CustomSurface" => s.CustomSurface,
        "CustomSurface2" => s.CustomSurface2,
        "CustomSurface3" => s.CustomSurface3,
        "CustomStroke" => s.CustomStroke,
        "CustomStrokeStrong" => s.CustomStrokeStrong,
        "CustomBarBg" => s.CustomBarBg,
        "CustomBackdropTint" => s.CustomBackdropTint,
        "CustomTitleText" => s.CustomTitleText,
        "CustomSubText" => s.CustomSubText,
        "CustomBodyText" => s.CustomBodyText,
        "CustomMutedText" => s.CustomMutedText,
        "CustomLogBg" => s.CustomLogBg,
        "CustomLogText" => s.CustomLogText,
        "CustomSplashBg" => s.CustomSplashBg,
        "CustomSplashTitle" => s.CustomSplashTitle,
        "CustomSplashText" => s.CustomSplashText,
        _ => "#000000"
    };

    private static void SetCustom(AppSettings s, string tag, string hex)
    {
        switch (tag)
        {
            case "CustomWindowBg": s.CustomWindowBg = hex; break;
            case "CustomSurface": s.CustomSurface = hex; break;
            case "CustomSurface2": s.CustomSurface2 = hex; break;
            case "CustomSurface3": s.CustomSurface3 = hex; break;
            case "CustomStroke": s.CustomStroke = hex; break;
            case "CustomStrokeStrong": s.CustomStrokeStrong = hex; break;
            case "CustomBarBg": s.CustomBarBg = hex; break;
            case "CustomBackdropTint": s.CustomBackdropTint = hex; break;
            case "CustomTitleText": s.CustomTitleText = hex; break;
            case "CustomSubText": s.CustomSubText = hex; break;
            case "CustomBodyText": s.CustomBodyText = hex; break;
            case "CustomMutedText": s.CustomMutedText = hex; break;
            case "CustomLogBg": s.CustomLogBg = hex; break;
            case "CustomLogText": s.CustomLogText = hex; break;
            case "CustomSplashBg": s.CustomSplashBg = hex; break;
            case "CustomSplashTitle": s.CustomSplashTitle = hex; break;
            case "CustomSplashText": s.CustomSplashText = hex; break;
        }
    }

    private void SyncCustomPickers()
    {
        var s = Settings;
        TCWindowBg.Color = TryColor(s.CustomWindowBg, "#F4F6F7");
        TCSurface.Color = TryColor(s.CustomSurface, "#FFFFFF");
        TCSurface2.Color = TryColor(s.CustomSurface2, "#EEF1F3");
        TCSurface3.Color = TryColor(s.CustomSurface3, "#E3E8EB");
        TCStroke.Color = TryColor(s.CustomStroke, "#22000000");
        TCStrokeStrong.Color = TryColor(s.CustomStrokeStrong, "#3D000000");
        TCBarBg.Color = TryColor(s.CustomBarBg, "#FFFFFF");
        TCBackdrop.Color = TryColor(s.CustomBackdropTint, "#B3FFFFFF");
        TCTitle.Color = TryColor(s.CustomTitleText, "#1B2126");
        TCSub.Color = TryColor(s.CustomSubText, "#566269");
        TCBody.Color = TryColor(s.CustomBodyText, "#24292D");
        TCMuted.Color = TryColor(s.CustomMutedText, "#7C8991");
        TCLogBg.Color = TryColor(s.CustomLogBg, "#F7F9FA");
        TCLogText.Color = TryColor(s.CustomLogText, "#2C3438");
        TCSplashBg.Color = TryColor(s.CustomSplashBg, "#FFFFFF");
        TCSplashTitle.Color = TryColor(s.CustomSplashTitle, "#1B2126");
        TCSplashText.Color = TryColor(s.CustomSplashText, "#5A666E");
    }

    // ---------- 主页头像框样式 ----------

    private void SyncAvatarRadios()
    {
        var shape = Settings.HomeAvatarShape;
        foreach (var radio in this.GetLogicalDescendants().OfType<RadioButton>())
        {
            if (radio.GroupName is "AvatarShape" or "AvatarShapeCustom" && radio.Tag is string tag)
                radio.IsChecked = string.Equals(tag, shape, StringComparison.OrdinalIgnoreCase);
        }

        AvatarRadiusRow.IsVisible = shape == "rounded";
        AvatarCustomRow.IsVisible = shape == "custom";
        AvatarCustomHint.Text = AvatarImageService.Exists()
            ? "当前使用自定义图片，可随时更换。"
            : "尚未选择图片，选择后可裁剪。";
        AvatarCustomRadiusRow.IsVisible = shape == "custom" && Settings.HomeAvatarCustomShape != "circle";
        AvatarRadiusSlider.Value = Math.Clamp(Settings.HomeAvatarRadius, 0, 50);
        AvatarRadiusText.Text = ((int)Math.Round(Settings.HomeAvatarRadius)) + "%";
        AvatarCustomRadiusSlider.Value = Math.Clamp(Settings.HomeAvatarRadius, 0, 50);
        AvatarCustomRadiusText.Text = ((int)Math.Round(Settings.HomeAvatarRadius)) + "%";

        foreach (var radio in this.GetLogicalDescendants().OfType<RadioButton>())
        {
            if (radio.GroupName == "AvatarCustomShape" && radio.Tag is string customTag)
                radio.IsChecked = string.Equals(customTag, Settings.HomeAvatarCustomShape, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void AvatarShape_Checked(object? sender, RoutedEventArgs e)
    {
        if (_loading || !_ready || sender is not RadioButton { Tag: string shape }) return;
        Settings.HomeAvatarShape = shape;
        SyncAvatarRadios();
        (TopLevel.GetTopLevel(this) as MainWindow)?.RefreshAvatarShape();
        Save();
    }

    private void AvatarCustomShape_Checked(object? sender, RoutedEventArgs e)
    {
        if (_loading || !_ready || sender is not RadioButton { Tag: string shape }) return;
        Settings.HomeAvatarCustomShape = shape;
        AvatarCustomRadiusRow.IsVisible = shape != "circle";
        (TopLevel.GetTopLevel(this) as MainWindow)?.RefreshAvatarShape();
        Save();
    }

    private void AvatarCustomRadius_Changed(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_loading || !_ready || AvatarCustomRadiusSlider is null) return;
        Settings.HomeAvatarRadius = Math.Clamp(AvatarCustomRadiusSlider.Value, 0, 50);
        AvatarCustomRadiusText.Text = ((int)Math.Round(Settings.HomeAvatarRadius)) + "%";
        AvatarRadiusSlider.Value = Settings.HomeAvatarRadius;
        AvatarRadiusText.Text = AvatarCustomRadiusText.Text;
        (TopLevel.GetTopLevel(this) as MainWindow)?.RefreshAvatarShape();
        Save();
    }
    private async void ChooseAvatar_Click(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null) return;
        try
        {
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择头像图片",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("图片")
                    {
                        Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp" }
                    }
                }
            });
            var file = files.FirstOrDefault();
            if (file is null) return;

            await using var stream = await file.OpenReadAsync();
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);

            var owner = TopLevel.GetTopLevel(this) as Window;
            var cropped = await Dialogs.CropAvatarDialog.ShowAsync(owner, memory.ToArray());
            if (cropped is null) return;

            if (!AvatarImageService.Save(cropped, out var error))
            {
                AvatarCustomHint.Text = error;
                return;
            }

            Settings.HomeAvatarImage = AvatarImageService.FileName;
            Settings.HomeAvatarImageData = Convert.ToBase64String(cropped);
            Settings.HomeAvatarShape = "custom";
            (TopLevel.GetTopLevel(this) as MainWindow)?.RefreshAvatarShape();
            SyncAvatarRadios();
            Save();
            AvatarCustomHint.Text = "换好了，主页立刻生效。";
        }
        catch (Exception ex)
        {
            AvatarCustomHint.Text = "头像没换成：" + ex.Message;
        }
    }

    private void ClearAvatar_Click(object? sender, RoutedEventArgs e)
    {
        AvatarImageService.Clear();
        Settings.HomeAvatarImage = "";
        Settings.HomeAvatarImageData = "";
        if (Settings.HomeAvatarShape == "custom") Settings.HomeAvatarShape = "circle";
        (TopLevel.GetTopLevel(this) as MainWindow)?.RefreshAvatarShape();
        SyncAvatarRadios();
        Save();
    }
    private void AvatarRadius_Changed(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_loading || !_ready || AvatarRadiusSlider is null) return;
        Settings.HomeAvatarRadius = Math.Clamp(AvatarRadiusSlider.Value, 0, 50);
        AvatarRadiusText.Text = ((int)Math.Round(Settings.HomeAvatarRadius)) + "%";
        if (Settings.HomeAvatarShape == "custom")
            (TopLevel.GetTopLevel(this) as MainWindow)?.RefreshAvatarShape();
        Save();
    }
    private void ApplyGlobalTheme()
    {
        ThemeService.Apply();
        (TopLevel.GetTopLevel(this) as MainWindow)?.ApplyRailTheme();
    }

    private void ThemeMode_Checked(object? sender, RoutedEventArgs e)
    {
        if (_loading || !_ready || sender is not RadioButton { Tag: string mode }) return;
        Settings.UiThemeMode = mode;
        if (mode == "custom") ThemeService.EnsureCustomSeeded();
        PanelThemeCustom.IsVisible = mode == "custom";
        SyncCustomPickers();
        ApplyGlobalTheme();
        Save();
    }

    private void ThemeColor_Changed(object? sender, ColorChangedEventArgs e)
    {
        if (_loading || !_ready || sender is not ColorPicker { Tag: string tag } picker) return;
        SetCustom(Settings, tag, Hex(picker.Color));
        ApplyGlobalTheme();
        Save();
    }

    private void ResetCustomTheme_Click(object? sender, RoutedEventArgs e)
    {
        ThemeService.ResetCustomToLight();
        SyncCustomPickers();
        RailOpacitySlider.Value = 100;
        RailOpacityText.Text = "100%";
        RailBgBox.Text = Settings.RailBackground;
        RailTextBox.Text = Settings.RailTextColor;
        RailIconBox.Text = Settings.RailIconColor;
        RailBgPicker.Color = TryColor(Settings.RailBackground, "#F0F3F5");
        RailTextPicker.Color = TryColor(Settings.RailTextColor, "#46545C");
        RailIconPicker.Color = TryColor(Settings.RailIconColor, "#56636B");
        ApplyGlobalTheme();
        Save();
    }

    private void Tab_Checked(object? sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tag }) return;
        PanelAppearance.IsVisible = tag == "appearance";
        PanelLaunch.IsVisible = tag == "launch";
        PanelDownload.IsVisible = tag == "download";
        PanelData.IsVisible = tag == "data";
        PanelAdvanced.IsVisible = tag == "advanced";
        PanelKeys.IsVisible = tag == "keys";
        // 换分类时右栏回到顶部，别留在上一个分类滚到的位置
        if (ContentScroll is not null) ContentScroll.Offset = default;
    }

    private void HomeLayout_Checked(object? sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string tag }) return;
        Settings.HomeLayout = tag;
        Save();
    }

    private void Color_Changed(object? sender, RangeBaseValueChangedEventArgs e) => UpdateColorPreview();

    private void UpdateColorPreview()
    {
        var r = (byte)Math.Clamp(RedSlider.Value, 0, 255);
        var g = (byte)Math.Clamp(GreenSlider.Value, 0, 255);
        var b = (byte)Math.Clamp(BlueSlider.Value, 0, 255);
        RedText.Text = r.ToString();
        GreenText.Text = g.ToString();
        BlueText.Text = b.ToString();
        var hex = $"#{r:X2}{g:X2}{b:X2}";
        ColorPreview.Background = new global::Avalonia.Media.SolidColorBrush(global::Avalonia.Media.Color.FromRgb(r, g, b));
        // 初始化时也要同步，否则 HexBox 会停在 XAML 的默认 #8FD6B4，和滑条/色块对不上
        HexBox.Text = hex;
    }

    private void ApplyColor_Click(object? sender, RoutedEventArgs e)
    {
        string hex;
        if (global::Avalonia.Media.Color.TryParse(HexBox.Text?.Trim(), out var typed))
            hex = $"#{typed.R:X2}{typed.G:X2}{typed.B:X2}";
        else
        {
            var r = (byte)Math.Clamp(RedSlider.Value, 0, 255);
            var g = (byte)Math.Clamp(GreenSlider.Value, 0, 255);
            var b = (byte)Math.Clamp(BlueSlider.Value, 0, 255);
            hex = $"#{r:X2}{g:X2}{b:X2}";
        }

        Settings.Accent = hex;
        AccentService.Apply(hex);
        HexBox.Text = hex;
        Save();
        LauncherApp.I.Notify("颜色", "换好了：" + hex);
    }

    private void Font_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready || FontBox.SelectedIndex < 0) return;
        var preset = FontService.Presets[FontBox.SelectedIndex];
        Settings.UiFont = preset.Family;
        FontService.Apply(preset.Family);
        Save();
    }

    private static global::Avalonia.Media.Color TryColor(string? text, string fallback)
        => global::Avalonia.Media.Color.TryParse(string.IsNullOrWhiteSpace(text) ? fallback : text, out var c)
            ? c
            : global::Avalonia.Media.Color.Parse(fallback);

    /// <summary>取色器一改就即时上色，同时把十六进制框同步过去。</summary>
    private void RailColor_Changed(object? sender, ColorChangedEventArgs e)
    {
        if (!_ready || _loading) return;

        Settings.RailBackground = Hex(RailBgPicker.Color);
        Settings.RailTextColor = Hex(RailTextPicker.Color);
        Settings.RailIconColor = Hex(RailIconPicker.Color);
        RailBgBox.Text = Settings.RailBackground;
        RailTextBox.Text = Settings.RailTextColor;
        RailIconBox.Text = Settings.RailIconColor;
        (TopLevel.GetTopLevel(this) as MainWindow)?.ApplyRailTheme();
        Save();
    }

    private static string Hex(global::Avalonia.Media.Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    private void RailOpacity_Changed(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_ready || RailOpacitySlider is null) return;
        Settings.RailOpacity = Math.Clamp(RailOpacitySlider.Value / 100.0, 0.2, 1.0);
        RailOpacityText.Text = ((int)Math.Round(RailOpacitySlider.Value)) + "%";
        (TopLevel.GetTopLevel(this) as MainWindow)?.ApplyRailTheme();
        Save();
    }

    private void ApplyRailColors_Click(object? sender, RoutedEventArgs e)
    {
        Settings.RailBackground = NormalizeHex(RailBgBox.Text, Settings.RailBackground, "#0E1013");
        Settings.RailTextColor = NormalizeHex(RailTextBox.Text, Settings.RailTextColor, "#9AA8B0");
        Settings.RailIconColor = NormalizeHex(RailIconBox.Text, Settings.RailIconColor, "#9AA8B0");
        RailBgBox.Text = Settings.RailBackground;
        RailTextBox.Text = Settings.RailTextColor;
        RailIconBox.Text = Settings.RailIconColor;
        RailBgPicker.Color = TryColor(Settings.RailBackground, "#0E1013");
        RailTextPicker.Color = TryColor(Settings.RailTextColor, "#9AA8B0");
        RailIconPicker.Color = TryColor(Settings.RailIconColor, "#9AA8B0");
        (TopLevel.GetTopLevel(this) as MainWindow)?.ApplyRailTheme();
        Save();
    }

    private static string NormalizeHex(string? text, string current, string fallback)
    {
        if (global::Avalonia.Media.Color.TryParse(text?.Trim(), out var color))
            return $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        return string.IsNullOrWhiteSpace(current) ? fallback : current;
    }

    public void ShowAdvanced()
    {
        foreach (var radio in this.GetVisualDescendants().OfType<RadioButton>())
        {
            // 顶部页签用 Tag 区分：appearance、launch、download、data、advanced
            if (radio.GroupName == "SettingsTab" && radio.Tag as string == "advanced")
                radio.IsChecked = true;
        }
    }

    private async void OpenDebug_Click(object? sender, RoutedEventArgs e)
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner is null) return;
        var dialog = new Dialogs.DebugDialog();
        await dialog.ShowDialog(owner);
    }



    private void OpenLogs_Click(object? sender, RoutedEventArgs e) => Shell.OpenLogs();

    private async void ChooseGameDir_Click(object? sender, RoutedEventArgs e)
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner is null) return;
        var changed = await Dialogs.GameFolderDialog.ShowAsync(owner);
        GameDirText.Text = LauncherApp.I.MinecraftDir;
        if (changed)
            LauncherApp.I.Notify("游戏目录", "换好了：" + LauncherApp.I.MinecraftDir);
    }
    private void OpenGameDir_Click(object? sender, RoutedEventArgs e)
    {
        var dir = LauncherApp.I.MinecraftDir;
        if (Directory.Exists(dir)) Shell.OpenFolder(dir);
        else Shell.OpenFolder(AppPaths.DataDir);
    }

    private void UpdateWikiStatus()
    {
        AdvWikiStatusText.Text = "当前使用：" + ChineseSearch.WikiSourceText +
                                 (ChineseSearch.WikiEntryCount > 0 ? $"，已装 {ChineseSearch.WikiEntryCount} 条" : "");
    }

    private async void AdvUpdateWiki_Click(object? sender, RoutedEventArgs e)
    {
        AdvWikiStatusText.Text = "正在下载中文名库…（连接失败时可切换镜像）";
        var (ok, message) = await ChineseSearch.UpdateWikiDataAsync();
        AdvWikiStatusText.Text = $"{message}；当前使用：{ChineseSearch.WikiSourceText}";
    }

    private void AdvResetWiki_Click(object? sender, RoutedEventArgs e)
    {
        ChineseSearch.ClearWikiCache();
        AdvWikiStatusText.Text = "更新版已经删了，下次搜索会先用自带的那份。";
    }
    private void AdvClearCache_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var before = DirSize(AppPaths.CacheDir);
            if (Directory.Exists(AppPaths.CacheDir))
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(AppPaths.CacheDir))
                {
                    try
                    {
                        if (Directory.Exists(entry)) Directory.Delete(entry, true);
                        else File.Delete(entry);
                    }
                    catch { }
                }
            }
            Directory.CreateDirectory(AppPaths.SkinCacheDir);
            var after = DirSize(AppPaths.CacheDir);
            AdvCacheSizeText.Text = $"刚清了 {FormatSize(before - after)}，现在 {FormatSize(after)}";
        }
        catch (Exception ex)
        {
            AdvCacheSizeText.Text = "没清掉：" + ex.Message;
        }
    }

    private void AdvCheckUpdate_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not MainWindow main) return;
        main.CheckUpdatesNow();
        AdvUpdateHintText.Text = "正在检查，结果将显示在右上角。";
    }

    private static long DirSize(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return 0;
            long total = 0;
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(file).Length; } catch { }
            }
            return total;
        }
        catch { return 0; }
    }

    private static string FormatSize(long bytes) => bytes >= 1024L * 1024 * 1024
        ? (bytes / 1024.0 / 1024 / 1024).ToString("0.0") + " GB"
        : bytes >= 1024 * 1024
            ? (bytes / 1024.0 / 1024).ToString("0.0") + " MB"
            : bytes >= 1024 ? (bytes / 1024.0).ToString("0") + " KB" : bytes + " B";

    private void ResetRailColors_Click(object? sender, RoutedEventArgs e)
    {
        Settings.RailOpacity = 1;
        Settings.RailBackground = "#F0F3F5";
        Settings.RailTextColor = "#46545C";
        Settings.RailIconColor = "#56636B";

        RailOpacitySlider.Value = 100;
        RailOpacityText.Text = "100%";
        RailBgBox.Text = Settings.RailBackground;
        RailTextBox.Text = Settings.RailTextColor;
        RailIconBox.Text = Settings.RailIconColor;
        RailBgPicker.Color = TryColor(Settings.RailBackground, "#0E1013");
        RailTextPicker.Color = TryColor(Settings.RailTextColor, "#9AA8B0");
        RailIconPicker.Color = TryColor(Settings.RailIconColor, "#9AA8B0");
        (TopLevel.GetTopLevel(this) as MainWindow)?.ApplyRailTheme();
        Save();
    }

    private void BackgroundMode_Checked(object? sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not RadioButton { Tag: string tag }) return;
        Settings.BackgroundMode = tag;
        Save();
        (TopLevel.GetTopLevel(this) as MainWindow)?.RefreshBackdrop();
    }

    private async void ChooseBg_Click(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择背景",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("图片、动图、网页")
                {
                    Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.webp", "*.gif", "*.html", "*.htm" }
                }
            }
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrEmpty(path)) return;

        Settings.BackgroundImage = path;
        Settings.BackgroundMode = "custom";
        BgPathText.Text = System.IO.Path.GetFileName(path);
        BgCustomRadio.IsChecked = true;
        Save();
        (TopLevel.GetTopLevel(this) as MainWindow)?.RefreshBackdrop();
    }

    private void OpenBgFolder_Click(object? sender, RoutedEventArgs e)
    {
        BackgroundService.EnsureFolder();
        Shell.OpenFolder(BackgroundService.Folder);
    }

    private void ClearBg_Click(object? sender, RoutedEventArgs e)
    {
        Settings.BackgroundImage = "none";
        Settings.BackgroundMode = "default";
        BgPathText.Text = "支持图片、GIF、WebP 与 HTML。";
        BgDefaultRadio.IsChecked = true;
        Save();
        (TopLevel.GetTopLevel(this) as MainWindow)?.RefreshBackdrop();
    }

    private void BgOpacity_Changed(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_ready || BgOpacitySlider is null) return;
        var opacity = Math.Clamp(BgOpacitySlider.Value / 100.0, 0, 1);
        Settings.BackgroundImageOpacity = opacity;
        BgOpacityText.Text = ((int)Math.Round(BgOpacitySlider.Value)) + "%";
        (TopLevel.GetTopLevel(this) as MainWindow)?.SetBackdropOpacity(opacity);
        Save();
    }

    private void RandomBg_Changed(object? sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        Settings.RandomCustomBackground = RandomBgCheck.IsChecked == true;
        Save();
    }

    private void SceneAnimated_Changed(object? sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        Settings.WallpaperSceneAnimated = SceneAnimatedCheck.IsChecked == true;
        Save();
    }

    private void AnimationMode_Checked(object? sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string tag }) return;
        Settings.AnimationMode = tag;
        Save();
    }

    private void WallFps_Checked(object? sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string tag }) return;
        Settings.WallpaperFrameRate = int.Parse(tag);
        Save();
    }

    private void Source_Checked(object? sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string tag }) return;
        Settings.DownloadSource = tag;
        HttpService.Source = tag;
        Save();
    }

    private void Effects_Toggled(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Settings.EnableVisualEffects = EffectsSwitch.IsChecked == true;
        Save();
    }

    private void InstallerTab_Toggled(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Settings.ShowInstallerTab = InstallerTabSwitch.IsChecked == true;
        Save();
        LauncherApp.I.RaiseSettingsChanged();
    }
    private void Performance_Toggled(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Settings.PerformanceMode = PerformanceSwitch.IsChecked == true;
        Save();
    }

    private void Isolation_Toggled(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Settings.VersionIsolation = IsolationSwitch.IsChecked == true;
        Save();
    }

    private void Memory_Changed(object? sender, RangeBaseValueChangedEventArgs e)
    {
        var value = (int)Math.Round(e.NewValue);
        MemoryText.Text = $"{value} MB";
        if (!_ready || _loading) return;
        Settings.MemoryMb = value;
        Save();
    }

    private void Accent_Click(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border { Tag: string hex }) return;
        ApplyAccent(hex);
    }

    /// <summary>色块用键盘也能应用：Tab 到色块后按回车或空格。</summary>
    private void Accent_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Space)) return;
        if (sender is not Border { Tag: string hex }) return;
        ApplyAccent(hex);
        e.Handled = true;
    }

    private void ApplyAccent(string hex)
    {
        Settings.Accent = hex;
        AccentService.Apply(hex);
        // 点预设色块时同步自定义颜色区，别让滑条还停在旧颜色上
        if (global::Avalonia.Media.Color.TryParse(hex, out var c))
        {
            RedSlider.Value = c.R;
            GreenSlider.Value = c.G;
            BlueSlider.Value = c.B;
            HexBox.Text = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        }
        Save();
    }

    private void OpenDataDir_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            Process.Start(new ProcessStartInfo { FileName = AppPaths.DataDir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn("打开数据目录失败：" + ex.Message);
        }
    }
}
