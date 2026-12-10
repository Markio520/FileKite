using FileAssistant.Core.Features.SpaceAnalysis;

namespace FileAssistant.Core.Tests;

public sealed class FolderMigrationPolicyTests
{
    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"C:\Windows")]
    [InlineData(@"C:\Windows\System32")]
    [InlineData(@"C:\Windows\WinSxS")]
    [InlineData(@"C:\ProgramData")]
    [InlineData(@"C:\ProgramData\Microsoft")]
    [InlineData(@"C:\ProgramData\Microsoft\Windows")]
    [InlineData(@"C:\Program Files")]
    [InlineData(@"C:\Program Files (x86)")]
    [InlineData(@"C:\Program Files\WindowsApps")]
    [InlineData(@"C:\Users")]
    [InlineData(@"C:\Users\Alice")]
    [InlineData(@"C:\Users\Alice\AppData")]
    [InlineData(@"C:\Users\Alice\AppData\Local")]
    [InlineData(@"C:\Users\Alice\AppData\Roaming")]
    [InlineData(@"C:\Users\Alice\AppData\Local\Packages")]
    [InlineData(@"C:\Users\Alice\AppData\Local\Packages\SomeApp")]
    [InlineData(@"C:\Users\Alice\AppData\Local\Microsoft\Windows")]
    [InlineData(@"C:\$Recycle.Bin")]
    [InlineData(@"C:\System Volume Information")]
    [InlineData(@"\\server\share\folder")]
    public void CheckSource_BlocksProtectedAndInvalidPaths(string path)
    {
        var result = FolderMigrationPolicy.CheckSource(path, @"D:\Apps\FileKite", @"C:\Users\Alice\AppData\Local\FileAssistant");
        Assert.False(result.Allowed, $"Expected blocked: {path}");
        Assert.NotEmpty(result.Reason);
    }

    [Theory]
    [InlineData(@"C:\Users\Alice\AppData\Local\Tencent\WeChat")]
    [InlineData(@"C:\Users\Alice\Documents\BigVideos")]
    [InlineData(@"C:\Program Files\Steam\steamapps")]
    [InlineData(@"C:\Games\Cyberpunk")]
    [InlineData(@"C:\ProgramData\DockerDesktop")]
    public void CheckSource_AllowsOrdinaryUserAndAppDataFolders(string path)
    {
        var result = FolderMigrationPolicy.CheckSource(path, @"D:\Apps\FileKite", @"C:\Users\Alice\AppData\Local\FileAssistant");
        Assert.True(result.Allowed, $"Expected allowed: {path}, got reason: {result.Reason}");
    }

    [Fact]
    public void CheckSource_BlocksOwnAppAndProfileDirectories()
    {
        Assert.False(FolderMigrationPolicy.CheckSource(@"D:\Apps\FileKite\Runtime", @"D:\Apps\FileKite", @"C:\Profile\FA").Allowed);
        Assert.False(FolderMigrationPolicy.CheckSource(@"D:\Apps", @"D:\Apps\FileKite", @"C:\Profile\FA").Allowed);
        Assert.False(FolderMigrationPolicy.CheckSource(@"C:\Profile\FA", @"D:\Apps\FileKite", @"C:\Profile\FA").Allowed);
    }

    [Fact]
    public void CheckTarget_RejectsOverlapRootAndSamePath()
    {
        Assert.False(FolderMigrationPolicy.CheckTarget(@"C:\Data\Big", @"C:\Data\Big").Allowed);
        Assert.False(FolderMigrationPolicy.CheckTarget(@"C:\Data\Big", @"C:\Data\Big\Sub").Allowed);
        Assert.False(FolderMigrationPolicy.CheckTarget(@"C:\Data\Big\Sub", @"C:\Data\Big").Allowed);
        Assert.False(FolderMigrationPolicy.CheckTarget(@"C:\Data\Big", @"D:\").Allowed);
        Assert.True(FolderMigrationPolicy.CheckTarget(@"C:\Data\Big", @"D:\FileKiteMigrated\Big").Allowed);
    }

}
