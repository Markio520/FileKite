using System.Buffers;
using System.Security.Cryptography;
using FileAssistant.Core.Engines;
using FileAssistant.Core.Features.CreateOrRename;
using FileAssistant.Core.Features.Organize;

namespace FileAssistant.Infrastructure.FileSystem;

public sealed partial class NamingService
{
    private static readonly string EmptyContentSha256 = Convert.ToHexString(SHA256.HashData([]));

    private void ExecuteCreate(NamingPlan plan, NamingJournal journal, NamingJournalStore.Session session, Dictionary<Guid, NamingItemResult> results,
        List<PathChange> changes, NamingProgress? progress, CancellationToken token)
    {
        var completed = 0;
        var successCount = 0;
        int ready = plan.ReadyCount;
        const int maxCachedTemplate = 4 * 1024 * 1024;
        int remainingTemplateCache = 8 * 1024 * 1024;
        var verifiedTemplates = new Dictionary<string, (FileStamp Stamp, byte[] Bytes)>(StringComparer.OrdinalIgnoreCase);
        var existingAncestors = new Dictionary<string, FileStamp?>(StringComparer.OrdinalIgnoreCase);
        var createdDirectories = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in plan.Items)
        {
            if (item.Action == NamingAction.Existing) existingAncestors.TryAdd(item.Target, item.ExistingStamp);
            else if (item.IsDirectory && item.CanRun) createdDirectories.TryAdd(item.Target, item.Id);
        }
        var copyBuffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            foreach (var item in plan.Items.Where(x => x.CanRun))
            {
                if (token.IsCancellationRequested) break;
                var start = journal.Steps.Count;
                try
                {
                    CopyFileSystem.CheckPath(item.Target);
                    if (CopyFileSystem.Exists(item.Target)) throw new IOException("目标在预览后已被占用，未覆盖：" + item.Target);
                    var parent = Path.GetDirectoryName(item.Target)!;
                    if (!Directory.Exists(parent)) throw new IOException("上级目录不存在或创建失败。");
                    for (string? ancestor = parent;
                        (existingAncestors.Count > 0 || createdDirectories.Count > 0) && ancestor is not null;
                        ancestor = Path.GetDirectoryName(ancestor))
                    {
                        if (existingAncestors.TryGetValue(ancestor, out var stamp) &&
                            (stamp is null || !NamingFileSystem.Matches(ancestor, stamp)))
                            throw new IOException("已有父目录在预览后发生变化，请重新预览。");
                        // Never create children in a root that this task failed to create.
                        if (createdDirectories.TryGetValue(ancestor, out var id) && results[id].Outcome != NamingOutcome.Success)
                            throw new IOException("本批上级目录未成功创建，已停止此子目录。");
                    }
                    var temporary = Path.Combine(parent, ".fa-create-" + Guid.NewGuid().ToString("N"));
                    session.AppendStep(new("", temporary, item.IsDirectory, null, true));
                    FileStamp created;
                    if (item.IsDirectory)
                    {
                        NamingFileSystem.CreateDirectory(temporary);
                        created = NamingFileSystem.Read(temporary, false, CancellationToken.None).Stamp!;
                        session.ReplaceStep(journal.Steps.Count - 1, journal.Steps[^1] with { Stamp = created });
                    }
                    else
                    {
                        using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            var initialStamp = NamingFileSystem.Stamp(output.SafeFileHandle);
                            session.ReplaceStep(journal.Steps.Count - 1, journal.Steps[^1] with { Stamp = initialStamp });
                            if (item.TemplatePath is not null && item.CreationTemplate is null) throw new IOException("模板尚未检查，请重新预览。");
                            string contentHash = EmptyContentSha256;
                            if ((item.CreationTemplate ?? plan.Template) is { } template)
                            {
                                if (verifiedTemplates.TryGetValue(template.Path, out var cached) &&
                                    NamingFileSystem.Matches(template.Path, template.Stamp!))
                                {
                                    token.ThrowIfCancellationRequested();
                                    output.Write(cached.Bytes);
                                    contentHash = cached.Stamp.Hash!;
                                }
                                else
                                {
                                    using var input = new FileStream(template.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan);
                                    var actualMeta = NamingFileSystem.Stamp(input.SafeFileHandle);
                                    if (!NamingFileSystem.SameIdentity(template.Stamp!, actualMeta) || template.Stamp!.Length != actualMeta.Length || template.Stamp.ModifiedUtcTicks != actualMeta.ModifiedUtcTicks)
                                        throw new IOException("模板在预览后发生变化，请重新生成计划。");
                                    using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                                    byte[]? smallBytes = actualMeta.Length <= Math.Min(maxCachedTemplate, remainingTemplateCache)
                                        ? new byte[actualMeta.Length] : null;
                                    var offset = 0;
                                    int read;
                                    while ((read = input.Read(copyBuffer, 0, copyBuffer.Length)) > 0)
                                    {
                                        token.ThrowIfCancellationRequested();
                                        hasher.AppendData(copyBuffer, 0, read);
                                        output.Write(copyBuffer, 0, read);
                                        if (smallBytes is not null) { Buffer.BlockCopy(copyBuffer, 0, smallBytes, offset, read); offset += read; }
                                    }
                                    contentHash = Convert.ToHexString(hasher.GetHashAndReset());
                                    var verifiedStamp = actualMeta with { Hash = contentHash };
                                    if (!NamingFileSystem.SameContents(template.Stamp!, verifiedStamp))
                                        throw new IOException("模板在预览后发生变化，请重新生成计划。");
                                    if (smallBytes is not null && verifiedTemplates.TryAdd(template.Path, (verifiedStamp, smallBytes)))
                                        remainingTemplateCache -= smallBytes.Length;
                                }
                            }
                            output.Flush(false);
                            created = NamingFileSystem.Stamp(output.SafeFileHandle) with { Hash = contentHash };
                        }
                        session.ReplaceStep(journal.Steps.Count - 1, journal.Steps[^1] with { Stamp = created });
                    }
                    token.ThrowIfCancellationRequested();
                    session.AppendStep(new(temporary, item.Target, item.IsDirectory, created, CreatedObject: true));
                    NamingFileSystem.Move(temporary, item.Target, created);
                    changes.Add(new(temporary, item.Target, item.IsDirectory));
                    results[item.Id] = new(item.IsDirectory ? item with { ExistingStamp = created } : item,
                        NamingOutcome.Success, "创建完成。", item.Target);
                    successCount++;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException or ArgumentException)
                {
                    // A temporary created by this invocation has a known identity even if writing was cancelled.
                    if (journal.Steps.Count > start && journal.Steps[start] is { } pending && pending.Create && CopyFileSystem.Exists(pending.To))
                    {
                        try
                        {
                            var current = NamingFileSystem.Read(pending.To, !pending.Directory, CancellationToken.None).Stamp;
                            if (pending.Stamp is null || !NamingFileSystem.SameIdentity(pending.Stamp, current!)) throw new IOException("临时项身份无法确认，已保留。");
                            journal.Steps[start] = pending with { Stamp = current };
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { journal.Error = e.Message; }
                    }
                    var restored = Rollback(journal, start, changes, out var restoreError);
                    session.SyncFull();
                    results[item.Id] = new(item, token.IsCancellationRequested ? NamingOutcome.Cancelled : NamingOutcome.Failed,
                        CopyFileSystem.Friendly(error) + (restored ? "" : "；临时项保留，请使用恢复记录：" + restoreError));
                    if (!restored || CopyFileSystem.Fatal(error)) break;
                }
                completed++;
                if (progress?.ShouldReport(completed, ready) == true)
                    progress.Report(new(completed, ready, $"已创建 {successCount}/{ready} 项"));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(copyBuffer);
        }
    }
}
