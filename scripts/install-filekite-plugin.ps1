param([string]$PluginRoot = (Join-Path $env:USERPROFILE '.gemini/config/plugins/filekite'))
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$source = Join-Path $repo 'packaging/antigravity-plugin'
$destination = [IO.Path]::GetFullPath($PluginRoot)
$artifactRoot = Join-Path $repo 'artifacts/dec03-ai-workbench'
$publish = Join-Path $artifactRoot 'plugin-runtime'
. (Join-Path $PSScriptRoot 'initialize-dotnet.ps1')

function Sync-File([string]$From, [string]$To) {
    if ((Test-Path -LiteralPath $To) -and (Get-FileHash -LiteralPath $From).Hash -eq (Get-FileHash -LiteralPath $To).Hash) { return }
    $pending = "$To.$([Guid]::NewGuid().ToString('N')).tmp"
    try {
        [IO.File]::Copy($From, $pending)
        if ([IO.File]::Exists($To)) { [IO.File]::Replace($pending, $To, [Management.Automation.Language.NullString]::Value) }
        else { [IO.File]::Move($pending, $To) }
    } finally { if ([IO.File]::Exists($pending)) { [IO.File]::Delete($pending) } }
}

Push-Location $repo
try {
    # Keep normal DLL locations for BCU, image codecs and the WebView2 loader.
    & $taskDotnet publish 'src/FileAssistant.McpServer/FileAssistant.McpServer.csproj' -c Release -o $publish '-p:BaseOutputPath=bin/dec03-ai-workbench-plugin/' '-p:BaseIntermediateOutputPath=obj/dec03-ai-workbench-plugin/' '-p:NuGetLockFilePath=obj/dec03-ai-workbench-plugin/publish.packages.lock.json' -p:DebugType=None
    if ($LASTEXITCODE -ne 0) { throw 'FileKite MCP publish failed.' }
    if (!(Test-Path -LiteralPath (Join-Path $publish 'FileKite.McpServer.exe') -PathType Leaf)) { throw 'Missing published server.' }
    foreach ($file in 'Workbench/Microsoft.Web.WebView2.Core.dll', 'Workbench/WebView2Loader.dll') {
        if (!(Test-Path -LiteralPath (Join-Path $publish $file) -PathType Leaf)) { throw "Missing window component: $file" }
    }
    # Match the desktop's offline media support and license-checked engine distribution.
    & (Join-Path $PSScriptRoot 'restore-processing-engines.ps1') -Architecture x64
    $engine = (Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $repo 'engines/manifest.json') | ConvertFrom-Json).ffmpeg
    $ffmpeg = Join-Path $repo "artifacts/dependencies/ffmpeg/$($engine.version)/x64/bundle"
    $runtimeEngine = [IO.Directory]::CreateDirectory((Join-Path $publish 'Engines/ffmpeg')).FullName
    $engineBin = [IO.Directory]::CreateDirectory((Join-Path $runtimeEngine 'bin')).FullName
    Get-ChildItem -File -LiteralPath (Join-Path $ffmpeg 'bin') | Where-Object Name -ne 'ffplay.exe' | Copy-Item -Destination $engineBin -Force
    foreach ($entry in 'LICENSE.txt','manifest.json','presets') {
        Copy-Item -LiteralPath (Join-Path $ffmpeg $entry) -Destination $runtimeEngine -Recurse -Force
    }

    $notices = [IO.Directory]::CreateDirectory((Join-Path $publish 'Licenses')).FullName
    foreach ($pattern in @('Apache-2.0*','BCUninstaller*','Magick*','PDFium*','PdfPig*','System.Management*','TaskScheduler*')) {
        Get-ChildItem -LiteralPath (Join-Path $repo 'third-party/licenses') -Filter $pattern | Copy-Item -Destination $notices -Recurse -Force
    }
    Get-ChildItem -File -LiteralPath (Join-Path $repo 'third-party/index-lab') |
        Copy-Item -Destination $notices -Force
    Copy-Item -LiteralPath (Join-Path $repo 'third-party/BCUninstaller-adaptation.md') -Destination $notices -Force
    Copy-Item -LiteralPath (Join-Path $repo 'third-party/ffmpeg-build-configuration.txt') -Destination $notices -Force

    # Antigravity can keep the old working directory and its DLLs open. Switch the launch configuration only after staging.
    $manifest = foreach ($file in Get-ChildItem -LiteralPath $publish -Recurse -File | Sort-Object FullName) {
        $file.FullName.Substring($publish.Length + 1) + ' ' + (Get-FileHash -LiteralPath $file.FullName).Hash
    }
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $digest = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($manifest -join '|')))).Replace('-', '').ToLowerInvariant() }
    finally { $sha.Dispose() }
    $servers = [IO.Directory]::CreateDirectory((Join-Path $destination 'server')).FullName
    $runtime = Join-Path $servers $digest
    if (![IO.Directory]::Exists($runtime)) {
        $stage = Join-Path $servers ('staging-' + [Guid]::NewGuid().ToString('N'))
        foreach ($path in @($stage, $runtime)) {
            if ([IO.Directory]::GetParent([IO.Path]::GetFullPath($path)).FullName -ne $servers) { throw 'Unexpected runtime path.' }
        }
        [IO.Directory]::CreateDirectory($stage) | Out-Null
        try {
            Get-ChildItem -LiteralPath $publish | Copy-Item -Destination $stage -Recurse
            $moved = $false
            for ($attempt = 1; $attempt -le 6 -and !$moved; $attempt++) {
                try {
                    [IO.Directory]::Move($stage, $runtime)
                    $moved = $true
                } catch [IO.IOException] {
                    if ([IO.Directory]::Exists($runtime)) { $moved = $true; break }
                    if ($attempt -eq 6) {
                        # Fallback if real-time AV is scanning the large staging folder during Directory.Move.
                        [IO.Directory]::CreateDirectory($runtime) | Out-Null
                        Get-ChildItem -LiteralPath $publish | Copy-Item -Destination $runtime -Recurse -Force
                        $moved = $true
                        break
                    }
                    Start-Sleep -Milliseconds (400 * $attempt)
                }
            }
        } finally { if ([IO.Directory]::Exists($stage)) { [IO.Directory]::Delete($stage, $true) } }
    }

    $skill = [IO.Directory]::CreateDirectory((Join-Path $destination 'skills/filekite-advisor')).FullName
    Sync-File (Join-Path $source 'skills/filekite-advisor/SKILL.md') (Join-Path $skill 'SKILL.md')
    $config = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $source 'mcp_config.json') | ConvertFrom-Json
    $config.mcpServers.filekite.cwd += '/' + $digest
    $configPath = Join-Path $artifactRoot ("plugin-" + $digest + ".json")
    [IO.File]::WriteAllText($configPath, ($config | ConvertTo-Json -Depth 8), [Text.UTF8Encoding]::new($false))
    Sync-File $configPath (Join-Path $destination 'mcp_config.json')
    Sync-File (Join-Path $source 'plugin.json') (Join-Path $destination 'plugin.json')
    Write-Output "Installed FileKite plugin: $destination"
    Write-Output "MCP runtime: $runtime"
} finally { Pop-Location }
