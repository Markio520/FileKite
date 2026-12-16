using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FileAssistant.McpServer;

namespace FileAssistant.McpServer.Tests;

public sealed class ProtocolTests
{
    private readonly McpSession session = new(Path.Combine(Path.GetTempPath(), "FileKite-MCP-" + Guid.NewGuid().ToString("N")));

    private string? Dispatch(string line) => Task.Run(() => session.DispatchAsync(line)).GetAwaiter().GetResult();

    private JsonElement Request(string method, object? parameters = null)
    {
        var line = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "请求-7", method, @params = parameters ?? new { } });
        using var response = JsonDocument.Parse(Dispatch(line)!);
        Assert.Equal("2.0", response.RootElement.GetProperty("jsonrpc").GetString());
        Assert.Equal("请求-7", response.RootElement.GetProperty("id").GetString());
        return response.RootElement.Clone();
    }

    private JsonElement Start(string version = "2025-11-25") =>
        Request("initialize", new { protocolVersion = version, capabilities = new { extensions = new Dictionary<string, object> { ["io.modelcontextprotocol/ui"] = new { } } }, clientInfo = new { name = "test", version = "1" } }).GetProperty("result");

    [Theory]
    [InlineData("2025-11-25", "2025-11-25")]
    [InlineData("2025-06-18", "2025-06-18")]
    [InlineData("unknown", "2025-11-25")]
    public void NegotiatesVersionAndDeclaresCapabilities(string requested, string expected)
    {
        var result = Start(requested);
        Assert.Equal(expected, result.GetProperty("protocolVersion").GetString());
        Assert.True(result.GetProperty("capabilities").TryGetProperty("tools", out _));
        Assert.True(result.GetProperty("_meta").GetProperty("filekiteProfile").GetProperty("profileMismatch").GetBoolean());
        Assert.True(result.GetProperty("capabilities").TryGetProperty("resources", out _));
        Assert.Null(Dispatch("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""));
        Assert.True(Request("ping").TryGetProperty("result", out _));
    }

    [Fact]
    public void ListsWorkbenchToolsAndAntigravitySidebarEntrypoint()
    {
        Start();
        var tools = Request("tools/list").GetProperty("result").GetProperty("tools").EnumerateArray().ToArray();
        Assert.Equal(20, tools.Select(t => t.GetProperty("name").GetString()).Distinct().Count());
        foreach (var tool in tools)
        {
            var readOnly = tool.GetProperty("name").GetString() is not ("filekite_recycle_paths" or "filekite_staging" or "filekite_batch_execute" or "filekite_batch_undo" or "filekite_unlock" or "filekite_clean_residue" or "filekite_cancel_review" or "filekite_shred_paths" or "filekite_space_growth" or "filekite_folder_migrate");
            Assert.Equal(readOnly, tool.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
            Assert.Equal(new[] { "model", "app" }, tool.GetProperty("_meta").GetProperty("ui").GetProperty("visibility").EnumerateArray().Select(v => v.GetString()));
        }
        var open = tools.Single(t => t.GetProperty("name").GetString() == "open_filekite_sidebar");
        Assert.Empty(open.GetProperty("inputSchema").GetProperty("required").EnumerateArray());
        var meta = open.GetProperty("_meta");
        Assert.Equal("ui://filekite/explorer.html", meta.GetProperty("ui").GetProperty("resourceUri").GetString());
        var pane = meta.GetProperty("com.google.antigravity/ui").GetProperty("entrypoints")[0];
        Assert.Equal("aux_pane", pane.GetProperty("type").GetString());
        Assert.Equal("纸鸢 AI 工作台", pane.GetProperty("title").GetString());
    }

    [Fact]
    public void ReadsEmbeddedSingleFileApp()
    {
        Start();
        var resource = Request("resources/list").GetProperty("result").GetProperty("resources")[0];
        var uri = resource.GetProperty("uri").GetString();
        Assert.Equal("ui://filekite/explorer.html", uri);
        var content = Request("resources/read", new { uri }).GetProperty("result").GetProperty("contents")[0];
        foreach (var descriptor in new[] { resource, content })
        {
            Assert.Equal("text/html;profile=mcp-app", descriptor.GetProperty("mimeType").GetString());
            Assert.False(descriptor.GetProperty("_meta").GetProperty("ui").GetProperty("prefersBorder").GetBoolean());
        }
        var html = content.GetProperty("text").GetString()!;
        Assert.InRange(Encoding.UTF8.GetByteCount(html), 1, 2 * 1024 * 1024 - 1);
        Assert.Contains("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(new Regex("""<(script\b[^>]*\bsrc|link\b[^>]*\bhref)\s*=""", RegexOptions.IgnoreCase), html);
        Assert.Equal(-32002, Request("resources/read", new { uri = "ui://invalid" }).GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public void OpensDefaultAndTargetedSidebarWithBoundedInitialData()
    {
        Start();
        foreach (object input in new object[] { new { }, new { path = AppContext.BaseDirectory, tab = "large" }, new { tab = "search", query = "ext:pdf" } })
        {
            var response = Request("tools/call", new { name = "open_filekite_sidebar", arguments = input });
            Assert.True(Encoding.UTF8.GetByteCount(response.GetRawText()) < 1024 * 1024);
            var result = response.GetProperty("result");
            Assert.False(string.IsNullOrWhiteSpace(result.GetProperty("content")[0].GetProperty("text").GetString()));
            var data = result.GetProperty("structuredContent");
            Assert.True(data.TryGetProperty("page", out _));
            Assert.Equal(JsonValueKind.Array, data.GetProperty("volumes").ValueKind);
        }
    }

    [Fact]
    public void RejectsInvalidCommandsAndUnsafeArguments()
    {
        using var invalid = JsonDocument.Parse(Dispatch("{")!);
        Assert.Equal(-32700, invalid.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        Start();
        Assert.Equal(-32601, Request("remove").GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(-32602, Request("tools/call", new { name = "remove" }).GetProperty("error").GetProperty("code").GetInt32());
        var result = Request("tools/call", new { name = "filekite_recycle_paths", arguments = new { paths = new[] { AppContext.BaseDirectory }, permanent = true } });
        Assert.True(result.GetProperty("result").GetProperty("isError").GetBoolean());
        var preview = Request("tools/call", new { name = "filekite_recycle_paths", arguments = new { paths = new[] { Environment.SystemDirectory } } });
        Assert.False(preview.GetProperty("result").GetProperty("structuredContent").GetProperty("confirmed").GetBoolean());
    }

    [Fact]
    public void BatchErrorsCarryConnectionScopeAndPreviewErrorCode()
    {
        Start();
        var status = Request("tools/call", new { name = "filekite_batch_status" })
            .GetProperty("result").GetProperty("structuredContent");
        Assert.Equal("connection", status.GetProperty("planScope").GetString());
        Assert.Equal("none", status.GetProperty("planStatus").GetString());
        var previewId = Guid.NewGuid().ToString("N");
        var error = Request("tools/call", new { name = "filekite_batch_execute", arguments = new { planId = previewId } })
            .GetProperty("result");
        Assert.True(error.GetProperty("isError").GetBoolean());
        Assert.False(error.TryGetProperty("structuredContent", out _));
        var meta = error.GetProperty("_meta");
        Assert.Equal(previewId, meta.GetProperty("planId").GetString());
        Assert.Equal("connection", meta.GetProperty("planScope").GetString());
        Assert.Equal("batch_preview_expired", meta.GetProperty("errorCode").GetString());
    }

    [Fact]
    public void RecycleTicketMustAccompanyTheSameSelectionInTheToolProtocol()
    {
        Start();
        var fixture = Directory.CreateTempSubdirectory("FileKite-recycle-rpc-");
        var item = Path.Combine(fixture.FullName, "reviewed.txt");
        var other = Path.Combine(fixture.FullName, "other.txt");
        JsonElement Recycle(object arguments) => Request("tools/call", new { name = "filekite_recycle_paths", arguments })
            .GetProperty("result").GetProperty("structuredContent");
        try
        {
            File.WriteAllText(item, "reviewed");
            File.WriteAllText(other, "other");
            var preview = Recycle(new { paths = new[] { item }, confirmed = false });
            var previewId = preview.GetProperty("previewId").GetString();
            Assert.NotNull(previewId);
            var missing = Recycle(new { paths = new[] { item }, confirmed = true });
            Assert.Equal("recycle_preview_required", missing.GetProperty("errorCode").GetString());
            var mismatch = Recycle(new { paths = new[] { item, other }, confirmed = true, previewId });
            Assert.Equal("recycle_preview_mismatch", mismatch.GetProperty("errorCode").GetString());
            Assert.True(File.Exists(item) && File.Exists(other));
        }
        finally
        {
            File.Delete(item);
            File.Delete(other);
            fixture.Delete();
        }
    }
}
