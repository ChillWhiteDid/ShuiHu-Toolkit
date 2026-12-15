## 这是什么

让 1999 年的 Win9x 游戏**《水浒传之梁山好汉》在 Windows 11 上直接跑起来**的中间层：
**不改游戏 EXE、不装驱动、不需要编译器**（本包已带预编译 DLL）。

## 快速开始（3 步，无需编译）

1. 下载 `ShuiHu-Win11-Layer-vX.Y.zip` 并**解压**到任意目录（建议路径不含空格/中文）；
2. 把**原版游戏文件**全部放进 `game\` 子目录；
3. 双击 **`start-game.bat`** —— 会自动**临时接管**并启动游戏，**游戏退出后自动还原注册表**（免管理员）。

冷启动约 1.5–2 分钟（片头 FLC → AVI → 标题），左键可跳过片头。
标题画面点「新遊戲」→ 输名字 → 確定 → 进第一关。

音乐（可选）：把 `CD1.cue`+`CD1.bin` 或 `Track02.mp3…` 放进 `game\Music\`；没有则静音运行。

> 想直接双击游戏 exe 的人可以额外跑一次 `install.bat`（常驻模式），用完 `uninstall.bat` 还原。

## 本版内容

- 8bpp → 32bpp 软件渲染中间层（COM 层接管 `CLSID_DirectDraw`）
- 2× 整数放大 + DPI 感知 + 可拖动窗口；片头 AVI 放大铺满窗口
- 鼠标左右键（含右键双事件修复）、建角输入
- **F11 关卡内跳关**
- **BGM**：CD 镜像 > MP3 > 静音（接管 CD-Audio MCI）
- 游戏堆越界 bug 内存补丁
- 默认**临时接管**（`start-game.bat` 启动前只写 HKCU 32 位视图、游戏退出后自动删除）；可选 `install.bat` 常驻模式

## 已知限制

- 除 F11 外的键盘键（ESC / 方向 / 空格）暂无效（DirectInput 在 Win11 下无法 Acquire）
- 游戏本体与音乐为第三方版权，**不随包分发**，请自备合法副本
- 仅 Windows 11 64 位 + PowerShell 5.1 验证

## 校验

下载后可用 `SHA256SUMS.txt` 校验 zip 完整性：

```powershell
Get-FileHash .\ShuiHu-Win11-Layer-vX.Y.zip -Algorithm SHA256
Get-Content .\SHA256SUMS.txt
```

## 详细文档

- `使用说明.md`（包内）——安装、操作、配置、常见问题
- `doc\中间层说明.md`——实现原理 / 输入链路 / BGM / 排障
- `doc\BGM与F11验收证据.md`——实测取证记录