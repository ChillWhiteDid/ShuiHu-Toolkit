<#
  window-test.ps1 - 验证「普通可拖动窗口」模式（border=1）

  检查：
    1) 窗口有 WS_CAPTION/WS_THICKFRAME（可拖动、可缩放），出现在任务栏
    2) 初始客户区 = 640*scale x 480*scale，位置在主屏工作区居中（不是 (0,0)）
    3) 程序化移动窗口到 (150,100) 后不会被中间层拽回
    4) 缩小窗口到 ~900x700 后仍保持（可缩放）：中间层只放行「用户拖边框」，
       程序化 SetWindowPos 会被钉回 640*scale×480*scale，所以这里投
       WM_ENTERSIZEMOVE/WM_EXITSIZEMOVE 模拟用户拖拽
    5) 在 letterbox 坐标系里点「新遊戲」，应进入建角界面（验证鼠标映射跟随绘制矩形）
    6) 截 DPI-aware 客户区截图

  用法：powershell -NoProfile -ExecutionPolicy Bypass -File tools\window-test.ps1
        （默认用真实右键跳过片头，约 20s 到标题；要测自然片头加 -FullIntro）
#>
[CmdletBinding()]
param(
    [string]$Exe = '',
    [int]   $ReadySec = 0,          # 已废弃（保留兼容）；片头由 -FullIntro 控制
    [string]$Shot = '',
    [switch]$KeepRunning,
    [switch]$FullIntro              # 不跳过片头（自然播放，约 130s）
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$game = Join-Path $root 'out\game'
$log  = Join-Path $root 'bin\shim.log'
if (-not $Shot) { $Shot = Join-Path $root 'out\shots\border-window.png' }
# exe 选择（与 start-game / smoke 一致）：优先 ShuiHu_org.exe → 由 ShuiHu.org 复制 → ShuiHu.exe
if (-not $Exe) {
    $orgP  = Join-Path $game 'ShuiHu_org.exe'
    $origP = Join-Path $game 'ShuiHu.org'
    $plainP = Join-Path $game 'ShuiHu.exe'
    if (Test-Path -LiteralPath $orgP) { $Exe = 'ShuiHu_org.exe' }
    elseif (Test-Path -LiteralPath $origP) { Copy-Item -LiteralPath $origP -Destination $orgP -Force; $Exe = 'ShuiHu_org.exe' }
    elseif (Test-Path -LiteralPath $plainP) { $Exe = 'ShuiHu.exe' }
    else { throw ('找不到 ShuiHu_org.exe / ShuiHu.org / ShuiHu.exe: ' + $game) }
}
# 默认用真实右键跳过片头（见 tools\intro-skip.ps1）
. (Join-Path $root 'tools\intro-skip.ps1')

$cs = @'
using System;
using System.Runtime.InteropServices;
using System.Drawing;
using System.Drawing.Imaging;
public static class WT {
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
    [DllImport("user32.dll")] public static extern long GetWindowLongW(IntPtr h, int i);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr h);
    public struct RECT { public int Left, Top, Right, Bottom; }

    public static string Info(IntPtr h) {
        SetThreadDpiAwarenessContext((IntPtr)(-4));
        RECT c, w; GetClientRect(h, out c); GetWindowRect(h, out w);
        long st = GetWindowLongW(h, -16);          /* GWL_STYLE */
        bool cap = (st & 0x00C00000L) == 0x00C00000L;   /* WS_CAPTION */
        bool thick = (st & 0x00040000L) != 0;           /* WS_THICKFRAME */
        bool sysmenu = (st & 0x00080000L) != 0;
        return string.Format("client={0}x{1} win=({2},{3})-({4},{5}) style=0x{6:X8} caption={7} thick={8} sysmenu={9}",
            c.Right, c.Bottom, w.Left, w.Top, w.Right, w.Bottom, st, cap, thick, sysmenu);
    }

    public static string Move(IntPtr h, int x, int y) {
        SetThreadDpiAwarenessContext((IntPtr)(-4));
        SetWindowPos(h, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004);  /* NOSIZE|NOZORDER */
        System.Threading.Thread.Sleep(300);
        RECT w; GetWindowRect(h, out w);
        return "after move win=(" + w.Left + "," + w.Top + ")-(" + w.Right + "," + w.Bottom + ")";
    }

    public static string Resize(IntPtr h, int cw, int ch) {
        SetThreadDpiAwarenessContext((IntPtr)(-4));
        RECT w; GetWindowRect(h, out w);
        long st = GetWindowLongW(h, -16);
        /* 中间层对「有边框模式」的尺寸策略：
             - 用户拖边框（WM_ENTERSIZEMOVE..WM_EXITSIZEMOVE 之间）→ 放行，呈现按 letterbox 自适应；
             - 其它程序化 SetWindowPos → 钉回 640*scale x 480*scale（防止游戏自己把窗口改小）。
           所以测试模拟「用户拖拽」：先投 WM_ENTERSIZEMOVE，改尺寸，再投 WM_EXITSIZEMOVE。 */
        PostMessageW(h, 0x0231 /* WM_ENTERSIZEMOVE */, IntPtr.Zero, IntPtr.Zero);
        System.Threading.Thread.Sleep(120);
        /* 简单法：先设成目标客户区 + 估算边框（caption ~31px, border ~8px） */
        int ww = cw + 16, wh = ch + 39;
        SetWindowPos(h, IntPtr.Zero, w.Left, w.Top, ww, wh, 0x0004);  /* NOZORDER */
        System.Threading.Thread.Sleep(400);
        PostMessageW(h, 0x0232 /* WM_EXITSIZEMOVE */, IntPtr.Zero, IntPtr.Zero);
        System.Threading.Thread.Sleep(300);
        RECT c; GetClientRect(h, out c);
        return "resized client=" + c.Right + "x" + c.Bottom + " style=0x" + st.ToString("X8");
    }

    public static string Grab(IntPtr h, string path) {
        SetThreadDpiAwarenessContext((IntPtr)(-4));
        RECT c; GetClientRect(h, out c);
        int w = c.Right - c.Left, hh = c.Bottom - c.Top;
        if (w <= 0 || hh <= 0) return "bad rect";
        using (var bmp = new Bitmap(w, hh, PixelFormat.Format32bppArgb)) {
            using (var g = Graphics.FromImage(bmp)) {
                IntPtr hdc = g.GetHdc();
                bool ok = PrintWindow(h, hdc, 2);
                g.ReleaseHdc(hdc);
                if (!ok) return "PrintWindow false";
            }
            bmp.Save(path, ImageFormat.Png);
        }
        return w + "x" + hh;
    }
}
'@
if (-not ('WT' -as [type])) { Add-Type -TypeDefinition $cs -ReferencedAssemblies System.Drawing -Language CSharp }

Get-Process -Name 'ShuiHu*','_inmmserv' -ErrorAction SilentlyContinue | ForEach-Object { try { $_.Kill() } catch { } }
Start-Sleep -Milliseconds 400
if (Test-Path -LiteralPath $log) { Remove-Item -LiteralPath $log -Force }

$exe = Join-Path $game $Exe
$t0 = Get-Date
$p = Start-Process -FilePath $exe -WorkingDirectory $game -PassThru
Write-Host ("start pid={0} (FullIntro={1}) ..." -f $p.Id, [bool]$FullIntro)
$hwnd = Wait-GameTitle -ProcessId $p.Id -LogPath $log -FullIntro:$FullIntro
if ($hwnd -eq [IntPtr]::Zero) { Write-Host 'no window'; exit 2 }
if ($p.HasExited) { Write-Host 'exited early'; exit 3 }
Write-Host ("title ready at {0:N1}s, NonBlack={1:P0}" -f ((Get-Date) - $t0).TotalSeconds, (Get-ScreenNonBlack -Hwnd $hwnd))

Write-Host ("window=0x{0:X}" -f [int64]$hwnd)
Write-Host ("1) 初始: " + [WT]::Info($hwnd))
Write-Host ("2) 移动: " + [WT]::Move($hwnd, 150, 100))
Start-Sleep -Seconds 1
Write-Host ("3) 移动后: " + [WT]::Info($hwnd))
Write-Host ("4) 缩放: " + [WT]::Resize($hwnd, 900, 700))
Start-Sleep -Seconds 1
Write-Host ("5) 缩放后: " + [WT]::Info($hwnd))

# letterbox：900x700 客户区，scale 降到 1 -> 绘制矩形 640x480 居中 (130,110)
# 游戏坐标 (320,199) -> 客户区 (130+320, 110+199)
Click-ClientPixel -Hwnd $hwnd -Px 450 -Py 309 -Times 2
Write-Host "6) 点新遊戲: real click client(450,309) x2"
Start-Sleep -Seconds 3
$shot = [WT]::Grab($hwnd, $Shot)
Write-Host ("7) 截图: {0} -> {1}" -f $Shot, $shot)

Write-Host '--- shim.log 窗口/输入行 ---'
if (Test-Path -LiteralPath $log) {
    Get-Content -LiteralPath $log -Encoding Default | Select-String -Pattern 'window:|input:' | ForEach-Object { Write-Host $_.Line }
}
Write-Host ("alive={0}" -f (-not $p.HasExited))
if (-not $KeepRunning -and -not $p.HasExited) { try { $p.Kill() } catch { } }
exit 0