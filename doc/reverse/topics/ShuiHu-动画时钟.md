# ShuiHu MAN 动画时钟（推进 / 帧率 / 回绕 / 重置）

- 任务：task-23（T23 查清 MAN 动画时钟）
- 目标：`WorkingDir\ShuiHu\ShuiHu\ShuiHu.org`（SHA-256 `f892318bd6119b42d2b9111298dc3055a02135c29329f80cb835387240b31787`，311,296 B），数据 `WorkingDir\ShuiHu\ShuiHu\Data\MAN.LIB`（51,629,103 B）
- 方法：REA（Ghidra 12.1.4）反编译 `FUN_004073E0` / `FUN_00407550` / `FUN_00404700` / `FUN_00405A00` / `FUN_0041C080` / `FUN_004046F0`；Ghidra 函数空洞段（`0x405820`、`0x4082D0`、`0x40E0B0`、`0x412900` 等）改用 `REA\tools\mingw\mingw32\bin\objdump.exe -d -M intel`（**非 REA**，4,431,899 B / 约 13.6 万行）+ 自写 PE/表解析脚本（**非 REA**）交叉取证
- 分级：`[观察]` = 汇编/反编译或数据直接可见；`[推断]` = 由多处观察合成；`[未知]` = 缺证据
- 只维护这一份；与既有报告冲突处在 §9 单列
- 全部地址为 **VA**（= RVA + `0x400000`）

---

## 0 三行结论

| 项 | 结论 | 级 |
|---|---|---|
| ① 谁推进、多少、多快 | `FUN_004073E0`（`0x4073E0`）**每次调用 `unit+0x08 += 1`**；调用前有一道**毫秒时间门** `FUN_00404700`，间隔取 **`unit+0xF6`**，构造器写死 **`0x28 = 40 ms`**（全库唯一写点）；因此 **名义 25 帧/秒**。另一条 `FUN_00405A00`（`0x405A00`，vtable `+0x78`）也是 +1，返回「本片段是否播完一轮」 | [观察] |
| ② 到末帧之后 | `unit+0x08 > 末帧` 时 **回绕到首帧**（`0x407500 MOV word [ESI+8], DI`），示波上确实会回到首帧；**但同一段代码把 `flags20` 的 `0x600` 两位字段自增（`0x200 → 0x400`）**，下一拍 `FUN_00407550` 就走收招分支 `FUN_00407000`（战报 + 黄金）→ `FUN_004054C0` 结束行动。**结论：不存在无限循环动画，每个动作恰好播一轮** | [观察] |
| ③ 动作切换是否重置 | **是**。`FUN_00405820`（`0x405820`，vtable `+0x74`）/ `FUN_004058D0` / `FUN_00405930` / `FUN_00405990` 全部执行 `unit+0x120 = 片段下标; unit+0x08 = 表B[片段下标].首帧`。**例外：`FUN_00405820` 在「动作码与 `unit+0x11E` 相同」时提前 return，不重置** | [观察] |

---

## 1 必答项速查

| # | 问题 | 答案 | 证据 |
|---|---|---|---|
| 1 | 递增 `unit+0x08` 的代码 | `0x40740B INC EAX` → `0x40740D MOV word [ESI+8], AX`（`FUN_004073E0`）；`0x405A2B/0x405A31`（`FUN_00405A00`） | §3.1 / §3.4 |
| 2 | 推进量 | **恒 1**，无计数器、无累加、无「每 N 帧一次」 | §3.3 |
| 3 | 速度字段 | **`unit+0xF6`（u32，毫秒）** 动画帧间隔；另有 **`unit+0xF2`（u32，毫秒）** 移动步进间隔。两者构造器同写 `0x28` | §3.2 |
| 4 | 实际帧率 | **名义 25 fps（40 ms/帧）**；真值受主循环节拍量化，落在 **约 20–24 fps**，精确值 **需实机数帧**（已排除路径见 §4.5） | §4 |
| 5 | 末帧之后 | 回绕首帧 **+ 状态位 `0x200→0x400`** → 下一拍收招结束 | §5.1 |
| 6 | 一次性动作怎么收尾 | 技能/攻击：`FUN_00407000`（战报 + `FUN_004054C0` 结束行动）；受击：`FUN_004076E0`（应用挂起伤害 + 回待机）；移动：`FUN_00405EE0` | §5.5 |
| 7 | 切动作是否重置 `unit+0x08` | **是**，全部重置为 `表B[新片段].首帧`；同动作重复 set 不重置 | §6 |
| 8 | 动作起始是否「从第 0 帧开始计时」 | 不是：三处起始函数把 `unit+0xFA` 回填成 `now − interval`，保证**下一拍立刻推进** | §6.3 |

---

## 2 动画在内存里的样子

`[观察]` 单位对象 0x137 B（`FUN_004047B0` 构造，`new(0x137)`）。动画相关字段：

| 偏移 | 类型 | 含义 | 写点 |
|---|---|---|---|
| `unit+0x04` | u16 | bit0 = 参与每帧更新（默认 1）；bit1 = 可见/可绘制（默认 1） | `FUN_00410780`（构造末尾） |
| `unit+0x08` | s16 | **当前帧号 = MAN 19 B 条目下标（兼动画时钟）** | `FUN_004073E0` / `FUN_00405A00` / 4 处 set_action |
| `unit+0x20` | u32 | 状态位：bit0=移动中、bit2=动作动画、bit8(0x100)=受击动画、bit9/10(0x600)=动画轮次字段 | 多处，见 §5.3 |
| `unit+0x72` | s16 | 本次行动累计伤害（战报用） | 伤害结算；`FUN_00406150` 起始清零（`0x40617A`） |
| `unit+0x74` | u16 | 本次行动获得黄金（战报用） | 击破结算；`FUN_00406150` 起始清零（`0x40617E`） |
| `unit+0x7A` | s16 | 当前技能类别（8 / 9 = 无段表，收招时结算 100%） | `FUN_00408A70` |
| `unit+0x90` | s16 | 攻击段序号 0..4（`FUN_004073E0` 里自增） | `0x4074E1` 自增；`FUN_00406150` 起始清零（`0x406182`） |
| `unit+0xF2` | u32 | **移动步进间隔 ms = 40**（`FUN_004067C0` 时间门用） | `0x4047EC`（构造，唯一） |
| `unit+0xF6` | u32 | **动画帧间隔 ms = 40**（`FUN_00407550` / `FUN_004076A0` 时间门用） | `0x4047F2`（构造，唯一） |
| `unit+0xFA` | u32 | **上次推进时刻（ms）** | `FUN_004046F0`（`0x4046F0`，唯一写点） |
| `unit+0x11E` | u16 | 当前动作码：0 待机/技能块、1 走路、2 受击、3 防御 | 4 处 set_action |
| `unit+0x120` | s16 | **当前动画片段下标（表B 下标）= 块首 + k*4 + 朝向** | 4 处 set_action |
| `unit+0x122` | s8 | 朝向/相位 0..3 | 4 处 |
| `unit+0x125` | u16 | 收招等待计数（**全库只写 0，恒为 0**，见 §5.3） | `0x404A05`、`0x405E2F` |

`[观察]` 全局：`DAT_004482D0` = MAN 对象基址；`DAT_004482DA` = **MAN 对象的 `+0x0A` 处指针 = 表B 基址**（`0x4073E6 MOV ECX,[0x4482DA]`）。
`[观察]` 绘制 `FUN_00405A90`（vtable `+0x4C`）直接读 `unit+0x08`：`0x405AB8 MOV CX, word [ESI+8]` → `FUN_0041C080(&MAN_OBJ, CX)` → 得到 15 B 解码条目指针 → 送场景 blit。**绘制本身不推进时钟**。

`[观察]` `FUN_0041C080`（`0x41C080`，`__thiscall`, 参数 = 帧下标）反编译：

```c
int *FUN_0041c080(void *man, short frame) {
    int *e = (int *)(man->field_0E + frame * 15);   /* 15 B 解码条目 */
    if (*e == 0)                                     /* 未解码 → 现解 */
        FUN_0041bae0(man->file, man->field_12 + frame * 19, e, 4);
    return e;
}
```

即 `unit+0x08` 就是 **19 B 原始条目 / 15 B 解码条目的下标**，与任务书表述一致。**`unit+0x08` 不是表B 下标**——表B 下标是 `unit+0x120`；两者关系：`表B[unit+0x120].+0` 是该片段的**首帧（19 B 条目下标）**，`unit+0x08` 在 `[首帧, 末帧]` 区间内游走。

---

## 3 谁推进 `unit+0x08`

### 3.1 主推进函数 `FUN_004073E0`（`0x4073E0`，353 B）

`[观察]` 逐条汇编（`objdump` 原样，非 REA）：

```
0x4073E6  MOV ECX, [0x4482DA]              ; ECX = MAN 表B 基址
0x4073ED  MOVSX EAX, word [ESI+0x120]      ; idx = (s16)unit+0x120  片段下标
0x4073F4  MOV DI, word [ECX+EAX*8]         ; DI  = 表B[idx].+0  = 首帧
0x4073F8  MOV AX, word [ESI+8]             ; AX  = unit+0x08 当前帧
0x4073FC  CMP AX, DI
0x4073FF  JGE 0x40740B                     ; 当前帧 >= 首帧 → 正常推进
0x407401  MOV word [ESI+8], DI             ; 否则先把当前帧钳到首帧
0x40740A  RET                              ; ★本次不推进
0x40740B  INC EAX                          ; ★★★ unit+0x08 += 1
0x40740D  MOV word [ESI+8], AX
   …（技能段触发，见 §7.3）…
0x4074E8  MOVSX ECX, word [ESI+0x120]
0x4074EF  MOV EAX, [0x4482DA]
0x4074F4  MOV DX, word [ESI+8]
0x4074F9  CMP DX, word [EAX+ECX*8+2]       ; unit+0x08  vs  表B[idx].+2 = 末帧
0x4074FE  JLE 0x40753B                     ; <= 末帧 → 直接返回（继续播）
0x407500  MOV word [ESI+8], DI             ; ★★ 超过末帧 → 回绕到首帧
0x407504  MOV EAX, [ESI+0x20]              ; flags20
0x407509  AND ECX, 0xFFFFFE00              ; 下面 6 条等价于「把 0x600 两位字段 +1（模 4）」
0x40750F  ADD ECX, 0x200
0x407515  XOR ECX, EAX
0x407517  AND ECX, 0x600
0x40751D  XOR ECX, EAX
0x40751F  MOV [ESI+0x20], ECX              ; 0x000→0x200, 0x200→0x400, 0x400→0x600, 0x600→0
0x407522  MOV AX, word [ESI+0x7A]          ; 技能类别
0x407526  CMP AX, 8
0x40752A  JZ  0x407532
0x40752C  CMP AX, 9
0x407530  JNZ 0x40753B
0x407532  PUSH 0x64
0x407536  CALL 0x4072E0                    ; 类别 8/9：收招结算 100%（FUN_004072E0(unit,100)）
```

`[观察]` 语义（Ghidra 反编译 `FUN_004073e0` 摘要）：

```c
void FUN_004073e0(unit) {
    seg = MAN->tabB + unit->seg * 8;
    first = seg->first;                        /* +0 */
    last  = seg->last;                         /* +2 */
    if (unit->frame < first) { unit->frame = first; return; }
    unit->frame++;                             /* ★ 每次 +1 */
    skill_segment_check(unit);                 /* 段触发，见 §7.3 */
    if (unit->frame > last) {
        unit->frame = first;                   /* ★ 回绕 */
        unit->flags20 = bump600(unit->flags20);/* ★ 0x200→0x400 */
        if (unit->skill_class == 8 || unit->skill_class == 9)
            FUN_004072e0(unit, 100);
    }
}
```

`[观察]` 该函数**只有一个调用者**：`0x407585 CALL 0x4073E0`（在 `FUN_00407550` 内），且前后各夹一次 `FUN_00410A20`（精灵链表重排，因为帧尺寸变了）。

### 3.2 时间门 `FUN_00404700`（`0x404700`，74 B）+ 速度字段

`[观察]` `FUN_00404700` 反编译（Ghidra，`0x404700`）：

```c
int __thiscall FUN_00404700(void *flags20_addr /* = unit+0x20 */, uint interval) {
    int now = FUN_00423a30();                 /* = GetTickCount() - 基准，毫秒 */
    if (DAT_00448bac == 0xF10D) {              /* 特殊消息旁路，见 §5.4 */
        *(int *)((int)this + 0xDA) = now;      /* unit+0x20+0xDA = unit+0xFA */
        return 1;
    }
    if (interval < (uint)(now - *(int *)((int)this + 0xDA))) {
        *(int *)((int)this + 0xDA) = now;      /* ★ 时间戳 = now（不是 += interval） */
        return 1;                              /* 允许推进 */
    }
    return 0;                                  /* 还没到点 */
}
```

`[观察]` 时钟源 `FUN_00423A30`（`0x423A30`）：

```
0x423A30  CALL DWORD PTR [0x43B180]     ; GetTickCount
0x423A36  MOV EDX, [0x44A3BC]           ; 基准偏移
0x423A3C  MOV ECX, [0x44A3C0]           ; 启动时刻
0x423A42  SUB EAX, EDX
0x423A44  SUB EAX, ECX
0x423A46  RET                           ; 返回毫秒
```

`0x423A00 FUN_00423A00` = 时钟重置（`[0x44A3C0] = GetTickCount(); [0x44A3BC] = 0`），唯一调用点 `0x4122B7`（资源初始化）。`[观察]` `[0x44A3C0]` 在本 EXE 内**无第二处写点**，`[0x44A3BC]` 的 setter `FUN_00423A20` **无调用者** → 时钟单调递增、不暂停。

`[观察]` 速度字段的**唯一写点**是单位构造器 `FUN_004047B0`：

```
0x4047E5  MOV EAX, 0x28                 ; 40
0x4047EA  XOR EDX, EDX
0x4047EC  MOV [EBX+0xF2], EAX           ; unit+0xF2 = 40  移动步进间隔
0x4047F2  MOV [EBX+0xF6], EAX           ; unit+0xF6 = 40  ★动画帧间隔
```

`[观察]` 全库对 `+0xF6` 的访问只有 5 条（1 写 4 读，`objdump` 全库 grep `0xf6]`）：

| 地址 | 指令 | 归属 |
|---|---|---|
| `0x4047F2` | `mov DWORD PTR [ebx+0xf6], eax` | **唯一写点**，构造器，值 = 40 |
| `0x40629F` | `mov ebx, [esi+0xf6]` | `FUN_00406150`（技能施放，回填时间戳用） |
| `0x4068CF` | `mov ebp, [esi+0xf6]` | `FUN_00406850`（受击起始，回填时间戳用） |
| `0x407554` | `mov eax, [esi+0xf6]` | `FUN_00407550`（动作动画时间门） |
| `0x4076A3` | `mov eax, [esi+0xf6]` | `FUN_004076A0`（受击动画时间门） |

`[推断]` 因此**没有任何运行期改速机制**：所有单位的动画帧间隔恒为 40 ms；「加速/减速」在原版不存在（唯一例外是 §5.4 的全局旁路，它把门整段跳过）。

### 3.3 推进量

`[观察]` `FUN_004073E0` 的推进是**无条件 +1**（`0x40740B INC EAX`），没有计数器、没有累加器、没有「每 N 次调用推进一次」的分支。`FUN_00405A00` 同样是 +1（`0x405A2B LEA EAX,[EDX+1]`）。

`[观察]` 因此「速度」只由**时间门的放行频率**决定，节奏参数只有 `unit+0xF6`。

### 3.4 第二推进路径 `FUN_00405A00`（`0x405A00`，67 B，vtable `+0x78`）

`[观察]` 逐条汇编：

```
0x405A00  MOVSX EAX, word [ECX+0x120]      ; 片段下标
0x405A07  MOV EDX, [0x4482DA]              ; 表B
0x405A0E  MOV SI, word [EDX+EAX*8]         ; SI = 首帧
0x405A12  LEA EAX, [EDX+EAX*8]             ; EAX = &表B[idx]
0x405A15  MOV DX, word [ECX+0x8]           ; 当前帧
0x405A19  CMP DX, SI
0x405A1C  JGE 0x405A26
0x405A1E  MOV [ECX+0x8], SI                ; 钳到首帧
0x405A22  XOR EAX,EAX ; RET                ; 返回 0
0x405A26  MOV DI, word [EAX+0x2]           ; DI = 末帧
0x405A2B  LEA EAX, [EDX+0x1]               ; 当前帧 + 1
0x405A2E  CMP AX, DI
0x405A31  MOV [ECX+0x8], AX                ; 写回
0x405A36  JLE 0x405A22                     ; 未超末帧 → 返回 0
0x405A38  MOV [ECX+0x8], SI                ; 超末帧 → 回绕首帧
0x405A3C  MOV EAX, 1
0x405A41  RET                              ; ★ 返回 1 = 本片段已播完一轮
```

`[观察]` 与主路径的区别：**不碰 `flags20`**，只把「已播完一轮」通过返回值 `1` 报给调用者，由调用者决定收尾。调用点（`objdump` 全库 `call [reg+0x78]` 且属单位 vtable）：

| 地址 | 所属 | 用途 |
|---|---|---|
| `0x406623` | `FUN_004065D0` | 走路：朝向未变时推进一帧 |
| `0x406725` | `FUN_00406720` | 走路（路径步进分支） |
| `0x40682C` | `FUN_00406820` | 受击：推进一帧 |
| `0x407777` / `0x40777E` | `FUN_00407720`（反击起手） | **起手时连推两帧**（跳掉首帧，让反击看起来"立刻发出"）；随后由 `0x2000` 分支 `FUN_004077A0` 接管 |
| `0x419E22` / `0x419E2D` | `FUN_00419DF0` | **剧情演出**的全局推进（50 ms/拍，见 §4.5） |

### 3.5 每帧调用链（谁在「每帧」调它）

`[观察]` 完整链（全部 `objdump` 实证，Ghidra 在这些地址多为空洞）：

```
① 主消息泵（0x412900 起，PeekMessageA/TranslateMessageA/DispatchMessageA
   ← IAT 0x43B3D8/0x43B3E0/0x43B3E4）
     └─ 无窗口消息时 → FUN_004129E0（0x4129E0）           ← 空转帧入口
          ├─ FUN_00420770(0x448900)      弹一条脚本/UI 消息 → 写 DAT_00448BAC
          ├─ FUN_00401C60（0x401C60）    App tick，返回 1 = 本拍有效
          │    └─ FUN_0040E0B0（0x40E0B0）  ★每帧单位遍历
          │         ├─ 0x40E0B3 now = FUN_00423A30()；[0x447C9C] = now
          │         ├─ 从 battle+0x10 存下的索引开始，逐个取单位 FUN_00409CB0(battle, i)
          │         ├─ 若 unit+4 bit0 置位 → unit->vtbl[+0x70] = FUN_004082D0(unit)
          │         ├─ 否则 → FUN_0040C280（从单位数组移除，非动画）
          │         └─ 每处理 1 个单位就查 now2-now >= 1 ms → 是则 return 0（让出本拍）
          └─ 返回 1 时 → 控件管理器 vtbl+0x10（0x412A02）上屏
② FUN_004082D0（0x4082D0，vtable +0x70）状态派发（优先级从高到低）
     unit+0x20 bit16（已死亡）→ …（略）
     unit+0x20 bit0  → FUN_004067C0  移动 tick（门 unit+0xF2）
     unit+0x20 bit2  → FUN_00407550  动作动画 tick（门 unit+0xF6） ★主路径
     unit+0x20 0x2000→ FUN_004077A0  范围技母特效
     unit+0x20 0x1000→ FUN_00407850  自动施放前置（→ 0x40786C 调 FUN_00406150）
     unit+0x20 bit8  → FUN_004076A0  受击动画 tick（门 unit+0xF6）
     unit+0x20 0x4000→ FUN_00405E50  行动计数收尾
③ FUN_00407550（0x407550，108 B）
     0x407554  MOV EAX,[ESI+0xF6]        ; 间隔
     0x40755E  CALL 0x404700             ; ← 时间门
     0x407565  TEST EAX,EAX ; JZ ret
     0x40756C  MOV EDI,[EDI] ; AND EDI,0x600
     0x407574  CMP EDI,0x200 ; JNZ 0x407596
     0x40757E  CALL 0x410A20             ; 精灵链表重排（前）
     0x407585  CALL 0x4073E0             ; ★★★ 推进一帧
     0x40758C  CALL 0x410A20             ; 精灵链表重排（后）
     0x407592  XOR EAX,EAX ; RET         ; 返回 0
     0x407596  CMP EDI,0x400 ; JNZ 0x4075AD
     0x40759E  CMP word [ESI+0x125],0 ; JZ 0x4075AD
     0x4075A8  XOR EAX,EAX ; RET         ; 0x400 且计数非 0 → 等
     0x4075AD  CALL 0x407000             ; ★ 收招：战报 + 结束行动
     0x4075B5  MOV EAX,1 ; RET
```

`[观察]` `FUN_0040E0B0` 的关键细节（决定「每帧」到底多久）：

```
0x40E0B3  CALL 0x423A30
0x40E0B8  MOV [0x447C9C], EAX        ; 本拍起点
0x40E0BD  MOV CX, word [ESI+0x2C]    ; 单位数
0x40E0C1  CMP word [ESI+0x10], CX
0x40E0C5  JL  0x40E0CD
0x40E0C7  MOV word [ESI+0x10], 0     ; 索引越界则归零
0x40E0D6  ...
0x40E0DC  CALL 0x409CB0              ; 取第 i 个单位
0x40E0E1  TEST byte [EAX+4], 1
0x40E0E5  JNE 0x40E0F1               ; 参与更新 → 走 vtbl
0x40E0EA  CALL 0x40C280              ; 否则移除
0x40E0F5  CALL DWORD PTR [EDX+0x70]  ; ★FUN_004082D0
0x40E0F8  INC word [ESI+0x10]        ; 索引 +1
0x40E0FC  CALL 0x423A30
0x40E101  SUB EAX, [0x447C9C]
0x40E107  CMP EAX, 1
0x40E10A  JAE 0x40E11D               ; 已跑满 1 ms → 返回 0（让出，下次接着来）
0x40E10C  …继续下一个单位…
0x40E116  MOV EAX,1 ; RET            ; 全部单位都过了一遍 → 返回 1
0x40E11D  XOR EAX,EAX ; RET
```

`[推断]` 即「每帧」= **App tick 里的一次单位轮转**；单位多时一轮会跨多个 App tick（1 ms 预算），但每个单位**每轮只被推进一次**，且推进与否由它自己的毫秒时间戳决定 —— 所以**单位之间的动画相位是独立的，与 App tick 频率解耦**。

---

## 4 帧率

### 4.1 名值

`[观察]` `unit+0xF6 = 0x28 = 40`（毫秒），时间门条件为 `interval < now - last`，因此**名义帧间隔 40 ms，名义帧率 25 fps**。

`[推断]` 该 40 ms 是「每个 19 B 条目停留时长」；一个 27 帧片段 = 1,080 ms。

### 4.2 主循环没有固定节拍（已排除的「帧率来源」）

`[观察]` 主泵 `0x412900` 起的循环结构（节选）：

```
0x412925  PUSH 0;PUSH 0;PUSH 0;PUSH 0;PUSH &msg; CALL [0x43B3D8]  ; PeekMessageA(PM_REMOVE)
0x412930  TEST EAX,EAX ; JNE 0x41293D
0x412934  CALL 0x4127E0        ; 无消息：弹脚本消息 + 控件 tick
0x41293D  PUSH 0;PUSH 0;PUSH 0;PUSH &msg; CALL [0x43B3DC]
0x412946  TEST EAX,EAX ; JE 0x4129C6        ; 0 → 退出
0x41294A  CALL 0x412780                     ; 消息预处理
0x412955  CALL [0x43B3E0]                   ; TranslateMessageA
0x41295D  CALL [0x43B3E4]                   ; DispatchMessageA
0x412963  CMP [0x447CA4], 0 ; JE 0x412925     ; 继续循环
```

`[观察]` `0x4129E0`（空闲帧）：

```
0x4129E0  MOV ECX,0x448900 ; CALL 0x420770    ; 弹 1 条脚本/UI 消息
0x4129EA  MOV ECX,[0x447CA0] ; CALL 0x401C60  ; App tick（含单位遍历）
0x4129F5  TEST EAX,EAX ; JE ret               ; tick 返回 0 = 退出
0x4129FA  MOV ECX,[0x448288] ; CALL [EAX+0x10]; 控件管理器上屏
0x412A05  MOV EAX,1 ; RET
```

`[观察]` 该循环**没有 `Sleep`、没有 `WaitMessage`、没有 `SetTimer`、没有帧计数上限**——`[0x44A3C0]`/`[0x44A3BC]` 之外也没有第二套节拍变量。即原版是**跑满 CPU 的空转循环**，渲染帧率取决于机器与场景复杂度。因此：

- **动画帧率 ≠ 渲染帧率**；动画由 40 ms 毫秒门限流，渲染再快也不会让动画变快。
- 渲染再慢也不会让动画变慢到低于… 实际上会：门只在 App tick 里被评估，App tick 慢了动画就跟着慢。

### 4.3 两个容易混的间隔

| 字段 | 值 | 用在哪 | 效果 |
|---|---|---|---|
| `unit+0xF6` | 40 ms | `FUN_00407550`（动作动画）、`FUN_004076A0`（受击动画） | 动画帧 40 ms |
| `unit+0xF2` | 40 ms | `FUN_004067C0`（移动 tick）、`FUN_00405F20`（起步回填） | 走路步进/动画 40 ms |

`[推断]` 二者数值恰好相同（同一条 `MOV EAX,0x28` 写两处），但**用途不同、门在不同函数**，改一个不会影响另一个。

### 4.4 实际帧率 = 40 ms 被主循环节拍量化 [推断]

`[推断]` 时间门是**严格大于**（`interval < now - last`），且每次放行把 `last` 置成 `now`（不是 `+= interval`）。设 App tick 平均周期 `T`、某单位两次被评估的间隔为 `P`（≥ T，单位多时跨拍），则该单位的实际帧间隔为：

```
frame_period = ceil((40 + ε) / P) * P          // 最小的 > 40 的 P 的整数倍
fps          = 1000 / frame_period
```

代入几个 `P`（自查算式）：

| 假设 P（ms） | `ceil((40+ε)/P)*P` | 实际 fps |
|---|---|---|
| 1 | 41 | 24.4 |
| 3 | 42 | 23.8 |
| 5 | 45 | 22.2 |
| 10 | 50 | 20.0 |
| 16.7 | 50.1 | 20.0 |
| 20 | 60 | 16.7 |

`[未知]` **精确值必须实机数帧**。量法（奇数次动作即可，因为每个动作只回绕一次）：**同一单位同一动作从「起始」到「`unit+0x08` 回绕」之间的真实毫秒数 ÷ 该片段帧数 = 实际帧间隔**。缺的是**实机 App tick 周期 P**，静态分析无法给出（它取决于 GDI blit 耗时与单位数）。

`[推断]` 但可以给区间：只要 `P ≤ 10 ms`，实际就落在 **20–24 fps**；若机器很慢（`P ≈ 16.7 ms`，即 60 fps 渲染），就是 **20 fps**。**不要实现成「每帧 +1」**——那会让 1998 年机器上的动画比原版快 3～5 倍。

### 4.5 已排除的「帧率来源」路径

| # | 假设 | 排除依据 |
|---|---|---|
| 1 | 帧计数节流（每 N 帧推进一次） | `FUN_004073E0` 每次调用固定 +1，函数内无计数器；`FUN_00407550` 里除 `unit+0xF6` 外无其它参数 |
| 2 | 定时器/`SetTimer` 驱动 | 主泵 `0x412900` 与空闲帧 `0x4129E0` 只有 PeekMessage/Translate/Dispatch + tick + 上屏，无 `SetTimer`/`WM_TIMER` 处理 |
| 3 | `Sleep`/`WaitMessage` 限帧 | 全库主循环段无调用；`FUN_004125A0`（`0x4125A0`）是退出清理，不是等待 |
| 4 | 绘制推进时钟 | `FUN_00405A90` 只读 `unit+0x08`，无写操作 |
| 5 | 每单位速度字段 | `unit+0xF6` 全库仅构造器 1 处写（§3.2 五条访问表），无运行期改速 |
| 6 | 剧情演出的 50 ms 是战斗帧率 | `FUN_00419DF0`（`0x419DF0`）是关卡/剧情对象的方法：`0x419E00 CMP ECX,0x32`（50 ms）后对一组单位手动调 `vtbl+0x78`，且**回绕时补调一次**（`0x419E2D`）。属演出路径，战斗内不走 |
| 7 | 时钟可暂停 | `[0x44A3C0]` 全库无第二写点，`FUN_00423A20` 无调用者（§3.2） |

---

## 5 末帧之后：回绕 + 状态位自增 + 收招

### 5.1 回绕推进路径（`FUN_004073E0`）

`[观察]` `unit+0x08 > 末帧` 时执行两件事（`0x407500`–`0x40751F`）：

1. `unit+0x08 = 首帧`（回绕）；
2. `flags20` 的 `0x600` 两位字段 **+1（模 4）**：`0x200 → 0x400`。

`[观察]` 下一拍 `FUN_00407550` 的 `uVar2 = flags20 & 0x600` 变成 `0x400`，走 `0x4075AD CALL 0x407000`（收招），**不再推进动画**。

`[观察]` **结论**：`unit+0x08` 确实会回到首帧，但**动作在同一拍就被收掉**，所以视觉上每个动作动画**只播一轮**。若实现成「回到首帧继续播」，会与原版不符（会多播、且收招被推迟）。

`[观察]` 自查（两条，均跑过）：

1. `0x600` 字段自增的掩码式对 7 组输入穷举，结果恒为「其他位不变、`0x600` 两位 +1 模 4」：`0x0000→0x0200`、`0x0200→0x0400`、`0x0400→0x0600`、`0x0600→0x0000`、`0x0027→0x0227`、`0x0207→0x0407`、`0xFFFF→0xF9FF`（后两例证明**不是**「无条件置 0x200」，而是字段自增）。
2. 写 `flags20` 的指针基址：`0x406175 LEA EDI,[ESI+0x20]`（`FUN_00406150` 头部），故 `0x40628E`/`0x40629D` 的 `MOV [EDI], …` 确实写 `unit+0x20`，不是别的结构。

`[观察]` 报错/异常路径之外，`0x600` 字段的完整取值状态：

| 取值 | 何时进入 | `FUN_00407550` 行为 |
|---|---|---|
| `0x000` | 单位构造后、尚未动作 | `FUN_00407550` 不被调用（bit2 未置），到不了这里 |
| `0x200` | **动作起始**：`FUN_00406150` 里 `0x406297 AND AH,0xFB`（清 0x400）+ `0x40629A OR AH,0x02`（置 0x200） | **推进一帧**，返回 0 |
| `0x400` | **本片段播完一轮**：`0x407517` 自增 | 若 `unit+0x125 != 0` 等；否则 `FUN_00407000` 收招 |
| `0x600` | `0x400` 再自增（本路径不可达，因 `0x400` 时不推进） | 同 `0x400`（走收招） |

### 5.2 单趟推进路径（`FUN_00405A00`）

`[观察]` 该函数把「播完一轮」通过**返回值 1** 交给调用者，自身不改 `flags20`。各调用者：

- 受击 `FUN_00406820`：`0x40682C CALL [EAX+0x78]` → `TEST EAX,EAX` → `0x406843 MOV EAX,1`（播完返回 1）→ `FUN_004076A0` 见 1 → `FUN_004076E0` 收尾。
- 走路 `FUN_004065D0`：`0x406623 CALL [EAX+0x78]`，**忽略返回值**（走路靠移动逻辑收尾，不靠动画播完）。

### 5.3 `unit+0x125` 是恒 0 的死字段

`[观察]` 全库对 `+0x125` 的 7 处访问（`objdump` grep `0x125]`）：

| 地址 | 指令 | 性质 |
|---|---|---|
| `0x404A05` | `mov word [esi+0x125], ax` | 构造器清零 |
| `0x405E2F` | `mov word [ecx+0x125], 0` | `FUN_00405E20` 清零 |
| `0x405E50` / `0x405E83` / `0x40759E` / `0x407853` | `cmp word [...+0x125], 0` | 只读判 0 |

`[观察]` **没有任何代码把它写成非 0** → `FUN_00407550` 的 `0x400 && 计数!=0` 等待分支**永不成立**。实现时可以直接删掉这个分支（它是原版未完成的「等收招计数」预留）。

### 5.4 全局旁路：`DAT_00448BAC == 0xF10D`

`[观察]` `FUN_00404700` 首行 `0x404708 CMP DWORD [0x448BAC], 0xF10D`，命中则**无条件放行**（并把时间戳置为 now）。

`[观察]` `DAT_00448BAC` 的写点只有三处，都在 `FUN_00420770`（`0x420770`，UI/脚本消息队列对象 `0x448900` 的取消息函数）：

```
0x420770  MOV AX, word [ECX+0x38]        ; 队列剩余
0x420790  MOV ECX, [ECX+0x8E]            ; 当前消息 id
0x420794  OR  CH, 0xF0                   ; 0x01xx → 0xF1xx
0x420797  MOV [0x448BAC], ECX
0x42079E  MOV [0x448BAC], 0              ; 无消息时清零
0x4207E9  MOV [0x448BAC], EDX            ; 另一路：id 原样写入（如 0x1070）
```

`[推断]` 所以 `0xF10C/0xF10D` 是 UI/脚本消息 id（低字节 `0x0C/0x0D` 加 `0xF0` 前缀后）。命中 `0xF10D` 时全单位动画**每拍都推进**（等于跳过 40 ms 门）。

`[未知]` `0xF10D` 具体由哪个交互产生（哪个菜单/按键把 `0x10D` 放进队列）。缺的是**实机触发条件**：静态上只能证明「某个 UI 消息会把时间门整段旁路」。**实现建议：不要复刻这个旁路**，除非要还原某个特定交互的加速演出。

### 5.5 各类动作的结束方式

| 动作 | 动作码 | 动画驱动 | 一轮结束后的收尾 | 证据 |
|---|---|---|---|---|
| 技能/攻击 | 0（块 3 起） | `FUN_00407550` → `FUN_004073E0`，40 ms/帧 | `flags20 0x200→0x400` → 下一拍 `FUN_00407000`（战报：`<名字>施展<技能>，造成敵方總共 N 點傷害。` / `我方生命力恢復了` / `擊退了敵人，得到黃金 N 兩！`，黄金加进 `App+6`）→ `FUN_004054C0` 结束行动 | §5.1、`0x407000`、字符串 `0x443740/0x443758/0x4437BC/0x4437B0` |
| 受击 | 2 | `FUN_004076A0` → `FUN_00406820` → `FUN_00405A00`，40 ms/帧 | 返回 1 → `FUN_004076E0`：清 `0x100` + `FUN_004058D0`（回待机首帧）+ `FUN_00405E80` + **`FUN_00404C80(unit, unit+0x3E)` 应用挂起伤害** + `unit+0x3E = 0` | `0x406820`、`0x4076E0`、`0x406850` |
| 走路 | 1 | `FUN_004067C0` → `FUN_004065D0` → `FUN_00405A00`，40 ms/帧；转向时改调 `vtbl+0x3C`（重取片段，**重置首帧**） | 移动逻辑收尾：`FUN_00405FA0` → `FUN_00405EE0`（清 bit0/bit2/bit3 + `FUN_004058D0` 回待机） | `0x4067C0`、`0x4065D0`、`0x405FA0` |
| 防御 | 3 | 片段只有 **1 帧**（全库 ac=3 的 248 项全是 1 帧） | 由回合/防御逻辑收尾，无需动画推进 | §7.3 数据 |
| 反击 | 0（技能块） | `FUN_00407720`（`0x407720`，bit13 `0x2000`）起手时**连调两次 `vtbl+0x78`**（`0x407777`/`0x40777E`），即起手先跳 2 帧；之后由 `FUN_004077A0` 接管 | 反击结算后回待机 | `0x407720` |
| 待机 | 0（块 3 首帧） | **不推进**（bit2 未置位，`FUN_00407550` 不被调用） | — | `0x4082D0` 派发链 |

`[推断]` **战斗内待机单位是静止的**（冻结在待机片段首帧），只有技能/走路/受击会动。这与「本工程此前只画每个动作首帧」的观感一致 —— 待机画首帧本来就是对的，需要补的是技能/走路/受击的逐帧。

---

## 6 动作切换时的重置

### 6.1 `FUN_00405820`（`0x405820`，vtable `+0x74`）—— 通用 set_action

`[观察]` 逐一汇编（`0x405820` 是 Ghidra 空洞，以下为 `objdump`）：

```
0x405820  PUSH ESI ; PUSH EDI
0x405822  MOV EDI, [ESP+0xC]        ; action（参数）
0x405826  MOV ESI, ECX              ; unit
0x405828  CMP word [ESI+0x11E], DI   ; ★ 当前动作码 == 目标动作码？
0x40582F  JE  0x405875               ; ★ 是 → 直接返回，不重置！
0x405831  CALL 0x410A20              ; 精灵链表重排（前）
0x405836  MOV AX, word [ESI+0x6]     ; cls = unit+6
0x40583A  PUSH EDI                   ; action
0x40583B  PUSH EAX                   ; cls
0x40583C  MOV ECX, 0x4482D0          ; &MAN_OBJ
0x405841  MOV word [ESI+0x11E], DI   ; ★记录动作码
0x405848  CALL 0x41BF80              ; 找「第一个 action_code==0 的块首」
0x40584D  MOVSX CX, byte [ESI+0x122] ; 朝向
0x405855  ADD EAX, ECX               ; 片段下标 = 块首 + 朝向
0x405857  MOVSX EDX, AX
0x40585A  MOV word [ESI+0x120], AX   ; ★ unit+0x120 = 片段下标
0x405861  MOV EAX, [0x4482DA]        ; 表B
0x405866  MOV CX, word [EAX+EDX*8]   ; 表B[idx].+0 = 首帧
0x40586A  MOV word [ESI+0x8], CX     ; ★★★ unit+0x08 = 首帧
0x405870  CALL 0x410A20              ; 精灵链表重排（后）
0x405875  POP EDI ; POP ESI ; RET 4
```

`[观察]` **两点关键**：

1. **重置**：`unit+0x08 = 表B[新片段].首帧`，逐字确认；
2. **同动作早退**：`unit+0x11E == action` 时**什么都不做**。所以「每帧都调 set_action(当前动作)」不会打断动画 —— 这一点对复刻很重要（否则待机/走路会永远卡在第 0 帧）。

### 6.2 其余三个 set_action 变体

| 函数 | 地址 | 动作码来源 | 是否重置首帧 | 备注 |
|---|---|---|---|---|
| `FUN_00405820` | `0x405820` | 入参 | **是**（`0x40586A`） | vtable `+0x74`；同动作早退 |
| `FUN_004058D0` | `0x4058D0` | 固定 0 | **是**（`0x40591C`） | 通用「回到待机」；`flags20 & 0x80`（防御姿态）时改调 `FUN_004059E0` = `set_action(3)` |
| `FUN_00405930` | `0x405930` | 固定 0 + `k = unit+0x7C` | **是**（`0x405977`） | **技能起手**：`FUN_0041BFD0(MAN, cls, 0, k)` = 块首 + k*4 |
| `FUN_00405990` | `0x405990` | 固定 1（走路块） | **是**（`0x4059BB`） | 但 `0x4059A4 ADD EAX,0x2` → 强制朝向 2（向下），用于剧情摆位 |
| `FUN_00405890` | `0x405890` | `unit+0x11E`（当前动作码） | **是**（`0x4058C8`） | vtable `+0x3C`；朝向变了但动作不变时用 |
| `FUN_004059D0/9E0/9F0` | `0x4059D0/0x4059E0/0x4059F0` | 常量 1 / 3 / 2 | 转调 | 薄包装：`mov eax,[ecx]; push N; call [eax+0x74]`，即 `set_action(N)` |

`[观察]` `FUN_00405930` 汇编（技能起手）：

```
0x405930  PUSH ESI ; MOV ESI,ECX
0x405933  CALL 0x410A20
0x405938  MOV AX, word [ESI+0x7C]    ; k（= skill+0x03 抄进来的动作组号）
0x40593C  MOV CX, word [ESI+0x6]     ; cls
0x405940  PUSH EAX ; PUSH 0 ; PUSH ECX
0x405944  MOV ECX, 0x4482D0
0x405949  MOV word [ESI+0x11E], 0    ; 动作码 = 0
0x405952  CALL 0x41BFD0              ; 块首 + k*4
0x405957  MOVSX DX, byte [ESI+0x122] ; 朝向
0x40595F  ADD EAX, EDX
0x405961  MOV word [ESI+0x120], AX
0x405968  MOV ECX, [0x4482DA]
0x405971  MOV DX, word [ECX+EAX*8]   ; 首帧
0x405977  MOV word [ESI+0x8], DX     ; ★ unit+0x08 = 首帧
0x40597B  CALL 0x410A20
```

### 6.3 动作起始还要回填时间戳（三处一致）

`[观察]` 三个「开始动作」的函数都在设置完动作后，把 `unit+0xFA` 回填成 `now - interval`，保证**下一拍立即推进**（当拍不动画，因为 `unit+0x08` 已是首帧）：

| 函数 | 动作 | 回填代码 |
|---|---|---|
| `FUN_00406150`（技能施放） | bit2 + `0x200` + `set_action(k)` | `0x40629F MOV EBX,[ESI+0xF6]` / `0x4062A5 CALL 0x423A30` / `0x4062AA SUB EAX,EBX` / `0x4062AF CALL 0x4046F0(&unit+0x20, now-40)` |
| `FUN_00406850`（受击起始） | `0x100` + `set_action(2)` | `0x4068CF MOV EBP,[ESI+0xF6]` / `0x4068D5 CALL 0x423A30` / `0x4068DA SUB EAX,EBP` / `0x4068DF CALL 0x4046F0` |
| `FUN_00405F20`（起步移动，vtable `+0x80`） | bit0 + `set_action(1)` | `0x405F6A MOV EBX,[ESI+0xF2]` / `0x405F70 CALL 0x423A30` / `0x405F75 SUB EAX,EBX` / `0x405F7A CALL 0x4046F0` |

`[观察]` `FUN_004046F0`（`0x4046F0`）就是 `*(u32*)(unit+0xFA) = 参数`（Ghidra 反编译确认，`this+0xDA` 其中 `this = unit+0x20`）。

### 6.4 朝向变化也会重置

`[观察]` 走路时 `FUN_004065D0`（`0x4065D0`）：

```
0x4065FB  CALL 0x41E330                     ; 由位移算新朝向
0x406608  ...
0x40660B  CMP AX, CX                        ; 新朝向 == 旧朝向？
0x40660E  JE  0x40661F
0x406610  MOV EDX,[ESI] ; MOV ECX,ESI
0x406614  MOV byte [ESI+0x122], AL          ; 写新朝向
0x40661A  CALL [EDX+0x3C]                   ; ★ 重取片段（FUN_00405890 → 重置 unit+0x08 首帧）
0x40661D  JMP 0x406626
0x40661F  MOV EAX,[ESI] ; MOV ECX,ESI
0x406623  CALL [EAX+0x78]                   ; 朝向没变 → 推进一帧（FUN_00405A00）
```

`[推断]` 即 **转身 = 换朝向片段 = 动画从新的首帧重新开始**；同一朝向下每 40 ms 推进一帧。这是「4 项一组 = 4 个朝向、各自一段独立动画」的直接体现。

---

## 7 MAN.LIB 表A/表B 实测与动画的关系

### 7.1 结构闭合（自校验）

`[观察]` 数据来自自写解析脚本（**非 REA**；一次性脚本已随 2026-12-01 工作区清理删除，解析口径见本节数值）：

```
MAN.LIB 大小 = 51,629,103
15 B 头：'LIB\0' ver=1  u16@+5 条目数=26021  u16@+7 表B数=1620  u16@+9 表A数=72  u32@+0xB 表A偏移=51,121,168
表A 在 51,121,168；表B 在 51,121,168 + 72*8 = 51,121,744；
19 B 条目表在 51,121,744 + 1620*8 = 51,134,704
闭合：51,134,704 + 26,021*19 = 51,629,103 == 文件大小  ✔
```

### 7.2 表结构

| 表 | 项大小 | 字段 | 实测 |
|---|---|---|---|
| 表A（72 项 = 职业/形象类） | 8 B | `u16 首片段下标, u16 末片段下标, u16 项数, u16 0` | 相邻类严格首尾相接（`last+1 == next.first`，71/71 成立）；`sum(项数) = 1620 = 表B 项数` |
| 表B（1620 项） | 8 B | `u16 首帧, u16 末帧, u16 帧数, u16 动作码` | **1620/1620 满足 `末帧-首帧+1 == 帧数`**；405 个 4-项块里 **0 个**四朝向动作码不一致 |
| 19 B 条目 | 19 B | 见既有《ShuiHu-PANEL压缩格式.md》 | 26,021 条 |

`[观察]` 表A/表B 的**下标空间不同**：`表A[cls]` 给的是**表B 下标区间**；`表B[i].+0/+2/+4` 用的是**19 B 条目下标**。`unit+0x120` 存表B 下标，`unit+0x08` 存 19 B 条目下标 —— 这是本任务最容易混淆的一点。

### 7.3 每组 4 项 = 4 个朝向，块首的动作码决定块性质

`[观察]` `cls0`（表A[0] = `{0, 39, 40, 0}`，共 10 块）：

| 块 | 表B 下标 | 动作码 | 帧数/朝向 | 片段内容 |
|---|---|---|---|---|
| 0 | 0..3 | 1 | 11 | 走路（4 朝向各 11 帧） |
| 1 | 4..7 | 2 | 21 | 受击 |
| 2 | 8..11 | 3 | 1 | 防御（单帧） |
| 3 | 12..15 | 0 | 27 | 待机 / 技能 k=0 |
| 4 | 16..19 | 0 | 31 | 技能 k=1 |
| 5 | 20..23 | 0 | 31 | 技能 k=2 |
| 6 | 24..27 | 0 | 26 | 技能 k=3 |
| 7 | 28..31 | 0 | 36 | 技能 k=4 |
| 8 | 32..35 | 0 | 28 | 技能 k=5 |
| 9 | 36..39 | 0 | 1 | 技能 k=6（单帧） |

`[观察]` `cls1`（表A[1] = `{40, 67, 28, 0}`，7 块）：走路 `40..43`(11 帧)、受击 `44..47`(16)、防御 `48..51`(1)、ac=0 块 `52..55`(24) / `56..59`(27) / `60..63`(30) / `64..67`(30)。
`[观察]` `cls2`（表A[2] = `{68, 115, 48, 0}`，12 块）：走路 `68..71`(11)、受击 `72..75`(16)、防御 `76..79`(1)、ac=0 块 8 个（19/31/27/31/26/24/24/1 帧）。

`[观察]` 全库统计（1620 项）：

| 动作码 | 项数 | 解释 |
|---|---|---|
| 0 | 836 | 209 个块 × 4 朝向（待机/技能动作块，每类 1..8 块） |
| 1 | 288 | **72 类 × 4 朝向 = 288** → 每个职业都有走路块 |
| 2 | 248 | 62 类 × 4 朝向（10 类无受击块） |
| 3 | 248 | 62 类 × 4 朝向（10 类无防御块） |

`[推断]` 即 **块 0/1/2 在每类里位置固定为 走路/受击/防御**（由动作码 1/2/3 标出，但索引上恒为前 3 块），**块 3 起全部是动作码 0**（待机 + 技能动作组，`k = 块序号 − 3`）。`FUN_0041BF80(MAN, cls, 0)` 取的「第一个 ac==0 的块」= 块 3 = 待机块；`FUN_0041BFD0(MAN, cls, 0, k)` = 块 3 + k。

`[观察]` 这与既有记忆里「cls0 的 k=0/1/2 三块美术完全相同」的现象一致：那是**同一职业三个技能动作块恰好画得一样**，不是取帧错误。

### 7.4 段触发（`unit+0x90` / `unit+0x72`）与动画时钟的耦合

`[观察]` `FUN_004073E0` 推进完一帧后立刻检查技能段表（`0x407429`–`0x4074E1`）：

```
0x407411  MOV AX, word [ESI+0x7A]      ; 技能类别
0x407415  CMP AX, 8 ; JZ  跳过
0x40741F  CMP AX, 9 ; JZ  跳过
0x407429  CMP word [ESI+0x90], 4 ; JG 跳过   ; 段序号 <= 4
0x40743A  CALL 0x408A50                ; skill = 当前 58 B 技能记录
0x40743F  MOVSX ECX, word [ESI+0x90]   ; i = 段序号
0x407446  MOVSX EBX, word [ESI+8]      ; cur
0x40744D  MOVSX EBP, DI                ; first（表B[idx].+0）
0x407453  SUB EBX, EBP                 ; cur - first
0x407455  MOVSX EBP, word [EDX+0x1C]   ; 触发帧 = s16(skill + i*6 + 0x1C)
0x407459  CMP EBX, EBP
0x40745C  JNZ 跳过                     ; 不在触发帧
  …按 skill+0x1E 倍率结算（单体 / 范围）…
0x4074E1  INC word [ESI+0x90]          ; ★ 段序号 +1
```

`[推断]` 即**段触发的时钟基准就是 `unit+0x08 − 片段首帧`**（与任务书给的既有结论一致），所以多段伤害的落点由「动画播到第几帧」决定 —— 动画时钟一旦不对，段伤害就会错拍。这也意味着：**动画播完一轮 = 所有触发帧都已过**，收招结算不会漏段。

---

## 8 可实现的 C 伪代码 `anim_tick()`

### 8.1 前置数据结构

```c
/* MAN 表B 项（8 B），表B 由 MAN 对象 +0x0A 指针给出 */
typedef struct {
    uint16_t first;    /* +0 首帧 = 19 B 条目下标 */
    uint16_t last;     /* +2 末帧 */
    uint16_t count;    /* +4 帧数 == last-first+1 */
    uint16_t action;   /* +6 动作码：0 待机/技能块, 1 走路, 2 受击, 3 防御 */
} man_seg_t;

/* 只列动画相关字段；偏移即原版偏移 */
typedef struct unit {
    /* +0x00 */ void   *vptr;
    /* +0x04 */ uint16_t flags4;        /* bit0 参与更新, bit1 可见 */
    /* +0x06 */ int16_t  cls;           /* 形象类 = HUMAN 职业索引 */
    /* +0x08 */ int16_t  frame;         /* ★当前 19B 条目下标（动画时钟） */
    /* +0x0A */ int16_t  gx;
    /* +0x0C */ int16_t  gy;
    /* +0x0E */ int16_t  gz;
    ...
    /* +0x20 */ uint32_t flags20;       /* bit0 移动, bit2 动作动画, 0x100 受击, 0x600 轮次 */
    ...
    /* +0x7A */ int16_t  skill_class;   /* 技能类别 8/9 特判 */
    /* +0x7C */ uint16_t action_k;      /* 技能动作块 k = skill+0x03 */
    /* +0x90 */ int16_t  seg_index;     /* 攻击段序号 0..4 */
    /* +0xF2 */ uint32_t move_interval_ms;  /* = 40 */
    /* +0xF6 */ uint32_t frame_interval_ms; /* = 40 ★ */
    /* +0xFA */ uint32_t last_tick_ms;      /* 上次推进时刻 */
    /* +0x11E */ uint16_t action_code;      /* 0/1/2/3 */
    /* +0x120 */ int16_t  seg;              /* ★当前表B 下标 = 块首 + k*4 + 朝向 */
    /* +0x122 */ int8_t   facing;           /* 0..3 */
    /* +0x125 */ uint16_t wait_cnt;         /* 恒 0 */
} unit_t;
```

### 8.2 核心：`anim_tick()`

```c
/* ============================================================
 * 全局毫秒时钟：原版 FUN_00423A30 = GetTickCount() - 基准
 * 单调递增、不暂停（基准在本 EXE 内只有启动时写一次）
 * ============================================================ */
static uint32_t g_clock_base_ms = 0;      /* 原版 [0x44A3C0] */

static uint32_t anim_clock_now(void) {    /* 原版 FUN_00423A30 */
    return (uint32_t)GetTickCount() - g_clock_base_ms;
}

/* ============================================================
 * 时间门：原版 FUN_00404700(unit+0x20, unit+0xF6)
 * 返回 1 = 本拍可以推进一帧
 * 注意：是「严格大于」，且放行后把时间戳置为 now（不是 += interval）
 * ============================================================ */
static int anim_gate(unit_t *u, uint32_t interval_ms) {
    uint32_t now = anim_clock_now();

    /* 原版 0x404708 的旁路：UI 消息 == 0xF10D 时整段跳过时间门。
       复刻建议：默认不实现（见报告 §5.4）。 */
    if (g_ui_message_id == 0xF10D) {      /* g_ui_message_id = 原版 [0x448BAC] */
        u->last_tick_ms = now;
        return 1;
    }
    if (interval_ms < (uint32_t)(now - u->last_tick_ms)) {
        u->last_tick_ms = now;
        return 1;
    }
    return 0;
}

/* ============================================================
 * 把 flags20 的 0x600 两位字段 +1（模 4）
 * 原版 0x407504..0x40751F 的掩码表达式等价于：
 *   0x000 -> 0x200, 0x200 -> 0x400, 0x400 -> 0x600, 0x600 -> 0x000
 * ============================================================ */
static uint32_t bump_600(uint32_t f) {
    uint32_t t = ((f & ~0x1FFu) + 0x200u) ^ f;
    return (t & 0x600u) ^ f;
}

/* 技能段结算回调：原版 0x407437..0x4074E1，见报告 §7.4 */
extern void anim_skill_segment_check(unit_t *u, int16_t seg_first);

/* ============================================================
 * ★ 主交付：每调用一次 = 推进一帧（原版 FUN_004073E0）
 *   调用者必须先过 anim_gate()。
 *   返回：永远 0（原版如此；状态推进通过 flags20 体现）
 * ============================================================ */
int anim_tick(unit_t *u, const man_seg_t *tabB)
{
    const man_seg_t *s = &tabB[u->seg];

    /* 1) 钳位：当前帧落后于片段首帧（构造后首次、或换片段漏置）时先对齐，不动画 */
    if (u->frame < (int16_t)s->first) {
        u->frame = (int16_t)s->first;
        return 0;
    }

    /* 2) ★ 推进一帧，恒 1 */
    u->frame++;

    /* 3) 技能段触发（仅当 类别 != 8/9 且段序号 <= 4） */
    if (u->skill_class != 8 && u->skill_class != 9 && u->seg_index <= 4)
        anim_skill_segment_check(u, (int16_t)s->first);

    /* 4) 末帧之后：回绕首帧 + 轮次字段 +1（= 下一拍收招） */
    if (u->frame > (int16_t)s->last) {
        u->frame = (int16_t)s->first;         /* ★ 回绕 */
        u->flags20 = bump_600(u->flags20);    /* ★ 0x200 -> 0x400 */
        if (u->skill_class == 8 || u->skill_class == 9)
            skill_apply_flat(u, 100);         /* 原版 FUN_004072E0(u,100) */
    }
    return 0;
}

/* ============================================================
 * 每帧驱动（原版 FUN_00407550，由 FUN_004082D0 在 flags20 bit2 时调用）
 * 返回：0 = 本拍无收招；1 = 本拍执行了收招
 * ============================================================ */
int anim_driver(unit_t *u, const man_seg_t *tabB)
{
    if (!anim_gate(u, u->frame_interval_ms))     /* 0x407554 / 0x40755E */
        return 0;

    switch (u->flags20 & 0x600) {                 /* 0x40756C / 0x407574 */
    case 0x200:                                   /* 播放中 → 推进一帧 */
        sprite_list_begin(u);                     /* 原版 FUN_00410A20 */
        anim_tick(u, tabB);
        sprite_list_end(u);                       /* 原版 FUN_00410A20 */
        return 0;

    case 0x400:                                   /* 播完一轮 */
        if (u->wait_cnt != 0)                     /* 原版 0x40759E；实测恒 0，可删 */
            return 0;
        /* fallthrough：收招 */

    default:                                      /* 0x4075AD */
        anim_finish_action(u);                    /* 原版 FUN_00407000：战报 + 黄金 */
        unit_end_action(u);                       /* 原版 FUN_004054C0 */
        return 1;
    }
}

/* ============================================================
 * 单趟推进（原版 FUN_00405A00，vtable+0x78）
 * 返回 1 = 本片段已播完一轮（由调用者收尾）
 * 受击 / 走路用它，不用 anim_driver
 * ============================================================ */
int anim_step_once(unit_t *u, const man_seg_t *tabB)
{
    const man_seg_t *s = &tabB[u->seg];

    if (u->frame < (int16_t)s->first) {           /* 0x405A19..0x405A25 */
        u->frame = (int16_t)s->first;
        return 0;
    }
    u->frame++;                                   /* 0x405A2B..0x405A31 */
    if (u->frame <= (int16_t)s->last)             /* 0x405A2E/0x405A36 */
        return 0;
    u->frame = (int16_t)s->first;                 /* 0x405A38 回绕 */
    return 1;                                     /* 0x405A3C ★ 播完一轮 */
}

/* 受击 tick（原版 FUN_004076A0 + FUN_00406820，flags20 0x100 时调用） */
int anim_driver_hit(unit_t *u, const man_seg_t *tabB)
{
    if (!anim_gate(u, u->frame_interval_ms))      /* 0x4076A3 */
        return 0;
    sprite_list_begin(u);
    int done = anim_step_once(u, tabB);           /* 原版 FUN_00406820 */
    sprite_list_end(u);
    if (done)
        anim_finish_hit(u);                       /* 原版 FUN_004076E0：
                                                       清 0x100 → set_action 待机
                                                       → 应用挂起伤害 unit+0x3E
                                                       → unit+0x3E = 0 */
    return 1;
}
```

### 8.3 动作切换（原版四个 set_action）

```c
/* 表B 查找：原版 FUN_0041BF80(MAN, cls, action) —— 在 表A[cls] 区间内步进 4，
   返回第一个 表B[块首].action == action 的块首；找不到返回区间首
   调用方传 action=0 → 得到「待机/技能块」= 块 3 */
int16_t man_find_block(const man_t *m, int16_t cls, int16_t action)
{
    int16_t f0 = m->tabA[cls].first, f1 = m->tabA[cls].last;
    for (int16_t f = f0; f <= f1; f += 4)
        if (m->tabB[f].action == action)
            return f;
    return f0;
}

/* 原版 FUN_0041BFD0(MAN, cls, action, k) = man_find_block(...) + k*4 */
int16_t man_find_block_k(const man_t *m, int16_t cls, int16_t action, int k)
{
    return man_find_block(m, cls, action) + k * 4;
}

/* ★ 通用 set_action（原版 FUN_00405820，vtable+0x74）；action = 0/1/2/3 */
void anim_set_action(unit_t *u, const man_t *m, int action)
{
    if (u->action_code == (uint16_t)action)       /* ★★ 同动作 → 不重置（0x405828/0x40582F） */
        return;

    sprite_list_begin(u);                         /* 0x405831 */
    u->action_code = (uint16_t)action;            /* 0x405841 */
    int16_t base   = man_find_block(m, u->cls, 0);/* 0x405848 恒用 action=0 */
    u->seg         = base + u->facing;            /* 0x40585A */
    u->frame       = m->tabB[u->seg].first;       /* ★★★ 0x40586A 重置首帧 */
    sprite_list_end(u);                           /* 0x405870 */
}

/* 原版 FUN_004058D0：无条件回待机（不带同动作早退；防御姿态走 set_action(3)） */
void anim_reset_to_idle(unit_t *u, const man_t *m)
{
    if (u->flags20 & 0x80) {                      /* 0x4058D3 */
        anim_set_action(u, m, 3);                 /* 原版 FUN_004059E0 = set_action(3) */
        return;
    }
    sprite_list_begin(u);
    u->action_code = 0;                           /* 0x4058F1 */
    u->seg   = man_find_block(m, u->cls, 0) + u->facing;   /* 0x4058FA..0x40590C */
    u->frame = m->tabB[u->seg].first;             /* ★ 0x40591C 重置首帧 */
    sprite_list_end(u);
}

/* ★ 技能起手（原版 FUN_00405930）；k = skill+0x03 → unit+0x7C */
void anim_set_skill(unit_t *u, const man_t *m, int k)
{
    sprite_list_begin(u);
    u->action_code = 0;                           /* 0x405949 */
    u->seg   = man_find_block_k(m, u->cls, 0, k) + u->facing;  /* 0x405952..0x405961 */
    u->frame = m->tabB[u->seg].first;             /* ★ 0x405977 重置首帧 */
    sprite_list_end(u);
}

/* ★ 动作起始的三处统一「回填时间戳」（原版 0x4062AF / 0x4068DF / 0x405F7A） */
static void anim_backdate(unit_t *u, uint32_t interval_ms)
{
    u->last_tick_ms = anim_clock_now() - interval_ms;   /* 下一拍必定过门 */
}

/* 技能施放（原版 FUN_00406150 尾部）：进动作态 + 起手 + 回填 */
void unit_start_skill(unit_t *u, const man_t *m, int k)
{
    unit_face_target(u);                          /* 原版 FUN_00405C60 */
    u->flags20 &= ~0x8u;                          /* 0x406288 */
    u->flags20 |= 0x4u;                           /* 0x40628B ★ 进动作态 */
    anim_set_skill(u, m, k);                      /* 0x406290 */
    u->flags20 &= ~0x400u;                        /* 0x406297 等价把 0x600 字段清成 0x200 */
    u->flags20 |= 0x200u;                         /* 0x40629A */
    anim_backdate(u, u->frame_interval_ms);       /* 0x40629F..0x4062AF */
    battle_action_count_inc(u);                   /* 原版 FUN_00405E20 */
}

/* 受击起始（原版 FUN_00406850） */
void unit_start_hit(unit_t *u, const man_t *m, int16_t dmg)
{
    spawn_damage_text(u, dmg);                    /* 原版 new(0x46) + FUN_00416940 */
    if (u->flags20 & 0x100u) {                    /* 0x4068AE 已在受击态 → 仅累加 */
        u->pending_dmg += dmg;                    /* unit+0x3E */
        return;
    }
    u->pending_dmg = dmg;                         /* 0x4068BA 挂起伤害 */
    u->flags20 |= 0x100u;                         /* 0x4068C2 ★ 进受击动画 */
    anim_set_action(u, m, 2);                     /* 0x4068CA 原版 FUN_004059F0 */
    anim_backdate(u, u->frame_interval_ms);       /* 0x4068CF..0x4068DF */
    battle_action_count_inc(u);
}

/* 走路一步（原版 FUN_004065D0）：朝向变了就重取片段，否则推进一帧 */
void unit_walk_step(unit_t *u, const man_t *m, int8_t new_facing)
{
    if (new_facing != u->facing) {                /* 0x40660B */
        u->facing = new_facing;                   /* 0x406614 */
        u->seg   = man_find_block(m, u->cls, u->action_code) + u->facing;  /* 0x40661A → FUN_00405890 */
        u->frame = m->tabB[u->seg].first;         /* ★ 换朝向 = 重置首帧 */
    } else {
        anim_step_once(u, m);                     /* 0x406623 忽略返回值 */
    }
}
```

### 8.4 接到现有 Win11 实现的四条建议

1. **不要「每帧 +1」**：必须实现 `anim_gate()`（`GetTickCount` 差值 > `frame_interval_ms`），否则动画速度随实现帧率漂移，且多段伤害会错拍。
2. **待机保持静止**：当前「只画首帧」对待机是正确的；要补的是 `bit2`（技能）、`bit0`（走路）、`0x100`（受击）三条路径。
3. **`anim_set_action` 必须有「同动作早退」**：`unit+0x11E == action` 时 return，否则每拍调用会把动画钉死在首帧。
4. **`unit+0xF6 = 40` 不要外露成可调参**：原版无改速入口；若要为「快进」提供选项，应作为重实现层的独立倍率，而不是改这个字段的语义。

---

## 9 与既有报告的差异 / 修正

| # | 既有表述 | 本报告结论 | 依据 |
|---|---|---|---|
| 1 | `FUN_00407550` 每帧 `(flags20 & 0x600)==0x200 → FUN_004073E0`（成立） | 补全：前面还有一道 **`FUN_00404700(unit+0xF6)` 毫秒时间门**；`0x200` 分支返回 0，`0x400` 走收招 | `0x407554`/`0x40755E`、§3.5 |
| 2 | 「到末帧后循环」 | **回绕首帧成立，但不是无限循环**：同段代码把 `0x600` 字段 +1（`0x200→0x400`），下一拍即收招，视觉上只播一轮 | `0x407500`–`0x40751F`、§5.1 |
| 3 | 「无显式速度字段」 | 有：**`unit+0xF6`（40 ms）**；另有 `unit+0xF2`（40 ms，移动） | `0x4047EC`/`0x4047F2`、§3.2 |
| 4 | 「`unit+0x125` 是收招等待计数」 | 字段存在但**全库只写 0**，对应分支是死代码 | §5.3 |
| 5 | 「`unit+0x08` = 19 B 条目下标（成立）」 | 补全与 `unit+0x120` 的关系：`unit+0x120` 是表B 下标，`表B[idx].+0` 才是 `unit+0x08` 的起点 | §2、§7.2 |
| 6 | MAN 表B 字段顺序（任务书 `{首帧,末帧,帧数,动作码}`） | **数据实测 1620/1620 成立**；另确认「4 项 = 4 朝向」且四朝向动作码恒同 | §7.2/§7.3 |

---

## 10 剩余未知

| 编号 | 未知 | 缺什么才能定 | 对本任务的影响 |
|---|---|---|---|
| U1 | **实机 App tick 周期 P** → 实际 fps 的精确值 | 实机（或已知性能的虚拟机）抓帧/打点；静态只能给 `ceil((40+ε)/P)*P` 的公式与 20–24 fps 区间 | 只影响「帧间隔取 40 还是 50 ms」，不影响架构 |
| U2 | `DAT_00448BAC == 0xF10D` 的**产生条件**（哪个交互把 `0x10D` 放进 `0x448900` 队列） | 实机复现「动画突然加速」时抓消息；或补完 `0x448900` 队列的事件源 | 只影响旁路是否复刻，默认不实现 |
| U3 | `unit+0xF6` / `unit+0xF2` 是否被**非单位对象**同偏移复用 | 目前 5 条 `+0xF6` 访问全落在 `0x4047..0x4077`（单位区），无外部写；但 `unit+0xF2` 有 4 条 `mov` 读，未逐一归属 | 低；若有外部写则「恒定 40」需再确认 |
| U4 | 走路动画与**格步**的相位关系（每格固定几帧？还是按时间自由跑？） | `FUN_00406720`/`FUN_00405FA0` 的格步计数（`unit+0x110`/`unit+0x8C`）与动画帧是否锁相未验证 | 只影响走路观感，不影响技能/受击 |
| U5 | `FUN_00407000` 里「反击技」分支（`0x443808` 字符串『施展反擊技，』）的触发条件 | `flags20 & 0x1000` 的置位点（`FUN_00407880` 语义）未展开 | 只影响战报文案选择 |
| U6 | `unit+0x90` 段序号到 5 之后的行为（`>4` 直接跳过段检查） | 已观察「跳过」，但「是否还有第二次机会」未验证；不影响动画本身 | 低 |

---

## 11 取证清单

### 11.1 REA（Ghidra 12.1.4）证据

| Evidence ID | 操作 | 用途 |
|---|---|---|
| `ev_b823f7e2…407372` | `analyze_function 0x4073E0` | `FUN_004073E0` 完整反编译 + 汇编 + 值流（动画推进主体） |
| `ev_a2f19387…57266f` | `analyze_function 0x407000` | `FUN_00407000` 反编译（收招战报 + 调 `FUN_004054C0`） |
| `ev_7cf4ea20…3899ec34` | `analyze_function 0x407550` | `FUN_00407550` 完整反编译（时间门 + 三路分支） |
| `ev_6b968067…5b2cc865` | `procedure_pseudo_code 0x404700` | `FUN_00404700` 毫秒时间门 |
| `ev_0c2c2210…4af187fcb` | `procedure_pseudo_code 0x423A30` | 时钟源 = `GetTickCount() - 基准` |
| `ev_e582d3ff…7697eff00` | `procedure_pseudo_code 0x41BF80` | 动作块首查找（步进 4，比 `+6` 动作码） |
| `ev_3e6c15b3…02b44a690c` | `procedure_pseudo_code 0x41BFD0` | 块首 + k*4（技能动作块） |
| `ev_5e0d5fd1…7bb0c46` | `procedure_pseudo_code 0x41C080` | `unit+0x08` → 19 B/15 B 条目（15 B/条、19 B/条） |
| `ev_0d637162…9bc1f9e` | `procedure_pseudo_code 0x4046F0` | `unit+0xFA` 时间戳 setter |
| `ev_609f55cf…ca43f3` | `resolve_containing_procedure 0x40830F` | 确认该地址 `not_in_procedure`（Ghidra 空洞 → 转 objdump） |

### 11.2 非 REA 取证（标注）

- `REA\tools\mingw\mingw32\bin\objdump.exe -d -M intel ShuiHu.org` → 临时反汇编 `shuihu.asm`（4,431,899 B；一次性产物，已随 2026-12-01 清理删除，上列命令可复现）。所有空洞函数（`FUN_00405820`/`FUN_004058D0`/`FUN_00405930`/`FUN_00405A00`/`FUN_00405EE0`/`FUN_00406150`/`FUN_00406820`/`FUN_00406850`/`FUN_00407000` 尾部/`FUN_004082D0`/`FUN_0040E0B0`/`FUN_00401C60`/`FUN_004129E0`/主泵/`FUN_00419DF0`）的汇编均取自该文件。
- 自写 `man_dump.py`（一次性，已随 2026-12-01 清理删除）→ MAN.LIB 表A/表B 全量解析与闭合校验（`1620/1620`、`sum(表A.项数)=1620`、`71/71` 区间相接）。
- 自写 `pe_probe.py`（一次性，已随 2026-12-01 清理删除）→ PE 段表 + 单位 vtable `0x43B700` 48 槽 dump（确认 `+0x70=FUN_004082D0`、`+0x74=FUN_00405820`、`+0x78=FUN_00405A00`、`+0x4C=FUN_00405A90`）。
- 全库偏移扫描：`grep '0xf6]'`（5 条）、`grep '0x125]'`（7 条）、`grep '4482da'`（8 条）、`grep '0x600'`（4 条）、`grep 'call [reg+0x78]'`（10 条）。

---

## 12 变更记录

| 日期 | 版本 | 变更 |
|---|---|---|
| 2026-11-17 | v1.0 | 首版。定案：动画推进 = `FUN_004073E0`（+1/次）受 `FUN_00404700` 毫秒门控（`unit+0xF6=40 ms`）；末帧后回绕 + `0x600` 字段自增（`0x200→0x400`）→ 下一拍收招，故只播一轮；4 个 set_action 全部重置 `unit+0x08` 为首帧（`FUN_00405820` 同动作早退）；MAN 表A/表B 全量数据闭合校验通过 |