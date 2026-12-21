using FileAssistant.App.Controls;
using FileAssistant.App.Features.Tasks;
using FileAssistant.Core.Engines;
using FileAssistant.Core.Features.CreateOrRename;
using FileAssistant.Core.Features.Organize;
using FileAssistant.Core.Presets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FileAssistant.App.Features.Settings.InterfaceText;

namespace FileAssistant.App.Features.Presets;

internal static class PresetRunDialog
{
    internal static string Label(BatchStep step) => step.Rename != null ? Get("改名", "Rename") :
        step.Convert is { } conversion ? Get("转换", "Convert") + " · " + conversion.Target :
        step.Copy?.Operation == CopyOperation.Move ? Get("移动", "Move") : Get("复制整理", "Copy & organize");

    internal static async Task ShowAsync(FrameworkElement owner, BatchPreset preset, IReadOnlyList<string> inputs)
    {
        preset.Validate();
        var list = new ListView { SelectionMode = ListViewSelectionMode.None };
        var view = new FileToolDialog(owner, Get("预设目标预览", "Preview preset targets"), list);
        var heading = new TextBlock { TextWrapping = TextWrapping.Wrap };
        view.Header.Children.Add(heading);
        var execute = new Button { Style = FileToolDialog.PrimaryStyle };
        var conflicts = new Button { Content = Get("同名自动编号并重新预览", "Renumber conflicts and preview again") };
        var cancel = new Button { Content = Get("取消", "Cancel") };
        view.Footer.Children.Add(FileToolDialog.Row(execute, conflicts, cancel));
        var planner = new BatchPlanner(App.NamingService, App.FileProcessing, App.CopyService);
        int index = 0;
        var step = preset.Steps[0];
        BatchPreview? preview = null;
        CancellationTokenSource? active = null;
        bool running = false, closed = false;
        var previous = "";
        void Busy()
        {
            execute.IsEnabled = false;
            conflicts.Visibility = Visibility.Collapsed;
            cancel.Visibility = Visibility.Visible;
        }
        view.Dialog.Closing += (_, args) =>
        {
            if (running) { args.Cancel = true; return; }
            closed = true;
            active?.Cancel();
        };
        cancel.Click += (_, _) => active?.Cancel();
        async Task PreviewAsync()
        {
            Busy();
            preview = null;
            using var source = new CancellationTokenSource();
            active = source;
            heading.Text = $"{preset.Name}   ·   {index + 1}/{preset.Steps.Count}   ·   {Label(step)}";
            view.Status.Text = previous + Get("正在预览…", "Preparing preview…");
            var job = App.Jobs.Start(source.Cancel, Get("预设预览", "Preset preview"), false, "workspace");
            job.ReportScan(heading.Text);
            try
            {
                var result = await Task.Run(() => planner.PreviewAsync(step, inputs, source.Token), source.Token);
                source.Token.ThrowIfCancellationRequested();
                var ready = result.Targets.Count(t => t.Ready);
                var overwrite = result.Targets.Count(t => t.Overwrite);
                var skipped = result.Targets.Count - ready;
                list.ItemTemplate = (DataTemplate)Application.Current.Resources["FileToolTargetTemplate"];
                list.ItemsSource = result.Targets.Select(t => new FileToolTarget(
                    t.Source + (t.Issue == null ? "" : "\n" + WorkspaceLocalization.Translate(t.Issue)) +
                    (t.Ready ? "" : "\n" + Get("不执行 · ", "Not scheduled · ") + t.Target),
                    t.Ready ? (t.Overwrite ? Get("覆盖 → ", "Overwrite → ") : "→ ") + t.Target : "")).ToArray();
                var summary = Get($"待执行 {ready} 项，覆盖 {overwrite} 项，未排入 {skipped} 项", $"{ready} ready, {overwrite} overwrites, {skipped} not scheduled");
                view.Status.Text = previous + summary;
                conflicts.Visibility = result.Copy?.PendingCount > 0 ? Visibility.Visible : Visibility.Collapsed;
                execute.Content = overwrite > 0 ? Get("确认执行并覆盖", "Confirm and overwrite") : Get("确认执行", "Confirm") + " · " + Label(step);
                execute.IsEnabled = result.CanRun;
                preview = result;
                job.Complete(summary, [], !result.CanRun);
            }
            catch (OperationCanceledException) { job.Cancelled(view.Status.Text = previous + Get("已取消", "Cancelled")); }
            catch (Exception error)
            {
                job.Fail(view.Status.Text = previous + (error is InvalidDataException ?
                    Get("输入与预设不兼容，请检查文件类型和输出参数。", "Incompatible inputs. Check file types and output settings.") : error.Message));
            }
            finally { active = null; cancel.Visibility = Visibility.Collapsed; }
        }
        conflicts.Click += async (_, _) =>
        {
            step = step with { Copy = step.Copy! with { Conflict = CopyConflictPolicy.Number } };
            await PreviewAsync();
        };
        execute.Click += async (_, _) =>
        {
            if (active != null || preview is not { CanRun: true } plan) return;
            preview = null;
            Busy();
            running = true;
            using var source = new CancellationTokenSource();
            active = source;
            var job = App.Jobs.Start(source.Cancel, preset.Name + " · " + Label(step), false,
                step.Copy != null ? "organize" : step.Convert != null ? "convert" : "naming");
            job.RequiresShutdownWait = true;
            view.Status.Text = Get("正在执行…", "Running…");
            try
            {
                var result = await ExecuteConfirmedAsync(plan, job, source.Token);
                var summary = Get($"第 {index + 1} 步 · 成功 {result.Paths.Length} 项，未完成 {result.Errors.Length} 项",
                    $"Step {index + 1} · {result.Paths.Length} succeeded, {result.Errors.Length} incomplete");
                var cancelled = source.IsCancellationRequested || result.Cancelled;
                if (cancelled) summary += Get(" · 已取消", " · Cancelled");
                job.Complete(summary, result.Errors.Concat(result.Paths), cancelled || result.Errors.Length != 0, cancelled: cancelled,
                    hasSuccess: result.Paths.Length != 0);
                view.Status.Text = previous + summary;
                list.ItemTemplate = FileToolDialog.EntryTemplate;
                list.ItemsSource = result.Errors.Concat(result.Paths).ToArray();
                if (cancelled || result.Paths.Length == 0 || index + 1 == preset.Steps.Count) return;
                previous = summary + "\n";
                inputs = result.Paths;
                step = preset.Steps[++index];
            }
            catch (OperationCanceledException) { job.Cancelled(view.Status.Text = Get("已取消", "Cancelled")); return; }
            catch (Exception error) { job.Fail(view.Status.Text = error.Message); return; }
            finally { running = false; active = null; cancel.Visibility = Visibility.Collapsed; }
            if (!closed) await PreviewAsync();
        };
        Busy();
        view.Dialog.Opened += async (_, _) => await PreviewAsync();
        await view.Dialog.ShowAsync();
    }

    private sealed record Result(string[] Paths, string[] Errors, bool Cancelled);

    private static async Task<Result> ExecuteConfirmedAsync(BatchPreview preview, ProcessingJob job, CancellationToken token)
    {
        var progress = job.CreateProgress();
        if (preview.Convert is { } conversion)
        {
            var report = await App.FileProcessing.ConvertAsync(conversion, progress, token);
            App.Outputs.Add(job.Id, job.Name, report.Outputs);
            return new(report.Outputs.Select(o => o.FullPath).ToArray(),
                report.Items.Where(i => i.Output == null).Select(i => i.Item.SourceLabel + " · " + WorkspaceLocalization.Translate(i.Message)).ToArray(), report.Cancelled);
        }

        using var slot = await App.Jobs.Slots.EnterAsync(token);
        if (preview.Rename is { } rename)
        {
            var report = await App.NamingService.ExecuteAsync(rename, progress, token);
            App.PresetPathsChanged(report.Changes);
            if (App.LoadedNaming is { } naming) await naming.RefreshRecoveriesCommand.ExecuteAsync(null);
            return new(report.Items.Where(i => i.Outcome == NamingOutcome.Success && i.ActualPath != null).Select(i => i.ActualPath!).ToArray(),
                report.Items.Where(i => i.Outcome != NamingOutcome.Success).Select(i => i.Description).ToArray(), report.Cancelled);
        }
        var copy = await App.CopyService.ExecuteAsync(preview.Copy!, progress, token);
        App.PresetPathsChanged(copy.Changes);
        App.Outputs.Add(job.Id, job.Name, copy.Outputs);
        if (App.LoadedCopy is { } model) await model.RefreshRecoveriesCommand.ExecuteAsync(null);
        return new(copy.Outputs.Select(o => o.FullPath).ToArray(),
            copy.Items.Where(i => i.Outcome != CopyOutcome.Success).Select(i => i.Description).ToArray(), copy.Cancelled);
    }
}
