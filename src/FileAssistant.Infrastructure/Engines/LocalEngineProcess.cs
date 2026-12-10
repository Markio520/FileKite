using System.Diagnostics;
using FileAssistant.Core.Engines;

namespace FileAssistant.Infrastructure.Engines;

internal static class LocalEngineProcess
{
    internal static async Task<string> RunAsync(string executable, IEnumerable<string> arguments, TimeSpan timeout,
        CancellationToken token, string failure, IReadOnlyDictionary<string, string>? environment = null, bool captureOutput = true)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(executable)) throw new FileProcessingException("所需本地引擎尚未安装，请前往设置 → 引擎管理。");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        if (environment is not null)
            foreach (var (key, value) in environment) start.Environment[key] = value;
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout);
        using var process = Process.Start(start) ?? throw new FileProcessingException(failure);
        using var standardError = process.StandardError;
        using var standardOutput = process.StandardOutput;
        var errors = standardError.BaseStream.CopyToAsync(Stream.Null, 4096, deadline.Token);
        var output = captureOutput ? standardOutput.ReadToEndAsync(deadline.Token) : null;
        Task readOutput = output is null ? standardOutput.BaseStream.CopyToAsync(Stream.Null, 4096, deadline.Token) : output;
        try
        {
            await Task.WhenAll(process.WaitForExitAsync(deadline.Token), errors, readOutput).WaitAsync(deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new FileProcessingException(failure);
            return output is null ? string.Empty : await output;
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { }
            catch (System.ComponentModel.Win32Exception) when (process.HasExited) { }
            await process.WaitForExitAsync(CancellationToken.None);
            token.ThrowIfCancellationRequested();
            throw new FileProcessingException(failure + "（处理超时）");
        }
    }
}
