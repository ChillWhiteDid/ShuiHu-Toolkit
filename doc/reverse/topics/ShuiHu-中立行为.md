# ShuiHu 中立单位（team==1）行为定案

> 状态：**v1.0（2026-11-17）**
> 目标：`WorkingDir\ShuiHu\ShuiHu\ShuiHu.org`（PE32/x86，SHA-256 `f892318bd6119b42d2b9111298dc3055a02135c29329f80cb835387240b31787`）
> 工具：REA MCP（Ghidra 12.1.4），地址一律 **VA**（= RVA + `0x400000`）
> 关联：`ShuiHu-战斗系统.md`（战斗时序/伤害）、`ShuiHu-技能与朝向.md`（技能取数）、`ShuiHu-PAB脚本格式.md`（胜负条件）

---

## 0. 结论速查

| 问题 | 结论 | 证据等级 |
|---|---|---|
| `0x408010` 是什么 | **`FUN_00408010`（106 B，完整函数，不是 Ghidra 空洞）**，= `FUN_00408080` 的第 ④ 级 AI 决策体 | [观察] |
| 判敌对函数 | **`FUN_004078d0`（41 B）= `A≠B 且 (A==2 或 B==2)`** | [观察] |
| 中立(1) 对 我方(0) | **非敌对**：互不打 | [观察] |
| 中立(1) 对 敌方(2) | **敌对**：中立会主动打敌方 | [观察] |
| 中立会不会主动移动/攻击 | **会**：与敌方阵营共用同一套 AI 决策体，主动寻敌 → 移动 → 攻击 | [观察] + [推断] |
| 中立的目标集合 | 恒等于「场上全部 `team==2` 的存活单位」，与自身位置无关地搜索 | [观察] |
| 我方能否打中立 | **不能**：攻击/伤害/范围技/选目标全部过 `is_hostile`，0↔1 返回 0 | [观察] |
| 中立能否被打 | 能：敌方 `team==2` 的 AI 把 0 和 1 都当敌人 | [观察] |

**一句话**：原版敌对规则不是「team 不同即敌对」，而是 **「team 2 是唯一敌人」**——0 和 1 互为友军，2 打 0/1，0/1 打 2，同号不互打。中立单位 = **友军阵营**，不是「第三方」。

---

## 1. 可直接实现的规则

### 1.1 `is_hostile()`（对应 `FUN_004078d0`）

```c
/* 原版 FUN_004078d0(cand, self)：cand 是否把 self 当敌人
 * 注意：对称 —— is_hostile(a,b) == is_hostile(b,a) */
int is_hostile(int cand_team, int self_team)
{
    if (cand_team == self_team)          return 0;   /* 同阵营永不敌对 */
    if (cand_team != 2 && self_team != 2) return 0;  /* 双方都不是 team 2 → 不敌对 */
    return 1;
}
```

敌对矩阵（行 = 候选 `cand`，列 = 自己 `self`）：

| cand \ self | 0 我方 | 1 中立 | 2 敌方 |
|---|---|---|---|
| **0 我方** | 否 | 否 | **是** |
| **1 中立** | 否 | 否 | **是** |
| **2 敌方** | **是** | **是** | 否 |

推论：

- `team 0` 与 `team 1` 之间**双向都不可攻击**（伤害结算入口也会拒绝）；
- `team 2` 是 0 和 1 的**共同敌人**；
- `team 2` 单位互相不敌对（同阵营）；
- `team >= 3`（`team 4` 是场景特殊对象，不是 0x137 单位对象，已被 `unit+0x14 == 0x3C` 过滤）按公式只与 `team 2` 敌对。

### 1.2 中立单位（camp 1）的目标选择规则

```
中立单位 = 独立阵营 camp==1，在 FUN_0040E210 的阵营轮转（0→1→2→0）里拥有自己的回合；
它的每个单位由 FUN_0040E2F0 派发到 AI 决策体 FUN_00408010（配合 FUN_00408080 的其它级），
与 team==2 的敌方单位走的是**同一套代码**，唯一的差别就是 is_hostile 的输入 team 值。

每帧决策(FUN_00408010)：
  0) 先选技能 FUN_00407dd0（按 unit+0x133 可用标记，可用技能里随机挑一个）；无可用技能 → 本帧什么都不做
  1) FUN_00407fa0：射程/可达范围内有敌对目标吗（FUN_0040d680 → is_hostile）？
       有 → 施放（范围技走 FUN_00407f30→FUN_0040d850；近战走 FUN_0040b890 找攻击位→FUN_00406000 走位）
  2) 否则 FUN_0040bbc0：在「移动力+射程」内做 BFS，找最近可达的敌对单位（FUN_0040bb60/40b940 → FUN_0040b8e0 → is_hostile）
       找到 → FUN_004078a0(自己, 目标)：记下目标单位、把目标坐标写入 unit+0x116，FUN_004060a0 开始移动
  3) 否则 FUN_0040d930：全图线性扫「单位数组里第一个敌对单位」（不比较远近！）→ FUN_004078a0 朝它移动
  4) 全图没有任何敌对单位 → 返回 0 → FUN_00408080 第⑤级 FUN_004054e0：
       team!=0 的单位若当前 HP/MP 都满 → FUN_004075c0 进入防御姿态；否则回血回蓝
```

**因此：只要场上还有 `team==2` 的单位活着，中立单位一定会主动向它移动并在进入射程后攻击；它完全无视 team 0 与 team 1（既不攻击也不主动靠近）。** [观察]+[推断]（`FUN_0040d930` 的"第一个"是数组序，不是距离最近 [观察]；"移动+射程"的预算口径见 §5.2 [推断]）

### 1.3 对本工程 `ai.c` 的落地建议

1. `ai_hostile(a,b)` 改成 §1.1 的 `is_hostile`（当前「team 不同即敌对」是错的）。
2. 阵营轮转保留 3 阵营（0/1/2）；**中立的回合要照常跑 AI 决策**，不要跳过，也不要让它只站着。
3. 中立的目标筛选就一句：`cand.team == 2 && alive(cand)`（因为 camp 1 的自身 team=1，代入 is_hostile 后只剩 team 2）。
4. 敌方的目标筛选：`cand.team != 2`（0 和 1 都是敌人）。
5. 我方的目标筛选：`cand.team == 2`。
6. 若保持「中立不树敌」的临时兜底，会把 N03 的 7 个中立单位变成木头人（原版它们会冲向縣尉那 56 个敌人），仍然与原版不符。

---

## 2. `0x408010` 完整反编译（`FUN_00408010`）

### 2.1 身份与边界

- 入口 `0x408010`，函数体 `0x408010–0x408079`，**106 字节，非空洞**（Ghidra `function-body` 完整）。
- 签名：`undefined4 __fastcall FUN_00408010(int *param_1)`，`param_1` = **单位对象指针（unit）**。
- 唯一调用者：`FUN_00408080` 的 `0x4080ED`（第 ④ 级）。
- 引用证据：`ev_e38356a3b2b89c30d7cc2a293347eed966426e0cda8fdef936653a8d9317186d`

### 2.2 反编译原文（Ghidra 12.1.4）

```c
undefined4 __fastcall FUN_00408010(int *param_1)      /* param_1 = unit */
{
  int iVar1;
  void *pvVar2;

  iVar1 = FUN_00407dd0(param_1);            /* ① 选技能 */
  if (iVar1 != 0) {
    iVar1 = FUN_00407fa0(param_1);          /* ② 就地用技能（含走位攻击） */
    if (iVar1 != 0) {
      return 1;
    }
    FUN_00409e10((void *)param_1[4], param_1);   /* ③ 把自己设为战场当前单位 */
    iVar1 = FUN_0040bbc0((void *)param_1[4]);    /* ④ BFS 找最近敌对 */
    if (iVar1 != 0) {
      iVar1 = FUN_004078a0(param_1, iVar1);      /*    锁定目标 + 朝它移动 */
      if (iVar1 != 0) {
        return 1;
      }
    }
    pvVar2 = FUN_0040d930((void *)param_1[4], (int)param_1);  /* ⑤ 全图扫第一个敌对 */
    if (pvVar2 != (void *)0x0) {
      iVar1 = FUN_004078a0(param_1, (int)pvVar2);             /*    锁定 + 朝它移动 */
      if (iVar1 != 0) {
        return 1;
      }
    }
  }
  return 0;
}
```

汇编（同一证据）：

```asm
0x408010: PUSH ESI
0x408011: MOV  ESI, ECX                     ; ESI = unit
0x408013: CALL 0x00407dd0                   ; 选技能
0x408018: TEST EAX, EAX
0x40801a: JZ   0x00408076                   ; 无可用技能 → return 0
0x40801c: MOV  ECX, ESI
0x40801e: CALL 0x00407fa0                   ; 就地用技能
0x408023: TEST EAX, EAX
0x408025: JZ   0x0040802e
0x408027: MOV  EAX, 0x1
0x40802c: POP  ESI
0x40802d: RET
0x40802e: MOV  ECX, dword ptr [ESI + 0x10]  ; ECX = battle (unit+0x10)
0x408031: PUSH ESI
0x408032: CALL 0x00409e10                   ; battle->active = unit
0x408037: MOV  ECX, dword ptr [ESI + 0x10]
0x40803a: CALL 0x0040bbc0                   ; BFS 找目标
0x40803f: TEST EAX, EAX
0x408041: JZ   0x00408056
0x408043: PUSH EAX
0x408044: MOV  ECX, ESI
0x408046: CALL 0x004078a0                   ; 锁目标 + 移动
0x40804b: TEST EAX, EAX
0x40804d: JZ   0x00408056
0x40804f: MOV  EAX, 0x1
0x408054: POP  ESI
0x408055: RET
0x408056: MOV  ECX, dword ptr [ESI + 0x10]
0x408059: PUSH ESI
0x40805a: CALL 0x0040d930                   ; 全图扫敌对
0x40805f: TEST EAX, EAX
0x408061: JZ   0x00408076
0x408063: PUSH EAX
0x408064: MOV  ECX, ESI
0x408066: CALL 0x004078a0                   ; 锁目标 + 移动
0x40806b: TEST EAX, EAX
0x40806d: JZ   0x00408076
0x40806f: MOV  EAX, 0x1
0x408074: POP  ESI
0x408075: RET
0x408076: XOR  EAX, EAX
0x408078: POP  ESI
0x408079: RET
```

### 2.3 逐行说明

| 行 | 调用/动作 | 作用 | 证据等级 |
|---|---|---|---|
| `0x408013` | `FUN_00407dd0(unit)` | **选技能**。倒序遍历 `unit+0x8E` 个 58 B 技能记录（表基址 = `*(int*)(DAT_00447D8A + class*0x33 + 0x2F)`，`class = unit+0x24` [推断：该 dword 为职业技能表指针]），要求 `unit+0x133[技能号]==0`（未用/可用标记）、技能类型字节不是 8/9/11、且两处门槛值不超过 `unit+0x3C / unit+0x44`；命中 1 个直接 `FUN_00408a70` 写入 `unit+0x92`，命中多个按 `rand()` 随机挑一个。**全程无 team 读取。** | [观察] |
| `0x40801E` | `FUN_00407fa0(unit)` | 见 §5.1：射程内是否有敌对（→`FUN_0040d680`→`is_hostile`）；有则施法或用 `FUN_0040b890` 找攻击位再 `FUN_00406000` 走位。返回 1 = 本帧已开始动作。 | [观察] |
| `0x408032` | `FUN_00409e10(battle, unit)` | 把 `unit` 写进 `battle+0x4A`（战场当前单位），并按移动力/特殊字段设 `battle+0x54`（搜索预算）等。 | [观察] |
| `0x40803A` | `FUN_0040bbc0(battle)` | 见 §5.2：以 `unit+0x88 + unit+0x80` 为预算做 BFS，返回**遭遇的敌对单位**（`battle+0x4E`）或 0。 | [观察] |
| `0x408046` | `FUN_004078a0(unit, target)` | 记录目标：`unit+0x12F = target`、`unit+0x116 = *(u32*)(target+0x0A)`（目标 X/Y）、`unit+0x11A = *(u16*)(target+0x0E)`（目标 Z），再 `FUN_004060a0` 寻路并开始移动；返回值 = `FUN_004060a0` 的结果（1 = 已起步）。 | [观察] |
| `0x40805A` | `FUN_0040d930(battle, unit)` | 见 §5.3：线性扫描单位数组，返回**第一个** `is_hostile(cand, self)` 为真的单位（不做距离判断）。 | [观察] |
| `0x408066` | `FUN_004078a0(unit, target)` | 同上：朝那个"第一个敌对"移动。 | [观察] |
| `0x408076` | `return 0` | 本帧没有任何可做动作 → `FUN_00408080` 落到第⑤级 `FUN_004054e0`（结束回合/防御）。 | [观察] |

> **关键否证**：`FUN_00408010` 全文**没有读取 `unit+0x3B`（team）**，也没有任何按阵营分支的逻辑。阵营语义只存在于它调下去的**判敌对函数 `FUN_004078d0`** 里。

---

## 3. 派发链：中立单位的回合是怎么来的

### 3.1 阵营轮转 + 单位派发

```
FUN_00401C60 (战场 Tick, 203 B)
 └─ FUN_0040E2F0(battle)                      ← 关键派发器，107 B
      if (battle+0x18 != 0 && battle+0x02 == 0) {   // ★ camp==0（玩家阵营）时整段跳过
        for (i = 0; i < battle+0x2C; i++) {                 // battle+0x2C = 单位数
          unit = FUN_00409CB0(battle, i);                   // battle+0x26 = 单位指针数组
          if (unit+0x14 == 0x3C                              //  0x3C = 单位对象类型标记
              && (u8)unit+0x3B == battle+0x18                //  team == 当前阵营 ★无其它过滤
              && FUN_004083A0(unit)) {                       //  可行动
             (*(unit->vtbl + 0x9C))();                       //  → FUN_00408080 ★
             return 0;
          }
        }
        FUN_0040E210(battle);                                //  当前阵营无可用单位 → 推进阵营
      }
 └─ FUN_0040E210(battle)
      camp = (camp + 1) % 3;  if (wrap) FUN_00401C10(app)   // 回 0 时回合数 +1
      对每个 0x3C 单位：team == camp → FUN_00405100(单位回合开始) ; 否则 FUN_00405470(计时递减)
      找到第一个 team == camp 且 FUN_004083A0 可行动的：
          if (camp == 0 || DAT_00447D7C) FUN_00410860(unit);  // 只做「镜头移到该单位」
          return 1;
```

- **`battle+0x18 != 0` 这个前置条件就是"玩家阵营 vs AI 阵营"的分水岭**：`camp == 0`（我方）时 `FUN_0040E2F0` **整段跳过**，不会把任何单位派发给 `FUN_00408080`；camp 1（中立）与 camp 2（敌方）则一定走 AI 派发。这也解释了为什么我方单位不会自己乱跑——它们由玩家命令链驱动（`0x409540` 命令分发，属 Ghidra 空洞）[观察]。
- `FUN_00408080` 是**单位类的虚函数，槽位 `+0x9C`**：`xrefs 0x408080 → 0x43B79C`（vtable `0x43B700` + 0x9C，第 39 槽）[观察]，唯一派发点就是 `FUN_0040E2F0` 的 `0x40E34F: CALL dword ptr [EDX+0x9C]`（`search_bytes ff ?? 9c 00 00 00` 全库仅 3 处命中，另 2 处 0x433A93/0x434F1C 在 MFC 区）[观察]。
- **派发条件里没有"谁控制/是否中立"的判定**，只有 `type==0x3C && team==当前阵营 && 可行动`。camp=1 时被派发的就是中立单位，走的就是 AI 决策体。

### 3.2 `FUN_00408080`（单位行动驱动，147 B，vtable+0x9C）

```c
undefined4 __fastcall FUN_00408080(int *param_1)   /* param_1 = unit */
{
  if ((unit+4 & 0x02) && DAT_00447D7C != 0 && unit+0x94 != 8)
      FUN_00410860(unit);              /* ① 镜头移到该单位（非游戏逻辑） */
  if (unit+0x94 != 0) {                /* ② 行动状态机 10 路 */
      if (FUN_00407930(unit)) return 1;
  }
  if (*(s16*)(unit+0x40) < *(s16*)(unit+0x42) / 5) {  /* ③ 当前体力 < 最大体力/5 */
                                                     /*    unit+0x40=HP, +0x42=HPmax */
      if (FUN_00407be0(unit)) return 1;
  }
  if (FUN_00408010(unit)) return 1;    /* ④ AI 决策体（本文主角） */
  if (FUN_004054e0(unit)) FUN_004054c0(unit);   /* ⑤ 结束回合/防御 */
  return 0;
}
```

- 第 ① 级 `FUN_00410860` **不是玩家输入**：它做的是 `(*unit->vtbl[0x58])()`（= `FUN_004064D0`，把单位格子坐标投影成屏幕像素坐标）+ `FUN_0040E920(app, x, y)`（按地图尺寸夹取后滚动镜头到该点）。也就是"镜头跟随当前行动单位" [观察]（`FUN_0040E920` 里出现的 `0x2E/0x17` 就是投影步长 46/23）。
- 第 ② 级 `FUN_00407930` 的状态机里，`case 8` 直接走 `FUN_004054C0`（结束回合）；`case 1/10` 是"移动到目标并施法"、`case 2` 技能、`case 3` 范围技、`case 4/5` 移动、`case 6` 攻击、`case 9` 退出战斗。**该状态机同样不读 team。**
- 第 ⑤ 级 `FUN_004054E0`：`team == 0` 的单位才走"踩到 0x46 类型物件 → 使用物品"分支；`team != 0` 的单位只做 HP/MP 回复，若当前 HP==上限 且 MP==上限 → `FUN_004075C0(unit)` 进入**防御姿态**并 `return 0`。

> 注：Ghidra 把 `param_1[1]`（= `unit+4`）当 `int*` 下标读，实际就是 `unit+4` 那一个字；`unit+0x94` 是 10 路行动状态码（ACT 记录 `+0x0F` 的初始值）。

---

## 4. 判敌对函数 `FUN_004078d0`（本任务核心）

### 4.1 反编译 + 汇编

```c
undefined4 __thiscall FUN_004078d0(void *this, int param_1)
{                            /* this = 候选单位(cand)，param_1 = 行动者(self) */
  if (*(char *)(param_1 + 0x3B) == *(char *)((int)this + 0x3B))   /* team 相同 */
      return 0;
  if ((*(char *)((int)this + 0x3B) != 2) && (*(char *)(param_1 + 0x3B) != 2))
      return 0;                                                   /* 双方都不是 2 */
  return 1;
}
```

```asm
0x4078d0: MOV  EAX, [ESP+0x4]      ; EAX = self
0x4078d4: MOV  DL,  [EAX+0x3B]     ; DL  = self->team
0x4078d7: MOV  AL,  [ECX+0x3B]     ; AL  = cand->team   (ECX = this)
0x4078da: CMP  DL, AL
0x4078dc: JNZ  0x004078e3
0x4078de: XOR  EAX, EAX            ; team 相同 → 0
0x4078e0: RET  0x4
0x4078e3: CMP  AL, 0x2             ; cand->team == 2 ?
0x4078e5: JZ   0x004078f1
0x4078e7: CMP  DL, 0x2             ; self->team == 2 ?
0x4078ea: JZ   0x004078f1
0x4078ec: XOR  EAX, EAX            ; 双方都不是 2 → 0
0x4078ee: RET  0x4
0x4078f1: MOV  EAX, 0x1            ; 有一方是 2 → 1
0x4078f6: RET  0x4
```

函数体 `0x4078D0–0x4078F8`（41 B），无任何 callee，纯字段比较。证据：`ev_a1cfd927cd8ed8d63e7309586700e66a1ad4b5a53f9deab8bc89c7d674200fb9`。

### 4.2 调用点（全库 9 处，`procedure_callers 0x4078d0`）

| 调用点 | 函数 | 用途（据函数体推断） |
|---|---|---|
| `0x403B0F` | `FUN_00403AD0` | 落点伤害/踩踏结算：只有敌对才结算伤害，否则（`param_1+0x20 & 2` 时）走另一种处理 |
| `0x403BA2` | `FUN_00403B60` | 统计某格上的敌对/友方单位数 |
| `0x4072B4` | `FUN_00407280` | **单体伤害入口**：遍历格子单位链表，找到敌对才 `FUN_00406C60(A,B,dmg)` |
| `0x4096EB` | `FUN_00409690` | **玩家命令 #1（攻击）**：目标必须是 `is_hostile(self, target)` |
| `0x40B917` | `FUN_0040B8E0` | **BFS 移动搜索命中格上的敌对单位** → `battle+0x4E` |
| `0x40D0FC` | `FUN_0040D040` | 范围扫格，碰到敌对就返回 |
| `0x40D6B1` | `FUN_0040D680` | **射程内是否有敌对**（AI 用技能/走位攻击的前置判定） |
| `0x40D72F` | `FUN_0040D700` | 范围技目标筛选：在敌对里挑 HP 最低者 |
| `0x40D960` | `FUN_0040D930` | **全图扫第一个敌对单位**（AI 远距离接近用） |

> 结论：**这是全库唯一的"判敌对"原语**。目标选择、伤害结算、范围技筛选、玩家攻击命令全部经它。

### 4.3 其它直接读 team 的地方（仅 2 处，且与"敌对"一致）

`FUN_00409690`（玩家命令分发）里：

- `case 7`：`if (target != NULL && target->team != 2)` → 对**非敌方**单位才有意义（友方/中立都可被选中）；
- `case 9`：`if (target != NULL && target->team == 0)` → 只对 **team 0** 有效。

这两处与"team 2 = 敌人、team 0 = 我方"的语义一致，属于特例命令而不是通用敌对判定 [推断]。

---

## 5. 目标选择的三个层次（AI 用）

### 5.1 `FUN_00407FA0`：射程内可打就打

```c
FUN_00407fa0(unit):
  d = FUN_0040d680(battle, unit, unit[0x23]+*(u16*)(unit+0x86)+unit[0x22]+unit[0x20]);
  if (d == 0) return 0;                     /* 射程内没有敌对 → 交给移动分支 */
  if (FUN_00407f30(unit)) return 1;         /* 范围技：FUN_0040d850 找投点 → FUN_00408b10/FUN_00406150 */
  FUN_00409e10(battle, unit);
  if (FUN_0040b890(battle) == 0) return 0;  /* 找"能打到敌人的落点/攻击位"；0 = 找不到 */
  return FUN_00406000(unit, battle+0x7A);   /* 走到该点（随后由状态机施放） */
```

`FUN_0040D680`（123 B）= 射程判定：

```c
FUN_0040d680(battle, self, range):
  对每个 u in battle->units:
    if (u+0x14 != 0x3C) continue;           /* 只看单位对象 */
    if (!FUN_00408380(u)) continue;         /* 存活 */
    if (!FUN_004078d0(u, self)) continue;   /* ★判敌对 */
    if (FUN_0041E470(self->x, self->y, u->x, u->y) <= range) return 1;
  return 0;
```

`range = unit+0x8C + unit+0x86 + unit+0x88 + unit+0x80` —— 由 `FUN_00408A70` 从技能 58 B 记录抄出（`skill+0x0C→unit+0x7E`、`+0x0D→unit+0x80`、`+0x0E→unit+0x82`、`+0x0F→unit+0x84`、`+0x10→unit+0x86`），即 **最小射程/射程/…/半径** 一类字段 [推断：`unit+0x8C/0x88` 的具体口径见 §9]。

### 5.2 `FUN_0040BBC0`：BFS 找最近可达的敌对

```c
FUN_0040bbc0(battle):
  battle+0x6C = 0; battle+0x4E = 0;                 /* 0x4E = 命中的敌对目标 */
  battle+0x54 = *(u16*)(battle+0x24);               /* 扩张层数上限（口径 [未知]，见 N-5） */
  battle+0x58 = unit_act->u88 + unit_act->u80;      /* 每层搜索预算 [推断] */
  FUN_0040bb60(battle);                             /* 逐层扩张 */
  return battle+0x4E;                               /* 0 = 没找到 */
```

`FUN_0040BB60` → `FUN_0040A360`（初始化可走格集合）→ 循环 `FUN_0040B940(battle, 本层格数, 层号)`：

- `FUN_0040B940` 按「层表」`battle+0x42`（9 B/项：格 X、Y、格下标、方向字节）取本层候选格，对每格用 4 方向（方向表 `DAT_00443874`，偏移表 `DAT_004460C4/CC`）算邻格；
- 邻格**可走**（`FUN_00409F50` 返回 1）→ `FUN_0040A150` 入队（层号 = 步数），继续扩张；
- 邻格**不可走**（被单位/障碍占住）→ `FUN_0040B8E0(battle)`：取 `battle+0x1C`（**格子数组基址**）+ `battle+0x8C`（当前格下标）× 12 的格记录，遍历其 `+4` 起的单位链表，找到 `u+0x14==0x3C && FUN_00408380(u) && FUN_004078d0(u, battle->active)` 的单位 → 写入 `battle+0x4E` 并**立刻结束搜索**。

也就是说：**BFS 只把"敌对单位"当作目标，友方/中立单位不会被当作目标**（但它们是否阻挡寻路属另一问题，`FUN_00409F50` 内有占位判断，本任务未逐字节定案 → [未知]）。

### 5.3 `FUN_0040D930`：全图扫第一个敌对

```c
void* FUN_0040d930(battle, self):
  for (i = 0; i < battle+0x2C; i++) {
    u = FUN_00409CB0(battle, i);                     /* 单位数组顺序 */
    if (u+0x14 == 0x3C && FUN_00408380(u) && FUN_004078d0(u, self))
        return u;
  }
  return NULL;
```

**注意：这里没有任何距离比较**——远距离接近阶段的目标 = 单位数组里第一个敌对单位（数组顺序 = 建单位顺序，即 ACT 记录顺序 [推断]）。所以"AI 会一直朝某个敌人直线推进，直到 BFS 层找到更近的"。

---

## 6. 中立单位的实际行为

### 6.1 判定链（自顶向下逐级否定）

| 步骤 | 是否可能让中立单位"不行动" | 结论 | 证据等级 |
|---|---|---|---|
| 阵营轮转 `FUN_0040E210` | 会推进到 camp=1，并给 team1 单位发回合（`FUN_00405100`） | 会轮到 | [观察] |
| 派发 `FUN_0040E2F0` | 前置 `camp != 0`；此后只按 `type==0x3C && team==camp && FUN_004083A0` 选，无额外过滤。我方 camp==0 时整段跳过（玩家命令链驱动） | 中立/敌方会被派发 | [观察] |
| 驱动 `FUN_00408080` | ① 镜头（不影响逻辑）② 状态机（team-agnostic）③ 低血施放（会用 `is_hostile`）④ AI 决策 | 会进 AI | [观察] |
| AI 决策 `FUN_00408010` | 只要选中技能（正常单位都有技能），后续三种路径都靠 `is_hostile` 找 team 2 | 会寻敌 | [观察] |
| 有敌对时 | 会移动/攻击；无敌对时 → `FUN_004054E0`：满血满蓝 → 防御 | 不会呆站（除非全场无 team 2） | [观察]+[推断] |

### 6.2 N03 实测数据佐证（为什么"team 不同即敌对"会让开局即负）

对宿主 `WorkingDir\ShuiHu\ShuiHu\Map\N03.ACT` 用 Python 按 ACT 38 B 记录解码（非 REA，纯数据读取）：

```
N03.ACT  2747 B  记录数 72  team 直方图 {0:6, 1:7, 2:56, 4:3}
team 0（我方 6 个）：(13,10) (12,9) (14,9) (7,7) (15,7) (6,6)
team 1（中立 7 个）：(12,11) (15,12) (16,11) (7,5) (5,5) (14,6) (15,6)
team 2（敌方 56 个）：y 从 13 到 51，主群在 y>=22
```

- 中立单位与**我方单位在物理上犬牙交错**（如 中立 (15,6) 紧邻 我方 (15,7)；中立 (7,5)(5,5) 紧邻 我方 (7,7)(6,6)），而敌方主力在画面另一侧。
- 若按错误规则「team 不同即敌对」，中立的第 1 个目标就是**距离 1 格的我方单位**，一击必中；这与"7 个中立单位第 1 回合打死我方 type=0 单位、触发 N03 段3 失败"完全吻合。
- 按正确定案「只有 team 2 是敌人」，中立无视我方，穿过/绕过我方位置向南方 y>=13 的 56 个敌人推进 —— 与原版表现一致。

> 版本差异提醒：`.bak`（73 条，`N03.ACT_20261115-003048.bak`）里 team1 = **8** 个；当前 72 条版 team1 = 7 个。本报告代码结论与 ACT 版本无关，但复现 N03 时要用同一版 ACT。

### 6.3 "被攻击才反击"的情况

- 反击只发生在 `FUN_00406C60` 的"防御中 MISS"分支（`FUN_00407720`）：前提是 A 已经攻击了 B 且 B 处于防御姿态。既然 A 打 B 的前提是 `is_hostile(A,B)`，中立与我方之间根本不会互相攻击，**不存在"中立被我们打才还手"这一说**。
- 中立确实会被 **team 2** 打（`is_hostile(2,1)=1`），所以它们会在战场上被敌方攻击。

---

## 7. 结构偏移速查（本次新确认/复核）

| 对象 | 偏移 | 语义 | 证据等级 |
|---|---|---|---|
| unit | `+0x0A / +0x0C` | 格坐标 X / Y（u16） | [观察]（`FUN_004078a0` 整体拷 `target+0x0A` dword） |
| unit | `+0x0E` | Z 层 | [观察]（`FUN_004078a0` 拷 `target+0x0E` u16） |
| unit | `+0x10` | **battle 对象指针** | [观察]（`FUN_00408010` 用 `param_1[4]` 传 battle；`FUN_00409e10` 写 `battle+0x4A=unit`） |
| unit | `+0x14` | 对象类型标记，单位 = `0x3C` | [观察]（全库 9+ 处 `== 0x3C` 过滤） |
| unit | `+0x3B` | **team（u8：0 我方 / 1 中立 / 2 敌方）** | [观察]（`FUN_00403250`: `*(u8*)(unit+0x3B)=*(u8*)(rec+5)`） |
| unit | `+0x92` | 当前技能序号 | [观察] |
| unit | `+0x94` | 行动状态码（0..10，8=结束/结算） | [观察] |
| unit | `+0x116/+0x11A` | 目标坐标 dword / Z | [观察] |
| unit | `+0x12F` | 目标单位指针 | [观察] |
| unit | `+0x133` | 每技能"已用"标记数组指针 | [观察] |
| battle | `+0x02` | 阶段标志（非 0 时不推进） | [观察] |
| battle | `+0x18` | 当前阵营 camp | [观察] |
| battle | `+0x1C` | 格子数组基址（12 B/格） | [观察] |
| battle | `+0x26` | 单位指针数组 | [观察] |
| battle | `+0x2C` | 单位数 | [观察] |
| battle | `+0x4A` | 战场当前单位指针 | [观察] |
| battle | `+0x4E` | 找到的敌对目标指针 | [观察] |
| battle | `+0x7A / +0x7E` | 投点（范围技）坐标 / Z | [观察] |
| battle | `+0x8C` | BFS 当前格下标 | [观察] |
| ACT 记录（38 B） | `+0` type、`+4` 朝向、`+5` team、`+6/+8` X/Y、`+0xC` 等级、`+0xE` 标志、`+0x0F` 行动状态、`+0x18` 7 个技能槽 | — | [观察]（`FUN_00403250` 逐字段） |

---

## 8. 实现用 C 伪代码（完整版）

```c
/* ---------- 1. 敌对判定：原版 FUN_004078d0 ---------- */
int is_hostile(int cand_team, int self_team)
{
    if (cand_team == self_team)             return 0;
    if (cand_team != 2 && self_team != 2)   return 0;
    return 1;
}

/* ---------- 2. 目标选择（中立 camp 用；camp 1 的行为即由此推出） ---------- */
/* 单位顺序：按 battle 单位数组（= 建单位顺序）线性扫描，返回第一个命中者 */
Unit *find_first_hostile(Battle *b, Unit *self)
{
    for (int i = 0; i < b->count; i++) {
        Unit *u = b->units[i];
        if (u->obj_type != 0x3C)  continue;          /* 只认单位对象 */
        if (!unit_alive(u))       continue;          /* FUN_00408380 */
        if (!is_hostile(u->team, self->team)) continue;
        return u;
    }
    return NULL;
}

/* 射程内是否有敌对（FUN_0040d680） */
int hostile_in_range(Battle *b, Unit *self, int range)
{
    for (int i = 0; i < b->count; i++) {
        Unit *u = b->units[i];
        if (u->obj_type != 0x3C || !unit_alive(u)) continue;
        if (!is_hostile(u->team, self->team))      continue;
        if (dist(self->x, self->y, u->x, u->y) <= range) return 1;
    }
    return 0;
}

/* ---------- 3. 中立单位一回合的决策（FUN_00408010 的等价重写） ---------- */
/* 返回 1 = 本帧已动作；返回 0 = 无动作 → 走"结束回合/防御" */
int neutral_ai_step(Battle *b, Unit *self)
{
    /* ① 选技能：可用技能里随机挑一个（原版 FUN_00407dd0） */
    if (!ai_pick_skill(self))            return 0;   /* 无可用技能 → 本帧不动作 */

    /* ② 射程内可打就打（含"走到能打的位置"） */
    int reach = self->min_range + self->range + self->move + self->radius; /* [推断] 口径 */
    if (hostile_in_range(b, self, reach)) {
        if (ai_try_cast(b, self))        return 1;
        if (ai_find_attack_spot(b, self)) {
            if (ai_move_to(b, self, &b->cast_pos)) return 1;
        }
    }

    /* ③ BFS（移动力+射击距离预算）找最近可达敌对 */
    b->active = self;
    Unit *t = bfs_find_hostile(b);                   /* FUN_0040bbc0 */
    if (t && ai_move_toward(b, self, t))  return 1;  /* FUN_004078a0 */

    /* ④ 全图第一个敌对（不比较距离） */
    t = find_first_hostile(b, self);                 /* FUN_0040d930 */
    if (t && ai_move_toward(b, self, t))  return 1;

    return 0;                                        /* → 结束回合：满血满蓝则防御 */
}

/* ---------- 4. 三个阵营的"谁能打谁"（供 ai.c 直接查表） ----------
 *  我方(camp0)：只打 team==2
 *  中立(camp1)：只打 team==2        ← 原版就是这样，不是"不树敌"
 *  敌方(camp2)：打 team==0 与 team==1
 *  同阵营之间永不互打
 */
```

---

## 9. 已排除路径（不要重复走）

1. **「`0x408010` 是 Ghidra 空洞」→ 否**。`FUN_00408010` 有完整函数体（`0x408010–0x408079`，106 B），Ghidra 提供了完整反编译与 38 条汇编，无需手工解码。
2. **「按 `unit+4` bit1 区分玩家/AI/敌对」→ 否**。`unit+4` bit1 由构造器 `FUN_004049D0 → FUN_00410780`（`*p = *p & 0xFFF3 | 3`）**默认置 1**；只有 ACT `rec+0x0E != 0` 或 `rec+0x0F ∈ {6,7,9}` 时才由 `FUN_00403250` 清零。全库只在 `FUN_00408080` 第①级的**镜头定位**判定里读它，与敌对/目标选择无关。N03 实测：7 个中立里 6 个 `rec+0x0E=0`（bit1=1）、1 个为 1，无法据此区分阵营。
3. **「AI 决策里按 `unit+0x3B` 分支」→ 否**。`FUN_00408010`、`FUN_00407DD0`、`FUN_00407FA0`、`FUN_0040BBC0`、`FUN_0040BB60/40B940/40B8E0`、`FUN_0040D680/D930`、`FUN_004078A0`、`FUN_00407930` 均不读 team；team 只在 `FUN_004078D0`（判敌对）与 `FUN_00409690` 的两个玩家命令分支里被读。
4. **「中立只站着/只防御」→ 否**。派发器 `FUN_0040E2F0` 对 camp 1 与 camp 2 一视同仁，中立会被正常派发到 AI；只有在全图没有 team 2 存活单位时才会走"防御/回复"。
5. **「上一版报告说 `0x410860` 是玩家控制入口」→ 修正为"镜头跟随"**。`FUN_00410860` = `unit->vtbl[0x58]`（`FUN_004064D0`：格子→屏幕像素）+ `FUN_0040E920`（按地图边界夹取并滚动视口）。不含任何输入/命令逻辑。
6. **「玩家单位也会自己跑 AI」→ 否**。`FUN_0040E2F0` 的前置条件是 `battle+0x18 != 0`，**camp==0（我方）时整段跳过**，玩家单位从不被派发到 `FUN_00408080` 的 AI 分支；这也解释了为什么我方不需要靠 `unit+0x94 == 8` 之类的"按住"机制。

---

## 10. 剩余 [未知]（不影响 §1 结论）

| 编号 | 未知项 | 缺什么才能定 |
|---|---|---|
| N-1 | `DAT_00447D7C` 的确切 UI 语义。三处读（`0x408089`、`0x40E2C9`、`0x401FC4` 初始化置 1）+ 一处取反（`0x415B80`：`[0x447D7C] = 1 - [0x447D7C]`，随后 `[0x447CA4]=3` 请求退出关卡） | 需反编译 `0x415A00–0x416000` 的 UI 命令分派器（Ghidra 空洞）。**已知它只影响"镜头是否跟随行动单位"，不影响敌对/目标选择** |
| N-2 | `unit+4` bit1 的完整语义（除镜头外是否另有用途） | 全库写入点：`FUN_00410780`（构造置位）、`FUN_00403250`（三情形清零）；读取点仅 `FUN_00408080`。需查是否存在间接 `and word ptr [reg+4], 0xFFFD` |
| N-3 | 玩家命令链的实现细节（`0x409540` 命令分发 / `0x415AE0` 命令跳表是 Ghidra 空洞）：谁给 `unit+0x94` 写状态码、光标如何选单位 | 需手工反汇编 `0x409500–0x409800` 与 `0x415A00–0x416000`。**不影响本结论**：我方单位不进 AI 是因为 `FUN_0040E2F0` 的 `camp != 0` 前置条件（§3.1），且 team-1 单位不在玩家侧登记（`FUN_00403250` 只对 `team==0` 调 `FUN_004018E0`），玩家无法命令它们 |
| N-4 | BFS 同层多目标时的 tie-break（4 方向顺序 / 格内单位链表顺序） | 需逐字节解析 `DAT_00443874` 方向表与格记录的链表插入顺序；"最近"由 BFS 层数定义是 [推断] |
| N-5 | `unit+0x80/0x88/0x8C` 在搜索预算公式里的确切口径（`range = u8C+u86+u88+u80`） | 需跟踪 `FUN_00408A70` 写入之外的其它写入点（装备/状态加成） |
| N-6 | 中立单位阵亡是否会被 PAB「某 type 阵亡」条件统计（PAB 侧按 type 计数，是否带 team 过滤未查） | 属 PAB 条件解释器（`ShuiHu-PAB脚本格式.md`）范畴，需复查算子 0x01 的实现 |
| N-7 | 寻路是否把"友方/中立单位"当作障碍 | `FUN_00409F50` 内有占位与格记录标志判断，但格记录 `+4` 链表与 `+2` 标志位语义未完全定案 |

---

## 11. 证据索引（REA 证据 ID）

| 内容 | 证据 ID |
|---|---|
| `FUN_00408010` 完整 dossier（反编译+汇编+调用关系） | `ev_e38356a3b2b89c30d7cc2a293347eed966426e0cda8fdef936653a8d9317186d` |
| `FUN_004078d0` 完整 dossier（判敌对，含汇编） | `ev_a1cfd927cd8ed8d63e7309586700e66a1ad4b5a53f9deab8bc89c7d674200fb9` |
| `FUN_004078d0` 全部 9 个调用点 | `ev_956b24f8f82e1ce666464887ad229bc817180c21cc24969d27fe64c45e87889b` |
| `FUN_00408080 / 407DD0 / 407FA0 / 409E10 / 40BBC0 / 40D930 / 4078A0` 反编译 | `ev_5a42dcf727ef599e7b38b8e0077e3438fe74fda1f7082036c872c09ab2222368` |
| `40BB60 / 4078D0 / 40D680 / 407F30 / 406000 / 40C6E0 / 40B890` 反编译 | `ev_bfe763e50eb66a985bc9ece6a44696aa82e980ae290e55ee78881ff8db1f3a2a` |
| `40B940 / 40B820 / 40A360 / 40D850 / 4060A0 / 40B060 / 409CB0` 反编译 | `ev_2f00ab9037c8ab3f359b189b83a45ebc060ffee89570441d5acdfbcc3966ffe2` |
| `40B8E0 / 40D040 / 40D700 / 407280 / 409690 / 403AD0 / 403B60` 反编译（含伤害侧判敌对） | `ev_fbf0a3e8a8f44a605a04625caf642b1a4030e7941d74c80145eb30f487d97a4b` |
| `40E1B0 / 40E210 / 410860 / 4054E0 / 4054C0 / 4083A0 / 408380` 反编译（阵营轮转） | `ev_f7d80f97dd434695eea7d4f2cfab70a8fb7b5f7146b1df1dde5ab9d2563a85f1` |
| `403250 / 410780 / 401FB0 / 405100 / 405470 / 408360` 反编译（team 落位、unit+4 初始化） | `ev_724d35229a6ea48b94ba25a83a6cc89ff30f5c1630514e43fbc50db911bbbbf6` |
| `40E130 / 416D00 / 4049D0` 反编译（`FUN_00410780((u16*)(unit+4))`） | `ev_2ea21eb58da96a29d8595505b1b6054517de647c253b6baeea2b882f04a9304c` |
| `FUN_0040E2F0` 完整 dossier（**vtable+0x9C 派发器**，`CALL [EDX+0x9C]@0x40E34F`） | `ev_6f5753046305a79c7e058c8ea961031af4c4aa77b3155db4acdece482a94adb0` |
| `FF ?? 9C 00 00 00` 全库搜索（vtable+0x9C 调用点） | `ev_ab63ee3d0a5b636a364aefe574e99049af443c706abe89120fcadc99ee999e64` |
| `0x43B700` 单位 vtable 字节 | `ev_77a05c32886b9807645a11160d32fa89d1ef499dac385e1b98643eabdbb3ca8b` |
| `xrefs 0x408080 → 0x43B79C`（虚表槽 +0x9C） | `ev_81431dfaab41dfa93eb7d83707ce6fb8c62327ec14eec7cf720b79b92a2e662b` |
| `xrefs 0x447D7C`（7 处读写） | `ev_07ff62be26cee6fc1de9eacc2b7bab9cc94bb373994d12ea2f2b4b8c77f27238` |
| `0x415B60` 字节（`DAT_00447D7C` 取反 + 请求退出关卡） | `ev_493e71d9d17bf5d49a79c2155d7623f196da0e3cd74e103651ee32d63e54f372` |
| `409F50 / 409C30 / 40BC00 / 40B400` 反编译（寻路原语） | `ev_13ffa7c708e75f256f02e21e6f9bdd6fa729d74ec1759c24c585d0734b084c80` |
| `408A70 / 408A50 / 409ED0 / 40B490` 反编译（技能射程字段 → unit+0x7E..0x86） | `ev_2dfc0345e67e2a3907bd4cdf8ea0fe14753b80e0660fde9b472af33ed15a838f` |
| `4018E0 / 4064D0 / 40E920` 反编译（镜头跟随实现） | `ev_f54ba88cef7e291b1fd485790cfd4ad92fedfb72e945f7eb8cc0f9eb5697b9e1` |
| `FUN_00407930` 10 路状态机反编译 | `ev_98f2b5c3626022ed25a56d1f20929fa4f148aa3bebc7bdc12d9b46e6827b36ab` |
| `FUN_00408080` 无直接调用者（只能经 vtable 派发） | `ev_617db7e6107946438c45dbbc216fd81d05f9a1f0d5cbbaaddbcc4ad732f78096` |
| 空洞确认：`0x409540`（玩家命令分发）`not_in_procedure` | `ev_3a41b32c561a6d875868bd37ab3fc304aca0a3bb050155ecb6f4d2f6228a97fb` |
| 空洞确认：`0x415AE0`（UI 命令跳表）`not_in_procedure` | `ev_de9ffa137e8c2f0c191df16984a9e669a3a9e8fa29305a4cc77f6fc7dbfb5845` |

---

## 12. 变更记录

| 版本 | 日期 | 变更 |
|---|---|---|
| v1.0 | 2026-11-17 | 首版：定案 `is_hostile`（`FUN_004078D0`）、`0x408010` 全文、阵营派发链（`FUN_0040E2F0` vtable+0x9C）、中立行为与 N03 数据佐证；给出可实现 C 伪代码与 7 条剩余未知 |