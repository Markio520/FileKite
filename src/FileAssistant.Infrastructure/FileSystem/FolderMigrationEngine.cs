using System.Buffers;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FileAssistant.Core.Features.Cleanup;
using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Infrastructure.Cleanup;

namespace FileAssistant.Infrastructure.FileSystem;

public sealed record MigrationDriveOption(
    string Root,
    string Label,
    long FreeBytes,
    long TotalBytes,
    bool IsSameDriveAsSource);

/// <summary>
/// Executes lossless NTFS directory junction migrations and one-click restores
/// with lock inspection, full SHA-256 verification, atomic swap, and automatic rollback.
/// </summary>
public sealed class FolderMigrationEngine
{
    private readonly FolderMigrationStore store;

    public FolderMigrationEngine(string profileDirectory)
    {
        store = new FolderMigrationStore(profileDirectory);
    }

    public IReadOnlyList<FolderMigrationRecord> LoadRecords() => store.Load();

    public bool RemoveRecord(string id) => store.Remove(id);

    public static MigrationDriveOption[] ListNtfsTargetDrives(string sourcePath)
    {
        var sourceRoot = Path.GetPathRoot(FolderMigrationPolicy.Normalize(sourcePath)) ?? "";
        var options = new List<MigrationDriveOption>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady || drive.DriveType != DriveType.Fixed) continue;
                if (!string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase)) continue;
                bool same = string.Equals(drive.Name, sourceRoot, StringComparison.OrdinalIgnoreCase);
                options.Add(new MigrationDriveOption(
                    drive.Name,
                    string.IsNullOrWhiteSpace(drive.VolumeLabel) ? drive.Name.TrimEnd('\\') : drive.VolumeLabel,
                    drive.AvailableFreeSpace,
                    drive.TotalSize,
                    same));
            }
            catch { }
        }
        return options
            .OrderBy(d => d.IsSameDriveAsSource)
            .ThenByDescending(d => d.FreeBytes)
            .ToArray();
    }

    public static FolderMigrationHealth CheckHealth(FolderMigrationRecord record)
    {
        if (!Directory.Exists(record.TargetPath))
            return FolderMigrationHealth.TargetMissing;

        if (!Directory.Exists(record.SourcePath))
            return FolderMigrationHealth.SourceMissing;

        if (!NtfsJunction.TryReadTarget(record.SourcePath, out var actualTarget))
            return FolderMigrationHealth.LinkReplaced;

        var expected = FolderMigrationPolicy.Normalize(record.TargetPath);
        return string.Equals(actualTarget, expected, StringComparison.OrdinalIgnoreCase)
            ? FolderMigrationHealth.Healthy
            : FolderMigrationHealth.LinkBroken;
    }

    public FolderMigrationResult RepairJunction(FolderMigrationRecord record)
    {
        var health = CheckHealth(record);
        if (health == FolderMigrationHealth.Healthy)
            return new(true, false, "目录联接正常，无需修复。", record);

        if (health == FolderMigrationHealth.TargetMissing)
            return new(false, false, $"目标目录不存在，无法重建联接：{record.TargetPath}");

        if (health == FolderMigrationHealth.LinkReplaced)
            return new(false, false, "原路径已被普通文件夹占用，为防止数据覆盖已停止自动修复。");

        try
        {
            if (health == FolderMigrationHealth.LinkBroken)
                NtfsJunction.DeleteJunction(record.SourcePath);

            var parent = Path.GetDirectoryName(record.SourcePath);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

            NtfsJunction.Create(record.SourcePath, record.TargetPath);
            return new(true, false, "已重新建立 NTFS 目录联接，原路径已恢复可用。", record);
        }
        catch (Exception ex)
        {
            return new(false, false, "重建联接失败：" + ex.Message);
        }
    }

    public Task<FolderMigrationPlan> InspectAsync(string sourcePath, string targetPath, CancellationToken token) =>
        Task.Run(() => Inspect(sourcePath, targetPath, token), token);

    public FolderMigrationPlan Inspect(string sourcePath, string targetPath, CancellationToken token)
    {
        var source = FolderMigrationPolicy.Normalize(sourcePath);
        var target = FolderMigrationPolicy.Normalize(targetPath);
        var warnings = new List<string>();

        var srcSafety = FolderMigrationPolicy.CheckSource(source);
        if (!srcSafety.Allowed) throw new InvalidOperationException(srcSafety.Reason);

        var dstSafety = FolderMigrationPolicy.CheckTarget(source, target);
        if (!dstSafety.Allowed) throw new InvalidOperationException(dstSafety.Reason);
        CopyFileSystem.CheckPath(source);
        CopyFileSystem.CheckPath(target);

        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException($"找不到源文件夹：{source}");

        var srcAttrs = File.GetAttributes(source);
        if ((srcAttrs & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("该目录已经是符号链接或目录联接，无需再次搬家。");

        bool sourceNtfs = IsNtfsDrive(source, out _);
        bool targetNtfs = IsNtfsDrive(target, out var targetFree);
        bool targetExists = Directory.Exists(target) || File.Exists(target);

        if (!sourceNtfs) warnings.Add("源路径所在磁盘不是 NTFS 文件系统，无法在原位创建 NTFS 目录联接。");
        if (!targetNtfs) warnings.Add("目标路径所在磁盘不是 NTFS 文件系统，不支持跨盘无损联接迁移。");
        if (targetExists) warnings.Add("目标路径已存在同名文件或目录，请更换空目标路径。");

        var scan = ScanTree(source, token);
        warnings.AddRange(scan.Warnings);

        if (targetFree <= scan.TotalBytes)
            warnings.Add("目标磁盘可用空间不足以容纳源文件夹的全部内容。");
        else if (targetFree - scan.TotalBytes < 256L * 1024 * 1024)
            warnings.Add("迁移后目标盘剩余空间将不足 256 MB，建议保留更多余量。");

        CleanupLock[] locks = [];
        bool mayNeedElevation = false;
        try
        {
            var lockReport = WindowsFileLocks.Find([source], token, quick: true);
            locks = lockReport.Locks;
            mayNeedElevation = lockReport.LockQueryMayNeedElevation;
            if (locks.Length > 0)
                warnings.Add($"检测到 {locks.Length} 个进程正在占用此目录，请先关闭相关程序再搬家。");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            warnings.Add("占用检查未完全完成：" + ex.Message);
        }

        return new FolderMigrationPlan(
            source,
            target,
            scan.TotalBytes,
            scan.Files.Count,
            scan.Directories.Count,
            targetFree,
            sourceNtfs,
            targetNtfs,
            targetExists,
            locks,
            mayNeedElevation,
            warnings.ToArray());
    }

    public Task<FolderMigrationResult> MigrateAsync(
        string sourcePath,
        string targetPath,
        IProgress<FolderMigrationProgress>? progress,
        CancellationToken token) =>
        Task.Run(() => Migrate(sourcePath, targetPath, progress, token), token);

    public FolderMigrationResult Migrate(
        string sourcePath,
        string targetPath,
        IProgress<FolderMigrationProgress>? progress,
        CancellationToken token)
    {
        var source = FolderMigrationPolicy.Normalize(sourcePath);
        var target = FolderMigrationPolicy.Normalize(targetPath);

        var srcSafety = FolderMigrationPolicy.CheckSource(source);
        if (!srcSafety.Allowed) return new(false, false, srcSafety.Reason);
        var dstSafety = FolderMigrationPolicy.CheckTarget(source, target);
        if (!dstSafety.Allowed) return new(false, false, dstSafety.Reason);

        if (!Directory.Exists(source))
            return new(false, false, $"找不到源文件夹：{source}");
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            return new(false, false, "该目录已经是符号链接或目录联接，无需再次搬家。");
        if (!IsNtfsDrive(source, out _))
            return new(false, false, "源目录所在磁盘不是 NTFS，无法建立原位目录联接。");
        if (!IsNtfsDrive(target, out var targetFree))
            return new(false, false, "目标目录所在磁盘不是 NTFS。");
        if (Directory.Exists(target) || File.Exists(target))
            return new(false, false, $"目标路径已存在，为防覆盖已取消：{target}");

        progress?.Report(new(FolderMigrationStage.Scanning, 0, 0, 0, 0, source));
        TreeScan scan;
        try
        {
            CopyFileSystem.CheckPath(source);
            CopyFileSystem.CheckPath(target);
            scan = ScanTree(source, token);
        }
        catch (OperationCanceledException)
        {
            return new(false, false, "已取消扫描，原目录未做任何改动。");
        }
        catch (Exception ex)
        {
            return new(false, false, "扫描源目录失败：" + ex.Message);
        }

        if (scan.HasUnsupportedReparsePoints)
            return new(false, false, "源目录内部包含受保护或不支持跨盘重建的符号链接，为保证无损已取消搬家。", Warnings: scan.Warnings.ToArray());

        if (targetFree <= scan.TotalBytes)
            return new(false, false, "目标磁盘可用空间不足。");

        bool targetCreated = false;
        string? backupPath = null;
        bool sourceMovedToBackup = false;
        bool junctionCreated = false;
        SpaceIdentity? targetIdentity = null;

        try
        {
            using var pinnedSource = FileCleanupEngine.PinAncestors(source);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var pinnedTarget = FileCleanupEngine.PinAncestors(target);
            NamingFileSystem.CreateDirectory(target);
            targetCreated = true;
            targetIdentity = SpaceFileMetadata.Read(target).Stamp.Identity;
            CopyAndVerifyTree(source, target, scan, FolderMigrationStage.Copying, progress, token);

            // Atomic swap phase (non-cancellable once Directory.Move starts to prevent half-states).
            progress?.Report(new(FolderMigrationStage.Switching, scan.Files.Count, scan.Files.Count, scan.TotalBytes, scan.TotalBytes, source));
            token.ThrowIfCancellationRequested();
            backupPath = MakeTempSibling(source, "fk-migrating");

            try
            {
                Directory.Move(source, backupPath);
                sourceMovedToBackup = true;
            }
            catch (Exception moveEx)
            {
                throw new IOException("无法锁定并切换原目录（可能有程序正在占用其中的文件）。", moveEx);
            }

            VerifySourceTree(backupPath, scan);
            NtfsJunction.Create(source, target);
            junctionCreated = true;

            if (!NtfsJunction.TryReadTarget(source, out var verifiedTarget)
                || !string.Equals(verifiedTarget, target, StringComparison.OrdinalIgnoreCase)
                || !Directory.Exists(source))
            {
                throw new IOException("目录联接校验失败，正在回滚至原目录。");
            }

            var record = new FolderMigrationRecord(
                Guid.NewGuid().ToString("N")[..12],
                source,
                target,
                scan.TotalBytes,
                scan.Files.Count,
                DateTimeOffset.Now);
            store.AddOrUpdate(record);

            var warnings = new List<string>(scan.Warnings);
            try { progress?.Report(new(FolderMigrationStage.CleaningBackup, scan.Files.Count, scan.Files.Count, scan.TotalBytes, scan.TotalBytes, backupPath)); }
            catch (Exception) { /* The migration and ledger are already committed. */ }
            if (!SafeDeleteTreeNoFollow(backupPath, scan.RootIdentity))
            {
                warnings.Add($"搬家已成功并建立联接，但原位暂存目录未能完全删除，请稍后手动清理：{backupPath}");
            }

            return new(true, false,
                $"已无损搬家 {scan.Files.Count:N0} 个文件（共 {FormatSize(scan.TotalBytes)}），原路径已建立 NTFS 联接。",
                record,
                warnings.ToArray());
        }
        catch (OperationCanceledException)
        {
            bool removed = !targetCreated || targetIdentity is { } identity && SafeDeleteTreeNoFollow(target, identity);
            return new(false, removed, removed ? "已取消搬家，原目录保持完好。" : $"已取消搬家，未完成的目标副本仍在：{target}");
        }
        catch (Exception ex)
        {
            bool rolledBack = false;
            try
            {
                if (junctionCreated && NtfsJunction.TryReadTarget(source, out var currentTarget) &&
                    string.Equals(currentTarget, target, StringComparison.OrdinalIgnoreCase))
                {
                    try { NtfsJunction.DeleteJunction(source); } catch { }
                }
                if (sourceMovedToBackup && backupPath is not null && Directory.Exists(backupPath) && !Directory.Exists(source))
                {
                    Directory.Move(backupPath, source);
                    rolledBack = true;
                }
                if (targetCreated && targetIdentity is { } identity && (!sourceMovedToBackup || rolledBack))
                {
                    rolledBack = SafeDeleteTreeNoFollow(target, identity);
                }
            }
            catch { }

            return new(false, rolledBack,
                (rolledBack ? "搬家失败，已自动完整回滚至原状态：" : "搬家失败：") + ex.Message);
        }
    }

    public Task<FolderMigrationResult> RestoreAsync(
        FolderMigrationRecord record,
        IProgress<FolderMigrationProgress>? progress,
        CancellationToken token) =>
        Task.Run(() => Restore(record, progress, token), token);

    public FolderMigrationResult Restore(
        FolderMigrationRecord record,
        IProgress<FolderMigrationProgress>? progress,
        CancellationToken token)
    {
        var health = CheckHealth(record);
        if (health != FolderMigrationHealth.Healthy)
        {
            return health switch
            {
                FolderMigrationHealth.TargetMissing => new(false, false, $"目标目录已不存在，无法迁回：{record.TargetPath}"),
                FolderMigrationHealth.LinkReplaced => new(false, false, "原路径已不再是目录联接（存在普通文件夹），为防覆盖已停止迁回。"),
                _ => new(false, false, "当前目录联接状态异常，请先修复联接后再执行迁回。")
            };
        }

        var source = FolderMigrationPolicy.Normalize(record.SourcePath);
        var target = FolderMigrationPolicy.Normalize(record.TargetPath);
        if (!FolderMigrationPolicy.CheckSource(source).Allowed || !FolderMigrationPolicy.CheckTarget(source, target).Allowed)
            return new(false, false, "迁移记录中的原路径或目标路径不符合安全规则。");

        if (!IsNtfsDrive(source, out var sourceFree))
            return new(false, false, "原盘当前不可访问或不是 NTFS 文件系统。");

        progress?.Report(new(FolderMigrationStage.Scanning, 0, 0, 0, 0, target));
        TreeScan scan;
        try
        {
            CopyFileSystem.CheckPath(Path.GetDirectoryName(source)!);
            CopyFileSystem.CheckPath(target);
            scan = ScanTree(target, token);
        }
        catch (OperationCanceledException)
        {
            return new(false, false, "已取消迁回，当前联接与数据保持不变。");
        }
        catch (Exception ex)
        {
            return new(false, false, "扫描目标目录失败：" + ex.Message);
        }

        if (scan.HasUnsupportedReparsePoints)
            return new(false, false, "目标目录新增了无法重建的链接，已停止迁回。", Warnings: scan.Warnings.ToArray());

        if (sourceFree <= scan.TotalBytes)
            return new(false, false, $"原盘剩余空间不足（需要 {FormatSize(scan.TotalBytes)}，当前仅剩 {FormatSize(sourceFree)}）。");

        progress?.Report(new(FolderMigrationStage.CheckingLocks, 0, scan.Files.Count, 0, scan.TotalBytes, target));
        try
        {
            var locks = WindowsFileLocks.Find([target], token, quick: true);
            if (locks.Locks.Length > 0)
            {
                var names = string.Join("、", locks.Locks.Take(3).Select(l => l.Name));
                return new(false, false, $"目录正被 {names} 等 {locks.Locks.Length} 个进程占用，请先关闭相关程序后再迁回原盘。");
            }
        }
        catch (OperationCanceledException)
        {
            return new(false, false, "已取消迁回。");
        }
        catch { }

        var tempRestore = MakeTempSibling(source, "fk-restoring");
        var oldTarget = MakeTempSibling(target, "fk-restored");
        bool junctionRemoved = false;
        bool movedTarget = false, movedRestore = false;
        SpaceIdentity? restoreIdentity = null;

        try
        {
            using var pinnedSource = FileCleanupEngine.PinAncestors(source);
            using var pinnedTarget = FileCleanupEngine.PinAncestors(target);
            NamingFileSystem.CreateDirectory(tempRestore);
            restoreIdentity = SpaceFileMetadata.Read(tempRestore).Stamp.Identity;
            CopyAndVerifyTree(target, tempRestore, scan, FolderMigrationStage.Restoring, progress, token, junctionOutputRoot: source);

            progress?.Report(new(FolderMigrationStage.Switching, scan.Files.Count, scan.Files.Count, scan.TotalBytes, scan.TotalBytes, source));
            token.ThrowIfCancellationRequested();
            if (CheckHealth(record) != FolderMigrationHealth.Healthy)
                throw new IOException("原目录联接在迁回期间发生变化。");
            Directory.Move(target, oldTarget);
            movedTarget = true;
            VerifySourceTree(oldTarget, scan);
            NtfsJunction.DeleteJunction(source);
            junctionRemoved = true;

            Directory.Move(tempRestore, source);
            movedRestore = true;

            store.Remove(record.Id);
            var warnings = new List<string>();
            if (!SafeDeleteTreeNoFollow(oldTarget, scan.RootIdentity))
                warnings.Add($"已成功迁回原盘，但目标旧目录未能完全删除，可稍后手动清理：{oldTarget}");

            return new(true, false,
                $"已无损迁回原盘（{scan.Files.Count:N0} 个文件，{FormatSize(scan.TotalBytes)}），联接已移除。",
                Warnings: warnings.ToArray());
        }
        catch (OperationCanceledException)
        {
            bool removed = restoreIdentity is null || SafeDeleteTreeNoFollow(tempRestore, restoreIdentity);
            return new(false, removed, removed ? "已取消迁回，当前联接未受影响。" : $"已取消迁回，临时副本仍在：{tempRestore}");
        }
        catch (Exception ex)
        {
            bool rolledBack = false;
            try
            {
                if (movedRestore && SpaceFileMetadata.Read(source).Stamp.Identity == restoreIdentity)
                    Directory.Move(source, tempRestore);
                if (movedTarget) Directory.Move(oldTarget, target);
                if (junctionRemoved && !CopyFileSystem.Exists(source))
                {
                    NtfsJunction.Create(source, target);
                    rolledBack = true;
                }
                if (restoreIdentity is { } identity) SafeDeleteTreeNoFollow(tempRestore, identity);
            }
            catch { }

            return new(false, rolledBack,
                (rolledBack ? "迁回失败，已恢复原目录联接：" : "迁回失败：") + ex.Message);
        }
    }

    private sealed record FileEntry(string RelativePath, string FullPath, long Length, DateTime ModifiedUtc);
    private sealed record JunctionEntry(string RelativePath, string TargetPath);
    private sealed record TreeScan(
        SpaceIdentity RootIdentity,
        List<string> Directories,
        List<FileEntry> Files,
        List<JunctionEntry> NestedJunctions,
        long TotalBytes,
        bool HasUnsupportedReparsePoints,
        List<string> Warnings);

    private static TreeScan ScanTree(string root, CancellationToken token)
    {
        var identity = SpaceFileMetadata.Read(root).Stamp;
        if (!identity.Identity.IsKnown || identity.IsReparsePoint || !identity.IsDirectory)
            throw new IOException("无法核实迁移目录身份，或目录已变为链接。");
        var dirs = new List<string>();
        var files = new List<FileEntry>();
        var nestedJunctions = new List<JunctionEntry>();
        var warnings = new List<string>();
        bool hasUnsupportedReparse = false;
        long totalBytes = 0;

        var stack = new Stack<(string Full, string Relative)>();
        stack.Push((root, ""));

        while (stack.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var (currentFull, currentRel) = stack.Pop();
            if ((File.GetAttributes(currentFull) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("扫描期间目录已变为链接。");
            RejectNamedDataStreams(currentFull);
            var dirInfo = new DirectoryInfo(currentFull);

            foreach (var entry in dirInfo.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                var rel = string.IsNullOrEmpty(currentRel) ? entry.Name : Path.Combine(currentRel, entry.Name);
                var attrs = entry.Attributes;

                if ((attrs & FileAttributes.ReparsePoint) != 0)
                {
                    if ((attrs & FileAttributes.Directory) != 0 && NtfsJunction.TryReadTarget(entry.FullName, out var jTarget) && jTarget is not null)
                    {
                        nestedJunctions.Add(new(rel, jTarget));
                        warnings.Add($"保留内部目录联接：{rel} → {jTarget}");
                    }
                    else
                    {
                        hasUnsupportedReparse = true;
                        warnings.Add($"检测到不支持跨盘重建的链接：{rel}");
                    }
                    continue;
                }

                if ((attrs & FileAttributes.Directory) != 0)
                {
                    dirs.Add(rel);
                    stack.Push((entry.FullName, rel));
                }
                else if (entry is FileInfo fi)
                {
                    RejectNamedDataStreams(fi.FullName);
                    if (SpaceFileMetadata.IsOffline(attrs))
                        warnings.Add($"包含云端占位文件（搬家过程将触发本地下载）：{rel}");
                    files.Add(new(rel, fi.FullName, fi.Length, fi.LastWriteTimeUtc));
                    totalBytes += fi.Length;
                }
            }
        }

        return new(identity.Identity, dirs, files, nestedJunctions, totalBytes, hasUnsupportedReparse, warnings);
    }

    // The copy and checksum cover the unnamed data stream. Refuse entries that also carry named data.
    private static unsafe void RejectNamedDataStreams(string path)
    {
        const int handleEof = 38;
        var extended = path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path : @"\\?\" + path;
        var handle = FindFirstStreamW(extended, 0, out var stream, 0);
        if (handle == -1)
        {
            var error = Marshal.GetLastWin32Error();
            if (error == handleEof) return;
            throw new IOException($"无法核查 NTFS 数据流：{path}", new Win32Exception(error));
        }
        try
        {
            do
            {
                if (!new ReadOnlySpan<char>(stream.Name, 7).SequenceEqual("::$DATA") || stream.Name[7] != '\0')
                    throw new IOException($"含有当前迁移无法校验的 NTFS 备用数据流：{path}");
            } while (FindNextStreamW(handle, out stream));

            var error = Marshal.GetLastWin32Error();
            if (error != handleEof)
                throw new IOException($"无法核查 NTFS 数据流：{path}", new Win32Exception(error));
        }
        finally { FindClose(handle); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct StreamData
    {
        public long Size;
        public fixed char Name[296];
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern nint FindFirstStreamW(string path, int infoLevel, out StreamData data, uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindNextStreamW(nint handle, out StreamData data);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(nint handle);

    private static void VerifySourceTree(string path, TreeScan scan)
    {
        var current = ScanTree(path, CancellationToken.None);
        if (current.RootIdentity != scan.RootIdentity || current.HasUnsupportedReparsePoints ||
            !current.Directories.SequenceEqual(scan.Directories) || !current.NestedJunctions.SequenceEqual(scan.NestedJunctions) ||
            !current.Files.Select(f => (f.RelativePath, f.Length, f.ModifiedUtc)).SequenceEqual(
                scan.Files.Select(f => (f.RelativePath, f.Length, f.ModifiedUtc))))
            throw new IOException("迁移期间源目录内容发生变化，已停止切换。");
    }

    private static void CopyAndVerifyTree(
        string sourceRoot,
        string targetRoot,
        TreeScan scan,
        FolderMigrationStage copyStage,
        IProgress<FolderMigrationProgress>? progress,
        CancellationToken token,
        string? junctionOutputRoot = null)
    {
        foreach (var relDir in scan.Directories)
        {
            token.ThrowIfCancellationRequested();
            var dstDir = Path.Combine(targetRoot, relDir);
            Directory.CreateDirectory(dstDir);
        }

        foreach (var nested in scan.NestedJunctions)
        {
            token.ThrowIfCancellationRequested();
            var dstJunction = Path.Combine(targetRoot, nested.RelativePath);
            var parent = Path.GetDirectoryName(dstJunction);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            // If nested junction pointed inside sourceRoot, rebase it into targetRoot!
            var rebasedTarget = FolderMigrationPolicy.IsSameOrUnder(nested.TargetPath, sourceRoot)
                ? Path.GetFullPath(Path.Combine(junctionOutputRoot ?? targetRoot, Path.GetRelativePath(sourceRoot, nested.TargetPath)))
                : nested.TargetPath;
            NtfsJunction.Create(dstJunction, rebasedTarget);
        }

        var buffer = ArrayPool<byte>.Shared.Rent(256 * 1024);
        long completedBytes = 0;
        int completedFiles = 0;
        long lastReportMs = 0;
        var hashes = new byte[scan.Files.Count][];

        try
        {
            // Phase 1: Copy + compute source SHA-256 on the fly with smooth 100ms intra-file progress updates.
            for (int i = 0; i < scan.Files.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var file = scan.Files[i];
                var dstPath = Path.Combine(targetRoot, file.RelativePath);
                var dstParent = Path.GetDirectoryName(dstPath);
                if (!string.IsNullOrEmpty(dstParent)) Directory.CreateDirectory(dstParent);

                FileAttributes preserved = 0;
                CopyFileSystem.CheckPath(file.FullPath);
                using (var srcStream = new FileStream(file.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan))
                using (var dstStream = new FileStream(dstPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.SequentialScan))
                using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    int read;
                    while ((read = srcStream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        hasher.AppendData(buffer, 0, read);
                        dstStream.Write(buffer, 0, read);
                        completedBytes += read;
                        if (progress is not null)
                        {
                            long now = Environment.TickCount64;
                            if (now - lastReportMs >= 100)
                            {
                                lastReportMs = now;
                                progress.Report(new(copyStage, completedFiles, scan.Files.Count, completedBytes, scan.TotalBytes, file.RelativePath));
                            }
                        }
                    }
                    dstStream.Flush(flushToDisk: false);
                    hashes[i] = hasher.GetHashAndReset();
                    try
                    {
                        File.SetCreationTimeUtc(dstStream.SafeFileHandle, File.GetCreationTimeUtc(srcStream.SafeFileHandle));
                        File.SetLastWriteTimeUtc(dstStream.SafeFileHandle, File.GetLastWriteTimeUtc(srcStream.SafeFileHandle));
                        preserved = File.GetAttributes(srcStream.SafeFileHandle) & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly | FileAttributes.Archive);
                    }
                    catch { }
                }

                if (preserved != 0)
                {
                    try { File.SetAttributes(dstPath, preserved); }
                    catch { }
                }

                completedFiles++;
                if (progress is not null && (completedFiles == scan.Files.Count || Environment.TickCount64 - lastReportMs >= 100))
                {
                    lastReportMs = Environment.TickCount64;
                    progress.Report(new(copyStage, completedFiles, scan.Files.Count, completedBytes, scan.TotalBytes, file.RelativePath));
                }
            }

            // Phase 2: Read back every destination file and verify SHA-256 end-to-end.
            long verifiedBytes = 0;
            lastReportMs = 0;
            for (int i = 0; i < scan.Files.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var file = scan.Files[i];
                var dstPath = Path.Combine(targetRoot, file.RelativePath);

                byte[] actualHash;
                using (var verifyStream = new FileStream(dstPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan))
                using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    int read;
                    while ((read = verifyStream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        hasher.AppendData(buffer, 0, read);
                        verifiedBytes += read;
                        if (progress is not null)
                        {
                            long now = Environment.TickCount64;
                            if (now - lastReportMs >= 100)
                            {
                                lastReportMs = now;
                                progress.Report(new(FolderMigrationStage.Verifying, i, scan.Files.Count, verifiedBytes, scan.TotalBytes, file.RelativePath));
                            }
                        }
                    }
                    actualHash = hasher.GetHashAndReset();
                }

                if (!CryptographicOperations.FixedTimeEquals(hashes[i], actualHash))
                    throw new IOException($"SHA-256 校验不一致：{file.RelativePath}");

                if (progress is not null && (i + 1 == scan.Files.Count || Environment.TickCount64 - lastReportMs >= 100))
                {
                    lastReportMs = Environment.TickCount64;
                    progress.Report(new(FolderMigrationStage.Verifying, i + 1, scan.Files.Count, verifiedBytes, scan.TotalBytes, file.RelativePath));
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static bool IsNtfsDrive(string path, out long freeBytes)
    {
        freeBytes = 0;
        try
        {
            var root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root)) return false;
            var drive = new DriveInfo(root);
            if (!drive.IsReady) return false;
            freeBytes = drive.AvailableFreeSpace;
            return string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string FormatSize(long bytes) => FileAssistant.Core.Settings.FileDisplay.Size(bytes);

    private static string MakeTempSibling(string originalPath, string tag)
    {
        var parent = Path.GetDirectoryName(originalPath) ?? throw new IOException("无法确定父目录。");
        var name = Path.GetFileName(originalPath);
        if (name.Length > 40) name = name[..40];
        return Path.Combine(parent, $".{name}.{tag}-{Guid.NewGuid().ToString("N")[..8]}");
    }

    /// <summary>
    /// Recursively deletes a directory tree without following any nested junctions or symlinks,
    /// clearing ReadOnly attributes so backup cleanup succeeds cleanly.
    /// </summary>
    internal static bool SafeDeleteTreeNoFollow(string rootPath, SpaceIdentity? expectedIdentity = null)
    {
        try
        {
            if (CopyFileSystem.Attributes(rootPath) is not { } attrs) return true;
            CopyFileSystem.CheckPath(rootPath);
            if ((attrs & FileAttributes.Directory) == 0 || expectedIdentity is { } identity &&
                SpaceFileMetadata.Read(rootPath).Stamp.Identity != identity) return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        bool allDeleted = true;
        var postOrder = new Stack<string>();
        var walk = new Stack<string>();
        walk.Push(rootPath);

        while (walk.Count > 0)
        {
            var current = walk.Pop();
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) { allDeleted = false; continue; }
                postOrder.Push(current);
                foreach (var entry in new DirectoryInfo(current).EnumerateFileSystemInfos())
                {
                    try
                    {
                        var attrs = entry.Attributes;
                        if ((attrs & FileAttributes.ReparsePoint) != 0)
                        {
                            if ((attrs & FileAttributes.Directory) != 0 && NtfsJunction.IsJunction(entry.FullName))
                                NtfsJunction.DeleteJunction(entry.FullName);
                            else if ((attrs & FileAttributes.Directory) != 0)
                                Directory.Delete(entry.FullName, recursive: false);
                            else
                                File.Delete(entry.FullName);
                            continue;
                        }

                        if ((attrs & FileAttributes.Directory) != 0)
                        {
                            walk.Push(entry.FullName);
                        }
                        else
                        {
                            if ((attrs & FileAttributes.ReadOnly) != 0)
                                File.SetAttributes(entry.FullName, attrs & ~FileAttributes.ReadOnly);
                            File.Delete(entry.FullName);
                        }
                    }
                    catch { allDeleted = false; }
                }
            }
            catch { allDeleted = false; }
        }

        while (postOrder.Count > 0)
        {
            var dir = postOrder.Pop();
            try
            {
                var attrs = File.GetAttributes(dir);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(dir, attrs & ~FileAttributes.ReadOnly);
                Directory.Delete(dir, recursive: false);
            }
            catch { allDeleted = false; }
        }

        return allDeleted && !Directory.Exists(rootPath);
    }
}
