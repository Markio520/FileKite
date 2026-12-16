using System.Runtime.Loader;
using System.Text.Json;

namespace FileAssistant.McpServer;

internal interface IWorkbenchWindow : IDisposable
{
    bool IsOpen { get; }
    WorkbenchLocation? Location => null;
    void EndWait(string id, bool delivered) { }
    Task RefreshAsync(object initial, Action opening, CancellationToken token) => IsOpen ? ShowAsync(initial, opening, token) : Task.CompletedTask;
    Task ShowAsync(object initial, Action opening, CancellationToken token = default);
}

internal sealed class WindowHost(string profile)
{
    private readonly object gate = new();
    private WindowShell? current;
    private Lease? owner;
    private string? viewId;
    private static readonly Lazy<bool> ControllerLoaded = new(() =>
    {
        AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, "Workbench", "Microsoft.Web.WebView2.Core.dll"));
        return true;
    });

    public IWorkbenchWindow Connect(Func<string, JsonElement, CancellationToken, Task<object>> call,
        Func<JsonElement, CancellationToken, Task<object>> submit, Action closed) => new Lease(this, call, submit, closed);

    private sealed class Lease(WindowHost host, Func<string, JsonElement, CancellationToken, Task<object>> call,
        Func<JsonElement, CancellationToken, Task<object>> submit, Action closed) : IWorkbenchWindow
    {
        public bool IsOpen { get { lock (host.gate) return host.current != null; } }
        public WorkbenchLocation? Location { get { lock (host.gate) return host.owner == this ? host.current?.Location : null; } }
        public Action Closed => closed;
        public void EndWait(string id, bool delivered)
        {
            lock (host.gate) if (host.owner == this && host.viewId == id) host.current?.EndWait(id, delivered);
        }
        public Task<object> Dispatch(JsonElement message, CancellationToken token) =>
            McpSession.RequiredString(message, "kind") switch
            {
                "tool" => call(McpSession.RequiredString(message, "name"), message.GetProperty("arguments"), token),
                "submit" => submit(message.GetProperty("selection"), token),
                _ => throw new ArgumentException("Unknown workbench operation.")
            };
        public Task ShowAsync(object model, Action opening, CancellationToken token = default) =>
            host.ShowAsync(this, model, opening, token, true);
        public Task RefreshAsync(object model, Action opening, CancellationToken token) =>
            host.ShowAsync(this, model, opening, token, false);
        public void Dispose()
        {
            lock (host.gate) if (host.owner == this) host.current?.Close();
        }
    }

    private Task ShowAsync(Lease lease, object initial, Action opening, CancellationToken token, bool allowOpen)
    {
        token.ThrowIfCancellationRequested();
        var data = JsonSerializer.SerializeToElement(initial, McpSession.Json);
        lock (gate)
        {
            if (current == null && !allowOpen) return Task.CompletedTask;
            _ = ControllerLoaded.Value;
            if (owner != lease) owner?.Closed();
            owner = lease;
            viewId = McpSession.RequiredString(data, "viewId");
            opening();
            if (current == null)
            {
                current = new WindowShell(profile, Dispatch, Finished);
                current.Start(data);
            }
            else current.Refresh(data, activate: allowOpen);
            return current.Ready.WaitAsync(token);
        }
    }

    private async Task<object> Dispatch(JsonElement message, CancellationToken token)
    {
        Lease selected;
        lock (gate)
        {
            if (owner == null || viewId != McpSession.RequiredString(message, "viewId"))
                throw new InvalidOperationException("The displayed session changed. Review the current view.");
            selected = owner;
        }
        return new { result = await selected.Dispatch(message, token).ConfigureAwait(false) };
    }

    private void Finished(WindowShell window)
    {
        lock (gate)
        {
            if (current != window) return;
            current = null;
            owner?.Closed();
            owner = null;
        }
    }
}
