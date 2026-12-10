using System.Diagnostics;
using FileAssistant.Core.Engines;

namespace FileAssistant.Infrastructure.FileSystem;

internal sealed class NamingProgress(IProgress<ProcessingProgress> target)
{
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private bool first = true;

    public bool ShouldReport(int completed, int total)
    {
        if (!first && clock.ElapsedMilliseconds < 100 && completed < total) return false;
        first = false;
        clock.Restart();
        return true;
    }

    public void Report(ProcessingProgress value) => target.Report(value);
}
