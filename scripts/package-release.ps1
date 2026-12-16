param(
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version = '1.5.0',
    [ValidateSet('x64', 'x86', 'ARM64')]
    [string]$Architecture = 'x64',
    [string]$OutputZip = '',
    [string]$PreviousManifest = '',
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9-]*$')]
    [string]$BuildBatch = ('portable-release-' + [Guid]::NewGuid().ToString('N'))
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'initialize-dotnet.ps1')

if (-not $OutputZip) {
    $OutputZip = Join-Path (Split-Path -Parent $repoRoot) "FileKite-v$Version-win-$Architecture.zip"
}
$OutputZip = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputZip)
if ($PreviousManifest) { $PreviousManifest = (Resolve-Path -LiteralPath $PreviousManifest).Path }
if (Test-Path -LiteralPath $OutputZip) { throw "Choose a new ZIP output path: $OutputZip" }

Push-Location $repoRoot
try {
    $rid = "win-$($Architecture.ToLowerInvariant())"
    $stageRoot = Join-Path $repoRoot "artifacts\$BuildBatch\release-stage"
    $appBuild = Join-Path $repoRoot 'src\FileAssistant.App'
    foreach ($path in @($stageRoot, (Join-Path $appBuild "bin\$BuildBatch"), (Join-Path $appBuild "obj\$BuildBatch"))) {
        if (Test-Path -LiteralPath $path) { throw "Packaging needs a fresh build batch: $path" }
    }

    & $taskDotnet build 'src/FileAssistant.App/FileAssistant.App.csproj' `
        --configuration Release `
        --no-incremental `
        "-p:Platform=$Architecture" `
        "-p:Version=$Version" `
        "-p:AssemblyVersion=$Version.0" `
        "-p:FileVersion=$Version.0" `
        "-p:BaseOutputPath=bin/$BuildBatch/" `
        "-p:BaseIntermediateOutputPath=obj/$BuildBatch/" `
        -p:WindowsPackageType=None `
        -p:SelfContained=true `
        -p:WindowsAppSDKSelfContained=true `
        --nologo
    if ($LASTEXITCODE -ne 0) { throw "Release build failed with exit code $LASTEXITCODE." }

    $buildOut = Join-Path $appBuild "bin\$BuildBatch\$Architecture\Release\net10.0-windows10.0.26100.0\$rid"
    if (-not (Test-Path -LiteralPath (Join-Path $buildOut 'FileAssistant.App.exe'))) {
        throw "Expected executable not found at $buildOut"
    }
    $appPri = Join-Path $buildOut 'FileAssistant.App.pri'
    if (-not (Test-Path -LiteralPath $appPri) -or (Get-Item -LiteralPath $appPri).Length -lt 1000000) {
        throw "Self-contained FileAssistant.App.pri is missing or incomplete at $buildOut; WinUI themes would fail to load."
    }
    foreach ($helperExe in @('FileKite.McpServer.exe', 'FileAssistant.Updater.exe', 'Workbench\WebView2Loader.dll')) {
        if (-not (Test-Path -LiteralPath (Join-Path $buildOut $helperExe))) {
            throw "Expected v$Version bundled component missing at $buildOut\$helperExe"
        }
    }

    $pkgDir = Join-Path $stageRoot 'FileKite'
    $appDir = Join-Path $pkgDir 'app'
    $runtimeDir = Join-Path $appDir 'Runtime'
    New-Item -ItemType Directory -Path $runtimeDir -Force | Out-Null

    & robocopy $buildOut $runtimeDir /E /XD (Join-Path $buildOut 'Engines') (Join-Path $buildOut 'Licenses') /XF *.pdb *.gitkeep /NFL /NDL /NJH /NJS /NC /NS | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy failed with exit code $LASTEXITCODE." }
    foreach ($group in 'Engines', 'Licenses') {
        & robocopy (Join-Path $buildOut $group) (Join-Path $appDir $group) /E /XF *.pdb *.gitkeep /NFL /NDL /NJH /NJS /NC /NS | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "Could not copy $group (robocopy exit $LASTEXITCODE)." }
    }

    $licenseSource = Join-Path $repoRoot 'LICENSE'
    if (-not (Test-Path -LiteralPath $licenseSource)) {
        $licenseSource = Join-Path (Split-Path -Parent $repoRoot) 'FileKite\LICENSE'
    }
    Copy-Item -LiteralPath $licenseSource -Destination (Join-Path $pkgDir 'LICENSE.txt')
    $readmeTxt = @"
纸鸢 · FileKite v$Version (Windows $Architecture 免安装版)
======================================================

1. 请把压缩包完整解压到全新的独立文件夹，再双击「FileKite.exe」启动（无需安装运行库）。
2. 「app」内按 Runtime（主程序、运行库与 AI/更新辅助进程）、Engines（转换引擎）和 Licenses（第三方许可）分组，请保持文件夹结构。
3. 如需卸载，双击「卸载 FileKite.exe」。卸载器移除与清单一致的文件和已经清空的包内目录。混放文件及其目录会保留。清除本地配置和索引需另行勾选。
4. 所有文件索引、空间扫描、预览、批量整理、格式转换与卸载清理均在本机离线运行。
5. 完整源代码与更新说明：https://github.com/Markio520/FileKite
   开源许可：Apache License 2.0（第三方组件声明见 app\Licenses\）
"@
    [System.IO.File]::WriteAllText((Join-Path $pkgDir 'README.txt'), $readmeTxt, [System.Text.Encoding]::UTF8)

    # Compile lightweight native-icon root launcher FileKite.exe
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $iconPath = Join-Path $repoRoot 'src\FileAssistant.App\Assets\AppIcon.ico'
    $launcherCs = Join-Path ([System.IO.Path]::GetTempPath()) ("FileKite-Launcher-" + [Guid]::NewGuid().ToString('N') + ".cs")
    $launcherSource = @"
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Forms;

[assembly: AssemblyTitle("纸鸢 FileKite")]
[assembly: AssemblyProduct("纸鸢 FileKite")]
[assembly: AssemblyVersion("$Version.0")]
[assembly: AssemblyFileVersion("$Version.0")]

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string target = Path.Combine(baseDir, "app", "Runtime", "FileAssistant.App.exe");
        if (!File.Exists(target))
        {
            MessageBox.Show("未找到主程序 app\\Runtime\\FileAssistant.App.exe，请确保已完整解压整个压缩包。", "纸鸢 · FileKite", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < args.Length; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append('"').Append(args[i].Replace("\"", "\\\"")).Append('"');
        }
        ProcessStartInfo psi = new ProcessStartInfo(target, sb.ToString());
        psi.UseShellExecute = false;
        psi.WorkingDirectory = Path.GetDirectoryName(target);
        Process.Start(psi);
        return 0;
    }
}
"@
    [System.IO.File]::WriteAllText($launcherCs, $launcherSource, [System.Text.Encoding]::UTF8)
    & $csc /nologo /optimize+ /target:winexe "/win32icon:$iconPath" "/out:$(Join-Path $pkgDir 'FileKite.exe')" /reference:System.Windows.Forms.dll $launcherCs
    Remove-Item -LiteralPath $launcherCs -Force -ErrorAction SilentlyContinue
    if ($LASTEXITCODE -ne 0) { throw "Failed to compile root launcher FileKite.exe" }

    # Compile lightweight native-icon uninstaller 卸载 FileKite.exe
    $uninstallerCs = Join-Path ([System.IO.Path]::GetTempPath()) ("FileKite-Uninstaller-" + [Guid]::NewGuid().ToString('N') + ".cs")
    $inventoryPath = "$uninstallerCs.files"
    $directoryPath = "$uninstallerCs.directories"
    $ownershipFile = 'app/Runtime/FileKite.package-paths.txt'
    $owned = @(Get-ChildItem -LiteralPath $pkgDir -Recurse -File -Force |
        ForEach-Object { $_.FullName.Substring($pkgDir.Length + 1).Replace('\', '/') } | Sort-Object)
    [IO.File]::WriteAllLines((Join-Path $pkgDir $ownershipFile), [string[]]($owned + $ownershipFile + '卸载 FileKite.exe'), [Text.UTF8Encoding]::new($false))
    $inventory = foreach ($file in Get-ChildItem -LiteralPath $pkgDir -Recurse -File -Force | Sort-Object FullName) {
        $relative = $file.FullName.Substring($pkgDir.Length + 1)
        $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $file.FullName).Hash
        "$hash`t$relative"
    }
    $directories = @(Get-ChildItem -LiteralPath $pkgDir -Recurse -Directory -Force |
        ForEach-Object { $_.FullName.Substring($pkgDir.Length + 1) } | Sort-Object)
    $uninstallerSource = @"
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("卸载 纸鸢 FileKite")]
[assembly: AssemblyProduct("纸鸢 FileKite")]
[assembly: AssemblyVersion("$Version.0")]
[assembly: AssemblyFileVersion("$Version.0")]

internal static class UninstallerProgram
{
    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();

    [STAThread]
    private static int Main()
    {
        try { SetProcessDPIAware(); } catch { }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string selfPath = Assembly.GetExecutingAssembly().Location;
        Dictionary<string, string> inventory;
        try { inventory = PortablePackageFiles.ReadInventory(); }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "卸载 纸鸢 · FileKite", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }

        if (!PortablePackageFiles.HasKnownProgram(baseDir, inventory))
        {
            MessageBox.Show(
                "当前目录未发现纸鸢 · FileKite 程序文件，已取消卸载以避免误删其他文件。",
                "卸载 纸鸢 · FileKite",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return 1;
        }

        string profileDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FileAssistant");

        bool removeProfile = false;
        using (var form = new Form())
        {
            form.Text = "卸载 纸鸢 · FileKite";
            form.FormBorderStyle = FormBorderStyle.FixedDialog;
            form.MaximizeBox = false;
            form.MinimizeBox = false;
            form.StartPosition = FormStartPosition.CenterScreen;
            form.ClientSize = new Size(460, 260);
            form.BackColor = Color.FromArgb(251, 250, 246);
            form.Font = new Font("Microsoft YaHei UI", 9.5f);
            try { form.Icon = Icon.ExtractAssociatedIcon(selfPath); } catch { }

            var title = new Label
            {
                Text = "确认卸载「纸鸢 · FileKite」？",
                Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold),
                ForeColor = Color.FromArgb(31, 35, 40),
                AutoSize = true,
                Location = new Point(24, 22)
            };

            var desc = new Label
            {
                Text = "将自动执行以下清理：\n" +
                       "• 停止当前目录正在运行的 FileKite 进程\n" +
                       "• 移除开机自启项与资源管理器右键菜单\n" +
                       "• 移除核验通过的文件和已经清空的包内目录",
                ForeColor = Color.FromArgb(92, 98, 106),
                Location = new Point(24, 58),
                Size = new Size(412, 90)
            };

            var cbProfile = new CheckBox
            {
                Text = "同时清除本地用户配置、搜索索引与缓存",
                ForeColor = Color.FromArgb(31, 35, 40),
                AutoSize = true,
                Location = new Point(24, 158),
                Checked = false
            };

            var btnCancel = new Button
            {
                Text = "取消",
                DialogResult = DialogResult.Cancel,
                Size = new Size(88, 34),
                Location = new Point(242, 206),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(239, 236, 229),
                ForeColor = Color.FromArgb(31, 35, 40)
            };
            btnCancel.FlatAppearance.BorderColor = Color.FromArgb(215, 210, 200);

            var btnConfirm = new Button
            {
                Text = "确认卸载",
                DialogResult = DialogResult.OK,
                Size = new Size(96, 34),
                Location = new Point(340, 206),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(201, 55, 44),
                ForeColor = Color.White
            };
            btnConfirm.FlatAppearance.BorderSize = 0;

            form.Controls.AddRange(new Control[] { title, desc, cbProfile, btnCancel, btnConfirm });
            form.AcceptButton = btnConfirm;
            form.CancelButton = btnCancel;

            if (form.ShowDialog() != DialogResult.OK)
                return 0;

            removeProfile = cbProfile.Checked;
        }

        var errors = new List<string>();

        // 1. Stop running FileKite processes from this installation directory
        StopProcessesIn(baseDir, inventory);

        // 2. Remove login startup registry entries
        try
        {
            using (var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
            {
                if (run != null)
                {
                    run.DeleteValue("FileKite", false);
                    run.DeleteValue("FileAssistant", false);
                }
            }
        }
        catch (Exception ex) { errors.Add("开机自启清理失败：" + ex.Message); }

        // 3. Remove Explorer context menu registrations
        try
        {
            using (var classes = Registry.CurrentUser.OpenSubKey(@"Software\Classes", true))
            {
                if (classes != null)
                {
                    string[] shellTargets = { "*", "Directory", @"Directory\Background", "Drive" };
                    foreach (string target in shellTargets)
                        classes.DeleteSubKeyTree(target + @"\shell\FileKite", false);

                    string[] menuKinds = { "File", "Directory", "Background", "Drive", "Installation" };
                    foreach (string kind in menuKinds)
                        classes.DeleteSubKeyTree("FileKite.Menu." + kind, false);
                }
            }
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception ex) { errors.Add("右键菜单清理失败：" + ex.Message); }

        // 4. Optionally remove local user profile, index and cache
        if (removeProfile && Directory.Exists(profileDir))
        {
            try
            {
                string profile = Path.GetFullPath(profileDir).TrimEnd('\\') + "\\";
                string package = Path.GetFullPath(baseDir).TrimEnd('\\') + "\\";
                if (profile.StartsWith(package, StringComparison.OrdinalIgnoreCase) || package.StartsWith(profile, StringComparison.OrdinalIgnoreCase))
                    errors.Add("本地资料位置与解压目录重叠，已保留本地资料。");
                else Directory.Delete(profileDir, true);
            }
            catch (Exception ex) { errors.Add("用户数据清理失败：" + ex.Message); }
        }

        var retained = PortablePackageFiles.Remove(baseDir, inventory, errors);
        string result = "已处理核验通过的 FileKite 文件和空目录。卸载器及最外层解压目录可在核对后手动移除。";
        if (retained.Count > 0)
            result += "\n\n已保留 " + retained.Count + " 个路径。文件内容有更改，或路径含联接、符号链接等重解析点。";

        if (errors.Count > 0)
        {
            MessageBox.Show(
                result + "\n\n部分项目未能自动移除：\n" + string.Join("\n", errors),
                "卸载 纸鸢 · FileKite",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
        else
        {
            MessageBox.Show(
                result,
                "卸载 纸鸢 · FileKite",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        return errors.Count == 0 ? 0 : 1;
    }

    private static void StopProcessesIn(string rootDir, Dictionary<string, string> inventory)
    {
        string[] names = { "FileAssistant.App", "FileAssistant.SpaceScan", "FileAssistant.CleanupHost", "FileKite.McpServer", "FileAssistant.Updater", "FileKite" };
        int selfPid = Process.GetCurrentProcess().Id;
        foreach (string name in names)
        {
            string relative = (name == "FileKite" ? "" : "app\\Runtime\\") + name + ".exe";
            string expected = Path.Combine(rootDir, relative);
            foreach (var proc in Process.GetProcessesByName(name))
            {
                try
                {
                    if (proc.Id == selfPid) continue;
                    string path = null;
                    try { path = proc.MainModule.FileName; } catch { }
                    if (!string.Equals(path, expected, StringComparison.OrdinalIgnoreCase) ||
                        !PortablePackageFiles.Matches(rootDir, relative, inventory)) continue;
                    if (proc.CloseMainWindow())
                        proc.WaitForExit(2500);
                    if (!proc.HasExited)
                    {
                        proc.Kill();
                        proc.WaitForExit(2000);
                    }
                }
                catch { }
                finally { proc.Dispose(); }
            }
        }
        Thread.Sleep(250);
    }
}
"@
    try {
        [System.IO.File]::WriteAllText($uninstallerCs, $uninstallerSource, [System.Text.Encoding]::UTF8)
        [System.IO.File]::WriteAllLines($inventoryPath, [string[]]$inventory, [System.Text.Encoding]::UTF8)
        [System.IO.File]::WriteAllLines($directoryPath, [string[]]$directories, [System.Text.Encoding]::UTF8)
        & $csc /nologo /optimize+ /target:winexe "/win32icon:$iconPath" "/out:$(Join-Path $pkgDir '卸载 FileKite.exe')" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll "/resource:$inventoryPath,FileKite.PortableFiles" "/resource:$directoryPath,FileKite.PortableDirectories" $uninstallerCs (Join-Path $PSScriptRoot 'PortablePackageFiles.cs')
        if ($LASTEXITCODE -ne 0) { throw "Failed to compile uninstaller 卸载 FileKite.exe" }
    } finally {
        Remove-Item -LiteralPath $uninstallerCs, $inventoryPath, $directoryPath -Force -ErrorAction SilentlyContinue
    }

    . (Join-Path $PSScriptRoot 'write-release-assets.ps1')
    Write-ReleaseAssets $pkgDir $OutputZip $Version $Architecture $PreviousManifest

    $unpackedMB = [math]::Round(((Get-ChildItem -LiteralPath $pkgDir -Recurse -File | Measure-Object Length -Sum).Sum / 1MB), 2)
    $zipMB = [math]::Round(((Get-Item -LiteralPath $OutputZip).Length / 1MB), 2)
    Write-Output "Package created: $OutputZip"
    Write-Output "Unpacked size: $unpackedMB MB | Zip download size: $zipMB MB"
} finally {
    Pop-Location
}
