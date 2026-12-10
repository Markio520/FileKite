using FileAssistant.Core.Features.Cleanup;

namespace FileAssistant.Core.Features.SpaceAnalysis;

public enum FolderMigrationHealth
{
    Healthy,
    TargetMissing,
    SourceMissing,
    LinkBroken,
    LinkReplaced
}

public enum FolderMigrationStage
{
    Scanning,
    CheckingLocks,
    Copying,
    Verifying,
    Switching,
    CleaningBackup,
    Restoring
}

public sealed record FolderMigrationRecord(
    string Id,
    string SourcePath,
    string TargetPath,
    long TotalBytes,
    int FileCount,
    DateTimeOffset MigratedAt,
    string Note = "");

public sealed record FolderMigrationSafety(bool Allowed, string Reason);

public sealed record FolderMigrationPlan(
    string SourcePath,
    string TargetPath,
    long TotalBytes,
    int FileCount,
    int DirectoryCount,
    long TargetFreeBytes,
    bool SourceIsNtfs,
    bool TargetIsNtfs,
    bool TargetAlreadyExists,
    CleanupLock[] Locks,
    bool LockQueryMayNeedElevation,
    string[] Warnings)
{
    public bool TargetHasEnoughSpace => TargetFreeBytes > TotalBytes;
    public bool CanExecute => SourceIsNtfs && TargetIsNtfs && !TargetAlreadyExists && TargetHasEnoughSpace && Locks.Length == 0;
}

public sealed record FolderMigrationProgress(
    FolderMigrationStage Stage,
    int CompletedFiles,
    int TotalFiles,
    long CompletedBytes,
    long TotalBytes,
    string CurrentPath);

public sealed record FolderMigrationResult(
    bool Succeeded,
    bool RolledBack,
    string Message,
    FolderMigrationRecord? Record = null,
    string[]? Warnings = null);

/// <summary>
/// Pure path safety policy for lossless NTFS directory junction migration.
/// Blocks OS core directories, profile roots, UWP package roots, self paths, and nested overlaps.
/// </summary>
public static class FolderMigrationPolicy
{
    private static readonly string[] RootProtectedNames =
    [
        "Windows",
        "WinSxS",
        "System32",
        "SysWOW64",
        "Boot",
        "Recovery",
        "EFI",
        "$Recycle.Bin",
        "System Volume Information",
        "PerfLogs",
        "Config.Msi",
        "MSOCache",
        "Program Files",
        "Program Files (x86)",
        "ProgramData",
        "Users",
        "Documents and Settings"
    ];

    public static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var full = Path.GetFullPath(path.Trim());
        var root = Path.GetPathRoot(full) ?? "";
        return string.Equals(full, root, StringComparison.OrdinalIgnoreCase)
            ? full
            : Path.TrimEndingDirectorySeparator(full);
    }

    public static FolderMigrationSafety CheckSource(string sourcePath, string? appDirectory = null, string? profileDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
            return new(false, "请选择要搬家的文件夹。");

        string full;
        try { full = Normalize(sourcePath); }
        catch { return new(false, "源路径格式无效。"); }

        if (!Path.IsPathFullyQualified(full) || full.StartsWith(@"\\", StringComparison.Ordinal))
            return new(false, "仅支持本地磁盘目录，不支持网络共享路径。");

        var root = Path.GetPathRoot(full) ?? "";
        if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            return new(false, "不能迁移整个磁盘根目录，请选择具体的子文件夹。");

        var relative = full[root.Length..].TrimStart('\\');
        var segments = relative.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return new(false, "不能迁移磁盘根目录。");

        // Block Windows directory and everything inside it.
        var windowsDir = SafeSpecial(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrEmpty(windowsDir) && IsSameOrUnder(full, windowsDir))
            return new(false, "Windows 系统目录不可搬迁，以免导致系统无法启动。");

        if (segments[0].Equals("Windows", StringComparison.OrdinalIgnoreCase))
            return new(false, "Windows 系统目录不可搬迁。");

        // Block critical root-level system folders (both the folder itself and anything inside).
        if (segments[0] is "$Recycle.Bin" or "System Volume Information" or "Boot" or "Recovery" or "EFI" or "Config.Msi" or "PerfLogs"
            || segments[0].Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)
            || segments[0].Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)
            || segments[0].Equals("Boot", StringComparison.OrdinalIgnoreCase)
            || segments[0].Equals("Recovery", StringComparison.OrdinalIgnoreCase)
            || segments[0].Equals("EFI", StringComparison.OrdinalIgnoreCase)
            || segments[0].Equals("Config.Msi", StringComparison.OrdinalIgnoreCase))
        {
            return new(false, $"系统保留目录“{segments[0]}”不可搬迁。");
        }

        // Block top-level container roots themselves (e.g. C:\Program Files, C:\ProgramData, C:\Users).
        if (segments.Length == 1 && RootProtectedNames.Any(n => n.Equals(segments[0], StringComparison.OrdinalIgnoreCase)))
            return new(false, $"不能直接迁移顶层系统目录“{segments[0]}”，请选择其中的具体子文件夹。");

        // Block ProgramData\Microsoft and WindowsApps / Common Files\Microsoft Shared.
        if (segments[0].Equals("ProgramData", StringComparison.OrdinalIgnoreCase)
            && segments.Length >= 2 && segments[1].Equals("Microsoft", StringComparison.OrdinalIgnoreCase))
            return new(false, "ProgramData\\Microsoft 包含系统组件登记与服务数据，不可搬迁。");

        if ((segments[0].Equals("Program Files", StringComparison.OrdinalIgnoreCase)
                || segments[0].Equals("Program Files (x86)", StringComparison.OrdinalIgnoreCase))
            && segments.Length >= 2
            && (segments[1].Equals("WindowsApps", StringComparison.OrdinalIgnoreCase)
                || segments[1].Equals("Windows Defender", StringComparison.OrdinalIgnoreCase)
                || segments[1].Equals("Windows Security", StringComparison.OrdinalIgnoreCase)
                || segments[1].Equals("Windows NT", StringComparison.OrdinalIgnoreCase)
                || segments[1].Equals("WindowsPowerShell", StringComparison.OrdinalIgnoreCase)
                || segments[1].Equals("ModifiableWindowsApps", StringComparison.OrdinalIgnoreCase)))
        {
            return new(false, $"受保护的 Windows 应用目录“{segments[0]}\\{segments[1]}”不可搬迁。");
        }

        // Block Users\<name> profile root, AppData root, AppData\Local\Microsoft\Windows, and UWP Packages.
        if (segments[0].Equals("Users", StringComparison.OrdinalIgnoreCase))
        {
            if (segments.Length == 2)
                return new(false, "不能直接迁移整个用户配置根目录，请选择其下的具体子文件夹。");

            if (segments.Length == 3 && segments[2].Equals("AppData", StringComparison.OrdinalIgnoreCase))
                return new(false, "不能直接迁移整个 AppData 根目录，请选择具体的应用数据子文件夹。");

            if (segments.Length == 4
                && segments[2].Equals("AppData", StringComparison.OrdinalIgnoreCase)
                && (segments[3].Equals("Local", StringComparison.OrdinalIgnoreCase)
                    || segments[3].Equals("Roaming", StringComparison.OrdinalIgnoreCase)
                    || segments[3].Equals("LocalLow", StringComparison.OrdinalIgnoreCase)))
            {
                return new(false, $"不能直接迁移整个 AppData\\{segments[3]} 目录，请选择具体的应用子文件夹。");
            }

            if (segments.Length >= 5
                && segments[2].Equals("AppData", StringComparison.OrdinalIgnoreCase)
                && segments[3].Equals("Local", StringComparison.OrdinalIgnoreCase))
            {
                if (segments[4].Equals("Packages", StringComparison.OrdinalIgnoreCase))
                    return new(false, "AppData\\Local\\Packages 存放商店应用沙盒权限，跨盘联接可能导致 UWP 应用无法启动。");

                if (segments[4].Equals("Microsoft", StringComparison.OrdinalIgnoreCase)
                    && (segments.Length == 5
                        || segments[5].Equals("Windows", StringComparison.OrdinalIgnoreCase)
                        || segments[5].Equals("WindowsApps", StringComparison.OrdinalIgnoreCase)
                        || segments[5].Equals("Credentials", StringComparison.OrdinalIgnoreCase)
                        || segments[5].Equals("Vault", StringComparison.OrdinalIgnoreCase)))
                {
                    return new(false, "Windows 核心用户配置目录不可搬迁。");
                }
            }
        }

        // Block moving FileKite's own running directory or profile directory.
        var ownApp = appDirectory ?? BundledLayout.AppDirectory;
        if (!string.IsNullOrWhiteSpace(ownApp) && (IsSameOrUnder(full, ownApp) || IsSameOrUnder(ownApp, full)))
            return new(false, "不能迁移纸鸢自身程序所在目录。");

        var ownProfile = profileDirectory ?? AppProfile.Directory;
        if (!string.IsNullOrWhiteSpace(ownProfile) && (IsSameOrUnder(full, ownProfile) || IsSameOrUnder(ownProfile, full)))
            return new(false, "不能迁移纸鸢自身配置与索引目录。");

        return new(true, "");
    }

    public static FolderMigrationSafety CheckTarget(string sourcePath, string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
            return new(false, "请选择迁移目标路径。");

        string source, target;
        try
        {
            source = Normalize(sourcePath);
            target = Normalize(targetPath);
        }
        catch { return new(false, "目标路径格式无效。"); }

        if (!Path.IsPathFullyQualified(target) || target.StartsWith(@"\\", StringComparison.Ordinal))
            return new(false, "目标路径必须是本机 NTFS 磁盘路径，不支持网络共享路径。");

        var targetRoot = Path.GetPathRoot(target) ?? "";
        if (string.Equals(target, targetRoot, StringComparison.OrdinalIgnoreCase))
            return new(false, "目标路径不能直接是磁盘根目录，请指定一个目标文件夹名称。");

        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
            return new(false, "目标路径不能与源文件夹相同。");

        if (IsSameOrUnder(target, source))
            return new(false, "目标路径不能位于源文件夹内部。");

        if (IsSameOrUnder(source, target))
            return new(false, "目标路径不能是源文件夹的上级目录。");

        return new(true, "");
    }

    public static string SuggestTargetPath(string sourcePath, string targetDriveRoot)
    {
        var normalized = Normalize(sourcePath);
        var leaf = Path.GetFileName(normalized);
        if (string.IsNullOrWhiteSpace(leaf)) leaf = "MigratedFolder";
        var drive = Path.GetPathRoot(targetDriveRoot) ?? targetDriveRoot;
        var baseDir = Path.Combine(drive, "FileKiteMigrated");
        var candidate = Path.Combine(baseDir, leaf);
        if (!Directory.Exists(candidate) && !File.Exists(candidate)) return candidate;
        for (int i = 2; i <= 99; i++)
        {
            var numbered = Path.Combine(baseDir, $"{leaf}_{i}");
            if (!Directory.Exists(numbered) && !File.Exists(numbered)) return numbered;
        }
        return Path.Combine(baseDir, $"{leaf}_{DateTime.Now:yyyyMMddHHmmss}");
    }

    public static bool IsSameOrUnder(string candidate, string root)
    {
        if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(root)) return false;
        var a = Normalize(candidate);
        var b = Normalize(root);
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
        var prefix = b.EndsWith('\\') ? b : b + '\\';
        return a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static string SafeSpecial(Environment.SpecialFolder folder)
    {
        try { return Environment.GetFolderPath(folder); }
        catch { return ""; }
    }
}
