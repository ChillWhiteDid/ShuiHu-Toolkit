using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ShuiHuEdit.App.Controls;
using ShuiHuEdit.App.Infrastructure;
using ShuiHuEdit.App.Services;
using ShuiHuEdit.App.ViewModels;
using ShuiHuEdit.App.ViewModels.Map;
using Dlg = ShuiHuEdit.App.Views.Dialogs.Dialogs;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.Views
{
    /// <summary>
    /// 关卡编辑页（P5/P6）：MAP 棋盘 + ACT 布阵。
    ///
    /// <para>页面只做「视图 + 交互编排」：画布在 <c>Controls\MapCanvas</c>，数据与状态在
    /// <see cref="MapPageViewModel"/>；写入/恢复的确认对话框统一走 <see cref="Dialogs"/>。</para>
    ///
    /// <para><b>写入</b>：干跑变更清单 → 用户确认 → MAP/ACT 各自备份 → 原子写 → 重读校验（Core 完成）→ 重载刷新。
    /// <b>恢复</b>：先选 MAP 备份恢复，再询问是否继续恢复 ACT 备份。</para>
    /// </summary>
    public partial class MapPage : PageBase
    {
        private readonly MapPageViewModel _vm = new MapPageViewModel();
        private Window _hookedWindow;
        private bool _syncingUi;
        private bool _boardCollapsed;
        private int _lastScrolledRowIndex = -1;

        /// <summary>构造：建 VM、绑定事件（Ctx 由壳稍后 Attach）。</summary>
        public MapPage()
        {
            InitializeComponent();
            DataContext = _vm;

            _vm.Changed += Vm_Changed;
            _vm.FocusCellRequested += Vm_FocusCellRequested;

            Canvas.CellClicked += Canvas_CellClicked;
            Canvas.HoverCellChanged += Canvas_HoverCellChanged;
            Canvas.ViewChanged += Canvas_ViewChanged;

            Loaded += MapPage_Loaded;
            Unloaded += MapPage_Unloaded;

            ApplyBoardCollapsed(false);
        }

        public override string Title { get { return "关卡编辑"; } }

        public override string Subtitle { get { return "MAP 棋盘 + ACT 布阵 + PAB 脚本（游戏本体数据）"; } }

        public override bool CanWrite { get { return true; } }

        public override string WriteLabel { get { return "写入地图"; } }

        /// <summary>打开当前关卡的 PAB 脚本编辑器（独立窗口；不改 MAP/ACT）。</summary>
        private void Pab_Click(object sender, RoutedEventArgs e)
        {
            if (Ctx == null || !_vm.HasLevel || _vm.Data == null || string.IsNullOrEmpty(_vm.Data.MapName))
            {
                ShowError("PAB 脚本", "请先打开一个关卡，再编辑它的 PAB 脚本。");
                return;
            }

            string path = Path.Combine(Ctx.Dir.MapDirectory, _vm.Data.MapName + ".PAB");
            if (!File.Exists(path))
            {
                ShowError("PAB 脚本", "找不到 PAB 文件：\n" + path);
                return;
            }

            var win = new PabEditorWindow(path);
            win.Owner = Window.GetWindow(this);
            win.ShowDialog();
            if (win.Saved)
                Notify("PAB 脚本已保存：" + Path.GetFileName(path));
        }

        // ---------------------------------------------------------------- 生命周期

        public override void OnActivated()
        {
            _vm.Attach(Ctx);
            _vm.LoadFromContext(false);
            SyncAll();
        }

        public override void OnDeactivated()
        {
        }

        public override void OnDirectoryChanged()
        {
            if (Ctx == null) return;
            _vm.Attach(Ctx);

            // 关卡下拉被换成另一张图时，若有未保存改动先问一句（不静默丢草稿）
            if (_vm.HasLevel && _vm.IsDirty)
            {
                string name = Ctx.Dir != null ? Ctx.Dir.SelectedMapName : null;
                if (!string.IsNullOrEmpty(name) &&
                    !string.Equals(name, _vm.Data.MapName, StringComparison.OrdinalIgnoreCase))
                {
                    MessageBoxResult r = MessageBox.Show(
                        "当前关卡「" + _vm.Data.MapName + "」有未保存的改动。\n放弃改动并切换到「" + name + "」？",
                        "关卡编辑", MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (r != MessageBoxResult.Yes) return;
                }
            }

            _vm.LoadFromContext(false);
            SyncAll();
        }

        public override void Reload()
        {
            _vm.ForceReload();
            SyncAll();
        }

        private void MapPage_Loaded(object sender, RoutedEventArgs e)
        {
            if (Ctx != null)
            {
                _vm.Attach(Ctx);
                _vm.LoadFromContext(false);
            }
            SyncAll();

            _hookedWindow = Window.GetWindow(this);
            if (_hookedWindow != null) _hookedWindow.PreviewKeyDown += Window_PreviewKeyDown;
        }

        private void MapPage_Unloaded(object sender, RoutedEventArgs e)
        {
            if (_hookedWindow != null)
            {
                _hookedWindow.PreviewKeyDown -= Window_PreviewKeyDown;
                _hookedWindow = null;
            }
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (_vm.Undo()) { Notify("已撤销一步（整关快照）"); e.Handled = true; }
            }
            else if (e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (_vm.Redo()) { Notify("已重做一步"); e.Handled = true; }
            }
            else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
            {
                RequestWrite();
                e.Handled = true;
            }
        }

        // ---------------------------------------------------------------- 写入 / 恢复

        public override bool RequestWrite()
        {
            if (!_vm.HasLevel)
            {
                Notify("没有打开关卡：先在工具条选游戏目录 + 地图");
                return false;
            }
            if (!_vm.IsDirty)
            {
                Notify("没有需要写入的修改");
                return false;
            }

            Window owner = Window.GetWindow(this);
            List<string> lines = _vm.BuildChangeLines(300);
            string extra = "写入前自动备份到：" + _vm.BackupDirectory + "\\<原名>_YYYYMMDD-HHMMSS.bak";
            if (Ctx != null && Ctx.GameWatcher != null && Ctx.GameWatcher.IsRunning)
            {
                extra += "\n⚠ 检测到游戏正在运行：MAP/ACT 改动需要重进该关（或重启游戏）才生效。";
            }

            if (!Dlg.ConfirmWrite(owner, "写入地图（MAP + ACT）", _vm.BuildTargetFileText(), lines, extra)) return false;

            string message;
            string backups;
            if (!_vm.WriteToDisk(out message, out backups))
            {
                ShowError("写入地图", message);
                SyncAll();
                return false;
            }

            SetLastOperation(message);
            Notify(message + "；备份：" + (backups ?? string.Empty).Replace("\n", "；"));
            SyncAll();
            return true;
        }

        public override bool RequestRestore()
        {
            if (!_vm.HasLevel)
            {
                Notify("没有打开关卡：先在工具条选游戏目录 + 地图");
                return false;
            }

            Window owner = Window.GetWindow(this);
            string mapDir = _vm.BackupDirectory;
            string pattern = _vm.BackupPatternAll;

            // MAP 与 ACT 备份一起列出（以前只列 MAP：只写过布阵时这里会显示 0 个备份，误以为「读不到文件」）
            int count = 0;
            try
            {
                if (Directory.Exists(mapDir))
                {
                    foreach (string f in Directory.GetFiles(mapDir, pattern)) { count++; }
                }
            }
            catch (Exception) { count = 0; }
            if (count == 0)
            {
                Notify("没有找到本关的备份：" + Path.Combine(mapDir, pattern) +
                       "\n（写入地图时会自动在 Map 目录生成 <原名>_<时间戳>.bak）");
                return false;
            }

            string bak = Dlg.PickBackup(owner, mapDir, pattern,
                "恢复备份（MAP / ACT，共 " + count + " 个）", DescribeBackup);
            if (bak == null) return false;

            string message;
            if (!_vm.RestoreFromBackup(bak, out message))
            {
                ShowError("恢复", message);
                SyncAll();
                return false;
            }
            SetLastOperation(message);
            Notify(message);
            SyncAll();
            return true;
        }

        /// <summary>恢复备份对话框的预览文本：按文件名区分 MAP / ACT 并给出大小/时间/恢复说明。</summary>
        private static string DescribeBackup(string path)
        {
            try
            {
                string name = Path.GetFileName(path);
                bool isAct = name.IndexOf(".ACT_", StringComparison.OrdinalIgnoreCase) >= 0;
                var fi = new FileInfo(path);
                string detail = isAct ? DescribeActBackup(path) : DescribeMapBackup(path);
                return string.Format("{0}\n类型：{1}\n大小：{2:N0} 字节    修改时间：{3:yyyy-MM-dd HH:mm:ss}\n{4}\n恢复后会自动把当前文件再备份一份。",
                    path,
                    isAct ? "ACT（布阵数据）" : "MAP（地图格数据）",
                    fi.Length, fi.LastWriteTime,
                    detail);
            }
            catch (Exception ex)
            {
                return "预览失败：" + ex.Message;
            }
        }

        private static string DescribeMapBackup(string path)
        {
            try
            {
                ShMap m;
                int rc = ShMap.Load(path, out m);
                if (rc != 0) return "不是合法 MAP（Core 返回 " + rc + "）";
                return string.Format("MAP 备份预览：{0}×{1} · {2} 条记录（格 {3} + 附加层 {4}）· {5} 字节",
                    m.W, m.H, m.N, m.Cells, m.Layers, m.Size);
            }
            catch (Exception ex)
            {
                return "预览失败：" + ex.Message;
            }
        }

        private static string DescribeActBackup(string path)
        {
            try
            {
                ShAct a;
                int rc = ShAct.Load(path, out a);
                if (rc != 0) return "不是合法 ACT（Core 返回 " + rc + "）";
                return string.Format("ACT 备份预览：{0} 条记录 · {1} 字节", a.Count, a.Size);
            }
            catch (Exception ex)
            {
                return "预览失败：" + ex.Message;
            }
        }

        // ---------------------------------------------------------------- VM 事件

        private void Vm_Changed(object sender, EventArgs e)
        {
            SyncAll();
        }

        private void Vm_FocusCellRequested(object sender, EventArgs e)
        {
            if (_vm.HasLevel && _vm.CurrentGx >= 0 && _vm.CurrentGy >= 0)
            {
                Canvas.FocusCell(_vm.CurrentGx, _vm.CurrentGy);
            }
        }

        // ---------------------------------------------------------------- 画布事件

        private void Canvas_CellClicked(object sender, MapCellEventArgs e)
        {
            _vm.OnCanvasClick(e.Gx, e.Gy, e.Shift);
        }

        private void Canvas_HoverCellChanged(object sender, MapCellEventArgs e)
        {
            _vm.OnCanvasHover(e.Gx, e.Gy);
        }

        private void Canvas_ViewChanged(object sender, EventArgs e)
        {
            UpdateHud();
        }

        private void Canvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            _vm.EndEditBatch();
        }

        // ---------------------------------------------------------------- 工具条

        private void Undo_Click(object sender, RoutedEventArgs e)
        {
            if (!_vm.Undo()) Notify("没有可撤销的操作");
        }

        private void Redo_Click(object sender, RoutedEventArgs e)
        {
            if (!_vm.Redo()) Notify("没有可重做的操作");
        }

        private void ZoomCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingUi) return;
            if (ZoomCombo.SelectedIndex < 0) return;
            double[] levels = { 0.25, 1.0, 2.0, 4.0 };
            _vm.Zoom = levels[Math.Min(ZoomCombo.SelectedIndex, levels.Length - 1)];
        }

        private void BoardToggle_Checked(object sender, RoutedEventArgs e)
        {
            ApplyBoardCollapsed(false);
        }

        private void BoardToggle_Unchecked(object sender, RoutedEventArgs e)
        {
            ApplyBoardCollapsed(true);
        }

        private void ApplyBoardCollapsed(bool collapsed)
        {
            _boardCollapsed = collapsed;
            if (BoardRow == null) return;
            BoardRow.Height = collapsed ? new GridLength(42) : new GridLength(332);
            if (FieldsPanel != null) FieldsPanel.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            if (ActGrid != null) ActGrid.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        }

        private void Locate_Click(object sender, RoutedEventArgs e)
        {
            string error;
            if (!_vm.TryLocateCell(LocateXBox.Text, LocateYBox.Text, out error))
            {
                Notify("定位失败：" + error);
                return;
            }
            Notify(string.Format("已定位到格 ({0},{1})：tile {2}", _vm.CurrentGx, _vm.CurrentGy, _vm.CurrentTileId));
        }

        private void ApplyTile_Click(object sender, RoutedEventArgs e)
        {
            string error;
            if (!_vm.TryApplyTile(TileInputBox.Text, out error))
            {
                Notify("设置图块失败：" + error);
                return;
            }
            Notify(_vm.HasRectSelection
                ? string.Format("矩形区域 {0} 格的地面 tileId → {1}（内存暂存）", _vm.RectCellCount, TileInputBox.Text.Trim())
                : string.Format("格 ({0},{1}) 地面 tileId → {2}（内存暂存）",
                    _vm.CurrentGx, _vm.CurrentGy, _vm.CurrentTileId));
        }

        // ---------------------------------------------------------------- 布阵按钮

        private void Add_Click(object sender, RoutedEventArgs e)
        {
            string message;
            if (!_vm.AddUnit(out message)) Notify(message);
            else SetLastOperation(message);
        }

        private void Delete_Click(object sender, RoutedEventArgs e)
        {
            string question;
            if (_vm.HasRectSelection)
            {
                question = "删除矩形区域（" + _vm.RectCellCount + " 格）里的所有布阵记录？\n（只在内存生效，点工具条「写入地图」才落盘）";
            }
            else if (_vm.SelectedRow != null)
            {
                question = "删除布阵记录 " + (_vm.SelectedRow.Index + 1) + "？\n（只在内存生效，点工具条「写入地图」才落盘）";
            }
            else
            {
                Notify("先在表格里选中一条布阵记录，或在画布上 Shift+点击选一个矩形区域");
                return;
            }
            MessageBoxResult r = MessageBox.Show(question, "删除单位", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;

            string message;
            if (!_vm.DeleteUnitsInSelection(out message)) Notify(message);
            else SetLastOperation(message);
        }

        private void Copy_Click(object sender, RoutedEventArgs e)
        {
            string message;
            if (!_vm.CopySelectedUnit(out message)) Notify(message);
            else SetLastOperation(message);
        }

        private void Paste_Click(object sender, RoutedEventArgs e)
        {
            string message;
            if (!_vm.PasteUnit(out message)) Notify(message);
            else SetLastOperation(message);
        }

        // ---------------------------------------------------------------- 图块板

        private void PaletteTabCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingUi) return;
            if (PaletteTabCombo.SelectedIndex < 0) return;
            string[] tabs = { "GROUND", "UPPER", "GRID" };
            _vm.SetPaletteTab(tabs[Math.Min(PaletteTabCombo.SelectedIndex, tabs.Length - 1)]);
        }

        private void PalettePrev_Click(object sender, RoutedEventArgs e)
        {
            _vm.PalettePrevPage();
        }

        private void PaletteNext_Click(object sender, RoutedEventArgs e)
        {
            _vm.PaletteNextPage();
        }

        // ---------------------------------------------------------------- 同步 UI

        private void SyncAll()
        {
            if (Canvas == null) return;
            _syncingUi = true;
            try
            {
                SyncCanvas();
                SyncZoomCombo();
                SyncPaletteCombo();
                UpdateButtonStates();
                UpdateHud();
                if (Ctx != null) SetContextStatus(_vm.ContextStatsText);

                // 从画布点选单位时，列表要跟着选中并滚动到该行（否则记录在列表下方时看起来「没选中」）
                if (ActGrid != null)
                {
                    if (_vm.SelectedRow != null)
                    {
                        if (_vm.SelectedRow.Index != _lastScrolledRowIndex)
                        {
                            _lastScrolledRowIndex = _vm.SelectedRow.Index;
                            ActGrid.SelectedItem = _vm.SelectedRow;
                            ActGrid.ScrollIntoView(_vm.SelectedRow);
                        }
                    }
                    else
                    {
                        _lastScrolledRowIndex = -1;
                    }
                }
            }
            finally
            {
                _syncingUi = false;
            }
        }

        private void SyncCanvas()
        {
            Canvas.Data = _vm.Data;
            Canvas.Zoom = _vm.Zoom;
            Canvas.ShowGrid = _vm.ShowGrid;
            Canvas.CurrentX = _vm.CurrentGx;
            Canvas.CurrentY = _vm.CurrentGy;
            Canvas.SelectedUnit = _vm.SelectedRow != null ? _vm.SelectedRow.Index : -1;
            Canvas.PaintTile = _vm.PaintTile;
            Canvas.RectX0 = _vm.HasRectSelection ? _vm.RectX0 : -1;
            Canvas.RectY0 = _vm.HasRectSelection ? _vm.RectY0 : -1;
            Canvas.RectX1 = _vm.HasRectSelection ? _vm.RectX1 : -1;
            Canvas.RectY1 = _vm.HasRectSelection ? _vm.RectY1 : -1;
            // 数据可能被就地改过（画笔/撤销/重做/重载都不改 DP 值），让画布强制重新合成
            Canvas.Refresh();
        }

        private void SyncZoomCombo()
        {
            if (ZoomCombo == null) return;
            double z = _vm.Zoom;
            int idx = 1;
            if (Math.Abs(z - 0.25) < 1e-6) idx = 0;
            else if (Math.Abs(z - 1.0) < 1e-6) idx = 1;
            else if (Math.Abs(z - 2.0) < 1e-6) idx = 2;
            else if (Math.Abs(z - 4.0) < 1e-6) idx = 3;
            if (ZoomCombo.SelectedIndex != idx) ZoomCombo.SelectedIndex = idx;
        }

        private void SyncPaletteCombo()
        {
            if (PaletteTabCombo == null) return;
            int idx = _vm.PaletteTab == "UPPER" ? 1 : (_vm.PaletteTab == "GRID" ? 2 : 0);
            if (PaletteTabCombo.SelectedIndex != idx) PaletteTabCombo.SelectedIndex = idx;
        }

        private void UpdateButtonStates()
        {
            UndoBtn.IsEnabled = _vm.CanUndo;
            RedoBtn.IsEnabled = _vm.CanRedo;
            AddBtn.IsEnabled = _vm.HasAct;
            DeleteBtn.IsEnabled = _vm.HasAct && (_vm.HasSelection || _vm.HasRectSelection);
            CopyBtn.IsEnabled = _vm.HasAct && _vm.HasSelection;
            PasteBtn.IsEnabled = _vm.PasteEnabled;
            LocateBtn.IsEnabled = _vm.HasLevel;
            ApplyTileBtn.IsEnabled = _vm.HasLevel;
        }

        private void UpdateHud()
        {
            if (ViewInfoText == null) return;
            ViewInfoText.Text = string.Format("缩放 {0} · 相机 ({1},{2})", _vm.ZoomText, Canvas.CameraX, Canvas.CameraY);
        }
    }
}