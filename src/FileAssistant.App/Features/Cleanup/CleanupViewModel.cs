using FileAssistant.App.Features.Tasks;
using FileAssistant.Core.Features.Cleanup;
using FileAssistant.Core.Features.CreateOrRename;
using FileAssistant.Core.Features.FileCollections;
using FileAssistant.Core.Settings;

namespace FileAssistant.App.Features.Cleanup;

public enum UninstallStep { None, Uninstall, Residue, Completed }

public sealed class CleanupViewModel(ICleanupService service, ProcessingJobsViewModel jobs)
{
    private CancellationTokenSource? cancellation;
    private ProcessingJob? activeJob;
    private Task active = Task.CompletedTask;
    internal Task PendingWork => active;
    private readonly List<(PathChange[] Changes, HashSet<string> Removed)> pendingPaths = [];
    public event EventHandler? Changed;
    public event EventHandler? FilesRequested;
    public event EventHandler<IReadOnlyList<string>>? FilesRemoved;

    internal void EmptyItemsRecycled(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        ApplyPathChanges([], paths);
        FilesRemoved?.Invoke(this, paths);
    }
    public event EventHandler? SoftwareChanged;
    public UninstallStep CurrentUninstallStep { get; private set; }
    internal static IEnumerable<InstalledSoftware> SortSoftware(IEnumerable<InstalledSoftware> rows, bool bySize, bool descending)
    {
        var names = StringComparer.CurrentCultureIgnoreCase;
        if (!bySize) return descending ? rows.OrderByDescending(row => row.Name, names) : rows.OrderBy(row => row.Name, names);
        return rows.OrderBy(row => row.EstimatedBytes <= 0)
            .ThenBy(row => descending ? -row.EstimatedBytes : row.EstimatedBytes).ThenBy(row => row.Name, names);
    }

    public InstalledSoftware[] Software { get; private set; } = [];
    public InstalledSoftware? SelectedSoftware { get; private set; }
    public string[] Paths { get; private set; } = [];
    public CleanupPlan? Plan { get; private set; }
    public DirectUninstallPlan? DirectPlan { get; private set; }
    public CleanupResidue[] Residues { get; private set; } = [];
    public CleanupResidue[] UnconfirmedResidues { get; private set; } = [];
    public CleanupLock[] Locks { get; private set; } = [];
    public CleanupResult[] Results { get; private set; } = [];
    public string[] Warnings { get; private set; } = [];
    public string Message { get; private set; } = "选择要卸载的软件，或切换到文件粉碎。";
    public string ProgressText { get; private set; } = "";
    public bool IsBusy => cancellation is not null;
    public bool IsCancelling => cancellation?.IsCancellationRequested == true;
    public bool HasLoaded { get; private set; }
    public bool FilesMode { get; private set; }
    public bool ShowResidues { get; private set; }
    public bool Elevated { get; private set; }
    public bool TakeOwnership { get; private set; } = true;
    private CleanupMethod fileMethod = CleanupMethod.Recycle;
    private CleanupMethod residueMethod = CleanupMethod.Recycle;
    public CleanupMethod Method => FilesMode ? fileMethod : residueMethod;
    public bool BackupRegistry { get; private set; } = true;
    private bool customResidueMethod;
    private string[] lockPaths = [];
    private readonly HashSet<string> failedFilePaths = new(StringComparer.OrdinalIgnoreCase);
    private AppSettings? savedDefaults;
    public void ApplyDefaults(AppSettings? previous, AppSettings current)
    {
        savedDefaults = current;
        var nextResidue = current.PermanentDelete ? CleanupMethod.Permanent : CleanupMethod.Recycle;
        var changed = !customResidueMethod && residueMethod != nextResidue;
        if (changed)
        {
            residueMethod = nextResidue;
            if (!IsBusy && !FilesMode) Plan = null;
        }
        if (changed || BackupRegistry != current.BackupRegistry)
        {
            BackupRegistry = current.BackupRegistry;
            Notify();
        }
    }
    public bool SelectedIsInstalled => SelectedSoftware is { } selected && Software.Any(item => item.Id == selected.Id);
    public bool CanUninstall => !IsBusy && SelectedIsInstalled && SelectedSoftware?.CanUninstall == true;
    public bool CanOpenUninstallWizard => CanUninstall && SelectedSoftware?.CanOpenUninstallWizard == true;
    public bool CanDirectUninstall => !IsBusy && SelectedIsInstalled && SelectedSoftware?.CanDirectUninstall == true;
    public bool CanScanResidue => !IsBusy && SelectedSoftware is { IsProtected: false } && !SelectedIsInstalled;
    public bool CanRunFiles => !IsBusy && Plan?.Roots.Count > 0;
    public string[] FailedFilePaths => Paths
        .Where(path => failedFilePaths.Contains(path))
        .ToArray();
    public bool CanScheduleRebootDelete => !IsBusy && FilesMode && FailedFilePaths.Length > 0;

    private static bool IsPolicyProtectedIssue(string message) =>
        message.Contains("不能清理", StringComparison.Ordinal) ||
        message.Contains("不能直接清理", StringComparison.Ordinal) ||
        message.Contains("属于系统", StringComparison.Ordinal) ||
        message.Contains("由 Windows 管理", StringComparison.Ordinal) ||
        message.Contains("请选择本地磁盘", StringComparison.Ordinal) ||
        message.Contains("无法安全处理", StringComparison.Ordinal) ||
        message.Contains("路径经过链接", StringComparison.Ordinal) ||
        message.Contains("包含链接、云端占位", StringComparison.Ordinal) ||
        message.Contains("超过本次核对上限", StringComparison.Ordinal) ||
        message.Contains("已移动或不存在", StringComparison.Ordinal) ||
        message.Contains("已变化", StringComparison.Ordinal) ||
        message.Contains("被替换", StringComparison.Ordinal) ||
        message.Contains("硬链接", StringComparison.Ordinal);

    private void SyncFailedPathsWithCurrent() => failedFilePaths.IntersectWith(Paths);

    public void SetMode(bool files)
    {
        if (IsBusy) return;
        if (FilesMode != files)
        {
            FilesMode = files;
            Message = files
                ? Paths.Length == 0 ? "拖入文件或文件夹开始。" : $"清单中有 {Paths.Length:N0} 个目标，请核对选择和处理方式。"
                : ShowResidues
                    ? Residues.Length == 0 ? "本次候选残留已处理完，或未发现可清理的残留。" : $"保留 {Residues.Length:N0} 项候选残留，请逐项核对后选择。"
                    : SoftwareSelectionHint;
        }
        Notify();
    }
    public void BackToSoftware()
    {
        if (IsBusy) return;
        ShowResidues = false; DirectPlan = null; UnconfirmedResidues = []; Locks = []; lockPaths = [];
        Message = SoftwareSelectionHint;
        Notify();
    }
    public void ClearSoftwareSelection() { if (IsBusy) return; SelectedSoftware = null; Residues = []; BackToSoftware(); }
    public void SelectSoftware(InstalledSoftware? software)
    {
        if (IsBusy || software is null || SelectedSoftware?.Id == software.Id) return;
        if (SelectedSoftware is not null) ResetBatchDefaults();
        SelectedSoftware = software; Residues = []; UnconfirmedResidues = []; Results = []; Warnings = []; Locks = []; lockPaths = []; ShowResidues = false; DirectPlan = null;
        Message = SoftwareSelectionHint;
        Notify();
    }
    public string SoftwareSelectionHint => SelectedSoftware is not { } software ? "选择要卸载的软件。"
        : software.IsProtected ? "此软件受保护，不能在这里卸载。"
        : software.CanDirectUninstall ? "双击卸载并清理注册表。"
        : software.CanUninstall ? "无法确认此软件可独立移除。可在「官方卸载方式」中手动选择。"
        : "未找到可独立移除的安装目录或可用的卸载入口。";
    public void SetOptions(CleanupMethod method, bool elevated, bool? takeOwnership = null)
    {
        var nextOwnership = takeOwnership ?? TakeOwnership;
        var current = FilesMode ? fileMethod : residueMethod;
        if (IsBusy || (current == method && Elevated == elevated && TakeOwnership == nextOwnership)) return;
        if (FilesMode)
        {
            fileMethod = method;
        }
        else
        {
            var safeResidue = method is CleanupMethod.Permanent ? CleanupMethod.Permanent : CleanupMethod.Recycle;
            if (residueMethod != safeResidue) customResidueMethod = true;
            residueMethod = safeResidue;
        }
        Elevated = elevated; TakeOwnership = nextOwnership; Plan = null; Locks = [];
        Message = !FilesMode && ShowResidues ? "处理方式已变化，请核对勾选的残留后再执行。" : "处理方式已更新，点击执行后确认目标。";
        Notify();
    }
    private readonly HashSet<string> uncheckedPaths = new(StringComparer.OrdinalIgnoreCase);
    internal bool IsChecked(string path) => !uncheckedPaths.Contains(path);

    internal void SetChecked(string path, bool value)
    {
        if (value) uncheckedPaths.Remove(path);
        else uncheckedPaths.Add(path);
    }

    private void RemapUnchecked(IReadOnlyList<PathChange> changes, IReadOnlySet<string> removed)
    {
        var mapped = Remap(uncheckedPaths.ToArray(), changes, removed);
        uncheckedPaths.Clear();
        uncheckedPaths.UnionWith(mapped);
    }

    public void AddPaths(IEnumerable<string> paths, bool navigate = false)
    {
        if (IsBusy) { Message = "当前操作结束后再加入文件。"; Notify(); return; }
        var combined = Paths.Concat(paths.Select(path => path.Trim().Trim('"')).Where(path => path.Length > 0))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(501).ToArray();
        if (combined.Length > 500) { Message = "一次最多加入 500 个目标，请分批添加。"; Notify(); return; }
        FilesMode = true;
        Paths = combined; Plan = null; Locks = []; Results = []; Warnings = [];
        Message = Paths.Length == 0 ? "拖入文件或文件夹开始。" : $"已加入 {Paths.Length:N0} 个目标，选择处理方式后即可执行。";
        Notify(); if (navigate) FilesRequested?.Invoke(this, EventArgs.Empty);
    }
    public void ApplyPathChanges(IReadOnlyList<PathChange> changes, IReadOnlyList<string>? removed = null)
    {
        if (Paths.Length == 0 || changes.Count == 0 && removed is not { Count: > 0 }) return;
        var deleted = (removed ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var current = Paths;
        foreach (var pending in pendingPaths) current = Remap(current, pending.Changes, pending.Removed);
        var mapped = Remap(current, changes, deleted);
        var roots = current.ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Renaming or removing a child also invalidates a prepared recursive deletion of its parent.
        if (current.SequenceEqual(mapped, StringComparer.Ordinal) &&
            !changes.Any(change => FileCollection.IsRemoved(change.Before, roots) || FileCollection.IsRemoved(change.After, roots)) &&
            !deleted.Any(path => FileCollection.IsRemoved(path, roots))) return;
        Plan = null; Locks = [];
        if (IsBusy)
        {
            pendingPaths.Add((changes.ToArray(), deleted));
            return;
        }
        var remappedFailed = Remap(failedFilePaths.ToArray(), changes, deleted);
        failedFilePaths.Clear();
        failedFilePaths.UnionWith(remappedFailed);
        RemapUnchecked(changes, deleted);
        Paths = mapped;
        SyncFailedPathsWithCurrent();
        if (FilesMode) Message = PathChangeHint;
        Notify();
    }

    private static string[] Remap(string[] paths, IReadOnlyList<PathChange> changes, IReadOnlySet<string> deleted) =>
        paths.Select(path => NamingRulesEngine.MapPath(path, changes)).Where(path => !FileCollection.IsRemoved(path, deleted))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    private string PathChangeHint => Paths.Length == 0 ? "清理目标已移出清单。" : $"清理目标的路径已变化，请重新核对 {Paths.Length:N0} 个目标。";

    private void ResetBatchDefaults()
    {
        if (savedDefaults is not null)
        {
            customResidueMethod = false;
            residueMethod = savedDefaults.PermanentDelete ? CleanupMethod.Permanent : CleanupMethod.Recycle;
        }
    }
    public void RemovePaths(IEnumerable<string> paths)
    {
        if (IsBusy) return;
        var remove = paths.ToHashSet(StringComparer.OrdinalIgnoreCase); Paths = Paths.Where(path => !remove.Contains(path)).ToArray();
        uncheckedPaths.ExceptWith(remove);
        SyncFailedPathsWithCurrent();
        Plan = null; Locks = []; Results = []; Warnings = []; Message = "已移出清单，磁盘文件未改变。"; Notify();
    }
    public Task LoadSoftwareAsync(bool preserveResult = false) => Start(new(CleanupOperation.ListSoftware), false, "读取软件", response =>
    {
        Software = response.Software; HasLoaded = true;
        if (SelectedSoftware is { } selected && Software.FirstOrDefault(item => item.Id == selected.Id) is { } fresh)
        { SelectedSoftware = fresh; Residues = []; ShowResidues = false; DirectPlan = null; }
        Message = $"{Software.Length:N0} 个已登记软件 · 大小来自安装登记，可能不完整。";
    }, preserveResult);
    public Task UninstallAsync(bool quiet = false)
    {
        if (!CanUninstall || (quiet ? SelectedSoftware?.CanUninstallQuietly != true : !CanOpenUninstallWizard)) return active;
        var selected = SelectedSoftware!;
        return Start(new(CleanupOperation.UninstallSoftware) { Software = selected, QuietUninstall = quiet }, false, "卸载软件", response =>
        {
            if (response.SoftwareRegistrationRemoved || response.Results.Any(item => item.Status == CleanupStatus.Succeeded))
                Software = Software.Where(item => item.Id != selected.Id).ToArray();
            if (response.Results is [var result]) Message = result.Message;
            SoftwareChanged?.Invoke(this, EventArgs.Empty);
        });
    }
    public Task ScanResidueAsync()
    {
        if (!CanScanResidue) return active;
        return Start(new(CleanupOperation.ScanResidue) { Software = SelectedSoftware }, false, "检查残留", response =>
        {
            Residues = response.Residues; ShowResidues = true;
            Message = Residues.Length == 0 ? "未发现可供清理的残留；可查看详情了解跳过的范围。" : $"发现 {Residues.Length:N0} 项候选残留。逐项核对后选择，个人数据也可能包含在内。";
        });
    }
    public Task PlanDirectUninstallAsync()
    {
        if (!CanDirectUninstall) return active;
        UnconfirmedResidues = [];
        DirectPlan = null;
        ShowResidues = false;
        return Start(new(CleanupOperation.PlanDirectUninstall) { Software = SelectedSoftware }, false, "核对自主卸载", response =>
        {
            if (response.DirectPlan is not { } plan) return;
            DirectPlan = plan;
            bool Eligible(CleanupResidue item) => item.SoftwareId == SelectedSoftware?.Id &&
                (item.Confidence >= 5 || item.AutoCleanRegistry && item.Kind is ResidueKind.RegistryKey or ResidueKind.RegistryValue);
            Residues = response.Residues.Where(Eligible).ToArray();
            UnconfirmedResidues = [.. response.UnconfirmedResidues, .. response.Residues.Where(item => !Eligible(item))];
            ShowResidues = true;
            Message = $"安装目录：{plan.InstallPath}\n软件卸载登记将一并移除并备份。可勾选关联残留。";
        });
    }
    public Task RunDirectUninstallAsync(CleanupResidue[] selected, CleanupMethod method = CleanupMethod.Recycle)
    {
        if (!CanDirectUninstall || !ShowResidues || DirectPlan is not { } plan || selected.Any(item => !Residues.Contains(item)))
            return active;
        var software = SelectedSoftware!;
        bool elevated = Elevated || RequiresElevation(plan.Registration) || selected.Any(RequiresElevation);
        DirectPlan = null;
        ShowResidues = false;
        return Start(new(CleanupOperation.RunDirectUninstall)
        {
            Software = software, DirectPlan = plan, Residues = selected, Method = method
        }, elevated, "自主卸载", response =>
        {
            if (response.SoftwareRegistrationRemoved)
                Software = Software.Where(item => item.Id != software.Id).ToArray();
            var incomplete = response.Results.Count(result => result.Status != CleanupStatus.Succeeded);
            var registry = selected.Where(item => item.Kind is ResidueKind.RegistryKey or ResidueKind.RegistryValue)
                .Count(item => response.Results.Any(result => result.ItemId == item.Id && result.Status == CleanupStatus.Succeeded));
            Message = response.SoftwareRegistrationRemoved
                ? incomplete == 0 ? $"已卸载，已清理 {registry + 1} 项注册表记录。" : $"软件登记已移除，另有 {incomplete:N0} 项需要核对。"
                : response.Results.FirstOrDefault(result => result.Status != CleanupStatus.Succeeded)?.Message ?? "软件登记仍在，请查看详情。";
            SoftwareChanged?.Invoke(this, EventArgs.Empty);
        });

        static bool RequiresElevation(CleanupResidue residue) =>
            residue.Path.StartsWith(@"HKEY_LOCAL_MACHINE\", StringComparison.OrdinalIgnoreCase);
    }
    public Task RemoveResidueAsync(CleanupResidue[] selected)
    {
        if (FilesMode || !CanScanResidue || !ShowResidues || DirectPlan is not null ||
            selected.Length == 0 || selected.Any(item => !Residues.Contains(item) || item.SoftwareId != SelectedSoftware?.Id)) return active;
        return Start(new(CleanupOperation.RemoveResidue) { Residues = selected, Method = Method, BackupRegistry = BackupRegistry }, Elevated, "清理残留", response =>
        {
            var removed = response.Results.Where(result => result.Status == CleanupStatus.Succeeded && result.ItemId is not null).Select(result => result.ItemId).ToHashSet();
            Residues = Residues.Where(item => !removed.Contains(item.Id)).ToArray();
            ShowResidues = true;
            if (Residues.Length == 0) Message += "已处理完本次候选。";
            else Message += "未勾选及未完成的项目已保留；内容变化或部分删除后请重新检查残留。";
        });
    }
    public Task PlanAsync(IReadOnlyList<string>? targets = null)
    {
        if (IsBusy || Paths.Length == 0) return active;
        Plan = null;
        var requested = targets is null ? Paths : targets.Where(path => Paths.Contains(path, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (requested.Length == 0) { Notify(); return Task.CompletedTask; }
        return Start(new(CleanupOperation.PlanFiles) { Paths = requested }, Elevated, "正在准备处理目标", response =>
        {
            Plan = response.Plan; Locks = [];
            failedFilePaths.ExceptWith(requested);
            if (Plan is not null)
            {
                foreach (var issue in Plan.Issues)
                    if (!IsPolicyProtectedIssue(issue.Message) && Paths.Contains(issue.Path, StringComparer.OrdinalIgnoreCase))
                        failedFilePaths.Add(issue.Path);
            }
            SyncFailedPathsWithCurrent();
            Message = Plan is null ? "无法准备目标，请重试。" : $"可处理 {Plan.Roots.Count:N0} 个目标 · {Plan.Issues.Count:N0} 个无法处理，可查看详情。";
        });
    }
    public Task RunFilesAsync()
    {
        if (!CanRunFiles) return active;
        var plan = Plan; Plan = null;
        var method = fileMethod;
        var title = method switch
        {
            CleanupMethod.Recycle => "移入回收站",
            CleanupMethod.ShredQuick => "文件粉碎（快速）",
            CleanupMethod.ShredStandard => "文件粉碎（标准）",
            _ => "永久删除"
        };
        return Start(new(CleanupOperation.RunFiles) { Plan = plan, Method = method, TakeOwnership = TakeOwnership }, Elevated, title, response =>
        {
            Locks = [];
            var completed = response.Results.Where(item => item.Status == CleanupStatus.Succeeded).Select(item => item.Path).ToArray();
            Paths = Paths.Where(path => !completed.Any(root => path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(root.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))).ToArray();
            uncheckedPaths.IntersectWith(Paths);
            foreach (var item in response.Results)
            {
                if (item.Status is CleanupStatus.Failed or CleanupStatus.Partial && !IsPolicyProtectedIssue(item.Message))
                    failedFilePaths.Add(item.Path);
            }
            if (plan is not null)
            {
                foreach (var issue in plan.Issues)
                    if (!IsPolicyProtectedIssue(issue.Message))
                        failedFilePaths.Add(issue.Path);
            }
            SyncFailedPathsWithCurrent();
        });
    }
    public Task ScheduleRebootDeleteAsync(IReadOnlyList<string>? targets = null)
    {
        if (IsBusy) return active;
        if (!CanScheduleRebootDelete) return Task.CompletedTask;
        var requested = (targets ?? FailedFilePaths)
            .Where(path => failedFilePaths.Contains(path) && Paths.Contains(path, StringComparer.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (requested.Length == 0) return Task.CompletedTask;
        Plan = null;
        return Start(new(CleanupOperation.ScheduleRebootDelete) { Paths = requested }, elevated: true, "登记重启时删除", response =>
        {
            var scheduledPaths = response.Results.Where(r => r.Status == CleanupStatus.NeedsAttention).Select(r => r.Path).ToArray();
            foreach (var p in scheduledPaths) failedFilePaths.Remove(p);
            var scheduled = scheduledPaths.Length;
            if (scheduled > 0) Message = $"已将 {scheduled:N0} 项登记在下次重启系统时删除。";
        });
    }
    public Task CloseLocksAsync(CleanupLock[] selected, bool terminate)
    {
        if (selected.Length == 0 || selected.Any(item => !item.CanClose || !Locks.Contains(item))) return active;
        Plan = null;
        var targets = lockPaths.Length > 0 ? lockPaths : Paths;
        return Start(new(CleanupOperation.CloseLocks) { Paths = targets, Locks = selected, Terminate = terminate }, Elevated,
            terminate ? "结束占用进程" : "关闭占用程序", _ => { Locks = []; lockPaths = []; });
    }
    public void Feedback(string message) { Message = message; Notify(); }
    public void Cancel() => activeJob?.Cancel();
    public async Task StopAsync() { Cancel(); await active; }
    private Task Start(CleanupRequest request, bool elevated, string name, Action<CleanupResponse> apply, bool preserveResult = false)
    {
        if (IsBusy) return active;
        return active = RunAsync(request, elevated, name, apply, preserveResult);
    }
    private async Task RunAsync(CleanupRequest request, bool elevated, string name, Action<CleanupResponse> apply, bool preserveResult)
    {
        using var source = new CancellationTokenSource(); cancellation = source;
        if (!preserveResult) { Results = []; Warnings = []; }
        CurrentUninstallStep = request.Operation switch
        {
            CleanupOperation.UninstallSoftware or CleanupOperation.PlanDirectUninstall or CleanupOperation.RunDirectUninstall => UninstallStep.Uninstall,
            CleanupOperation.ScanResidue or CleanupOperation.RemoveResidue => UninstallStep.Residue,
            _ => UninstallStep.None
        };
        if (request.Operation is CleanupOperation.ScanResidue or CleanupOperation.RemoveResidue) { Locks = []; lockPaths = []; }
        ProgressText = name; Message = "";
        var batch = request.Operation is CleanupOperation.UninstallSoftware or CleanupOperation.RunDirectUninstall or CleanupOperation.RemoveResidue or CleanupOperation.RunFiles;
        var job = activeJob = jobs.Start(() => { source.Cancel(); Notify(); }, name, batch, "cleanup"); Notify();
        try
        {
            var progress = new Progress<CleanupProgress>(value =>
            {
                if (!ReferenceEquals(cancellation, source) || source.IsCancellationRequested) return;
                ProgressText = value.Stage + (value.Total > 0 ? $" · {value.Completed}/{value.Total}" : "");
                job.Update(new(value.Completed, value.Total, ProgressText)); Notify();
            });
            using var slot = await jobs.Slots.EnterAsync(source.Token);
            if (pendingPaths.Count > 0 && request.Operation is CleanupOperation.PlanFiles or CleanupOperation.CloseLocks)
            { job.Complete("路径已变化，请重新检查。", [], false); return; }
            var response = await service.RunAsync(request, elevated, progress, source.Token);
            if (pendingPaths.Count > 0 && request.Operation == CleanupOperation.PlanFiles)
            { job.Complete("已忽略旧路径的检查结果。", [], false); return; }
            if (!preserveResult) { Results = response.Results; Warnings = response.Warnings; }
            IEnumerable<string> Details()
            {
                foreach (var item in response.Results)
                    if (item.Status != CleanupStatus.Succeeded) yield return item.Path + "：" + item.Message;
                foreach (var warning in preserveResult ? response.Warnings : Warnings) yield return warning;
                foreach (var item in response.Results)
                    if (item.Status == CleanupStatus.Succeeded) yield return item.Path + "：" + item.Message;
            }
            if (response.Error.Length > 0)
            {
                Message = response.Error;
                job.Complete(Message, Details().Prepend(Message), true, cancelled: response.Cancelled);
                return;
            }
            var removed = response.Results.SelectMany(item => item.RemovedPaths).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (removed.Length > 0) FilesRemoved?.Invoke(this, removed);
            Message = response.Cancelled ? "操作已停止，请核对实际结果。" : response.Results.Length > 0
                ? $"完成 {response.Results.Count(item => item.Status == CleanupStatus.Succeeded)} 项 · 需查看 {response.Results.Count(item => item.Status != CleanupStatus.Succeeded)} 项。" : "操作完成。";
            if (!response.Cancelled) apply(response);
            var failedPaths = request.Operation == CleanupOperation.PlanFiles
                ? response.Plan?.Issues.Select(item => item.Path).ToArray() ?? []
                : request.Operation == CleanupOperation.RunFiles
                    ? Results.Where(item => item.Status is CleanupStatus.Failed or CleanupStatus.Partial).Select(item => item.Path)
                        .Concat(request.Plan?.Issues.Select(item => item.Path) ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                : request.Operation == CleanupOperation.RunDirectUninstall && request.DirectPlan?.InstallDirectory is { } install
                    && Results.Any(item => item.Status is CleanupStatus.Failed or CleanupStatus.Partial && item.Path.Equals(install.Path, StringComparison.OrdinalIgnoreCase))
                    ? [install.Path] : [];
            if (request.Operation is CleanupOperation.RemoveResidue or CleanupOperation.RunDirectUninstall)
            {
                var files = request.Residues.Where(item => item.Kind is ResidueKind.File or ResidueKind.Directory);
                var failed = Results.Where(item => item.Status is CleanupStatus.Failed or CleanupStatus.Partial).ToArray();
                var failedIds = failed.Select(item => item.ItemId).OfType<string>().ToHashSet(StringComparer.Ordinal);
                var failedNames = failed.Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                failedPaths = failedPaths.Concat(files.Where(item => failedIds.Contains(item.Id) || failedNames.Contains(item.Path))
                    .Select(item => item.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }
            if (request.Operation == CleanupOperation.RunFiles && request.Plan is { Issues.Count: > 0 } reviewed)
            {
                Warnings = [.. Warnings, .. reviewed.Issues.Select(item => item.Path + "：" + item.Message)];
                Message += $"另有 {reviewed.Issues.Count} 项未执行，已保留。";
            }
            if (!response.Cancelled && !source.IsCancellationRequested && failedPaths.Length > 0 && pendingPaths.Count == 0)
            {
                ProgressText = "正在查找无法处理的原因…"; Notify();
                try
                {
                    var diagnosis = await service.RunAsync(new(CleanupOperation.FindLocks) { Paths = failedPaths }, elevated, progress, source.Token);
                    if (pendingPaths.Count == 0)
                    {
                        Locks = diagnosis.Locks;
                        lockPaths = Locks.Length > 0 ? failedPaths : [];
                        Warnings = Warnings.Concat(diagnosis.Warnings).Concat(diagnosis.Error.Length > 0 ? new[] { diagnosis.Error } : []).ToArray();
                        if (Locks.Length > 0) Message += $"有 {Locks.Length} 个程序正在占用，保存工作后可关闭并重试。";
                    }
                }
                catch (OperationCanceledException) { Message += "已停止查找占用，处理结果已保留。"; }
                catch (Exception error) { Warnings = [.. Warnings, "无法查询占用：" + error.Message]; }
            }
            var interrupted = response.Cancelled || response.Results.Any(item => item.Status is CleanupStatus.Cancelled or CleanupStatus.Failed or CleanupStatus.Partial or CleanupStatus.NeedsAttention ||
                request.Operation is CleanupOperation.UninstallSoftware or CleanupOperation.RunDirectUninstall && item.Status != CleanupStatus.Succeeded);
            if (!interrupted && CurrentUninstallStep != UninstallStep.None && request.Operation != CleanupOperation.PlanDirectUninstall)
                CurrentUninstallStep = UninstallStep.Completed;
            job.Complete(Message, Details(), interrupted, cancelled: response.Cancelled,
                hasSuccess: response.Results.Any(item => item.Status is CleanupStatus.Succeeded or CleanupStatus.Partial));
        }
        catch (OperationCanceledException) { Message = "操作已停止，请核对实际结果。"; job.Cancelled(Message); }
        catch (Exception error) { Message = error.Message; job.Fail(Message); }
        finally
        {
            if (request.Operation == CleanupOperation.PlanFiles && source.IsCancellationRequested) Plan = null;
            if (pendingPaths.Count > 0)
            {
                foreach (var pending in pendingPaths)
                {
                    RemapUnchecked(pending.Changes, pending.Removed);
                    Paths = Remap(Paths, pending.Changes, pending.Removed);
                    var remappedFailed = Remap(failedFilePaths.ToArray(), pending.Changes, pending.Removed);
                    failedFilePaths.Clear();
                    failedFilePaths.UnionWith(remappedFailed);
                }
                pendingPaths.Clear();
                SyncFailedPathsWithCurrent();
                Plan = null; Locks = [];
                if (FilesMode) Message = request.Operation == CleanupOperation.PlanFiles ? PathChangeHint : (Message + " " + PathChangeHint).Trim();
            }
            activeJob = null; cancellation = null; ProgressText = ""; Notify();
        }
    }
    private void Notify() => Changed?.Invoke(this, EventArgs.Empty);
}
