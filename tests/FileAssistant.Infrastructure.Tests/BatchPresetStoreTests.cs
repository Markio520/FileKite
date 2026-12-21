using FileAssistant.Core.Engines;
using FileAssistant.Core.Features.CreateOrRename;
using FileAssistant.Core.Features.Organize;
using FileAssistant.Core.Presets;
using FileAssistant.Infrastructure.Engines;
using FileAssistant.Infrastructure.FileSystem;
using FileAssistant.Infrastructure.Persistence;
using ImageMagick;

namespace FileAssistant.Infrastructure.Tests;

public sealed class BatchPresetStoreTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("fk-preset-").FullName;
    private string Catalog => Path.Combine(root, "library.json");
    private static BatchStep Rename => new(Rename: new(NamingMode.Rename, [], new(Prefix: "done-")));
    private BatchStep Copy => new(Copy: new([], Path.Combine(root, "output"), CopyLayout.Flat));
    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public async Task CatalogEditImportAsCopyAndRemove()
    {
        var store = new BatchPresetStore(Catalog);
        var preset = BatchPreset.Create("first", Rename, Copy);
        await store.SaveAsync(preset);
        await store.SaveAsync(preset with { Name = "updated" });
        var saved = Assert.Single((await store.LoadAsync()).Items);
        Assert.Equal("updated", saved.Name);
        Assert.Equal("done-", saved.Steps[0].Rename!.Rules.Prefix);
        Assert.Equal(CopyLayout.Flat, saved.Steps[1].Copy!.Layout);
        var imported = await store.ImportAsync(await BatchPresetStore.ExportAsync(saved, root));
        Assert.NotEqual(preset.Id, imported.Id);
        Assert.Equal(2, (await store.LoadAsync()).Items.Count);
        await store.RemoveAsync(preset.Id);
        Assert.Equal(imported.Id, Assert.Single((await store.LoadAsync()).Items).Id);
    }

    [Fact]
    public async Task BrokenCatalogAndUnsupportedVersionsDoNotHideOtherPresets()
    {
        var store = new BatchPresetStore(Catalog);
        File.WriteAllText(Catalog, "{");
        Assert.Equal(1, (await store.LoadAsync()).Invalid);
        var item = BatchPresetStore.Serialize(BatchPreset.Create("test", Rename));
        var newer = item.Replace("\"Version\": 1", "\"Version\": 2");
        Assert.Throws<InvalidDataException>(() => BatchPresetStore.Parse(newer));
        File.WriteAllText(Catalog, $"[null,{{}},{item},{newer}]");
        var (valid, invalid) = await store.LoadAsync();
        Assert.Single(valid);
        Assert.Equal(3, invalid);
        await store.SaveAsync(BatchPreset.Create("copy", Copy));
        Assert.Single(Directory.GetFiles(root, "*.bak"));
    }

    [Fact]
    public async Task RealRenameAndCopyPreviewOnlyUntilExplicitExecution()
    {
        var store = new BatchPresetStore(Catalog);
        await store.SaveAsync(BatchPreset.Create("process", Rename, Copy));
        var steps = Assert.Single((await store.LoadAsync()).Items).Steps;
        var input = Path.Combine(root, "source.txt");
        File.WriteAllText(input, "sample");
        var naming = new NamingService(Path.Combine(root, "rename-journal"));
        var copy = new CopyService(Path.Combine(root, "copy-journal"));
        var planner = new BatchPlanner(naming, new LocalFileProcessingService(new("unused", Path.Combine(root, "cache"))), copy);
        var first = await planner.PreviewAsync(steps[0], [input], default);
        var renamed = Path.Combine(root, "done-source.txt");
        Assert.True(first.CanRun);
        Assert.Equal(renamed, Assert.Single(first.Targets).Target);
        Assert.False(File.Exists(renamed));
        var report = await naming.ExecuteAsync(first.Rename!, null, default);
        var output = Assert.Single(report.Items).ActualPath!;
        Assert.Equal(renamed, output);
        var second = await planner.PreviewAsync(steps[1], [output], default);
        Assert.True(second.CanRun);
        var target = Assert.Single(second.Targets).Target;
        Assert.Equal(Path.Combine(root, "output", "done-source.txt"), target);
        Assert.False(File.Exists(target));
        var copied = await copy.ExecuteAsync(second.Copy!, null, default);
        Assert.Equal("sample", File.ReadAllText(Assert.Single(copied.Outputs).FullPath));
    }

    [Fact]
    public async Task ConversionPreviewUsesActualTargetAndRejectsIncompatibleBatch()
    {
        string path = Path.Combine(root, "image.png");
        using (var image = new MagickImage(MagickColors.Red, 4, 4)) image.Write(path, MagickFormat.Png);
        var service = new LocalFileProcessingService(new("unused", Path.Combine(root, "cache")));
        var planner = new BatchPlanner(new NamingService(root), service, new CopyService(root));
        var step = new BatchStep(Convert: new([], root, ConversionTarget.Jpeg, 75));
        var preview = await planner.PreviewAsync(step, [path], default);
        Assert.True(preview.CanRun);
        var target = Assert.Single(preview.Targets).Target;
        Assert.False(File.Exists(target));
        Assert.Equal(75, preview.Convert!.Request.Quality);
        Assert.Equal(target, Assert.Single((await service.ConvertAsync(preview.Convert, null, default)).Outputs).FullPath);
        await Assert.ThrowsAsync<InvalidDataException>(() => planner.PreviewAsync(step, [path, target], default));
    }

    [Fact]
    public void ConversionOptionsRoundTrip()
    {
        var step = new BatchStep(Convert: new([], root, ConversionTarget.WebP, 77, Settings: new(MaximumEdge: 1200)));
        var preset = BatchPreset.Create("web", step);
        var loaded = BatchPresetStore.Parse(BatchPresetStore.Serialize(preset));
        Assert.Equal(77, loaded.Steps[0].Convert!.Quality);
        Assert.Equal(1200, loaded.Steps[0].Convert!.Options.MaximumEdge);
    }
}
