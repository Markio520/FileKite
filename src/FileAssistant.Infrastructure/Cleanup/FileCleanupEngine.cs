using System.Buffers;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using FileAssistant.Core.Features.Cleanup;
using FileAssistant.Infrastructure.FileSystem;
using FileAssistant.Infrastructure.Windows;
using Microsoft.Win32.SafeHandles;

namespace FileAssistant.Infrastructure.Cleanup;

internal sealed class FileCleanupEngine
{
    private const int MaximumNodes = 100_000;
    private const int ShredBufferBytes = 256 * 1024;
    private const uint MoveFileDelayUntilReboot = 0x00000004;

    public CleanupPlan Plan(IEnumerable<string> paths, IProgress<CleanupProgress>? progress, CancellationToken token)
    {
        var roots = new List<CleanupRoot>();
        var issues = new List<CleanupIssue>();
        var candidates = new List<string>();
        var supplied = paths.Distinct(StringComparer.OrdinalIgnoreCase).Take(501).ToArray();
        if (supplied.Length > 500) throw new IOException("一次最多加入 500 个目标。");
        foreach (var path in supplied)
        {
            token.ThrowIfCancellationRequested();
            try { candidates.Add(CleanupPathPolicy.Check(path)); }
            catch (Exception ex) { issues.Add(new(path, ex.Message)); }
        }
        var selected = candidates.Distinct(StringComparer.OrdinalIgnoreCase).Where(path =>
            !candidates.Any(parent => !path.Equals(parent, StringComparison.OrdinalIgnoreCase) && CleanupPathPolicy.Within(path, parent))).ToArray();
        for (var i = 0; i < selected.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            progress?.Report(new("正在检查文件", i, selected.Length, selected[i]));
            try { roots.Add(Inspect(selected[i], token)); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { issues.Add(new(selected[i], Describe(ex))); }
        }
        return new(roots, issues, DateTimeOffset.UtcNow);
    }

    public CleanupResult[] Run(CleanupPlan plan, CleanupMethod method, IProgress<CleanupProgress>? progress, CancellationToken token, bool takeOwnership = false)
    {
        if (!Enum.IsDefined(method) || plan.Roots.Count > 500) throw new IOException("清理方式或目标数量无效。");
        var isShred = method is CleanupMethod.ShredQuick or CleanupMethod.ShredStandard;
        var passes = method == CleanupMethod.ShredStandard ? 3 : 1;
        var stage = method switch
        {
            CleanupMethod.Recycle => "正在移入回收站",
            CleanupMethod.ShredQuick => "正在粉碎（快速 1 遍覆写）",
            CleanupMethod.ShredStandard => "正在粉碎（标准 3 遍覆写）",
            _ => "正在永久删除"
        };
        var doneMessage = method switch
        {
            CleanupMethod.Recycle => "已移入回收站。",
            CleanupMethod.ShredQuick => "已覆写粉碎（1 遍随机覆写 + 文件名混淆）。",
            CleanupMethod.ShredStandard => "已覆写粉碎（3 遍覆写 + 文件名混淆）。",
            _ => "已永久删除。"
        };

        var results = new List<CleanupResult>();
        foreach (var target in plan.Roots)
        {
            var removed = new List<string>();
            if (token.IsCancellationRequested) { results.Add(new(target.Path, CleanupStatus.Cancelled, "未执行。", removed)); continue; }
            progress?.Report(new(stage, results.Count, plan.Roots.Count, target.Path));
            try
            {
                CleanupPathPolicy.Check(target.Path);
                using var pinned = PinAncestors(target.Path);
                Verify(target, token);
                if (method == CleanupMethod.Recycle)
                {
                    ShellRecycleOperation.CheckAvailability(Path.GetPathRoot(target.Path)!);
                    ShellRecycleOperation.Recycle(target.Path, 0, path =>
                    {
                        if (!path.Equals(target.Path, StringComparison.OrdinalIgnoreCase)) throw new IOException("回收目标发生变化。");
                        Verify(target, token);
                    });
                    removed.Add(target.Path);
                }
                else
                {
                    var ordered = target.Nodes
                        .OrderByDescending(node => node.RelativePath.Count(ch => ch == Path.DirectorySeparatorChar))
                        .ThenByDescending(node => node.RelativePath.Length)
                        .ToArray();
                    for (var idx = 0; idx < ordered.Length; idx++)
                    {
                        token.ThrowIfCancellationRequested();
                        var node = ordered[idx];
                        var path = node.RelativePath.Length == 0 ? target.Path : Path.Combine(target.Path, node.RelativePath);
                        string actualDeletePath;
                        if (isShred)
                        {
                            if (ordered.Length > 1)
                                progress?.Report(new(stage, idx, ordered.Length, path));
                            actualDeletePath = ShredNode(path, node, passes, takeOwnership, token);
                        }
                        else
                        {
                            DeleteNode(path, node, takeOwnership);
                            actualDeletePath = path;
                        }
                        if (!IsGone(actualDeletePath)) throw new IOException("Windows 已接受删除请求，项目仍在等待占用释放，请稍后重新检查。");
                        removed.Add(path);
                    }
                }
                results.Add(new(target.Path, CleanupStatus.Succeeded, doneMessage, removed));
            }
            catch (InterruptedShredException ex) { results.Add(new(target.Path, CleanupStatus.Partial, ex.Message, removed)); }
            catch (OperationCanceledException) { results.Add(new(target.Path, removed.Count == 0 ? CleanupStatus.Cancelled : CleanupStatus.Partial, "已停止；已处理部分不会自动撤销。", removed)); }
            catch (Exception ex) { results.Add(new(target.Path, removed.Count == 0 ? CleanupStatus.Failed : CleanupStatus.Partial, Describe(ex), removed)); }
        }
        return results.ToArray();
    }

    public CleanupResult[] ScheduleRebootDelete(IEnumerable<string> paths, IProgress<CleanupProgress>? progress, CancellationToken token)
    {
        var supplied = paths.Distinct(StringComparer.OrdinalIgnoreCase).Take(501).ToArray();
        if (supplied.Length > 500) throw new IOException("一次最多加入 500 个目标。");
        var results = new List<CleanupResult>();
        for (var i = 0; i < supplied.Length; i++)
        {
            var raw = supplied[i];
            if (token.IsCancellationRequested) { results.Add(new(raw, CleanupStatus.Cancelled, "未执行。", [])); continue; }
            progress?.Report(new("正在登记重启时删除", i, supplied.Length, raw));
            try
            {
                var targetPath = CleanupPathPolicy.Check(raw);
                var root = Inspect(targetPath, token);
                var ordered = root.Nodes
                    .OrderByDescending(node => node.RelativePath.Count(ch => ch == Path.DirectorySeparatorChar))
                    .ThenByDescending(node => node.RelativePath.Length);
                var scheduledCount = 0;
                foreach (var node in ordered)
                {
                    token.ThrowIfCancellationRequested();
                    var full = node.RelativePath.Length == 0 ? root.Path : Path.Combine(root.Path, node.RelativePath);
                    if (!MoveFileExW(@"\\?\" + full, null, MoveFileDelayUntilReboot))
                        throw new Win32Exception(Marshal.GetLastPInvokeError());
                    scheduledCount++;
                }
                results.Add(new(root.Path, CleanupStatus.NeedsAttention, $"已登记在下次重启系统时删除（共 {scheduledCount:N0} 项）。", []));
            }
            catch (OperationCanceledException) { results.Add(new(raw, CleanupStatus.Cancelled, "已停止登记。", [])); }
            catch (Exception ex) { results.Add(new(raw, CleanupStatus.Failed, Describe(ex), [])); }
        }
        return results.ToArray();
    }

    internal static CleanupRoot Inspect(string path, CancellationToken token, Action<string, SpaceFileMetadata.Metadata>? observe = null)
    {
        var nodes = new List<CleanupNode>();
        var pending = new Stack<string>();
        pending.Push(path);
        while (pending.TryPop(out var current))
        {
            token.ThrowIfCancellationRequested();
            if (nodes.Count >= MaximumNodes) throw new IOException("目录超过本次核对上限（10 万项），请分批处理。");
            var data = SpaceFileMetadata.Read(current);
            observe?.Invoke(current, data);
            if (!data.Stamp.Identity.IsKnown || data.Cloud || data.Stamp.IsReparsePoint)
                throw new IOException("包含链接、云端占位或无法核实身份的项目，未加入可执行清单。");
            var relative = current.Equals(path, StringComparison.Ordinal) ? "" : Path.GetRelativePath(path, current);
            nodes.Add(new(relative, data.Stamp, data.Length));
            if (!data.Stamp.IsDirectory) continue;
            foreach (var child in Directory.EnumerateFileSystemEntries(current))
            {
                token.ThrowIfCancellationRequested();
                if (nodes.Count + pending.Count >= MaximumNodes) throw new IOException("目录超过本次核对上限（10 万项），请分批处理。");
                pending.Push(child);
            }
        }
        return new(path, nodes);
    }

    private static void Verify(CleanupRoot expected, CancellationToken token)
    {
        if (expected.Nodes.Count == 0 || expected.Nodes.Count > MaximumNodes) throw new IOException("清理清单无效。");
        var actual = Inspect(expected.Path, token);
        var entries = expected.Nodes.ToDictionary(node => node.RelativePath, StringComparer.Ordinal);
        if (actual.Nodes.Count != entries.Count || actual.Nodes.Any(node => !entries.TryGetValue(node.RelativePath, out var previous) || previous != node))
            throw new IOException("文件或目录内容已变化，请重新检查清单。");
    }

    private static string ShredNode(string path, CleanupNode expected, int passes, bool takeOwnership, CancellationToken token)
    {
        using var pinned = PinAncestors(path);
        if (expected.Stamp.IsDirectory)
            return DeleteNode(path, expected, takeOwnership, obfuscate: true);

        if (expected.Stamp.Links != 1)
            throw new IOException("文件存在硬链接，粉碎会覆写其他路径引用的数据，已停止处理。");

        // First clear ReadOnly/Hidden/System attributes safely after verifying identity so GENERIC_WRITE can open the file.
        EnsureWritableAttributes(path, expected, takeOwnership);

        using var handle = OpenForShred(path, takeOwnership);
        var actual = SpaceFileMetadata.Read(handle);
        if (actual.Cloud || actual.Stamp.IsReparsePoint || actual.Stamp.Identity != expected.Stamp.Identity ||
            actual.Stamp.IsDirectory || actual.Length != expected.Length || actual.Stamp.Links != 1 ||
            actual.Stamp.Modified != expected.Stamp.Modified)
            throw new IOException("项目在执行前被替换或修改，未粉碎。");

        OverwriteAndTruncate(handle, actual.Length, passes, token);
        var actualDeletePath = TryObfuscatePath(handle, path, isDirectory: false);
        Win32FileOperations.DeleteByHandle(handle, ignoreReadOnly: true);
        return actualDeletePath;
    }

    private static SafeFileHandle OpenForShred(string path, bool takeOwnership)
    {
        const uint access = 0x40000000 | 0x00010000 | 0x80; // GENERIC_WRITE | DELETE | FILE_READ_ATTRIBUTES
        const uint flags = 0x00200000 | 0x08000000; // FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_SEQUENTIAL_SCAN
        var handle = CreateFileW(@"\\?\" + path, access, 0, 0, 3, flags, 0);
        if (!handle.IsInvalid) return handle;
        var error = Marshal.GetLastPInvokeError();
        handle.Dispose();
        if (error == 5 && takeOwnership && TryGrantFullAccess(path, isDirectory: false))
        {
            handle = CreateFileW(@"\\?\" + path, access, 0, 0, 3, flags, 0);
            if (!handle.IsInvalid) return handle;
            error = Marshal.GetLastPInvokeError();
            handle.Dispose();
        }
        throw new Win32Exception(error);
    }

    private static void EnsureWritableAttributes(string path, CleanupNode expected, bool takeOwnership)
    {
        try
        {
            var attrs = File.GetAttributes(@"\\?\" + path);
            if ((attrs & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System)) == 0) return;
            var meta = SpaceFileMetadata.Read(path);
            if (meta.Stamp.Identity != expected.Stamp.Identity || meta.Stamp.IsReparsePoint) return;
            File.SetAttributes(@"\\?\" + path, FileAttributes.Normal);
        }
        catch (UnauthorizedAccessException) when (takeOwnership)
        {
            if (TryGrantFullAccess(path, expected.Stamp.IsDirectory))
            {
                try { File.SetAttributes(@"\\?\" + path, FileAttributes.Normal); } catch { }
            }
        }
        catch (IOException) { }
    }

    private static void OverwriteAndTruncate(SafeFileHandle handle, long length, int passes, CancellationToken token)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(ShredBufferBytes);
        bool wrote = false;
        try
        {
            token.ThrowIfCancellationRequested();
            if (length > 0)
            {
                for (var pass = 0; pass < passes; pass++)
                {
                    token.ThrowIfCancellationRequested();
                    if (!SetFilePointerEx(handle, 0, out _, 0)) throw new Win32Exception(Marshal.GetLastPInvokeError());
                    var zeroPass = passes >= 3 && pass == 1;
                    if (zeroPass) Array.Clear(buffer, 0, ShredBufferBytes);

                    long remaining = length;
                    while (remaining > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        int chunk = (int)Math.Min(remaining, ShredBufferBytes);
                        if (!zeroPass) RandomNumberGenerator.Fill(buffer.AsSpan(0, chunk));
                        WriteAll(handle, buffer, chunk);
                        wrote = true;
                        remaining -= chunk;
                    }
                    if (!FlushFileBuffers(handle)) throw new Win32Exception(Marshal.GetLastPInvokeError());
                }
            }
            if (!SetFilePointerEx(handle, 0, out _, 0)) throw new Win32Exception(Marshal.GetLastPInvokeError());
            if (!SetEndOfFile(handle) || !FlushFileBuffers(handle)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        catch (OperationCanceledException error) when (wrote) { throw new InterruptedShredException(error); }
        finally
        {
            Array.Clear(buffer, 0, ShredBufferBytes);
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private sealed class InterruptedShredException(OperationCanceledException inner)
        : OperationCanceledException("已停止；当前文件已部分覆写，原内容无法撤销。", inner);

    private static void WriteAll(SafeFileHandle handle, byte[] buffer, int count)
    {
        int offset = 0;
        while (offset < count)
        {
            if (!WriteFile(handle, ref buffer[offset], (uint)(count - offset), out uint written, 0) || written == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            offset += (int)written;
        }
    }

    private static string TryObfuscatePath(SafeFileHandle handle, string path, bool isDirectory)
    {
        var parent = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(parent)) return path;
        var candidate = Path.Combine(parent, "fk_" + Guid.NewGuid().ToString("N")[..14] + (isDirectory ? "" : ".tmp"));
        try
        {
            Win32FileOperations.RenameByHandle(handle, candidate);
            return candidate;
        }
        catch (IOException) { return path; }
    }

    private static string DeleteNode(string path, CleanupNode expected, bool takeOwnership = false, bool obfuscate = false)
    {
        using var pinned = PinAncestors(path);
        var handle = CreateFileW(@"\\?\" + path, 0x10000 | 0x80, 1, 0, 3, 0x02000000 | 0x00200000 | 0x00100000, 0);
        if (handle.IsInvalid)
        {
            var err = Marshal.GetLastPInvokeError();
            handle.Dispose();
            if (err == 5 && takeOwnership && TryGrantFullAccess(path, expected.Stamp.IsDirectory))
            {
                handle = CreateFileW(@"\\?\" + path, 0x10000 | 0x80, 1, 0, 3, 0x02000000 | 0x00200000 | 0x00100000, 0);
                if (handle.IsInvalid)
                {
                    err = Marshal.GetLastPInvokeError();
                    handle.Dispose();
                    throw new Win32Exception(err);
                }
            }
            else throw new Win32Exception(err);
        }
        using (handle)
        {
            var actual = SpaceFileMetadata.Read(handle);
            if (actual.Cloud || actual.Stamp.IsReparsePoint || actual.Stamp.Identity != expected.Stamp.Identity ||
                actual.Stamp.IsDirectory != expected.Stamp.IsDirectory ||
                (!actual.Stamp.IsDirectory && (actual.Stamp != expected.Stamp || actual.Length != expected.Length)))
                throw new IOException("项目在执行前被替换或修改，未删除。");
            // Delete by the verified handle; do not reopen the path after checking its identity.
            var actualPath = obfuscate ? TryObfuscatePath(handle, path, expected.Stamp.IsDirectory) : path;
            Win32FileOperations.DeleteByHandle(handle, ignoreReadOnly: true);
            return actualPath;
        }
    }

    private static bool TryGrantFullAccess(string path, bool isDirectory)
    {
        try
        {
            EnablePrivilege("SeTakeOwnershipPrivilege");
            EnablePrivilege("SeRestorePrivilege");
            var current = WindowsIdentity.GetCurrent().User;
            if (current is null) return false;
            var extended = @"\\?\" + path;
            if (isDirectory)
            {
                var info = new DirectoryInfo(extended);
                var security = info.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
                security.SetOwner(current);
                info.SetAccessControl(security);
                security = info.GetAccessControl(AccessControlSections.Access);
                security.AddAccessRule(new FileSystemAccessRule(current, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                info.SetAccessControl(security);
            }
            else
            {
                var info = new FileInfo(extended);
                var security = info.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
                security.SetOwner(current);
                info.SetAccessControl(security);
                security = info.GetAccessControl(AccessControlSections.Access);
                security.AddAccessRule(new FileSystemAccessRule(current, FileSystemRights.FullControl, AccessControlType.Allow));
                info.SetAccessControl(security);
            }
            return true;
        }
        catch { return false; }
    }

    private static void EnablePrivilege(string name)
    {
        if (!OpenProcessToken(GetCurrentProcess(), 0x20 | 0x08, out var token)) return;
        try
        {
            if (!LookupPrivilegeValueW(null, name, out var luid)) return;
            var tp = new TokenPrivileges { PrivilegeCount = 1, Luid = luid, Attributes = 0x00000002 };
            AdjustTokenPrivileges(token, false, ref tp, 0, 0, 0);
        }
        finally { CloseHandle(token); }
    }

    internal static IDisposable PinAncestors(string path)
    {
        var pins = new HandleSet();
        try
        {
            var parents = new Stack<string>();
            for (var current = Path.GetDirectoryName(path); current is not null; current = Path.GetDirectoryName(current)) parents.Push(current);
            foreach (var parent in parents)
            {
                var handle = CreateFileW(@"\\?\" + parent, 0x80, 3, 0, 3, 0x02000000 | 0x00200000, 0);
                if (handle.IsInvalid) { var error = new Win32Exception(Marshal.GetLastPInvokeError()); handle.Dispose(); throw error; }
                pins.Handles.Add(handle);
                var data = SpaceFileMetadata.Read(handle);
                if (data.Stamp.IsReparsePoint || data.Cloud) throw new IOException("上级目录已变为链接，未执行清理。");
            }
            return pins;
        }
        catch { pins.Dispose(); throw; }
    }

    internal static bool IsGone(string path)
    {
        try { _ = File.GetAttributes(path); return false; }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
    }

    internal static string Describe(Exception error)
    {
        var code = error switch
        {
            UnauthorizedAccessException => 5,
            Win32Exception windows => windows.NativeErrorCode,
            IOException io when (uint)io.HResult >> 16 == 0x8007 => io.HResult & 0xffff,
            _ => 0
        };
        return code switch
        {
            5 => "权限不足。请核对访问权限，必要时以管理员权限重新检查。",
            32 or 33 => "文件被程序占用。请先保存工作并关闭占用程序，再重新检查。",
            2 or 3 => "文件或目录已移动或不存在，请重新检查路径。",
            _ => error.Message
        };
    }

    private sealed class HandleSet : IDisposable
    {
        public List<SafeFileHandle> Handles { get; } = [];
        public void Dispose() { foreach (var handle in Handles) handle.Dispose(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid { public uint LowPart; public int HighPart; }
    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges { public uint PrivilegeCount; public Luid Luid; public uint Attributes; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref uint info, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteFile(SafeFileHandle file, ref byte buffer, uint bytesToWrite, out uint bytesWritten, nint overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlushFileBuffers(SafeFileHandle file);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFilePointerEx(SafeFileHandle file, long distance, out long newPointer, uint moveMethod);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetEndOfFile(SafeFileHandle file);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileExW(string existingName, string? newName, uint flags);
    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(nint process, uint access, out nint token);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValueW(string? system, string name, out Luid luid);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(nint token, [MarshalAs(UnmanagedType.Bool)] bool disableAll, ref TokenPrivileges state, uint length, nint previous, nint returnLength);
}
