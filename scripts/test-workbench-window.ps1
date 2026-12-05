param(
    [Parameter(Mandatory)][string]$Program,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [switch]$Worker
)
$ErrorActionPreference = 'Stop'
$Program = (Resolve-Path -LiteralPath $Program).Path
$OutputDirectory = [IO.Directory]::CreateDirectory($OutputDirectory).FullName
if (!$Worker) {
    $output = Join-Path $OutputDirectory ([Guid]::NewGuid().ToString('N'))
    $desktopShell = Join-Path $env:WINDIR 'System32/WindowsPowerShell/v1.0/powershell.exe'
    & (Join-Path $PSScriptRoot 'test-private-desktop.ps1') -Program $desktopShell -TimeoutSeconds 100 -ProfileDirectory (Join-Path $output 'profile') -AppArguments @(
        '-NoProfile','-STA','-ExecutionPolicy','Bypass','-File',$PSCommandPath,'-Worker','-Program',$Program,'-OutputDirectory',$output)
    Get-Content -LiteralPath (Join-Path $output 'result.json') -Encoding utf8
    return
}

$report = Join-Path $OutputDirectory 'result.json'
$profile = Join-Path $OutputDirectory 'profile'
$folder = [IO.Directory]::CreateDirectory((Join-Path $OutputDirectory 'files')).FullName
$sample = Join-Path $folder 'workbench-probe.txt'
[IO.File]::WriteAllText($sample,'FileKite workbench acceptance.')
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class WorkbenchProbeNative {
    delegate bool Visitor(IntPtr hwnd, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visitor cb, IntPtr data);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr handle, out uint id);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int count);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd,int msg,IntPtr w,IntPtr l);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hwnd,int index);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    struct Rect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    public static void Capture(IntPtr hwnd, string path) {
        Rect r;
        if(!GetWindowRect(hwnd,out r)) return;
        using(var image=new System.Drawing.Bitmap(r.Right-r.Left,r.Bottom-r.Top))
        using(var graphics=System.Drawing.Graphics.FromImage(image)) {
            var dc=graphics.GetHdc();
            bool captured;
            try{captured=PrintWindow(hwnd,dc,2);}finally{graphics.ReleaseHdc(dc);}
            if(captured) image.Save(path,System.Drawing.Imaging.ImageFormat.Png);
        }
    }
    public static IntPtr Find(int pid) {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h,x)=>{uint p; GetWindowThreadProcessId(h,out p);var n=new StringBuilder(128);
            if(p==pid && GetClassName(h,n,128)>0 && n.ToString().StartsWith("FileKiteWorkbench-")) found=h;
            return true;},IntPtr.Zero);
        return found;
    }
}
'@
$start = New-Object Diagnostics.ProcessStartInfo
$start.FileName=$Program
$start.Arguments='--profile "'+$profile+'"'
$start.UseShellExecute=$false
$start.CreateNoWindow=$true
$start.RedirectStandardInput=$true
$start.RedirectStandardOutput=$true
$start.RedirectStandardError=$true
$start.StandardOutputEncoding=[Text.Encoding]::UTF8
$start.StandardErrorEncoding=[Text.Encoding]::UTF8
$process=[Diagnostics.Process]::Start($start)
$stderr=$process.StandardError.ReadToEndAsync()
$names=@()
$steps=@()
function Send-Rpc($id,$method,$parameters) {
    $request=@{jsonrpc='2.0';method=$method;params=$parameters}
    if($null -ne $id){$request.id=$id}
    $wire=[Text.Encoding]::UTF8.GetBytes(($request | ConvertTo-Json -Depth 20 -Compress)+[char]10)
    $process.StandardInput.BaseStream.Write($wire,0,$wire.Length)
    $process.StandardInput.BaseStream.Flush()
}
function Read-Reply([int]$id) {
    do {
        $reading=$process.StandardOutput.ReadLineAsync()
        if(!$reading.Wait(16000)){throw "Timeout waiting for RPC $id."}
        if(!$reading.Result){throw "Server exited before RPC $id."}
        $message=$reading.Result | ConvertFrom-Json
        if($message.error){throw ($message.error | ConvertTo-Json)}
        if($message.result.isError){throw $message.result.content[0].text}
    } while ($message.id -ne $id)
    return $message.result
}
function Get-Button([string]$pattern) {
    $until=[DateTime]::UtcNow.AddSeconds(12)
    do {
        $scope=[Windows.Automation.TreeScope]::Descendants
        $condition=New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ControlTypeProperty),([Windows.Automation.ControlType]::Button)
        $buttons=$element.FindAll($scope,$condition)
        $script:names=@($buttons | ForEach-Object {$_.Current.Name})
        foreach($button in $buttons){if($button.Current.Name -match $pattern){return $button}}
        Start-Sleep -Milliseconds 200
    } while([DateTime]::UtcNow -lt $until)
    throw "Expected button '$pattern'."
}
function Invoke-ProbeButton([string]$pattern) {
    # A real tool reply can replace the row between UIA discovery and Invoke.
    $deadline = [DateTime]::UtcNow.AddSeconds(12)
    do {
        $button = Get-Button $pattern
        try {
            $invoke = $null
            if ($button.Current.IsEnabled -and $button.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern, [ref]$invoke)) {
                $invoke.Invoke()
                return
            }
        } catch [Windows.Automation.ElementNotAvailableException] { }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Button '$pattern' did not expose an invokable control."
}
try {
    Send-Rpc 1 initialize @{protocolVersion='2025-11-25';capabilities=@{};clientInfo=@{name='Window probe';version='1'}}
    $null=Read-Reply 1
    Send-Rpc $null 'notifications/initialized' @{}
    Send-Rpc 2 'tools/call' @{name='open_filekite_sidebar';arguments=@{module='staging';mode='auto'}}
    $until=[DateTime]::UtcNow.AddSeconds(18)
    do {$hwnd=[WorkbenchProbeNative]::Find($process.Id);if($hwnd -ne [IntPtr]::Zero){break};Start-Sleep -Milliseconds 100} while ([DateTime]::UtcNow -lt $until)
    if($hwnd -eq [IntPtr]::Zero){$null=Read-Reply 2;throw 'Missing WebView2 window handle.'}
    $element=[Windows.Automation.AutomationElement]::FromHandle($hwnd)
    $steps+='window'
    $null=[WorkbenchProbeNative]::PostMessage($hwnd,273,1,0)
    Start-Sleep -Milliseconds 160
    if(!([WorkbenchProbeNative]::GetWindowLong($hwnd,-20) -band 8)){throw 'Pin did not set topmost.'}
    $steps+='pin'
    Send-Rpc 3 'tools/call' @{name='open_filekite_sidebar';arguments=@{module='space';path=$folder;mode='window'}}
    $first=Read-Reply 2
    if($first.structuredContent.status -ne 'superseded'){throw 'The second open did not replace the previous target.'}
    $commandPattern='^AI(?: [^ ]+)? \u25BE$'
    $null=Get-Button $commandPattern
    if([WorkbenchProbeNative]::Find($process.Id) -ne $hwnd){throw 'Window handle changed on second open.'}
    $steps+='reused'
    Invoke-ProbeButton $commandPattern
    # Match the first diagnostic preset across Simplified Chinese, Traditional Chinese, and English.
    $diagnosticPattern='^(判断这是什么|判斷這是什麼|What is this)'
    $null=Get-Button $diagnosticPattern
    [WorkbenchProbeNative]::Capture($hwnd,(Join-Path $OutputDirectory 'command-drawer.png'))
    Invoke-ProbeButton $diagnosticPattern
    $reply=(Read-Reply 3).structuredContent
    if($reply.module -ne 'space' -or $reply.selectedPaths -notcontains $sample -or !$reply.evidence){throw 'Missing selection or file evidence.'}
    $steps+='command-with-evidence'
    $null=[WorkbenchProbeNative]::PostMessage($hwnd,16,0,0)
    $process.StandardInput.Close()
    if(!$process.WaitForExit(6000) -or $process.ExitCode -ne 0){throw 'Window/server failed to exit normally.'}
    @{passed=$true;steps=$steps;command=$reply.command;selectedCount=$reply.selectedPaths.Count;evidenceCount=$reply.evidence.Count} | ConvertTo-Json | Set-Content -LiteralPath $report -Encoding utf8
} catch {
    $failure=$_.Exception.Message
    if(!$process.HasExited){$process.Kill();$process.WaitForExit(3000) | Out-Null}
    @{passed=$false;steps=$steps;message=$failure;buttons=$names;stderr=$stderr.GetAwaiter().GetResult()}|ConvertTo-Json -Depth 4|Set-Content -LiteralPath $report -Encoding utf8
    throw
} finally { $process.Dispose() }
