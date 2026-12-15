<#
  capture-copy.ps1 - 在副本上启动游戏，在指定时刻用 PrintWindow 抓窗口客户区为 PNG。

  原理：中间层 DLL 在窗口过程里处理 WM_PRINTCLIENT，把当前帧画到调用方 HDC；
        PrintWindow(..., PW_CLIENTONLY) 会触发它，于是能拿到"游戏实际画面"。
  注意：用 .NET Process.Start 而不是 Start-Process（后者在本机对 ShuiHu.exe 会卡很久）。

  用法：
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\capture-copy.ps1 -Exe ShuiHu_org.exe -AtSec 2,8,20
    （默认用真实右键跳过片头；-AtSec 是「到标题之后」的秒数。要拍自然片头加 -FullIntro，此时 -AtSec 从启动算起）
  产物：out\shots\<exe>-<秒>s.png
#>
[CmdletBinding()]
param(
    [string]$Exe   = '',
    [string]$AtSec = '2,8,20',      # 逗号分隔（-File 方式传数组不方便）
    [string]$OutDir = '',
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
if ([string]::IsNullOrEmpty($OutDir)) { $OutDir = Join-Path $root 'out\shots' }
if (-not (Test-Path -LiteralPath $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }
if (-not (Test-Path -LiteralPath $exe)) { Write-Host "MISSING: $exe"; exit 2 }

$cs = @'
using System;
using System.Text;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

public static class Shot
{
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassNameW(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr h, StringBuilder sb, int n);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }

    public static IntPtr FindMain(uint pid)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            uint p; GetWindowThreadProcessId(h, out p);
            if (p != pid || !IsWindowVisible(h)) return true;
            var sb = new StringBuilder(256); GetClassNameW(h, sb, 256);
            if (sb.ToString().StartsWith("Afx:") || sb.ToString() == "#32770")
            { found = h; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public static string Info(IntPtr h)
    {
        var c = new StringBuilder(256); GetClassNameW(h, c, 256);
        var t = new StringBuilder(256); GetWindowTextW(h, t, 256);
        RECT r; GetClientRect(h, out r);
        return string.Format("class='{0}' title='{1}' client={2}x{3}", c, t, r.Right - r.Left, r.Bottom - r.Top);
    }

    public static bool Save(IntPtr hwnd, string path)
    {
        RECT r; GetClientRect(hwnd, out r);
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (w <= 0 || h <= 0) return false;
        IntPtr dcScreen = GetDC(IntPtr.Zero);
        IntPtr dcMem = CreateCompatibleDC(dcScreen);
        IntPtr bmp = CreateCompatibleBitmap(dcScreen, w, h);
        IntPtr old = SelectObject(dcMem, bmp);
        bool ok = PrintWindow(hwnd, dcMem, 1 /*PW_CLIENTONLY*/);
        SelectObject(dcMem, old);
        try { using (Image img = Image.FromHbitmap(bmp)) { img.Save(path, ImageFormat.Png); } }
        catch { ok = false; }
        DeleteObject(bmp); DeleteDC(dcMem); ReleaseDC(IntPtr.Zero, dcScreen);
        return ok;
    }
}
'@
if (-not ('Shot' -as [type])) { Add-Type -TypeDefinition $cs -Language CSharp -ReferencedAssemblies System.Drawing }

$t0 = Get-Date
$p = Start-Process -FilePath $exe -WorkingDirectory $game -PassThru
Write-Host ("start {0} pid={1} (FullIntro={2})" -f $Exe, $p.Id, [bool]$FullIntro)
$hwnd = Wait-GameTitle -ProcessId $p.Id -LogPath $log -FullIntro:$FullIntro
$titleAt = Get-Date
if ($hwnd -eq [IntPtr]::Zero) {
    Write-Host "no window (exited=$($p.HasExited))"
} else {
    Write-Host ("window: " + [Shot]::Info($hwnd))
    Write-Host ("title ready at {0:N1}s" -f ($titleAt - $t0).TotalSeconds)
    $base = if ($FullIntro) { $t0 } else { $titleAt }   # 跳片头时 AtSec 从标题算起
    $secs = @($AtSec -split ',' | ForEach-Object { [int]$_.Trim() } | Where-Object { $_ -ge 0 } | Sort-Object -Unique)
    foreach ($s in $secs) {
        while (((Get-Date) - $base).TotalSeconds -lt $s -and -not $p.HasExited) { Start-Sleep -Milliseconds 100 }
        if ($p.HasExited) { Write-Host ("exited before {0}s" -f $s); break }
        $name = [IO.Path]::GetFileNameWithoutExtension($Exe)
        $file = Join-Path $OutDir ("{0}-{1:d2}s.png" -f $name, $s)
        $ok = [Shot]::Save($hwnd, $file)
        Write-Host ("shot t=+{0,5:N1}s ok={1} -> {2}" -f ((Get-Date)-$base).TotalSeconds, $ok, $file)
    }
}

if (-not $p.HasExited) { try { $p.Kill() } catch { } }
Start-Sleep -Milliseconds 500
Write-Host ("done. exited={0}" -f $p.HasExited)
exit 0