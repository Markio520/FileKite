param(
    [string]$Version = '1.2.0',
    [ValidateSet('x64', 'x86', 'ARM64')]
    [string]$Architecture = 'x64',
    [string]$OutputZip = ''
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'initialize-dotnet.ps1')

if (-not $OutputZip) {
    $OutputZip = Join-Path (Split-Path -Parent $repoRoot) "FileKite-v$Version-win-$Architecture.zip"
}

Push-Location $repoRoot
try {
    $rid = "win-$($Architecture.ToLowerInvariant())"
    $cleanObj = Join-Path $repoRoot "src\FileAssistant.App\obj\shared-index\unpackaged"
    $cleanBin = Join-Path $repoRoot "src\FileAssistant.App\bin\shared-index\unpackaged"
    if (Test-Path -LiteralPath $cleanObj) { Remove-Item -LiteralPath $cleanObj -Recurse -Force }
    if (Test-Path -LiteralPath $cleanBin) { Remove-Item -LiteralPath $cleanBin -Recurse -Force }

    & $taskDotnet build 'src/FileAssistant.App/FileAssistant.App.csproj' `
        --configuration Release `
        --no-incremental `
        "-p:Platform=$Architecture" `
        "-p:Version=$Version" `
        -p:WindowsPackageType=None `
        -p:SelfContained=true `
        -p:WindowsAppSDKSelfContained=true `
        --nologo
    if ($LASTEXITCODE -ne 0) { throw "Release build failed with exit code $LASTEXITCODE." }

    $buildOut = Join-Path $repoRoot "src\FileAssistant.App\bin\shared-index\unpackaged\$Architecture\Release\net10.0-windows10.0.26100.0\$rid"
    if (-not (Test-Path -LiteralPath (Join-Path $buildOut 'FileAssistant.App.exe'))) {
        throw "Expected executable not found at $buildOut"
    }
    $appPri = Join-Path $buildOut 'FileAssistant.App.pri'
    if (-not (Test-Path -LiteralPath $appPri) -or (Get-Item -LiteralPath $appPri).Length -lt 1000000) {
        throw "Self-contained FileAssistant.App.pri is missing or incomplete at $buildOut; WinUI themes would fail to load."
    }

    $stageRoot = Join-Path $repoRoot "artifacts\release-stage"
    if (Test-Path -LiteralPath $stageRoot) { Remove-Item -LiteralPath $stageRoot -Recurse -Force }
    $pkgDir = Join-Path $stageRoot 'FileKite'
    $appDir = Join-Path $pkgDir 'app'
    New-Item -ItemType Directory -Path $appDir -Force | Out-Null

    & robocopy $buildOut $appDir /E /XF *.pdb *.gitkeep /NFL /NDL /NJH /NJS /NC /NS | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy failed with exit code $LASTEXITCODE." }

    Copy-Item -LiteralPath (Join-Path $repoRoot 'LICENSE') -Destination (Join-Path $pkgDir 'LICENSE.txt')
    $readmeTxt = @"
纸鸢 · FileKite v$Version (Windows $Architecture 免安装版)
======================================================

1. 直接双击本目录下的「FileKite.exe」即可启动软件（无需安装运行库）。
2. 请保持本目录与「app」子文件夹在同一位置，勿单独移出「FileKite.exe」。
3. 如需卸载，直接双击本目录下的「卸载 FileKite.exe」，可自动清理开机自启、右键菜单与程序文件（可选清除本地配置与索引）。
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
        string target = Path.Combine(baseDir, "app", "FileAssistant.App.exe");
        if (!File.Exists(target))
        {
            MessageBox.Show("未找到主程序 app\\FileAssistant.App.exe，请确保已完整解压整个压缩包。", "纸鸢 · FileKite", MessageBoxButtons.OK, MessageBoxIcon.Error);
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

        string baseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
        string appDir = Path.Combine(baseDir, "app");
        string launcherPath = Path.Combine(baseDir, "FileKite.exe");
        string selfPath = Assembly.GetExecutingAssembly().Location;

        if (!Directory.Exists(appDir) && !File.Exists(launcherPath))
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
                       "• 删除当前目录下的 FileKite 程序文件（不影响其他文件）",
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
        StopProcessesIn(baseDir);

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
            try { Directory.Delete(profileDir, true); }
            catch (Exception ex) { errors.Add("用户数据清理失败：" + ex.Message); }
        }

        // 5. Remove FileKite program files only (never blindly delete unrelated files in baseDir)
        string[] knownFiles = { "FileKite.exe", "README.txt", "LICENSE.txt" };
        foreach (string name in knownFiles)
        {
            string p = Path.Combine(baseDir, name);
            if (File.Exists(p))
            {
                try { File.Delete(p); }
                catch (Exception ex) { errors.Add("删除 " + name + " 失败：" + ex.Message); }
            }
        }
        if (Directory.Exists(appDir))
        {
            try { Directory.Delete(appDir, true); }
            catch (Exception ex) { errors.Add("删除 app 目录失败：" + ex.Message); }
        }

        if (errors.Count > 0)
        {
            MessageBox.Show(
                "部分项目未能自动移除：\n\n" + string.Join("\n", errors),
                "卸载 纸鸢 · FileKite",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
        else
        {
            MessageBox.Show(
                "纸鸢 · FileKite 已卸载完成。",
                "卸载 纸鸢 · FileKite",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        // 6. Schedule self-removal of this uninstaller executable and remove baseDir if now empty
        try
        {
            string cmd = string.Format(
                "/c ping 127.0.0.1 -n 2 >nul & del /f /q \"{0}\" & rmdir \"{1}\" 2>nul",
                selfPath, baseDir);
            var psi = new ProcessStartInfo("cmd.exe", cmd)
            {
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                UseShellExecute = false
            };
            Process.Start(psi);
        }
        catch { }

        return 0;
    }

    private static void StopProcessesIn(string rootDir)
    {
        string prefix = rootDir.TrimEnd('\\') + "\\";
        string[] names = { "FileAssistant.App", "FileAssistant.SpaceScan", "FileAssistant.CleanupHost", "FileKite" };
        int selfPid = Process.GetCurrentProcess().Id;
        foreach (string name in names)
        {
            foreach (var proc in Process.GetProcessesByName(name))
            {
                try
                {
                    if (proc.Id == selfPid) continue;
                    string path = null;
                    try { path = proc.MainModule.FileName; } catch { }
                    if (path == null || !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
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
    [System.IO.File]::WriteAllText($uninstallerCs, $uninstallerSource, [System.Text.Encoding]::UTF8)
    & $csc /nologo /optimize+ /target:winexe "/win32icon:$iconPath" "/out:$(Join-Path $pkgDir '卸载 FileKite.exe')" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll $uninstallerCs
    Remove-Item -LiteralPath $uninstallerCs -Force -ErrorAction SilentlyContinue
    if ($LASTEXITCODE -ne 0) { throw "Failed to compile uninstaller 卸载 FileKite.exe" }

    if (Test-Path -LiteralPath $OutputZip) { Remove-Item -LiteralPath $OutputZip -Force }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stageRoot, $OutputZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

    $unpackedMB = [math]::Round(((Get-ChildItem -LiteralPath $pkgDir -Recurse -File | Measure-Object Length -Sum).Sum / 1MB), 2)
    $zipMB = [math]::Round(((Get-Item -LiteralPath $OutputZip).Length / 1MB), 2)
    Write-Output "Package created: $OutputZip"
    Write-Output "Unpacked size: $unpackedMB MB | Zip download size: $zipMB MB"
} finally {
    Pop-Location
}
