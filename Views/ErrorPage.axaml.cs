using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Media;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views;

public partial class ErrorPage : UserControl
{
    private static readonly IBrush CriticalBrush = new SolidColorBrush(Color.Parse("#EB6B6B"));
    private static readonly IBrush WarningBrush = new SolidColorBrush(Color.Parse("#F0C86A"));
    private static readonly IBrush InfoBrush = new SolidColorBrush(Color.Parse("#7A8790"));
    private static readonly IBrush CriticalSoft = new SolidColorBrush(Color.Parse("#33EB6B6B"));
    private static readonly IBrush WarningSoft = new SolidColorBrush(Color.Parse("#33F0C86A"));
    private static readonly IBrush InfoSoft = new SolidColorBrush(Color.Parse("#267A8790"));

    private readonly List<FindingItem> _findings = new();
    private CancellationTokenSource? _cts;
    private CrashAnalysis? _analysis;
    private VersionInfo? _version;
    private string _filter = "all";
    private string _search = "";
    private bool _expandAll;
    private bool _shown;

    public ErrorPage()
    {
        InitializeComponent();
        Loaded += (_, _) => { _shown = true; Reload(); };
        Unloaded += (_, _) => _cts?.Cancel();
        SizeChanged += (_, _) => ResetScrolls();
    }

    /// <summary>报错页每次重新显示都重新扫一遍，别把用户已经修掉的问题继续挂在那儿。</summary>
    public void RefreshOnShow()
    {
        if (!_shown || _version is null) return;
        _ = AnalyzeAsync();
    }

    private void Reload()
    {
        var versions = LauncherApp.I.Versions.Versions;
        VersionCombo.ItemsSource = versions.Select(v => new ComboTarget(v)).ToList();
        if (versions.Count == 0)
        {
            ContextText.Text = "暂无实例，请先在下载页安装。";
            return;
        }

        var list = versions.ToList();
        var index = list.FindIndex(v => string.Equals(v.Id, LauncherApp.I.Settings.LastVersion, StringComparison.OrdinalIgnoreCase));
        VersionCombo.SelectedIndex = index >= 0 ? index : 0;
    }

    private void Version_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (VersionCombo.SelectedItem is not ComboTarget target) return;
        _version = target.Version;
        _ = AnalyzeAsync();
    }

    private void Analyze_Click(object? sender, RoutedEventArgs e) => _ = AnalyzeAsync();

    private void CancelAnalyze_Click(object? sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        LoadingPanel.IsVisible = false;
    }

    private async Task AnalyzeAsync()
    {
        if (_version is null) return;

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var version = _version;

        ShowState("loading");
        LoadingText.Text = "正在翻 latest.log 和 crash-reports…";

        try
        {
            var analysis = await Task.Run(() => CrashAnalyzer.Analyze(
                version.Id, version.Folder, version.Loader, version.MinecraftVersion,
                includeMods: true, sinceUtc: null), token);

            if (token.IsCancellationRequested) return;
            _analysis = analysis;
            Render(analysis);
        }
        catch (OperationCanceledException) { ShowState("results"); }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
            AnalysisStateText.Text = "分析失败";
            SummaryText.Text = "分析失败，请重试。";
            AnalysisTimeText.Text = "未完成";
            ShowState("error");
            ContextText.Text = $"{version.Id} 分析失败";
        }
    }

    private void ShowState(string state)
    {
        LoadingPanel.IsVisible = state == "loading";
        EmptyPanel.IsVisible = state == "empty";
        ErrorPanel.IsVisible = state == "error";
        FindingList.IsVisible = state == "results";
    }

    private void Render(CrashAnalysis analysis)
    {
        _findings.Clear();
        var origin = analysis.LogFile is not null
            ? analysis.HasCrash ? "来源：崩溃报告和日志" : "来源：latest.log"
            : analysis.CrashFile is not null ? "来源：崩溃报告" : "来源：Mod 扫描";
        foreach (var finding in analysis.Findings.OrderByDescending(f => f.Severity))
            _findings.Add(new FindingItem(finding, origin, analysis.AnalyzedAt));

        var critical = _findings.Count(f => f.Severity == ModIssueSeverity.Critical);
        var warning = _findings.Count(f => f.Severity == ModIssueSeverity.Warning);
        var info = _findings.Count(f => f.Severity is not (ModIssueSeverity.Critical or ModIssueSeverity.Warning));
        var deps = _findings.Count(f => f.IsDependencyRelated);

        CriticalCountText.Text = critical.ToString();
        WarningCountText.Text = warning.ToString();
        InfoCountText.Text = info.ToString();
        DependencyCountText.Text = deps.ToString();
        FindingCount.Text = _findings.Count == 0 ? "未发现明显问题" : $"共 {_findings.Count} 条，当前显示 {_findings.Count} 条";

        var mods = analysis.Mods;
        ModEnabled.Text = mods is null ? "—" : mods.EnabledCount.ToString();
        ModDisabled.Text = mods is null ? "—" : mods.DisabledCount.ToString();
        ModIssues.Text = mods is null ? "—" : mods.Issues.Count.ToString();
        ModCountText.Text = mods is null ? "—" : mods.EnabledCount.ToString();
        ModSummaryText.Text = mods is null
            ? "此实例无 Mods 文件夹。"
            : $"{mods.EnabledCount} 个启用，{mods.DisabledCount} 个停用";
        ModIssueList.ItemsSource = mods is null
            ? null
            : mods.Issues.Take(4).Select(i => $"{SeverityWord(i.Severity)}：{i.Title}").ToList();

        var crashes = ListCrashReports();
        CrashList.ItemsSource = crashes;
        CrashEmptyText.IsVisible = crashes.Count == 0;
        CrashCountText.Text = crashes.Count == 0 ? "0 份" : $"{crashes.Count} 份";

        SummaryText.Text = string.IsNullOrWhiteSpace(analysis.Summary) ? "未发现明显结论" : analysis.Summary;
        AnalysisTimeText.Text = $"分析于 {analysis.AnalyzedAt.ToLocalTime():HH:mm:ss}";
        AnalysisStateText.Text = "分析完成";

        LogPathText.Text = analysis.LogFile ?? "未找到 logs/latest.log";
        CrashPathText.Text = analysis.CrashFile ?? "未找到崩溃报告";
        ContextText.Text = $"{analysis.VersionId} ({_version?.LoaderName ?? "原版"})，{analysis.AnalyzedAt.ToLocalTime():HH:mm:ss} 分析完成";

        ApplyFilter();
        ShowState(_findings.Count == 0 ? "empty" : "results");
    }

    private List<CrashItem> ListCrashReports()
    {
        var result = new List<CrashItem>();
        if (_version is null) return result;
        var dir = Path.Combine(_version.Folder, "crash-reports");
        if (!Directory.Exists(dir)) return result;

        foreach (var file in Directory.EnumerateFiles(dir, "*.txt")
                     .OrderByDescending(File.GetLastWriteTimeUtc)
                     .Take(5))
        {
            result.Add(new CrashItem(Path.GetFileName(file), file));
        }
        return result;
    }

    private void ApplyFilter()
    {
        IEnumerable<FindingItem> items = _findings;
        items = _filter switch
        {
            "critical" => items.Where(f => f.Severity == ModIssueSeverity.Critical),
            "warning" => items.Where(f => f.Severity == ModIssueSeverity.Warning),
            "info" => items.Where(f => f.Severity is not (ModIssueSeverity.Critical or ModIssueSeverity.Warning)),
            _ => items
        };

        if (!string.IsNullOrWhiteSpace(_search))
        {
            var q = _search.Trim();
            items = items.Where(f =>
                f.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                f.Detail.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                f.Suggestion.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                f.Evidence.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        var list = items.ToList();
        FindingList.ItemsSource = list;
        FindingCount.Text = _findings.Count == 0
            ? "未发现明显问题"
            : list.Count == _findings.Count
                ? $"共 {_findings.Count} 条"
                : $"显示 {list.Count} 条，共 {_findings.Count} 条";
    }

    private void Filter_Checked(object? sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tag }) return;
        _filter = tag;
        ApplyFilter();
    }

    private void FilterCritical_Click(object? sender, RoutedEventArgs e) => SetFilter("critical");
    private void FilterWarning_Click(object? sender, RoutedEventArgs e) => SetFilter("warning");
    private void FilterInfo_Click(object? sender, RoutedEventArgs e) => SetFilter("info");
    private void FilterDependency_Click(object? sender, RoutedEventArgs e)
    {
        _filter = "all";
        SearchBox.Text = "前置";
    }

    private void SetFilter(string filter)
    {
        _filter = filter;
        _search = "";
        SearchBox.Text = "";
        if (filter == "critical") FilterCriticalRadio.IsChecked = true;
        else if (filter == "warning") FilterWarningRadio.IsChecked = true;
        else if (filter == "info") FilterInfoRadio.IsChecked = true;
        else FilterAllRadio.IsChecked = true;
        ApplyFilter();
    }

    private void Search_Changed(object? sender, TextChangedEventArgs e)
    {
        _search = SearchBox.Text ?? "";
        ApplyFilter();
    }

    private void ExpandAll_Click(object? sender, RoutedEventArgs e)
    {
        _expandAll = !_expandAll;
        if (sender is Button button) button.Content = _expandAll ? "全部收起" : "全部展开";
        foreach (var item in _findings) item.IsExpanded = _expandAll;
    }

    private void Evidence_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: FindingItem item })
            item.IsExpanded = !item.IsExpanded;
    }

    private async void CopyEvidence_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: FindingItem item }) return;
        var top = TopLevel.GetTopLevel(this);
        if (top?.Clipboard is null) return;
        await top.Clipboard.SetTextAsync(item.Evidence);
        Toast("证据复制好了", "可以直接粘去问人。");
    }

    private void LocateEvidence_Click(object? sender, RoutedEventArgs e)
    {
        var path = _analysis?.LogFile;
        if (!string.IsNullOrEmpty(path) && File.Exists(path)) Shell.OpenFile(path);
        else Toast("没日志", "这个实例没找到 latest.log。");
    }

    private void OpenLog_Click(object? sender, RoutedEventArgs e)
    {
        var path = _analysis?.LogFile;
        if (!string.IsNullOrEmpty(path) && File.Exists(path)) Shell.OpenFile(path);
        else if (_version is not null) Shell.OpenFolder(_version.Folder);
    }

    private void OpenCrashFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (_version is null) return;
        var dir = Path.Combine(_version.Folder, "crash-reports");
        if (Directory.Exists(dir)) Shell.OpenFolder(dir);
        else Shell.OpenFolder(_version.Folder);
    }

    private void OpenCrashFile_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path } && File.Exists(path)) Shell.OpenFile(path);
    }

    private void OpenModsFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (_version is null) return;
        var dir = Path.Combine(_version.Folder, "mods");
        if (Directory.Exists(dir)) Shell.OpenFolder(dir);
        else Shell.OpenFolder(_version.Folder);
    }

    private async void CopyReport_Click(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.Clipboard is null || _analysis is null)
        {
            Toast("没东西可复制", "先分析一次。");
            return;
        }

        var lines = new List<string>
        {
            $"# Vermilune 报错报告",
            "",
            $"- 实例：{_analysis.VersionId}",
            $"- 加载器：{_version?.LoaderName ?? "未知"}，Minecraft {_version?.MinecraftVersion ?? ""}",
            $"- 分析时间：{_analysis.AnalyzedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}",
            $"- 结论：{_analysis.Summary}",
            $"- 日志：{_analysis.LogFile ?? "无"}",
            $"- 崩溃报告：{_analysis.CrashFile ?? "无"}",
            ""
        };
        foreach (var finding in _findings)
        {
            lines.Add($"## [{finding.SeverityText}] {finding.Title}");
            if (!string.IsNullOrWhiteSpace(finding.Detail)) lines.Add(finding.Detail);
            if (!string.IsNullOrWhiteSpace(finding.Suggestion)) lines.Add("建议：" + finding.Suggestion);
            if (!string.IsNullOrWhiteSpace(finding.Evidence))
            {
                lines.Add("```");
                lines.Add(finding.Evidence);
                lines.Add("```");
            }
            lines.Add("");
        }

        await top.Clipboard.SetTextAsync(string.Join(Environment.NewLine, lines));
        Toast("报告复制好了", "整理成 Markdown 了，直接粘群里。");
    }

    private void Toast(string title, string message)
    {
        (TopLevel.GetTopLevel(this) as MainWindow)?.ShowToast(title, message);
    }

    private static string SeverityWord(ModIssueSeverity severity) => severity switch
    {
        ModIssueSeverity.Critical => "严重",
        ModIssueSeverity.Warning => "警告",
        _ => "提示"
    };

    private sealed class ComboTarget
    {
        public ComboTarget(VersionInfo version) => Version = version;
        public VersionInfo Version { get; }
        public override string ToString() => $"{Version.Id}（{Version.LoaderName}）";
    }

    private sealed class CrashItem
    {
        public CrashItem(string name, string path) { Name = name; Path = path; }
        public string Name { get; }
        public string Path { get; }
    }

    private sealed class FindingItem : INotifyPropertyChanged
    {
        private bool _expanded;

        public FindingItem(CrashFinding finding, string origin, DateTime analyzedAt)
        {
            Title = finding.Title;
            Detail = finding.Detail;
            Suggestion = finding.Suggestion;
            Evidence = finding.Evidence;
            Severity = finding.Severity;
            SeverityText = SeverityWord(finding.Severity);
            SeverityBrush = finding.Severity switch
            {
                ModIssueSeverity.Critical => CriticalBrush,
                ModIssueSeverity.Warning => WarningBrush,
                _ => InfoBrush
            };
            SeveritySoft = finding.Severity switch
            {
                ModIssueSeverity.Critical => CriticalSoft,
                ModIssueSeverity.Warning => WarningSoft,
                _ => InfoSoft
            };
            IsDependencyRelated = finding.Code.Contains("DEPENDENCY", StringComparison.OrdinalIgnoreCase) ||
                                  finding.Code.Contains("MISSING_LIBRARY", StringComparison.OrdinalIgnoreCase) ||
                                  finding.Title.Contains("前置", StringComparison.Ordinal);
            SourceText = DescribeSource(finding, origin);
            TimeText = $"分析于 {analyzedAt.ToLocalTime():MM-dd HH:mm}";
        }

        public string Title { get; }
        public string Detail { get; }
        public string Suggestion { get; }
        public string Evidence { get; }
        public ModIssueSeverity Severity { get; }
        public string SeverityText { get; }
        public IBrush SeverityBrush { get; }
        public IBrush SeveritySoft { get; }
        public bool IsDependencyRelated { get; }
        public string SourceText { get; }
        public string TimeText { get; }
        public bool IsCritical => Severity == ModIssueSeverity.Critical;
        public bool IsWarning => Severity == ModIssueSeverity.Warning;
        public bool IsInfo => !IsCritical && !IsWarning;
        public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);
        public bool HasSuggestion => !string.IsNullOrWhiteSpace(Suggestion);
        public bool HasEvidence => !string.IsNullOrWhiteSpace(Evidence);

        private static string DescribeSource(CrashFinding finding, string origin)
        {
            var file = finding.Files.FirstOrDefault(f => !string.IsNullOrWhiteSpace(f));
            if (file is not null)
            {
                var name = Path.GetFileName(file);
                return finding.Files.Count > 1 ? $"文件：{name} 等 {finding.Files.Count} 个" : $"文件：{name}";
            }
            if (finding.ModIds.Count > 0)
            {
                var ids = string.Join("、", finding.ModIds.Take(2));
                return finding.ModIds.Count > 2 ? $"涉及 Mod：{ids} 等 {finding.ModIds.Count} 个" : $"涉及 Mod：{ids}";
            }
            return origin;
        }

        public bool IsExpanded
        {
            get => _expanded;
            set
            {
                if (_expanded == value) return;
                _expanded = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(EvidenceLabel)));
            }
        }

        public string EvidenceLabel
        {
            get
            {
                if (!IsExpanded) return "▸ 查看证据";
                return "▾ 收起证据";
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    /// <summary>窗口尺寸变化时列表和右栏容易被焦点带偏，这里回到顶部，避免首行被裁掉。</summary>
    private void ResetScrolls()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var viewer = FindingList?.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            if (viewer is not null) viewer.Offset = new Vector(0, 0);
            if (SideScroll is not null) SideScroll.Offset = new Vector(0, 0);
        }, DispatcherPriority.Background);
    }
}