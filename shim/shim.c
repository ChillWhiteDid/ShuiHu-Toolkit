/*
 * shim.c - ShuiHu Win11 Layer
 *
 * 一个 COM 层的 DirectDraw 替身：接管 CoCreateInstance(CLSID_DirectDraw, IID_IDirectDraw2)，
 * 假装 8bpp 全屏模式设置成功，把游戏 Lock/Unlock 的 640x480 索引缓冲 + 256 色调色板
 * 自己转成 32bpp 画到窗口上。
 *
 * 为什么走 COM 而不是 ddraw.dll 代理：实测游戏导入表里没有 ddraw.dll，
 * 创建 DDraw 走 CoCreateInstance（VA 0x423B40，CLSID@0x43D890 / IID@0x43D8A0）。
 *
 * 只实现游戏实际用到的 3 个接口 / 15 个方法（见 doc\中间层可行性报告.md §2.1）：
 *   IDirectDraw2      : Release, CreatePalette, CreateSurface, Initialize,
 *                       SetCooperativeLevel, SetDisplayMode
 *   IDirectDrawSurface: Release, IsLost, Restore, Lock, Unlock, SetPalette
 *   IDirectDrawPalette: Release, GetEntries, SetEntries
 * 其余槽位一律安全桩（返回 DD_OK / DDERR_UNSUPPORTED），绝不崩。
 *
 * 注入方式：install.ps1 把 HKCU\Software\Classes\CLSID\{CLSID_DirectDraw}\InprocServer32
 * 指到本 DLL。DLL 按进程名白名单生效，非白名单进程转发 system32\ddraw.dll。
 *
 * 构建：build\build-shim.bat（MinGW i686）
 */

#define WIN32_LEAN_AND_MEAN
#define CINTERFACE
#include <windows.h>
#include <ddraw.h>
#include <vfw.h>
#include <mmsystem.h>
#include <tlhelp32.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <math.h>

/* ============================ 基础 ============================ */

#define SHIM_EXPORT __declspec(dllexport)

/* 版本号：与 git tag / Release 标题保持一致（发版时改这里，见 doc\发布流程.md） */
#define SHIM_VERSION "1.0"

static const GUID kCLSID_DirectDraw = { 0xD7B70EE0, 0x4340, 0x11CF, { 0xB0, 0x63, 0x00, 0x20, 0xAF, 0xC2, 0xCD, 0x35 } };
static const GUID kIID_IDirectDraw  = { 0x6C14DB80, 0xA733, 0x11CE, { 0xA5, 0x21, 0x00, 0x20, 0xAF, 0x0B, 0xE5, 0x60 } };
static const GUID kIID_IDirectDraw2 = { 0xB3A6F3E0, 0x2B43, 0x11CF, { 0xA2, 0xDE, 0x00, 0xAA, 0x00, 0xB9, 0x33, 0x56 } };
static const GUID kIID_IDirectDrawSurface = { 0x6C14DB81, 0xA733, 0x11CE, { 0xA5, 0x21, 0x00, 0x20, 0xAF, 0x0B, 0xE5, 0x60 } };
static const GUID kIID_IClassFactory = { 0x00000001, 0x0000, 0x0000, { 0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46 } };

#define HR_OK(hr) ((HRESULT)(hr) >= 0)

/* ---------------- 日志 ---------------- */

static CRITICAL_SECTION g_cs;
static int   g_cs_init = 0;
static FILE *g_log = NULL;
static int   g_log_enabled = 1;

static void shim_log(const char *fmt, ...)
{
    if (!g_log_enabled || !g_log) return;
    if (g_cs_init) EnterCriticalSection(&g_cs);
    fprintf(g_log, "[%7lu ms] ", (unsigned long)GetTickCount());   /* 带时间戳，便于测时序（片头多久到标题） */
    { va_list a2; va_start(a2, fmt); vfprintf(g_log, fmt, a2); va_end(a2); }
    fputc('\n', g_log);
    fflush(g_log);
    if (g_cs_init) LeaveCriticalSection(&g_cs);
}

/* ---------------- 配置 ---------------- */

static DWORD g_windowed = 1;      /* 1 = 把游戏窗口改成 640x480；0 = 保持原样 */
static DWORD g_present_scale = 1; /* 整数倍放大倍率（1/2/3…） */
static DWORD g_border = 1;        /* 1 = 普通可拖动 Windows 窗口（标题栏/边框/可缩放）；0 = 无边框固定 (0,0) */
static DWORD g_inmm = 1;          /* 1 = 自动把 WINMM 导入接到同目录 _inmm.dll（有 BGM）；0 = 不接 */
static DWORD g_avi_fill = 1;      /* 1 = 片头 AVI(320x240) 铺满窗口；0 = 保持原样（左上角小图） */
static int   g_user_sizing = 0;  /* 1 = 用户正在拖边框缩放（此时不强制尺寸） */
static int   g_iat_patched = 0;   /* IAT 补丁只打一次 */
static int   g_inmm_patched = 0;  /* InMM 补丁只打一次（片头结束后） */
static HMODULE g_self_module = NULL;   /* 本 DLL 句柄（IAT 扫描时跳过自己） */
static void patch_all_modules_gdi(void);
static int   g_avi_active = 0;    /* 1 = 片头 AVI 模式（320x240x24），画面由 DrawDibDraw 直接画，present 让路 */
static DWORD g_patch_grp = 1;
static DWORD g_logic = 0;        /* 1 = load shuihu-hook.dll (logic layer, opt-in) */
static void (*g_hook_on_window)(HWND) = NULL;  /* logic layer window callback */
static DWORD g_input = 1;        /* 1 = 把窗口消息翻译成游戏输入事件（输入注入） */
static DWORD g_click_inject = 1;  /* 1 = 鼠标点击注入事件；0 = 只记录（诊断游戏自身是否处理鼠标） */
static DWORD g_rclick_inject = 0;  /* 0 = 右键交给游戏自己处理（默认）；1 = shim 额外注入 0xF10D（旧行为，会一次右键两个事件） */
static DWORD g_mouse_inject = 0;  /* 0 = 鼠标交给游戏自己处理（默认，避免一次点击变两次）；1 = 旧行为（shim 注入） */
static DWORD g_skip_intro = 0;   /* 1 = 自动快进片头（ini skip_intro，测试用） */
static DWORD g_skip_until = 0;   /* 快进截止 tick */
static DWORD g_skip_count = 0;   /* 已注入的跳过事件数（决定交替 ESC/确认） */
static DWORD g_diag = 0;         /* 1 = 每 2s 打印输入管理器/输入线程/事件句柄诊断（ini diag） */
static DWORD g_kbd_fix = 0;      /* 1 = 实验性补 Acquire（ini kbd_fix，默认 0） */
static BYTE *g_in_base = NULL;
static int   g_in_ready = 0;
/* 最近一次呈现的实际绘制矩形（客户区坐标，含 letterbox 偏移），鼠标映射用它 */
static int   g_view_dx = 0, g_view_dy = 0, g_view_dw = 0, g_view_dh = 0;
static void input_init(void);
static void input_set_cursor(int cx, int cy);
static void input_enqueue(DWORD code);
static void input_from_lparam(HWND h, LPARAM lp, int *outX, int *outY);
static void apply_border_window(HWND hwnd, int center_first);
static void view_geometry(int surface_w, int surface_h, int *pdx, int *pdy, int *pdw, int *pdh);
static void patch_gdi_iat(void);
static void patch_inmm_iat(void);

/* ---- 诊断：mci_log=1 时给 exe 的 WINMM!mciSendCommandA/mciSendStringA 打日志钩子 ----
   目的：查清游戏（原版 WINMM 路径）到底发了什么 MCI 命令、返回什么错误码，为什么不出 BGM。 */
static DWORD g_mci_log = 0;
static DWORD g_bgm = 1;   /* ini bgm=1：接管 CD-Audio MCI，优先 CD 镜像、其次 MP3、都没有则静音 */
static int g_bgm_swap = 0;      /* 1 = CD PCM 需大端→小端交换（自动检测） */
static int g_bgm_swap_cfg = -1; /* ini bgm_swap：-1=自动 0=直读 1=交换 */
static UINT (WINAPI *g_real_mciSendCommandA)(UINT id, UINT msg, DWORD_PTR p1, DWORD_PTR p2) = NULL;
static UINT (WINAPI *g_real_mciSendStringA)(LPCSTR cmd, LPSTR ret, UINT len, HWND cb) = NULL;
static void patch_mci_log_iat(void);
static UINT WINAPI shim_mciSendCommandA(UINT id, UINT msg, DWORD_PTR p1, DWORD_PTR p2);
static UINT WINAPI shim_mciSendStringA(LPCSTR cmd, LPSTR ret, UINT len, HWND cb);

/* ---- 卡死定位 watchdog（ini watchdog=1，仅诊断用）----
   每 2s 采样游戏主线程 EIP（Suspend/GetContext/Resume）并解析到模块+偏移，
   同时列出本进程顶层窗口标题（用于发现 InMM 弹出的模态错误框）。 */
static DWORD g_watchdog = 0;
static DWORD g_main_tid = 0;
static void start_watchdog(void);

/* 帧导出（截图证据） */
static DWORD g_dump = 0;
static DWORD g_dump_every = 0;
static DWORD g_dump_frames[64];
static int   g_dump_n = 0;
static char  g_dump_dir[MAX_PATH];
static char  g_dll_dir[MAX_PATH];

/* 读 DLL 同目录的 shim.ini；没有就用默认 */
static void load_config(HMODULE self)
{
    wchar_t dll[MAX_PATH], ini[MAX_PATH];
    wchar_t buf[512];
    DWORD n;

    dll[0] = 0; ini[0] = 0;
    GetModuleFileNameW(self, dll, MAX_PATH);
    lstrcpyW(ini, dll);
    { wchar_t *p = wcsrchr(ini, L'\\'); if (p) *p = 0; }
    lstrcatW(ini, L"\\shim.ini");

    n = GetPrivateProfileStringW(L"shim", L"windowed", L"1", buf, 512, ini);
    g_windowed = (n > 0 && buf[0] == L'0') ? 0 : 1;

    n = GetPrivateProfileStringW(L"shim", L"scale", L"1", buf, 512, ini);
    g_present_scale = (n > 0 && buf[0] >= L'1' && buf[0] <= L'8') ? (DWORD)(buf[0] - L'0') : 1;

    n = GetPrivateProfileStringW(L"shim", L"log", L"1", buf, 512, ini);
    g_log_enabled = (n > 0 && buf[0] == L'0') ? 0 : 1;

    n = GetPrivateProfileStringW(L"shim", L"input", L"1", buf, 512, ini);
    g_input = (n > 0 && buf[0] == L'0') ? 0 : 1;

    /* border=1（默认）：普通 Windows 窗口（标题栏可拖动、可缩放）；0：旧的无边框固定 (0,0) */
    n = GetPrivateProfileStringW(L"shim", L"border", L"1", buf, 512, ini);
    g_border = (n > 0 && buf[0] == L'0') ? 0 : 1;

    /* inmm=1（默认）：把 WINMM 导入接到同目录 _inmm.dll，恢复 BGM */
    n = GetPrivateProfileStringW(L"shim", L"inmm", L"1", buf, 512, ini);
    g_inmm = (n > 0 && buf[0] == L'0') ? 0 : 1;

    /* avi_fill=1（默认）：片头 AVI(320x240) 放大铺满窗口 */
    n = GetPrivateProfileStringW(L"shim", L"avi_fill", L"1", buf, 512, ini);
    g_avi_fill = (n > 0 && buf[0] == L'0') ? 0 : 1;

    n = GetPrivateProfileStringW(L"shim", L"patch_grp", L"1", buf, 512, ini);
    g_patch_grp = (n > 0 && buf[0] == L'0') ? 0 : 1;
    /* logic=1: load shuihu-hook.dll from this DLL's directory (logic layer, opt-in). */
    n = GetPrivateProfileStringW(L"shim", L"logic", L"0", buf, 512, ini);
    g_logic = (n > 0 && buf[0] == L'1') ? 1 : 0;
    /* rclick_inject：0=交给游戏（默认） / 1=shim 注入且转发（旧，双事件） / 2=吞原生+只注入一条（兜底） */
    n = GetPrivateProfileStringW(L"shim", L"rclick_inject", L"0", buf, 512, ini);
    g_rclick_inject = (n > 0) ? (DWORD)wcstol(buf, NULL, 10) : 0;
    if (g_rclick_inject > 2) g_rclick_inject = 2;

    /* mouse_inject=0（默认）：鼠标完全交给游戏自己处理；=1 旧行为（shim 额外注入，会一次点击两次） */
    n = GetPrivateProfileStringW(L"shim", L"mouse_inject", L"0", buf, 512, ini);
    g_mouse_inject = (n > 0 && buf[0] == L'1') ? 1 : 0;

    /* click_inject=0：只记录点击、不注入事件（诊断用，判断游戏自身是否也处理鼠标） */
    n = GetPrivateProfileStringW(L"shim", L"click_inject", L"1", buf, 512, ini);
    g_click_inject = (n > 0 && buf[0] == L'0') ? 0 : 1;

    /* skip_intro=1：窗口建好后自动连发 0xF10C/0xF10D 把片头（FLC/AVI）快进掉，给自动化测试用 */
    n = GetPrivateProfileStringW(L"shim", L"skip_intro", L"0", buf, 512, ini);
    g_skip_intro = (n > 0 && buf[0] == L'0') ? 0 : ((n > 0) ? 1 : 0);
    /* watchdog=1：每 2s 记录主线程 EIP + 进程窗口标题（诊断卡死用，正常关） */
    n = GetPrivateProfileStringW(L"shim", L"watchdog", L"0", buf, 512, ini);
    g_watchdog = (n > 0 && buf[0] == L'0') ? 0 : ((n > 0) ? 1 : 0);

    /* diag=1：每 2s 打印输入管理器（DInput/鼠标/键盘设备指针、事件句柄、线程句柄）状态 */
    n = GetPrivateProfileStringW(L"shim", L"diag", L"0", buf, 512, ini);
    g_diag = (n > 0 && buf[0] == L'1') ? 1 : 0;

    n = GetPrivateProfileStringW(L"shim", L"kbd_fix", L"0", buf, 512, ini);
    g_kbd_fix = (n > 0 && buf[0] == L'1') ? 1 : 0;
    /* mci_log=1：给 WINMM!mciSendCommandA/mciSendStringA 打日志（诊断 BGM 用，正常关） */
    n = GetPrivateProfileStringW(L"shim", L"mci_log", L"0", buf, 512, ini);
    g_mci_log = (n > 0 && buf[0] == L'0') ? 0 : ((n > 0) ? 1 : 0);

    /* bgm=1：接管 CD-Audio MCI（优先 Music\*.cue+*.bin，其次 Music\TrackNN.mp3，都没有则静音） */
    n = GetPrivateProfileStringW(L"shim", L"bgm", L"1", buf, 512, ini);
    g_bgm = (n > 0 && buf[0] == L'0') ? 0 : ((n > 0) ? 1 : 0);

    /* bgm_swap：CD 音轨字节序（auto=自动检测 / 0=小端直读 / 1=大端交换） */
    n = GetPrivateProfileStringW(L"shim", L"bgm_swap", L"auto", buf, 512, ini);
    if (n > 0 && buf[0] == L'0') g_bgm_swap_cfg = 0;
    else if (n > 0 && buf[0] == L'1') g_bgm_swap_cfg = 1;
    else g_bgm_swap_cfg = -1;

    /* DLL 目录（ANSI，用于 dump 路径） */
    g_dll_dir[0] = 0;
    WideCharToMultiByte(CP_ACP, 0, dll, -1, g_dll_dir, MAX_PATH, NULL, NULL);
    { char *p = strrchr(g_dll_dir, '\\'); if (p) *p = 0; }

    /* 帧导出：dump=1 开启；dump_frames=帧号列表；dump_every=N 每 N 帧 */
    n = GetPrivateProfileStringW(L"shim", L"dump", L"0", buf, 512, ini);
    g_dump = (n > 0 && buf[0] == L'1') ? 1 : 0;
    n = GetPrivateProfileStringW(L"shim", L"dump_every", L"0", buf, 512, ini);
    g_dump_every = (DWORD)((n > 0) ? _wtoi(buf) : 0);
    g_dump_n = 0;
    if (g_dump) {
        char list[512], *tok;
        list[0] = 0;
        { wchar_t wl[512]; wl[0] = 0;
          GetPrivateProfileStringW(L"shim", L"dump_frames", L"", wl, 512, ini);
          WideCharToMultiByte(CP_ACP, 0, wl, -1, list, 512, NULL, NULL); }
        tok = strtok(list, ",");
        while (tok && g_dump_n < 64) { g_dump_frames[g_dump_n++] = (DWORD)atoi(tok); tok = strtok(NULL, ","); }
        sprintf(g_dump_dir, "%s\\dump", g_dll_dir);
        CreateDirectoryA(g_dump_dir, NULL);
        shim_log("config: dump=1 dir=%s frames=%d every=%lu", g_dump_dir, g_dump_n, (unsigned long)g_dump_every);
    }
}

static void open_log(HMODULE self)
{
    wchar_t dll[MAX_PATH], path[MAX_PATH];
    GetModuleFileNameW(self, dll, MAX_PATH);
    lstrcpyW(path, dll);
    { wchar_t *p = wcsrchr(path, L'\\'); if (p) *p = 0; }
    lstrcatW(path, L"\\shim.log");
    g_log = _wfopen(path, L"wb");
}

/* ============================ 前置声明 ============================ */

typedef struct ShimSurface ShimSurface;
typedef struct ShimPalette ShimPalette;
typedef struct ShimDDraw   ShimDDraw;

/* 结构定义必须早于呈现层（present_to 要读 surface 字段） */
struct ShimPalette {
    void         **vt;
    LONG           ref;
    DWORD          flags;
    PALETTEENTRY   entries[256];
};

struct ShimSurface {
    void         **vt;
    LONG           ref;
    DWORD          w, h, bpp;
    BYTE          *bits;
    ShimPalette   *pal;
    int            is_primary;
};

struct ShimDDraw {
    void         **vt;
    LONG           ref;
    HWND           hwnd;
    DWORD          w, h, bpp;       /* 逻辑显示模式（我们自己维护，不改真实显示） */
    ShimSurface   *primary;
};

/* ============================ 呈现层 ============================ */

static HWND        g_hwnd = NULL;
static WNDPROC     g_oldproc = NULL;
static BYTE        g_lut[256 * 4];     /* 32bpp 像素值，按索引色 */
static int         g_lut_valid = 0;
static HDC         g_memdc = NULL;
static HBITMAP     g_dib = NULL;
static void       *g_dib_bits = NULL;
static BITMAPINFO  g_bmi;
static int         g_dib_w = 0, g_dib_h = 0;
static int         g_painted = 0;
static int         g_frames = 0;
static int         g_win_resized = 0;
static RECT        g_win_rect;

/* ---------------- 帧导出（截图证据用，不依赖跨进程 PrintWindow） ---------------- */

static int write_bmp24(const char *path, const BYTE *rgba, int w, int h)
{
    FILE *f;
    int row = (w * 3 + 3) & ~3;
    int size = 54 + row * h;
    BYTE hdr[54];
    int x, y;
    BYTE *line;

    memset(hdr, 0, sizeof(hdr));
    hdr[0] = 'B'; hdr[1] = 'M';
    *(DWORD *)(hdr + 2) = (DWORD)size;
    *(DWORD *)(hdr + 10) = 54;
    *(DWORD *)(hdr + 14) = 40;
    *(DWORD *)(hdr + 18) = (DWORD)w;
    *(DWORD *)(hdr + 22) = (DWORD)h;
    *(WORD *)(hdr + 26) = 1;
    *(WORD *)(hdr + 28) = 24;
    *(DWORD *)(hdr + 34) = (DWORD)(row * h);

    f = fopen(path, "wb");
    if (!f) return 0;
    fwrite(hdr, 1, 54, f);
    line = (BYTE *)malloc(row);
    if (!line) { fclose(f); return 0; }
    for (y = h - 1; y >= 0; y--) {
        const BYTE *src = rgba + (size_t)y * w * 4;
        memset(line, 0, row);
        for (x = 0; x < w; x++) {
            line[x * 3 + 0] = src[x * 4 + 0];
            line[x * 3 + 1] = src[x * 4 + 1];
            line[x * 3 + 2] = src[x * 4 + 2];
        }
        fwrite(line, 1, row, f);
    }
    free(line);
    fclose(f);
    return 1;
}

static void maybe_dump_frame(void)
{
    int i, hit = 0;
    char path[MAX_PATH];
    if (!g_dump || !g_dib_bits || g_dib_w <= 0 || g_dib_h <= 0) return;
    if (g_dump_every && (g_frames % (int)g_dump_every) == 0) hit = 1;
    for (i = 0; i < g_dump_n; i++) if ((DWORD)g_frames == g_dump_frames[i]) hit = 1;
    if (!hit) return;
    sprintf(path, "%s\\frame-%05d.bmp", g_dump_dir, g_frames);
    if (write_bmp24(path, (const BYTE *)g_dib_bits, g_dib_w, g_dib_h))
        shim_log("dump: %s (%dx%d)", path, g_dib_w, g_dib_h);
    else
        shim_log("dump: FAILED %s", path);
}

static void rebuild_lut(const PALETTEENTRY *e)
{
    int i;
    for (i = 0; i < 256; i++) {
        g_lut[i * 4 + 0] = e[i].peBlue;
        g_lut[i * 4 + 1] = e[i].peGreen;
        g_lut[i * 4 + 2] = e[i].peRed;
        g_lut[i * 4 + 3] = 0;
    }
    g_lut_valid = 1;
}

static int ensure_dib(int w, int h)
{
    if (g_dib && g_dib_w == w && g_dib_h == h) return 1;
    if (g_dib) { DeleteObject(g_dib); g_dib = NULL; g_dib_bits = NULL; }
    ZeroMemory(&g_bmi, sizeof(g_bmi));
    g_bmi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    g_bmi.bmiHeader.biWidth = w;
    g_bmi.bmiHeader.biHeight = -h;          /* top-down */
    g_bmi.bmiHeader.biPlanes = 1;
    g_bmi.bmiHeader.biBitCount = 32;
    g_bmi.bmiHeader.biCompression = BI_RGB;
    g_dib = CreateDIBSection(NULL, &g_bmi, DIB_RGB_COLORS, &g_dib_bits, NULL, 0);
    if (!g_dib) { shim_log("present: CreateDIBSection failed %lux%lu", (unsigned long)w, (unsigned long)h); return 0; }
    g_dib_w = w; g_dib_h = h;
    if (!g_memdc) g_memdc = CreateCompatibleDC(NULL);
    return 1;
}

/* 把当前主表面（8bpp 索引）转 32bpp 画到指定 DC */
static ShimSurface *g_primary = NULL;

static void present_to(HDC dc)
{
    BYTE *dst;
    int i, n, w, h;
    const BYTE *src;

    /* 片头 AVI 期间画面由 DrawDibDraw 直接画到窗口 DC，这里让路，避免整屏涂黑把视频盖掉 */
    if (g_avi_active) return;
    if (!dc || !g_primary || !g_primary->bits) return;
    src = g_primary->bits;
    w = (int)g_primary->w;
    h = (int)g_primary->h;
    if (w <= 0 || h <= 0) return;
    if (!ensure_dib(w, h)) return;

    /* 窗口尺寸由 install_window（有边框模式）与 WM_TIMER（无边框模式）负责，
       这里只管把帧画到客户区，支持客户区任意大小（letterbox 居中）。 */
    if (!ensure_dib(w, h)) return;

    dst = (BYTE *)g_dib_bits;
    n = w * h;
    if (g_lut_valid) {
        for (i = 0; i < n; i++) {
            const BYTE *c = &g_lut[src[i] * 4];
            dst[i * 4 + 0] = c[0];
            dst[i * 4 + 1] = c[1];
            dst[i * 4 + 2] = c[2];
            dst[i * 4 + 3] = 0;
        }
    } else {
        for (i = 0; i < n; i++) {
            BYTE v = src[i];
            dst[i * 4 + 0] = v; dst[i * 4 + 1] = v; dst[i * 4 + 2] = v; dst[i * 4 + 3] = 0;
        }
    }

    /* 整数倍放大 + 居中 letterbox（几何计算见 view_geometry） */
    {
        int s = (int)(g_present_scale ? g_present_scale : 1);
        int dw, dh, dx, dy;
        RECT cr;
        if (s < 1) s = 1;
        view_geometry(w, h, &dx, &dy, &dw, &dh);
        s = w > 0 ? dw / w : 1;            /* 实际生效倍率（有边框模式下可能被降到 1） */
        g_view_dx = dx; g_view_dy = dy; g_view_dw = dw; g_view_dh = dh;

        /* letterbox 区域必须涂黑：窗口比绘制矩形大时，不清理会残留上一帧/更大尺寸时的旧像素 */
        if (g_hwnd && GetClientRect(g_hwnd, &cr) && (cr.right > dw || cr.bottom > dh)) {
            FillRect(dc, &cr, (HBRUSH)GetStockObject(BLACK_BRUSH));
        }

        if (s > 1) {
            SetStretchBltMode(dc, COLORONCOLOR);   /* 整数倍 = 最近邻，不糊 */
            StretchDIBits(dc, dx, dy, dw, dh, 0, 0, w, h, dst, &g_bmi, DIB_RGB_COLORS, SRCCOPY);
        } else {
            SetDIBitsToDevice(dc, dx, dy, w, h, 0, 0, 0, h, dst, &g_bmi, DIB_RGB_COLORS);
        }
    }
    g_painted = 1;
}

/* 计算「当前帧应画在客户区的哪个矩形」：整数倍放大 + 居中 letterbox。
   surface_w/h 传 0 表示按游戏逻辑画布 640x480 算（鼠标映射用）。
   有边框模式取能放下的最大整数倍；无边框模式按 ini 的 scale。 */
static void view_geometry(int surface_w, int surface_h, int *pdx, int *pdy, int *pdw, int *pdh)
{
    RECT rc;
    int cw = 0, ch = 0, s;
    int w = surface_w > 0 ? surface_w : 640;
    int h = surface_h > 0 ? surface_h : 480;

    s = (int)(g_present_scale ? g_present_scale : 1);
    if (s < 1) s = 1;
    if (g_hwnd && GetClientRect(g_hwnd, &rc)) { cw = rc.right; ch = rc.bottom; }
    if (cw <= 0 || ch <= 0) { cw = w * s; ch = h * s; }
    if (g_border) {
        while (s > 1 && (w * s > cw || h * s > ch)) s--;
    }
    *pdw = w * s;
    *pdh = h * s;
    *pdx = (cw - *pdw) / 2;
    *pdy = (ch - *pdh) / 2;
}

/* 注入一次左键点击（WM_LBUTTONDOWN / WM_LBUTTONDBLCLK 共用）。
   注意：双击的第二下 Windows 发的是 WM_LBUTTONDBLCLK 而**不是** WM_LBUTTONDOWN，
   以前只处理 DOWN → 快速连点/双击时第二下被丢掉，表现为「点一次没反应 / 要点两次 / 选不中」。
   40ms 去抖：防同一次物理点击被投递成两条消息（DOWN+DBLCLK）时连发两次。 */
static DWORD g_last_click_ms = 0;
/* 注入一个输入事件（0xF10C = 左键/确认，0xF10D = 右键/ESC/取消） */
static void input_event_ex(HWND h, LPARAM lp, DWORD code)
{
    int cx, cy;
    DWORD now = GetTickCount();
    if (now - g_last_click_ms < 40) return;
    g_last_click_ms = now;
    input_from_lparam(h, lp, &cx, &cy);
    input_set_cursor(cx, cy);
    if (!g_click_inject) {   /* 诊断用：只记录不注入（判断游戏自身是否也把鼠标消息变成事件） */
        shim_log("input: click %d,%d -> 0x%lX (NOT injected, click_inject=0)", cx, cy, (unsigned long)code);
        return;
    }
    input_enqueue(code);
    shim_log("input: click %d,%d -> 0x%lX", cx, cy, (unsigned long)code);
}
static void input_click(HWND h, LPARAM lp)   { input_event_ex(h, lp, 0xF10Cu); }
static void input_rclick(HWND h, LPARAM lp)  { input_event_ex(h, lp, 0xF10Du); }

/* 片头跳过的自动注入：每 400ms 往队列塞一个「取消/确认」，把 FLC/AVI 快进掉。
   仅当 bin\shim.ini 里 skip_intro=1 时启用（默认关，给自动化测试用）。 */
static void input_skip_tick(void)
{
    static DWORD last = 0;
    DWORD now = GetTickCount();
    if (!g_skip_intro) return;
    if (g_skip_until == 0) g_skip_until = now + 60000;   /* 最多快进 60s */
    if (now > g_skip_until) return;
    if (now - last < 400) return;
    last = now;
    input_enqueue((g_skip_count++ & 1) ? 0xF10Cu : 0xF10Du);   /* 交替：ESC / 确认 */
}

/* 把 8bpp 索引缓冲转 32bpp 并贴到窗口客户区 (0,0) */
static void present(const BYTE *src, int w, int h)
{
    HDC dc;
    (void)src; (void)w; (void)h;
    if (!g_hwnd) return;
    dc = GetDC(g_hwnd);
    if (dc) {
        present_to(dc);
        ReleaseDC(g_hwnd, dc);
    }
    if (++g_frames == 1 || (g_frames % 300) == 0)
        shim_log("present: frame=%d %dx%d", g_frames,
                 g_primary ? (int)g_primary->w : 0, g_primary ? (int)g_primary->h : 0);
    maybe_dump_frame();
    /* diag=1：逐帧监视游戏事件码/场景状态/关卡号（验证键盘事件是否真的进了游戏队列） */
    if (g_diag && g_in_base) {
        static DWORD last_ev = 0xDEADBEEF, last_st = 0xDEADBEEF, last_lvl = 0xDEADBEEF;
        DWORD ev = *(DWORD *)(g_in_base + (0x448BAC - 0x400000));
        DWORD st = *(DWORD *)(g_in_base + (0x447CA4 - 0x400000));
        void *script = *(void **)(g_in_base + (0x448198 - 0x400000));
        int lvl = script ? (int)*(unsigned short *)((BYTE *)script + 0x0A) : -1;
        if (ev != last_ev) {
            shim_log("diag-event: DAT_00448BAC=0x%08lX state=0x%lX level=%d", (unsigned long)ev, (unsigned long)st, lvl);
            last_ev = ev;
        }
        if (st != last_st) {
            shim_log("diag-state: DAT_00447CA4=0x%lX (event=0x%08lX level=%d)", (unsigned long)st, (unsigned long)ev, lvl);
            last_st = st;
        }
        if (lvl != (int)last_lvl) {
            shim_log("diag-level: script level=%d state=0x%lX", lvl, (unsigned long)st);
            last_lvl = (DWORD)lvl;
        }
    }
}

/* 诊断：输入管理器状态（ini diag=1）。
   目的：确认输入线程（thread proc 0x4202A0）等待的 3 个事件句柄是否有效、
   DirectInput / 鼠标设备 / 键盘设备指针是否非空 —— 键盘整个失效的根因就在这一层。 */
#define SHU_INPUT_EVENTS_ADDR 0x448BB0u
#define SHU_INPUT_MGR_ADDR   0x448900u
#define SHU_IMG_BASE_ADDR    0x400000u
#define SHU_KBD_FLAG_ADDR    0x448988u
/* 键盘/鼠标 DirectInput 设备的“补 Acquire”：
   根因：游戏在一次 WM_ACTIVATE 时 Acquire 设备，但中间层里窗口激活早于设备创建，
   之后再没有激活事件 => 设备永远处于 NOTACQUIRED 状态（实测 GetDeviceState=0x8007000C，
   且 Acquire 在后台时返回 0x80070005）。输入线程因此永远收不到键盘事件。
   修法：窗口在前台时，每 500ms 由 shim 主动 Acquire 一次（已 Acquire 时返回 S_FALSE）。 */
static void input_reacquire(void)
{
    static DWORD last = 0;
    static int kbd_ok = 0, mouse_ok = 0;
    BYTE *m;
    DWORD now = GetTickCount();
    if (!g_in_base || !g_hwnd) return;
    if (now - last < 500) return;
    last = now;
    if (GetForegroundWindow() != g_hwnd) return;
    m = g_in_base + (SHU_INPUT_MGR_ADDR - SHU_IMG_BASE_ADDR);
    if (!kbd_ok && *(void **)(m + 8)) {
        void **dev = *(void ***)(m + 8);
        HRESULT hr = ((HRESULT (__stdcall *)(void *))dev[7])(dev);
        if (SUCCEEDED(hr)) {
            kbd_ok = 1;
            shim_log("input: keyboard Acquire OK (hr=0x%08lX) -> DInput 键盘通路已打开", (unsigned long)hr);
        }
    }
    if (!mouse_ok && *(void **)(m + 4)) {
        void **dev = *(void ***)(m + 4);
        HRESULT hc = ((HRESULT (__stdcall *)(void *, HWND, DWORD))dev[13])(dev, g_hwnd, 6);
        HRESULT hr = ((HRESULT (__stdcall *)(void *))dev[7])(dev);
        shim_log("input: kbd SetCoopLevel(hwnd)=0x%08lX Acquire=0x%08lX", (unsigned long)hc, (unsigned long)hr);
        if (SUCCEEDED(hr)) {
            mouse_ok = 1;
            shim_log("input: mouse Acquire OK (hr=0x%08lX)", (unsigned long)hr);
        }
    }
}
static void diag_input(void)
{
    static DWORD last = 0;
    BYTE *m;
    HANDLE hs[3];
    DWORD now = GetTickCount();
    int i;
    if (!g_diag || !g_in_base) return;
    if (now - last < 2000) return;
    last = now;
    m = g_in_base + (SHU_INPUT_MGR_ADDR - SHU_IMG_BASE_ADDR);
    for (i = 0; i < 3; i++)
        hs[i] = *(HANDLE *)(g_in_base + (SHU_INPUT_EVENTS_ADDR - SHU_IMG_BASE_ADDR) + i * 4);
    shim_log("diag-input: mgr=%p dinput=%p mouse=%p kbd=%p inited52=%d unk5b=0x%X suppress88=%d mod8a=0x%X kbdflag=%d thread=%p",
             m, *(void **)m, *(void **)(m + 4), *(void **)(m + 8),
             (int)*(unsigned char *)(m + 0x52),
             (unsigned)*(unsigned short *)(m + 0x5B),
             (int)*(unsigned char *)(m + 0x88),
             *(unsigned *)(m + 0x8A),
             (int)*(unsigned char *)(g_in_base + (SHU_KBD_FLAG_ADDR - SHU_IMG_BASE_ADDR)),
             *(void **)(m + 0x2C));
    for (i = 0; i < 3; i++) {
        void *ev = hs[i];
        HANDLE hk = ev ? *(HANDLE *)((BYTE *)ev + 4) : NULL;
        DWORD flags = 0;
        BOOL ok = hk ? GetHandleInformation(hk, &flags) : 0;
        shim_log("diag-input: event[%d]=%p kernel=%p valid=%d", i, ev, hk, (int)ok, (unsigned long)flags);
    }
    /* 输入线程在干什么：Suspend/GetContext/Resume 采样 EIP；以及键盘队列计数/最近事件码。 */
    {
        HANDLE th = *(HANDLE *)(m + 0x2C);
        DWORD qc = *(DWORD *)(m + 0x38);
        DWORD lastc = *(DWORD *)(m + 0x3C);
        if (th) {
            DWORD eip = 0;
            if (SuspendThread(th) != (DWORD)-1) {
                CONTEXT ctx;
                memset(&ctx, 0, sizeof(ctx));
                ctx.ContextFlags = CONTEXT_CONTROL;
                if (GetThreadContext(th, &ctx)) eip = (DWORD)ctx.Eip;
                ResumeThread(th);
            }
            shim_log("diag-thread: input_tid_eip=0x%08lX rel=0x%lX queue_count=%lu last_code=0x%08lX",
                     (unsigned long)eip,
                     (unsigned long)(eip - (DWORD)(DWORD_PTR)g_in_base),
                     (unsigned long)qc, (unsigned long)lastc);
        }
    }
    /* 直接问键盘设备：GetDeviceState(256) 是否能读到；顺带把 F11/ESC/空格/右方向 的按下位打出来。
       若返回 DIERR_NOTACQUIRED(0x8007001E) 说明设备从未 Acquire —— 这就是键盘失效的根因。 */
    if (*(void **)(m + 8)) {
        void **vt = *(void ***)(*(void **)(m + 8));
        typedef HRESULT (__stdcall *PFN_GDS)(void *, DWORD, void *);
        unsigned char ks[256];
        HRESULT hr;
        PFN_GDS fn = (PFN_GDS)vt[9];
        memset(ks, 0, sizeof(ks));
        hr = fn(*(void **)(m + 8), 256, ks);
        if (FAILED(hr)) {
            HRESULT ha = ((HRESULT (__stdcall *)(void *))vt[7])(*(void **)(m + 8));
            shim_log("diag-kbd: device not acquired (gds=0x%08lX); shim Acquire hr=0x%08lX",
                     (unsigned long)hr, (unsigned long)ha);
            if (SUCCEEDED(ha)) {
                hr = fn(*(void **)(m + 8), 256, ks);
                shim_log("diag-kbd: after shim Acquire GetDeviceState hr=0x%08lX", (unsigned long)hr);
            }
        }
        shim_log("diag-kbd: GetDeviceState hr=0x%08lX F11=%d ESC=%d SPACE=%d RIGHT=%d A=%d",
                 (unsigned long)hr, (ks[0x57] & 0x80) ? 1 : 0, (ks[0x01] & 0x80) ? 1 : 0,
                 (ks[0x39] & 0x80) ? 1 : 0, (ks[0x4D] & 0x80) ? 1 : 0, (ks[0x1E] & 0x80) ? 1 : 0);
    }
}

/* 让游戏自己 Acquire 键盘/鼠标 DInput 设备（安全路线）。
   依据：主窗口 WM_ACTIVATE 处理体 0x404600 → 输入管理器方法 FUN_00420370(mgr, nState)，
   只有 nState!=0 时才对 mgr+4(鼠标)/mgr+8(键盘) 调 vtable+0x1C(Acquire)。
   中间层里窗口被换成带边框窗口后，首次激活时序错过、之后再没有 WA_ACTIVE 消息，
   设备永久 NOTACQUIRED。修法：窗口在前台且我们的定时器发现「刚变前台」时，
   向游戏窗口补投一条 WM_ACTIVATE(WA_ACTIVE)，让游戏用自己的代码去 Acquire。 */
static void input_kick_activate(void)
{
    static DWORD installed = 0;
    static HWND last_fg = NULL;
    DWORD now = GetTickCount();
    HWND fg;
    if (!g_hwnd) return;
    if (!installed) installed = now;
    fg = GetForegroundWindow();
    if (fg != g_hwnd) { last_fg = fg; return; }
    if (last_fg == g_hwnd) return;
    if (now - installed < 3000) return;          /* 等游戏把 DInput 设备建好再补激活 */
    last_fg = g_hwnd;
    shim_log("input: foreground gained -> post WM_ACTIVATE(WA_ACTIVE) 让游戏自行 Acquire DInput");
    PostMessageW(g_hwnd, WM_ACTIVATE, 1, 0);     /* MFC OnActivate(1) -> 0x404600 -> 0x420370 -> Acquire */
}
static LRESULT CALLBACK shim_wndproc(HWND h, UINT m, WPARAM wp, LPARAM lp)
{
    switch (m) {
    case WM_ERASEBKGND:
        return 1;                       /* 自己画，别闪 */
    case WM_PAINT:
        {
            PAINTSTRUCT ps;
            HDC dc = BeginPaint(h, &ps);
            present_to(dc);
            EndPaint(h, &ps);
            return 0;
        }
    case WM_PRINTCLIENT:                /* PrintWindow 截图用 */
    case WM_PRINT:
        present_to((HDC)wp);
        return 0;
    case WM_TIMER:
        input_skip_tick();
        if (g_kbd_fix) input_reacquire();   /* 实验性：见 ini kbd_fix，默认关（Acquire 可能崩） */
        diag_input();
        input_kick_activate();
        if (wp == 0x5A17 && g_windowed) {
            if (g_border) {
                /* 有边框模式：只保证标题栏/边框还在（游戏有时会把自己的 style 改回 WS_POPUP），
                   尺寸/位置完全交给用户与系统，不再强制 */
                LONG st = GetWindowLongW(h, GWL_STYLE);
                if (!(st & WS_CAPTION)) {
                    static DWORD last_fix = 0;
                    DWORD now = GetTickCount();
                    if ((now - last_fix) > 2000) {
                        last_fix = now;
                        apply_border_window(h, 0);
                        shim_log("window: border style re-applied (was 0x%08lX)", (unsigned long)st);
                    }
                }
            } else {
                RECT rc;
                int want_w = 640 * (int)(g_present_scale ? g_present_scale : 1);
                int want_h = 480 * (int)(g_present_scale ? g_present_scale : 1);
                if (GetClientRect(h, &rc) && (rc.right != want_w || rc.bottom != want_h)) {
                    SetWindowPos(h, HWND_TOP, 0, 0, want_w, want_h,
                                 SWP_FRAMECHANGED | SWP_SHOWWINDOW | SWP_NOACTIVATE);
                    shim_log("window: re-asserted %dx%d (was %ldx%ld)", want_w, want_h, rc.right, rc.bottom);
                }
            }
        }
        return 0;
    case WM_WINDOWPOSCHANGING:
        /* 只保留「无边框模式」的强制尺寸（那时窗口必须正好等于 640*scale x 480*scale）。
           有边框模式不做任何干预：用户想拖到哪、拉多大都行，呈现按 letterbox 自适应。 */
        if (g_windowed && lp) {
            WINDOWPOS *wp = (WINDOWPOS *)lp;
            if (!g_border) {
                int want_w = 640 * (int)(g_present_scale ? g_present_scale : 1);
                int want_h = 480 * (int)(g_present_scale ? g_present_scale : 1);
                if (!(wp->flags & SWP_NOSIZE) && (wp->cx != want_w || wp->cy != want_h)) {
                    wp->cx = want_w; wp->cy = want_h;
                    wp->x = 0; wp->y = 0;
                }
            } else if (!g_user_sizing && !(wp->flags & SWP_NOSIZE)) {
                /* 有边框模式：位置随便拖，但尺寸钉在 640*scale x 480*scale（含非客户区），
                   否则游戏自己 SetWindowPos 成别的大小后画面会退回 1x + 黑边。
                   用户手动拖边框时（WM_ENTERSIZEMOVE..WM_EXITSIZEMOVE）放行、不干预。 */
                RECT cr;
                int cw = 640 * (int)(g_present_scale ? g_present_scale : 1);
                int ch = 480 * (int)(g_present_scale ? g_present_scale : 1);
                RECT wr = {0, 0, cw, ch};
                AdjustWindowRectEx(&wr, (DWORD)GetWindowLongW(h, GWL_STYLE), FALSE,
                                   (DWORD)GetWindowLongW(h, GWL_EXSTYLE));
                if (wp->cx != (wr.right - wr.left) || wp->cy != (wr.bottom - wr.top)) {
                    wp->cx = wr.right - wr.left;
                    wp->cy = wr.bottom - wr.top;
                }
                (void)cr;
            }
        }
        break;
    case WM_ENTERSIZEMOVE:
        g_user_sizing = 1;
        break;
    case WM_EXITSIZEMOVE:
        g_user_sizing = 0;
        break;    case WM_MOUSEMOVE:
        /* 光标位置必须一直同步（游戏自己的点击处理要用 mgr+0x40/44 与 DAT_004488F8/FC
           做命中判定；它自己的鼠标轮询在中间层里拿不到正确坐标）。
           但**只有 mouse_inject=1 时才额外注入 0xF10C** —— 默认不注入，
           因为游戏自己会把 WM_LBUTTONDOWN 变成事件；再注入就变成「一次点击两次」
           （表现为菜单连点两次、存档选不中）。 */
        if (g_in_ready) {
            int cx, cy;
            input_from_lparam(h, lp, &cx, &cy);
            input_set_cursor(cx, cy);
        }
        break;
    case WM_LBUTTONDOWN:
    case WM_LBUTTONDBLCLK:
        if (g_in_ready && g_mouse_inject) input_click(h, lp);
        break;
    case WM_RBUTTONDOWN:
    case WM_RBUTTONDBLCLK:
        /* 右键三种模式（rclick_inject）：
           0 = 交给游戏自己处理（默认；游戏内部会把右键变成 0xF10D）
           1 = shim 注入 0xF10D 且消息照常转发（旧行为：一次右键两个事件 → 动作菜单关不掉）
           2 = 吞掉原生右键 + 只注入一条 0xF10D（保证「一次右键 = 一个事件」的兜底方案）
           AVI 期间一律不注入（打断片头会破坏后续输入）。 */
        if (!g_in_ready) break;
        if (g_rclick_inject == 2) {
            if (!g_avi_active) input_rclick(h, lp);
            return 0;                       /* 关键：不转发，保证只产生一条事件 */
        }
        if (g_rclick_inject == 1 && !g_avi_active) {
            input_rclick(h, lp);
        } else {
            int cx, cy;
            input_from_lparam(h, lp, &cx, &cy);
            shim_log("input: rclick %d,%d (native only, not injected)", cx, cy);
        }
        break;
    case WM_RBUTTONUP:
        if (g_in_ready && g_rclick_inject == 2) return 0;   /* 模式 2 连 UP 一起吞，避免游戏把它再算一次 */
        break;
    case WM_KEYDOWN:
        shim_log("input: WM_KEYDOWN vk=0x%02X lparam=0x%08lX", (unsigned)(wp & 0xFF), (unsigned long)lp);
        /* F11 = 原版跳关键。键盘数据走 DirectInput（本层里输入线程拿不到），但按键消息能到这里；
           F11 的扫描码 0x57 在游戏键盘映射表 0x446204+0x57*4 里映射为事件码 0x145，
           而 0x145 在每帧 tick FUN_00401C60 里就是「载入/换关」。
           所以直接把 0x145 塞进游戏自己的输入队列（与 WM_CHAR 同一入口 FUN_00420290），
           等价于原版按 F11。忽略自动重复 + 300ms 去抖，避免连跳多关。 */
        if ((wp & 0xFF) == 0x7A && g_in_ready && !(lp & 0x40000000)) {
            void *script = *(void **)(g_in_base + (0x448198 - 0x400000));
            int lvl = script ? (int)*(unsigned short *)((BYTE *)script + 0x0A) : -1;
            static DWORD last_f11 = 0;
            DWORD now = GetTickCount();
            if (now - last_f11 > 300) {
                last_f11 = now;
                if (lvl >= 0) {
                    shim_log("input: F11 -> enqueue game event 0x145 (跳关, level=%d)", lvl);
                    input_enqueue(0x00000145u);
                } else {
                    shim_log("input: F11 ignored (no level loaded)");
                }
            }
        }
        break;
    case WM_KEYUP:
        shim_log("input: WM_KEYUP vk=0x%02X", (unsigned)(wp & 0xFF));
        break;
    case WM_SYSKEYDOWN:
        shim_log("input: WM_SYSKEYDOWN vk=0x%02X", (unsigned)(wp & 0xFF));
        break;
    case WM_ACTIVATE:
        shim_log("input: WM_ACTIVATE nState=%d", (int)(wp & 0xFFFF));
        break;
    case WM_CHAR:
        if (g_in_ready) input_enqueue((DWORD)(wp & 0xFF));
        break;    case WM_CLOSE:
        /* 让 MFC 的消息泵收到 WM_QUIT，走正常退出路径（直接转发给原过程时，
           本机实测会在 ntdll 里 0xC0000005 崩在清理阶段）。 */
        shim_log("window: WM_CLOSE -> PostThreadMessage(WM_QUIT)");
        PostThreadMessageW(GetWindowThreadProcessId(h, NULL), WM_QUIT, 0, 0);
        return 0;
    }
    return CallWindowProcW(g_oldproc, h, m, wp, lp);
}

/* 把窗口变成「普通可拖动 Windows 窗口」：标题栏 + 边框 + 关闭/最小化 + 可缩放。
   center_first=1 时首次摆放：客户区正好 640*scale x 480*scale，放在主屏工作区居中。 */
static void apply_border_window(HWND hwnd, int center_first)
{
    LONG style, ex;
    RECT wr, work;
    int s = (int)(g_present_scale ? g_present_scale : 1);
    int cw, ch, ww, wh, x, y;

    if (s < 1) s = 1;
    style = GetWindowLongW(hwnd, GWL_STYLE);
    ex    = GetWindowLongW(hwnd, GWL_EXSTYLE);

    /* 保留 WS_VISIBLE/WS_CLIPCHILDREN 等，只替换「框」的部分 */
    style &= ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX |
               WS_MAXIMIZEBOX | WS_DLGFRAME | WS_BORDER);
    style |= WS_OVERLAPPEDWINDOW;      /* CAPTION | SYSMENU | THICKFRAME | MINIMIZEBOX | MAXIMIZEBOX */
    ex    |= WS_EX_APPWINDOW;          /* 出现在任务栏，方便切换 */
    SetWindowLongW(hwnd, GWL_STYLE, style);
    SetWindowLongW(hwnd, GWL_EXSTYLE, ex);

    if (!center_first) { SetWindowPos(hwnd, NULL, 0, 0, 0, 0,
                                      SWP_FRAMECHANGED | SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                          return; }

    /* 计算「客户区 = 640*s x 480*s」对应的窗口外框尺寸 */
    cw = 640 * s; ch = 480 * s;
    wr.left = 0; wr.top = 0; wr.right = cw; wr.bottom = ch;
    AdjustWindowRectEx(&wr, style, FALSE, ex);
    ww = wr.right - wr.left; wh = wr.bottom - wr.top;

    /* 居中到所在显示器的工作区（GetMonitorInfo 在 per-monitor-aware 进程里返回物理像素，
       比 SPI_GETWORKAREA 稳） */
    {
        MONITORINFO mi;
        HMONITOR mon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        mi.cbSize = sizeof(mi);
        if (mon && GetMonitorInfoW(mon, &mi)) { work = mi.rcWork; }
        else { work.left = 0; work.top = 0; work.right = 1920; work.bottom = 1080; }
    }
    x = work.left + ((work.right - work.left) - ww) / 2;
    y = work.top  + ((work.bottom - work.top) - wh) / 2;
    /* 夹在屏幕内，避免不同 DPI/多屏下把窗口放到屏幕外 */
    if (x < work.left) x = work.left;
    if (y < work.top)  y = work.top;
    if (x > work.right  - ww) x = work.right  - ww;
    if (y > work.bottom - wh) y = work.bottom - wh;
    if (x < 0) x = 0;
    if (y < 0) y = 0;

    SetWindowPos(hwnd, HWND_TOP, x, y, ww, wh,
                 SWP_FRAMECHANGED | SWP_SHOWWINDOW | SWP_NOACTIVATE);
    GetClientRect(hwnd, &wr);
    shim_log("window: border mode client=%ldx%ld window=%dx%d at (%d,%d) style=0x%08lX",
             wr.right, wr.bottom, ww, wh, x, y, (unsigned long) GetWindowLongW(hwnd, GWL_STYLE));
}

/* ============================ 卡死定位 watchdog（诊断用） ============================ */
typedef struct { BYTE *base; DWORD size; char name[40]; } WDMOD;
static WDMOD g_wd_mods[96];
static int   g_wd_nmod = 0;

static void wd_cache_modules(void)
{
    HANDLE snap; MODULEENTRY32 me;
    g_wd_nmod = 0;
    snap = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE, GetCurrentProcessId());
    if (snap == INVALID_HANDLE_VALUE) return;
    me.dwSize = sizeof(me);
    if (Module32First(snap, &me)) {
        do {
            if (g_wd_nmod < (int)(sizeof(g_wd_mods) / sizeof(g_wd_mods[0]))) {
                g_wd_mods[g_wd_nmod].base = me.modBaseAddr;
                g_wd_mods[g_wd_nmod].size = me.modBaseSize;
                lstrcpynA(g_wd_mods[g_wd_nmod].name, me.szModule, (int)sizeof(g_wd_mods[0].name));
                g_wd_nmod++;
            }
        } while (Module32Next(snap, &me));
    }
    CloseHandle(snap);
}

static const char *wd_resolve(DWORD va, DWORD *off)
{
    int i;
    for (i = 0; i < g_wd_nmod; i++) {
        DWORD b = (DWORD)(ULONG_PTR)g_wd_mods[i].base;
        if (va >= b && va < b + g_wd_mods[i].size) { *off = va - b; return g_wd_mods[i].name; }
    }
    *off = 0;
    return "?";
}

static char g_wd_win_buf[512];
static int  g_wd_win_len = 0;
static BOOL CALLBACK wd_enum_cb(HWND h, LPARAM lp)
{
    DWORD pid = 0;
    char title[128], cls[64];
    (void)lp;
    GetWindowThreadProcessId(h, &pid);
    if (pid != GetCurrentProcessId()) return TRUE;
    if (!IsWindowVisible(h)) return TRUE;
    title[0] = 0; cls[0] = 0;
    GetWindowTextA(h, title, (int)sizeof(title));
    GetClassNameA(h, cls, (int)sizeof(cls));
    if (g_wd_win_len < (int)sizeof(g_wd_win_buf) - 200) {
        g_wd_win_len += wsprintfA(g_wd_win_buf + g_wd_win_len, "[%s|%s] ", cls, title);
    }
    return TRUE;
}

static DWORD WINAPI wd_thread(LPVOID p)
{
    static DWORD last_eip = 0;
    static int same = 0;
    char wcur[512] = "";
    (void)p;
    wd_cache_modules();
    shim_log("watchdog: start tid=%lu modules=%d", (unsigned long)g_main_tid, g_wd_nmod);
    for (;;) {
        HANDLE th; CONTEXT ctx; BOOL ok = FALSE;
        Sleep(2000);
        th = OpenThread(THREAD_SUSPEND_RESUME | THREAD_GET_CONTEXT | THREAD_QUERY_INFORMATION,
                        FALSE, g_main_tid);
        if (th) {
            if (SuspendThread(th) != (DWORD)-1) {
                ctx.ContextFlags = CONTEXT_CONTROL;
                ok = GetThreadContext(th, &ctx);
                ResumeThread(th);
            }
            CloseHandle(th);
        }
        if (ok) {
            DWORD off = 0;
            const char *mod = wd_resolve((DWORD)ctx.Eip, &off);
            if ((DWORD)ctx.Eip == last_eip) same++; else { same = 0; last_eip = (DWORD)ctx.Eip; }
            shim_log("watchdog: eip=0x%08lX %s+0x%lX (same=%d)",
                     (unsigned long)ctx.Eip, mod, (unsigned long)off, same);
        }
        g_wd_win_buf[0] = 0; g_wd_win_len = 0;
        EnumWindows(wd_enum_cb, 0);
        if (lstrcmpA(g_wd_win_buf, wcur) != 0) {
            lstrcpynA(wcur, g_wd_win_buf, (int)sizeof(wcur));
            shim_log("watchdog: windows: %s", g_wd_win_buf);
        }
    }
    return 0;
}

static void start_watchdog(void)
{
    DWORD tid = 0;
    HANDLE h = CreateThread(NULL, 0, wd_thread, NULL, 0, &tid);
    if (h) { CloseHandle(h); shim_log("watchdog: thread created tid=%lu", (unsigned long)tid); }
    else shim_log("watchdog: CreateThread failed err=%lu", (unsigned long)GetLastError());
}

/* ============================ BGM：CD-Audio MCI 模拟（原版 exe 专用） ============================
   原版游戏用 MCI 播 CD 音轨：
     MCI_OPEN(devtype=0x204 CD-Audio) → MCI_SET(fmt=TMSF) → MCI_PLAY(from=TMSF(track,0,0,0), to=TMSF(track+1,...), MCI_NOTIFY)
   在 Win11 上没有音频 CD 时系统会返回 262(MCIERR_HARDWARE)。这里直接接管：
     音源优先级 ① <游戏目录>\Music\*.cue + *.bin（CD 数字音轨） ② <游戏目录>\Music\TrackNN.mp3 ③ 都没有 → 返回 262（静音）
   CD 路线：按 cue 的轨起点从 bin 里流式读 2352 字节/扇区的 PCM（44.1k/16bit/立体声，CD 为大端 → 逐字节对换）喂 waveOut。
   MP3 路线：交给系统 MCI mpegvideo 播（系统解码器可用）。
   播完按 MCI_NOTIFY 约定 PostMessage(MM_MCINOTIFY, MCI_NOTIFY_SUCCESSFUL, devid) 给游戏窗口。
   ini: bgm=1（默认开） */
#define BGM_DEVICE_ID     0xB1D0u
#define BGM_MAX_TRACKS    64
#define BGM_NBUF          4
#define BGM_BUFSZ         32768
#define MM_MCI_NOTIFY     0x03B9

typedef struct { DWORD start; DWORD end; int audio; } BgmTrack;

static int   g_bgm_source = 0;          /* 0=无 1=CD 2=MP3 */
static BgmTrack g_bgm_trk[BGM_MAX_TRACKS];
static int   g_bgm_ntrk = 0;
static int   g_bgm_bin_sectors = 0;
static char  g_bgm_bin[MAX_PATH];
static char  g_bgm_music[MAX_PATH];
static int   g_bgm_opened = 0;
static DWORD g_bgm_fmt = 10;            /* MCI_FORMAT_TMSF */
static int   g_bgm_playing = 0;
static int   g_bgm_paused = 0;
static int   g_bgm_cur_track = 0;
static DWORD g_bgm_pos_ms = 0;          /* 当前曲目已播 ms（暂停时冻结） */
static DWORD g_bgm_play_tick = 0;
static DWORD g_bgm_len_ms = 0;
static HWND  g_bgm_cb = NULL;
static int   g_bgm_want_notify = 0;

static HANDLE g_bgm_file = INVALID_HANDLE_VALUE;
static HWAVEOUT g_bgm_wo = NULL;
static HANDLE g_bgm_thread = NULL;
static volatile LONG g_bgm_stop = 0;
static WAVEHDR g_bgm_hdr[BGM_NBUF];
static BYTE   *g_bgm_buf[BGM_NBUF];
static LONGLONG g_bgm_read_pos = 0, g_bgm_read_end = 0;

static char  g_bgm_mp3_alias[32];
static int   g_bgm_mp3_playing = 0;
static volatile LONG g_bgm_mp3_nfy_stop = 0;
static HANDLE g_bgm_mp3_nfy_thread = NULL;

/* MP3 路线没有 CD 线程收尾，需要单独轮询 status position，在自然播完时按 MCI_NOTIFY 约定通知游戏，
   否则游戏会一直等「BGM 播完」的回调（跳关后表现为卡住/停在同一状态）。 */
static DWORD WINAPI bgm_mp3_notify_thread(LPVOID pv)
{
    char ret[128];
    (void)pv;
    for (;;) {
        if (InterlockedCompareExchange(&g_bgm_mp3_nfy_stop, 0, 0)) break;
        Sleep(150);
        if (!g_bgm_mp3_playing) break;
        ret[0] = 0;
        if (!g_real_mciSendStringA || g_real_mciSendStringA("status bgmmp3 position", ret, sizeof(ret), NULL) != 0) break;
        {
            DWORD pos = (DWORD)atol(ret);
            if (g_bgm_len_ms && pos + 250 >= g_bgm_len_ms) {
                if (g_bgm_want_notify && g_bgm_cb)
                {
                    shim_log("bgm: MP3 播完 -> MCI_NOTIFY 给游戏 (pos=%lu len=%lu)", (unsigned long)pos, (unsigned long)g_bgm_len_ms);
                    PostMessageA(g_bgm_cb, MM_MCI_NOTIFY, 1 /*MCI_NOTIFY_SUCCESSFUL*/, (LPARAM)BGM_DEVICE_ID);
                }
                break;
            }
        }
    }
    return 0;
}

static void bgm_stop(void);

static DWORD bgm_read_cue(const char *cuepath)
{
    HANDLE h; DWORD sz, got = 0; char *buf, *line, *save;
    char binname[MAX_PATH] = "";
    int cur = -1;
    DWORD i;

    h = CreateFileA(cuepath, GENERIC_READ, FILE_SHARE_READ, NULL, OPEN_EXISTING, 0, NULL);
    if (h == INVALID_HANDLE_VALUE) return 0;
    sz = GetFileSize(h, NULL);
    if (sz == 0 || sz > 1024 * 1024) { CloseHandle(h); return 0; }
    buf = (char *)malloc(sz + 1);
    if (!buf) { CloseHandle(h); return 0; }
    ReadFile(h, buf, sz, &got, NULL);
    CloseHandle(h);
    buf[got] = 0;
    g_bgm_ntrk = 0;
    for (line = strtok_r(buf, "\r\n", &save); line; line = strtok_r(NULL, "\r\n", &save)) {
        while (*line == ' ' || *line == '\t') line++;
        if (!_strnicmp(line, "FILE", 4)) {
            char *q = strchr(line, '"');
            if (q) { char *e = strchr(q + 1, '"'); if (e) { DWORD n = (DWORD)(e - q - 1); if (n < MAX_PATH) { memcpy(binname, q + 1, n); binname[n] = 0; } } }
        } else if (!_strnicmp(line, "TRACK", 5)) {
            int n = atoi(line + 5);
            int audio = (strstr(line, "AUDIO") != NULL);
            cur = -1;
            if (n >= 0 && n < BGM_MAX_TRACKS) {
                cur = n;
                g_bgm_trk[n].audio = audio;
                g_bgm_trk[n].start = 0xFFFFFFFFu;
                g_bgm_trk[n].end = 0;
                if (n + 1 > g_bgm_ntrk) g_bgm_ntrk = n + 1;
            }
        } else if (!_strnicmp(line, "INDEX", 5) && cur >= 0) {
            int mm, ss, ff;
            if (sscanf(line, "INDEX %*d %d:%d:%d", &mm, &ss, &ff) == 3)
                g_bgm_trk[cur].start = (DWORD)(mm * 60 * 75 + ss * 75 + ff);
        }
    }
    free(buf);
    if (g_bgm_ntrk == 0 || binname[0] == 0) return 0;
    /* 填 end：每轨 end = 下一条 audio 轨起点（或文件末尾） */
    for (i = 1; i < (DWORD)g_bgm_ntrk; i++) {
        DWORD j;
        if (!g_bgm_trk[i].audio || g_bgm_trk[i].start == 0xFFFFFFFFu) continue;
        for (j = i + 1; j < (DWORD)g_bgm_ntrk; j++) {
            if (g_bgm_trk[j].start != 0xFFFFFFFFu) { g_bgm_trk[i].end = g_bgm_trk[j].start; break; }
        }
        if (g_bgm_trk[i].end == 0) g_bgm_trk[i].end = (DWORD)g_bgm_bin_sectors;
    }
    {
        char *slash = strrchr(cuepath, '\\');
        DWORD n = slash ? (DWORD)(slash - cuepath + 1) : 0;
        if (n + strlen(binname) < MAX_PATH) { memcpy(g_bgm_bin, cuepath, n); strcpy(g_bgm_bin + n, binname); }
    }
    return 1;
}

static void bgm_init(void)
{
    char dir[MAX_PATH], pat[MAX_PATH];
    WIN32_FIND_DATAA fd;
    HANDLE hf;
    if (!g_bgm || g_bgm_source) return;
    GetModuleFileNameA(NULL, dir, MAX_PATH);
    { char *p = strrchr(dir, '\\'); if (p) *p = 0; }
    _snprintf(g_bgm_music, sizeof(g_bgm_music), "%s\\Music", dir);
    g_bgm_music[sizeof(g_bgm_music) - 1] = 0;

    /* ① cd 镜像：Music\*.cue + 对应 bin */
    _snprintf(pat, sizeof(pat), "%s\\*.cue", g_bgm_music);
    hf = FindFirstFileA(pat, &fd);
    if (hf == INVALID_HANDLE_VALUE)
    {
        shim_log("bgm: 没找到 CD cue（%s，GetLastError=%lu）", pat, (unsigned long)GetLastError());
    }
    else
    {
        char cue[MAX_PATH];
        _snprintf(cue, sizeof(cue), "%s\\%s", g_bgm_music, fd.cFileName);
        cue[sizeof(cue) - 1] = 0;
        g_bgm_bin_sectors = 0;
        if (!bgm_read_cue(cue))
        {
            shim_log("bgm: cue 解析失败 '%s'（继续尝试 MP3）", cue);
        }
        else
        {
            HANDLE hb = CreateFileA(g_bgm_bin, GENERIC_READ, FILE_SHARE_READ, NULL, OPEN_EXISTING, 0, NULL);
            if (hb == INVALID_HANDLE_VALUE)
            {
                shim_log("bgm: 打不开 CD bin '%s'（GetLastError=%lu，继续尝试 MP3）", g_bgm_bin, (unsigned long)GetLastError());
            }
            else
            {
                LARGE_INTEGER li; li.QuadPart = 0;
                LONGLONG total = 0;
                if (GetFileSizeEx(hb, &li)) total = li.QuadPart;
                CloseHandle(hb);
                if (total > 0) {
                    g_bgm_bin_sectors = (int)(total / 2352);
                    /* 修正末轨 end */
                    { int i; for (i = 1; i < g_bgm_ntrk; i++)
                        if (g_bgm_trk[i].audio && g_bgm_trk[i].start != 0xFFFFFFFFu && !g_bgm_trk[i].end)
                            g_bgm_trk[i].end = (DWORD)g_bgm_bin_sectors; }
                    g_bgm_source = 1;
                    shim_log("bgm: source=CD bin='%s' (%d 扇区, %d 轨, 末轨 end=%lu)", g_bgm_bin, g_bgm_bin_sectors, g_bgm_ntrk,
                             (unsigned long)(g_bgm_ntrk > 0 ? g_bgm_trk[g_bgm_ntrk - 1].end : 0));
                }
                else shim_log("bgm: CD bin 尺寸为 0 '%s'", g_bgm_bin);
            }
        }
        FindClose(hf);
    }
    /* ② mp3：Music\Track02.mp3 起 */
    if (!g_bgm_source) {
        char mp3[MAX_PATH];
        _snprintf(mp3, sizeof(mp3), "%s\\Track02.mp3", g_bgm_music);
        if (GetFileAttributesA(mp3) != INVALID_FILE_ATTRIBUTES) {
            g_bgm_source = 2;
            shim_log("bgm: source=MP3 dir='%s'", g_bgm_music);
        }
    }
    if (!g_bgm_source) shim_log("bgm: 没有找到 Music\\*.cue+*.bin 或 Music\\TrackNN.mp3 → 不播放 BGM");
}

static int bgm_track_exists(int t)
{
    if (t <= 0 || t >= g_bgm_ntrk) return 0;
    return g_bgm_trk[t].audio && g_bgm_trk[t].start != 0xFFFFFFFFu;
}

static LONGLONG bgm_sector_bytes(DWORD sector) { return (LONGLONG)sector * 2352; }

static DWORD WINAPI bgm_wave_thread(LPVOID pv)
{
    int i;
    (void)pv;
    for (;;) {
        int wrote = 0, any = 0;
        if (InterlockedCompareExchange(&g_bgm_stop, 0, 0)) break;
        for (i = 0; i < BGM_NBUF; i++) {
            if (g_bgm_hdr[i].dwBufferLength && !(g_bgm_hdr[i].dwFlags & WHDR_DONE)) { any = 1; continue; }
            if (g_bgm_hdr[i].dwBufferLength) {
                waveOutUnprepareHeader(g_bgm_wo, &g_bgm_hdr[i], sizeof(WAVEHDR));
                g_bgm_hdr[i].dwBufferLength = 0;
            }
            if (g_bgm_read_pos >= g_bgm_read_end) continue;
            {
                LARGE_INTEGER li; DWORD chunk, got = 0;
                li.QuadPart = g_bgm_read_pos;
                SetFilePointerEx(g_bgm_file, li, NULL, FILE_BEGIN);
                chunk = (DWORD)(g_bgm_read_end - g_bgm_read_pos);
                if (chunk > BGM_BUFSZ) chunk = BGM_BUFSZ;
                if (!ReadFile(g_bgm_file, g_bgm_buf[i], chunk, &got, NULL) || got == 0) { g_bgm_read_pos = g_bgm_read_end; continue; }
                if (g_bgm_swap) { DWORD k; for (k = 0; k + 1 < got; k += 2) { BYTE t = g_bgm_buf[i][k]; g_bgm_buf[i][k] = g_bgm_buf[i][k + 1]; g_bgm_buf[i][k + 1] = t; } }
                g_bgm_read_pos += got;
                g_bgm_hdr[i].dwBufferLength = got;
                waveOutPrepareHeader(g_bgm_wo, &g_bgm_hdr[i], sizeof(WAVEHDR));
                waveOutWrite(g_bgm_wo, &g_bgm_hdr[i], sizeof(WAVEHDR));
                wrote = 1; any = 1;
            }
        }
        if (!wrote && !any && g_bgm_read_pos >= g_bgm_read_end) break;
        Sleep(wrote ? 5 : 15);
    }
    /* 等最后几块播完 */
    for (;;) {
        int any = 0;
        for (i = 0; i < BGM_NBUF; i++) if (g_bgm_hdr[i].dwBufferLength && !(g_bgm_hdr[i].dwFlags & WHDR_DONE)) any = 1;
        if (!any) break;
        Sleep(20);
    }
    if (g_bgm_want_notify && g_bgm_cb) PostMessageA(g_bgm_cb, MM_MCI_NOTIFY, 1 /*MCI_NOTIFY_SUCCESSFUL*/, (LPARAM)BGM_DEVICE_ID);
    return 0;
}

static void bgm_stop(void)
{
    /* 先关通知：停机/切歌过程中绝不能给游戏发 MCI_NOTIFY_SUCCESSFUL，
       否则游戏会误以为当前 BGM 播完 → 立刻重播/切歌（表现为「播几秒就从头开始」）。 */
    g_bgm_want_notify = 0;
    g_bgm_cb = NULL;
    InterlockedExchange(&g_bgm_stop, 1);
    /* 先 waveOutReset 把「等缓冲播完」的线程立刻放出来，再做 Wait；
       否则旧代码先 Wait 2 s，切关时每次换 BGM 都会卡住游戏主线程。 */
    if (g_bgm_wo) waveOutReset(g_bgm_wo);
    if (g_bgm_thread)
    {
        DWORD wr = WaitForSingleObject(g_bgm_thread, 1500);
        if (wr != WAIT_OBJECT_0) shim_log("bgm: 播放线程 1.5s 内未退出（继续清理）");
        CloseHandle(g_bgm_thread);
        g_bgm_thread = NULL;
    }
    if (g_bgm_wo) {
        int i;
        waveOutReset(g_bgm_wo);
        for (i = 0; i < BGM_NBUF; i++) if (g_bgm_hdr[i].dwBufferLength) { waveOutUnprepareHeader(g_bgm_wo, &g_bgm_hdr[i], sizeof(WAVEHDR)); g_bgm_hdr[i].dwBufferLength = 0; }
        waveOutClose(g_bgm_wo); g_bgm_wo = NULL;
    }
    if (g_bgm_mp3_nfy_thread) {
        InterlockedExchange(&g_bgm_mp3_nfy_stop, 1);
        WaitForSingleObject(g_bgm_mp3_nfy_thread, 500);
        CloseHandle(g_bgm_mp3_nfy_thread);
        g_bgm_mp3_nfy_thread = NULL;
        InterlockedExchange(&g_bgm_mp3_nfy_stop, 0);
    }
    if (g_bgm_mp3_playing && g_real_mciSendStringA) { g_real_mciSendStringA("stop bgmmp3", NULL, 0, NULL); g_real_mciSendStringA("close bgmmp3", NULL, 0, NULL); }
    g_bgm_mp3_playing = 0;
    g_bgm_playing = 0; g_bgm_paused = 0;
    g_bgm_want_notify = 0; g_bgm_cb = NULL;
    InterlockedExchange(&g_bgm_stop, 0);
}

/* 检测 CD 音轨 PCM 字节序，返回 1 = 需要按大端读并交换成小端；0 = 已是小端、直读。
   判据：音乐相邻样点连续 → mean|Δsample|/rms 小；字节序读错时样点呈噪声 → 比值接近 1。
   注意：本工程的 CD1.bin 是重建镜像，音频段为**小端**（真 CD-DA 应是大端），所以不能无条件交换。
   轨起点可能有静音前导（实测轨2 约 0.30 s），要向后扫到有声音的窗口再判断。 */
static int bgm_detect_swap(void)
{
    BYTE buf[8192];
    int attempt;
    if (g_bgm_swap_cfg >= 0) return g_bgm_swap_cfg;
    for (attempt = 0; attempt < 96; attempt++) {          /* 最多扫 ~3 s（96 × 8192 B ≈ 1.86 s 音频） */
        LARGE_INTEGER li;
        DWORD got = 0;
        double rms[2] = { 0.0, 0.0 }, dif[2] = { 0.0, 0.0 };
        int n, i;
        li.QuadPart = g_bgm_read_pos + (LONGLONG)attempt * 4096;   /* 步进 4096 B（半个窗口，保证重叠） */
        SetFilePointerEx(g_bgm_file, li, NULL, FILE_BEGIN);
        if (!ReadFile(g_bgm_file, buf, sizeof(buf), &got, NULL) || got < 4096) return 0;
        n = (int)(got / 2);
        for (i = 0; i < n; i++) {
            short le = (short)(unsigned short)(buf[2 * i] | (buf[2 * i + 1] << 8));
            short be = (short)(unsigned short)((buf[2 * i] << 8) | buf[2 * i + 1]);
            rms[0] += (double)le * le;
            rms[1] += (double)be * be;
            if (i) {
                short ple = (short)(unsigned short)(buf[2 * i - 2] | (buf[2 * i - 1] << 8));
                short pbe = (short)(unsigned short)((buf[2 * i - 2] << 8) | buf[2 * i - 1]);
                dif[0] += fabs((double)le - ple);
                dif[1] += fabs((double)be - pbe);
            }
        }
        rms[0] = sqrt(rms[0] / n);
        rms[1] = sqrt(rms[1] / n);
        if (rms[0] < 1500.0 && rms[1] < 1500.0) continue;   /* 太安静，判不准：继续往后找 */
        dif[0] /= (n - 1);
        dif[1] /= (n - 1);
        {
            double r0 = dif[0] / rms[0];   /* 小端读法的平滑度 */
            double r1 = dif[1] / rms[1];   /* 大端读法的平滑度 */
            double big = (r0 > r1) ? r0 : r1;
            int swap;
            if (fabs(r1 - r0) < 0.20 * big) continue;      /* 两种读法差不多（安静/噪声段），跳过 */
            swap = (r1 < r0) ? 1 : 0;      /* 大端读更平滑 ⇒ 源是大端 ⇒ 需交换 */
            shim_log("bgm: CD 字节序检测 -> %s (窗口 %d, rms_le=%.0f rms_be=%.0f 平滑度 le=%.2f be=%.2f)",
                     swap ? "大端→交换" : "小端直读", attempt, rms[0], rms[1], r0, r1);
            return swap;
        }
    }
    shim_log("bgm: CD 字节序无法可靠判定，默认小端直读（如实际是大端 CD 镜像，设 bin\\shim.ini bgm_swap=1）");
    return 0;
}

static void bgm_play_cd(int track, DWORD start_sec, DWORD from_off_sectors)
{
    WAVEFORMATEX wf;
    DWORD tid;
    DWORD start_sect, end_sect;
    int i;
    if (!bgm_track_exists(track)) { shim_log("bgm: CD 无第 %d 轨", track); return; }
    start_sect = g_bgm_trk[track].start + from_off_sectors;
    end_sect = g_bgm_trk[track].end;
    if (end_sect <= start_sect) return;
    if (g_bgm_file == INVALID_HANDLE_VALUE) {
        g_bgm_file = CreateFileA(g_bgm_bin, GENERIC_READ, FILE_SHARE_READ, NULL, OPEN_EXISTING, 0, NULL);
        if (g_bgm_file == INVALID_HANDLE_VALUE) { shim_log("bgm: 打不开 CD bin"); return; }
    }
    for (i = 0; i < BGM_NBUF; i++) { if (!g_bgm_buf[i]) g_bgm_buf[i] = (BYTE *)malloc(BGM_BUFSZ); ZeroMemory(&g_bgm_hdr[i], sizeof(WAVEHDR)); g_bgm_hdr[i].lpData = (LPSTR)g_bgm_buf[i]; }
    ZeroMemory(&wf, sizeof(wf));
    wf.wFormatTag = WAVE_FORMAT_PCM; wf.nChannels = 2; wf.nSamplesPerSec = 44100;
    wf.wBitsPerSample = 16; wf.nBlockAlign = 4; wf.nAvgBytesPerSec = 176400;
    if (waveOutOpen(&g_bgm_wo, WAVE_MAPPER, &wf, 0, 0, CALLBACK_NULL) != MMSYSERR_NOERROR) { shim_log("bgm: waveOutOpen 失败"); g_bgm_wo = NULL; return; }
    InterlockedExchange(&g_bgm_stop, 0);
    g_bgm_read_pos = bgm_sector_bytes(start_sect);
    g_bgm_read_end = bgm_sector_bytes(end_sect);
    g_bgm_swap = bgm_detect_swap();
    g_bgm_playing = 1; g_bgm_paused = 0;
    g_bgm_cur_track = track;
    g_bgm_len_ms = (DWORD)(((LONGLONG)(end_sect - start_sect)) * 1000 / 75);
    g_bgm_pos_ms = 0; g_bgm_play_tick = GetTickCount();
    g_bgm_thread = CreateThread(NULL, 0, bgm_wave_thread, NULL, 0, &tid);
    shim_log("bgm: CD 播放 轨%d (%lu..%lu 扇区, %lu ms)", track, (unsigned long)start_sect, (unsigned long)end_sect, (unsigned long)g_bgm_len_ms);
}

static void bgm_play_mp3(int track)
{
    char path[MAX_PATH], cmd[1024], ret[256];
    int attempt;
    if (!g_real_mciSendStringA) return;
    _snprintf(path, sizeof(path), "%s\\Track%02d.mp3", g_bgm_music, track);
    path[sizeof(path) - 1] = 0;
    if (GetFileAttributesA(path) == INVALID_FILE_ATTRIBUTES) { shim_log("bgm: 没有 %s", path); return; }
    _snprintf(g_bgm_mp3_alias, sizeof(g_bgm_mp3_alias), "bgmmp3");
    /* 先清掉可能残留的 alias（游戏会在切歌时快速 CLOSE→OPEN，MCI 偶尔还没释放完） */
    g_real_mciSendStringA("stop bgmmp3", NULL, 0, NULL);
    g_real_mciSendStringA("close bgmmp3", NULL, 0, NULL);
    _snprintf(cmd, sizeof(cmd), "open \"%s\" type mpegvideo alias bgmmp3", path);
    for (attempt = 0; attempt < 4; attempt++) {
        int rc;
        ret[0] = 0;
        rc = g_real_mciSendStringA(cmd, ret, sizeof(ret), NULL);
        if (rc == 0) break;
        Sleep(80);
    }
    if (attempt >= 4) { shim_log("bgm: MP3 open 失败 rc ret='%s' path='%s'", ret, path); return; }
    g_real_mciSendStringA("set bgmmp3 time format milliseconds", NULL, 0, NULL);
    ret[0] = 0;
    g_real_mciSendStringA("status bgmmp3 length", ret, sizeof(ret), NULL);
    g_bgm_len_ms = (DWORD)atol(ret);
    if (g_real_mciSendStringA("play bgmmp3 from 0", NULL, 0, NULL) != 0) { g_real_mciSendStringA("close bgmmp3", NULL, 0, NULL); shim_log("bgm: MP3 play 失败"); return; }
    g_bgm_mp3_playing = 1; g_bgm_playing = 1; g_bgm_paused = 0;
    g_bgm_cur_track = track; g_bgm_pos_ms = 0; g_bgm_play_tick = GetTickCount();
    InterlockedExchange(&g_bgm_stop, 0);
    /* 若游戏这次 PLAY 带 MCI_NOTIFY，起一个轮询线程在自然播完时回回调（与 CD 路线行为一致） */
    if (g_bgm_want_notify && g_bgm_cb && !g_bgm_mp3_nfy_thread) {
        DWORD ntid;
        InterlockedExchange(&g_bgm_mp3_nfy_stop, 0);
        g_bgm_mp3_nfy_thread = CreateThread(NULL, 0, bgm_mp3_notify_thread, NULL, 0, &ntid);
    }
    shim_log("bgm: MP3 播放 轨%d (%lu ms) notify=%d '%s'", track, (unsigned long)g_bgm_len_ms,
             g_bgm_want_notify ? 1 : 0, path);
}

static void bgm_play(int track, DWORD from_off_sectors, DWORD to_flags, HWND cb, int notify)
{
    if (!g_bgm_source) return;
    bgm_stop();
    if (notify) { g_bgm_cb = cb; g_bgm_want_notify = 1; }
    (void)to_flags;
    if (g_bgm_source == 1) bgm_play_cd(track, 0, from_off_sectors);
    else bgm_play_mp3(track);
}

/* MCI 模拟：返回 1 表示已处理 */
static int bgm_mci(UINT id, UINT msg, DWORD_PTR p1, DWORD_PTR p2, UINT *rc_out)
{
    if (!g_bgm) return 0;
    if (msg == 0x0803 /* MCI_OPEN */ && p2) {
        MCI_OPEN_PARMSA *op = (MCI_OPEN_PARMSA *)(UINT_PTR)p2;
        UINT devtype = (UINT)(UINT_PTR)op->lpstrDeviceType;
        int is_cd = ((p1 & 0x1000) && devtype == 0x204);   /* MCI_OPEN_TYPE_ID + CD-Audio */
        if (!is_cd) return 0;
        op->wDeviceID = (MCIDEVICEID)BGM_DEVICE_ID;
        g_bgm_opened = 1;
        *rc_out = 0;
        shim_log("bgm: MCI_OPEN CD-Audio 已接管 -> id=0x%X", BGM_DEVICE_ID);
        return 1;
    }
    if (id != (UINT)BGM_DEVICE_ID) return 0;
    switch (msg) {
    case 0x080D: /* MCI_SET */
        if (p2 && !IsBadReadPtr((void *)(UINT_PTR)p2, sizeof(MCI_SET_PARMS))) {
            MCI_SET_PARMS *sp = (MCI_SET_PARMS *)(UINT_PTR)p2;
            if (sp->dwTimeFormat != 0xFFFFFFFFu) g_bgm_fmt = sp->dwTimeFormat;
        }
        *rc_out = 0; return 1;
    case 0x0806: { /* MCI_PLAY */
        int track = 2, notify = 0; DWORD from = 0, to = 0, off = 0;
        HWND cb = NULL;
        if (p2 && !IsBadReadPtr((void *)(UINT_PTR)p2, sizeof(MCI_PLAY_PARMS))) {
            MCI_PLAY_PARMS *pp = (MCI_PLAY_PARMS *)(UINT_PTR)p2;
            cb = (HWND)(UINT_PTR)pp->dwCallback;
            if (p1 & 0x4 /* MCI_FROM */) {
                from = (DWORD)pp->dwFrom;
                if (g_bgm_fmt == 10 /* TMSF */) {
                    track = (int)(from & 0xFF);
                    off = (((from >> 8) & 0xFF) * 60 + ((from >> 16) & 0xFF)) * 75 + ((from >> 24) & 0xFF);
                } else track = 2;
            }
            if (p1 & 0x8 /* MCI_TO */) to = (DWORD)pp->dwTo;
        }
        notify = (p1 & 0x1) != 0;   /* MCI_NOTIFY */
        shim_log("bgm: MCI_PLAY track=%d off=%lu to=0x%08lX notify=%d flags=0x%08lX source=%d",
                 track, (unsigned long)off, (unsigned long)to, notify ? 1 : 0, (unsigned long)p1, g_bgm_source);
        if (g_bgm_source) { bgm_play(track, off, to, cb, notify); *rc_out = 0; }
        else { *rc_out = 262; shim_log("bgm: 无音源 → MCIERR_HARDWARE(262)，静音"); }
        return 1;
    }
    case 0x0808: /* MCI_STOP */
        bgm_stop(); *rc_out = 0; return 1;
    case 0x0809: /* MCI_PAUSE */
        if (g_bgm_wo) waveOutPause(g_bgm_wo);
        if (g_bgm_mp3_playing && g_real_mciSendStringA) g_real_mciSendStringA("pause bgmmp3", NULL, 0, NULL);
        g_bgm_paused = 1; g_bgm_pos_ms = GetTickCount() - g_bgm_play_tick;
        *rc_out = 0; return 1;
    case 0x0807: /* MCI_SEEK */
        *rc_out = 0; return 1;
    case 0x0804: /* MCI_CLOSE */
        bgm_stop(); g_bgm_opened = 0; *rc_out = 0; return 1;
    case 0x0814: { /* MCI_STATUS */
        MCI_STATUS_PARMS *st;
        if (!p2 || IsBadReadPtr((void *)(UINT_PTR)p2, sizeof(MCI_STATUS_PARMS))) { *rc_out = 274; return 1; }
        st = (MCI_STATUS_PARMS *)(UINT_PTR)p2;
        {
            DWORD item = (DWORD)st->dwItem;
            if (item & 0x100 /* MCI_STATUS_ITEM */) {
                DWORD kind = item & 0xFF;
                switch (kind) {
                case 0x1: st->dwReturn = g_bgm_len_ms; break;          /* LENGTH */
                case 0x2: st->dwReturn = (g_bgm_paused) ? g_bgm_pos_ms : (g_bgm_playing ? (GetTickCount() - g_bgm_play_tick) : 0); break; /* POSITION */
                case 0x3: { int i, n = 0; for (i = 1; i < g_bgm_ntrk; i++) if (bgm_track_exists(i)) n++; st->dwReturn = n; } break; /* NUMBER_OF_TRACKS */
                case 0x4: st->dwReturn = g_bgm_playing ? (g_bgm_paused ? 0x20D : 0x20E) : 0x20F; break; /* MODE */
                case 0x5: st->dwReturn = (g_bgm_source != 0); break;   /* MEDIA_PRESENT */
                case 0x6: st->dwReturn = g_bgm_fmt; break;             /* TIME_FORMAT */
                case 0x7: st->dwReturn = 1; break;                     /* READY */
                case 0x8: st->dwReturn = (DWORD)g_bgm_cur_track; break;/* CURRENT_TRACK */
                default: st->dwReturn = 0; break;
                }
            } else st->dwReturn = 0;
        }
        *rc_out = 0; return 1;
    }
    case 0x080B: /* MCI_GETDEVCAPS */
        if (p2 && !IsBadReadPtr((void *)(UINT_PTR)p2, sizeof(MCI_GETDEVCAPS_PARMS))) {
            MCI_GETDEVCAPS_PARMS *gp = (MCI_GETDEVCAPS_PARMS *)(UINT_PTR)p2;
            gp->dwReturn = 1;
        }
        *rc_out = 0; return 1;
    default:
        *rc_out = 0; return 1;   /* 其它 CD 设备消息一律假成功 */
    }
}

static void install_window(HWND hwnd)
{
    if (!hwnd) return;
    if (g_hwnd == hwnd) return;
    g_hwnd = hwnd;

    if (!g_oldproc) {
        g_oldproc = (WNDPROC)SetWindowLongPtrW(hwnd, GWLP_WNDPROC, (LONG_PTR)shim_wndproc);
        shim_log("window: subclass installed hwnd=0x%08lX old=0x%08lX",
                 (unsigned long)(ULONG_PTR)hwnd, (unsigned long)(ULONG_PTR)g_oldproc);
    }

    if (!g_in_ready && (g_input || g_skip_intro)) { input_init(); SetTimer(hwnd, 0x5A17, 500, NULL); }
    if (g_hook_on_window) g_hook_on_window(hwnd);
    /* 主线程 EIP 采样（诊断卡死用） */
    if (g_watchdog && g_main_tid == 0) {
        g_main_tid = GetCurrentThreadId();
        start_watchdog();
    }

    /* IAT 补丁放在窗口创建后做：DllMain 里 LoadLibrary(_inmm.dll) 会拖慢启动（实测片头变慢） */
    if (!g_iat_patched) {
        g_iat_patched = 1;
        patch_gdi_iat();
        if (g_bgm || g_mci_log) patch_mci_log_iat();
        if (g_bgm) bgm_init();
    }

    if (g_windowed && !g_win_resized) {
        LONG style = GetWindowLongW(hwnd, GWL_STYLE);
        LONG ex    = GetWindowLongW(hwnd, GWL_EXSTYLE);
        RECT r;
        GetWindowRect(hwnd, &r);
        shim_log("window: before style=0x%08lX ex=0x%08lX rect=(%ld,%ld)-(%ld,%ld)",
                 (unsigned long)style, (unsigned long)ex, r.left, r.top, r.right, r.bottom);

        if (g_border) {
            /* 普通窗口：可拖动/可缩放/有标题栏，客户区初始 640*scale x 480*scale，居中摆放 */
            apply_border_window(hwnd, 1);
            GetClientRect(hwnd, &r);
            GetWindowRect(hwnd, &g_win_rect);
            g_win_resized = 1;
            shim_log("window: border window ready (client=%ldx%ld, scale=%lu)",
                     r.right, r.bottom, (unsigned long)(g_present_scale ? g_present_scale : 1));
        } else {
            /* 旧模式：去掉标题栏/边框，固定 640x480 放在 (0,0)：屏幕坐标与客户区坐标保持同原点，
               这样无论游戏读屏幕坐标还是客户区坐标，鼠标都还是 0..639 / 0..479 */
            style = (style & ~(WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_DLGFRAME | WS_BORDER)) | WS_POPUP | WS_VISIBLE;
            SetWindowLongW(hwnd, GWL_STYLE, style);
            SetWindowPos(hwnd, HWND_TOP, 0, 0,
                         640 * (int)(g_present_scale ? g_present_scale : 1),
                         480 * (int)(g_present_scale ? g_present_scale : 1),
                         SWP_FRAMECHANGED | SWP_SHOWWINDOW | SWP_NOACTIVATE);
            GetClientRect(hwnd, &r);
            shim_log("window: after client=%ldx%ld scale=%lu", r.right, r.bottom, (unsigned long)(g_present_scale ? g_present_scale : 1));
            GetWindowRect(hwnd, &g_win_rect);
            g_win_resized = 1;
            shim_log("window: resized to %ldx%ld at (0,0)", 640L*(long)(g_present_scale?g_present_scale:1), 480L*(long)(g_present_scale?g_present_scale:1));
        }
    }
}

/* ============================ 片头 AVI 铺满窗口 ============================ */
/*
 * 片头 AVI 不经过 DirectDraw：游戏用 AVIFile 把视频解成 320x240 的 DIB，
 * 再 SetDIBitsToDevice(hdc, 0, 0, 320, 240, ...) 直接画到窗口 DC
 * （实测 55 s 内 49,428 次，全部是 320x240 @ (0,0)），完全绕过中间层的 8bpp 呈现管线。
 * 结果：窗口 1280x960 时片头只占左上角一小块，其余是黑的/旧像素。
 *
 * 做法：给「游戏 exe 的导入表（IAT）」打补丁，只替换 gdi32!SetDIBitsToDevice 与
 * gdi32!StretchDIBits 两个函数指针；检测到 320x240 整帧且目标是本进程窗口 DC 时，
 * 改成按整数倍铺满客户区（居中 + COLORONCOLOR 最近邻）。DLL 自己的 gdi32 调用不受影响。
 */
typedef int (WINAPI *PFN_SetDIBitsToDevice)(HDC,int,int,DWORD,DWORD,int,int,UINT,UINT,const void*,const BITMAPINFO*,UINT);
typedef int (WINAPI *PFN_StretchDIBits)(HDC,int,int,int,int,int,int,int,int,const void*,const BITMAPINFO*,UINT,DWORD);
typedef BOOL (WINAPI *PFN_DrawDibDraw)(HDRAWDIB,HDC,int,int,int,int,LPBITMAPINFOHEADER,LPVOID,int,int,int,int,UINT);

static PFN_SetDIBitsToDevice g_real_SetDIBits = NULL;
static PFN_StretchDIBits     g_real_StretchDIBits = NULL;
static PFN_DrawDibDraw       g_real_DrawDibDraw = NULL;
static int g_avi_seen = 0;
static int g_avi_seen2 = 0;

/* 按整数倍把 sw x sh 的视频铺满客户区，返回居中后的矩形 */
static int avi_fill_rect(int sw, int sh, int *pdx, int *pdy, int *pdw, int *pdh)
{
    RECT rc;
    int cw, ch, s;
    if (sw <= 0 || sh <= 0) return 0;
    if (!g_hwnd || !GetClientRect(g_hwnd, &rc)) return 0;
    cw = rc.right; ch = rc.bottom;
    if (cw <= 0 || ch <= 0) return 0;
    s = cw / sw;
    if (ch / sh < s) s = ch / sh;
    if (s < 1) s = 1;
    *pdw = sw * s; *pdh = sh * s;
    *pdx = (cw - *pdw) / 2; *pdy = (ch - *pdh) / 2;
    return 1;
}

/* 目标 DC 是否属于本进程窗口（AVI 画到窗口 DC；内存 DC 不改写） */
static int dc_is_window(HDC dc)
{
    HWND w = WindowFromDC(dc);
    DWORD pid = 0;
    if (!w) return 0;
    GetWindowThreadProcessId(w, &pid);
    return pid == GetCurrentProcessId();
}

static int WINAPI shim_SetDIBitsToDevice(HDC hdc, int x, int y, DWORD w, DWORD h,
                                         int sx, int sy, UINT start, UINT lines,
                                         const void *bits, const BITMAPINFO *bmi, UINT usage)
{
    if (g_avi_fill && w == 320 && h == 240 && lines == h && dc_is_window(hdc)) {
        int dx, dy, dw, dh;
        if (avi_fill_rect((int)w, (int)h, &dx, &dy, &dw, &dh) && g_real_StretchDIBits) {
            if (!g_avi_seen) {
                g_avi_seen = 1;
                shim_log("avi: 320x240 frame -> stretch to %dx%d at (%d,%d)", dw, dh, dx, dy);
            }
            SetStretchBltMode(hdc, COLORONCOLOR);
            return g_real_StretchDIBits(hdc, dx, dy, dw, dh, sx, sy, (int)w, (int)h, bits, bmi, usage, SRCCOPY);
        }
    }
    return g_real_SetDIBits(hdc, x, y, w, h, sx, sy, start, lines, bits, bmi, usage);
}

static int WINAPI shim_StretchDIBits(HDC hdc, int x, int y, int dw, int dh,
                                     int sx, int sy, int sw, int sh,
                                     const void *bits, const BITMAPINFO *bmi, UINT usage, DWORD rop)
{
    if (g_avi_fill && sw == 320 && sh == 240 && dw == 320 && dh == 240 && dc_is_window(hdc)) {
        int dx, dy, ndw, ndh;
        if (avi_fill_rect(sw, sh, &dx, &dy, &ndw, &ndh)) {
            SetStretchBltMode(hdc, COLORONCOLOR);
            return g_real_StretchDIBits(hdc, dx, dy, ndw, ndh, sx, sy, sw, sh, bits, bmi, usage, rop);
        }
    }
    return g_real_StretchDIBits(hdc, x, y, dw, dh, sx, sy, sw, sh, bits, bmi, usage, rop);
}

/* 游戏真正的 AVI 渲染入口：MSVFW32!DrawDibDraw（objdump 确认 exe 直接导入这个）。
   注意签名第一个参数是 HDRAWDIB（早期漏了它 → 参数整体错位、直接崩在 DLL 里）。
   它内部才会去调 gdi32!SetDIBitsToDevice，所以必须拦这一层。 */
static BOOL WINAPI shim_DrawDibDraw(HDRAWDIB hdd, HDC hdc, int xDst, int yDst, int dxDst, int dyDst,
                                    LPBITMAPINFOHEADER lpbi, LPVOID lpBits,
                                    int xSrc, int ySrc, int dxSrc, int dySrc, UINT wFlags)
{
    static int dbg = 0;
    if (dbg == 0) {
        HWND dw = WindowFromDC(hdc);
        RECT dr = {0,0,0,0};
        char cls[64] = "?";
        dbg = 1;
        if (dw) { GetClassNameA(dw, cls, sizeof(cls)); GetClientRect(dw, &dr); }
        shim_log("avi: DrawDibDraw first call hdc=%p dcwin=%p cls=%s dcrect=%ldx%ld dst=(%d,%d,%d,%d) bi=%dx%d bpp=%d bits=%p",
                 (void *)hdc, (void *)dw, cls, dr.right, dr.bottom,
                 xDst, yDst, dxDst, dyDst,
                 lpbi ? (int)lpbi->biWidth : -1, lpbi ? (int)lpbi->biHeight : -1,
                 lpbi ? (int)lpbi->biBitCount : -1, lpBits);
    }
    if (g_avi_fill && dc_is_window(hdc)) {
        /* 游戏传 dxSrc/dySrc = -1 表示「用 biWidth/biHeight」；
           注意 lpBits 常为 NULL（DrawDib 用自己 DrawDibBegin 的内部缓冲），
           所以不能自己 StretchDIBits，而是把「目标矩形」换掉、仍交给 DrawDib 缩放。 */
        int sw = (dxSrc > 0) ? dxSrc : (lpbi ? (int)lpbi->biWidth : 0);
        int sh = (dySrc > 0) ? dySrc : (lpbi ? (int)lpbi->biHeight : 0);
        int dx, dy, dw, dh;
        if (sw > 0 && sh > 0 && avi_fill_rect(sw, sh, &dx, &dy, &dw, &dh) &&
            (dw > sw || dh > sh)) {          /* 只在需要放大时接管 */
            BOOL ok;
            if (!g_avi_seen) {
                g_avi_seen = 1;
                shim_log("avi: %dx%d frame -> filled %dx%d at (%d,%d) via DrawDib", sw, sh, dw, dh, dx, dy);
            }
            ok = g_real_DrawDibDraw(hdd, hdc, dx, dy, dw, dh, lpbi, lpBits,
                                    xSrc, ySrc, dxSrc, dySrc, wFlags);
            if (!ok && !g_avi_seen2) {
                g_avi_seen2 = 1;
                shim_log("avi: scaled DrawDibDraw failed (%lu)", (unsigned long)GetLastError());
            }
            if (ok) return ok;
        }
    }
    return g_real_DrawDibDraw(hdd, hdc, xDst, yDst, dxDst, dyDst, lpbi, lpBits,
                              xSrc, ySrc, dxSrc, dySrc, wFlags);
}

/* 给游戏 exe 的导入表打补丁（只动 gdi32 两个函数 + msvfw32!DrawDibDraw） */
/* ============================ MCI 调用日志（诊断用） ============================ */
static int g_mci_nlog[64];

static int mci_should_log(UINT msg)
{
    int k = (int)((msg >> 2) & 0x3F);
    int n = ++g_mci_nlog[k];
    return (n <= 8) || ((n % 250) == 0);
}

static UINT WINAPI shim_mciSendCommandA(UINT id, UINT msg, DWORD_PTR p1, DWORD_PTR p2)
{
    UINT rc;
    if (g_bgm) {
        UINT brc = 0;
        if (bgm_mci(id, msg, p1, p2, &brc)) {
            if (g_mci_log) shim_log("mci: [bgm] cmd=0x%04X id=0x%X -> %u", msg, id, brc);
            return brc;
        }
    }
    if (msg == 0x0803 /* MCI_OPEN */) {
        MCI_OPEN_PARMSA *op = (MCI_OPEN_PARMSA *)(UINT_PTR)p2;
        shim_log("mci: OPEN flags=0x%08lX p2=0x%08lX", (unsigned long)p1, (unsigned long)p2);
        if (op && !IsBadReadPtr(op, sizeof(MCI_OPEN_PARMSA))) {
            shim_log("mci:   devtypeRaw=0x%08lX", (unsigned long)(UINT_PTR)op->lpstrDeviceType);
            if (!(p1 & 0x1000) && op->lpstrDeviceType && !IsBadReadPtr(op->lpstrDeviceType, 1))
                shim_log("mci:   devtype='%s'", op->lpstrDeviceType);
            if (op->lpstrElementName && !IsBadReadPtr(op->lpstrElementName, 1))
                shim_log("mci:   elem='%s'", op->lpstrElementName);
            if (op->lpstrAlias && !IsBadReadPtr(op->lpstrAlias, 1))
                shim_log("mci:   alias='%s'", op->lpstrAlias);
        } else {
            shim_log("mci:   parms pointer unreadable");
        }
    } else if (mci_should_log(msg)) {
        shim_log("mci: cmd=0x%04X id=%u p1=0x%08lX p2=0x%08lX", msg, id,
                 (unsigned long)p1, (unsigned long)p2);
        if (msg == 0x080D /* MCI_SET */ && p2 && !IsBadReadPtr((void *)(UINT_PTR)p2, sizeof(MCI_SET_PARMS))) {
            MCI_SET_PARMS *sp = (MCI_SET_PARMS *)(UINT_PTR)p2;
            shim_log("mci:   SET fmt=0x%lX audio=%lu",
                     (unsigned long)sp->dwTimeFormat, (unsigned long)sp->dwAudio);
        } else if (msg == 0x0806 /* MCI_PLAY */ && p2 && !IsBadReadPtr((void *)(UINT_PTR)p2, sizeof(MCI_PLAY_PARMS))) {
            MCI_PLAY_PARMS *pp = (MCI_PLAY_PARMS *)(UINT_PTR)p2;
            shim_log("mci:   PLAY from=0x%08lX to=0x%08lX cb=0x%08lX",
                     (unsigned long)pp->dwFrom, (unsigned long)pp->dwTo, (unsigned long)pp->dwCallback);
        } else if (msg == 0x0814 /* MCI_STATUS */ && p2 && !IsBadReadPtr((void *)(UINT_PTR)p2, sizeof(MCI_STATUS_PARMS))) {
            MCI_STATUS_PARMS *st = (MCI_STATUS_PARMS *)(UINT_PTR)p2;
            shim_log("mci:   STATUS item=0x%lX ret=0x%lX",
                     (unsigned long)st->dwItem, (unsigned long)st->dwReturn);
        }
    }
    rc = g_real_mciSendCommandA ? g_real_mciSendCommandA(id, msg, p1, p2) : (UINT)-1;
    if (msg == 0x0803 || msg == 0x0806 /* MCI_PLAY */ || msg == 0x0804 /* MCI_CLOSE */ ||
        msg == 0x0808 /* MCI_STOP */ || mci_should_log(msg))
        shim_log("mci:   -> rc=%u (0x%X)", rc, rc);
    return rc;
}

static UINT WINAPI shim_mciSendStringA(LPCSTR cmd, LPSTR ret, UINT len, HWND cb)
{
    UINT rc;
    shim_log("mci: string '%s'", cmd ? cmd : "(null)");
    rc = g_real_mciSendStringA ? g_real_mciSendStringA(cmd, ret, len, cb) : (UINT)-1;
    shim_log("mci:   -> rc=%u ret='%s'", rc, (ret && len) ? ret : "");
    return rc;
}

static void patch_mci_log_iat(void)
{
    BYTE *base = (BYTE *)GetModuleHandleW(NULL);
    IMAGE_DOS_HEADER *dos;
    IMAGE_NT_HEADERS32 *nt;
    IMAGE_DATA_DIRECTORY *dir;
    IMAGE_IMPORT_DESCRIPTOR *imp;
    HMODULE mm;
    int n = 0;

    if (!base) return;
    dos = (IMAGE_DOS_HEADER *)base;
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return;
    nt = (IMAGE_NT_HEADERS32 *)(base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE) return;
    dir = &nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (!dir->VirtualAddress) return;

    mm = LoadLibraryW(L"winmm.dll");
    if (!mm) { shim_log("mci: LoadLibrary(winmm) failed"); return; }
    if (!g_real_mciSendCommandA)
        g_real_mciSendCommandA = (UINT (WINAPI *)(UINT, UINT, DWORD_PTR, DWORD_PTR))
                                 GetProcAddress(mm, "mciSendCommandA");
    if (!g_real_mciSendStringA)
        g_real_mciSendStringA = (UINT (WINAPI *)(LPCSTR, LPSTR, UINT, HWND))
                                GetProcAddress(mm, "mciSendStringA");

    imp = (IMAGE_IMPORT_DESCRIPTOR *)(base + dir->VirtualAddress);
    for (; imp->Name; imp++) {
        const char *dll = (const char *)(base + imp->Name);
        IMAGE_THUNK_DATA32 *thunk, *iat;
        if (_stricmp(dll, "winmm.dll") != 0) continue;
        thunk = (IMAGE_THUNK_DATA32 *)(base + imp->OriginalFirstThunk);
        iat   = (IMAGE_THUNK_DATA32 *)(base + imp->FirstThunk);
        if (!thunk || !iat) continue;
        for (; thunk->u1.AddressOfData; thunk++, iat++) {
            IMAGE_IMPORT_BY_NAME *nm;
            DWORD old;
            const char *fn;
            void *repl = NULL;
            if (IMAGE_SNAP_BY_ORDINAL32(thunk->u1.Ordinal)) continue;
            nm = (IMAGE_IMPORT_BY_NAME *)(base + thunk->u1.AddressOfData);
            fn = (const char *)nm->Name;
            if (!strcmp(fn, "mciSendCommandA") && g_real_mciSendCommandA) repl = (void *)shim_mciSendCommandA;
            else if (!strcmp(fn, "mciSendStringA") && g_real_mciSendStringA) repl = (void *)shim_mciSendStringA;
            if (!repl) continue;
            if (VirtualProtect(iat, 4, PAGE_READWRITE, &old)) {
                iat->u1.Function = (DWORD)(ULONG_PTR)repl;
                VirtualProtect(iat, 4, old, &old);
                n++;
                shim_log("mci: IAT winmm!%s patched", fn);
            }
        }
    }
    shim_log("mci: log IAT patched (%d entries)", n);
}

static void patch_gdi_iat(void)
{
    BYTE *base = (BYTE *)GetModuleHandleW(NULL);
    IMAGE_DOS_HEADER *dos;
    IMAGE_NT_HEADERS32 *nt;
    IMAGE_DATA_DIRECTORY *dir;
    IMAGE_IMPORT_DESCRIPTOR *imp;
    HMODULE gdi, msv;
    int n = 0;

    if (!base || !g_avi_fill) return;
    dos = (IMAGE_DOS_HEADER *)base;
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return;
    nt = (IMAGE_NT_HEADERS32 *)(base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE) return;
    dir = &nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (!dir->VirtualAddress) return;

    gdi = GetModuleHandleW(L"gdi32.dll");
    msv = LoadLibraryW(L"msvfw32.dll");
    if (gdi) {
        if (!g_real_SetDIBits)     g_real_SetDIBits     = (PFN_SetDIBitsToDevice)GetProcAddress(gdi, "SetDIBitsToDevice");
        if (!g_real_StretchDIBits) g_real_StretchDIBits = (PFN_StretchDIBits)GetProcAddress(gdi, "StretchDIBits");
    }
    if (msv && !g_real_DrawDibDraw) g_real_DrawDibDraw = (PFN_DrawDibDraw)GetProcAddress(msv, "DrawDibDraw");

    imp = (IMAGE_IMPORT_DESCRIPTOR *)(base + dir->VirtualAddress);
    for (; imp->Name; imp++) {
        const char *dll = (const char *)(base + imp->Name);
        IMAGE_THUNK_DATA32 *thunk, *iat;
        int is_gdi = (_stricmp(dll, "gdi32.dll") == 0);
        int is_msv = (_stricmp(dll, "msvfw32.dll") == 0);
        if (!is_gdi && !is_msv) continue;
        thunk = (IMAGE_THUNK_DATA32 *)(base + imp->OriginalFirstThunk);
        iat   = (IMAGE_THUNK_DATA32 *)(base + imp->FirstThunk);
        if (!thunk || !iat) continue;
        for (; thunk->u1.AddressOfData; thunk++, iat++) {
            IMAGE_IMPORT_BY_NAME *nm;
            DWORD old;
            const char *fn;
            void *repl = NULL;
            if (IMAGE_SNAP_BY_ORDINAL32(thunk->u1.Ordinal)) continue;
            nm = (IMAGE_IMPORT_BY_NAME *)(base + thunk->u1.AddressOfData);
            fn = (const char *)nm->Name;
            if (is_gdi && !strcmp(fn, "SetDIBitsToDevice") && g_real_SetDIBits) repl = (void *)shim_SetDIBitsToDevice;
            else if (is_gdi && !strcmp(fn, "StretchDIBits") && g_real_StretchDIBits) repl = (void *)shim_StretchDIBits;
            else if (is_msv && !strcmp(fn, "DrawDibDraw") && g_real_DrawDibDraw) repl = (void *)shim_DrawDibDraw;
            if (!repl) continue;
            if (VirtualProtect(iat, 4, PAGE_READWRITE, &old)) {
                iat->u1.Function = (DWORD)(ULONG_PTR)repl;
                VirtualProtect(iat, 4, old, &old);
                n++;
                shim_log("avi: IAT %s!%s patched", dll, fn);
            }
        }
    }
    shim_log("avi: gdi IAT patched (%d entries, fill=%d)", n, (int)g_avi_fill);
}

/* 给「任意模块」的 gdi32 导入打补丁（片头的 SetDIBitsToDevice 是 msvfw32 内部调的，
   只补 exe 的 IAT 拦不到，所以要把所有已加载模块都扫一遍）。 */
static int patch_module_gdi(BYTE *base)
{
    IMAGE_DOS_HEADER *dos;
    IMAGE_NT_HEADERS32 *nt;
    IMAGE_DATA_DIRECTORY *dir;
    IMAGE_IMPORT_DESCRIPTOR *imp;
    int n = 0;

    if (!base) return 0;
    dos = (IMAGE_DOS_HEADER *)base;
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return 0;
    nt = (IMAGE_NT_HEADERS32 *)(base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE) return 0;
    dir = &nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (!dir->VirtualAddress) return 0;

    imp = (IMAGE_IMPORT_DESCRIPTOR *)(base + dir->VirtualAddress);
    for (; imp->Name; imp++) {
        const char *dll = (const char *)(base + imp->Name);
        IMAGE_THUNK_DATA32 *thunk, *iat;
        if (_stricmp(dll, "gdi32.dll") != 0) continue;
        thunk = (IMAGE_THUNK_DATA32 *)(base + imp->OriginalFirstThunk);
        iat   = (IMAGE_THUNK_DATA32 *)(base + imp->FirstThunk);
        if (!thunk || !iat) continue;
        for (; thunk->u1.AddressOfData; thunk++, iat++) {
            IMAGE_IMPORT_BY_NAME *nm;
            DWORD old;
            void *repl = NULL;
            if (IMAGE_SNAP_BY_ORDINAL32(thunk->u1.Ordinal)) continue;
            nm = (IMAGE_IMPORT_BY_NAME *)(base + thunk->u1.AddressOfData);
            if (!strcmp((const char *)nm->Name, "SetDIBitsToDevice") && g_real_SetDIBits)      repl = (void *)shim_SetDIBitsToDevice;
            else if (!strcmp((const char *)nm->Name, "StretchDIBits") && g_real_StretchDIBits)  repl = (void *)shim_StretchDIBits;
            if (!repl) continue;
            if (VirtualProtect(iat, 4, PAGE_READWRITE, &old)) {
                iat->u1.Function = (DWORD)(ULONG_PTR)repl;
                VirtualProtect(iat, 4, old, &old);
                n++;
            }
        }
    }
    return n;
}

static void patch_all_modules_gdi(void)
{
    HANDLE snap;
    MODULEENTRY32 me;
    int n = 0;
    snap = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE, GetCurrentProcessId());
    if (snap == INVALID_HANDLE_VALUE) {
        shim_log("avi: module snapshot failed, only exe IAT patched (err=%lu)", (unsigned long)GetLastError());
        return;
    }
    me.dwSize = sizeof(me);
    if (Module32First(snap, &me)) {
        do {
            if ((HMODULE)me.modBaseAddr == g_self_module) continue;
            n += patch_module_gdi((BYTE *)me.modBaseAddr);
        } while (Module32Next(snap, &me));
    }
    CloseHandle(snap);
    shim_log("avi: all-module gdi IAT patch (%d entries)", n);
}
/* ============================ InMM 音乐层自动接管 ============================ */
/*
 * ShuiHu_org.exe 音乐走 WINMM.dll（MCI/MMIO/waveOut）。老系统能响，Win11 上 MCI 播 MP3 不通 → 没 BGM。
 * 同目录的 _inmm.dll 是 InMM 音乐层（irori），导出同名函数的下划线版本：
 *     mciSendCommandA -> _ciSendCommandA（去掉首字母 m，加前导下划线）
 *     waveOutXxx      -> _aveOutXxx
 *     mmioXxx         -> _mioXxx
 *     timeGetTime     -> _imeGetTime
 *     sndPlaySoundA   -> _ndPlaySoundA
 * 做法：把游戏 exe 的 WINMM 导入表补丁成 _inmm.dll 的对应导出 —— 等价于「InMM 版 ShuiHu.exe」，
 * 这样原版 exe 也能有 BGM/音效。找不到 _inmm.dll 时整体跳过。
 */
static void patch_inmm_iat(void)
{
    if (g_mci_log) { shim_log("inmm: skipped (mci_log=1 is active)"); return; }
    if (g_bgm) { shim_log("inmm: skipped (bgm=1 CD/MP3 emulation active)"); return; }
    BYTE *base = (BYTE *)GetModuleHandleW(NULL);
    IMAGE_DOS_HEADER *dos;
    IMAGE_NT_HEADERS32 *nt;
    IMAGE_DATA_DIRECTORY *dir;
    IMAGE_IMPORT_DESCRIPTOR *imp;
    IMAGE_IMPORT_DESCRIPTOR *found_winmm = NULL;
    HMODULE inmm = NULL;
    char dll_dir[MAX_PATH];
    int n = 0;

    if (!base || !g_inmm) return;
    dos = (IMAGE_DOS_HEADER *)base;
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return;
    nt = (IMAGE_NT_HEADERS32 *)(base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE) return;
    dir = &nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (!dir->VirtualAddress) return;

    imp = (IMAGE_IMPORT_DESCRIPTOR *)(base + dir->VirtualAddress);
    for (; imp->Name; imp++) {
        if (_stricmp((const char *)(base + imp->Name), "WINMM.dll") == 0) { found_winmm = imp; break; }
    }
    if (!found_winmm) { shim_log("inmm: no WINMM imports, skip"); return; }

    /* 从 exe 目录加载 _inmm.dll */
    dll_dir[0] = 0;
    GetModuleFileNameA(NULL, dll_dir, MAX_PATH);
    { char *p = strrchr(dll_dir, '\\'); if (p) { *p = 0; } }
    lstrcatA(dll_dir, "\\_inmm.dll");
    inmm = LoadLibraryA(dll_dir);
    if (!inmm) {
        shim_log("inmm: _inmm.dll not loaded (%s), skip (err=%lu)", dll_dir, (unsigned long)GetLastError());
        return;
    }

    {
        IMAGE_THUNK_DATA32 *thunk = (IMAGE_THUNK_DATA32 *)(base + found_winmm->OriginalFirstThunk);
        IMAGE_THUNK_DATA32 *iat   = (IMAGE_THUNK_DATA32 *)(base + found_winmm->FirstThunk);
        if (thunk && iat) {
            for (; thunk->u1.AddressOfData; thunk++, iat++) {
                IMAGE_IMPORT_BY_NAME *nm;
                const char *fn;
                char alt[128];
                FARPROC repl = NULL;
                DWORD old;
                if (IMAGE_SNAP_BY_ORDINAL32(thunk->u1.Ordinal)) continue;
                nm = (IMAGE_IMPORT_BY_NAME *)(base + thunk->u1.AddressOfData);
                fn = (const char *)nm->Name;
                lstrcpyA(alt, "_");
                lstrcpynA(alt + 1, fn, sizeof(alt) - 2);
                repl = GetProcAddress(inmm, alt);
                if (!repl) {
                    /* mciSendCommandA -> _ciSendCommandA（去掉首字母 m） */
                    alt[0] = '_';
                    lstrcpynA(alt + 1, fn + 1, sizeof(alt) - 2);
                    repl = GetProcAddress(inmm, alt);
                }
                if (!repl) continue;
                if (VirtualProtect(iat, 4, PAGE_READWRITE, &old)) {
                    iat->u1.Function = (DWORD)(ULONG_PTR)repl;
                    VirtualProtect(iat, 4, old, &old);
                    n++;
                }
            }
        }
    }
    shim_log("inmm: patched %d WINMM imports -> _inmm.dll (%s)", n, dll_dir);
}

/* ============================ 对象定义 ============================ */

/* 槽位索引（除以 4 就是 vtable 字节偏移） */
enum {
    S_QI = 0, S_ADDREF = 1, S_RELEASE = 2,
    S_ADDATTACHED = 3, S_ADDDIRTY = 4, S_BLT = 5, S_BLTBATCH = 6, S_BLTFAST = 7,
    S_DELATTACHED = 8, S_ENUMATTACHED = 9, S_ENUMZ = 10, S_FLIP = 11,
    S_GETATTACHED = 12, S_GETBLTSTATUS = 13, S_GETCAPS = 14, S_GETCLIPPER = 15,
    S_GETCOLORKEY = 16, S_GETDC = 17, S_GETFLIPSTATUS = 18, S_GETOVERLAYPOS = 19,
    S_GETPALETTE = 20, S_GETPIXELFORMAT = 21, S_GETSURFACEDESC = 22, S_INITIALIZE = 23,
    S_ISLOST = 24, S_LOCK = 25, S_RELEASEDC = 26, S_RESTORE = 27,
    S_SETCLIPPER = 28, S_SETCOLORKEY = 29, S_SETOVERLAYPOS = 30, S_SETPALETTE = 31,
    S_UNLOCK = 32, S_UPDATEOVERLAY = 33,
    S_COUNT = 40
};

enum {
    D_QI = 0, D_ADDREF = 1, D_RELEASE = 2,
    D_COMPACT = 3, D_CREATECLIPPER = 4, D_CREATEPALETTE = 5, D_CREATESURFACE = 6,
    D_DUPLICATESURFACE = 7, D_ENUMDISPLAYMODES = 8, D_ENUMSURFACES = 9,
    D_FLIPTOGDISURFACE = 10, D_GETCAPS = 11, D_GETDISPLAYMODE = 12,
    D_GETFOURCCCODES = 13, D_GETGDISURFACE = 14, D_GETMONITORFREQUENCY = 15,
    D_GETSCANLINE = 16, D_GETVBLANKSTATUS = 17, D_INITIALIZE = 18,
    D_RESTOREDISPLAYMODE = 19, D_SETCOOPERATIVELEVEL = 20, D_SETDISPLAYMODE = 21,
    D_WAITFORVBLANK = 22, D_GETAVAILABLEVIDMEM = 23,
    D_COUNT = 24
};

enum { P_QI = 0, P_ADDREF = 1, P_RELEASE = 2, P_GETCAPS = 3, P_GETENTRIES = 4, P_INITIALIZE = 5, P_SETENTRIES = 6, P_COUNT = 8 };

/* vtables */
static void *g_surf_vt[S_COUNT];
static void *g_pal_vt[P_COUNT];
static void *g_dd_vt[D_COUNT];

/* ============================ 工具 ============================ */

static int guid_eq(const GUID *a, const GUID *b)
{
    return a && b && memcmp(a, b, sizeof(GUID)) == 0;
}

static void fill_ddsd(DDSURFACEDESC *d, DWORD w, DWORD h, DWORD bpp, LPVOID bits)
{
    ZeroMemory(d, sizeof(DDSURFACEDESC));
    d->dwSize = sizeof(DDSURFACEDESC);
    d->dwFlags = DDSD_CAPS | DDSD_HEIGHT | DDSD_WIDTH | DDSD_PITCH | DDSD_PIXELFORMAT;
    d->dwHeight = h;
    d->dwWidth = w;
    d->lPitch = (LONG)w;
    d->lpSurface = bits;
    d->ddpfPixelFormat.dwSize = sizeof(DDPIXELFORMAT);
    d->ddpfPixelFormat.dwFlags = DDPF_RGB | DDPF_PALETTEINDEXED8;
    d->ddpfPixelFormat.dwRGBBitCount = bpp;
}

/* ---------- 调色板 ---------- */

static HRESULT STDMETHODCALLTYPE pal_QueryInterface(ShimPalette *self, const GUID *riid, void **ppv)
{
    if (!ppv) return E_POINTER;
    if (guid_eq(riid, (const GUID *)&kIID_IClassFactory) == 0) {
        /* 只认真实存在的 IID；这里不做严格校验，返回自身即可 */
    }
    *ppv = self;
    self->ref++;
    return S_OK;
}
static ULONG STDMETHODCALLTYPE pal_AddRef(ShimPalette *self) { return (ULONG)InterlockedIncrement(&self->ref); }
static ULONG STDMETHODCALLTYPE pal_Release(ShimPalette *self)
{
    LONG r = InterlockedDecrement(&self->ref);
    if (r == 0) { shim_log("palette: release"); free(self); }
    return (ULONG)r;
}
static HRESULT STDMETHODCALLTYPE pal_GetCaps(ShimPalette *self, DWORD *caps) { if (caps) *caps = self->flags; return DD_OK; }
/* 真实签名：GetEntries(dwFlags, dwStartingEntry, dwCount, lpEntries) —— 4 个参数（游戏 0x42411F 实证） */
static HRESULT STDMETHODCALLTYPE pal_GetEntries(ShimPalette *self, DWORD flags, DWORD start, DWORD count, PALETTEENTRY *e)
{
    DWORD i;
    (void)flags;
    if (!e) return DDERR_INVALIDPARAMS;
    if (start > 256) start = 256;
    if (count > 256 - start) count = 256 - start;
    for (i = 0; i < count; i++) e[i] = self->entries[start + i];
    shim_log("palette: GetEntries start=%lu count=%lu", (unsigned long)start, (unsigned long)count);
    return DD_OK;
}
static HRESULT STDMETHODCALLTYPE pal_Initialize(ShimPalette *self, void *a) { (void)self; (void)a; return DD_OK; }
/* 真实签名：SetEntries(dwFlags, dwStartingEntry, dwCount, lpEntries) —— 游戏 0x4240BB 实证 */
static HRESULT STDMETHODCALLTYPE pal_SetEntries(ShimPalette *self, DWORD flags, DWORD start, DWORD count, const PALETTEENTRY *e)
{
    DWORD i;
    (void)flags;
    if (!e) return DDERR_INVALIDPARAMS;
    if (start > 256) start = 256;
    if (count > 256 - start) count = 256 - start;
    for (i = 0; i < count; i++) self->entries[start + i] = e[i];
    rebuild_lut(self->entries);
    shim_log("palette: SetEntries start=%lu count=%lu -> apply palette", (unsigned long)start, (unsigned long)count);
    return DD_OK;
}

static void init_pal_vt(void)
{
    g_pal_vt[P_QI] = (void *)pal_QueryInterface;
    g_pal_vt[P_ADDREF] = (void *)pal_AddRef;
    g_pal_vt[P_RELEASE] = (void *)pal_Release;
    g_pal_vt[P_GETCAPS] = (void *)pal_GetCaps;
    g_pal_vt[P_GETENTRIES] = (void *)pal_GetEntries;
    g_pal_vt[P_INITIALIZE] = (void *)pal_Initialize;
    g_pal_vt[P_SETENTRIES] = (void *)pal_SetEntries;
}

/* ---------- 表面 ---------- */

static HRESULT STDMETHODCALLTYPE sf_QueryInterface(ShimSurface *self, const GUID *riid, void **ppv)
{
    if (!ppv) return E_POINTER;
    if (guid_eq(riid, &kIID_IDirectDrawSurface) || !riid) { *ppv = self; self->ref++; return S_OK; }
    shim_log("surface: QueryInterface(unknown) -> E_NOINTERFACE");
    *ppv = NULL;
    return E_NOINTERFACE;
}
static ULONG STDMETHODCALLTYPE sf_AddRef(ShimSurface *self) { return (ULONG)InterlockedIncrement(&self->ref); }
static ULONG STDMETHODCALLTYPE sf_Release(ShimSurface *self)
{
    LONG r = InterlockedDecrement(&self->ref);
    if (r == 0) {
        shim_log("surface: release %lux%lu", (unsigned long)self->w, (unsigned long)self->h);
        if (self == g_primary) g_primary = NULL;
        if (self->pal) pal_Release(self->pal);
        free(self->bits);
        free(self);
    }
    return (ULONG)r;
}
static HRESULT STDMETHODCALLTYPE sf_IsLost(ShimSurface *self)
{
    (void)self;
    if (g_hwnd && IsIconic(g_hwnd)) return DDERR_SURFACELOST;
    return DD_OK;
}
static HRESULT STDMETHODCALLTYPE sf_Restore(ShimSurface *self) { (void)self; return DD_OK; }

static HRESULT STDMETHODCALLTYPE sf_Lock(ShimSurface *self, RECT *dst, DDSURFACEDESC *ddsd, DWORD flags, HANDLE ev)
{
    (void)dst; (void)flags; (void)ev;
    if (!ddsd) return DDERR_INVALIDPARAMS;
    fill_ddsd(ddsd, self->w, self->h, self->bpp, self->bits);
    return DD_OK;
}

static HRESULT STDMETHODCALLTYPE sf_Unlock(ShimSurface *self, RECT *r)
{
    (void)r;
    present(self->bits, (int)self->w, (int)self->h);
    return DD_OK;
}

static HRESULT STDMETHODCALLTYPE sf_SetPalette(ShimSurface *self, ShimPalette *pal)
{
    if (self->pal) { pal_Release(self->pal); self->pal = NULL; }
    if (pal) { pal_AddRef(pal); self->pal = pal; rebuild_lut(pal->entries); }
    shim_log("surface: SetPalette %s", pal ? "bound" : "null");
    return DD_OK;
}

static HRESULT STDMETHODCALLTYPE sf_GetPalette(ShimSurface *self, ShimPalette **pal)
{
    if (!pal) return DDERR_INVALIDPARAMS;
    *pal = self->pal;
    if (self->pal) pal_AddRef(self->pal);
    return DD_OK;
}

static HRESULT STDMETHODCALLTYPE sf_GetSurfaceDesc(ShimSurface *self, DDSURFACEDESC *d)
{
    if (!d) return DDERR_INVALIDPARAMS;
    fill_ddsd(d, self->w, self->h, self->bpp, self->bits);
    return DD_OK;
}

static HRESULT STDMETHODCALLTYPE sf_GetPixelFormat(ShimSurface *self, DDPIXELFORMAT *pf)
{
    (void)self;
    if (!pf) return DDERR_INVALIDPARAMS;
    ZeroMemory(pf, sizeof(*pf));
    pf->dwSize = sizeof(*pf);
    pf->dwFlags = DDPF_RGB | DDPF_PALETTEINDEXED8;
    pf->dwRGBBitCount = 8;
    return DD_OK;
}

static HRESULT STDMETHODCALLTYPE sf_GetCaps(ShimSurface *self, DDCAPS *drv, DDCAPS *hel)
{
    (void)self; (void)drv; (void)hel;
    return DD_OK;
}

/*
 * 未使用槽位的安全桩。
 * 关键：stdcall 的栈清理字节数由被调函数的声明参数表决定，桩的参数个数必须和
 * 真实 API 一致，否则一旦被调用会残留/多清栈 → 若干帧后在 ntdll 里崩。
 * 因此按「self + N 个参数」各写一个，而不是用可变参数（GCC 的 stdcall+varargs
 * 实际按 cdecl 生成，会把栈搞坏）。
 */
static HRESULT STDMETHODCALLTYPE st1(void *a) { (void)a; return DD_OK; }
static HRESULT STDMETHODCALLTYPE st2(void *a, void *b) { (void)a; (void)b; return DD_OK; }
static HRESULT STDMETHODCALLTYPE st3(void *a, void *b, void *c) { (void)a; (void)b; (void)c; return DD_OK; }
static HRESULT STDMETHODCALLTYPE st4(void *a, void *b, void *c, void *d) { (void)a; (void)b; (void)c; (void)d; return DD_OK; }
static HRESULT STDMETHODCALLTYPE st5(void *a, void *b, void *c, void *d, void *e) { (void)a; (void)b; (void)c; (void)d; (void)e; return DD_OK; }
static HRESULT STDMETHODCALLTYPE st6(void *a, void *b, void *c, void *d, void *e, void *f) { (void)a; (void)b; (void)c; (void)d; (void)e; (void)f; return DD_OK; }
static HRESULT STDMETHODCALLTYPE su1(void *a) { (void)a; return DDERR_UNSUPPORTED; }
static HRESULT STDMETHODCALLTYPE su2(void *a, void *b) { (void)a; (void)b; return DDERR_UNSUPPORTED; }
static HRESULT STDMETHODCALLTYPE su3(void *a, void *b, void *c) { (void)a; (void)b; (void)c; return DDERR_UNSUPPORTED; }
static HRESULT STDMETHODCALLTYPE su4(void *a, void *b, void *c, void *d) { (void)a; (void)b; (void)c; (void)d; return DDERR_UNSUPPORTED; }
static HRESULT STDMETHODCALLTYPE su5(void *a, void *b, void *c, void *d, void *e) { (void)a; (void)b; (void)c; (void)d; (void)e; return DDERR_UNSUPPORTED; }
static HRESULT STDMETHODCALLTYPE su6(void *a, void *b, void *c, void *d, void *e, void *f) { (void)a; (void)b; (void)c; (void)d; (void)e; (void)f; return DDERR_UNSUPPORTED; }

static void init_surf_vt(void)
{
    int i;
    for (i = 0; i < S_COUNT; i++) g_surf_vt[i] = (void *)su1;
    g_surf_vt[S_QI] = (void *)sf_QueryInterface;
    g_surf_vt[S_ADDREF] = (void *)sf_AddRef;
    g_surf_vt[S_RELEASE] = (void *)sf_Release;
    g_surf_vt[S_ISLOST] = (void *)sf_IsLost;
    g_surf_vt[S_RESTORE] = (void *)sf_Restore;
    g_surf_vt[S_LOCK] = (void *)sf_Lock;
    g_surf_vt[S_UNLOCK] = (void *)sf_Unlock;
    g_surf_vt[S_SETPALETTE] = (void *)sf_SetPalette;
    g_surf_vt[S_GETPALETTE] = (void *)sf_GetPalette;
    g_surf_vt[S_GETSURFACEDESC] = (void *)sf_GetSurfaceDesc;
    g_surf_vt[S_GETPIXELFORMAT] = (void *)sf_GetPixelFormat;
    g_surf_vt[S_GETCAPS] = (void *)sf_GetCaps;
    /* 以下按真实 arity 补桩，防止被调用时清错栈 */
    g_surf_vt[S_ADDATTACHED] = (void *)su2;     /* (s) */
    g_surf_vt[S_ADDDIRTY] = (void *)su2;        /* (rect) */
    g_surf_vt[S_BLT] = (void *)su6;             /* (rect, src, srcrect, flags, fx) */
    g_surf_vt[S_BLTBATCH] = (void *)su4;        /* (batch, count, flags) */
    g_surf_vt[S_BLTFAST] = (void *)su6;         /* (x, y, src, srcrect, flags) */
    g_surf_vt[S_DELATTACHED] = (void *)su3;     /* (flags, s) */
    g_surf_vt[S_ENUMATTACHED] = (void *)su3;    /* (ctx, cb) */
    g_surf_vt[S_ENUMZ] = (void *)su4;           /* (flags, ctx, cb) */
    g_surf_vt[S_FLIP] = (void *)su3;            /* (target, flags) */
    g_surf_vt[S_GETATTACHED] = (void *)su3;     /* (caps, &s) */
    g_surf_vt[S_GETBLTSTATUS] = (void *)su2;    /* (flags) */
    g_surf_vt[S_GETCLIPPER] = (void *)su2;      /* (&c) */
    g_surf_vt[S_GETCOLORKEY] = (void *)su3;     /* (flags, &key) */
    g_surf_vt[S_GETDC] = (void *)su2;           /* (&hdc) */
    g_surf_vt[S_GETFLIPSTATUS] = (void *)su2;   /* (flags) */
    g_surf_vt[S_GETOVERLAYPOS] = (void *)su3;   /* (&x, &y) */
    g_surf_vt[S_INITIALIZE] = (void *)su3;      /* (dd, ddsd) */
    g_surf_vt[S_RELEASEDC] = (void *)su2;       /* (hdc) */
    g_surf_vt[S_SETCLIPPER] = (void *)su2;      /* (clipper) */
    g_surf_vt[S_SETCOLORKEY] = (void *)su3;     /* (flags, &key) */
    g_surf_vt[S_SETOVERLAYPOS] = (void *)su3;   /* (x, y) */
    g_surf_vt[S_UPDATEOVERLAY] = (void *)su6;
}

static ShimSurface *surface_new(DWORD w, DWORD h, DWORD bpp, int primary)
{
    ShimSurface *s = (ShimSurface *)calloc(1, sizeof(ShimSurface));
    if (!s) return NULL;
    s->vt = g_surf_vt;
    s->ref = 1;
    s->w = w; s->h = h; s->bpp = bpp;
    s->is_primary = primary;
    s->bits = (BYTE *)calloc(w * h + 16, 1);   /* 8bpp 索引 */
    if (!s->bits) { free(s); return NULL; }
    if (w == 640 && h == 480) g_avi_active = 0;   /* 新建 640x480 主表面 = 片头结束 */
    shim_log("surface: create %lux%lu bpp=%lu bits=%p", (unsigned long)w, (unsigned long)h,
             (unsigned long)bpp, s->bits);
    return s;
}

/* ---------- IDirectDraw2 ---------- */

static HRESULT STDMETHODCALLTYPE dd_QueryInterface(ShimDDraw *self, const GUID *riid, void **ppv)
{
    if (!ppv) return E_POINTER;
    if (guid_eq(riid, &kIID_IDirectDraw) || guid_eq(riid, &kIID_IDirectDraw2) || guid_eq(riid, &kIID_IClassFactory)) {
        *ppv = self; self->ref++; return S_OK;
    }
    shim_log("ddraw: QueryInterface(unknown) -> E_NOINTERFACE");
    *ppv = NULL;
    return E_NOINTERFACE;
}
static ULONG STDMETHODCALLTYPE dd_AddRef(ShimDDraw *self) { return (ULONG)InterlockedIncrement(&self->ref); }
static ULONG STDMETHODCALLTYPE dd_Release(ShimDDraw *self)
{
    LONG r = InterlockedDecrement(&self->ref);
    if (r == 0) { shim_log("ddraw: release"); free(self); }
    return (ULONG)r;
}
static HRESULT STDMETHODCALLTYPE dd_Initialize(ShimDDraw *self, GUID *g) { (void)self; (void)g; return DD_OK; }

static HRESULT STDMETHODCALLTYPE dd_SetCooperativeLevel(ShimDDraw *self, HWND hwnd, DWORD flags)
{
    self->hwnd = hwnd;
    shim_log("ddraw: SetCooperativeLevel hwnd=0x%08lX flags=0x%lX", (unsigned long)(ULONG_PTR)hwnd, (unsigned long)flags);
    install_window(hwnd);
    return DD_OK;
}

static HRESULT STDMETHODCALLTYPE dd_SetDisplayMode(ShimDDraw *self, DWORD w, DWORD h, DWORD bpp, DWORD r, DWORD f)
{
    (void)r; (void)f;
    shim_log("ddraw: SetDisplayMode %lux%lux%lu -> OK (shim)", (unsigned long)w, (unsigned long)h, (unsigned long)bpp);
    self->w = w; self->h = h; self->bpp = bpp;
    /* 片头 AVI 期间游戏切到 320x240x24：这时的画面由 DrawDibDraw 直接画到窗口，
       中间层不要再拿 8bpp 主表面去覆盖它（否则会盖成黑屏） */
    /* 片头 AVI 结束（模式从 320x240 回到 640x480）后再接 InMM：
       放到这里是为了不拖慢启动（DllMain/窗口创建时 LoadLibrary(_inmm.dll) 实测会让片头变长） */
    if (g_avi_active && !(w == 320 && h == 240)) {
        g_avi_active = 0;
        g_skip_intro = 0;   /* 片头结束就停掉自动快进，避免 skip 事件飘到标题/菜单里 */
        if (g_inmm && !g_inmm_patched) { g_inmm_patched = 1; patch_inmm_iat(); }
    } else {
        g_avi_active = (w == 320 && h == 240) ? 1 : 0;
    }
    shim_log("ddraw: avi_active=%d", g_avi_active);
    /* 如果已经有主表面且尺寸变了，就地重分配（游戏随后通常也会重建表面） */
    if (self->primary && (self->primary->w != w || self->primary->h != h)) {
        BYTE *nb = (BYTE *)realloc(self->primary->bits, w * h + 16);
        if (nb) {
            memset(nb, 0, w * h);
            self->primary->bits = nb;
            self->primary->w = w; self->primary->h = h; self->primary->bpp = bpp;
            shim_log("ddraw: primary resized to %lux%lu", (unsigned long)w, (unsigned long)h);
        }
    }
    return DD_OK;
}

static HRESULT STDMETHODCALLTYPE dd_RestoreDisplayMode(ShimDDraw *self) { (void)self; return DD_OK; }

static HRESULT STDMETHODCALLTYPE dd_CreatePalette(ShimDDraw *self, DWORD flags, PALETTEENTRY *entries,
                                                  ShimPalette **out, void *unused)
{
    ShimPalette *p;
    (void)self; (void)unused;
    if (!out) return DDERR_INVALIDPARAMS;
    p = (ShimPalette *)calloc(1, sizeof(ShimPalette));
    if (!p) return E_OUTOFMEMORY;
    p->vt = g_pal_vt;
    p->ref = 1;
    p->flags = flags;
    if (entries) memcpy(p->entries, entries, sizeof(p->entries));
    else         { int i; for (i = 0; i < 256; i++) { p->entries[i].peRed = p->entries[i].peGreen = p->entries[i].peBlue = (BYTE)i; } }
    *out = p;
    shim_log("ddraw: CreatePalette flags=0x%lX", (unsigned long)flags);
    return DD_OK;
}

static HRESULT STDMETHODCALLTYPE dd_CreateSurface(ShimDDraw *self, DDSURFACEDESC *ddsd, ShimSurface **out, void *unused)
{
    ShimSurface *s;
    DWORD cap = 0, w, h;
    (void)unused;
    if (!out) return DDERR_INVALIDPARAMS;
    if (ddsd) cap = ddsd->ddsCaps.dwCaps;
    w = self->w ? self->w : 640;
    h = self->h ? self->h : 480;
    s = surface_new(w, h, self->bpp ? self->bpp : 8, (cap & DDSCAPS_PRIMARYSURFACE) ? 1 : 0);
    if (!s) return E_OUTOFMEMORY;
    if (s->is_primary) { self->primary = s; g_primary = s; }
    *out = s;
    return DD_OK;
}

static HRESULT STDMETHODCALLTYPE dd_GetDisplayMode(ShimDDraw *self, DDSURFACEDESC *d)
{
    if (!d) return DDERR_INVALIDPARAMS;
    fill_ddsd(d, self->w ? self->w : 640, self->h ? self->h : 480, self->bpp ? self->bpp : 8, NULL);
    return DD_OK;
}

static HRESULT STDMETHODCALLTYPE dd_EnumDisplayModes(ShimDDraw *self, DWORD flags, DDSURFACEDESC *ddsd,
                                                     void *ctx, void *cb)
{
    /* 游戏不调用；返回空枚举 */
    (void)self; (void)flags; (void)ddsd; (void)ctx; (void)cb;
    return DD_OK;
}

static void init_dd_vt(void)
{
    int i;
    for (i = 0; i < D_COUNT; i++) g_dd_vt[i] = (void *)st1;
    g_dd_vt[D_QI] = (void *)dd_QueryInterface;
    g_dd_vt[D_ADDREF] = (void *)dd_AddRef;
    g_dd_vt[D_RELEASE] = (void *)dd_Release;
    g_dd_vt[D_CREATEPALETTE] = (void *)dd_CreatePalette;
    g_dd_vt[D_CREATESURFACE] = (void *)dd_CreateSurface;
    g_dd_vt[D_ENUMDISPLAYMODES] = (void *)dd_EnumDisplayModes;
    g_dd_vt[D_GETDISPLAYMODE] = (void *)dd_GetDisplayMode;
    g_dd_vt[D_INITIALIZE] = (void *)dd_Initialize;
    g_dd_vt[D_RESTOREDISPLAYMODE] = (void *)dd_RestoreDisplayMode;
    g_dd_vt[D_SETCOOPERATIVELEVEL] = (void *)dd_SetCooperativeLevel;
    g_dd_vt[D_SETDISPLAYMODE] = (void *)dd_SetDisplayMode;
    /* 按真实 arity 补桩（见上：stdcall 栈清理必须匹配） */
    g_dd_vt[D_COMPACT] = (void *)st1;               /* () */
    g_dd_vt[D_CREATECLIPPER] = (void *)st4;         /* (flags, &c, outer) */
    g_dd_vt[D_DUPLICATESURFACE] = (void *)st3;      /* (src, &dst) */
    g_dd_vt[D_ENUMSURFACES] = (void *)st5;          /* (flags, ddsd, ctx, cb) */
    g_dd_vt[D_FLIPTOGDISURFACE] = (void *)st1;      /* () */
    g_dd_vt[D_GETCAPS] = (void *)st3;               /* (drv, hel) */
    g_dd_vt[D_GETFOURCCCODES] = (void *)st3;        /* (&n, codes) */
    g_dd_vt[D_GETGDISURFACE] = (void *)st2;         /* (&surf) */
    g_dd_vt[D_GETMONITORFREQUENCY] = (void *)st2;   /* (&hz) */
    g_dd_vt[D_GETSCANLINE] = (void *)st2;           /* (&line) */
    g_dd_vt[D_GETVBLANKSTATUS] = (void *)st2;       /* (&b) */
    g_dd_vt[D_WAITFORVBLANK] = (void *)st3;         /* (flags, handle) */
    g_dd_vt[D_GETAVAILABLEVIDMEM] = (void *)st4;    /* (caps, &total, &free) */
}

static ShimDDraw *ddraw_new(void)
{
    ShimDDraw *d = (ShimDDraw *)calloc(1, sizeof(ShimDDraw));
    if (!d) return NULL;
    d->vt = g_dd_vt;
    d->ref = 1;
    d->w = 640; d->h = 480; d->bpp = 8;
    shim_log("ddraw: object created");
    return d;
}

/* ============================ 类厂 ============================ */

static void *g_cf_vt[5];

typedef struct ShimClassFactory {
    void **vt;
    LONG   ref;
} ShimClassFactory;

static HRESULT STDMETHODCALLTYPE cf_QueryInterface(ShimClassFactory *self, const GUID *riid, void **ppv)
{
    if (!ppv) return E_POINTER;
    if (guid_eq(riid, &kIID_IClassFactory) || !riid) { *ppv = self; self->ref++; return S_OK; }
    *ppv = NULL;
    return E_NOINTERFACE;
}
static ULONG STDMETHODCALLTYPE cf_AddRef(ShimClassFactory *self) { return (ULONG)InterlockedIncrement(&self->ref); }
static ULONG STDMETHODCALLTYPE cf_Release(ShimClassFactory *self)
{
    LONG r = InterlockedDecrement(&self->ref);
    if (r == 0) free(self);
    return (ULONG)r;
}
static HRESULT STDMETHODCALLTYPE cf_CreateInstance(ShimClassFactory *self, void *outer, const GUID *riid, void **ppv)
{
    ShimDDraw *d;
    (void)self;
    if (!ppv) return E_POINTER;
    *ppv = NULL;
    if (outer) return CLASS_E_NOAGGREGATION;
    if (!riid) return E_POINTER;
    if (!guid_eq(riid, &kIID_IDirectDraw) && !guid_eq(riid, &kIID_IDirectDraw2)) {
        shim_log("factory: CreateInstance(unsupported IID) -> E_NOINTERFACE");
        return E_NOINTERFACE;
    }
    d = ddraw_new();
    if (!d) return E_OUTOFMEMORY;
    *ppv = d;
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE cf_LockServer(ShimClassFactory *self, BOOL lock) { (void)self; (void)lock; return S_OK; }

static void init_cf_vt(void)
{
    g_cf_vt[0] = (void *)cf_QueryInterface;
    g_cf_vt[1] = (void *)cf_AddRef;
    g_cf_vt[2] = (void *)cf_Release;
    g_cf_vt[3] = (void *)cf_CreateInstance;
    g_cf_vt[4] = (void *)cf_LockServer;
}

/* ============================ 进程白名单 ============================ */

static char g_exe_name[MAX_PATH];
static int  g_whitelisted = 0;

static void init_whitelist(HMODULE self)
{
    char buf[512];
    char iniA[MAX_PATH];
    wchar_t wpath[MAX_PATH];
    char *p, *tok;

    GetModuleFileNameA(NULL, g_exe_name, MAX_PATH);
    p = strrchr(g_exe_name, '\\');
    if (p) memmove(g_exe_name, p + 1, strlen(p + 1) + 1);
    _strlwr(g_exe_name);

    GetModuleFileNameW(self, wpath, MAX_PATH);
    { wchar_t *q = wcsrchr(wpath, L'\\'); if (q) *q = 0; }
    lstrcatW(wpath, L"\\shim.ini");
    iniA[0] = 0;
    WideCharToMultiByte(CP_ACP, 0, wpath, -1, iniA, MAX_PATH, NULL, NULL);

    GetPrivateProfileStringA("shim", "exe", "shuihu.exe,shuihu_org.exe,probe.exe", buf, 512, iniA);

    g_whitelisted = 0;
    tok = strtok(buf, ", ");
    while (tok) {
        if (_stricmp(tok, g_exe_name) == 0) { g_whitelisted = 1; break; }
        tok = strtok(NULL, ", ");
    }
}

/* ============================ 输入注入 ============================ */
/*
 * 游戏自己的鼠标轮询 FUN_0041FF90 在 Win11 上**从不被调用**（实测 0 次，它是虚函数，
 * 触发条件与老系统的输入设备对象有关），因此鼠标点击永远产生不了 0xF10C 事件。
 * 键盘虽然能经 WM_CHAR → FUN_00412A10 入队，但被 DAT_00448988（输入使能）门控，实测为 0。
 *
 * 中间层做法：把窗口消息翻译成游戏的输入事件（与游戏内部格式完全一致）：
 *   1) 客户区坐标 / scale 写进输入管理器 +0x40/+0x44，以及 DAT_004488F8/FC（控件命中使用）；
 *   2) 调 FUN_00420290(mgr, code) 入队 {x,y,code}；每帧 FUN_00420770 出队 → DAT_00448BAC。
 * 事件码：0xF10C = 左键点击，0xF10D = ESC/取消；WM_CHAR 直接把字符码入队。
 * 依据：标题菜单 FUN_00416040（命中 FUN_00414920）只在 DAT_00448BAC==0xF10C 时执行动作。
 */
#define SHU_IMG_BASE   0x00400000u
#define SHU_INPUT_MGR  0x00448900u
#define SHU_KBD_FLAG   0x00448988u
#define SHU_CUR_X      0x004488F8u
#define SHU_CUR_Y      0x004488FCu
#define SHU_ENQ        0x00420290u


static void input_init(void)
{
    HMODULE exe;
    BYTE *p;

    if (!g_input) { shim_log("input: disabled by ini"); return; }
    exe = GetModuleHandleW(NULL);
    if (!exe) return;
    p = (BYTE *)exe + (SHU_ENQ - SHU_IMG_BASE);
    /* FUN_00420290 特征：8B 44 24 04 89 41 3C (mov eax,[esp+4]; mov [ecx+0x3c],eax) */
    if (!(p[0] == 0x8B && p[1] == 0x44 && p[2] == 0x24 && p[3] == 0x04 &&
          p[4] == 0x89 && p[5] == 0x41 && p[6] == 0x3C)) {
        shim_log("input: enqueue signature mismatch (%02X %02X %02X %02X %02X %02X %02X), skip",
                 p[0], p[1], p[2], p[3], p[4], p[5], p[6]);
        return;
    }
    g_in_base = (BYTE *)exe;
    g_in_ready = 1;
    *(volatile BYTE *)(g_in_base + (SHU_KBD_FLAG - SHU_IMG_BASE)) = 1;  /* 打开 WM_CHAR 入队门 */
    shim_log("input: injection ready (base=%p)", g_in_base);
}

static void input_set_cursor(int cx, int cy)
{
    if (!g_in_ready) return;
    if (cx < 0) cx = 0; else if (cx > 639) cx = 639;
    if (cy < 0) cy = 0; else if (cy > 479) cy = 479;
    *(volatile WORD *)(g_in_base + (SHU_INPUT_MGR + 0x40 - SHU_IMG_BASE)) = (WORD)cx;
    *(volatile WORD *)(g_in_base + (SHU_INPUT_MGR + 0x44 - SHU_IMG_BASE)) = (WORD)cy;
    *(volatile DWORD *)(g_in_base + (SHU_CUR_X - SHU_IMG_BASE)) = (DWORD)cx;
    *(volatile DWORD *)(g_in_base + (SHU_CUR_Y - SHU_IMG_BASE)) = (DWORD)cy;
}

static void input_enqueue(DWORD code)
{
    BYTE *fn;
    if (!g_in_ready) return;
    fn = g_in_base + (SHU_ENQ - SHU_IMG_BASE);
    /* __thiscall: ECX = mgr，参数走栈；被调方 ret 4 清栈 */
    __asm__ __volatile__(
        "movl %0, %%ecx\n\t"
        "pushl %1\n\t"
        "call *%2\n\t"
        :
        : "r"(g_in_base + (SHU_INPUT_MGR - SHU_IMG_BASE)), "r"(code), "r"(fn)
        : "eax", "ecx", "edx", "memory");
}

/* 逻辑层（shuihu-hook.dll）的输入桥：全部在游戏线程调用。 */
SHIM_EXPORT void __cdecl ShuiHushim_InjectClick(int gx, int gy)
{
    if (!g_in_ready) return;
    input_set_cursor(gx, gy);
    input_enqueue(0xF10Cu);
}

SHIM_EXPORT void __cdecl ShuiHushim_InjectChar(int code)
{
    if (!g_in_ready) return;
    input_enqueue((DWORD)(code & 0xFF));
}

SHIM_EXPORT void __cdecl ShuiHushim_InjectRightClick(int gx, int gy)
{
    if (!g_in_ready) return;
    input_set_cursor(gx, gy);
    input_enqueue(0xF10Du);
}

/* 由窗口消息换算游戏坐标（除以显示缩放） */
static void input_from_lparam(HWND h, LPARAM lp, int *outX, int *outY)
{
    int mx = (int)(short)LOWORD(lp);
    int my = (int)(short)HIWORD(lp);
    int gx, gy, dx = 0, dy = 0, dw = 0, dh = 0;

    (void)h;
    /* 按「当前客户区 + 游戏逻辑画布 640x480」现场算几何（不依赖上一帧是否已呈现：
       标题画面几乎不出帧，若用 g_view_* 会拿到 resize 前的旧值）。 */
    view_geometry(0, 0, &dx, &dy, &dw, &dh);
    if (dw <= 0 || dh <= 0) { dw = 640; dh = 480; }
    gx = (mx - dx) * 640 / dw;
    gy = (my - dy) * 480 / dh;
    if (gx < 0) gx = 0; else if (gx > 639) gx = 639;
    if (gy < 0) gy = 0; else if (gy > 479) gy = 479;
    *outX = gx;
    *outY = gy;
}

/* ============================ 兼容补丁 ============================ */

/*
 * GRP/ATT 装载器表尾越界（VA 0x41F6B9）
 *
 * 0x41F6B7:  lea eax,[ecx+0xf]     ; ecx = table + 0x10  →  eax = table + 0x1F
 * 0x41F6C0:  mov [eax],cl          ; 每个 16 字节表项写一个 0xFF 标志
 * 0x41F6C3:  add eax,0x10
 * 0x41F6C6:  dec esi / jne
 *
 * 表是 count*16 字节（FUN_0041F2C0 里 new(count<<4)），而循环从 table+0x1F 起、
 * 步长 16、共 count 次 → 最后一次写到 table+16*count+15，**越过表尾 16 字节**。
 * Win9x 堆对这种越界不敏感；NT 堆上会破坏相邻块的元数据 → 载入 data\ground
 * 时在 free()/RtlpAllocateHeap 里死循环（实测：91% CPU、无系统调用、PC 停在 ntdll 堆函数）。
 *
 * 修法：把 +0x1F 改成 +0x0F（即每个 16 字节表项的最后一个字节），写入范围 [table+0xF, table+16*count-1]，
 * 完全落在表内。只改内存镜像，不改文件；原字节不是 0x0F 时跳过（版本不符不硬打）。
 */
/* ============================ DPI ============================ */
/* 让进程在 125%/150% 缩放下按物理像素 1:1 显示（否则 DWM 会把窗口整体位图拉伸，2x 也会发糊，
   且 GetCursorPos 返回的坐标与窗口像素不一致）。必须在创建任何窗口之前调用；DllMain 时机满足。 */
static void apply_dpi_awareness(void)
{
    HMODULE u32;
    typedef BOOL (WINAPI *PFN_SETCTX)(HANDLE);
    PFN_SETCTX pfn = NULL;
    u32 = GetModuleHandleW(L"user32.dll");
    if (u32) pfn = (PFN_SETCTX)GetProcAddress(u32, "SetProcessDpiAwarenessContext");
    if (pfn) {
        /* DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = (HANDLE)-4 */
        if (pfn((HANDLE)(LONG_PTR)-4)) { shim_log("dpi: per-monitor v2 enabled"); return; }
        if (pfn((HANDLE)(LONG_PTR)-3)) { shim_log("dpi: per-monitor v1 enabled"); return; }
    }
    {
        typedef BOOL (WINAPI *PFN_DPIAWARE)(void);
        PFN_DPIAWARE pAware = u32 ? (PFN_DPIAWARE)GetProcAddress(u32, "SetProcessDPIAware") : NULL;
        if (pAware && pAware()) shim_log("dpi: system dpi aware enabled");
        else shim_log("dpi: SetProcessDPIAware unavailable/failed");
    }
}
static void apply_compat_patches(void)
{
    HMODULE exe;
    BYTE *site;
    DWORD old_prot = 0;

    if (!g_patch_grp) { shim_log("patch: grp patch disabled by ini"); return; }

    exe = GetModuleHandleW(NULL);
    if (!exe) { shim_log("patch: GetModuleHandle(NULL) failed"); return; }

    site = (BYTE *)((ULONG_PTR)exe + (0x41F6B9 - 0x400000));
    if (site[0] != 0x0F) {
        shim_log("patch: grp site byte is 0x%02X (expected 0x0F), skip", (unsigned)site[0]);
        return;
    }
    if (!VirtualProtect(site, 1, PAGE_EXECUTE_READWRITE, &old_prot)) {
        shim_log("patch: VirtualProtect failed (%lu)", (unsigned long)GetLastError());
        return;
    }
    site[0] = 0xFF;                       /* lea eax,[ecx-1] = table+0x0F */
    VirtualProtect(site, 1, old_prot, &old_prot);
    FlushInstructionCache(GetCurrentProcess(), site, 1);
    shim_log("patch: grp table-end write fixed at %p (0F -> FF)", site);
}

/* Load the optional logic-layer DLL (shuihu-hook.dll) from this DLL's directory. */
static void load_logic_hook(HMODULE self)
{
    wchar_t dll[MAX_PATH], hook[MAX_PATH];
    HMODULE h;
    typedef int (__cdecl *PFN_SHH_INIT)(void);
    PFN_SHH_INIT init;

    dll[0] = 0;
    hook[0] = 0;
    if (!GetModuleFileNameW(self, dll, MAX_PATH)) {
        shim_log("logic: GetModuleFileNameW failed");
        return;
    }
    { wchar_t *p = wcsrchr(dll, L'\\'); if (p) *p = 0; }
    lstrcpyW(hook, dll);
    lstrcatW(hook, L"\\shuihu-hook.dll");
    h = LoadLibraryW(hook);
    if (!h) {
        shim_log("logic: LoadLibrary(shuihu-hook.dll) failed err=%lu",
                 (unsigned long)GetLastError());
        return;
    }
    init = (PFN_SHH_INIT)(void *)GetProcAddress(h, "ShuiHuHook_Init");
    if (!init) {
        shim_log("logic: ShuiHuHook_Init not exported by %p", (void *)h);
        return;
    }
    {
        int rc = init();
        shim_log("logic: ShuiHuHook_Init rc=%d (module=%p)", rc, (void *)h);
        if (rc == 0) {
            g_hook_on_window = (void (*)(HWND))(void *)GetProcAddress(h, "ShuiHuHook_OnGameWindow");
            if (!g_hook_on_window)
                shim_log("logic: ShuiHuHook_OnGameWindow not exported");
            else if (g_hwnd)
                g_hook_on_window(g_hwnd);
        }
    }
}

/* ============================ DLL 导出 ============================ */

static HMODULE g_system_ddraw = NULL;

static HRESULT forward_get_class_object(const GUID *rclsid, const GUID *riid, void **ppv)
{
    typedef HRESULT (STDAPICALLTYPE *PFN)(const GUID *, const GUID *, void **);
    PFN fn;
    wchar_t dir[MAX_PATH], path[MAX_PATH];

    if (!g_system_ddraw) {
        UINT n = GetSystemDirectoryW(dir, MAX_PATH);
        if (n == 0 || n >= MAX_PATH) return E_FAIL;
        lstrcpyW(path, dir);
        lstrcatW(path, L"\\ddraw.dll");
        g_system_ddraw = LoadLibraryW(path);
        if (!g_system_ddraw) { shim_log("forward: LoadLibrary ddraw failed"); return E_FAIL; }
    }
    fn = (PFN)GetProcAddress(g_system_ddraw, "DllGetClassObject");
    if (!fn) { shim_log("forward: no DllGetClassObject"); return E_FAIL; }
    return fn(rclsid, riid, ppv);
}

SHIM_EXPORT HRESULT STDMETHODCALLTYPE DllGetClassObject(const GUID *rclsid, const GUID *riid, void **ppv)
{
    ShimClassFactory *cf;

    if (!ppv) return E_POINTER;
    *ppv = NULL;

    if (!guid_eq(rclsid, &kCLSID_DirectDraw)) {
        /* 不是 DDraw 的类，原样转发（本 DLL 只覆盖 DDraw） */
        return forward_get_class_object(rclsid, riid, ppv);
    }
    if (!g_whitelisted) {
        shim_log("dll: clsid=DirectDraw but exe='%s' not whitelisted -> forward", g_exe_name);
        return forward_get_class_object(rclsid, riid, ppv);
    }
    shim_log("dll: clsid=DirectDraw exe='%s' -> shim", g_exe_name);

    if (!guid_eq(riid, &kIID_IClassFactory)) {
        /* 有些调用者直接要接口；交类厂处理 */
        shim_log("dll: requested IID is not IClassFactory");
        return E_NOINTERFACE;
    }

    cf = (ShimClassFactory *)calloc(1, sizeof(ShimClassFactory));
    if (!cf) return E_OUTOFMEMORY;
    cf->vt = g_cf_vt;
    cf->ref = 1;
    *ppv = cf;
    return S_OK;
}

SHIM_EXPORT HRESULT STDMETHODCALLTYPE DllCanUnloadNow(void) { return S_FALSE; }

BOOL APIENTRY DllMain(HMODULE self, DWORD reason, LPVOID reserved)
{
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH) {
        g_self_module = self;
        InitializeCriticalSection(&g_cs);
        g_cs_init = 1;
        DisableThreadLibraryCalls(self);
        load_config(self);
        init_whitelist(self);
        /* 只有白名单进程才写日志：本 DLL 会被任何「32 位 + DirectDraw COM」进程加载，
           若它们也 open_log（"wb" 模式）会把游戏日志截断/覆盖 */
        if (g_whitelisted) open_log(self);
        init_pal_vt();
        init_surf_vt();
        init_dd_vt();
        init_cf_vt();
        if (g_whitelisted) {
            apply_compat_patches();
            apply_dpi_awareness();
            if (g_logic) load_logic_hook(self);
        }
        shim_log("=== ShuiHu Win11 Layer v%s shim loaded (exe='%s' whitelisted=%d windowed=%lu scale=%lu) ===",
                 SHIM_VERSION, g_exe_name, g_whitelisted, (unsigned long)g_windowed, (unsigned long)g_present_scale);
    } else if (reason == DLL_PROCESS_DETACH) {
        if (g_dib) DeleteObject(g_dib);
        if (g_memdc) DeleteDC(g_memdc);
        if (g_log) { fclose(g_log); g_log = NULL; }
        if (g_cs_init) { DeleteCriticalSection(&g_cs); g_cs_init = 0; }
    }
    return TRUE;
}
