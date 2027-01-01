using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views.Dialogs;

public partial class SkinDialog : Window
{
    private readonly ObservableCollection<SkinEntry> _skins = new();
    private byte[]? _previewSkin;
    private byte[]? _previewCape;
    private bool _previewSlim;
    private bool _uploading;

    public SkinDialog()
    {
        InitializeComponent();
        UiMotion.AttachDialog(this);
        SkinList.ItemsSource = _skins;
        WindowDragHelper.Enable(this);
        Opened += (_, _) => ReloadSkins();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !_uploading)
            {
                e.Handled = true;
                Close(false);
            }
        };
    }

    public static async Task<bool> ShowAsync(Window? owner)
    {
        if (owner is null) return false;
        var dialog = new SkinDialog();
        return await dialog.ShowDialog<bool>(owner);
    }

    private void ReloadSkins()
    {
        _skins.Clear();
        try
        {
            var files = LauncherApp.I.Skins.ListSkins();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var skinIndex = 0;
            foreach (var path in files)
            {
                if (!File.Exists(path)) continue;
                var fileName = Path.GetFileName(path);

                // 同一张图被复制过好几份的情况很常见，按内容去重，只留一份
                string hash;
                try { hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(File.ReadAllBytes(path))); }
                catch { continue; }
                if (!seen.Add(hash)) continue;

                var slim = LauncherApp.I.Skins.GetSlim(path);
                _skins.Add(new SkinEntry(fileName, NiceName(fileName, skinIndex), path, new Bitmap(path), slim));
                skinIndex++;
            }
        }
        catch (Exception ex)
        {
            InfoText.Text = "读取皮肤失败：" + ex.Message;
        }

        var active = LauncherApp.I.Settings.SkinPath;
        var index = _skins.ToList().FindIndex(s => string.Equals(s.Path, active, StringComparison.OrdinalIgnoreCase));
        SkinList.SelectedIndex = index >= 0 ? index : (_skins.Count > 0 ? 0 : -1);
        CountText.Text = $"{_skins.Count} 张";
        PreviewHint.IsVisible = true;
        PreviewHint.Text = "拖动旋转";
        SkinSkeleton.IsVisible = false;
        if (_skins.Count == 0)
        {
            EmptyHint.IsVisible = true;
            InfoText.Text = "当前使用账号皮肤。";
            ApplyButton.IsEnabled = false;
            PreviewSkeleton.IsVisible = true;
            _ = LoadAccountPreviewAsync();
        }
        else
        {
            EmptyHint.IsVisible = false;
            PreviewSkeleton.IsVisible = false;
        }
    }

    private async Task LoadAccountPreviewAsync()
    {
        try
        {
            var skin = await LauncherApp.I.Skins.LoadSkinAsync();
            if (skin is null)
            {
                PreviewSkeleton.IsVisible = false;
                PreviewHint.IsVisible = false;
                InfoText.Text = "没有账号皮肤。";
                return;
            }
            _previewSkin = BitmapBytes(skin);
            _previewCape = BitmapBytes(await LauncherApp.I.Skins.LoadCapeAsync());
            _previewSlim = LauncherApp.I.Skins.IsSlim;
            // 期间用户可能已经导入了本地皮肤，别把账号皮肤盖回去。
            if (_skins.Count > 0) return;
            PreviewDoll.SetTextures(_previewSkin, _previewCape, _previewSlim);
            PreviewHint.IsVisible = false;
            PreviewSkeleton.IsVisible = false;
        }
        catch (Exception ex)
        {
            PreviewSkeleton.IsVisible = false;
            PreviewHint.IsVisible = false;
            InfoText.Text = "读取账号皮肤失败。";
            Log.Warn("读账号皮肤失败：" + ex.Message);
        }
    }

    private void Skin_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (SkinList.SelectedItem is not SkinEntry entry) return;
        var slim = LauncherApp.I.Skins.GetSlim(entry.Path);
        _previewSlim = slim;
        try { _previewSkin = File.ReadAllBytes(entry.Path); }
        catch { _previewSkin = null; }
        PreviewSkeleton.IsVisible = false;
        _ = LoadCapePreviewAsync(slim);
        SetModelRadios(slim);
        NameText.Text = entry.Display;
        PreviewHint.Text = "拖动旋转";
        InfoText.Text = entry.Display + "（" + entry.Name + "）";
        ApplyButton.IsEnabled = true;
    }

    private void SetModelRadios(bool slim)
    {
        ClassicRadio.IsChecked = !slim;
        SlimRadio.IsChecked = slim;
    }

    private void Model_Changed(object? sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tag }) return;
        _previewSlim = tag == "slim";
        PreviewDoll.SetTextures(_previewSkin, _previewCape, _previewSlim);
        if (_previewSkin is not null) PreviewSkeleton.IsVisible = false;

        // 和旧版一样：改模型立刻写进这张皮肤的配置，关掉对话框也会保留
        if (SkinList.SelectedItem is SkinEntry entry)
        {
            LauncherApp.I.Skins.SetSkinModel(entry.Path, _previewSlim);
            InfoText.Text = _previewSlim ? "模型：纤细 Alex" : "模型：经典 Steve";
        }
    }

    private async void Import_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择皮肤图片",
                AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("PNG") { Patterns = new[] { "*.png" } } }
            });
            var file = files.FirstOrDefault();
            if (file is null) return;

            var path = file.TryGetLocalPath();
            if (string.IsNullOrEmpty(path)) return;

            if (!SkinService.ValidateSkin(path, out var error))
            {
                InfoText.Text = "导入失败：" + error.TrimEnd('。');
                return;
            }

            var imported = LauncherApp.I.Skins.ImportSkin(path);
            if (imported is null)
            {
                InfoText.Text = "导入失败，请重试。";
                return;
            }
            ReloadSkins();
            InfoText.Text = "已导入：" + Path.GetFileName(imported);
        }
        catch (Exception ex) { InfoText.Text = "导入失败：" + ex.Message; }
    }

    private void AccountSkin_Click(object? sender, RoutedEventArgs e)
    {
        LauncherApp.I.Skins.UseAccountSkin();
        LauncherApp.I.Save();
        Close(true);
    }

    private async void Apply_Click(object? sender, RoutedEventArgs e)
    {
        if (_uploading) return;
        if (SkinList.SelectedItem is not SkinEntry entry)
        {
            InfoText.Text = "请先选择皮肤。";
            return;
        }

        var app = LauncherApp.I;
        var slim = SlimRadio.IsChecked == true;
        _uploading = true;
        ApplyButton.IsEnabled = false;

        try
        {
            // 正版账号必须把皮肤传到 Microsoft，否则游戏里还是旧皮肤
            if (app.Settings.Account.IsMicrosoft)
            {
                InfoText.Text = "正在上传皮肤…";
                if (!await app.EnsureAccountReadyAsync())
                {
                    InfoText.Text = "登录已过期，请重新登录后再上传。";
                    return;
                }
                try
                {
                    await app.Auth.UploadSkinAsync(entry.Path, slim, CancellationToken.None);
                    InfoText.Text = "已上传到 Microsoft 账号。";
                }
                catch (Exception ex)
                {
                    InfoText.Text = "上传失败：" + ex.Message;
                    return;
                }
            }

            app.Skins.UseSkin(entry.Path, slim);
            app.Save();
            Close(true);
        }
        finally
        {
            _uploading = false;
            ApplyButton.IsEnabled = SkinList.SelectedItem is SkinEntry;
        }
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);

    /// <summary>哈希/纯数字的文件名不拿来当显示名，换成「皮肤 01」这种。</summary>
    private static string NiceName(string fileName, int index)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        // 去掉 -2、-3 这种去重后缀再判断
        var bare = System.Text.RegularExpressions.Regex.Replace(stem, @"-\d+$", "");
        var hex = bare.Length >= 12 && bare.All(Uri.IsHexDigit) && bare.Any(char.IsDigit) && bare.Any(char.IsLetter);
        var digits = bare.Length >= 10 && bare.All(char.IsDigit);
        return hex || digits ? $"皮肤 {index + 1:00}" : stem;
    }

    private async void ImportFolder_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "选择皮肤文件夹",
                AllowMultiple = false
            });
            var folder = folders.FirstOrDefault();
            if (folder is null) return;
            var path = folder.TryGetLocalPath();
            if (string.IsNullOrEmpty(path)) return;

            var (copied, skipped) = LauncherApp.I.Skins.ImportSkinFolder(path);
            ReloadSkins();
            InfoText.Text = copied == 0 && skipped == 0
                ? "文件夹里没有皮肤图片。"
                : $"已导入 {copied} 张" + (skipped > 0 ? $"，跳过 {skipped} 张" : "") + "。";
        }
        catch (Exception ex) { InfoText.Text = "导入文件夹失败：" + ex.Message; }
    }

    private async Task LoadCapePreviewAsync(bool slim)
    {
        try { _previewCape = BitmapBytes(await LauncherApp.I.Skins.LoadCapeAsync()); }
        catch { _previewCape = null; }
        PreviewDoll.SetTextures(_previewSkin, _previewCape, slim);
    }

    private static byte[]? BitmapBytes(Bitmap bitmap)
    {
        try
        {
            using var ms = new MemoryStream();
            bitmap.Save(ms);
            return ms.ToArray();
        }
        catch { return null; }
    }

    private sealed record SkinEntry(string Name, string Display, string Path, Bitmap Bitmap, bool Slim);
}
