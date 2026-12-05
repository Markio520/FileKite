param(
    [Parameter(Mandatory)][string]$PackageZip,
    [string]$Uninstaller = ''
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$fixtureRoot = Join-Path ([IO.Path]::GetTempPath()) ('FileKite-PortableUninstallTest-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($fixtureRoot) | Out-Null
$packageZip = (Resolve-Path -LiteralPath $PackageZip).Path

function Require($condition, [string]$message) {
    if (-not $condition) { throw $message }
}

function New-Fixture([string]$name) {
    $target = Join-Path $fixtureRoot $name
    [IO.Compression.ZipFile]::ExtractToDirectory($packageZip, $target)
    Join-Path $target 'FileKite'
}

[string]$clean = New-Fixture 'clean'
if (-not $Uninstaller) { $Uninstaller = Join-Path $clean '卸载 FileKite.exe' }
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Uninstaller).Path)
$helper = $assembly.GetType('PortablePackageFiles', $true)
$flags = [Reflection.BindingFlags]'Static, NonPublic'
$list = $helper.GetMethod('ReadInventory', $flags).Invoke($null, $null).PSObject.BaseObject
$directories = @($helper.GetMethod('ReadDirectories', $flags).Invoke($null, $null))
$runtime = if ($list.ContainsKey('app\Runtime\FileAssistant.App.exe')) { 'app\Runtime' } else { 'app' }
$verify = $helper.GetMethod('HasKnownProgram', $flags)
$remove = $helper.GetMethod('Remove', $flags)
$errors = [Collections.Generic.List[string]]::new()

function Remove-PackageFiles([string]$target) {
    $errors.Clear()
    $arguments = [object[]]::new(3)
    $arguments[0] = $target
    $arguments[1] = $list
    $arguments[2] = $errors
    $remove.Invoke($null, $arguments)
}

Require ($verify.Invoke($null, @($clean, $list))) 'Clean package was not recognized.'
$listed = @($list.Keys | Sort-Object)
$before = @(Get-ChildItem -LiteralPath $clean -Recurse -Force -File |
    ForEach-Object { $_.FullName.Substring($clean.Length + 1) } |
    Where-Object { $_ -ne '卸载 FileKite.exe' } |
    Sort-Object)
Require (-not (Compare-Object $listed $before)) 'The embedded inventory differs from the shipped files.'
$shippedDirectories = @(Get-ChildItem -LiteralPath $clean -Recurse -Force -Directory |
    ForEach-Object { $_.FullName.Substring($clean.Length + 1) } | Sort-Object)
Require (-not (Compare-Object ($directories | Sort-Object) $shippedDirectories)) 'Directory inventory differs from the shipped folders.'
if ($runtime -eq 'app\Runtime') {
    $groups = @(Get-ChildItem -LiteralPath (Join-Path $clean 'app') -Force | ForEach-Object Name | Sort-Object)
    Require (-not (Compare-Object $groups @('Engines','Licenses','Runtime'))) 'Portable groups are incorrect.'
}
$retained = @(Remove-PackageFiles $clean)
Require ($errors.Count -eq 0 -and $retained.Count -eq 0) ("Clean removal failed: " + ($errors -join ', '))
Require (@(Get-ChildItem -LiteralPath $clean -Recurse -Force -File).Count -eq 1) 'Some original packaged files remain.'
Require (!(Test-Path -LiteralPath (Join-Path $clean 'app'))) 'Packaged empty directories remain.'
Require (-not $verify.Invoke($null, @($clean, $list))) 'A fully removed package was still recognized.'
Require (@(Remove-PackageFiles $clean).Count -eq 0 -and $errors.Count -eq 0) 'Retry after removal failed.'

[string]$mixed = New-Fixture '文件混放 [保留] %TMP% &'
$localeKeep = if (Test-Path -LiteralPath (Join-Path $mixed "$runtime\mi-NZ")) { 'mi-NZ' } else { 'zh-TW' }
$localeEmpty = if (Test-Path -LiteralPath (Join-Path $mixed "$runtime\mk-MK")) { 'mk-MK' } else { 'en-GB' }
$changed = @('README.txt','LICENSE.txt',"$runtime\FileAssistant.App.exe")
$extra = @('我的文件.txt','app\私人数据.txt','app\私人资料\保留.txt',"$runtime\$localeKeep\个人资料.txt")
New-Item -Path (Join-Path $mixed 'app\私人资料') -ItemType Directory | Out-Null
New-Item -Path (Join-Path $mixed 'app\个人空目录') -ItemType Directory | Out-Null
foreach ($name in @($changed + $extra)) {
    [IO.File]::WriteAllText((Join-Path $mixed $name), "User data $name")
}
$linkedDir = Join-Path $mixed 'app\Licenses'
$outside = Join-Path $fixtureRoot 'outside'
Move-Item -LiteralPath $linkedDir -Destination $outside
New-Item -ItemType Junction -Path $linkedDir -Target $outside | Out-Null
$outsideFiles = @(Get-ChildItem -LiteralPath $outside -Recurse -Force -File)
Require ($outsideFiles.Count -gt 0) 'Junction test requires shipped files with matching hashes.'
$hardTarget = Join-Path $mixed "$runtime\coreclr.dll"
$hardSource = Join-Path $fixtureRoot 'outside-coreclr.dll'
Move-Item -LiteralPath $hardTarget -Destination $hardSource
New-Item -ItemType HardLink -Path $hardTarget -Target $hardSource | Out-Null
$lockedFile = Join-Path $mixed "$runtime\FileAssistant.Core.dll"
$lock = [IO.File]::Open($lockedFile, 'Open', 'ReadWrite', 'Read')
try {
    Require ($verify.Invoke($null, @($mixed, $list))) 'Valid launcher should still identify a mixed package.'
    $retained = @(Remove-PackageFiles $mixed)
    Require ($errors.Count -eq 1 -and $errors[0].StartsWith("$runtime\FileAssistant.Core.dll")) ('Expected one lock failure: ' + ($errors -join ', '))
    foreach ($path in @('README.txt','LICENSE.txt')) { Require ($retained -contains $path) "Missing retained result: $path" }
    Require ($retained -contains "$runtime\coreclr.dll") 'Hard link should be retained.'
    Require (@($retained | Where-Object { $_ -like 'app\Licenses\*' }).Count -eq $outsideFiles.Count) 'Directory-link entries should be retained.'
    foreach ($path in @($extra + $changed)) {
        Require ([IO.File]::ReadAllText((Join-Path $mixed $path)) -ceq "User data $path") "User data changed: $path"
    }
    foreach ($file in $outsideFiles) {
        $relative = 'app\Licenses\' + $file.FullName.Substring($outside.Length + 1)
        Require ((Get-FileHash -Algorithm SHA256 -LiteralPath $file.FullName).Hash -eq $list[$relative]) "Link target changed: $relative"
    }
    Require ((Get-FileHash -Algorithm SHA256 -LiteralPath $hardTarget).Hash -eq $list["$runtime\coreclr.dll"]) 'Hard-linked file changed.'
    Require ($verify.Invoke($null, @($mixed, $list))) 'The package must remain recognizable for retry.'
    Require (Test-Path -LiteralPath $lockedFile) 'Locked file was removed.'
} finally { $lock.Dispose() }
$retained = @(Remove-PackageFiles $mixed)
Require ($errors.Count -eq 0 -and !(Test-Path -LiteralPath $lockedFile)) 'An unlocked file must be removable on retry.'
Require ($retained -contains "$runtime\FileAssistant.App.exe") 'The replaced app executable should be retained.'
Require (!(Test-Path -LiteralPath (Join-Path $mixed 'FileKite.exe'))) 'Recognized launcher was not removed after retry.'
Require (!(Test-Path -LiteralPath (Join-Path $mixed "$runtime\$localeEmpty"))) 'An empty locale folder was left behind.'
Require ([IO.File]::ReadAllText((Join-Path $mixed "$runtime\$localeKeep\个人资料.txt")) -ceq "User data $runtime\$localeKeep\个人资料.txt") 'A nonempty locale folder was deleted.'
Require (Test-Path -LiteralPath (Join-Path $mixed 'app\个人空目录')) 'A user-added empty folder was deleted.'
Require (Test-Path -LiteralPath $linkedDir) 'A junction was deleted.'

[string]$alias = Join-Path $fixtureRoot 'linked-extraction'
& cmd.exe /c mklink /J "`"$alias`"" "`"$mixed`"" | Out-Null
Require ($LASTEXITCODE -eq 0) 'Could not create junction for alias check.'
Require (-not $verify.Invoke($null, @($alias, $list))) 'Extraction reached through a junction should not qualify.'
[pscustomobject]@{ passed = $true; inventoryFiles = $list.Count; inventoryDirectories = $directories.Count; retainedMixedEntries = $retained.Count; fixture = $fixtureRoot }

