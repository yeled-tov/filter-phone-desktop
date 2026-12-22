# Which way of announcing a policy change does an open Chrome follow, and how fast?
$ErrorActionPreference = 'Stop'
Add-Type -Namespace FP -Name Gp -MemberDefinition @'
[DllImport("userenv.dll", SetLastError=true)] public static extern bool RefreshPolicyEx(bool machine, uint options);
[DllImport("userenv.dll", SetLastError=true)] public static extern bool RegisterGPNotification(System.IntPtr ev, bool machine);
[DllImport("userenv.dll", SetLastError=true)] public static extern bool UnregisterGPNotification(System.IntPtr ev);
'@
$key = 'HKLM:\SOFTWARE\Policies\Google\Chrome\URLBlocklist'
$chrome = @("$env:ProgramFiles\Google\Chrome\Application\chrome.exe", "${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
$os = Get-CimInstance Win32_OperatingSystem
"OS: $($os.Caption) $($os.Version); Chrome: $chrome $(if ($chrome) { (Get-Item $chrome).VersionInfo.ProductVersion }); gpsvc: $((Get-Service gpsvc).Status) $((Get-Service gpsvc).StartType)"

function Write-LocalPolicy([int]$value) {
    # One real value in the local Group Policy, so that a refresh has a change to apply.
    $dir = "$env:SystemRoot\System32\GroupPolicy"; New-Item -ItemType Directory -Force "$dir\Machine" | Out-Null
    $s = [IO.MemoryStream]::new(); $w = [IO.BinaryWriter]::new($s); $u = [Text.Encoding]::Unicode
    $w.Write([Text.Encoding]::ASCII.GetBytes('PReg')); $w.Write([int]1)
    $w.Write($u.GetBytes("[SOFTWARE\FPDiagnostics`0;Value`0;")); $w.Write([int]4); $w.Write($u.GetBytes(';')); $w.Write([int]4)
    $w.Write($u.GetBytes(';')); $w.Write([int]$value); $w.Write($u.GetBytes(']')); $w.Flush()
    [IO.File]::WriteAllBytes("$dir\Machine\Registry.pol", $s.ToArray())
    Set-Content "$dir\gpt.ini" "[General]`r`ngPCMachineExtensionNames=[{35378EAC-683F-11D2-A89A-00C04FBBCFA2}{D02B1F72-3407-48AE-BA88-E8213C6761F1}]`r`nVersion=$value"
}

function Test-Way([string]$name, [int]$seconds, [scriptblock]$announce) {
    New-Item -Force $key | Out-Null; Set-ItemProperty $key '1' '*'
    $dir = Join-Path $env:RUNNER_TEMP ([guid]::NewGuid()); $p = $null
    if ($chrome) {
        $p = Start-Process $chrome -PassThru -ArgumentList "--user-data-dir=$dir", '--remote-debugging-port=0', '--no-first-run', '--no-default-browser-check', '--do-not-de-elevate', 'about:blank'
        while (-not (Test-Path "$dir\DevToolsActivePort")) { Start-Sleep -Milliseconds 300 }
        Start-Sleep 2
        $port = (Get-Content "$dir\DevToolsActivePort")[0]
        $before = node "$PSScriptRoot\nav.mjs" $port
    }
    $machine = [Threading.ManualResetEvent]::new($false); $user = [Threading.ManualResetEvent]::new($false)
    $r1 = [FP.Gp]::RegisterGPNotification($machine.SafeWaitHandle.DangerousGetHandle(), $true)
    $r2 = [FP.Gp]::RegisterGPNotification($user.SafeWaitHandle.DangerousGetHandle(), $false)
    Remove-Item -Recurse $key
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $result = & $announce
    $returned = $clock.Elapsed.TotalSeconds; $tm = $null; $tu = $null; $open = $null; $nav = ''
    while ($clock.Elapsed.TotalSeconds -lt $seconds) {
        if ($null -eq $tm -and $machine.WaitOne(0)) { $tm = $clock.Elapsed.TotalSeconds }
        if ($null -eq $tu -and $user.WaitOne(0)) { $tu = $clock.Elapsed.TotalSeconds }
        if ($p) { $nav = node "$PSScriptRoot\nav.mjs" $port; if ($nav -eq 'open') { $open = $clock.Elapsed.TotalSeconds; break } }
        elseif ($tm -or $tu) { break }
        Start-Sleep -Milliseconds 300
    }
    if ($null -eq $tm -and $machine.WaitOne(0)) { $tm = $clock.Elapsed.TotalSeconds }
    if ($null -eq $tu -and $user.WaitOne(0)) { $tu = $clock.Elapsed.TotalSeconds }
    [void][FP.Gp]::UnregisterGPNotification($machine.SafeWaitHandle.DangerousGetHandle()); [void][FP.Gp]::UnregisterGPNotification($user.SafeWaitHandle.DangerousGetHandle())
    if ($p) { Stop-Process -Id $p.Id -Force }
    '{0,-42} before={1} registered={2}/{3} result={4} returned={5:0.0}s machine-event={6:0.0} user-event={7:0.0} chrome-open={8:0.0} last={9} gpsvc={10}' -f $name, $before, $r1, $r2, ($result -join ' '), $returned, $tm, $tu, $open, $nav, (Get-Service gpsvc).Status
}

Test-Way 'nothing (control)' 12 { }
Test-Way 'RefreshPolicyEx machine, force' 40 { [FP.Gp]::RefreshPolicyEx($true, 1) }
Test-Way 'RefreshPolicyEx machine' 25 { [FP.Gp]::RefreshPolicyEx($true, 0) }
Test-Way 'RefreshPolicyEx user, force' 25 { [FP.Gp]::RefreshPolicyEx($false, 1) }
Test-Way 'gpupdate computer force' 40 { gpupdate /target:computer /force | Out-Null; $LASTEXITCODE }
Write-LocalPolicy 1
Test-Way 'real local policy change + RefreshPolicyEx' 40 { [FP.Gp]::RefreshPolicyEx($true, 1) }
Test-Way 'same local policy + RefreshPolicyEx force' 40 { [FP.Gp]::RefreshPolicyEx($true, 1) }
"Applied: $((Get-ItemProperty HKLM:\SOFTWARE\FPDiagnostics -ErrorAction SilentlyContinue).Value)"
Get-WinEvent -LogName Microsoft-Windows-GroupPolicy/Operational -MaxEvents 60 -ErrorAction SilentlyContinue | Sort-Object TimeCreated |
    ForEach-Object { '{0:HH:mm:ss.f} {1} {2}' -f $_.TimeCreated, $_.Id, ($_.Message -split "`n")[0].Trim() }
