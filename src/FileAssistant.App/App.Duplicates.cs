namespace FileAssistant.App;

public partial class App
{
    private event EventHandler<IReadOnlyList<string>>? duplicatesRemoved;
    internal static void ShowDuplicates(string? directory = null, string? reference = null) =>
        ((MainWindow)Window).WorkspacePage?.OpenDuplicates(directory, reference);

    internal static void NotifyDuplicatesRemoved(IReadOnlyList<string> paths)
    {
        var app = (App)Current;
        app.duplicatesRemoved?.Invoke(app, paths);
    }
}
