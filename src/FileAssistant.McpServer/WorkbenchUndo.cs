using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using FileAssistant.Core.Engines;
using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Infrastructure.FileSystem;

namespace FileAssistant.McpServer;

internal sealed partial class WorkbenchTools
{
    private void PrepareDirectories(WorkbenchBatch batch, IEnumerable<string> directories)
    {
        foreach (var destination in directories.Distinct(PathsComparer))
        {
            var missing = new Stack<string>();
            for (var dir = destination; !Directory.Exists(dir); dir = Path.GetDirectoryName(dir)!)
            {
                CheckWrite(dir);
                missing.Push(dir);
            }
            while (missing.TryPop(out var dir))
            {
                CheckWrite(dir);
                // Directory.CreateDirectory cannot tell us if another caller won the race.
                // Undo owns only directories Windows confirms we created.
                if (CreateDirectoryW(dir, 0)) batch.CreatedDirectories[dir] = SpaceFileMetadata.Read(dir).Stamp.Identity;
                else if (Marshal.GetLastPInvokeError() != 183 || !Directory.Exists(dir))
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }
    }

    private static void RecordOutputs(WorkbenchBatch batch, IReadOnlyList<ProducedFile> outputs)
    {
        foreach (var output in outputs)
        {
            try
            {
                using var pin = File.Open(output.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                var data = SpaceFileMetadata.Read(pin.SafeFileHandle);
                if (batch.Published.TryGetValue(output.FullPath, out var created) &&
                    CopyFileSystem.Same(created with { Hash = null }, WindowsCopyFile.Stamp(pin)) &&
                    !data.Stamp.IsDirectory && data.Stamp.Identity.IsKnown)
                    batch.Outputs[output.FullPath] = data.Stamp;
            }
            catch (Exception e) when (SpaceScanner.IsFileError(e)) { /* A moved output cannot safely be undone. */ }
        }
        batch.ChangedPaths = outputs.Select(o => o.FullPath).Concat(batch.CreatedDirectories.Keys).Distinct(PathsComparer).ToArray();
    }

    private object Undo(JsonElement args, CancellationToken token)
    {
        if (lastRun is not { } batch || Str(args, "planId") != batch.Id)
            throw new ToolFailure("batch_undo_unavailable", "Only the last executed batch can be undone in this session.", Str(args, "planId"));
        if (!Confirmed(args) || batch.Undone) return batch.View();
        if (batch.RenameJournal is { } journal)
        {
            var restored = naming.RestoreAsync(journal, token).GetAwaiter().GetResult();
            batch.Summary = restored.Message;
            batch.ChangedPaths = restored.Changes.SelectMany(c => new[] { c.Before, c.After }).Concat(restored.Removed).ToArray();
            RemapStage(restored.Changes);
            if (naming.RecoveriesAsync(default).GetAwaiter().GetResult().All(r => r.Id != journal || r.Remaining == 0))
                batch.RenameJournal = null;
        }
        else
        {
            var result = new List<WorkbenchDiff>();
            var restoredPaths = new List<string>();
            foreach (var dir in batch.RemovedDirectories.OrderBy(p => p.Length))
            {
                CheckWrite(dir);
                Directory.CreateDirectory(dir);
                restoredPaths.Add(dir);
            }
            batch.RemovedDirectories = [];
            if (batch.MoveJournal is { } moveId)
            {
                var changes = batch.MoveService!.RestoreWithChangesAsync(moveId, token).GetAwaiter().GetResult();
                RemapStage(changes);
                result.AddRange(changes.Select(change => new WorkbenchDiff(change.Before, change.After, "success")));
                restoredPaths.AddRange(changes.SelectMany(change => new[] { change.Before, change.After }));
                batch.MoveJournal = null;
            }
            foreach (var (path, stamp) in batch.Outputs.ToArray())
                if (RecycleOwned(path, stamp.Identity, stamp, result, token)) batch.Outputs.Remove(path);
            foreach (var (path, identity) in batch.CreatedDirectories.OrderByDescending(p => p.Key.Length).ToArray())
                if (RecycleOwned(path, identity, null, result, token)) batch.CreatedDirectories.Remove(path);
            batch.Rows = result.ToArray();
            batch.ChangedPaths = result.Where(r => r.Status == "success").Select(r => r.Source).Concat(restoredPaths).ToArray();
            batch.Summary = string.Join(" · ", result.GroupBy(r => r.Status).Select(g => $"{g.Key}: {g.Count()}"));
        }
        batch.Undone = !batch.CanUndo;
        current = batch;
        return batch.View();
    }

    private bool RecycleOwned(string path, SpaceIdentity id, SpaceStamp? file, List<WorkbenchDiff> rows, CancellationToken token)
    {
        try
        {
            // Preview using the same recycler as filekite_recycle_paths. Verify the identity
            // against the actual output receipt after preview, then execute that exact digest.
            var preview = evidence.Recycle([path], false, token);
            var item = preview.Items.Single();
            if (!preview.RequiresConfirmation) throw new IOException(item.Message);
            var actual = SpaceFileMetadata.Read(path);
            if (actual.Stamp.Identity != id || file is { } stamp && actual.Stamp != stamp ||
                file is null && (!actual.Stamp.IsDirectory || item.FileCount != 0 || item.DirectoryCount != 0))
                throw new IOException("Output changed or a generated folder contains other items. It was retained.");
            var receipt = evidence.Recycle([path], true, token, preview.PreviewId).Items.Single();
            if (receipt.Status != "recycled") throw new IOException(receipt.Message);
            rows.Add(new(path, "", "success", receipt.Message));
            return true;
        }
        catch (Exception error) when (SpaceScanner.IsFileError(error))
        {
            rows.Add(new(path, "", "failed", error.Message));
            return false;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string path, nint security);
}
