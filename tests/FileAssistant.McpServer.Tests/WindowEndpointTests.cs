using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using FileAssistant.McpServer;

namespace FileAssistant.McpServer.Tests;

public sealed class WindowEndpointTests
{
    [Fact]
    public async Task SessionBindsIPv4LoopbackAndRoundTripsOnlyItsOwnCredentials()
    {
        int calls = 0;
        using var endpoint = new WindowEndpoint((data, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult<object>(new { count = data.GetProperty("count").GetInt32() + 1 });
        });
        using var other = new WindowEndpoint((_, _) => Task.FromResult<object>(0));
        Assert.Equal("127.0.0.1", endpoint.Address.Host);
        Assert.NotEqual(endpoint.Address.Port, other.Address.Port);
        Assert.NotEqual(endpoint.Token, other.Token);
        Assert.Equal(8, (await endpoint.SendAsync("""{"count":7}""", default)).GetProperty("count").GetInt32());
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        foreach (var (origin, token, host) in new[]
        {
            ((string?)null, endpoint.Token, endpoint.Address.Authority),
            ("null", endpoint.Token, endpoint.Address.Authority),
            ("https://other.invalid", endpoint.Token, endpoint.Address.Authority),
            (WindowEndpoint.Origin, other.Token, endpoint.Address.Authority),
            (WindowEndpoint.Origin, "", endpoint.Address.Authority),
            (WindowEndpoint.Origin, endpoint.Token, $"localhost:{endpoint.Address.Port}")
        })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint.Address) { Content = new ByteArrayContent("{}"u8.ToArray()) };
            request.Content.Headers.ContentType = new("application/json");
            request.Headers.Host = host;
            if (origin != null) request.Headers.Add("Origin", origin);
            if (token.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await http.SendAsync(request);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
        }
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task AmbiguousOrUnboundedRequestsNeverReachLocalToolDispatcher()
    {
        int called = 0;
        using var endpoint = new WindowEndpoint((_, _) => Task.FromResult<object>(Interlocked.Increment(ref called)));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        foreach (var extra in new[] { "Host: other.invalid\r\nContent-Length: 2", "Content-Length: 2\r\nContent-Length: 2",
                    "Transfer-Encoding: chunked\r\nContent-Length: 2", "Content-Length: 3000000" })
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, endpoint.Address.Port, timeout.Token);
            var stream = client.GetStream();
            var headers = $"POST /bridge HTTP/1.1\r\nHost: {endpoint.Address.Authority}\r\nOrigin: {WindowEndpoint.Origin}\r\nAuthorization: Bearer {endpoint.Token}\r\nContent-Type: application/json\r\n{extra}\r\n\r\n{{}}";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), timeout.Token);
            using var reader = new StreamReader(stream);
            Assert.StartsWith("HTTP/1.1 400", await reader.ReadLineAsync(timeout.Token));
        }
        Assert.Equal(0, called);
    }
}
