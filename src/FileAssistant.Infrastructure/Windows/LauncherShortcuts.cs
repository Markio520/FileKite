using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using FileAssistant.Core.Features.Launcher;
using FileAssistant.Core.Features.Search;

namespace FileAssistant.Infrastructure.Windows;

public static class LauncherShortcuts
{
    private static StringBuilder? spareBuffer;

    public static LauncherItem[] Discover(CancellationToken token)
    {
        var items = new List<LauncherItem>();
        foreach (var special in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms,
            Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory })
        {
            var directory = Environment.GetFolderPath(special);
            if (!Directory.Exists(directory)) continue;
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
            try
            {
                foreach (var path in Directory.EnumerateFiles(directory, "*.lnk", options))
                {
                    token.ThrowIfCancellationRequested();
                    items.Add(Read(new(path, false, null, null)));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return items.ToArray();
    }

    public static LauncherItem Read(SearchFile file)
    {
        if (file.IsFolder || !file.FullPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return new(file);
        var link = (ShortcutIcons.IShellLinkW)new ShortcutIcons.ShellLink();
        // Shell can return a full Windows command line. Share one scratch buffer between
        // sequential reads without sharing a mutable buffer between simultaneous callers.
        var buffer = Interlocked.Exchange(ref spareBuffer, null) ?? new StringBuilder(32768);
        try
        {
            ((IPersistFile)link).Load(file.FullPath, 0);
            link.GetPath(buffer, buffer.Capacity, 0, 4);
            var path = Environment.ExpandEnvironmentVariables(buffer.ToString());
            buffer.Clear();
            link.GetArguments(buffer, buffer.Capacity);
            return new(file, Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : null, buffer.ToString());
        }
        catch (Exception error) when (error is COMException or IOException or ArgumentException or UnauthorizedAccessException) { return new(file); }
        finally
        {
            buffer.Clear();
            Interlocked.CompareExchange(ref spareBuffer, buffer, null);
            Marshal.FinalReleaseComObject(link);
        }
    }
}
