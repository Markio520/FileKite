using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace FileAssistant.Infrastructure.Updates;

public static class UpdaterLauncher
{
    internal const string FileName = "FileAssistant.Updater.exe";
    private const int NoPackageIdentity = 15700;

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int GetCurrentPackageFullName(ref uint length, nint buffer);

    public static bool IsSupported(string appDirectory)
    {
        uint length = 0;
        if (GetCurrentPackageFullName(ref length, 0) != NoPackageIdentity) return false;
        string app = PortableUpdate.Executable(appDirectory);
        string runtime = Path.GetDirectoryName(app)!;
        return File.Exists(app) && File.Exists(Path.Combine(runtime, FileName)) &&
            File.Exists(Path.Combine(runtime, "FileAssistant.App.deps.json"));
    }

    public static void Start(string appDirectory, string packagePath, string sha256, string profileDirectory,
        string language, IReadOnlyList<string> restartArguments)
    {
        if (!IsSupported(appDirectory)) throw new InvalidOperationException("The portable updater is unavailable.");
        var runtime = Path.GetDirectoryName(PortableUpdate.Executable(appDirectory))!;
        var temporary = Path.Combine(Path.GetTempPath(), "FileKite-Updater-" + Guid.NewGuid().ToString("N") + ".exe");
        File.Copy(Path.Combine(runtime, FileName), temporary);
        try
        {
            using var process = Process.GetCurrentProcess();
            var start = new ProcessStartInfo(temporary) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() };
            foreach (var argument in new[] { "--apply", process.Id.ToString(CultureInfo.InvariantCulture),
                process.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture), Path.GetFullPath(appDirectory),
                Path.GetFullPath(packagePath), sha256, Path.GetFullPath(profileDirectory), language, "--restart" }.Concat(restartArguments))
                start.ArgumentList.Add(argument);
            using var worker = Process.Start(start) ?? throw new IOException("The updater could not start.");
        }
        catch { File.Delete(temporary); throw; }
    }
}
