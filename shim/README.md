# shim\ —— 中间层（DirectDraw 替身）

本目录 = **中间层**（C 源码，原 `src\`）。

| 路径 | 说明 |
|---|---|
| `shim\shim.c` | `bin\ShuiHuDDraw.dll` 的唯一源码（COM 层 DirectDraw 替身 + 8bpp→32bpp + 窗口子类化 + 输入 + BGM） |
| `shim\hook\shuihu-hook.c`、`shim\hook\hp_hook.S` | `bin\shuihu-hook.dll` 逻辑层原型（I-01：记录 HP/MP 扣血/回复、原始输入、单位动作、回合/场景与地图加载/胜负结局 JSONL，支持 `logic_events` 过滤与大小轮转；I-02：轮询 `logic-commands.txt` 执行测试命令，含动作/等待条件/选中/流程与菜单按钮/7 按钮指令环/F11；`bin\shim.ini` 的 `logic=1` 时由 shim 加载） |
| `shim\probe\probe.c` | DirectDraw 能力探针（`build\build-probe.bat` → `shim\probe\probe.exe`） |

构建：

```bat
build\build-shim.bat      :: -> bin\ShuiHuDDraw.dll
build\build-hook.bat      :: -> bin\shuihu-hook.dll（need shim.ini logic=1）
build\build-probe.bat     :: -> shim\probe\probe.exe
```

文档见 `doc\shim\中间层说明.md`（实现原理 / 输入链路 / BGM / 排障）、`doc\shim\BGM与F11验收证据.md`；逻辑层见 `doc\shim\逻辑层调试接口.md`。

> **中间层实现不依赖编辑器**：编辑器（`editor\`）与中间层（`shim\`）仍是两条独立的代码线。逻辑层（`shim\hook\`）是中间层的可选组件，由 `shim.c` 的 `[shim] logic` 开关按需加载；除这个加载入口外，不改变中间层的呈现/输入逻辑。编辑器的拓展修改页可以读写逻辑层使用的 `bin\logic-skills.txt`、MAN/EFFECT 文件并检测 `shim.ini` / hook DLL 状态，但中间层构建不依赖编辑器。逻辑日志写入 `bin\logic.jsonl`（运行产物，不入库）。
