# shim\ —— 中间层（DirectDraw 替身）

本目录 = **中间层**（C 源码，原 `src\`）。

| 路径 | 说明 |
|---|---|
| `shim\shim.c` | `bin\ShuiHuDDraw.dll` 的唯一源码（COM 层 DirectDraw 替身 + 8bpp→32bpp + 窗口子类化 + 输入 + BGM） |
| `shim\probe\probe.c` | DirectDraw 能力探针（`build\build-probe.bat` → `shim\probe\probe.exe`） |

构建：

```bat
build\build-shim.bat      :: -> bin\ShuiHuDDraw.dll
build\build-probe.bat     :: -> shim\probe\probe.exe
```

文档见 `doc\shim\中间层说明.md`（实现原理 / 输入链路 / BGM / 排障）与 `doc\shim\BGM与F11验收证据.md`。

> **本目录不在编辑器任务范围内**：编辑器（`editor\`）与中间层（`shim\`）两条线互不依赖，`shim.c` 一行不改。