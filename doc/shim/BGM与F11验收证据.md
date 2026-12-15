# BGM 与 F11 验收证据

> 本文合并原 `out/` 下两份独立证据文档（BGM 播放、F11 跳关排查）：两件实测结论的完整取证记录。
> 结论摘要见 [`中间层说明.md`](中间层说明.md) §九（BGM）与 §8.5（F11）。

## 一、BGM 播放实现与验收（2026-11-26）

> 目标：原版 `ShuiHu.exe`（CD 原版，未打 InMM 补丁）在 Win11 下直接播 BGM，不用 InMM、不改 exe。
> 结论 [观察]：已实现并实测通过 —— 中间层接管 CD-Audio MCI，音源优先级 **CD 镜像 > MP3 > 静音**。

### 1.1 做法

原版游戏播 BGM 的调用链（`mci_log=1` 实测）：`MCI_OPEN(devtype=0x204 CD-Audio)` → `MCI_SET(fmt=TMSF=0xA)` →
`MCI_PLAY(from=TMSF(轨号,0,0,0), to=TMSF(轨号+1,…), MCI_NOTIFY)`；Win11 上没有音频 CD → `MCI_PLAY` 返回 262（`MCIERR_HARDWARE`）。

中间层在 exe 的 `WINMM!mciSendCommandA` IAT 上接管（`shim\shim.c`）：

| 音源 | 判定 | 播放方式 |
|---|---|---|
| ① CD 镜像 | `out\game\Music\*.cue` + cue 里 `FILE` 指向的 `*.bin` 存在 | 按 cue 的 `TRACK/INDEX 01` 算每条音轨的扇区区间，从 bin 流式读 2352 B/扇区 PCM（44.1k/16bit/立体声，CD-DA 大端 → 逐字节对换成小端）→ `waveOut` 4 缓冲播放 |
| ② MP3 | 没有可用 cue/bin，但 `Music\TrackNN.mp3` 存在 | 交给系统 MCI `mpegvideo` 播（系统解码器可用） |
| ③ 静音 | 两者都没有 | 返回 262（与原版无光盘行为一致，不阻塞游戏） |

MCI 消息覆盖：`OPEN`（伪设备号 0xB1D0）、`SET`（时间格式）、`PLAY`（FROM/TO/NOTIFY）、`STOP`、`PAUSE`、`SEEK`、`CLOSE`、`STATUS`（LENGTH/POSITION/MODE/NUMBER_OF_TRACKS/CURRENT_TRACK/READY/…）、`GETDEVCAPS`。

配置：`bin\shim.ini` 新增 **`bgm=1`**（默认开；`0` = 完全不管 MCI，回到系统原行为）。
`bgm=1` 时 **跳过 InMM 的 IAT 补丁**（两者都改 WINMM 导入，不能同时生效）；`inmm` 键保留为旧方案开关。

### 1.2 实测（2026-11-26，`out\game\Music` 同时放了 CD1.bin/CD1.cue 与 23 首 mp3）

| 场景 | 日志关键行 | 设备音频峰值 | 进程 |
|---|---|---|---|
| A：CD+MP3 都在（应优先 CD） | `bgm: source=CD bin='…\Music\CD1.bin' (399879 扇区, 25 轨)`<br>`bgm: CD 播放 轨2 (257689..266312 扇区, 114973 ms)` | **100.00%** | 存活 |
| B：只留 MP3 | `bgm: source=MP3 dir='…\Music'`<br>`bgm: MP3 播放 轨2 (115044 ms) '…\Music\Track02.mp3'` | **84.60%** | 存活 |
| C：Music 整个移走 | `bgm: 没有找到 Music\*.cue+*.bin 或 Music\TrackNN.mp3 → 不播放 BGM`<br>`bgm: 无音源 → MCIERR_HARDWARE(262)，静音` | **0.00%** | 存活 |
| D：自然流程（skip_intro=0，等片头 112 s 到标题） | `bgm: source=CD …`<br>`bgm: MCI_OPEN CD-Audio 已接管`<br>`bgm: CD 播放 轨2 (257689..266312 扇区, 114973 ms)`（进程启动后 +112.3 s，正好片头结束） | **100.00%** | 存活（150 s 冒烟 15/15） |

峰值由 `tools\audio-peak.ps1`（默认输出设备会话峰值）采样，>0 即证明真的在出声。

### 1.3 字节序（重要修正：本 CD1.bin 的音频是**小端**，不能交换）

**教训 [观察]**：CD-DA 标准是**大端**，但本工程的 `CD1.bin` 是**重建镜像**，音频段实际是**小端 PCM**。
最初实现按「标准 CD 假设」无条件大端→小端交换 → 实测用户听到的全是**沙沙声**（白噪声）。
离线统计（轨 2，跳过开头 0.30 s 静音后取 2 秒）：

| 读法 | peak | rms | mean abs(diff)/rms |
|---|---|---|---|
| 按小端直读（正确） | ~22037 | ~3900 | **0.61**（音乐：相邻样点连续） |
| 按大端读（错） | 32768 | ~13800 | **0.84~1.06**（噪声） |

⇒ **小端直读**才是音乐。实现改成**自动检测**（`bgm_detect_swap()`）：从轨起点向后扫到第一个「有声音」的 8 KB 窗口
（轨起点可能有静音前导，实测轨 2 约 0.30 s），分别按小端/大端算 `mean|Δ|/rms`，取更平滑（更像音乐）的一种；
两种读法差异 <20% 或都太安静时继续往后找，最后兜底「小端直读」。
`bin\shim.ini` 新增 `bgm_swap`：`auto`（默认）/ `0` 强制小端直读 / `1` 强制大端交换（给真·大端 CD 镜像用）。

> **用户实测反馈（2026-11-26）**：CD 文件在 → 沙沙声；移走 CD 改走 MP3 → 音乐正常。原因就是本节问题。
> 修复后日志：`CD 字节序检测 -> 小端直读 (窗口 12, rms_le=3923 rms_be=13817 平滑度 le=0.61 be=0.84)`，峰值 52.33%。

### 1.4 踩坑记录

1. **MCI 别名是「线程作用域」**：在游戏主线程 `mciSendStringA("open … alias bgmmp3")` 之后，从自己创建的工作线程 `status bgmmp3 mode` 返回 **263（MCIERR_INVALID_DEVICE_NAME）**。最初用它做「播完检测」，结果 300ms 就误判播完 → 发 `MM_MCINOTIFY` → 游戏立刻重开重播（实测 300ms 一轮的 OPEN/CLOSE 抖动）。修法：MP3 改为主线程开/停、不做工作线程轮询（游戏本来就只在切场景时 CLOSE/OPEN）。
2. **MP3 快速切歌要重试**：游戏会在一帧内 `CLOSE` → `OPEN` 同一文件，`mciSendStringA` 偶尔返回失败 → 加了 4 次 ×80ms 重试 + 先清残留 alias。
3. **CD 播放要按 cue 而不是猜**：`CD1.bin` 第 1 轨是数据轨（0:00–57:15），音轨 2 从扇区 257,689 起；不读 cue 无法知道边界。

### 1.5 已知限制 / 未验证

- [未知] **跨轨切换**：实测只到标题（轨 2）；进关卡后 `music.ini` 曲目号 → 轨号（2..24）的切换逻辑未实机验证（需要能操控进关卡）。
- [观察] CD 轨播完（约 115 s）时会向游戏窗口发 `MM_MCINOTIFY`；MP3 不发（游戏当前不查询 MCI 状态，实测无影响）。
- [未知] 音量/声道：直出 `waveOut`，没有独立音量控制；CD 与 MP3 响度不同（100% vs 84.6% 峰值）。
- 音乐文件**不入代码仓库**（第三方版权；`.gitignore` 已排除 `out\game\`）。
- `Music\` 里若只有 `*.bin` 没有 `*.cue`，当前不播（无法定位音轨）；请把 cue 一起放入。
- 轨起点可能有静音前导（本镜像轨 2 约 0.30 s）；这是镜像内容，不是播放问题。
---

## 二、F11 跳关：失效排查与修复（2026-11-26）

> 本记录保留完整排查过程。**当前结论以 §2.2（根因）与 §2.3（修复）为准**；§2.7 里早期推断中与最终结论冲突的部分已标注。

### 2.1 现象

- 按 F11 时 `WM_KEYDOWN(vk=0x7A)` **确实到达游戏窗口**并被 shim wndproc 记录（`bin\shim.log`），但**画面 0.00% 变化**、未跳关。
- **不止 F11**：ESC / 右方向键 / 空格 同样 0% 变化 → **整个键盘在中间层里都不生效**；鼠标正常（游戏对鼠标窗口消息有处理路径，键盘没有；`FUN_00412780` 只特判 0x50 / 0x102 / 0x3B9）。
- **一句话**：不是 F11 单独丢了，是中间层里键盘整体没有输入通路；F11 只是用户唯一会用的键，所以先被发现。
- 另：全库搜不到 `VK_F11(0x7A)` 立即数比较（`push 0x7A` / `cmp eax,0x7A` / `cmp dword[esp+8],0x7A` 全 0 命中）→ F11 不是按虚拟键号硬编码判断；消息表里 WM_KEYDOWN 唯一处理函数 `FUN_00404590`（`0x43B5CF` 消息表首项）只重建 DirectInput 设备后调基类，不处理任何键。

### 2.2 根因：键盘设备从未被 Acquire

#### 2.2.1 输入线程与设备全都存在

| 观测 | 值 | 说明 |
|---|---|---|
| 输入管理器 | `DAT_00448900` | 建对象时 `FUN_004205B0`（InitInstance `0x4122EA` 调用）→ `FUN_00420510` 用 `FUN_00435aff` 创建线程 `0x4202A0` |
| 线程句柄 | `mgr+0x2C` 非空 | 线程确实启动 |
| DirectInput 对象 | `mgr+0` 非空 | `CoCreateInstance` 成功 |
| 鼠标设备 | `mgr+4` 非空 | `FUN_0041FD00` 创建，`GUID_SysMouse=0x43D830` |
| 键盘设备 | `mgr+8` 非空 | `FUN_0041FDE0` 创建，`GUID_SysKeyboard=0x43D840` |
| 事件对象 | `0x448BB0/0x448BB4/0x448BB8` 是 **MFC CEvent 对象指针**，其 `+4` 内核句柄 `0xEC/0xF0/0xF4` 全部 `GetHandleInformation` 有效 | 线程等待的 3 个事件没问题 |

#### 2.2.2 真正的原因

中间层内探针（shim 直接调用设备 vtable）实测：

```
diag-kbd: device not acquired (gds=0x8007000C); shim Acquire hr=0x80070005
```

- `GetDeviceState(256)` → **0x8007000C = DIERR_NOTACQUIRED**（设备没被 Acquire）
- `Acquire()` → **0x80070005 = E_ACCESSDENIED**（前台独占优先级限制）
- 输入线程 `0x4202A0` 的循环是：`WaitForMultipleObjects(3 个 CEvent)` → 返回 1 调 `FUN_004201A0`（**键盘 GetDeviceData**）→ 返回 0 调 `FUN_0041FF90`（鼠标）；`FUN_004201A0` 里 `GetDeviceData`（vtable+0x28）失败（未 Acquire）就直接 return，**所以键盘事件永远进不了队列**。
- 键盘事件入队后走 `this+0x3C = 修饰键状态 | DAT_00446204/0x446368[事件类型]` → `FUN_0041FF40`（环形队列），与鼠标 0xF10C/0xF10D 同一队列。

#### 2.2.3 协作级别（从代码直接读出）

`FUN_0041FD00`（鼠标）与 `FUN_0041FDE0`（键盘）里都是：

```asm
push 0x6          ; DISCL_NONEXCLUSIVE(2) | DISCL_FOREGROUND(4)
push <hwnd>
push <device>
call [vtable+0x34]   ; SetCooperativeLevel
```

**是前台独占级 → 窗口不在前台时 Acquire 必失败（0x80070005）**。原版在 Win98 里靠某次窗口激活/焦点回调去 Acquire；中间层里窗口被 shim 换成带边框窗口、激活时序变了，Acquire 那一步没成功，之后再没有激活事件 → 键盘永久 NOTACQUIRED。

[推断] 这解释了两点：① 鼠标还能用（鼠标不依赖 DInput 轮询，shim 直接同步 `mgr+0x40/0x44` 并由游戏窗口消息路径产生 0xF10C）；② F11/ESC/方向/空格 全灭。

#### 2.2.4 本轮新增的实验性代码（默认关闭，不改变正常行为）

| ini 键 | 默认 | 作用 |
|---|---|---|
| `diag` | 0 | 每 2s 打印输入管理器/设备/事件/线程状态，并尝试读键盘设备（诊断用） |
| `kbd_fix` | 0 | 实验性的“补 Acquire”：窗口在前台时每 500ms 对键盘/鼠标设备调一次 `Acquire` |
| （无） | — | WM_KEYDOWN/UP/SYSKEYDOWN 无条件写 shim.log（便于确认按键到达） |

**警告**：`kbd_fix=1` 在本机实测会导致游戏 **0xC0000005 崩溃**（Acquire 与输入线程并发操作 DInput 设备不安全，或 SetCooperativeLevel 的 hwnd 不匹配时设备状态异常）——因此默认关闭，只作诊断。`diag=1` 里也有一次 Acquire 尝试，同理只用于排查。

### 2.3 修复：F11 → 事件码 0x145 注入

#### 2.3.1 关键数据（REA 静态取证）

- 键盘扫描码→游戏事件码映射表 **`0x446204`**（另一套 `0x446368` 为带修饰键版本）：
  `0x446204 + 0x57*4 = 0x446360` 处读出 **`0x00000145`** → **F11（DIK 0x57）对应游戏事件码 `0x145`**；相邻 0x58 读得 `0x146`。
- 每帧 tick `FUN_00401C60` 里 **事件 `0x145` → `FUN_00401500`（载入/换关）**。
- 事件入队函数 `FUN_00420290(mgr, code)`（thiscall，特征 `8B 44 24 04 89 41 3C`）——中间层的 WM_CHAR 输入已经在用它。

#### 2.3.2 实现（`shim\shim.c`，约 20 行）

窗口消息路径（不依赖 DirectInput）：

```c
case WM_KEYDOWN:
    if ((wp & 0xFF) == 0x7A && g_in_ready && !(lp & 0x40000000)) {   /* F11、忽略自动重复 */
        void *script = *(void **)(g_in_base + (0x448198 - 0x400000));
        int lvl = script ? (int)*(unsigned short *)((BYTE *)script + 0x0A) : -1;
        if (now - last_f11 > 300 && lvl >= 0) {          /* 300ms 去抖；只在已载入关卡时生效 */
            input_enqueue(0x00000145u);                  /* 等价原版按 F11 → 换关 */
        }
    }
    break;
```

#### 2.3.3 保险：让游戏自己 Acquire DInput

窗口重新变成前台时，shim 向游戏窗口补投一条 `WM_ACTIVATE(WA_ACTIVE)`，游戏自己的 `0x404600` 处理体会调 `FUN_00420370` → 对鼠标/键盘设备 `Acquire`。
实测补投后 `GetDeviceState` 从 `0x8007000C` 变成 **0**（设备已 acquire）。

#### 2.3.4 改动文件

- `shim\shim.c`：F11 注入、WM_ACTIVATE 日志、`input_kick_activate()`、`diag`/`kbd_fix`（后两者默认关，仅诊断）。
- 运行时配置 `bin\shim.ini` **无需新增键**（`diag`/`kbd_fix` 缺省 0）。

### 2.4 实测结果（默认配置，diag=0）

流程：启动 → 片头 118 s → 激活窗口 → 新遊戲 → 確定 → 第 1 关 → 右键 x10 推旁白 → 真实键盘 F11。

| 观测 | 结果 |
|---|---|
| shim.log | `input: F11 -> enqueue game event 0x145 (跳关, level=1)`；下一次 `level=3` |
| 游戏内部 | `DAT_00448BAC = 0x00000145`；script level **1 → 3 → 4** |
| 画面 | 第 1 关（山道/旁白）→ 第 3 关（城镇，左侧商店菜单：酒店/武器店/打鐵鋪/藥鋪/當鋪/系統選項/離開），**逐像素差异 89.87%** |
| 稳定性 | 进程存活，无 0xC0000005 |

截图证据：`out\shots\ff-level.png`（第 1 关）、`ff-before.png`、`ff-after.png`（跳关后）。

**仍未解决 / 边界**：
- **其它键盘键仍无效**：设备虽然被 acquire（`GetDeviceState` 成功、能读到 F11 按下位），但游戏输入线程 `0x4202A0` 的 DirectInput 分支（`FUN_004201A0` 的 `GetDeviceData`）**没有把数据送进队列**（实测按键期间 `DAT_00448BAC` 不出现对应事件码）。所以本次只保证 F11（走窗口消息注入）。
- F11 在**未载入关卡**（标题/片头）时被忽略（`F11 ignored (no level loaded)`），避免在标题画面误触发换关。
- 连按 F11 的换关有 3–4 s 过场；过场期间再按可能只生效一次（`script` 指针短暂为空）。

### 2.5 人工复现步骤（已验证）

1. 中间层正常启动，等片头结束（约 110 s）到标题；
2. **必须用真实鼠标**（`SetCursorPos` + `mouse_event`；PostMessage 合成点击无效，见 §2.7）点「新遊戲」→ 建角界面默认名「武龍」→ 点「確定」→ 进第 1 关；
3. 右键 ×8 推完开场旁白（右键是游戏自身的 0xF10D，正常生效）；
4. 真实键盘按 F11（`keybd_event(0x7A,0,0)`）：修复前日志有 `WM_KEYDOWN vk=0x7A`、画面 0% 变化；修复后日志出现 `F11 -> enqueue game event 0x145`，画面切换；
5. 再按 ESC / → / 空格：修复前同样 0% 变化（键盘整体无效）。

### 2.6 关键地址（VA，`ShuiHu.org`，sha256 `f892318b…`）

- `0x43B5CF`：窗口类消息表，首项 `{0x100, 0,0,0, sig=9, pfn=0x404590}`
- `0x404590` → `FUN_0041FEC0(&DAT_00448900, hInstance)`：**重建 DirectInput + 建鼠标/键盘设备**（`FUN_0041FD00`=SysMouse `0x43D830`、`FUN_0041FDE0`=SysKeyboard `0x43D840`）
- `0x43D800`：`c_dfDIMouse` 数据格式；`0x43D850`=CLSID_DirectInput；`0x43D860`=IID_IDirectInput(DX3)
- 输入管理器 `DAT_00448900`（队列/光标/事件，见 [`中间层说明.md`](中间层说明.md) §8.1）
- `FUN_0041FF90`：游戏自带鼠标轮询（虚函数）
- `0x446204`：键盘扫描码 → 游戏事件码映射表（F11 扫描码 `0x57` → 事件码 `0x145`）
- `FUN_00401C60`：每帧 tick（`0x145` → `FUN_00401500` 载入/换关）
- `FUN_00420290(mgr, code)`：输入事件入队（thiscall）

### 2.7 排查过程与已排除路径

**早期结论（2026-11-26 第一轮，部分已被 §2.2 取代）**：

| 结论 | 等级 | 备注 |
|---|---|---|
| F11 的 `WM_KEYDOWN` 到达窗口但画面不变（0.00%） | [观察] | 仍有效 |
| 不止 F11：ESC/方向/空格同样 0% → 键盘整体失效 | [观察] | 仍有效 |
| 鼠标能用是因为游戏有鼠标窗口消息处理路径；键盘没有 | [推断] | 仍有效 |
| 游戏键盘走 DirectInput（动态 `CoCreateInstance(CLSID_DirectInput)`，导入表看不出来） | [观察] | 仍有效（`FUN_0041FEC0`，CLSID `25E609E0-B259-11CF-BFC7-444553540000` / IID `89521360-AA8A-11CF-BFC7-444553540000`，`Initialize(...,0x500)`） |
| ~~键盘/鼠标的每帧轮询函数在 Win11 上没被调用，所以设备状态没被读~~ | [作废] | **实测更正**：输入线程与设备都存在，真正原因是设备从未 Acquire（§2.2） |
| ~~F11 的跳关逻辑在键盘被消费的那条链里（不是 WM_KEYDOWN 直接处理）~~ | [部分作废] | 最终修复正是走窗口消息 → 事件码注入（§2.3） |
| 全库搜不到 `VK_F11(0x7A)` 立即数比较 | [观察] | 仍有效 |
| WM_KEYDOWN 唯一处理函数 `FUN_00404590` 只重建 DInput，不处理按键 | [观察] | 仍有效 |

**当时计划的下一步（已被 §2.3 取代，留作记录）**：找 `FUN_0041FF90` 的调用者 / 查输入线程是否起来 / 若轮询被全局标志挡住则置位 / 兜底挂钩 `CLSID_DirectInput` 伪造 `GetDeviceState`（DIK_F11=0x57）。

**自动化 / 截图坑（影响以后所有验证）**：

1. **PostMessage 合成鼠标点击对「存档列表」无效**：标题菜单能靠 shim 光标同步生效，但存档对话框的命中测试用的不是同一份坐标（点第一行会被当成“点外面”而关闭列表）。**要驱动游戏必须用真实输入**：`SetCursorPos` + `mouse_event`（可选带扫描码的 `keybd_event`）。
2. **打印窗口截图**：`PrintWindow(hwnd, hdc, 2)` 得到的是**含标题栏的窗口内容按客户区尺寸裁切**，所以「PNG 坐标 → 客户区坐标」要 **y−28、x−4**，再 ÷2 才是 640×480 游戏坐标。标题栏高度随 DPI 变，别写死。
3. **截图为 0% 差异时先怀疑“是不是同一张”**：`PrintWindow` 对已退出/最小化窗口会返回坏矩形或旧内容；当时多次 0% 里只有关卡内那几张是真 0%（当时的对比截图已随仓库清理删除）。