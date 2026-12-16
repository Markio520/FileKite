using System.Text.Json;

namespace FileAssistant.McpServer;

internal sealed class ToolService(WorkbenchProfile profile,
    Func<string[], CancellationToken, InspectionDetails, object>? inspect = null)
{
    private readonly Lazy<ExplorerData> explorerData = new(() => new(profile.ProfileDirectory));
    private readonly Lazy<PathEvidence> pathEvidence = new(() => new(profile.ProfileDirectory));
    private readonly Lazy<WorkbenchTools> workbenchTools = new(() => new(profile.ProfileDirectory));
    private ExplorerData explorer => explorerData.Value;
    private PathEvidence evidence => pathEvidence.Value;
    private WorkbenchTools workbench => workbenchTools.Value;
    // Changes to reviewed plans, scans and preflight are serialized across both hosts.
    private readonly SemaphoreSlim operations = new(1);
    private readonly SemaphoreSlim detailedInspections = new(1);
    public WorkbenchProfile Profile { get; } = profile;

    internal static void ValidateArgs(string name, JsonElement args)
    {
        if (args.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined))
            throw new ArgumentException("Expected an object for tool arguments.");
        if (WorkbenchCatalog.Names.Contains(name)) return; // WorkbenchTools validates these schemas.
        string[] allowed = name switch
        {
            "open_filekite_sidebar" => ["path", "tab", "query", "module", "mode", "waitForSelection"],
            "filekite_get_pending_selection" => ["sessionId", "selectionId"],
            "filekite_list_volumes" => [],
            "filekite_space_browse" => ["path", "large", "offset", "limit", "kind"],
            "filekite_search" => ["query", "path", "type", "offset", "limit"],
            "filekite_inspect_path" => ["paths", "detail"],
            "filekite_recycle_paths" => ["paths", "confirmed", "previewId"],
            _ => throw new RpcFault(-32602, $"Unknown tool: {name}")
        };
        if (args.ValueKind == JsonValueKind.Object)
            foreach (var property in args.EnumerateObject())
                if (!allowed.Contains(property.Name)) throw new ArgumentException($"Unexpected argument: {property.Name}");
    }

    internal async Task<object> CallLocalAsync(string name, JsonElement args, CancellationToken token)
    {
        ValidateArgs(name, args);
        if (name is "open_filekite_sidebar" or "filekite_get_pending_selection")
            throw new ArgumentException("This tool is available through the MCP session only.");
        var detail = name == "filekite_inspect_path" ? ReadInspectionDetails(args) : InspectionDetails.Basic;
        var serial = name switch
        {
            "filekite_list_volumes" or "filekite_space_browse" or "filekite_search" => null,
            "filekite_inspect_path" => detail == InspectionDetails.Basic ? null : detailedInspections,
            _ => operations
        };
        if (serial != null) await serial.WaitAsync(token);
        try
        {
            var data = await Task.Run(() => Query(name, args, detail, token), token);
            return DataResult(data);
        }
        catch (ToolFailure error) { return error.Result(); }
        finally { serial?.Release(); }
    }

    private object Query(string name, JsonElement args, InspectionDetails detail, CancellationToken token)
    {
        if (WorkbenchCatalog.Names.Contains(name))
        {
            if (name == "filekite_cancel_review")
            {
                WorkbenchCatalog.Validate(name, args);
                var id = McpSession.RequiredString(args, "id");
                return new { cancelled = evidence.CancelRecycle(id) || workbench.CancelReview(id) };
            }
            var result = workbench.Call(name, args, token);
            if (result is RecycleReceipt receiptData) explorer.Invalidate(receiptData.InvalidatedPaths);
            if (name is "filekite_batch_execute" or "filekite_batch_undo" or "filekite_shred_paths")
            {
                var receipt = JsonSerializer.SerializeToElement(result, McpSession.Json);
                if (receipt.TryGetProperty("changedPaths", out var paths) && paths.ValueKind == JsonValueKind.Array)
                    explorer.Invalidate(paths.EnumerateArray().Select(p => p.GetString()!));
            }
            return result;
        }
        return name switch
        {
            "filekite_list_volumes" => explorer.ListVolumes(token),
            "filekite_space_browse" => explorer.Browse(McpSession.RequiredString(args, "path"), Flag(args, "large"),
                Number(args, "offset", 0, 0, int.MaxValue), Number(args, "limit", 50, 1, 100), token, OptionalString(args, "kind")),
            "filekite_search" => explorer.Search(OptionalString(args, "query") ?? throw new ArgumentException("Missing query."),
                OptionalString(args, "path"), OptionalString(args, "type"), Number(args, "offset", 0, 0, int.MaxValue), Number(args, "limit", 50, 1, 100), token),
            "filekite_inspect_path" => Inspect(GetPaths(args), token, detail),
            "filekite_recycle_paths" => Recycle(GetPaths(args), Flag(args, "confirmed"), OptionalString(args, "previewId"), token),
            _ => throw new RpcFault(-32602, $"Unknown tool: {name}")
        };
    }

    private object Recycle(string[] paths, bool confirmed, string? previewId, CancellationToken token)
    {
        using var guard = workbench.GuardRecycle(paths);
        var receipt = evidence.Recycle(paths, confirmed, token, previewId);
        explorer.Invalidate(receipt.InvalidatedPaths);
        return receipt;
    }

    internal Task<object> InitialAsync(WorkbenchLocation location, WindowSession session, string? viewId, CancellationToken token, bool wait = false, object? review = null) =>
        Task.Run(() => Initial(location, session, viewId, token, wait, review), token);

    private object Initial(WorkbenchLocation location, WindowSession session, string? viewId, CancellationToken token, bool wait, object? review)
    {
        var (module, tab, requested, query, mode) = location;
        var volumes = explorer.ListVolumes(token, includeCategories: module == "space" && review == null).Volumes;
        var path = requested ?? (module != "space" ? null : (volumes.FirstOrDefault(v => v.Indexed && v.TotalBytes.HasValue)
            ?? volumes.FirstOrDefault(v => v.TotalBytes.HasValue))?.Path);
        object? page = mode == "window" ? null : module switch
        {
            "search" when query.Length > 0 => explorer.Search(query, path, null, 0, 50, token),
            "space" when path != null => explorer.Browse(path, tab == "large", 0, 50, token),
            _ => null
        };
        var plan = module == "batch" && review == null ? workbench.LatestBatchPlan : null;
        var appearance = Profile.ReadAppearance();
        object Model(object? firstPage, object? batchPlan) =>
            new
            {
                module, tab, path, query, mode, volumes, page = firstPage, batchPlan, sessionId = session.Id, viewId,
                clientName = session.ClientName, Profile.ProfileDirectory, Profile.DefaultProfileDirectory, Profile.ProfileMismatch,
                appearance, review, waitForSelection = wait, replyStatus = viewId == null ? "host-managed" : wait ? "waiting" : "opened", requiresReconnect = false
            };
        var data = Model(page, plan);
        return JsonSerializer.SerializeToUtf8Bytes(data, McpSession.Json).Length < 1024 * 1024 - 2048 ? data : Model(null, null);
    }

    internal async Task<object[]> InspectForCommandAsync(string[] paths, CancellationToken token)
    {
        var reports = await Task.Run(() => JsonSerializer.SerializeToElement(Inspect(paths, token, InspectionDetails.Basic), McpSession.Json), token);
        var rows = reports.GetProperty("items").EnumerateArray().ToArray();
        if (JsonSerializer.SerializeToUtf8Bytes(rows, McpSession.Json).Length < 256 * 1024)
            return rows.Cast<object>().ToArray();
        return rows.Select((r, index) => (object)new
        {
            pathIndex = index, exists = r.GetProperty("exists"), category = r.GetProperty("category"),
            allocatedBytes = r.GetProperty("allocatedBytes"), @protected = r.GetProperty("protected"), partial = true,
            note = "Evidence excerpt. Call filekite_inspect_path for details."
        }).ToArray();
    }

    private object Inspect(string[] paths, CancellationToken token, InspectionDetails detail) =>
        inspect is null ? evidence.Inspect(paths, token, detail) : inspect(paths, token, detail);

    private static InspectionDetails ReadInspectionDetails(JsonElement args) => OptionalString(args, "detail")?.ToLowerInvariant() switch
    {
        null or "basic" => InspectionDetails.Basic,
        "ownership" => InspectionDetails.Ownership,
        "locks" => InspectionDetails.Locks,
        "directory" => InspectionDetails.Directory,
        "full" => InspectionDetails.Full,
        _ => throw new ArgumentException("Expected inspection detail: basic, ownership, locks, directory or full.")
    };

    internal static object Result(object data, string text) =>
        new { content = new[] { new { type = "text", text } }, structuredContent = data };
    internal static object DataResult(object data) => Result(data, JsonSerializer.Serialize(data, McpSession.Json));

    internal static string[] GetPaths(JsonElement args, string name = "paths", bool allowEmpty = false)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var paths) ||
            paths.ValueKind != JsonValueKind.Array || paths.GetArrayLength() > 10 || !allowEmpty && paths.GetArrayLength() == 0)
            throw new ArgumentException($"Supply {(allowEmpty ? "zero" : "one")} to ten paths in {name}.");
        return paths.EnumerateArray().Select(p => p.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.GetString())
            ? p.GetString()! : throw new ArgumentException("Each path must be a nonempty string.")).ToArray();
    }
    internal static string? OptionalString(JsonElement args, string key) =>
        args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(key, out var value) ? null :
            value.ValueKind == JsonValueKind.String ? value.GetString() : throw new ArgumentException($"Expected string: {key}");

    internal static bool Flag(JsonElement args, string key) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out var value) && value.GetBoolean();

    private static int Number(JsonElement args, string key, int fallback, int min, int max)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(key, out var value)) return fallback;
        if (value.TryGetInt32(out var n) && n >= min && n <= max) return n;
        throw new ArgumentException($"{key} must be an integer between {min} and {max}.");
    }
}
