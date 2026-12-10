using System.Text.Json;
using System.Text.Json.Serialization;

namespace FileAssistant.Core.Settings;

public enum ExplorerAction { Default, Stage, Rename, Convert, Analyze, Search, Create, Organize, Duplicates, Unlock }

[Flags]
public enum ExplorerMenuItems
{
    None = 0, Stage = 1, Search = 2, Create = 4, Rename = 8, Convert = 16, Organize = 32,
    Analyze = 64, Duplicates = 128, Unlock = 256,
    All = Stage | Search | Create | Rename | Convert | Organize | Analyze | Duplicates | Unlock
}

internal sealed class ExplorerMenuItemsJsonConverter : JsonConverter<ExplorerMenuItems>
{
    public override ExplorerMenuItems Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var bits))
            return (ExplorerMenuItems)bits & ExplorerMenuItems.All;
        if (reader.TokenType == JsonTokenType.String)
        {
            var names = reader.GetString()!;
            if (Enum.TryParse<ExplorerMenuItems>(names, ignoreCase: true, out var items))
                return items & ExplorerMenuItems.All;

            // Older profiles and settings exports can contain the retired Explorer flag by name.
            var legacy = names.Split(',', StringSplitOptions.TrimEntries);
            var retained = legacy.Where(name => !name.Equals("PasteFile", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (retained.Length == 0) return ExplorerMenuItems.None;
            if (retained.Length < legacy.Length && Enum.TryParse<ExplorerMenuItems>(string.Join(',', retained), ignoreCase: true, out items))
                return items & ExplorerMenuItems.All;
        }
        throw new JsonException("无法读取资源管理器菜单选项。");
    }

    public override void Write(Utf8JsonWriter writer, ExplorerMenuItems value, JsonSerializerOptions options) =>
        writer.WriteStringValue((value & ExplorerMenuItems.All).ToString());
}

public static class ExplorerMenuCatalog
{
    public static readonly (ExplorerMenuItems Item, string Label, string English, int Group)[] Commands =
    [
        (ExplorerMenuItems.Stage, "加入暂存区", "Add to staging", 0),
        (ExplorerMenuItems.Search, "在此位置搜索", "Search here", 0),
        (ExplorerMenuItems.Create, "在此批量创建", "Batch create here", 0),
        (ExplorerMenuItems.Rename, "批量改名", "Batch rename", 0),
        (ExplorerMenuItems.Convert, "格式转换", "Convert files", 0),
        (ExplorerMenuItems.Organize, "复制与整理", "Copy and organize", 0),
        (ExplorerMenuItems.Analyze, "分析空间占用", "Analyze disk usage", 1),
        (ExplorerMenuItems.Duplicates, "查找重复文件", "Find duplicates", 1),
        (ExplorerMenuItems.Unlock, "查看谁在占用 / 解锁", "Find locking processes / unlock", 2)
    ];
}

public sealed record ExplorerActivation(ExplorerAction Action, string[] Paths)
{
    public static ExplorerActivation? Parse(IReadOnlyList<string> arguments)
    {
        var action = ExplorerAction.Default;
        int start = 0;
        if (arguments.Count > 0 && arguments[0] == "--filekite")
        {
            if (arguments.Count < 3) return null;
            action = arguments[1] switch
            {
                "stage" => ExplorerAction.Stage, "rename" => ExplorerAction.Rename,
                "convert" => ExplorerAction.Convert, "analyze" => ExplorerAction.Analyze,
                "search" => ExplorerAction.Search, "create" => ExplorerAction.Create, "organize" => ExplorerAction.Organize,
                "duplicates" => ExplorerAction.Duplicates, "unlock" => ExplorerAction.Unlock,
                _ => ExplorerAction.Default
            };
            if (action == ExplorerAction.Default) return null;
            start = 2;
        }
        var paths = new List<string>();
        foreach (var arg in arguments.Skip(start))
        {
            if (string.IsNullOrWhiteSpace(arg) || !Path.IsPathFullyQualified(arg)) continue;
            try { paths.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(arg))); }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { }
        }
        return action != ExplorerAction.Default && paths.Count == 0 ? null : new(action, paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }
}
