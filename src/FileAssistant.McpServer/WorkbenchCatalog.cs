using System.Text.Json;

namespace FileAssistant.McpServer;

internal static class WorkbenchCatalog
{
    private static readonly object Text = new { type = "string", minLength = 1 };
    private static readonly object Flag = new { type = "boolean", @default = false };
    private static readonly object Paths = new { type = "array", items = Text, minItems = 1, maxItems = 100 };
    private static object Choice(params string[] values) => new { type = "string", @enum = values };
    private sealed record Spec(string Name, string Description, bool ReadOnly, object Fields, params string[] Required);
    private static readonly Spec[] Specs =
    [
        new("filekite_staging", "List, add, remove or clear path references in the profile's shared AI workbench basket.", false,
            new { action = Choice("list","add","remove","clear"), paths = Paths }, "action"),
        new("filekite_batch_preview", "Build a local batch diff for this connection. The latest preview expires after 30 minutes. Omit paths to use staging. Rename tokens: {name}, {date}, {parent}, {n}. Convert/organize default to a sibling output folder.", true,
            new { kind = Choice("rename","convert","organize"), paths = Paths, pattern = Text, prefix = new { type = "string" }, suffix = new { type = "string" },
                digits = new { type = "integer", minimum = 1, maximum = 12 }, destination = Text, format = Text,
                quality = new { type = "integer", minimum = 1, maximum = 100 }, layout = Choice("extension","flat","preserve","classify"), confirmed = Flag }, "kind"),
        new("filekite_batch_execute", "Return the existing diff in this connection. Execute that exact plan only after explicit confirmation. An expired or stale preview requires a fresh review.", false, new { planId = Text, confirmed = Flag }, "planId"),
        new("filekite_batch_undo", "Review or explicitly confirm undo of the last completed batch. Changed outputs are protected.", false, new { planId = Text, confirmed = Flag }, "planId"),
        new("filekite_batch_status", "Read the current plan, undo state and supported conversion targets shared by all paths. Omit paths to inspect staging.", true, new { paths = Paths }),
        new("filekite_cleanup_scan", "Read-only exact duplicate scan, BCU application ownership/residue evidence, or process lock inspection. Specify local target paths.", true,
            new { kind = Choice("duplicates","residue","locks"), paths = Paths, minBytes = new { type = "integer", minimum = 0 } }, "kind","paths"),
        new("filekite_unlock", "Review selected lock owners from a scan; explicitly confirm to request a normal window close. Unsaved changes may require attention.", false,
            new { scanId = Text, pids = new { type = "array", items = new { type = "integer", minimum = 1 }, minItems = 1, maxItems = 100 }, confirmed = Flag }, "scanId","pids")
    ];
    public static readonly HashSet<string> Names = Specs.Select(spec => spec.Name).ToHashSet(StringComparer.Ordinal);
    public static readonly object[] All = Specs.Select(spec => new
    {
        name = spec.Name, description = spec.Description,
        inputSchema = new { type = "object", properties = spec.Fields, required = spec.Required, additionalProperties = false },
        annotations = new { readOnlyHint = spec.ReadOnly, destructiveHint = !spec.ReadOnly, openWorldHint = false },
        _meta = new { ui = new { visibility = new[] { "model", "app" } } }
    }).ToArray();

    internal static void Validate(string name, JsonElement args)
    {
        var spec = Specs.First(s => s.Name == name);
        if (args.ValueKind == JsonValueKind.Undefined && spec.Required.Length == 0) return;
        if (args.ValueKind != JsonValueKind.Object) throw new ArgumentException("Tool arguments must be an object.");
        foreach (var key in spec.Required)
            if (!args.TryGetProperty(key, out _)) throw new ArgumentException("Missing argument: " + key);
        foreach (var property in args.EnumerateObject())
            if (spec.Fields.GetType().GetProperty(property.Name) is null) throw new ArgumentException("Unknown argument: " + property.Name);
    }
}
