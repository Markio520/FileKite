using System.Text.Json;

namespace FileAssistant.McpServer;

internal static class WorkbenchCatalog
{
    private static readonly object Text = new { type = "string", minLength = 1 };
    private static readonly object Flag = new { type = "boolean", @default = false };
    private static readonly object Paths = new { type = "array", items = Text, minItems = 1, maxItems = 100 };
    private static readonly object OptionalText = new { type = "string" };
    private static readonly object Integer = new { type = "integer" };
    private static object ListOf(object fields, params string[] required) => new
    {
        type = "array", minItems = 1, maxItems = 1000,
        items = new { type = "object", properties = fields, required, additionalProperties = false }
    };
    private static object Choice(params string[] values) => new { type = "string", @enum = values };
    private sealed record Spec(string Name, string Description, bool ReadOnly, object Fields, params string[] Required);
    private static readonly Spec[] Specs =
    [
        new("filekite_staging", "List, add, remove or clear path references in the profile's shared AI workbench basket.", false,
            new { action = Choice("list","add","remove","clear"), paths = Paths }, "action"),
        new("filekite_batch_preview", "Build a local batch diff for this connection. The latest preview expires after 30 minutes. For create use destination and entries [{relativePath,isDirectory,template?}]. For rename use items [{source,target}] with a new name in the same folder (extension retained) or supply paths and naming rules. Omit paths to use staging. Rename tokens: {name}, {date}, {parent}, {n}. Convert/organize default to a sibling output folder.", true,
            new { kind = Choice("rename","create","convert","organize"),
                items = ListOf(new { source = Text, target = Text }, "source", "target"),
                entries = ListOf(new { relativePath = Text, isDirectory = new { type = "boolean" }, template = Text }, "relativePath"),
                find = OptionalText, replacement = OptionalText, delete = OptionalText, removeAt = Integer, removeCount = Integer,
                @case = Choice("unchanged","lower","upper"), start = Integer, step = Integer, numberPerDirectory = Flag,
                order = Choice("input","name","modified"), renameFolders = new { type = "boolean", @default = true },
                folderContents = Flag, includeSubfolders = Flag, move = Flag, conflict = Choice("skip","number","block"), paths = Paths, pattern = Text, prefix = new { type = "string" }, suffix = new { type = "string" },
                digits = new { type = "integer", minimum = 1, maximum = 12 }, destination = Text, format = Text,
                quality = new { type = "integer", minimum = 1, maximum = 100 }, layout = Choice("extension","flat","preserve","classify"), confirmed = Flag }, "kind"),
        new("filekite_batch_execute", "Return the existing diff in this connection. Execute that exact plan only after explicit confirmation. An expired or stale preview requires a fresh review.", false, new { planId = Text, confirmed = Flag }, "planId"),
        new("filekite_batch_undo", "Review or explicitly confirm undo of the last completed batch. Changed outputs are protected.", false, new { planId = Text, confirmed = Flag }, "planId"),
        new("filekite_batch_status", "Read the current plan, undo state and supported conversion targets shared by all paths. Omit paths to inspect staging.", true, new { paths = Paths }),
        new("filekite_cleanup_scan", "Read-only exact duplicate scan, BCU application ownership/residue evidence, or process lock inspection. Specify local target paths.", true,
            new { kind = Choice("duplicates","residue","locks"), paths = Paths, minBytes = new { type = "integer", minimum = 0 } }, "kind","paths"),
        new("filekite_cancel_review", "Discard the specified pending workbench review in this connection.", false,
            new { id = Text }, "id"),
        new("filekite_clean_residue", "Review selected remnants from a residue scan, then confirm with the same scan, paths and recycle previewId.", false,
            new { scanId = Text, paths = Paths, confirmed = Flag, previewId = Text }, "scanId", "paths"),
        new("filekite_quicklook", "Read bounded local text, image thumbnail, PDF first page or metadata.", true, new { path = Text }, "path"),
        new("filekite_space_growth", "List, capture or compare folder size snapshots in this profile.", false,
            new { action = Choice("list","capture","compare"), path = Text, baselineId = Text }, "action","path"),
        new("filekite_folder_migrate", "Preview a folder migration or ledger restore. Confirm only the reviewed paths and previewId.", false,
            new { action = Choice("list","migrate","restore"), source = Text, target = Text, recordId = Text, confirmed = Flag, previewId = Text }, "action"),
        new("filekite_shred_paths", "Irreversible overwrite. Preview exact paths and passes with confirmed=false; confirm with the returned previewId.", false,
            new { paths = Paths, passes = new { type = "integer", @enum = new[]{1,3} }, confirmed = Flag, previewId = Text }, "paths","confirmed"),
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
