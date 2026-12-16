/*
 * hp_hook.S - entry stub for FUN_00404c80 (HP apply).
 *
 * A 5-byte jump at 0x404c80 redirects here. Save all general registers and
 * flags, call hp_apply_log(this, damage), restore, execute the overwritten
 * original instruction (MOV EAX, FS:[0]), then jump back to 0x404c86.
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
 *   [esp+40] damage (short)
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
