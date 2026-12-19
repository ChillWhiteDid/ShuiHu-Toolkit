/*
 * shuihu-hook.c - ShuiHu logic-layer hook (v0.2)
 *
 * Loaded by ShuiHuDDraw.dll when bin\shim.ini has [shim] logic=1.
 * I-01: structured JSONL log for actual HP reductions/heals, MP heals, raw
 *       input queue events, player UI commands, unit move/skill/item entry
 *       points, map loads, victory/defeat endings, battle start/end and
 *       observed camp/round transitions.
 * I-02: line-based test command file (bin\logic-commands.txt), executed on
 *       the game thread by a window timer. Covers UI clicks/chars (shim input
 *       bridge), logic actions through the player-command executor
 *       (FUN_00409690), current-unit selection, named flow buttons, the
 *       in-battle 7-button command ring and condition/timeout waits.
 * I-03: optional next-level flow override.  When [shim] logic_flow=1, the
 *       FUN_00401500 entry stub consults bin\logic-flow.txt (from to) and
 *       replaces the current PAB B field before the original reads it.
 *
 * Target: ShuiHu.exe (SHA-256 f892318b..., 311,296 bytes, ImageBase 0x400000)
 * Hook points:
 *   FUN_00404c80 void __thiscall (unit *this, short damage)  HP deduction
 *   FUN_00404f20 int  __thiscall (unit *this, int heal)       HP heal
 *   FUN_00405010 int  __thiscall (unit *this, int heal)       MP/qi heal
 *   FUN_00409540 int  __thiscall (unit *this, short cmd)     UI command
 *   FUN_00406000 void __thiscall (unit *this, int *xy)       move
 *   FUN_00406150 void __fastcall (unit *this)                cast
 *   FUN_00408dc0 int  __thiscall (target*, user*, short id)  item effect
 *   FUN_00409860 void __thiscall (map*, char *map_name)      map constructor
 *   FUN_004117d0 void __thiscall (script*, char *payload)    victory ending
 *   FUN_00411a90 void __thiscall (script*, char *payload)    defeat ending
 *   FUN_0041ff40 void __fastcall (input_mgr*)                input queue append
 *   FUN_00401500 void __fastcall (App*)                      next-level choice
 *
 * The entry stubs (hp_hook.S) preserve all general registers/flags, call the
 * C logger, execute the overwritten instructions, then resume. Game logic is
 * not modified; battle/turn events are polled from the existing 100 ms timer.
 * [shim] logic_events=... filters I-01 classes; logic_log_max_kb rotates the
 * log to logic.1.jsonl when exceeded.
 */
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <winnt.h>
#include <stdio.h>
#include <stdlib.h>
#include <stdint.h>
#include <string.h>
#include <wchar.h>

#define SH_HOOK_VERSION "0.2"
#define SH_TARGET_IMAGE_BASE 0x00400000u
#define SH_TARGET_FILE_SIZE  311296u
#define SH_TARGET_TIMESTAMP  0x376DA274u
#define SH_HP_APPLY_RVA      0x00004C80u
#define SH_HP_APPLY_RESUME_RVA 0x00004C86u
#define SH_HP_ADJUST_RVA     0x00004F20u  /* HP heal/full-restore; this + amount */
#define SH_HP_ADJUST_RESUME_RVA 0x00004F26u
#define SH_MP_ADJUST_RVA     0x00005010u  /* MP/qi heal/full-restore; this + amount */
#define SH_MP_ADJUST_RESUME_RVA 0x00005016u
#define SH_COMMAND_RVA       0x00009540u  /* player ring command dispatch (Ghidra hole) */
#define SH_COMMAND_RESUME_RVA 0x00009547u
#define SH_EXEC_CMD_RVA      0x00009690u  /* player command executor */
#define SH_SELECT_SKILL_RVA  0x00008A70u  /* select skill by index */
#define SH_GET_SKILL_RVA     0x00008A50u  /* current-skill record lookup */
#define SH_GET_SKILL_RESUME_RVA 0x00008A57u
#define SH_SKILL_EFFECT_RVA  0x000072E0u  /* range effect object spawn */
#define SH_SKILL_EFFECT_RESUME_RVA 0x000072E7u
#define SH_VICTORY_RVA       0x000117D0u  /* PAB 0x1D: victory ending */
#define SH_VICTORY_RESUME_RVA 0x000117D7u
#define SH_DEFEAT_RVA        0x00011A90u  /* PAB 0x1E: failure ending */
#define SH_DEFEAT_RESUME_RVA 0x00011A97u
#define SH_INPUT_QUEUE_RVA    0x0001FF40u  /* input ring append (0x420290 calls this) */
#define SH_INPUT_QUEUE_RESUME_RVA 0x0001FF48u
#define SH_INPUT_ENQUEUE_RVA  0x00020290u  /* input wrapper (ECX=mgr, code) */
#define SH_FRAME_RVA         0x000129E0u  /* idle/frame update: input poll -> game tick -> UI */
#define SH_FRAME_RESUME_RVA  0x000129E5u  /* after MOV ECX, 0x448900 */
#define SH_FLOW_RVA          0x00001500u  /* next-level selection (victory/F11) */
#define SH_FLOW_RESUME_RVA   0x00001507u  /* after PUSH -1; PUSH 0x00438FE3 */
#define SH_BRANCH_RVA        0x00001660u  /* branch target loader (thiscall app, slot) */
#define SH_BRANCH_RESUME_RVA 0x00001667u  /* after PUSH -1; PUSH 0x00439003 */
#define SH_BGM_RVA           0x00023970u  /* BGM index -> runtime track table */
#define SH_BGM_RESUME_RVA    0x00023975u  /* after MOV AL, [0x00447CB3] */
#define SH_BGM_LAST_INDEX    141
#define SH_LOADSAVE_RVA      0x00002580u  /* game save loader: FUN_00402580(slot) */
#define SH_SKILL_LOOKUP_BASE_RVA 0x00003020u /* skill record arithmetic: FUN_00403020 */
#define SH_HUMAN_ROOT_RVA    0x00047D88u  /* skills root object; +2 = class/skill table */
#define SH_SKILL_EFFECT_ALLOC_RVA 0x00032751u /* FUN_00432751: effect object malloc */
#define SH_SKILL_EFFECT_INIT_RVA 0x00003680u   /* FUN_00403680: effect object ctor */
#define SH_SKILL_EFFECT_CELL_RVA 0x00003930u   /* FUN_00403930: cell effect setup */
#define SH_SKILL_EFFECT_ATTACH_RVA 0x00003780u /* FUN_00403780: frames + attach */
#define SH_MAP_VALID_RVA     0x0000BC00u  /* FUN_0040bc00: map x/y bounds check */
#define SH_EFFECT_TICK_RVA   0x00004320u  /* FUN_00404320: effect frame tick */
#define SH_EFFECT_TICK_RESUME_RVA 0x00004325u
#define SH_EFFECT_DAMAGE_RVA 0x000041E0u  /* FUN_004041e0: effect stage + damage */
#define SH_EFFECT_FRAME_TABLE_PTR_RVA 0x0004829Au /* dword ptr -> EFFECT frame table */
#define SH_EFFECT_HIT_TABLE_RVA 0x000435E8u /* static 60-word hit timing table */
#define SH_DIRECTION_RVA     0x0001E3A0u  /* FUN_0041e3a0: cell pair -> facing 0..3 */
#define SH_CHILD_HIT_RVA     0x00014290u  /* thiscall child rect hit test */
#define SH_INPUT_MGR_GLOBAL_RVA 0x00048900u /* DAT_00448900 = input manager */
#define SH_MOVE_RVA          0x00006000u  /* player move execution */
#define SH_MOVE_RESUME_RVA   0x00006005u
#define SH_CAST_RVA          0x00006150u  /* cast current skill */
#define SH_CAST_RESUME_RVA   0x00006156u
#define SH_ITEM_RVA          0x00008DC0u  /* apply item effect */
#define SH_ITEM_RESUME_RVA   0x00008DC7u
#define SH_MOVE_TO_RVA       0x00006070u  /* cast at a target cell */
#define SH_SET_ACTIVE_RVA    0x00009E10u  /* set battle+0x4A current unit */
#define SH_GET_FRAME_RVA     0x0001C0E0u  /* PANEL frame lookup (thiscall) */
#define SH_MAP_LOAD_RVA      0x00009860u  /* map object constructor (all four level loaders) */
#define SH_MAP_LOAD_RESUME_RVA 0x00009868u
#define SH_BATTLE_GLOBAL_RVA 0x00047D90u  /* DAT_00447D90 = battle object */
#define SH_APP_GLOBAL_RVA    0x00047CA0u  /* DAT_00447CA0 = App/game state (map@+0, round@+2) */
#define SH_SCENE_GLOBAL_RVA  0x00047CA4u  /* DAT_00447CA4 = scene state (0/2/3/4/5/6) */
#define SH_SCRIPT_GLOBAL_RVA 0x00048198u  /* DAT_00448198 = active PAB script object */
#define SH_LEVEL_TABLE_RVA   0x000430F0u  /* VA 0x4430F0: char* level slots 0..75 */
#define SH_UI_MGR_RVA        0x00048288u  /* DAT_00448288 = root UI manager */
#define SH_PANEL_MGR_RVA     0x000482B0u  /* DAT_004482B0 = PANEL frame manager */
#define SH_CFG_SCROLL_RVA    0x00047CB0u  /* game.ini SCROLLSPEED */
#define SH_CFG_SOUND_RVA     0x00047CA8u  /* game.ini SOUND (low byte) */
#define SH_CFG_VOICE_RVA     0x00047CA9u  /* game.ini VOICE (high byte) */
#define SH_CFG_MIDI_RVA      0x00047CB3u  /* game.ini MIDI */
#define SH_CFG_SAVE_RVA      0x00047CACu  /* game.ini SAVE */
#define SH_CFG_VIEWENEMY_RVA 0x00047D7Cu  /* game.ini VIEWENEMY */
#define SH_RING_VTABLE_RVA   0x0003B980u  /* command ring vtable */
#define SH_LEVEL_VTABLE_RVA  0x0003BFA8u  /* level object (7-button HUD/menu) */
#define SH_SHOP_VTABLE_RVA   0x0003BA5Cu  /* shop buy-list window */
#define SH_ITEMS_VTABLE_RVA  0x0003BFECu  /* inventory/items window */
#define SH_SYSTEM_VTABLE_RVA 0x0003BB74u  /* system-options window */
#define SH_TEXT_VTABLE_RVA   0x0003C03Cu  /* text box (talk/greeting) */
#define SH_DETAIL_VTABLE_RVA 0x0003BEACu  /* goods detail window */
#define SH_FORGE_VTABLE_RVA  0x0003BF00u  /* blacksmith 打鐵 window */
#define SH_PAWN_VTABLE_RVA   0x0003BF54u  /* pawn 典當 window */
#define SH_SAVE_VTABLE_RVA   0x0003BE68u  /* in-game save/load slot list */
#define SH_LOAD_VTABLE_RVA   0x0003BD0Cu  /* load slot list (title and in-game) */
#define SH_TITLE_VTABLE_RVA  0x0003BBFCu  /* title screen object */
#define SH_SCENE_VTABLE_RVA  0x0003B7B0u  /* scene view */
#define SH_BATTLE_VIEW_VTABLE_RVA 0x0003B93Cu /* battle map view */
#define SH_STATUS_VTABLE_RVA 0x0003BC84u  /* unit status panel */
#define SH_CONDITION_VTABLE_RVA 0x0003BB30u /* battle condition panel */
#define SH_NARRATION_VTABLE_RVA 0x0003C108u /* global bottom narration text box */
#define SH_CMD_TIMER_ID      0x5A18u
#define SH_CMD_TIMER_MS      100u
#define SH_CMD_FILE_NAME     L"logic-commands.txt"
#define SH_FLOW_FILE_NAME    L"logic-flow.txt"
#define SH_BRANCH_FILE_NAME  L"logic-flow-branch.txt"
#define SH_LEVELS_FILE_NAME  L"logic-levels.txt"
#define SH_SKILL_FILE_NAME   L"logic-skills.txt"
#define SH_LEVEL_NAME_MAX    96u
#define SH_LEVEL_SLOTS_ORIG  76u
#define SH_LEVEL_LIMIT_MAX   127u
#define SH_FLOW_VAR_COUNT    16u
#define SH_FLOW_VAR_NAME     32u
#define SH_FLOW_VAR_VALUE    48u
#define SH_SKILL_MAX         8u
#define SH_SKILL_SEG_COUNT   5u
#define SH_SKILL_RECORD_SIZE 0x3Au
#define SH_SKILL_SHAPE_MAX   64u

static HMODULE g_self = NULL;
static FILE *g_log = NULL;
static CRITICAL_SECTION g_log_lock;
static int g_log_lock_ready = 0;
static wchar_t g_bin_dir[MAX_PATH];
static wchar_t g_log_path[MAX_PATH];
static wchar_t g_log_rot_path[MAX_PATH];
static size_t g_log_bytes = 0;
static size_t g_log_limit = 8u * 1024u * 1024u;
static unsigned g_event_mask = 0x0Fu;  /* ui|unit|battle|flow; all by default */
static int g_action_checks = 1;        /* logic_action_checks: turn+range checks */
static int g_flow_enabled = 0;         /* logic_flow: external next-level table */
static int g_levels_enabled = 0;       /* logic_levels: override level table names */
static int g_level_override_count = 0;
static int g_flow_f11 = 1;             /* logic_flow_f11: apply flow table to F11 */
static char g_flow_var_names[SH_FLOW_VAR_COUNT][SH_FLOW_VAR_NAME];
static char g_flow_var_values[SH_FLOW_VAR_COUNT][SH_FLOW_VAR_VALUE];
static int g_skills_enabled = 0;       /* logic_skills: custom skill record overrides */
static int g_level_limit = SH_LEVEL_SLOTS_ORIG;
static int g_level_expanded = 0;
static char g_level_override_names[SH_LEVEL_LIMIT_MAX][SH_LEVEL_NAME_MAX];
static char *g_level_table[SH_LEVEL_LIMIT_MAX];
static char g_empty_level_name[1] = "";

#define SH_SKF_ACTION    (1u << 0)
#define SH_SKF_EFFECT    (1u << 1)
#define SH_SKF_WIDTH     (1u << 2)
#define SH_SKF_CATEGORY  (1u << 3)
#define SH_SKF_MP        (1u << 4)
#define SH_SKF_POWER     (1u << 5)
#define SH_SKF_HIT       (1u << 6)
#define SH_SKF_CRIT      (1u << 7)
#define SH_SKF_RANGE     (1u << 8)
#define SH_SKF_EFFECT2   (1u << 9)  /* +0x18: stage-1 effect (fx2=) */
#define SH_SKF_EFFECT3   (1u << 10) /* +0x1A: stage-2 effect (fx3=) */

#define SH_SKS_FRAME     (1u << 0)
#define SH_SKS_MULT      (1u << 1)
#define SH_SKS_DIR       (1u << 2)

typedef struct {
    unsigned mask;
    int has_fx;
    short frame;
    short mult;
    short dir;
    unsigned short fx;
} SH_SKILL_SEG_OVERRIDE;

typedef struct {
    unsigned defined;
    unsigned built;
    unsigned char cls;
    unsigned char skill;
    unsigned base_mask;
    unsigned action;
    unsigned effect;
    unsigned effect2;
    unsigned effect3;
    unsigned width;
    unsigned category;
    unsigned mp;
    short power;
    short hit;
    unsigned crit;
    unsigned range;
    unsigned shape_count;
    short shape_dx[SH_SKILL_SHAPE_MAX];
    short shape_dy[SH_SKILL_SHAPE_MAX];
    SH_SKILL_SEG_OVERRIDE seg[SH_SKILL_SEG_COUNT];
    unsigned char clones[SH_SKILL_SEG_COUNT][SH_SKILL_RECORD_SIZE];
} SH_SKILL_OVERRIDE;

static SH_SKILL_OVERRIDE g_skill_defs[SH_SKILL_MAX];
static unsigned g_skill_def_count = 0;
static int g_skill_defs_loaded = 0;

static LONG g_seq = 0;
static int g_initialized = 0;
static HMODULE g_exe_base = NULL;
static HWND g_game_hwnd = NULL;
static UINT_PTR g_cmd_timer = 0;
static int g_cmd_lines_done = 0;
static int g_cmd_waiting = 0;
static int g_cmd_wait_condition = 0;  /* 1 = camp, 2 = unit idle */
static DWORD g_cmd_wait_until = 0;
static DWORD g_cmd_wait_started = 0;
static int g_cmd_wait_timeout = 0;    /* condition timeout, 0 = no timeout */
static unsigned g_cmd_wait_arg = 0;
static char g_cmd_wait_cmd[32];
static void (__cdecl *g_shim_click)(int gx, int gy) = NULL;
static void (__cdecl *g_shim_rclick)(int gx, int gy) = NULL;
static void (__cdecl *g_shim_char)(int code) = NULL;

/* Referenced by hp_hook.S / I-01 entry stubs. */
void *g_hp_resume = NULL;
void *g_hp_adjust_resume = NULL;
void *g_mp_adjust_resume = NULL;
void *g_command_resume = NULL;
void *g_move_resume = NULL;
void *g_cast_resume = NULL;
void *g_item_resume = NULL;
void *g_map_load_resume = NULL;
void *g_victory_resume = NULL;
void *g_defeat_resume = NULL;
void *g_input_resume = NULL;
void *g_frame_resume = NULL;
void *g_flow_resume = NULL;
void *g_branch_resume = NULL;
void *g_bgm_resume = NULL;
void *g_skill_lookup_resume = NULL;
void *g_skill_effect_resume = NULL;
void *g_effect_tick_resume = NULL;
void hp_apply_log(void *unit, int damage);
void hp_heal_log(void *unit, int amount);
void mp_heal_log(void *unit, int amount);
void unit_command_log(void *unit, int command_id);
void unit_move_log(void *unit, const void *dst);
void unit_skill_log(void *unit);
void unit_item_log(void *target, void *user, int item_id);
void map_load_log(void *map_obj, const char *map_name);
void victory_log(void *script, const void *payload);
void defeat_log(void *script, const void *payload);
void input_enqueue_log(void *mgr);
void frame_tick_log(void);
void flow_next_log(void *app, unsigned long return_address);
static int event_enabled(const char *event);
static void rotate_log_locked(void);
static void *get_battle(void);
static void *get_app(void);
static const char *ui_window_name(unsigned vtable);
static const char *shop_mode_name(unsigned submenu);
static void *find_visible_ui_control(unsigned vtable_rva);
static VOID CALLBACK command_timer_proc(HWND hwnd, UINT msg, UINT_PTR id, DWORD time);

static const unsigned char k_hp_apply_sig[] = {
    0x64, 0xA1, 0x00, 0x00, 0x00, 0x00, /* MOV EAX, FS:[0] */
    0x6A, 0xFF,                         /* PUSH -1 */
    0x68, 0x15, 0x94, 0x43, 0x00,       /* PUSH 0x00439415 */
    0x50,                               /* PUSH EAX */
    0x66, 0x8B, 0x44, 0x24, 0x10        /* MOV AX, WORD PTR [ESP+0x10] */
};

static const unsigned char k_exec_cmd_sig[] = {
    0x56, 0x8B, 0xF1, 0x57, 0x6A, 0x08, 0x8B, 0x4E
};
static const unsigned char k_select_skill_sig[] = {
    0x66, 0x8B, 0x44, 0x24, 0x04, 0x56, 0x8B, 0xF1
};
static const unsigned char k_move_sig[] = {
    0x8B, 0x44, 0x24, 0x04, 0x56, 0x8B, 0xF1, 0x8B
};
static const unsigned char k_cast_sig[] = {
    0x64, 0xA1, 0x00, 0x00, 0x00, 0x00, 0x6A, 0xFF
};
static const unsigned char k_item_sig[] = {
    0x6A, 0xFF, 0x68, 0xE1, 0x96, 0x43, 0x00, 0x64
};
static const unsigned char k_move_to_sig[] = {
    0x8B, 0x54, 0x24, 0x04, 0x56, 0x8D, 0x81, 0x16
};
static const unsigned char k_set_active_sig[] = {
    0x83, 0xEC, 0x08, 0x8D, 0x54, 0x24, 0x00, 0x56,
    0x8B, 0xF1, 0x8B, 0x4C, 0x24, 0x10, 0x52, 0x89
};
static const unsigned char k_get_frame_sig[] = {
    0x0F, 0xBF, 0x44, 0x24, 0x04, 0x8B, 0x51, 0x06
};
static const unsigned char k_command_sig[] = {
    0x56, 0x57, 0x66, 0x8B, 0x7C, 0x24, 0x0C, 0x8B
};
static const unsigned char k_map_load_sig[] = {
    0x56, 0x8B, 0xF1, 0x66, 0x81, 0x26, 0x00, 0xFC
};
static const unsigned char k_hp_adjust_sig[] = {
    0x64, 0xA1, 0x00, 0x00, 0x00, 0x00, 0x6A, 0xFF,
    0x68, 0x2B, 0x94, 0x43, 0x00, 0x50, 0x64, 0x89
};
static const unsigned char k_mp_adjust_sig[] = {
    0x64, 0xA1, 0x00, 0x00, 0x00, 0x00, 0x6A, 0xFF,
    0x68, 0x4B, 0x94, 0x43, 0x00, 0x50, 0x64, 0x89
};
static const unsigned char k_victory_sig[] = {
    0x6A, 0xFF, 0x68, 0x41, 0x98, 0x43, 0x00, 0x64
};
static const unsigned char k_defeat_sig[] = {
    0x6A, 0xFF, 0x68, 0x5B, 0x98, 0x43, 0x00, 0x64
};
static const unsigned char k_input_queue_sig[] = {
    0x66, 0x8B, 0x41, 0x38, 0x66, 0x3B, 0x41, 0x3A
};
static const unsigned char k_input_enqueue_sig[] = {
    0x8B, 0x44, 0x24, 0x04, 0x89, 0x41, 0x3C, 0xE8
};
static const unsigned char k_frame_sig[] = {
    0xB9, 0x00, 0x89, 0x44, 0x00  /* MOV ECX, 0x00448900 */
};
static const unsigned char k_flow_sig[] = {
    0x6A, 0xFF, 0x68, 0xE3, 0x8F, 0x43, 0x00, 0x64
};
static const unsigned char k_branch_sig[] = {
    0x6A, 0xFF, 0x68, 0x03, 0x90, 0x43, 0x00
};
static const unsigned char k_bgm_sig[] = {
    0xA0, 0xB3, 0x7C, 0x44, 0x00
};
static const unsigned char k_loadsave_sig[] = {
    0x6A, 0xFF, 0x68, 0x29, 0x91, 0x43, 0x00
};
static const unsigned char k_get_skill_sig[] = {
    0x66, 0x8B, 0x81, 0x92, 0x00, 0x00, 0x00
};
static const unsigned char k_skill_lookup_base_sig[] = {
    0x0F, 0xBF, 0x54, 0x24, 0x04, 0x8B, 0xC2, 0x8B
};
static const unsigned char k_skill_effect_sig[] = {
    0x6A, 0xFF, 0x68, 0xFB, 0x95, 0x43, 0x00
};
static const unsigned char k_effect_tick_sig[] = {
    0x53, 0x56, 0x8B, 0xF1, 0x57
};

typedef void (__attribute__((thiscall)) *PFN_SELECT_SKILL)(void *unit, unsigned short index);
typedef void *(__attribute__((fastcall)) *PFN_GET_SKILL)(void *unit);
typedef int (__attribute__((fastcall)) *PFN_EXEC_CMD)(void *unit);
typedef void (__attribute__((thiscall)) *PFN_SET_ACTIVE)(void *battle, void *unit);
typedef void *( __attribute__((thiscall)) *PFN_GET_FRAME)(void *panel, int group, int frame);
typedef int (__attribute__((thiscall)) *PFN_CHILD_HIT)(void *child);
typedef void (__attribute__((thiscall)) *PFN_INPUT_ENQUEUE)(void *mgr, int code);
typedef void (__attribute__((thiscall)) *PFN_BRANCH_LOAD)(void *app, int slot);
typedef void (*PFN_BGM_PLAY)(int index, int mode);
typedef int (*PFN_LOAD_SAVE)(int slot);
typedef int (__attribute__((thiscall)) *PFN_ITEM_EFFECT)(void *target, void *user,
                                                         short item_id);
typedef void *(__attribute__((thiscall)) *PFN_SKILL_LOOKUP_BASE)(
    void *root, short class_id, short skill_index);
typedef void *(__cdecl *PFN_SKILL_EFFECT_ALLOC)(size_t size);
typedef void *(__attribute__((thiscall)) *PFN_SKILL_EFFECT_INIT)(
    void *obj, void *caster);
typedef void (__attribute__((thiscall)) *PFN_SKILL_EFFECT_CELL)(
    void *obj, void *cell, short direction);
typedef void (__attribute__((thiscall)) *PFN_SKILL_EFFECT_ATTACH)(
    void *obj, short mult, short stage);
typedef int (__attribute__((thiscall)) *PFN_MAP_VALID)(
    void *map, short x, short y);
typedef void (__attribute__((thiscall)) *PFN_EFFECT_DAMAGE)(void *obj);
typedef unsigned (__cdecl *PFN_DIRECTION)(short *from, short *to);

static unsigned long next_seq(void)
{
    return (unsigned long)InterlockedIncrement(&g_seq);
}

static void write_log_line(const char *line)
{
    size_t need;

    if (!g_log || !line) return;
    if (g_log_lock_ready) EnterCriticalSection(&g_log_lock);
    need = strlen(line) + 1;
    if (g_log_limit > 0 && g_log_bytes > 0 &&
        g_log_bytes + need > g_log_limit) {
        rotate_log_locked();
    }
    if (!g_log) {
        if (g_log_lock_ready) LeaveCriticalSection(&g_log_lock);
        return;
    }
    fputs(line, g_log);
    fputc('\n', g_log);
    fflush(g_log);
    g_log_bytes += need;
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

/* I-01 event classes controlled by [shim] logic_events=all|ui,unit,battle,flow */
#define SH_EV_UI      0x01u
#define SH_EV_UNIT    0x02u
#define SH_EV_BATTLE  0x04u
#define SH_EV_FLOW    0x08u

static unsigned event_category(const char *event)
{
    if (!event) return 0;
    if (!strcmp(event, "input_enqueue") || !strcmp(event, "unit_command"))
        return SH_EV_UI;
    if (!strcmp(event, "unit_move") || !strcmp(event, "unit_skill") ||
        !strcmp(event, "unit_item") || !strcmp(event, "skill_override") ||
        !strcmp(event, "skill_effect") || !strcmp(event, "skill_shape"))
        return SH_EV_UNIT;
    if (!strcmp(event, "hp_apply") || !strcmp(event, "hp_heal") ||
        !strcmp(event, "mp_heal"))
        return SH_EV_BATTLE;
    if (!strcmp(event, "map_load") || !strcmp(event, "battle_start") ||
        !strcmp(event, "battle_end") || !strcmp(event, "turn") ||
        !strcmp(event, "scene") ||
        !strcmp(event, "flow_next") ||
        !strcmp(event, "victory") || !strcmp(event, "defeat"))
        return SH_EV_FLOW;
    return 0;  /* lifecycle and I-02 command events are always logged */
}

static int event_enabled(const char *event)
{
    unsigned category = event_category(event);
    return category == 0 || (g_event_mask & category) != 0;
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

static unsigned read_u32(const void *base, unsigned offset)
{
    uint32_t v;
    memcpy(&v, (const unsigned char *)base + offset, sizeof(v));
    return (unsigned)v;
}

static void write_u16(void *base, unsigned offset, unsigned value)
{
    uint16_t v = (uint16_t)value;
    memcpy((unsigned char *)base + offset, &v, sizeof(v));
}

static void write_u32(void *base, unsigned offset, unsigned value)
{
    uint32_t v = (uint32_t)value;
    memcpy((unsigned char *)base + offset, &v, sizeof(v));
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
    void *battle;
    void *app;
    int map_id = -1, round = -1, camp = -1, phase = -1;

    if (!g_log || !unit) return;
    if (!event_enabled("hp_apply")) return;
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
    app = get_app();
    battle = get_battle();
    if (app) {
        map_id = read_i16(app, 0);
        round = read_i16(app, 2);
    }
    if (battle) {
        camp = (int)read_u8(battle, 0x18);
        phase = read_i16(battle, 2);
    }

    seq = next_seq();
    snprintf(line, sizeof(line),
             "{\"event\":\"hp_apply\",\"seq\":%lu,\"t_ms\":%lu,"
             "\"unit\":\"0x%08lX\",\"type\":%d,\"team\":%u,\"level\":%d,"
             "\"x\":%d,\"y\":%d,\"name\":\"%s\","
             "\"hp_before\":%d,\"hp_max\":%d,\"damage\":%d,\"hp_after\":%d,"
             "\"map\":%d,\"round\":%d,\"battle\":\"0x%08lX\","
             "\"camp\":%d,\"phase\":%d}",
             seq, (unsigned long)GetTickCount(),
             (unsigned long)(uintptr_t)unit,
             type_id, team, level, x, y, name_json,
             hp_before, hp_max, damage, hp_after,
             map_id, round, (unsigned long)(uintptr_t)battle, camp, phase);
    write_log_line(line);
}

static void log_json_event(const char *event, const char *detail)
{
    char line[4096];
    char esc[512];
    char utc[40];
    char exe[128];

    if (!event_enabled(event)) return;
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
    if (memcmp((const unsigned char *)exe + SH_EXEC_CMD_RVA, k_exec_cmd_sig,
               sizeof(k_exec_cmd_sig)) != 0) {
        snprintf(why, whycap, "FUN_00409690 signature mismatch");
        return 0;
    }
    if (memcmp((const unsigned char *)exe + SH_SELECT_SKILL_RVA, k_select_skill_sig,
               sizeof(k_select_skill_sig)) != 0) {
        snprintf(why, whycap, "FUN_00408a70 signature mismatch");
        return 0;
    }
    if (memcmp((const unsigned char *)exe + SH_MOVE_RVA, k_move_sig,
               sizeof(k_move_sig)) != 0) {
        snprintf(why, whycap, "FUN_00406000 signature mismatch");
        return 0;
    }
    if (memcmp((const unsigned char *)exe + SH_CAST_RVA, k_cast_sig,
               sizeof(k_cast_sig)) != 0) {
        snprintf(why, whycap, "FUN_00406150 signature mismatch");
        return 0;
    }
    if (memcmp((const unsigned char *)exe + SH_ITEM_RVA, k_item_sig,
               sizeof(k_item_sig)) != 0) {
        snprintf(why, whycap, "FUN_00408dc0 signature mismatch");
        return 0;
    }
    if (memcmp((const unsigned char *)exe + SH_MOVE_TO_RVA, k_move_to_sig,
               sizeof(k_move_to_sig)) != 0) {
        snprintf(why, whycap, "FUN_00406070 signature mismatch");
        return 0;
    }
    if (memcmp((const unsigned char *)exe + SH_SET_ACTIVE_RVA, k_set_active_sig,
               sizeof(k_set_active_sig)) != 0) {
        snprintf(why, whycap, "FUN_00409e10 signature mismatch");
        return 0;
    }
    if (memcmp((const unsigned char *)exe + SH_GET_FRAME_RVA, k_get_frame_sig,
               sizeof(k_get_frame_sig)) != 0) {
        snprintf(why, whycap, "FUN_0041c0e0 signature mismatch");
        return 0;
    }
    if (memcmp((const unsigned char *)exe + SH_COMMAND_RVA, k_command_sig,
               sizeof(k_command_sig)) != 0) {
        snprintf(why, whycap, "FUN_00409540 signature mismatch");
        return 0;
    }
    if (memcmp((const unsigned char *)exe + SH_MAP_LOAD_RVA, k_map_load_sig,
               sizeof(k_map_load_sig)) != 0) {
        snprintf(why, whycap, "FUN_00409860 signature mismatch");
        return 0;
    }
    if (memcmp((const unsigned char *)exe + SH_HP_ADJUST_RVA, k_hp_adjust_sig,
               sizeof(k_hp_adjust_sig)) != 0) {
        snprintf(why, whycap, "FUN_00404f20 signature mismatch");
        return 0;
    }
    if (memcmp((const unsigned char *)exe + SH_MP_ADJUST_RVA, k_mp_adjust_sig,
               sizeof(k_mp_adjust_sig)) != 0) {
        snprintf(why, whycap, "FUN_00405010 signature mismatch");
        return 0;
    }
    if (memcmp((const unsigned char *)exe + SH_VICTORY_RVA, k_victory_sig,
               sizeof(k_victory_sig)) != 0) {
        snprintf(why, whycap, "FUN_004117d0 signature mismatch");
        return 0;
    }
    if (memcmp((const unsigned char *)exe + SH_DEFEAT_RVA, k_defeat_sig,
               sizeof(k_defeat_sig)) != 0) {
        snprintf(why, whycap, "FUN_00411a90 signature mismatch");
        return 0;
    }
    if (memcmp((const unsigned char *)exe + SH_INPUT_QUEUE_RVA,
               k_input_queue_sig, sizeof(k_input_queue_sig)) != 0) {
        snprintf(why, whycap, "FUN_0041ff40 signature mismatch");
        return 0;
    }
    if (memcmp((const unsigned char *)exe + SH_INPUT_ENQUEUE_RVA,
               k_input_enqueue_sig, sizeof(k_input_enqueue_sig)) != 0) {
        snprintf(why, whycap, "FUN_00420290 signature mismatch");
        return 0;
    }
    if (memcmp((const unsigned char *)exe + SH_FRAME_RVA,
               k_frame_sig, sizeof(k_frame_sig)) != 0) {
        snprintf(why, whycap, "FUN_004129e0 signature mismatch");
        return 0;
    }
    if (memcmp((const unsigned char *)exe + SH_FLOW_RVA,
               k_flow_sig, sizeof(k_flow_sig)) != 0) {
        snprintf(why, whycap, "FUN_00401500 signature mismatch");
        return 0;
    }
    if (memcmp((const unsigned char *)exe + SH_BRANCH_RVA,
               k_branch_sig, sizeof(k_branch_sig)) != 0) {
        snprintf(why, whycap, "FUN_00401660 signature mismatch");
        return 0;
    }
    if (memcmp((const unsigned char *)exe + SH_BGM_RVA,
               k_bgm_sig, sizeof(k_bgm_sig)) != 0) {
        snprintf(why, whycap, "FUN_00423970 signature mismatch");
        return 0;
    }
    if (memcmp((const unsigned char *)exe + SH_LOADSAVE_RVA,
               k_loadsave_sig, sizeof(k_loadsave_sig)) != 0) {
        snprintf(why, whycap, "FUN_00402580 signature mismatch");
        return 0;
    }
    if (g_skills_enabled) {
        if (memcmp((const unsigned char *)exe + SH_GET_SKILL_RVA,
                   k_get_skill_sig, sizeof(k_get_skill_sig)) != 0) {
            snprintf(why, whycap, "FUN_00408a50 signature mismatch");
            return 0;
        }
        if (memcmp((const unsigned char *)exe + SH_SKILL_LOOKUP_BASE_RVA,
                   k_skill_lookup_base_sig, sizeof(k_skill_lookup_base_sig)) != 0) {
            snprintf(why, whycap, "FUN_00403020 signature mismatch");
            return 0;
        }
        if (memcmp((const unsigned char *)exe + SH_SKILL_EFFECT_RVA,
                   k_skill_effect_sig, sizeof(k_skill_effect_sig)) != 0) {
            snprintf(why, whycap, "FUN_004072e0 signature mismatch");
            return 0;
        }
        if (memcmp((const unsigned char *)exe + SH_EFFECT_TICK_RVA,
                   k_effect_tick_sig, sizeof(k_effect_tick_sig)) != 0) {
            snprintf(why, whycap, "FUN_00404320 signature mismatch");
            return 0;
        }
    }
    return 1;
}

extern void hp_apply_stub(void);
extern void hp_heal_stub(void);
extern void mp_heal_stub(void);
extern void unit_command_stub(void);
extern void unit_move_stub(void);
extern void unit_skill_stub(void);
extern void unit_item_stub(void);
extern void map_load_stub(void);
extern void victory_stub(void);
extern void defeat_stub(void);
extern void input_enqueue_stub(void);
extern void frame_stub(void);
extern void flow_stub(void);
extern void branch_stub(void);
extern void bgm_stub(void);
extern void skill_lookup_stub(void);
extern void skill_effect_stub(void);
extern void effect_tick_stub(void);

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

static int install_jump(HMODULE exe, unsigned rva, const char *label,
                        void *stub, int overwrite, void **resume,
                        unsigned resume_rva, char *why, size_t whycap)
{
    unsigned char *site = (unsigned char *)exe + rva;
    intptr_t delta = (intptr_t)stub - ((intptr_t)site + 5);
    int32_t rel32 = (int32_t)delta;
    DWORD old_prot = 0, changed = 0;
    int i;

    if (overwrite < 5 || overwrite > 8) {
        snprintf(why, whycap, "%s: invalid overwrite length %d", label, overwrite);
        return 0;
    }
    if (delta < INT32_MIN || delta > INT32_MAX) {
        snprintf(why, whycap, "%s: stub out of rel32 range (%lX)",
                 label, (unsigned long)delta);
        return 0;
    }
    if (!VirtualProtect(site, (SIZE_T)overwrite, PAGE_EXECUTE_READWRITE, &old_prot)) {
        snprintf(why, whycap, "%s: VirtualProtect failed err=%lu",
                 label, (unsigned long)GetLastError());
        return 0;
    }
    *resume = (void *)((unsigned char *)exe + resume_rva);
    site[0] = 0xE9;
    memcpy(site + 1, &rel32, sizeof(rel32));
    for (i = 5; i < overwrite; ++i) site[i] = 0x90;
    FlushInstructionCache(GetCurrentProcess(), site, (SIZE_T)overwrite);
    if (!VirtualProtect(site, (SIZE_T)overwrite, old_prot, &changed)) {
        snprintf(why, whycap, "%s: VirtualProtect restore failed err=%lu",
                 label, (unsigned long)GetLastError());
        return 0;
    }
    return 1;
}

static int install_event_hooks(HMODULE exe, char *why, size_t whycap)
{
    if (!install_jump(exe, SH_COMMAND_RVA, "unit_command",
                      (void *)unit_command_stub, 7, &g_command_resume,
                      SH_COMMAND_RESUME_RVA, why, whycap)) return 0;
    if (!install_jump(exe, SH_MOVE_RVA, "unit_move",
                      (void *)unit_move_stub, 5, &g_move_resume,
                      SH_MOVE_RESUME_RVA, why, whycap)) return 0;
    if (!install_jump(exe, SH_CAST_RVA, "unit_skill",
                      (void *)unit_skill_stub, 6, &g_cast_resume,
                      SH_CAST_RESUME_RVA, why, whycap)) return 0;
    if (!install_jump(exe, SH_ITEM_RVA, "unit_item",
                      (void *)unit_item_stub, 7, &g_item_resume,
                      SH_ITEM_RESUME_RVA, why, whycap)) return 0;
    if (!install_jump(exe, SH_MAP_LOAD_RVA, "map_load",
                      (void *)map_load_stub, 8, &g_map_load_resume,
                      SH_MAP_LOAD_RESUME_RVA, why, whycap)) return 0;
    if (!install_jump(exe, SH_HP_ADJUST_RVA, "hp_heal",
                      (void *)hp_heal_stub, 6, &g_hp_adjust_resume,
                      SH_HP_ADJUST_RESUME_RVA, why, whycap)) return 0;
    if (!install_jump(exe, SH_MP_ADJUST_RVA, "mp_heal",
                      (void *)mp_heal_stub, 6, &g_mp_adjust_resume,
                      SH_MP_ADJUST_RESUME_RVA, why, whycap)) return 0;
    if (!install_jump(exe, SH_VICTORY_RVA, "victory",
                      (void *)victory_stub, 7, &g_victory_resume,
                      SH_VICTORY_RESUME_RVA, why, whycap)) return 0;
    if (!install_jump(exe, SH_DEFEAT_RVA, "defeat",
                      (void *)defeat_stub, 7, &g_defeat_resume,
                      SH_DEFEAT_RESUME_RVA, why, whycap)) return 0;
    if (!install_jump(exe, SH_INPUT_QUEUE_RVA, "input_enqueue",
                      (void *)input_enqueue_stub, 8, &g_input_resume,
                      SH_INPUT_QUEUE_RESUME_RVA, why, whycap)) return 0;
    if (!install_jump(exe, SH_FRAME_RVA, "frame_tick",
                      (void *)frame_stub, 5, &g_frame_resume,
                      SH_FRAME_RESUME_RVA, why, whycap)) return 0;
    if (!install_jump(exe, SH_FLOW_RVA, "next_level",
                      (void *)flow_stub, 7, &g_flow_resume,
                      SH_FLOW_RESUME_RVA, why, whycap)) return 0;
    if (!install_jump(exe, SH_BRANCH_RVA, "branch_level",
                      (void *)branch_stub, 7, &g_branch_resume,
                      SH_BRANCH_RESUME_RVA, why, whycap)) return 0;
    if (!install_jump(exe, SH_BGM_RVA, "bgm_play",
                      (void *)bgm_stub, 5, &g_bgm_resume,
                      SH_BGM_RESUME_RVA, why, whycap)) return 0;
    if (g_skills_enabled) {
        if (!install_jump(exe, SH_GET_SKILL_RVA, "skill_lookup",
                          (void *)skill_lookup_stub, 7, &g_skill_lookup_resume,
                          SH_GET_SKILL_RESUME_RVA, why, whycap)) return 0;
        if (!install_jump(exe, SH_SKILL_EFFECT_RVA, "skill_effect",
                          (void *)skill_effect_stub, 7, &g_skill_effect_resume,
                          SH_SKILL_EFFECT_RESUME_RVA, why, whycap)) return 0;
        if (!install_jump(exe, SH_EFFECT_TICK_RVA, "effect_tick",
                          (void *)effect_tick_stub, 5, &g_effect_tick_resume,
                          SH_EFFECT_TICK_RESUME_RVA, why, whycap)) return 0;
    }
    return 1;
}

static int open_log(void)
{
    wchar_t dir[MAX_PATH];
    wchar_t *p;

    if (!g_self) return 0;
    if (!GetModuleFileNameW(g_self, dir, MAX_PATH)) return 0;
    p = wcsrchr(dir, L'\\');
    if (p) *p = 0;
    if (lstrlenW(dir) + 16 >= MAX_PATH) return 0;
    lstrcpyW(g_bin_dir, dir);
    lstrcpyW(g_log_path, dir);
    lstrcatW(g_log_path, L"\\logic.jsonl");
    lstrcpyW(g_log_rot_path, dir);
    lstrcatW(g_log_rot_path, L"\\logic.1.jsonl");
    g_log = _wfopen(g_log_path, L"wb");
    if (!g_log) return 0;
    g_log_bytes = 0;
    if (!g_log_lock_ready) {
        InitializeCriticalSection(&g_log_lock);
        g_log_lock_ready = 1;
    }
    return 1;
}

static void rotate_log_locked(void)
{
    if (!g_log || !g_log_path[0]) return;
    fclose(g_log);
    g_log = NULL;
    DeleteFileW(g_log_rot_path);
    if (MoveFileW(g_log_path, g_log_rot_path)) {
        g_log = _wfopen(g_log_path, L"wb");
        g_log_bytes = 0;
    } else {
        g_log = _wfopen(g_log_path, L"ab");
        g_log_limit = 0;
    }
    if (!g_log) g_log_limit = 0;
}

static int ini_key_equals(const char *a, size_t alen, const char *key)
{
    size_t i;
    if (alen != strlen(key)) return 0;
    for (i = 0; i < alen; ++i) {
        char ca = a[i], cb = key[i];
        if (ca >= 'A' && ca <= 'Z') ca = (char)(ca - 'A' + 'a');
        if (cb >= 'A' && cb <= 'Z') cb = (char)(cb - 'A' + 'a');
        if (ca != cb) return 0;
    }
    return 1;
}

static int read_ini_value(const char *key, char *out, size_t cap)
{
    wchar_t path[MAX_PATH];
    FILE *f;
    char line[1024];
    int first = 1;
    int found = 0;

    if (!out || cap == 0 || !g_bin_dir[0]) return 0;
    out[0] = 0;
    lstrcpyW(path, g_bin_dir);
    lstrcatW(path, L"\\shim.ini");
    f = _wfopen(path, L"rb");
    if (!f) return 0;
    while (fgets(line, sizeof(line), f)) {
        char *p = line;
        char *eq;
        char *end;
        size_t klen;

        if (first) {
            if ((unsigned char)p[0] == 0xEF &&
                (unsigned char)p[1] == 0xBB &&
                (unsigned char)p[2] == 0xBF) p += 3;
            first = 0;
        }
        while (*p == ' ' || *p == '\t') ++p;
        if (*p == ';' || *p == '#' || *p == '[' || *p == 0) continue;
        eq = strchr(p, '=');
        if (!eq) continue;
        end = eq;
        while (end > p && (end[-1] == ' ' || end[-1] == '\t')) --end;
        klen = (size_t)(end - p);
        if (!ini_key_equals(p, klen, key)) continue;
        p = eq + 1;
        while (*p == ' ' || *p == '\t') ++p;
        end = p + strlen(p);
        while (end > p && (end[-1] == '\r' || end[-1] == '\n' ||
                           end[-1] == ' ' || end[-1] == '\t')) --end;
        if ((size_t)(end - p) >= cap) end = p + cap - 1;
        memcpy(out, p, (size_t)(end - p));
        out[end - p] = 0;
        found = 1;
        break;
    }
    fclose(f);
    return found;
}

static void load_event_config(void)
{
    char value[256];
    char *tok;

    g_event_mask = SH_EV_UI | SH_EV_UNIT | SH_EV_BATTLE | SH_EV_FLOW;
    if (read_ini_value("logic_events", value, sizeof(value)) && value[0]) {
        unsigned mask = 0;
        tok = strtok(value, ",; \t\r\n");
        while (tok) {
            if (!_stricmp(tok, "all")) {
                mask = SH_EV_UI | SH_EV_UNIT | SH_EV_BATTLE | SH_EV_FLOW;
            } else if (!_stricmp(tok, "none")) {
                mask = 0;
            } else if (!_stricmp(tok, "ui")) {
                mask |= SH_EV_UI;
            } else if (!_stricmp(tok, "unit")) {
                mask |= SH_EV_UNIT;
            } else if (!_stricmp(tok, "battle")) {
                mask |= SH_EV_BATTLE;
            } else if (!_stricmp(tok, "flow")) {
                mask |= SH_EV_FLOW;
            }
            tok = strtok(NULL, ",; \t\r\n");
        }
        g_event_mask = mask;
    }

    g_log_limit = 8u * 1024u * 1024u;
    if (read_ini_value("logic_log_max_kb", value, sizeof(value)) && value[0]) {
        char *endp = NULL;
        unsigned long kb = strtoul(value, &endp, 10);
        if (endp && endp != value) {
            if (kb == 0) g_log_limit = 0;
            else {
                if (kb > 1048576ul) kb = 1048576ul;
                g_log_limit = (size_t)kb * 1024u;
            }
        }
    }

    g_action_checks = 1;
    if (read_ini_value("logic_action_checks", value, sizeof(value)) && value[0]) {
        if (!_stricmp(value, "0") || !_stricmp(value, "off") ||
            !_stricmp(value, "false") || !_stricmp(value, "no")) {
            g_action_checks = 0;
        }
    }

    g_flow_enabled = 0;
    if (read_ini_value("logic_flow", value, sizeof(value)) && value[0]) {
        if (_stricmp(value, "0") && _stricmp(value, "off") &&
            _stricmp(value, "false") && _stricmp(value, "no")) {
            g_flow_enabled = 1;
        }
    }

    g_flow_f11 = 1;
    if (read_ini_value("logic_flow_f11", value, sizeof(value)) && value[0]) {
        if (!_stricmp(value, "0") || !_stricmp(value, "off") ||
            !_stricmp(value, "false") || !_stricmp(value, "no")) {
            g_flow_f11 = 0;
        }
    }

    g_skills_enabled = 0;
    if (read_ini_value("logic_skills", value, sizeof(value)) && value[0]) {
        if (_stricmp(value, "0") && _stricmp(value, "off") &&
            _stricmp(value, "false") && _stricmp(value, "no")) {
            g_skills_enabled = 1;
        }
    }

    g_levels_enabled = 0;
    if (read_ini_value("logic_levels", value, sizeof(value)) && value[0]) {
        if (_stricmp(value, "0") && _stricmp(value, "off") &&
            _stricmp(value, "false") && _stricmp(value, "no")) {
            g_levels_enabled = 1;
        }
    }

    g_level_limit = SH_LEVEL_SLOTS_ORIG;
    if (read_ini_value("logic_level_max", value, sizeof(value)) && value[0]) {
        char *end = NULL;
        long requested = strtol(value, &end, 10);
        if (end != value) {
            if (requested < (long)SH_LEVEL_SLOTS_ORIG)
                requested = SH_LEVEL_SLOTS_ORIG;
            if (requested > (long)SH_LEVEL_LIMIT_MAX)
                requested = SH_LEVEL_LIMIT_MAX;
            g_level_limit = (int)requested;
        }
    }
    if (!g_levels_enabled) g_level_limit = SH_LEVEL_SLOTS_ORIG;
}

/* ===================== I-02 command interface ===================== */

static int dll_dir_w(wchar_t *out, size_t cap)
{
    wchar_t path[MAX_PATH];
    wchar_t *p;

    if (!g_self || !out || cap == 0) return 0;
    if (!GetModuleFileNameW(g_self, path, MAX_PATH)) return 0;
    p = wcsrchr(path, L'\\');
    if (p) *p = 0;
    if (wcslen(path) + 1 > cap) return 0;
    lstrcpynW(out, path, (int)cap);
    return 1;
}

static int command_file_path(wchar_t *out, size_t cap)
{
    wchar_t dir[MAX_PATH];

    if (!dll_dir_w(dir, MAX_PATH)) return 0;
    if (wcslen(dir) + wcslen(SH_CMD_FILE_NAME) + 2 > cap) return 0;
    lstrcpyW(out, dir);
    lstrcatW(out, L"\\");
    lstrcatW(out, SH_CMD_FILE_NAME);
    return 1;
}

static void *get_battle(void)
{
    void *p = NULL;

    if (!g_exe_base) return NULL;
    memcpy(&p, (const unsigned char *)g_exe_base + SH_BATTLE_GLOBAL_RVA, sizeof(p));
    if (!p || IsBadReadPtr(p, 0x50)) return NULL;
    return p;
}

static void *get_app(void)
{
    void *p = NULL;

    if (!g_exe_base) return NULL;
    memcpy(&p, (const unsigned char *)g_exe_base + SH_APP_GLOBAL_RVA, sizeof(p));
    if (!p || IsBadReadPtr(p, 4)) return NULL;
    return p;
}

static void *get_script(void)
{
    void *p = NULL;

    if (!g_exe_base) return NULL;
    memcpy(&p, (const unsigned char *)g_exe_base + SH_SCRIPT_GLOBAL_RVA,
           sizeof(p));
    if (!p || IsBadReadPtr(p, 0x0C)) return NULL;
    return p;
}

static void *get_input_mgr(void)
{
    void *p;

    if (!g_exe_base) return NULL;
    p = (void *)((unsigned char *)g_exe_base + SH_INPUT_MGR_GLOBAL_RVA);
    if (IsBadReadPtr(p, 0x48)) return NULL;
    return p;
}

static unsigned battle_unit_count(void *battle)
{
    unsigned n;
    if (!battle || IsBadReadPtr(battle, 0x50)) return 0;
    n = read_u32(battle, 0x2C);
    return n > 512 ? 0 : n;
}

static void *battle_unit_at(void *battle, unsigned idx)
{
    unsigned n, array_addr;
    void *unit = NULL;

    if (!battle || IsBadReadPtr(battle, 0x50)) return NULL;
    n = read_u32(battle, 0x2C);
    if (n > 512 || idx >= n) return NULL;
    array_addr = read_u32(battle, 0x26);
    if (!array_addr) return NULL;
    if (IsBadReadPtr((const void *)(uintptr_t)array_addr, n * 4)) return NULL;
    memcpy(&unit, (const void *)(uintptr_t)(array_addr + idx * 4), sizeof(unit));
    if (!unit || IsBadReadPtr(unit, 0x134)) return NULL;
    return unit;
}

static int battle_active_index(void *battle)
{
    unsigned active, n, i;
    if (!battle || IsBadReadPtr(battle, 0x50)) return -1;
    active = read_u32(battle, 0x4A);
    n = battle_unit_count(battle);
    for (i = 0; i < n; ++i) {
        if ((unsigned)(uintptr_t)battle_unit_at(battle, i) == active)
            return (int)i;
    }
    return -1;
}

/* ---------- I-01 structured action/flow events ---------- */

static void context_json(char *out, size_t cap)
{
    void *app = get_app();
    void *battle = get_battle();
    int map_id = -1, round = -1, camp = -1, phase = -1;

    if (app) {
        map_id = read_i16(app, 0);
        round = read_i16(app, 2);
    }
    if (battle) {
        camp = (int)read_u8(battle, 0x18);
        phase = read_i16(battle, 2);
    }
    snprintf(out, cap,
             "\"map\":%d,\"round\":%d,\"battle\":\"0x%08lX\","
             "\"camp\":%d,\"phase\":%d",
             map_id, round, (unsigned long)(uintptr_t)battle, camp, phase);
}

static void unit_json(char *out, size_t cap, const void *unit)
{
    char name_utf8[192];
    char name_json[384];

    if (!out || cap == 0) return;
    if (!unit || IsBadReadPtr(unit, 0x44)) {
        snprintf(out, cap, "null");
        return;
    }
    unit_name_utf8(unit, name_utf8, sizeof(name_utf8));
    json_escape(name_utf8, name_json, sizeof(name_json));
    snprintf(out, cap,
             "{\"ptr\":\"0x%08lX\",\"type\":%d,\"team\":%u,\"level\":%d,"
             "\"x\":%d,\"y\":%d,\"hp\":%d,\"hp_max\":%d,"
             "\"mp\":%d,\"mp_max\":%d,\"name\":\"%s\"}",
             (unsigned long)(uintptr_t)unit,
             (int)read_u16(unit, 0x24), read_u8(unit, 0x3B),
             read_i16(unit, 0x3C), read_i16(unit, 0x0A), read_i16(unit, 0x0C),
             read_i16(unit, 0x40), read_i16(unit, 0x42),
             read_i16(unit, 0x44), read_i16(unit, 0x46), name_json);
}

static const char *command_label(int id)
{
    switch (id) {
    case 0: return "move";
    case 1: return "normal_attack";
    case 2: return "special_attack";
    case 3: return "defend";
    case 4: return "items";
    case 5: return "status";
    case 6: return "rest";
    case 8: return "noop";
    default: return "unknown";
    }
}

static void poll_game_state(void)
{
    static int seen = 0;
    static void *last_battle = NULL;
    static int last_map = -1, last_round = -1, last_camp = -1;
    static int last_scene = -1;
    void *app, *battle;
    int map_id = -1, round = -1, camp = -1, phase = -1, scene = -1;
    char detail[512];

    if (!g_log) return;
    app = get_app();
    battle = get_battle();
    if (app) {
        map_id = read_i16(app, 0);
        round = read_i16(app, 2);
    }
    if (battle) {
        camp = (int)read_u8(battle, 0x18);
        phase = read_i16(battle, 2);
    }
    if (g_exe_base) {
        scene = (int)read_u32((const unsigned char *)g_exe_base,
                              SH_SCENE_GLOBAL_RVA);
    }

    if (!seen) {
        seen = 1;
        last_battle = battle;
        last_map = map_id;
        last_round = round;
        last_camp = camp;
        last_scene = scene;
        if (battle) {
            snprintf(detail, sizeof(detail),
                     "\"battle\":\"0x%08lX\",\"map\":%d,\"round\":%d,"
                     "\"camp\":%d,\"phase\":%d,\"active_index\":%d,\"count\":%u",
                     (unsigned long)(uintptr_t)battle, map_id, round,
                     camp, phase, battle_active_index(battle),
                     battle_unit_count(battle));
            log_json_event("battle_start", detail);
        }
        return;
    }

    if (scene != last_scene) {
        snprintf(detail, sizeof(detail),
                 "\"scene\":%d,\"prev\":%d,\"map\":%d,\"round\":%d,"
                 "\"battle\":\"0x%08lX\",\"camp\":%d",
                 scene, last_scene, map_id, round,
                 (unsigned long)(uintptr_t)battle, camp);
        log_json_event("scene", detail);
        last_scene = scene;
    }

    if (battle != last_battle) {
        if (last_battle) {
            snprintf(detail, sizeof(detail),
                     "\"battle\":\"0x%08lX\",\"map\":%d,\"round\":%d,"
                     "\"camp\":%d",
                     (unsigned long)(uintptr_t)last_battle, last_map, last_round,
                     last_camp);
            log_json_event("battle_end", detail);
        }
        if (battle) {
            snprintf(detail, sizeof(detail),
                     "\"battle\":\"0x%08lX\",\"map\":%d,\"round\":%d,"
                     "\"camp\":%d,\"phase\":%d,\"active_index\":%d,\"count\":%u",
                     (unsigned long)(uintptr_t)battle, map_id, round,
                     camp, phase, battle_active_index(battle),
                     battle_unit_count(battle));
            log_json_event("battle_start", detail);
        }
        last_battle = battle;
        last_map = map_id;
        last_round = round;
        last_camp = camp;
        return;
    }

    if (battle && (map_id != last_map || round != last_round ||
                   camp != last_camp)) {
        snprintf(detail, sizeof(detail),
                 "\"battle\":\"0x%08lX\",\"map\":%d,\"round\":%d,"
                 "\"camp\":%d,\"phase\":%d,\"active_index\":%d",
                 (unsigned long)(uintptr_t)battle, map_id, round,
                 camp, phase, battle_active_index(battle));
        log_json_event("turn", detail);
    }
    last_map = map_id;
    last_round = round;
    last_camp = camp;
}

/* Called from the frame-entry stub.  Captures camp/scene transitions at frame
 * rate instead of only at the 100 ms command timer. */
__attribute__((used, noinline)) void frame_tick_log(void)
{
    poll_game_state();
}

static int bin_file_path(const wchar_t *name, wchar_t *out, size_t cap)
{
    if (!g_bin_dir[0] || !name || !out || cap == 0) return 0;
    if (wcslen(g_bin_dir) + wcslen(name) + 2 > cap) return 0;
    lstrcpyW(out, g_bin_dir);
    lstrcatW(out, L"\\");
    lstrcatW(out, name);
    return 1;
}

static const unsigned SH_LEVEL_REF_RVAS[4] = { 0x13EFu, 0x15C5u, 0x16EBu, 0x19FEu };
static const unsigned char SH_LEVEL_REF_BYTES[4] = { 0xF0, 0x30, 0x44, 0x00 };
static const unsigned char SH_LEVEL_BOUND_BYTES[5] = { 0x66, 0x83, 0x78, 0x0A, 0x4C };

static int patch_code_bytes(void *address, const void *data, size_t len)
{
    DWORD old_prot = 0, changed = 0;

    if (!address || !data || len == 0) return 0;
    if (!VirtualProtect(address, len, PAGE_EXECUTE_READWRITE, &old_prot))
        return 0;
    memcpy(address, data, len);
    FlushInstructionCache(GetCurrentProcess(), address, len);
    if (!VirtualProtect(address, len, old_prot, &changed)) return 0;
    return 1;
}

static int level_expand_signature_ok(void)
{
    unsigned char *base = (unsigned char *)g_exe_base;
    unsigned i;

    if (!g_exe_base) return 0;
    for (i = 0; i < 4; ++i) {
        if (memcmp(base + SH_LEVEL_REF_RVAS[i], SH_LEVEL_REF_BYTES, 4) != 0)
            return 0;
    }
    if (memcmp(base + 0x153Eu, SH_LEVEL_BOUND_BYTES, 5) != 0) return 0;
    return 1;
}

static int apply_level_expansion(void)
{
    unsigned char *base = (unsigned char *)g_exe_base;
    char **orig_table;
    char *new_table = (char *)g_level_table;
    unsigned i;
    unsigned char bound;

    if (!g_exe_base || g_level_limit <= (int)SH_LEVEL_SLOTS_ORIG) return 0;
    if (!level_expand_signature_ok()) return 0;
    orig_table = (char **)(base + SH_LEVEL_TABLE_RVA);
    for (i = 0; i < SH_LEVEL_SLOTS_ORIG; ++i) g_level_table[i] = orig_table[i];
    for (; i < SH_LEVEL_LIMIT_MAX; ++i) g_level_table[i] = g_empty_level_name;
    for (i = 0; i < 4; ++i) {
        if (!patch_code_bytes(base + SH_LEVEL_REF_RVAS[i], &new_table, 4))
            return 0;
    }
    bound = (unsigned char)g_level_limit;
    if (!patch_code_bytes(base + 0x1542u, &bound, 1)) return 0;
    return 1;
}

/* I-03 level-table overrides.  bin\logic-levels.txt has "slot name" lines;
 * the name replaces the char* entry in the level table at VA 0x4430F0.
 * With logic_level_max > 76 the table is copied to a 127-entry table and the
 * four table references plus FUN_00401500's <limit check are patched.
 * Applied once at init, before the game loads any level. */
static void apply_level_overrides(void)
{
    wchar_t path[MAX_PATH];
    FILE *f;
    char line[256];
    unsigned char seen[SH_LEVEL_LIMIT_MAX];
    char expand_detail[128];
    int first = 1;
    int i;

    g_level_override_count = 0;
    g_level_expanded = 0;
    memset(seen, 0, sizeof(seen));
    if (!g_levels_enabled || !g_exe_base) {
        g_level_limit = SH_LEVEL_SLOTS_ORIG;
        return;
    }
    if (!bin_file_path(SH_LEVELS_FILE_NAME, path, MAX_PATH)) {
        g_level_limit = SH_LEVEL_SLOTS_ORIG;
        return;
    }
    f = _wfopen(path, L"rb");
    if (!f) {
        g_level_limit = SH_LEVEL_SLOTS_ORIG;
        return;
    }
    while (fgets(line, sizeof(line), f)) {
        char *p = line;
        char *name;
        char *end;
        long slot;
        size_t len;

        if (first) {
            if ((unsigned char)p[0] == 0xEF &&
                (unsigned char)p[1] == 0xBB &&
                (unsigned char)p[2] == 0xBF) p += 3;
            first = 0;
        }
        while (*p == ' ' || *p == '\t') ++p;
        if (*p == 0 || *p == '#' || *p == ';' ||
            *p == '\r' || *p == '\n') continue;
        slot = strtol(p, &end, 10);
        if (end == p) continue;
        p = end;
        while (*p == ' ' || *p == '\t') ++p;
        if (*p == 0 || *p == '\r' || *p == '\n') continue;
        name = p;
        while (*p && *p != ' ' && *p != '\t' &&
               *p != '\r' && *p != '\n') ++p;
        len = (size_t)(p - name);
        if (len == 0 || slot < 0 || slot >= (long)SH_LEVEL_LIMIT_MAX) continue;
        if (len >= SH_LEVEL_NAME_MAX) len = SH_LEVEL_NAME_MAX - 1;
        memcpy(g_level_override_names[slot], name, len);
        g_level_override_names[slot][len] = 0;
        seen[slot] = 1;
    }
    fclose(f);

    if (g_level_limit > (int)SH_LEVEL_SLOTS_ORIG) {
        if (apply_level_expansion()) {
            g_level_expanded = 1;
            snprintf(expand_detail, sizeof(expand_detail),
                     "\"limit\":%d,\"expanded\":1", g_level_limit);
            log_json_event("level_table_expand", expand_detail);
        } else {
            g_level_limit = SH_LEVEL_SLOTS_ORIG;
            log_json_event("level_table_expand",
                           "\"limit\":76,\"expanded\":0,\"reason\":\"signature\"");
        }
    }

    for (i = 0; i < SH_LEVEL_LIMIT_MAX; ++i) {
        char name_json[256];
        char detail[512];

        if (!seen[i] || i >= g_level_limit) continue;
        if (g_level_expanded) {
            g_level_table[i] = g_level_override_names[i];
        } else {
            unsigned char *cell;
            DWORD old_prot = 0, changed = 0;
            cell = (unsigned char *)g_exe_base + SH_LEVEL_TABLE_RVA + (unsigned)i * 4u;
            if (!VirtualProtect(cell, sizeof(char *), PAGE_READWRITE, &old_prot))
                continue;
            *(char **)cell = g_level_override_names[i];
            VirtualProtect(cell, sizeof(char *), old_prot, &changed);
        }
        g_level_override_count++;
        json_escape(g_level_override_names[i], name_json, sizeof(name_json));
        snprintf(detail, sizeof(detail),
                 "\"slot\":%d,\"name\":\"%s\"", i, name_json);
        log_json_event("level_table_override", detail);
    }
}

static void flow_level_name(unsigned slot, char *out, size_t cap)
{
    unsigned long ptr;

    if (!out || cap == 0) return;
    out[0] = 0;
    if (!g_exe_base || slot >= (unsigned)g_level_limit) return;
    if (g_level_expanded)
        ptr = (unsigned long)(uintptr_t)g_level_table[slot];
    else
        ptr = read_u32(g_exe_base, SH_LEVEL_TABLE_RVA + slot * 4u);
    if (!ptr) return;
    if (IsBadStringPtrA((LPCSTR)(uintptr_t)ptr, 256)) return;
    lstrcpynA(out, (LPCSTR)(uintptr_t)ptr, (int)cap);
}

/* Session-scoped flow variables.  The branch map can assign one on an applied
 * branch, and the flowset command can set one for tests.  Names are stored
 * case-insensitively; values are compared case-insensitively. */
static const char *flow_var_get(const char *name)
{
    unsigned i;

    if (!name || !name[0]) return NULL;
    for (i = 0; i < SH_FLOW_VAR_COUNT; ++i) {
        if (g_flow_var_names[i][0] &&
            _stricmp(g_flow_var_names[i], name) == 0)
            return g_flow_var_values[i];
    }
    return NULL;
}

static void flow_var_set(const char *name, const char *value)
{
    unsigned i;
    int empty = -1;

    if (!name || !name[0] || !value) return;
    for (i = 0; i < SH_FLOW_VAR_COUNT; ++i) {
        if (g_flow_var_names[i][0] &&
            _stricmp(g_flow_var_names[i], name) == 0) {
            lstrcpynA(g_flow_var_values[i], value, SH_FLOW_VAR_VALUE);
            return;
        }
        if (!g_flow_var_names[i][0] && empty < 0) empty = (int)i;
    }
    if (empty < 0) return;
    lstrcpynA(g_flow_var_names[empty], name, SH_FLOW_VAR_NAME);
    lstrcpynA(g_flow_var_values[empty], value, SH_FLOW_VAR_VALUE);
}

/* Parse a "key=value" token; the value ends at whitespace or end-of-line. */
static int parse_flow_kv(const char *p, char *key, size_t keycap,
                         char *value, size_t valuecap)
{
    const char *eq;
    size_t klen, vlen, i;

    if (!p || !key || !value) return 0;
    while (*p == ' ' || *p == '\t') ++p;
    eq = strchr(p, '=');
    if (!eq) return 0;
    klen = (size_t)(eq - p);
    vlen = 0;
    while (p[klen + 1 + vlen] && p[klen + 1 + vlen] != ' ' &&
           p[klen + 1 + vlen] != '\t' && p[klen + 1 + vlen] != '\r' &&
           p[klen + 1 + vlen] != '\n' && p[klen + 1 + vlen] != '#' &&
           p[klen + 1 + vlen] != ';') vlen++;
    if (klen == 0 || vlen == 0 || klen >= keycap || vlen >= valuecap) return 0;
    for (i = 0; i < klen; ++i) {
        if (p[i] == ' ' || p[i] == '\t' || p[i] == '\r' || p[i] == '\n')
            return 0;
    }
    memcpy(key, p, klen);
    key[klen] = 0;
    memcpy(value, p + klen + 1, vlen);
    value[vlen] = 0;
    return 1;
}

/* Read bin\logic-flow.txt.  Each non-comment line is "from to [condition]"
 * (decimal level slots, optional "->").  A condition is "key=value":
 *   trigger = f11 / victory / other  (built-in entry trigger)
 *   any other key reads a session variable (see flow_var_get).
 * Multiple lines may share a source; the first matching line wins.  The file
 * is re-read at each transition so a test can change the table without
 * restarting the game. */
static int flow_lookup(unsigned source, const char *trigger_name,
                       unsigned *target)
{
    wchar_t path[MAX_PATH];
    FILE *f;
    char line[256];
    int first = 1;
    int found = 0;

    if (!g_bin_dir[0] || !target) return 0;
    if (wcslen(g_bin_dir) + wcslen(SH_FLOW_FILE_NAME) + 2 >
        (size_t)MAX_PATH)
        return 0;
    lstrcpyW(path, g_bin_dir);
    lstrcatW(path, L"\\");
    lstrcatW(path, SH_FLOW_FILE_NAME);
    f = _wfopen(path, L"rb");
    if (!f) return 0;
    while (fgets(line, sizeof(line), f)) {
        char *p = line;
        char *end;
        long from, to;
        char key[SH_FLOW_VAR_NAME];
        char value[SH_FLOW_VAR_VALUE];
        int condition_ok = 1;

        if (first) {
            if ((unsigned char)p[0] == 0xEF &&
                (unsigned char)p[1] == 0xBB &&
                (unsigned char)p[2] == 0xBF) p += 3;
            first = 0;
        }
        while (*p == ' ' || *p == '\t') ++p;
        if (*p == 0 || *p == '#' || *p == ';' ||
            *p == '\r' || *p == '\n') continue;
        from = strtol(p, &end, 10);
        if (end == p) continue;
        p = end;
        while (*p == ' ' || *p == '\t') ++p;
        if (p[0] == '-' && p[1] == '>') {
            p += 2;
            while (*p == ' ' || *p == '\t') ++p;
        }
        to = strtol(p, &end, 10);
        if (end == p) continue;
        p = end;
        if (from < 0 || (unsigned long)from >= (unsigned long)g_level_limit ||
            to < 0 || (unsigned long)to > (unsigned long)g_level_limit) continue;
        if ((unsigned long)from != (unsigned long)source) continue;
        while (*p == ' ' || *p == '\t') ++p;
        if (*p && *p != '\r' && *p != '\n' && *p != '#' && *p != ';') {
            if (p[0] == '*' && (p[1] == 0 || p[1] == ' ' || p[1] == '\t' ||
                                p[1] == '\r' || p[1] == '\n')) {
                condition_ok = 1;
            } else if (parse_flow_kv(p, key, sizeof(key), value, sizeof(value))) {
                if (_stricmp(key, "trigger") == 0) {
                    condition_ok = trigger_name && _stricmp(trigger_name, value) == 0;
                } else {
                    const char *v = flow_var_get(key);
                    condition_ok = (v != NULL && _stricmp(v, value) == 0);
                }
            } else {
                continue;
            }
        }
        if (!condition_ok) continue;
        *target = (unsigned)to;
        found = 1;
        break;
    }
    fclose(f);
    return found;
}

/* Called from the FUN_00401500 entry stub before the function reads
 * DAT_00448198+0x0A (PAB B = next level slot).  When logic_flow=1 and the
 * current level has a mapping, replace B in-place; otherwise leave the
 * original chain untouched. */
__attribute__((used, noinline)) void flow_next_log(void *app, unsigned long return_address)
{
    void *pab = NULL;
    unsigned long ptr;
    unsigned long ret_rva = 0;
    unsigned source, original_next, next, applied = 0;
    int trigger = 0;  /* 0=other, 1=F11, 2=victory */
    const char *trigger_name = "other";
    char detail[1536];
    char src_name[96], orig_name[96], next_name[96];
    char src_json[192], orig_json[192], next_json[192];

    if (!g_flow_enabled || !app || !g_exe_base) return;
    ptr = read_u32(g_exe_base, SH_SCRIPT_GLOBAL_RVA);
    pab = (void *)(uintptr_t)ptr;
    if (!pab || IsBadReadPtr(pab, 0x10)) return;

    if (return_address && g_exe_base) {
        ret_rva = return_address - (unsigned long)(uintptr_t)g_exe_base;
        if (ret_rva == 0x1C74ul) {
            trigger = 1;
            trigger_name = "f11";
        } else if (ret_rva == 0x1CD3ul) {
            trigger = 2;
            trigger_name = "victory";
        }
    }

    source = read_u16(app, 0);
    original_next = read_u16(pab, 10);
    next = original_next;
    if (!(trigger == 1 && !g_flow_f11) &&
        source < (unsigned)g_level_limit && flow_lookup(source, trigger_name, &next) &&
        next <= (unsigned)g_level_limit) {
        write_u16(pab, 10, next);
        applied = 1;
    }

    flow_level_name(source, src_name, sizeof(src_name));
    flow_level_name(original_next, orig_name, sizeof(orig_name));
    flow_level_name(next, next_name, sizeof(next_name));
    json_escape(src_name, src_json, sizeof(src_json));
    json_escape(orig_name, orig_json, sizeof(orig_json));
    json_escape(next_name, next_json, sizeof(next_json));
    snprintf(detail, sizeof(detail),
             "\"source\":%u,\"source_name\":\"%s\",\"original_next\":%u,"
             "\"original_next_name\":\"%s\",\"next\":%u,\"next_name\":\"%s\","
             "\"applied\":%u,\"trigger\":\"%s\",\"call_site\":\"0x%08lX\"",
             source, src_json, original_next, orig_json,
             next, next_json, applied, trigger_name, return_address);
    log_json_event("flow_next", detail);
}

/* Read bin\logic-flow-branch.txt.  Each non-comment line is
 * "source original_target next_target [key=value]" (decimal slots, optional
 * "->").  The current level calls FUN_00401660(app, original_target) for a
 * branch destination; a matching line replaces the argument before the
 * function, and an optional assignment updates a session flow variable. */
static int branch_lookup(unsigned source, unsigned original_target,
                         unsigned *target, char *assign_key,
                         size_t assign_key_cap, char *assign_value,
                         size_t assign_value_cap)
{
    wchar_t path[MAX_PATH];
    FILE *f;
    char line[256];
    int first = 1;
    int found = 0;

    if (assign_key && assign_key_cap) assign_key[0] = 0;
    if (assign_value && assign_value_cap) assign_value[0] = 0;
    if (!g_bin_dir[0] || !target) return 0;
    if (!bin_file_path(SH_BRANCH_FILE_NAME, path, MAX_PATH)) return 0;
    f = _wfopen(path, L"rb");
    if (!f) return 0;
    while (fgets(line, sizeof(line), f)) {
        char *p = line;
        char *end;
        long from, original, to;

        if (first) {
            if ((unsigned char)p[0] == 0xEF &&
                (unsigned char)p[1] == 0xBB &&
                (unsigned char)p[2] == 0xBF) p += 3;
            first = 0;
        }
        while (*p == ' ' || *p == '\t') ++p;
        if (*p == 0 || *p == '#' || *p == ';' ||
            *p == '\r' || *p == '\n') continue;
        from = strtol(p, &end, 10);
        if (end == p) continue;
        p = end;
        while (*p == ' ' || *p == '\t') ++p;
        if (p[0] == '-' && p[1] == '>') {
            p += 2;
            while (*p == ' ' || *p == '\t') ++p;
        }
        original = strtol(p, &end, 10);
        if (end == p) continue;
        p = end;
        while (*p == ' ' || *p == '\t') ++p;
        if (p[0] == '-' && p[1] == '>') {
            p += 2;
            while (*p == ' ' || *p == '\t') ++p;
        }
        to = strtol(p, &end, 10);
        if (end == p) continue;
        p = end;
        if (from < 0 || (unsigned long)from >= (unsigned long)g_level_limit ||
            original < 0 || (unsigned long)original >= (unsigned long)g_level_limit ||
            to < 0 || (unsigned long)to >= (unsigned long)g_level_limit) continue;
        if ((unsigned long)from == (unsigned long)source &&
            (unsigned long)original == (unsigned long)original_target) {
            while (*p == ' ' || *p == '\t') ++p;
            if (*p && *p != '\r' && *p != '\n' && *p != '#' && *p != ';') {
                char key[SH_FLOW_VAR_NAME];
                char value[SH_FLOW_VAR_VALUE];
                if (parse_flow_kv(p, key, sizeof(key), value, sizeof(value))) {
                    if (assign_key && assign_key_cap)
                        lstrcpynA(assign_key, key, (int)assign_key_cap);
                    if (assign_value && assign_value_cap)
                        lstrcpynA(assign_value, value, (int)assign_value_cap);
                }
            }
            *target = (unsigned)to;
            found = 1;
            break;
        }
    }
    fclose(f);
    return found;
}

/* Called from the FUN_00401660 entry stub.  ECX carries the App pointer and
 * the branch target is the stack argument at [esp+4]. */
int flow_branch_target(void *app, int original_target)
{
    unsigned source = 0, original, next;
    unsigned applied = 0;
    int assign_ok = 0;
    char assign_key[SH_FLOW_VAR_NAME] = {0};
    char assign_value[SH_FLOW_VAR_VALUE] = {0};
    char assign[SH_FLOW_VAR_NAME + SH_FLOW_VAR_VALUE + 2];
    char assign_json[256];
    char src_name[96], orig_name[96], next_name[96];
    char src_json[192], orig_json[192], next_json[192];
    char detail[1536];

    if (!g_flow_enabled || !app || !g_exe_base) return original_target;
    if (IsBadReadPtr(app, 4)) return original_target;
    source = read_u16(app, 0);
    original = (unsigned)original_target;
    next = original;
    if (original_target >= 0 &&
        branch_lookup(source, original, &next, assign_key, sizeof(assign_key),
                      assign_value, sizeof(assign_value))) {
        applied = 1;
        if (assign_key[0]) {
            const char *stored;
            flow_var_set(assign_key, assign_value);
            stored = flow_var_get(assign_key);
            if (stored && _stricmp(stored, assign_value) == 0) assign_ok = 1;
        }
    } else {
        next = original;
    }

    flow_level_name(source, src_name, sizeof(src_name));
    flow_level_name(original, orig_name, sizeof(orig_name));
    flow_level_name(next, next_name, sizeof(next_name));
    json_escape(src_name, src_json, sizeof(src_json));
    json_escape(orig_name, orig_json, sizeof(orig_json));
    json_escape(next_name, next_json, sizeof(next_json));
    assign[0] = 0;
    if (applied && assign_key[0])
        snprintf(assign, sizeof(assign), "%s=%s", assign_key, assign_value);
    json_escape(assign, assign_json, sizeof(assign_json));
    snprintf(detail, sizeof(detail),
             "\"source\":%u,\"source_name\":\"%s\","
             "\"original_target\":%u,\"original_target_name\":\"%s\","
             "\"next\":%u,\"next_name\":\"%s\",\"applied\":%u,\"assign\":\"%s\","
             "\"assign_ok\":%d",
             source, src_json, original, orig_json,
             next, next_json, applied, assign_json, assign_ok);
    log_json_event("flow_branch", detail);
    return applied ? (int)next : original_target;
}

/* Called from the FUN_00423970 stub.  The music.ini-derived table has entries
 * 1..141; FUN_00423970 itself performs no upper-bound check. */
int bgm_clamp_log(int index)
{
    if (index > SH_BGM_LAST_INDEX) {
        char detail[128];
        snprintf(detail, sizeof(detail),
                 "\"requested\":%d,\"applied\":%d", index, SH_BGM_LAST_INDEX);
        log_json_event("bgm_clamp", detail);
        return SH_BGM_LAST_INDEX;
    }
    return index;
}

/* ===================== I-04 skill record override ===================== */

static int skill_parse_long(const char *text, long *out)
{
    char *end = NULL;
    long value;

    if (!text || !out) return 0;
    value = strtol(text, &end, 0);
    if (end == text || !end || *end) return 0;
    *out = value;
    return 1;
}

static SH_SKILL_OVERRIDE *skill_find_def(unsigned cls, unsigned index,
                                         int create)
{
    unsigned i;

    for (i = 0; i < g_skill_def_count; ++i) {
        if (g_skill_defs[i].defined &&
            g_skill_defs[i].cls == cls &&
            g_skill_defs[i].skill == index) {
            return &g_skill_defs[i];
        }
    }
    if (!create || g_skill_def_count >= SH_SKILL_MAX) return NULL;
    memset(&g_skill_defs[g_skill_def_count], 0,
           sizeof(g_skill_defs[g_skill_def_count]));
    g_skill_defs[g_skill_def_count].defined = 1;
    g_skill_defs[g_skill_def_count].cls = (unsigned char)cls;
    g_skill_defs[g_skill_def_count].skill = (unsigned char)index;
    ++g_skill_def_count;
    return &g_skill_defs[g_skill_def_count - 1];
}

static int skill_apply_base_field(SH_SKILL_OVERRIDE *d, const char *key,
                                  long value)
{
    if (!_stricmp(key, "action")) {
        if (value < 0 || value > 31) return 0;
        d->action = (unsigned)value;
        d->base_mask |= SH_SKF_ACTION;
        return 1;
    }
    if (!_stricmp(key, "effect") || !_stricmp(key, "fx")) {
        if (value < 0 || value > 255) return 0;
        d->effect = (unsigned)value;
        d->base_mask |= SH_SKF_EFFECT;
        return 1;
    }
    if (!_stricmp(key, "fx2") || !_stricmp(key, "effect2")) {
        if (value < 0 || value > 255) return 0;
        d->effect2 = (unsigned)value;
        d->base_mask |= SH_SKF_EFFECT2;
        return 1;
    }
    if (!_stricmp(key, "fx3") || !_stricmp(key, "effect3")) {
        if (value < 0 || value > 255) return 0;
        d->effect3 = (unsigned)value;
        d->base_mask |= SH_SKF_EFFECT3;
        return 1;
    }
    if (!_stricmp(key, "width")) {
        if (value < 0 || value > 127) return 0;
        d->width = (unsigned)value;
        d->base_mask |= SH_SKF_WIDTH;
        return 1;
    }
    if (!_stricmp(key, "category") || !_stricmp(key, "cat")) {
        if (value < 0 || value > 11) return 0;
        d->category = (unsigned)value;
        d->base_mask |= SH_SKF_CATEGORY;
        return 1;
    }
    if (!_stricmp(key, "mp")) {
        if (value < 0 || value > 65535) return 0;
        d->mp = (unsigned)value;
        d->base_mask |= SH_SKF_MP;
        return 1;
    }
    if (!_stricmp(key, "power")) {
        if (value < -1000 || value > 1000) return 0;
        d->power = (short)value;
        d->base_mask |= SH_SKF_POWER;
        return 1;
    }
    if (!_stricmp(key, "hit")) {
        if (value < -100 || value > 100) return 0;
        d->hit = (short)value;
        d->base_mask |= SH_SKF_HIT;
        return 1;
    }
    if (!_stricmp(key, "crit")) {
        if (value < 0 || value > 100) return 0;
        d->crit = (unsigned)value;
        d->base_mask |= SH_SKF_CRIT;
        return 1;
    }
    if (!_stricmp(key, "range") || !_stricmp(key, "reach")) {
        if (value < 0 || value > 127) return 0;
        d->range = (unsigned)value;
        d->base_mask |= SH_SKF_RANGE;
        return 1;
    }
    return 0;
}

static int skill_apply_seg_field(SH_SKILL_SEG_OVERRIDE *s, const char *key,
                                 long value)
{
    if (!_stricmp(key, "frame")) {
        if (value < 0 || value > 1023) return 0;
        s->frame = (short)value;
        s->mask |= SH_SKS_FRAME;
        return 1;
    }
    if (!_stricmp(key, "mult") || !_stricmp(key, "multiplier")) {
        if (value < 0 || value > 1000) return 0;
        s->mult = (short)value;
        s->mask |= SH_SKS_MULT;
        return 1;
    }
    if (!_stricmp(key, "dir") || !_stricmp(key, "direction")) {
        if (value < 0 || value > 3) return 0;
        s->dir = (short)value;
        s->mask |= SH_SKS_DIR;
        return 1;
    }
    if (!_stricmp(key, "fx") || !_stricmp(key, "effect")) {
        if (value < 0 || value > 255) return 0;
        s->fx = (unsigned short)value;
        s->has_fx = 1;
        return 1;
    }
    return 0;
}

/* Read bin\logic-skills.txt:
 *   skill <class> <index> [action=N] [effect=N] [width=N] [category=N]
 *                         [fx2=N] [fx3=N] [mp=N] [power=N] [hit=N]
 *                         [crit=N] [range=N]
 *   seg   <class> <index> <0..4> [frame=N] [mult=N] [dir=N] [fx=N]
 * The file is parsed once at hook init.  Clones are built lazily because the
 * game's HUMAN.HUM tables are not loaded yet at init. */
static void load_skill_defs(void)
{
    wchar_t path[MAX_PATH];
    FILE *f;
    char line[512];
    int first = 1, opened = 0;
    unsigned errors = 0;

    g_skill_defs_loaded = 1;
    g_skill_def_count = 0;
    memset(g_skill_defs, 0, sizeof(g_skill_defs));
    if (!g_skills_enabled || !g_bin_dir[0]) return;
    if (wcslen(g_bin_dir) + wcslen(SH_SKILL_FILE_NAME) + 2 >
        (size_t)MAX_PATH)
        return;
    lstrcpyW(path, g_bin_dir);
    lstrcatW(path, L"\\");
    lstrcatW(path, SH_SKILL_FILE_NAME);
    f = _wfopen(path, L"rb");
    if (f) opened = 1;
    if (f) {
        while (fgets(line, sizeof(line), f)) {
            char *p = line;
            char *cmd, *tok;
            char key[SH_FLOW_VAR_NAME];
            char value[SH_FLOW_VAR_VALUE];
            long cls, index, seg = -1, num;
            SH_SKILL_OVERRIDE *d;

            if (first) {
                if ((unsigned char)p[0] == 0xEF &&
                    (unsigned char)p[1] == 0xBB &&
                    (unsigned char)p[2] == 0xBF) p += 3;
                first = 0;
            }
            while (*p == ' ' || *p == '\t') ++p;
            if (*p == 0 || *p == '\r' || *p == '\n' ||
                *p == '#' || *p == ';') continue;
            cmd = strtok(p, " \t\r\n");
            if (!cmd) continue;
            if (_stricmp(cmd, "skill") == 0) {
                tok = strtok(NULL, " \t\r\n");
                if (!tok || !skill_parse_long(tok, &cls) ||
                    cls < 0 || cls > 71) { errors++; continue; }
                tok = strtok(NULL, " \t\r\n");
                if (!tok || !skill_parse_long(tok, &index) ||
                    index < 0 || index > 255) { errors++; continue; }
                d = skill_find_def((unsigned)cls, (unsigned)index, 1);
                if (!d) { errors++; continue; }
                while ((tok = strtok(NULL, " \t\r\n")) != NULL) {
                    if (tok[0] == '#' || tok[0] == ';') break;
                    if (!parse_flow_kv(tok, key, sizeof(key), value,
                                       sizeof(value)) ||
                        !skill_parse_long(value, &num)) {
                        errors++;
                        continue;
                    }
                    if (!skill_apply_base_field(d, key, num)) errors++;
                }
            } else if (_stricmp(cmd, "seg") == 0) {
                tok = strtok(NULL, " \t\r\n");
                if (!tok || !skill_parse_long(tok, &cls) ||
                    cls < 0 || cls > 71) { errors++; continue; }
                tok = strtok(NULL, " \t\r\n");
                if (!tok || !skill_parse_long(tok, &index) ||
                    index < 0 || index > 255) { errors++; continue; }
                tok = strtok(NULL, " \t\r\n");
                if (!tok || !skill_parse_long(tok, &seg) ||
                    seg < 0 || seg >= (long)SH_SKILL_SEG_COUNT) {
                    errors++;
                    continue;
                }
                d = skill_find_def((unsigned)cls, (unsigned)index, 1);
                if (!d) { errors++; continue; }
                while ((tok = strtok(NULL, " \t\r\n")) != NULL) {
                    if (tok[0] == '#' || tok[0] == ';') break;
                    if (!parse_flow_kv(tok, key, sizeof(key), value,
                                       sizeof(value)) ||
                        !skill_parse_long(value, &num)) {
                        errors++;
                        continue;
                    }
                    if (!skill_apply_seg_field(&d->seg[seg], key, num))
                        errors++;
                }
            } else if (_stricmp(cmd, "shape") == 0) {
                long dx, dy;
                unsigned si;

                tok = strtok(NULL, " \t\r\n");
                if (!tok || !skill_parse_long(tok, &cls) ||
                    cls < 0 || cls > 71) { errors++; continue; }
                tok = strtok(NULL, " \t\r\n");
                if (!tok || !skill_parse_long(tok, &index) ||
                    index < 0 || index > 255) { errors++; continue; }
                tok = strtok(NULL, " \t\r\n");
                if (!tok || !skill_parse_long(tok, &dx) ||
                    dx < -127 || dx > 127) { errors++; continue; }
                tok = strtok(NULL, " \t\r\n");
                if (!tok || !skill_parse_long(tok, &dy) ||
                    dy < -127 || dy > 127) { errors++; continue; }
                d = skill_find_def((unsigned)cls, (unsigned)index, 1);
                if (!d) { errors++; continue; }
                for (si = 0; si < d->shape_count; ++si) {
                    if (d->shape_dx[si] == (short)dx &&
                        d->shape_dy[si] == (short)dy) break;
                }
                if (si < d->shape_count) continue; /* duplicate cell */
                if (d->shape_count >= SH_SKILL_SHAPE_MAX) {
                    errors++;
                    continue;
                }
                d->shape_dx[d->shape_count] = (short)dx;
                d->shape_dy[d->shape_count] = (short)dy;
                ++d->shape_count;
            } else {
                errors++;
            }
        }
        fclose(f);
    }
    {
        char detail[160];
        unsigned shape_defs = 0, si;
        for (si = 0; si < g_skill_def_count; ++si) {
            if (g_skill_defs[si].shape_count) ++shape_defs;
        }
        snprintf(detail, sizeof(detail),
                 "\"opened\":%d,\"defs\":%u,\"errors\":%u,\"shapes\":%u",
                 opened, g_skill_def_count, errors, shape_defs);
        log_json_event("skill_file", detail);
    }
}

/* ==========================================================================
 * Extension effect packs (plan A).
 *
 * The editor writes raw indexed frames and a small text manifest under
 * bin\effects-ext\.  At startup this hook:
 *   1. reads the untouched original Data\EFFECT.LIB;
 *   2. appends frames from the pack and writes a merged effect library to
 *      bin\effect-ext.runtime.lib;
 *   3. redirects only the game's effect loader to that merged file.
 * Original MAN.LIB / EFFECT.LIB files are never written.  The manifest is:
 *
 *   version 1
 *   effect <id> hit=<n> [name=<token>] [sound=<relative.wav>]
 *   frame <id> <index> <width> <height> <anchorX> <anchorY> <relative.idx>
 *
 * New effects must be contiguous, starting at original table-B count + 1.
 * Frame files contain width*height 8bpp palette indices (0 = transparent).
 * ========================================================================== */

#define SH_EXT_EFFECT_DIR       L"effects-ext"
#define SH_EXT_EFFECT_PACK      L"pack.txt"
#define SH_EXT_EFFECT_RUNTIME   L"effect-ext.runtime.lib"
#define SH_EXT_EFFECT_TEMP      L"effect-ext.runtime.tmp"
#define SH_EXT_MAX_EFFECTS      64u
#define SH_EXT_MAX_FRAMES_PER_EFFECT 512u
#define SH_EXT_MAX_FRAMES_TOTAL 4096u
#define SH_EXT_MAX_DIM          512u
#define SH_EXT_MAX_REL_PATH     240u
#define SH_EXT_MAX_LOADER_PATH  520u
#define SH_EXT_MAX_FILE_BYTES   (128u * 1024u * 1024u)
#define SH_EXT_MAX_PAYLOAD      (64u * 1024u * 1024u)

#define SH_EXT_EFFECT_PATH_PUSH_RVA 0x0001272Du /* PUSH "data\effect.lib" */
#define SH_EXT_SOUND_CALL_RVA       0x000038F3u /* CALL FUN_00423870 in FUN_00403880 */
#define SH_EXT_SOUND_NAMED_RVA      0x00023870u
#define SH_EXT_SOUND_PLAY_RVA       0x000237E0u
#define SH_EXT_SOUND_ENABLED_RVA    0x00047CA9u
#define SH_EXT_SOUND_MANAGER_RVA    0x00048C4Cu

typedef struct {
    unsigned short width;
    unsigned short height;
    short anchor_x;
    short anchor_y;
    char file[SH_EXT_MAX_REL_PATH];
} SH_EXT_FRAME;

typedef struct {
    unsigned id;
    int hit;
    char name[96];
    char sound_rel[SH_EXT_MAX_REL_PATH];
    char sound_full[SH_EXT_MAX_LOADER_PATH];
    unsigned frame_count;
    unsigned frame_cap;
    SH_EXT_FRAME *frames;
} SH_EXT_EFFECT;

typedef struct {
    unsigned char *data;
    size_t size;
    unsigned count;
    unsigned nb;
    unsigned na;
    unsigned tbl_a;
    unsigned tbl_b;
    unsigned entry_off;
} SH_EXT_SOURCE;

static SH_EXT_EFFECT g_ext_effects[SH_EXT_MAX_EFFECTS];
static unsigned g_ext_effect_count;
static unsigned g_ext_effect_frame_count;
static unsigned g_ext_effect_base_nb;
static int g_ext_effect_active;
static int g_ext_effect_loaded;
static char g_ext_effect_loader_path[SH_EXT_MAX_LOADER_PATH];

typedef short (__cdecl *PFN_EFFECT_SOUND_NAMED)(char *name, int flag);
typedef short (__attribute__((thiscall)) *PFN_EFFECT_SOUND_PLAY)(void *manager,
                                                                 const char *path,
                                                                 int flag);

static void effect_ext_release(void)
{
    unsigned i;
    for (i = 0; i < g_ext_effect_count; ++i) {
        if (g_ext_effects[i].frames) {
            free(g_ext_effects[i].frames);
            g_ext_effects[i].frames = NULL;
        }
    }
    memset(g_ext_effects, 0, sizeof(g_ext_effects));
    g_ext_effect_count = 0;
    g_ext_effect_frame_count = 0;
    g_ext_effect_active = 0;
}

static int effect_ext_copy_text(char *dst, size_t cap, const char *src)
{
    size_t n;
    if (!dst || !src || cap == 0) return 0;
    n = strlen(src);
    if (n >= cap) return 0;
    memcpy(dst, src, n + 1);
    return 1;
}

static int effect_ext_safe_relative(const char *path)
{
    size_t n;
    if (!path || !*path) return 0;
    if (path[0] == '/' || path[0] == '\\' || strchr(path, ':')) return 0;
    if (strstr(path, "..")) return 0;
    n = strlen(path);
    return n > 0 && n < SH_EXT_MAX_REL_PATH;
}

static int effect_ext_join_w(const wchar_t *suffix, wchar_t *out, size_t cap)
{
    size_t a = wcslen(g_bin_dir), b = wcslen(suffix);
    if (!g_bin_dir[0] || a + 1 + b + 1 > cap) return 0;
    lstrcpyW(out, g_bin_dir);
    lstrcatW(out, L"\\");
    lstrcatW(out, suffix);
    return 1;
}

static int effect_ext_pack_file_path(const char *rel, wchar_t *out, size_t cap)
{
    wchar_t rel_w[SH_EXT_MAX_REL_PATH + 2];
    int n;
    size_t a;

    if (!effect_ext_safe_relative(rel)) return 0;
    n = MultiByteToWideChar(CP_UTF8, 0, rel, -1, rel_w,
                            (int)(sizeof(rel_w) / sizeof(rel_w[0])));
    if (n <= 0) return 0;
    a = wcslen(g_bin_dir);
    if (a + 13 + 1 + wcslen(rel_w) + 1 > cap) return 0;
    lstrcpyW(out, g_bin_dir);
    lstrcatW(out, L"\\" SH_EXT_EFFECT_DIR L"\\");
    lstrcatW(out, rel_w);
    return 1;
}

static int effect_ext_wide_to_ansi(const wchar_t *src, char *out, size_t cap)
{
    int n;
    if (!src || !out || cap == 0) return 0;
    n = WideCharToMultiByte(CP_ACP, 0, src, -1, out, (int)cap, NULL, NULL);
    if (n <= 0) return 0;
    out[cap - 1] = 0;
    return 1;
}

static int effect_ext_read_file(const wchar_t *path, unsigned char **out,
                                size_t *out_len)
{
    FILE *f;
    long n;
    unsigned char *buf;

    if (!out || !out_len) return 0;
    *out = NULL;
    *out_len = 0;
    f = _wfopen(path, L"rb");
    if (!f) return 0;
    if (fseek(f, 0, SEEK_END) != 0) {
        fclose(f);
        return 0;
    }
    n = ftell(f);
    if (n <= 0 || (unsigned long)n > SH_EXT_MAX_FILE_BYTES) {
        fclose(f);
        return 0;
    }
    if (fseek(f, 0, SEEK_SET) != 0) {
        fclose(f);
        return 0;
    }
    buf = (unsigned char *)malloc((size_t)n);
    if (!buf) {
        fclose(f);
        return 0;
    }
    if (fread(buf, 1, (size_t)n, f) != (size_t)n) {
        free(buf);
        fclose(f);
        return 0;
    }
    fclose(f);
    *out = buf;
    *out_len = (size_t)n;
    return 1;
}

static int effect_ext_buf_append(unsigned char **buf, size_t *len,
                                 size_t *cap, const unsigned char *src,
                                 size_t n)
{
    size_t need;
    size_t new_cap;
    unsigned char *p;

    if (n == 0) return 1;
    if (*len + n > SH_EXT_MAX_PAYLOAD) return 0;
    need = *len + n;
    if (need > *cap) {
        new_cap = *cap ? *cap : 8192u;
        while (new_cap < need) {
            if (new_cap > SH_EXT_MAX_PAYLOAD / 2u) {
                new_cap = SH_EXT_MAX_PAYLOAD;
                break;
            }
            new_cap *= 2u;
        }
        if (new_cap < need || new_cap > SH_EXT_MAX_PAYLOAD) return 0;
        p = (unsigned char *)realloc(*buf, new_cap);
        if (!p) return 0;
        *buf = p;
        *cap = new_cap;
    }
    memcpy(*buf + *len, src, n);
    *len += n;
    return 1;
}

static int effect_ext_rle_a(const unsigned char *src, int width, int height,
                            unsigned char **out, size_t *out_len)
{
    size_t cap = (size_t)width * (size_t)height * 2u + 16u;
    unsigned char *dst;
    size_t p = 0;
    int x, y;

    dst = (unsigned char *)malloc(cap);
    if (!dst) return 0;
    for (y = 0; y < height; ++y) {
        x = 0;
        while (x < width) {
            unsigned char v = src[(size_t)y * (size_t)width + (size_t)x];
            int run = 1;
            while (x + run < width && run < 63 &&
                   src[(size_t)y * (size_t)width + (size_t)x + (size_t)run] == v)
                ++run;
            if (run == 1 && v < 0xC0u) {
                dst[p++] = v;
            } else {
                dst[p++] = (unsigned char)(0xC0u | (unsigned)run);
                dst[p++] = v;
            }
            x += run;
        }
    }
    *out = dst;
    *out_len = p;
    return 1;
}

static SH_EXT_EFFECT *effect_ext_find(unsigned id)
{
    unsigned i;
    for (i = 0; i < g_ext_effect_count; ++i) {
        if (g_ext_effects[i].id == id) return &g_ext_effects[i];
    }
    return NULL;
}

static int effect_ext_lookup_hit(unsigned id, int *hit)
{
    SH_EXT_EFFECT *e = effect_ext_find(id);
    if (!e || !hit) return 0;
    *hit = e->hit;
    return 1;
}

static int effect_ext_parse_pack(const wchar_t *pack_path, unsigned base_nb,
                                 unsigned *error_count)
{
    FILE *f;
    char line[512];
    int first = 1;

    if (error_count) *error_count = 0;
    f = _wfopen(pack_path, L"rb");
    if (!f) return 0;
    while (fgets(line, sizeof(line), f)) {
        char *p = line;
        char *cmd;
        char *tok;
        char key[96];
        char value[SH_EXT_MAX_REL_PATH];

        if (first) {
            if ((unsigned char)p[0] == 0xEF && (unsigned char)p[1] == 0xBB &&
                (unsigned char)p[2] == 0xBF) p += 3;
            first = 0;
        }
        while (*p == ' ' || *p == '\t') ++p;
        if (*p == 0 || *p == '\r' || *p == '\n' || *p == '#' || *p == ';')
            continue;
        cmd = strtok(p, " \t\r\n");
        if (!cmd) continue;

        if (_stricmp(cmd, "version") == 0) {
            long version;
            tok = strtok(NULL, " \t\r\n");
            if (!tok || !skill_parse_long(tok, &version) || version != 1) {
                if (error_count) ++*error_count;
            }
        } else if (_stricmp(cmd, "effect") == 0) {
            long id, num;
            SH_EXT_EFFECT *e;
            unsigned expected;

            if (g_ext_effect_count >= SH_EXT_MAX_EFFECTS) {
                if (error_count) ++*error_count;
                continue;
            }
            tok = strtok(NULL, " \t\r\n");
            if (!tok || !skill_parse_long(tok, &id)) {
                if (error_count) ++*error_count;
                continue;
            }
            expected = base_nb + 1u + g_ext_effect_count;
            if (id < 1 || id > 255 || (unsigned)id != expected) {
                if (error_count) ++*error_count;
                continue;
            }
            e = &g_ext_effects[g_ext_effect_count];
            memset(e, 0, sizeof(*e));
            e->id = (unsigned)id;
            e->hit = 1;
            while ((tok = strtok(NULL, " \t\r\n")) != NULL) {
                if (tok[0] == '#' || tok[0] == ';') break;
                if (!parse_flow_kv(tok, key, sizeof(key), value, sizeof(value))) {
                    if (error_count) ++*error_count;
                    continue;
                }
                if (_stricmp(key, "hit") == 0) {
                    if (!skill_parse_long(value, &num) ||
                        num < -32768 || num > 32767) {
                        if (error_count) ++*error_count;
                    } else {
                        e->hit = (int)num;
                    }
                } else if (_stricmp(key, "name") == 0) {
                    if (!effect_ext_copy_text(e->name, sizeof(e->name), value)) {
                        if (error_count) ++*error_count;
                    }
                } else if (_stricmp(key, "sound") == 0) {
                    if (!effect_ext_safe_relative(value)) {
                        if (error_count) ++*error_count;
                    } else if (!effect_ext_copy_text(e->sound_rel,
                                                     sizeof(e->sound_rel), value)) {
                        if (error_count) ++*error_count;
                    }
                } else {
                    if (error_count) ++*error_count;
                }
            }
            ++g_ext_effect_count;
        } else if (_stricmp(cmd, "frame") == 0) {
            long id, index, w, h, ax, ay;
            SH_EXT_EFFECT *e;
            SH_EXT_FRAME *fr;
            unsigned new_cap;

            tok = strtok(NULL, " \t\r\n");
            if (!tok || !skill_parse_long(tok, &id)) {
                if (error_count) ++*error_count;
                continue;
            }
            tok = strtok(NULL, " \t\r\n");
            if (!tok || !skill_parse_long(tok, &index)) {
                if (error_count) ++*error_count;
                continue;
            }
            tok = strtok(NULL, " \t\r\n");
            if (!tok || !skill_parse_long(tok, &w)) {
                if (error_count) ++*error_count;
                continue;
            }
            tok = strtok(NULL, " \t\r\n");
            if (!tok || !skill_parse_long(tok, &h)) {
                if (error_count) ++*error_count;
                continue;
            }
            tok = strtok(NULL, " \t\r\n");
            if (!tok || !skill_parse_long(tok, &ax)) {
                if (error_count) ++*error_count;
                continue;
            }
            tok = strtok(NULL, " \t\r\n");
            if (!tok || !skill_parse_long(tok, &ay)) {
                if (error_count) ++*error_count;
                continue;
            }
            e = effect_ext_find((unsigned)id);
            if (!e || index < 0 || (unsigned)index != e->frame_count) {
                if (error_count) ++*error_count;
                tok = strtok(NULL, " \t\r\n");
                continue;
            }
            if (w < 1 || w > SH_EXT_MAX_DIM || h < 1 || h > SH_EXT_MAX_DIM ||
                ax < -32768 || ax > 32767 || ay < -32768 || ay > 32767 ||
                e->frame_count >= SH_EXT_MAX_FRAMES_PER_EFFECT ||
                g_ext_effect_frame_count >= SH_EXT_MAX_FRAMES_TOTAL) {
                if (error_count) ++*error_count;
                tok = strtok(NULL, " \t\r\n");
                continue;
            }
            tok = strtok(NULL, " \t\r\n");
            if (!tok || !effect_ext_safe_relative(tok)) {
                if (error_count) ++*error_count;
                continue;
            }
            if (e->frame_count == e->frame_cap) {
                new_cap = e->frame_cap ? e->frame_cap * 2u : 8u;
                if (new_cap > SH_EXT_MAX_FRAMES_PER_EFFECT)
                    new_cap = SH_EXT_MAX_FRAMES_PER_EFFECT;
                fr = (SH_EXT_FRAME *)realloc(e->frames,
                                             (size_t)new_cap * sizeof(*fr));
                if (!fr) {
                    if (error_count) ++*error_count;
                    continue;
                }
                e->frames = fr;
                e->frame_cap = new_cap;
            }
            fr = &e->frames[e->frame_count];
            memset(fr, 0, sizeof(*fr));
            fr->width = (unsigned short)w;
            fr->height = (unsigned short)h;
            fr->anchor_x = (short)ax;
            fr->anchor_y = (short)ay;
            if (!effect_ext_copy_text(fr->file, sizeof(fr->file), tok)) {
                if (error_count) ++*error_count;
                continue;
            }
            ++e->frame_count;
            ++g_ext_effect_frame_count;
        } else {
            if (error_count) ++*error_count;
        }
    }
    fclose(f);

    if (g_ext_effect_count == 0) {
        if (error_count) ++*error_count;
        return 0;
    }
    {
        unsigned i;
        for (i = 0; i < g_ext_effect_count; ++i) {
            if (g_ext_effects[i].frame_count == 0) {
                if (error_count) ++*error_count;
            }
        }
    }
    return error_count ? (*error_count == 0) : 1;
}

static int effect_ext_resolve_sounds(unsigned *sound_count)
{
    unsigned i;
    unsigned count = 0;

    if (sound_count) *sound_count = 0;
    for (i = 0; i < g_ext_effect_count; ++i) {
        wchar_t full[SH_EXT_MAX_LOADER_PATH];
        if (!g_ext_effects[i].sound_rel[0]) continue;
        if (!effect_ext_pack_file_path(g_ext_effects[i].sound_rel, full,
                                       sizeof(full) / sizeof(full[0])))
            return 0;
        if (GetFileAttributesW(full) == INVALID_FILE_ATTRIBUTES) return 0;
        if (!effect_ext_wide_to_ansi(full, g_ext_effects[i].sound_full,
                                     sizeof(g_ext_effects[i].sound_full)))
            return 0;
        if (strlen(g_ext_effects[i].sound_full) > 255u) return 0;
        ++count;
    }
    if (sound_count) *sound_count = count;
    return 1;
}

static int effect_ext_write_block(FILE *f, const void *p, size_t n)
{
    if (n == 0) return 1;
    return fwrite(p, 1, n, f) == n;
}

static int effect_ext_build_merged(const SH_EXT_SOURCE *src,
                                   const wchar_t *out_path)
{
    unsigned char *payload = NULL;
    size_t payload_len = 0, payload_cap = 0;
    unsigned char *entries = NULL;
    size_t entries_len = 0;
    unsigned char *table_b = NULL;
    size_t table_b_len = 0;
    unsigned total_frames = g_ext_effect_frame_count;
    unsigned new_count = src->count + total_frames;
    unsigned new_nb = src->nb + g_ext_effect_count;
    unsigned long long new_tbl_a;
    unsigned long long total_size;
    unsigned long long offset;
    unsigned i, frame_ordinal = 0;
    FILE *f = NULL;
    int ok = 0;

    if (total_frames == 0 || new_count > 65535u || new_nb > 65535u) return 0;
    entries = (unsigned char *)calloc((size_t)total_frames * 19u, 1);
    table_b = (unsigned char *)calloc((size_t)g_ext_effect_count * 8u, 1);
    if (!entries || !table_b) goto done;
    entries_len = (size_t)total_frames * 19u;
    table_b_len = (size_t)g_ext_effect_count * 8u;
    new_tbl_a = (unsigned long long)src->tbl_a + (unsigned long long)payload_len;

    for (i = 0; i < g_ext_effect_count; ++i) {
        SH_EXT_EFFECT *e = &g_ext_effects[i];
        unsigned j;
        unsigned first = src->count + frame_ordinal;

        if (e->frame_count == 0) goto done;
        if ((unsigned long long)first + e->frame_count > 65535u) goto done;
        write_u16(table_b, i * 8u + 0u, first);
        write_u16(table_b, i * 8u + 2u, first + e->frame_count - 1u);
        write_u16(table_b, i * 8u + 4u, e->frame_count);
        write_u16(table_b, i * 8u + 6u, 4u);
        for (j = 0; j < e->frame_count; ++j) {
            SH_EXT_FRAME *fr = &e->frames[j];
            wchar_t frame_path[SH_EXT_MAX_LOADER_PATH];
            unsigned char *raw = NULL, *encoded = NULL;
            size_t raw_len = 0, encoded_len = 0;
            unsigned char *ent;
            unsigned long long ent_off;

            if (!effect_ext_pack_file_path(fr->file, frame_path,
                                           sizeof(frame_path) / sizeof(frame_path[0])))
                goto done;
            if (!effect_ext_read_file(frame_path, &raw, &raw_len)) goto done;
            if (raw_len != (size_t)fr->width * (size_t)fr->height) {
                free(raw);
                goto done;
            }
            if (!effect_ext_rle_a(raw, (int)fr->width, (int)fr->height,
                                  &encoded, &encoded_len)) {
                free(raw);
                goto done;
            }
            ent_off = (unsigned long long)src->tbl_a +
                      (unsigned long long)payload_len;
            if (ent_off > 0xFFFFFFFFu || !effect_ext_buf_append(
                    &payload, &payload_len, &payload_cap, encoded, encoded_len)) {
                free(raw);
                free(encoded);
                goto done;
            }
            free(raw);
            free(encoded);
            ent = entries + ((size_t)frame_ordinal * 19u);
            write_u32(ent, 0, (unsigned)ent_off);
            write_u16(ent, 4, fr->width);
            write_u16(ent, 6, fr->width);
            write_u16(ent, 8, fr->height);
            write_u16(ent, 10, (unsigned short)fr->anchor_x);
            write_u16(ent, 12, (unsigned short)fr->anchor_y);
            ent[14] = 1;
            write_u32(ent, 15, (unsigned)encoded_len);
            ++frame_ordinal;
        }
    }
    if (frame_ordinal != total_frames) goto done;

    offset = (unsigned long long)src->tbl_a + (unsigned long long)payload_len;
    if (offset > 0xFFFFFFFFu) goto done;
    new_tbl_a = offset;
    total_size = (unsigned long long)src->tbl_a -
                 (unsigned long long)15u;
    total_size += (unsigned long long)payload_len;
    total_size += (unsigned long long)src->na * 8u;
    total_size += (unsigned long long)new_nb * 8u;
    total_size += (unsigned long long)new_count * 19u;
    total_size += 15u;
    if (total_size > 0x7FFFFFFFu) goto done;

    f = _wfopen(out_path, L"wb");
    if (!f) goto done;
    {
        unsigned char header[15];
        memcpy(header, src->data, 15);
        write_u16(header, 5, new_count);
        write_u16(header, 7, new_nb);
        write_u16(header, 9, src->na);
        write_u32(header, 11, (unsigned)new_tbl_a);
        if (!effect_ext_write_block(f, header, sizeof(header))) goto write_fail;
    }
    if (!effect_ext_write_block(f, src->data + 15,
                                (size_t)src->tbl_a - 15u)) goto write_fail;
    if (!effect_ext_write_block(f, payload, payload_len)) goto write_fail;
    if (src->na && !effect_ext_write_block(f, src->data + src->tbl_a,
                                           (size_t)src->na * 8u)) goto write_fail;
    if (!effect_ext_write_block(f, src->data + src->tbl_b,
                                (size_t)src->nb * 8u)) goto write_fail;
    if (!effect_ext_write_block(f, table_b, table_b_len)) goto write_fail;
    if (!effect_ext_write_block(f, src->data + src->entry_off,
                                (size_t)src->count * 19u)) goto write_fail;
    if (!effect_ext_write_block(f, entries, entries_len)) goto write_fail;
    if (fclose(f) != 0) { f = NULL; goto done; }
    f = NULL;
    ok = 1;
    goto done;

write_fail:
    if (f) { fclose(f); f = NULL; }
done:
    if (!ok && f) fclose(f);
    if (!ok) {
        DeleteFileW(out_path);
    }
    free(payload);
    free(entries);
    free(table_b);
    return ok;
}

static void effect_ext_log_failure(const char *where)
{
    char detail[160];
    snprintf(detail, sizeof(detail),
             "\"opened\":1,\"errors\":1,\"why\":\"%s\"",
             where ? where : "unknown");
    log_json_event("effect_ext", detail);
    effect_ext_release();
}

static int effect_ext_patch_effect_path(HMODULE exe)
{
    unsigned char *site = (unsigned char *)exe + SH_EXT_EFFECT_PATH_PUSH_RVA;
    unsigned int imm;
    DWORD prot = 0, changed = 0;
    uint32_t ptr;

    if (site[0] != 0x68u) return 0;
    memcpy(&imm, site + 1, sizeof(imm));
    ptr = (uint32_t)(uintptr_t)g_ext_effect_loader_path;
    if (imm != ptr) {
        if (imm != 0x00445DCCu) return 0;
        if (!VirtualProtect(site + 1, 4, PAGE_EXECUTE_READWRITE, &prot)) return 0;
        memcpy(site + 1, &ptr, sizeof(ptr));
        if (!VirtualProtect(site + 1, 4, prot, &changed)) return 0;
        FlushInstructionCache(GetCurrentProcess(), site + 1, 4);
    }
    return 1;
}

static short __cdecl effect_ext_sound_hook(char *name, int flag)
{
    PFN_EFFECT_SOUND_NAMED original;
    long id = 0;
    char *end = NULL;
    unsigned i;

    if (g_ext_effect_active && g_exe_base && name && name[0]) {
        id = strtol(name, &end, 10);
        if (end != name && end && *end == 0) {
            for (i = 0; i < g_ext_effect_count; ++i) {
                SH_EXT_EFFECT *e = &g_ext_effects[i];
                if (e->id != (unsigned)id || !e->sound_full[0]) continue;
                {
                    unsigned char enabled = *(unsigned char *)
                        ((unsigned char *)g_exe_base + SH_EXT_SOUND_ENABLED_RVA);
                    void *manager = (void *)(uintptr_t)read_u32(
                        g_exe_base, SH_EXT_SOUND_MANAGER_RVA);
                    if (!enabled || !manager) {
                        char detail[96];
                        snprintf(detail, sizeof(detail),
                                 "\"effect\":%u,\"ok\":0,\"why\":\"sound-off\"", e->id);
                        detail[sizeof(detail) - 1] = 0;
                        log_json_event("effect_ext_sound", detail);
                        return (short)-1;
                    }
                    {
                        PFN_EFFECT_SOUND_PLAY play =
                            (PFN_EFFECT_SOUND_PLAY)((unsigned char *)g_exe_base +
                                                    SH_EXT_SOUND_PLAY_RVA);
                        short voice = play(manager, e->sound_full, flag);
                        char detail[112];
                        snprintf(detail, sizeof(detail),
                                 "\"effect\":%u,\"ok\":1,\"voice\":%d,\"flag\":%d",
                                 e->id, (int)voice, flag);
                        detail[sizeof(detail) - 1] = 0;
                        log_json_event("effect_ext_sound", detail);
                        return voice;
                    }
                }
            }
        }
    }
    original = (PFN_EFFECT_SOUND_NAMED)((unsigned char *)g_exe_base +
                                        SH_EXT_SOUND_NAMED_RVA);
    return original(name, flag);
}

static int effect_ext_patch_sound_call(HMODULE exe)
{
    unsigned char *site = (unsigned char *)exe + SH_EXT_SOUND_CALL_RVA;
    int32_t rel;
    intptr_t target, new_target, delta;
    DWORD prot = 0, changed = 0;

    if (site[0] != 0xE8u) return 0;
    memcpy(&rel, site + 1, sizeof(rel));
    target = (intptr_t)(site + 5) + (intptr_t)rel;
    new_target = (intptr_t)effect_ext_sound_hook;
    delta = new_target - (intptr_t)(site + 5);
    if (delta < INT32_MIN || delta > INT32_MAX) return 0;
    if (target != (intptr_t)((unsigned char *)exe + SH_EXT_SOUND_NAMED_RVA)) {
        if (target != new_target) return 0;
        return 1;
    }
    if (!VirtualProtect(site, 5, PAGE_EXECUTE_READWRITE, &prot)) return 0;
    site[0] = 0xE8u;
    rel = (int32_t)delta;
    memcpy(site + 1, &rel, sizeof(rel));
    if (!VirtualProtect(site, 5, prot, &changed)) return 0;
    FlushInstructionCache(GetCurrentProcess(), site, 5);
    return 1;
}

static void load_effect_extension(HMODULE exe)
{
    wchar_t pack_path[SH_EXT_MAX_LOADER_PATH];
    wchar_t output_path[SH_EXT_MAX_LOADER_PATH];
    wchar_t temp_path[SH_EXT_MAX_LOADER_PATH];
    SH_EXT_SOURCE src;
    unsigned errors = 0;
    unsigned sound_count = 0;
    int parsed = 0;
    int patched = 0;
    int sound_patched = 0;

    if (!g_skills_enabled || !g_bin_dir[0] || g_ext_effect_loaded) return;
    g_ext_effect_loaded = 1;
    memset(&src, 0, sizeof(src));

    if (!effect_ext_join_w(SH_EXT_EFFECT_DIR L"\\" SH_EXT_EFFECT_PACK,
                           pack_path, sizeof(pack_path) / sizeof(pack_path[0])))
        return;
    if (GetFileAttributesW(pack_path) == INVALID_FILE_ATTRIBUTES)
        return;
    if (!effect_ext_read_file(L"data\\effect.lib", &src.data, &src.size)) {
        effect_ext_log_failure("open_original");
        return;
    }
    if (src.size < 15 || memcmp(src.data, "LIB\0", 4) != 0) {
        effect_ext_log_failure("original_header");
        goto cleanup;
    }
    src.count = read_u16(src.data, 5);
    src.nb = read_u16(src.data, 7);
    src.na = read_u16(src.data, 9);
    src.tbl_a = read_u32(src.data, 11);
    src.tbl_b = src.tbl_a + src.na * 8u;
    src.entry_off = src.tbl_b + src.nb * 8u;
    if (src.tbl_a < 15u || src.tbl_a > src.size ||
        src.count == 0 || src.nb == 0 ||
        (unsigned long long)src.entry_off + (unsigned long long)src.count * 19u !=
        (unsigned long long)src.size) {
        effect_ext_log_failure("original_layout");
        goto cleanup;
    }

    g_ext_effect_base_nb = src.nb;
    parsed = effect_ext_parse_pack(pack_path, src.nb, &errors);
    if (!parsed || errors) {
        effect_ext_log_failure("pack");
        goto cleanup;
    }
    if (!effect_ext_resolve_sounds(&sound_count)) {
        effect_ext_log_failure("sound");
        goto cleanup;
    }
    if (!effect_ext_join_w(SH_EXT_EFFECT_RUNTIME, output_path,
                           sizeof(output_path) / sizeof(output_path[0])) ||
        !effect_ext_join_w(SH_EXT_EFFECT_TEMP, temp_path,
                           sizeof(temp_path) / sizeof(temp_path[0]))) {
        effect_ext_log_failure("output_path");
        goto cleanup;
    }
    if (!effect_ext_build_merged(&src, temp_path)) {
        effect_ext_log_failure("merge");
        goto cleanup;
    }
    if (!MoveFileExW(temp_path, output_path,
                     MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)) {
        DeleteFileW(temp_path);
        effect_ext_log_failure("replace");
        goto cleanup;
    }
    if (!effect_ext_wide_to_ansi(output_path, g_ext_effect_loader_path,
                                 sizeof(g_ext_effect_loader_path))) {
        effect_ext_log_failure("ansi_path");
        goto cleanup;
    }
    patched = effect_ext_patch_effect_path(exe);
    if (!patched) {
        effect_ext_log_failure("patch_path");
        goto cleanup;
    }
    if (sound_count > 0) {
        sound_patched = effect_ext_patch_sound_call(exe);
    }
    g_ext_effect_active = 1;
    {
        char detail[256];
        snprintf(detail, sizeof(detail),
                 "\"opened\":1,\"effects\":%u,\"frames\":%u,\"base_nb\":%u,"
                 "\"merged\":1,\"patched\":1,\"sounds\":%u,\"sound_patch\":%d",
                 g_ext_effect_count, g_ext_effect_frame_count, src.nb,
                 sound_count, sound_patched);
        log_json_event("effect_ext", detail);
    }

cleanup:
    free(src.data);
}

static void *skill_lookup_original_record(void *unit)
{
    PFN_SKILL_LOOKUP_BASE fn;
    unsigned cls, index;

    if (!g_exe_base || !unit || IsBadReadPtr(unit, 0x94)) return NULL;
    cls = read_u16(unit, 0x24);
    index = read_u16(unit, 0x92);
    if (cls >= 72) return NULL;
    fn = (PFN_SKILL_LOOKUP_BASE)((unsigned char *)g_exe_base +
                                 SH_SKILL_LOOKUP_BASE_RVA);
    return fn((void *)((unsigned char *)g_exe_base + SH_HUMAN_ROOT_RVA),
              (short)cls, (short)index);
}

static int build_skill_def(SH_SKILL_OVERRIDE *d, void *unit)
{
    unsigned char *orig;
    unsigned char *base;
    unsigned i;

    orig = (unsigned char *)skill_lookup_original_record(unit);
    if (!orig || IsBadReadPtr(orig, SH_SKILL_RECORD_SIZE)) return 0;
    base = d->clones[0];
    memcpy(base, orig, SH_SKILL_RECORD_SIZE);
    if (d->base_mask & SH_SKF_ACTION) write_u16(base, 0x03, d->action);
    if (d->base_mask & SH_SKF_EFFECT) write_u16(base, 0x06, d->effect);
    if (d->base_mask & SH_SKF_EFFECT2) write_u16(base, 0x18, d->effect2);
    if (d->base_mask & SH_SKF_EFFECT3) write_u16(base, 0x1A, d->effect3);
    if (d->base_mask & SH_SKF_WIDTH) base[0x10] = (unsigned char)d->width;
    if (d->base_mask & SH_SKF_CATEGORY)
        base[0x02] = (unsigned char)d->category;
    if (d->base_mask & SH_SKF_MP) write_u16(base, 0x12, d->mp);
    if (d->base_mask & SH_SKF_POWER)
        write_u16(base, 0x08, (unsigned)(unsigned short)d->power);
    if (d->base_mask & SH_SKF_HIT)
        write_u16(base, 0x14, (unsigned)(unsigned short)d->hit);
    if (d->base_mask & SH_SKF_CRIT) write_u16(base, 0x16, d->crit);
    if (d->base_mask & SH_SKF_RANGE)
        base[0x0D] = (unsigned char)d->range;
    for (i = 0; i < SH_SKILL_SEG_COUNT; ++i) {
        unsigned off = 0x1C + i * 6;
        if (d->seg[i].mask & SH_SKS_FRAME)
            write_u16(base, off, (unsigned)(unsigned short)d->seg[i].frame);
        if (d->seg[i].mask & SH_SKS_MULT)
            write_u16(base, off + 2, (unsigned)(unsigned short)d->seg[i].mult);
        if (d->seg[i].mask & SH_SKS_DIR)
            write_u16(base, off + 4, (unsigned)(unsigned short)d->seg[i].dir);
    }
    for (i = 1; i < SH_SKILL_SEG_COUNT; ++i)
        memcpy(d->clones[i], base, SH_SKILL_RECORD_SIZE);
    for (i = 0; i < SH_SKILL_SEG_COUNT; ++i) {
        if (d->seg[i].has_fx)
            write_u16(d->clones[i], 0x06, d->seg[i].fx);
    }
    d->built = 1;
    return 1;
}

/* Replaces FUN_00408A50; called from the hp_hook.S entry stub. */
void *skill_lookup_override(void *unit)
{
    static void *last_unit = NULL;
    static unsigned last_cls = 0, last_index = 0, last_seg = 0;
    void *orig;
    unsigned cls, index, seg;
    SH_SKILL_OVERRIDE *d;
    unsigned char *clone;

    if (!g_exe_base) return NULL;
    orig = skill_lookup_original_record(unit);
    if (!orig) return NULL;
    if (!g_skills_enabled) return orig;
    if (!g_skill_defs_loaded) load_skill_defs();
    cls = read_u16(unit, 0x24);
    index = read_u16(unit, 0x92);
    d = skill_find_def(cls, index, 0);
    if (!d) return orig;
    if (!d->built && !build_skill_def(d, unit)) return orig;
    seg = read_u16(unit, 0x90);
    if (seg >= SH_SKILL_SEG_COUNT) seg = 0;
    clone = d->clones[seg];
    if (unit != last_unit || cls != last_cls || index != last_index ||
        seg != last_seg) {
        char detail[256];
        snprintf(detail, sizeof(detail),
                 "\"class_id\":%u,\"skill\":%u,\"segment\":%u,"
                 "\"effect\":%u,\"effect2\":%u,\"effect3\":%u,"
                 "\"action\":%u,\"width\":%u,\"frame\":%d",
                 cls, index, seg, read_u16(clone, 0x06),
                 read_u16(clone, 0x18), read_u16(clone, 0x1A),
                 read_u16(clone, 0x03), read_u8(clone, 0x10),
                 read_i16(unit, 0x08));
        log_json_event("skill_override", detail);
        last_unit = unit;
        last_cls = cls;
        last_index = index;
        last_seg = seg;
    }
    return clone;
}

/* Spawn one zero-width cell effect for every configured cell offset.  The
 * cells reuse the game's own 0x4B effect objects, but do not expand (width=0),
 * so each cell applies the normal stage-2 damage/heal exactly once. */
static unsigned skill_spawn_shape(void *unit, SH_SKILL_OVERRIDE *d, int mult)
{
    PFN_SKILL_EFFECT_ALLOC alloc;
    PFN_SKILL_EFFECT_INIT init;
    PFN_SKILL_EFFECT_CELL cell_init;
    PFN_SKILL_EFFECT_ATTACH attach;
    PFN_MAP_VALID map_valid;
    PFN_DIRECTION direction;
    void *map;
    short tx, ty, tz;
    unsigned i, spawned = 0, dir = 0;

    if (!g_exe_base || !unit || IsBadReadPtr(unit, 0x120) || !d ||
        d->shape_count == 0)
        return 0;
    tx = (short)read_i16(unit, 0x116);
    ty = (short)read_i16(unit, 0x118);
    tz = (short)read_i16(unit, 0x11A);
    map = (void *)(uintptr_t)read_u32(unit, 0x10);
    if (!map || IsBadReadPtr(map, 0x18)) return 0;
    direction = (PFN_DIRECTION)((unsigned char *)g_exe_base + SH_DIRECTION_RVA);
    dir = direction((short *)((unsigned char *)unit + 0x0A),
                    (short *)((unsigned char *)unit + 0x116));
    map_valid = (PFN_MAP_VALID)((unsigned char *)g_exe_base + SH_MAP_VALID_RVA);
    alloc = (PFN_SKILL_EFFECT_ALLOC)((unsigned char *)g_exe_base +
                                     SH_SKILL_EFFECT_ALLOC_RVA);
    init = (PFN_SKILL_EFFECT_INIT)((unsigned char *)g_exe_base +
                                   SH_SKILL_EFFECT_INIT_RVA);
    cell_init = (PFN_SKILL_EFFECT_CELL)((unsigned char *)g_exe_base +
                                        SH_SKILL_EFFECT_CELL_RVA);
    attach = (PFN_SKILL_EFFECT_ATTACH)((unsigned char *)g_exe_base +
                                       SH_SKILL_EFFECT_ATTACH_RVA);
    for (i = 0; i < d->shape_count; ++i) {
        short x = (short)(tx + d->shape_dx[i]);
        short y = (short)(ty + d->shape_dy[i]);
        short cell[3];
        void *mem, *obj;

        if (!map_valid(map, x, y)) continue;
        mem = alloc(0x4B);
        if (!mem) continue;
        obj = init(mem, unit);
        if (!obj) continue;
        cell[0] = x;
        cell[1] = y;
        cell[2] = tz;
        cell_init(obj, cell, (short)dir);
        write_u16(obj, 0x41, 0);            /* no further expansion */
        ((unsigned char *)obj)[0x20] &= (unsigned char)0xFE;
        attach(obj, (short)mult, 0);
        ++spawned;
    }
    return spawned;
}

/* Called from the FUN_004072e0 entry stub after the segment lookup has
 * already happened.  Returns 1 when a custom shape replaced the original
 * range-effect object, 0 when the caller must run the original function. */
int skill_effect_override(void *unit, int mult)
{
    unsigned cls, index, seg;
    void *record;
    SH_SKILL_OVERRIDE *d;
    char detail[320];

    if (!g_skills_enabled || !unit || IsBadReadPtr(unit, 0x120)) return 0;
    cls = read_u16(unit, 0x24);
    index = read_u16(unit, 0x92);
    d = skill_find_def(cls, index, 0);
    if (!d) return 0;
    record = skill_lookup_override(unit);
    seg = read_u16(unit, 0x90);
    if (seg >= SH_SKILL_SEG_COUNT) seg = 0;
    if (d->shape_count > 0) {
        unsigned spawned = skill_spawn_shape(unit, d, mult);
        snprintf(detail, sizeof(detail),
                 "\"class_id\":%u,\"skill\":%u,\"segment\":%u,"
                 "\"effect\":%u,\"mult\":%d,\"target_x\":%d,"
                 "\"target_y\":%d,\"target_z\":%d,\"cells\":%u,"
                 "\"spawned\":%u",
                 cls, index, seg, record ? read_u16(record, 0x06) : 0,
                 mult, read_i16(unit, 0x116), read_i16(unit, 0x118),
                 read_i16(unit, 0x11A), d->shape_count, spawned);
        log_json_event("skill_shape", detail);
        return 1;
    }
    snprintf(detail, sizeof(detail),
             "\"class_id\":%u,\"skill\":%u,\"segment\":%u,"
             "\"effect\":%u,\"mult\":%d,\"frame\":%d",
             cls, index, seg, record ? read_u16(record, 0x06) : 0,
             mult, read_i16(unit, 0x08));
    log_json_event("skill_effect", detail);
    return 0;
}

/* Reimplementation of FUN_00404320.  The original function indexes a 60-word
 * static hit-timing table; custom EFFECT.LIB entries (frame >= 60) use hit=1.
 * It is installed only while logic_skills=1. */
void effect_tick_override(void *obj)
{
    PFN_EFFECT_DAMAGE damage;
    unsigned table_ptr;
    unsigned char flags;
    int frame, first, last, cur, hit;
    void *caster;

    if (!g_exe_base || !obj || IsBadReadPtr(obj, 0x4B)) return;
    frame = read_i16(obj, 0x06);
    if (frame < 0 || frame > 255) return;
    table_ptr = read_u32((unsigned char *)g_exe_base +
                         SH_EFFECT_FRAME_TABLE_PTR_RVA, 0);
    if (!table_ptr) return;
    first = read_i16((void *)(uintptr_t)table_ptr, (unsigned)frame * 8);
    last = read_i16((void *)(uintptr_t)table_ptr, (unsigned)frame * 8 + 2);
    cur = read_i16(obj, 0x08) + 1;
    write_u16(obj, 0x08, (unsigned)(unsigned short)cur);
    flags = (unsigned char)read_u8(obj, 0x20);
    if ((flags & 4u) != 0) {
        if (frame < 60) {
            hit = read_i16((unsigned char *)g_exe_base + SH_EFFECT_HIT_TABLE_RVA,
                           (unsigned)frame * 2);
        } else {
            hit = 1;
            if (g_ext_effect_active) {
                int ext_hit = 1;
                if (effect_ext_lookup_hit((unsigned)frame + 1u, &ext_hit))
                    hit = ext_hit;
            }
        }
        if (cur - first == hit) {
            if (frame >= 60 && g_ext_effect_active) {
                char detail[128];
                snprintf(detail, sizeof(detail),
                         "\"effect\":%d,\"hit\":%d,\"frame\":%d,"
                         "\"cur\":%d,\"stage\":%u",
                         frame + 1, hit, cur - first, cur,
                         (unsigned)read_u8(obj, 0x45));
                detail[sizeof(detail) - 1] = 0;
                log_json_event("effect_ext_hit", detail);
            }
            damage = (PFN_EFFECT_DAMAGE)((unsigned char *)g_exe_base +
                                         SH_EFFECT_DAMAGE_RVA);
            damage(obj);
        }
    }
    if (cur > last) {
        write_u16(obj, 0x08, (unsigned)(unsigned short)first);
        caster = (void *)(uintptr_t)read_u32(obj, 0x47);
        if (caster) {
            unsigned short count = (unsigned short)read_u16(caster, 0x125);
            write_u16(caster, 0x125, (unsigned)(unsigned short)(count - 1));
        }
        write_u16(obj, 0x04, read_u16(obj, 0x04) & 0xFFFCu);
    }
}

void unit_command_log(void *unit, int command_id)
{
    char actor[768];
    char ctx[256];
    char detail[1600];

    if (!g_log || !unit || IsBadReadPtr(unit, 0x44)) return;
    unit_json(actor, sizeof(actor), unit);
    context_json(ctx, sizeof(ctx));
    snprintf(detail, sizeof(detail),
             "%s,\"actor\":%s,\"command_id\":%d,\"command\":\"%s\"",
             ctx, actor, command_id, command_label(command_id));
    log_json_event("unit_command", detail);
}

void unit_move_log(void *unit, const void *dst)
{
    char actor[768];
    char ctx[256];
    char detail[1600];
    int to_x = -1, to_y = -1;

    if (!g_log || !unit || IsBadReadPtr(unit, 0x44)) return;
    if (dst && !IsBadReadPtr(dst, 8)) {
        /* The move destination is packed as u16 x at +0, u16 y at +2. */
        to_x = read_i16(dst, 0);
        to_y = read_i16(dst, 2);
    }
    unit_json(actor, sizeof(actor), unit);
    context_json(ctx, sizeof(ctx));
    snprintf(detail, sizeof(detail),
             "%s,\"actor\":%s,\"from_x\":%d,\"from_y\":%d,"
             "\"to_x\":%d,\"to_y\":%d",
             ctx, actor, read_i16(unit, 0x0A), read_i16(unit, 0x0C),
             to_x, to_y);
    log_json_event("unit_move", detail);
}

void unit_skill_log(void *unit)
{
    char actor[768];
    char target[768];
    char ctx[256];
    char detail[2200];
    void *target_unit;

    if (!g_log || !unit || IsBadReadPtr(unit, 0x134)) return;
    target_unit = (void *)(uintptr_t)read_u32(unit, 0x12F);
    unit_json(actor, sizeof(actor), unit);
    unit_json(target, sizeof(target), target_unit);
    context_json(ctx, sizeof(ctx));
    snprintf(detail, sizeof(detail),
             "%s,\"actor\":%s,\"target\":%s,\"skill_index\":%u,"
             "\"skill_count\":%u",
             ctx, actor, target, read_u16(unit, 0x92), read_u16(unit, 0x8E));
    log_json_event("unit_skill", detail);
}

void unit_item_log(void *target, void *user, int item_id)
{
    char actor[768];
    char dst[768];
    char ctx[256];
    char detail[2200];

    if (!g_log || !user || IsBadReadPtr(user, 0x44)) return;
    unit_json(actor, sizeof(actor), user);
    unit_json(dst, sizeof(dst), target);
    context_json(ctx, sizeof(ctx));
    snprintf(detail, sizeof(detail),
             "%s,\"actor\":%s,\"target\":%s,\"item_id\":%d",
             ctx, actor, dst, item_id);
    log_json_event("unit_item", detail);
}

void map_load_log(void *map_obj, const char *map_name)
{
    char name_buf[260];
    char name_json[768];
    char detail[1200];

    if (!g_log) return;
    name_buf[0] = 0;
    if (map_name && !IsBadStringPtrA(map_name, 256)) {
        size_t i = 0;
        while (i + 1 < sizeof(name_buf) && map_name[i] != 0) {
            name_buf[i] = map_name[i];
            ++i;
        }
        name_buf[i] = 0;
    }
    json_escape(name_buf, name_json, sizeof(name_json));
    snprintf(detail, sizeof(detail),
             "\"map_obj\":\"0x%08lX\",\"map_name\":\"%s\"",
             (unsigned long)(uintptr_t)map_obj, name_json);
    log_json_event("map_load", detail);
}

void hp_heal_log(void *unit, int amount)
{
    char name_utf8[192], name_json[384], ctx[256], detail[1600];
    int hp_before, hp_max, hp_after, requested;

    if (!g_log || !unit || IsBadReadPtr(unit, 0x48)) return;
    requested = (int)(short)amount;
    if (!requested) return;
    hp_before = read_i16(unit, 0x40);
    hp_max = read_i16(unit, 0x42);
    if (hp_before == hp_max) return;
    if (requested < 0) {
        hp_after = hp_max;
    } else {
        int v = hp_before + requested;
        hp_after = v > hp_max ? hp_max : v;
    }
    if (hp_after == hp_before) return;

    unit_name_utf8(unit, name_utf8, sizeof(name_utf8));
    json_escape(name_utf8, name_json, sizeof(name_json));
    context_json(ctx, sizeof(ctx));
    snprintf(detail, sizeof(detail),
             "\"unit\":\"0x%08lX\",\"type\":%d,\"team\":%u,\"level\":%d,"
             "\"x\":%d,\"y\":%d,\"name\":\"%s\","
             "\"hp_before\":%d,\"hp_max\":%d,\"requested\":%d,"
             "\"applied\":%d,\"hp_after\":%d,%s",
             (unsigned long)(uintptr_t)unit, (int)read_u16(unit, 0x24),
             read_u8(unit, 0x3B), read_i16(unit, 0x3C),
             read_i16(unit, 0x0A), read_i16(unit, 0x0C), name_json,
             hp_before, hp_max, requested, hp_after - hp_before, hp_after, ctx);
    log_json_event("hp_heal", detail);
}

void mp_heal_log(void *unit, int amount)
{
    char name_utf8[192], name_json[384], ctx[256], detail[1600];
    int mp_before, mp_max, mp_after, requested;

    if (!g_log || !unit || IsBadReadPtr(unit, 0x48)) return;
    requested = (int)(short)amount;
    if (!requested) return;
    mp_before = read_i16(unit, 0x44);
    mp_max = read_i16(unit, 0x46);
    if (mp_before == mp_max) return;
    if (requested < 0) {
        mp_after = mp_max;
    } else {
        int v = mp_before + requested;
        mp_after = v > mp_max ? mp_max : v;
    }
    if (mp_after == mp_before) return;

    unit_name_utf8(unit, name_utf8, sizeof(name_utf8));
    json_escape(name_utf8, name_json, sizeof(name_json));
    context_json(ctx, sizeof(ctx));
    snprintf(detail, sizeof(detail),
             "\"unit\":\"0x%08lX\",\"type\":%d,\"team\":%u,\"level\":%d,"
             "\"x\":%d,\"y\":%d,\"name\":\"%s\","
             "\"mp_before\":%d,\"mp_max\":%d,\"requested\":%d,"
             "\"applied\":%d,\"mp_after\":%d,%s",
             (unsigned long)(uintptr_t)unit, (int)read_u16(unit, 0x24),
             read_u8(unit, 0x3B), read_i16(unit, 0x3C),
             read_i16(unit, 0x0A), read_i16(unit, 0x0C), name_json,
             mp_before, mp_max, requested, mp_after - mp_before, mp_after, ctx);
    log_json_event("mp_heal", detail);
}

void victory_log(void *script, const void *payload)
{
    char ctx[256], detail[512];

    if (!g_log) return;
    context_json(ctx, sizeof(ctx));
    snprintf(detail, sizeof(detail),
             "%s,\"script\":\"0x%08lX\",\"payload\":\"0x%08lX\"",
             ctx, (unsigned long)(uintptr_t)script,
             (unsigned long)(uintptr_t)payload);
    log_json_event("victory", detail);
}

void defeat_log(void *script, const void *payload)
{
    char ctx[256], detail[512];

    if (!g_log) return;
    context_json(ctx, sizeof(ctx));
    snprintf(detail, sizeof(detail),
             "%s,\"script\":\"0x%08lX\",\"payload\":\"0x%08lX\"",
             ctx, (unsigned long)(uintptr_t)script,
             (unsigned long)(uintptr_t)payload);
    log_json_event("defeat", detail);
}

static const char *input_kind(int code)
{
    static const char *const fkeys[] = {
        "f1", "f2", "f3", "f4", "f5", "f6", "f7", "f8", "f9", "f10"
    };

    if (code == 0xF10Cu) return "left_click";
    if (code == 0xF10Du) return "right_click";
    if (code == 0x145) return "f11_load";
    if (code == 0x146) return "f12";
    if (code == 0x1070) return "screenshot";
    if (code == 0x210) return "left_ctrl";
    if (code == 0x220) return "left_shift";
    if (code == 0x240) return "left_alt";
    if (code == 0x302) return "num_lock";
    if (code == 0x303) return "scroll_lock";
    if (code == 0x304) return "caps_lock";
    if (code == 0x1B) return "escape";
    if (code == 0x0D) return "enter";
    if (code == 0x0A) return "line_feed";
    if (code == 0x09) return "tab";
    if (code == 0x08) return "backspace";
    if (code == 0x20) return "space";
    if (code == 0xC7) return "home";
    if (code == 0xC9) return "page_up";
    if (code == 0xCA) return "keypad_subtract";
    if (code == 0xCE) return "keypad_add";
    if (code == 0xCF) return "end";
    if (code == 0xD1) return "page_down";
    if (code == 0xD2) return "insert";
    if (code == 0xD3) return "delete";
    if (code == 0x148) return "up";
    if (code == 0x14B) return "left";
    if (code == 0x14C) return "keypad_center";
    if (code == 0x14D) return "right";
    if (code == 0x150) return "down";
    if (code >= 0x13B && code <= 0x144) return fkeys[code - 0x13B];
    if (code > 0 && code < 0x100) return "char";
    return "other";
}

static void ui_context_json(char *out, size_t cap)
{
    void *level = find_visible_ui_control(SH_LEVEL_VTABLE_RVA);
    void *ring = find_visible_ui_control(SH_RING_VTABLE_RVA);
    const char *mode = "none";
    const char *over_name = "none";
    int ring_sub = 0;

    if (level) {
        void *over = (void *)(uintptr_t)read_u32(level, 0x2C);
        mode = shop_mode_name(read_u16(level, 0x4A));
        if (over && !IsBadReadPtr(over, 4))
            over_name = ui_window_name(read_u32(over, 0));
    }
    if (ring) ring_sub = read_u32(ring, 0x2C) != 0 ? 1 : 0;
    snprintf(out, cap,
             "\"mode\":\"%s\",\"over_name\":\"%s\",\"ring\":%d,"
             "\"ring_subwindow\":%d",
             mode, over_name, ring ? 1 : 0, ring_sub);
}

static int child_manager_children(void *mgr, void **array_out,
                                  unsigned *count_out)
{
    void *array;
    unsigned count;

    if (!mgr || IsBadReadPtr(mgr, 0x10)) return 0;
    count = read_u16(mgr, 4);
    array = (void *)(uintptr_t)read_u32(mgr, 8);
    if (!array || count == 0 || count > 64 ||
        IsBadReadPtr(array, count * 4))
        return 0;
    *array_out = array;
    *count_out = count;
    return 1;
}

/* Level main/submenu buttons use the 0x26-byte child control class:
 * base pointer at +0, id at +0x21, visible at +0x24, rect at +0x10..+0x16.
 * FUN_00414290 is the game's pure child-rectangle hit test (it compares the
 * control rect against DAT_004488F8/FC and also applies the base offset). */
static int level_menu_hit_id(void *level, unsigned *submenu_out)
{
    unsigned submenu;
    void *mgr, *array = NULL;
    unsigned count = 0, i;
    int hit = -1;
    PFN_CHILD_HIT hit_fn;

    if (!g_exe_base || !level || IsBadReadPtr(level, 0x50)) return -1;
    submenu = read_u16(level, 0x4A);
    mgr = (void *)(uintptr_t)read_u32(level,
                                      submenu == 0xFFFFu ? 0x28 : 0x4Cu);
    if (!child_manager_children(mgr, &array, &count)) return -1;
    hit_fn = (PFN_CHILD_HIT)((unsigned char *)g_exe_base + SH_CHILD_HIT_RVA);
    for (i = 0; i < count; ++i) {
        void *child = (void *)(uintptr_t)read_u32(array, i * 4);
        void *base;

        if (!child || IsBadReadPtr(child, 0x26)) continue;
        if (!read_u8(child, 0x24)) continue;
        base = (void *)(uintptr_t)read_u32(child, 0);
        if (base && IsBadReadPtr(base, 8)) continue;
        if (hit_fn(child)) hit = (int)read_u16(child, 0x21);
    }
    if (submenu_out) *submenu_out = submenu;
    return hit;
}

static const char *level_button_name(unsigned submenu, int id)
{
    if (id < 0) return "none";
    if (submenu == 0xFFFFu) {
        switch (id) {
        case 0: return "shop_hotel";
        case 1: return "shop_weapon";
        case 2: return "shop_blacksmith";
        case 3: return "shop_medicine";
        case 4: return "shop_pawn";
        case 10: return "level_leave";
        case 11: return "system_options";
        default: return "level_button";
        }
    }
    switch (id) {
    case 5: return submenu == 0 ? "hotel_talk" : "talk";
    case 6: return "shop_items";
    case 7: return submenu == 4 ? "pawn_trade" : "button_7";
    case 8: return submenu == 2 ? "blacksmith_forge" : "button_8";
    case 9: return "shop_buy";
    case 10: return submenu == 0 ? "hotel_leave" : "shop_leave";
    default: return "shop_button";
    }
}

static void input_hit_json(char *out, size_t cap, int code)
{
    void *level;
    unsigned submenu = 0;
    int id;

    out[0] = '\0';
    if (code != 0xF10Cu) return;
    level = find_visible_ui_control(SH_LEVEL_VTABLE_RVA);
    if (!level || read_u32(level, 0x2C) != 0) return;
    if (find_visible_ui_control(SH_RING_VTABLE_RVA)) return;
    id = level_menu_hit_id(level, &submenu);
    if (id < 0) {
        snprintf(out, cap, ",\"hit\":\"none\"");
        return;
    }
    snprintf(out, cap, ",\"hit\":\"%s\",\"hit_id\":%d",
             level_button_name(submenu, id), id);
}

void input_enqueue_log(void *mgr)
{
    char ctx[256], uictx[256], hitctx[128], detail[1024];
    int x = -1, y = -1, code = -1;

    if (!g_log) return;
    if (mgr && !IsBadReadPtr(mgr, 0x48)) {
        code = (int)read_u32(mgr, 0x3C);
        x = (int)read_u16(mgr, 0x40);
        y = (int)read_u16(mgr, 0x44);
    }
    context_json(ctx, sizeof(ctx));
    ui_context_json(uictx, sizeof(uictx));
    input_hit_json(hitctx, sizeof(hitctx), code);
    snprintf(detail, sizeof(detail),
             "%s,\"mgr\":\"0x%08lX\",\"code\":%d,\"code_hex\":\"0x%X\","
             "\"kind\":\"%s\",\"x\":%d,\"y\":%d,%s%s",
             ctx, (unsigned long)(uintptr_t)mgr, code, code,
             input_kind(code), x, y, uictx, hitctx);
    log_json_event("input_enqueue", detail);
}

static void log_battle_state(void)
{
    void *battle = get_battle();
    char detail[512];

    if (!battle) {
        log_json_event("battle_state", "\"ok\":0,\"reason\":\"no battle\"");
        return;
    }
    snprintf(detail, sizeof(detail),
             "\"ok\":1,\"battle\":\"0x%08lX\",\"camp\":%u,\"phase\":%u,\"count\":%u,"
             "\"active\":\"0x%08lX\",\"active_index\":%d,\"target\":\"0x%08lX\"",
             (unsigned long)(uintptr_t)battle, read_u8(battle, 0x18),
             read_u16(battle, 0x02), battle_unit_count(battle),
             (unsigned long)read_u32(battle, 0x4A),
             battle_active_index(battle),
             (unsigned long)read_u32(battle, 0x3E));
    log_json_event("battle_state", detail);
}

static void *find_visible_ui_control(unsigned vtable_rva);
static void *find_visible_in_manager(void *mgr, unsigned vtable_rva);

static const char *ui_window_name(unsigned vtable)
{
    unsigned base = (unsigned)(uintptr_t)g_exe_base;

    if (!vtable) return "none";
    if (vtable == base + SH_TITLE_VTABLE_RVA) return "title_screen";
    if (vtable == base + SH_SCENE_VTABLE_RVA) return "scene_view";
    if (vtable == base + SH_BATTLE_VIEW_VTABLE_RVA) return "battle_view";
    if (vtable == base + SH_STATUS_VTABLE_RVA) return "status_panel";
    if (vtable == base + SH_CONDITION_VTABLE_RVA) return "condition_panel";
    if (vtable == base + SH_NARRATION_VTABLE_RVA) return "narration_text";
    if (vtable == base + SH_LEVEL_VTABLE_RVA) return "level";
    if (vtable == base + SH_RING_VTABLE_RVA) return "ring";
    if (vtable == base + SH_SHOP_VTABLE_RVA) return "shop_buy";
    if (vtable == base + SH_ITEMS_VTABLE_RVA) return "items";
    if (vtable == base + SH_SYSTEM_VTABLE_RVA) return "system_options";
    if (vtable == base + SH_TEXT_VTABLE_RVA) return "text";
    if (vtable == base + SH_DETAIL_VTABLE_RVA) return "goods_detail";
    if (vtable == base + SH_FORGE_VTABLE_RVA) return "forge";
    if (vtable == base + SH_PAWN_VTABLE_RVA) return "pawn_trade";
    if (vtable == base + SH_SAVE_VTABLE_RVA) return "save_slots";
    if (vtable == base + SH_LOAD_VTABLE_RVA) return "load_slots";
    return "unknown";
}

static const char *shop_mode_name(unsigned submenu)
{
    switch (submenu) {
    case 0xFFFFu: return "main";
    case 0: return "hotel";
    case 1: return "weapon";
    case 2: return "blacksmith";
    case 3: return "medicine";
    case 4: return "pawn";
    default: return "unknown";
    }
}

static void log_menu_state(void)
{
    void *level = find_visible_ui_control(SH_LEVEL_VTABLE_RVA);
    void *app = get_app();
    void *over, *save_dialog, *load_dialog;
    char detail[512];
    unsigned map = app ? read_u16(app, 0) : 0xFFFFu;
    unsigned submenu, over_vtable;

    if (!level) {
        snprintf(detail, sizeof(detail),
                 "\"ok\":0,\"reason\":\"no level\",\"map\":%u", map);
        log_json_event("menu_state", detail);
        return;
    }
    submenu = read_u16(level, 0x4A);
    over = (void *)(uintptr_t)read_u32(level, 0x2C);
    over_vtable = (over && !IsBadReadPtr(over, 4)) ? read_u32(over, 0) : 0;
    save_dialog = find_visible_ui_control(SH_SAVE_VTABLE_RVA);
    load_dialog = find_visible_ui_control(SH_LOAD_VTABLE_RVA);
    if (!save_dialog && over && !IsBadReadPtr(over, 0x30)) {
        void *child_mgr = (void *)(uintptr_t)read_u32(over, 0x28);
        save_dialog = find_visible_in_manager(child_mgr, SH_SAVE_VTABLE_RVA);
    }
    if (!load_dialog && over && !IsBadReadPtr(over, 0x30)) {
        void *child_mgr = (void *)(uintptr_t)read_u32(over, 0x28);
        load_dialog = find_visible_in_manager(child_mgr, SH_LOAD_VTABLE_RVA);
    }
    snprintf(detail, sizeof(detail),
             "\"ok\":1,\"level\":\"0x%08lX\",\"map\":%u,\"mode\":\"%s\","
             "\"shop_kind\":%u,\"over\":\"0x%08lX\",\"over_vtable\":\"0x%08lX\","
             "\"over_name\":\"%s\",\"save_dialog\":\"0x%08lX\","
             "\"load_dialog\":\"0x%08lX\"",
             (unsigned long)(uintptr_t)level, map,
             shop_mode_name(submenu),
             submenu, (unsigned long)(uintptr_t)over,
             (unsigned long)over_vtable, ui_window_name(over_vtable),
             (unsigned long)(uintptr_t)save_dialog,
             (unsigned long)(uintptr_t)load_dialog);
    log_json_event("menu_state", detail);
}

static void log_config_state(void)
{
    char detail[256];

    if (!g_exe_base) return;
    snprintf(detail, sizeof(detail),
             "\"scroll_speed\":%u,\"sound\":%u,\"voice\":%u,"
             "\"midi\":%u,\"save\":%u,\"view_enemy\":%u",
             read_u16((const void *)g_exe_base, SH_CFG_SCROLL_RVA),
             read_u8((const void *)g_exe_base, SH_CFG_SOUND_RVA),
             read_u8((const void *)g_exe_base, SH_CFG_VOICE_RVA),
             read_u8((const void *)g_exe_base, SH_CFG_MIDI_RVA),
             read_u32((const void *)g_exe_base, SH_CFG_SAVE_RVA),
             read_u8((const void *)g_exe_base, SH_CFG_VIEWENEMY_RVA));
    log_json_event("config_state", detail);
}

static void log_unit_state(void *battle, unsigned idx)
{
    void *unit;
    char name_utf8[192], name_json[384], detail[1200];
    unsigned slots[7];
    int active_idx, is_active, i;

    unit = battle_unit_at(battle, idx);
    if (!unit) {
        snprintf(detail, sizeof(detail), "\"idx\":%u,\"ok\":0", idx);
        log_json_event("unit", detail);
        return;
    }
    active_idx = battle_active_index(battle);
    is_active = (active_idx >= 0 && battle_unit_at(battle, (unsigned)active_idx) == unit);
    unit_name_utf8(unit, name_utf8, sizeof(name_utf8));
    json_escape(name_utf8, name_json, sizeof(name_json));
    for (i = 0; i < 7; ++i)
        slots[i] = read_u16(unit, 0xA6 + (unsigned)i * 10);
    snprintf(detail, sizeof(detail),
             "\"idx\":%u,\"ptr\":\"0x%08lX\",\"active\":%d,\"obj_type\":%u,\"type\":%d,"
             "\"team\":%u,\"level\":%d,\"hp\":%d,\"hp_max\":%d,"
             "\"mp\":%d,\"mp_max\":%d,\"x\":%d,\"y\":%d,"
             "\"name\":\"%s\",\"skills\":%u,\"sel_skill\":%u,"
             "\"cmd\":%u,\"field_ec\":%u,"
             "\"flags4\":%u,\"flags20\":\"0x%08lX\",\"state\":%u,\"field_3e\":%d,"
             "\"slots\":[%u,%u,%u,%u,%u,%u,%u]",
             idx, (unsigned long)(uintptr_t)unit, is_active,
             read_u16(unit, 0x14), (int)read_u16(unit, 0x24), read_u8(unit, 0x3B),
             read_i16(unit, 0x3C), read_i16(unit, 0x40), read_i16(unit, 0x42),
             read_i16(unit, 0x44), read_i16(unit, 0x46),
             read_i16(unit, 0x0A), read_i16(unit, 0x0C), name_json,
             read_u16(unit, 0x8E), read_u16(unit, 0x92),
             read_u16(unit, 0x123), read_u16(unit, 0xEC),
             read_u16(unit, 0x04), (unsigned long)read_u32(unit, 0x20),
             read_u16(unit, 0x94), read_i16(unit, 0x3E),
             slots[0], slots[1], slots[2], slots[3], slots[4], slots[5], slots[6]);
    log_json_event("unit", detail);
}

/* flags20: bit0 moving, bit2 action animation, bit8 hit animation, bits9/10
 * animation phase (0x200 is the actively-advancing phase; 0x400 is the
 * post-animation value and can remain set after the action has finished).
 * Bit 0x100 (pending hit animation) is included in the idle test.
 * unit+0x3E was observed non-zero on an otherwise idle soldier (512), so the
 * raw field alone is not a reliable busy flag; rely on flags20 bit8. */
static int unit_anim_idle(void *unit)
{
    uint32_t flags20;

    if (!unit || IsBadReadPtr(unit, 0x134)) return 0;
    flags20 = (uint32_t)read_u32(unit, 0x20);
    if (flags20 & 0x105u) return 0;
    if ((flags20 & 0x600u) == 0x200u) return 0;
    return 1;
}

static int unit_is_idle(void *unit)
{
    /* unit+0x94 is the action state machine and is not a reliable idle test:
     * e.g. 王母 starts N01 with state=5 and flags20=0. Animation bits are the
     * actual "still playing" signal. */
    return unit_anim_idle(unit);
}

static int object_is_unit(void *unit)
{
    return unit && read_u16(unit, 0x14) == 0x3C;
}

static int battle_units_anim_idle(void *battle)
{
    unsigned n, i;

    if (!battle) return 0;
    n = battle_unit_count(battle);
    for (i = 0; i < n; ++i) {
        void *unit = battle_unit_at(battle, i);
        if (!object_is_unit(unit)) continue; /* object, not unit */
        if (unit && !unit_anim_idle(unit)) return 0;
    }
    return 1;
}

static int run_executor(void *unit)
{
    PFN_EXEC_CMD fn = (PFN_EXEC_CMD)((unsigned char *)g_exe_base + SH_EXEC_CMD_RVA);
    return fn(unit);
}

static void select_skill(void *unit, unsigned short skill_index)
{
    PFN_SELECT_SKILL fn =
        (PFN_SELECT_SKILL)((unsigned char *)g_exe_base + SH_SELECT_SKILL_RVA);
    fn(unit, skill_index);
}

static void *get_skill_record(void *unit, unsigned skill_idx)
{
    PFN_GET_SKILL fn =
        (PFN_GET_SKILL)((unsigned char *)g_exe_base + SH_GET_SKILL_RVA);
    unsigned short old_idx;
    void *skill;

    if (!unit || !g_exe_base) return NULL;
    old_idx = (unsigned short)read_u16(unit, 0x92);
    write_u16(unit, 0x92, skill_idx);
    skill = fn(unit);
    write_u16(unit, 0x92, old_idx);
    if (!skill || IsBadReadPtr(skill, 0x11)) return NULL;
    return skill;
}

static int action_turn_ok(void *battle, unsigned ui, void *unit,
                          char *detail, size_t cap)
{
    int active = battle_active_index(battle);
    unsigned team = read_u8(unit, 0x3B);
    unsigned camp = read_u8(battle, 0x18);

    if (active != (int)ui) {
        snprintf(detail, cap, "not active unit (active_index=%d requested=%u)",
                 active, ui);
        return 0;
    }
    if (team != camp) {
        snprintf(detail, cap, "unit team %u != battle camp %u", team, camp);
        return 0;
    }
    return 1;
}

static int unit_axis_distance(void *a, void *b, int *out)
{
    int ax = read_i16(a, 0x0A), ay = read_i16(a, 0x0C), az = read_i16(a, 0x0E);
    int bx = read_i16(b, 0x0A), by = read_i16(b, 0x0C), bz = read_i16(b, 0x0E);
    int dx = bx - ax, dy = by - ay, dz = bz - az;

    if (dx != 0 && dy != 0) return 0;
    *out = abs(dx) + abs(dy) + (abs(dz) >> 6);
    return 1;
}

static int target_range_ok(void *unit, void *target, int min_r, int max_r,
                           char *detail, size_t cap)
{
    int dist;

    if (max_r < min_r) {
        snprintf(detail, cap, "invalid range min=%d max=%d", min_r, max_r);
        return 0;
    }
    if (!unit_axis_distance(unit, target, &dist)) {
        snprintf(detail, cap, "target not on same row/column");
        return 0;
    }
    if (dist < min_r) {
        snprintf(detail, cap, "target too close: distance=%d min=%d", dist, min_r);
        return 0;
    }
    if (dist > max_r) {
        snprintf(detail, cap, "target out of range: distance=%d max=%d", dist, max_r);
        return 0;
    }
    return 1;
}

static int check_skill_target_range(void *unit, void *target, unsigned skill_idx,
                                    char *detail, size_t cap)
{
    void *skill = get_skill_record(unit, skill_idx);
    int min_r, max_r;

    if (!skill) {
        snprintf(detail, cap, "skill %u record unavailable", skill_idx);
        return 0;
    }
    min_r = (int)(signed char)read_u8(skill, 0x0C);
    max_r = (int)(signed char)read_u8(skill, 0x0D) + read_i16(unit, 0x88);
    return target_range_ok(unit, target, min_r, max_r, detail, cap);
}

static int check_move_target(void *unit, int x, int y, char *detail, size_t cap)
{
    int ux, uy, rem, max_move, allowance, dist;

    if (x < 0 || x > 255 || y < 0 || y > 255) {
        snprintf(detail, cap, "coordinates outside 0..255");
        return 0;
    }
    ux = read_i16(unit, 0x0A);
    uy = read_i16(unit, 0x0C);
    rem = read_i16(unit, 0x8C);
    max_move = read_i16(unit, 0x8A);
    allowance = (rem != 0) ? rem : max_move;
    if (allowance < 0) allowance = 0;
    dist = abs(x - ux) + abs(y - uy);
    if (dist > allowance) {
        snprintf(detail, cap, "move out of range: distance=%d allowance=%d",
                 dist, allowance);
        return 0;
    }
    return 1;
}

static int ranged_action_precheck(unsigned ui, int target_idx, unsigned skill_idx,
                                  char *detail, size_t cap)
{
    void *battle = get_battle();
    void *unit, *target;
    unsigned skill_count;

    if (!battle) {
        snprintf(detail, cap, "no battle");
        return 0;
    }
    unit = battle_unit_at(battle, ui);
    if (!object_is_unit(unit)) {
        snprintf(detail, cap, "bad unit index %u", ui);
        return 0;
    }
    if (!action_turn_ok(battle, ui, unit, detail, cap)) return 0;
    skill_count = read_u16(unit, 0x8E);
    if (skill_idx >= skill_count) {
        snprintf(detail, cap, "skill index %u out of range (%u)",
                 skill_idx, skill_count);
        return 0;
    }
    target = (target_idx >= 0) ? battle_unit_at(battle, (unsigned)target_idx) : NULL;
    if (!object_is_unit(target)) {
        snprintf(detail, cap, "bad target index %d", target_idx);
        return 0;
    }
    return check_skill_target_range(unit, target, skill_idx, detail, cap);
}

static int cmd_do_f11(char *detail, size_t cap)
{
    void *script = get_script();
    void *mgr = get_input_mgr();
    PFN_INPUT_ENQUEUE fn;

    if (!script) {
        snprintf(detail, cap, "no level loaded");
        return 0;
    }
    if (!mgr) {
        snprintf(detail, cap, "input manager unavailable");
        return 0;
    }
    fn = (PFN_INPUT_ENQUEUE)((unsigned char *)g_exe_base + SH_INPUT_ENQUEUE_RVA);
    fn(mgr, 0x145);
    snprintf(detail, cap, "code=0x145 level=%u", read_u16(script, 0x0A));
    return 1;
}

static int cmd_do_branch(unsigned slot, char *detail, size_t cap)
{
    void *app = get_app();
    void *script = get_script();
    PFN_BRANCH_LOAD fn;

    if (!app) {
        snprintf(detail, cap, "no app");
        return 0;
    }
    if (!script) {
        snprintf(detail, cap, "no level loaded");
        return 0;
    }
    if (slot >= (unsigned)g_level_limit) {
        snprintf(detail, cap, "slot %u outside level_limit %d", slot, g_level_limit);
        return 0;
    }
    fn = (PFN_BRANCH_LOAD)((unsigned char *)g_exe_base + SH_BRANCH_RVA);
    fn(app, (int)slot);
    snprintf(detail, cap, "original_target=%u level=%u", slot, read_u16(app, 0));
    return 1;
}

static int cmd_do_bgm(unsigned index, char *detail, size_t cap)
{
    PFN_BGM_PLAY fn;

    if (index > 255) {
        snprintf(detail, cap, "index %u outside 0..255", index);
        return 0;
    }
    fn = (PFN_BGM_PLAY)((unsigned char *)g_exe_base + SH_BGM_RVA);
    fn((int)index, 1);
    snprintf(detail, cap, "requested=%u applied=%u", index,
             index > (unsigned)SH_BGM_LAST_INDEX ? (unsigned)SH_BGM_LAST_INDEX : index);
    return 1;
}

static int cmd_do_loadsave(unsigned slot, char *detail, size_t cap)
{
    PFN_LOAD_SAVE fn;
    int ret;

    if (slot > 9) {
        snprintf(detail, cap, "slot %u outside 0..9", slot);
        return 0;
    }
    fn = (PFN_LOAD_SAVE)((unsigned char *)g_exe_base + SH_LOADSAVE_RVA);
    ret = fn((int)slot);
    snprintf(detail, cap, "slot=%u ret=%d", slot, ret);
    return ret == 1;
}

static int cmd_do_select(unsigned ui, char *detail, size_t cap)
{
    void *battle = get_battle();
    void *unit;
    PFN_SET_ACTIVE fn;

    if (!battle) {
        snprintf(detail, cap, "no battle");
        return 0;
    }
    unit = battle_unit_at(battle, ui);
    if (!object_is_unit(unit)) {
        snprintf(detail, cap, "bad unit index %u", ui);
        return 0;
    }
    fn = (PFN_SET_ACTIVE)((unsigned char *)g_exe_base + SH_SET_ACTIVE_RVA);
    fn(battle, unit);
    snprintf(detail, cap, "unit=%u active_index=%d", ui, battle_active_index(battle));
    log_battle_state();
    return 1;
}

static int cmd_do_move(unsigned ui, int x, int y, char *detail, size_t cap)
{
    void *battle = get_battle();
    void *unit;
    unsigned char old_coords[6];
    uint32_t old_target;
    uint16_t old_cmd;
    int rc;

    if (!battle) {
        snprintf(detail, cap, "no battle");
        return 0;
    }
    unit = battle_unit_at(battle, ui);
    if (!object_is_unit(unit)) {
        snprintf(detail, cap, "bad unit index %u", ui);
        return 0;
    }
    if (g_action_checks) {
        if (!action_turn_ok(battle, ui, unit, detail, cap)) return 0;
        if (!check_move_target(unit, x, y, detail, cap)) return 0;
    }
    old_target = (uint32_t)read_u32(battle, 0x3E);
    old_cmd = (uint16_t)read_u16(unit, 0x123);
    memcpy(old_coords, (unsigned char *)battle + 4, sizeof(old_coords));
    write_u16(unit, 0x123, 0);
    write_u32(battle, 0x3E, 0);
    write_u16(battle, 0x04, (unsigned)(uint16_t)x);
    write_u16(battle, 0x06, (unsigned)(uint16_t)y);
    write_u16(battle, 0x08, 0);
    rc = run_executor(unit);
    write_u16(unit, 0x123, old_cmd);
    write_u32(battle, 0x3E, old_target);
    memcpy((unsigned char *)battle + 4, old_coords, sizeof(old_coords));
    snprintf(detail, cap, "unit=%u x=%d y=%d rc=%d", ui, x, y, rc);
    return 1;
}

static int cmd_do_teleport(unsigned ui, int x, int y, char *detail, size_t cap)
{
    void *battle = get_battle();
    void *unit;

    if (!battle) {
        snprintf(detail, cap, "no battle");
        return 0;
    }
    unit = battle_unit_at(battle, ui);
    if (!object_is_unit(unit)) {
        snprintf(detail, cap, "bad unit index %u", ui);
        return 0;
    }
    if (x < 0 || x > 255 || y < 0 || y > 255) {
        snprintf(detail, cap, "coordinates outside 0..255");
        return 0;
    }
    write_u16(unit, 0x0A, (unsigned)x);
    write_u16(unit, 0x0C, (unsigned)y);
    snprintf(detail, cap, "unit=%u x=%d y=%d", ui, x, y);
    return 1;
}

static int cmd_do_targeted(unsigned ui, int target_idx, const char *kind,
                           char *detail, size_t cap)
{
    void *battle = get_battle();
    void *unit, *target;
    unsigned char old_coords[6];
    uint32_t old_target;
    uint16_t old_cmd;
    int rc;

    if (!battle) {
        snprintf(detail, cap, "no battle");
        return 0;
    }
    unit = battle_unit_at(battle, ui);
    if (!object_is_unit(unit)) {
        snprintf(detail, cap, "bad unit index %u", ui);
        return 0;
    }
    target = (target_idx >= 0) ? battle_unit_at(battle, (unsigned)target_idx) : NULL;
    if (!object_is_unit(target)) {
        snprintf(detail, cap, "bad target index %d", target_idx);
        return 0;
    }
    old_target = (uint32_t)read_u32(battle, 0x3E);
    old_cmd = (uint16_t)read_u16(unit, 0x123);
    memcpy(old_coords, (unsigned char *)battle + 4, sizeof(old_coords));
    write_u16(unit, 0x123, 1);
    write_u16(battle, 0x04, (unsigned)(uint16_t)read_i16(target, 0x0A));
    write_u16(battle, 0x06, (unsigned)(uint16_t)read_i16(target, 0x0C));
    write_u16(battle, 0x08, (unsigned)(uint16_t)read_i16(target, 0x0E));
    write_u32(battle, 0x3E, (unsigned)(uintptr_t)target);
    rc = run_executor(unit);
    memcpy((unsigned char *)battle + 4, old_coords, sizeof(old_coords));
    write_u16(unit, 0x123, old_cmd);
    write_u32(battle, 0x3E, old_target);
    snprintf(detail, cap, "kind=%s unit=%u target=%d rc=%d", kind, ui, target_idx, rc);
    return 1;
}

static int cmd_do_attack(unsigned ui, int target_idx, char *detail, size_t cap)
{
    if (g_action_checks) {
        void *battle;
        void *unit;

        if (!ranged_action_precheck(ui, target_idx, 0, detail, cap)) return 0;
        battle = get_battle();
        unit = battle ? battle_unit_at(battle, ui) : NULL;
        if (!object_is_unit(unit)) {
            snprintf(detail, cap, "bad unit index %u", ui);
            return 0;
        }
        select_skill(unit, 0);
    }
    return cmd_do_targeted(ui, target_idx, "attack", detail, cap);
}

static int cmd_do_skill(unsigned ui, int skill_idx, int target_idx,
                        char *detail, size_t cap)
{
    void *battle = get_battle();
    void *unit;
    unsigned skill_count;

    if (!battle) {
        snprintf(detail, cap, "no battle");
        return 0;
    }
    unit = battle_unit_at(battle, ui);
    if (!object_is_unit(unit)) {
        snprintf(detail, cap, "bad unit index %u", ui);
        return 0;
    }
    skill_count = read_u16(unit, 0x8E);
    if (skill_idx < 0 || (unsigned)skill_idx >= skill_count) {
        snprintf(detail, cap, "skill index %d out of range (%u)", skill_idx, skill_count);
        return 0;
    }
    if (g_action_checks) {
        if (!ranged_action_precheck(ui, target_idx, (unsigned)skill_idx, detail, cap))
            return 0;
    }
    select_skill(unit, (unsigned short)skill_idx);
    return cmd_do_targeted(ui, target_idx, "skill", detail, cap);
}

static int cmd_do_item(unsigned ui, int target_idx, int slot,
                       char *detail, size_t cap)
{
    void *battle = get_battle();
    void *unit, *target;
    uint32_t old_target;
    uint16_t old_cmd, old_slot;
    unsigned item_id;
    int rc;

    if (!battle) {
        snprintf(detail, cap, "no battle");
        return 0;
    }
    unit = battle_unit_at(battle, ui);
    if (!object_is_unit(unit)) {
        snprintf(detail, cap, "bad unit index %u", ui);
        return 0;
    }
    target = (target_idx >= 0) ? battle_unit_at(battle, (unsigned)target_idx) : NULL;
    if (!object_is_unit(target)) {
        snprintf(detail, cap, "bad target index %d", target_idx);
        return 0;
    }
    if (g_action_checks) {
        if (!action_turn_ok(battle, ui, unit, detail, cap)) return 0;
        if (!target_range_ok(unit, target, 0, 1, detail, cap)) return 0;
    }
    if (slot < 0 || slot >= 7) {
        snprintf(detail, cap, "slot %d out of range", slot);
        return 0;
    }
    item_id = read_u16(unit, 0xA6 + (unsigned)slot * 10);
    if (!item_id) {
        snprintf(detail, cap, "unit %u slot %d is empty", ui, slot);
        return 0;
    }
    old_target = (uint32_t)read_u32(battle, 0x3E);
    old_cmd = (uint16_t)read_u16(unit, 0x123);
    old_slot = (uint16_t)read_u16(unit, 0xEC);
    write_u16(unit, 0x123, 7);
    write_u16(unit, 0xEC, (unsigned)slot);
    write_u32(battle, 0x3E, (unsigned)(uintptr_t)target);
    rc = run_executor(unit);
    write_u16(unit, 0x123, old_cmd);
    write_u16(unit, 0xEC, old_slot);
    write_u32(battle, 0x3E, old_target);
    snprintf(detail, cap, "unit=%u target=%d slot=%d item=%u rc=%d",
             ui, target_idx, slot, item_id, rc);
    return 1;
}

static int cmd_do_useitem(unsigned user_ui, int target_idx, int item_id,
                          char *detail, size_t cap)
{
    void *battle = get_battle();
    void *user, *target;
    PFN_ITEM_EFFECT fn;
    int rc;

    if (!battle) {
        snprintf(detail, cap, "no battle");
        return 0;
    }
    user = battle_unit_at(battle, user_ui);
    target = (target_idx >= 0) ? battle_unit_at(battle, (unsigned)target_idx) : NULL;
    if (!object_is_unit(user) || !object_is_unit(target)) {
        snprintf(detail, cap, "bad unit/target index %u/%d", user_ui, target_idx);
        return 0;
    }
    if (item_id < 0 || item_id >= 200) {
        snprintf(detail, cap, "item %d out of range (0..199)", item_id);
        return 0;
    }
    fn = (PFN_ITEM_EFFECT)((unsigned char *)g_exe_base + SH_ITEM_RVA);
    rc = fn(target, user, (short)item_id);
    snprintf(detail, cap, "unit=%u target=%d item=%d rc=%d",
             user_ui, target_idx, item_id, rc);
    return 1;
}

static void log_command_begin(const char *line)
{
    char esc[1024];
    char detail[1400];

    json_escape(line, esc, sizeof(esc));
    snprintf(detail, sizeof(detail), "\"line\":\"%s\"", esc);
    log_json_event("command", detail);
}

static void log_command_result(const char *cmd, int ok, const char *detail)
{
    char cmd_esc[96];
    char detail_esc[768];
    char body[1100];

    json_escape(cmd, cmd_esc, sizeof(cmd_esc));
    json_escape(detail ? detail : "", detail_esc, sizeof(detail_esc));
    snprintf(body, sizeof(body), "\"cmd\":\"%s\",\"ok\":%d,\"detail\":\"%s\"",
             cmd_esc, ok, detail_esc);
    log_json_event("command_result", body);
}

typedef struct {
    const char *name;
    int gx;
    int gy;
    int right_click;
} SH_BUTTON_ALIAS;

/* Screen-specific aliases verified from screenshots/existing tests. Coordinates
 * are game-space 640x480; they are not a complete UI button map. */
static const SH_BUTTON_ALIAS g_button_aliases[] = {
    {"title_newgame", 320, 199, 0},
    {"title_load", 320, 279, 0},
    {"title_exit", 320, 359, 0},
    {"char_name", 325, 245, 0},
    {"char_confirm", 380, 422, 0},
    {"char_cancel", 535, 422, 0},
    {"dialog_close", 320, 300, 1},
    /* Level/town menu (F11 from N01 in the current build); see
     * FUN_00418A40 / id 0..4,0x0B,0x0A. Centers are 64,40+50*i. */
    {"shop_hotel", 64, 40, 0},
    {"shop_weapon", 64, 90, 0},
    {"shop_blacksmith", 64, 140, 0},
    {"shop_medicine", 64, 190, 0},
    {"shop_pawn", 64, 240, 0},
    {"system_options", 64, 290, 0},
    {"level_leave", 64, 340, 0},
    /* Shop submenu aliases are dynamic (hotel/weapon/blacksmith/medicine/pawn
     * have different item lists and y positions); see shop_menu_alias(). */
    /* System options window buttons (above coordinates at 2x scale). */
    {"system_save", 320, 126, 0},
    {"system_load", 320, 170, 0},
    {"system_music", 320, 214, 0},
    {"system_sound", 320, 258, 0},
    {"system_enemy_action", 320, 302, 0},
    {"system_exit", 320, 346, 0},
};

/* Command ring (vtable 0x43b980; setup FUN_00412fc0). Label table at
 * 0x443900 maps id -> Big5 label; FUN_00409540 receives ids other than the
 * two subwindow ids (4/5). Canonical names are ASCII; labels in docs:
 *   0 move (移動), 1 attack (普通攻擊), 2 special (特殊攻擊),
 *   3 defend (防御), 4 items (物品管理), 5 status (人物資料), 6 rest (休息). */
typedef struct {
    const char *name;
    int id;
} SH_RING_ALIAS;

static const char *const g_ring_button_names[7] = {
    "move", "attack", "special", "defend", "items", "status", "rest"
};

static const SH_RING_ALIAS g_ring_aliases[] = {
    {"move", 0}, {"attack", 1}, {"normal", 1},
    {"special", 2}, {"skill", 2}, {"defend", 3}, {"guard", 3},
    {"items", 4}, {"item", 4}, {"status", 5}, {"info", 5},
    {"rest", 6}, {"end", 6}
};

static void *get_ui_manager(void)
{
    void *mgr;

    if (!g_exe_base) return NULL;
    mgr = (void *)(uintptr_t)read_u32((const void *)g_exe_base, SH_UI_MGR_RVA);
    if (!mgr || IsBadReadPtr(mgr, 0x30)) return NULL;
    return mgr;
}

static void *find_visible_in_manager(void *mgr, unsigned vtable_rva)
{
    void *found = NULL;
    void *array;
    unsigned count, i;
    unsigned want_vtable;

    if (!mgr || IsBadReadPtr(mgr, 0x30)) return NULL;
    count = read_u16(mgr, 0x2B);
    array = (void *)(uintptr_t)read_u32(mgr, 0x27);
    if (!array || count == 0 || count > 512 || IsBadReadPtr(array, count * 4))
        return NULL;
    want_vtable = (unsigned)((uintptr_t)g_exe_base + vtable_rva);
    for (i = 0; i < count; ++i) {
        void *ctrl = (void *)(uintptr_t)read_u32(array, i * 4);
        if (!ctrl || IsBadReadPtr(ctrl, 0x38)) continue;
        if (read_u32(ctrl, 0) != want_vtable) continue;
        if (!read_u8(ctrl, 0x26)) continue;
        found = ctrl; /* topmost (latest registered) visible control */
    }
    return found;
}

static void *find_visible_ui_control(unsigned vtable_rva)
{
    return find_visible_in_manager(get_ui_manager(), vtable_rva);
}

static void *find_visible_ring(void)
{
    return find_visible_ui_control(SH_RING_VTABLE_RVA);
}

static void append_child_controls(char *detail, size_t cap, size_t *used,
                                  unsigned *total, const char *group,
                                  void *mgr, unsigned submenu, int main_menu)
{
    void *array = NULL;
    unsigned count = 0, i;

    if (!child_manager_children(mgr, &array, &count)) return;
    for (i = 0; i < count && *total < 24; ++i) {
        void *child = (void *)(uintptr_t)read_u32(array, i * 4);
        void *base;
        unsigned id;
        int bx = 0, by = 0, x1, y1, x2, y2, w, h;
        const char *name;

        if (!child || IsBadReadPtr(child, 0x26)) continue;
        if (!read_u8(child, 0x24)) continue;
        id = read_u16(child, 0x21);
        base = (void *)(uintptr_t)read_u32(child, 0);
        if (base && !IsBadReadPtr(base, 8)) {
            bx = read_i16(base, 4);
            by = read_i16(base, 6);
        }
        x1 = (int)read_i16(child, 0x10) + bx;
        y1 = (int)read_i16(child, 0x12) + by;
        x2 = (int)read_i16(child, 0x14) + bx;
        y2 = (int)read_i16(child, 0x16) + by;
        w = x2 - x1 + 1;
        h = y2 - y1 + 1;
        if (main_menu)
            name = level_button_name(0xFFFFu, (int)id);
        else if (submenu != 0xFFFFu)
            name = level_button_name(submenu, (int)id);
        else
            name = "over_button";
        if (*used + 256 >= cap) break;
        if (*total > 0) {
            detail[*used] = ',';
            detail[*used + 1] = '\0';
            *used += 1;
        }
        *used += (size_t)snprintf(detail + *used, cap - *used,
                                  "{\"group\":\"%s\",\"ptr\":\"0x%08lX\","
                                  "\"id\":%u,\"x\":%d,\"y\":%d,\"w\":%d,"
                                  "\"h\":%d,\"name\":\"%s\"}",
                                  group, (unsigned long)(uintptr_t)child, id,
                                  x1, y1, w, h, name);
        ++*total;
    }
}

/* Diagnostic view for menu automation: visible root controls plus the child
 * buttons owned by the current level menu. */
static void log_ui_state(void)
{
    char detail[4096];
    size_t used = 0;
    unsigned total = 0, i;
    void *level = find_visible_ui_control(SH_LEVEL_VTABLE_RVA);
    void *over = level ? (void *)(uintptr_t)read_u32(level, 0x2C) : NULL;
    void *root = get_ui_manager();
    void *array;
    unsigned count;

    used += (size_t)snprintf(detail + used, sizeof(detail) - used,
                             "\"ok\":1,\"controls\":[");
    if (root && !IsBadReadPtr(root, 0x30)) {
        count = read_u16(root, 0x2B);
        array = (void *)(uintptr_t)read_u32(root, 0x27);
        if (array && count > 0 && count <= 512 &&
            !IsBadReadPtr(array, count * 4)) {
            for (i = 0; i < count && total < 24; ++i) {
                void *ctrl = (void *)(uintptr_t)read_u32(array, i * 4);
                unsigned vtable;

                if (!ctrl || IsBadReadPtr(ctrl, 0x38)) continue;
                if (!read_u8(ctrl, 0x26)) continue;
                vtable = read_u32(ctrl, 0);
                if (total > 0) {
                    if (used + 2 >= sizeof(detail)) break;
                    detail[used++] = ',';
                    detail[used] = '\0';
                }
                used += (size_t)snprintf(detail + used, sizeof(detail) - used,
                                         "{\"group\":\"root\",\"ptr\":\"0x%08lX\","
                                         "\"vtable\":\"0x%08lX\",\"name\":\"%s\"}",
                                         (unsigned long)(uintptr_t)ctrl,
                                         (unsigned long)vtable,
                                         ui_window_name(vtable));
                ++total;
                if (used + 128 >= sizeof(detail)) break;
            }
        }
    }
    if (level) {
        unsigned submenu = read_u16(level, 0x4A);
        if (submenu == 0xFFFFu)
            append_child_controls(detail, sizeof(detail), &used, &total,
                                  "level_main",
                                  (void *)(uintptr_t)read_u32(level, 0x28),
                                  0xFFFFu, 1);
        else
            append_child_controls(detail, sizeof(detail), &used, &total,
                                  "level_sub",
                                  (void *)(uintptr_t)read_u32(level, 0x4C),
                                  submenu, 0);
    }
    if (over) {
        append_child_controls(detail, sizeof(detail), &used, &total,
                              "over_child",
                              (void *)(uintptr_t)read_u32(over, 0x28),
                              0xFFFFu, 0);
    }
    if (used + 16 < sizeof(detail)) {
        used += (size_t)snprintf(detail + used, sizeof(detail) - used, "]");
    }
    log_json_event("ui_state", detail);
}

static int is_shop_menu_alias(const char *name)
{
    static const char *const names[] = {
        "hotel_talk", "hotel_buy", "hotel_items", "hotel_leave",
        "shop_buy", "shop_items", "shop_leave",
        "blacksmith_forge", "pawn_trade"
    };
    unsigned i;

    for (i = 0; i < sizeof(names) / sizeof(names[0]); ++i) {
        if (!_stricmp(name, names[i])) return 1;
    }
    return 0;
}

static int shop_menu_alias(const char *name, char *detail, size_t cap)
{
    void *level = find_visible_ui_control(SH_LEVEL_VTABLE_RVA);
    void *over;
    unsigned submenu;
    int gy = -1;
    int need = -1;

    if (!level) {
        snprintf(detail, cap, "name=%s no level object", name);
        return 0;
    }
    submenu = read_u16(level, 0x4A);
    over = (void *)(uintptr_t)read_u32(level, 0x2C);
    if (over) {
        snprintf(detail, cap, "name=%s level window open", name);
        return 0;
    }
    if (!_stricmp(name, "hotel_talk")) { need = 0; gy = 40; }
    else if (!_stricmp(name, "hotel_buy")) { need = 0; gy = 90; }
    else if (!_stricmp(name, "hotel_items")) { need = 0; gy = 140; }
    else if (!_stricmp(name, "hotel_leave")) { need = 0; gy = 190; }
    else if (!_stricmp(name, "blacksmith_forge")) { need = 2; gy = 40; }
    else if (!_stricmp(name, "pawn_trade")) { need = 4; gy = 40; }
    else if (!_stricmp(name, "shop_buy")) {
        if (submenu == 0 || submenu == 4) gy = 90;
        else if (submenu == 1 || submenu == 3) gy = 40;
        else if (submenu == 2) {
            snprintf(detail, cap, "name=%s blacksmith submenu has no buy", name);
            return 0;
        }
    } else if (!_stricmp(name, "shop_items")) {
        if (submenu == 0 || submenu == 4) gy = 140;
        else if (submenu >= 1 && submenu <= 3) gy = 90;
    } else if (!_stricmp(name, "shop_leave")) {
        if (submenu == 0 || submenu == 4) gy = 190;
        else if (submenu >= 1 && submenu <= 3) gy = 140;
    }
    if (need >= 0 && (int)submenu != need) {
        snprintf(detail, cap, "name=%s needs mode=%s current=%s",
                 name, shop_mode_name((unsigned)need), shop_mode_name(submenu));
        return 0;
    }
    if (gy < 0) {
        snprintf(detail, cap, "name=%s not in shop submenu (current=%s)",
                 name, shop_mode_name(submenu));
        return 0;
    }
    if (!g_shim_click) {
        snprintf(detail, cap, "name=%s shim input bridge unavailable", name);
        return 0;
    }
    g_shim_click(64, gy);
    snprintf(detail, cap, "name=%s gx=64 gy=%d click=left mode=%s",
             name, gy, shop_mode_name(submenu));
    return 1;
}

static int command_ring_ready(void)
{
    void *ring = find_visible_ring();
    void *owner;

    if (!ring) return 0;
    if (read_u32(ring, 0x2C) != 0) return 0; /* subwindow consumes input */
    owner = (void *)(uintptr_t)read_u32(ring, 0x34);
    return object_is_unit(owner);
}

static int ring_button_id(const char *name)
{
    unsigned i;

    if (!name || !name[0]) return -1;
    if (name[0] >= '0' && name[0] <= '6' && name[1] == 0)
        return name[0] - '0';
    for (i = 0; i < sizeof(g_ring_aliases) / sizeof(g_ring_aliases[0]); ++i) {
        if (!_stricmp(name, g_ring_aliases[i].name))
            return g_ring_aliases[i].id;
    }
    return -1;
}

static int ring_button_center(void *ring, int id, int *gx, int *gy,
                              int *fw_out, int *fh_out, char *why, size_t cap)
{
    PFN_GET_FRAME get_frame;
    void *frame;
    int rx, ry, rw, rh, s1, s2, fw, fh, bx, by, cx, cy;

    if (!ring || id < 0 || id > 6) {
        snprintf(why, cap, "bad ring button id %d", id);
        return 0;
    }
    get_frame = (PFN_GET_FRAME)((unsigned char *)g_exe_base + SH_GET_FRAME_RVA);
    frame = get_frame((void *)((unsigned char *)g_exe_base + SH_PANEL_MGR_RVA),
                      id, 0);
    if (!frame || IsBadReadPtr(frame, 0x0A)) {
        snprintf(why, cap, "panel frame %d unavailable", id);
        return 0;
    }
    fw = (int)read_u16(frame, 6);
    fh = (int)read_u16(frame, 8);
    if (fw <= 0 || fh <= 0 || fw > 256 || fh > 256) {
        snprintf(why, cap, "bad panel frame size %dx%d", fw, fh);
        return 0;
    }
    rx = read_i16(ring, 0x04);
    ry = read_i16(ring, 0x06);
    rw = read_i16(ring, 0x0C);
    rh = read_i16(ring, 0x0E);
    if (rw <= 0 || rh <= 0) {
        snprintf(why, cap, "bad ring geometry %dx%d", rw, rh);
        return 0;
    }
    s1 = rw / 2;
    s2 = rh / 2;
    switch (id) {
    case 0: bx = s1 - fw / 2; by = s2 - fh / 2; break;
    case 1: bx = s1 - 2 * fw; by = s2 - (3 * fh) / 2; break;
    case 2: bx = s1 + fw; by = s2 - (3 * fh) / 2; break;
    case 3: bx = s1 - fw / 2; by = s2 - 2 * fh; break;
    case 4: bx = s1 - 2 * fw; by = s2 + fh / 2; break;
    case 5: bx = s1 + fw; by = s2 + fh / 2; break;
    default: bx = s1 - fw / 2; by = s2 + fh; break;
    }
    cx = rx + bx + fw / 2;
    cy = ry + by + fh / 2;
    if (cx < 0 || cx > 639 || cy < 0 || cy > 479) {
        snprintf(why, cap, "ring center outside screen (%d,%d)", cx, cy);
        return 0;
    }
    if (gx) *gx = cx;
    if (gy) *gy = cy;
    if (fw_out) *fw_out = fw;
    if (fh_out) *fh_out = fh;
    return 1;
}

static int cmd_do_ring(int id, char *detail, size_t cap)
{
    void *ring = find_visible_ring();
    void *owner;
    int gx, gy, fw, fh;
    char why[128];

    if (!ring) {
        snprintf(detail, cap, "ring menu not open");
        return 0;
    }
    if (read_u32(ring, 0x2C) != 0) {
        snprintf(detail, cap, "ring subwindow open; close it first");
        return 0;
    }
    owner = (void *)(uintptr_t)read_u32(ring, 0x34);
    if (!object_is_unit(owner)) {
        snprintf(detail, cap, "ring owner is not a unit");
        return 0;
    }
    if (!g_shim_click) {
        snprintf(detail, cap, "shim input bridge unavailable");
        return 0;
    }
    if (!ring_button_center(ring, id, &gx, &gy, &fw, &fh, why, sizeof(why))) {
        snprintf(detail, cap, "%s", why);
        return 0;
    }
    g_shim_click(gx, gy);
    snprintf(detail, cap, "name=%s id=%d gx=%d gy=%d ring=0x%08lX frame=%dx%d",
             g_ring_button_names[id], id, gx, gy,
             (unsigned long)(uintptr_t)ring, fw, fh);
    return 1;
}

static void clear_command_wait(void)
{
    g_cmd_waiting = 0;
    g_cmd_wait_condition = 0;
    g_cmd_wait_arg = 0;
    g_cmd_wait_timeout = 0;
}

static void start_condition_wait(const char *cmd, int condition, unsigned arg,
                                 int timeout_ms)
{
    DWORD now = GetTickCount();

    g_cmd_waiting = 1;
    g_cmd_wait_condition = condition;
    g_cmd_wait_arg = arg;
    g_cmd_wait_timeout = timeout_ms;
    g_cmd_wait_started = now;
    g_cmd_wait_until = (timeout_ms > 0) ? now + (DWORD)timeout_ms : 0;
    snprintf(g_cmd_wait_cmd, sizeof(g_cmd_wait_cmd), "%s", cmd);
}

static int command_wait_met(void)
{
    void *battle;
    void *unit;

    if (g_cmd_wait_condition == 1) {
        battle = get_battle();
        return battle && read_u8(battle, 0x18) == g_cmd_wait_arg;
    }
    if (g_cmd_wait_condition == 2) {
        battle = get_battle();
        unit = battle ? battle_unit_at(battle, g_cmd_wait_arg) : NULL;
        return unit && unit_is_idle(unit);
    }
    if (g_cmd_wait_condition == 3) {
        battle = get_battle();
        return battle && battle_units_anim_idle(battle);
    }
    if (g_cmd_wait_condition == 4) {
        return command_ring_ready();
    }
    return 0;
}

static void execute_command_line(char *line)
{
    char cmd[64];
    char detail[512];
    int a, b, c;

    if (sscanf(line, "%63s", cmd) != 1) return;
    if (!_stricmp(cmd, "click")) {
        if (sscanf(line, "%*63s %d %d", &a, &b) != 2) {
            log_command_result(cmd, 0, "usage: click <gx> <gy>");
            return;
        }
        if (a < 0 || a > 639 || b < 0 || b > 479) {
            log_command_result(cmd, 0, "coordinates outside 640x480");
            return;
        }
        if (!g_shim_click) {
            log_command_result(cmd, 0, "shim input bridge unavailable");
            return;
        }
        g_shim_click(a, b);
        snprintf(detail, sizeof(detail), "gx=%d gy=%d", a, b);
        log_command_result(cmd, 1, detail);
    } else if (!_stricmp(cmd, "rclick")) {
        if (sscanf(line, "%*63s %d %d", &a, &b) != 2) {
            log_command_result(cmd, 0, "usage: rclick <gx> <gy>");
            return;
        }
        if (a < 0 || a > 639 || b < 0 || b > 479) {
            log_command_result(cmd, 0, "coordinates outside 640x480");
            return;
        }
        if (!g_shim_rclick) {
            log_command_result(cmd, 0, "shim input bridge unavailable");
            return;
        }
        g_shim_rclick(a, b);
        snprintf(detail, sizeof(detail), "gx=%d gy=%d", a, b);
        log_command_result(cmd, 1, detail);
    } else if (!_stricmp(cmd, "f11")) {
        if (cmd_do_f11(detail, sizeof(detail)))
            log_command_result(cmd, 1, detail);
        else
            log_command_result(cmd, 0, detail);
    } else if (!_stricmp(cmd, "branch")) {
        if (sscanf(line, "%*63s %d", &a) != 1) {
            log_command_result(cmd, 0, "usage: branch <slot>");
            return;
        }
        if (a < 0 || (unsigned)a >= (unsigned)g_level_limit) {
            log_command_result(cmd, 0, "branch target outside level_limit");
            return;
        }
        if (cmd_do_branch((unsigned)a, detail, sizeof(detail)))
            log_command_result(cmd, 1, detail);
        else
            log_command_result(cmd, 0, detail);
    } else if (!_stricmp(cmd, "bgm")) {
        if (sscanf(line, "%*63s %d", &a) != 1) {
            log_command_result(cmd, 0, "usage: bgm <index>");
            return;
        }
        if (a < 0) {
            log_command_result(cmd, 0, "bgm index must be >= 0");
            return;
        }
        if (cmd_do_bgm((unsigned)a, detail, sizeof(detail)))
            log_command_result(cmd, 1, detail);
        else
            log_command_result(cmd, 0, detail);
    } else if (!_stricmp(cmd, "flowset")) {
        char key[SH_FLOW_VAR_NAME];
        char value[SH_FLOW_VAR_VALUE];
        if (sscanf(line, "%*63s %31s %47s", key, value) != 2) {
            log_command_result(cmd, 0, "usage: flowset <name> <value>");
            return;
        }
        flow_var_set(key, value);
        snprintf(detail, sizeof(detail), "name=%s value=%s", key, value);
        log_command_result(cmd, 1, detail);
    } else if (!_stricmp(cmd, "loadsave")) {
        if (sscanf(line, "%*63s %d", &a) != 1) {
            log_command_result(cmd, 0, "usage: loadsave <slot>");
            return;
        }
        if (a < 0 || a > 9) {
            log_command_result(cmd, 0, "save slot outside 0..9");
            return;
        }
        if (cmd_do_loadsave((unsigned)a, detail, sizeof(detail)))
            log_command_result(cmd, 1, detail);
        else
            log_command_result(cmd, 0, detail);
    } else if (!_stricmp(cmd, "button")) {
        char name[64];
        const SH_BUTTON_ALIAS *hit = NULL;
        unsigned i;

        if (sscanf(line, "%*63s %63s", name) != 1) {
            log_command_result(cmd, 0, "usage: button <alias>");
            return;
        }
        if (is_shop_menu_alias(name)) {
            int ok = shop_menu_alias(name, detail, sizeof(detail));
            log_command_result(cmd, ok, detail);
            return;
        }
        for (i = 0; i < sizeof(g_button_aliases) / sizeof(g_button_aliases[0]); ++i) {
            if (!_stricmp(name, g_button_aliases[i].name)) {
                hit = &g_button_aliases[i];
                break;
            }
        }
        if (!hit) {
            log_command_result(cmd, 0, "unknown button alias");
            return;
        }
        if (hit->right_click) {
            if (!g_shim_rclick) {
                log_command_result(cmd, 0, "shim input bridge unavailable");
                return;
            }
            g_shim_rclick(hit->gx, hit->gy);
        } else {
            if (!g_shim_click) {
                log_command_result(cmd, 0, "shim input bridge unavailable");
                return;
            }
            g_shim_click(hit->gx, hit->gy);
        }
        snprintf(detail, sizeof(detail), "name=%s gx=%d gy=%d click=%s",
                 hit->name, hit->gx, hit->gy, hit->right_click ? "right" : "left");
        log_command_result(cmd, 1, detail);
    } else if (!_stricmp(cmd, "ring")) {
        char name[64];
        int id;

        if (sscanf(line, "%*63s %63s", name) != 1) {
            log_command_result(cmd, 0,
                               "usage: ring <move|attack|special|defend|items|status|rest|0..6>");
            return;
        }
        id = ring_button_id(name);
        if (id < 0) {
            log_command_result(cmd, 0, "unknown ring button");
            return;
        }
        if (!cmd_do_ring(id, detail, sizeof(detail)))
            log_command_result(cmd, 0, detail);
        else
            log_command_result(cmd, 1, detail);
    } else if (!_stricmp(cmd, "char")) {
        if (sscanf(line, "%*63s %d", &a) != 1 || a < 0 || a > 255) {
            log_command_result(cmd, 0, "usage: char <0..255>");
            return;
        }
        if (!g_shim_char) {
            log_command_result(cmd, 0, "shim input bridge unavailable");
            return;
        }
        g_shim_char(a);
        snprintf(detail, sizeof(detail), "code=%d", a);
        log_command_result(cmd, 1, detail);
    } else if (!_stricmp(cmd, "select")) {
        if (sscanf(line, "%*63s %d", &a) != 1) {
            log_command_result(cmd, 0, "usage: select <unit>");
            return;
        }
        if (!cmd_do_select((unsigned)a, detail, sizeof(detail)))
            log_command_result(cmd, 0, detail);
        else
            log_command_result(cmd, 1, detail);
    } else if (!_stricmp(cmd, "wait")) {
        if (sscanf(line, "%*63s %d", &a) != 1 || a < 0 || a > 600000) {
            log_command_result(cmd, 0, "usage: wait <0..600000 ms>");
            return;
        }
        g_cmd_waiting = a > 0 ? 1 : 0;
        g_cmd_wait_condition = 0;
        g_cmd_wait_until = GetTickCount() + (DWORD)a;
        snprintf(detail, sizeof(detail), "ms=%d", a);
        log_command_result(cmd, 1, detail);
    } else if (!_stricmp(cmd, "waitcamp")) {
        int timeout = 10000;
        int n;

        b = 0;
        n = sscanf(line, "%*63s %d %d", &a, &b);
        if (n < 1 || a < 0 || a > 2) {
            log_command_result(cmd, 0, "usage: waitcamp <0..2> [timeout_ms]");
            return;
        }
        if (n >= 2) {
            if (b < 0 || b > 600000) {
                log_command_result(cmd, 0, "timeout must be 0..600000 ms");
                return;
            }
            timeout = b;
        }
        start_condition_wait(cmd, 1, (unsigned)a, timeout);
    } else if (!_stricmp(cmd, "waitidle")) {
        char arg[32];
        int timeout = 10000;
        int n, all = 0;
        void *battle = get_battle();

        b = 0;
        n = sscanf(line, "%*63s %31s %d", arg, &b);
        if (n < 1) {
            log_command_result(cmd, 0, "usage: waitidle <unit|all> [timeout_ms]");
            return;
        }
        if (n >= 2) {
            if (b < 0 || b > 600000) {
                log_command_result(cmd, 0, "timeout must be 0..600000 ms");
                return;
            }
            timeout = b;
        }
        if (!_stricmp(arg, "all")) {
            all = 1;
            a = 0;
        } else if (sscanf(arg, "%d", &a) != 1 || a < 0 || a > 512) {
            log_command_result(cmd, 0, "usage: waitidle <unit|all> [timeout_ms]");
            return;
        }
        if (!battle) {
            log_command_result(cmd, 0, "no battle");
            return;
        }
        if (!all) {
            void *unit = battle_unit_at(battle, (unsigned)a);
            if (!object_is_unit(unit)) {
                log_command_result(cmd, 0, "bad unit index");
                return;
            }
        }
        start_condition_wait(cmd, all ? 3 : 2, (unsigned)a, timeout);
    } else if (!_stricmp(cmd, "waitring")) {
        int timeout = 10000;
        int n;

        b = 0;
        n = sscanf(line, "%*63s %d", &b);
        if (n >= 1) {
            if (b < 0 || b > 600000) {
                log_command_result(cmd, 0, "timeout must be 0..600000 ms");
                return;
            }
            timeout = b;
        }
        start_condition_wait(cmd, 4, 0, timeout);
    } else if (!_stricmp(cmd, "state")) {
        log_battle_state();
        log_command_result(cmd, 1, "logged battle_state");
    } else if (!_stricmp(cmd, "menu")) {
        log_menu_state();
        log_command_result(cmd, 1, "logged menu_state");
    } else if (!_stricmp(cmd, "config")) {
        log_config_state();
        log_command_result(cmd, 1, "logged config_state");
    } else if (!_stricmp(cmd, "ui")) {
        log_ui_state();
        log_command_result(cmd, 1, "logged ui_state");
    } else if (!_stricmp(cmd, "unit")) {
        void *battle = get_battle();
        if (sscanf(line, "%*63s %d", &a) != 1) {
            log_command_result(cmd, 0, "usage: unit <index>");
            return;
        }
        if (!battle) {
            log_command_result(cmd, 0, "no battle");
            return;
        }
        log_unit_state(battle, (unsigned)a);
        snprintf(detail, sizeof(detail), "index=%d", a);
        log_command_result(cmd, 1, detail);
    } else if (!_stricmp(cmd, "units")) {
        void *battle = get_battle();
        if (battle) {
            unsigned n = battle_unit_count(battle), i;
            log_battle_state();
            for (i = 0; i < n; ++i) log_unit_state(battle, i);
            snprintf(detail, sizeof(detail), "count=%u", n);
            log_command_result(cmd, 1, detail);
        } else {
            log_command_result(cmd, 0, "no battle");
        }
    } else if (!_stricmp(cmd, "move")) {
        if (sscanf(line, "%*63s %d %d %d", &a, &b, &c) != 3) {
            log_command_result(cmd, 0, "usage: move <unit> <x> <y>");
            return;
        }
        if (!cmd_do_move((unsigned)a, b, c, detail, sizeof(detail)))
            log_command_result(cmd, 0, detail);
        else
            log_command_result(cmd, 1, detail);
    } else if (!_stricmp(cmd, "teleport")) {
        if (sscanf(line, "%*63s %d %d %d", &a, &b, &c) != 3) {
            log_command_result(cmd, 0, "usage: teleport <unit> <x> <y>");
            return;
        }
        if (!cmd_do_teleport((unsigned)a, b, c, detail, sizeof(detail)))
            log_command_result(cmd, 0, detail);
        else
            log_command_result(cmd, 1, detail);
    } else if (!_stricmp(cmd, "attack")) {
        if (sscanf(line, "%*63s %d %d", &a, &b) != 2) {
            log_command_result(cmd, 0, "usage: attack <unit> <target>");
            return;
        }
        if (!cmd_do_attack((unsigned)a, b, detail, sizeof(detail)))
            log_command_result(cmd, 0, detail);
        else
            log_command_result(cmd, 1, detail);
    } else if (!_stricmp(cmd, "skill")) {
        if (sscanf(line, "%*63s %d %d %d", &a, &b, &c) != 3) {
            log_command_result(cmd, 0, "usage: skill <unit> <skillIndex> <target>");
            return;
        }
        if (!cmd_do_skill((unsigned)a, b, c, detail, sizeof(detail)))
            log_command_result(cmd, 0, detail);
        else
            log_command_result(cmd, 1, detail);
    } else if (!_stricmp(cmd, "item")) {
        if (sscanf(line, "%*63s %d %d %d", &a, &b, &c) != 3) {
            log_command_result(cmd, 0, "usage: item <unit> <target> <slot>");
            return;
        }
        if (!cmd_do_item((unsigned)a, b, c, detail, sizeof(detail)))
            log_command_result(cmd, 0, detail);
        else
            log_command_result(cmd, 1, detail);
    } else if (!_stricmp(cmd, "useitem")) {
        if (sscanf(line, "%*63s %d %d %d", &a, &b, &c) != 3) {
            log_command_result(cmd, 0, "usage: useitem <user> <target> <itemId>");
            return;
        }
        if (!cmd_do_useitem((unsigned)a, b, c, detail, sizeof(detail)))
            log_command_result(cmd, 0, detail);
        else
            log_command_result(cmd, 1, detail);
    } else {
        log_command_result(cmd, 0, "unknown command");
    }
}

static void process_next_command(void)
{
    static char buf[32768];
    wchar_t path[MAX_PATH];
    FILE *f;
    size_t n;
    char line[512];
    int total = 0, i;
    unsigned line_start = 0;

    if (!command_file_path(path, MAX_PATH)) return;
    f = _wfopen(path, L"rb");
    if (!f) return;
    n = fread(buf, 1, sizeof(buf) - 1, f);
    fclose(f);
    buf[n] = 0;
    for (i = 0; i < (int)n; ++i)
        if (buf[i] == '\n') ++total;
    if (total < g_cmd_lines_done) g_cmd_lines_done = 0;
    if (total <= g_cmd_lines_done) return;

    for (i = 0; i < total; ++i) {
        unsigned line_end = line_start;
        size_t len;
        char *p;
        while (line_end < n && buf[line_end] != '\n') ++line_end;
        len = line_end - line_start;
        if (i < g_cmd_lines_done) {
            line_start = line_end + 1;
            continue;
        }
        g_cmd_lines_done = i + 1;
        if (len >= sizeof(line)) len = sizeof(line) - 1;
        memcpy(line, buf + line_start, len);
        line[len] = 0;
        line_start = line_end + 1;

        p = line;
        while (*p == ' ' || *p == '\t' || *p == '\r') ++p;
        if (p != line) memmove(line, p, strlen(p) + 1);
        len = strlen(line);
        while (len > 0 && (line[len - 1] == ' ' || line[len - 1] == '\t' ||
                           line[len - 1] == '\r'))
            line[--len] = 0;
        if (line[0] == 0 || line[0] == '#') continue;

        log_command_begin(line);
        execute_command_line(line);
        return;
    }
}

static void resolve_shim_api(void)
{
    HMODULE shim = GetModuleHandleW(L"ShuiHuDDraw.dll");
    if (!shim) {
        log_json_event("command_api", "\"ok\":0,\"reason\":\"shim module not found\"");
        return;
    }
    g_shim_click = (void (__cdecl *)(int, int))(void *)GetProcAddress(shim, "ShuiHushim_InjectClick");
    g_shim_rclick = (void (__cdecl *)(int, int))(void *)GetProcAddress(shim, "ShuiHushim_InjectRightClick");
    g_shim_char = (void (__cdecl *)(int))(void *)GetProcAddress(shim, "ShuiHushim_InjectChar");
    log_json_event("command_api",
                   (g_shim_click && g_shim_rclick && g_shim_char)
                       ? "\"ok\":1"
                       : "\"ok\":0,\"reason\":\"missing shim exports\"");
}

static VOID CALLBACK command_timer_proc(HWND hwnd, UINT msg, UINT_PTR id, DWORD time)
{
    (void)hwnd;
    (void)msg;
    (void)id;
    (void)time;
    if (!g_initialized) return;
    poll_game_state();
    if (g_cmd_waiting) {
        DWORD now = GetTickCount();
        if (g_cmd_wait_condition) {
            if (command_wait_met()) {
                char d[384];
                if (g_cmd_wait_condition == 1)
                    snprintf(d, sizeof(d), "camp=%u elapsed_ms=%lu",
                             g_cmd_wait_arg,
                             (unsigned long)(now - g_cmd_wait_started));
                else if (g_cmd_wait_condition == 2)
                    snprintf(d, sizeof(d), "unit=%u idle elapsed_ms=%lu",
                             g_cmd_wait_arg,
                             (unsigned long)(now - g_cmd_wait_started));
                else if (g_cmd_wait_condition == 3)
                    snprintf(d, sizeof(d), "all units idle elapsed_ms=%lu",
                             (unsigned long)(now - g_cmd_wait_started));
                else
                    snprintf(d, sizeof(d), "ring ready elapsed_ms=%lu",
                             (unsigned long)(now - g_cmd_wait_started));
                log_command_result(g_cmd_wait_cmd, 1, d);
                clear_command_wait();
            } else if (g_cmd_wait_timeout > 0 &&
                       (int)(now - g_cmd_wait_until) >= 0) {
                char d[384];
                if (g_cmd_wait_condition == 1) {
                    void *battle = get_battle();
                    int camp = battle ? (int)read_u8(battle, 0x18) : -1;
                    snprintf(d, sizeof(d), "timeout after %d ms (camp=%d)",
                             g_cmd_wait_timeout, camp);
                } else if (g_cmd_wait_condition == 2) {
                    void *battle = get_battle();
                    void *unit = battle ? battle_unit_at(battle, g_cmd_wait_arg) : NULL;
                    if (!unit) {
                        snprintf(d, sizeof(d), "timeout after %d ms (unit=%u missing)",
                                 g_cmd_wait_timeout, g_cmd_wait_arg);
                    } else {
                        snprintf(d, sizeof(d),
                                 "timeout after %d ms (unit=%u state=%u flags20=0x%08lX field_3e=%d)",
                                 g_cmd_wait_timeout, g_cmd_wait_arg,
                                 read_u16(unit, 0x94),
                                 (unsigned long)read_u32(unit, 0x20),
                                 read_i16(unit, 0x3E));
                    }
                } else if (g_cmd_wait_condition == 3) {
                    void *battle = get_battle();
                    unsigned n = battle ? battle_unit_count(battle) : 0;
                    unsigned i, busy = 0;
                    for (i = 0; i < n; ++i) {
                        void *unit = battle_unit_at(battle, i);
                        if (unit && !unit_anim_idle(unit)) ++busy;
                    }
                    snprintf(d, sizeof(d),
                             "timeout after %d ms (all idle, busy_units=%u/%u)",
                             g_cmd_wait_timeout, busy, n);
                } else {
                    void *ring = find_visible_ring();
                    if (!ring)
                        snprintf(d, sizeof(d),
                                 "timeout after %d ms (no visible ring)",
                                 g_cmd_wait_timeout);
                    else if (read_u32(ring, 0x2C) != 0)
                        snprintf(d, sizeof(d),
                                 "timeout after %d ms (ring subwindow open)",
                                 g_cmd_wait_timeout);
                    else
                        snprintf(d, sizeof(d),
                                 "timeout after %d ms (ring owner is not a unit)",
                                 g_cmd_wait_timeout);
                }
                log_command_result(g_cmd_wait_cmd, 0, d);
                clear_command_wait();
            } else {
                return;
            }
        } else {
            if ((int)(now - g_cmd_wait_until) < 0) return;
            clear_command_wait();
        }
    }
    process_next_command();
}

__declspec(dllexport) void __cdecl ShuiHuHook_OnGameWindow(HWND hwnd)
{
    if (!g_initialized || !hwnd) return;
    if (g_game_hwnd == hwnd && g_cmd_timer) return;
    if (g_game_hwnd && g_cmd_timer) {
        KillTimer(g_game_hwnd, SH_CMD_TIMER_ID);
        g_cmd_timer = 0;
    }
    g_game_hwnd = hwnd;
    g_cmd_timer = SetTimer(hwnd, SH_CMD_TIMER_ID, SH_CMD_TIMER_MS, command_timer_proc);
    if (g_cmd_timer)
        log_json_event("command_timer", "\"ok\":1,\"interval_ms\":100");
    else
        log_json_event("command_timer", "\"ok\":0,\"reason\":\"SetTimer failed\"");
}

__declspec(dllexport) int __cdecl ShuiHuHook_Init(void)
{
    HMODULE exe;
    char why[256];

    if (g_initialized) return 1;
    if (!g_self) return -1;
    if (!open_log()) return -3;
    load_event_config();

    log_json_event("session_start", NULL);
    load_skill_defs();

    why[0] = 0;
    exe = GetModuleHandleW(NULL);
    g_exe_base = exe;
    if (!validate_target(exe, why, sizeof(why))) {
        log_install_failed(why);
        return -2;
    }
    if (!install_hp_hook(exe, why, sizeof(why))) {
        log_install_failed(why);
        return -4;
    }
    if (!install_event_hooks(exe, why, sizeof(why))) {
        log_install_failed(why);
        return -4;
    }
    if (g_skills_enabled) load_effect_extension(exe);

    apply_level_overrides();
    g_initialized = 1;
    resolve_shim_api();
    {
        char installed[2048];
        snprintf(installed, sizeof(installed),
                 "\"hook\":\"hp_apply\",\"site\":\"0x404C80\",\"resume\":\"0x404C86\","
                 "\"i01\":\"hp_apply+hp_heal+mp_heal+input_enqueue+unit_command+"
                 "unit_move+unit_skill+unit_item+map_load+victory+defeat+turn+scene+frame_poll\","
                 "\"events_mask\":%u,\"log_limit_kb\":%lu,\"action_checks\":%d,"
                 "\"i02\":\"line-commands+wait+select+button+ring+f11+useitem+teleport+shop-buttons+menu+config+ui+flowset+loadsave\","
                 "\"i03\":\"flow-next+level-table+branch+bgm-clamp+flow-cond\",\"flow_enabled\":%d,"
                 "\"flow_f11\":%d,"
                 "\"i04\":\"skill-override+effect-tick\",\"skill_enabled\":%d,\"skill_defs\":%u,"
                 "\"level_overrides\":%d,\"level_limit\":%d,\"level_expanded\":%d",
                 g_event_mask, (unsigned long)(g_log_limit / 1024u),
                 g_action_checks, g_flow_enabled, g_flow_f11, g_skills_enabled,
                 g_skill_def_count, g_level_override_count,
                 g_level_limit, g_level_expanded);
        log_json_event("hook_installed", installed);
    }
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
