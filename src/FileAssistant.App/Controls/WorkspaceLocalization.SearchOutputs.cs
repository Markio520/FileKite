using FileAssistant.App.Features.Settings;

namespace FileAssistant.App.Controls;

public sealed partial class WorkspaceLocalization
{
    private static string? TranslateSearchOutputs(string text)
    {
        string? english = text switch
        {
            "更多 ⋯" => "More ⋯",
            "搜索名称、路径或任务" => "Search names, paths or tasks",
            "清除搜索" => "Clear search",
            "记录已变化，请重新确认。" => "Records changed. Review again before clearing.",
            "已清空输出记录，磁盘文件保留。" => "Output records cleared. Files on disk were kept.",
            "点击放大预览，正文可双击放大" => "Click to enlarge. Double-click text to enlarge.",
            "重试预览" => "Retry preview",
            "文件内容预览" => "File preview",
            "暂时无法显示此预览，可打开原文件查看。" => "Preview unavailable. Open the original file to view it.",
            "文件夹" => "Folder",
            "PDF 首页" => "First PDF page",
            "视频首帧" => "First video frame",
            "PSD 合成层" => "PSD composite",
            "PSB 合成层" => "PSB composite",
            "AI 预览" => "AI preview",
            "此文件没有可显示的文本预览。" => "This file has no text to preview.",
            "仅预览文件开头" => "Showing the start of the file",
            "暂不支持此格式的内容预览。" => "Preview is unavailable for this format.",
            "未找到 Word 文档正文。" => "Word document body not found.",
            "此 Word 文档没有可提取的文字。" => "This Word document contains no extractable text.",
            "Word 正文速览 · 仅显示开头" => "Word preview · Start only",
            "Word 正文速览" => "Word preview",
            "大小请输入非负数字，最多支持 9,223,372,036,854,775,807 字节。" => "Enter a size between 0 and 9,223,372,036,854,775,807 bytes.",
            "填写最小或最大大小；留空的一端表示不限。" => "Enter a minimum or maximum size. Leave either blank for no limit.",
            "最小大小不能大于最大大小，请调整区间。" => "The minimum size cannot exceed the maximum.",
            "选择开始或结束日期；结束日期包含当天。" => "Choose a start or end date. The end date is included.",
            "开始日期不能晚于结束日期，请调整区间。" => "The start date cannot be later than the end date.",
            "结束日期需早于 9999 年 12 月 31 日。" => "Choose an end date before December 31, 9999.",
            "日期超出当前时区可用范围。" => "The date is out of range for this time zone.",
            "正在搜索…" => "Searching…",
            "正在更新搜索 · 列表暂时显示上次结果…" => "Searching · Showing previous results…",
            "正在加载更多，已加载文件仍可使用…" => "Loading more. Loaded files remain available…",
            "已停止加载，已加载文件仍可使用" => "Loading stopped. Loaded files remain available.",
            "搜索已取消 · 列表保留已找到的匹配" => "Search cancelled · Keeping matches found so far",
            "搜索已取消 · 列表保留上次结果，可刷新重试" => "Search cancelled · Keeping previous results. Refresh to retry.",
            "已取消搜索 · 可修改条件或刷新" => "Search cancelled · Adjust filters or refresh",
            "正在检查文件并加入暂存区…" => "Checking files and adding to Staging…",
            "无法加入暂存区，请检查文件路径后重试。" => "Could not add to Staging. Check the paths and try again.",
            "无法完成此操作，请检查文件访问权限后重试。" => "Check file permissions and try again.",
            "索引在查询期间发生变化，请刷新获取最新结果。" => "The index changed during the search. Refresh for the latest results.",
            "无法打开文件夹选择器，请重试，或从左侧目录导航选择文件夹。" => "Could not open the folder picker. Try again or choose a folder on the left.",
            _ => null
        };
        if (english != null) return InterfaceText.Get(text, english);
        if (text.StartsWith("正在更新搜索（列表为上次结果） · ", StringComparison.Ordinal))
            return InterfaceText.Get("正在更新搜索（列表为上次结果） · ", "Updating previous results · ") +
                Translate(text["正在更新搜索（列表为上次结果） · ".Length..]);
        if (text.StartsWith("正在扫描 · 已发现 ", StringComparison.Ordinal))
            return InterfaceText.Get(text, text.Replace("正在扫描 · 已发现 ", "Scanning · ").Replace(" 项", " found"));
        if (text.StartsWith("正在查找正文 · 已扫描 ", StringComparison.Ordinal))
            return InterfaceText.Get(text, text.Replace("正在查找正文 · 已扫描 ", "Contents · ").Replace(" 项，找到 ", " scanned · ").Replace(" 项", " found"));
        if (text.StartsWith("已复制 ", StringComparison.Ordinal) && text.Contains(" 项的", StringComparison.Ordinal))
            return InterfaceText.Get(text, text.Replace("已复制 ", "Copied ").Replace(" 项的完整路径", " full paths").Replace(" 项的名称", " names"));
        if (text.StartsWith("已加入 ", StringComparison.Ordinal) && text.Contains(" · 重复 ", StringComparison.Ordinal))
            return InterfaceText.Get(text, text.Replace("已加入 ", "Added ").Replace(" 项 · 重复 ", " · Duplicates ")
                .Replace(" 项 · 不支持 ", " · Unsupported ").Replace(" 项 · 失效或不可访问 ", " · Unavailable ")
                .Replace("；打开文件暂存区可查看明细。", ". Open Staging for details.").Replace(" 项", ""));
        return null;
    }
}
