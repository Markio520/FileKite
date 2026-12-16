namespace FileAssistant.McpServer;

internal static class ToolCatalog
{
    private static readonly object Text = new { type = "string", minLength = 1 };
    private static readonly object Offset = new { type = "integer", minimum = 0, maximum = int.MaxValue };
    private static readonly object Limit = new { type = "integer", minimum = 1, maximum = 100, @default = 50 };
    private static readonly object Paths = new { type = "array", items = Text, minItems = 1, maxItems = 10 };

    public static readonly object[] All =
    [
        Tool("open_filekite_sidebar", "Open or navigate the FileKite workbench. Auto embeds in an MCP Apps host, otherwise opens the companion window and immediately returns its location and volume state. Set waitForSelection=true to wait for a submitted instruction. All arguments are optional.",
            new { path = Text, tab = Text, query = Text, module = new { type = "string", @enum = WorkbenchLocation.Modules },
                waitForSelection = new { type = "boolean", @default = false }, mode = new { type = "string", @enum = new[] { "auto", "embedded", "window" }, @default = "auto" } }),
        Tool("filekite_list_volumes", "List local volumes, OS capacity and available FileKite indexes.", new { }),
        Tool("filekite_space_browse", "Browse immediate children by disk usage, or rank the largest files under a path. Sizes can be unknown.",
            new { path = Text, large = new { type = "boolean", @default = false }, offset = Offset, limit = Limit,
                kind = new { type = "string", @enum = new[] { "all", "folders", "media", "documents", "files", "other" } } }, "path"),
        Tool("filekite_search", "Search shared indexes by name, pinyin, ext:, size:, dm:, content: (Office/PDF/text snippets) or type. Omit path to search all indexed locations.",
            new { query = new { type = "string" }, path = Text, type = new { type = "string", description = "all, images, documents, archives, video, audio, folders, files, executables, applications or media" }, offset = Offset, limit = Limit }, "query"),
        Tool("filekite_inspect_path", "Read local metadata and protection evidence for up to ten paths. Request ownership, locks, directory totals and samples, or full details as needed.",
            new { paths = Paths, detail = new { type = "string", @enum = new[] { "basic", "ownership", "locks", "directory", "full" }, @default = "basic" } }, "paths"),
        Tool("filekite_recycle_paths", "Preview exact paths with confirmed=false. Only after explicit user confirmation, pass the same paths with confirmed=true and the returned previewId to move them to the Windows Recycle Bin.",
            new { paths = Paths, confirmed = new { type = "boolean", @default = false }, previewId = Text }, "paths"),
        Tool("filekite_get_pending_selection", "Read the latest saved window instruction for this session, or recover one by its sessionId after reconnecting.",
            new { sessionId = Text, selectionId = Text }),
        .. WorkbenchCatalog.All
    ];

    private static object Tool(string name, string description, object properties, params string[] required)
    {
        var open = name == "open_filekite_sidebar";
        var recycle = name == "filekite_recycle_paths";
        var visibility = new[] { "model", "app" };
        var meta = new Dictionary<string, object>
        {
            ["ui"] = open ? new { resourceUri = AppResource.Uri, visibility } : new { visibility }
        };
        if (open)
            meta["com.google.antigravity/ui"] = new { entrypoints = new[] { new { type = "aux_pane", title = "纸鸢 AI 工作台" } } };
        return new
        {
            name, description, inputSchema = new { type = "object", properties, required, additionalProperties = false },
            annotations = new { readOnlyHint = !recycle, destructiveHint = recycle, openWorldHint = false },
            _meta = meta
        };
    }
}
