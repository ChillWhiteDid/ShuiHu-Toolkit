<#
  intro-skip.ps1 - 用「真实右键」跳过游戏启动动画（被其它测试脚本 dot-source）

  为什么不用 bin\shim.ini 的 skip_intro=1：
    它靠注入 0xF10C/0xF10D 打断片头，实测会打断 MCI 的 AVI 播放、游戏卡在资源加载，
    且之后鼠标输入不可靠（见 doc\shim\中间层说明.md §8.3）。只适合不需要点按钮的极端场景。
  本脚本改用「真实鼠标右键」：游戏自己会把 WM_RBUTTONDOWN 变成 0xF10D 去跳过 FLC/AVI，
  不经过中间层注入，实测到标题约 25s（自然播放约 126s），且左键点击仍然正常。

  用法（dot-source）：
    . (Join-Path $root 'tools\intro-skip.ps1')
    $hwnd = Wait-GameTitle -ProcessId $p.Id -LogPath $log            # 默认跳过片头
    $hwnd = Wait-GameTitle -ProcessId $p.Id -LogPath $log -FullIntro # 不跳过：等自然片头播完
#>

if (-not ('ShuiHuIntroSkip' -as [type])) {
    $cs = @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
public static class ShuiHuIntroSkip {
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint dx, uint dy, uint d, IntPtr e);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    public struct RECT { public int Left, Top, Right, Bottom; }
    public struct POINT { public int X, Y; }
    const uint RDOWN = 0x0008, RUP = 0x0010, LDOWN = 0x0002, LUP = 0x0004;
    static void Dpi() { SetThreadDpiAwarenessContext((IntPtr)(-4)); }
    static POINT Screen(IntPtr h, int cx, int cy) {
        RECT r; GetClientRect(h, out r);
        POINT p = new POINT();
        p.X = (r.Right > 0) ? cx * r.Right / 640 : cx;
        p.Y = (r.Bottom > 0) ? cy * r.Bottom / 480 : cy;
        ClientToScreen(h, ref p);
        return p;
    }
    // 在「客户区像素坐标」处点一次真实左键（px,py 相对客户区左上角）
    public static bool LeftClickPx(IntPtr h, int px, int py) {
        Dpi();
        // 先让游戏自己的光标变量跟到位（它用 WM_MOUSEMOVE 更新，非前台时真实移动可能收不到）
        PostMessageW(h, 0x0200, IntPtr.Zero, (IntPtr)((py << 16) | (px & 0xFFFF)));
        System.Threading.Thread.Sleep(40);
        POINT sp = new POINT(); sp.X = px; sp.Y = py;
        if (!ClientToScreen(h, ref sp)) return false;
        if (!SetCursorPos(sp.X, sp.Y)) return false;
        System.Threading.Thread.Sleep(40);
        mouse_event(LDOWN, 0, 0, 0, IntPtr.Zero);
        System.Threading.Thread.Sleep(50);
        mouse_event(LUP, 0, 0, 0, IntPtr.Zero);
        return true;
    }

    // 自动化测试时把游戏窗口带到最前：新启动的游戏未必能抢到前台，真实鼠标点击会落到其它窗口。
    public static void BringToFront(IntPtr h) {
        Dpi();
        ShowWindow(h, 9); // SW_RESTORE
        SetForegroundWindow(h);
        SetWindowPos(h, (IntPtr)(-1), 0, 0, 0, 0, 0x43); // HWND_TOPMOST, NOMOVE|NOSIZE|SHOWWINDOW
    }

    // 在「游戏逻辑坐标」处点一次真实左键（gx,gy 按 640x480 计；按客户区大小等比映射）
    public static bool LeftClick(IntPtr h, int gx, int gy) {
        Dpi();
        RECT r; GetClientRect(h, out r);
        int px = (r.Right > 0) ? gx * r.Right / 640 : gx;
        int py = (r.Bottom > 0) ? gy * r.Bottom / 480 : gy;
        return LeftClickPx(h, px, py);
    }

    // 用 PrintWindow 抓客户区，返回「非黑像素占比」（判断是否已离开黑屏、进入标题/关卡）
    public static double NonBlack(IntPtr h) {
        Dpi();
        RECT r; GetClientRect(h, out r);
        int w = r.Right - r.Left, ht = r.Bottom - r.Top;
        if (w <= 0 || ht <= 0) return -1;
        using (var bmp = new Bitmap(w, ht, PixelFormat.Format32bppArgb)) {
            using (var g = Graphics.FromImage(bmp)) {
                IntPtr hdc = g.GetHdc();
                PrintWindow(h, hdc, 2);
                g.ReleaseHdc(hdc);
            }
            int hit = 0, total = 0;
            for (int y = 0; y < ht; y += 8)
                for (int x = 0; x < w; x += 8) {
                    Color c = bmp.GetPixel(x, y); total++;
                    if (c.R + c.G + c.B > 90) hit++;
                }
            return total == 0 ? 0 : (double)hit / total;
        }
    }

    // 在「游戏逻辑坐标」处点一次真实右键（gx,gy 按 640x480 计）
    public static bool RightClick(IntPtr h, int gx, int gy) {
        Dpi();
        POINT p = Screen(h, gx, gy);
        if (!SetCursorPos(p.X, p.Y)) return false;
        System.Threading.Thread.Sleep(40);
        mouse_event(RDOWN, 0, 0, 0, IntPtr.Zero);
        System.Threading.Thread.Sleep(40);
        mouse_event(RUP, 0, 0, 0, IntPtr.Zero);
        return true;
    }
}
'@
    Add-Type -TypeDefinition $cs -Language CSharp -ReferencedAssemblies System.Drawing
}

function Wait-GameTitle {
    <#
      等游戏窗口出现，然后（默认）用真实右键把 FLC + AVI 片头跳过，返回窗口句柄。
      跳过判据：shim.log 先出现 avi_active=1、再出现 avi_active=0（AVI 被跳过/播完）。
      之后还要等约 14s 让游戏加载 11 个资源、进入标题画面。
    #>
    param(
        [Parameter(Mandatory = $true)][int]$ProcessId,
        [Parameter(Mandatory = $true)][string]$LogPath,
        [switch]$FullIntro,
        [int]$WindowTimeoutSec = 30,
        [int]$MaxRightClicks = 16,
        [int]$ClickIntervalMs = 700,
        [int]$AfterIntroWaitSec = 14
    )
    $t0 = Get-Date
    $hwnd = [IntPtr]::Zero
    while (((Get-Date) - $t0).TotalSeconds -lt $WindowTimeoutSec -and $hwnd -eq [IntPtr]::Zero) {
        Start-Sleep -Milliseconds 200
        $q = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
        if (-not $q) { break }
        $q.Refresh()
        if ($q.MainWindowHandle -ne 0) { $hwnd = $q.MainWindowHandle }
    }
    if ($hwnd -eq [IntPtr]::Zero) { return [IntPtr]::Zero }
    [ShuiHuIntroSkip]::BringToFront($hwnd)

    if ($FullIntro) {
        # 不跳过：等自然片头（AVI 结束）+ 资源加载
        $seenAvi = $false
        while (((Get-Date) - $t0).TotalSeconds -lt 200) {
            Start-Sleep -Milliseconds 500
            $q = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
            if (-not $q) { break }
            if (Test-Path -LiteralPath $LogPath) {
                $lg = Get-Content -LiteralPath $LogPath -Raw -Encoding Default
                $iA = $lg.IndexOf('avi_active=1')
                if ($iA -ge 0) {
                    $seenAvi = $true
                    $iB = $lg.IndexOf('avi_active=0', $iA)
                    if ($iB -gt $iA) { break }   # 必须是 AVI 开始之后的那条 avi_active=0
                }
            }
        }
        Start-Sleep -Seconds $AfterIntroWaitSec
        return $hwnd
    }

    # 默认：真实右键连点跳过 FLC / AVI
    $seenAvi = $false
    for ($i = 0; $i -lt $MaxRightClicks; $i++) {
        $q = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
        if (-not $q) { break }
        [void][ShuiHuIntroSkip]::RightClick($hwnd, 320, 240)
        Start-Sleep -Milliseconds $ClickIntervalMs
        if (Test-Path -LiteralPath $LogPath) {
            $lg = Get-Content -LiteralPath $LogPath -Raw -Encoding Default
            $iA = $lg.IndexOf('avi_active=1')
            if ($iA -ge 0) {
                $seenAvi = $true
                $iB = $lg.IndexOf('avi_active=0', $iA)
                if ($iB -gt $iA) { break }
            }
        }
    }
    if ($seenAvi) { Start-Sleep -Seconds $AfterIntroWaitSec }
    return $hwnd
}

# 取窗口当前画面「非黑像素占比」（0.0–1.0；-1 = 取不到）
function Get-ScreenNonBlack {
    param([Parameter(Mandatory = $true)][IntPtr]$Hwnd)
    if ($Hwnd -eq [IntPtr]::Zero) { return -1 }
    return [ShuiHuIntroSkip]::NonBlack($Hwnd)
}

# 用「真实鼠标」点一次 / 多次左键（默认 2 次，菜单常常要先悬停再点）
function Click-GameButton {
    param(
        [Parameter(Mandatory = $true)][IntPtr]$Hwnd,
        [Parameter(Mandatory = $true)][int]$Gx,
        [Parameter(Mandatory = $true)][int]$Gy,
        [int]$Times = 2,
        [int]$IntervalMs = 350
    )
    for ($i = 0; $i -lt $Times; $i++) {
        if ($i -gt 0) { Start-Sleep -Milliseconds $IntervalMs }
        [void][ShuiHuIntroSkip]::LeftClick($Hwnd, $Gx, $Gy)
    }
}

# 用「真实鼠标」在客户区像素坐标处点击（letterbox/缩放过时用这个，坐标就是 PrintWindow 截图里的像素）
function Click-ClientPixel {
    param(
        [Parameter(Mandatory = $true)][IntPtr]$Hwnd,
        [Parameter(Mandatory = $true)][int]$Px,
        [Parameter(Mandatory = $true)][int]$Py,
        [int]$Times = 2,
        [int]$IntervalMs = 350
    )
    for ($i = 0; $i -lt $Times; $i++) {
        if ($i -gt 0) { Start-Sleep -Milliseconds $IntervalMs }
        [void][ShuiHuIntroSkip]::LeftClickPx($Hwnd, $Px, $Py)
    }
}
