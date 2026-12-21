using FileAssistant.Core.Engines;
using FileAssistant.Core.Features.CreateOrRename;
using FileAssistant.Core.Features.Organize;
using FileAssistant.Core.Settings;

namespace FileAssistant.Core.Presets;

// Requests persist parameters only. A preset may never supply its own input paths.
public sealed record BatchStep(NamingRequest? Rename = null, ConversionRequest? Convert = null, CopyRequest? Copy = null)
{
    public void Validate()
    {
        static bool Output(OutputLocation location, string path) => Enum.IsDefined(location) && path != null &&
            (location != OutputLocation.Fixed || Path.IsPathFullyQualified(path));

        if (Rename is { } rename && Convert == null && Copy == null &&
            rename is { Mode: NamingMode.Rename, Paths.Count: 0, CustomNames: null, Entries: null, DirectoryPaths: null,
                Template: "", Names: "", Destination: "", Subdirectories: "",
                Rules: { Pattern.Length: > 0, Prefix: not null, Suffix: not null, Find: not null, Replacement: not null,
                    Delete: not null, Digits: >= 1 and <= 12, Start: >= 0, Step: >= 1, RemoveAt: >= 0, RemoveCount: >= 0 } } &&
            Enum.IsDefined(rename.Conflict) && Enum.IsDefined(rename.Rules.Order) && Enum.IsDefined(rename.Rules.Case)) return;
        if (Convert is { Paths.Count: 0, Quality: >= 1 and <= 100, PdfDpi: >= 72 and <= 600 } conversion &&
            Rename == null && Copy == null && Enum.IsDefined(conversion.Target) && Enum.IsDefined(conversion.Collision) &&
            Output(conversion.Location, conversion.OutputDirectory))
        {
            try { conversion.Options.Validate(); }
            catch (FileProcessingException error) { throw new InvalidDataException(error.Message, error); }
            return;
        }
        if (Copy is { Paths.Count: 0, SkeletonFind: not null, SkeletonReplace: not null } copy &&
            Rename == null && Convert == null && Output(copy.Location, copy.Destination) &&
            Enum.IsDefined(copy.Operation) && Enum.IsDefined(copy.Layout) && Enum.IsDefined(copy.Conflict) &&
            Enum.IsDefined(copy.GatherFilter) && Enum.IsDefined(copy.ClassifyBy) && Enum.IsDefined(copy.SubDateLayer) &&
            Enum.IsDefined(copy.DateGranularity) && Enum.IsDefined(copy.NameMatchRule) &&
            !(copy.Operation == CopyOperation.Move && copy.Layout == CopyLayout.Skeleton)) return;
        throw new InvalidDataException();
    }
}

public sealed record BatchPreset(int Version, Guid Id, string Name, IReadOnlyList<BatchStep> Steps)
{
    public const int CurrentVersion = 1;

    public static BatchPreset Create(string name, params BatchStep[] steps) =>
        new BatchPreset(CurrentVersion, Guid.NewGuid(), name.Trim(), steps).Validate();

    public BatchPreset Validate()
    {
        if (Version != CurrentVersion || Id == Guid.Empty || string.IsNullOrWhiteSpace(Name) || Name.Length > 80 ||
            Name.Any(char.IsControl) || Steps is not { Count: 1 or 2 }) throw new InvalidDataException();
        foreach (var step in Steps) (step ?? throw new InvalidDataException()).Validate();
        return this;
    }

    public WheelAction ToWheelAction() => new("fk-preset", Name, Id.ToString("N"), "staging");
}
