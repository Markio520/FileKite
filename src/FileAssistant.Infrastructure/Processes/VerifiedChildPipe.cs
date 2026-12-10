using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FileAssistant.Infrastructure.Processes;

/// <summary>
/// Shared NamedPipe handshake, mutual process-ID verification, and disconnect watcher
/// for isolated/elevated child helper processes (<c>CleanupHost</c> and <c>SpaceScan</c>).
/// </summary>
internal static class VerifiedChildPipe
{
    public static async Task WaitForVerifiedServerConnectionAsync(
        NamedPipeServerStream pipe,
        Process child,
        TimeSpan timeout,
        string earlyExitMessage,
        string timeoutMessage,
        string identityMismatchMessage,
        CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout);
        var connection = pipe.WaitForConnectionAsync(deadline.Token);
        var exit = child.WaitForExitAsync(deadline.Token);
        try
        {
            if (await Task.WhenAny(connection, exit).ConfigureAwait(false) == exit && !connection.IsCompletedSuccessfully)
            {
                await exit.ConfigureAwait(false);
                throw new IOException(earlyExitMessage);
            }
            await connection.ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException(timeoutMessage, error);
        }
        finally
        {
            await deadline.CancelAsync().ConfigureAwait(false);
            try { await Task.WhenAll(connection, exit).ConfigureAwait(false); }
            catch (Exception) when (deadline.IsCancellationRequested) { }
        }

        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var clientPid) || clientPid != (uint)child.Id)
            throw new IOException(identityMismatchMessage);
    }

    public static bool VerifyConnectedServerProcess(NamedPipeClientStream pipe, int expectedParentId, Process? parentProcess = null)
    {
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var serverPid) || serverPid != (uint)expectedParentId)
            return false;
        return parentProcess is null || !parentProcess.HasExited;
    }

    public static async Task WatchDisconnectAsync(Stream pipe, CancellationTokenSource cancellation)
    {
        try { await pipe.ReadExactlyAsync(new byte[1], cancellation.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return; }
        catch (Exception error) when (error is IOException or ObjectDisposedException) { }
        cancellation.Cancel();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
}
