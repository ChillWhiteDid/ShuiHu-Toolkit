using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ShuiHuEdit.App.Infrastructure;
using ShuiHuEdit.App.ViewModels;
using ShuiHuEdit.App.Views.Save;
using ShuiHuEdit.Core;
using Dlg = ShuiHuEdit.App.Views.Dialogs.Dialogs;
using EquipWin = ShuiHuEdit.App.Views.Dialogs.EquipBonusWindow;

namespace ShuiHuEdit.App.Views
{
    /// <summary>
    /// 存档页（P4）的界面层：布局见 <c>SavePage.xaml</c>，数据/校验/写盘逻辑在
    /// <see cref="SavePageViewModel"/>。本文件只做三件事：
    /// <list type="number">
    ///   <item>把页面的载入/重载生命周期接到 <see cref="PageBase"/>（壳只调 OnActivated/OnDirectoryChanged/Reload）；</item>
    ///   <item>输入框的失焦/回车校验（红框 + 回退，错误不进入内存模型）；</item>
    ///   <item>弹窗（写入干跑预览 / 备份选择 / 道具选择器 / 装备加成子窗）。</item>
    /// </list>
    /// </summary>
    public partial class SavePage : PageBase
    {
        private readonly SavePageViewModel _vm = new SavePageViewModel();

        /// <summary>防止代码设置 DataGrid.SelectedItem 时又触发自己的 SelectionChanged 递归。</summary>
        private bool _syncingSelection;

        /// <summary>延迟刷新标志（避免在初始化/布局过程中重入）。</summary>
        private bool _refreshing;

        /// <summary>输入框出错前的 ToolTip（红框提示是临时覆盖的）。</summary>
        private readonly Dictionary<TextBox, string> _origToolTips = new Dictionary<TextBox, string>();

        public SavePage()
        {
            InitializeComponent();
            DataContext = _vm;
            _vm.DataChanged += OnViewModelDataChanged;
            Loaded += OnPageLoaded;
            InitializeNumericWheel();
            AddHandler(NumericWheel.ValueChangedEvent, new RoutedEventHandler(OnNumericWheelValueChanged));
        }

        // ---------------------------------------------------------------- IPage 生命周期

        public override string Title { get { return "存档"; } }

        public override string Subtitle { get { return "角色属性 / 装备槽 / 金钱 / 关卡"; } }

        /// <summary>没有打开存档时工具条「写入存档」禁用（草图 §8.1 未打开状态）。</summary>
        public override bool CanWrite { get { return _vm.HasSave; } }

        public override string WriteLabel { get { return "写入存档"; } }

        public override void OnActivated()
        {
            EnsureLoaded(false);
        }

        public override void OnDeactivated()
        {
            // 草图 §1.4：切页不丢草稿（本页内存模型原样保留，不提交、不写盘）。
        }

        public override void OnDirectoryChanged()
        {
            // 草图 §8.1 的取舍：目录/存档切换时直接放弃未写入的改动，并在状态栏提示。
            EnsureLoaded(true);
        }

        public override void Reload()
        {
            if (_vm.HasSave && _vm.IsDirty)
            {
                MessageBoxResult r = MessageBox.Show(
                    "重载存档会丢弃当前未保存的修改。\r\n确定要从磁盘重新读取吗？",
                    "重载存档 — 确认", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (r != MessageBoxResult.Yes) return;
            }
            bool wasDirty = _vm.IsDirty;
            LoadCurrent(false);
            string name = string.IsNullOrEmpty(_vm.SaveFileName) ? "（无存档）" : _vm.SaveFileName;
            Notify(wasDirty ? ("已重新载入存档（未保存的修改已放弃）：" + name) : ("已重新载入存档：" + name));
        }

        private void OnPageLoaded(object sender, RoutedEventArgs e)
        {
            EnsureLoaded(false);
        }

        /// <summary>
        /// 与「当前共享选择」对齐：同路径且已有存档时只刷新界面；否则重新载入。
        /// <paramref name="fromDirectoryChange"/> = true 时（目录/存档切换）若原有脏改动，提示已放弃。
        /// </summary>
        private void EnsureLoaded(bool fromDirectoryChange)
        {
            if (Ctx == null)
            {
                // 上下文还没注入（构造阶段）：等 OnDirectoryChanged/OnActivated 再来。
                return;
            }

            try
            {
                string selected = Ctx.Dir.SelectedSavePath;
                bool samePath = false;
                if (_vm.HasSave && !string.IsNullOrEmpty(selected) && !string.IsNullOrEmpty(_vm.SavePath))
                {
                    try
                    {
                        samePath = string.Equals(Path.GetFullPath(selected), Path.GetFullPath(_vm.SavePath),
                            StringComparison.OrdinalIgnoreCase);
                    }
                    catch (Exception) { samePath = false; }
                }

                if (!fromDirectoryChange && samePath)
                {
                    RefreshUi();
                    return;
                }
                LoadCurrent(fromDirectoryChange);
            }
            catch (Exception ex)
            {
                try { _vm.SetError("页面加载异常", ex.Message); } catch (Exception) { }
                RefreshUi();
            }
        }

        /// <summary>按当前工具条选择重新读存档（不做脏确认，调用方负责）。</summary>
        private void LoadCurrent(bool fromDirectoryChange)
        {
            if (Ctx == null) return;
            bool wasDirty = _vm.IsDirty;

            try
            {
                ShGoods goods = TryGetGoods();
                ShHuman human = TryGetHuman();

                if (!Ctx.Dir.IsValid)
                {
                    _vm.SetNoDirectory();
                }
                else if (string.IsNullOrEmpty(Ctx.Dir.SelectedSavePath))
                {
                    _vm.SetNoSaveFile(Ctx.Dir.SaveDirectory);
                }
                else
                {
                    string error;
                    _vm.Load(Ctx.Dir.SelectedSavePath, goods, human, out error);
                }
            }
            catch (Exception ex)
            {
                try { _vm.SetError("存档载入异常", ex.Message); } catch (Exception) { }
            }

            if (wasDirty)
            {
                Notify(fromDirectoryChange
                    ? "存档/目录已切换：未保存的修改已放弃"
                    : "已重新载入存档：未保存的修改已放弃");
            }
            RefreshUi();
        }

        private ShGoods TryGetGoods()
        {
            try { return Ctx == null ? null : Ctx.Goods; }
            catch (Exception) { return null; }
        }

        private ShHuman TryGetHuman()
        {
            try { return Ctx == null ? null : Ctx.Human; }
            catch (Exception) { return null; }
        }

        // ---------------------------------------------------------------- 写入 / 恢复 / 重载

        public override bool RequestWrite()
        {
            if (!_vm.HasSave)
            {
                Dlg.Info(OwnerWindow, "写入存档", "当前没有打开的存档。\r\n请先在工具条选择游戏目录（本页会自动加载 Save\\*.sav）。");
                return false;
            }
            if (!_vm.IsDirty)
            {
                Notify("没有需要写入的修改");
                Dlg.Info(OwnerWindow, "写入存档", "没有需要写入的修改。\r\n（改动会在状态栏显示「● 未保存」；改回原值会自动变干净。）");
                return false;
            }

            List<string> changes = _vm.BuildChangeLines();
            if (changes.Count == 0)
            {
                // 理论不会发生（脏标记与清单同源），兜底避免弹空清单。
                Notify("没有需要写入的修改");
                return false;
            }
            int changeCount = changes.Count;
            changes.Insert(0, "共 " + changeCount + " 处改动（目标：" + _vm.SaveFileName + "）");

            bool ok = Dlg.ConfirmWrite(OwnerWindow, "写入存档", _vm.SavePath, changes,
                "写入前会把当前存档备份到：\r\n" + GetBackupDirectory() +
                "\r\n（文件名形如 save0.sav_YYYYMMDD-HHMMSS.sav，不覆盖已有备份）");
            if (!ok)
            {
                Notify("已取消写入");
                return false;
            }

            string message;
            string error;
            if (!_vm.WriteToDisk(out message, out error))
            {
                Dlg.Error(OwnerWindow, "写入存档失败", error);
                Notify("写入失败：" + FirstLine(error));
                RefreshUi();
                return false;
            }

            IsDirty = false;
            SetLastOperation("写入存档 · " + changeCount + " 处改动");
            Notify(message.Replace("\r\n", "  "));
            RefreshUi();
            return true;
        }

        public override bool RequestRestore()
        {
            if (!_vm.HasSave)
            {
                Dlg.Info(OwnerWindow, "恢复存档", "当前没有打开的存档，无法恢复。\r\n请先在工具条选择游戏目录。");
                return false;
            }

            string backupDir = GetBackupDirectory();
            string chosen = Dlg.PickBackup(OwnerWindow, backupDir, "*.sav", "恢复存档",
                p => { try { return _vm.DescribeBackup(p); } catch (Exception ex) { return "预览失败：" + ex.Message; } });
            if (string.IsNullOrEmpty(chosen)) return false;

            string confirm = "将用备份：\r\n" + chosen + "\r\n\r\n覆盖当前存档：\r\n" + _vm.SavePath +
                             "\r\n\r\n（直接覆盖，不再额外备份当前存档；想回滚可再选一份更早的备份。）";
            if (_vm.IsDirty) confirm += "\r\n\r\n注意：当前有未保存的修改，恢复会丢弃它们。";
            confirm += "\r\n\r\n继续恢复？";
            if (MessageBox.Show(confirm, "恢复存档 — 确认", MessageBoxButton.YesNo,
                    MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                return false;
            }

            string message;
            string error;
            if (!_vm.RestoreFrom(chosen, out message, out error))
            {
                Dlg.Error(OwnerWindow, "恢复存档失败", error);
                Notify("恢复失败：" + FirstLine(error));
                RefreshUi();
                return false;
            }

            SetLastOperation("恢复存档 · " + Path.GetFileName(chosen));
            Notify(message.Replace("\r\n", "  "));
            RefreshUi();
            return true;
        }

        private string GetBackupDirectory()
        {
            try
            {
                if (Ctx != null && Ctx.Dir != null && Ctx.Dir.IsValid && !string.IsNullOrEmpty(Ctx.Dir.SaveDirectory))
                {
                    return Path.Combine(Ctx.Dir.SaveDirectory, FileIo.SaveBackupDirName);
                }
            }
            catch (Exception) { }
            string dir = string.IsNullOrEmpty(_vm.SavePath) ? "." : (Path.GetDirectoryName(_vm.SavePath) ?? ".");
            return Path.Combine(dir, FileIo.SaveBackupDirName);
        }

        private Window OwnerWindow
        {
            get { return Window.GetWindow(this); }
        }

        // ---------------------------------------------------------------- 界面刷新

        private void OnViewModelDataChanged(object sender, EventArgs e)
        {
            RefreshUi();
        }

        /// <summary>把 ViewModel 的当前状态同步到控件（选择/载入/编辑之后都会调）。</summary>
        private void RefreshUi()
        {
            if (_refreshing) return;
            _refreshing = true;
            try
            {
                bool has = _vm.HasSave;
                EmptyPanel.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
                MainLayout.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
                if (!has)
                {
                    SyncStateBar();
                    return;
                }

                _syncingSelection = true;
                try
                {
                    if (_vm.SelectedRow != null && !ReferenceEquals(UnitGrid.SelectedItem, _vm.SelectedRow))
                    {
                        UnitGrid.SelectedItem = _vm.SelectedRow;
                        try { UnitGrid.ScrollIntoView(_vm.SelectedRow); } catch (Exception) { }
                    }
                    else if (_vm.SelectedRow == null)
                    {
                        UnitGrid.SelectedItem = null;
                    }
                }
                catch (Exception) { }
                finally { _syncingSelection = false; }

                RefreshGlobalBar();
                RefreshAttributePanel();
                SyncStateBar();
            }
            finally
            {
                _refreshing = false;
            }
        }

        private void SyncStateBar()
        {
            IsDirty = _vm.IsDirty;
            SetContextStatus(_vm.ContextStatus);
        }

        private void RefreshGlobalBar()
        {
            SetBoxText(LevelBox, _vm.LevelText);
            SetBoxText(MoneyBox, _vm.MoneyText);
        }

        /// <summary>刷新 13 个属性输入框（选中角色变化 / 编辑之后）。</summary>
        private void RefreshAttributePanel()
        {
            SetBoxText(AttrLevel, _vm.GetFieldText(ShField.Level));
            SetBoxText(AttrHp, _vm.GetFieldText(ShField.Hp));
            SetBoxText(AttrHpMax, _vm.GetFieldText(ShField.HpMax));
            SetBoxText(AttrMp, _vm.GetFieldText(ShField.Mp));
            SetBoxText(AttrMpMax, _vm.GetFieldText(ShField.MpMax));
            SetBoxText(AttrAtk, _vm.GetFieldText(ShField.Atk));
            SetBoxText(AttrDef, _vm.GetFieldText(ShField.Def));
            SetBoxText(AttrHit, _vm.GetFieldText(ShField.Hit));
            SetBoxText(AttrAgi, _vm.GetFieldText(ShField.Agi));
            SetBoxText(AttrCrit, _vm.GetFieldText(ShField.Crit));
            SetBoxText(AttrExp, _vm.GetFieldText(ShField.Exp));
            SetBoxText(AttrExpNext, _vm.GetFieldText(ShField.ExpNext));
            SetBoxText(AttrMove, _vm.GetFieldText(ShField.Move));

            ClearInvalid(AttrLevel);
            ClearInvalid(AttrHp);
            ClearInvalid(AttrHpMax);
            ClearInvalid(AttrMp);
            ClearInvalid(AttrMpMax);
            ClearInvalid(AttrAtk);
            ClearInvalid(AttrDef);
            ClearInvalid(AttrHit);
            ClearInvalid(AttrAgi);
            ClearInvalid(AttrCrit);
            ClearInvalid(AttrExp);
            ClearInvalid(AttrExpNext);
            ClearInvalid(AttrMove);

            // 当前生命 / 气力还受各自上限约束：滚轮范围跟随当前选中角色，避免滚到上限以外。
            int hpMax = 0;
            int mpMax = 0;
            if (_vm.SelectedUnit != null)
            {
                hpMax = _vm.SelectedUnit.F[(int)ShField.HpMax];
                mpMax = _vm.SelectedUnit.F[(int)ShField.MpMax];
            }
            NumericWheel.SetRange(AttrHp, 0, Math.Min(hpMax, SaveFields.Max(ShField.Hp)));
            NumericWheel.SetRange(AttrMp, 0, Math.Min(mpMax, SaveFields.Max(ShField.Mp)));
        }

        /// <summary>
        /// 存档页数值框的滚轮范围与提交桥。AttrBox 样式已统一挂 NumericWheel；
        /// 这里补各字段上下界，并监听 ValueChanged 走原有 CommitAttribute / CommitMoneyLevel。
        /// </summary>
        private void InitializeNumericWheel()
        {
            NumericWheel.SetRange(LevelBox, 0, NamesData.LevelSlotCount - 1);
            NumericWheel.SetRange(MoneyBox, 0, uint.MaxValue);
            SetFieldWheelRange(AttrLevel, ShField.Level);
            SetFieldWheelRange(AttrHp, ShField.Hp);
            SetFieldWheelRange(AttrHpMax, ShField.HpMax);
            SetFieldWheelRange(AttrMp, ShField.Mp);
            SetFieldWheelRange(AttrMpMax, ShField.MpMax);
            SetFieldWheelRange(AttrAtk, ShField.Atk);
            SetFieldWheelRange(AttrDef, ShField.Def);
            SetFieldWheelRange(AttrHit, ShField.Hit);
            SetFieldWheelRange(AttrAgi, ShField.Agi);
            SetFieldWheelRange(AttrCrit, ShField.Crit);
            SetFieldWheelRange(AttrExp, ShField.Exp);
            SetFieldWheelRange(AttrExpNext, ShField.ExpNext);
            SetFieldWheelRange(AttrMove, ShField.Move);
        }

        private static void SetFieldWheelRange(TextBox box, ShField field)
        {
            int min = field == ShField.Level ? 1 : 0;
            NumericWheel.SetRange(box, min, SaveFields.Max(field));
        }

        private void OnNumericWheelValueChanged(object sender, RoutedEventArgs e)
        {
            TextBox tb = e.OriginalSource as TextBox;
            if (tb == null) tb = e.Source as TextBox;
            if (tb == null) return;
            if (ReferenceEquals(tb, LevelBox) || ReferenceEquals(tb, MoneyBox))
                CommitMoneyLevel(tb);
            else
                CommitAttribute(tb);
        }

        /// <summary>不要在用户正在输入时覆盖文本（失焦后正常刷新）。</summary>
        private static void SetBoxText(TextBox box, string text)
        {
            if (box == null) return;
            if (box.IsKeyboardFocusWithin) return;
            string t = text ?? string.Empty;
            if (!string.Equals(box.Text, t, StringComparison.Ordinal)) box.Text = t;
        }

        // ---------------------------------------------------------------- 快捷键

        /// <summary>Ctrl+F 聚焦搜索框（草图 §8.7）；Esc 清空由搜索框自己的 KeyDown 处理。</summary>
        private void Page_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (EmptyPanel.Visibility == Visibility.Collapsed)
                {
                    SearchBox.Focus();
                    SearchBox.SelectAll();
                }
                e.Handled = true;
            }
        }

        // ---------------------------------------------------------------- 选择 / 过滤

        private void UnitGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingSelection) return;
            SaveUnitRow row = UnitGrid.SelectedItem as SaveUnitRow;
            if (ReferenceEquals(row, _vm.SelectedRow)) return;
            _vm.SelectedRow = row;
            RefreshGlobalBar();
            RefreshAttributePanel();
            SyncStateBar();
        }

        private void SearchBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                SearchBox.Text = string.Empty;
                _vm.SearchText = string.Empty;
                e.Handled = true;
            }
        }

        // ---------------------------------------------------------------- 输入校验（属性字段）

        private void AttrBox_LostFocus(object sender, RoutedEventArgs e)
        {
            CommitAttribute(sender as TextBox);
        }

        private void AttrBox_KeyDown(object sender, KeyEventArgs e)
        {
            TextBox tb = sender as TextBox;
            if (tb == null) return;
            if (e.Key == Key.Enter)
            {
                CommitAttribute(tb);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                RevertAttribute(tb);
                e.Handled = true;
            }
        }

        private void AttrBox_GotFocus(object sender, RoutedEventArgs e)
        {
            TextBox tb = sender as TextBox;
            if (tb != null && !tb.IsKeyboardFocusWithin) tb.SelectAll();
        }

        private void CommitAttribute(TextBox tb)
        {
            if (tb == null || _refreshing) return;
            ShField field;
            if (!SaveFields.TryParseCliName(tb.Tag as string, out field)) return;

            if (!_vm.HasSelection)
            {
                RevertAttribute(tb);
                return;
            }

            string error;
            if (!_vm.SetField(field, tb.Text, out error))
            {
                MarkInvalid(tb, error);
                RevertAttribute(tb, keepInvalid: true);
                Notify("未修改：" + error);
                return;
            }

            ClearInvalid(tb);
            tb.Text = _vm.GetFieldText(field);
            if (_vm.SelectedRow != null)
            {
                SetLastOperation("改 " + _vm.SelectedRow.NameText + "." + SaveFields.Label(field) + " → " + tb.Text);
            }
            RefreshUi();
        }

        private void RevertAttribute(TextBox tb, bool keepInvalid = false)
        {
            if (tb == null) return;
            ShField field;
            if (SaveFields.TryParseCliName(tb.Tag as string, out field))
            {
                tb.Text = _vm.GetFieldText(field);
            }
            if (!keepInvalid) ClearInvalid(tb);
        }

        // ---------------------------------------------------------------- 输入校验（金钱 / 关卡）

        private void MoneyLevelBox_LostFocus(object sender, RoutedEventArgs e)
        {
            CommitMoneyLevel(sender as TextBox);
        }

        private void MoneyLevelBox_KeyDown(object sender, KeyEventArgs e)
        {
            TextBox tb = sender as TextBox;
            if (tb == null) return;
            if (e.Key == Key.Enter)
            {
                CommitMoneyLevel(tb);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                RevertMoneyLevel(tb);
                e.Handled = true;
            }
        }

        private void CommitMoneyLevel(TextBox tb)
        {
            if (tb == null || _refreshing) return;
            if (!_vm.HasSave)
            {
                RevertMoneyLevel(tb);
                return;
            }

            bool isMoney = string.Equals(tb.Tag as string, "money", StringComparison.Ordinal);
            string error;
            bool ok = isMoney ? _vm.SetMoney(tb.Text, out error) : _vm.SetLevel(tb.Text, out error);
            if (!ok)
            {
                MarkInvalid(tb, error);
                RevertMoneyLevel(tb, keepInvalid: true);
                Notify("未修改：" + error);
                return;
            }

            ClearInvalid(tb);
            RevertMoneyLevel(tb);
            SetLastOperation(isMoney ? ("改 金钱 → " + _vm.MoneyText) : ("改 关卡 → " + _vm.LevelText));
            RefreshUi();
        }

        private void RevertMoneyLevel(TextBox tb, bool keepInvalid = false)
        {
            if (tb == null) return;
            bool isMoney = string.Equals(tb.Tag as string, "money", StringComparison.Ordinal);
            tb.Text = isMoney ? _vm.MoneyText : _vm.LevelText;
            if (!keepInvalid) ClearInvalid(tb);
        }

        // ---------------------------------------------------------------- 红框标记

        private void MarkInvalid(TextBox tb, string message)
        {
            if (tb == null) return;
            if (!_origToolTips.ContainsKey(tb)) _origToolTips[tb] = tb.ToolTip as string;
            Brush danger = TryFindResource("Brush.Danger") as Brush;
            if (danger != null) tb.BorderBrush = danger;
            tb.ToolTip = string.IsNullOrEmpty(message) ? "输入无效" : message;
        }

        private void ClearInvalid(TextBox tb)
        {
            if (tb == null) return;
            Brush normal = TryFindResource("Brush.Border") as Brush;
            if (normal != null) tb.BorderBrush = normal;
            string old;
            if (_origToolTips.TryGetValue(tb, out old))
            {
                tb.ToolTip = old;
                _origToolTips.Remove(tb);
            }
        }

        // ---------------------------------------------------------------- 装备槽

        private void SlotCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            FrameworkElement fe = sender as FrameworkElement;
            if (fe == null || !_vm.HasSave) return;
            if (!_vm.HasSelection)
            {
                Notify("请先在左侧列表选择角色");
                return;
            }
            int slot;
            if (!TryGetSlot(fe, out slot)) return;
            ShowItemPicker(slot);
        }

        private static bool TryGetSlot(FrameworkElement fe, out int slot)
        {
            slot = -1;
            if (fe.Tag is int) { slot = (int)fe.Tag; return slot >= 0 && slot < SavePageViewModel.SlotCount; }
            return int.TryParse(fe.Tag as string, out slot) && slot >= 0 && slot < SavePageViewModel.SlotCount;
        }

        private void ShowItemPicker(int slot)
        {
            try
            {
                ItemPickerWindow dlg = new ItemPickerWindow(_vm.Goods, slot, _vm.GetSlotItem(slot));
                Window owner = OwnerWindow;
                if (owner != null) dlg.Owner = owner;
                if (dlg.ShowDialog() != true) return;

                string note;
                string error;
                if (_vm.SetSlotItem(slot, dlg.SelectedItemId, out note, out error))
                {
                    if (!string.IsNullOrEmpty(note)) Notify(note.Replace("\r\n", "  "));
                    if (_vm.SelectedRow != null)
                        SetLastOperation("改 " + _vm.SelectedRow.NameText + "." + SavePageViewModel.SlotName(slot));
                    RefreshUi();
                }
                else
                {
                    Dlg.Error(OwnerWindow, "设置槽位失败", error);
                }
            }
            catch (Exception ex)
            {
                Dlg.Error(OwnerWindow, "打开道具选择器失败", ex.Message);
            }
        }

        private void EquipBonusButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_vm.HasSave || !_vm.HasSelection)
            {
                Notify("请先选择角色，再打开装备加成");
                return;
            }
            try
            {
                EquipWin dlg = new EquipWin(_vm);
                Window owner = OwnerWindow;
                if (owner != null) dlg.Owner = owner;
                dlg.ShowDialog();
                RefreshUi();
            }
            catch (Exception ex)
            {
                Dlg.Error(OwnerWindow, "打开装备加成失败", ex.Message);
            }
        }

        // ---------------------------------------------------------------- 重置 / 隐藏技

        private void ResetUnitButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_vm.HasSave || !_vm.HasSelection)
            {
                Notify("请先在左侧列表选择角色");
                return;
            }
            MessageBoxResult r = MessageBox.Show(
                "把所有字段 / 7 个槽位 / 隐藏技标志恢复成「载入存档时」的值？\r\n" +
                "（只改内存，不写盘；之后仍可点「写入存档」把恢复结果落盘）",
                "重置本角色 — 确认", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;

            string message;
            string error;
            if (!_vm.ResetSelectedUnit(out message, out error))
            {
                Dlg.Error(OwnerWindow, "重置失败", error);
                return;
            }
            Notify(message);
            SetLastOperation("重置角色 · " + (_vm.SelectedRow == null ? "?" : _vm.SelectedRow.NameText));
            RefreshUi();
        }

        private void UnlockHiddenButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_vm.HasSave || !_vm.HasSelection)
            {
                Notify("请先在左侧列表选择角色");
                return;
            }
            if (!_vm.CanUnlockHidden)
            {
                Notify("当前角色没有可解锁的隐藏技（已全部领悟 / 找不到 HUMAN.HUM / NPC）");
                return;
            }
            MessageBoxResult r = MessageBox.Show(
                "把该角色未领悟的隐藏技标志清零（0 = 已领悟）？\r\n" +
                "隐藏技位置按人物技能表确定；该操作只改内存，之后点「写入存档」才落盘。",
                "解锁隐藏技 — 确认", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;

            string message;
            string error;
            if (!_vm.UnlockHidden(out message, out error))
            {
                Dlg.Error(OwnerWindow, "解锁隐藏技失败", error);
                return;
            }
            Notify(message);
            SetLastOperation("解锁隐藏技 · " + (_vm.SelectedRow == null ? "?" : _vm.SelectedRow.NameText));
            RefreshUi();
        }

        // ---------------------------------------------------------------- 页内按钮


        private void ReloadButton_Click(object sender, RoutedEventArgs e)
        {
            Reload();
        }

        // ---------------------------------------------------------------- 小工具

        private static string FirstLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            int i = text.IndexOfAny(new[] { '\r', '\n' });
            return i < 0 ? text : text.Substring(0, i);
        }
    }
}
