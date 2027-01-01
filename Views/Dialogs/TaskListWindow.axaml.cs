using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Vermilune.Core;

namespace Vermilune.Avalonia.Views.Dialogs;

public partial class TaskListWindow : Window
{
    public TaskListWindow()
    {
        InitializeComponent();
        UiMotion.AttachDialog(this);
        WindowDragHelper.Enable(this);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
        TaskList.ItemsSource = TaskCenter.Tasks;
        TaskCenter.Changed += OnChanged;
        Closed += (_, _) => TaskCenter.Changed -= OnChanged;
        Refresh();
    }

    private void OnChanged() => Dispatcher.UIThread.Post(Refresh);

    private void Refresh()
    {
        var tasks = TaskCenter.Tasks;
        var running = tasks.Count(t => t.IsRunning);
        SummaryText.Text = $"{tasks.Count} 个任务，{running} 个进行中" + (DownloadGate.IsPaused ? "，已暂停" : "");
        ToggleGateButton.Content = DownloadGate.IsPaused ? "全部继续" : "全部暂停";
        EmptyText.IsVisible = tasks.Count == 0;
    }

    private void CancelOne_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DownloadTaskItem item })
        {
            if (!item.CanCancel) return;
            item.Cancel();
            StatusText.Text = "已取消：" + item.Title;
        }
    }

    private void ToggleGate_Click(object? sender, RoutedEventArgs e)
    {
        DownloadGate.Toggle();
        StatusText.Text = DownloadGate.IsPaused ? "已全部暂停。" : "已继续。";
        Refresh();
    }

    private void CancelAll_Click(object? sender, RoutedEventArgs e)
    {
        var count = 0;
        foreach (var task in TaskCenter.Tasks.Where(t => t.IsRunning).ToList())
        {
            task.Cancel();
            count++;
        }
        StatusText.Text = count == 0 ? "没有进行中的任务。" : $"已取消 {count} 个任务。";
    }

    private void Clear_Click(object? sender, RoutedEventArgs e)
    {
        var finished = TaskCenter.Tasks.Where(t => !t.IsRunning).ToList();
        foreach (var task in finished) TaskCenter.Tasks.Remove(task);
        StatusText.Text = finished.Count == 0 ? "没有已完成的任务。" : $"已清除 {finished.Count} 个任务。";
        Refresh();
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
