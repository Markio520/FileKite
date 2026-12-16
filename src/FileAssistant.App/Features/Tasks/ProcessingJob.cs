using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileAssistant.Core.Engines;

namespace FileAssistant.App.Features.Tasks;

public partial class ProcessingJob(int id, string name, Action cancel) : ObservableObject
{
    internal event Action? Changed;
    internal bool RequiresShutdownWait { get; set; }

    internal Task CancelAndWaitAsync()
    {
        if (!IsRunning) return Task.CompletedTask;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Done(ProcessingJob _, IEnumerable<string> folders)
        {
            Finished -= Done;
            completion.TrySetResult();
        }
        Finished += Done;
        Cancel();
        return completion.Task;
    }
    private Action? requestCancel = cancel;
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    public string Page { get; init; } = "convert";
    [ObservableProperty] public partial bool IsPaused { get; set; }
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    public partial bool IsCancelling { get; set; }
    public bool CanCancel => IsRunning && !IsCancelling;
    [ObservableProperty] public partial string StateLabel { get; set; } = "运行中";
    private string lastStatus = "正在处理";

    partial void OnIsPausedChanged(bool value)
    {
        if (!CanCancel) return;
        StateLabel = value ? "已暂停" : "运行中";
        Status = value ? "已暂停" : lastStatus;
        if (value) clock.Stop(); else clock.Start();
    }
    internal event Action<ProcessingJob, IEnumerable<string>>? Finished;
    public int Id { get; } = id;
    public string Name { get; } = name;
    [ObservableProperty] public partial string Status { get; set; } = "正在处理";
    [ObservableProperty] public partial double Progress { get; set; }
    [ObservableProperty] public partial bool IsIndeterminate { get; set; }

    public void ReportScan(string message, int completed = 0, int total = 0)
    {
        if (!CanCancel) return;
        Status = message;
        IsIndeterminate = total <= 0;
        if (total > 0) Progress = Math.Clamp(100d * completed / total, 0, 100);
        Changed?.Invoke();
    }
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(CancelCommand))] public partial bool IsRunning { get; set; } = true;
    [ObservableProperty] public partial bool IsInterrupted { get; set; }
    [ObservableProperty] public partial string PrimaryOutputDirectory { get; set; } = string.Empty;
    public ObservableCollection<string> Details { get; } = [];
    public bool HasDetails => Details.Count > 0;
    public bool HasOutputDirectory => !IsRunning && !string.IsNullOrWhiteSpace(PrimaryOutputDirectory);
    public bool IsCompletedSuccess => !IsRunning && !IsInterrupted;
    public bool IsCompletedInterrupted => !IsRunning && IsInterrupted;
    [RelayCommand(CanExecute = nameof(CanCancel))]
    internal void Cancel()
    {
        if (!CanCancel) return;
        IsCancelling = true;
        StateLabel = Status = "正在取消…";
        requestCancel?.Invoke();
    }
    public IProgress<ProcessingProgress> CreateProgress() => new UiProgress(this);

    // Keep all engine notifications available to non-UI callers (including
    // synchronous cancellation), but post at most one pending UI callback.
    private sealed class UiProgress(ProcessingJob job) : IProgress<ProcessingProgress>
    {
        private readonly SynchronizationContext? context = SynchronizationContext.Current;
        private ProcessingProgress? pending;
        public void Report(ProcessingProgress value)
        {
            if (context is null) { job.Update(value); return; }
            if (Interlocked.Exchange(ref pending, value) is null)
                context.Post(_ => job.Update(Interlocked.Exchange(ref pending, null)!), null);
        }
    }

    public void Update(ProcessingProgress value)
    {
        if (!CanCancel || IsPaused) return;
        IsIndeterminate = value.TotalBytes is not > 0 && value.Total <= 0;
        Progress = value.TotalBytes is > 0 ? Math.Min(99, value.BytesCompleted.GetValueOrDefault() * 100d / value.TotalBytes.Value)
            : value.Total <= 0 ? 0 : Math.Clamp(value.Completed * 100d / value.Total, 0, 100);
        lastStatus = Status = value.Message + FormatRate(value, clock.Elapsed.TotalSeconds);
        Changed?.Invoke();
    }

    internal static string FormatRate(ProcessingProgress value, double seconds)
    {
        if (value.Total <= 0) return "";
        var counts = $"\n{value.Completed:N0}/{value.Total:N0}";
        if (seconds < 1) return counts;
        double eta;
        if (value.BytesPerSecond is > 0 && value.TotalBytes is > 0 && value.BytesCompleted is > 0)
        {
            counts += $" · {Workspace.WorkspaceFile.FormatSize((long)value.BytesPerSecond.Value)}/s";
            eta = (value.TotalBytes.Value - value.BytesCompleted.Value) / value.BytesPerSecond.Value;
        }
        else
        {
            if (value.Completed < 2 || value.TotalBytes is > 0) return counts;
            counts += $" · {value.Completed / seconds:N2} 项/s";
            eta = (value.Total - value.Completed) * seconds / value.Completed;
        }
        if (seconds < 2 || eta is < 1 or > 31536000 || !double.IsFinite(eta)) return counts;
        var remaining = TimeSpan.FromSeconds(Math.Ceiling(eta));
        return counts + $" · 预计剩余 {(int)remaining.TotalHours:00}:{remaining.Minutes:00}:{remaining.Seconds:00}";
    }

    public void Complete(ConversionReport report)
    {
        Complete(report.Summary, report.Items.Where(x => x.Output is null && !x.Skipped).Concat(report.Items.Where(x => x.Output is not null || x.Skipped)).Select(item => $"{item.Item.SourceLabel}：{item.Message}"), report.Cancelled || report.Failed > 0,
            report.Outputs.Select(output => Path.GetDirectoryName(output.FullPath)!), report.Cancelled);
    }
    public void Complete(string summary, IEnumerable<string> details, bool interrupted, IEnumerable<string>? outputDirectories = null, bool cancelled = false, bool hasSuccess = false)
    {
        if (!IsRunning) return;
        IsIndeterminate = false;
        var dirs = (outputDirectories ?? []).Where(d => !string.IsNullOrWhiteSpace(d)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (!interrupted) Progress = 100;
        requestCancel = null;
        IsPaused = false;
        clock.Stop();
        lastStatus = "";
        StateLabel = cancelled ? "已取消" : !interrupted ? "已完成" : hasSuccess || dirs.Length > 0 ? "部分完成" : "失败";
        IsInterrupted = interrupted;
        PrimaryOutputDirectory = dirs.FirstOrDefault() ?? string.Empty;
        Status = summary;
        foreach (var detail in details.Take(101))
        {
            if (Details.Count == 100) { Details.Add("仅显示前 100 条明细"); break; }
            Details.Add(detail);
        }
        IsRunning = false;
        IsCancelling = false;
        OnPropertyChanged(nameof(HasDetails));
        OnPropertyChanged(nameof(HasOutputDirectory));
        OnPropertyChanged(nameof(IsCompletedSuccess));
        OnPropertyChanged(nameof(IsCompletedInterrupted));
        Changed?.Invoke();
        Changed = null;
        Finished?.Invoke(this, dirs);
    }
    public void Cancelled(string message) => Complete(message, [message], true, cancelled: true);
    public void Fail(string message) => Complete(message, [message], true);
}
