using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace FileAssistant.McpServer;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Indexing.LocalSearchFiles.PdfTextExtractor = Infrastructure.Engines.Pdf.PdfSearchTextExtractor.Extract;
        try
        {
            using var output = new StreamWriter(OpenProtocolOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            Console.SetOut(Console.Error); // Third-party discovery routines must never write to the protocol stream.
            var profile = args switch
            {
                [] => WorkbenchProfile.DefaultDirectory,
                ["--profile", { Length: > 0 } path] => Path.GetFullPath(path),
                _ => throw new ArgumentException("Usage: FileKite.McpServer.exe [--profile <directory>]")
            };
            using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
            using var session = new McpSession(profile);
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
                if (await session.DispatchAsync(line, Write, disconnect.Token) is { } reply) Write(reply);
            }
            try
            {
                while (!disconnect.IsCancellationRequested &&
                    await input.ReadLineAsync().WaitAsync(disconnect.Token) is { } line)
                {
                    pending.RemoveWhere(task => task.IsCompletedSuccessfully);
                    pending.Add(Handle(line));
                }
            }
            catch (IOException) { /* A client may disconnect while its window is still in use. */ }
            catch (OperationCanceledException) when (disconnect.IsCancellationRequested) { }
            finally { await disconnect.CancelAsync(); }
            await Task.WhenAll(pending);
            await session.WaitForCloseAsync();
            return 0;
        }
        catch (Exception error)
        {
            await Console.Error.WriteLineAsync(error.Message);
            return 1;
        }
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
