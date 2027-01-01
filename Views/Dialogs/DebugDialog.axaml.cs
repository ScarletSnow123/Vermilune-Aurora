using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views.Dialogs;

public partial class DebugDialog : Window
{
    private int _fakeCount;

    public DebugDialog()
    {
        InitializeComponent();
        UiMotion.AttachDialog(this);
        WindowDragHelper.Enable(this);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
        Opened += (_, _) => RefreshStats();
    }

    public static async Task ShowAsync(Window? owner)
    {
        if (owner is null) return;
        var dialog = new DebugDialog();
        await dialog.ShowDialog(owner);
    }

    private MainWindow? Host => Owner as MainWindow;

    private void RefreshStats()
    {
        var app = LauncherApp.I;
        var mem = Process.GetCurrentProcess().WorkingSet64 / 1024 / 1024;
        StatsText.Text = $"版本 {UpdateService.CurrentVersion}，实例 {app.Versions.Versions.Count} 个\n" +
                         $"任务 {TaskCenter.Tasks.Count} 个，内存 {mem} MB\n" +
                         $"数据目录 {AppPaths.DataDir}";
    }

    private void Toast_Click(object? sender, RoutedEventArgs e)
        => Host?.ShowToast("测试通知", "几秒后自动消失。");

    private void LongToast_Click(object? sender, RoutedEventArgs e)
        => Host?.ShowToast("长文本通知",
            "这是一条用于检查换行和高度变化的长通知，包含足够多的文字来占满两到三行，方便确认布局不被顶开。");

    private void FourToasts_Click(object? sender, RoutedEventArgs e)
    {
        for (var i = 1; i <= 4; i++) Host?.ShowToast($"第 {i} 条", "连续测试通知。");
    }

    private void FakeTask_Click(object? sender, RoutedEventArgs e)
    {
        _fakeCount++;
        var task = TaskCenter.Begin($"模拟下载 #{_fakeCount}");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        var progress = 0.0;
        timer.Tick += (_, _) =>
        {
            progress += 0.04;
            task.Report(new DownloadProgress
            {
                Stage = "模拟下载",
                Current = (long)(progress * 100),
                Total = 100,
                Detail = "fake.jar"
            });
            if (progress >= 1)
            {
                timer.Stop();
                task.Done();
                RefreshStats();
            }
        };
        timer.Start();
    }

    private void Pause_Click(object? sender, RoutedEventArgs e)
    {
        DownloadGate.Toggle();
        Host?.ShowToast("下载队列", DownloadGate.IsPaused ? "已全部暂停。" : "已继续。");
    }

    private void OpenTasks_Click(object? sender, RoutedEventArgs e) => Host?.OpenTaskWindow();

    private void CancelSim_Click(object? sender, RoutedEventArgs e)
    {
        var count = 0;
        foreach (var task in TaskCenter.Tasks)
        {
            if (!task.IsRunning) continue;
            task.Cancel();
            count++;
        }
        Host?.ShowToast("已停止", $"停止了 {count} 个任务。");
    }

    private void Replay_Click(object? sender, RoutedEventArgs e) => Host?.ReplayCurrentPage();

    private void FakeUpdate_Click(object? sender, RoutedEventArgs e)
        => Host?.ShowToast("新版本 9.9.9", "测试通知，不会实际下载。");

    private void Dialog_Click(object? sender, RoutedEventArgs e)
        => _ = MessageDialog.ShowAsync(this, "确认对话框", "测试确认对话框。", "确定", "取消");

    private void DangerDialog_Click(object? sender, RoutedEventArgs e)
        => _ = MessageDialog.ShowAsync(this, "危险确认测试",
            "测试危险确认样式。", "删除", "取消", danger: true);

    private void InputDialog_Click(object? sender, RoutedEventArgs e)
        => _ = InputDialog.ShowAsync(this, "输入测试", "输入内容后按回车提交。", "默认值");

    private async void Latency_Click(object? sender, RoutedEventArgs e)
    {
        LatencyText.Text = "正在测量 3 次，取最大值…";
        var worst = 0.0;
        for (var i = 0; i < 3; i++)
        {
            var sw = Stopwatch.StartNew();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            sw.Stop();
            worst = Math.Max(worst, sw.Elapsed.TotalMilliseconds);
            await Task.Delay(80);
        }
        LatencyText.Text = $"UI 线程最差延迟 {worst:0.0} ms";
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
