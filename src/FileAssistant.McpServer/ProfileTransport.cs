using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace FileAssistant.McpServer;

// Only stdio is proxied. Each connection still owns its tool service, receipts and cancellation tokens.
internal static class ProfileTransport
{
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    private static readonly UTF8Encoding Utf8 = new(false);

    internal static async Task RunAsync(string profile, StreamReader? input = null, StreamWriter? output = null)
    {
        var key = WorkbenchProfile.Resolve(profile).ProfileDirectory.ToUpperInvariant();
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        var name = "FileKite.Workbench." + Convert.ToHexString(SHA256.HashData(Utf8.GetBytes($"{identity.User}|{process.SessionId}|{key}")));
        NamedPipeServerStream Server(bool first) => new(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, Options | (first ? PipeOptions.FirstPipeInstance : 0));
        NamedPipeServerStream listener;
        for (int attempt = 0; ; attempt++)
        {
            try { listener = Server(true); break; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (input == null || output == null) return; // Another host won the election.
                using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, Options);
                try { await client.ConnectAsync(1500); }
                catch (TimeoutException) when (attempt < 2) { continue; }
                using var reader = new StreamReader(client, Utf8, leaveOpen: true);
                // No requests have been sent yet. If the previous host is retiring, elect again.
                if (await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)) != "FileKite/1")
                {
                    if (attempt < 2) continue;
                    throw new IOException("The workbench host closed before accepting the connection.");
                }
                using var writer = new StreamWriter(client, Utf8, leaveOpen: true) { AutoFlush = true };
                var upstream = Task.Run(() => Forward(input, writer));
                var downstream = Forward(reader, output);
                await await Task.WhenAny(upstream, downstream);
                return;
            }
        }

        var host = new WindowHost(profile);
        using var lifetime = new CancellationTokenSource();
        var active = input == null ? 0 : 1;
        void Release()
        {
            lock (lifetime) if (--active == 0) lifetime.Cancel();
        }
        async Task ServePeer(NamedPipeServerStream peer)
        {
            using (peer)
            using (var reader = new StreamReader(peer, Utf8, leaveOpen: true))
            using (var writer = new StreamWriter(peer, Utf8, leaveOpen: true) { AutoFlush = true })
            {
                try
                {
                    await writer.WriteLineAsync("FileKite/1");
                    await Program.ServeAsync(profile, reader, writer, host.Connect);
                }
                catch (IOException) { }
                finally { Release(); }
            }
        }
        async Task Accept()
        {
            try
            {
                bool unclaimed = input == null;
                while (!lifetime.IsCancellationRequested)
                {
                    if (unclaimed)
                    {
                        // Limit only the first accept. A delayed timer must never terminate a live session.
                        using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        try { await listener.WaitForConnectionAsync(startup.Token); }
                        catch (OperationCanceledException) when (startup.IsCancellationRequested) { return; }
                        unclaimed = false;
                    }
                    else await listener.WaitForConnectionAsync(lifetime.Token);
                    lock (lifetime)
                    {
                        if (lifetime.IsCancellationRequested) break;
                        active++;
                    }
                    var peer = listener;
                    listener = Server(false);
                    _ = ServePeer(peer);
                }
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            finally { listener.Dispose(); }
        }
        var accepting = Accept();
        if (input != null && output != null)
        {
            try { await Program.ServeAsync(profile, input, output, host.Connect); }
            finally { Release(); }
        }
        await accepting;
    }

    private static async Task Forward(StreamReader input, StreamWriter output)
    {
        while (await input.ReadLineAsync() is { } line) await output.WriteLineAsync(line);
    }
}
