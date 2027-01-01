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
    private readonly Dictionary<string, Border> _shortcutKeycaps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TextBlock> _shortcutKeyTexts = new(StringComparer.Ordinal);

    public SettingsPage()
    {
        InitializeComponent();
        // 12 行快捷键是固定数量，先建好再进 Loaded，避免首帧空白/跳动
        EnsureShortcutRows();
        Loaded += (_, _) => LoadSettings();
        AddHandler(KeyDownEvent, OnShortcutCaptureKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        // 离开设置页再回来时，清掉上一次留下的“正在检查…”，避免一直挂着
        PropertyChanged += (_, change) =>
        {
            if (_ready && change.Property == IsVisibleProperty && IsVisible)
                AdvUpdateHintText.Text = "";
        };
    }

    private AppSettings Settings => LauncherApp.I.Settings;

    private void LoadSettings()
    {
        _loading = true;
        try
        {
            var radios = this.GetLogicalDescendants().OfType<RadioButton>().ToList();

            foreach (var mode in radios.Where(r => r.Tag is "off" or "smooth" or "fancy"))
                mode.IsChecked = string.Equals((string)mode.Tag!, Settings.AnimationMode, StringComparison.OrdinalIgnoreCase);

            foreach (var wall in radios.Where(r => r.Tag is "native" or "15" or "30" or "60"))
                wall.IsChecked = Settings.WallpaperFrameRateNative
                    ? (string)wall.Tag! == "native"
                    : (string)wall.Tag! == Settings.WallpaperFrameRate.ToString();

            foreach (var source in radios.Where(r => r.Tag is "auto" or "official" or "bmclapi"))
                source.IsChecked = string.Equals((string)source.Tag!, Settings.DownloadSource, StringComparison.OrdinalIgnoreCase);

            EffectsSwitch.IsChecked = Settings.EnableVisualEffects;
            PerformanceSwitch.IsChecked = Settings.PerformanceMode;
            IsolationSwitch.IsChecked = Settings.VersionIsolation;
            InstallerTabSwitch.IsChecked = Settings.ShowInstallerTab;
            LegacyEndfieldSwitch.IsChecked = Settings.LegacyEndfieldUi;

            MemorySlider.Value = Math.Clamp(Settings.MemoryMb, (int)MemorySlider.Minimum, (int)MemorySlider.Maximum);
            MemoryText.Text = $"{Settings.MemoryMb} MB";
            DataDirText.Text = AppPaths.DataDir;
            GameDirText.Text = LauncherApp.I.MinecraftDir;

            var accent = global::Avalonia.Media.Color.TryParse(Settings.Accent, out var c) ? c : global::Avalonia.Media.Color.Parse("#8FD6B4");
            RedSlider.Value = accent.R;
            GreenSlider.Value = accent.G;
            BlueSlider.Value = accent.B;
            UpdateColorPreview();
            UpdateAccentIndicators();

            FontBox.ItemsSource = FontService.Presets.Select(p => p.Name).ToList();
            FontBox.SelectedIndex = FontService.IndexOf(Settings.UiFont);

            BgOpacitySlider.Value = Math.Clamp(Settings.BackgroundImageOpacity * 100, 0, 100);
            BgOpacityText.Text = ((int)Math.Round(Settings.BackgroundImageOpacity * 100)) + "%";
            BgFilterSlider.Value = Math.Clamp(Settings.BackgroundFilterOpacity, 0, 100);
            BgFilterText.Text = ((int)Math.Round(Settings.BackgroundFilterOpacity)) + "%";
            BgRightFilterSlider.Value = Math.Clamp(Settings.BackgroundFilterRightOpacity, 0, 100);
            BgRightFilterText.Text = ((int)Math.Round(Settings.BackgroundFilterRightOpacity)) + "%";
            RandomBgCheck.IsChecked = Settings.RandomCustomBackground;
            SceneAnimatedCheck.IsChecked = Settings.WallpaperSceneAnimated;
            BgPathText.Text = string.IsNullOrWhiteSpace(Settings.BackgroundImage) || Settings.BackgroundImage == "none"
                ? "未选择"
                : System.IO.Path.GetFileName(Settings.BackgroundImage);

            AdvDataDirText.Text = AppPaths.DataDir;
            AdvCacheSizeText.Text = "当前 " + FormatSize(DirSize(AppPaths.CacheDir));
            AdvUpdateHintText.Text = "";
            UpdateWikiStatus();

            RailOpacitySlider.Value = Math.Clamp(Settings.RailOpacity * 100, 20, 100);
            RailOpacityText.Text = ((int)Math.Round(Settings.RailOpacity * 100)) + "%";
            RailBgBox.Text = Settings.RailBackground;
            RailTextBox.Text = Settings.RailTextColor;
            RailIconBox.Text = Settings.RailIconColor;
            RailBgPicker.Color = TryColor(Settings.RailBackground, "#F0F3F5");
            RailTextPicker.Color = TryColor(Settings.RailTextColor, "#46545C");
            RailIconPicker.Color = TryColor(Settings.RailIconColor, "#56636B");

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
            ShortcutStatusText.Text = "";
            RefreshShortcutButtons();
        }
        finally
        {
            _loading = false;
            _ready = true;
            UpdateMaskRowsVisibility();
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
        _shortcutKeycaps.Clear();
        _shortcutKeyTexts.Clear();
        foreach (var action in Shortcuts.All)
        {
            var row = new Button { Tag = action.Id };
            row.Classes.Add("v2RowButton");
            row.Classes.Add("shortcutRow");

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            grid.ColumnSpacing = 16;

            var title = new TextBlock
            {
                Text = action.Label,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            title.Classes.Add("v2SettingName");

            var keycap = new Border { VerticalAlignment = VerticalAlignment.Center };
            keycap.Classes.Add("keycap");
            var keyText = new TextBlock
            {
                Text = "…",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            keyText.Classes.Add("keyText");
            keycap.Child = keyText;

            grid.Children.Add(title);
            Grid.SetColumn(keycap, 1);
            grid.Children.Add(keycap);

            row.Content = grid;
            row.Click += ShortcutKey_Click;
            ShortcutRows.Children.Add(row);

            _shortcutButtons[action.Id] = row;
            _shortcutKeycaps[action.Id] = keycap;
            _shortcutKeyTexts[action.Id] = keyText;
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
            if (_shortcutKeyTexts.TryGetValue(action.Id, out var keyText))
                keyText.Text = capturing
                    ? (_shortcutError.Length > 0 ? "无效" : "按键…")
                    : Shortcuts.Display(Shortcuts.Get(Settings, action.Id));
            if (_shortcutKeycaps.TryGetValue(action.Id, out var keycap))
                SetClass(keycap, "capturing", capturing);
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
            ? "未修改"
            : $"给「{Shortcuts.LabelFor(id)}」按新键";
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
            ShortcutStatusText.Text = "未修改";
            return;
        }
        if (e.Key is Key.Back or Key.Delete)
        {
            Settings.ShortcutKeys[id] = "";
            LauncherApp.I.Save();
            _capturingShortcut = null;
            _shortcutError = "";
            RefreshShortcutButtons();
            ShortcutStatusText.Text = $"已清除「{Shortcuts.LabelFor(id)}」";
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
            _shortcutError = $"{Shortcuts.Display(token)} 已用于「{conflict.Label}」";
            RefreshShortcutButtons();
            ShortcutStatusText.Text = _shortcutError;
            return;
        }

        Settings.ShortcutKeys[id] = token;
        LauncherApp.I.Save();
        _capturingShortcut = null;
        _shortcutError = "";
        RefreshShortcutButtons();
        ShortcutStatusText.Text = $"「{Shortcuts.LabelFor(id)}」已设为 {Shortcuts.Display(token)}";
    }

    private void ResetShortcuts_Click(object? sender, RoutedEventArgs e)
    {
        Shortcuts.ResetDefaults(Settings);
        LauncherApp.I.Save();
        _capturingShortcut = null;
        _shortcutError = "";
        RefreshShortcutButtons();
        ShortcutStatusText.Text = "已恢复默认";
    }

    // ---------- 强调色、全局模式、自定义主题 ----------

    /// <summary>同步当前强调色读数，并给对应的预设色块加选中描边。</summary>
    private void UpdateAccentIndicators()
    {
        var current = Settings.Accent ?? "";
        AccentHexText.Text = string.IsNullOrWhiteSpace(current) ? "未设置" : current.ToUpperInvariant();
        foreach (var swatch in this.GetLogicalDescendants().OfType<Border>())
        {
            if (!swatch.Classes.Contains("v2Swatch")) continue;
            var selected = swatch.Tag is string hex && string.Equals(hex, current, StringComparison.OrdinalIgnoreCase);
            SetClass(swatch, "selected", selected);
        }
    }

    private static void SetClass(StyledElement element, string name, bool on)
    {
        if (on)
        {
            if (!element.Classes.Contains(name)) element.Classes.Add(name);
        }
        else
        {
            element.Classes.Remove(name);
        }
    }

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
            case "CustomTopBarBg": s.CustomTopBarBg = hex; break;
            case "RailBackground": s.RailBackground = hex; break;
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
        TCWindowBg.Color = TryColor(s.CustomWindowBg, "#F5F5F3");
        TCSurface.Color = TryColor(s.CustomSurface, "#FBFBF8");
        TCSurface2.Color = TryColor(s.CustomSurface2, "#ECEBE5");
        TCSurface3.Color = TryColor(s.CustomSurface3, "#E2E1DA");
        TCStroke.Color = TryColor(s.CustomStroke, "#26000000");
        TCStrokeStrong.Color = TryColor(s.CustomStrokeStrong, "#4D171819");
        TCBarBg.Color = TryColor(s.CustomBarBg, "#ECEBE5");
        TCTopBar.Color = TryColor(s.CustomTopBarBg, "#ECEBE5");
        TCRailBg.Color = TryColor(s.RailBackground, "#ECEBE5");
        TCTitle.Color = TryColor(s.CustomTitleText, "#171819");
        TCSub.Color = TryColor(s.CustomSubText, "#4E5254");
        TCBody.Color = TryColor(s.CustomBodyText, "#171819");
        TCMuted.Color = TryColor(s.CustomMutedText, "#7B7E7E");
        TCLogBg.Color = TryColor(s.CustomLogBg, "#ECEBE5");
        TCLogText.Color = TryColor(s.CustomLogText, "#242627");
        TCSplashBg.Color = TryColor(s.CustomSplashBg, "#F5F5F3");
        TCSplashTitle.Color = TryColor(s.CustomSplashTitle, "#171819");
        TCSplashText.Color = TryColor(s.CustomSplashText, "#666A6C");
    }

    // ---------- 主页头像框样式 ----------

    private void SyncAvatarRadios()
    {
        var shape = Settings.HomeAvatarShape;
        foreach (var radio in this.GetLogicalDescendants().OfType<RadioButton>())
        {
            if (radio.GroupName == "AvatarShape" && radio.Tag is string tag)
                radio.IsChecked = string.Equals(tag, shape, StringComparison.OrdinalIgnoreCase);
        }

        AvatarRadiusRow.IsVisible = shape == "rounded";
        AvatarCustomRow.IsVisible = shape == "custom";
        AvatarCustomHint.Text = AvatarImageService.Exists()
            ? "已使用自定义图片"
            : "未选择图片";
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
        }
        catch (Exception ex)
        {
            AvatarCustomHint.Text = "头像保存失败：" + ex.Message;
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
        // “圆角”和“自定义”两种样式都吃这个半径，不能只在 custom 时刷新
        (TopLevel.GetTopLevel(this) as MainWindow)?.RefreshAvatarShape();
        Save();
    }
    private void ApplyGlobalTheme()
    {
        ThemeService.Apply();
        (TopLevel.GetTopLevel(this) as MainWindow)?.ApplyRailTheme();
        UpdateMaskRowsVisibility();
    }

    /// <summary>遮罩自定义只在深色模式（或旧版终末地模式）显示；浅色模式隐藏。</summary>
    private void UpdateMaskRowsVisibility()
    {
        var legacy = false;
        try { legacy = Settings.LegacyEndfieldUi; } catch { }
        // 所有模式都开放遮罩位置自定义（浅色模式使用纸色渐变）
        _ = legacy;
        if (BgLeftMaskRow is not null) BgLeftMaskRow.IsVisible = true;
        if (BgRightMaskRow is not null) BgRightMaskRow.IsVisible = true;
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
        if (tag == "RailBackground")
        {
            _loading = true;
            try
            {
                RailBgBox.Text = Settings.RailBackground;
                RailBgPicker.Color = TryColor(Settings.RailBackground, "#ECEBE5");
            }
            finally { _loading = false; }
        }
        ApplyGlobalTheme();
        Save();
    }

    private void ResetCustomTheme_Click(object? sender, RoutedEventArgs e)
    {
        // 程序化设置 picker/slider 时会触发 Changed 事件；同步期间先静音，避免把刚重置的透明描边/边栏颜色再写回旧值
        _loading = true;
        try
        {
            ThemeService.ResetCustomToLight();
            SyncCustomPickers();
            RailOpacitySlider.Value = 100;
            RailOpacityText.Text = "100%";
            RailBgBox.Text = Settings.RailBackground;
            RailTextBox.Text = Settings.RailTextColor;
            RailIconBox.Text = Settings.RailIconColor;
            RailBgPicker.Color = TryColor(Settings.RailBackground, "#171819");
            RailTextPicker.Color = TryColor(Settings.RailTextColor, "#F5F5F3");
            RailIconPicker.Color = TryColor(Settings.RailIconColor, "#F5F5F3");
            ApplyGlobalTheme();
            Save();
        }
        finally
        {
            _loading = false;
        }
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

        ApplyAccent(hex);
        UpdateColorPreview();
        LauncherApp.I.Notify("强调色", $"已应用 {hex}");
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
        _loading = true;
        try { TCRailBg.Color = TryColor(Settings.RailBackground, "#ECEBE5"); }
        finally { _loading = false; }
        (TopLevel.GetTopLevel(this) as MainWindow)?.ApplyRailTheme();
        Save();
    }

    private static string Hex(global::Avalonia.Media.Color c) =>
        c.A == 255 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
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
        Settings.RailBackground = NormalizeHex(RailBgBox.Text, Settings.RailBackground, "#F0F3F5");
        Settings.RailTextColor = NormalizeHex(RailTextBox.Text, Settings.RailTextColor, "#46545C");
        Settings.RailIconColor = NormalizeHex(RailIconBox.Text, Settings.RailIconColor, "#56636B");
        RailBgBox.Text = Settings.RailBackground;
        RailTextBox.Text = Settings.RailTextColor;
        RailIconBox.Text = Settings.RailIconColor;
        RailBgPicker.Color = TryColor(Settings.RailBackground, "#F0F3F5");
        RailTextPicker.Color = TryColor(Settings.RailTextColor, "#46545C");
        RailIconPicker.Color = TryColor(Settings.RailIconColor, "#56636B");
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
            LauncherApp.I.Notify("游戏目录", "已改到 " + LauncherApp.I.MinecraftDir);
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
        if (sender is Button updateButton) updateButton.IsEnabled = false;
        try
        {
            AdvWikiStatusText.Text = "正在更新中文名库…";
            var (_, message) = await ChineseSearch.UpdateWikiDataAsync();
            AdvWikiStatusText.Text = $"{message}，当前使用：{ChineseSearch.WikiSourceText}";
        }
        catch (Exception ex)
        {
            AdvWikiStatusText.Text = "更新失败：" + ex.Message;
        }
        finally
        {
            if (sender is Button b) b.IsEnabled = true;
        }
    }

    private void AdvResetWiki_Click(object? sender, RoutedEventArgs e)
    {
        ChineseSearch.ClearWikiCache();
        AdvWikiStatusText.Text = "已恢复内置中文名库";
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
            AdvCacheSizeText.Text = $"已清理 {FormatSize(before - after)}，当前 {FormatSize(after)}";
        }
        catch (Exception ex)
        {
            AdvCacheSizeText.Text = "清理失败：" + ex.Message;
        }
    }

    private void AdvCheckUpdate_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not MainWindow main) return;
        main.CheckUpdatesNow();
        // 主窗口没给完成信号，这里只报“在检查”，不承诺提示出现的位置
        AdvUpdateHintText.Text = "正在检查…";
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
        RailBgPicker.Color = TryColor(Settings.RailBackground, "#F0F3F5");
        RailTextPicker.Color = TryColor(Settings.RailTextColor, "#46545C");
        RailIconPicker.Color = TryColor(Settings.RailIconColor, "#56636B");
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
        BgPathText.Text = "未选择";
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

    private void BgFilter_Changed(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_ready || BgFilterSlider is null) return;
        var value = Math.Clamp(BgFilterSlider.Value, 0, 100);
        Settings.BackgroundFilterOpacity = value;
        BgFilterText.Text = ((int)Math.Round(value)) + "%";
        (TopLevel.GetTopLevel(this) as MainWindow)?.SetBackdropFilter(value);
        Save();
    }

    private void BgRightFilter_Changed(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_ready || BgRightFilterSlider is null) return;
        var value = Math.Clamp(BgRightFilterSlider.Value, 0, 100);
        Settings.BackgroundFilterRightOpacity = value;
        BgRightFilterText.Text = ((int)Math.Round(value)) + "%";
        (TopLevel.GetTopLevel(this) as MainWindow)?.SetBackdropRightFilter(value);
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
        if (tag == "native")
        {
            Settings.WallpaperFrameRateNative = true;
        }
        else if (int.TryParse(tag, out var fps))
        {
            Settings.WallpaperFrameRateNative = false;
            Settings.WallpaperFrameRate = fps;
        }
        (TopLevel.GetTopLevel(this) as MainWindow)?.ApplyWallpaperFrameRate();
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

    private void LegacyEndfield_Toggled(object? sender, RoutedEventArgs e)
    {
        if (_loading || !_ready || LegacyEndfieldSwitch is null) return;
        Settings.LegacyEndfieldUi = LegacyEndfieldSwitch.IsChecked == true;
        AccentService.Apply(Settings.Accent);
        ThemeService.Apply();
        (TopLevel.GetTopLevel(this) as MainWindow)?.ApplyLegacyStyle();
        UpdateAccentIndicators();
        UpdateMaskRowsVisibility();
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
        UpdateAccentIndicators();
        Save();
    }

    // ---------- 整行点击开关 ----------

    /// <summary>点击事件来自行内控件（开关、按钮、滑条等）时，交给控件自己处理，避免双触发。</summary>
    private static bool FromInnerControl(object? source)
    {
        if (source is not Visual visual) return false;
        for (Visual? v = visual; v is not null; v = v.GetVisualParent())
        {
            if (v is ToggleSwitch or CheckBox or Button or RadioButton or Slider or ComboBox or TextBox)
                return true;
        }
        return false;
    }

    /// <summary>整行可点的开关行：点标题/空白处也能切换；键盘仍走行内原生开关。</summary>
    private void ToggleRow_Pressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (FromInnerControl(e.Source)) return;
        if (sender is not Border { Tag: string name }) return;
        switch (name)
        {
            case "effects":
                EffectsSwitch.IsChecked = !(EffectsSwitch.IsChecked == true);
                break;
            case "performance":
                PerformanceSwitch.IsChecked = !(PerformanceSwitch.IsChecked == true);
                break;
            case "isolation":
                IsolationSwitch.IsChecked = !(IsolationSwitch.IsChecked == true);
                break;
            case "installer":
                InstallerTabSwitch.IsChecked = !(InstallerTabSwitch.IsChecked == true);
                break;
            case "scene":
                SceneAnimatedCheck.IsChecked = !(SceneAnimatedCheck.IsChecked == true);
                break;
            case "legacy":
                LegacyEndfieldSwitch.IsChecked = !(LegacyEndfieldSwitch.IsChecked == true);
                break;
        }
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
