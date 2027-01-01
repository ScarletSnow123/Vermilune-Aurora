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

    public SkinDialog()
    {
        InitializeComponent();
        UiMotion.AttachDialog(this);
        SkinList.ItemsSource = _skins;
        WindowDragHelper.Enable(this);
        Opened += (_, _) => ReloadSkins();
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
            InfoText.Text = "皮肤没读出来：" + ex.Message;
        }

        var active = LauncherApp.I.Settings.SkinPath;
        var index = _skins.ToList().FindIndex(s => string.Equals(s.Path, active, StringComparison.OrdinalIgnoreCase));
        SkinList.SelectedIndex = index >= 0 ? index : (_skins.Count > 0 ? 0 : -1);
        CountText.Text = $"本地皮肤 {_skins.Count} 张";
        PreviewHint.IsVisible = true;
        if (_skins.Count == 0)
        {
            EmptyHint.IsVisible = true;
            InfoText.Text = "当前显示账号皮肤。";
            ApplyButton.IsEnabled = false;
            _ = LoadAccountPreviewAsync();
        }
        else
        {
            EmptyHint.IsVisible = false;
        }
    }

    private async Task LoadAccountPreviewAsync()
    {
        try
        {
            var skin = await LauncherApp.I.Skins.LoadSkinAsync();
            if (skin is null) return;
            _previewSkin = BitmapBytes(skin);
            _previewCape = BitmapBytes(await LauncherApp.I.Skins.LoadCapeAsync());
            _previewSlim = LauncherApp.I.Skins.IsSlim;
            PreviewDoll.SetTextures(_previewSkin, _previewCape, _previewSlim);
            PreviewHint.IsVisible = false;
        }
        catch (Exception ex) { Log.Warn("读账号皮肤失败：" + ex.Message); }
    }

    private void Skin_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (SkinList.SelectedItem is not SkinEntry entry) return;
        var slim = LauncherApp.I.Skins.GetSlim(entry.Path);
        _previewSlim = slim;
        try { _previewSkin = File.ReadAllBytes(entry.Path); }
        catch { _previewSkin = null; }
        _ = LoadCapePreviewAsync(slim);
        SetModelRadios(slim);
        NameText.Text = entry.Display;
        PreviewHint.Text = "拖动旋转。";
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

        // 和旧版一样：改模型立刻写进这张皮肤的配置，关掉对话框也会保留
        if (SkinList.SelectedItem is SkinEntry entry)
        {
            LauncherApp.I.Skins.SetSkinModel(entry.Path, _previewSlim);
            InfoText.Text = _previewSlim ? "换成 Alex 了（细手臂）" : "换成 Steve 了（粗手臂）";
        }
    }

    private async void Import_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "挑一张皮肤图",
                AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("PNG") { Patterns = new[] { "*.png" } } }
            });
            var file = files.FirstOrDefault();
            if (file is null) return;

            var path = file.TryGetLocalPath();
            if (string.IsNullOrEmpty(path)) return;

            if (!SkinService.ValidateSkin(path, out var error))
            {
                InfoText.Text = "这张没导进来：" + error.TrimEnd('。');
                return;
            }

            var imported = LauncherApp.I.Skins.ImportSkin(path);
            if (imported is null)
            {
                InfoText.Text = "没导进来，再试一次？";
                return;
            }
            ReloadSkins();
            InfoText.Text = "放进来了：" + Path.GetFileName(imported);
        }
        catch (Exception ex) { InfoText.Text = "没导进来：" + ex.Message; }
    }

    private void AccountSkin_Click(object? sender, RoutedEventArgs e)
    {
        LauncherApp.I.Skins.UseAccountSkin();
        LauncherApp.I.Save();
        Close(true);
    }

    private async void Apply_Click(object? sender, RoutedEventArgs e)
    {
        if (SkinList.SelectedItem is not SkinEntry entry)
        {
            InfoText.Text = "先挑一张皮肤。";
            return;
        }

        var app = LauncherApp.I;
        var slim = SlimRadio.IsChecked == true;
        ApplyButton.IsEnabled = false;

        // 正版账号必须把皮肤传到 Microsoft，否则游戏里还是旧皮肤
        if (app.Settings.Account.IsMicrosoft)
        {
            InfoText.Text = "正在把皮肤传到 Microsoft 账号…";
            if (!await app.EnsureAccountReadyAsync())
            {
                InfoText.Text = "登录过期了，先重新登一下账号再传皮肤。";
                ApplyButton.IsEnabled = true;
                return;
            }
            try
            {
                await app.Auth.UploadSkinAsync(entry.Path, slim, CancellationToken.None);
                InfoText.Text = "已经传到 Microsoft 账号了。";
            }
            catch (Exception ex)
            {
                InfoText.Text = "皮肤没传上去：" + ex.Message;
                ApplyButton.IsEnabled = true;
                return;
            }
        }

        app.Skins.UseSkin(entry.Path, slim);
        app.Save();
        Close(true);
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
                Title = "挑个皮肤文件夹",
                AllowMultiple = false
            });
            var folder = folders.FirstOrDefault();
            if (folder is null) return;
            var path = folder.TryGetLocalPath();
            if (string.IsNullOrEmpty(path)) return;

            var (copied, skipped) = LauncherApp.I.Skins.ImportSkinFolder(path);
            ReloadSkins();
            InfoText.Text = copied == 0 && skipped == 0
                ? "该文件夹内未找到皮肤图片。"
                : $"搬进来 {copied} 张" + (skipped > 0 ? $"，跳过 {skipped} 张" : "") + "。";
        }
        catch (Exception ex) { InfoText.Text = "文件夹没导进来：" + ex.Message; }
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
