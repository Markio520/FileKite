using FileAssistant.Core.Engines;
using FileAssistant.Core.Features.CreateOrRename;
using FileAssistant.Core.Features.Organize;

namespace FileAssistant.Core.Presets;

public sealed record BatchTarget(string Source, string Target, bool Ready, string? Issue, bool Overwrite = false);

public sealed record BatchPreview(IReadOnlyList<BatchTarget> Targets, NamingPlan? Rename = null,
    ConversionPlan? Convert = null, CopyPlan? Copy = null)
{
    public bool CanRun => Rename is { InvalidCount: 0, ReadyCount: > 0 } ||
        Convert is { ReadyCount: > 0 } || Copy is { PendingCount: 0, ReadyCount: > 0 };
}

/// <summary>Builds only one preview. Inputs are provided by the caller, never by an imported preset.</summary>
public sealed class BatchPlanner(INamingService naming, IFileProcessingService conversion, ICopyService copy)
{
    public async Task<BatchPreview> PreviewAsync(BatchStep step, IReadOnlyList<string> inputs, CancellationToken token)
    {
        step.Validate();
        token.ThrowIfCancellationRequested();
        if (inputs.Count == 0 || inputs.Any(path => !Path.IsPathFullyQualified(path))) throw new InvalidDataException();
        var paths = inputs.Distinct(StringComparer.Ordinal).ToArray();
        if (step.Rename is { } rename)
        {
            var plan = await naming.PlanAsync(rename with { Paths = paths }, token).ConfigureAwait(false);
            return new(plan.Items.Select(i => new BatchTarget(i.Source!.Path, i.DisplayPath, i.CanRun, i.Message)).ToArray(), Rename: plan);
        }
        if (step.Convert is { } convert)
        {
            if (!ConversionCapabilities.GetCommonTargets(paths, convert.Options.Mode).Contains(convert.Target))
                throw new InvalidDataException();
            var plan = await conversion.CreatePlanAsync(convert with { Paths = paths }, token).ConfigureAwait(false);
            return new(plan.Items.Select(i => new BatchTarget(string.Join("\n", i.Sources.Select(x => x.Path)),
                i.OutputPath ?? "", i.CanRun, i.Error, i.OverwriteTarget != null)).ToArray(), Convert: plan);
        }
        var request = step.Copy! with { Paths = paths };
        var result = await copy.PlanAsync(request, null, token).ConfigureAwait(false);
        return new(result.Items.Select(i => new BatchTarget(i.Source.Path, i.Target, i.CanRun, i.Message,
            i.Action == CopyAction.Overwrite)).ToArray(), Copy: result);
    }
}
