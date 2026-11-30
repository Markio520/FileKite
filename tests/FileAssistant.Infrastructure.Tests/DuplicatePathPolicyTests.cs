using FileAssistant.Infrastructure.Duplicates;
using FileAssistant.Infrastructure.FileSystem;

namespace FileAssistant.Infrastructure.Tests;

public sealed class DuplicatePathPolicyTests
{
    [Fact]
    public void RecognizesExplicitInstallLocationAndCorroboratedExecutables()
    {
        var fixture = Directory.CreateTempSubdirectory("FileKite-InstallLocations-");
        try
        {
            var install = Directory.CreateDirectory(Path.Join(fixture.FullName, "installed app")).FullName;
            var backup = Directory.CreateDirectory(Path.Join(fixture.FullName, "installed app backup")).FullName;
            var program = Path.Join(install, "reader.exe");
            var uninstall = Path.Join(install, "uninstall.exe");
            var manual = Path.Join(backup, "copy.msi");
            var config = Path.Join(install, "configuration.bin");
            foreach (var file in new[] { program, uninstall, manual, config }) File.WriteAllText(file, "fixture");

            var registered = DuplicatePathPolicy.RegisteredLocation($"\"{install}\\\"", null, null);
            Assert.Equal(install, registered);
            Assert.Equal(install, DuplicatePathPolicy.RegisteredLocation(null, $"\"{program}\",0", $"\"{uninstall}\" --remove"));
            Assert.Equal(install, DuplicatePathPolicy.RegisteredLocation(null, $"{program},-1", $"{uninstall} --remove"));
            Assert.Null(DuplicatePathPolicy.RegisteredLocation(null, program, manual));
            Assert.Null(DuplicatePathPolicy.RegisteredLocation(program, null, null));
            Assert.Null(DuplicatePathPolicy.RegisteredLocation(Path.GetPathRoot(install), null, null));
            Assert.Null(DuplicatePathPolicy.RegisteredLocation(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), null, null));

            var policy = new DuplicatePathPolicy([registered!]);
            Assert.True(policy.IsProtected(config));
            Assert.False(policy.IsProtected(manual));
            using var protectedFile = SpaceFileMetadata.Open(config);
            Assert.Throws<IOException>(() => policy.CheckRecycle(config, protectedFile));
            using var portableInstaller = SpaceFileMetadata.Open(manual);
            policy.CheckRecycle(manual, portableInstaller);
        }
        finally { fixture.Delete(true); }
    }
}
