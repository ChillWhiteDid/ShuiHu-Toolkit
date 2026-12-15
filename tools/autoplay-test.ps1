<#
  autoplay-test.ps1 - 纯中间层端到端验收：标题 → 新遊戲 → 建角输名 → 確定 → 第一关

  ⚠ 已知失效（2026-11-27）：本脚本用 PostMessage 注入点击，而 `bin\shim.ini` 的
     `mouse_inject` 自 2026-11-26 起默认 0（鼠标交回游戏原生处理）→ 合成点击不再生效，
     脚本只能到「建角」并输名，「確定」进不了第一关。第一关证据以 `out\shots\level1-loaded.png`
     为准（人工实测）。重写方案：用 `tools\intro-skip.ps1` 的真实鼠标点击（Click-GameButton）。

  只用窗口消息（中间层自己会把它们翻译成游戏输入事件），不依赖 Frida：
    - WM_LBUTTONDOWN 点「新遊戲」/「確定」
    - WM_CHAR 输入角色名
  然后 DPI-aware 截窗口图，并检查 shim.log 的 input 行与帧导出。

  用法（⚠ 当前只能到建角，见上）：
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\autoplay-test.ps1
    powershell ... -File tools\autoplay-test.ps1 -PlayerName "AB" -Shot out\tmp\autoplay-level.png
#>
[CmdletBinding()]
param(
    [string]$Exe = '',
    [int]   $ReadySec = 118,
    [string]$PlayerName = 'AB',
    [string]$Shot = '',
    [switch]$KeepRunning
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$game = Join-Path $root 'out\game'
# exe 选择（用户要求）：优先 ShuiHu_org.exe（原版）；没有就由 ShuiHu.org 复制；再没有用 ShuiHu.exe
if (-not $Exe) {
    $orgP  = Join-Path $game 'ShuiHu_org.exe'
    $origP = Join-Path $game 'ShuiHu.org'
    $plainP = Join-Path $game 'ShuiHu.exe'
    if (Test-Path -LiteralPath $orgP) { $Exe = 'ShuiHu_org.exe' }
    elseif (Test-Path -LiteralPath $origP) { Copy-Item -LiteralPath $origP -Destination $orgP -Force; $Exe = 'ShuiHu_org.exe' }
    elseif (Test-Path -LiteralPath $plainP) { $Exe = 'ShuiHu.exe' }
    else { throw ('找不到 ShuiHu_org.exe / ShuiHu.org / ShuiHu.exe: ' + $game) }
}
$log  = Join-Path $root 'bin\shim.log'
$dumpDir = Join-Path $root 'bin\dump'
if (-not $Shot) { $Shot = Join-Path $root 'out\tmp\autoplay-level.png' }

$cs = @'
using System;
using System.Runtime.InteropServices;
using System.Drawing;
using System.Drawing.Imaging;
public static class AP {
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    public struct RECT { public int Left, Top, Right, Bottom; }

    static void Dpi() { SetThreadDpiAwarenessContext((IntPtr)(-4)); }
    static IntPtr L(int gx, int gy, RECT r) { return (IntPtr)((gy * r.Bottom / 480 << 16) | (gx * r.Right / 640)); }
    static int CX(int gx, RECT r) { return gx * r.Right / 640; }
    static int CY(int gy, RECT r) { return gy * r.Bottom / 480; }

    public static string Click(IntPtr h, int gx, int gy) {
        Dpi();
        RECT r; GetClientRect(h, out r);
        int x = CX(gx, r), y = CY(gy, r);
        PostMessageW(h, 0x0200, IntPtr.Zero, (IntPtr)((y << 16) | x));
        System.Threading.Thread.Sleep(80);
        PostMessageW(h, 0x0201, (IntPtr)1, (IntPtr)((y << 16) | x));
        System.Threading.Thread.Sleep(80);
        PostMessageW(h, 0x0202, IntPtr.Zero, (IntPtr)((y << 16) | x));
        return "click(" + x + "," + y + ")";
    }

    /* 合成点击没有真实鼠标的“悬停”阶段：多数菜单是「先选中、再点一次才生效」，
       所以自动化里补成两下（间隔 350ms）。真实鼠标不需要。 */
    public static string Click2(IntPtr h, int gx, int gy) {
        Click(h, gx, gy);
        System.Threading.Thread.Sleep(350);
        Click(h, gx, gy);
        return "click2(" + gx + "," + gy + ")";
    }

    public static void Type(IntPtr h, string s) {
        foreach (char c in s) {
            PostMessageW(h, 0x0102, (IntPtr)c, (IntPtr)1);
            System.Threading.Thread.Sleep(60);
        }
    }

    public static string RClick(IntPtr h, int gx, int gy) {
        Dpi();
        RECT r; GetClientRect(h, out r);
        int x = CX(gx, r), y = CY(gy, r);
        IntPtr lp = (IntPtr)((y << 16) | x);
        PostMessageW(h, 0x0200, IntPtr.Zero, lp);
        System.Threading.Thread.Sleep(60);
        PostMessageW(h, 0x0204, (IntPtr)2, lp);
        System.Threading.Thread.Sleep(40);
        PostMessageW(h, 0x0205, IntPtr.Zero, lp);
        return "rclick(" + x + "," + y + ")";
    }

    /* 采样窗口内容，返回「非黑像素比例」：AVI 期间中间层不呈现（黑），标题/关卡是彩色的 */
    public static double NonBlack(IntPtr h) {
        Dpi();
        RECT r; GetClientRect(h, out r);
        int w = r.Right - r.Left, hgt = r.Bottom - r.Top;
        if (w <= 0 || hgt <= 0) return 0;
        using (var bmp = new Bitmap(w, hgt, PixelFormat.Format32bppArgb)) {
            using (var g = Graphics.FromImage(bmp)) {
                IntPtr hdc = g.GetHdc();
                if (!PrintWindow(h, hdc, 2)) { g.ReleaseHdc(hdc); return 0; }
                g.ReleaseHdc(hdc);
            }
            int hit = 0, total = 0;
            for (int y = 0; y < hgt; y += 8) {
                for (int x = 0; x < w; x += 8) {
                    Color c = bmp.GetPixel(x, y);
                    total++;
                    if (c.R + c.G + c.B > 90) hit++;
                }
            }
            return total == 0 ? 0 : (double)hit / total;
        }
    }

    public static string Grab(IntPtr h, string path) {
        SetThreadDpiAwarenessContext((IntPtr)(-4));
        RECT r; GetClientRect(h, out r);
        int w = r.Right - r.Left, hgt = r.Bottom - r.Top;
        if (w <= 0 || hgt <= 0) return "bad rect";
        using (var bmp = new Bitmap(w, hgt, PixelFormat.Format32bppArgb)) {
            using (var g = Graphics.FromImage(bmp)) {
                IntPtr hdc = g.GetHdc();
                bool ok = PrintWindow(h, hdc, 2);
                g.ReleaseHdc(hdc);
                if (!ok) return "PrintWindow false";
            }
            bmp.Save(path, ImageFormat.Png);
        }
        return w + "x" + hgt;
    }
}
'@
if (-not ('AP' -as [type])) { Add-Type -TypeDefinition $cs -ReferencedAssemblies System.Drawing -Language CSharp }

Get-Process -Name 'ShuiHu*','_inmmserv' -ErrorAction SilentlyContinue | ForEach-Object { try { $_.Kill() } catch { } }
Start-Sleep -Milliseconds 400
if (Test-Path -LiteralPath $log) { Remove-Item -LiteralPath $log -Force }
if (Test-Path -LiteralPath $dumpDir) { Remove-Item -LiteralPath $dumpDir -Recurse -Force }

$exe = Join-Path $game $Exe
$psi = New-Object Diagnostics.ProcessStartInfo
$psi.FileName = $exe; $psi.WorkingDirectory = $game; $psi.UseShellExecute = $false
$t0 = Get-Date
$p = [Diagnostics.Process]::Start($psi)
Write-Host ("start {0} pid={1}; wait {2}s for title ..." -f $Exe, $p.Id, $ReadySec)

$deadline = (Get-Date).AddSeconds($ReadySec + 30)
$hwnd = [IntPtr]::Zero
while ((Get-Date) -lt $deadline -and $hwnd -eq [IntPtr]::Zero) {
    Start-Sleep -Milliseconds 250
    if ($p.HasExited) { break }
    $q = Get-Process -Id $p.Id -ErrorAction SilentlyContinue
    if ($q) { $q.Refresh(); if ($q.MainWindowHandle -ne 0) { $hwnd = $q.MainWindowHandle } }
}
if ($hwnd -eq [IntPtr]::Zero) { Write-Host 'no window'; exit 2 }

# 片头加速：右键 = 0xF10D。FLC 两下跳过，AVI 播放中再一下跳过（实测几十毫秒内切回 640×480）。
# 然后轮询窗口内容，等到「彩色画面」（标题）再继续，最多等 120s。
Write-Host '片头不跳过（实测打断片头会让后续鼠标失效）：等 AVI 自然播完再点 ...'
$sw = [Diagnostics.Stopwatch]::StartNew()
$skipStep = 0
$titleSeen = $false
while ($sw.Elapsed.TotalSeconds -lt 160) {
    if ($p.HasExited) { Write-Host 'exited during intro'; exit 3 }
    $t = $sw.Elapsed.TotalSeconds
    if ($false) {
    } elseif ($t -ge 10) {
        # 片头 AVI 结束的标志：shim.log 里出现 avi_active=0（切回 640x480x8）
        $lg = ''
        if (Test-Path -LiteralPath $log) { $lg = (Get-Content -LiteralPath $log -Encoding Default -Raw) }
        $iA = $lg.IndexOf('avi_active=1')
        $iB = -1
        if ($iA -ge 0) { $iB = $lg.IndexOf('avi_active=0', $iA) }
        if ($iA -ge 0 -and $iB -gt $iA) {
            # AVI 结束后还要加载 11 个资源（约 10s）才出标题
            Start-Sleep -Seconds 13
            $titleSeen = $true; break
        }
    }
    Start-Sleep -Milliseconds 300
}
Write-Host ("title detected={0} after {1:N1}s (NonBlack={2:P0})" -f $titleSeen, $sw.Elapsed.TotalSeconds, [AP]::NonBlack($hwnd))
if (-not $titleSeen) { Write-Host 'title not detected (片头没跳完？)'; }

Write-Host ("window=0x{0:X}" -f [int64]$hwnd)
Write-Host ("1) 新遊戲: " + [AP]::Click2($hwnd, 320, 220))
Start-Sleep -Milliseconds 1200
Write-Host ("2) 输入姓名 '{0}'" -f $PlayerName)
[AP]::Type($hwnd, $PlayerName)
Start-Sleep -Milliseconds 500
Write-Host ("3) 確定: " + [AP]::Click2($hwnd, 382, 473))
Start-Sleep -Seconds 6

$grab = [AP]::Grab($hwnd, $Shot)
Write-Host ("capture: {0} -> {1}" -f $Shot, $grab)

Write-Host '--- shim.log input lines ---'
if (Test-Path -LiteralPath $log) {
    Get-Content -LiteralPath $log -Encoding Default | Select-String -Pattern 'input:' | ForEach-Object { Write-Host $_.Line }
}
$dumps = @()
if (Test-Path -LiteralPath $dumpDir) { $dumps = @(Get-ChildItem -LiteralPath $dumpDir -Filter '*.bmp' | Select-Object -ExpandProperty Name) }
Write-Host ("dumps={0}: {1}" -f $dumps.Count, ($dumps -join ','))
Write-Host ("alive={0}" -f (-not $p.HasExited))
if (-not $KeepRunning -and -not $p.HasExited) { try { $p.Kill() } catch { } }
exit 0