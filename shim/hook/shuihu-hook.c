/*
 * shuihu-hook.c - ShuiHu logic-layer hook (v0.1, I-01 prototype)
 *
 * Loaded by ShuiHuDDraw.dll when bin\shim.ini has [shim] logic=1.
 * First feature: structured JSONL log for actual HP reductions.
 *
 * Target: ShuiHu.exe (SHA-256 f892318b..., 311,296 bytes, ImageBase 0x400000)
 * Hook point: FUN_00404c80 (the unique HP deduction routine)
 *   void __thiscall FUN_00404c80(unit *this, short damage)
 *
 * The entry stub (hp_hook.S) preserves all general registers/flags, calls
 * hp_apply_log(), executes the original 6-byte instruction overwritten by the
 * jump, then resumes at 0x404c86. No game logic is modified.
 */
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <winnt.h>
#include <stdio.h>
#include <stdint.h>
#include <string.h>

#define SH_HOOK_VERSION "0.1"
#define SH_TARGET_IMAGE_BASE 0x00400000u
#define SH_TARGET_FILE_SIZE  311296u
#define SH_TARGET_TIMESTAMP  0x376DA274u
#define SH_HP_APPLY_RVA      0x00004C80u
#define SH_HP_APPLY_RESUME_RVA 0x00004C86u

static HMODULE g_self = NULL;
static FILE *g_log = NULL;
static CRITICAL_SECTION g_log_lock;
static int g_log_lock_ready = 0;
static LONG g_seq = 0;
static int g_initialized = 0;

/* Referenced by hp_hook.S. */
void *g_hp_resume = NULL;
void hp_apply_log(void *unit, int damage);

static const unsigned char k_hp_apply_sig[] = {
    0x64, 0xA1, 0x00, 0x00, 0x00, 0x00, /* MOV EAX, FS:[0] */
    0x6A, 0xFF,                         /* PUSH -1 */
    0x68, 0x15, 0x94, 0x43, 0x00,       /* PUSH 0x00439415 */
    0x50,                               /* PUSH EAX */
    0x66, 0x8B, 0x44, 0x24, 0x10        /* MOV AX, WORD PTR [ESP+0x10] */
};

static unsigned long next_seq(void)
{
    return (unsigned long)InterlockedIncrement(&g_seq);
}

static void write_log_line(const char *line)
{
    if (!g_log || !line) return;
    if (g_log_lock_ready) EnterCriticalSection(&g_log_lock);
    fputs(line, g_log);
    fputc('\n', g_log);
    fflush(g_log);
    if (g_log_lock_ready) LeaveCriticalSection(&g_log_lock);
}

static void utc_now(char *out, size_t cap)
{
    SYSTEMTIME st;
    GetSystemTime(&st);
    snprintf(out, cap, "%04u-%02u-%02uT%02u:%02u:%02u.%03uZ",
             (unsigned)st.wYear, (unsigned)st.wMonth, (unsigned)st.wDay,
             (unsigned)st.wHour, (unsigned)st.wMinute, (unsigned)st.wSecond,
             (unsigned)st.wMilliseconds);
}

static void exe_name_a(char *out, size_t cap)
{
    char path[MAX_PATH];
    char *p;
    const char *name;
    if (!out || cap == 0) return;
    out[0] = 0;
    if (GetModuleFileNameA(NULL, path, MAX_PATH) == 0) return;
    p = strrchr(path, '\\');
    name = p ? p + 1 : path;
    strncpy(out, name, cap - 1);
    out[cap - 1] = 0;
}

/* Minimal JSON string escaper for an already-UTF-8 string. */
static void json_escape(const char *src, char *dst, size_t cap)
{
    size_t j = 0;
    const unsigned char *p = (const unsigned char *)src;
    if (!dst || cap == 0) return;
    dst[0] = 0;
    if (!p) return;
    for (; *p && j + 7 < cap; ++p) {
        unsigned char c = *p;
        if (c == '"' || c == '\\') {
            dst[j++] = '\\';
            dst[j++] = (char)c;
        } else if (c == '\n') {
            dst[j++] = '\\'; dst[j++] = 'n';
        } else if (c == '\r') {
            dst[j++] = '\\'; dst[j++] = 'r';
        } else if (c == '\t') {
            dst[j++] = '\\'; dst[j++] = 't';
        } else if (c < 0x20) {
            int n = snprintf(dst + j, cap - j, "\\u%04x", (unsigned)c);
            if (n < 0) break;
            j += (size_t)n;
        } else {
            dst[j++] = (char)c;
        }
    }
    dst[j] = 0;
}

/* Convert the Big5 name stored at unit+0x28 to UTF-8. */
static void unit_name_utf8(const void *unit, char *out, size_t cap)
{
    const unsigned char *p = (const unsigned char *)unit + 0x28;
    char raw[48];
    wchar_t wbuf[48];
    size_t n = 0;
    int wn, un;

    if (!out || cap == 0) return;
    out[0] = 0;

    while (n + 1 < sizeof(raw) && p[n] != 0) {
        raw[n] = (char)p[n];
        n++;
    }
    raw[n] = 0;
    if (n == 0) return;

    wn = MultiByteToWideChar(950, 0, raw, (int)n, wbuf, 48);
    if (wn <= 0)
        wn = MultiByteToWideChar(CP_ACP, 0, raw, (int)n, wbuf, 48);
    if (wn <= 0) return;

    un = WideCharToMultiByte(CP_UTF8, 0, wbuf, wn, out, (int)cap - 1, NULL, NULL);
    if (un > 0) out[un] = 0;
}

static int read_i16(const void *unit, unsigned offset)
{
    int16_t v;
    memcpy(&v, (const unsigned char *)unit + offset, sizeof(v));
    return (int)v;
}

static unsigned read_u8(const void *unit, unsigned offset)
{
    unsigned char v;
    memcpy(&v, (const unsigned char *)unit + offset, sizeof(v));
    return (unsigned)v;
}

static unsigned read_u16(const void *unit, unsigned offset)
{
    uint16_t v;
    memcpy(&v, (const unsigned char *)unit + offset, sizeof(v));
    return (unsigned)v;
}

/* Called from the entry stub before the original instruction runs. */
__attribute__((used, noinline)) void hp_apply_log(void *unit, int damage)
{
    char name_utf8[192];
    char name_json[384];
    char line[2048];
    int hp_before, hp_max, hp_after;
    int type_id, level, x, y;
    unsigned team;
    unsigned long seq;

    if (!g_log || !unit) return;
    if (IsBadReadPtr(unit, 0x48)) return;

    hp_before = read_i16(unit, 0x40);
    hp_max    = read_i16(unit, 0x42);
    type_id   = (int)read_u16(unit, 0x24);
    team      = read_u8(unit, 0x3B);
    level     = read_i16(unit, 0x3C);
    x         = read_i16(unit, 0x0A);
    y         = read_i16(unit, 0x0C);

    hp_after = hp_before;
    if (damage > 0) {
        int v = hp_before - damage;
        hp_after = v > 0 ? v : 0;
    }

    unit_name_utf8(unit, name_utf8, sizeof(name_utf8));
    json_escape(name_utf8, name_json, sizeof(name_json));

    seq = next_seq();
    snprintf(line, sizeof(line),
             "{\"event\":\"hp_apply\",\"seq\":%lu,\"t_ms\":%lu,"
             "\"unit\":\"0x%08lX\",\"type\":%d,\"team\":%u,\"level\":%d,"
             "\"x\":%d,\"y\":%d,\"name\":\"%s\","
             "\"hp_before\":%d,\"hp_max\":%d,\"damage\":%d,\"hp_after\":%d}",
             seq, (unsigned long)GetTickCount(),
             (unsigned long)(uintptr_t)unit,
             type_id, team, level, x, y, name_json,
             hp_before, hp_max, damage, hp_after);
    write_log_line(line);
}

static void log_json_event(const char *event, const char *detail)
{
    char line[1024];
    char esc[512];
    char utc[40];
    char exe[128];

    utc_now(utc, sizeof(utc));
    exe_name_a(exe, sizeof(exe));
    json_escape(exe, esc, sizeof(esc));
    snprintf(line, sizeof(line),
             "{\"event\":\"%s\",\"seq\":%lu,\"t_ms\":%lu,\"utc\":\"%s\","
             "\"pid\":%lu,\"exe\":\"%s\",\"hook_version\":\"%s\"%s%s}",
             event, next_seq(), (unsigned long)GetTickCount(), utc,
             (unsigned long)GetCurrentProcessId(), esc, SH_HOOK_VERSION,
             detail ? "," : "", detail ? detail : "");
    write_log_line(line);
}

static void log_install_failed(const char *reason)
{
    char detail[768];
    char esc[512];
    json_escape(reason, esc, sizeof(esc));
    snprintf(detail, sizeof(detail), "\"reason\":\"%s\"", esc);
    log_json_event("install_failed", detail);
}

static int target_file_size_check(char *why, size_t whycap)
{
    wchar_t path[MAX_PATH];
    HANDLE h;
    DWORD size, err;

    if (GetModuleFileNameW(NULL, path, MAX_PATH) == 0) {
        snprintf(why, whycap, "GetModuleFileNameW failed");
        return 0;
    }
    h = CreateFileW(path, GENERIC_READ,
                    FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                    NULL, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, NULL);
    if (h == INVALID_HANDLE_VALUE) {
        err = GetLastError();
        snprintf(why, whycap, "CreateFileW failed err=%lu", (unsigned long)err);
        return 0;
    }
    size = GetFileSize(h, NULL);
    if (size == INVALID_FILE_SIZE) {
        err = GetLastError();
        CloseHandle(h);
        snprintf(why, whycap, "GetFileSize failed err=%lu", (unsigned long)err);
        return 0;
    }
    CloseHandle(h);
    if (size != SH_TARGET_FILE_SIZE) {
        snprintf(why, whycap, "file size %lu != %u",
                 (unsigned long)size, (unsigned)SH_TARGET_FILE_SIZE);
        return 0;
    }
    return 1;
}

static int validate_target(HMODULE exe, char *why, size_t whycap)
{
    char exe_name[128];
    IMAGE_DOS_HEADER *dos;
    IMAGE_NT_HEADERS *nt;
    const unsigned char *site;

    exe_name_a(exe_name, sizeof(exe_name));
    if (_stricmp(exe_name, "ShuiHu.exe") != 0) {
        snprintf(why, whycap, "unexpected exe name '%s'", exe_name);
        return 0;
    }
    if ((uintptr_t)exe != (uintptr_t)SH_TARGET_IMAGE_BASE) {
        snprintf(why, whycap, "unexpected image base %p", (void *)exe);
        return 0;
    }

    dos = (IMAGE_DOS_HEADER *)exe;
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) {
        snprintf(why, whycap, "DOS signature mismatch");
        return 0;
    }
    if (dos->e_lfanew <= 0 || dos->e_lfanew >= 0x1000) {
        snprintf(why, whycap, "invalid e_lfanew 0x%lx", (unsigned long)dos->e_lfanew);
        return 0;
    }
    nt = (IMAGE_NT_HEADERS *)((unsigned char *)exe + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE) {
        snprintf(why, whycap, "NT signature mismatch");
        return 0;
    }
    if (nt->OptionalHeader.ImageBase != SH_TARGET_IMAGE_BASE) {
        snprintf(why, whycap, "ImageBase 0x%lX != 0x%X",
                 (unsigned long)nt->OptionalHeader.ImageBase,
                 (unsigned)SH_TARGET_IMAGE_BASE);
        return 0;
    }
    if (nt->FileHeader.TimeDateStamp != SH_TARGET_TIMESTAMP) {
        snprintf(why, whycap, "TimeDateStamp 0x%lX != 0x%X",
                 (unsigned long)nt->FileHeader.TimeDateStamp,
                 (unsigned)SH_TARGET_TIMESTAMP);
        return 0;
    }
    if (!target_file_size_check(why, whycap)) return 0;

    site = (const unsigned char *)exe + SH_HP_APPLY_RVA;
    if (memcmp(site, k_hp_apply_sig, sizeof(k_hp_apply_sig)) != 0) {
        snprintf(why, whycap, "FUN_00404c80 signature mismatch");
        return 0;
    }
    return 1;
}

extern void hp_apply_stub(void);

static int install_hp_hook(HMODULE exe, char *why, size_t whycap)
{
    unsigned char *site = (unsigned char *)exe + SH_HP_APPLY_RVA;
    intptr_t delta = (intptr_t)hp_apply_stub - ((intptr_t)site + 5);
    int32_t rel32 = (int32_t)delta;
    DWORD old_prot = 0, changed = 0;

    if (delta < INT32_MIN || delta > INT32_MAX) {
        snprintf(why, whycap, "stub out of rel32 range (%lX)",
                 (unsigned long)delta);
        return 0;
    }
    if (!VirtualProtect(site, 6, PAGE_EXECUTE_READWRITE, &old_prot)) {
        snprintf(why, whycap, "VirtualProtect failed err=%lu",
                 (unsigned long)GetLastError());
        return 0;
    }
    g_hp_resume = (void *)((unsigned char *)exe + SH_HP_APPLY_RESUME_RVA);
    site[0] = 0xE9;
    memcpy(site + 1, &rel32, sizeof(rel32));
    site[5] = 0x90;
    FlushInstructionCache(GetCurrentProcess(), site, 6);
    if (!VirtualProtect(site, 6, old_prot, &changed)) {
        snprintf(why, whycap, "VirtualProtect restore failed err=%lu",
                 (unsigned long)GetLastError());
        return 0;
    }
    return 1;
}

static int open_log(void)
{
    wchar_t path[MAX_PATH];
    wchar_t *p;

    if (!g_self) return 0;
    if (!GetModuleFileNameW(g_self, path, MAX_PATH)) return 0;
    p = wcsrchr(path, L'\\');
    if (p) *p = 0;
    if (lstrlenW(path) + 13 >= MAX_PATH) return 0;
    lstrcatW(path, L"\\logic.jsonl");
    g_log = _wfopen(path, L"wb");
    if (!g_log) return 0;
    if (!g_log_lock_ready) {
        InitializeCriticalSection(&g_log_lock);
        g_log_lock_ready = 1;
    }
    return 1;
}

__declspec(dllexport) int __cdecl ShuiHuHook_Init(void)
{
    HMODULE exe;
    char why[256];

    if (g_initialized) return 1;
    if (!g_self) return -1;
    if (!open_log()) return -3;

    log_json_event("session_start", NULL);

    why[0] = 0;
    exe = GetModuleHandleW(NULL);
    if (!validate_target(exe, why, sizeof(why))) {
        log_install_failed(why);
        return -2;
    }
    if (!install_hp_hook(exe, why, sizeof(why))) {
        log_install_failed(why);
        return -4;
    }

    g_initialized = 1;
    log_json_event("hook_installed",
                   "\"hook\":\"hp_apply\",\"site\":\"0x404C80\",\"resume\":\"0x404C86\"");
    return 0;
}

BOOL APIENTRY DllMain(HMODULE self, DWORD reason, LPVOID reserved)
{
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH) {
        g_self = self;
        DisableThreadLibraryCalls(self);
    } else if (reason == DLL_PROCESS_DETACH) {
        if (g_log) { fclose(g_log); g_log = NULL; }
        if (g_log_lock_ready) {
            DeleteCriticalSection(&g_log_lock);
            g_log_lock_ready = 0;
        }
    }
    return TRUE;
}
