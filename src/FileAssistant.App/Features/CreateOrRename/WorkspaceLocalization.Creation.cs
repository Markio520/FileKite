using FileAssistant.App.Features.Settings;

namespace FileAssistant.App.Controls;

public sealed partial class WorkspaceLocalization
{
    private static bool TryTranslateBatch(string source, out string text)
    {
        const string targets = "创建到：选中的 ";
        const string folders = " 个文件夹";
        const string conflict = "目标中已有不同类型的同名项目：";
        if (source.StartsWith(conflict, StringComparison.Ordinal))
        {
            text = InterfaceText.Get(conflict, "An item of another type already uses this name: ") + source[conflict.Length..];
            return true;
        }
        if (source.StartsWith("仅选", StringComparison.Ordinal) && source.IndexOf(" (", StringComparison.Ordinal) is var end && end > 2)
        {
            var kind = source[2..end];
            var label = kind switch
            {
                "图片" => "images", "文本文档" => "documents", "演示文稿" => "presentations",
                "表格" => "spreadsheets", "音频" => "audio", "视频" => "videos", "其他文件" => "other files", _ => kind
            };
            text = InterfaceText.Get(source, "Select only " + label + source[end..]);
            return true;
        }
        if (source.StartsWith("已勾选 ", StringComparison.Ordinal) && source.EndsWith(" 项被筛选隐藏，仍会一并处理）", StringComparison.Ordinal))
        {
            var numbers = source.Split(' ');
            if (numbers.Length == 5)
            {
                text = InterfaceText.Get(source, $"{numbers[1]} selected, including {numbers[3]} hidden by filters. All will be processed.");
                return true;
            }
        }
        if (source.StartsWith("仅重试 ", StringComparison.Ordinal) && source.EndsWith(" 项", StringComparison.Ordinal))
        {
            text = InterfaceText.Get(source, $"Retrying only {source[4..^2]} items");
            return true;
        }
        if (source.Contains(" · ", StringComparison.Ordinal))
        {
            var parts = source.Split(" · ");
            if (parts.All(part => part is "前缀" or "后缀" or "替换" or "删除" or "大小写"))
            {
                text = string.Join(" · ", parts.Select(Translate));
                return true;
            }
        }
        var english = source switch
        {
            "正在复制" => "Copying", "正在移动" => "Moving", "正在改名" => "Renaming",
            "正在创建" => "Creating", "正在转换" => "Converting",
            "清空全部手改" => "Clear all manual edits",
            "处理所有目录中手改过的项目，包括当前未显示的项目。勾选不影响此范围。" => "All manual edits across folders will be applied, including hidden items. Selection does not limit this batch.",
            "前缀" => "Prefix", "后缀" => "Suffix", "替换" => "Replace", "删除" => "Delete",
            "大小写" => "Case", "未启用" => "Off",
            "清除全部勾选" => "Clear all selections", "上次结果" => "Last results",
            "撤回本次" => "Undo this move", "定位首个输出文件" => "Show first output in folder",
            "全部展开" => "Expand all", "全部折叠" => "Collapse all",
            "剩余全部编号保留" => "Keep both for all remaining conflicts",
            "同名冲突已处理，请核对去向。" => "Conflicts resolved. Review the destinations.",
            "退出多选" => "Exit multi-select",
            "编号微调" => "Numbering options",
            "左侧选择父目录，在中央大纲填写名称。确认创建后才会写入磁盘。" => "Choose a parent folder on the left and enter names in the center outline. Files are written only after confirmation.",
            "此处保留原扩展名。更改文件类型请在中央大纲重新添加。" => "The extension stays unchanged. To change file type, add it again in the center outline.",
            _ when source.StartsWith(targets, StringComparison.Ordinal) && source.EndsWith(folders, StringComparison.Ordinal)
                => $"Create in {source[targets.Length..^folders.Length]} selected folders",
            _ => null
        };
        text = english is null ? "" : InterfaceText.Get(source, english);
        return english is not null;
    }
}
