param([string]$Mode = '--offline-check', [string]$Log = 'isolated-wpf.log', [string]$ExecutablePath,
      [hashtable]$ChildEnvironment = @{}, [int]$TimeoutSeconds = 150)
$ErrorActionPreference = 'Stop'
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class IsolatedWpf {
 [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] public struct SI { public int cb; public string reserved; public string desktop; public string title; public int x,y,xSize,ySize,xChars,yChars,fill,flags; public short show,reserved2; public IntPtr reservedPtr,input,output,error; }
 [StructLayout(LayoutKind.Sequential)] public struct PI { public IntPtr process,thread; public int pid,tid; }
 [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] public static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);
 [DllImport("user32.dll")] public static extern bool CloseDesktop(IntPtr desktop);
 [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] public static extern bool CreateProcess(string app, string cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string cwd, ref SI si, out PI pi);
 [DllImport("kernel32.dll")] public static extern uint WaitForSingleObject(IntPtr handle,uint ms);
 [DllImport("kernel32.dll")] public static extern bool GetExitCodeProcess(IntPtr process,out uint code);
 [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr handle);
}
"@
$repoPath = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$desktopName = 'GmcIsolatedQa_' + [guid]::NewGuid().ToString('N')
$desktopHandle = [IsolatedWpf]::CreateDesktop($desktopName,[IntPtr]::Zero,[IntPtr]::Zero,0,0x10000000,[IntPtr]::Zero)
if ($desktopHandle -eq [IntPtr]::Zero) { throw 'CreateDesktop failed' }
$env:GMC_RATE_TEST_ISOLATED_DESKTOP = '1'
$env:GMC_SMETA_SQL_CONNECTION = $null
$env:GMC_CONTRACT_EXPORT_SQL_PILOT = $null
$env:GMC_EXPORT_SAMPLE_DIR = $null
foreach ($key in $ChildEnvironment.Keys) { [Environment]::SetEnvironmentVariable($key, [string]$ChildEnvironment[$key]) }
$env:GMC_PROCUREMENT_EXPORT_SAMPLE_DIR = $null
$exePath = Join-Path $repoPath 'tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe'
if ($ExecutablePath) { $exePath = (Resolve-Path -LiteralPath $ExecutablePath).Path }
$logPath = Join-Path (Join-Path $repoPath outputs) $Log
$si = New-Object IsolatedWpf+SI
$si.cb = [Runtime.InteropServices.Marshal]::SizeOf($si)
$si.desktop = $desktopName
$si.flags = 1
$si.show = 0
$pi = New-Object IsolatedWpf+PI
try {
 $command = 'cmd.exe /d /s /c ""' + $exePath + '" ' + $Mode + ' > "' + $logPath + '" 2>&1"'
 if (![IsolatedWpf]::CreateProcess($env:ComSpec,$command,[IntPtr]::Zero,[IntPtr]::Zero,$false,0,[IntPtr]::Zero,$repoPath,[ref]$si,[ref]$pi)) { throw ('CreateProcess failed: ' + [Runtime.InteropServices.Marshal]::GetLastWin32Error()) }
 $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
 while ([IsolatedWpf]::WaitForSingleObject($pi.process,1000) -eq 258) {
  if ([DateTime]::UtcNow -gt $deadline) {
   & taskkill.exe /PID $pi.pid /T /F | Out-Null
   throw "Isolated WPF check exceeded $TimeoutSeconds seconds; only its own process tree was stopped"
  }
 }
 [uint32]$resultCode = 0
 [void][IsolatedWpf]::GetExitCodeProcess($pi.process,[ref]$resultCode)
 Get-Content $logPath -Tail 10
 # A crashed .NET process exits with 0xE0434352. PowerShell 5.1 `exit` of such a [uint32]
 # returns 0, which reported the crash as success. Any crashed code is a failure.
 if ($resultCode -gt [int]::MaxValue) { exit 1 }
 exit ([int]$resultCode)
} finally {
 if ($pi.process -ne [IntPtr]::Zero) { [void][IsolatedWpf]::CloseHandle($pi.process); [void][IsolatedWpf]::CloseHandle($pi.thread) }
 [void][IsolatedWpf]::CloseDesktop($desktopHandle)
}
