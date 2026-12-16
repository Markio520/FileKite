using System.Text;
using System.Text.Json;

namespace FileAssistant.McpServer;

internal static class AppResource
{
    internal const string Uri = "ui://filekite/explorer.html";
    internal const string Mime = "text/html;profile=mcp-app";
    internal static readonly object Meta = new { ui = new { prefersBorder = false } };

    public static object Describe() => new { uri = Uri, name = "FileKite AI Workbench", mimeType = Mime, _meta = Meta };

    // The HTML is immutable in the assembly. Serialize its large payload just once per host,
    // never caching a request id or material read from the live developer override.
    private static readonly Lazy<string> Embedded = new(() => Serialize(null));

    public static string ReadJson(string uri)
    {
        if (uri != Uri) throw new RpcFault(-32002, "Resource not found.");
        var path = Environment.GetEnvironmentVariable("FILEKITE_APP_HTML");
        return string.IsNullOrWhiteSpace(path) ? Embedded.Value : Serialize(path);
    }

    private static string Serialize(string? path) => JsonSerializer.Serialize(new
    {
        contents = new[] { new { uri = Uri, mimeType = Mime, text = Html(path), _meta = Meta } }
    }, McpSession.Json);

    internal static string Html() => Html(Environment.GetEnvironmentVariable("FILEKITE_APP_HTML"));

    private static string Html(string? devPath)
    {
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
