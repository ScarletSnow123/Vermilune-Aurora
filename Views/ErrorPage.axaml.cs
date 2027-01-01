using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views;

public partial class ErrorPage : UserControl
{
    private readonly List<FindingItem> _findings = new();
    private CancellationTokenSource? _cts;
    private CrashAnalysis? _analysis;
    private VersionInfo? _version;
    private string _filter = "all";
    private string _search = "";
    private bool _expandAll;
    private bool _shown;
    private bool _syncingCombo;

    // 分析代际：旧请求的取消/异常/结果不能覆盖新请求的界面
    private int _analyzeGen;
    // 上一份稳定结果所属的实例与上下文，用于取消时恢复
    private string? _displayedVersionId;
    private string? _stableContext;

    /// <summary>只有分析结果属于当前选中实例时才允许用它复制报告/定位日志。</summary>
    private CrashAnalysis? CurrentAnalysis =>
        _analysis is not null && _version is not null
        && string.Equals(_analysis.VersionId, _version.Id, StringComparison.OrdinalIgnoreCase)
            ? _analysis
            : null;

    public ErrorPage()
    {
        InitializeComponent();
        Loaded += (_, _) => { _shown = true; Reload(); };
        Unloaded += (_, _) =>
        {
            _shown = false;
            _cts?.Cancel();
            _analyzeGen++;
        };
    }

    /// <summary>报错页每次重新显示都重新扫一遍，别把用户已经修掉的问题继续挂在那儿。
    /// 同一实例已有结果时保留旧结果并显示“刷新中”，不把列表换成骨架。</summary>
    public void RefreshOnShow()
    {
        if (!_shown) return;
        var current = _version;
        if (current is null || !LauncherApp.I.Versions.Versions.Any(v =>
                string.Equals(v.Id, current.Id, StringComparison.OrdinalIgnoreCase)))
        {
            Reload();
            return;
        }
        _ = AnalyzeAsync();
    }

    private void Reload()
    {
        var versions = LauncherApp.I.Versions.Versions;
        // 重建下拉时自己接管选中项，避免 SelectedIndex 没变化时漏掉分析
        _syncingCombo = true;
        VersionCombo.ItemsSource = versions.Select(v => new ComboTarget(v)).ToList();
        if (versions.Count == 0)
        {
            _syncingCombo = false;
            _cts?.Cancel();
            _analyzeGen++;
            _version = null;
            _analysis = null;
            _findings.Clear();
            _displayedVersionId = null;
            _stableContext = null;
            ResetCounts();
            FindingList.ItemsSource = null;
            FindingCount.Text = "0 条";
            ExpandAllButton.Content = "全部展开";
            ShowState("empty");
            SetEmpty("暂无实例", "请到下载页安装。", showActions: false);
            AnalysisStateText.Text = "未分析";
            SetSidePlaceholder("未分析");
            ContextText.Text = "暂无实例，请到下载页安装。";
            return;
        }

        var list = versions.ToList();
        var index = list.FindIndex(v => string.Equals(v.Id, LauncherApp.I.Settings.LastVersion, StringComparison.OrdinalIgnoreCase));
        VersionCombo.SelectedIndex = index >= 0 ? index : 0;
        _syncingCombo = false;
        if (VersionCombo.SelectedItem is ComboTarget target)
        {
            _version = target.Version;
            _ = AnalyzeAsync();
        }
    }

    private void Version_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingCombo) return;
        if (VersionCombo.SelectedItem is not ComboTarget target) return;
        _version = target.Version;
        _ = AnalyzeAsync();
    }

    private void Analyze_Click(object? sender, RoutedEventArgs e) => _ = AnalyzeAsync();

    private void CancelAnalyze_Click(object? sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
    }

    private async Task AnalyzeAsync()
    {
        if (_version is null) return;

        var version = _version;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var gen = ++_analyzeGen;

        // 同一实例、上一份结果还在：保留列表和右栏，只打“刷新中”标记
        var keep = _analysis is not null && _stableContext is not null
                   && string.Equals(_analysis.VersionId, version.Id, StringComparison.OrdinalIgnoreCase);

        if (keep)
        {
            if (!string.Equals(_displayedVersionId, version.Id, StringComparison.OrdinalIgnoreCase) && _analysis is not null)
                Render(_analysis);
            AnalysisStateText.Text = "刷新中";
            ContextText.Text = $"{version.Id}，刷新中";
        }
        else
        {
            _displayedVersionId = null;
            ShowState("loading");
            LoadingText.Text = "正在分析 latest.log 和 crash-reports…";
            FindingCount.Text = "分析中";
            ContextText.Text = $"{version.Id}，分析中";
            ResetCounts();
            SetSidePlaceholder("分析中");
            AnalysisStateText.Text = "分析中";
        }

        try
        {
            var analysis = await Task.Run(() => CrashAnalyzer.Analyze(
                version.Id, version.Folder, version.Loader, version.MinecraftVersion,
                includeMods: true, sinceUtc: null), token);

            if (gen != _analyzeGen) return;
            if (token.IsCancellationRequested)
            {
                // 任务赶在取消前返回：仍按取消处理，别把界面留在加载态
                RestoreOnCancel(version);
                return;
            }
            _analysis = analysis;
            Render(analysis);
        }
        catch (OperationCanceledException)
        {
            if (gen != _analyzeGen) return;
            RestoreOnCancel(version);
        }
        catch (Exception ex)
        {
            if (gen != _analyzeGen) return;
            _displayedVersionId = null;
            ResetCounts();
            SetSidePlaceholder("分析失败");
            ErrorText.Text = ex.Message;
            AnalysisStateText.Text = "失败";
            SummaryText.Text = "分析失败，请重试。";
            AnalysisTimeText.Text = "未完成";
            FindingCount.Text = "分析失败";
            ShowState("error");
            ContextText.Text = $"{version.Id}，分析失败";
        }
    }

    /// <summary>取消分析：同一实例有旧结果就恢复旧结果；否则落到“已取消分析”的空态。</summary>
    private void RestoreOnCancel(VersionInfo version)
    {
        if (_analysis is not null && _stableContext is not null
            && string.Equals(_analysis.VersionId, version.Id, StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(_displayedVersionId, version.Id, StringComparison.OrdinalIgnoreCase))
                Render(_analysis);
            else
                ShowState(_findings.Count == 0 ? "empty" : "results");

            if (_findings.Count == 0)
            {
                SetEmpty("未发现问题", "", showActions: true);
                FindingCount.Text = "0 条";
            }
            AnalysisStateText.Text = "完成";
            ContextText.Text = _stableContext;
            return;
        }

        _displayedVersionId = null;
        ResetCounts();
        SetSidePlaceholder("未分析");
        FindingCount.Text = "0 条";
        AnalysisStateText.Text = "未分析";
        ShowState("empty");
        SetEmpty("已取消分析", "可重新分析。", showActions: true);
        ContextText.Text = $"{version.Id}，已取消分析";
    }

    private void ShowState(string state)
    {
        LoadingPanel.IsVisible = state == "loading";
        EmptyPanel.IsVisible = state == "empty";
        ErrorPanel.IsVisible = state == "error";
        FindingList.IsVisible = state == "results";
        // 加载时保留按钮槽但禁用，避免列表头从骨架切到结果时横向跳一下
        ExpandAllButton.IsVisible = state is "results" or "loading";
        ExpandAllButton.IsEnabled = state == "results";
    }

    private void SetEmpty(string title, string hint, bool showActions)
    {
        EmptyTitleText.Text = title;
        EmptyHintText.Text = hint;
        EmptyHintText.IsVisible = !string.IsNullOrWhiteSpace(hint);
        EmptyActions.IsVisible = showActions;
    }

    private void ResetCounts()
    {
        AllCountText.Text = "0";
        CriticalCountText.Text = "0";
        WarningCountText.Text = "0";
        InfoCountText.Text = "0";
        DependencyCountText.Text = "0";
    }

    /// <summary>切换实例/分析中/失败时，右栏不保留上一个实例的旧数据。</summary>
    private void SetSidePlaceholder(string text)
    {
        SummaryText.Text = text;
        AnalysisTimeText.Text = "";
        ModCountText.Text = "0";
        ModEnabled.Text = "0";
        ModDisabled.Text = "0";
        ModIssues.Text = "0";
        ModIssues.Classes.Remove("danger");
        ModSummaryText.Text = text;
        ModSummaryText.IsVisible = true;
        ModIssueList.ItemsSource = null;
        CrashList.ItemsSource = null;
        CrashCountText.Text = "0";
        CrashEmptyText.IsVisible = false;
        LogPathText.Text = text;
        ToolTip.SetTip(LogPathText, null);
        CrashPathText.Text = text;
        ToolTip.SetTip(CrashPathText, null);
    }

    private void Render(CrashAnalysis analysis)
    {
        _findings.Clear();
        var origin = analysis.LogFile is not null
            ? analysis.HasCrash ? "来源：崩溃报告和日志" : "来源：latest.log"
            : analysis.CrashFile is not null ? "来源：崩溃报告" : "来源：Mod 扫描";
        foreach (var finding in analysis.Findings.OrderByDescending(f => f.Severity))
            _findings.Add(new FindingItem(finding, origin) { Index = _findings.Count + 1 });

        var critical = _findings.Count(f => f.Severity == ModIssueSeverity.Critical);
        var warning = _findings.Count(f => f.Severity == ModIssueSeverity.Warning);
        var info = _findings.Count(f => f.Severity is not (ModIssueSeverity.Critical or ModIssueSeverity.Warning));
        var deps = _findings.Count(f => f.IsDependencyRelated);

        AllCountText.Text = _findings.Count.ToString();
        CriticalCountText.Text = critical.ToString();
        WarningCountText.Text = warning.ToString();
        InfoCountText.Text = info.ToString();
        DependencyCountText.Text = deps.ToString();

        var mods = analysis.Mods;
        ModCountText.Text = mods is null ? "0" : (mods.EnabledCount + mods.DisabledCount).ToString();
        ModEnabled.Text = mods is null ? "0" : mods.EnabledCount.ToString();
        ModDisabled.Text = mods is null ? "0" : mods.DisabledCount.ToString();
        ModIssues.Text = mods is null ? "0" : mods.Issues.Count.ToString();
        if (mods is null || mods.Issues.Count == 0) ModIssues.Classes.Remove("danger");
        else if (!ModIssues.Classes.Contains("danger")) ModIssues.Classes.Add("danger");
        var modSummary = mods is null ? "此实例没有 Mods 文件夹。" : mods.Issues.Count == 0 ? "未发现问题" : "";
        ModSummaryText.Text = modSummary;
        ModSummaryText.IsVisible = !string.IsNullOrWhiteSpace(modSummary);
        ModIssueList.ItemsSource = mods is null
            ? null
            : mods.Issues.Take(4).Select(i => $"{SeverityWord(i.Severity)}：{i.Title}").ToList();

        var crashes = ListCrashReports();
        CrashList.ItemsSource = crashes;
        // 空态文案由崩溃卡路径行的“未找到崩溃报告”承担，避免同卡出现两遍
        CrashEmptyText.IsVisible = false;
        CrashCountText.Text = crashes.Count.ToString();

        SummaryText.Text = string.IsNullOrWhiteSpace(analysis.Summary) ? "未发现结论" : analysis.Summary;
        AnalysisTimeText.Text = $"分析于 {analysis.AnalyzedAt.ToLocalTime():HH:mm:ss}";
        AnalysisStateText.Text = "完成";

        LogPathText.Text = analysis.LogFile ?? "未找到 latest.log";
        ToolTip.SetTip(LogPathText, analysis.LogFile);
        CrashPathText.Text = analysis.CrashFile ?? "未找到崩溃报告";
        ToolTip.SetTip(CrashPathText, analysis.CrashFile);

        ContextText.Text = $"{analysis.VersionId}，{_version?.LoaderName ?? "原版"}，{analysis.AnalyzedAt.ToLocalTime():HH:mm:ss} 完成";
        _stableContext = ContextText.Text;
        _displayedVersionId = analysis.VersionId;

        // 重新分析后展开状态归零，按钮文案跟着复位
        _expandAll = false;
        ExpandAllButton.Content = "全部展开";

        ApplyFilter();
        if (_findings.Count == 0)
        {
            SetEmpty("未发现问题", "", showActions: true);
            ShowState("empty");
        }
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
        // 加载/失败/无实例时保持占位文案，不让旧结果改写计数
        if (_displayedVersionId is null) return;
        FindingCount.Text = _findings.Count == 0
            ? "0 条"
            : list.Count == _findings.Count
                ? $"共 {_findings.Count} 条"
                : $"显示 {list.Count} 条，共 {_findings.Count} 条";

        if (_findings.Count > 0 && list.Count == 0)
        {
            SetEmpty("没有符合当前筛选的条目", "调整筛选或搜索。", showActions: false);
            ShowState("empty");
        }
        else
        {
            ShowState("results");
        }
    }

    private void Filter_Checked(object? sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tag }) return;
        _filter = tag;
        if (FindingList is null) return;
        ApplyFilter();
    }

    private void FilterCritical_Click(object? sender, RoutedEventArgs e) => SetFilter("critical");
    private void FilterWarning_Click(object? sender, RoutedEventArgs e) => SetFilter("warning");
    private void FilterInfo_Click(object? sender, RoutedEventArgs e) => SetFilter("info");

    private void FilterDependency_Click(object? sender, RoutedEventArgs e)
    {
        _filter = "all";
        _search = "前置";
        if (FilterAllRadio.IsChecked != true) FilterAllRadio.IsChecked = true;
        if (SearchBox.Text != "前置") SearchBox.Text = "前置";
        ApplyFilter();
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
        foreach (var item in _findings)
        {
            if (item.HasEvidence) item.IsExpanded = _expandAll;
        }
    }

    private void Evidence_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: FindingItem { HasEvidence: true } item })
            item.IsExpanded = !item.IsExpanded;
    }

    private async void CopyEvidence_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: FindingItem item }) return;
        var top = TopLevel.GetTopLevel(this);
        if (top?.Clipboard is null) return;
        await top.Clipboard.SetTextAsync(item.Evidence);
        Toast("已复制证据", "已复制到剪贴板。");
    }

    private void LocateEvidence_Click(object? sender, RoutedEventArgs e)
    {
        var path = CurrentAnalysis?.LogFile;
        if (!string.IsNullOrEmpty(path) && File.Exists(path)) Shell.OpenFile(path);
        else Toast("未找到日志", "该实例没有 latest.log。");
    }

    private void OpenLog_Click(object? sender, RoutedEventArgs e)
    {
        var path = CurrentAnalysis?.LogFile;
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
        var analysis = CurrentAnalysis;
        if (top?.Clipboard is null || analysis is null)
        {
            Toast("未分析", "先分析一次。");
            return;
        }

        var lines = new List<string>
        {
            $"# Vermilune 报错报告",
            "",
            $"- 实例：{analysis.VersionId}",
            $"- 加载器：{_version?.LoaderName ?? "未知"}，Minecraft {_version?.MinecraftVersion ?? ""}",
            $"- 分析时间：{analysis.AnalyzedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}",
            $"- 结论：{analysis.Summary}",
            $"- 日志：{analysis.LogFile ?? "无"}",
            $"- 崩溃报告：{analysis.CrashFile ?? "无"}",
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
        Toast("已复制报告", "Markdown 格式。");
    }

    private void Toast(string title, string message)
    {
        (TopLevel.GetTopLevel(this) as MainWindow)?.ShowToast(title, message);
    }

    private static string SeverityWord(ModIssueSeverity severity) => severity switch
    {
        ModIssueSeverity.Critical => "严重",
        ModIssueSeverity.Warning => "警告",
        _ => "信息"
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

        public FindingItem(CrashFinding finding, string origin)
        {
            Title = finding.Title;
            Detail = finding.Detail;
            Suggestion = finding.Suggestion;
            Evidence = finding.Evidence;
            Severity = finding.Severity;
            SeverityText = SeverityWord(finding.Severity);
            IsDependencyRelated = finding.Code.Contains("DEPENDENCY", StringComparison.OrdinalIgnoreCase) ||
                                  finding.Code.Contains("MISSING_LIBRARY", StringComparison.OrdinalIgnoreCase) ||
                                  finding.Title.Contains("前置", StringComparison.Ordinal);
            SourceText = DescribeSource(finding, origin);
        }

        public int Index { get; init; }
        public string IndexText => Index.ToString("00");
        public string Title { get; }
        public string Detail { get; }
        public string Suggestion { get; }
        public string Evidence { get; }
        public ModIssueSeverity Severity { get; }
        public string SeverityText { get; }
        public bool IsDependencyRelated { get; }
        public string SourceText { get; }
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

        public string EvidenceLabel => IsExpanded ? "收起证据" : "查看证据";

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
