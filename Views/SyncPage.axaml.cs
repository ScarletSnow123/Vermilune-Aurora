using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views;

public partial class SyncPage : UserControl
{
    /// <summary>核心文件夹：这些不参与普通同步，避免把版本本体/依赖/资源库搬来搬去。</summary>
    private static readonly string[] CoreFolders =
    {
        "versions", "libraries", "assets", "logs", "crash-reports", "downloads",
        "PCL", "backup", "backups", ".vermilune", "natives", "runtime", "temp"
    };

    private static readonly Dictionary<string, string> ChineseNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["config"] = "设置",
        ["saves"] = "存档",
        ["resourcepacks"] = "资源包文件夹",
        ["shaderpacks"] = "光影包",
        ["mods"] = "模组",
        ["screenshots"] = "截图",
        ["XaeroWaypoints"] = "Xaero 路点",
        ["XaeroWorldMap"] = "Xaero 世界地图",
        ["xaero"] = "Xaero 设置",
        ["journeymap"] = "JourneyMap 缓存",
        ["schematics"] = "投影和结构文件",
        ["replay_recordings"] = "回放录像",
        ["packs"] = "数据包",
        ["datapacks"] = "数据包",
        ["local"] = "本地设置",
        ["crash-reports"] = "崩溃报告",
        ["texturepacks"] = "材质包",
        ["modpacks"] = "整合包缓存",
        ["map"] = "地图数据"
    };

    private readonly ObservableCollection<string> _paths = new();
    private readonly ObservableCollection<SyncOption> _detected = new();
    private List<VersionInfo> _versions = new();
    private string? _backupDir;
    private bool _running;
    private bool _loading;
    private int _detectGen;

    public SyncPage()
    {
        InitializeComponent();
        PathList.ItemsSource = _paths;
        DetectedList.ItemsSource = _detected;
        Loaded += (_, _) => Load();
        SizeChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (LeftScroll is not null) LeftScroll.Offset = new Vector(0, 0);
            if (DetectedScroll is not null) DetectedScroll.Offset = new Vector(0, 0);
        }, DispatcherPriority.Background);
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

        _paths.Clear();
        foreach (var path in settings.SyncCustomPaths) _paths.Add(path);

        var names = _versions.Select(v => v.DisplayName).ToList();
        SourceBox.ItemsSource = names;
        TargetBox.ItemsSource = names;

        var sourceIndex = _versions.FindIndex(v => v.Id == settings.SyncSourceVersionId);
        SourceBox.SelectedIndex = sourceIndex >= 0 ? sourceIndex : (_versions.Count > 0 ? 0 : -1);
        TargetBox.SelectedIndex = _versions.Count > 0 ? 0 : -1;

        _ = DetectFoldersAsync();
        StatusText.Text = _versions.Count < 2
            ? "就一个实例，没东西可同步。"
            : $"将复制到目标实例，可选 {_versions.Count} 个实例。";
        _loading = false;
    }

    private VersionInfo? CurrentSource =>
        SourceBox.SelectedIndex >= 0 && SourceBox.SelectedIndex < _versions.Count
            ? _versions[SourceBox.SelectedIndex]
            : null;

    /// <summary>扫一遍源实例的根目录，找出除核心文件夹以外还能搬的东西；目录大小放后台算，别把页面卡住。</summary>
    private async Task DetectFoldersAsync()
    {
        var gen = ++_detectGen;
        _detected.Clear();
        var source = CurrentSource;
        if (source is null)
        {
            DetectedEmpty.IsVisible = true;
            return;
        }

        string dir;
        try { dir = GameDataSyncService.GameDir(source); }
        catch { DetectedEmpty.IsVisible = true; return; }
        if (!Directory.Exists(dir))
        {
            DetectedEmpty.IsVisible = true;
            return;
        }

        var saved = new HashSet<string>(LauncherApp.I.Settings.SyncDetectedPaths, StringComparer.OrdinalIgnoreCase);
        var firstRun = LauncherApp.I.Settings.SyncDetectedPaths.Count == 0;
        var pending = new List<(string Name, string FullPath, SyncOption Option)>();

        // 只收文件夹：版本 jar/json、natives、下载缓存这些文件不参与同步
        foreach (var entry in Directory.EnumerateDirectories(dir)
                     .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(entry);
            if (string.IsNullOrWhiteSpace(name)) continue;
            if (CoreFolders.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            if (name.StartsWith(".vermilune", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.EndsWith("natives", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.Contains(".jar", StringComparison.OrdinalIgnoreCase)) continue;

            var display = ChineseNames.TryGetValue(name, out var cn) ? cn : name;
            var option = new SyncOption
            {
                Path = name,
                Display = display,
                IsChecked = saved.Contains(name) || firstRun,
                SizeText = "统计中…",
                Owner = this
            };
            pending.Add((name, entry, option));
            _detected.Add(option);
        }

        DetectedEmpty.IsVisible = _detected.Count == 0;
        if (pending.Count == 0) return;

        // 递归统计大小可能要几百毫秒，全放到后台；算完再替换占位行
        var sizes = await Task.Run(() => pending.Select(p => FormatSize(DirSize(p.FullPath))).ToArray());
        if (gen != _detectGen) return;

        _detected.Clear();
        for (var i = 0; i < pending.Count; i++)
        {
            var old = pending[i].Option;
            _detected.Add(new SyncOption
            {
                Path = old.Path,
                Display = old.Display,
                IsChecked = old.IsChecked,
                SizeText = sizes[i],
                Owner = this
            });
        }
        DetectedEmpty.IsVisible = _detected.Count == 0;
    }

    private void Detect_Click(object? sender, RoutedEventArgs e)
    {
        _ = DetectFoldersAsync();
        SaveState();
    }

    internal void OnOptionChanged() => SaveState();

    private GameSettingsScope BuildScope()
    {
        var scope = GameSettingsScope.None;
        if (KeybindsCheck.IsChecked == true) scope |= GameSettingsScope.Keybinds;
        if (GameCheck.IsChecked == true) scope |= GameSettingsScope.Game;
        if (LanguageCheck.IsChecked == true) scope |= GameSettingsScope.Language;
        if (ResourcePacksCheck.IsChecked == true) scope |= GameSettingsScope.ResourcePacks;
        return scope;
    }

    private DataSyncSelection BuildSelection()
    {
        var custom = _detected.Where(o => o.IsChecked).Select(o => o.Path)
            .Concat(_paths)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new DataSyncSelection(BuildScope(), false, false, false, custom);
    }

    private void SaveState()
    {
        if (_loading) return;

        var settings = LauncherApp.I.Settings;
        settings.AutoSyncData = AutoSyncSwitch.IsChecked == true;
        settings.SyncOptionsScope = (int)BuildScope();
        settings.SyncCustomPaths = _paths.ToList();
        settings.SyncDetectedPaths = _detected.Where(o => o.IsChecked).Select(o => o.Path).ToList();
        var source = CurrentSource;
        if (source is not null) settings.SyncSourceVersionId = source.Id;
        LauncherApp.I.Save();
    }

    private void AutoSync_Changed(object? sender, RoutedEventArgs e) => SaveState();

    private void SyncItem_Changed(object? sender, RoutedEventArgs e) => SaveState();

    private void Source_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _ = DetectFoldersAsync();
        SaveState();
    }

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
        var source = CurrentSource;
        if (source is null || TargetBox.SelectedIndex < 0) return;
        var target = _versions[TargetBox.SelectedIndex];
        if (source.Id == target.Id)
        {
            StatusText.Text = "源和目标挑成同一个了，换一个。";
            return;
        }
        _ = RunSyncAsync(source, new[] { target });
    }

    private void RunAll_Click(object? sender, RoutedEventArgs e)
    {
        var source = CurrentSource;
        if (source is null) return;
        var targets = _versions.Where(v => v.Id != source.Id).ToList();
        if (targets.Count == 0)
        {
            StatusText.Text = "没有别的实例可以同步。";
            return;
        }
        _ = RunSyncAsync(source, targets);
    }

    private async Task RunSyncAsync(VersionInfo source, IReadOnlyList<VersionInfo> targets)
    {
        if (_running) return;

        var selection = BuildSelection();
        if (selection.OptionsScope == GameSettingsScope.None && selection.CustomPaths.Count == 0)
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
            StatusText.Text = $"正在从「{source.DisplayName}」同步 {selection.CustomPaths.Count + (selection.OptionsScope != GameSettingsScope.None ? 1 : 0)} 项…";
            var result = await Task.Run(() => GameDataSyncService.Apply(source, targets, selection));
            ShowResult(result);
        }
        catch (Exception ex) when (stage == "备份")
        {
            StatusText.Text = "备份没成，目标实例没动过。";
            ErrorText.Text = ex.Message;
            ErrorText.IsVisible = true;
            Log.Error(ex, "同步前备份失败");
        }
        catch (Exception ex)
        {
            StatusText.Text = "同步没成：" + ex.Message;
            Log.Error(ex, "同步失败");
        }
        finally
        {
            RunProgress.IsVisible = false;
            _running = false;
            SaveState();
        }
    }

    private void ShowResult(DataSyncResult result)
    {
        var summary = $"同步完了：{result.TargetsChanged} 个实例有改动，{result.FilesCopied} 个文件";
        summary += result.Errors.Count == 0
            ? (result.TargetsChanged == 0 ? "，源实例没有这些数据" : "，没有遗漏")
            : $"，{result.Errors.Count} 个文件没同步成功";
        StatusText.Text = summary;

        if (result.Errors.Count == 0) return;

        var shown = result.Errors.Take(5).ToList();
        ErrorText.Text = string.Join("\n", shown.Select((error, i) => $"{i + 1}. {error}"));
        if (result.Errors.Count > shown.Count)
            ErrorText.Text += $"\n还有 {result.Errors.Count - shown.Count} 条没列出来，日志里都记着";
        ErrorText.IsVisible = true;
        foreach (var error in result.Errors) Log.Warn("同步：" + error);
    }

    private void OpenBackup_Click(object? sender, RoutedEventArgs e)
    {
        if (_backupDir is null || !Directory.Exists(_backupDir))
        {
            StatusText.Text = "备份目录没了，可能被删了。";
            return;
        }
        Shell.OpenFolder(_backupDir);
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

    private sealed class SyncOption : INotifyPropertyChanged
    {
        private bool _checked;

        public string Path { get; init; } = "";
        public string Display { get; init; } = "";
        public string SizeText { get; init; } = "";
        public SyncPage? Owner { get; init; }

        public bool IsChecked
        {
            get => _checked;
            set
            {
                if (_checked == value) return;
                _checked = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
                Owner?.OnOptionChanged();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
