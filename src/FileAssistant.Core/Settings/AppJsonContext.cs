using System.Text.Json.Serialization;
using FileAssistant.Core.Features.FileCollections;
using FileAssistant.Core.Features.SpaceAnalysis;

namespace FileAssistant.Core.Settings;

[JsonSourceGenerationOptions(WriteIndented = true, IgnoreReadOnlyProperties = true)]
[JsonSerializable(typeof(FileCollectionSnapshot))]
public sealed partial class FileCollectionJsonContext : JsonSerializerContext;

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(SpaceVolume))]
[JsonSerializable(typeof(Dictionary<SpaceIssueKind, int>))]
[JsonSerializable(typeof(IReadOnlyDictionary<SpaceIssueKind, int>))]
[JsonSerializable(typeof(List<SpaceIssue>))]
[JsonSerializable(typeof(IReadOnlyList<SpaceIssue>))]
[JsonSerializable(typeof(List<int>))]
[JsonSerializable(typeof(IReadOnlyList<int>))]
[JsonSerializable(typeof(SpaceBaselineSnapshot))]
[JsonSerializable(typeof(List<SpaceBaselineSummary>))]
[JsonSerializable(typeof(SpaceBaselineSummary[]))]
public sealed partial class SpaceDataJsonContext : JsonSerializerContext;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(FolderMigrationRecord[]))]
[JsonSerializable(typeof(List<FolderMigrationRecord>))]
public sealed partial class FolderMigrationJsonContext : JsonSerializerContext;
