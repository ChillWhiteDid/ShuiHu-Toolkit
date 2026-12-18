using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using ShuiHuEdit.App.ViewModels.Human;
using ShuiHuEdit.App.Views.Dialogs;
using ShuiHuEdit.Core;
using DialogFx = ShuiHuEdit.App.Views.Dialogs.Dialogs;

namespace ShuiHuEdit.App.Views.Human
{
    /// <summary>
    /// 技能树面板（内嵌在人物编辑页右列）。DataContext 由宿主页面设为 <see cref="SkillTreeViewModel"/>。
    ///
    /// <para>基础页只改内存（与人物页共用同一个 ShHuman 实例）；落盘在人物页顶部工具条「写入人物表」。
    /// 拓展页直接读写工作区里的 logic-skills.txt 文档（保存由本面板底栏按钮触发），
    /// MAN/EFFECT 新资源也在拓展页内追加。效果预览在当前标签页内展开，默认保留左侧技能列表，
    /// 预览标题栏可手动隐藏列表让出宽度；「放大窗口」复用同一个预览控件。</para>
    /// </summary>
    public partial class SkillTreePanel : UserControl
    {
        private SkillTreeViewModel _baseVm;
        private SkillOverlayViewModel _overlayVm;
        private SkillPreviewSession _previewSession;
        private SkillPlayPreviewControl _previewControl;
        private bool _inlinePreviewOpen;
        private bool _previewListCollapsed;
        private bool _previewRefreshing;
        private bool _previewSuspendedForWrite;
        private const double PreviewMinHeight = 200;
        private const double PreviewDefaultHeight = 380;
        private double _previewHeight = PreviewDefaultHeight;

        public SkillTreePanel()
        {
            InitializeComponent();
            DataContextChanged += OnBaseDataContextChanged;
            OverlayPanel.ResourcesChanged += OnOverlayResourcesChanged;
            OverlayPanel.ResourceWriteStarting += OnPreviewResourceWriteStarting;
            OverlayPanel.ResourceWriteFinished += OnPreviewResourceWriteFinished;
            Unloaded += OnPanelUnloaded;
            ShowTab(false);
            OverlayFooter.IsEnabled = false;
            SyncOverlay();
        }

        private SkillTreeViewModel Vm { get { return DataContext as SkillTreeViewModel; } }

        private void OnBaseDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            CloseInlinePreview();
            if (_baseVm != null) _baseVm.PropertyChanged -= OnBaseVmPropertyChanged;
            _baseVm = e.NewValue as SkillTreeViewModel;
            if (_baseVm != null) _baseVm.PropertyChanged += OnBaseVmPropertyChanged;

            ShowTab(false);
            SyncOverlay();
        }

        private void OnBaseVmPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "SelectedSkill" || e.PropertyName == "SelectedIndex")
            {
                SyncOverlay();
                if (_inlinePreviewOpen) RefreshInlinePreview();
            }
            else if (e.PropertyName == "ChangedCount" && _inlinePreviewOpen)
            {
                RefreshInlinePreview();
            }
        }

        private void UnsubscribeOverlay()
        {
            if (_overlayVm != null) _overlayVm.StateChanged -= OnOverlayStateChanged;
            _overlayVm = null;
        }

        /// <summary>为当前选中的技能重建拓展页数据上下文（文档仍由工作区持有，跨技能切换不丢）。</summary>
        private void SyncOverlay()
        {
            UnsubscribeOverlay();
            SkillTreeViewModel vm = Vm;
            if (vm == null)
            {
                OverlayPanel.DataContext = null;
                OverlayFooter.DataContext = null;
                OverlayFooter.IsEnabled = false;
                return;
            }

            int index = vm.HasSelection ? vm.SelectedIndex : -1;
            var overlay = new SkillOverlayViewModel(vm.Human, vm.ClassIndex, index, vm.OverlayWorkspace);
            overlay.StateChanged += OnOverlayStateChanged;
            _overlayVm = overlay;
            OverlayPanel.DataContext = overlay;
            OverlayFooter.DataContext = overlay;
            OverlayFooter.IsEnabled = true;
        }

        private void OnOverlayStateChanged()
        {
            if (_baseVm != null) _baseVm.RefreshOverlayWarning();
            if (_inlinePreviewOpen) RefreshInlinePreview();
        }

        /// <summary>拓展页刚追加了 MAN/EFFECT 资源：刷新基础页的原版资源候选。</summary>
        private void OnOverlayResourcesChanged()
        {
            if (_baseVm == null) return;
            _baseVm.RefreshResourceChoices();
            _baseVm.RefreshOverlayWarning();
        }

        private void OnLayerTabClick(object sender, RoutedEventArgs e)
        {
            ShowTab(ReferenceEquals(sender, OverlayTabButton));
        }

        private void ShowTab(bool overlay)
        {
            BaseTabButton.IsChecked = !overlay;
            OverlayTabButton.IsChecked = overlay;
            BaseTabContent.Visibility = overlay ? Visibility.Collapsed : Visibility.Visible;
            OverlayTabContent.Visibility = overlay ? Visibility.Visible : Visibility.Collapsed;
            BaseFooter.Visibility = overlay ? Visibility.Collapsed : Visibility.Visible;
            OverlayFooter.Visibility = overlay ? Visibility.Visible : Visibility.Collapsed;

            if (overlay && _overlayVm != null) _overlayVm.RefreshFromBase();
            MoveInlinePreviewToActiveTab();
        }

        // ---------------------------------------------------------------- 自检入口

        internal void SelectOverlayTab()
        {
            ShowTab(true);
        }

        internal void SelectBaseTab()
        {
            ShowTab(false);
        }

        internal bool IsOverlayTabActive
        {
            get { return OverlayTabContent.Visibility == Visibility.Visible; }
        }

        internal SkillOverlayPanel OverlayControl
        {
            get { return OverlayPanel; }
        }

        internal SkillOverlayViewModel OverlayVm
        {
            get { return _overlayVm; }
        }

        internal string BaseTabLabel
        {
            get { return BaseTabButton.Content as string; }
        }

        internal string OverlayTabLabel
        {
            get { return OverlayTabButton.Content as string; }
        }

        // ---------------------------------------------------------------- 底部按钮

        private void OnPreviewEffectClick(object sender, RoutedEventArgs e)
        {
            ToggleInlinePreview();
        }

        private void OnOverlayPreviewClick(object sender, RoutedEventArgs e)
        {
            OnPreviewEffectClick(sender, e);
        }

        /// <summary>字段输入框里按回车 = 失焦提交（与人物页字段一致的交互）。</summary>
        private void OnFieldKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            var element = sender as UIElement;
            if (element == null) return;
            element.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            e.Handled = true;
        }

        /// <summary>
        /// 类别下拉框的滚轮切换：仅当键盘焦点在下拉框内且列表未展开时，
        /// 滚轮逐项切换，到首尾不循环。动作块/特效号等其它下拉不受影响。
        /// </summary>
        private void OnFieldComboPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            ComboBox combo = sender as ComboBox;
            FieldEditor editor = combo != null ? combo.DataContext as FieldEditor : null;
            if (combo == null || editor == null || !editor.WheelSelectionEnabled) return;
            if (!combo.IsKeyboardFocusWithin || combo.IsDropDownOpen) return;
            if (e.Delta == 0) return;

            int index = combo.SelectedIndex;
            if (index < 0) return;
            int next = index + (e.Delta < 0 ? 1 : -1);
            if (next < 0 || next >= combo.Items.Count)
            {
                e.Handled = true;
                return;
            }
            combo.SelectedIndex = next;
            e.Handled = true;
        }

        /// <summary>基础页字段获得键盘焦点：把该字段交给 ViewModel，显示对应说明。</summary>
        private void OnFieldGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            SkillTreeViewModel vm = Vm;
            if (vm == null) return;
            FieldEditor editor = BaseFieldAt(sender);
            if (editor != null) vm.SetFocusedField(editor);
        }

        /// <summary>
        /// 基础页字段失去键盘焦点：只有新焦点不在基础页字段内时才清空焦点字段；
        /// 若鼠标正悬停在字段上仍显示悬停说明，否则恢复类别说明。
        /// 从数值框切到下拉框/另一个字段时不闪回。
        /// </summary>
        private void OnFieldLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            SkillTreeViewModel vm = Vm;
            if (vm == null) return;
            if (BaseFieldAt(e.NewFocus) == null) vm.SetFocusedField(null);
        }

        /// <summary>鼠标进入基础页字段行：说明条临时显示该字段说明，但不抢焦点。</summary>
        private void OnFieldMouseEnter(object sender, MouseEventArgs e)
        {
            SkillTreeViewModel vm = Vm;
            if (vm == null) return;
            FieldEditor editor = BaseFieldAt(sender);
            if (editor != null) vm.SetHoveredField(editor);
        }

        /// <summary>鼠标离开基础页字段行：撤销悬停说明，回到焦点字段或类别说明。</summary>
        private void OnFieldMouseLeave(object sender, MouseEventArgs e)
        {
            SkillTreeViewModel vm = Vm;
            if (vm == null) return;
            vm.SetHoveredField(null);
        }

        private FieldEditor BaseFieldAt(object source)
        {
            SkillTreeViewModel vm = Vm;
            if (vm == null || source == null) return null;
            FrameworkElement element = source as FrameworkElement;
            FieldEditor editor = element != null ? element.DataContext as FieldEditor : null;
            if (editor == null || !vm.Fields.Contains(editor)) return null;
            return editor;
        }

        /// <summary>加载整条技能：从全部具体记录中选择来源，把其整条覆盖到当前选中技能。</summary>
        private void OnImportClick(object sender, RoutedEventArgs e)
        {
            SkillTreeViewModel vm = Vm;
            if (vm == null || !vm.HasSelection)
            {
                MessageBox.Show("请先选择要被覆盖的目标技能。", "ShuiHuEdit — 加载整条技能",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dlg = new Views.Dialogs.SkillImportWindow(vm.Human, vm.ClassIndex, vm.SelectedIndex, vm.SelectedInfo)
            {
                Owner = Window.GetWindow(this)
            };
            if (dlg.ShowDialog() != true) return;

            if (!vm.ImportFrom(dlg.SourceClass, dlg.SourceSkillIndex))
            {
                MessageBox.Show("加载整条技能失败（源技能参数非法）。", "ShuiHuEdit — 加载整条技能",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        /// <summary>把本面板改过的技能字段还原成本页载入时的样子（只影响本职业内存）。</summary>
        private void OnResetClick(object sender, RoutedEventArgs e)
        {
            SkillTreeViewModel vm = Vm;
            if (vm == null) return;
            if (vm.ChangedCount == 0)
            {
                MessageBox.Show("目前没有技能修改。", "ShuiHuEdit — 技能",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            vm.ResetWindowEdits();
        }

        /// <summary>保存整个 logic-skills.txt（所有技能定义，不只是当前技能）。</summary>
        private void OnOverlaySaveClick(object sender, RoutedEventArgs e)
        {
            SkillOverlayViewModel vm = _overlayVm;
            if (vm == null || vm.Workspace == null) return;
            if (string.IsNullOrEmpty(vm.Workspace.LogicSkillsPath))
            {
                MessageBox.Show("未找到逻辑层目录，无法确定 logic-skills.txt 的保存位置。",
                    "ShuiHuEdit — 保存拓展修改", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            Window owner = Window.GetWindow(this);
            var lines = new List<string>
            {
                "目标文件：" + vm.Workspace.LogicSkillsPath,
                "技能定义数：" + vm.Workspace.Document.NonEmptyDefinitionCount + " / " +
                    SkillOverlayDocument.MaxDefinitions,
                "写入范围：全部技能定义（未选中的技能也保留）；未知行/注释保留（行尾注释转为独立行）",
                "文件状态：" + (File.Exists(vm.Workspace.LogicSkillsPath) ? "已存在" : "尚不存在，保存时创建"),
                "保存方式：自动备份 logic-skills.txt_时间戳.bak → 原子替换"
            };
            if (vm.HasSelection)
            {
                lines.Add("当前技能：职业 " + vm.ClassIndex + " · 技能下标 " + vm.SkillIndex);
            }
            string extra = "只写 logic-skills.txt，不改 HUMAN.HUM；hook 启动时读取一次，修改后需重启游戏。";
            if (vm.Workspace.Shim == null || !vm.Workspace.Shim.LogicEnabled ||
                !vm.Workspace.Shim.LogicSkillsEnabled)
            {
                extra += "\r\n注意：当前 shim.ini 未同时启用 logic=1 与 logic_skills=1，游戏启动时不会加载本文件。";
            }
            if (!vm.Workspace.HasHookDll)
                extra += "\r\n注意：逻辑层目录未找到 shuihu-hook.dll，游戏不会加载 logic-skills.txt。";
            if (vm.Workspace.IsGameRunning)
                extra += "\r\n⚠ 检测到游戏正在运行：请先关闭游戏，重启后才会应用修改。";
            if (!DialogFx.ConfirmWrite(owner, "保存拓展修改", vm.Workspace.LogicSkillsPath, lines, extra)) return;

            string backup;
            string error;
            if (!vm.Workspace.SaveOverlay(out backup, out error))
            {
                DialogFx.Error(owner, "ShuiHuEdit — 保存拓展修改", error ?? "保存失败");
                return;
            }

            int count = vm.Workspace.Document.NonEmptyDefinitionCount;
            SyncOverlay();
            if (_baseVm != null) _baseVm.RefreshOverlayWarning();

            string msg = "已写入 logic-skills.txt：" + count + " 个技能定义。\r\n" +
                         (string.IsNullOrEmpty(backup)
                             ? "原文件不存在，本次新建。"
                             : "备份：" + Path.GetFileName(backup)) + "\r\n" +
                         "只影响拓展层；没有改 HUMAN.HUM。请重启游戏（hook 启动时读取一次）。";
            if (vm.Workspace.Shim == null || !vm.Workspace.Shim.LogicEnabled ||
                !vm.Workspace.Shim.LogicSkillsEnabled)
                msg += "\r\n注意：shim.ini 的 logic / logic_skills 尚未同时设为 1，游戏不会加载本文件。";
            if (!vm.Workspace.HasHookDll)
                msg += "\r\n注意：逻辑层目录未找到 shuihu-hook.dll，游戏不会加载本文件。";
            DialogFx.Info(owner, "ShuiHuEdit — 保存拓展修改", msg);
        }

        /// <summary>把当前技能的拓展覆盖恢复成已保存基线（不写盘）。</summary>
        private void OnOverlayRevertClick(object sender, RoutedEventArgs e)
        {
            SkillOverlayViewModel vm = _overlayVm;
            if (vm == null || vm.Workspace == null) return;
            if (!vm.CanRevert)
            {
                MessageBox.Show("当前技能的拓展修改与已保存内容一致，无需还原。",
                    "ShuiHuEdit — 还原拓展修改", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            Window owner = Window.GetWindow(this);
            MessageBoxResult r = MessageBox.Show(
                "把当前技能（职业 " + vm.ClassIndex + "，技能下标 " + vm.SkillIndex +
                "）的拓展覆盖恢复成 logic-skills.txt 已保存的内容？\r\n" +
                "其它技能不动；这一步只改内存，不写盘。",
                "ShuiHuEdit — 还原拓展修改", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;

            vm.Workspace.RestoreCurrentFromBaseline(vm.ClassIndex, vm.SkillIndex);
            SyncOverlay();
            if (_baseVm != null) _baseVm.RefreshOverlayWarning();
            RefreshInlinePreview();
        }

        // ---------------------------------------------------------------- 页内预览

        internal bool IsInlinePreviewOpen
        {
            get { return _inlinePreviewOpen; }
        }

        internal SkillPlayPreviewControl InlinePreviewControl
        {
            get { return _previewControl; }
        }

        internal bool IsSkillListCollapsedForPreview
        {
            get { return SkillListRoot.Visibility == Visibility.Collapsed; }
        }

        private bool TryCreatePreviewSession(out SkillPreviewSession session, out string error)
        {
            session = null;
            error = null;
            SkillTreeViewModel vm = _baseVm;
            if (vm == null || !vm.HasSelection)
            {
                error = "请先选择要预览的技能。";
                return false;
            }
            return SkillPreviewSession.TryCreate(vm.Human, vm.ClassIndex, vm.SelectedIndex,
                vm.OverlayWorkspace, out session, out error);
        }

        private void ToggleInlinePreview()
        {
            if (_inlinePreviewOpen)
            {
                CloseInlinePreview();
                return;
            }
            OpenInlinePreview();
        }

        private void OpenInlinePreview()
        {
            SkillPreviewSession session;
            string error;
            if (!TryCreatePreviewSession(out session, out error))
            {
                MessageBox.Show(error ?? "无法打开预览。", "ShuiHuEdit — 效果预览",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            SkillPlayPreviewControl control;
            try
            {
                control = session.CreateControl(false);
            }
            catch (Exception ex)
            {
                session.Dispose();
                MessageBox.Show("创建预览失败：" + ex.Message, "ShuiHuEdit — 效果预览",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _previewSession = session;
            _previewControl = control;
            _previewListCollapsed = false;
            _inlinePreviewOpen = true;
            ApplyPreviewListVisibility();
            MoveInlinePreviewToActiveTab();
            UpdatePreviewButtonLabels();
        }

        private void CloseInlinePreview()
        {
            if (BasePreviewHost == null) return;
            bool wasOpen = _inlinePreviewOpen || _previewControl != null || _previewSession != null;
            if (_previewControl != null) _previewControl.StopTimer();
            BasePreviewHost.Content = null;
            OverlayPreviewHost.Content = null;
            if (_previewSession != null)
            {
                _previewSession.Dispose();
                _previewSession = null;
            }
            _previewControl = null;
            _inlinePreviewOpen = false;
            _previewListCollapsed = false;
            ApplyPreviewPaneLayout();
            ResetPreviewTitles();
            ApplyPreviewListVisibility();
            if (wasOpen) UpdatePreviewButtonLabels();
        }

        /// <summary>字段/资源/技能变化时重建当前页内预览；只替换控件，不动左侧编辑区。</summary>
        private void RefreshInlinePreview()
        {
            if (!_inlinePreviewOpen || _previewRefreshing || _previewControl == null) return;
            _previewRefreshing = true;
            SkillPreviewSession next = null;
            try
            {
                string error;
                if (!TryCreatePreviewSession(out next, out error) || next == null) return;
                SkillPlayPreviewControl nextControl = next.CreateControl(false);
                SkillPreviewSession oldSession = _previewSession;
                SkillPlayPreviewControl oldControl = _previewControl;
                if (oldControl != null) oldControl.StopTimer();
                _previewSession = next;
                _previewControl = nextControl;
                MoveInlinePreviewToActiveTab();
                if (oldSession != null) oldSession.Dispose();
                next = null;
            }
            catch (Exception)
            {
                // 自动刷新失败时保留旧预览；资源问题在用户下一次点击预览时清楚提示。
            }
            finally
            {
                if (next != null) next.Dispose();
                _previewRefreshing = false;
            }
        }

        private void ApplyPreviewListVisibility()
        {
            if (SkillListColumn == null) return;
            bool collapse = _inlinePreviewOpen && _previewListCollapsed;
            SkillListColumn.Width = collapse ? new GridLength(0) : new GridLength(240);
            ListGapColumn.Width = collapse ? new GridLength(0) : new GridLength(8);
            SkillListRoot.Visibility = collapse ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>显示当前标签页的预览区、分隔条和对应高度；另一个标签页与预览区一起收起。</summary>
        private void ApplyPreviewPaneLayout()
        {
            if (BasePreviewRow == null || OverlayPreviewRow == null) return;
            bool overlay = IsOverlayTabActive;
            ConfigurePreviewPane(BaseFieldsRow, BasePreviewRow, BasePreviewSplitter, BasePreviewPanel,
                _inlinePreviewOpen && !overlay);
            ConfigurePreviewPane(OverlayFieldsRow, OverlayPreviewRow, OverlayPreviewSplitter, OverlayPreviewPanel,
                _inlinePreviewOpen && overlay);
        }

        private void ConfigurePreviewPane(RowDefinition fieldsRow, RowDefinition previewRow,
                                          Thumb splitter, Border panel, bool show)
        {
            // 字段行保持 *：窗口缩放时字段区自动填满，预览区保持用户拖动后的像素高度。
            if (fieldsRow != null && !fieldsRow.Height.IsStar)
                fieldsRow.Height = new GridLength(1, GridUnitType.Star);
            if (previewRow == null) return;
            if (!show)
            {
                if (panel != null) panel.Visibility = Visibility.Collapsed;
                if (splitter != null) splitter.Visibility = Visibility.Collapsed;
                previewRow.MinHeight = 0;
                previewRow.Height = new GridLength(0);
                return;
            }
            previewRow.MinHeight = PreviewMinHeight;
            previewRow.Height = new GridLength(ClampPreviewHeight(_previewHeight));
            if (splitter != null) splitter.Visibility = Visibility.Visible;
            if (panel != null) panel.Visibility = Visibility.Visible;
        }

        private static double ClampPreviewHeight(double height)
        {
            return height < PreviewMinHeight ? PreviewMinHeight : height;
        }

        private void OnPreviewPanelSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!_inlinePreviewOpen) return;
            Border panel = sender as Border;
            if (panel == null || panel.Visibility != Visibility.Visible) return;
            bool activePanel = IsOverlayTabActive ? panel == OverlayPreviewPanel : panel == BasePreviewPanel;
            if (!activePanel) return;
            double height = e.NewSize.Height;
            if (height >= PreviewMinHeight) _previewHeight = height;
        }

        private void OnPreviewSplitterDragDelta(object sender, DragDeltaEventArgs e)
        {
            if (!_inlinePreviewOpen) return;
            bool overlay = IsOverlayTabActive;
            Thumb activeSplitter = overlay ? OverlayPreviewSplitter : BasePreviewSplitter;
            if (!ReferenceEquals(sender, activeSplitter)) return;
            RowDefinition previewRow = overlay ? OverlayPreviewRow : BasePreviewRow;
            RowDefinition fieldsRow = overlay ? OverlayFieldsRow : BaseFieldsRow;
            if (previewRow == null || fieldsRow == null) return;

            double tabHeight = overlay ? OverlayTabContent.ActualHeight : BaseTabContent.ActualHeight;
            double maxHeight = Math.Max(PreviewMinHeight,
                tabHeight - activeSplitter.ActualHeight - fieldsRow.MinHeight);
            double height = _previewHeight - e.VerticalChange;
            if (height < PreviewMinHeight) height = PreviewMinHeight;
            if (height > maxHeight) height = maxHeight;
            _previewHeight = height;
            ApplyPreviewPaneLayout();
            e.Handled = true;
        }

        /// <summary>
        /// 让当前标签页持有唯一的预览控件：两个标签页各有自己的预览容器，
        /// 切换标签时把同一个控件移动到当前容器，避免重复读资源/重复计时。
        /// </summary>
        private void MoveInlinePreviewToActiveTab()
        {
            if (BasePreviewHost == null) return;
            bool overlay = IsOverlayTabActive;
            ApplyPreviewPaneLayout();

            // 同一个控件不能同时属于两个逻辑树：先清空两边，再放到当前标签页。
            if (BasePreviewHost.Content != null) BasePreviewHost.Content = null;
            if (OverlayPreviewHost.Content != null) OverlayPreviewHost.Content = null;
            if (!_inlinePreviewOpen || _previewControl == null) return;

            if (overlay) OverlayPreviewHost.Content = _previewControl;
            else BasePreviewHost.Content = _previewControl;

            TextBlock title = overlay ? OverlayPreviewTitle : BasePreviewTitle;
            TextBlock otherTitle = overlay ? BasePreviewTitle : OverlayPreviewTitle;
            if (title != null)
            {
                title.Text = _previewSession != null ? _previewSession.Title : "效果预览";
                title.ToolTip = _previewSession != null ? _previewSession.Info : null;
            }
            if (otherTitle != null)
            {
                otherTitle.Text = "效果预览";
                otherTitle.ToolTip = null;
            }
        }

        private void ResetPreviewTitles()
        {
            if (BasePreviewTitle != null)
            {
                BasePreviewTitle.Text = "效果预览";
                BasePreviewTitle.ToolTip = null;
            }
            if (OverlayPreviewTitle != null)
            {
                OverlayPreviewTitle.Text = "效果预览";
                OverlayPreviewTitle.ToolTip = null;
            }
        }

        private void UpdatePreviewButtonLabels()
        {
            string content = _inlinePreviewOpen ? "收起预览" : "效果预览";
            string tip = _inlinePreviewOpen
                ? "收起页内预览；若隐藏了左侧技能列表会一并恢复"
                : "在当前标签页内展开技能效果预览；预览只读不写盘";
            if (BtnEffectPreview != null)
            {
                BtnEffectPreview.Content = content;
                BtnEffectPreview.ToolTip = tip;
            }
            if (BtnOverlayEffectPreview != null)
            {
                BtnOverlayEffectPreview.Content = content;
                BtnOverlayEffectPreview.ToolTip = _inlinePreviewOpen
                    ? tip
                    : "按当前有效值在当前标签页内展开预览；预览只读";
            }

            string listLabel = _previewListCollapsed ? "显示列表" : "隐藏列表";
            string listTip = _previewListCollapsed
                ? "恢复左侧技能列表"
                : "暂时收起左侧技能列表，把宽度让给预览；再次点击恢复";
            if (BasePreviewListButton != null)
            {
                BasePreviewListButton.Content = listLabel;
                BasePreviewListButton.ToolTip = listTip;
            }
            if (OverlayPreviewListButton != null)
            {
                OverlayPreviewListButton.Content = listLabel;
                OverlayPreviewListButton.ToolTip = listTip;
            }
        }

        private void OnPreviewListToggleClick(object sender, RoutedEventArgs e)
        {
            if (!_inlinePreviewOpen) return;
            _previewListCollapsed = !_previewListCollapsed;
            ApplyPreviewListVisibility();
            UpdatePreviewButtonLabels();
        }

        private void OnEnlargePreviewClick(object sender, RoutedEventArgs e)
        {
            if (!_inlinePreviewOpen || _previewSession == null) return;
            var win = _previewSession.CreateWindow();
            win.Owner = Window.GetWindow(this);
            win.ShowDialog();
        }

        /// <summary>
        /// MAN.LIB / EFFECT.LIB 追加会替换资源文件；预览持有的是 FileShare.Read 打开的只读句柄，
        /// 所以追加前先收起预览（释放句柄），追加/提示结束后再恢复页内预览。
        /// </summary>
        private void OnPreviewResourceWriteStarting()
        {
            if (!_inlinePreviewOpen) return;
            _previewSuspendedForWrite = true;
            CloseInlinePreview();
        }

        private void OnPreviewResourceWriteFinished()
        {
            if (!_previewSuspendedForWrite) return;
            _previewSuspendedForWrite = false;
            OpenInlinePreview();
        }

        private void OnPanelUnloaded(object sender, RoutedEventArgs e)
        {
            CloseInlinePreview();
        }
    }
}
