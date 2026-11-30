using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using FileAssistant.Core.Features.Launcher;
using FileAssistant.Core.Features.Search;

namespace FileAssistant.Infrastructure.Windows;

public static class LauncherShortcuts
{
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
        try
        {
            ((IPersistFile)link).Load(file.FullPath, 0);
            var target = new StringBuilder(32768);
            link.GetPath(target, target.Capacity, 0, 4);
            var arguments = new StringBuilder(32768);
            link.GetArguments(arguments, arguments.Capacity);
            var path = Environment.ExpandEnvironmentVariables(target.ToString());
            return new(file, Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : null, arguments.ToString());
        }
        catch (Exception error) when (error is COMException or IOException or ArgumentException or UnauthorizedAccessException) { return new(file); }
        finally { Marshal.FinalReleaseComObject(link); }
    }
}
