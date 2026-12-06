using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views;

public partial class ErrorPage : UserControl
{
    private static readonly IBrush CriticalBrush = new SolidColorBrush(Color.Parse("#EB6B6B"));
    private static readonly IBrush WarningBrush = new SolidColorBrush(Color.Parse("#F0C86A"));
    private static readonly IBrush InfoBrush = new SolidColorBrush(Color.Parse("#66757E"));

    private readonly List<FindingItem> _findings = new();
    private CancellationTokenSource? _cts;
    private CrashAnalysis? _analysis;
    private VersionInfo? _version;

    public ErrorPage()
    {
        InitializeComponent();
        Loaded += (_, _) => Reload();
        Unloaded += (_, _) => _cts?.Cancel();
    }

    private void Reload()
    {
        var versions = LauncherApp.I.Versions.Versions;
        VersionCombo.ItemsSource = versions.Select(v => new ComboTarget(v)).ToList();
        if (versions.Count == 0)
        {
            SummaryTitle.Text = "还没有安装实例";
            SummarySub.Text = "先去下载页装一个";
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

    private async Task AnalyzeAsync()
    {
        if (_version is null) return;

        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        LoadingOverlay.IsVisible = true;
        FindingCount.Text = "";

        try
        {
            var version = _version;
            var analysis = await Task.Run(() => CrashAnalyzer.Analyze(
                version.Id, version.Folder, version.Loader, version.MinecraftVersion,
                includeMods: true, sinceUtc: null), token);

            if (token.IsCancellationRequested) return;
            _analysis = analysis;
            Render(analysis);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            SummaryTitle.Text = "分析失败了";
            SummarySub.Text = ex.Message;
            ModSummaryText.Text = "";
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                LoadingOverlay.IsVisible = false;
                _cts?.Dispose();
                _cts = null;
            }
        }
    }

    private void Render(CrashAnalysis analysis)
    {
        SummaryTitle.Text = analysis.HasCrash ? "崩溃报告" : (analysis.IsHealthy ? "没啥大毛病" : "有要处理的东西");
        SummarySub.Text = string.IsNullOrWhiteSpace(analysis.Summary)
            ? (analysis.HasCrash ? "找到崩溃记录" : "没找到崩溃记录")
            : analysis.Summary;
        if (!string.IsNullOrWhiteSpace(analysis.Description) && !string.Equals(analysis.Description, analysis.Summary))
            SummarySub.Text = analysis.Summary + " · " + analysis.Description;

        _findings.Clear();
        foreach (var finding in analysis.Findings.OrderBy(f => f.Severity))
        {
            _findings.Add(new FindingItem(finding));
        }

        FindingList.ItemsSource = null;
        FindingList.ItemsSource = _findings;
        NoFindings.IsVisible = _findings.Count == 0;
        FindingCount.Text = _findings.Count == 0 ? "" : $"{_findings.Count} 条";

        var mods = analysis.Mods;
        ModEnabled.Text = mods is null ? "—" : mods.EnabledCount.ToString();
        ModIssues.Text = mods is null ? "—" : mods.Issues.Count.ToString();
        ModSummaryText.Text = mods is null
            ? "这个实例没有 Mods 目录"
            : $"{mods.EnabledCount} 个启用，{mods.DisabledCount} 个停用" +
              (mods.Issues.Count == 0 ? "，没发现冲突" : $"，{mods.Issues.Count} 个问题");

        LogPathText.Text = analysis.LogFile ?? "没找到 logs/latest.log";
        CrashPathText.Text = analysis.CrashFile ?? "没找到崩溃报告";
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

    private void OpenModsFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (_version is null) return;
        var dir = Path.Combine(_version.Folder, "mods");
        if (Directory.Exists(dir)) Shell.OpenFolder(dir);
        else Shell.OpenFolder(_version.Folder);
    }

    private void OpenLauncherLog_Click(object? sender, RoutedEventArgs e) => Shell.OpenLogs();

    private async void CopyReport_Click(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.Clipboard is null || _analysis is null) return;

        var lines = new List<string>
        {
            $"实例：{_analysis.VersionId}",
            $"分析时间：{_analysis.AnalyzedAt:yyyy-MM-dd HH:mm}",
            $"结论：{_analysis.Summary}",
            ""
        };
        foreach (var finding in _analysis.Findings)
            lines.Add($"[{finding.Severity}] {finding.Title}\n  {finding.Detail}\n  {finding.Suggestion}\n");
        if (_analysis.Mods is { } mods)
            lines.Add($"Mods：{mods.EnabledCount} 启用 / {mods.DisabledCount} 停用 / {mods.Issues.Count} 问题");

        await top.Clipboard.SetTextAsync(string.Join(Environment.NewLine, lines));
        SummarySub.Text = "报告复制好了";
    }

    private sealed class ComboTarget
    {
        public ComboTarget(VersionInfo version) => Version = version;
        public VersionInfo Version { get; }
        public override string ToString() => $"{Version.Id} · {Version.LoaderName}";
    }

    private sealed class FindingItem
    {
        public FindingItem(CrashFinding finding)
        {
            Title = finding.Title;
            Detail = finding.Detail;
            Suggestion = finding.Suggestion;
            Evidence = finding.Evidence;
            SeverityText = finding.Severity switch
            {
                ModIssueSeverity.Critical => "严重",
                ModIssueSeverity.Warning => "警告",
                _ => "提示"
            };
            SeverityBrush = finding.Severity switch
            {
                ModIssueSeverity.Critical => CriticalBrush,
                ModIssueSeverity.Warning => WarningBrush,
                _ => InfoBrush
            };
        }

        public string Title { get; }
        public string Detail { get; }
        public string Suggestion { get; }
        public string Evidence { get; }
        public string SeverityText { get; }
        public IBrush SeverityBrush { get; }
        public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);
        public bool HasEvidence => !string.IsNullOrWhiteSpace(Evidence);
    }
}
