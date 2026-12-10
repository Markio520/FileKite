using System.Runtime.Loader;
using System.Text.Json;

namespace FileAssistant.McpServer;

internal interface IWorkbenchWindow : IDisposable
{
    bool IsOpen { get; }
    Task ShowAsync(object initial, Action opening, CancellationToken token = default);
}

internal sealed class WindowHost(Func<string, JsonElement, CancellationToken, Task<object>> callTool,
    Func<JsonElement, CancellationToken, Task<object>> submit, Action closed, string? profile = null) : IWorkbenchWindow
{
    private readonly object gate = new();
    private WindowShell? current;
    private bool disposed;
    private static readonly Lazy<bool> ControllerLoaded = new(() =>
    {
        AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, "Workbench", "Microsoft.Web.WebView2.Core.dll"));
        return true;
    });
    public bool IsOpen { get { lock (gate) return current != null; } }

    public async Task ShowAsync(object initial, Action opening, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var data = JsonSerializer.SerializeToElement(initial, McpSession.Json);
        WindowShell window;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            _ = ControllerLoaded.Value;
            opening();
            if (current == null)
            {
                window = new WindowShell(profile ?? FileAssistant.Core.AppProfile.Directory, Dispatch, Finished);
                window.Start(data);
                current = window;
            }
            else { window = current; window.Refresh(data); }
        }
        await window.Ready.WaitAsync(token).ConfigureAwait(false);
    }

    private async Task<object> Dispatch(JsonElement message, CancellationToken token)
    {
        object result = McpSession.RequiredString(message, "kind") switch
        {
            "tool" => await callTool(McpSession.RequiredString(message, "name"), message.GetProperty("arguments"), token).ConfigureAwait(false),
            "submit" => await submit(message.GetProperty("selection"), token).ConfigureAwait(false),
            _ => throw new ArgumentException("Unknown workbench operation.")
        };
        return new { result };
    }

    private void Finished(WindowShell window)
    {
        lock (gate)
        {
            if (current != window) return;
            current = null;
            closed();
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            current?.Close();
        }
    }
}
