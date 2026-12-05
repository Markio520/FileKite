using System.Text;

namespace FileAssistant.McpServer;

internal static class AppResource
{
    internal const string Uri = "ui://filekite/explorer.html";
    internal const string Mime = "text/html;profile=mcp-app";
    internal static readonly object Meta = new { ui = new { prefersBorder = false } };

    public static object Describe() => new { uri = Uri, name = "FileKite AI Workbench", mimeType = Mime, _meta = Meta };

    public static object Read(string uri)
    {
        if (uri != Uri) throw new RpcFault(-32002, "Resource not found.");
        return new { contents = new[] { new { uri, mimeType = Mime, text = Html(), _meta = Meta } } };
    }

    internal static string Html()
    {
        var devPath = Environment.GetEnvironmentVariable("FILEKITE_APP_HTML");
        using var stream = string.IsNullOrWhiteSpace(devPath)
            ? typeof(AppResource).Assembly.GetManifestResourceStream("FileKite.explorer.html")
                ?? throw new FileNotFoundException("Embedded explorer.html is missing.")
            : File.Open(devPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length is 0 or >= 2 * 1024 * 1024)
            throw new IOException("explorer.html must be nonempty and smaller than 2 MiB.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
