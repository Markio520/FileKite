namespace FileAssistant.Core.Settings;

public enum ExplorerAction { Default, Stage, Rename, Convert, Analyze, Search, Create, Organize, Duplicates, Unlock }

[Flags]
public enum ExplorerMenuItems
{
    None = 0, Stage = 1, Search = 2, Create = 4, Rename = 8, Convert = 16, Organize = 32,
    Analyze = 64, Duplicates = 128, Unlock = 256, All = 511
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
                "duplicates" => ExplorerAction.Duplicates, "unlock" => ExplorerAction.Unlock, _ => ExplorerAction.Default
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
