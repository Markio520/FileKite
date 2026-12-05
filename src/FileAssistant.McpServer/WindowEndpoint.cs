using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FileAssistant.McpServer;

// A private, single-request HTTP/1.1 endpoint. Only the native window holds credentials.
// No redirects, cookies, CORS, chunked bodies, persistent connections, or public bind.
internal sealed class WindowEndpoint : IDisposable
{
    internal const string Origin = "https://filekite-workbench.invalid";
    internal const string Document = Origin + "/explorer.html";
    internal const int MaxBytes = 2 * 1024 * 1024;
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly HttpClient client = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly CancellationTokenSource stop = new();
    private readonly SemaphoreSlim slots = new(12);
    private readonly Func<JsonElement, CancellationToken, Task<object>> dispatch;
    internal string Token { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    internal Uri Address { get; }

    public WindowEndpoint(Func<JsonElement, CancellationToken, Task<object>> dispatch)
    {
        this.dispatch = dispatch;
        listener.Start(16);
        Address = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/bridge");
        _ = AcceptAsync(stop.Token);
    }

    internal async Task<JsonElement> SendAsync(string json, CancellationToken token)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("This selection is too large.");
        using var request = new HttpRequestMessage(HttpMethod.Post, Address) { Content = new ByteArrayContent(bytes) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        request.Headers.Add("Origin", Origin);
        using var response = await client.SendAsync(request, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
    }

    private async Task AcceptAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await slots.WaitAsync(token).ConfigureAwait(false);
                var connection = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                _ = HandleAsync(connection, token);
            }
        }
        catch (Exception e) when (token.IsCancellationRequested && e is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private async Task HandleAsync(TcpClient connection, CancellationToken token)
    {
        using (connection)
        try
        {
            var stream = connection.GetStream();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            byte[] buffer = new byte[8192];
            int used = 0, end;
            do
            {
                int count = await stream.ReadAsync(buffer.AsMemory(used), deadline.Token).ConfigureAwait(false);
                if (count == 0) return;
                used += count;
                end = buffer.AsSpan(0, used).IndexOf("\r\n\r\n"u8);
                if (end < 0 && used == buffer.Length) { await Reply(400); return; }
            } while (end < 0);
            string[] lines = Encoding.ASCII.GetString(buffer, 0, end).Split("\r\n");
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines.Skip(1))
            {
                int colon = line.IndexOf(':');
                if (colon <= 0 || line[..colon].Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch != '-') ||
                    !headers.TryAdd(line[..colon], line[(colon + 1)..].Trim()))
                { await Reply(400); return; }
            }
            if (lines[0] != "POST /bridge HTTP/1.1" || headers.GetValueOrDefault("Host") != Address.Authority ||
                headers.GetValueOrDefault("Origin") != Origin || !CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(headers.GetValueOrDefault("Authorization") ?? ""), Encoding.ASCII.GetBytes("Bearer " + Token)))
            { await Reply(403); return; }
            if (headers.ContainsKey("Transfer-Encoding") || headers.GetValueOrDefault("Content-Type") != "application/json" ||
                !int.TryParse(headers.GetValueOrDefault("Content-Length"), NumberStyles.None, CultureInfo.InvariantCulture, out int length)
                || length is <= 0 or > MaxBytes || used - end - 4 > length)
            { await Reply(400); return; }
            byte[] body = new byte[length];
            int received = used - end - 4;
            buffer.AsMemory(end + 4, received).CopyTo(body);
            await stream.ReadExactlyAsync(body.AsMemory(received), deadline.Token).ConfigureAwait(false);
            object result;
            try
            {
                using var input = JsonDocument.Parse(body);
                result = await dispatch(input.RootElement, token).ConfigureAwait(false);
            }
            catch (Exception e) when (!token.IsCancellationRequested)
            { result = new { error = e.Message }; }
            await Reply(200, JsonSerializer.SerializeToUtf8Bytes(result, McpSession.Json));

            async Task Reply(int status, byte[]? payload = null)
            {
                var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {(status == 200 ? "OK" : "Rejected")}\r\nContent-Length: {payload?.Length ?? 0}\r\nContent-Type: application/json\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(head, token).ConfigureAwait(false);
                if (payload != null) await stream.WriteAsync(payload, token).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or SocketException or ObjectDisposedException) { }
        finally { slots.Release(); }
    }

    public void Dispose()
    {
        stop.Cancel();
        listener.Stop();
        client.Dispose();
        stop.Dispose();
    }
}
