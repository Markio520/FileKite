namespace FileAssistant.Core.Settings;

public static class WheelCatalog
{
    private sealed record Entry(string Id, string Zh, string En, string Detail, string DetailEn, string Icon);
    private static readonly Entry[] Entries =
    [
        new("fk-search", "悬浮搜索", "Floating search", "全盘搜索文件与应用", "Search files and apps", "search"),
        new("fk-stage", "加入暂存区", "Add to staging", "收集当前选中文件", "Stage the selected files", "staging"),
        new("fk-convert", "格式转换", "Convert files", "本地离线互转", "Convert files locally", "convert"),
        new("fk-rename", "批量改名", "Batch rename", "规则与自定义改名", "Rename files by rule", "rename"),
        new("fk-dup", "文件查重", "Find duplicates", "精确重复与多图对比", "Review duplicate files", "dup"),
        new("fk-space", "空间分析", "Disk usage", "扫盘矩形图", "Explore the disk treemap", "space"),
        new("fk-unlock", "解除占用", "File unlocker", "排查锁文件进程", "Inspect processes using a file", "unlock"),
        new("fk-mem", "安全释放内存", "Free memory safely", "保留搜索、分析结果和任务", "Keep search results, analyses and tasks", "broom"),
        new("fk-shelf", "展开/收起文件筐", "Toggle file shelf", "显示或收起悬浮文件筐", "Expand or collapse the floating shelf", "pin"),
        new("fk-shelf-add", "选中项加入文件筐", "Add selection to shelf", "只记录本地文件和文件夹引用", "Keep local file and folder references only", "staging"),
        new("wheel-next", "下一页 ↻", "Next page ↻", "切换至下一页轮盘", "Switch to the next wheel page", "next"),
        new("f-dl", "下载目录", "Downloads", "打开下载文件夹", "Open Downloads", "folder"),
        new("f-desk", "桌面目录", "Desktop", "打开桌面文件夹", "Open Desktop", "folder"),
        new("f-doc", "文档目录", "Documents", "打开文档文件夹", "Open Documents", "folder"),
        new("sys-shot", "区域截图", "Screen snip", "Win + Shift + S", "Win + Shift + S", "shot"),
        new("sys-clip", "剪贴板", "Clipboard", "Win + V", "Win + V", "clip"),
        new("sys-desk", "显示桌面", "Show desktop", "Win + D", "Win + D", "desk"),
        new("sys-term", "打开终端", "Open terminal", "Windows Terminal", "Windows Terminal", "term"),
        new("sys-mute", "静音切换", "Toggle mute", "系统主音量开关", "Toggle system mute", "mute"),
        new("sys-lock", "锁定电脑", "Lock computer", "Win + L", "Win + L", "lock"),
        new("hk-copy", "复制", "Copy", "Ctrl + C", "Ctrl + C", "key"),
        new("hk-paste", "粘贴", "Paste", "Ctrl + V", "Ctrl + V", "key"),
        new("hk-undo", "撤销", "Undo", "Ctrl + Z", "Ctrl + Z", "key")
    ];
    private static readonly Dictionary<string, Entry> ById = Entries.ToDictionary(e => e.Id, StringComparer.Ordinal);
    public static IReadOnlyList<WheelAction> BuiltIns { get; } = Entries.Select(e => new WheelAction(e.Id, e.Zh, Icon: e.Icon)).ToArray();
    public static readonly string[] IconKeys = ["key", "bolt", "star", "shot", "clip", "desk", "term", "mute", "lock", "play", "pin", "globe", "folder", "file", "app", "search"];

    public static string Category(WheelAction action) => action.Id switch
    {
        "file" or "f-dl" or "f-desk" or "f-doc" => "file",
        _ when action.Id.StartsWith("fk-", StringComparison.Ordinal) || action.Id == "wheel-next" => "filekite",
        _ => "syskey"
    };
    public static string Label(WheelAction action, bool english) => ById.TryGetValue(action.Id, out var e)
        ? english ? e.En : e.Zh : action.Label;
    public static string Description(WheelAction action, bool english) => ById.TryGetValue(action.Id, out var e)
        ? english ? e.DetailEn : e.Detail : action.Value;
    public static bool IsCustom(WheelAction? a) => a?.Id?.StartsWith("key-", StringComparison.Ordinal) == true;
    public static bool IsValid(WheelAction? action) => action?.Id != null && (ById.ContainsKey(action.Id) ||
        action.Id == "fk-preset" && Guid.TryParseExact(action.Value, "N", out var id) && id != Guid.Empty && !string.IsNullOrWhiteSpace(action.Label) ||
        action.Id == "file" && !string.IsNullOrWhiteSpace(action.Value) && Path.IsPathFullyQualified(action.Value) ||
        IsCustom(action) && !string.IsNullOrWhiteSpace(action.Label) && ShortcutChord.TryParse(action.Value, out _));

    public static WheelAction FromPath(string path)
    {
        var leaf = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var icon = Directory.Exists(path) ? "folder" : ext is ".exe" or ".lnk" or ".cmd" or ".bat" or ".msi" ? "app" : "file";
        var title = icon == "app" ? Path.GetFileNameWithoutExtension(leaf) : leaf;
        return new("file", string.IsNullOrEmpty(title) ? path : title, path, icon);
    }
}
