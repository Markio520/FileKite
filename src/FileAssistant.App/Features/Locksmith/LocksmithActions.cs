using FileAssistant.Core.Features.Cleanup;

namespace FileAssistant.App.Features.Locksmith;

internal static class LocksmithActions
{
    internal static async Task CloseAndRecheckAsync(string[] targets, CleanupLock[] selected, bool terminate, bool elevatedScan,
        Func<CleanupRequest, bool, Task<CleanupResponse>> run, Func<bool, string, bool, Task> scan)
    {
        var messages = new List<string>();
        foreach (var batch in selected.Chunk(100))
        {
            var result = await run(new(CleanupOperation.CloseLocks) { Paths = targets, Locks = batch, Terminate = terminate }, elevatedScan);
            messages.AddRange(result.Results.Where(r => r.Status != CleanupStatus.Succeeded).Select(r => r.Path + " · " + r.Message));
        }
        await scan(elevatedScan, string.Join(Environment.NewLine, messages.Distinct()), false);
    }
}
