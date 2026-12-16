using System.Text.Json;
using FileAssistant.Core.Features.Cleanup;
using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Infrastructure.Cleanup;
using FileAssistant.Infrastructure.FileSystem;

namespace FileAssistant.McpServer;

internal sealed partial class WorkbenchTools
{
    private sealed record ShredReview(string Id, string[] Paths, int Passes, CleanupPlan Plan);
    private ShredReview? shredReview;
    private sealed record MigrationReview(string Id, string Action, string Source, string Target, string? RecordId,
        byte[] Digest, DateTimeOffset Expires);
    private MigrationReview? migrationReview;
    private readonly FolderMigrationEngine migrations = new(profile);
    private readonly SpaceBaselineStore baselines = new(Path.Combine(profile, "SpaceSnapshots"));

    private object QuickLook(JsonElement args, CancellationToken token)
    {
        var path = CleanupPathPolicy.Normalize(McpSession.RequiredString(args, "path"));
        CleanupPathPolicy.CheckAncestors(path);
        var metadata = SpaceFileMetadata.Read(path);
        if (metadata.Cloud || metadata.Stamp.IsReparsePoint) throw new IOException("Preview would follow a link or hydrate a placeholder.");
        var result = Converter().PreviewAsync(path, 384, token).GetAwaiter().GetResult();
        return new { path, name = Path.GetFileName(path), sizeBytes = metadata.Length, metadata.Stamp.IsDirectory,
            modifiedUtc = DateTime.FromFileTimeUtc(metadata.Stamp.Modified), kind = result.Kind.ToString().ToLowerInvariant(),
            result.Text, png = result.Png, result.Message };
    }

    private object Growth(JsonElement args, CancellationToken token)
    {
        var root = ExplorerData.Normalize(McpSession.RequiredString(args, "path"));
        var action = Str(args, "action");
        var snapshots = baselines.List(root);
        if (action == "list") return new { path = root, snapshots };
        if (action is not ("capture" or "compare")) throw new ArgumentException("Unknown growth action.");
        var baseline = action == "compare" ? baselines.Load(root, Str(args, "baselineId") ?? snapshots.FirstOrDefault()?.Id ?? "")
            ?? throw new ArgumentException("Capture or select a baseline for this location.") : null;
        CleanupPathPolicy.CheckAncestors(root);
        using var scan = new SpaceScanner().Scan(root, null, token);
        token.ThrowIfCancellationRequested();
        var current = SpaceGrowthEngine.Capture(scan, baseline?.LogicalSize ?? true, Path.GetFileName(root), pinned: action == "capture", token);
        return action == "capture" ? new { baseline = baselines.Save(current, autoCapture: false) }
            : SpaceGrowthEngine.Compare(baseline!, current, hotspotsOnly: true);
    }

    private object Shred(JsonElement args, CancellationToken token)
    {
        var paths = Paths(args).Order(StringComparer.Ordinal).ToArray();
        var passes = args.TryGetProperty("passes", out var n) ? n.GetInt32() : 1;
        if (passes is not (1 or 3)) throw new ArgumentException("Choose one or three overwrite passes.");
        var engine = new FileCleanupEngine();
        if (Confirmed(args))
        {
            var review = shredReview;
            shredReview = null;
            if (review == null || Str(args,"previewId") != review.Id || passes != review.Passes ||
                !paths.SequenceEqual(review.Paths, StringComparer.Ordinal) || DateTimeOffset.UtcNow - review.Plan.CreatedAt > TimeSpan.FromMinutes(5))
                throw new ArgumentException("Preview the exact paths and pass count again.");
            using var guard = GuardRecycle(paths);
            foreach (var root in review.Plan.Roots) CheckWrite(root.Path);
            var results = engine.Run(review.Plan, passes == 1 ? CleanupMethod.ShredQuick : CleanupMethod.ShredStandard, null, token);
            return new { confirmed = true, items = results.Select(r => new { r.Path, status = r.Status.ToString(), r.Message }),
                changedPaths = results.SelectMany(r => r.RemovedPaths).ToArray() };
        }
        shredReview = null;
        var issues = new List<CleanupIssue>();
        var allowed = new List<string>();
        foreach (var path in paths)
        {
            try
            {
                CheckWrite(path);
                using var guard = GuardRecycle([path]);
                allowed.Add(path);
            }
            catch (Exception error) when (SpaceScanner.IsFileError(error)) { issues.Add(new(path, error.Message)); }
        }
        var plan = engine.Plan(allowed, null, token);
        issues.AddRange(plan.Issues);
        foreach (var root in plan.Roots)
            foreach (var node in root.Nodes)
                if (FileAssistant.Core.Paths.SystemPathCatalog.ContainsManagedSegment(Path.Combine(root.Path, node.RelativePath),
                    FileAssistant.Core.Paths.SystemPathCatalog.VolumeManagedSegmentNames) || node.Stamp.Attributes.HasFlag(FileAttributes.System) || (!node.Stamp.IsDirectory && node.Stamp.Links != 1))
                {
                    issues.Add(new(Path.Combine(root.Path, node.RelativePath), "System items and hard-linked files cannot be shredded."));
                    break;
                }
        if (issues.Count == 0 && plan.Roots.Count != 0)
            shredReview = new(Guid.NewGuid().ToString("N"), paths, passes, plan);
        return new { confirmed = false, requiresConfirmation = shredReview != null, previewId = shredReview?.Id, passes, issues,
            items = plan.Roots.Select(r => new { r.Path, r.Bytes, count = r.Nodes.Count }) };
    }

    private object Migrate(JsonElement args, CancellationToken token)
    {
        var action = Str(args, "action");
        if (action == "list") return new { records = migrations.LoadRecords().Select(r => new { record = r, health = FolderMigrationEngine.CheckHealth(r).ToString() }) };
        if (action is not ("migrate" or "restore")) throw new ArgumentException("Unknown migration action.");
        var record = action == "restore" ? migrations.LoadRecords().SingleOrDefault(r => r.Id == Str(args, "recordId"))
            ?? throw new ArgumentException("Unknown migration ledger record.") : null;
        var source = record?.SourcePath ?? CleanupPathPolicy.Normalize(McpSession.RequiredString(args, "source"));
        var target = record?.TargetPath ?? CleanupPathPolicy.Normalize(McpSession.RequiredString(args, "target"));
        CheckWrite(target);
        if (evidence.ProtectionReason(source) is { } protection) throw new IOException(protection);
        if (record == null) CheckWrite(source);
        else if (FolderMigrationEngine.CheckHealth(record) != FolderMigrationHealth.Healthy)
            throw new IOException("The ledger junction is no longer healthy.");
        var path = record == null ? source : target;
        if (Confirmed(args))
        {
            var review = migrationReview;
            migrationReview = null;
            if (review == null || review.Id != Str(args, "previewId") || review.Expires <= DateTimeOffset.UtcNow ||
                review.Action != action || review.Source != source || review.Target != target || review.RecordId != record?.Id ||
                !PathEvidence.Digest(FileCleanupEngine.Inspect(path, token)).AsSpan().SequenceEqual(review.Digest))
                throw new ArgumentException("The migration preview is missing or stale. Review again.");
            var result = record == null ? migrations.Migrate(source, target, null, token) : migrations.Restore(record, null, token);
            return new { confirmed = true, result.Succeeded, result.Message, result.Record, result.RolledBack, result.Warnings };
        }
        migrationReview = null;
        var plan = record == null ? migrations.Inspect(source, target, token) : null;
        if (plan?.CanExecute != false)
            migrationReview = new(Guid.NewGuid().ToString("N"), action, source, target, record?.Id,
                PathEvidence.Digest(FileCleanupEngine.Inspect(path, token)), DateTimeOffset.UtcNow.AddMinutes(5));
        return new { source, target, plan, record, confirmed = false, requiresConfirmation = migrationReview != null, previewId = migrationReview?.Id, expiresAt = migrationReview?.Expires };
    }
}
