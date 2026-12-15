/*
 * probe.c - DirectDraw 能力探针（不启动游戏本体）
 *
 * 目的：把「为什么原版在 Win11 上画不出来」从推断变成实测。
 * 复刻游戏 ShuiHu.exe 的调用序列（VA 0x423B40 / 0x423C30 / 0x423E00 / 0x4244A0）：
 *   CoCreateInstance(CLSID_DirectDraw, IID_IDirectDraw2)
 *   -> Initialize(NULL) -> SetCooperativeLevel(hwnd, 0x11=EXCLUSIVE|FULLSCREEN)
 *   -> SetDisplayMode(640,480,8) -> CreateSurface(PRIMARY)
 *   -> Lock / memset / Unlock -> SetDisplayMode(320,240,24) -> RestoreDisplayMode
 * 每一步打印 HRESULT、pitch、bpp，用来判断失败点与「8bpp 模式是否根本不存在」。
 *
 * 构建：build\build-probe.bat（MinGW i686）
 * 运行：直接双击或 probe.exe > result.txt
 */

#define WIN32_LEAN_AND_MEAN
#define COBJMACROS
#include <windows.h>
#include <ddraw.h>
#include <stdio.h>
#include <stdarg.h>

/* 自己定义 GUID，避免依赖 dxguid.lib */
static const GUID MY_CLSID_DirectDraw = { 0xD7B70EE0, 0x4340, 0x11CF, { 0xB0, 0x63, 0x00, 0x20, 0xAF, 0xC2, 0xCD, 0x35 } };
static const GUID MY_IID_IDirectDraw = { 0x6C14DB80, 0xA733, 0x11CE, { 0xA5, 0x21, 0x00, 0x20, 0xAF, 0x0B, 0xE5, 0x60 } };
static const GUID MY_IID_IDirectDraw2 = { 0xB3A6F3E0, 0x2B43, 0x11CF, { 0xA2, 0xDE, 0x00, 0xAA, 0x00, 0xB9, 0x33, 0x56 } };

static FILE *g_log = NULL;

static void P(const char *fmt, ...)
{
    va_list ap;
    va_start(ap, fmt);
    vprintf(fmt, ap);
    va_end(ap);
    if (g_log) { va_start(ap, fmt); vfprintf(g_log, fmt, ap); va_end(ap); fflush(g_log); }
}

static const char *hr_name(HRESULT hr)
{
    switch (hr) {
    case DD_OK: return "DD_OK";
    case E_NOINTERFACE: return "E_NOINTERFACE";
    case E_FAIL: return "E_FAIL";
    case REGDB_E_CLASSNOTREG: return "REGDB_E_CLASSNOTREG";
#ifdef DDERR_ALREADYINITIALIZED
    case DDERR_ALREADYINITIALIZED: return "DDERR_ALREADYINITIALIZED";
#endif
#ifdef DDERR_INVALIDPARAMS
    case DDERR_INVALIDPARAMS: return "DDERR_INVALIDPARAMS";
#endif
#ifdef DDERR_INVALIDMODE
    case DDERR_INVALIDMODE: return "DDERR_INVALIDMODE";
#endif
#ifdef DDERR_NOEXCLUSIVEMODE
    case DDERR_NOEXCLUSIVEMODE: return "DDERR_NOEXCLUSIVEMODE";
#endif
#ifdef DDERR_UNSUPPORTED
    case DDERR_UNSUPPORTED: return "DDERR_UNSUPPORTED";
#endif
#ifdef DDERR_UNSUPPORTEDMODE
    case DDERR_UNSUPPORTEDMODE: return "DDERR_UNSUPPORTEDMODE";
#endif
#ifdef DDERR_SURFACELOST
    case DDERR_SURFACELOST: return "DDERR_SURFACELOST";
#endif
#ifdef DDERR_INVALIDRECT
    case DDERR_INVALIDRECT: return "DDERR_INVALIDRECT";
#endif
#ifdef DDERR_CURRENTLYNOTAVAIL
    case DDERR_CURRENTLYNOTAVAIL: return "DDERR_CURRENTLYNOTAVAIL";
#endif
    default: return "?";
    }
}

static void line(const char *what, HRESULT hr)
{
    P("%-42s hr=0x%08lX  %-24s %s\n", what, (unsigned long)hr, hr_name(hr),
      SUCCEEDED(hr) ? "OK" : (hr == DDERR_SURFACELOST ? "SURFACELOST" : "FAIL"));
}

/* EnumDisplayModes 回调：按位深计数 */
static HRESULT CALLBACK enum_cb(LPDDSURFACEDESC d, LPVOID ctx)
{
    int *n = (int *)ctx;
    if (d && d->ddpfPixelFormat.dwRGBBitCount == 8)  n[0]++;
    if (d && d->ddpfPixelFormat.dwRGBBitCount == 16) n[1]++;
    if (d && d->ddpfPixelFormat.dwRGBBitCount == 24) n[2]++;
    if (d && d->ddpfPixelFormat.dwRGBBitCount == 32) n[3]++;
    return DDENUMRET_OK;
}

int main(void)
{
    HINSTANCE hInst = GetModuleHandleA(NULL);
    WNDCLASSA wc;
    HWND hwnd;
    IDirectDraw2 *dd = NULL;
    IDirectDrawSurface *surf = NULL;
    HRESULT hr;
    int counts[4] = { 0, 0, 0, 0 };
    int sx0, sy0, sx1, sy1;

    sx0 = GetSystemMetrics(SM_CXSCREEN); sy0 = GetSystemMetrics(SM_CYSCREEN);

    ZeroMemory(&wc, sizeof(wc));
    wc.lpfnWndProc = DefWindowProcA;
    wc.hInstance = hInst;
    wc.lpszClassName = "ProbeDD";
    RegisterClassA(&wc);
    hwnd = CreateWindowExA(0, "ProbeDD", "DD Probe", WS_POPUP | WS_VISIBLE, 0, 0, 640, 480, NULL, NULL, hInst, NULL);
    ShowWindow(hwnd, SW_SHOW);
    UpdateWindow(hwnd);

    P("=== DirectDraw probe ===\n");
    P("exe            : %s\n", "probe.exe");
    P("screen before  : %dx%d\n", sx0, sy0);
    P("hwnd           : 0x%08lX\n", (unsigned long)(ULONG_PTR)hwnd);

    /* 1) 按游戏要的 IID_IDirectDraw2 创建 */
    hr = CoCreateInstance(&MY_CLSID_DirectDraw, NULL, CLSCTX_ALL, &MY_IID_IDirectDraw2, (void **)&dd);
    line("CoCreateInstance(IID_IDirectDraw2)", hr);
    if (FAILED(hr) || !dd) {
        hr = CoCreateInstance(&MY_CLSID_DirectDraw, NULL, CLSCTX_ALL, &MY_IID_IDirectDraw, (void **)&dd);
        line("  retry CoCreateInstance(IDirectDraw)", hr);
    }
    if (FAILED(hr) || !dd) { P("ABORT: no IDirectDraw\n"); if (g_log) fclose(g_log); return 2; }

    /* 2) Initialize(NULL) —— COM 创建的 DDraw 必须调用一次 */
    hr = IDirectDraw2_Initialize(dd, NULL);
    line("Initialize(NULL)", hr);

    /* 3) SetCooperativeLevel(hwnd, EXCLUSIVE|FULLSCREEN = 0x11) */
    hr = IDirectDraw2_SetCooperativeLevel(dd, hwnd, DDSCL_EXCLUSIVE | DDSCL_FULLSCREEN);
    line("SetCooperativeLevel(0x11)", hr);

    /* 4) 枚举模式（判断 8bpp 模式是否存在） */
    hr = IDirectDraw2_EnumDisplayModes(dd, 0, NULL, counts, enum_cb);
    line("EnumDisplayModes", hr);
    P("  modes: 8bpp=%d 16bpp=%d 24bpp=%d 32bpp=%d\n", counts[0], counts[1], counts[2], counts[3]);

    /* 5) SetDisplayMode(640,480,8) —— 游戏的第一步关键调用 */
    hr = IDirectDraw2_SetDisplayMode(dd, 640, 480, 8, 0, 0);
    line("SetDisplayMode(640,480,8)", hr);

    {
        DDSURFACEDESC dm;
        ZeroMemory(&dm, sizeof(dm)); dm.dwSize = sizeof(dm);
        hr = IDirectDraw2_GetDisplayMode(dd, &dm);
        line("GetDisplayMode(after 8bpp)", hr);
        if (SUCCEEDED(hr)) P("  current mode: %lux%lux%lu\n",
            (unsigned long)dm.dwWidth, (unsigned long)dm.dwHeight, (unsigned long)dm.ddpfPixelFormat.dwRGBBitCount);
    }

    /* 6) 主表面 */
    {
        DDSURFACEDESC ddsd;
        ZeroMemory(&ddsd, sizeof(ddsd));
        ddsd.dwSize = sizeof(ddsd);
        ddsd.dwFlags = DDSD_CAPS;
        ddsd.ddsCaps.dwCaps = DDSCAPS_PRIMARYSURFACE;
        hr = IDirectDraw2_CreateSurface(dd, &ddsd, &surf, NULL);
        line("CreateSurface(PRIMARY)", hr);
        P("  dwSize used = 0x%lX (game uses 0x6C)\n", (unsigned long)sizeof(ddsd));
    }

    /* 7) Lock / memset / Unlock —— 游戏每帧的上屏方式 */
    if (surf) {
        DDSURFACEDESC lk;
        ZeroMemory(&lk, sizeof(lk)); lk.dwSize = sizeof(lk);
        hr = IDirectDrawSurface_Lock(surf, NULL, &lk, DDLOCK_WAIT, NULL);
        line("Lock(NULL, DDLOCK_WAIT)", hr);
        if (SUCCEEDED(hr)) {
            P("  lpSurface=0x%08lX pitch=%ld w=%lu h=%lu bpp=%lu\n",
              (unsigned long)(ULONG_PTR)lk.lpSurface,
              (long)lk.lPitch, (unsigned long)lk.dwWidth, (unsigned long)lk.dwHeight,
              (unsigned long)lk.ddpfPixelFormat.dwRGBBitCount);
            if (lk.lpSurface) { memset(lk.lpSurface, 0, 640 * 480); P("  memset 640x480 OK\n"); }
            hr = IDirectDrawSurface_Unlock(surf, NULL);
            line("Unlock", hr);
        }
    }

    /* 8) AVI 分支：320x240x24 */
    hr = IDirectDraw2_SetDisplayMode(dd, 320, 240, 24, 0, 0);
    line("SetDisplayMode(320,240,24)", hr);

    /* 9) 回 640x480x8 并还原 */
    hr = IDirectDraw2_SetDisplayMode(dd, 640, 480, 8, 0, 0);
    line("SetDisplayMode(640,480,8) again", hr);
    hr = IDirectDraw2_RestoreDisplayMode(dd);
    line("RestoreDisplayMode", hr);

    if (surf) { IDirectDrawSurface_Release(surf); surf = NULL; }
    if (dd)   { IDirectDraw2_Release(dd); dd = NULL; }

    sx1 = GetSystemMetrics(SM_CXSCREEN); sy1 = GetSystemMetrics(SM_CYSCREEN);
    P("screen after   : %dx%d\n", sx1, sy1);
    P("=== done ===\n");
    DestroyWindow(hwnd);
    if (g_log) { fclose(g_log); g_log = NULL; }
    return 0;
}