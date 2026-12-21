param([switch]$VerifyOnly, [switch]$Previous)
$ErrorActionPreference = 'Stop'
$taskRepo = Split-Path -Parent $PSScriptRoot
$taskBin = Join-Path $taskRepo 'src\FileAssistant.App\bin'
$requiredFiles = @(
    'FileAssistant.App.dll', 'FileAssistant.Core.dll', 'FileAssistant.Infrastructure.dll',
    'FileAssistant.App.pri', 'FileAssistant.App.deps.json', 'FileAssistant.App.runtimeconfig.json'
)

function Test-DeployedBuild($buildDirectory, $runtimeDirectory) {
    if (-not [IO.File]::Exists((Join-Path $runtimeDirectory 'FileAssistant.App.exe'))) { return $false }
    try {
        $appDirectory = Split-Path -LiteralPath $runtimeDirectory
        foreach ($component in (Get-ChildItem -LiteralPath $buildDirectory -File -Recurse)) {
            if ($component.Extension -eq '.pdb' -or $component.Name -eq '.gitkeep') { continue }
            $relative = $component.FullName.Substring($buildDirectory.Length + 1)
            # package-release.ps1 puts engines and licenses alongside Runtime.
            $base = if ($relative -match '^(Engines|Licenses)\\') { $appDirectory } else { $runtimeDirectory }
            $deployed = [IO.FileInfo]::new((Join-Path $base $relative))
            if (-not $deployed.Exists -or $deployed.Length -ne $component.Length) { return $false }
            # Apphost and version numbers can match even when the application or its XAML changed.
            if ($component.Name -match '^(FileAssistant|FileKite)\.' -or $component.Extension -eq '.xbf' -or
                $relative -like 'Assets\*' -or $component.Name -eq 'manifest.json') {
                if ((Get-FileHash -LiteralPath $component.FullName).Hash -ne (Get-FileHash -LiteralPath $deployed.FullName).Hash) { return $false }
            }
        }
        return $true
    } catch [System.IO.IOException] { return $false }
    catch [System.UnauthorizedAccessException] { return $false }
}

$builds = if ([IO.Directory]::Exists($taskBin)) {
    :build foreach ($exe in (Get-ChildItem -LiteralPath $taskBin -Filter 'FileAssistant.App.exe' -Recurse -File)) {
        $relativePath = $exe.FullName.Substring($taskBin.Length + 1)
        # Parallel test builds must never take over the everyday launch shortcut.
        $fkops19 = $relativePath -match '^candidates\\fkops19\\x64\\Release\\[^\\]+\\win-x64\\FileAssistant\.App\.exe$'
        $current = $relativePath -match '^fk45-(main|queue)\\x64\\Release\\[^\\]+\\win-x64\\FileAssistant\.App\.exe$'
        if ($relativePath -match '^(tri-(life|shelf|tests|mcp)|portable-release-[^\\]+)\\' -or
            ($relativePath -like 'fk45-*' -and !$current)) { continue }
        if ($exe.Length -eq 0 -or (!$fkops19 -and $relativePath -match '(^|\\)(candidates|packaged|AppX|AppPackages)(\\|$)') -or
            [IO.File]::Exists((Join-Path $exe.DirectoryName 'AppxManifest.xml'))) { continue }

        # Incremental builds can keep the old EXE while updating assemblies or XAML resources.
        $updatedUtc = $exe.LastWriteTimeUtc
        foreach ($name in $requiredFiles) {
            $file = [IO.FileInfo]::new((Join-Path $exe.DirectoryName $name))
            if (-not $file.Exists -or $file.Length -eq 0) { continue build }
            if ($file.LastWriteTimeUtc -gt $updatedUtc) { $updatedUtc = $file.LastWriteTimeUtc }
        }
        $deps = Join-Path $exe.DirectoryName 'FileAssistant.App.deps.json'
        if (Select-String -LiteralPath $deps -SimpleMatch '"FileAssistant.Indexing.Windows/' -Quiet) {
            if (Test-Path -LiteralPath (Join-Path $exe.DirectoryName 'SearchEngine/Everything.exe')) { continue }
            foreach ($name in @('FileAssistant.Indexing.Windows.dll','FileAssistant.Indexing.dll','e_sqlite3.dll',
                'Microsoft.Data.Sqlite.dll','FileAssistant.SpaceScan.exe','FileAssistant.CleanupHost.exe','Engines/ffmpeg/bin/ffmpeg.exe')) {
                $file = [IO.FileInfo]::new((Join-Path $exe.DirectoryName $name))
                if (-not $file.Exists -or $file.Length -eq 0) { continue build }
            }
        }
        if ($fkops19 -or $current -or $relativePath -match '^tri-main\\') {
            # The development drive can carry a Low integrity label. Only activate
            # this build after the complete Medium-integrity copy matches.
            if ($fkops19 -and $Previous) { continue }
            $runtime = if ($fkops19) {
                Join-Path $env:LOCALAPPDATA 'Programs\FileKite-Preview-Fkops19\app\Runtime'
            } elseif ($current) {
                Join-Path $env:LOCALAPPDATA 'Programs\FileKite-Preview\app\Runtime'
            } else {
                $rollback = Join-Path $env:LOCALAPPDATA 'Programs\FileKite-Preview-ThreeStages\app\Runtime'
                if ([IO.Directory]::Exists($rollback)) { $rollback } else { Join-Path $env:LOCALAPPDATA 'Programs\FileKite-Preview\app\Runtime' }
            }
            $mcpFiles = if ($fkops19) {
                @('FileKite.McpServer.exe','Workbench\WebView2Loader.dll','Workbench\Microsoft.Web.WebView2.Core.dll')
            } else {
                @('FileKite.McpHost.exe','FileKite.McpServer.exe','Workbench\WebView2Loader.dll','Workbench\Microsoft.Web.WebView2.Core.dll')
            }
            foreach ($name in $mcpFiles) {
                if (![IO.File]::Exists((Join-Path $exe.DirectoryName $name))) { continue build }
            }
            if (!(Test-DeployedBuild $exe.DirectoryName $runtime)) { continue }
            [pscustomobject]@{ Executable = Join-Path $runtime 'FileAssistant.App.exe'; UpdatedUtc = $updatedUtc; IsRelease = $true }
            continue
        }
        [pscustomobject]@{ Executable = $exe.FullName; UpdatedUtc = $updatedUtc; IsRelease = $relativePath -match '(^|\\)Release(\\|$)' }
    }
}

# Independent Debug verifications must not replace the latest complete Release delivered to the user.
$latest = $builds | Sort-Object @{ Expression = 'IsRelease'; Descending = $true }, @{ Expression = 'UpdatedUtc'; Descending = $true }, Executable | Select-Object -First 1
if (-not $latest) { throw '找不到可直接运行的纸鸢 · FileKite。请先完成一次非打包构建，再双击启动。' }
$executable = $latest.Executable
$installedRuntime = Join-Path $env:LOCALAPPDATA 'Programs\FileKite\app\Runtime'
if ($latest.IsRelease -and $executable.StartsWith($taskBin, [StringComparison]::OrdinalIgnoreCase) -and (Test-DeployedBuild (Split-Path -LiteralPath $executable) $installedRuntime)) {
    $executable = Join-Path $installedRuntime 'FileAssistant.App.exe'
}
if ($VerifyOnly) { return $executable }

$sessionId = [Diagnostics.Process]::GetCurrentProcess().SessionId
$otherVersion = Get-Process -Name FileAssistant.App -ErrorAction SilentlyContinue | Where-Object {
    $_.SessionId -eq $sessionId -and $_.Threads.Count -gt 0 -and $_.Path -ne $executable
}
if ($otherVersion) {
    throw '另一个版本的纸鸢 · FileKite正在运行。请正常关闭旧窗口，让程序保存列表与分组，再双击启动最新版。'
}

# When this version is already open, its single-instance handler activates the existing window.
Start-Process -FilePath $executable -WorkingDirectory (Split-Path -LiteralPath $executable)
