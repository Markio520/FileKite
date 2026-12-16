using System.Text.Json;

namespace FileAssistant.McpServer;

internal sealed record WorkbenchLocation(string Module, string Tab, string? Path, string Query, string Mode)
{
    internal static readonly string[] Modules = ["space", "search", "staging", "batch", "cleanup"];

    internal static WorkbenchLocation Parse(JsonElement args, bool supportsApps)
    {
        string? Get(string key) => ToolService.OptionalString(args, key);
        var query = Get("query") ?? "";
        if (query.Length > 2048) throw new ArgumentException("Search text is limited to 2048 characters.");
        var tab = Get("tab");
        var module = Get("module") ?? (tab == "search" || tab == null && query.Length > 0 ? "search" : "space");
        tab = (module, tab) switch
        {
            ("space", null or "space") => "space",
            ("space", "growth" or "migrate") => tab,
            ("space", "large") => "large",
            ("search", null or "search") => "search",
            ("staging", null or "staging") => "staging",
            ("batch", null or "rename") => "rename",
            ("batch", "create") => "create",
            ("batch", "convert") => "convert",
            ("batch", "organize" or "copy") => "organize",
            ("cleanup", null or "duplicates") => "duplicates",
            ("cleanup", "residue" or "residual") => "residue",
            ("cleanup", "shred" or "recycle") => tab,
            ("cleanup", "locks" or "unlock") => "locks",
            _ => throw new ArgumentException("Unknown module or tab for this workbench view.")
        };
        var mode = Get("mode") switch
        {
            null or "auto" => supportsApps ? "embedded" : "window",
            "embedded" => "embedded",
            "window" => "window",
            _ => throw new ArgumentException("Expected auto, embedded or window.")
        };
        var path = Get("path");
        if (path != null)
        {
            path = ExplorerData.Normalize(path);
            if (module is "space" or "search" && File.Exists(path)) path = System.IO.Path.GetDirectoryName(path);
        }
        return new(module, tab, path, query, mode);
    }
}
