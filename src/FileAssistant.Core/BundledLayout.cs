namespace FileAssistant.Core;

public static class BundledLayout
{
    public static string AppDirectory { get; } = FindAppDirectory();

    private static string FindAppDirectory()
    {
        var runtime = new DirectoryInfo(AppContext.BaseDirectory);
        if (runtime.Name.Equals("Runtime", StringComparison.OrdinalIgnoreCase) &&
            runtime.Parent is { } app && app.Name.Equals("app", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(Path.Combine(runtime.FullName, "FileAssistant.App.deps.json")))
            return app.FullName;
        return Path.TrimEndingDirectorySeparator(runtime.FullName);
    }
}
