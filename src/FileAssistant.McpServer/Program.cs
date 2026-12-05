using System.Text;

namespace FileAssistant.McpServer;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        Console.SetOut(Console.Error); // Third-party discovery routines must never write to the protocol stream.
        try
        {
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
                    try { output.WriteLine(message); }
                    catch (IOException) { disconnect.Cancel(); }
                }
            }
            async Task Handle(string line)
            {
                if (await session.DispatchAsync(line, Write, disconnect.Token) is { } reply) Write(reply);
            }
            try
            {
                while (await input.ReadLineAsync() is { } line)
                {
                    pending.RemoveWhere(task => task.IsCompletedSuccessfully);
                    pending.Add(Handle(line));
                }
            }
            catch (IOException) { /* A client may disconnect while its window is still in use. */ }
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
}
