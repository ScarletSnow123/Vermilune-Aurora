using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views;

public partial class SyncPage : UserControl
{
    private string? _backupDir;
    private bool _running;
    private bool _hasRun;

    public SyncPage()
    {
        InitializeComponent();
        Loaded += (_, _) => Load();
    }

    private void Load()
    {
        var versions = LauncherApp.I.Initialized ? LauncherApp.I.Versions.Versions.ToList() : new();
        SourceBox.ItemsSource = versions.Select(v => v.DisplayName).ToList();
        if (versions.Count > 0)
        {
            var index = versions.FindIndex(v => v.Id == LauncherApp.I.Settings.SyncSourceVersionId);
            SourceBox.SelectedIndex = index >= 0 ? index : 0;
        }
        if (!_running && !_hasRun)
            StatusText.Text = versions.Count < 2 ? "就一个实例，同步给谁去？" : $"手头有 {versions.Count} 个实例。";
    }

    private async void Run_Click(object? sender, RoutedEventArgs e)
    {
        if (_running) return;

        var app = LauncherApp.I;
        if (!app.Initialized || SourceBox.SelectedIndex < 0)
        {
            StatusText.Text = "一个实例都没有，先装一个";
            return;
        }

        var versions = app.Versions.Versions.ToList();
        var source = versions[SourceBox.SelectedIndex];
        var targets = versions.Where(v => v.Id != source.Id).ToList();
        if (targets.Count == 0)
        {
            StatusText.Text = "得有个目标实例才行";
            return;
        }

        var scope = GameSettingsScope.None;
        if (KeybindsCheck.IsChecked == true) scope |= GameSettingsScope.Keybinds;
        if (GameCheck.IsChecked == true) scope |= GameSettingsScope.Game;
        if (LanguageCheck.IsChecked == true) scope |= GameSettingsScope.Language;
        if (ResourcePacksCheck.IsChecked == true) scope |= GameSettingsScope.ResourcePacks;

        var selection = new DataSyncSelection(scope, XaeroCheck.IsChecked == true,
            JourneyMapCheck.IsChecked == true, ShaderCheck.IsChecked == true, Array.Empty<string>());

        if (scope == GameSettingsScope.None && !selection.Xaero && !selection.JourneyMap && !selection.Shaderpacks)
        {
            StatusText.Text = "啥都没勾，搬空气啊？";
            return;
        }

        _running = true;
        _hasRun = true;
        RunButton.IsEnabled = false;
        RunProgress.IsVisible = true;
        ErrorText.IsVisible = false;
        BackupText.IsVisible = false;
        OpenBackupButton.IsVisible = false;
        _backupDir = null;

        var stage = "备份";
        try
        {
            // 先整份备份目标实例，搬砸了还能回去
            _backupDir = Path.Combine(InstanceBackupService.BackupRoot, "sync",
                DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Directory.CreateDirectory(_backupDir);
            var backupProgressOpen = true;
            var backedFiles = 0;
            foreach (var target in targets)
            {
                var label = target.DisplayName;
                var archive = Path.Combine(_backupDir, AppPaths.SafeKey(target.Id) + ".zip");
                StatusText.Text = $"先把「{label}」卷一份，别问为什么…";
                var progress = new Progress<string>(text =>
                {
                    if (backupProgressOpen) StatusText.Text = $"卷「{label}」…{text}";
                });
                var (path, files) = await InstanceBackupService.CreateAsync(target, archive, progress);
                backedFiles += files;
                Log.Info($"同步前备份「{label}」：{path}（{files} 个文件）");
            }
            backupProgressOpen = false;

            StatusText.Text = $"备份好了（{backedFiles} 个文件），搬着呢…";
            BackupText.Text = "备份在 " + AppPaths.ToDisplayPath(_backupDir);
            BackupText.IsVisible = true;
            OpenBackupButton.IsVisible = true;

            // Apply 是同步阻塞的，扔到线程池里跑，别把界面卡死
            stage = "同步";
            var result = await Task.Run(() => GameDataSyncService.Apply(source, targets, selection));
            ShowResult(result);
        }
        catch (Exception ex) when (stage == "备份")
        {
            StatusText.Text = "备份翻车了，目标实例一个没动";
            ErrorText.Text = "· 备份失败：" + ex.Message;
            ErrorText.IsVisible = true;
            if (_backupDir is not null && Directory.Exists(_backupDir))
            {
                BackupText.Text = "半截备份在 " + AppPaths.ToDisplayPath(_backupDir);
                BackupText.IsVisible = true;
                OpenBackupButton.IsVisible = true;
            }
            Log.Error(ex, "同步前备份失败");
        }
        catch (Exception ex)
        {
            StatusText.Text = "搬砸了：" + ex.Message;
            Log.Error(ex, "同步失败");
        }
        finally
        {
            RunProgress.IsVisible = false;
            RunButton.IsEnabled = true;
            _running = false;
        }
    }

    private void ShowResult(DataSyncResult result)
    {
        var summary = $"搬完了：{result.TargetsChanged} 个实例、{result.FilesCopied} 个文件";
        if (result.Errors.Count == 0)
            summary += result.TargetsChanged == 0 ? "，源实例好像没这些数据" : "，一个没落下";
        else
            summary += $"，有 {result.Errors.Count} 个没搬过去";
        StatusText.Text = summary;

        if (result.Errors.Count == 0) return;

        var shown = result.Errors.Take(5).ToList();
        var text = string.Join("\n", shown.Select(error => "· " + error));
        if (result.Errors.Count > shown.Count)
            text += $"\n…还有 {result.Errors.Count - shown.Count} 条，日志里翻";
        ErrorText.Text = text;
        ErrorText.IsVisible = true;
        foreach (var error in result.Errors) Log.Warn("同步：" + error);
    }

    private void OpenBackup_Click(object? sender, RoutedEventArgs e)
    {
        if (_backupDir is null || !Directory.Exists(_backupDir))
        {
            StatusText.Text = "备份目录没了，可能被顺手清了";
            return;
        }
        Shell.OpenFolder(_backupDir);
    }
}
