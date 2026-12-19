using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ShuiHuEdit.App.Services;
using ShuiHuEdit.App.ViewModels.Human;
using ShuiHuEdit.App.Views.Dialogs;
using ShuiHuEdit.Core;
using DialogFx = ShuiHuEdit.App.Views.Dialogs.Dialogs;

namespace ShuiHuEdit.App.Views.Human
{
    /// <summary>
    /// 「拓展修改」页签内容（真实数据）。DataContext 是 <see cref="SkillOverlayViewModel"/>：
    /// 形状网格只改模型并同步勾选；资源追加按钮直接调工作区，确认/错误弹窗走共享对话框。
    /// </summary>
    public partial class SkillOverlayPanel : UserControl
    {
        private readonly List<ToggleButton> _shapeCells = new List<ToggleButton>();

        public SkillOverlayPanel()
        {
            InitializeComponent();
            BuildShapeGrid();
            DataContextChanged += OnOverlayDataContextChanged;
        }

        /// <summary>新动作/新特效追加后触发，宿主据此刷新基础页的原版资源候选。</summary>
        public event Action ResourcesChanged;

        /// <summary>
        /// 即将开始写 MAN/EFFECT 文件；宿主应在这时释放页内预览持有的只读文件句柄
        /// （ShMan / ShEffect 以 FileShare.Read 打开，不释放会阻止资源替换）。
        /// </summary>
        public event Action ResourceWriteStarting;

        /// <summary>资源文件写入/提示流程结束（成功或失败都会触发一次），宿主可恢复预览。</summary>
        public event Action ResourceWriteFinished;

        public int ShapeCellTotal { get { return _shapeCells.Count; } }

        public int SelectedShapeCellCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < _shapeCells.Count; i++)
                    if (_shapeCells[i].IsChecked == true) n++;
                return n;
            }
        }

        private void OnOverlayDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            SyncShapeChecks();
        }

        private void BuildShapeGrid()
        {
            if (ShapeGrid == null) return;
            _shapeCells.Clear();
            ShapeGrid.Children.Clear();

            Style cellStyle = FindResource("ShapeCell") as Style;
            Brush markBrush = FindResource("Brush.Text") as Brush;
            for (int dy = -SkillOverlayViewModel.ShapeDisplayHalf;
                 dy <= SkillOverlayViewModel.ShapeDisplayHalf; dy++)
            {
                for (int dx = -SkillOverlayViewModel.ShapeDisplayHalf;
                     dx <= SkillOverlayViewModel.ShapeDisplayHalf; dx++)
                {
                    var cell = new ToggleButton
                    {
                        Style = cellStyle,
                        Tag = new Point(dx, dy),
                        ToolTip = (dx == 0 && dy == 0) ? "目标格 (0,0)" : "偏移 (" + dx + "," + dy + ")"
                    };
                    if (dx == 0 && dy == 0)
                    {
                        cell.Content = new TextBlock
                        {
                            Text = "◎",
                            Foreground = markBrush,
                            FontSize = 12,
                            FontWeight = FontWeights.Bold
                        };
                    }
                    cell.Click += OnShapeCellClick;
                    ShapeGrid.Children.Add(cell);
                    _shapeCells.Add(cell);
                }
            }
        }

        private void SyncShapeChecks()
        {
            var vm = DataContext as SkillOverlayViewModel;
            foreach (ToggleButton cell in _shapeCells)
            {
                if (cell.Tag is Point)
                {
                    Point p = (Point)cell.Tag;
                    cell.IsChecked = vm != null && vm.IsShapeCellSelected((int)p.X, (int)p.Y);
                }
                else
                {
                    cell.IsChecked = false;
                }
            }
        }

        private void OnShapeCellClick(object sender, RoutedEventArgs e)
        {
            var cell = sender as ToggleButton;
            var vm = DataContext as SkillOverlayViewModel;
            if (cell == null) return;
            bool want = cell.IsChecked == true;
            Point p = (Point)cell.Tag;
            if (vm == null || !vm.TrySetShapeCell((int)p.X, (int)p.Y, want))
            {
                cell.IsChecked = !want;
                if (vm != null)
                {
                    string message = !vm.CanEdit
                        ? "当前无法编辑形状（未找到逻辑层目录、文件读取错误，或已有 8 个技能定义）。"
                        : "形状最多允许 " + SkillOverlayDocument.MaxShapeCells + " 个不同格。";
                    MessageBox.Show(message, "ShuiHuEdit — 拓展修改",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
        }

        private bool ConfirmShapeReplacement(string actionName)
        {
            var vm = DataContext as SkillOverlayViewModel;
            if (vm == null || vm.OutsideGridShapeCellCount <= 0) return true;
            MessageBoxResult r = MessageBox.Show(
                "当前形状在 15×15 网格外还有 " + vm.OutsideGridShapeCellCount +
                " 个格。\r\n“" + actionName + "”会清空全部形状后写入预设，网格外的这些格也会被删除。\r\n\r\n继续吗？",
                "ShuiHuEdit — 拓展修改", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            return r == MessageBoxResult.Yes;
        }

        private void ApplyPreset(SkillOverlayShapeCell[] cells, string actionName)
        {
            var vm = DataContext as SkillOverlayViewModel;
            if (vm == null) return;
            if (!ConfirmShapeReplacement(actionName)) return;
            if (!vm.ApplyShapePreset(cells))
            {
                MessageBox.Show("当前无法写入形状（最多 64 格；请检查逻辑层目录/读取状态/8 个定义上限）。",
                    "ShuiHuEdit — 拓展修改", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            SyncShapeChecks();
        }

        private void OnShapeCrossClick(object sender, RoutedEventArgs e)
        {
            ApplyPreset(new[]
            {
                new SkillOverlayShapeCell(0, 0),
                new SkillOverlayShapeCell(1, 0),
                new SkillOverlayShapeCell(-1, 0),
                new SkillOverlayShapeCell(0, 1),
                new SkillOverlayShapeCell(0, -1)
            }, "十字");
        }

        private void OnShapeLineClick(object sender, RoutedEventArgs e)
        {
            var cells = new List<SkillOverlayShapeCell>();
            for (int x = -2; x <= 2; x++) cells.Add(new SkillOverlayShapeCell(x, 0));
            ApplyPreset(cells.ToArray(), "横向直线");
        }

        private void OnShapeSquareClick(object sender, RoutedEventArgs e)
        {
            var cells = new List<SkillOverlayShapeCell>();
            for (int y = -1; y <= 1; y++)
                for (int x = -1; x <= 1; x++) cells.Add(new SkillOverlayShapeCell(x, y));
            ApplyPreset(cells.ToArray(), "九宫格");
        }

        private void OnShapeClearClick(object sender, RoutedEventArgs e)
        {
            ApplyPreset(new SkillOverlayShapeCell[0], "清空");
        }

        private void OnFxKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            var element = sender as UIElement;
            if (element == null) return;
            element.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            e.Handled = true;
        }

        // ---------------------------------------------------------------- 新资源追加

        private void OnCreateActionClick(object sender, RoutedEventArgs e)
        {
            var vm = DataContext as SkillOverlayViewModel;
            if (vm == null || vm.Workspace == null) return;
            if (vm.SelectedSourceAction == null)
            {
                MessageBox.Show("请先选择要复制的原版动作组。", "ShuiHuEdit — 追加动作组",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            SkillOverlayWorkspace workspace = vm.Workspace;
            string manPath = workspace.ManPath;
            if (string.IsNullOrEmpty(manPath) || !File.Exists(manPath))
            {
                MessageBox.Show("找不到 Data\\MAN.LIB，无法追加动作组。", "ShuiHuEdit — 追加动作组",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            int source = vm.SelectedSourceAction.Value;
            var lines = new List<string>
            {
                "目标文件：MAN.LIB",
                "形象类（class）：" + vm.ClassIndex.ToString(CultureInfo.InvariantCulture),
                "新动作码：0（技能动作）",
                "复制源动作组：" + source.ToString(CultureInfo.InvariantCulture) + "（四个朝向的帧原样复制）",
                "插入位置：表B 追加 4 段；新条目/载荷追加到文件末尾",
                "预计新动作组序号：" + CountActionGroups(workspace, vm.ClassIndex).ToString(CultureInfo.InvariantCulture),
                "写前自动备份 MAN.LIB_时间戳.bak；写后重读校验"
            };
            string extra = workspace.IsGameRunning
                ? "⚠ 检测到游戏正在运行：请先关闭游戏；新动作组必须重启游戏才会加载。"
                : "会修改 Data\\MAN.LIB 原文件（自动备份）；新动作组需重启游戏才会加载。";
            Window owner = Window.GetWindow(this);
            if (!DialogFx.ConfirmWrite(owner, "追加 MAN 动作组", manPath, lines, extra)) return;

            RaiseResourceWriteStarting();
            try
            {
                ManActionAppendResult result;
                try
                {
                    result = workspace.CreateActionGroup(vm.ClassIndex, source);
                }
                catch (Exception ex)
                {
                    DialogFx.Error(owner, "ShuiHuEdit — 追加动作组", "追加失败：" + ex.Message);
                    return;
                }

                vm.RefreshResources();
                string selectNote;
                string selectError;
                if (vm.SelectNewActionGroup(result.NewActionGroupIndex, out selectError))
                    selectNote = "已为当前技能选择新动作组 " + result.NewActionGroupIndex + "。";
                else
                    selectNote = "新动作组已写入，但未自动选中：" + selectError;
                RaiseResourcesChanged();

                string msg = "已追加动作组 " + result.NewActionGroupIndex +
                             "（职业 " + result.ClassIndex + "，复制源组 " + result.SourceGroupIndex + "）。\r\n" +
                             "MAN.LIB 备份：" + Path.GetFileName(result.BackupPath) + "\r\n" +
                             "写后校验通过；条目 " + result.EntryCountBefore + " → " + result.EntryCountAfter + "。\r\n" +
                             selectNote + "\r\n" +
                             "请保存拓展修改并重启游戏（hook 启动时一次性加载资源与 logic-skills）。" +
                             (workspace.InventoryError != null ? "\r\n资源清单重新读取提示：" + workspace.InventoryError : string.Empty);
                DialogFx.Info(owner, "ShuiHuEdit — 追加动作组", msg);
            }
            finally
            {
                RaiseResourceWriteFinished();
            }
        }

        private void OnImportEffectClick(object sender, RoutedEventArgs e)
        {
            var vm = DataContext as SkillOverlayViewModel;
            if (vm == null || vm.Workspace == null) return;
            SkillOverlayWorkspace workspace = vm.Workspace;
            Window owner = Window.GetWindow(this);
            if (string.IsNullOrEmpty(workspace.ExtensionPackDirectory))
            {
                MessageBox.Show("未找到逻辑层 bin 目录，无法写拓展特效包。", "ShuiHuEdit — 导入拓展特效",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string sourceDir;
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog())
            {
                dlg.Description = "选择特效修改素材目录（含 manifest.json、frames_rgba 与可选 sound）";
                dlg.ShowNewFolderButton = false;
                if (!string.IsNullOrEmpty(workspace.DataDirectory))
                {
                    string parent = Path.GetDirectoryName(workspace.DataDirectory);
                    if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
                        dlg.SelectedPath = parent;
                }
                if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                sourceDir = dlg.SelectedPath;
            }
            if (!File.Exists(Path.Combine(sourceDir, "manifest.json")))
            {
                MessageBox.Show("所选目录没有 manifest.json，无法作为特效素材包导入。", "ShuiHuEdit — 导入拓展特效",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            ExtensionEffectSourcePreview preview;
            try
            {
                preview = workspace.PreviewImportEffect(sourceDir, 0);
            }
            catch (Exception ex)
            {
                DialogFx.Error(owner, "ShuiHuEdit — 导入拓展特效", "素材预检失败：" + ex.Message);
                return;
            }

            string packPath = Path.Combine(workspace.ExtensionPackDirectory, EffectExtensionPack.ManifestFileName);
            string question = BuildImportQuestion(workspace, preview, packPath, "新特效 " +
                preview.EffectId.ToString(CultureInfo.InvariantCulture));
            if (workspace.IsGameRunning)
                question += "\r\n\r\n⚠ 检测到游戏正在运行：新拓展特效需重启游戏才会加载。";
            if (MessageBox.Show(owner, question, "ShuiHuEdit — 导入拓展特效",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;

            ExtensionEffectImportResult result;
            try
            {
                result = workspace.ImportEffectFromPackage(sourceDir);
            }
            catch (Exception ex)
            {
                DialogFx.Error(owner, "ShuiHuEdit — 导入拓展特效", "导入失败：" + ex.Message);
                return;
            }

            vm.RefreshResources();
            string selectNote;
            string selectError;
            if (vm.SelectNewEffect(result.NewEffectId, out selectError))
                selectNote = "已为当前技能选择整招拓展特效 " + result.NewEffectId + "。";
            else
                selectNote = "拓展特效已写入，但未自动选中：" + selectError;
            RaiseResourcesChanged();

            string msg = "已导入拓展特效 " + result.NewEffectId +
                         "（" + result.Name + "，" + result.FrameCount + " 帧，hit=" + result.Hit +
                         (result.SoundCopied ? "，音效已复制" : "，无音效") + "）。\r\n" +
                         "拓展包：" + result.PackFilePath + "\r\n" +
                         (result.BackupPath != null
                             ? "pack.txt 备份：" + Path.GetFileName(result.BackupPath) + "\r\n"
                             : string.Empty) +
                         "原版 EFFECT.LIB / MAN.LIB 未改写。\r\n" +
                         selectNote + "\r\n" +
                         "请保存拓展修改并重启游戏（hook 启动时合并 bin\\effects-ext）。" +
                         (workspace.InventoryError != null ? "\r\n资源清单重新读取提示：" + workspace.InventoryError : string.Empty);
            DialogFx.Info(owner, "ShuiHuEdit — 导入拓展特效", msg);
        }

        private void OnImportPngSequenceClick(object sender, RoutedEventArgs e)
        {
            var vm = DataContext as SkillOverlayViewModel;
            if (vm == null || vm.Workspace == null) return;
            SkillOverlayWorkspace workspace = vm.Workspace;
            Window owner = Window.GetWindow(this);
            if (string.IsNullOrEmpty(workspace.ExtensionPackDirectory))
            {
                MessageBox.Show("未找到逻辑层 bin 目录，无法写拓展特效包。", "ShuiHuEdit — 导入 PNG 序列",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string pngDir;
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog())
            {
                dlg.Description = "选择 PNG 序列目录（只导入该目录顶层的 PNG 文件）";
                dlg.ShowNewFolderButton = false;
                if (!string.IsNullOrEmpty(workspace.DataDirectory))
                {
                    string parent = Path.GetDirectoryName(workspace.DataDirectory);
                    if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
                        dlg.SelectedPath = parent;
                }
                if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                pngDir = dlg.SelectedPath;
            }

            string leaf = Path.GetFileName(pngDir.TrimEnd(Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar));
            var options = new PngSequenceImportWindow(pngDir, leaf) { Owner = owner };
            if (options.ShowDialog() != true) return;

            ExtensionEffectSourcePreview preview;
            try
            {
                preview = workspace.PreviewPngSequenceImport(pngDir, options.HitValue,
                    options.EffectName, options.AnchorMode);
            }
            catch (Exception ex)
            {
                DialogFx.Error(owner, "ShuiHuEdit — 导入 PNG 序列", "素材预检失败：" + ex.Message);
                return;
            }

            string packPath = Path.Combine(workspace.ExtensionPackDirectory,
                EffectExtensionPack.ManifestFileName);
            string question = BuildImportQuestion(workspace, preview, packPath, "PNG 序列");
            if (MessageBox.Show(owner, question, "ShuiHuEdit — 导入 PNG 序列",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;

            ExtensionEffectImportResult result;
            try
            {
                result = workspace.ImportPngSequence(pngDir, options.HitValue,
                    options.EffectName, options.AnchorMode);
            }
            catch (Exception ex)
            {
                DialogFx.Error(owner, "ShuiHuEdit — 导入 PNG 序列", "导入失败：" + ex.Message);
                return;
            }

            vm.RefreshResources();
            string selectNote;
            string selectError;
            if (vm.SelectNewEffect(result.NewEffectId, out selectError))
                selectNote = "已为当前技能选择整招拓展特效 " + result.NewEffectId + "。";
            else
                selectNote = "拓展特效已写入，但未自动选中：" + selectError;
            RaiseResourcesChanged();

            string msg = "已从 PNG 序列导入拓展特效 " + result.NewEffectId +
                         "（" + result.Name + "，" + result.FrameCount + " 帧，hit=" + result.Hit + "）。\r\n" +
                         "拓展包：" + result.PackFilePath + "\r\n" +
                         (result.BackupDirectory != null
                             ? "旧包备份目录：" + result.BackupDirectory + "\r\n"
                             : string.Empty) +
                         "原版 EFFECT.LIB / MAN.LIB 未改写。\r\n" +
                         selectNote + "\r\n" +
                         "请保存拓展修改并重启游戏（hook 启动时合并 bin\\effects-ext）。" +
                         (workspace.InventoryError != null
                             ? "\r\n资源清单重新读取提示：" + workspace.InventoryError
                             : string.Empty);
            DialogFx.Info(owner, "ShuiHuEdit — 导入 PNG 序列", msg);
        }

        private void OnManageEffectsClick(object sender, RoutedEventArgs e)
        {
            var vm = DataContext as SkillOverlayViewModel;
            if (vm == null || vm.Workspace == null) return;
            Window owner = Window.GetWindow(this);
            var dlg = new EffectPackManagerWindow(vm.Workspace) { Owner = owner };
            dlg.ShowDialog();
            if (!dlg.Changed) return;
            vm.RefreshResources();
            RaiseResourcesChanged();
        }

        private static string BuildImportQuestion(SkillOverlayWorkspace workspace,
            ExtensionEffectSourcePreview preview, string packPath, string label)
        {
            var sb = new StringBuilder();
            sb.AppendLine("将追加到拓展特效包（" + label + "）：");
            sb.AppendLine();
            sb.AppendLine("编号：" + preview.EffectId.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("名称：" + preview.SuggestedName);
            sb.AppendLine("格式：" + preview.Format);
            if (!string.IsNullOrEmpty(preview.SourceName))
                sb.AppendLine("来源：" + preview.SourceName +
                              (preview.SourceEffectId > 0
                                  ? "（原特效 " + preview.SourceEffectId.ToString(CultureInfo.InvariantCulture) + "）"
                                  : string.Empty));
            sb.AppendLine("帧数：" + preview.FrameCount.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("命中帧：" + preview.Hit.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("音效：" + (preview.HasSound ? "有" : "无"));
            sb.AppendLine("素材目录：" + preview.SourceDirectory);
            sb.AppendLine("目标包：" + packPath);
            sb.AppendLine();
            if (preview.Warnings != null && preview.Warnings.Count > 0)
            {
                sb.AppendLine("提示：");
                for (int i = 0; i < preview.Warnings.Count; i++)
                    sb.AppendLine("· " + preview.Warnings[i]);
                sb.AppendLine();
            }
            sb.Append("不会改写 Data\\EFFECT.LIB / MAN.LIB；导入后还需保存 logic-skills 并重启游戏才会生效。");
            return sb.ToString();
        }

        private static int CountActionGroups(SkillOverlayWorkspace workspace, int classIndex)
        {
            int n = 0;
            SkillResourceInventory inv = workspace.Inventory;
            if (inv == null) return 0;
            for (int i = 0; i < inv.ActionGroups.Count; i++)
            {
                ManActionGroupInfo g = inv.ActionGroups[i];
                if (g.ClassIndex == classIndex && g.ActionCode == 0) n++;
            }
            return n;
        }

        private void RaiseResourcesChanged()
        {
            Action h = ResourcesChanged;
            if (h != null) h();
        }

        private void RaiseResourceWriteStarting()
        {
            Action h = ResourceWriteStarting;
            if (h != null) h();
        }

        private void RaiseResourceWriteFinished()
        {
            Action h = ResourceWriteFinished;
            if (h != null) h();
        }
    }
}
