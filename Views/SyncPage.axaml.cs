using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views;

public partial class SyncPage : UserControl
{
    private readonly ObservableCollection<string> _paths = new();
    private List<VersionInfo> _versions = new();
    private string? _backupDir;
    private bool _running;
    private bool _loading;

    public SyncPage()
    {
        InitializeComponent();
        PathList.ItemsSource = _paths;
        Loaded += (_, _) => Load();
    }

    private void Load()
    {
        _loading = true;
        var settings = LauncherApp.I.Settings;
        _versions = LauncherApp.I.Initialized ? LauncherApp.I.Versions.Versions.ToList() : new();

        AutoSyncSwitch.IsChecked = settings.AutoSyncData;
        KeybindsCheck.IsChecked = ((GameSettingsScope)settings.SyncOptionsScope).HasFlag(GameSettingsScope.Keybinds);
        GameCheck.IsChecked = ((GameSettingsScope)settings.SyncOptionsScope).HasFlag(GameSettingsScope.Game);
        LanguageCheck.IsChecked = ((GameSettingsScope)settings.SyncOptionsScope).HasFlag(GameSettingsScope.Language);
        ResourcePacksCheck.IsChecked = ((GameSettingsScope)settings.SyncOptionsScope).HasFlag(GameSettingsScope.ResourcePacks);
        XaeroCheck.IsChecked = settings.SyncXaero;
        JourneyMapCheck.IsChecked = settings.SyncJourneyMap;
        ShaderCheck.IsChecked = settings.SyncShaderpacks;

        _paths.Clear();
        foreach (var path in settings.SyncCustomPaths) _paths.Add(path);

        var names = _versions.Select(v => v.DisplayName).ToList();
        SourceBox.ItemsSource = names;
        TargetBox.ItemsSource = names;

        var sourceIndex = _versions.FindIndex(v => v.Id == settings.SyncSourceVersionId);
        SourceBox.SelectedIndex = sourceIndex >= 0 ? sourceIndex : (_versions.Count > 0 ? 0 : -1);
        TargetBox.SelectedIndex = _versions.Count > 0 ? 0 : -1;

        StatusText.Text = _versions.Count < 2
            ? "就一个实例，没东西可同步。"
            : $"源实例的数据会复制到目标实例，共 {_versions.Count} 个实例可选。";
        _loading = false;
    }

    private GameSettingsScope BuildScope()
    {
        var scope = GameSettingsScope.None;
        if (KeybindsCheck.IsChecked == true) scope |= GameSettingsScope.Keybinds;
        if (GameCheck.IsChecked == true) scope |= GameSettingsScope.Game;
        if (LanguageCheck.IsChecked == true) scope |= GameSettingsScope.Language;
        if (ResourcePacksCheck.IsChecked == true) scope |= GameSettingsScope.ResourcePacks;
        return scope;
    }

    private DataSyncSelection BuildSelection() => new(
        BuildScope(),
        XaeroCheck.IsChecked == true,
        JourneyMapCheck.IsChecked == true,
        ShaderCheck.IsChecked == true,
        _paths.ToList());

    private void SaveState()
    {
        if (_loading) return;

        var settings = LauncherApp.I.Settings;
        settings.AutoSyncData = AutoSyncSwitch.IsChecked == true;
        settings.SyncOptionsScope = (int)BuildScope();
        settings.SyncXaero = XaeroCheck.IsChecked == true;
        settings.SyncJourneyMap = JourneyMapCheck.IsChecked == true;
        settings.SyncShaderpacks = ShaderCheck.IsChecked == true;
        settings.SyncCustomPaths = _paths.ToList();
        if (SourceBox.SelectedIndex >= 0 && SourceBox.SelectedIndex < _versions.Count)
            settings.SyncSourceVersionId = _versions[SourceBox.SelectedIndex].Id;
        LauncherApp.I.Save();
    }

    private void AutoSync_Changed(object? sender, RoutedEventArgs e) => SaveState();

    private void SyncItem_Changed(object? sender, RoutedEventArgs e) => SaveState();

    private void Source_Changed(object? sender, SelectionChangedEventArgs e) => SaveState();

    private void AddPath_Click(object? sender, RoutedEventArgs e)
    {
        var text = PathBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(text)) return;
        if (_paths.Any(p => string.Equals(p, text, StringComparison.OrdinalIgnoreCase))) return;
        _paths.Add(text);
        PathBox.Text = "";
        SaveState();
    }

    private void RemovePath_Click(object? sender, RoutedEventArgs e)
    {
        if (PathList.SelectedItem is not string path) return;
        _paths.Remove(path);
        SaveState();
    }

    private void Run_Click(object? sender, RoutedEventArgs e)
    {
        if (SourceBox.SelectedIndex < 0 || TargetBox.SelectedIndex < 0) return;
        var source = _versions[SourceBox.SelectedIndex];
        var target = _versions[TargetBox.SelectedIndex];
        if (source.Id == target.Id)
        {
            StatusText.Text = "源和目标是一个实例，换一个。";
            return;
        }
        _ = RunSyncAsync(source, new[] { target });
    }

    private void RunAll_Click(object? sender, RoutedEventArgs e)
    {
        if (SourceBox.SelectedIndex < 0) return;
        var source = _versions[SourceBox.SelectedIndex];
        var targets = _versions.Where(v => v.Id != source.Id).ToList();
        if (targets.Count == 0)
        {
            StatusText.Text = "没有别的实例可同步。";
            return;
        }
        _ = RunSyncAsync(source, targets);
    }

    private async Task RunSyncAsync(VersionInfo source, IReadOnlyList<VersionInfo> targets)
    {
        if (_running) return;

        var selection = BuildSelection();
        if (selection.OptionsScope == GameSettingsScope.None && !selection.Xaero && !selection.JourneyMap && !selection.Shaderpacks &&
            selection.CustomPaths.Count == 0)
        {
            StatusText.Text = "什么都没勾，先挑点要同步的内容。";
            return;
        }

        _running = true;
        RunProgress.IsVisible = true;
        ErrorText.IsVisible = false;
        BackupText.IsVisible = false;
        OpenBackupButton.IsVisible = false;
        _backupDir = null;
        var stage = "备份";

        try
        {
            // 先备份目标实例，搬砸了还能还原
            _backupDir = Path.Combine(InstanceBackupService.BackupRoot, "sync",
                DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Directory.CreateDirectory(_backupDir);

            foreach (var target in targets)
            {
                var archive = Path.Combine(_backupDir, AppPaths.SafeKey(target.Id) + ".zip");
                StatusText.Text = $"先备份「{target.DisplayName}」…";
                var (path, files) = await InstanceBackupService.CreateAsync(target, archive, null);
                Log.Info($"同步前备份「{target.DisplayName}」：{path}（{files} 个文件）");
            }

            BackupText.Text = "备份在 " + AppPaths.ToDisplayPath(_backupDir);
            BackupText.IsVisible = true;
            OpenBackupButton.IsVisible = true;

            stage = "同步";
            StatusText.Text = $"正在从「{source.DisplayName}」同步…";
            var result = await Task.Run(() => GameDataSyncService.Apply(source, targets, selection));
            ShowResult(result);
        }
        catch (Exception ex) when (stage == "备份")
        {
            StatusText.Text = "备份失败，目标实例没有改动。";
            ErrorText.Text = "· " + ex.Message;
            ErrorText.IsVisible = true;
            Log.Error(ex, "同步前备份失败");
        }
        catch (Exception ex)
        {
            StatusText.Text = "同步失败：" + ex.Message;
            Log.Error(ex, "同步失败");
        }
        finally
        {
            RunProgress.IsVisible = false;
            _running = false;
        }
    }

    private void ShowResult(DataSyncResult result)
    {
        var summary = $"完成：{result.TargetsChanged} 个实例、{result.FilesCopied} 个文件";
        summary += result.Errors.Count == 0
            ? (result.TargetsChanged == 0 ? "，源实例没有这些数据" : "，没有遗漏")
            : $"，{result.Errors.Count} 个文件没同步成功";
        StatusText.Text = summary;

        if (result.Errors.Count == 0) return;

        var shown = result.Errors.Take(5).ToList();
        ErrorText.Text = string.Join("\n", shown.Select(error => "· " + error));
        if (result.Errors.Count > shown.Count)
            ErrorText.Text += $"\n…还有 {result.Errors.Count - shown.Count} 条，详见日志";
        ErrorText.IsVisible = true;
        foreach (var error in result.Errors) Log.Warn("同步：" + error);
    }

    private void OpenBackup_Click(object? sender, RoutedEventArgs e)
    {
        if (_backupDir is null || !Directory.Exists(_backupDir))
        {
            StatusText.Text = "备份目录不存在，可能已被删除。";
            return;
        }
        Shell.OpenFolder(_backupDir);
    }
}
