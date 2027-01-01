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
    }

    private readonly CancellationTokenSource _cts = new();
    private int _previewVersion;
    private bool _applying;

    public CapeDialog()
    {
        InitializeComponent();
        UiMotion.AttachDialog(this);
        WindowDragHelper.Enable(this);
        Opened += async (_, _) => await LoadAsync();
        Closed += (_, _) => { try { _cts.Cancel(); } catch { } };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !_applying)
            {
                e.Handled = true;
                Close(false);
            }
        };
    }

    public static async Task<bool> ShowAsync(Window? owner)
    {
        if (owner is null) return false;
        var dialog = new CapeDialog();
        return await dialog.ShowDialog<bool>(owner);
    }

    private async Task LoadAsync()
    {
        var account = LauncherApp.I.Settings.Account;
        AccountText.Text = "账号 " + (string.IsNullOrWhiteSpace(account.Name) ? "Player" : account.Name);
        UpdateLocalCapeText();
        Preview.SetView(-24, 6);
        PreviewSkeleton.IsVisible = true;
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
            CapeSkeleton.IsVisible = false;
            ApplyButton.IsEnabled = true;
            if (capes.Count == 0) StatusText.Text = "该账号暂无可选披风。";
            await RefreshPreviewAsync();
        }
        catch (Exception ex)
        {
            CapeSkeleton.IsVisible = false;
            PreviewSkeleton.IsVisible = false;
            StatusText.Text = "读取披风失败：" + ex.Message;
            Log.Warn("读取披风失败：" + ex.Message);
        }
    }

    private async void Apply_Click(object? sender, RoutedEventArgs e)
    {
        if (_applying) return;
        if (CapeList.SelectedItem is not CapeChoice choice) return;
        if (!choice.IsNone && string.IsNullOrEmpty(choice.Id))
        {
            StatusText.Text = "只获取到当前披风，无法切换。";
            return;
        }

        _applying = true;
        ApplyButton.IsEnabled = false;
        StatusText.Text = choice.IsNone ? "正在移除披风…" : "正在切换披风…";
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
            _applying = false;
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
            PreviewSkeleton.IsVisible = false;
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
            PreviewSkeleton.IsVisible = false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (version == _previewVersion) PreviewSkeleton.IsVisible = false;
            Log.Warn("披风预览失败：" + ex.Message);
        }
    }

    private void UpdateLocalCapeText()
    {
        var skins = LauncherApp.I.Skins;
        LocalCapeText.Text = skins.HasLocalCape
            ? Path.GetFileName(LauncherApp.I.Settings.CapePath)
            : "未设置，使用账号披风。";
    }

    private async void ImportLocalCape_Click(object? sender, RoutedEventArgs e)
    {
        var owner = TopLevel.GetTopLevel(this);
        if (owner is null) return;
        var files = await owner.StorageProvider.OpenFilePickerAsync(new global::Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            Title = "选择披风图片",
            AllowMultiple = false,
            FileTypeFilter = new[] { new global::Avalonia.Platform.Storage.FilePickerFileType("PNG") { Patterns = new[] { "*.png" } } }
        });
        var source = files.FirstOrDefault()?.Path.LocalPath;
        if (string.IsNullOrWhiteSpace(source)) return;

        var skins = LauncherApp.I.Skins;
        var saved = skins.ImportLocalCape(source!, out var error);
        if (saved is null)
        {
            StatusText.Text = "导入失败：" + error.TrimEnd('。');
            return;
        }
        skins.UseLocalCape(saved);
        UpdateLocalCapeText();
        StatusText.Text = "本地披风已设置，仅影响预览。";
        await RefreshPreviewAsync();
    }

    private async void ClearLocalCape_Click(object? sender, RoutedEventArgs e)
    {
        LauncherApp.I.Skins.ClearLocalCape();
        UpdateLocalCapeText();
        StatusText.Text = "已清除本地披风。";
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
