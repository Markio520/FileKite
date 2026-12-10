using System.ComponentModel;
using FileAssistant.Core.Paths;
using FileAssistant.Infrastructure.FileSystem;

namespace FileAssistant.Infrastructure.Cleanup;

internal static class CleanupPathPolicy
{
    public static string Normalize(string path) => WindowsPathSyntax.NormalizeLocal(path);

    public static bool Within(string path, string parent) => WindowsPathSyntax.IsSameOrUnder(path, parent);

    public static string Check(string path, bool allowMissingAncestors = false)
    {
        var full = Normalize(path);
        var root = Path.GetPathRoot(full)!;
        if (full.Equals(Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase) ||
            new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("不能清理整个磁盘或此类型的位置。");
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var app = FileAssistant.Core.BundledLayout.AppDirectory;
        var profile = FileAssistant.Core.AppProfile.Directory;
        if (Within(full, windows) || Within(full, app) || Within(app, full) ||
            (!string.IsNullOrWhiteSpace(profile) && (Within(full, profile) || Within(profile, full))))
            throw new IOException("此目标属于系统或当前应用，不能清理。");
        if (SystemPathCatalog.IsCriticalBootRootChild(full, root))
            throw new IOException("此目标属于系统启动或核心保护位置，不能清理。");
        var special = new[] { Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.CommonProgramFiles, Environment.SpecialFolder.CommonProgramFilesX86,
            Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments };
        if (special.Select(Environment.GetFolderPath).Where(value => value.Length > 0)
            .Any(value => Within(value, full)))
            throw new IOException("不能清理整个系统、用户资料或共享数据目录。");
        if (SystemPathCatalog.ContainsManagedSegment(full, SystemPathCatalog.VolumeManagedSegmentNames))
            throw new IOException("此目录由 Windows 管理，不能直接清理。");
        CheckAncestors(full, allowMissingAncestors);
        return full;
    }

    public static void CheckAncestors(string path, bool allowMissing = false)
    {
        for (var current = Path.GetDirectoryName(path); current is not null; current = Path.GetDirectoryName(current))
        {
            SpaceFileMetadata.Metadata metadata;
            try { metadata = SpaceFileMetadata.Read(current); }
            catch (Win32Exception error) when (allowMissing && error.NativeErrorCode is 2 or 3) { continue; }
            if (metadata.Stamp.IsReparsePoint || metadata.Cloud || !metadata.Stamp.IsDirectory)
                throw new IOException("路径经过链接或云端目录，未执行清理。");
        }
    }
}
