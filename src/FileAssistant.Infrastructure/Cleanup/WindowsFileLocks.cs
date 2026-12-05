using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FileAssistant.Core.Features.Cleanup;
using FileAssistant.Infrastructure.FileSystem;

namespace FileAssistant.Infrastructure.Cleanup;

internal static class WindowsFileLocks
{
    public static CleanupResponse Find(IEnumerable<string> targets, CancellationToken token, bool quick = false) =>
        Find(targets, token, [], quick);

    internal static CleanupResponse Inspect(IEnumerable<string> targets, CancellationToken token) =>
        Find(targets, token, [], quick: true, inspectOnly: true);

    private static CleanupResponse Find(IEnumerable<string> targets, CancellationToken token, CleanupLock[] expected, bool quick, bool inspectOnly = false)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        var directoryOwners = new Dictionary<(int, long), ProcessInfo>();
        var selected = targets.Distinct(StringComparer.OrdinalIgnoreCase).Take(501).ToArray();
        if (selected.Length > 500) throw new IOException("一次最多检查 500 个目标。");
        bool sharingRestricted = false, accessDenied = false;
        int visited = 0;
        var directories = new Stack<string>();

        void Add(string path, FileAttributes attributes)
        {
            token.ThrowIfCancellationRequested();
            visited++;
            if ((attributes & FileAttributes.ReparsePoint) != 0 || SpaceFileMetadata.IsOffline(attributes))
                warnings.Add("已跳过链接或云端项目：" + path);
            else if ((attributes & FileAttributes.Directory) != 0) directories.Push(path);
            else files.Add(path);
        }

        void NoteFailure(string path, Exception error)
        {
            accessDenied |= error is UnauthorizedAccessException or Win32Exception { NativeErrorCode: 5 };
            warnings.Add(path + "：" + error.Message);
        }

        void CheckSharing(string path, bool directory)
        {
            using var handle = CreateFileW(path, 0x10000, 7, 0, 3, 0x02300000, 0);
            if (!handle.IsInvalid) return;
            var error = Marshal.GetLastWin32Error();
            if (error is not (5 or 32 or 33)) return;
            sharingRestricted = true;
            if (!directory || error == 5) return;
            foreach (var owner in DirectoryUsers(path))
                directoryOwners.TryAdd((owner.Process.Id, owner.Process.StartTime), owner);
        }

        foreach (var path in selected)
        {
            try
            {
                var root = inspectOnly ? CleanupPathPolicy.Normalize(path) : CleanupPathPolicy.Check(path);
                if (inspectOnly) CleanupPathPolicy.CheckAncestors(root);
                var attributes = File.GetAttributes(root);
                Add(root, attributes);
                if ((attributes & FileAttributes.Directory) == 0) CheckSharing(root, false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { NoteFailure(path, ex); }
        }

        int maxFiles = inspectOnly ? 256 : 10_000;
        int maxVisited = inspectOnly ? 4_000 : 100_000;
        while (files.Count < maxFiles && visited < maxVisited && directories.TryPop(out var directory))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                // Recheck before descent. Directory entries already contain the attributes needed
                // for leaves; file identity, timestamps and allocated size are irrelevant here.
                var attributes = File.GetAttributes(directory);
                if ((attributes & FileAttributes.ReparsePoint) != 0 || SpaceFileMetadata.IsOffline(attributes))
                {
                    warnings.Add("已跳过链接或云端项目：" + directory);
                    continue;
                }
                CheckSharing(directory, true);
                foreach (var child in new DirectoryInfo(directory).EnumerateFileSystemInfos())
                {
                    Add(child.FullName, child.Attributes);
                    if (files.Count >= maxFiles || visited >= maxVisited) break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { NoteFailure(directory, ex); }
        }
        bool hitLimit = files.Count >= maxFiles || visited >= maxVisited;
        if (hitLimit)
            warnings.Add(inspectOnly ? "目录较大，已采样检查部分文件的占用情况。" : "占用检查达到范围上限，请缩小范围后检查其余项目。");

        var paths = files.ToArray();
        CleanupLock[] owners = [];
        bool coveredAll = false;
        if ((quick || expected.Length > 0) && paths.Length > (inspectOnly ? 48 : 128))
        {
            // Prioritize likely owners. A successful exclusive open cannot rule out
            // every mapping, so a negative result must cover the remaining files too.
            var candidates = paths.Where(path =>
            {
                token.ThrowIfCancellationRequested();
                var extension = Path.GetExtension(path);
                if (extension.Equals(".dll", StringComparison.OrdinalIgnoreCase) || extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)) return true;
                using var probe = CreateFileW(path, 1, 0, 0, 3, 0x02300000, 0);
                return probe.IsInvalid;
            }).Take(inspectOnly ? 48 : paths.Length).ToArray();
            owners = QueryOwners(candidates, directoryOwners.Values, token);
            coveredAll = !hitLimit && candidates.Length == paths.Length;
            if (inspectOnly || (owners.Length > 0 && (quick || expected.All(item => owners.Any(owner => owner.ProcessId == item.ProcessId && owner.StartTime == item.StartTime && owner.CanClose)))))
                return new() { Locks = owners, Warnings = warnings.ToArray(), LockQueryPartial = !coveredAll };
        }
        if (!coveredAll) owners = QueryOwners(paths, directoryOwners.Values, token);
        if (owners.Length == 0 && sharingRestricted)
            warnings.Add("Windows 仍限制所选项目的访问或共享，当前权限未能识别占用程序。");
        return new() { Locks = owners, Warnings = warnings.ToArray(), LockQueryMayNeedElevation = sharingRestricted || accessDenied };
    }

    private static CleanupLock[] QueryOwners(string[] paths, IEnumerable<ProcessInfo> directoryOwners, CancellationToken token)
    {
        // Bound both the number of simultaneous RM sessions and the time between cancellation points.
        var batchSize = paths.Length < 64 ? Math.Max(1, paths.Length) : Math.Clamp((paths.Length + 3) / 4, 16, 256);
        var batches = paths.Chunk(batchSize).ToArray();
        var reports = new ProcessInfo[batches.Length][];
        Parallel.For(0, batches.Length, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = token },
            i => reports[i] = QueryBatch(batches[i], token));

        using var caller = Process.GetCurrentProcess();
        int session = caller.SessionId;
        return reports.SelectMany(report => report).Concat(directoryOwners).GroupBy(item => (item.Process.Id, item.Process.StartTime)).Select(group =>
        {
            var item = group.First();
            string executable = "";
            bool sameSession = false;
            try
            {
                using var process = Process.GetProcessById(item.Process.Id);
                executable = process.MainModule?.FileName ?? "";
                sameSession = session != 0 && process.SessionId == session && process.StartTime.ToUniversalTime().ToFileTimeUtc() == item.Process.StartTime;
            }
            catch (Exception error) { System.Diagnostics.Debug.WriteLine($"[FileLocks.InspectProcess] pid={item.Process.Id}: {error.Message}"); }
            var canClose = sameSession && item.Process.Id > 4 && item.Process.Id != Environment.ProcessId &&
                group.All(record => record.Type != 1000 && string.IsNullOrEmpty(record.ServiceName)) && executable.Length > 0 &&
                !CleanupPathPolicy.Within(executable, Environment.GetFolderPath(Environment.SpecialFolder.Windows)) &&
                !CleanupPathPolicy.Within(executable, FileAssistant.Core.BundledLayout.AppDirectory) && IsOrdinaryProcess(item.Process.Id);
            var displayName = string.IsNullOrWhiteSpace(item.Name) ? Path.GetFileName(executable) : item.Name.Trim();
            if (string.IsNullOrEmpty(displayName)) displayName = item.Process.Id.ToString();
            return new CleanupLock(item.Process.Id, item.Process.StartTime, displayName, executable, canClose);
        }).ToArray();
    }

    // Restart Manager accepts files, not directory resources. Ask the filesystem for the
    // users of a share-blocked directory. Unsupported filesystems keep the restricted result.
    private static IEnumerable<ProcessInfo> DirectoryUsers(string path)
    {
        using var handle = CreateFileW(path, 0x80, 7, 0, 3, 0x02300000, 0);
        if (handle.IsInvalid) yield break;
        var buffer = new byte[32 * IntPtr.Size];
        while (true)
        {
            var status = NtQueryInformationFile(handle, out var io, buffer, (uint)buffer.Length, 47);
            if (status == 0)
            {
                var length = io.Information.ToUInt64();
                if (length < 4 || length > (ulong)buffer.Length) yield break;
                var count = BitConverter.ToUInt32(buffer);
                if (count > 0 && (1UL + count) * (uint)IntPtr.Size > length) yield break;
                for (var i = 0; i < count; i++)
                {
                    int pid = BitConverter.ToInt32(buffer, (i + 1) * IntPtr.Size);
                    if (pid == Environment.ProcessId || pid <= 0) continue;
                    ProcessInfo owner;
                    try
                    {
                        using var process = Process.GetProcessById(pid);
                        owner = new() { Process = new() { Id = pid, StartTime = process.StartTime.ToUniversalTime().ToFileTimeUtc() }, Name = process.ProcessName };
                    }
                    catch (Exception e) when (e is Win32Exception or InvalidOperationException or ArgumentException) { continue; }
                    yield return owner;
                }
                yield break;
            }
            if (status is not (0x80000005 or 0xC0000004 or 0xC0000023) || buffer.Length >= 128 * 1024) yield break;
            buffer = new byte[buffer.Length * 2];
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct IoStatus { public nint Status; public nuint Information; }
    [DllImport("ntdll.dll")]
    private static extern uint NtQueryInformationFile(Microsoft.Win32.SafeHandles.SafeFileHandle file, out IoStatus io, [Out] byte[] buffer, uint size, int informationClass);

    private static ProcessInfo[] QueryBatch(string[] files, CancellationToken token)
    {
        var error = RmStartSession(out var session, 0, new StringBuilder(33));
        if (error != 0) throw new Win32Exception(error);
        try
        {
            error = RmRegisterResources(session, (uint)files.Length, files, 0, 0, 0, 0);
            if (error != 0) throw new Win32Exception(error);
            uint count = 16, reasons = 0;
            for (var attempt = 0; attempt < 5; attempt++)
            {
                token.ThrowIfCancellationRequested();
                var info = new ProcessInfo[count];
                error = RmGetList(session, out var needed, ref count, info, ref reasons);
                if (error == 0) return info[..(int)count];
                if (error != 234) break;
                if (needed > 10_000) throw new IOException("占用进程列表超出限制。");
                count = needed;
            }
            throw new Win32Exception(error);
        }
        finally { RmEndSession(session); }
    }

    public static CleanupResponse Close(string[] paths, CleanupLock[] selected, bool terminate, CancellationToken token)
    {
        if (selected.Length > 100) throw new IOException("一次最多关闭 100 个程序。");
        var current = Find(paths, token, selected, false);
        var results = new List<CleanupResult>();
        var pending = new List<(Process Process, string Name)>();
        try
        {
            foreach (var item in selected.DistinctBy(item => (item.ProcessId, item.StartTime)))
            {
                token.ThrowIfCancellationRequested();
                Process? process = null;
                try
                {
                    if (!current.Locks.Any(found => found.ProcessId == item.ProcessId && found.StartTime == item.StartTime && found.CanClose))
                        throw new IOException("该程序已不再占用所选文件，或不支持在这里关闭。");
                    // Keep the process object alive across identity verification and the close request.
                    using var identity = OpenProcess(0x1000, false, item.ProcessId);
                    if (identity.IsInvalid) throw new IOException("进程已退出或当前权限不足。");
                    process = Process.GetProcessById(item.ProcessId);
                    if (process.StartTime.ToUniversalTime().ToFileTimeUtc() != item.StartTime) throw new IOException("进程身份已变化，未关闭。");
                    if (terminate) process.Kill();
                    else if (!process.CloseMainWindow()) throw new IOException("没有可关闭的窗口。可先从托盘退出，或确认保存后结束进程。");
                    pending.Add((process, item.Name));
                    process = null;
                }
                catch (Exception ex) { results.Add(new(item.Name, CleanupStatus.Failed, ex.Message, [])); }
                finally { process?.Dispose(); }
            }

            // Deliver all requests first. A group of background apps gets one shared grace period.
            var timer = Stopwatch.StartNew();
            while (pending.Any(p => !p.Process.HasExited) && timer.ElapsedMilliseconds < 1000 && !token.IsCancellationRequested)
                token.WaitHandle.WaitOne(40);
            foreach (var (process, name) in pending)
            {
                var exited = process.HasExited;
                results.Add(new(name, exited ? CleanupStatus.Succeeded : CleanupStatus.NeedsAttention,
                    exited ? "程序已退出。" : "程序仍在运行，请处理保存提示或从托盘退出。", []));
            }
        }
        finally { foreach (var item in pending) item.Process.Dispose(); }
        return new() { Results = results.ToArray(), Warnings = current.Warnings, Cancelled = token.IsCancellationRequested };
    }

    private static bool IsOrdinaryProcess(int pid)
    {
        const uint limitedQuery = 0x1000, noProtection = 0xfffffffe;
        const int protectionLevelInfo = 7;
        using var handle = OpenProcess(limitedQuery, false, pid);
        return !handle.IsInvalid && IsProcessCritical(handle, out bool critical) && !critical &&
            GetProcessInformation(handle, protectionLevelInfo, out uint level, sizeof(uint)) && level == noProtection;
    }

    [DllImport("kernel32.dll")] private static extern Microsoft.Win32.SafeHandles.SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool IsProcessCritical(Microsoft.Win32.SafeHandles.SafeProcessHandle process, out bool critical);
    [DllImport("kernel32.dll")] private static extern bool GetProcessInformation(Microsoft.Win32.SafeHandles.SafeProcessHandle process, int kind, out uint value, int bytes);

    // Win32 FILETIME is two DWORDs (4-byte alignment), not an aligned 64-bit field.
    [StructLayout(LayoutKind.Sequential, Pack = 4)] private struct UniqueProcess { public int Id; public long StartTime; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)] private struct ProcessInfo
    {
        public UniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string ServiceName;
        public int Type; public uint Status, Session; [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
    }
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] private static extern int RmStartSession(out uint session, int flags, StringBuilder key);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] private static extern int RmRegisterResources(uint session, uint files, string[] paths, uint apps, nint processes, uint services, nint names);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] private static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] ProcessInfo[]? info, ref uint reasons);
    [DllImport("rstrtmgr.dll")] private static extern int RmEndSession(uint session);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);
}
