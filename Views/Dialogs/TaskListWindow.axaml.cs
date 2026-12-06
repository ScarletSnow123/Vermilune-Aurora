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
        PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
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
        SummaryText.Text = $"{tasks.Count} 个任务 · 进行中 {running}" + (DownloadGate.IsPaused ? " · 已暂停" : "");
    }

    private void CancelOne_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DownloadTaskItem item })
        {
            item.Cancel();
            StatusText.Text = "停了：" + item.Title;
        }
    }

    private void ToggleGate_Click(object? sender, RoutedEventArgs e)
    {
        DownloadGate.Toggle();
        StatusText.Text = DownloadGate.IsPaused ? "全暂停" : "继续";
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
        StatusText.Text = $"停了 {count} 个";
    }

    private void Clear_Click(object? sender, RoutedEventArgs e)
    {
        var finished = TaskCenter.Tasks.Where(t => !t.IsRunning).ToList();
        foreach (var task in finished) TaskCenter.Tasks.Remove(task);
        StatusText.Text = $"清掉 {finished.Count} 个";
        Refresh();
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
