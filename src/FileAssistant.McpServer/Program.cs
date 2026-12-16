using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace FileAssistant.McpServer;

internal static class Program
{
    // One timer for the broker. Small handshakes and idle pings do not force a collection.
    private static readonly Timer Idle = new(_ =>
    {
        if (Volatile.Read(ref requests) != 0 || Environment.TickCount64 - Volatile.Read(ref lastActivity) < 15_000) return;
        long allocated = GC.GetTotalAllocatedBytes();
        if (allocated - reclaimedAt < 8 * 1024 * 1024) return;
        reclaimedAt = allocated;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    });
    private static int requests;
    private static long lastActivity, reclaimedAt;

    private static async Task<int> Main(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Indexing.LocalSearchFiles.PdfTextExtractor = Infrastructure.Engines.Pdf.PdfSearchTextExtractor.Extract;
        try
        {
            if (args is ["--listen", { Length: > 0 } directory])
            {
                Console.SetOut(Console.Error);
                await ProfileTransport.RunAsync(Path.GetFullPath(directory));
                return 0;
            }
            using var output = new StreamWriter(OpenProtocolOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            Console.SetOut(Console.Error); // Third-party discovery routines must never write to the protocol stream.
            var profile = args switch
            {
                [] => WorkbenchProfile.DefaultDirectory,
                ["--profile", { Length: > 0 } path] => Path.GetFullPath(path),
                _ => throw new ArgumentException("Usage: FileKite.McpServer.exe [--profile <directory>]")
            };
            using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
            await ProfileTransport.RunAsync(profile, input, output);
            return 0;
        }
        catch (Exception error)
        {
            await Console.Error.WriteLineAsync(error.Message);
            return 1;
        }
    }

    internal static async Task ServeAsync(string profile, StreamReader input, StreamWriter output, WindowFactory factory)
    {
        using var session = new McpSession(profile, factory);
        using var disconnect = new CancellationTokenSource();
        var writing = new object();
        var pending = new HashSet<Task>();
        void Write(string message)
        {
            lock (writing)
            {
                if (disconnect.IsCancellationRequested) return;
                try
                {
                    output.WriteLine(message);
                    return;
                }
                catch (IOException) { }
            }
            disconnect.Cancel();
        }
        async Task Handle(string line)
        {
            Interlocked.Increment(ref requests);
            try
            {
                if (await session.DispatchAsync(line, Write, disconnect.Token) is { } reply) Write(reply);
            }
            finally
            {
                Volatile.Write(ref lastActivity, Environment.TickCount64);
                if (Interlocked.Decrement(ref requests) == 0) Idle.Change(15_100, Timeout.Infinite);
            }
        }
        try
        {
            while (!disconnect.IsCancellationRequested &&
                await input.ReadLineAsync().WaitAsync(disconnect.Token) is { } line)
            {
                pending.RemoveWhere(task => task.IsCompletedSuccessfully);
                var task = Handle(line);
                if (!task.IsCompletedSuccessfully) pending.Add(task);
            }
        }
        catch (IOException) { /* A client may disconnect while its window is still in use. */ }
        catch (OperationCanceledException) when (disconnect.IsCancellationRequested) { }
        finally { await disconnect.CancelAsync(); }
        await Task.WhenAll(pending);
        await session.WaitForCloseAsync();
    }

    private static Stream OpenProtocolOutput()
    {
        if (OperatingSystem.IsWindows() && Console.IsOutputRedirected)
        {
            var handle = new SafeFileHandle(GetStdHandle(-11), ownsHandle: false);
            if (!handle.IsInvalid)
            {
                // The Windows console stream silently discards writes to broken pipes.
                return new FileStream(handle, FileAccess.Write, bufferSize: 1);
            }
            handle.Dispose();
        }
        return Console.OpenStandardOutput();
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GetStdHandle(int standardHandle);
}
