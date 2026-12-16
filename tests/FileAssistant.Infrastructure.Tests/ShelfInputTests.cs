using FileAssistant.Core.Features.FileInput;
using FileAssistant.Infrastructure.FileSystem;

namespace FileAssistant.Infrastructure.Tests;

public sealed class ShelfInputTests
{
    [Fact]
    public async Task OnlyLocalPathsReachTheShelfAndOriginalsStayInPlace()
    {
        var reader = new FileInputReader { LocalOnly = true };
        var local = typeof(ShelfInputTests).Assembly.Location;
        var result = await reader.ReadAsync([local, local, Path.GetDirectoryName(local)!,
            @"\\server.invalid\share\item", @"\\.\PhysicalDrive0", "https://example.invalid/", "relative.txt"], default);
        Assert.Equal(FileImportStatus.Ready, result.Items[0].Status);
        Assert.Equal(FileImportStatus.Duplicate, result.Items[1].Status);
        Assert.True(result.Items[2].File?.IsFolder);
        Assert.Equal(4, result.Unsupported);
        Assert.True(File.Exists(local));
    }
}
