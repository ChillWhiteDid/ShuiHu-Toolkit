# ShuiHu 数值与升级（段倍率 / 升级经验 / 状态图标坐标）

- 任务：task-22（T22 收口段倍率 / 升级经验 / 状态图标）
- 目标：`WorkingDir\ShuiHu\ShuiHu\ShuiHu.org`（SHA-256 `f892318b…b31787`），数据 `Data\HUMAN.HUM` / `Data\MAN.LIB` / `Data\PANEL.LIB` / `Data\HEAD.LIB`
- 方法：REA（Ghidra 12.1.4）反编译 + 数据表实测交叉验证；全库偏移扫描用 `REA\tools\mingw\mingw32\bin\objdump.exe -d -M intel`（**非 REA**，89,164 行）
- 分级：`[观察]` = 汇编/反编译或数据直接可见；`[推断]` = 由多处观察合成；`[未知]` = 缺证据
- 只维护这一份；与既有报告冲突处在 §6 单列

---

## 0 三行结论

| 项 | 结论 | 级 |
|---|---|---|
| ① 段倍率表 | 在 **58 B 技能记录的 +0x1C**，**5 项 × 6 B** = `{s16 触发帧, s16 倍率%, s16 朝向增量}`；下标 `i` = **攻击段序号（0..4）**，不是特效帧号。倍率经 `FUN_00406C60` 第三参 `dmg = dmg*倍率/100` 进伤害。数据实测：302 技能中 260 个有段表、共 395 项、73 个多段、倍率 5..100（100 占 246 项） | [观察] |
| ② 升级经验 | 经验 `unit+0x76`，升级所需 `unit+0x78` = **恒定 100**（构造 `FUN_004047B0` 写入，**全库无第二处写点**）；`FUN_00406B90` 循环扣阈值并调 `FUN_00406990` 升级；升级 = 等级+1 + `FUN_00408540` 重算属性 + **HP/MP 补满** + 提示 | [观察] |
| ③ 状态图标 | 状态面板控件 = 屏幕 **(0, 280) 的 350×200 区域**（640×480）；图标在控件局部 **(headW+28, 161) / (headW+48, 161) / (headW+68, 161)**，尺寸 **19×16**，间距 20 px；**一个单位最多 2 个状态图标**（#8 状态 A、#9 状态 B）+ 无状态时的 #10 | [观察] |

---

## 1 N2：技能段倍率表（最高优先）

### 1.1 表在哪：58 B 技能记录的尾部

技能子项 58 B 取数规则（沿用既有结论，本轮数据自校验通过）：

```
HUMAN.HUM 13 B 头
rec_off(0) = 13
rec_off(c+1) = rec_off(c) + 51 + u16(rec_off(c) + 0x2D) * 58
skill_off(c,i) = rec_off(c) + 51 + i * 58
```

实测：`rec_off(72) = 21201 = HUMAN.HUM 文件大小`（精确闭合）。

**[观察] 58 B 记录的 +0x1C 起是段表，到 +0x39 结束：`0x1C + 5*6 = 0x3A = 58`，正好占满记录尾部。**

`FUN_004073E0`（`0x4073E0`，353 B）里的取数汇编：

```
0x407438  CALL 0x408A50                   ; skill = FUN_00408A50(unit) → 当前技能 58B 指针
0x40743F  MOVSX ECX, [ESI+0x90]           ; i = unit+0x90（段计数器）
0x40744A  LEA EDX, [ECX + ECX*2]          ; 3*i
0x407450  LEA EDX, [EAX + EDX*2]          ; skill + 6*i
0x407455  MOVSX EBP, [EDX+0x1C]           ; 触发帧 = s16(skill + 6*i + 0x1C)
0x407462  LEA ECX, [ECX + ECX*2 + 0xF]    ; 3*i + 15
0x407466  MOV CX, [EAX + ECX*2]           ; 倍率   = s16(skill + 6*i + 0x1E)
0x40746F  CMP [ESI+0x7A], 2               ; 技能类别 == 2 走单体结算
0x407476  CMP WORD PTR [EAX+0x06], 0      ; 技能特效号 == 0 也走单体结算
0x407487  CMP WORD PTR [EDX+0x20], 0      ; 朝向增量（word 判 0）
0x40749E  MOV BL, BYTE PTR [EDX+0x20]     ; 低字节当朝向增量用
```

### 1.2 表结构（每技能 5 项 × 6 B）

| off（相对 skill58） | 类型 | 含义 | 实测取值 |
|---|---|---|---|
| `+0x1C + i*6 + 0` | s16 | **触发帧**：攻击动画开始后第 N 个游戏帧触发本段 | 3..43（见 §1.6） |
| `+0x1C + i*6 + 2` | s16 | **倍率（百分比）**：直接作为 `FUN_00406C60` 第三参；`0` = 本段不结算 | 5/10/15/20/21/25/30/40/50/60/70/100 |
| `+0x1C + i*6 + 4` | s16（只用低字节） | **朝向增量**：0 = 打「瞄准格」；非 0 = 打「自身格 + dir[(朝向+增量)&3]」 | 0/1/2/3 |

**项数**：代码上限 **5**（`0x407429: cmp WORD PTR [ESI+0x90], 4; JG ...` → 只处理 `段号 <= 4`），数据实际最多 **4** 段，第 5 项全库恒 `(0,0,0)`。
**无空洞约定**：全 302 技能统计「非零项是否连续前导」= 0 例外 —— 段表就是「从 i=0 开始的连续 k 项」，其余为 0。

### 1.3 `i` 是什么：攻击段序号，不是特效帧号

- `i` 存放在 **`unit+0x90`（s16）**，是「本次攻击已经触发到第几段」的游标；
- **施放时清零**：`FUN_00406150`（`0x406150`，施放/开打）伪代码 `*(undefined2 *)(param_1 + 0x24) = 0;`（param_1 为 int → 字节 +0x90），汇编 `0x406182: mov WORD PTR [esi+0x90],bp`（bp=0）；
- **每触发一段 +1**：`0x4074E1: inc WORD PTR [esi+0x90]`，且只在「帧计数命中触发帧」时执行（不会重触发）；
- 全库 `[reg+0x90]` 写点扫描（objdump 非 REA）：业务区只有 `0x406182`（置 0）与 `0x4074E1`（+1）两处；0x409E10–0x40B2xx 一带的 `[esi+0x90]` 属**路径器对象**，不是单位。

**「同一技能不同帧倍率不同」成立**：段表每个 `i` 有独立倍率与独立触发帧，且每个段各自重新掷命中/暴击（`FUN_00406C60` 每次调用都完整走命中→暴击→伤害），所以多段技能的伤害是**分帧结算**的（不是一次性算完再分摊）。14 例多段技能见 §1.6。

### 1.4 触发与推进：`FUN_004073E0` 完整逻辑

单位动画模型（本轮顺带核实，见 §6 更正 2）：

- `unit+0x120`（s16）= **当前动画片段索引**（MAN 表B 下标）= `组首 + 朝向`；
- `unit+0x08`（s16）= **当前精灵帧号**（MAN 19B 条目表下标），**兼作动画计时器**；
- 切动画 `FUN_00405930`（`0x405930`，技能动作）：`FUN_0041BFD0(MAN, cls, 动作码=0, k)` 得组首 → `unit+0x120 = 组首 + k*4 + 朝向`、`unit+0x08 = 表B[unit+0x120].+0`（片段首帧）；
- 每游戏帧调一次（`FUN_00407550` 只在该相位调）：`unit+0x08 += 1`（精灵帧前进 1），越界则动画结束。

`FUN_004073E0` 反编译整理（`ESI` = unit，`param_1+0x7A` = 技能类别 ← `skill[+2]`）：

```c
void FUN_004073e0(Unit *u)
{
  int16_t start = man_clip[u->clip120].first_frame;       // clip120 = unit+0x120（表B下标），项 +0
  if (u->frame08 < start) { u->frame08 = start; return; } // unit+0x08，初次同步（无副作用）
  u->frame08 += 1;                                        // 精灵帧 +1 = 动画时钟 +1

  if (u->skill_cat != 8 && u->skill_cat != 9 && u->stage < 5) {
    const uint8_t *sk = FUN_00408a50(u);                  // 58B 技能
    int i = u->stage;                                     // 0..4
    if (u->frame08 - start == *(int16_t*)(sk + 0x1C + i*6)) {
      int16_t mult = *(int16_t*)(sk + 0x1E + i*6);        // ★段倍率
      if (mult != 0) {
        if (u->skill_cat == 2 || *(int16_t*)(sk + 6) == 0) {
          Cell tgt;
          int16_t dir = *(int16_t*)(sk + 0x20 + i*6);
          if (dir == 0) {
            tgt = u->aim_cell;                            // unit+0x116（本次瞄准格）
          } else {
            int d = (u->facing + dir) & 3;
            tgt.x = dirx[d] + u->cell.x;                  // 方向表 0x4460C4
            tgt.y = diry[d] + u->cell.y;                  // 方向表 0x4460CC
            tgt.z = u->cell.z;
          }
          FUN_00407280(u, &tgt, mult);                    // 单体结算
        } else {
          FUN_004072e0(u, mult);                          // 建 0x4B 特效对象（范围结算）
        }
      }
      u->stage += 1;
    }
  }

  if (man_clip[u->clip120].last_frame < u->frame08) {       // 动画播完
    u->frame08 = start;
    u->flags20 ^= 0x600;                                   // 相位 0x200 <-> 0x400 互换
    if (u->skill_cat == 8 || u->skill_cat == 9) FUN_004072e0(u, 100); // ★这里的 100 才是"真正恒 100"
  }
}
```

要点：

1. **相位门**：`FUN_00407550`（`0x407550`）判 `unit+0x20 & 0x600`：`==0x200` 才调 `FUN_004073E0`；`==0x400` 且 `unit+0x125!=0` 则等待，否则转 `FUN_00407000`（伤害数字/回合结束）。
2. **施放时置相位**：`FUN_00406150` 末尾 `flags = flags & ~0x400 | 0x200`（汇编 0x4061xx 段），即「进入攻击动画相」。
3. `unit+0x7A`（技能类别）在 `FUN_00408A70` 里由 `skill[+2]` 写入；类别 8/9 = 无段表的辅助/范围技，只有收招时的 `FUN_004072e0(unit, 100)`。
4. 段表命中但 `mult == 0` → 不结算但仍 `stage++`（用于「纯表演段」）。

### 1.5 倍率怎么进伤害：`FUN_00406C60` 第三参

`FUN_00407280(attacker, pos, mult)`（`0x407280`）：在 `pos` 格找第一个合法敌方单位 `target`，调
`FUN_00406C60(attacker, target, mult)`。

`FUN_00406C60`（`0x406C60`，签名 `void FUN_00406c60(void *this /*攻*/, void *param_1 /*守*/, short param_2 /*倍率*/)`）里的关键一行：

```c
sVar7 = (short)(((int)sVar7 * (int)param_2) / 100);   // ← 段倍率唯一作用点
if ((*(byte *)((int)param_1 + 0x20) & 0x80) != 0)     // 守方防御姿态
    sVar7 = (short)((sVar7 * 0x46) / 100);            // 再 ×70/100
if (sVar7 < 1) sVar7 = 0;
```

顺序（与既有《战斗系统》一致，此处补上游位置）：

```
命中判定 → 状态附加(skill+0x0A/+0x0B) → 暴击/普通伤害 → 保底(rand()%50+10)
→ ★ × 段倍率 / 100 → 防御姿态 ×70/100 → <1 归 0 → 真扣血/经验
```

⇒ **倍率是在「攻击−防御」之后的最终伤害上乘的百分比**，不是加在攻击力上；保底 10..59 也先算再乘，所以 20% 的段仍能打 2..11（[观察]，按代码顺序）。

**范围技能路径**（同一倍率）：

```
FUN_004072e0(unit, mult)  (0x4072E0)
  → new(0x4B) + FUN_00403680(effect, unit)
  → FUN_00403780(effect, mult, 0)       (0x403780)  ; *(int16_t*)(effect+0x2D) = mult
  → 特效逐帧扩张，每格 FUN_00403ad0(effect)
                                          (0x403AD0)  ; FUN_00406c60(effect+0x47, target, *(int16_t*)(effect+0x2D))
```

⇒ 单体与范围两条路都用**同一个段倍率**；范围技是「段触发时刻按当时倍率建一个特效对象」，之后每一格结算都复用它。

### 1.6 数据实测（72 职业 / 302 技能）

| 统计项 | 数值 |
|---|---|
| 技能总数 | 302（72 职业，每职业 1..12 个） |
| 有段表（>=1 段） | 260 |
| 段表总项数（非零） | 395 |
| 多段技能 | 73（2 段 32、3 段 20、4 段 21） |
| 最大段数 | 4（代码允许 5） |
| 倍率分布 | 5:2, 10:6, 15:3, 20:20, 21:1, 25:4, 30:27, 40:32, 50:25, 60:24, 70:5, **100:246** |
| 朝向增量分布 | 0:350, 1:15, 2:15, 3:15 |
| 触发帧范围 | 3..43 |
| 段表与动画长度交叉验证 | **0 异常**（260 技能全部满足：触发帧递增、`max(触发帧) <= 段长-1`） |

交叉验证方法：`段长 = 表B[组首 + k*4].last_frame - first_frame + 1`，`k = skill[+3]`，`组首 = 类区间内第一个动作码 0 的片段`（即 `FUN_0041BFD0`）。260/260 全部落在段长内且严格递增 —— 这是段项「触发帧」语义的最强旁证。

**15 个「四向连击」技能**：8 个段项的朝向增量恰好覆盖 `{0,1,2,3}`（每方向一段）；其余 245 个有段技能朝向增量全 0。

示例（`cls` = 职业号，`k` = 动作组）：

```
cls0 sk0  cat=5  k=0  efx=0  段=((9,100,0))                               ; 普通攻击：单段 100%
cls0 sk1  cat=2  k=1  efx=0  段=((6,100,2),(8,100,1),(17,100,3),(18,100,0)) ; 四向连击，各 100%
cls0 sk2  cat=7  k=2  efx=0  段=((7,30,0),(14,50,0),(20,21,0))              ; 3 段：30%/50%/21%
cls0 sk6  cat=7  k=4  efx=0  段=((6,30,0),(16,30,0),(19,40,0))              ; 3 段 30/30/40
cls1 sk0  cat=5  k=0  efx=0  段=((7,50,0),(14,50,0))                        ; 2 段各 50%
cls34 sk0 cat=10 k=0  efx=53 段=((20,100,0))                               ; 弓箭手单段 100%
cls56 sk2 cat=7  k=2  efx=0  段=((4,20,0),(5,10,0),(16,10,0),(18,60,0))     ; 4 段递增收尾
cls57 sk1 cat=7  k=1  efx=0  段=((5,5,0),(8,5,0),(19,15,0),(21,30,0))       ; 4 段 5/5/15/30
```

无段表的技能分布（按 `skill[+2]` 类别）：cat8 33 个、cat9 7 个、cat11 2 个 —— 正好对应「收招时 `FUN_004072e0(unit,100)`」的两类（8/9）与纯辅助（11）。

### 1.7 可实现 C（本工程可直接替换「恒 100」）

```c
/* 段表：58 B 技能记录尾部，5 项 × 6 B */
typedef struct {
    int16_t trigger;   /* skill58 + 0x1C + i*6 + 0 : 攻击动画开始后第 N 帧 */
    int16_t mult_pct;  /* skill58 + 0x1C + i*6 + 2 : 伤害倍率 %（0 = 本段不结算） */
    int16_t dir_off;   /* skill58 + 0x1C + i*6 + 4 : 朝向增量（0 = 瞄准格） */
} sh_skill_stage;

#define SH_SKILL_STAGES 5

static inline int16_t sh_le16(const uint8_t *p) { return (int16_t)(p[0] | (p[1] << 8)); }

sh_skill_stage sh_skill_stage_get(const uint8_t *skill58, int stage)
{
    sh_skill_stage s = { 0, 0, 0 };
    if (!skill58 || stage < 0 || stage >= SH_SKILL_STAGES) return s;   /* 越界 → 不结算 */
    const uint8_t *p = skill58 + 0x1C + stage * 6;
    s.trigger  = sh_le16(p + 0);
    s.mult_pct = sh_le16(p + 2);
    s.dir_off  = sh_le16(p + 4);
    return s;
}

/* 任务要求的接口：返回第 stage 段倍率（%）；越界/无段返回 0（= 不结算） */
int skill_multiplier(const uint8_t *skill58, int stage)
{
    if (!skill58 || stage < 0 || stage >= SH_SKILL_STAGES) return 0;
    return sh_le16(skill58 + 0x1C + stage * 6 + 2);
}

/* 段数（连续非零前导项个数，0..5） */
int skill_stage_count(const uint8_t *skill58)
{
    int n = 0;
    if (!skill58) return 0;
    while (n < SH_SKILL_STAGES) {
        sh_skill_stage s = sh_skill_stage_get(skill58, n);
        if (s.trigger == 0 && s.mult_pct == 0 && s.dir_off == 0) break;
        n++;
    }
    return n;
}
```

攻击 tick 的接线方式（把现有「伤害写死 100」的地方改成按段取）：

```c
void unit_attack_tick(Unit *u)                    /* 对应 FUN_004073E0，每帧一次 */
{
    const uint8_t *sk;
    sh_skill_stage st;

    if (u->anim_frame < u->anim_start) { u->anim_frame = u->anim_start; return; }
    u->anim_frame++;

    sk = unit_skill58(u);                          /* 58B 当前技能 */
    if (u->skill_cat != 8 && u->skill_cat != 9 && u->stage < SH_SKILL_STAGES) {
        st = sh_skill_stage_get(sk, u->stage);
        if (u->anim_frame - u->anim_start == st.trigger) {
            if (st.mult_pct != 0) {
                if (u->skill_cat == 2 || sh_le16(sk + 6) == 0) {
                    Cell tgt = st.dir_off ? cell_dir(u->cell, (u->facing + st.dir_off) & 3)
                                          : u->aim_cell;
                    settle_single(u, tgt, st.mult_pct);      /* → damage(u, tgt, mult) */
                } else {
                    spawn_effect(u, st.mult_pct);            /* → obj+0x2D = mult */
                }
            }
            u->stage++;
        }
    }
    if (u->anim_frame > u->anim_end) {
        u->anim_frame = u->anim_start;
        u->phase ^= 0x600;                         /* 0x200 <-> 0x400 */
        if (u->skill_cat == 8 || u->skill_cat == 9) spawn_effect(u, 100);
    }
}
```

### 1.8 为什么本工程现在「倍率恒 100%」

- `skill#0`（普通攻击）在数据里就是 `(触发帧, 100, 0)` 单段 —— 拿它当基准时**看起来**恒 100%；
- 代码里真正的字面 100 只有一个：`FUN_004073E0` 收招时对类别 8/9 调的 `FUN_004072e0(unit, 100)`；
- 因此「100% 等于没实现」的实质是：**只有普通攻击（和 8/9 类收招）被实现了，58 个多段技能与 260 个有段技能的逐段倍率全部丢失**。按 §1.7 接上 `skill_multiplier()` 即可补齐；注意还要区分「倍率 0 段不结算」和「段数上限 5」。

---

## 2 I8：升级所需经验

### 2.1 三个字段

| 字段 | 类型 | 含义 | 证据 |
|---|---|---|---|
| `unit+0x3C` | s16 | 等级 | `FUN_00408540` 首段钳位；`FUN_00406990` 自增 |
| `unit+0x76` | u16 | 当前经验 | `FUN_00406B90` 累加/扣减；`FUN_004163F0` 经验条 |
| `unit+0x78` | u16 | 升到下一级所需经验 | `FUN_00406B90` 阈值；`FUN_004163F0` 经验条分母 |
| `unit+0x74` | s16 | 击破加成经验累计（每回合施放时清 0） | `FUN_00406150` 清；`FUN_00406C60` 加 |

### 2.2 `FUN_00406B90`（加经验）

```c
/* 0x406B90，签名 void FUN_00406b90(void *unit, short exp) */
void FUN_00406b90(Unit *u, int16_t exp)
{
    u->exp_u76 += exp;                        /* 0x406B98: add WORD PTR [esi+0x76],ax */
    u16 cur = u->exp_u76, need = u->exp_u78;
    while (need <= cur) {                     /* 可连升多级 */
        u->exp_u76 = cur - need;              /* 0x406BAB */
        FUN_00406990(u);                      /* 0x406990 升级 */
        cur  = u->exp_u76;
        need = u->exp_u78;                    /* 重读（本轮实测 = 不变，见 §2.3） */
    }
}
```

### 2.3 升级阈值来源 = **常量 100**

**不是公式，也不是表**：

1. `[观察]` 单位构造 `FUN_004047B0`（`0x4047B0`）把等级/经验/阈值一起初始化，反编译原文：

```c
*(undefined2 *)((int)this + 0x3c) = 1;      /* 等级 = 1 */
*(undefined2 *)((int)this + 0x76) = 0;      /* 经验 = 0 */
*(undefined2 *)((int)this + 0x78) = 100;    /* ★升级所需 = 100 */
```

对应汇编 `0x404812: 66 c7 43 78 64 00  mov WORD PTR [ebx+0x78],0x64`。

2. `[观察]` **全库负扫描**（objdump 全反汇编，所有 `[reg+0x78]` 目的写点）：

```
0x404812  mov WORD PTR [ebx+0x78],0x64      ; 构造函数，=100
0x409E49  mov WORD PTR [esi+0x78],ax        ; 属路径器对象（FUN_00409E10 写 0xFFFF 哨兵），非单位
```

其余命中 `0x4214D1`（栈局部）、`0x437CE2/0x437CE7/0x4381D8`（MFC 库对象）。

3. `[观察]` **升级链里没有重算阈值的代码**：`FUN_00406990`、`FUN_00408540`（属性重算）、`FUN_00408520`（HP/MP/移动补满辅助）都不写 `+0x78`。

⇒ **每一级固定 100 点经验，与等级无关**；`unit+0x78` 字段存在只是为了让经验条画「当前/100」并让升级循环读阈值。[推断] 这也是原版「升级很快」的原因（练满 30 级仅需 2900 exp）。

### 2.4 `FUN_00406990`（升级时改什么）

```c
/* 0x406990 */
void FUN_00406990(Unit *u)
{
    int16_t old = u->level;                   /* unit+0x3C */
    u->level = old + 1;
    FUN_00423870(&DAT_0044373C, 1);           /* 升级音效（MCI/SE） */
    FUN_00408540(u);                          /* ★属性全量重算（含等级钳位、装备、状态） */
    u->hp  = u->hp_max;                       /* +0x40 = +0x42  ★HP 补满 */
    u->mp  = u->mp_max;                       /* +0x44 = +0x46  ★MP 补满 */
    if (old != u->level) {                    /* 恒真，实际就是"升级了"提示 */
        弹字(unit->name + DAT_00443730);      /* "XXX 等級提升"类消息 */
        /* 学技能提示：遍历 skills[1..n-1] */
        for (int i = 1; i < u->skill_cnt_8E; i++) {
            if (u->known_133[i] == 0 &&
                skill58(u->cls, i)[0x11] == u->level) {     /* 学习等级 */
                弹字(unit->name + DAT_00443728 +
                     skill_name_table[*(int16_t*)skill58(u->cls, i)]);
            }
        }
    }
}
```

- **HP/MP 是否补满**：**是**（`FUN_00408540` 之后立即 `+0x40=+0x42`、`+0x44=+0x46`）。移动力不额外补（回合开始/行动时由其它流程复位 `+0x8A→+0x8C`）。
- **属性重算是否调 `FUN_00408540`**：**是**，且升级链里只调它。
- 学技能只是**播报**：该循环不写 `unit+0x133` 也不改技能槽；实际可用技能由构造时 HUMAN 记录 `+0x1F` 的 7 个槽决定（`[推断]`：所以「升级学到的技能」在 Battle 内不生效，需流程层另行处理 —— `[未知]`）。

`skill[+0x11]` = 学习等级（u8，实测分布 1..30），`skill[+0x05]` = 初始已学标志（u8，{0:233, 1:69}）；构造时 `FUN_004047B0` 把 `skill[i]+0x05` 抄进 `unit+0x133` 的 kmalloc(`unit+0x8E`) 字节数组（`unit+0x8E` = 技能数 = HUMAN 记录 `+0x2D`）。

### 2.5 `FUN_00408540`（属性重算）要点

```c
if (level < 1) level = 1;
else if (team == 0 && level > 30) level = 30;        /* ★我方等级上限 30（写回） */

/* 基础值取 HUMAN 记录（rec = DAT_00447D8A + type*51）：*/
hp_base = rec[+0x05]; mp_base = rec[+0x07]; move = rec[+0x09];
atk_base= rec[+0x0A]; def_base= rec[+0x0D]; hit_base= rec[+0x10];
agi_base= rec[+0x13]; crit_base=rec[+0x16];
exp_bonus = rec[+0x1D];                               /* → unit+0xEE，见 §2.6 */

/* 成长率（百分比样式）：hp rec[+0x03] / mp rec[+0x04] / atk rec[+0x0C] /
   def rec[+0x0F] / hit rec[+0x12] / agi rec[+0x15] / crit rec[+0x18] */
for (k = 0; k < level; k++) {                        /* ★指数 = 等级（不是等级-1） */
    v_hp = rec[+3]*v_hp*0.01; ... v_crit = rec[+0x18]*v_crit*0.01;
}
each: if (v > 510.0) v = 510.0;
hp_max = ftol(v_hp); mp_max = ftol(v_mp);
atk = unit->atk_eq_5A + ftol(v_atk);  ...（其余同理，+0x5A..+0x64 为装备/加成汇总）
/* 装备槽（3 组 × 10 B，槽内首 short = GOODS 记录号 + 缓存攻/防加成）：
   按 GOODS 记录 +0x5C/0x60/0x64/0x68/0x6C/0x6E/0x70/0x76/0x78/0x86/0x88 累加 */
clamp: hp/mp <= 510 (0x1FE); atk/def/hit/agi/crit <= 255 (0xFF)
if (unit->statusA_9E != 0) { atk /= 2; def /= 2; }    /* 状态 A 附加：攻防减半 */
```

- 与既有「属性 = __ftol(基础值 × (成长率/100)^等级)」一致；本轮补充：**指数就是等级**（循环 `level` 次，从当前等级开始减到 0）、单值上限 **510**、攻防等上限 **255**、我方等级上限 **30**。
- 注：`unit+0xEE` 也从 HUMAN `rec+0x1D` 抄来，**不是**经验阈值，见 §2.6。

### 2.6 经验从哪来（`FUN_00406C60` 尾部）

```c
if (attacker->team == 0 &&                                /* 只有我方拿经验 */
    target->pending_dmg_3E < target->hp_40) {             /* 未击破 */
    dealt = FUN_00406950(target, attacker, dmg);          /* 返回实际伤害 */
    if (target->pending_dmg_3E < target->hp_40)
        exp = dealt / 0x14 + rand() % 2 + 1;              /* 伤害/20 + 0..1 + 1 */
    else {
        exp = target->level - attacker->level;
        if (exp < 1) exp = 1;
        exp = exp * 0xC + rand() % 9 + 1;                 /* max(差,1)*12 + 0..8 + 1 */
        if (target->exp_bonus_EE != 0) {                  /* HUMAN rec+0x1D, 0/50..500 */
            attacker->exp_bonus_74 += rand() % target->exp_bonus_EE + 1;
            target->exp_bonus_EE = 0;                     /* 一次性 */
        }
    }
    FUN_00406b90(attacker, exp);
}
```

`unit+0x74`（击破加成经验累计）位宽/去向：`FUN_00406150` 每次施放清 0，**全库未发现把它加进 `+0x76` 的代码** → `[未知]`（可能由战后结算流程读取，未定位）。

### 2.7 可实现 C

```c
#define SH_EXP_PER_LEVEL 100
#define SH_LEVEL_MAX_PLAYER 30

void sh_gain_exp(Unit *u, int exp)
{
    u->exp += exp;                                   /* unit+0x76 (u16) */
    while (u->exp >= u->exp_next) {                  /* exp_next 恒 100 */
        u->exp -= u->exp_next;
        sh_level_up(u);
    }
}

void sh_level_up(Unit *u)
{
    u->level++;                                      /* unit+0x3C */
    play_se_levelup();                               /* FUN_00423870(&DAT_0044373C,1) */
    sh_recalc_stats(u);                              /* FUN_00408540 */
    u->hp = u->hp_max;                               /* +0x40 = +0x42 */
    u->mp = u->mp_max;                               /* +0x44 = +0x46 */
    show_levelup_text(u->name);
    /* 学技能播报（不影响战斗内技能槽） */
    for (int i = 1; i < u->skill_count; i++) {
        if (!u->skill_known[i] && u->skill58[i][0x11] == u->level)
            show_text("%s 學得 %s", u->name, skill_name(u->skill58[i]));
    }
}
```

### 2.8 `[未知]`

- `unit+0x74`（击破加成经验）由谁消费、何时并入经验条：全库未见 `+0x74 → +0x76` 的加法；缺战后结算/存档写回链的定位。
- 敌方单位的等级从哪来：构造固定 1 级（`FUN_004047B0`），`FUN_00408540` 对非 team0 不封顶；本轮未找到 PAB/存档写等级的点。若敌方真的全 1 级，则击破经验恒为 `12*(我等级差)…`，`[推断]` 需实机验证。

---

## 3 N4：状态图标在战斗 UI 的确切坐标

### 3.1 控件本体与屏幕位置

| 项 | 值 | 证据 |
|---|---|---|
| 控件类 vtable | `0x43BC84`（绘制槽 `0x43BC9C = FUN_00416910`） | `FUN_00416300` ctor 写 vtable；`read_bytes 0x43BC40..` 实测 +0x18 = 0x416910 |
| 构造点 | `FUN_00416300`，**唯一调用者 `FUN_00412450`** | `procedure_callers 0x416300` → `0x412450` |
| 屏幕矩形 | **x=0, y=`screenH-200`=280（640×480），w=0x15E=350, h=200** | `FUN_00412450`：`FUN_00416300(new(0x3C), 0, screenH-200, 0x15E, 200)` |
| 矩形字段 | `+0x04 x / +0x06 y / +0x08 x1 / +0x0A y1 / +0x0C 宽(=stride) / +0x0E 高 / +0x10 自绘 8bpp 缓冲` | `FUN_00421930`（`0x421930`）逐字段写入 |
| 显示哪个单位 | `+0x38` = 单位指针；全局控件指针 `DAT_00448268`，多处（`0x404C80` 死亡、`0x40E210` 换阵营、`0x409510`、`0x411500/0x411690`、`0x40C440/0x40C470` 等）读它来换绑 | objdump 全库扫描 `[0x448268]` |
| 绘制 | `FUN_00416910`（`0x416910`）：`FUN_00421BB0` 先清自身矩形 → `FUN_004163F0`（`0x4163F0`，1297 B） | 反编译 |

**坐标系**：`FUN_004163F0` 里所有坐标都是**控件局部坐标**（绘制到控件自己的 350×200 缓冲）；**屏幕坐标 = 局部坐标 + (0, 280)**。

### 3.2 `FUN_004163F0` 完整排版（局部坐标，`H` = 控件高 = 200，`headW/headH` = 头像图尺寸）

```
hdr    = FUN_00421050(&DAT_00448BD8, unit+0x3A)      ; 头像（HEAD.LIB，128..140 × 154..200）
头像    (0, H - headH)                                ; 字号 0x20
名字    ((headW - 文宽)/2, H - 4)                      ; 颜色按 team：0→0x0F, 1→0x08, 其它→0x0C
底板    (headW + 1, H - 125)  图 = PANEL 组 0x14 帧 0 = 93×125   ; 左侧 6 个图标 + 底部 3 个状态图标框
条起点  x0 = headW + 0x1D = headW + 29
条可用长 = 350 - 8 - x0 = 313 - headW   （headW=140 → 173 px；分段宽 2 px）
HP      行 y = H - 125 + 0x00  = 75
MP      行 y = H - 125 + 0x15  = 96
攻击    行 y = H - 125 + 0x2A  = 117
防御    行 y = H - 125 + 0x3F  = 138
状态图标 行 y = H - 125 + 0x56  = 161
经验    行 y = H - 125 + 0x69  = 180
```

条的分段逻辑（实测，便于像素级复刻）：

| 条 | 填充图（PANEL 0x14 帧号） | 空段图 | 段数（= 满格像素数 / 2） |
|---|---|---|---|
| HP | 3（2×20） | 1（2×20） | `hp_max * 条长 / 0x3FC`（1020），逐段 `i < hp*条长/1020` 画填充否则画空 |
| MP | 4 | 1 | 同 HP（用 `+0x44/+0x46`） |
| 攻击 | 5 | 无（底板已有槽） | `atk * 条长 / 0x1FE`（510），前 N 段全画填充 |
| 防御 | 6 | 无 | `def * 条长 / 0x1FE` |
| 经验 | 7 | 1 | 固定 `条长/2` 段，`i < (exp*条长/exp_next)/2` 画填充 |
| 右端盖 | 2（8×20） | — | 每条末尾在 `x=起点+段数*2` 画一次 |

> 行图标（血量/气力/剑/盾/状态/经验）**已烘在底板帧 0 的位图里**，不要在代码里另画。

### 3.3 ★状态图标：位置 / 个数 / 尺寸 / 选择条件

反编译原文（`FUN_004163F0` 末段）：

```c
sVar9  = headW;                                          /* 头像宽 */
sVar15 = H - 125;                                        /* 底板顶 = 75 */
if ((~unit->flags20 & 0x8000) == 0) {                     /* bit15 置位 = 有异常状态 */
    if (*(short *)(unit + 0x9E) != 0) {                  /* 状态 A */
        img = FUN_0041C0E0(&DAT_004482B0, 0x14, 8);      /* PANEL 0x14 帧 8 */
        FUN_00421EA0(widget, sVar9 + 0x1C, sVar15 + 0x56, img);
    }
    if (*(short *)(unit + 0xA2) == 0) goto exp_bar;       /* 无状态 B → 跳到经验条 */
    img = FUN_0041C0E0(&DAT_004482B0, 0x14, 9);          /* PANEL 0x14 帧 9 */
    sVar9 = sVar9 + 0x30;                                /* x 再加 20 */
} else {
    img = FUN_0041C0E0(&DAT_004482B0, 0x14, 10);         /* PANEL 0x14 帧 10（无状态） */
    sVar9 = sVar9 + 0x44;
}
FUN_00421EA0(widget, sVar9, sVar15 + 0x56, img);
```

汇总成坐标表：

| 图标 | PANEL 0x14 帧 | 19B 条目号 | 尺寸 | 局部 x（y 均为 161） | 屏幕 x（y=441），headW=140 | 触发条件 |
|---|---|---|---|---|---|---|
| **状态 A**（中毒/削弱，`unit+0x9E`） | 8 | #75 | 19×16 | `headW + 0x1C` = headW+28 | **168** | `flags20 & 0x8000` 且 `+0x9E != 0` |
| **状态 B**（麻痹/不可行动，`unit+0xA2`） | 9 | #76 | 19×16 | `headW + 0x30` = headW+48 | **188** | `flags20 & 0x8000` 且 `+0xA2 != 0` |
| **无状态** | 10 | #77 | 19×16 | `headW + 0x44` = headW+68 | **208** | `flags20 & 0x8000` **清零** |

- **一个单位最多显示 2 个状态图标**（A、B 各一；二者可同时显示），另有「无状态」图标 #10 占 1 个槽；
- **间距**：A→B 20 px（19 宽 + 1 px 缝），B→「无状态位」20 px；三个槽与底板帧 0 里预留的 3 个方框（底板内 x = 27/47/67，y = 86）严格对齐；
- **尺寸**：三帧都是 **19×16**（PANEL 0x14 帧 8/9/10），**不随状态剩余回合数变化**（绘制只判 `!=0`）；
- **y 不随头像高度变**（只与 `H-125+0x56` 有关）；**x 随头像宽变**（HEAD.LIB 宽度实测 128..140，故实际 x 会左右移 0..12 px）；
- 状态语义（沿用《战斗结算细节》§4.2/4.3，本轮复核一致）：状态 A = 每回合 `maxHP/20` 伤害 + 攻/防减半；状态 B = 不可行动；两者置位/清除同一个 `unit+0x20 bit15`。

**完整屏幕坐标示例（640×480，headW=140 / headH=195，cls0 头像为 140×195）**：

```
状态面板控件      (0,280) 350×200
头像              (0, 285..480) 140×195   （y = 280 + 200-195）
底板 93×125       (141, 355)
HP 条             x 169 起，y 355；满格 86 段 × 2 px = 172 px，端盖 8 px
MP 条             x 169 起，y 376
攻击条            x 169 起，y 397（满格 86 段）
防御条            x 169 起，y 418（满格 86 段）
状态 A 图标       (168, 441) 19×16
状态 B 图标       (188, 441) 19×16
无状态图标        (208, 441) 19×16
经验条            x 169 起，y 460
```

### 3.4 可实现 C

```c
/* 状态面板：屏幕 (0,280) 350x200（640x480 基准），控件自绘缓冲 350x200 */
#define SH_STATUS_W 350
#define SH_STATUS_H 200
#define SH_STATUS_X 0
#define SH_STATUS_Y (SH_SCREEN_H - 200)     /* 640x480 → 280 */

void sh_draw_status_panel(uint8_t *buf, int buf_stride, const Unit *u)
{
    const ShImage *head = headlib_get(u->head_id);     /* HEAD.LIB，unit+0x3A */
    int headW = head->w, headH = head->h;
    int H = SH_STATUS_H;
    int bar_x = headW + 0x1D;
    int bar_len = SH_STATUS_W - 8 - bar_x;
    int top = H - 125;

    /* 头像 + 底板（PANEL 组 0x14 帧 0..71 的 11 帧 = #67..#77，帧 0 = #67） */
    blit(buf, buf_stride, 0, H - headH, head);
    /* 名字：略 */
    blit(buf, buf_stride, headW + 1, top, panel_get(0x14, 0));   /* 93x125 装饰 */

    sh_draw_bar(buf, buf_stride, bar_x, top + 0x00, bar_len, u->hp,     u->hp_max, 0x3FC, panel_get(0x14,3), panel_get(0x14,1), panel_get(0x14,2));
    sh_draw_bar(buf, buf_stride, bar_x, top + 0x15, bar_len, u->mp,     u->mp_max, 0x3FC, panel_get(0x14,4), panel_get(0x14,1), panel_get(0x14,2));
    sh_draw_bar(buf, buf_stride, bar_x, top + 0x2A, bar_len, u->atk,    510,       0x1FE, panel_get(0x14,5), NULL,               panel_get(0x14,2));
    sh_draw_bar(buf, buf_stride, bar_x, top + 0x3F, bar_len, u->def,    510,       0x1FE, panel_get(0x14,6), NULL,               panel_get(0x14,2));

    /* ★状态图标（最多 2 个） */
    int icon_y = top + 0x56;                            /* 控件局部 y = 161 */
    if (u->flags20 & 0x8000) {
        if (u->statusA_9E != 0)
            blit(buf, buf_stride, headW + 0x1C, icon_y, panel_get(0x14, 8));   /* 19x16 */
        if (u->statusB_A2 != 0)
            blit(buf, buf_stride, headW + 0x30, icon_y, panel_get(0x14, 9));   /* 19x16 */
    } else {
        blit(buf, buf_stride, headW + 0x44, icon_y, panel_get(0x14, 10));      /* 19x16 */
    }

    /* 经验条：段数固定 bar_len/2，填充比 = exp*bar_len/exp_next，再 /2 */
    sh_draw_exp_bar(buf, buf_stride, bar_x, top + 0x69, bar_len,
                    u->exp_u76, u->exp_u78,
                    panel_get(0x14,7), panel_get(0x14,1), panel_get(0x14,2));
}
/* 注意：条与图标画的都是控件局部坐标；上屏时整体 blit 到 (SH_STATUS_X, SH_STATUS_Y) */
```

---

## 4 证据清单（本轮新取证）

| 地址 / 操作 | 函数 | 用途 |
|---|---|---|
| `0x4073E0` | `FUN_004073E0` | 段结算 tick 全文（汇编 + 伪代码） |
| `0x407550` | `FUN_00407550` | 相位 0x600 分派（0x200 → 段 tick） |
| `0x406150` | `FUN_00406150` | 施放：`+0x90=0`、扣 MP、面向、切技能动画、置相位 0x200 |
| `0x407280` / `0x4072E0` | `FUN_00407280` / `FUN_004072E0` | 单体落点 / 建 0x4B 特效对象 |
| `0x406C60` | `FUN_00406C60` | 伤害公式；`dmg = dmg*param_2/100` 唯一作用点；经验尾部 |
| `0x403780` / `0x403AD0` | `FUN_00403780` / `FUN_00403AD0` | 倍率写 `obj+0x2D` / 逐格结算读 `obj+0x2D` |
| `0x408A50` / `0x408A70` | `FUN_00408A50` / `FUN_00408A70` | 取 58B 技能 / 把类别+动作组抄进 unit |
| `0x4058D0` / `0x405930` | `FUN_004058D0` / `FUN_00405930` | 切动画：`unit+0x120 = 组首+朝向`、`unit+0x08 = 表B[clip].+0` |
| `0x4047B0` | `FUN_004047B0` | 单位构造：`level=1 / exp=0 / expnext=100`（`0x40480E/0x404812`） |
| `0x406B90` | `FUN_00406B90` | 加经验 + 连升循环 |
| `0x406990` | `FUN_00406990` | 升级：等级+1、SE、属性重算、HP/MP 补满、提示、学技能播报 |
| `0x408540` | `FUN_00408540` | 属性重算（指数=等级、510 上限、装备、状态 A 攻防减半、我方等级上限 30） |
| `0x408520` | `FUN_00408520` | HP/MP/移动补满辅助（不含经验） |
| `0x409E10` | `FUN_00409E10` | 路径器对象（排除 `+0x78` 假阳性） |
| `0x412450` | `FUN_00412450` | 关卡 UI 装配：场景视图 + **状态面板 (0,screenH-200,350,200)** + 旁白框 |
| `0x416300` / `0x416390` | `FUN_00416300` / `FUN_00416390` | 状态面板 ctor / dtor（vtable `0x43BC84`） |
| `0x416910` → `0x4163F0` | `FUN_00416910` → `FUN_004163F0` | 绘制槽 → 真实绘制体（坐标、条、图标） |
| `0x421930` / `0x421EA0` | `FUN_00421930` / `FUN_00421EA0` | 控件矩形/自绘缓冲字段；blit |
| `0x41E3A0` | `FUN_0041E3A0` | 4 向「朝向目标」函数 |
| `0x43BC84`（数据） | vtable | +0x18 = `0x416910`（`read_bytes 0x43BC40..0x43BCC0`） |
| 数据 | `HUMAN.HUM` | `rec_off(72)=21201` 闭合；302 技能段表统计；`skill+0x05/+0x11` 分布 |
| 数据 | `MAN.LIB` | 15B 头（26021/1620/72/offA=51121168，闭合）；表B = `{首帧, 末帧, 段长, 动作码}` |
| 数据 | `PANEL.LIB` | 组 0x14 帧 0..10 = #67..#77：93×125、2×20、8×20、2×20×5、**19×16 ×3** |
| 数据 | `HEAD.LIB` | 79 张，宽 128..140、高 154..200（决定面板 x 位移量） |
| 非 REA | objdump 全库反汇编 | `[reg+0x78]` 写点 2 处；`[reg+0x90]` 业务区写点 2 处；`[reg+0x116]` 仅 lea；`[esi+0x8]` 作精灵帧号传给 `FUN_0041C080` |

---

## 5 遗留 `[未知]`

| 编号 | 问题 | 缺什么才能定 |
|---|---|---|
| U1 | `unit+0x74`（击破加成经验累计）由谁并入经验/存档 | 战后结算或存档写回链；全库未见 `+0x74 → +0x76` |
| U2 | 敌方单位等级来源 | PAB/存档写 `unit+0x3C` 的点；现构造固定 1 级 |
| U3 | `unit+0x116`（瞄准格）的写入点 | 全库只有 `lea`，写入经指针参数传给某一 helper；需追 `FUN_00406000` 一族 |
| U4 | 状态面板何时重绑单位（`DAT_00448268+0x38` 的写入点） | 已有 18 处 `[0x448268]` 引用，需逐个确认是换绑还是仅触发重绘 |
| U5 | 状态图标是否随剩余回合数换图 | 绘制只判 `!=0`，未发现数值参与；需实机或换图素材核对 |
| U6 | 技能类别 8/9 的收招 `FUN_004072E0(unit,100)` 与「无段表」是否一一对应 | 已证类别 8/9 共 40 个技能全无段表，反向（无段表 → 类别 8/9）不成立（cat11 有 2 个无段表技能） |
| U7 | `FUN_00408540` 里「3 组 × 10 B 装备/加成槽」与 `FUN_004047B0` 写的「7 组 × 10 B 技能槽」都反编译成 `unit+0xA6`，二者不可能同址 | 需逐指令核对两处的实际 disp（Ghidra 对 int 型参数的 `+N` 表示法易混）；不影响本报告三问结论 |

---

## 6 与既有文档 / 关键记忆的差异与更正

1. **`FUN_004073E0` 的「段倍率」不再是单句**（原《战斗结算细节》§6 只有 `skill+i*6+0x1E`）。本报告补齐：基址 `+0x1C`、5 项 × 6 B、三字段语义、`i` = 段序号 且**施放时由 `FUN_00406150` 清零、每次命中触发帧 +1**、单体/范围两条消费路径、可实现 C。
2. **`unit+0x08` 的语义更正**：既有关键记忆写「`unit+0x08` = 帧表[frame].sprite_id」。本轮确认它是**当前精灵帧号**（MAN 19B 条目下标），同时被当**动画时钟**用：
   - `FUN_004058D0/00405930`：`unit+0x08 = 表B[clip].+0`（= 片段首帧号）；
   - `FUN_004073E0`：每帧 `+1`，`unit+0x08 - 首帧` 就是动画已播帧数（段触发帧即按它比较），超过 `表B[clip].+2` 即动画结束；
   - 绘制 `FUN_00405A90`：`mov cx,[esi+8]; call 0x41C080(MAN, frame)` 直接用它取精灵 —— 即「帧号兼时钟」是原版设计，不是两个字段。
3. **MAN 表B 项语义更正**：8 B = `{u16 首帧, u16 末帧, u16 段长, u16 动作码}`（既有记忆写「`+0` sprite_id、`+6` action_code」只对了后半）。表A（72 项）= `{首片段, 末片段, 数量, 0}`。
4. **`unit+0x7A` 在段结算里是「技能类别」**（= `skill[+2]`，`FUN_00408A70` 写入），不是动作块号；类别 8/9 跳过段表并在收招时 `FUN_004072E0(unit,100)`。
5. **「倍率恒 100%」的成因定位**：不是字段没取到，而是只实现了 `skill#0`（数据本来就是 100% 单段）与 8/9 类收招的 100；58 个多段技能与 260 个有段技能的分段倍率未实现。
6. **状态图标坐标首次给出**（原《UI 层分析》U9 把「状态面板控件类的 vtable 基址与构造点」列为未知；本轮定位 vtable `0x43BC84`、ctor `FUN_00416300`、唯一构造点 `FUN_00412450`，并给出屏幕矩形与全部行/图标坐标）。同时纠正《UI 层分析》§5.2 的框架描述：控件不是「直接画到屏幕」，而是**自绘到 350×200 的 8bpp 缓冲再整体上屏**；`+0xC` 是宽（也是 stride），不是「未知的窗口字段」。
7. **升级经验「没有表」**：既有关键记忆只有属性公式；本轮定案经验阈值恒 100（构造常量，全库无第二写点），升级 = `FUN_00406990`（等级+1 → `FUN_00408540` → HP/MP 补满 → 提示 → 学技能播报）。
8. 面板行图标（血量/气力/剑/盾/状态/经验）是**底板帧 0（#67，93×125）里的预渲染位图**，底板上还有 3 个状态图标空槽（帧内 x=27/47/67，y=86），与代码画的 #8/#9/#10 严格对齐 —— 实现时不要重复画行图标。