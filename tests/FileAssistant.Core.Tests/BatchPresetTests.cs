using FileAssistant.Core.Features.CreateOrRename;
using FileAssistant.Core.Presets;
using FileAssistant.Core.Settings;

namespace FileAssistant.Core.Tests;

public sealed class BatchPresetTests
{
    private static BatchStep Step => new(Rename: new(NamingMode.Rename, [], new(Suffix: "-ok")));

    [Fact]
    public void OnlyOneOrTwoParameterOnlySteps()
    {
        Assert.Throws<InvalidDataException>(() => BatchPreset.Create("empty"));
        Assert.Throws<InvalidDataException>(() => BatchPreset.Create("three", Step, Step, Step));
        Assert.Throws<InvalidDataException>(() => BatchPreset.Create("empty step", new BatchStep()));
        Assert.Throws<InvalidDataException>(() => BatchPreset.Create("paths", Step with { Rename = Step.Rename! with { Paths = ["input.txt"] } }));
        Assert.Throws<InvalidDataException>(() => BatchPreset.Create("create", Step with { Rename = Step.Rename! with { Mode = NamingMode.Create } }));
        Assert.Throws<InvalidDataException>(() => BatchPreset.Create("mixed", Step with { Copy = new([], "out") }));
        Assert.Equal(2, BatchPreset.Create("two", Step, Step).Steps.Count);
    }

    [Fact]
    public void WheelKeepsStableIdentifier()
    {
        var preset = BatchPreset.Create("rename", Step);
        var action = preset.ToWheelAction();
        Assert.True(WheelCatalog.IsValid(action));
        Assert.Equal("filekite", WheelCatalog.Category(action));
        Assert.False(WheelCatalog.IsValid(action with { Value = "script" }));
        Assert.Equal(preset.Id, Guid.Parse(action.Value));
    }
}
