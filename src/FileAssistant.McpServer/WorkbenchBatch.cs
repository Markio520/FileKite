using System.Text.Json;
using FileAssistant.Core.Engines;
using FileAssistant.Core.Features.CreateOrRename;
using FileAssistant.Core.Features.Organize;
using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Cleanup;
using FileAssistant.Infrastructure.Duplicates;
using FileAssistant.Infrastructure.FileSystem;

namespace FileAssistant.McpServer;

internal sealed record WorkbenchDiff(string Source, string Target, string Status, string? Message = null);
internal sealed class WorkbenchBatch(string kind, object plan, WorkbenchDiff[] rows, string[] inputPaths, bool fromStaging)
{
    internal const string Scope = "connection";
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset PreviewExpiresAt { get; } = DateTimeOffset.UtcNow.AddMinutes(30);
    public string Kind { get; } = kind;
    public object Plan { get; } = plan;
    public WorkbenchDiff[] Rows { get; set; } = rows;
    public string[] InputPaths { get; } = inputPaths;
    public bool FromStaging { get; } = fromStaging;
    public Dictionary<string, SpaceStamp> Sources { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, SpaceStamp> Outputs { get; } = new(StringComparer.OrdinalIgnoreCase);
    public System.Collections.Concurrent.ConcurrentDictionary<string, FileStamp> Published { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, SpaceIdentity> CreatedDirectories { get; } = new(StringComparer.OrdinalIgnoreCase);
    public CopyService? MoveService { get; set; }
    public Guid? MoveJournal { get; set; }
    public string[] RemovedDirectories { get; set; } = [];
    public string? RenameJournal { get; set; }
    public bool Executed { get; set; }
    public bool Undone { get; set; }
    public string? InvalidationReason { get; private set; }
    public string Summary { get; set; } = "";
    public bool Move => Plan is CopyPlan { IsMove: true };
    public string[] ChangedPaths { get; set; } = [];
    public bool PreviewExpired => !Executed && DateTimeOffset.UtcNow >= PreviewExpiresAt;
    public bool CanExecute => !Executed && !PreviewExpired && InvalidationReason is null && Rows.Any(r => r.Status == "ready") && Rows.All(r => r.Status is "ready" or "skipped");
    public bool CanUndo => Executed && !Undone && (RenameJournal is not null || MoveJournal.HasValue || RemovedDirectories.Length != 0 || Outputs.Count + CreatedDirectories.Count > 0);
    public object View(string[]? conversionTargets = null) => new
    {
        planId = Id, planScope = Scope, planStatus = Undone ? "undone" : Executed ? "executed" :
            PreviewExpired ? "expired" : InvalidationReason is not null ? "stale" : "preview",
        InvalidationReason,
        PreviewExpiresAt, Kind, Move, InputPaths, FromStaging, Rows, CanExecute, Executed, CanUndo, Undone, Summary, ChangedPaths, conversionTargets
    };

    public ToolFailure Invalidated(string reason, string message)
    {
        InvalidationReason = reason;
        return new("batch_preview_stale", message, Id, reason);
    }
}

internal sealed partial class WorkbenchTools
{
    private string[] Inputs(JsonElement args) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty("paths", out _) ? Paths(args) :
        WithBasket().Entries.Select(e => e.File.FullPath).ToArray();

    private static IReadOnlyList<ConversionTarget> Targets(string[] paths) =>
        paths.All(File.Exists) ? ConversionCapabilities.GetCommonTargets(paths) : [];

    private object BatchStatus(JsonElement args)
    {
        var conversionTargets = Targets(Inputs(args)).Select(target => target.ToString().ToLowerInvariant()).ToArray();
        return current?.View(conversionTargets) ?? new
        {
            planId = (string?)null, planScope = WorkbenchBatch.Scope, planStatus = "none", previewExpiresAt = (DateTimeOffset?)null,
            invalidationReason = (string?)null,
            canUndo = false, rows = Array.Empty<object>(), conversionTargets
        };
    }

    private object Preview(JsonElement args, CancellationToken token)
    {
        if (Confirmed(args)) throw new ArgumentException("Preview cannot execute a plan.");
        var kind = Str(args, "kind")!;
        Dictionary<string, string>? names = null;
        if (args.TryGetProperty("items", out var items))
        {
            if (kind != "rename" || items.GetArrayLength() is < 1 or > 1000)
                throw new ArgumentException("Supply 1–1000 individual rename items.");
            names = items.EnumerateArray().ToDictionary(i => CleanupPathPolicy.Normalize(McpSession.RequiredString(i, "source")),
                i =>
                {
                    var target = McpSession.RequiredString(i, "target");
                    var source = CleanupPathPolicy.Normalize(McpSession.RequiredString(i, "source"));
                    if (Path.IsPathFullyQualified(target))
                    {
                        target = CleanupPathPolicy.Normalize(target);
                        if (!PathsComparer.Equals(Path.GetDirectoryName(source), Path.GetDirectoryName(target)))
                            throw new ArgumentException("Renaming cannot move a file to a different directory.");
                        target = Path.GetFileName(target);
                    }
                    var extension = Path.GetExtension(source);
                    return extension.Length > 0 && !Directory.Exists(source) &&
                        target.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? target[..^extension.Length] : target;
                }, PathsComparer);
            if (args.TryGetProperty("paths", out _) && !names.Keys.ToHashSet(PathsComparer).SetEquals(Paths(args)))
                throw new ArgumentException("The supplied paths must match the individual rename items.");
        }
        var paths = names?.Keys.ToArray() ?? (kind == "create" ? [] : Inputs(args));
        var fromStaging = kind != "create" && names is null && !args.TryGetProperty("paths", out _);
        if (kind != "create" && paths.Length == 0) throw new ArgumentException("Select input paths or add them to staging.");
        var destination = Str(args, "destination");
        if (destination is not null) destination = CleanupPathPolicy.Normalize(destination);
        var location = destination is null ? OutputLocation.Subfolder : OutputLocation.Fixed;
        foreach (var path in paths)
        {
            CleanupPathPolicy.CheckAncestors(path);
            if (kind == "rename" || Bool(args, "move")) CheckWrite(path);
        }
        WorkbenchBatch batch;
        switch (kind)
        {
            case "rename":
            case "create":
                var request = MakeNamingRequest(args, kind, paths, destination, names);
                var namingPlan = naming.PlanAsync(request, token).GetAwaiter().GetResult();
                batch = new(kind, namingPlan, namingPlan.Items.Select(i => new WorkbenchDiff(i.Source?.Path ?? i.TemplatePath ?? "", i.DisplayPath,
                    i.CanRun ? "ready" : i.Action is NamingAction.Skipped or NamingAction.Existing ? "skipped" : "conflict",
                    i.Message)).ToArray(), paths, fromStaging);
                break;
            case "organize":
                var layout = Str(args, "layout", "extension") switch
                {
                    "extension" => CopyLayout.Extension, "flat" => CopyLayout.Flat, "preserve" => CopyLayout.Preserve,
                    "classify" => CopyLayout.Classify, _ => throw new ArgumentException("Unknown copy layout.")
                };
                var copy = copying.PlanAsync(new(paths, destination ?? "", layout,
                    Str(args, "conflict", "number") switch { "number" => CopyConflictPolicy.Number, "skip" => CopyConflictPolicy.Skip,
                        _ => throw new ArgumentException("Organize conflict must be skip or number.") })
                    { Location = location, Operation = Bool(args, "move") ? CopyOperation.Move : CopyOperation.Copy }, null, token).GetAwaiter().GetResult();
                // Number collisions during preview only. A later collision may never select a new target.
                copy = copy with { Request = copy.Request with { Conflict = CopyConflictPolicy.Skip },
                    Items = copy.Items.Select(i => i.Action == CopyAction.Number ? i with { Action = CopyAction.Copy } : i).ToArray() };
                batch = new(kind, copy, copy.Items.Select(i => new WorkbenchDiff(i.Source.Path, i.Target,
                    i.CanRun ? "ready" : i.Action == CopyAction.Skip ? "skipped" : "conflict", i.Message)).ToArray(), paths, fromStaging);
                break;
            case "convert":
                var targets = Targets(paths);
                if (targets.Count == 0) throw new ArgumentException("These inputs share no supported output format. Split them into compatible batches.");
                var format = Str(args, "format", targets.Contains(ConversionTarget.WebP) ? "webp" : targets[0].ToString())!;
                if (!Enum.TryParse<ConversionTarget>(format.Equals("jpg", StringComparison.OrdinalIgnoreCase) ? "jpeg" : format, true, out var target)
                    || int.TryParse(format, out _) || !targets.Contains(target))
                    throw new ArgumentException("That format is unavailable for these inputs. Choose a common conversion target or split the batch.");
                var quality = args.TryGetProperty("quality", out var q) ? q.GetInt32() : 85;
                if (quality is < 1 or > 100) throw new ArgumentException("Quality must be 1–100.");
                var convert = Converter().CreatePlanAsync(new(paths, destination ?? "", target, quality)
                    { Location = location }, token).GetAwaiter().GetResult();
                batch = new(kind, convert, convert.Items.Select(i => new WorkbenchDiff(i.Sources[0].Path, i.OutputPath ?? "",
                    i.CanRun ? "ready" : i.Skipped ? "skipped" : "failed", i.Error ?? i.Detail)).ToArray(), paths, fromStaging);
                break;
            default: throw new ArgumentException("Unknown batch kind.");
        }
        if (batch.Rows.Length > 1000) throw new ArgumentException("The diff exceeds 1,000 rows. Select a smaller batch.");
        var sources = batch.Rows.Where(r => r.Status == "ready").Select(r => r.Source).Where(s => s.Length != 0).ToList();
        if (batch.Plan is NamingPlan { Request.Mode: NamingMode.Create } create) sources.Add(create.Request.Destination);
        if (batch.Plan is ConversionPlan c) sources.AddRange(c.Items.Where(i => i.CanRun).SelectMany(i => i.Sources.Select(s => s.Path)));
        foreach (var source in sources.Distinct(PathsComparer))
        {
            var data = SpaceFileMetadata.Read(source);
            if (!data.Stamp.Identity.IsKnown || data.Cloud || data.Stamp.IsReparsePoint) throw new IOException("Unverified input: " + source);
            batch.Sources.Add(source, data.Stamp);
        }
        foreach (var row in batch.Rows.Where(r => r.Status == "ready")) CheckWrite(row.Target);
        current = batch;
        return batch.View();
    }

    private static bool Bool(JsonElement args, string key, bool fallback = false) =>
        args.TryGetProperty(key, out var value) ? value.GetBoolean() : fallback;

    private static NamingRequest MakeNamingRequest(JsonElement args, string kind, string[] paths, string? destination,
        Dictionary<string, string>? names)
    {
        int Number(string key, int fallback) => args.TryGetProperty(key, out var n) ? n.GetInt32() : fallback;
        T Option<T>(string key, T fallback) where T : struct, Enum =>
            Str(args, key) is not { } value ? fallback : Enum.GetNames<T>().Contains(value, StringComparer.OrdinalIgnoreCase)
                ? Enum.Parse<T>(value, true) : throw new ArgumentException("Unknown option: " + key);
        if (kind == "create")
        {
            if (destination is null || !Directory.Exists(destination))
                throw new ArgumentException("Enter an existing destination folder.");
            if (!args.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array ||
                entries.GetArrayLength() is < 1 or > 1000) throw new ArgumentException("Supply 1–1000 creation entries.");
            var tree = entries.EnumerateArray().Select(i => new CreationEntry(McpSession.RequiredString(i, "relativePath"),
                Bool(i, "isDirectory", !i.TryGetProperty("template", out _)), Str(i, "template", "")!)).ToArray();
            return new(NamingMode.Create, [], new(), Destination: destination, Entries: tree, ReuseExistingDirectories: true);
        }
        var rules = new NamingRules(Str(args, "pattern", "{date}_{name}_{n}")!, Str(args,"prefix","")!, Str(args,"suffix","")!,
            Str(args,"find","")!, Str(args,"replacement","")!, Str(args,"delete","")!, Number("removeAt",0), Number("removeCount",0),
            Option("case", NameCase.Unchanged), Number("start",1), Number("step",1), Number("digits",2),
            Bool(args,"numberPerDirectory"), Option("order", NamingOrder.Input));
        return new(NamingMode.Rename, paths, rules, Option("conflict", NamingConflict.Block), Bool(args, "renameFolders", true),
            Bool(args,"folderContents"), Bool(args,"includeSubfolders"), CustomNames: names);
    }

    private void CheckWrite(string path)
    {
        if (evidence.ProtectionReason(path) is { } reason) throw new IOException(reason);
        var actual = path;
        while (!File.Exists(actual) && !Directory.Exists(actual))
            actual = Path.GetDirectoryName(actual) ?? throw new IOException("No local output parent.");
        using var handle = SpaceFileMetadata.Open(actual);
        var data = SpaceFileMetadata.Read(handle);
        var resolved = DuplicatePathPolicy.ResolveLocalPath(handle);
        if (resolved is null || !PathsComparer.Equals(resolved, actual) || data.Cloud || data.Stamp.IsReparsePoint ||
            PathsComparer.Equals(actual, path) && data.Stamp.Attributes.HasFlag(FileAttributes.System))
            throw new IOException("The location is protected or resolves through an alias: " + path);
    }

    private object Execute(JsonElement args, CancellationToken token)
    {
        var id = Str(args, "planId");
        if (lastRun?.Id == id) return lastRun!.View();
        if (current is not { } batch || batch.Id != id)
            throw new ToolFailure("batch_preview_expired", "The batch preview is unavailable in this connection. Preview again.", id, "replaced_or_unknown");
        if (batch.PreviewExpired)
            throw new ToolFailure("batch_preview_expired", "The batch preview has expired. Preview again.", id, "expired");
        if (batch.InvalidationReason is { } reason)
            throw new ToolFailure("batch_preview_stale", "The batch changed after preview. Review a new batch plan.", id, reason);
        if (!Confirmed(args) || batch.Executed) return batch.View();
        if (!batch.CanExecute) throw new IOException("Resolve the diff conflicts before executing.");
        if (batch.FromStaging && !batch.InputPaths.SequenceEqual(WithBasket().Entries.Select(e => e.File.FullPath), StringComparer.Ordinal))
            throw batch.Invalidated("staging_changed", "Staging changed after preview. Review a new batch plan.");
        var pins = new List<FileStream>();
        try
        {
            foreach (var (path, stamp) in batch.Sources)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    CleanupPathPolicy.CheckAncestors(path);
                    if (batch.Kind == "rename" || batch.Plan is CopyPlan { IsMove: true }) CheckWrite(path);
                    else if (!stamp.IsDirectory)
                        pins.Add(File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read));
                    var actual = SpaceFileMetadata.Read(path).Stamp;
                    var createRoot = batch.Plan is NamingPlan { Request.Mode: NamingMode.Create } creation &&
                        PathsComparer.Equals(path, creation.Request.Destination);
                    if (createRoot ? actual.Identity != stamp.Identity || actual.IsReparsePoint : actual != stamp)
                        throw batch.Invalidated("input_changed", "An input changed after preview: " + path);
                }
                catch (Exception error) when (SpaceScanner.IsFileError(error))
                {
                    throw batch.Invalidated("input_unverifiable", $"A reviewed input could not be verified: {path}. {error.Message}");
                }
            }
            foreach (var row in batch.Rows.Where(r => r.Status == "ready"))
            {
                CheckWrite(row.Target);
                if (batch.Kind == "rename") CheckWrite(row.Source);
                if ((File.Exists(row.Target) || batch.Kind == "create" && Directory.Exists(row.Target)) && !(batch.Kind == "rename" && batch.Sources.ContainsKey(row.Target)))
                    throw batch.Invalidated("destination_changed", "A destination changed after preview: " + row.Target);
            }
            batch.Executed = true;
            switch (batch.Plan)
            {
                case NamingPlan rename:
                    var renamed = naming.ExecuteAsync(rename, null, token).GetAwaiter().GetResult();
                    batch.Rows = renamed.Items.Select(i => new WorkbenchDiff(i.Item.Source?.Path ?? i.Item.TemplatePath ?? "", i.ActualPath ?? i.Item.DisplayPath,
                        i.Outcome == NamingOutcome.Success ? "success" : i.Outcome == NamingOutcome.Skipped ? "skipped" : "failed", i.Message)).ToArray();
                    batch.Summary = renamed.Summary;
                    if (renamed.RecoveryId is { } journal && (renamed.Changes.Count > 0 ||
                        naming.RecoveriesAsync(default).GetAwaiter().GetResult().Any(r => r.Id == journal && r.Remaining > 0)))
                        batch.RenameJournal = journal;
                    batch.ChangedPaths = renamed.Changes.SelectMany(i => new[] { i.Before, i.After }).Distinct(PathsComparer).ToArray();
                    if (batch.Kind == "rename") RemapStage(renamed.Changes);
                    break;
                case CopyPlan copy:
                    PrepareDirectories(batch, copy.Items.Where(i => i.CanRun).Select(i => i.Source.IsDirectory ? i.Target : Path.GetDirectoryName(i.Target)!));
                    var recoveryDirectory = Path.Combine(profile, "McpWorkbench", "CopyRecovery", copy.IsMove ? batch.Id : "Copies");
                    var copyRun = new CopyService(recoveryDirectory, copiedOutput: (path, stamp) => batch.Published[path] = stamp);
                    var copied = copyRun.ExecuteAsync(copy, null, token).GetAwaiter().GetResult();
                    batch.Rows = copied.Items.Select(i => new WorkbenchDiff(i.Item.Source.Path, i.Item.Target,
                        i.Outcome == CopyOutcome.Success ? "success" : i.Outcome == CopyOutcome.Skipped ? "skipped" : "failed", i.Message)).ToArray();
                    if (copy.IsMove)
                    {
                        batch.MoveService = copyRun;
                        batch.MoveJournal = copyRun.RecoveriesAsync(default).GetAwaiter().GetResult().SingleOrDefault(r => r.IsMoveUndo)?.Id;
                        batch.ChangedPaths = copied.Changes.SelectMany(change => new[] { change.Before, change.After }).ToArray();
                        batch.RemovedDirectories = copied.Changes.Where(change => change.IsDirectory).Select(change => change.Before).ToArray();
                        RemapStage(copied.Changes);
                    }
                    else RecordOutputs(batch, copied.Outputs);
                    batch.Summary = copied.Summary;
                    break;
                case ConversionPlan convert:
                    PrepareDirectories(batch, convert.Items.Where(i => i.CanRun).Select(i => Path.GetDirectoryName(i.OutputPath!)!));
                    var converted = Converter((path, stamp) => batch.Published[path] = stamp).ConvertAsync(convert, null, token).GetAwaiter().GetResult();
                    batch.Rows = converted.Items.Select(i => new WorkbenchDiff(i.Item.Sources[0].Path, i.Item.OutputPath ?? "",
                        i.Output is not null ? "success" : i.Skipped ? "skipped" : "failed", i.Message)).ToArray();
                    RecordOutputs(batch, converted.Outputs);
                    batch.Summary = converted.Summary;
                    break;
            }
        }
        finally
        {
            foreach (var pin in pins) pin.Dispose();
            if (batch.CanUndo) lastRun = batch;
        }
        return batch.View();
    }
}
