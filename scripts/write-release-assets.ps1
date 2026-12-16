# Called after the uninstaller has been compiled with this build's inventory.
function Write-ReleaseAssets($PackageDirectory, $OutputZip, $Version, $Architecture, $PreviousManifest) {
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $arch = $Architecture.ToLowerInvariant()
    $stem = Join-Path (Split-Path -Parent ([IO.Path]::GetFullPath($OutputZip))) "FileKite-v$Version-win-$arch"
    $manifestPath = "$stem.manifest.json"
    $files = @(foreach ($file in Get-ChildItem -LiteralPath $PackageDirectory -Recurse -File -Force | Sort-Object FullName) {
        $path = $file.FullName.Substring($PackageDirectory.Length + 1).Replace('\', '/')
        [ordered]@{ path = $path; size = $file.Length; sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
            group = if ($path.StartsWith('app/Engines/', [StringComparison]::OrdinalIgnoreCase)) { 'Engines' } else { 'Application' } }
    })
    $manifest = [ordered]@{ schema = 1; version = $Version; architecture = $arch; files = $files }
    $deltaPath = $null
    if ($PreviousManifest) {
        $previous = Get-Content -Raw -Encoding UTF8 -LiteralPath $PreviousManifest | ConvertFrom-Json
        if ($previous.schema -ne 1 -or $previous.architecture -ne $arch -or
            $previous.version -notmatch '^\d+\.\d+\.\d+$' -or [version]$previous.version -ge [version]$Version) {
            throw 'Previous manifest must describe an earlier portable build for the same architecture.'
        }
        $old = @{}
        foreach ($f in $previous.files) {
            if ($f.sha256 -notmatch '^[0-9a-f]{64}$' -or $null -eq $f.size -or $f.size -lt 0 -or
                !$f.path -or $old.ContainsKey($f.path)) { throw 'Invalid previous package inventory.' }
            $old.Add($f.path, $f)
        }
        foreach ($required in 'FileKite.exe','卸载 FileKite.exe','app/Runtime/FileAssistant.App.exe') {
            if (!$old.ContainsKey($required)) { throw "Missing previous release file: $required" }
        }
        $current = @{}
        $changed = @(foreach ($f in $files) {
            $current.Add($f.path, $true)
            $prior = $old[$f.path]
            if (!$prior -or $prior.sha256 -ne $f.sha256 -or $prior.size -ne $f.size -or $f.path -eq '卸载 FileKite.exe') { $f.path }
        })
        $deleted = @($previous.files | Where-Object { !$current.ContainsKey($_.path) } | ForEach-Object { $_.path })
        if (@(($changed + $deleted) -like 'app/Engines/*').Count -eq 0) {
            $manifest.baseVersion = $previous.version
            $manifest.baseFiles = @($previous.files)
            $manifest.deleted = $deleted
            $deltaPath = "$stem.from-v$($previous.version).zip"
        } else {
            Write-Output 'Bundled engines changed. This release uses the full ZIP for in-app updates.'
        }
    }
    $outputs = @($OutputZip, $manifestPath)
    if ($deltaPath) { $outputs += $deltaPath }
    foreach ($path in $outputs) { if (Test-Path -LiteralPath $path) { throw "Release asset already exists: $path" } }
    $suffix = '.' + [guid]::NewGuid().ToString('N') + '.tmp'
    try {
        [IO.File]::WriteAllText($manifestPath + $suffix, ($manifest | ConvertTo-Json -Depth 5 -Compress), [Text.UTF8Encoding]::new($false))
        if ($deltaPath) {
            $zip = [IO.Compression.ZipFile]::Open($deltaPath + $suffix, [IO.Compression.ZipArchiveMode]::Create)
            try {
                [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $manifestPath + $suffix, 'FileKite.delta.json') | Out-Null
                foreach ($path in $changed) {
                    [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $PackageDirectory $path), $path) | Out-Null
                }
            } finally { $zip.Dispose() }
        }
        [IO.Compression.ZipFile]::CreateFromDirectory($PackageDirectory, $OutputZip + $suffix, [IO.Compression.CompressionLevel]::Optimal, $true)
        foreach ($path in $outputs) { [IO.File]::Move($path + $suffix, $path); Write-Output $path }
    } finally {
        foreach ($path in $outputs) { if ([IO.File]::Exists($path + $suffix)) { [IO.File]::Delete($path + $suffix) } }
    }
}
