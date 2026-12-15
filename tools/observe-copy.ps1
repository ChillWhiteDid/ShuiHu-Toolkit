<#
  observe-copy.ps1 - 在副本上启动 ShuiHu，按时间线记录窗口/CPU/退出码，并在结束后读事件日志。

  用途：连续观察 N 秒，回答「它是崩了、卡住了，还是一直在空转」。
  片头：默认用真实右键跳过（约 20s 到标题），-ObserveSec 从「到标题」开始计时；
        要观察自然片头加 -FullIntro（此时从启动开始计时）。

  用法：
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\observe-copy.ps1 -Exe ShuiHu_org.exe -ObserveSec 25

  退出码：0 = 正常记录；2 = 进程没起来；4 = 脚本异常
#>
[CmdletBinding()]
param(
    [string]$Exe        = '',
    [int]   $ObserveSec = 25,
    [string]$OutFile    = '',
    [switch]$FullIntro
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$game = Join-Path $root 'out\game'
$log  = Join-Path $root 'bin\shim.log'
# exe 选择（与 start-game / smoke 一致）：优先 ShuiHu_org.exe → 由 ShuiHu.org 复制 → ShuiHu.exe
if (-not $Exe) {
    $orgP  = Join-Path $game 'ShuiHu_org.exe'
    $origP = Join-Path $game 'ShuiHu.org'
    $plainP = Join-Path $game 'ShuiHu.exe'
    if (Test-Path -LiteralPath $orgP) { $Exe = 'ShuiHu_org.exe' }
    elseif (Test-Path -LiteralPath $origP) { Copy-Item -LiteralPath $origP -Destination $orgP -Force; $Exe = 'ShuiHu_org.exe' }
    elseif (Test-Path -LiteralPath $plainP) { $Exe = 'ShuiHu.exe' }
    else { Write-Host ('MISSING: 找不到 ShuiHu_org.exe / ShuiHu.org / ShuiHu.exe: ' + $game); exit 2 }
}
$exe  = Join-Path $game $Exe
# 默认用真实右键跳过片头（见 tools\intro-skip.ps1）
. (Join-Path $root 'tools\intro-skip.ps1')
if ([string]::IsNullOrEmpty($OutFile)) { $OutFile = Join-Path $root ('out\tmp\observe-' + [IO.Path]::GetFileNameWithoutExtension($Exe) + '.txt') }
$null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent $OutFile)
if (-not (Test-Path -LiteralPath $exe)) { Write-Host "MISSING: $exe"; exit 2 }

$cs = @'
using System;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;

public static class WinObs
{
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr p, EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassNameW(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);

    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }

    public static string Cls(IntPtr h) { var sb = new StringBuilder(256); GetClassNameW(h, sb, 256); return sb.ToString(); }
    public static string Txt(IntPtr h) { var sb = new StringBuilder(1024); GetWindowTextW(h, sb, 1024); return sb.ToString(); }
    public static string Screen() { return GetSystemMetrics(0).ToString() + "x" + GetSystemMetrics(1).ToString(); }

    public static string[] Dump(uint pid)
    {
        var list = new List<string>();
        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            uint p; GetWindowThreadProcessId(h, out p);
            if (p != pid) return true;
            if (!IsWindowVisible(h) && Txt(h).Length == 0) return true;
            RECT r; GetWindowRect(h, out r);
            list.Add(string.Format("TOP   class='{0}' vis={1} rect=({2},{3})-({4},{5}) text='{6}'",
                Cls(h), IsWindowVisible(h), r.Left, r.Top, r.Right, r.Bottom, Txt(h)));
            if (Cls(h) == "#32770")
                EnumChildWindows(h, delegate(IntPtr c, IntPtr l2)
                {
                    string t = Txt(c);
                    if (t.Length > 0) list.Add(string.Format("  DIALOG child class='{0}' text='{1}'", Cls(c), t));
                    return true;
                }, IntPtr.Zero);
            return true;
        }, IntPtr.Zero);
        return list.ToArray();
    }

    public static int CloseAll(uint pid)
    {
        int n = 0;
        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            uint p; GetWindowThreadProcessId(h, out p);
            if (p == pid) { PostMessageW(h, 0x0010, IntPtr.Zero, IntPtr.Zero); n++; }
            return true;
        }, IntPtr.Zero);
        return n;
    }
}
'@
if (-not ('WinObs' -as [type])) { Add-Type -TypeDefinition $cs -Language CSharp }

$t0 = Get-Date
$p = Start-Process -FilePath $exe -WorkingDirectory $game -PassThru
if (-not $p) { Write-Host 'FAILED to start'; exit 2 }
$script:pidv = $p.Id
Write-Host ("start pid={0} (FullIntro={1}) ..." -f $p.Id, [bool]$FullIntro)
$hwnd = Wait-GameTitle -ProcessId $p.Id -LogPath $log -FullIntro:$FullIntro
$titleAt = Get-Date
$base = if ($FullIntro) { $t0 } else { $titleAt }    # 跳片头时时间线从标题算起
Write-Host ("title ready at {0:N1}s" -f ($titleAt - $t0).TotalSeconds)

$report = New-Object System.Collections.Generic.List[string]
$report.Add('# observe-copy.txt')
$report.Add(('exe           : {0}' -f $exe))
$report.Add(('started       : {0:yyyy-MM-dd HH:mm:ss}' -f $t0))
$report.Add(('title ready   : {0:yyyy-MM-dd HH:mm:ss} (+{1:N1}s, FullIntro={2})' -f $titleAt, ($titleAt - $t0).TotalSeconds, [bool]$FullIntro))
$report.Add(('screen        : {0}' -f [WinObs]::Screen()))
$report.Add(('pid           : {0}' -f $p.Id))
$report.Add('')
$report.Add('## timeline (t = seconds since title ready; FullIntro 时 = since start)')

$lastSig = ''
$shot = $false
for ($i = 0; $i -lt ($ObserveSec * 2); $i++) {
    Start-Sleep -Milliseconds 500
    if ($p.HasExited) {
        $report.Add(('{0,6:N1}s  EXITED  code={1}' -f (((Get-Date) - $base).TotalSeconds), $p.ExitCode))
        break
    }
    $cpu = try { $p.TotalProcessorTime.TotalMilliseconds } catch { -1 }
    $wins = [WinObs]::Dump([uint32]$p.Id)
    $sig = ($wins -join '|')
    $t = ((Get-Date) - $base).TotalSeconds
    if ($sig -ne $lastSig) {
        $report.Add(('{0,6:N1}s  cpu={1,8:N0}ms  screen={2}' -f $t, $cpu, [WinObs]::Screen()))
        foreach ($w in $wins) { $report.Add('        ' + $w) }
        $lastSig = $sig
    } else {
        $report.Add(('{0,6:N1}s  cpu={1,8:N0}ms  (no window change)' -f $t, $cpu))
    }
}

if (-not $p.HasExited) {
    $report.Add('')
    $report.Add('## still running after observe window -> sending WM_CLOSE')
    [void][WinObs]::CloseAll([uint32]$p.Id)
    if (-not $p.WaitForExit(3000)) { try { $p.Kill() } catch { } ; Start-Sleep -Milliseconds 400 }
    $report.Add(('exited after close: {0}' -f $p.HasExited))
}

# 事件日志：找本次启动之后、提到该 exe 的 Application Error / WER 记录
$report.Add('')
$report.Add('## event log (Application, after start)')
try {
    $ev = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $t0 } -ErrorAction Stop |
          Where-Object { $_.Message -match [regex]::Escape($Exe) -or $_.ProviderName -match 'Error Reporting|Application Error' } |
          Select-Object -First 6
    if (-not $ev) { $report.Add('(no matching event)') }
    foreach ($e in $ev) {
        $report.Add(('[{0:HH:mm:ss}] {1} / id={2}' -f $e.TimeCreated, $e.ProviderName, $e.Id))
        foreach ($ln in ($e.Message -split "`r?`n")) { if ($ln.Trim().Length -gt 0) { $report.Add('    ' + $ln.Trim()) } }
    }
} catch { $report.Add('(event log query failed: ' + $_.Exception.Message + ')') }

[IO.File]::WriteAllLines($OutFile, $report, (New-Object System.Text.UTF8Encoding $true))
$report | ForEach-Object { Write-Host $_ }
Write-Host ''
Write-Host ("saved -> {0}" -f $OutFile)
exit 0