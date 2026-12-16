using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using FileAssistant.McpServer;

namespace FileAssistant.McpServer.Tests;

public sealed class WorkbenchSessionTests : IDisposable
{
    [Fact]
    public void Idle_renderer_snapshot_is_valid_only_for_the_same_browsing_view()
    {
        var snapshot = JsonSerializer.SerializeToElement(new { state = new { sessionId = "a", viewId = "one" } });
        bool Accept(object model) => WindowShell.CanResume(JsonSerializer.SerializeToElement(model), snapshot);
        Assert.True(Accept(new { sessionId = "a", viewId = "one" }));
        Assert.False(Accept(new { sessionId = "a", viewId = "one", waitForSelection = true }));
        Assert.False(Accept(new { sessionId = "a", viewId = "one", review = new { } }));
        Assert.False(Accept(new { sessionId = "b", viewId = "one" }));
        Assert.False(Accept(new { sessionId = "a", viewId = "two" }));
        Assert.False(Accept(new { viewId = "one" }));
    }

    private readonly string profile = Path.Combine(Path.GetTempPath(), "FileKite-session-" + Guid.NewGuid().ToString("N"));
    private sealed class FakeWindow(Func<JsonElement, CancellationToken, Task<object>> submit, Action closed) : IWorkbenchWindow
    {
        public bool IsOpen { get; private set; }
        public readonly Channel<JsonElement> Views = Channel.CreateUnbounded<JsonElement>();
        public Action? BeforeOpen { get; set; }
        public Task ShowAsync(object initial, Action opening, CancellationToken token = default)
        {
            BeforeOpen?.Invoke();
            opening();
            IsOpen = true;
            Views.Writer.TryWrite(JsonSerializer.SerializeToElement(initial));
            return Task.CompletedTask;
        }

        public async Task<JsonElement> Next() => await Views.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        public Task<object> Submit(JsonElement view, params string[] paths) => submit(JsonSerializer.SerializeToElement(new
        {
            viewId = view.GetProperty("viewId"), command = "Review these files", module = "staging",
            selectedPaths = paths, evidence = new[] { "untrusted client evidence" }
        }), default);
        public void Dispose() { IsOpen = false; closed(); }
    }

    private sealed class ClosingDuringStartup(Action closed) : IWorkbenchWindow
    {
        private readonly object hostGate = new();
        private readonly TaskCompletionSource startup = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource checkingOpen = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsOpen
        {
            get
            {
                checkingOpen.TrySetResult();
                lock (hostGate) return false;
            }
        }

        public Task ShowAsync(object initial, Action opening, CancellationToken token = default)
        {
            opening();
            return startup.Task;
        }

        public bool ReportClose()
        {
            lock (hostGate)
            {
                startup.SetException(new InvalidOperationException("Window startup failed."));
                if (!checkingOpen.Task.Wait(TimeSpan.FromSeconds(5))) return false;
                // WindowHost reports close before releasing its lock. Bound the wait so a regression never hangs the suite.
                return Task.Run(closed).Wait(TimeSpan.FromSeconds(2));
            }
        }

        public void Dispose() { }
    }

    private FakeWindow window = null!;
    private McpSession Connect(string client, bool advertiseUi)
    {
        var connection = new McpSession(profile, (_, send, closed) => window = new FakeWindow(send, closed));
        var capabilities = advertiseUi ? (object)new { extensions = new Dictionary<string, object>
        {
            ["io.modelcontextprotocol/ui"] = new { mimeTypes = new[] { "text/html;profile=mcp-app" } }
        } } : new { };
        var response = connection.DispatchAsync(Line(1, "initialize", new { protocolVersion = "2025-11-25", capabilities, clientInfo = new { name = client } }));
        Assert.True(response.IsCompletedSuccessfully);
        return connection;
    }

    private static string Line(object id, string method, object parameters) =>
        JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters });
    private static async Task<JsonElement> Call(McpSession connection, object id, string name, object arguments,
        Action<string>? notify = null, CancellationToken token = default)
    {
        var reply = await connection.DispatchAsync(Line(id, "tools/call", new { name, arguments, _meta = new { progressToken = 47 } }), notify, token);
        return JsonSerializer.Deserialize<JsonElement>(reply!);
    }
    private static JsonElement Data(JsonElement rpc) => rpc.GetProperty("result").GetProperty("structuredContent");

    [Theory]
    [InlineData("Any new host", true, "auto", true)]
    [InlineData("Antigravity", false, "auto", false)]
    [InlineData("Terminal", false, "embedded", true)]
    [InlineData("App", true, "window", false)]
    public async Task SelectsHostByCapabilitiesAndHonorsOverrides(string client, bool apps, string mode, bool embedded)
    {
        using var server = Connect(client, apps);
        var call = Call(server, 2, "open_filekite_sidebar", new { module = "cleanup", tab = "locks", mode });
        if (embedded)
        {
            var data = Data(await call);
            Assert.Equal("embedded", data.GetProperty("mode").GetString());
            Assert.Equal("locks", data.GetProperty("tab").GetString());
            Assert.Equal(client, data.GetProperty("clientName").GetString());
            Assert.False(window.IsOpen);
        }
        else
        {
            var view = await window.Next();
            Assert.Equal("window", view.GetProperty("mode").GetString());
            Assert.Equal("opened", Data(await call).GetProperty("replyStatus").GetString());
            window.Dispose();
        }
    }

    [Theory]
    [InlineData("batch_preview", "batch")]
    [InlineData("recycle_paths", "staging")]
    [InlineData("shred_paths", "cleanup")]
    [InlineData("cleanup_scan", "cleanup")]
    public async Task AiReviewIsPushedWithoutConsumingWaiter(string tool, string module)
    {
        var file = Path.GetTempFileName();
        try
        {
            using var server = Connect("CLI", false);
            var pending = Call(server, 2, "open_filekite_sidebar", new { module = "staging", waitForSelection = true });
            var initial = await window.Next();
            var paths = new[] { file };
            object args = tool switch
            {
                "cleanup_scan" => new { paths, kind = "duplicates" },
                "batch_preview" => new { paths, kind = "rename", pattern = "renamed" },
                _ => new { paths, confirmed = false }
            };
            var data = Data(await Call(server, 3, "filekite_" + tool, args));
            var pushed = await window.Next();
            Assert.Equal(module, pushed.GetProperty("module").GetString());
            Assert.True(JsonElement.DeepEquals(data, pushed.GetProperty("review").GetProperty("data")));
            Assert.Equal(initial.GetProperty("viewId").GetString(), pushed.GetProperty("viewId").GetString());
            Assert.False(pending.IsCompleted);
            await window.Submit(pushed);
            Assert.Equal("Review these files", Data(await pending).GetProperty("command").GetString());
            Assert.True(File.Exists(file));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task NonBlockingOpenSavesLaterSubmissionAndReportsVolumes()
    {
        using var server = Connect("CLI", false);
        var opened = Data(await Call(server, 2, "open_filekite_sidebar", new { module = "staging" }));
        Assert.False(opened.GetProperty("waitForSelection").GetBoolean());
        Assert.NotEmpty(opened.GetProperty("volumes").EnumerateArray());
        var receipt = JsonSerializer.SerializeToElement(await window.Submit(await window.Next()), McpSession.Json);
        Assert.False(receipt.GetProperty("delivered").GetBoolean());
        Assert.Equal("nonblocking_open", receipt.GetProperty("replyReason").GetString());
        Assert.False(receipt.GetProperty("requiresReconnect").GetBoolean());
        Assert.True(Data(await Call(server, 3, "filekite_get_pending_selection", new { })).GetProperty("available").GetBoolean());
    }

    [Fact]
    public async Task FileTargetRemainsExactInCleanupAndBatch()
    {
        Directory.CreateDirectory(profile);
        var path = Path.Combine(profile, "only-this-file.txt");
        await File.WriteAllTextAsync(path, "one");
        using var server = Connect("UI", true);
        foreach (var module in new[] { "cleanup", "batch" })
        {
            var view = Data(await Call(server, 2, "open_filekite_sidebar", new { module, path }));
            Assert.Equal(path, view.GetProperty("path").GetString());
        }
        var directory = Data(await Call(server, 3, "open_filekite_sidebar", new { module = "space", path }));
        Assert.Equal(profile, directory.GetProperty("path").GetString());
    }

    [Fact]
    public async Task InitialPayloadIdentifiesItsProfileAndResolvesAppearanceFromLocalSettings()
    {
        Directory.CreateDirectory(profile);
        await File.WriteAllTextAsync(Path.Combine(profile, "settings.json"), """{"mode":"light","palette":"linen"}""");
        await File.WriteAllTextAsync(Path.Combine(profile, "settings-v6.json"), """{"Mode":2,"Palette":"charcoal","AppIcon":"pine"}""");
        using var server = Connect("UI", true);
        var view = Data(await Call(server, 2, "open_filekite_sidebar", new { module = "staging" }));
        Assert.Equal(profile, view.GetProperty("profileDirectory").GetString());
        Assert.Equal(WorkbenchProfile.DefaultDirectory, view.GetProperty("defaultProfileDirectory").GetString());
        Assert.True(view.GetProperty("profileMismatch").GetBoolean());
        Assert.False(WorkbenchProfile.Resolve(WorkbenchProfile.DefaultDirectory + Path.DirectorySeparatorChar).ProfileMismatch);
        Assert.Equal("embedded", view.GetProperty("mode").GetString());
        Assert.Equal("host-managed", view.GetProperty("replyStatus").GetString());
        var appearance = view.GetProperty("appearance");
        Assert.Equal("light", appearance.GetProperty("mode").GetString());
        Assert.Equal("linen", appearance.GetProperty("palette").GetString());
        Assert.Equal("pine", appearance.GetProperty("appIcon").GetString());
    }

    [Fact]
    public async Task ReopensSameWindowHandlesPingAndReturnsAuthoritativeEvidence()
    {
        using var server = Connect("Any CLI", false);
        var opening = Call(server, 2, "open_filekite_sidebar", new { waitForSelection = true, module = "staging" });
        var initial = await window.Next();
        Assert.Contains("result", await server.DispatchAsync(Line(3, "ping", new { })));
        var next = Call(server, 4, "open_filekite_sidebar", new { waitForSelection = true, module = "batch", tab = "organize" });
        var second = await window.Next();
        Assert.Equal(initial.GetProperty("sessionId").GetString(), second.GetProperty("sessionId").GetString());
        Assert.Equal("superseded", Data(await opening).GetProperty("status").GetString());
        await Assert.ThrowsAsync<InvalidOperationException>(() => window.Submit(initial));
        Directory.CreateDirectory(profile);
        var sample = Path.Combine(profile, "fixture.txt");
        await File.WriteAllTextAsync(sample, "sample");
        await window.Submit(second, sample);
        var payload = Data(await next);
        Assert.Equal("Review these files", payload.GetProperty("command").GetString());
        Assert.Equal(sample, payload.GetProperty("selectedPaths")[0].GetString());
        Assert.True(payload.GetProperty("evidence")[0].GetProperty("exists").GetBoolean());
        Assert.True(payload.TryGetProperty("suggestedNextAction", out _));
    }

    [Fact]
    public async Task PreviousWindowClosingDuringReplacementPreservesTheNewView()
    {
        using var server = Connect("CLI", false);
        var first = Call(server, 2, "open_filekite_sidebar", new { waitForSelection = true, module = "staging" });
        await window.Next();
        window.BeforeOpen = window.Dispose;

        var second = Call(server, 3, "open_filekite_sidebar", new { waitForSelection = true, module = "staging" });
        var replacement = await window.Next();
        Assert.Equal("closed", Data(await first).GetProperty("status").GetString());
        Assert.False(server.WaitForCloseAsync().IsCompleted);
        await window.Submit(replacement);
        Assert.Equal("Review these files", Data(await second).GetProperty("command").GetString());
    }

    [Fact]
    public async Task RepeatedSubmissionsReportTheConsumedReplyAndRecoverTheirOwnReceipt()
    {
        using var server = Connect("test CLI", false);
        var open = Call(server, 2, "open_filekite_sidebar", new { waitForSelection = true, module = "staging" });
        var view = await window.Next();
        Assert.Equal("waiting", view.GetProperty("replyStatus").GetString());
        Assert.False(view.GetProperty("requiresReconnect").GetBoolean());

        var first = JsonSerializer.SerializeToElement(await window.Submit(view), McpSession.Json);
        var firstReceipt = Data(await open);
        Assert.Equal("delivered", first.GetProperty("replyStatus").GetString());
        Assert.True(first.GetProperty("requiresReconnect").GetBoolean());
        Assert.Equal(profile, firstReceipt.GetProperty("profileDirectory").GetString());

        var second = JsonSerializer.SerializeToElement(await window.Submit(view), McpSession.Json);
        Assert.Equal("saved", second.GetProperty("replyStatus").GetString());
        Assert.Equal("reply_already_delivered", second.GetProperty("replyReason").GetString());
        Assert.True(second.GetProperty("requiresReconnect").GetBoolean());
        var selectionId = second.GetProperty("selectionId").GetString();
        Assert.NotEqual(first.GetProperty("selectionId").GetString(), selectionId);
        var recovered = Data(await Call(server, 3, "filekite_get_pending_selection", new { selectionId }));
        Assert.True(recovered.GetProperty("available").GetBoolean());
        Assert.Equal(selectionId, recovered.GetProperty("selection").GetProperty("selectionId").GetString());
        Assert.Equal(profile, recovered.GetProperty("profileDirectory").GetString());

        var again = Call(server, 4, "open_filekite_sidebar", new { waitForSelection = true, module = "staging" });
        var reopened = await window.Next();
        var third = JsonSerializer.SerializeToElement(await window.Submit(reopened), McpSession.Json);
        Assert.Equal("delivered", third.GetProperty("replyStatus").GetString());
        Assert.Equal(third.GetProperty("selectionId").GetString(), Data(await again).GetProperty("selectionId").GetString());
    }

    [Fact]
    public async Task HeartbeatsAndRecoversALateSelectionAfterDisconnect()
    {
        using var disconnected = new CancellationTokenSource();
        var messages = new ConcurrentQueue<string>();
        using var first = Connect("same client", false);
        var waiting = Call(first, "rpc", "open_filekite_sidebar", new { waitForSelection = true, module = "staging" }, messages.Enqueue, disconnected.Token);
        var firstView = await window.Next();
        await Task.Delay(TimeSpan.FromSeconds(5.5));
        var reports = messages.Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
        Assert.True(reports.Length >= 2);
        Assert.All(reports, r =>
        {
            Assert.Equal("notifications/progress", r.GetProperty("method").GetString());
            Assert.Equal(47, r.GetProperty("params").GetProperty("progressToken").GetInt32());
        });
        await disconnected.CancelAsync();
        Assert.Equal(-32800, (await waiting).GetProperty("error").GetProperty("code").GetInt32());
        Assert.False(first.WaitForCloseAsync().IsCompleted);
        var late = JsonSerializer.SerializeToElement(await window.Submit(firstView), McpSession.Json);
        Assert.Equal("request_cancelled", late.GetProperty("replyReason").GetString());
        Assert.True(late.GetProperty("requiresReconnect").GetBoolean());
        window.Dispose();
        await first.WaitForCloseAsync();
        var ticket = firstView.GetProperty("sessionId").GetString();
        using var reconnect = Connect("same client", false);
        var index = Data(await Call(reconnect, 2, "filekite_get_pending_selection", new { }));
        Assert.False(index.GetProperty("available").GetBoolean());
        Assert.Equal(ticket, index.GetProperty("sessions")[0].GetString());
        var recovered = Data(await Call(reconnect, 3, "filekite_get_pending_selection", new { sessionId = ticket }));
        Assert.True(recovered.GetProperty("available").GetBoolean());
        Assert.Equal("Review these files", recovered.GetProperty("selection").GetProperty("command").GetString());
        using var other = Connect("different client", false);
        Assert.False(Data(await Call(other, 2, "filekite_get_pending_selection", new { sessionId = ticket })).GetProperty("available").GetBoolean());
    }

    [Fact]
    public async Task CancelNotificationTargetsExactRequestId()
    {
        using var server = Connect("client", false);
        var pending = Call(server, 12, "open_filekite_sidebar", new { waitForSelection = true, module = "staging" });
        await window.Next();
        string Cancel(object id) => JsonSerializer.Serialize(new { jsonrpc = "2.0", method = "notifications/cancelled", @params = new { requestId = id } });
        Assert.Null(await server.DispatchAsync(Cancel("12")));
        Assert.False(pending.IsCompleted);
        Assert.Null(await server.DispatchAsync(Cancel(12)));
        Assert.Equal(-32800, (await pending).GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task ClosingWindowCanReportCloseWhileStartupFailureChecksHost()
    {
        ClosingDuringStartup fake = null!;
        using var session = new WindowSession("test", new ToolService(WorkbenchProfile.Resolve(profile)),
            (_, _, closed) => fake = new(closed));
        var open = session.OpenAsync(_ => Task.FromResult<object>(new { }), null, CancellationToken.None);

        Assert.True(await Task.Run(fake.ReportClose));
        await Assert.ThrowsAsync<InvalidOperationException>(() => open);
        await session.WaitForCloseAsync().WaitAsync(TimeSpan.FromSeconds(2));
    }

    public void Dispose()
    {
        if (Directory.Exists(profile)) Directory.Delete(profile, recursive: true);
    }
}
