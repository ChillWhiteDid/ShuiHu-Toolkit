# 逻辑层 hook（DLL 注入）与行为修改可行性评估

> 对象：`ShuiHu-Toolkit`（v1.0）；目标 `out\game\ShuiHu.exe`（311,296 B，SHA-256 `F892318BD6119B42D2B9111298DC3055A02135C29329F80CB835387240B31787`，= `ShuiHu_ORI\ShuiHu.EXE`）。
> 日期：2026-12-15；方法：REA（Ghidra 12.1.4）核实目标函数与字节 + 对照 `ShiJiZhanLue-Toolkit` 的 P2.1 hook 架构 + 既有专题。
> 分级：`[观察]` 工具/数据直接可见；`[推断]` 由观察组合得出；`[未知]` 缺什么才能定。
>
> **2026-12-17 实现进展**：I-01/I-02 调试原型已落地——`bin\shuihu-hook.dll` 由 `bin\shim.ini` 的 `logic=1` 加载，可记录 HP 扣血 JSONL，并通过 `bin\logic-commands.txt` 执行点击/移动/技能/道具等测试命令。I-03 最小流程表原型也已落地：`FUN_00401500` 入口按 `bin\logic-flow.txt`（`logic_flow=1`）覆盖下一关，N01 → ACT2-2 → N-ADD01 实测通过；入口可从返回地址区分 F11 与胜利，`logic_flow_f11` 可单独关闭 F11 的流程接管；流程表支持同源多条规则、`trigger=` 与会话变量条件（`flowset`/分支赋值）；`logic-levels.txt` 的关卡表名称覆盖（空槽槽 2 指向复制的 `insert1`）以及 `logic_level_max=127` 的扩表（槽 76）也已实测通过；`FUN_00401660` 的分支目标可由 `logic-flow-branch.txt` 改写（调试调用 `branch 15` 实测）；`FUN_00423970` 增加曲目号越界钳位；读档入口 `FUN_00402580` 增加调试命令 `loadsave`，实测能把改过关卡号的 save1 加载到补丁关卡表的插入关卡（合成存档正文的场景兼容未验证）；`tools\logic-levelpack.ps1` 提供 JSON 关卡包到关卡文件/映射表的离线转换（见 `doc\shim\逻辑层关卡包格式.md`）；I-04 技能覆盖/形状/新资源原型也已落地：`logic_skills=1` 时 `FUN_00408A50` 按当前段返回 58 B 克隆、`FUN_004072E0` 支持 `shape` 自定义格（否则记录按段特效生成）、`FUN_00404320` 为帧号 `>=60` 的新特效提供逐帧推进；`bin\logic-skills.txt` 支持 action/effect/width/category/mp/power/hit/crit/range、0..4 段 frame/mult/dir/fx 与 `shape` 偏移；`tools\man-effect-pack.ps1` 可向 MAN.LIB 追加动作组；`tools\logic-skill-e2e.ps1 -Shape/-Resources` 已实测（见 `doc\shim\逻辑层技能覆盖格式.md`、`doc\shim\逻辑层资源格式.md`）；其它行为修改尚未实现。实现与验证状态见 `doc\shim\逻辑层调试接口.md` 与 `doc\探索方向.md`。
>
> **2026-12-19 更新**：EFFECT 特效改为独立包（A 方案）：`bin\effects-ext\pack.txt` + `frames\` + `sound\`，hook 启动时合并到 `bin\effect-ext.runtime.lib`，原版 `Data\EFFECT.LIB` 保持只读；`FUN_00404320` 对扩展编号从包内读取 `hit`（样例 61 为 9），并支持包内音效。编辑器拓展页可导入含 `manifest.json` 的素材目录。详见 `doc\shim\扩展特效包格式.md`。

## 0. 结论摘要

| 问题 | 结论 |
|---|---|
| 能否注入 DLL 改行为逻辑？ | **能，且基础比世纪战略更好**：水浒已有进程内 DLL（`ShuiHuDDraw.dll`，HKCU CLSID 劫持 + exe 白名单），并已有内存补丁与热键先例（`apply_compat_patches`、`shim_wndproc` 的 F11）[观察] |
| 以「最大等级」为例要改哪里？ | 我方等级上限 30 的**唯一钳位**在 `FUN_00408540`（VA `0x408540`）开头两条指令：`0x408566 CMP AX,0x1e` / `0x40856c MOV word [ESI+0x3c],0x1e`；改这两处立即数即可 [观察] |
| 最小工作量 | 在 `shim.c` 现有 `apply_compat_patches()` 旁加一个 patch 函数 + `shim.ini` 键 + 日志，**约 0.5–1 天**（含实机验证） |
| 世纪战略式完整方案 | 移植 P2.1 分层（独立 `bin\shuihu-hook.dll` + 目标指纹校验 + inline/IAT/vtable 引擎 + 配置/热键/日志/回归），**约 1–2 天搭骨架**，后续逐项加行为修改 |
| 主要限制 | 等级与属性上限（HP/MP 510、攻防等 255）、技能学习等级 1–30、经验公式、UI 位数、存档 s16 耦合；「30 级后继续变强」需同时改属性上限（影响面更大）[观察/推断] |
| 总体风险 | **中低**。等级上限是常量级改动；改属性上限/伤害公式影响面大，需要回归 [推断] |

## 1. 世纪战略的做法 vs 水浒现状

> 本节及下文提到的「世纪战略仓」文件（`shim\hook\*`、`shim\proxy\ddraw-proxy.c`、`build\build-hook.bat`、`config\tgs-hotkeys.ini`、`tools\hook-smoke.ps1`、`doc\shim\P2.1-hook模块.md` 等）均位于 `ShiJiZhanLue-Toolkit\`；水浒仓的文件相对 `ShuiHu-Toolkit\`。

| 维度 | 世纪战略（`ShiJiZhanLue-Toolkit` v1.0） | 水浒（`ShuiHu-Toolkit` v1.0） | 差异/可复用性 |
|---|---|---|---|
| 呈现层 | app-local `bin\ddraw.dll`（世纪战略仓 `shim\proxy\ddraw-proxy.c`） | `bin\ShuiHuDDraw.dll`（`shim\shim.c`，单文件） | 注入通道不同；水浒现通道已稳定 |
| 注入方式 | Windows 优先加载游戏目录 `ddraw.dll` | HKCU 32 位视图 `CLSID_DirectDraw` → `ShuiHuDDraw.dll`（临时/常驻两种，白名单 exe 名） | 水浒不必改 app-local；COM 劫持已实测可用 |
| 逻辑层 | `bin\tgs-hook.dll`（世纪战略仓 `shim\hook\*.c`），由代理在 `DllMain` 里 `LoadLibrary` + `TgsHook_Init()` | **v0.2 调试原型**（I-01/I-02/I-03/I-04 原型）：`bin\shuihu-hook.dll` 由 `logic=1` 时加载；挂 `FUN_00404c80` 写 HP 扣血 JSONL，并可经 `logic-commands.txt` 执行点击/移动/技能/道具测试命令；I-03 在 `FUN_00401500` 按 `logic-flow.txt` 覆盖下一关，在 `FUN_00401660` 按 `logic-flow-branch.txt` 覆盖分支目标，并按 `logic-levels.txt` 覆盖关卡表槽位名；I-04 在 `logic_skills=1` 时挂 `FUN_00408A50`（按段技能克隆）、`FUN_004072E0`（自定义形状/范围特效）、`FUN_00404320`（新特效逐帧推进并按 `bin\effects-ext` 的 hit 触发），并可引用追加的 MAN 动作组与拓展特效包；`DllMain` 另有 `apply_compat_patches()` 与 `apply_dpi_awareness()` | 加载/导出模式已按世纪战略落地；行为修改已落地 I-03 流程表原型与 I-04 技能覆盖/形状/新资源原型，其余待做 |
| 内存改码引擎 | `TgsIatHook` / `TgsInlinePatch`（写前核对 expect 字节）/ `TgsVtableHook` / 自检 | 手写 `VirtualProtect` 改 1 字节（`apply_compat_patches`），无通用引擎 | 可直接移植世纪战略引擎（`tgs-hook.c` 核心） |
| 目标校验 | 文件名 + ImageBase + TimeDateStamp + SizeOfImage + EntryPoint + 3 处代码签名 + SHA-256；不符只写日志 | `ShuiHuDDraw.dll` 仍仅 exe 白名单；`shuihu-hook.dll` v0.2 校验文件名 + ImageBase + TimeDateStamp + 文件大小 + `0x404C80` 及 I-02/I-03/I-04 使用的多个函数入口签名（尚无 SHA-256） | 需补：完整 EXE 指纹（SHA-256）；其余补丁点核对 |
| 热键/配置 | `config\tgs-hotkeys.ini` + 逻辑层 WndProc 叠加 + `TGS_FEATURES` 开关 | `shim.ini`（GetPrivateProfile）+ `shim_wndproc` 已有 F11 跳关 | 配置机制现成；WndProc 子类化先例现成 |
| 构建 | `build\build-hook.bat`（MinGW i686 gcc，`-shared -static-libgcc --kill-at`） | `build\build-shim.bat` + `build\build-hook.bat`（同一工具链） | 已同构，可直接复用 |
| 回归 | `tools\hook-smoke.ps1` 正/反向断言；实机进关 | `tools\smoke-v1.ps1`、`autoplay-test.ps1`、`editor-regress.ps1`、`start-game.ps1` | 可照世纪战略补 `hook-smoke.ps1` |

**可移植资产**（世纪战略仓，源码可直接改名复用）：`shim\hook\tgs-hook.{h,c}`（目标校验、IAT/inline/vtable 引擎、自检、日志）、`tgs-hooks.c`（M2/M3 示例）、`tgs-features*.c`（热键/配置/动作框架）、`build\build-hook.bat`、`tools\hook-smoke.ps1`、`doc\shim\P2.1-hook模块.md`（架构/安全门/开关/回退写法）。

## 2. 水浒的注入通道与加载时机（已具备）

- **加载链** [观察]：`tools\start-game.ps1`（临时）或 `tools\install.ps1`（常驻）写 `HKCU\Software\Classes\Wow6432Node\CLSID\{D7B70EE0-…}\InprocServer32` → `bin\ShuiHuDDraw.dll`；`DllMain(PROCESS_ATTACH)` 做 `load_config` / `init_whitelist` / 日志 / `apply_compat_patches` / `apply_dpi_awareness`。白名单外进程转发系统 `ddraw.dll`。
- **进程内已有能力** [观察]：`ShuiHuDDraw.dll` 已子类化游戏窗口（`shim_wndproc`）、注入/转发输入、改 IAT（WINMM）、改 EXE 内存字节（`apply_compat_patches`）、起线程（BGM/watchdog）。因此**不需要新增注入器**；逻辑层直接由该 DLL 加载即可。
- **加载点建议**：在 `shim.c` 的 `DllMain` 白名单分支（`apply_compat_patches()` 附近）`LoadLibraryA("shuihu-hook.dll")` + `GetProcAddress("ShuiHuHook_Init")`；被加载 DLL 的 `DllMain` 只登记句柄。世纪战略实测教训：**逻辑层必须尽早加载**（游戏在 DirectDraw 初始化之前就可能调用被 hook 的函数）；水浒若要 hook 的战斗/等级函数在进关后才用，DllMain 时机也足够早。
- **最小实现可不用独立 DLL**：直接在 `shim.c` 里加 patch 函数；但若后续要多个逻辑修改/开关/热键，独立 `shuihu-hook.dll` 更干净（与世纪战略一致，且不把 `shim.c` 继续膨胀）。

## 3. 以「修改人物最大等级」为例的落地设计

### 3.1 目标定位（REA 证据）

`FUN_00408540`（VA `0x408540`，属性全量重算，10 个调用者）开头 [观察，`ev_b8863db4…`]：

```asm
0x408550  MOV AX, word ptr [ESI + 0x3c]   ; level
0x408554  CMP AX, BX                      ; level < 1 ?
0x408557  JG  0x408561
0x408559  MOV word ptr [ESI + 0x3c], 0x1
0x40855f  JMP 0x408572
0x408561  CMP byte ptr [ESI + 0x3b], BL   ; team == 0（我方）?
0x408564  JNZ 0x408572
0x408566  CMP AX, 0x1e                    ; ★ 30
0x40856a  JLE 0x408572
0x40856c  MOV word ptr [ESI + 0x3c], 0x1e ; ★ 写回 30
0x408572  MOVSX ECX, word ptr [ESI + 0x24] ; type
```

原始 24 字节（`0x40855f` 起，`ev_87955759…`）：

```
EB 11 38 5E 3B 75 0C 66 3D 1E 00 7E 06 66 C7 46 3C 1E 00 0F BF 4E 24 8B
```

- 两处 `1E 00` 分别位于 **VA `0x408568`–`0x408569`** 与 **VA `0x40856F`–`0x408570`**（RVA `0x8568`/`0x856F`）。
- 我方（`team==0`）才会钳位；`team != 0` 本来就不夹（所以 `ACT+0xC` 布置等级 0–42 对敌方可能原样生效）。

**唯一性依据** [观察/报告既有结论]：升级函数 `FUN_00406990` 只做 `level+1` 再调 `FUN_00408540`；经验阈值 `unit+0x78` 恒 100（`FUN_004047B0` 构造写 `0x64`，全库无第二写点）；存档可自由写等级（无校验）；`ACT+0xC` 布置等级与单位字段取 `max`。⇒ 改这 2 处即可把我方等级上限改为 N。

### 3.2 三种实现方式

| 方式 | 做法 | 适用 |
|---|---|---|
| **A. 最小内存补丁** | `shim.ini` 加 `level_max=N`（0=关）；`DllMain`（白名单）校验 `0x40855F` 24 字节后，`VirtualProtect` 把两处立即数写成 N（`u16`），`FlushInstructionCache`，日志 | 先验证效果；与现有 `apply_compat_patches` 同构，改动最小 |
| **B. 逻辑层 DLL（推荐长期）** | 独立 `bin\shuihu-hook.dll`：目标指纹校验 → 引擎自检 → 安装补丁（或 hook 点）；`shuihu-hook.ini` 配置；可选热键切换（复用 `shim_wndproc` 叠加）；日志/开关/回退 | 多个行为修改、可配置/可开关、正式发布 |
| **C. 解除上限** | 把 `CMP AX,0x1e` 改成 `CMP AX,0x7fff` 或 NOP 跳过钳位 | 不建议：无界值有循环/溢出/显示风险；建议明确数字并校验范围 |

**校验建议**：写入前核对 24 字节原始序列；不符（EXE 版本不同）→ 只写日志、不写内存。N 建议 31–99（见 §3.3）。

### 3.3 改后的行为影响（务必一起评估）

| 影响面 | 现状 | 改上限后 |
|---|---|---|
| 属性重算 | `for (k=0;k<level;k++)` 指数成长（指数=等级）；HP/MP 封顶 **510**（`0x4088af: mov eax,0x1fe`）、攻/防/命中/敏捷/必杀封顶 **255**（`0x4088c8: mov eax,0xff`）、状态 A 攻防减半 | 等级 >30 只增加循环次数；多数属性在 30 级前已撞上限 → **30 级后属性基本不再涨**；要让「继续变强」需同时改 510/255（影响 UI 与战斗，风险变大） |
| 学技能 | `FUN_00406990` 在 `skill[+0x11] == level` 时播报；数据学习等级 1–30 | >30 无新技能（数据没有更高学习等级）；不会崩溃，只是不播报 |
| 经验获取 | 击破 `max(敌等级-我等级,1)*12+rand()%9+1`；未击破 `伤害/20+rand()%2+1` | 我方等级高于敌人时经验保底仍为 12+；升级节奏变慢，需实测 |
| ACT 布置等级 | 数据 0–42；`max(单位等级, ACT+0xC)`；我方原被重算夹回 30 | 改后我方按 ACT 实际等级（>30）生效（等级 42 的数据单位可能因此变强） |
| 存档 | `unit+0x3C` s16；存档无校验（编辑器已支持写等级） | 可保存/读取 >30；读档后属性重算需补丁才不被夹回 |
| UI | 状态面板等级显示位数 [未知] | 上限 ≤99（两位数）较安全；≥100（三位数）需实测是否溢出 |
| 性能/溢出 | `level` 是 s16 | 上限过大（数千）重算循环慢且可能溢出；建议校验 31–255 |

**结论**：改「最大等级」本身是低风险常量改动；但「等级上限」在原版数值体系里与属性封顶耦合，**它更像「等级数字/经验规则」的上限，而不是战力上限**。如果目标是让角色更强，应改属性上限或成长公式（另行评估）。

### 3.4 验证方案

1. **存档准备**（存档无校验，已有编辑器/脚本先例）：把某角色等级改到 30、经验改到 99（或改到 29/99）→ 进战斗拿经验；或把等级直接改到 31 后触发重算（装备/卸下/回合开始/升级）。
2. **观察点**：面板等级数字；Frida 读 `unit+0x3C`；`shim.log`/`huihook.log` 的 patch 记录；升级提示（"XXX 等級提升"）。
3. **对照**：不打补丁时改存档等级 31 → 应被夹回 30；打补丁（N=50/99）后应保持并可升到 N。
4. **回归**：`tools\editor-regress.ps1`、`tools\smoke-v1.ps1`；实机第一关进出、升级、存档、读档、再进关。

## 4. 目标校验（安全门）数据——移植世纪战略 P2.1 §4

| 校验项 | 期望值 | 来源 |
|---|---|---|
| 文件名 | `ShuiHu.exe`（大小写不敏感，另可兼容 `ShuiHu_org.exe`） | — |
| 大小 | 311,296 B | 文件 |
| SHA-256 | `F892318BD6119B42D2B9111298DC3055A02135C29329F80CB835387240B31787` | 文件 |
| ImageBase | `0x400000` | REA `ev_dca76778…` |
| TimeDateStamp | `0x376DA274` | PE 头（非 REA） |
| DllCharacteristics | `0x0000`（无 ASLR、无 NX；**固定基址**，可像世纪战略一样用静态 VA 签名） | PE 头（非 REA） |
| `.text` | `0x401000`–`0x43B000`（237,568 B）；全程序 2,267 过程 | REA `ev_dca76778…` |
| 代码签名 @ `0x40855F`（24 B） | `EB 11 38 5E 3B 75 0C 66 3D 1E 00 7E 06 66 C7 46 3C 1E 00 0F BF 4E 24 8B` | REA `ev_87955759…` |

失败策略照世纪战略：**只写日志、不写游戏内存**，游戏照常运行。

## 5. 其他可修改的行为逻辑（通用性证明）

水浒的函数/常量定位已比较充分（专题：`ShuiHu-数值与升级.md`、`ShuiHu-战斗系统.md`、`ShuiHu-战斗结算细节.md`、`ShuiHu-技能与朝向.md`、`ShuiHu-动画时钟.md`、`ShuiHu-PAB脚本格式.md`、`ShuiHu-UI层分析.md` 等）：

| 类别 | 目标（VA） | 可改内容 | 风险 |
|---|---|---|---|
| 等级/经验 | `0x408540`（属性重算） | 等级上限（本评估）、属性上限 510/255、成长倍率、状态 A 减半 | 低–中 |
| 等级/经验 | `0x406B90`（加经验/连升）、`0x406990`（升级）、`0x4047B0`（构造：等级=1、阈值=100） | 经验倍率、升级阈值曲线、每次升级补满、学技能条件 | 低–中 |
| 伤害/战斗 | `0x406C60`（伤害+经验）、`0x407280`/`0x4072E0`（单体/范围结算）、`0x4073E0`（段倍率） | 伤害公式、段倍率、暴击/命中、经验分配 | 中 |
| 属性/装备 | `0x408540` 内装备槽累加（`0x408803` 起）、`0x408520`（补满） | 装备加成、属性上限、状态效果 | 中 |
| 行动/移动 | 战斗/寻路/移动力相关函数（报告与专题已列） | 移动力、地形消耗、行动顺序、反击 | 中 |
| 商店/道具 | U层/商店窗口专题（`ShuiHu-商店窗口.md` 等） | 价格、库存、数量 | 低–中 |
| 流程/关卡 | PAB 脚本执行（`FUN_00411690` 等）、关卡顺序、F11 跳关先例 | 跳过/触发剧情、关卡链、开关 | 中 |
| 输入/UI | `shim_wndproc`（已有子类化）；UI 控件（`ShuiHu-UI层分析.md`） | 按键映射、自动确认、界面行为 | 低–中 |

> 共同点：这些都是「在已定位的代码地址上做常量/指令替换或 inline hook」。水浒 EXE 固定基址（无 ASLR、无 NX）且已有进程内 DLL，**技术门槛低于世纪战略**（世纪战略还需从 DirectDraw 初始化前抢 `GetSystemMetrics`）。

## 6. 工作量与建议路线

| 阶段 | 内容 | 预估 | 验收 |
|---|---|---|---|
| 0 | 最小验证：`shim.c` 加 `level_max` 补丁（§3.2-A）+ `shim.ini` + 日志；存档改等级实测 | 0.5–1 天 | 打补丁后等级可 >30 且读档不丢；无补丁被夹回 30 |
| 1 | 逻辑层 `shuihu-hook.dll`：目标校验、inline patch/IAT/vtable 引擎、自检、日志；照世纪战略仓 `build\build-hook.bat` 新建构建脚本；`start-game.ps1`/`install.ps1` 部署 DLL；`shim.c` 加载 | 1–2 天 | `hook-smoke.ps1` 正/反向 ALL PASS；实机进关 |
| 2 | 配置/热键（叠加 WndProc，参考世纪战略 features）；更多行为修改按需（经验/伤害等） | 每项 0.5–2 天 | 每项一条实机证据 |
| 3 | 文档（`doc\shim\逻辑层hook.md`（拟建）、专题/报告更新）、发布流程同步 | 0.5 天 | 文档与回归一致 |

**建议**：先用阶段 0 验证「最大等级」这个最小目标（成本最低、能证明整条链路），确认效果与副作用（属性封顶、UI、存档）后，再决定是否升级为独立逻辑层 DLL。若后续只改 1–2 个常量，留在 `shim.c` 更简单；若要做 5+ 个行为修改/热键/可配置，独立 DLL 更值。

## 7. 未决与需实测

1. 等级显示 UI 是否支持三位数（>99）[未知]；两位数 31–99 预期可行。
2. 读档后立即显示/首个回合重算前，等级是否已生效 [未知]（重算触发点：装备/卸下/升级/回合开始）。
3. 是否还有未发现的 `30` 相关判断（如技能/流程层）；本轮只核实 `FUN_00408540` 两处与既有报告 [观察]。
4. 热键在 DirectInput 输入链下是否可行：`f11` 先例说明**按键消息能到 WndProc**（`shim_wndproc`），可直接复用；但其它键在“游戏内”可能走 DirectInput（见 `shim.ini` 注释）[推断]。
5. 世纪战略 hook 框架迁移量：`tgs-hook.c` 目标校验/引擎可直接改名改常量；`tgs-features*.c` 与游戏对象强相关（水浒需重写动作），骨架可抄、动作要写 [推断]。

## 8. 证据与来源

- `ev_dca76778b4947cd7df914927db1caf3daeb170fe0c576099fe28aa2ebcb1cbad`（`binary_overview`：ImageBase 0x400000、段、2,267 过程）
- `ev_b8863db4b0d3eb6a3da78b70be737457638c8e36b64692663595ede39507beb2`（`FUN_00408540` 全量汇编）
- `ev_87955759861a2b567768a98159410d50db02466826dcd36ce6e08096897948cd`（`0x40855F` 24 字节）
- `ev_a309e01270b0ef92cdbb010614040bfe61c5c38857e2904e990958208c1ea8bb` / `ev_9bfdb994…`（`analyze_function 0x408540`）
- 专题：`doc\reverse\topics\ShuiHu-数值与升级.md` §2（升级/阈值/属性公式/上限 30）；`doc\reverse\core\ShuiHu-分析报告.md`（4.29 存档字段、ACT 布置等级等）
- 对照：世纪战略仓 `doc\shim\P2.1-hook模块.md`（分层/目标校验/引擎/加载时机/开关）、`shim\hook\tgs-hook.{h,c}`、`shim\proxy\ddraw-proxy.c`（hookmod_load）
- 水浒现状：`shim\shim.c`（`DllMain`、`apply_compat_patches`、`shim_wndproc`、`load_config`）、`tools\start-game.ps1`、`bin\shim.ini`、`build\build-shim.bat`
