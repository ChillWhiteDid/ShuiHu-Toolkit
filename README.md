# 本代码仓库说明

《水浒传之梁山好汉》（1999，Win9x）的 **Win11 中间层**：让原版 `ShuiHu.exe` 在 Windows 11 上直接跑起来——不改 EXE、不装驱动、不重写游戏引擎。

**原理**：游戏在 Win11 上跑不起来的根因不是分辨率，而是 **8bpp 位深设不了**（`IDirectDraw2::SetDisplayMode(640,480,8)` 返回 `0x80004001 DDERR_UNSUPPORTED`，游戏回退分支不建主表面，约 3–4 秒后首帧绘制空指针崩溃）。中间层在 COM 层接管 `CoCreateInstance(CLSID_DirectDraw, IID_IDirectDraw2)`，假装 8bpp 设置成功，把 640×480 索引缓冲 + 调色板自己转成 32bpp 画到窗口上。

**直接使用（推荐，无需编译）**：到 [Releases](https://github.com/ChillWhiteDid/ShuiHu-Toolkit/releases) 下载 `ShuiHu-Win11-Layer-vX.Y.zip` 便携包（含预编译中间层/可选逻辑层 DLL、编辑器与逻辑层文档）：解压 → 把原版游戏放进 `game\` → 双击 **`start-game.bat`**（会自动临时注册中间层，游戏退出后自动清理）。详见 [`doc/shim/使用说明.md`](doc/shim/使用说明.md)。

**仓库不含**（由 `.gitignore` 忽略，需自备）：原版游戏本体、音乐/CD 镜像、编译产物、运行日志、帧导出、临时目录、发布产物。**也不要提交本机用户目录绝对路径、系统用户名或截图中的本机路径**——详见文末「隐私与提交约束」。

**详细文档**：

- [`doc/shim/使用说明.md`](doc/shim/使用说明.md)——面向使用者：安装 / 操作 / 配置 / 常见问题 / 卸载
- [`doc/shim/中间层说明.md`](doc/shim/中间层说明.md)——运行、实现原理、输入链路、BGM、已知限制、排障等全部细节
- [`doc/shim/BGM与F11验收证据.md`](doc/shim/BGM与F11验收证据.md)——BGM / F11 的完整取证记录
- [`doc/shim/逻辑层调试接口.md`](doc/shim/逻辑层调试接口.md)——逻辑层开关、测试命令与 JSONL 日志（I-01 / I-02；含指令环 7 按钮、F11、店铺/系统菜单别名、I-03 流程表/条件规则/关卡表/扩表/分支映射/读档入口，I-04 技能/形状/资源事件）
- [`doc/shim/逻辑层关卡包格式.md`](doc/shim/逻辑层关卡包格式.md)——I-03 自定义关卡包（JSON manifest → 关卡文件/流程表/分支表）格式与转换器
- [`doc/shim/逻辑层技能覆盖格式.md`](doc/shim/逻辑层技能覆盖格式.md)——I-04 技能记录覆盖、阶段 1/2 特效、任意形状与逐段特效（`logic-skills.txt` 字段、事件与边界）
- [`doc/shim/逻辑层资源格式.md`](doc/shim/逻辑层资源格式.md)——MAN 动作组追加、LIB 布局、旧 EFFECT 追加工具与边界
- [`doc/shim/扩展特效包格式.md`](doc/shim/扩展特效包格式.md)——A 方案拓展特效独立包：`bin\effects-ext` 清单、编辑器导入/包管理、命中/音效与运行时合并
- [`doc/shim/发布流程.md`](doc/shim/发布流程.md)——打 tag / 打包 / 发 Release 的操作手册（附录含**发版记录**表）
- [`doc/editor/使用说明.md`](doc/editor/使用说明.md)——**数据编辑器**面向使用者：页面与 PAB 脚本编辑怎么用、备份与恢复、注意事项
- [`doc/editor/开发说明.md`](doc/editor/开发说明.md)——编辑器实现约定：目录、构建、自检、CLI 表面、页面契约
- [`doc/editor/开发进度.md`](doc/editor/开发进度.md)——编辑器当前状态与全部验收证据
- [`doc/editor/必杀技数据来源与格式.md`](doc/editor/必杀技数据来源与格式.md)——必杀技基础/拓展修改分层、逻辑层覆盖格式与编辑器接入约定
- [`doc/探索方向.md`](doc/探索方向.md)——未来探索方向与待验证想法（持续补充）
- [`doc/reverse/README.md`](doc/reverse/README.md)——逆向分析资料索引（分析报告 / 专题 / 证据样本与 SHA-256）
- [`doc/隐私与提交约束.md`](doc/隐私与提交约束.md)——公共仓库的隐私红线、图片 allowlist、钩子 / CI / 发布门禁
- 各版本变更说明见 **[GitHub Releases](https://github.com/ChillWhiteDid/ShuiHu-Toolkit/releases)**（仓库内归档于 `dist/RELEASE_NOTES_vX.Y.md`）

# 快速开始

两种方式任选其一：**只玩游戏 → 方式 A（懒人包，不编译）**；**想自己编译 / 改代码 → 方式 B（源码）**。

## 方式 A｜懒人包：到 Release 下载，按包内说明运行（玩家推荐）

1. 打开 **[Releases](https://github.com/ChillWhiteDid/ShuiHu-Toolkit/releases)** 页面，下载最新的 `ShuiHu-Win11-Layer-vX.Y.zip`（包内含预编译好的中间层/可选逻辑层 DLL、编辑器与逻辑层文档，**不需要编译器，也不需要管理员**）。
2. 解压到任意目录（路径尽量短、避免中文与空格）；把原版游戏目录整体放进解压目录的 `game\`（音乐 / 光盘镜像按包内说明放置）。
3. 双击 **`start-game.bat`** 跑游戏；改存档 / 改数据双击 **`start-editor.bat`**。

> **详细步骤以下载包里的说明为准**：包内 `使用说明.md`（游戏 / 中间层：安装、操作、配置、常见问题、卸载）与 `doc\编辑器使用说明.md`（编辑器页面与 PAB 脚本编辑怎么用）。
> 本文件下面的「方式 B」是**源码构建流程**，玩家不需要看。

## 方式 B｜从源码构建并运行（开发者）

> 本节及以下 §0–§6 只给「想自己编译 / 改代码」的人；只玩不改请用上面的方式 A。

### 0. 前置条件

- Windows 11 64 位 + Windows PowerShell 5.1
- 原版游戏文件（原版光盘/镜像安装出来的目录，共 **530 个文件**）

以下工具链只对**方式 B** 需要（方式 A 用包里已编译好的程序，可跳过 §0.1–§0.3）。

### 0.1 MinGW-w64 i686 gcc 安装与配置

中间层是 **32 位 DLL**，必须用 **i686（32 位目标）的 gcc**；用 64 位 mingw64 编出来的是 64 位 DLL，游戏是 32 位进程，加载不了。**安装方式二选一**，装好后再做下面「让构建脚本找到 gcc」。

**安装方式 A：MSYS2（推荐，包管理、升级方便）**

1. 下载并安装 MSYS2：<https://www.msys2.org/>
2. 打开 MSYS2 终端，更新包数据库（提示关闭终端就按提示重开再执行，直到完成）：
   ```bash
   pacman -Syu
   ```
3. 安装 32 位工具链：
   ```bash
   pacman -S mingw-w64-i686-gcc
   ```
4. gcc 默认在 `C:\msys64\mingw32\bin\gcc.exe`（按你的实际安装目录）。

**安装方式 B：winlibs 免安装压缩包（不想装 MSYS2 时）**

1. 打开 <https://winlibs.com/>（发布页：<https://github.com/brechtsanders/winlibs_mingw/releases>）。
2. 在下载区选 **32-bit / i686** 的 `winlibs-i686-*.zip`（POSIX 线程；`.zip` 用系统自带解压，`.7z` 需要 7-Zip）。
3. 解压到任意目录（如 `C:\mingw32`），确认存在 `C:\mingw32\bin\gcc.exe`。

**让构建脚本找到 gcc（二选一）**

- 方式 1：把 gcc 的 `bin` 目录加入 `PATH`（如 `C:\msys64\mingw32\bin` 或 `C:\mingw32\bin`），新开一个终端后验证：
  ```powershell
  gcc -dumpmachine        # 必须包含 i686，例如 i686-w64-mingw32
  ```
- 方式 2：设环境变量 `SHU_GCC` 指向 `gcc.exe` 的绝对路径：
  ```powershell
  $env:SHU_GCC = 'C:\msys64\mingw32\bin\gcc.exe'                                          # 当前会话
  [Environment]::SetEnvironmentVariable('SHU_GCC','C:\msys64\mingw32\bin\gcc.exe','User')  # 永久（新终端生效）
  ```

`build\build-shim.bat` / `build\build-probe.bat` 的查找顺序：`%SHU_GCC%` → `PATH` 中的 `gcc.exe` → 仓库同级的 `..\..\..\tools\mingw\mingw32\bin\gcc.exe`（本机开发盒的遗留路径）→ 都找不到就报错退出。
（编译时脚本会把 `TMP`/`TEMP` 指到仓库内的 `out\tmp\`，不影响系统临时目录。）

### 0.2 .NET SDK 8 安装与配置（编辑器用）

编辑器（存档 / 数据编辑器，**`.NET Framework 4.8` + WPF**）只需要 **.NET SDK 8**，**不需要 Visual Studio，也不需要 VS Build Tools**。

原因：`net48` 的引用程序集由 NuGet 包 `Microsoft.NETFramework.ReferenceAssemblies` 提供，WPF 的构建目标（`PresentationBuildTasks`）由 SDK 自带，所以 `dotnet build` 能直接编出 `net48` 的 WPF 程序（实测：产物约 8 KB 的最小工程，只依赖 `mscoree.dll`，窗口正常运行）。

**安装（二选一）**

```powershell
winget install Microsoft.DotNet.SDK.8          # 需要管理员
```

或免管理员：下载 `dotnet-sdk-8.0.x-win-x64.zip`，解压到任意目录（如 `C:\tools\dotnet`），把该目录加入 `PATH`。

**验证**

```powershell
dotnet --version        # 应 ≥ 8.0
```

**构建**

```bat
build\build-editor.bat
```

首次构建需联网还原 NuGet 包（约 130 MB），之后可离线。

> 产出物是 `net48` 程序：约 1–2 MB，PE 导入表只有 `mscoree.dll`。
> 目标机 **Win10 1903+ / Win11 自带 .NET Framework 4.8**，所以最终用户**不需要装任何运行时**。

### 0.3 本机（开发盒）的特殊情况

以下只影响**在自动化沙箱里构建**，普通开发机不需要：

- 沙箱子进程**不能写 `%TEMP%`、不能读 `%APPDATA%`**，而父进程可以。直接 `dotnet build` 会报 `Access to the path '...MSBuildTemp' is denied` / `未能读取 NuGet.Config`。
- 绕法：构建前把 `TEMP`/`TMP`/`APPDATA`/`LOCALAPPDATA`/`DOTNET_CLI_HOME`/`NUGET_PACKAGES` 都指到仓库内目录；并且**工程不能放在 `%TEMP%` 下**。
- 此外：本机 `Invoke-WebRequest` 对部分 https 主机报 TLS 错误，下载请用 `curl.exe`。

### 1. 原版游戏放哪里

把原版游戏目录**整体复制**到仓库的 `out\game\`，最终结构：

```
out\game\
├─ ShuiHu.exe            ← 原版主程序（未打补丁）
├─ Data\                 ← .GRP / .LIB / .HUM / .DAB / 字体等
├─ Map\                  ← 关卡地图 / ACT / PAB
├─ Sound\                ← 音效
├─ Music\                ← 音乐（下一节，可后放）
├─ Save\                 ← 存档
└─ Title\                ← 片头 FLC / AVI
```

- `out\game\` 已被 `.gitignore` 忽略（不入库、不推送）。
- 来源：原版光盘/镜像的安装目录（原盘副本）。
- 完整性核对：`out\baseline-sha256.txt` 是这 530 个文件的 SHA-256 基线。
- 可执行文件选择顺序：`ShuiHu_org.exe`（原版，优先）→ `ShuiHu.org`（会自动复制成 `ShuiHu_org.exe`）→ `ShuiHu.exe`；`tools\start-game.ps1` 与测试脚本都按这个顺序。

### 2. 音乐文件 / 原版镜像放哪里

放到 `out\game\Music\`。中间层接管 CD-Audio MCI 自己播，优先级：

1. **CD 镜像（推荐）**：`Music\*.cue` + cue 指向的 `*.bin`，例如 `CD1.cue` + `CD1.bin`——按 cue 轨表直接读 CD-DA PCM 播放；
2. **MP3**：`Music\Track02.mp3` … `Track24.mp3`（系统 MCI 解码）；
3. 两者都没有 → **静音**（与原版无光盘行为一致，不卡游戏）。

- 音乐文件有第三方版权，需自备，不入库。
- 开关：`bin\shim.ini` 的 `bgm=1`（默认开）。

### 3. 编译 + 注册

> 方式 A（便携包）**跳过编译**：双击 `start-game.bat` 即可（自动临时注册 / 退出后清理）；
> 想直接双击游戏 exe 的人才需要 `install.bat` 常驻注册。

```powershell
cd ShuiHu-Toolkit

build\build-shim.bat                                                       # 编译 bin\ShuiHuDDraw.dll（中间层）
build\build-editor.bat                                                     # 编译编辑器（输出 editor\src\ShuiHuEdit.App\bin\Release\net48\ShuiHuEdit.exe）
powershell -NoProfile -ExecutionPolicy Bypass -File tools\start-game.ps1   # 启动（默认临时注册，退出后自动删除）
# 可选：常驻注册（之后可直接双击游戏 exe；uninstall.ps1 还原）
powershell -NoProfile -ExecutionPolicy Bypass -File tools\install.ps1
```

两个构建脚本**互不依赖**：`build-shim.bat` 只用 MinGW gcc，`build-editor.bat` 只用 .NET SDK，缺哪个都不会影响另一个。

> `tools\` 目录里有两个**双击入口**：`start-game.bat` / `start-editor.bat` —— 直接调用同目录的 `start-game.ps1` / `start-editor.ps1`（便携包解压后包根也有同名 `.bat`）。

**接管机制**（编译参数、只写 32 位视图的原因、临时/常驻两种模式、白名单/转发规则）见 [`doc/shim/中间层说明.md`](doc/shim/中间层说明.md) §二。

### 4. 运行游戏

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\start-game.ps1
```

`start-game.ps1` 会按上面的顺序选 exe、检查 BGM 音源、**临时注册**中间层并启动游戏；
游戏退出后由隐藏的清理进程删除注册表（上次异常退出的残留会在下次启动时自动清理）。

- 启动流程：logo FLC → redants FLC → 片头 AVI（约 113 秒）→ 标题画面（新遊戲 / 取回進度 / 退出遊戲）；**播放中点击鼠标左键可跳过片头**。
- 进关卡后按 **F11** 跳关；其它键盘键暂无效（鼠标/右键正常）。
- 窗口默认 2×（1280×960），可拖动、可缩放；开关都在 `bin\shim.ini`（`scale` / `border` / `avi_fill` / `bgm` / `patch_grp` 等）。
- 直接双击 `out\game\ShuiHu.exe` 只在**常驻模式**（跑过 `install.ps1`）下可用。

### 5. 改存档 / 改数据（编辑器）

编辑器是 **.NET Framework 4.8 + WPF** 的绿色程序：不写注册表、不需要管理员权限，配置存在 exe 同目录的 `ShuiHuEdit.ini`。开发仓库可直接双击 **`tools\start-editor.bat`**。

```powershell
# 开发仓库（先编译，再启动；脚本会自动把 out\game 作为游戏目录传进去）
build\build-editor.bat
powershell -NoProfile -ExecutionPolicy Bypass -File tools\start-editor.ps1
# 便携包：直接双击 start-editor.bat（会把包内 game\ 作为游戏目录）
```

- **第一次用**：在工具条选「游戏目录」（含 `Data` / `Map` / `Save` 的那个文件夹）→ 自动识别存档 / 道具表 / 地图。
- **四个数据页面 + 设置/关于**：存档（角色属性/装备槽/金钱/关卡/隐藏技）、道具（`GOODS.DAB` 200 件）、人物编辑（`HUMAN.HUM` 72 职业基础值/成长率 + 技能树（「基础修改 / 拓展修改」两页签：基础页使用原版资源选择器；拓展页可读写 `logic-skills.txt`、追加 MAN 动作组、导入/管理拓展特效包（含直接导入 PNG 序列）、编辑阶段 1/2 特效覆盖、逐段 fx 与命中形状）+ 技能释放预览（按有效值播放，含阶段 0→1→2 链近似预览，可在基础/拓展页签内展开，默认保留左侧技能列表，高度可上下拖动，可手动隐藏列表并保留「放大窗口」））、关卡编辑（`MAP`+`ACT` 地图渲染与布阵，支持矩形多选批量操作）。关卡编辑页工具栏的「**PAB 脚本…**」还可编辑当前关卡同名 `.PAB`（文件头、主流/副流记录 payload、剧情预览；条件字节码只读，详见使用说明 §3.1）。
- **字段微调**：技能「类别」为 0–11 的带功能标签下拉框；字段区下方的说明条默认显示类别说明，鼠标悬停或聚焦字段时显示该字段说明（基础字段不再单独弹悬停提示，逐段表仍保留），`威力`/`暴击`/`附加状态%` 还有行内语义徽标（回复类技能威力为 0/负数时会告警）。段表方向 0–3 有文字注释，触发帧按当前动作块的四朝向最短帧数自动限制。可编辑数值文本输入框先点进（聚焦）后可用滚轮微调：普通 ±1、Shift ±10、Ctrl ±100，到该字段允许范围后停止。
- **加载整条技能**：基础修改页「技能号」右侧唯一的「加载整条技能…」按钮打开来源选择器，列出全部职业的具体技能记录（原版 302 条；每行显示职业、技能序号、Lv、名称、SID、类别、威力）。可按职业筛选，或搜索技能名 / SID / 职业名（多个词用空格分隔）；选中后右侧预览整条 58 B，点「导入（覆盖目标）」才覆盖当前技能。技能号输入已置灰只读，不能再单独修改，只能随整条技能一起更换；底栏原有的「整条导入…」重复入口已移除。同一 SID 可能有多条不同数据，所以来源按「职业 + 技能下标」选择。
- **写入流程**固定：干跑预览 → 确认 → 自动备份 → 写临时文件 → 替换 → 重读校验；存档备份在 `Save\backup_save\`，本体数据备份为同目录 `*.bak`。
- 游戏运行中改存档会被游戏内存存档覆盖；改 `Data`/`Map` 需重启游戏生效（编辑器只提示、不阻止保存）。
- 详细用法见 [`doc/editor/使用说明.md`](doc/editor/使用说明.md)；数据格式保持与历史版本的字节兼容；PAB 编辑为新增功能。

### 6. 验收 / 卸载

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\smoke-v1.ps1 -ExpectDump            # 冒烟：默认跳片头，~45s，14/14
powershell -NoProfile -ExecutionPolicy Bypass -File tools\smoke-v1.ps1 -FullIntro -ExpectDump # 自然片头，~172s，15/15（含 AVI 铺满）
powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-e2e.ps1                    # I-01/I-02：逻辑层事件/命令/指令环端到端（需已构建 hook，运行前关闭游戏）
powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-ext-e2e.ps1                # I-01/I-02：胜利→scene=4→F11→城镇菜单别名扩展端到端
powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-menu-e2e.ps1               # I-01/I-02：全店铺/系统菜单、存读档列表、menu/config/ui 与控件语义名断言
powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-flow-e2e.ps1               # I-03：N01→插入关卡(ACT2-2)→N-ADD01 流程表接管、trigger/route 条件边及 branch 15 分支映射（临时改写 logic_flow）
powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-flow-e2e.ps1 -CustomLevel   # I-03：复制 ACT5-1A 为 insert1，关卡表槽 2 覆盖，N01→insert1→N-ADD01
powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-flow-e2e.ps1 -Expand       # I-03：logic_level_max=127，槽 76 指向 insert1，N01→insert1→N-ADD01
powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-flow-e2e.ps1 -F11Test      # I-03：F11 入口仍走流程表（flow_next.trigger=f11）
powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-flow-e2e.ps1 -F11Bypass    # I-03：logic_flow_f11=0，F11 跳过流程表、保留原 PAB B
powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-flow-e2e.ps1 -CustomLevel -LoadSave  # I-03：读档 save1（u16@13/@21=2）加载 insert1
powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-flow-e2e.ps1 -Expand -LoadSave      # I-03：读档 save1（u16@13/@21=76）经扩表加载 insert1
powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-levelpack-selftest.ps1    # I-03 关卡包转换器离线回归（模板复制/PAB头/条件映射/冲突/DryRun）
powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-skill-e2e.ps1             # I-04：class=1/skill=1 自定义动作/宽度与两段不同特效
powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-skill-e2e.ps1 -Shape      # I-04：追加 5 格自定义形状，命中两个不同敌格
powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-skill-e2e.ps1 -Resources  # I-04：追加 MAN 动作组 + EFFECT 新编号，跑通后恢复原 LIB
powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-skill-e2e.ps1 -EffectPack # I-04：使用 bin\effects-ext 拓展特效（需先导入包）
powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-skill-e2e.ps1 -EffectPack -StageFx     # I-04：阶段 1=拓展特效、阶段 2=39，均完成结算
powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-skill-e2e.ps1 -EffectPack -StageFxBoth # I-04：阶段 1/2 都用拓展特效
powershell -NoProfile -ExecutionPolicy Bypass -File tools\uninstall.ps1                        # 卸载（还原系统 ddraw）
```

> 测试脚本默认用**真实右键跳过片头**（`tools\intro-skip.ps1`，~20s 到标题、输入正常）；加 `-FullIntro` 回到自然片头。
> `tools\autoplay-test.ps1` **已知失效**（PostMessage 点击链路自 `mouse_inject=0` 起不生效，待重写）；第一关证据以 `out\shots\level1-loaded.png` 为准。
> `tools\logic-e2e.ps1`、`tools\logic-ext-e2e.ps1`、`tools\logic-menu-e2e.ps1`、`tools\logic-flow-e2e.ps1` 与 `tools\logic-skill-e2e.ps1` 走逻辑层（`shim.ini logic=1`，临时改写并在结束时按原字节恢复），启动自己的游戏进程并在结束时关闭；`logic-skill-e2e.ps1 -Resources` 还会临时换入追加后的 MAN.LIB / EFFECT.LIB、结束时恢复并校验 SHA-256。
> `logic-skill-e2e.ps1 -EffectPack` 使用已由编辑器导入到 `bin\effects-ext` 的拓展包，不改原版 `EFFECT.LIB`；`-StageFx` / `-StageFxBoth` 必须与 `-EffectPack` 同用。

验收证据：`doc\shim\BGM与F11验收证据.md`（BGM / F11 的实测记录）与 `out\shots\`（15 张关键截图）。

# 目录结构说明

```
ShuiHu-Toolkit\
├─ README.md                       本文件
├─ LICENSE                         MIT
├─ .privacy\                       图片 SHA-256 allowlist（所有入库图片必须登记）
├─ .githooks\                      pre-commit / pre-push 本地门禁（git config core.hooksPath .githooks）
├─ .github\workflows\privacy.yml   CI：每次 push / PR 跑隐私扫描
├─ shim\                           中间层（C，MinGW i686）
│  ├─ shim.c                       源码（COM 替身 + 8bpp→32bpp + 窗口子类化 + 输入 + BGM）
│  ├─ README.md                    中间层源码说明 / 构建与调试备忘
│  └─ probe\probe.c                DirectDraw 探针源码（证明 Win11 设不了 8bpp）
├─ editor\                         编辑器（.NET Framework 4.8 + WPF）
│  ├─ ShuiHuEdit.sln               解决方案（Core / Cli / App / Tests 四工程）
│  ├─ src\ShuiHuEdit.Core\         数据层（解析 / 校验 / 备份 / 写盘；无 UI 依赖）
│  ├─ src\ShuiHuEdit.Cli\          命令行工具（排障 / 批量操作）
│  ├─ src\ShuiHuEdit.App\          WPF 界面（存档 / 道具 / 人物编辑 / 关卡编辑 / 设置 / 关于 + PAB 脚本窗口）
│  └─ tests\ShuiHuEdit.Tests\      数据层自检（2,000+ 断言）
├─ doc\                            文档
│  ├─ shim\                        中间层文档
│  │  ├─ 使用说明.md               面向使用者：安装 / 操作 / 配置 / 常见问题 / 卸载
│  │  ├─ 中间层说明.md             运行 / 实现原理 / 输入链路 / BGM / 已知限制 / 排障
│  │  ├─ BGM与F11验收证据.md       BGM 与 F11 的完整取证记录
│  │  ├─ 发布流程.md               打 tag / 打包 / 发 Release 操作手册
│  │  └─ 逻辑层hook与行为修改评估.md  逻辑层 DLL 注入（改行为逻辑）可行性评估（2026-12-15）
│  ├─ 隐私与提交约束.md           隐私红线 / allowlist 更新流程 / 构建与发布门禁
│  ├─ editor\                      编辑器文档
│  │  ├─ 使用说明.md               面向使用者：页面与 PAB 编辑怎么用 / 备份与恢复 / 注意事项
│  │  ├─ 开发说明.md               目录、构建、自检、CLI 表面、页面契约
│  │  ├─ 开发进度.md               当前状态 + 全部验收证据
│  │  ├─ 界面草图-v1.md            界面基准（§十三 为用户确认修订）
│  │  ├─ 技能字段表.md             58 B 技能字段含义与技术细节（字段释义仅保留功能说明；基础页用说明条显示）
│  │  ├─ reference\                旧界面截图（人物编辑 / 主窗口）
│  │  └─ screenshots\              新界面截图（存档/道具/人物/关卡四页）
│  └─ reverse\                     逆向分析资料（core / topics / evidence）
│     ├─ core\                     分析报告 / 错误模式与整改
│     ├─ topics\                   各专题报告（PAB / PANEL / 战斗 / 技能 / 数值…）
│     ├─ evidence\                 证据样本（9 个存档探针 + 截图，含 SHA-256 清单）
│     └─ archive_reference\        历史参考脚本 / 旧 UI 草图（只读、不进构建链）
├─ dist\                           打包与发布（产物被 .gitignore 忽略）
│  ├─ make-release.ps1             生成便携包 zip + SHA256SUMS（中间层/逻辑层 + 编辑器 + 文档）
│  ├─ RELEASE_NOTES_v*.md          Release 说明
│  ├─ RELEASE_NOTES_TEMPLATE.md    Release 说明模板
│  └─ wrap\                        便携包用的双击入口
│                                  （install.bat / uninstall.bat / start-game.bat / start-editor.bat）
├─ bin\
│  ├─ shim.ini                     配置：exe 白名单 / 窗口 / 缩放 / BGM / 补丁 / 诊断（入库）
│  ├─ ShuiHuDDraw.dll              编译产物（不入库，build\build-shim.bat 生成）
│  ├─ shim.log                     运行日志（不入库）
│  └─ dump\                        帧导出（不入库，shim.ini 的 dump=1 时生成）
├─ build\
│  ├─ build-shim.bat               构建中间层（MinGW i686）
│  ├─ build-probe.bat              构建 DirectDraw 探针
│  └─ build-editor.bat             构建编辑器（.NET SDK 8）
├─ tools\                          安装 / 运行 / 构建 / 验收脚本
│  ├─ install.ps1 / uninstall.ps1  HKCU 注册 / 卸载
│  ├─ start-game.ps1               启动游戏（自动选 exe + BGM 检查）
│  ├─ start-editor.ps1             启动编辑器（检查 exe / .NET 4.8 / 游戏目录）
│  ├─ start-game.bat               双击跑游戏（调用同目录 start-game.ps1）
│  ├─ start-editor.bat             双击改存档/数据（调用同目录 start-editor.ps1）
│  ├─ editor-regress.ps1           编辑器回归总入口（构建 + 测试 + 界面自检）
│  ├─ editor-sandbox.ps1           并行开发用：App 工程隔离副本
│  ├─ intro-skip.ps1               测试公用：真实右键跳过片头 + 取窗口非黑占比 + 真实鼠标点击
│  ├─ smoke-v1.ps1                 冒烟验收（默认跳片头；-FullIntro 测自然片头）
│  ├─ logic-e2e.ps1                I-01/I-02 逻辑层事件 / 命令 / 指令环端到端测试
│  ├─ logic-ext-e2e.ps1            I-01/I-02 扩展端到端：胜利 / scene=4 / F11 / 城镇菜单
│  ├─ logic-menu-e2e.ps1            I-01/I-02 全店铺/系统菜单与存读档列表端到端测试
│  ├─ logic-flow-e2e.ps1            I-03 流程表/条件规则/空槽新关/127 槽扩表/分支映射/读档入口端到端（N01 / 插入关卡 / N-ADD01）
│  ├─ logic-skill-e2e.ps1           I-04 技能覆盖（-Shape 自定义形状，-Resources 追加 MAN/EFFECT 并恢复，-EffectPack/-StageFx/-StageFxBoth 拓展特效与阶段链）
│  ├─ man-effect-pack.ps1           I-04 MAN 动作组 / EFFECT 新编号追加工具（默认输出新文件）
│  ├─ logic-levelpack.ps1           I-03 自定义关卡包 JSON → 关卡文件 + 流程/分支映射
│  ├─ logic-levelpack-selftest.ps1  关卡包转换器离线回归（字节复制/PAB头/冲突/DryRun）
│  ├─ autoplay-test.ps1            全自动流程验收（⚠ 点击链路失效，待重写）
│  ├─ observe-copy.ps1             副本运行时间线 + 事件日志（默认跳片头）
│  ├─ audio-peak.ps1               音频峰值采样（验证 BGM）
│  ├─ capture-copy.ps1 / window-test.ps1
│  │                               按时刻截图 / 窗口拖动缩放验证（默认跳片头）
│  └─ check-privacy.ps1            隐私 / 仓库卫生扫描（钩子、CI、构建、打包共用）
└─ out\                            运行目录（证据文档见 doc\；大文件均被 .gitignore 忽略）
    ├─ baseline-sha256.txt         CD 原版基线（530 文件 SHA-256）
    ├─ shots\                      关键截图（15 张）
    ├─ game\                       ★ 原版游戏副本 + Music（自备，不入库）
    ├─ tmp\                        构建/调试临时目录（不入库）
    └─ backup\                     注册表备份（不入库）
```

**图例**：★ = 运行游戏必需（自备，不入库）；标注「不入库」的均由 `.gitignore` 忽略。

# 隐私与提交约束（强制）

本仓库是公共仓库。以下限制由 `.githooks/`、`.github/workflows/privacy.yml` 与 `tools\check-privacy.ps1` 强制检查，任何一条不过都不能提交、合并或发布：

- **不提交本机用户目录绝对路径、当前系统用户名、个人邮箱、token/私钥**。文档中的路径统一写 `%USERPROFILE%\...`、`<repo>\...` 或相对路径。
- **截图必须使用中性游戏目录路径**（如 `C:\Games\ShuiHu`）或提交前脱敏；所有被跟踪图片都登记在 `.privacy\image-allowlist.json`，更新图片需人工审阅并显式更新 allowlist。
- **不提交可执行文件 / PDB / zip / 日志等产物**（`*.exe`、`*.dll`、`*.pdb`、`*.zip`、`*.log` 等）；Release 附件只走 GitHub Releases。
- `Release` 构建已关闭 PDB；`build\build-editor.bat` 与 `dist\make-release.ps1` 会扫描二进制中的本机路径，失败即中止。
- 本地 clone 后执行一次：`git config core.hooksPath .githooks`（Windows 下钩子会调用 `check-privacy.ps1`）。GitHub 上应把 `privacy` 检查设为 `main` 的必需状态检查。

完整规则与图片 allowlist 更新流程见 [`doc/隐私与提交约束.md`](doc/隐私与提交约束.md)。
