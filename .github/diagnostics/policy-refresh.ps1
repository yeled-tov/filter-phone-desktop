# Which way of announcing a policy change does an open Chrome follow, and how fast?
param([string]$Signal)
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class Gp {
  [DllImport("userenv.dll", SetLastError=true)] public static extern bool RefreshPolicyEx(bool machine, uint options);
  [DllImport("userenv.dll", SetLastError=true)] public static extern bool RegisterGPNotification(IntPtr ev, bool machine);
  [DllImport("userenv.dll", SetLastError=true)] public static extern bool UnregisterGPNotification(IntPtr ev);
  [DllImport("kernel32.dll", SetLastError=true, CharSet=CharSet.Unicode)] public static extern IntPtr OpenEventW(uint access, bool inherit, string name);
  [DllImport("kernel32.dll", SetLastError=true)] public static extern bool PulseEvent(IntPtr h);
  [DllImport("kernel32.dll", SetLastError=true)] public static extern bool CloseHandle(IntPtr h);
  [DllImport("ntdll.dll")] static extern int NtQueryEvent(IntPtr h, int cls, out long info, int len, out int ret);
  [StructLayout(LayoutKind.Sequential)] struct US { public ushort Length, Max; public IntPtr Buffer; }
  [StructLayout(LayoutKind.Sequential)] struct OA { public int Length; public IntPtr Root; public IntPtr Name; public uint Attributes; public IntPtr Sd, Qos; }
  [DllImport("ntdll.dll")] static extern int NtOpenDirectoryObject(out IntPtr h, uint access, ref OA oa);
  [DllImport("ntdll.dll")] static extern int NtQueryDirectoryObject(IntPtr h, IntPtr buf, int len, bool single, bool restart, ref uint ctx, out int ret);
  public static string Describe(string name) {
    IntPtr h = OpenEventW(0x1, false, name); if (h == IntPtr.Zero) return "query error " + Marshal.GetLastWin32Error();
    long info; int r; int st = NtQueryEvent(h, 0, out info, 8, out r); CloseHandle(h);
    return "status " + st + ((info & 0xffffffff) == 0 ? " manual-reset" : " auto-reset") + " set=" + (info >> 32);
  }
  public static string Pulse(string name) {
    IntPtr h = OpenEventW(0x2, false, name); if (h == IntPtr.Zero) return "open error " + Marshal.GetLastWin32Error();
    bool ok = PulseEvent(h); int e = Marshal.GetLastWin32Error(); CloseHandle(h); return ok ? "pulsed" : "pulse error " + e;
  }
  public static List<string> Names(string dir) {
    var list = new List<string>(); var us = new US { Length = (ushort)(dir.Length * 2), Max = (ushort)(dir.Length * 2 + 2), Buffer = Marshal.StringToHGlobalUni(dir) };
    IntPtr pus = Marshal.AllocHGlobal(Marshal.SizeOf(us)); Marshal.StructureToPtr(us, pus, false);
    var oa = new OA { Name = pus, Attributes = 0x40 }; oa.Length = Marshal.SizeOf(oa); IntPtr h; int st = NtOpenDirectoryObject(out h, 1, ref oa);
    if (st != 0) { list.Add(dir + " error " + st.ToString("x")); return list; }
    IntPtr buf = Marshal.AllocHGlobal(65536); uint ctx = 0; int ret;
    while (NtQueryDirectoryObject(h, buf, 65536, true, false, ref ctx, out ret) == 0) {
      var n = (US)Marshal.PtrToStructure(buf, typeof(US)); var t = (US)Marshal.PtrToStructure(IntPtr.Add(buf, Marshal.SizeOf(typeof(US))), typeof(US));
      list.Add(Marshal.PtrToStringUni(n.Buffer, n.Length / 2) + " [" + Marshal.PtrToStringUni(t.Buffer, t.Length / 2) + "]");
    }
    CloseHandle(h); return list;
  }
}
'@
$event = 'Global\userenv: Machine Group Policy has been applied'
if ($Signal) { "$([Security.Principal.WindowsIdentity]::GetCurrent().Name): $([Gp]::Describe($event)) / $([Gp]::Pulse($event))" | Set-Content $Signal; exit 0 }

$key = 'HKLM:\SOFTWARE\Policies\Google\Chrome\URLBlocklist'
$chrome = "$env:ProgramFiles\Google\Chrome\Application\chrome.exe"
"OS: $((Get-CimInstance Win32_OperatingSystem).Caption)"
"Named objects: $(([Gp]::Names('\BaseNamedObjects') | Where-Object { $_ -match 'userenv|policy' }) -join ' | ')"
"As administrator: $([Gp]::Describe($event))"

function Test-Way([string]$name, [int]$seconds, [scriptblock]$announce) {
    New-Item -Force $key | Out-Null; Set-ItemProperty $key '1' '*'
    $dir = Join-Path $env:RUNNER_TEMP ([guid]::NewGuid())
    $p = Start-Process $chrome -PassThru -ArgumentList "--user-data-dir=$dir", '--remote-debugging-port=0', '--no-first-run', '--no-default-browser-check', '--do-not-de-elevate', 'about:blank'
    while (-not (Test-Path "$dir\DevToolsActivePort")) { Start-Sleep -Milliseconds 300 }
    Start-Sleep 25                       # a new Chrome reads its policies again shortly after it starts
    $port = (Get-Content "$dir\DevToolsActivePort")[0]
    $before = node "$PSScriptRoot\nav.mjs" $port
    $machine = [Threading.ManualResetEvent]::new($false)
    [void][Gp]::RegisterGPNotification($machine.SafeWaitHandle.DangerousGetHandle(), $true)
    Remove-Item -Recurse $key
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $result = & $announce
    $tm = $null; $open = $null; $nav = ''
    while ($clock.Elapsed.TotalSeconds -lt $seconds) {
        if ($null -eq $tm -and $machine.WaitOne(0)) { $tm = $clock.Elapsed.TotalSeconds }
        $nav = node "$PSScriptRoot\nav.mjs" $port; if ($nav -eq 'open') { $open = $clock.Elapsed.TotalSeconds; break }
        Start-Sleep -Milliseconds 300
    }
    [void][Gp]::UnregisterGPNotification($machine.SafeWaitHandle.DangerousGetHandle())
    Stop-Process -Id $p.Id -Force
    '{0,-34} before={1} result={2} machine-event={3:0.0} chrome-open={4:0.0} last={5}' -f $name, $before, ($result -join ' '), $tm, $open, $nav
}

Test-Way 'nothing (control)' 25 { }
Test-Way 'RefreshPolicyEx machine, force' 25 { [Gp]::RefreshPolicyEx($true, 1) }
Test-Way 'pulse as administrator' 25 { [Gp]::Pulse($event) }
Test-Way 'pulse as SYSTEM' 25 {
    $out = "$env:RUNNER_TEMP\signal.txt"; Remove-Item $out -ErrorAction SilentlyContinue
    $a = New-ScheduledTaskAction -Execute (Get-Process -Id $PID).Path -Argument "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Signal `"$out`""
    Register-ScheduledTask -TaskName FPSignal -Action $a -User SYSTEM -RunLevel Highest -Force | Out-Null; Start-ScheduledTask FPSignal
    for ($i = 0; $i -lt 40 -and -not (Test-Path $out); $i++) { Start-Sleep -Milliseconds 300 }
    Start-Sleep -Milliseconds 300; Get-Content $out; Unregister-ScheduledTask FPSignal -Confirm:$false
}
"After: $([Gp]::Describe($event))"
