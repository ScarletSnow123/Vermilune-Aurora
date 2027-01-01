using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views.Dialogs;

public partial class CapeDialog : Window
{
    private sealed class CapeChoice
    {
        public string? Id { get; init; }
        public string DisplayName { get; init; } = "";
        public string ImageUrl { get; init; } = "";
        public bool IsNone { get; init; }
        public bool IsActive { get; init; }
        public string StateText => IsActive ? "使用中" : "";
    }

    private readonly CancellationTokenSource _cts = new();
    private int _previewVersion;

    public CapeDialog()
    {
        InitializeComponent();
        UiMotion.AttachDialog(this);
        Opened += async (_, _) => await LoadAsync();
        Closed += (_, _) => { try { _cts.Cancel(); } catch { } };
    }

    public static async Task<bool> ShowAsync(Window? owner)
    {
        if (owner is null) return false;
        var dialog = new CapeDialog();
        return await dialog.ShowDialog<bool>(owner);
    }

    private void Header_Pressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
    }

    private async Task LoadAsync()
    {
        AccountText.Text = "账号：" + LauncherApp.I.Settings.Account.Name;
        UpdateLocalCapeText();
        Preview.SetView(-24, 6);
        try
        {
            var capes = await LauncherApp.I.Auth.GetCapesAsync(_cts.Token);
            var list = new List<CapeChoice>();
            if (!capes.Any(c => c.Active))
                list.Add(new CapeChoice { IsNone = true, DisplayName = "无披风", IsActive = true });
            else
                list.Add(new CapeChoice { IsNone = true, DisplayName = "无披风" });
            foreach (var cape in capes)
                list.Add(new CapeChoice
                {
                    Id = cape.Id,
                    DisplayName = cape.DisplayName,
                    ImageUrl = cape.Url,
                    IsActive = cape.Active
                });
            CapeList.ItemsSource = list;
            CapeList.SelectedItem = list.FirstOrDefault(c => c.IsActive) ?? list.FirstOrDefault();
            LoadingText.IsVisible = false;
            ApplyButton.IsEnabled = true;
            if (capes.Count == 0) StatusText.Text = "该账号暂无可选披风。";
            await RefreshPreviewAsync();
        }
        catch (Exception ex)
        {
            LoadingText.IsVisible = false;
            StatusText.Text = "披风没读出来：" + ex.Message;
            Log.Warn("读取披风失败：" + ex.Message);
        }
    }

    private async void Apply_Click(object? sender, RoutedEventArgs e)
    {
        if (CapeList.SelectedItem is not CapeChoice choice) return;
        if (!choice.IsNone && string.IsNullOrEmpty(choice.Id))
        {
            StatusText.Text = "网络只拿到了正在用的披风，切不了别的。";
            return;
        }

        ApplyButton.IsEnabled = false;
        StatusText.Text = choice.IsNone ? "正在摘披风…" : "正在换披风…";
        try
        {
            LauncherApp.I.Skins.ClearLocalCape();
            await LauncherApp.I.Auth.SetCapeAsync(choice.IsNone ? null : choice.Id, _cts.Token);
            LauncherApp.I.Settings.Account.CapeEnabled = !choice.IsNone;
            LauncherApp.I.Save();
            Close(true);
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
            ApplyButton.IsEnabled = true;
            Log.Warn("切换披风失败：" + ex.Message);
        }
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);

    private async void Cape_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        ApplyButton.IsEnabled = CapeList.SelectedItem is CapeChoice;
        await RefreshPreviewAsync();
    }

    private async Task RefreshPreviewAsync()
    {
        var version = ++_previewVersion;
        if (CapeList.SelectedItem is not CapeChoice choice)
        {
            Preview.SetTextures(null, null, false);
            SelectedName.Text = "未选择";
            return;
        }

        SelectedName.Text = choice.DisplayName;
        try
        {
            var skin = await LauncherApp.I.Skins.LoadSkinAsync(_cts.Token);
            var skinBytes = BitmapBytes(skin);
            byte[]? capeBytes = null;

            SkinService skins = LauncherApp.I.Skins;
            if (skins.HasLocalCape && choice.IsNone)
            {
                // 本地披风覆盖账号披风
                capeBytes = BitmapBytes(await skins.LoadCapeAsync(_cts.Token));
            }
            else if (!choice.IsNone && !string.IsNullOrEmpty(choice.ImageUrl))
            {
                var cape = await skins.LoadTextureAsync(choice.ImageUrl, _cts.Token);
                capeBytes = BitmapBytes(cape);
            }
            if (version != _previewVersion) return;
            Preview.SetTextures(skinBytes, capeBytes, LauncherApp.I.Skins.IsSlim);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn("披风预览失败：" + ex.Message);
        }
    }

    private void UpdateLocalCapeText()
    {
        var skins = LauncherApp.I.Skins;
        LocalCapeText.Text = skins.HasLocalCape
            ? Path.GetFileName(LauncherApp.I.Settings.CapePath) + "（仅影响预览，游戏内需安装披风 Mod）"
            : "未设置，使用账号披风。";
    }

    private async void ImportLocalCape_Click(object? sender, RoutedEventArgs e)
    {
        var owner = TopLevel.GetTopLevel(this);
        if (owner is null) return;
        var files = await owner.StorageProvider.OpenFilePickerAsync(new global::Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            Title = "选一张披风图",
            AllowMultiple = false,
            FileTypeFilter = new[] { new global::Avalonia.Platform.Storage.FilePickerFileType("PNG") { Patterns = new[] { "*.png" } } }
        });
        var source = files.FirstOrDefault()?.Path.LocalPath;
        if (string.IsNullOrWhiteSpace(source)) return;

        var skins = LauncherApp.I.Skins;
        var saved = skins.ImportLocalCape(source!, out var error);
        if (saved is null)
        {
            StatusText.Text = "没导进来：" + error.TrimEnd('。');
            return;
        }
        skins.UseLocalCape(saved);
        UpdateLocalCapeText();
        StatusText.Text = "本地披风设好了（只影响预览，进游戏得装披风 Mod）。";
        await RefreshPreviewAsync();
    }

    private async void ClearLocalCape_Click(object? sender, RoutedEventArgs e)
    {
        LauncherApp.I.Skins.ClearLocalCape();
        UpdateLocalCapeText();
        StatusText.Text = "本地披风清掉了。";
        await RefreshPreviewAsync();
    }
    private static byte[]? BitmapBytes(Bitmap? bitmap)
    {
        if (bitmap is null) return null;
        try
        {
            using var ms = new MemoryStream();
            bitmap.Save(ms);
            return ms.ToArray();
        }
        catch { return null; }
    }
}