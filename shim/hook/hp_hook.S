/*
 * hp_hook.S - entry stubs for I-01/I-02 logic hooks.
 *
 * Each target has a 5-byte jump at its entry, overwriting the first one or two
 * instructions. The stub saves all general registers and flags, calls a C
 * logger with the original arguments, restores, executes the overwritten
 * instructions, then jumps to the original next instruction.
 *
 * Stack layout after PUSHFD + PUSHAD (36 bytes pushed):
 *   [esp+ 0] EDI
 *   [esp+ 4] ESI
 *   [esp+ 8] EBP
 *   [esp+12] old ESP
 *   [esp+16] EBX
 *   [esp+20] EDX
 *   [esp+24] ECX  = this (unit*)
 *   [esp+28] EAX
 *   [esp+32] EFLAGS
 *   [esp+36] return address
 *   [esp+40] first stack argument (or damage for hp_apply)
 *   [esp+44] second stack argument
 */
    .text
    .globl _hp_apply_stub
_hp_apply_stub:
    pushfl
    pushal
    movl 24(%esp), %eax
    movswl 40(%esp), %edx
    pushl %edx
    pushl %eax
    call _hp_apply_log
    addl $8, %esp
    popal
    popfl
    /* original first instruction: MOV EAX, FS:[0] */
    .byte 0x64, 0xA1, 0x00, 0x00, 0x00, 0x00
    jmp *_g_hp_resume

/* FUN_00409540(unit, short command_id): player ring command dispatcher. */
    .globl _unit_command_stub
_unit_command_stub:
    pushfl
    pushal
    movl 24(%esp), %eax
    movswl 40(%esp), %edx
    pushl %edx
    pushl %eax
    call _unit_command_log
    addl $8, %esp
    popal
    popfl
    /* original: PUSH ESI; PUSH EDI; MOV DI, [ESP+0xC] */
    .byte 0x56, 0x57, 0x66, 0x8B, 0x7C, 0x24, 0x0C
    jmp *_g_command_resume

/* FUN_00406000(unit, int *target_xy). */
    .globl _unit_move_stub
_unit_move_stub:
    pushfl
    pushal
    movl 24(%esp), %eax
    movl 40(%esp), %edx
    pushl %edx
    pushl %eax
    call _unit_move_log
    addl $8, %esp
    popal
    popfl
    /* original: MOV EAX, [ESP+4]; PUSH ESI */
    .byte 0x8B, 0x44, 0x24, 0x04, 0x56
    jmp *_g_move_resume

/* FUN_00406150(unit). */
    .globl _unit_skill_stub
_unit_skill_stub:
    pushfl
    pushal
    movl 24(%esp), %eax
    pushl %eax
    call _unit_skill_log
    addl $4, %esp
    popal
    popfl
    /* original: MOV EAX, FS:[0] */
    .byte 0x64, 0xA1, 0x00, 0x00, 0x00, 0x00
    jmp *_g_cast_resume

/* FUN_00408dc0(target, user, short item_id). */
    .globl _unit_item_stub
_unit_item_stub:
    pushfl
    pushal
    movl 24(%esp), %eax
    movl 40(%esp), %edx
    movswl 44(%esp), %ecx
    pushl %ecx
    pushl %edx
    pushl %eax
    call _unit_item_log
    addl $12, %esp
    popal
    popfl
    /* original: PUSH -1; PUSH 0x004396E1 */
    .byte 0x6A, 0xFF, 0x68, 0xE1, 0x96, 0x43, 0x00
    jmp *_g_item_resume

/* FUN_00409860(map_obj, char *map_name): common level/map loader. */
    .globl _map_load_stub
_map_load_stub:
    pushfl
    pushal
    movl 24(%esp), %eax
    movl 40(%esp), %edx
    pushl %edx
    pushl %eax
    call _map_load_log
    addl $8, %esp
    popal
    popfl
    /* original: PUSH ESI; MOV ESI, ECX; AND WORD PTR [ESI], 0xFC00 */
    .byte 0x56, 0x8B, 0xF1, 0x66, 0x81, 0x26, 0x00, 0xFC
    jmp *_g_map_load_resume

/* FUN_00404f20(unit, int amount): HP adjust (heal / full restore). */
    .globl _hp_heal_stub
_hp_heal_stub:
    pushfl
    pushal
    movl 24(%esp), %eax
    movl 40(%esp), %edx
    pushl %edx
    pushl %eax
    call _hp_heal_log
    addl $8, %esp
    popal
    popfl
    /* original: MOV EAX, FS:[0] */
    .byte 0x64, 0xA1, 0x00, 0x00, 0x00, 0x00
    jmp *_g_hp_adjust_resume

/* FUN_00405010(unit, int amount): MP/qi adjust (heal / full restore). */
    .globl _mp_heal_stub
_mp_heal_stub:
    pushfl
    pushal
    movl 24(%esp), %eax
    movl 40(%esp), %edx
    pushl %edx
    pushl %eax
    call _mp_heal_log
    addl $8, %esp
    popal
    popfl
    /* original: MOV EAX, FS:[0] */
    .byte 0x64, 0xA1, 0x00, 0x00, 0x00, 0x00
    jmp *_g_mp_adjust_resume

/* FUN_004117d0(script, char *payload): victory ending record. */
    .globl _victory_stub
_victory_stub:
    pushfl
    pushal
    movl 24(%esp), %eax
    movl 40(%esp), %edx
    pushl %edx
    pushl %eax
    call _victory_log
    addl $8, %esp
    popal
    popfl
    /* original: PUSH -1; PUSH 0x00439841 */
    .byte 0x6A, 0xFF, 0x68, 0x41, 0x98, 0x43, 0x00
    jmp *_g_victory_resume

/* FUN_00411a90(script, char *payload): failure ending record. */
    .globl _defeat_stub
_defeat_stub:
    pushfl
    pushal
    movl 24(%esp), %eax
    movl 40(%esp), %edx
    pushl %edx
    pushl %eax
    call _defeat_log
    addl $8, %esp
    popal
    popfl
    /* original: PUSH -1; PUSH 0x0043985B */
    .byte 0x6A, 0xFF, 0x68, 0x5B, 0x98, 0x43, 0x00
    jmp *_g_defeat_resume

/* FUN_0041ff40(input_mgr): append the current raw input event to the ring. */
    .globl _input_enqueue_stub
_input_enqueue_stub:
    pushfl
    pushal
    movl 24(%esp), %eax
    pushl %eax
    call _input_enqueue_log
    addl $4, %esp
    popal
    popfl
    /* original: MOV AX, [ECX+0x38]; CMP AX, [ECX+0x3A] */
    .byte 0x66, 0x8B, 0x41, 0x38, 0x66, 0x3B, 0x41, 0x3A
    jmp *_g_input_resume

/* FUN_004129e0(): frame update (input poll -> game tick -> UI redraw). */
    .globl _frame_stub
_frame_stub:
    pushfl
    pushal
    call _frame_tick_log
    popal
    popfl
    /* original: MOV ECX, 0x00448900 */
    .byte 0xB9, 0x00, 0x89, 0x44, 0x00
    jmp *_g_frame_resume

/* FUN_00401500(App*): select the next level from the current PAB B field. */
    .globl _flow_stub
_flow_stub:
    pushfl
    pushal
    movl 24(%esp), %eax        /* saved ECX = App */
    movl 36(%esp), %edx        /* caller return address (F11 vs victory) */
    pushl %edx                 /* second C argument */
    pushl %eax
    call _flow_next_log
    addl $8, %esp
    popal
    popfl
    /* original: PUSH -1; PUSH 0x00438FE3 */
    .byte 0x6A, 0xFF, 0x68, 0xE3, 0x8F, 0x43, 0x00
    jmp *_g_flow_resume

/* FUN_00401660(App*, int slot): branch target loader. ECX=App, [esp+4]=slot. */
    .globl _branch_stub
_branch_stub:
    pushfl
    pushal
    movl 40(%esp), %eax
    pushl %eax
    pushl %ecx
    call _flow_branch_target
    addl $8, %esp
    movl %eax, 40(%esp)
    popal
    popfl
    /* original: PUSH -1; PUSH 0x00439003 */
    .byte 0x6A, 0xFF, 0x68, 0x03, 0x90, 0x43, 0x00
    jmp *_g_branch_resume

/* FUN_00423970(int index, int mode): cdecl BGM play. */
    .globl _bgm_stub
_bgm_stub:
    pushfl
    pushal
    movl 40(%esp), %eax
    pushl %eax
    call _bgm_clamp_log
    addl $4, %esp
    movl %eax, 40(%esp)
    popal
    popfl
    /* original: MOV AL, [0x00447CB3] */
    .byte 0xA0, 0xB3, 0x7C, 0x44, 0x00
    jmp *_g_bgm_resume

/* FUN_00408a50(unit): current skill record lookup.
 * Replaced wholesale while logic_skills=1; the C helper falls back to the
 * original FUN_00403020 lookup for skills without an override. */
    .globl _skill_lookup_stub
_skill_lookup_stub:
    pushfl
    pushal
    movl 24(%esp), %eax        /* saved ECX = unit */
    pushl %eax
    call _skill_lookup_override
    addl $4, %esp
    movl %eax, 28(%esp)        /* return value in saved EAX slot */
    popal
    popfl
    ret

/* FUN_004072e0(unit, short mult): spawns a range effect object. */
    .globl _skill_effect_stub
_skill_effect_stub:
    pushfl
    pushal
    movl 24(%esp), %eax
    movswl 40(%esp), %edx
    pushl %edx
    pushl %eax
    call _skill_effect_override
    addl $8, %esp
    testl %eax, %eax
    jnz .L_skill_effect_handled
    popal
    popfl
    /* original: PUSH -1; PUSH 0x004395fb */
    .byte 0x6A, 0xFF, 0x68, 0xFB, 0x95, 0x43, 0x00
    jmp *_g_skill_effect_resume
.L_skill_effect_handled:
    popal
    popfl
    ret $4

/* FUN_00404320(effect*): per-tick effect frame progression and hit trigger. */
    .globl _effect_tick_stub
_effect_tick_stub:
    pushfl
    pushal
    movl 24(%esp), %eax
    pushl %eax
    call _effect_tick_override
    addl $4, %esp
    popal
    popfl
    ret
