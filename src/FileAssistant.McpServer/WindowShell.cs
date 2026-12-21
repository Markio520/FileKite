using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace FileAssistant.McpServer;

internal sealed partial class WindowShell(string profile, Func<JsonElement, CancellationToken, Task<object>> dispatch, Action<WindowShell> finished)
{
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentQueue<Action> actions = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly object dataGate = new();
    private JsonElement latest;
    private WorkbenchLocation? location;
    public WorkbenchLocation? Location { get { lock (dataGate) return location; } }

    private void SetInitial(JsonElement data)
    {
        lock (dataGate)
        {
            latest = data;
            location = new(data.GetProperty("module").GetString()!, data.GetProperty("tab").GetString()!,
                data.GetProperty("path").GetString(), data.GetProperty("query").GetString()!, "window");
        }
    }
    private bool connected;
    private nint hwnd;
    private WindowEndpoint? endpoint;
    private CoreWebView2Controller? controller;
    private CoreWebView2Environment? environment;
    private CancellationTokenSource? hidden;
    private JsonElement? idleView;
    private TaskCompletionSource pageReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static readonly Lazy<bool> Loader = new(() =>
    {
        CoreWebView2Environment.SetLoaderDllFolderPath(Path.Combine(AppContext.BaseDirectory, "Workbench"));
        return true;
    });
    public Task Ready => ready.Task;

    public void Start(JsonElement data)
    {
        SetInitial(data);
        var thread = new Thread(Run) { IsBackground = true, Name = "FileKite workbench" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private bool publishOnRestore;
    private bool restoringRenderer;

    public void Refresh(JsonElement data, bool activate)
    {
        SetInitial(data);
        Post(() =>
        {
            idleView = null;
            if (!activate && Native.IsIconic(hwnd))
            {
                // Keep the review on this view without waking the suspended WebView or taking focus.
                publishOnRestore = true;
                return;
            }
            publishOnRestore = false;
            if (activate) BringToFront();
            if (controller == null && initialized && !closing) Initialize();
            if (connected) Publish();
        });
    }

    private void Publish()
    {
        JsonElement initial;
        lock (dataGate) initial = latest;
        linkedClient = initial.TryGetProperty("clientName", out var name) && name.ValueKind == JsonValueKind.String
            ? name.GetString() ?? "" : "";
        if (!manualThemeOverride)
        {
            var prevIcon = appIcon;
            LoadHostAppearance();
            if (!string.Equals(prevIcon, appIcon, StringComparison.OrdinalIgnoreCase)) ApplyWindowIcons();
            ApplyWindowVisuals();
        }
        PublishShell();
        var resume = idleView is { } snapshot && CanResume(initial, snapshot) ? idleView : null;
        controller?.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { kind = "open", initial, resume }, McpSession.Json));
        idleView = null;
    }

    private void PublishShell()
    {
        if (hwnd == 0 || lifetime.IsCancellationRequested || controller is null) return;
        string fullProfile;
        try { fullProfile = Path.GetFullPath(profile); }
        catch { fullProfile = profile; }
        controller.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new
        {
            kind = "shell",
            theme = dark ? "dark" : "light",
            palette = ActivePalette.Id,
            appIcon,
            hasAppIcon = HasAppIconPng(),
            pinned,
            maximized = Native.IsZoomed(hwnd),
            clientName = linkedClient,
            profile = fullProfile
        }, McpSession.Json));
    }

    public void EndWait(string viewId, bool delivered)
    {
        lock (dataGate)
        {
            if (latest.GetProperty("viewId").GetString() != viewId) return;
            var model = System.Text.Json.Nodes.JsonNode.Parse(latest.GetRawText())!.AsObject();
            model["waitForSelection"] = false;
            model["replyStatus"] = delivered ? "delivered" : "saved";
            latest = JsonSerializer.SerializeToElement(model);
        }
        Post(() => controller?.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { kind = "waitEnded", viewId })));
    }

    public void Close() => Post(() => Native.PostMessageW(hwnd, Native.Close, 0, 0));
    private void Post(Action action)
    {
        actions.Enqueue(action);
        var handle = Volatile.Read(ref hwnd);
        if (handle != 0) Native.PostMessageW(handle, Native.Dispatch, 0, 0);
    }

    private sealed class UiContext(WindowShell shell) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) => shell.Post(() => callback(state));
    }

    private void Run()
    {
        try
        {
            SynchronizationContext.SetSynchronizationContext(new UiContext(this));
            Native.SetThreadDpiAwarenessContext(-4);
            CreateWindow();
            endpoint = new(dispatch);
            Initialize();
            Native.PostMessageW(hwnd, Native.Dispatch, 0, 0);
            while (Native.GetMessageW(out var message, 0, 0, 0) > 0)
            {
                Native.TranslateMessage(ref message);
                Native.DispatchMessageW(ref message);
            }
        }
        catch (Exception e) { ready.TrySetException(e); }
        finally
        {
            ready.TrySetException(new IOException("The workbench window closed before it was ready."));
            lifetime.Cancel();
            endpoint?.Dispose();
            CloseRenderer();
            environment = null;
            if (hwnd != 0) Native.DestroyWindow(hwnd);
            ReleaseWindow();
            SynchronizationContext.SetSynchronizationContext(null);
            finished(this);
        }
    }

    private async void Initialize()
    {
        initialized = false;
        pageReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _ = Loader.Value;
            environment ??= await CoreWebView2Environment.CreateAsync(null, Path.Combine(profile, "WorkbenchWebView"));
            if (closing) return;
            var options = environment.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled = true;
            controller = await environment.CreateCoreWebView2ControllerAsync(hwnd, options);
            if (closing) return;
            controller.AllowExternalDrop = false;
            controller.IsVisible = !restoringRenderer && !Native.IsIconic(hwnd);
            try { controller.DefaultBackgroundColor = ActivePalette.ShellBg; } catch { }
            Resize();
            var web = controller.CoreWebView2;
            web.Settings.AreDevToolsEnabled = false;
            web.Settings.AreDefaultContextMenusEnabled = false;
            web.Settings.AreDefaultScriptDialogsEnabled = false;
            web.Settings.AreHostObjectsAllowed = false;
            web.Settings.IsStatusBarEnabled = false;
            web.Settings.IsZoomControlEnabled = false;
            web.Profile.IsPasswordAutosaveEnabled = false;
            web.Profile.IsGeneralAutofillEnabled = false;
            web.NavigationStarting += (_, e) => e.Cancel = e.Uri != WindowEndpoint.Document;
            web.FrameNavigationStarting += (_, e) => e.Cancel = true;
            web.NewWindowRequested += (_, e) => e.Handled = true;
            web.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
            web.DownloadStarting += (_, e) => e.Cancel = true;
            web.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            web.ProcessFailed += (_, e) =>
            {
                if (controller?.CoreWebView2 == web && e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)
                    Fail(new IOException("The WebView2 process exited."));
            };
            var html = Encoding.UTF8.GetBytes(AppResource.Html());
            var iconPrefix = WindowEndpoint.Origin + "/app-icon.png";
            web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            web.WebResourceRequested += (_, e) =>
            {
                if (e.ResourceContext == CoreWebView2WebResourceContext.Document &&
                    e.Request.Uri == WindowEndpoint.Document && e.Request.Method == "GET")
                {
                    e.Response = environment.CreateWebResourceResponse(new MemoryStream(html, false),
                        200, "OK", "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n");
                    return;
                }
                if (e.ResourceContext == CoreWebView2WebResourceContext.Image &&
                    e.Request.Method == "GET" &&
                    e.Request.Uri.StartsWith(iconPrefix, StringComparison.Ordinal) &&
                    TryReadAppIconPng(out var iconBytes))
                {
                    e.Response = environment.CreateWebResourceResponse(new MemoryStream(iconBytes, false),
                        200, "OK", "Content-Type: image/png\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n");
                    return;
                }
                e.Response = environment.CreateWebResourceResponse(Stream.Null,
                    403, "Forbidden", "Content-Type: text/plain; charset=utf-8\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n");
            };
            web.WebMessageReceived += OnMessage;
            web.NavigationCompleted += (_, e) => { if (controller?.CoreWebView2 == web && !e.IsSuccess && !connected) Fail(new IOException($"WebView2 navigation failed ({e.WebErrorStatus}).")); };
            web.Navigate(WindowEndpoint.Document);
            await pageReady.Task.WaitAsync(TimeSpan.FromSeconds(25), lifetime.Token);
        }
        catch (Exception e) { Fail(e); }
        finally
        {
            initialized = true;
            if (closing && hwnd != 0) Native.DestroyWindow(hwnd);
        }
    }

    private void Fail(Exception error)
    {
        ready.TrySetException(error);
        if (hwnd != 0) Native.PostMessageW(hwnd, Native.Close, 0, 0);
    }

    private async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (controller == null || sender != controller.CoreWebView2 || args.Source != WindowEndpoint.Document || controller.CoreWebView2.Source != WindowEndpoint.Document) return;
        string? id = null;
        try
        {
            string json = args.WebMessageAsJson;
            if (json.Length > WindowEndpoint.MaxBytes) throw new InvalidDataException("Message exceeds the workbench limit.");
            using var data = JsonDocument.Parse(json);
            var msg = data.RootElement;
            string kind = McpSession.RequiredString(msg, "kind");
            if (kind == "ready")
            {
                connected = true;
                Publish();
                restoringRenderer = publishOnRestore = false;
                if (Native.IsIconic(hwnd)) SetMinimized(true);
                else controller.IsVisible = true;
                pageReady.TrySetResult();
                ready.TrySetResult();
                return;
            }
            if (kind == "location")
            {
                lock (dataGate)
                {
                    if (msg.GetProperty("viewId").GetString() == latest.GetProperty("viewId").GetString())
                        location = WorkbenchLocation.Parse(msg.GetProperty("location"), false);
                }
                return;
            }
            if (kind == "theme")
            {
                manualThemeOverride = true;
                var value = McpSession.RequiredString(msg, "value");
                var requestedPalette = msg.TryGetProperty("palette", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
                SetTheme(value == "dark", requestedPalette);
                PublishShell();
                return;
            }
            if (kind == "window")
            {
                var action = McpSession.RequiredString(msg, "action");
                switch (action)
                {
                    case "drag":
                        if (hwnd != 0)
                        {
                            Native.ReleaseCapture();
                            Native.SendMessageW(hwnd, 0x00A1, 2, 0); // WM_NCLBUTTONDOWN + HTCAPTION
                        }
                        break;
                    case "toggleMaximize":
                        if (hwnd != 0)
                        {
                            Native.ShowWindow(hwnd, Native.IsZoomed(hwnd) ? 9 : 3);
                            PublishShell();
                        }
                        break;
                    case "pin":
                        TogglePin();
                        break;
                    case "minimize":
                        if (hwnd != 0) Native.ShowWindow(hwnd, 6);
                        break;
                    case "close":
                        if (hwnd != 0) Native.PostMessageW(hwnd, Native.Close, 0, 0);
                        break;
                }
                return;
            }
            if (!connected) return;
            id = McpSession.RequiredString(msg, "id");
            if (id.Length > 128) return;
            if (kind == "copy")
            {
                var text = McpSession.RequiredString(msg, "text");
                CopyText(text);
                Reply(new { kind = "reply", id, result = new { copied = true } });
                return;
            }
            if (kind == "reveal")
            {
                var target = McpSession.RequiredString(msg, "path");
                RevealInExplorer(target);
                Reply(new { kind = "reply", id, result = new { revealed = true } });
                return;
            }
            if (kind is not ("tool" or "submit" or "llm")) throw new ArgumentException("Unknown workbench request.");
            var answer = await endpoint!.SendAsync(json, lifetime.Token);
            if (answer.TryGetProperty("error", out var error)) Reply(new { kind = "reply", id, error = error.GetString() });
            else Reply(new { kind = "reply", id, result = answer.GetProperty("result") });
        }
        catch (Exception e) { if (id != null && !lifetime.IsCancellationRequested) Reply(new { kind = "reply", id, error = e.Message }); }
    }

    private static void RevealInExplorer(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.Contains('"') || rawPath.StartsWith(@"\\", StringComparison.Ordinal) || !Path.IsPathFullyQualified(rawPath))
            throw new ArgumentException("Expected a local file or folder path.");
        var full = Path.GetFullPath(rawPath);
        if (!File.Exists(full) && !Directory.Exists(full))
            throw new FileNotFoundException("The selected path does not exist.", full);
        using var proc = Process.Start(new ProcessStartInfo("explorer.exe")
        {
            UseShellExecute = false,
            Arguments = $"/select,\"{full}\""
        });
    }

    private void Reply(object reply)
    {
        if (hwnd != 0 && !lifetime.IsCancellationRequested)
            controller?.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(reply, McpSession.Json));
    }
}
