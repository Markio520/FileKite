namespace FileAssistant.Core.Settings;

public enum ExplorerAction { Default, Stage, Rename, Convert, Analyze }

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
                "convert" => ExplorerAction.Convert, "analyze" => ExplorerAction.Analyze, _ => ExplorerAction.Default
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
