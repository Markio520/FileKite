param([Parameter(Mandatory)][string]$RuntimeDirectory, [Parameter(Mandatory)][string]$EvidenceDirectory, [switch]$MeasureMemory)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$evidence = [IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($EvidenceDirectory)).FullName
$fixture = Join-Path $evidence 'WindowlessFixture.exe'
if (!(Test-Path -LiteralPath $fixture)) {
    $source = Join-Path $evidence 'WindowlessFixture.cs'
    $definition = @'
using System;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;
public static class WindowlessFixture {
    [DllImport("kernel32.dll")] static extern int GetCurrentThreadId();
    [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(int thread);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern bool GetUserObjectInformation(IntPtr h, int i, StringBuilder s, int len, out int needed);
    public static int Main() {
        string root = Environment.GetEnvironmentVariable("FILEASSISTANT_PROFILE_DIRECTORY");
        var desk = new StringBuilder(256); int needed;
        if (!GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, desk, 512, out needed) ||
            !desk.ToString().StartsWith("FileAssistant-Test-") || String.IsNullOrEmpty(root) ||
            !AppDomain.CurrentDomain.BaseDirectory.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return 2;
        File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "started.txt"), desk.ToString());
        return 0;
    }
}
'@
    [IO.File]::WriteAllText($source, $definition)
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    & $compiler /nologo /target:winexe "/out:$fixture" $source
    if ($LASTEXITCODE) { throw 'Could not build the windowless acceptance fixture.' }
}
$prior = $env:FILEKITE_WAVE_FIXTURE
try {
    $env:FILEKITE_WAVE_FIXTURE = $fixture
    $profile = Join-Path $evidence ('profile-' + [Guid]::NewGuid().ToString('N'))
    $mode = if ($MeasureMemory) { '--wave-memory' } else { '--wave-one' }
    & (Join-Path $repo 'scripts/test-private-desktop.ps1') -Program (Join-Path $RuntimeDirectory 'FileAssistant.Settings.UiProbe.exe') -ProfileDirectory $profile -AppArguments @('--output',$evidence,'--profile',$profile,$mode) -TimeoutSeconds 145
} finally { $env:FILEKITE_WAVE_FIXTURE = $prior }
