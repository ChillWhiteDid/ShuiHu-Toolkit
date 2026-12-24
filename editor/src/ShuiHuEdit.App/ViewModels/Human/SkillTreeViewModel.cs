using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Globalization;
using ShuiHuEdit.App.Services;
using ShuiHuEdit.App.Infrastructure;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.ViewModels.Human
{
    /// <summary>技能树子窗左列的一行：该职业第 i 条 58 B 技能子项。</summary>
    public sealed class SkillEntryViewModel : ObservableObject
    {
        private readonly ShHuman _human;
        private readonly int _cls;

        public SkillEntryViewModel(ShHuman human, int cls, int index)
        {
            _human = human;
            _cls = cls;
            Index = index;
            Refresh();
        }

        /// <summary>该职业内的技能下标（0 起）。</summary>
        public int Index { get; private set; }

        /// <summary>技能名字符串 id（子项 +0x00）。</summary>
        public int Sid { get; private set; }

        /// <summary>学习等级（+0x11）。</summary>
        public int Level { get; private set; }

        /// <summary>隐藏技标志（+0x05）。</summary>
        public int Hidden { get; private set; }

        /// <summary>气力消耗（+0x12）。</summary>
        public int Cost { get; private set; }

        /// <summary>威力（+0x08，s16）。</summary>
        public int Power { get; private set; }

        /// <summary>技能名（<see cref="NamesData.SkillName"/>，来自 EXE 字符串表）。</summary>
        public string Name { get { return NamesData.SkillName(Sid); } }

        /// <summary>列表显示文本：<c>★ Lv3 一鳴驚人 · 气45 · 威力-20</c>（隐藏技前缀五角星；不显示记录序号，列表已按 Lv 排序）。</summary>
        public string Display
        {
            get
            {
                string s = "Lv" + Level.ToString(CultureInfo.InvariantCulture) + " " + Name;
                if (Cost != 0) s += " · 气" + Cost.ToString(CultureInfo.InvariantCulture);
                if (Power != 0)
                {
                    s += " · 威力" + (Power > 0 ? "+" : string.Empty) + Power.ToString(CultureInfo.InvariantCulture);
                }
                // 隐藏技（+0x05 != 0）用五角星前缀标记，替代原先的“【隐】”后缀（避免重复）。
                return Hidden != 0 ? "★ " + s : s;
            }
        }

        /// <summary>从 Core 重读并重发通知。</summary>
        public void Refresh()
        {
            Sid = _human.SkillSid(_cls, Index);
            Level = _human.SkillLevel(_cls, Index);
            Hidden = _human.SkillHidden(_cls, Index);
            Cost = _human.SkillCost(_cls, Index);
            Power = _human.SkillPower(_cls, Index);
            RaisePropertyChanged("Sid");
            RaisePropertyChanged("Level");
            RaisePropertyChanged("Hidden");
            RaisePropertyChanged("Cost");
            RaisePropertyChanged("Power");
            RaisePropertyChanged("Name");
            RaisePropertyChanged("Display");
        }
    }

    /// <summary>51 B 记录里 <c>+0x1F</c> 起 7 个技能槽中的一个（只读展示）。</summary>
    public sealed class SkillSlotViewModel
    {
        /// <summary>槽序号（1 起）。</summary>
        public int Index { get; set; }

        /// <summary>该槽的原始字节值（u8）。</summary>
        public int Value { get; set; }

        /// <summary>显示文本：<c>槽1 = 0</c>。</summary>
        public string Display
        {
            get { return "槽" + Index.ToString(CultureInfo.InvariantCulture) + " = " + Value.ToString(CultureInfo.InvariantCulture); }
        }
    }

    /// <summary>段表一行（5 段 × {触发帧, 倍率%, 方向}）；空段（全 0）在界面上标注「不触发」。</summary>
    public sealed class SegmentRowViewModel : ObservableObject
    {
        public SegmentRowViewModel(int seg, FieldEditor frame, FieldEditor rate, FieldEditor dir)
        {
            Seg = seg;
            Frame = frame;
            Rate = rate;
            Dir = dir;
        }

        /// <summary>段号（0 起）。</summary>
        public int Seg { get; private set; }

        /// <summary>段号显示文本（1 起）。</summary>
        public string Title
        {
            get { return "段 " + (Seg + 1).ToString(CultureInfo.InvariantCulture); }
        }

        /// <summary>触发帧（+0x1C + seg*6 + 0）。</summary>
        public FieldEditor Frame { get; private set; }

        /// <summary>倍率%（+0x1C + seg*6 + 2）；0 = 命中但不结算伤害。</summary>
        public FieldEditor Rate { get; private set; }

        /// <summary>方向（+0x1C + seg*6 + 4），数据 0..3；0 = 瞄准格，非 0 = 朝向增量。</summary>
        public FieldEditor Dir { get; private set; }

        /// <summary>空段提示。</summary>
        public string Note
        {
            get
            {
                if (Frame.Value > Frame.Max) return "超出动作帧（≤" + Frame.Max + "）";
                if (Frame.Value == 0 && Rate.Value == 0) return "不触发（0/0）";
                return string.Empty;
            }
        }

        /// <summary>当前触发帧是否超过动作帧数上限。</summary>
        public bool IsOutOfRange { get { return Frame.Value > Frame.Max; } }

        /// <summary>编辑后刷新备注。</summary>
        public void RefreshNote()
        {
            RaisePropertyChanged("Note");
            RaisePropertyChanged("IsOutOfRange");
        }
    }

    /// <summary>
    /// 技能树子窗（草图 §5）的 ViewModel：显示某职业的全部 58 B 技能子项，逐字段编辑；
    /// 底部附 51 B 记录 <c>+0x1F</c> 起 7 个技能槽的只读展示。
    ///
    /// <para><b>边界</b>：只改数值，**不增删技能条数**（条数 = 记录 +0x2D，改了会改变文件长度、
    /// 破坏后续记录偏移，Core 也不提供写入口）；隐藏技标志（+0x05）可改。</para>
    ///
    /// <para><b>写盘</b>：子窗只改内存（与人物页共用同一个 <see cref="ShHuman"/> 实例），
    /// 落盘统一走人物页的「写入人物表」（草图 §5.7「应用 = 只写主窗内存，落盘仍在主窗」）。</para>
    /// </summary>
    public sealed class SkillTreeViewModel : ObservableObject
    {
        private readonly ShHuman _human;
        private readonly int _cls;
        private readonly Action _onChanged;
        private readonly SkillOverlayWorkspace _workspace;

        private readonly FieldEditor[] _allEditors;    // 31 项，下标与 SkillFields.All 对齐
        private int[] _origSkill;                      // n × 31
        private int _selectedIndex = -1;
        private string _overlayBaseWarningText = string.Empty;
        private string _resourceSelectionHint = string.Empty;
        private readonly FieldHelpController _fieldHelp = new FieldHelpController();
        private string _contextHelpTitle = string.Empty;
        private string _contextHelpText = string.Empty;
        private string _powerWarningText = string.Empty;
        private string _triggerFrameHint = string.Empty;

        /// <param name="human">已载入的职业表（子窗直接改它的内存）。</param>
        /// <param name="cls">职业 id（0..71）。</param>
        /// <param name="onChanged">任一字段改动后的回调（人物页用来刷新摘要与脏标记）。</param>
        /// <param name="workspace">拓展修改/资源清单的工作区（可空；空时动作块/特效号退回数值输入）。</param>
        public SkillTreeViewModel(ShHuman human, int cls, Action onChanged,
                                  SkillOverlayWorkspace workspace = null)
        {
            if (human == null) throw new ArgumentNullException("human");
            _human = human;
            _cls = cls;
            _onChanged = onChanged;
            _workspace = workspace;

            int n = human.SkillCount(cls);
            if (n > ShHuman.SkillMax) n = ShHuman.SkillMax;

            Skills = new ObservableCollection<SkillEntryViewModel>();
            Fields = new ObservableCollection<FieldEditor>();
            GridFields = new ObservableCollection<FieldEditor>();
            Segments = new ObservableCollection<SegmentRowViewModel>();
            Slots = new ObservableCollection<SkillSlotViewModel>();

            _allEditors = new FieldEditor[SkillFields.Count];
            for (int k = 0; k < SkillFields.Count; k++)
            {
                int field = k;
                SkillFieldDef def = SkillFields.All[k];
                _allEditors[k] = new FieldEditor(def.Label, def.Min, def.Max,
                    delegate(int v) { return ApplyField(field, v); }, def.Tooltip);
            }
            _allEditors[SkillFields.CategoryFieldIndex].WheelSelectionEnabled = true;
            _allEditors[SkillFields.SidFieldIndex].IsEnabled = false;

            for (int i = 0; i < n; i++)
            {
                Skills.Add(new SkillEntryViewModel(human, cls, i));
            }

            // 左列按「学习等级(Lv)」升序显示；同等级保持记录顺序。
            // 注意：底层 Skills 仍按记录下标存放，选中项用 SkillEntryViewModel.Index 映射回记录，
            // 所以 _selectedIndex 的含义（记录下标）不变，字段读写逻辑不受排序影响。
            SkillsView = new ListCollectionView(Skills);
            SkillsView.SortDescriptions.Add(new SortDescription("Level", ListSortDirection.Ascending));
            SkillsView.SortDescriptions.Add(new SortDescription("Index", ListSortDirection.Ascending));

            // 中栏 / 右栏的可见编辑单元
            for (int k = 0; k < SkillFields.SegmentStart; k++)
            {
                Fields.Add(_allEditors[k]);
            }
            // 左列从上到下固定为「动作块 → 类别 → 特效号 → 阶段1 → 阶段2 → 射程 → 范围半径」；
            // 其余字段按原顺序放在右列。首行仍是只读技能号 + 附加状态%。
            var leftColumn = new[]
            {
                SkillFields.ActionFieldIndex,
                SkillFields.CategoryFieldIndex,
                SkillFields.EffectFieldIndex,
                SkillFields.Stage1EffectFieldIndex,
                SkillFields.Stage2EffectFieldIndex,
                SkillFields.ReachFieldIndex,
                SkillFields.RangeFieldIndex
            };
            var rightColumn = new List<FieldEditor>();
            for (int k = 0; k < SkillFields.SegmentStart; k++)
            {
                if (k == SkillFields.SidFieldIndex || k == SkillFields.StatusFieldIndex) continue;
                bool inLeftColumn = false;
                for (int i = 0; i < leftColumn.Length; i++)
                {
                    if (leftColumn[i] != k) continue;
                    inLeftColumn = true;
                    break;
                }
                if (!inLeftColumn) rightColumn.Add(_allEditors[k]);
            }
            int rowCount = Math.Max(leftColumn.Length, rightColumn.Count);
            for (int row = 0; row < rowCount; row++)
            {
                if (row < leftColumn.Length) GridFields.Add(_allEditors[leftColumn[row]]);
                if (row < rightColumn.Count) GridFields.Add(rightColumn[row]);
            }
            for (int seg = 0; seg < 5; seg++)
            {
                int baseIndex = SkillFields.SegmentStart + seg * 3;
                Segments.Add(new SegmentRowViewModel(seg,
                    _allEditors[baseIndex], _allEditors[baseIndex + 1], _allEditors[baseIndex + 2]));
            }

            // +0x1F 起 7 个技能槽（只读展示）
            for (int s = 0; s < 7; s++)
            {
                Slots.Add(new SkillSlotViewModel
                {
                    Index = s + 1,
                    Value = human.U8(cls, 0x1F + s)
                });
            }

            Snapshot();
            SelectedIndex = Skills.Count > 0 ? 0 : -1;
            RefreshCategoryChoices();
        }

        // ---------------------------------------------------------------- 对外数据

        /// <summary>该职业的全部技能子项（按记录下标存放；界面用 <see cref="SkillsView"/> 显示）。</summary>
        public ObservableCollection<SkillEntryViewModel> Skills { get; private set; }

        /// <summary>左列列表视图：按「学习等级(Lv)」升序，同等级按记录顺序。</summary>
        public ListCollectionView SkillsView { get; private set; }

        /// <summary>16 个标量字段编辑单元（含只读技能号；下标与 SkillFields.All 的标量部分对齐）。</summary>
        public ObservableCollection<FieldEditor> Fields { get; private set; }

        /// <summary>
        /// 显示在 2 列字段网格中的 14 个字段。首行固定为只读技能号与附加状态%；
        /// 左列固定为「动作块 / 类别 / 特效号 / 阶段1 / 阶段2 / 射程 / 范围半径」，其余字段在右列。
        /// </summary>
        public ObservableCollection<FieldEditor> GridFields { get; private set; }

        /// <summary>只读的技能号编辑单元（整条技能载入时与其它字段一起更新）。</summary>
        public FieldEditor SidEditor { get { return _allEditors[SkillFields.SidFieldIndex]; } }

        /// <summary>首行右侧的附加状态%编辑单元。</summary>
        public FieldEditor StatusEditor { get { return _allEditors[SkillFields.StatusFieldIndex]; } }

        /// <summary>右栏段表 5 行。</summary>
        public ObservableCollection<SegmentRowViewModel> Segments { get; private set; }

        /// <summary>当前动作帧数与触发帧可用范围的界面说明；选中的技能没有动作帧数据时为空。</summary>
        public string TriggerFrameHint { get { return _triggerFrameHint; } }

        /// <summary>记录 +0x1F 起 7 个技能槽（只读）。</summary>
        public ObservableCollection<SkillSlotViewModel> Slots { get; private set; }

        /// <summary>当前选中的技能行。</summary>
        public SkillEntryViewModel SelectedSkill
        {
            get { return _selectedIndex >= 0 && _selectedIndex < Skills.Count ? Skills[_selectedIndex] : null; }
            set
            {
                int idx = value == null ? -1 : value.Index;
                if (idx == _selectedIndex) return;
                _selectedIndex = idx;
                LoadEditorValues();
                RaisePropertyChanged("SelectedSkill");
                RaisePropertyChanged("HasSelection");
                RaisePropertyChanged("SelectedInfo");
            }
        }

        /// <summary>选中下标（-1 = 无）。</summary>
        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set
            {
                if (value == _selectedIndex) return;
                _selectedIndex = value;
                LoadEditorValues();
                RaisePropertyChanged("SelectedSkill");
                RaisePropertyChanged("HasSelection");
                RaisePropertyChanged("SelectedInfo");
            }
        }

        /// <summary>是否有选中技能。</summary>
        public bool HasSelection { get { return _selectedIndex >= 0; } }

        /// <summary>窗口标题：<c>技能树 — 鲁智深（职业 16）· 12 条技能 · 隐藏技 0 条</c>。</summary>
        public string HeaderTitle
        {
            get
            {
                return "技能树 — " + NamesData.CharName(_cls) + "（职业 " +
                       _cls.ToString(CultureInfo.InvariantCulture) + "）· " +
                       Skills.Count.ToString(CultureInfo.InvariantCulture) + " 条技能 · 隐藏技 " +
                       HiddenCount.ToString(CultureInfo.InvariantCulture) + " 条";
            }
        }

        /// <summary>该职业隐藏技条数。</summary>
        public int HiddenCount
        {
            get
            {
                int c = 0;
                for (int i = 0; i < Skills.Count; i++) if (Skills[i].Hidden != 0) c++;
                return c;
            }
        }

        /// <summary>当前选中技能的一行摘要（名字 / SID / 类别 / 段数）。</summary>
        public string SelectedInfo
        {
            get
            {
                SkillEntryViewModel s = SelectedSkill;
                if (s == null) return "（该职业没有技能子项）";
                return string.Format("{0} · SID {1} · 类别 {2} · 学习等级 {3}",
                    s.Name, s.Sid, _human.SkillCat(_cls, s.Index), s.Level);
            }
        }

        /// <summary>7 个技能槽按 u16 读出来的 4 个值（旧记录里奇数槽恒 0）。</summary>
        public string SlotSummary
        {
            get
            {
                var sb = new System.Text.StringBuilder();
                for (int k = 0; k + 1 < Slots.Count; k += 2)
                {
                    int v = Slots[k].Value | (Slots[k + 1].Value << 8);
                    if (sb.Length > 0) sb.Append(" / ");
                    sb.Append(v.ToString(CultureInfo.InvariantCulture));
                }
                return "按 u16 读：" + sb;
            }
        }

        /// <summary>本窗内已改字段数。</summary>
        public int ChangedCount
        {
            get
            {
                int changes = 0;
                int n = Skills.Count;
                for (int i = 0; i < n; i++)
                {
                    for (int k = 0; k < SkillFields.Count; k++)
                    {
                        if (SkillFields.All[k].Get(_human, _cls, i) != _origSkill[i * SkillFields.Count + k]) changes++;
                    }
                }
                return changes;
            }
        }

        /// <summary>底部状态文本。</summary>
        public string ChangedText
        {
            get
            {
                int c = ChangedCount;
                return c == 0 ? "✓ 本职业无修改" : "● 本职业已改 " + c.ToString(CultureInfo.InvariantCulture) + " 处（关窗后回页面点「写入人物表」落盘）";
            }
        }

        /// <summary>是否有未落盘的修改（仅本职业）。</summary>
        public bool IsDirty { get { return ChangedCount > 0; } }

        /// <summary>所属职业表（加载整条技能对话框需要用同一实例读写）。</summary>
        public ShHuman Human { get { return _human; } }

        /// <summary>本窗对应的职业 id。</summary>
        public int ClassIndex { get { return _cls; } }

        /// <summary>拓展修改工作区（可能为 null：未找到游戏目录时）。</summary>
        public SkillOverlayWorkspace OverlayWorkspace { get { return _workspace; } }

        /// <summary>
        /// 加载整条技能：把 <paramref name="srcCls"/> 职业第 <paramref name="srcI"/> 条技能的 58 B
        /// 整条覆盖到当前选中的技能（原「整条导入」）。只改内存。
        /// </summary>
        /// <returns>true = 已覆盖并刷新；false = 未选中技能或参数非法。</returns>
        public bool ImportFrom(int srcCls, int srcI)
        {
            if (_selectedIndex < 0 || _selectedIndex >= Skills.Count) return false;
            if (srcCls < 0 || srcCls >= _human.Count) return false;
            if (srcI < 0 || srcI >= _human.SkillCount(srcCls)) return false;

            int rc = _human.SkillCopy(_human, _cls, _selectedIndex, srcCls, srcI);
            if (rc != 0) return false;

            Skills[_selectedIndex].Refresh();
            LoadEditorValues();
            AfterEdit();
            return true;
        }

        // ---------------------------------------------------------------- 编辑

        private void Snapshot()
        {
            int n = Skills.Count;
            _origSkill = new int[n * SkillFields.Count];
            for (int i = 0; i < n; i++)
            {
                for (int k = 0; k < SkillFields.Count; k++)
                {
                    _origSkill[i * SkillFields.Count + k] = SkillFields.All[k].Get(_human, _cls, i);
                }
            }
        }

        /// <summary>把选中技能的 31 个字段回填到编辑单元（不触发回调）。</summary>
        private void LoadEditorValues()
        {
            bool enabled = _selectedIndex >= 0;
            if (!enabled) _fieldHelp.Reset();
            for (int k = 0; k < SkillFields.Count; k++)
            {
                _allEditors[k].IsEnabled = enabled && k != SkillFields.SidFieldIndex;
                if (!enabled)
                {
                    _allEditors[k].SetValue(0);
                    continue;
                }
                _allEditors[k].SetValue(SkillFields.All[k].Get(_human, _cls, _selectedIndex));
            }
            for (int s = 0; s < Segments.Count; s++) Segments[s].RefreshNote();
            RefreshResourceChoices();
            RefreshTriggerFrameLimit();
            RefreshCategoryChoices();
            RefreshOverlayWarning();
            RaisePropertyChanged("CategoryDescription");
            RefreshFieldSemantics();
        }

        /// <summary>
        /// 类别下拉的 12 个功能标签候选（0..11）。当前基础值不在 0..11 时追加一个
        /// 「当前值 N」兜底项，避免打开就静默丢掉非标准数据。
        /// </summary>
        private void RefreshCategoryChoices()
        {
            if (_allEditors == null || _allEditors.Length <= SkillFields.CategoryFieldIndex) return;
            int current = _selectedIndex >= 0 ? CurrentSkillValue(SkillFields.CategoryFieldIndex) : 0;
            var choices = new List<FieldChoice>();
            for (int v = 0; v <= 11; v++)
            {
                choices.Add(new FieldChoice
                {
                    Value = v,
                    Display = v.ToString(CultureInfo.InvariantCulture) + " · " + ShHuman.SkillCategoryLabel(v)
                });
            }
            if (current < 0 || current > 11)
            {
                choices.Add(new FieldChoice
                {
                    Value = current,
                    Display = "当前值 " + current.ToString(CultureInfo.InvariantCulture) + "（非标准）"
                });
            }
            _allEditors[SkillFields.CategoryFieldIndex].SetChoices(choices);
        }

        /// <summary>当前类别说明（说明条无字段悬停/聚焦时的默认内容；证据不足的差异保留「待确认」）。</summary>
        public string CategoryDescription
        {
            get
            {
                if (_selectedIndex < 0) return string.Empty;
                return SkillFieldGuide.CategoryDescription(CurrentSkillValue(SkillFields.CategoryFieldIndex));
            }
        }

        /// <summary>字段/类别说明条的标题：无字段悬停/聚焦时为「类别说明」，否则为「字段说明」。</summary>
        public string ContextHelpTitle { get { return _contextHelpTitle; } }

        /// <summary>字段/类别说明条的正文（随当前字段、类别和已提交值变化）。</summary>
        public string ContextHelpText { get { return _contextHelpText; } }

        /// <summary>当前技能是否需要显示恢复技威力告警。</summary>
        public bool HasPowerWarning { get { return _powerWarningText.Length > 0; } }

        /// <summary>恢复技威力 0 / 负数时的告警文本；无风险为空串。</summary>
        public string PowerWarningText { get { return _powerWarningText; } }

        /// <summary>
        /// 由面板的焦点事件调用：记录当前聚焦的字段；传 null 表示没有字段聚焦。
        /// 聚焦到新的字段时同时取消旧的悬停显示；只更新说明文字，不触发 <see cref="AfterEdit"/>，
        /// 因此不会产生脏标记。
        /// </summary>
        public void SetFocusedField(FieldEditor field)
        {
            if (field != null && FindBaseFieldIndex(field) < 0) return;
            if (!_fieldHelp.SetFocused(field)) return;
            RefreshFieldSemantics();
        }

        /// <summary>
        /// 由面板的鼠标进入/离开事件调用：记录鼠标悬停的基础字段；传 null 表示鼠标离开。
        /// 悬停在字段行上时优先显示悬停字段的说明；只更新显示，不触发 <see cref="AfterEdit"/>。
        /// </summary>
        public void SetHoveredField(FieldEditor field)
        {
            if (field != null && FindBaseFieldIndex(field) < 0) return;
            if (!_fieldHelp.SetHovered(field)) return;
            RefreshFieldSemantics();
        }

        /// <summary>
        /// 刷新基础页「动作块 / 特效号 / 阶段 1/2 特效」的原版资源候选。候选来自 MAN/EFFECT 资源清单：
        /// 只列原版资源（动作组按当前职业、动作码 0）；若当前基础值不在原版集合内，
        /// 追加一个“当前值（保留）”候选，避免把旧数值静默丢掉或显示成别的资源。
        /// 资源清单不可用时退回 Min..Max 数值输入。
        /// </summary>
        public void RefreshResourceChoices()
        {
            if (_allEditors == null || _allEditors.Length <= SkillFields.ActionFieldIndex) return;
            SkillResourceInventory inv = _workspace != null ? _workspace.Inventory : null;
            if (inv == null)
            {
                SetResourceSelectionHint(_workspace == null
                    ? "未找到游戏目录：动作块 / 特效号 / 阶段 1/2 特效暂按数值范围编辑。"
                    : "MAN/EFFECT 资源清单不可用（" + (_workspace.InventoryError ?? "未知原因") +
                      "）：动作块 / 特效号 / 阶段 1/2 特效暂按数值范围编辑。");
                _allEditors[SkillFields.ActionFieldIndex].SetChoices(null);
                _allEditors[SkillFields.ActionFieldIndex].SetRangeText(null);
                _allEditors[SkillFields.EffectFieldIndex].SetChoices(null);
                _allEditors[SkillFields.EffectFieldIndex].SetRangeText(null);
                _allEditors[SkillFields.Stage1EffectFieldIndex].SetChoices(null);
                _allEditors[SkillFields.Stage1EffectFieldIndex].SetRangeText(null);
                _allEditors[SkillFields.Stage2EffectFieldIndex].SetChoices(null);
                _allEditors[SkillFields.Stage2EffectFieldIndex].SetRangeText(null);
                return;
            }
            SetResourceSelectionHint("动作块 / 特效号（SE）/ 阶段 1/2 特效仅选择原版 MAN / EFFECT 资源；新增动作与新特效在「拓展修改」页配置。");

            int currentAction = CurrentSkillValue(SkillFields.ActionFieldIndex);
            var actionChoices = new List<FieldChoice>();
            bool actionFound = false;
            for (int i = 0; i < inv.OriginalActionGroups.Count; i++)
            {
                ManActionGroupInfo g = inv.OriginalActionGroups[i];
                if (g.ClassIndex != _cls || g.ActionCode != 0) continue;
                actionChoices.Add(new FieldChoice
                {
                    Value = g.GroupIndex,
                    Display = "原版组 " + g.GroupIndex.ToString(CultureInfo.InvariantCulture)
                });
                if (g.GroupIndex == currentAction) actionFound = true;
            }
            if (!actionFound)
            {
                actionChoices.Add(new FieldChoice
                {
                    Value = currentAction,
                    Display = "当前动作组 " + currentAction.ToString(CultureInfo.InvariantCulture) +
                              (SkillResourceBaseline.IsOriginalAction0Group(_cls, currentAction) ? "（保留）" : "（非原版）")
                });
            }
            _allEditors[SkillFields.ActionFieldIndex].SetChoices(actionChoices);
            _allEditors[SkillFields.ActionFieldIndex].SetRangeText("原版");

            ApplyOriginalEffectChoices(SkillFields.EffectFieldIndex, inv);
            ApplyOriginalEffectChoices(SkillFields.Stage1EffectFieldIndex, inv);
            ApplyOriginalEffectChoices(SkillFields.Stage2EffectFieldIndex, inv);
        }

        private void ApplyOriginalEffectChoices(int fieldIndex, SkillResourceInventory inv)
        {
            int currentEffect = CurrentSkillValue(fieldIndex);
            var effectChoices = new List<FieldChoice>();
            effectChoices.Add(new FieldChoice { Value = 0, Display = "无特效" });
            bool effectFound = currentEffect == 0;
            for (int i = 0; i < inv.OriginalEffects.Count; i++)
            {
                EffectResourceInfo e = inv.OriginalEffects[i];
                effectChoices.Add(new FieldChoice
                {
                    Value = e.EffectId,
                    Display = "原版特效 " + e.EffectId.ToString(CultureInfo.InvariantCulture)
                });
                if (e.EffectId == currentEffect) effectFound = true;
            }
            if (!effectFound)
            {
                effectChoices.Add(new FieldChoice
                {
                    Value = currentEffect,
                    Display = "当前特效 " + currentEffect.ToString(CultureInfo.InvariantCulture) +
                              (SkillResourceBaseline.IsOriginalEffect(currentEffect) ? "（保留）" : "（非原版）")
                });
            }
            _allEditors[fieldIndex].SetChoices(effectChoices);
            _allEditors[fieldIndex].SetRangeText("原版");
        }

        /// <summary>
        /// 按当前技能的「动作块」k 取 MAN 四朝向帧数，把五个触发帧字段的上限设为
        /// 最短片段帧数 − 1（0 仍允许，表示不触发），并刷新段表上方的说明。
        /// </summary>
        private void RefreshTriggerFrameLimit()
        {
            int limit = 9999;
            string hint = string.Empty;
            if (_selectedIndex >= 0)
            {
                SkillResourceInventory inv = _workspace != null ? _workspace.Inventory : null;
                if (inv == null)
                {
                    hint = _workspace == null
                        ? "未找到游戏目录：触发帧暂不按动作帧数限制。"
                        : "MAN 动作帧清单不可用：触发帧暂不按动作帧数限制。";
                }
                else
                {
                    int action = CurrentSkillValue(SkillFields.ActionFieldIndex);
                    ManActionGroupInfo group = null;
                    IReadOnlyList<ManActionGroupInfo> groups = inv.ActionGroups;
                    for (int i = 0; i < groups.Count; i++)
                    {
                        ManActionGroupInfo g = groups[i];
                        if (g.ClassIndex != _cls || g.ActionCode != 0 || g.GroupIndex != action) continue;
                        group = g;
                        break;
                    }

                    if (group != null && group.MinFrameCount > 0)
                    {
                        limit = Math.Max(0, group.MinFrameCount - 1);
                        string counts = string.Empty;
                        for (int f = 0; f < group.FacingFrameCounts.Count; f++)
                        {
                            if (f > 0) counts += "/";
                            counts += group.FacingFrameCounts[f].ToString(CultureInfo.InvariantCulture);
                        }
                        if (limit > 0)
                        {
                            hint = "当前动作块 k=" + action.ToString(CultureInfo.InvariantCulture) +
                                   "，四朝向帧数 " + counts + "；触发帧可填 1.." +
                                   limit.ToString(CultureInfo.InvariantCulture) +
                                   "（0 = 不触发，须按段递增）。";
                        }
                        else
                        {
                            hint = "当前动作块 k=" + action.ToString(CultureInfo.InvariantCulture) +
                                   "，四朝向帧数 " + counts + "；没有可用触发帧（只能填 0）。";
                        }
                    }
                    else if (group != null)
                    {
                        hint = "当前动作块 k=" + action.ToString(CultureInfo.InvariantCulture) +
                               " 的 MAN 帧数无效，触发帧暂不按动作帧数限制。";
                    }
                    else
                    {
                        hint = "当前动作块 k=" + action.ToString(CultureInfo.InvariantCulture) +
                               " 未找到 MAN 片段，触发帧暂不按动作帧数限制。";
                    }
                }
            }

            for (int s = 0; s < Segments.Count; s++) Segments[s].Frame.SetLimits(0, limit);
            _triggerFrameHint = hint;
            RaisePropertyChanged("TriggerFrameHint");
            for (int s = 0; s < Segments.Count; s++) Segments[s].RefreshNote();
        }

        /// <summary>基础页动作块/特效号/阶段特效下方的说明（资源清单不可用时提示数值降级）。</summary>
        public string ResourceSelectionHint { get { return _resourceSelectionHint; } }

        /// <summary>当前技能在 logic-skills.txt 里是否还有基础字段覆盖（会改变运行期有效值）。</summary>
        public bool HasOverlayBaseWarning { get { return _overlayBaseWarningText.Length > 0; } }

        /// <summary>基础字段覆盖提示文本；无覆盖为空串。</summary>
        public string OverlayBaseWarningText { get { return _overlayBaseWarningText; } }

        /// <summary>刷新当前技能在 logic-skills.txt 中的基础覆盖提示（拓展页修改/保存后由宿主调用）。</summary>
        public void RefreshOverlayWarning()
        {
            string text = string.Empty;
            if (_workspace != null && _selectedIndex >= 0 && _selectedIndex < Skills.Count)
            {
                SkillOverlayDefinition def = _workspace.Document.Find(_cls, _selectedIndex);
                if (def != null)
                {
                    List<string> names = def.GetBaseFieldNames();
                    if (def.Stage1Effect.HasValue) names.Add("fx2");
                    if (def.Stage2Effect.HasValue) names.Add("fx3");
                    if (names.Count > 0)
                    {
                        var described = new List<string>();
                        for (int i = 0; i < names.Count; i++)
                            described.Add(SkillOverlayFieldLabels.Describe(names[i]));
                        text = "此技能在 logic-skills.txt 中还有基础字段覆盖（已保留）：" +
                               string.Join("、", described.ToArray()) +
                               "。基础页显示的是 HUMAN.HUM 值，游戏运行时会使用覆盖后的有效值。";
                    }
                }
            }
            if (!string.Equals(text, _overlayBaseWarningText, StringComparison.Ordinal))
            {
                _overlayBaseWarningText = text;
                RaisePropertyChanged("OverlayBaseWarningText");
                RaisePropertyChanged("HasOverlayBaseWarning");
            }
        }

        private void SetResourceSelectionHint(string text)
        {
            if (string.Equals(_resourceSelectionHint, text, StringComparison.Ordinal)) return;
            _resourceSelectionHint = text ?? string.Empty;
            RaisePropertyChanged("ResourceSelectionHint");
        }

        private int FindBaseFieldIndex(FieldEditor field)
        {
            for (int k = 0; k < SkillFields.SegmentStart; k++)
                if (ReferenceEquals(_allEditors[k], field)) return k;
            return -1;
        }

        /// <summary>
        /// 按“当前技能 + 类别 + 已提交值 + 当前悬停/聚焦字段”刷新徽标、告警和字段说明条。
        /// 只更新显示状态，不触碰 Core 数据，因此不会产生脏标记。
        /// </summary>
        private void RefreshFieldSemantics()
        {
            for (int k = 0; k < SkillFields.SegmentStart; k++) _allEditors[k].Badge = string.Empty;

            string title = string.Empty;
            string text = string.Empty;
            string warning = string.Empty;
            if (_selectedIndex >= 0)
            {
                int category = CurrentSkillValue(SkillFields.CategoryFieldIndex);
                int power = CurrentSkillValue(SkillFields.PowerFieldIndex);
                _allEditors[SkillFields.PowerFieldIndex].Badge = SkillFieldGuide.PowerBadge(category);
                _allEditors[SkillFields.CritFieldIndex].Badge = SkillFieldGuide.CritBadge;
                _allEditors[SkillFields.StatusFieldIndex].Badge = SkillFieldGuide.StatusBadge;
                warning = SkillFieldGuide.PowerWarning(category, power);

                FieldEditor helpField = _fieldHelp.Active as FieldEditor;
                int helpIndex = helpField != null ? FindBaseFieldIndex(helpField) : -1;
                if (helpIndex >= 0)
                {
                    title = "字段说明";
                    text = FieldHelpText(helpIndex, category);
                }
                else
                {
                    title = "类别说明";
                    text = CategoryDescription;
                }
            }

            // 这里不在属性 setter 内，不能依赖 CallerMemberName，属性名必须显式给出。
            SetField(ref _contextHelpTitle, title, "ContextHelpTitle");
            SetField(ref _contextHelpText, text, "ContextHelpText");
            if (SetField(ref _powerWarningText, warning, "PowerWarningText"))
                RaisePropertyChanged("HasPowerWarning");
        }

        private string FieldHelpText(int fieldIndex, int category)
        {
            switch (fieldIndex)
            {
                case SkillFields.PowerFieldIndex:
                    return SkillFieldGuide.PowerHelp(category, _allEditors[fieldIndex].Value);
                case SkillFields.CritFieldIndex:
                    return SkillFieldGuide.CritHelp(_allEditors[fieldIndex].Value);
                case SkillFields.StatusFieldIndex:
                    return SkillFieldGuide.StatusHelp(_allEditors[fieldIndex].Value);
                case SkillFields.CategoryFieldIndex:
                    return "类别：" + CategoryDescription + " 下拉框聚焦后可用滚轮逐项切换。";
                default:
                    return _allEditors[fieldIndex].Hint ?? string.Empty;
            }
        }

        private int CurrentSkillValue(int fieldIndex)
        {
            if (_selectedIndex < 0 || _selectedIndex >= Skills.Count) return 0;
            return SkillFields.All[fieldIndex].Get(_human, _cls, _selectedIndex);
        }

        /// <summary>把一次合法编辑写进内存里的职业表。</summary>
        private bool ApplyField(int k, int v)
        {
            if (_selectedIndex < 0) return false;
            int rc = SkillFields.All[k].Set(_human, _cls, _selectedIndex, v);
            if (rc != 0) return false;

            Skills[_selectedIndex].Refresh();
            AfterEdit();
            return true;
        }

        private void AfterEdit()
        {
            // 学习等级可能被改 → 重新按 Lv 排序（列表位置会跟着动，选中项靠 Index 保持有效）
            if (SkillsView != null) SkillsView.Refresh();
            for (int s = 0; s < Segments.Count; s++) Segments[s].RefreshNote();
            RefreshTriggerFrameLimit();
            RaisePropertyChanged("SelectedInfo");
            RaisePropertyChanged("HiddenCount");
            RaisePropertyChanged("HeaderTitle");
            RaisePropertyChanged("ChangedCount");
            RaisePropertyChanged("IsDirty");
            RaisePropertyChanged("ChangedText");
            RaisePropertyChanged("CategoryDescription");
            RefreshFieldSemantics();
            if (_onChanged != null) _onChanged();
        }

        /// <summary>把本窗改过的字段还原成打开子窗时的样子（只影响本职业）。</summary>
        public void ResetWindowEdits()
        {
            int n = Skills.Count;
            for (int i = 0; i < n; i++)
            {
                for (int k = 0; k < SkillFields.Count; k++)
                {
                    int want = _origSkill[i * SkillFields.Count + k];
                    if (SkillFields.All[k].Get(_human, _cls, i) == want) continue;
                    SkillFields.All[k].Set(_human, _cls, i, want);
                }
                Skills[i].Refresh();
            }
            LoadEditorValues();
            AfterEdit();
        }
    }
}
