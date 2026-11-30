using System.Threading.Channels;
using FileAssistant.Core.Settings;

namespace FileAssistant.Infrastructure.Windows;

public sealed class ExplorerActivationQueue
{
    private readonly Channel<ExplorerActivation> pending = Channel.CreateUnbounded<ExplorerActivation>(
        new UnboundedChannelOptions { SingleReader = true });
    public void Post(string[] arguments)
    {
        if (ExplorerActivation.Parse(arguments) is { } request) pending.Writer.TryWrite(request);
    }

    public async Task RunAsync(Func<ExplorerActivation, Task> dispatch, CancellationToken token)
    {
        try
        {
            while (await pending.Reader.WaitToReadAsync(token).ConfigureAwait(false))
            {
                if (!pending.Reader.TryRead(out var first)) continue;
                if (first.Action == ExplorerAction.Default) { await dispatch(first).ConfigureAwait(false); continue; }
                var batch = new List<ExplorerActivation> { first };
                using var quiet = CancellationTokenSource.CreateLinkedTokenSource(token);
                while (true)
                {
                    while (pending.Reader.TryRead(out var item)) batch.Add(item);
                    quiet.CancelAfter(120);
                    try { if (!await pending.Reader.WaitToReadAsync(quiet.Token).ConfigureAwait(false)) break; }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested) { break; }
                }
                foreach (var group in batch.GroupBy(x => x.Action))
                {
                    token.ThrowIfCancellationRequested();
                    await dispatch(new(group.Key, group.SelectMany(x => x.Paths).Distinct(StringComparer.OrdinalIgnoreCase).ToArray())).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
}
