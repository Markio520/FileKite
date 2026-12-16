using System.Text.Json;

namespace FileAssistant.McpServer;

internal delegate IWorkbenchWindow WindowFactory(
    Func<string, JsonElement, CancellationToken, Task<object>> call,
    Func<JsonElement, CancellationToken, Task<object>> submit, Action closed);

internal sealed class WindowSession : IDisposable
{
    private sealed record View(string Id, TaskCompletionSource<object> Reply, bool Waiting);
    private readonly ToolService tools;
    private readonly IWorkbenchWindow window;
    private readonly SelectionInbox inbox;
    private readonly SemaphoreSlim showing = new(1);
    private readonly object gate = new();
    private View? current;
    private TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string ClientName { get; }

    public WindowSession(string clientName, ToolService tools, WindowFactory factory)
    {
        ClientName = clientName;
        this.tools = tools;
        inbox = new(tools.Profile, clientName, Id);
        window = factory(tools.CallLocalAsync, SubmitAsync, Closed);
        closed.TrySetResult();
    }

    public object Recover(JsonElement args) =>
        inbox.Read(ToolService.OptionalString(args, "sessionId"), ToolService.OptionalString(args, "selectionId"));

    public WorkbenchLocation? CurrentLocation => window.Location;
    public bool WindowOpen => window.IsOpen;

    public async Task<object> OpenAsync(Func<string, Task<object>> initial, Action<string>? progress, CancellationToken token, bool wait = true)
    {
        var view = NewView(wait);
        using var done = new CancellationTokenSource();
        progress?.Invoke("Opening FileKite. Recovery session: " + Id);
        var heartbeat = progress == null ? Task.CompletedTask : Heartbeat(progress, done.Token);
        try
        {
            await showing.WaitAsync(token);
            try
            {
                var model = await initial(view.Id);
                // Publish the view under the host lock. An old window's close must not
                // clear the next view as its replacement is being opened.
                await window.ShowAsync(model, () =>
                {
                    lock (gate)
                    {
                        current?.Reply.TrySetResult(ViewEnded("superseded"));
                        current = view;
                        if (closed.Task.IsCompleted) closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    }
                }, token);
                if (!wait) return model;
            }
            catch
            {
                view.Reply.TrySetCanceled(token);
                // The client can disconnect during WebView startup. Keep its view valid for late submissions.
                // WindowHost reports its close while holding its own lock.
                if (!window.IsOpen)
                {
                    lock (gate)
                    {
                        if (current == view) current = null;
                        closed.TrySetResult();
                    }
                }
                throw;
            }
            finally { showing.Release(); }

            using var registration = token.Register(() => view.Reply.TrySetCanceled(token));
            return await view.Reply.Task;
        }
        finally
        {
            if (wait) window.EndWait(view.Id, view.Reply.Task.IsCompletedSuccessfully);
            await done.CancelAsync();
            await heartbeat;
        }
    }

    private static View NewView(bool wait) =>
        new(Guid.NewGuid().ToString("N"), new(TaskCreationOptions.RunContinuationsAsynchronously), wait);

    public async Task PushAsync(Func<string, bool, Task<object>> initial, CancellationToken token)
    {
        await showing.WaitAsync(token);
        try
        {
            View view;
            lock (gate) view = current ?? NewView(false);
            var model = await initial(view.Id, view.Waiting && !view.Reply.Task.IsCompleted);
            await window.RefreshAsync(model, () =>
            {
                lock (gate)
                {
                    current = view;
                    if (closed.Task.IsCompleted) closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }, token);
        }
        finally { showing.Release(); }
    }

    private async Task Heartbeat(Action<string> report, CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
                report("Waiting for your FileKite selection. Recovery session: " + Id);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private async Task<object> SubmitAsync(JsonElement input, CancellationToken token)
    {
        var viewId = McpSession.RequiredString(input, "viewId");
        View view;
        lock (gate)
            view = current is { } open && open.Id == viewId ? open : throw new InvalidOperationException("The workbench view changed. Review the current selection.");
        var command = McpSession.RequiredString(input, "command").Trim();
        var module = McpSession.RequiredString(input, "module");
        var action = ToolService.OptionalString(input, "suggestedNextAction") ?? "Assess the request using the attached local evidence.";
        var batchPlanId = ToolService.OptionalString(input, "batchPlanId");
        if (command.Length is 0 or > 8192 || !WorkbenchLocation.Modules.Contains(module) || action.Length > 4096)
            throw new ArgumentException("Invalid workbench command.");
        if (batchPlanId != null && !Guid.TryParseExact(batchPlanId, "N", out _))
            throw new ArgumentException("Invalid FileKite batch plan ID.");
        var paths = ToolService.GetPaths(input, "selectedPaths", allowEmpty: true).Select(ExplorerData.Normalize)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (paths.Sum(p => p.Length) > 32768) throw new ArgumentException("The selected paths are too long for a single command.");
        var evidence = paths.Length == 0 ? Array.Empty<object>() : await tools.InspectForCommandAsync(paths, token);
        var selectionId = Guid.NewGuid().ToString("N");
        var profile = tools.Profile;
        var payload = new
        {
            sessionId = Id, selectionId, command, module, selectedPaths = paths, evidence, suggestedNextAction = action, batchPlanId,
            profile.ProfileDirectory, profile.DefaultProfileDirectory, profile.ProfileMismatch
        };
        var json = JsonSerializer.Serialize(payload, McpSession.Json);
        lock (gate)
        {
            if (current != view) throw new InvalidOperationException("The workbench view changed. Review the current selection.");
            token.ThrowIfCancellationRequested();
            inbox.Save(selectionId, json);
            var delivered = view.Waiting && view.Reply.TrySetResult(payload);
            return new
            {
                accepted = true, delivered, sessionId = Id, selectionId,
                replyStatus = delivered ? "delivered" : "saved", requiresReconnect = view.Waiting,
                replyReason = delivered ? null : !view.Waiting ? "nonblocking_open" : view.Reply.Task.IsCanceled ? "request_cancelled" : "reply_already_delivered",
                profile.ProfileDirectory, profile.DefaultProfileDirectory, profile.ProfileMismatch
            };
        }
    }

    private object ViewEnded(string status)
    {
        var profile = tools.Profile;
        return new { status, sessionId = Id, profile.ProfileDirectory, profile.DefaultProfileDirectory, profile.ProfileMismatch };
    }

    private void Closed()
    {
        lock (gate)
        {
            current?.Reply.TrySetResult(ViewEnded("closed"));
            current = null;
            closed.TrySetResult();
        }
    }

    public Task WaitForCloseAsync() { lock (gate) return closed.Task; }

    public void Dispose()
    {
        window.Dispose();
        Closed();
    }
}
