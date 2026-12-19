using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using ShuiHuEdit.App.Infrastructure;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.ViewModels
{
    /// <summary>
    /// 存档页（P4）的 ViewModel：解析 / 编辑 / 校验 / 脏标记 / 变更清单 / 写盘 / 恢复。
    ///
    /// <para><b>职责边界</b>：本类不引用任何 WPF 类型（只继承 <see cref="ObservableObject"/>），
    /// 因此可以在自检/脚本里直接 new 出来调（写盘实测就走这条路）。界面相关的
    /// 弹窗、红框标记、焦点处理在 <c>SavePage.xaml.cs</c>。</para>
    ///
    /// <para><b>脏标记口径</b>（草图 §1.6 / §8.1）：载入时把 <see cref="ShSave.Data"/> 整份克隆成快照，
    /// 之后每次编辑比较字节数组——因此「改回原值自动变干净」严格成立。
    /// 对「移动」这类会顺带改 rel+36 / rel+76 的派生字段，改回原值时会连同派生字节一起还原，
    /// 不会出现「值改回去了但文件仍有差异」。</para>
    ///
    /// <para><b>写盘口径</b>：完全复用 Core <see cref="ShSave.Write"/>（= 旧 CLI <c>commit()</c> 的
    /// 备份 → 原子写 → 重读校验），另补两条 GUI 必须做的差异：
    /// ① 只读目标一律中止（旧 CLI 行为；<c>FileIo.WriteAtomic</c> 会清只读位，不能依赖它）；
    /// ② 写后校验失败（-12/-13）自动用 <see cref="ShSave.LastBackupPath"/> 回滚。</para>
    /// </summary>
    public sealed class SavePageViewModel : ObservableObject
    {
        /// <summary>槽位数（7）。</summary>
        public const int SlotCount = SaveLayout.SlotCount;

        /// <summary>载入时保存一份单位记录快照（脏标记 / 变更清单 / 重置字段都靠它）。</summary>
        private sealed class UnitSnap
        {
            public int Anchor;
            public int Id;
            public int Team;
            public int[] F;
            public byte[] Slots;
            public byte[] HiddenBits;
        }

        // ---------------------------------------------------------------- 状态

        private ShSave _save;
        private byte[] _original;
        private uint _origMoney;
        private int _origLevel;
        private readonly List<UnitSnap> _snaps = new List<UnitSnap>();
        private readonly List<SaveUnitRow> _allRows = new List<SaveUnitRow>();
        private readonly List<string> _changeLines = new List<string>();

        private string _path = string.Empty;
        private string _emptyTitle = "未选择存档";
        private string _emptyMessage = string.Empty;
        private bool _hasSave;
        private bool _isDirty;
        private int _changeCount;
        private string _searchText = string.Empty;
        private bool _onlyPlayable;
        private SaveUnitRow _selected;
        private ShGoods _goods;
        private ShHuman _human;
        private int _anchorCount;
        private int _playableCount;

        public SavePageViewModel()
        {
            Rows = new ObservableCollection<SaveUnitRow>();
            Slots = new ObservableCollection<SaveSlotRow>();
            for (int i = 0; i < SlotCount; i++)
            {
                Slots.Add(new SaveSlotRow
                {
                    SlotIndex = i,
                    SlotName = SlotName(i),
                    MainText = "（空）",
                    SubText = string.Empty,
                    ToolTipText = SlotName(i) + "：（空）"
                });
            }
            _emptyMessage = "请先在工具条选择「游戏目录」；本页会自动加载 Save\\*.sav。";
        }

        /// <summary>数据或选中项变化后触发（界面据此整体刷新；比逐属性订阅省事）。</summary>
        public event EventHandler DataChanged;

        // ---------------------------------------------------------------- 对外数据

        /// <summary>中列角色列表（已按搜索/筛选过滤）。</summary>
        public ObservableCollection<SaveUnitRow> Rows { get; private set; }

        /// <summary>右列 7 个装备槽。</summary>
        public ObservableCollection<SaveSlotRow> Slots { get; private set; }

        /// <summary>当前存档（未打开时为 null）。</summary>
        public ShSave Save { get { return _save; } }

        /// <summary>当前选中的角色（未选中为 null）。</summary>
        public ShUnit SelectedUnit
        {
            get
            {
                if (_save == null || SelectedRow == null) return null;
                int i = SelectedRow.UnitIndex;
                return (i >= 0 && i < _save.Units.Count) ? _save.Units[i] : null;
            }
        }

        /// <summary>当前选中的道具表（可能为 null = 找不到 GOODS.DAB）。</summary>
        public ShGoods Goods { get { return _goods; } }

        /// <summary>当前载入的 HUMAN.HUM（可能为 null = 找不到）。</summary>
        public ShHuman Human { get { return _human; } }

        /// <summary>当前存档完整路径（未打开时为空串）。</summary>
        public string SavePath { get { return _path; } }

        public string SaveFileName
        {
            get { return string.IsNullOrEmpty(_path) ? string.Empty : Path.GetFileName(_path); }
        }

        /// <summary>是否有已载入的存档。</summary>
        public bool HasSave
        {
            get { return _hasSave; }
        }

        /// <summary>是否有未写入的改动。</summary>
        public bool IsDirty
        {
            get { return _isDirty; }
        }

        /// <summary>改动处数（变更清单行数）。</summary>
        public int ChangeCount { get { return _changeCount; } }

        /// <summary>锚点数（= 解析到的单位数）。</summary>
        public int AnchorCount { get { return _anchorCount; } }

        /// <summary>可编辑角色数（类型 id ≤ 17）。</summary>
        public int PlayableCount { get { return _playableCount; } }

        /// <summary>空状态标题（未打开 / 读取失败时显示）。</summary>
        public string EmptyTitle { get { return _emptyTitle; } }

        /// <summary>空状态说明文字。</summary>
        public string EmptyMessage { get { return _emptyMessage; } }

        /// <summary>状态栏「上下文统计」：锚点 / 可编辑 / 已改（草图 §1.5）。</summary>
        public string ContextStatus
        {
            get
            {
                if (!_hasSave) return string.IsNullOrEmpty(_emptyTitle) ? "未打开存档" : _emptyTitle;
                return "锚点 " + _anchorCount + " / 可编辑 " + _playableCount + " / 已改 " + _changeCount + " 处";
            }
        }

        /// <summary>页内统计行：锚点 / 可编辑 / 显示。</summary>
        public string CountsText
        {
            get
            {
                if (!_hasSave) return string.Empty;
                return "锚点 " + _anchorCount + " 个 · 可编辑角色 " + _playableCount + " 个 · 当前显示 " + Rows.Count + " 行";
            }
        }

        /// <summary>过滤结果行。</summary>
        public string FilterText
        {
            get { return _hasSave ? ("显示 " + Rows.Count + " / " + _allRows.Count) : string.Empty; }
        }

        /// <summary>存档信息（文件 / 大小 / 锚点）。</summary>
        public string SaveInfoText
        {
            get
            {
                if (!_hasSave || _save == null) return string.Empty;
                return "文件 " + SaveFileName + " · " + _save.Size + " 字节 · 锚点 " + _anchorCount + " 个";
            }
        }

        /// <summary>搜索框文本（名字 / ID）。</summary>
        public string SearchText
        {
            get { return _searchText; }
            set
            {
                if (SetField(ref _searchText, value ?? string.Empty))
                {
                    ApplyFilter();
                    EnsureSelectionVisible();
                    NotifyAll();
                }
            }
        }

        /// <summary>「仅可编辑角色」筛选。</summary>
        public bool OnlyPlayable
        {
            get { return _onlyPlayable; }
            set
            {
                if (SetField(ref _onlyPlayable, value))
                {
                    ApplyFilter();
                    EnsureSelectionVisible();
                    NotifyAll();
                }
            }
        }

        /// <summary>当前选中行（界面设置 DataGrid.SelectedItem 时同步它）。</summary>
        public SaveUnitRow SelectedRow
        {
            get { return _selected; }
            set
            {
                if (ReferenceEquals(_selected, value)) return;
                _selected = value;
                RefreshSlots();
                RaisePropertyChanged(string.Empty);
            }
        }

        public bool HasSelection { get { return SelectedRow != null && SelectedUnit != null; } }

        /// <summary>金钱输入框文本（原始十进制，不带千分位，方便编辑）。</summary>
        public string MoneyText { get { return _save == null ? string.Empty : _save.Money.ToString(); } }

        /// <summary>关卡号输入框文本。</summary>
        public string LevelText { get { return _save == null ? string.Empty : _save.Level.ToString(); } }

        /// <summary>关卡号 → 地图名（空槽显示「（空槽）」）。</summary>
        public string LevelNameText
        {
            get
            {
                if (_save == null) return "—";
                string name = NamesData.LevelName(_save.Level);
                return string.IsNullOrEmpty(name) ? "（空槽）" : name;
            }
        }

        /// <summary>角色标题条：名字 + 队别 + 类型 + 等级（草图 §2.1）。</summary>
        public string SelectedTitleText
        {
            get
            {
                if (SelectedRow == null || SelectedUnit == null) return "（未选中角色）";
                return SelectedRow.NameText + "   [" + SelectedRow.TeamLabel + "]   类型 " + SelectedUnit.Id +
                       " · Lv" + SelectedUnit.Level;
            }
        }

        /// <summary>「装备 +N」chip：前 3 个槽（武器/衣服/帽子）的攻击缓存之和（对应 <c>FUN_00408540</c> 只循环 3 槽）。</summary>
        public string AtkBonusText { get { return _save == null ? string.Empty : "装备 +" + SumSlotCache(SaveLayout.CacheAtkDelta); } }

        /// <summary>「装备 +N」chip：前 3 槽的防御缓存之和。</summary>
        public string DefBonusText { get { return _save == null ? string.Empty : "装备 +" + SumSlotCache(SaveLayout.CacheDefDelta); } }

        /// <summary>装备加成汇总（右列槽位卡底部一行）。</summary>
        public string EquipBonusSummaryText
        {
            get
            {
                int atk, def, agi, crit, move;
                GetEquipBonus(out atk, out def, out agi, out crit, out move);
                return "面板加成：攻 +" + atk + " · 防 +" + def +
                       " ｜ GOODS 现值合计：敏 " + SignedText(agi) + " · 必杀 " + SignedText(crit) + " · 移 " + SignedText(move);
            }
        }

        /// <summary>隐藏技状态条文字（旧 <c>ui.c</c> L427–439 的三态：无标志块 / 已全部领悟 / 标志串）。</summary>
        public string HiddenStatusText
        {
            get
            {
                if (!_hasSave) return "隐藏技：—";
                ShUnit u = SelectedUnit;
                if (u == null) return "隐藏技：（未选中角色）";
                if (_human == null) return "隐藏技：（找不到 HUMAN.HUM）";
                if (u.Id > 17) return "隐藏技：（NPC / 杂兵没有隐藏技）";
                int hidN;
                try { hidN = _human.SkillHiddenCount(u.Id); }
                catch (Exception) { return "隐藏技：（职业记录无效）"; }
                if (hidN <= 0) return "隐藏技：（该职业没有隐藏技）";
                byte[] bits;
                if (!_save.TryGetHiddenSkillFlags(SelectedRow.UnitIndex, _human, out bits))
                    return "隐藏技：（读取技能标志失败）";
                if (bits.Length != hidN) return "隐藏技：（职业技能表与存档不匹配）";
                bool any = false;
                for (int i = 0; i < bits.Length; i++) { if (bits[i] != 0) { any = true; break; } }
                if (!any) return "隐藏技：已全部领悟（" + hidN + " 段）";
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < bits.Length; i++) sb.Append(bits[i] == 0 ? '0' : '1');
                return "隐藏技：" + sb + "（0=已领悟 1=未领悟，共 " + hidN + " 段）";
            }
        }

        /// <summary>能否解锁隐藏技（HUMAN 有隐藏技，且当前还有未领悟标志）。</summary>
        public bool CanUnlockHidden
        {
            get
            {
                if (!_hasSave || SelectedUnit == null || _human == null) return false;
                ShUnit u = SelectedUnit;
                if (u.Id > 17) return false;
                try { if (_human.SkillHiddenCount(u.Id) <= 0) return false; }
                catch (Exception) { return false; }
                byte[] bits;
                if (!_save.TryGetHiddenSkillFlags(SelectedRow.UnitIndex, _human, out bits)) return false;
                for (int i = 0; i < bits.Length; i++) { if (bits[i] != 0) return true; }
                return false;
            }
        }

        // ---------------------------------------------------------------- 载入 / 空状态

        /// <summary>载入存档（失败时把页面切到空/错误状态，不抛异常）。</summary>
        public bool Load(string path, ShGoods goods, ShHuman human, out string error)
        {
            return LoadInternal(path, goods, human, -1, out error);
        }

        /// <summary>没有游戏目录时的空状态。</summary>
        public void SetNoDirectory()
        {
            _goods = null;
            _human = null;
            SetEmptyState("未选择游戏目录",
                "请在工具条选择《水浒传之梁山好汉》游戏目录（含 Data / Map / Save 的文件夹）。\r\n" +
                "选好后本页会自动读取 Save\\*.sav。");
        }

        /// <summary>目录里没有存档文件时的空状态。</summary>
        public void SetNoSaveFile(string saveDirectory)
        {
            string where = string.IsNullOrEmpty(saveDirectory) ? "游戏目录\\Save" : saveDirectory;
            SetEmptyState("目录里没有存档",
                "在 " + where + " 下没有找到 *.sav。\r\n" +
                "把游戏存档（如 save0.sav）放进该目录后点「重载存档」。");
        }

        /// <summary>任意错误 → 空状态。</summary>
        public void SetError(string title, string message)
        {
            SetEmptyState(title, message);
        }

        private bool LoadInternal(string path, ShGoods goods, ShHuman human, int keepUnitIndex, out string error)
        {
            error = null;
            _goods = goods;
            _human = human;

            if (string.IsNullOrEmpty(path))
            {
                SetNoSaveFile(string.Empty);
                error = "没有指定存档文件";
                return false;
            }

            ShSave s;
            int rc = ShSave.Load(path, out s);
            if (rc != ShErr.Ok)
            {
                SetEmptyState("存档读取失败", "无法读取：" + path + "\r\n" + SaveErrorText(rc));
                error = SaveErrorText(rc);
                return false;
            }

            _save = s;
            _path = string.IsNullOrEmpty(s.SourcePath) ? path : s.SourcePath;
            _original = (byte[])s.Data.Clone();
            _origMoney = s.Money;
            _origLevel = s.Level;
            CaptureSnapshots();

            _hasSave = true;
            _emptyTitle = string.Empty;
            _emptyMessage = string.Empty;

            _anchorCount = s.Count;
            _playableCount = 0;
            for (int i = 0; i < s.Count; i++) { if (s.Units[i].IsPlayable) _playableCount++; }

            BuildRows();
            ApplyFilter();

            SaveUnitRow chosen = null;
            if (keepUnitIndex >= 0)
            {
                for (int i = 0; i < _allRows.Count; i++)
                {
                    if (_allRows[i].UnitIndex == keepUnitIndex) { chosen = _allRows[i]; break; }
                }
            }
            if (chosen == null)
            {
                for (int i = 0; i < Rows.Count; i++) { if (Rows[i].IsPlayable) { chosen = Rows[i]; break; } }
            }
            if (chosen == null && Rows.Count > 0) chosen = Rows[0];
            SelectedRow = chosen;

            RefreshSlots();
            RecomputeDirty();
            NotifyAll();
            return true;
        }

        private void SetEmptyState(string title, string message)
        {
            _save = null;
            _original = null;
            _origMoney = 0;
            _origLevel = 0;
            _snaps.Clear();
            _allRows.Clear();
            Rows.Clear();
            _selected = null;
            _hasSave = false;
            _isDirty = false;
            _changeCount = 0;
            _changeLines.Clear();
            _anchorCount = 0;
            _playableCount = 0;
            _emptyTitle = string.IsNullOrEmpty(title) ? "存档不可用" : title;
            _emptyMessage = message ?? string.Empty;
            RefreshSlots();
            NotifyAll();
        }

        private void CaptureSnapshots()
        {
            _snaps.Clear();
            for (int i = 0; i < _save.Units.Count; i++)
            {
                ShUnit u = _save.Units[i];
                byte[] hiddenBits = null;
                if (_human != null) _save.TryGetHiddenSkillFlags(i, _human, out hiddenBits);
                _snaps.Add(new UnitSnap
                {
                    Anchor = u.Anchor,
                    Id = u.Id,
                    Team = u.Team,
                    F = (int[])u.F.Clone(),
                    Slots = (byte[])u.Slots.Clone(),
                    HiddenBits = hiddenBits
                });
            }
        }

        private void BuildRows()
        {
            _allRows.Clear();
            for (int i = 0; i < _save.Units.Count; i++)
            {
                _allRows.Add(new SaveUnitRow { UnitIndex = i, Index = i + 1, Unit = _save.Units[i] });
            }
        }

        private void ApplyFilter()
        {
            Rows.Clear();
            string q = (_searchText ?? string.Empty).Trim();
            for (int i = 0; i < _allRows.Count; i++)
            {
                SaveUnitRow row = _allRows[i];
                if (_onlyPlayable && !row.IsPlayable) continue;
                if (q.Length > 0)
                {
                    bool hit = row.NameText.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!hit)
                    {
                        int id;
                        if (int.TryParse(q, out id) && id == row.Id) hit = true;
                    }
                    if (!hit) continue;
                }
                Rows.Add(row);
            }
            RaisePropertyChanged("FilterText");
            RaisePropertyChanged("CountsText");
        }

        /// <summary>过滤后如果选中行被隐藏，自动选第一行（避免右列显示已不在列表里的角色）。</summary>
        private void EnsureSelectionVisible()
        {
            if (SelectedRow == null) { SelectedRow = Rows.Count > 0 ? Rows[0] : null; return; }
            for (int i = 0; i < Rows.Count; i++)
            {
                if (ReferenceEquals(Rows[i], SelectedRow)) return;
            }
            SelectedRow = Rows.Count > 0 ? Rows[0] : null;
        }

        /// <summary>刷新右列 7 个槽的显示（选中角色 / 道具表变化后调用）。</summary>
        public void RefreshSlots()
        {
            ShUnit u = SelectedUnit;
            for (int k = 0; k < SlotCount; k++)
            {
                int item = (u == null) ? 0 : u.Slots[k];
                int atk = (u == null) ? 0 : SlotCacheRaw(k, SaveLayout.CacheAtkDelta);
                int def = (u == null) ? 0 : SlotCacheRaw(k, SaveLayout.CacheDefDelta);
                string main;
                string tip;
                if (item == 0)
                {
                    main = "（空）";
                    tip = SlotName(k) + "：（空）\r\n点此选择道具";
                }
                else
                {
                    string nm = ItemName(item);
                    main = "[" + item + "] " + (string.IsNullOrEmpty(nm) ? "?" : nm);
                    tip = SlotName(k) + "：" + main + "\r\n装备缓存：攻 +" + atk + " · 防 +" + def;
                }
                Slots[k].Update(k, SlotName(k), item, main,
                    item == 0 ? string.Empty : "攻+" + atk + " 防+" + def, tip);
            }
        }

        // ---------------------------------------------------------------- 字段编辑

        /// <summary>字段当前值（界面刷新输入框时用）。</summary>
        public string GetFieldText(ShField f)
        {
            ShUnit u = SelectedUnit;
            return u == null ? string.Empty : u[f].ToString();
        }

        /// <summary>
        /// 校验并写入一个字段（范围见 <see cref="SaveFields.Max"/>；组合约束「当前 ≤ 上限」由 Core 的
        /// <see cref="ShSave.SetField"/> 拒绝）。成功后才改内存；失败返回 false 且 error 为行内提示。
        /// </summary>
        public bool SetField(ShField f, string text, out string error)
        {
            error = null;
            if (_save == null) { error = "没有打开的存档"; return false; }
            if (SelectedRow == null || SelectedUnit == null) { error = "没有选中的角色"; return false; }

            int v;
            string t = (text ?? string.Empty).Trim();
            if (!int.TryParse(t, out v)) { error = "不是有效整数：" + (text ?? string.Empty); return false; }

            int max = SaveFields.Max(f);
            int min = (f == ShField.Level) ? 1 : 0;
            if (v < min || v > max)
            {
                error = SaveFields.Label(f) + " 允许范围 " + min + ".." + max;
                return false;
            }

            int idx = SelectedRow.UnitIndex;
            int rc = _save.SetField(idx, f, v);
            if (rc == ShErr.OutOfRange) { error = "超出允许范围（" + min + ".." + max + "）"; return false; }
            if (rc == -3) { error = "会破坏「当前 ≤ 上限」：生命/气力的当前值不能大于上限"; return false; }
            if (rc != ShErr.Ok) { error = "写入失败（rc=" + rc + "）"; return false; }

            // 改回原值：把该字段（以及「移动」顺带写的派生字节）恢复成载入时快照，
            // 这样「值改回去 = 脏标记自动变干净」严格成立（草图 §1.6）。
            UnitSnap sn = _snaps[idx];
            if (v == sn.F[(int)f]) RestoreFieldBytes(idx, f);

            ShUnit u = _save.Units[idx];
            if (!ReferenceEquals(SelectedRow.Unit, u)) SelectedRow.Unit = u;
            SelectedRow.Refresh();
            RefreshSlots();
            RecomputeDirty();
            NotifyAll();
            return true;
        }

        /// <summary>把某字段涉及的字节从载入快照还原（含移动的 rel+36 / rel+76）。</summary>
        private void RestoreFieldBytes(int unitIndex, ShField f)
        {
            if (_save == null || _original == null) return;
            if (unitIndex < 0 || unitIndex >= _save.Units.Count || unitIndex >= _snaps.Count) return;

            ShUnit u = _save.Units[unitIndex];
            UnitSnap sn = _snaps[unitIndex];
            int rel = SaveFields.Offset(f);
            CopyFromOriginal(sn.Anchor + rel, u.Anchor + rel, 2);
            u.F[(int)f] = sn.F[(int)f];

            if (f == ShField.Move)
            {
                CopyFromOriginal(sn.Anchor + SaveLayout.MoveBonusRel, u.Anchor + SaveLayout.MoveBonusRel, 2);
                CopyFromOriginal(sn.Anchor + SaveLayout.MoveLeftRel, u.Anchor + SaveLayout.MoveLeftRel, 2);
            }
        }

        private void CopyFromOriginal(int originalOffset, int targetOffset, int length)
        {
            if (_save == null || _original == null) return;
            if (originalOffset < 0 || originalOffset + length > _original.Length) return;
            if (targetOffset < 0 || targetOffset + length > _save.Data.Length) return;
            Buffer.BlockCopy(_original, originalOffset, _save.Data, targetOffset, length);
        }

        /// <summary>写金钱（u32）。失败返回 false + 行内提示。</summary>
        public bool SetMoney(string text, out string error)
        {
            error = null;
            if (_save == null) { error = "没有打开的存档"; return false; }
            uint v;
            string t = (text ?? string.Empty).Trim();
            if (!uint.TryParse(t, out v))
            {
                error = "金钱必须是 0..4294967295 的整数";
                return false;
            }
            if (_save.SetMoney(v) != ShErr.Ok) { error = "写入金钱失败（存档长度不足？）"; return false; }
            RecomputeDirty();
            NotifyAll();
            return true;
        }

        /// <summary>写当前关卡号（存档头 u16 @ 13）。允许 0..75；空槽关卡号给提示但不阻断。</summary>
        public bool SetLevel(string text, out string error)
        {
            error = null;
            if (_save == null) { error = "没有打开的存档"; return false; }
            int v;
            if (!int.TryParse((text ?? string.Empty).Trim(), out v))
            {
                error = "关卡号必须是整数";
                return false;
            }
            if (v < 0 || v >= NamesData.LevelSlotCount)
            {
                error = "关卡号范围 0.." + (NamesData.LevelSlotCount - 1);
                return false;
            }
            if (_save.Data == null || SaveLayout.LevelOffset + 2 > _save.Data.Length)
            {
                error = "存档长度异常，无法写关卡号";
                return false;
            }
            ByteUtil.SetU16(_save.Data, SaveLayout.LevelOffset, v);
            _save.Level = v;
            RecomputeDirty();
            NotifyAll();
            return true;
        }

        // ---------------------------------------------------------------- 装备槽 / 加成

        /// <summary>槽名：武器槽 / 衣服槽 / 帽子槽 / 物品1..4。</summary>
        public static string SlotName(int slot)
        {
            switch (slot)
            {
                case 0: return "武器槽";
                case 1: return "衣服槽";
                case 2: return "帽子槽";
                default: return "物品" + (slot - 2);
            }
        }

        /// <summary>槽内道具 id（0 = 空）。</summary>
        public int GetSlotItem(int slot)
        {
            ShUnit u = SelectedUnit;
            if (u == null || slot < 0 || slot >= SlotCount) return 0;
            return u.Slots[slot];
        }

        /// <summary>槽内道具显示文本：<c>[113] 一字巾</c> / <c>（空）</c>。</summary>
        public string GetSlotItemText(int slot)
        {
            int id = GetSlotItem(slot);
            if (id == 0) return "（空）";
            string nm = ItemName(id);
            return "[" + id + "] " + (string.IsNullOrEmpty(nm) ? "?" : nm);
        }

        /// <summary>读槽内某个缓存（<paramref name="which"/> = <see cref="SaveLayout.CacheAtk"/> / <see cref="SaveLayout.CacheDef"/>）。</summary>
        public int GetSlotCache(int slot, int which)
        {
            if (_save == null || SelectedUnit == null) return 0;
            int idx = SelectedRow.UnitIndex;
            return _save.SlotCacheGet(idx, slot, which);
        }

        /// <summary>读槽内 4 个缓存（顺序 = GOODS +76/+82/+84/+90，即槽内 +2/+4/+6/+8）。</summary>
        public int[] GetSlotCache4(int slot)
        {
            var r = new int[4];
            if (_save == null || SelectedUnit == null) return r;
            int[] deltas = { SaveLayout.CacheAtkDelta, 4, SaveLayout.CacheDefDelta, 8 };
            for (int k = 0; k < 4; k++) r[k] = SlotCacheRaw(slot, deltas[k]);
            return r;
        }

        /// <summary>
        /// 设置一个槽的道具 id（0 = 清空）。道具 id 变化时按 GOODS 自动重填 4 个装备缓存
        /// （与旧 CLI <c>-slot</c> / 旧 <c>FUN_004093F0</c>「只在 id 变化时填」一致）。
        /// </summary>
        public bool SetSlotItem(int slot, int itemId, out string note, out string error)
        {
            note = null;
            error = null;
            if (_save == null || SelectedUnit == null) { error = "没有选中的角色"; return false; }
            if (slot < 0 || slot >= SlotCount) { error = "槽号应为 0..6"; return false; }
            if (itemId < 0 || itemId > ShGoods.Max) { error = "道具 id 应为 0.." + ShGoods.Max + "（0=清空）"; return false; }

            int idx = SelectedRow.UnitIndex;
            int old = GetSlotItem(slot);
            if (old == itemId) { note = "槽未变化（" + GetSlotItemText(slot) + "）"; return true; }

            int rc = _save.SetSlot(idx, slot, itemId);
            if (rc != ShErr.Ok) { error = "写入槽失败（rc=" + rc + "）"; return false; }

            if (itemId != 0 && _goods != null)
            {
                int[] c4 = new int[4];
                for (int k = 0; k < 4; k++) c4[k] = _goods.GetU16(itemId, SaveLayout.SlotCacheGoodsOffsets[k]);
                _save.SlotCacheSet4(idx, slot, c4);
                note = SlotName(slot) + "：" + ItemText(old) + " → " + ItemText(itemId) +
                       "\r\n装备加成已按 GOODS 重填：攻击 +" + c4[0] + " · 防御 +" + c4[2];
            }
            else if (itemId == 0)
            {
                _save.SlotCacheSet4(idx, slot, new int[] { 0, 0, 0, 0 });
                note = SlotName(slot) + "：" + ItemText(old) + " → （清空），装备缓存已清零";
            }
            else
            {
                _save.SlotCacheSet4(idx, slot, new int[] { 0, 0, 0, 0 });
                note = SlotName(slot) + "：" + ItemText(old) + " → " + ItemText(itemId) +
                       "\r\n找不到 GOODS.DAB，装备缓存已清零（可在「装备加成」里手填）";
            }

            SelectedRow.Unit = _save.Units[idx];
            SelectedRow.Refresh();
            RefreshSlots();
            RecomputeDirty();
            NotifyAll();
            return true;
        }

        /// <summary>道具显示文本（含 id）。goods 缺失时只给 id。</summary>
        private string ItemText(int itemId)
        {
            if (itemId == 0) return "（空）";
            string nm = ItemName(itemId);
            return string.IsNullOrEmpty(nm) ? ("[" + itemId + "]") : ("[" + itemId + "] " + nm);
        }

        /// <summary>道具名；GOODS 缺失返回空串（界面退化成只显示 id）。</summary>
        private string ItemName(int itemId)
        {
            if (_goods == null || itemId <= 0) return string.Empty;
            try { return _goods.ItemName(itemId) ?? string.Empty; }
            catch (Exception) { return string.Empty; }
        }

        /// <summary>读槽内相对偏移的 u16（含未枚举的 +4 / +8 缓存）。</summary>
        private int SlotCacheRaw(int slot, int delta)
        {
            ShUnit u = SelectedUnit;
            if (_save == null || u == null || _save.Data == null) return 0;
            int off = u.Anchor + SaveLayout.SlotBase + slot * SaveLayout.SlotStride + delta;
            if (off < 0 || off + 2 > _save.Data.Length) return 0;
            return ByteUtil.U16(_save.Data, off);
        }

        /// <summary>
        /// 前 3 个装备槽的某个缓存之和（面板加成口径：游戏重算只循环 3 槽）。
        /// 空槽的缓存<b>不参与</b>面板计算（旧 CLI <c>-cache</c> 的原话：「该槽是空的，缓存不参与面板计算」），
        /// 因此数据里残留的垃圾值不会显示成加成。
        /// </summary>
        private int SumSlotCache(int delta)
        {
            if (_save == null || SelectedUnit == null) return 0;
            ShUnit u = SelectedUnit;
            int sum = 0;
            for (int k = 0; k < 3; k++)
            {
                if (u.Slots[k] == 0) continue;
                sum += SlotCacheRaw(k, delta);
            }
            return sum;
        }

        /// <summary>
        /// 装备加成汇总：攻/防取「前 3 槽缓存之和」（面板值口径）；敏/必杀/移取 7 个槽的 GOODS 现值之和
        /// （游戏运行期按装备模板直算，缓存只覆盖攻防两项）。
        /// </summary>
        public void GetEquipBonus(out int atk, out int def, out int agi, out int crit, out int move)
        {
            atk = SumSlotCache(SaveLayout.CacheAtkDelta);
            def = SumSlotCache(SaveLayout.CacheDefDelta);
            agi = 0; crit = 0; move = 0;
            ShUnit u = SelectedUnit;
            if (u == null || _goods == null) return;
            for (int k = 0; k < SlotCount; k++)
            {
                int item = u.Slots[k];
                if (item == 0) continue;
                agi += Signed16(_goods.Get(item, GoodsField.Agi));
                crit += Signed16(_goods.Get(item, GoodsField.Crit));
                move += _goods.Get(item, GoodsField.Move);
            }
        }

        /// <summary>写一个槽的攻击/防御缓存（装备加成子窗「应用」用）。</summary>
        public bool SetSlotCaches(int slot, int atk, int def, out string error)
        {
            error = null;
            if (_save == null || SelectedUnit == null) { error = "没有选中的角色"; return false; }
            if (slot < 0 || slot >= SlotCount) { error = "槽号应为 0..6"; return false; }
            if (atk < 0 || atk > 65535 || def < 0 || def > 65535)
            {
                error = "装备缓存范围 0..65535";
                return false;
            }
            int idx = SelectedRow.UnitIndex;
            int rc1 = _save.SlotCacheSet(idx, slot, SaveLayout.CacheAtk, atk);
            int rc2 = _save.SlotCacheSet(idx, slot, SaveLayout.CacheDef, def);
            if (rc1 != ShErr.Ok || rc2 != ShErr.Ok) { error = "写入装备缓存失败（rc=" + rc1 + "/" + rc2 + "）"; return false; }
            RefreshSlots();
            RecomputeDirty();
            NotifyAll();
            return true;
        }

        /// <summary>按当前 GOODS.DAB 重填全部非空槽的 4 个装备缓存（装备加成子窗「按 GOODS 重填」）。</summary>
        public bool RefillCachesFromGoods(out string message, out string error)
        {
            message = null;
            error = null;
            if (_goods == null) { error = "找不到 GOODS.DAB，无法按 GOODS 重填缓存"; return false; }
            if (_save == null || SelectedUnit == null) { error = "没有选中的角色"; return false; }

            int idx = SelectedRow.UnitIndex;
            int n = 0;
            for (int slot = 0; slot < SlotCount; slot++)
            {
                int item = SelectedUnit.Slots[slot];
                if (item == 0) continue;
                int[] c4 = new int[4];
                for (int k = 0; k < 4; k++) c4[k] = _goods.GetU16(item, SaveLayout.SlotCacheGoodsOffsets[k]);
                _save.SlotCacheSet4(idx, slot, c4);
                n++;
            }
            if (n == 0) { error = "7 个装备槽都是空的，没有可重填的缓存"; return false; }

            message = "已按 GOODS 重填 " + n + " 个槽的装备加成缓存（槽内 +2/+4/+6/+8）。";
            RefreshSlots();
            RecomputeDirty();
            NotifyAll();
            return true;
        }

        // ---------------------------------------------------------------- 隐藏技 / 重置

        /// <summary>解锁该角色的隐藏必杀技（清零标志块；Core <see cref="ShSave.UnlockHidden"/>）。</summary>
        public bool UnlockHidden(out string message, out string error)
        {
            message = null;
            error = null;
            if (_save == null || SelectedUnit == null) { error = "没有选中的角色"; return false; }
            if (_human == null) { error = "找不到 HUMAN.HUM，无法确定该职业的隐藏技条数"; return false; }
            ShUnit u = SelectedUnit;
            if (u.Id > 17) { error = "NPC / 杂兵没有隐藏技纪录"; return false; }

            int hidN;
            try { hidN = _human.SkillHiddenCount(u.Id); }
            catch (Exception) { hidN = 0; }
            if (hidN <= 0) { error = "该职业的技能表里没有隐藏技（HUMAN.HUM 记录 " + u.Id + "）"; return false; }

            byte[] bits;
            if (!_save.TryGetHiddenSkillFlags(SelectedRow.UnitIndex, _human, out bits))
            {
                error = "读不到该角色的技能标志（存档记录与职业技能表不匹配）";
                return false;
            }
            bool any = false;
            for (int i = 0; i < bits.Length; i++) { if (bits[i] != 0) { any = true; break; } }
            if (!any) { error = "该角色的隐藏技已经全部领悟，无需解锁"; return false; }

            int n = _save.UnlockHidden(SelectedRow.UnitIndex, _human);
            if (n <= 0) { error = "未找到可清零的隐藏技标志（存档记录与职业技能表不匹配）"; return false; }

            RescanHidden(u);
            SelectedRow.Refresh();
            RecomputeDirty();
            NotifyAll();
            message = "已解锁 " + SelectedRow.NameAndId + " 的隐藏技：清零 " + n +
                      " 个技能标志（该职业隐藏技共 " + hidN + " 段）";
            return true;
        }

        /// <summary>把选中角色的全部字段 / 槽位 / 隐藏技标志恢复成载入时的值（= 撤销该角色的所有编辑）。</summary>
        public bool ResetSelectedUnit(out string message, out string error)
        {
            message = null;
            error = null;
            if (_save == null || SelectedRow == null || SelectedUnit == null) { error = "没有选中的角色"; return false; }

            int idx = SelectedRow.UnitIndex;
            ShUnit u = _save.Units[idx];
            UnitSnap sn = _snaps[idx];

            for (int i = 0; i < SaveFields.FieldCount; i++)
            {
                ShField f = (ShField)i;
                if (f == ShField.Id) continue;
                if (u[f] == sn.F[i]) continue;
                int rc = _save.SetFieldRaw(idx, f, sn.F[i]);
                if (rc != ShErr.Ok) { error = "重置字段 " + SaveFields.Label(f) + " 失败（rc=" + rc + "）"; return false; }
                RestoreFieldBytes(idx, f);
            }

            // 槽区 7×10 B 整段还原（同时还原道具 id 与 4 个缓存），再回读 u.Slots。
            int len = SaveLayout.SlotCount * SaveLayout.SlotStride;
            int off0 = u.Anchor + SaveLayout.SlotBase;
            int o0 = sn.Anchor + SaveLayout.SlotBase;
            if (off0 >= 0 && off0 + len <= _save.Data.Length && o0 >= 0 && o0 + len <= _original.Length)
            {
                Buffer.BlockCopy(_original, o0, _save.Data, off0, len);
                for (int k = 0; k < SlotCount; k++)
                {
                    u.Slots[k] = _save.Data[off0 + k * SaveLayout.SlotStride];
                }
            }

            // 隐藏技标志块：搜索窗口整段还原后重扫。
            int hlen = SaveLayout.HiddenSearchTo - SaveLayout.HiddenSearchFrom;
            int hf = u.Anchor + SaveLayout.HiddenSearchFrom;
            int ohf = sn.Anchor + SaveLayout.HiddenSearchFrom;
            if (hf >= 0 && hf + hlen <= _save.Data.Length && ohf >= 0 && ohf + hlen <= _original.Length)
            {
                Buffer.BlockCopy(_original, ohf, _save.Data, hf, hlen);
            }
            RescanHidden(u);

            SelectedRow.Unit = u;
            SelectedRow.Refresh();
            RefreshSlots();
            RecomputeDirty();
            NotifyAll();
            message = "已把 " + SelectedRow.NameAndId + " 的全部字段恢复为载入时的值（未写入磁盘）";
            return true;
        }

        /// <summary>按 Core 同一套判定重新扫描隐藏技标志块（解锁/重置后刷新 <see cref="ShUnit.Hidden"/> 用）。</summary>
        private void RescanHidden(ShUnit u)
        {
            if (u == null || _save == null || _save.Data == null) return;
            byte[] d = _save.Data;
            int from = u.Anchor + SaveLayout.HiddenSearchFrom;
            int to = u.Anchor + SaveLayout.HiddenSearchTo;
            if (to > d.Length) to = d.Length;
            Array.Clear(u.Hidden, 0, u.Hidden.Length);
            u.HiddenLen = 0;
            for (int i = from; i + 4 <= to; i++)
            {
                if (d[i] != 0x3C || d[i + 1] != 0x00) continue;
                int end = i;
                int start = end;
                while (start > u.Anchor && (end - start) < SaveLayout.HiddenMax && d[start - 1] <= 1) start--;
                int cnt = end - start;
                if (cnt <= 0) return;
                u.HiddenLen = cnt;
                Array.Copy(d, start, u.Hidden, 0, cnt);
                return;
            }
        }

        // ---------------------------------------------------------------- 脏标记 / 变更清单

        /// <summary>重新计算脏标记与变更清单（任何编辑之后都要调）。</summary>
        private void RecomputeDirty()
        {
            bool dirty = false;
            if (_hasSave && _save != null && _save.Data != null && _original != null)
            {
                dirty = !BytesEqual(_original, _save.Data);
            }
            _isDirty = dirty;
            if (dirty) BuildChangeLinesInternal();
            else _changeLines.Clear();
            _changeCount = _changeLines.Count;
        }

        /// <summary>变更清单（干跑预览用；每行形如「王進(id 1) 等级 3 → 4」）。</summary>
        public List<string> BuildChangeLines()
        {
            return new List<string>(_changeLines);
        }

        private void BuildChangeLinesInternal()
        {
            _changeLines.Clear();
            if (_save == null || _original == null) return;

            if (_save.Money != _origMoney)
            {
                _changeLines.Add("金钱 " + _origMoney + " → " + _save.Money);
            }
            if (_save.Level != _origLevel)
            {
                _changeLines.Add("关卡 " + LevelDescript(_origLevel) + " → " + LevelDescript(_save.Level));
            }

            int n = Math.Min(_save.Units.Count, _snaps.Count);
            for (int i = 0; i < n; i++)
            {
                ShUnit u = _save.Units[i];
                UnitSnap sn = _snaps[i];
                string who = RowName(i) + "(id " + u.Id + ")";

                for (int fi = 0; fi < SaveFields.FieldCount; fi++)
                {
                    ShField f = (ShField)fi;
                    if (f == ShField.Id) continue;
                    if (u[f] == sn.F[fi]) continue;
                    _changeLines.Add(who + " " + SaveFields.Label(f) + " " + sn.F[fi] + " → " + u[f]);
                }

                for (int slot = 0; slot < SlotCount; slot++)
                {
                    if (u.Slots[slot] == sn.Slots[slot]) continue;
                    _changeLines.Add(who + " " + SlotName(slot) + " " +
                                     ItemText(sn.Slots[slot]) + " → " + ItemText(u.Slots[slot]));
                }

                int[] deltas = { SaveLayout.CacheAtkDelta, 4, SaveLayout.CacheDefDelta, 8 };
                string[] labels = { "攻击缓存", "缓存(+4)", "防御缓存", "缓存(+8)" };
                for (int slot = 0; slot < SlotCount; slot++)
                {
                    for (int ck = 0; ck < 4; ck++)
                    {
                        int ov = SlotCacheRawOf(sn.Anchor, slot, deltas[ck], _original);
                        int nv = SlotCacheRawOf(u.Anchor, slot, deltas[ck], _save.Data);
                        if (ov == nv) continue;
                        _changeLines.Add(who + " " + SlotName(slot) + " " + labels[ck] + " " + ov + " → " + nv);
                    }
                }

                byte[] currentHiddenBits = null;
                if (_human != null) _save.TryGetHiddenSkillFlags(i, _human, out currentHiddenBits);
                if (!BytesEqual(sn.HiddenBits, currentHiddenBits))
                {
                    _changeLines.Add(who + " 隐藏技 " + HiddenBitsText(sn.HiddenBits) +
                                     " → " + HiddenBitsText(currentHiddenBits));
                }
            }
        }

        private static int SlotCacheRawOf(int anchor, int slot, int delta, byte[] data)
        {
            if (data == null) return 0;
            int off = anchor + SaveLayout.SlotBase + slot * SaveLayout.SlotStride + delta;
            if (off < 0 || off + 2 > data.Length) return 0;
            return ByteUtil.U16(data, off);
        }

        private string RowName(int unitIndex)
        {
            if (unitIndex >= 0 && unitIndex < _allRows.Count) return _allRows[unitIndex].NameText;
            if (_save != null && unitIndex >= 0 && unitIndex < _save.Units.Count) return _save.Units[unitIndex].Name;
            return "?";
        }

        private static string LevelDescript(int level)
        {
            string nm = NamesData.LevelName(level);
            return level + (string.IsNullOrEmpty(nm) ? "（空槽）" : "(" + nm + ")");
        }

        private static string HiddenBitsText(byte[] bits)
        {
            if (bits == null) return "（无隐藏技数据）";
            if (bits.Length == 0) return "（无隐藏技）";
            bool any = false;
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < bits.Length; i++)
            {
                if (bits[i] != 0) any = true;
                sb.Append(bits[i] == 0 ? '0' : '1');
            }
            return any ? sb.ToString() : "全解锁";
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }

        // ---------------------------------------------------------------- 写盘 / 恢复

        /// <summary>
        /// 写入存档：只读检查 → Core <see cref="ShSave.Write"/>（备份 → 原子写 → 重读校验）→
        /// 校验失败自动用备份回滚 → 写成功后重新载入（脏标记清零）。
        /// </summary>
        public bool WriteToDisk(out string message, out string error)
        {
            message = null;
            error = null;
            if (_save == null || string.IsNullOrEmpty(_path)) { error = "没有打开的存档"; return false; }
            if (!_isDirty) { error = "没有需要写入的修改"; return false; }

            string target = _path;
            try
            {
                if (File.Exists(target))
                {
                    FileAttributes attr = File.GetAttributes(target);
                    if ((attr & FileAttributes.ReadOnly) != 0)
                    {
                        error = "目标存档是只读的，已中止（未改动任何文件）：\r\n" + target +
                                "\r\n请先去掉只读属性再写入（与旧 CLI 行为一致）。";
                        return false;
                    }
                }
            }
            catch (Exception ex)
            {
                error = "检查目标文件失败，已中止：" + ex.Message;
                return false;
            }

            int rc;
            try
            {
                rc = _save.Write(target);
            }
            catch (Exception ex)
            {
                error = "写入异常（未确认磁盘状态，请用备份核对）：" + ex.Message;
                return false;
            }

            if (rc != ShErr.Ok)
            {
                string bak = _save.LastBackupPath;
                bool rolledBack = false;
                if ((rc == SaveErr.WriteVerifyLoadFailed || rc == SaveErr.WriteVerifyMismatch) &&
                    !string.IsNullOrEmpty(bak) && File.Exists(bak))
                {
                    try
                    {
                        FileIo.WriteAtomic(target, File.ReadAllBytes(bak));
                        rolledBack = true;
                    }
                    catch (Exception) { /* 回滚失败在下面提示 */ }
                }

                error = WriteErrorText(rc);
                if (!string.IsNullOrEmpty(bak)) error += "\r\n备份：" + bak;
                if (rolledBack) error += "\r\n已自动用备份回滚目标文件；内存中的修改仍保留，修正后可重试写入。";
                else if (rc == SaveErr.WriteVerifyLoadFailed || rc == SaveErr.WriteVerifyMismatch)
                    error += "\r\n警告：自动回滚失败，请手动用上面的备份恢复。";
                return false;
            }

            string backupPath = _save.LastBackupPath;
            int keep = SelectedRow == null ? -1 : SelectedRow.UnitIndex;
            string reloadError;
            bool reloaded = LoadInternal(target, _goods, _human, keep, out reloadError);

            message = "已写入存档：" + target + "\r\n备份：" + (string.IsNullOrEmpty(backupPath) ? "（无）" : backupPath);
            if (!reloaded) message += "\r\n提示：写后重新载入失败（" + reloadError + "），请点「重载存档」。";
            return true;
        }

        /// <summary>
        /// 从备份恢复：直接用备份字节原子覆盖当前存档 → 重新载入。
        /// <para>用户口径（2026-11-27）：恢复本身就是回滚操作，**不再额外备份当前存档**；
        /// 想再回滚就再选一份更早的备份即可。</para>
        /// </summary>
        public bool RestoreFrom(string backupPath, out string message, out string error)
        {
            message = null;
            error = null;
            if (_save == null || string.IsNullOrEmpty(_path)) { error = "没有打开的存档"; return false; }
            if (string.IsNullOrEmpty(backupPath) || !File.Exists(backupPath))
            {
                error = "备份文件不存在：" + (backupPath ?? "（空）");
                return false;
            }

            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(backupPath);
            }
            catch (Exception ex)
            {
                error = "读取备份文件失败（未改动任何文件）：" + ex.Message;
                return false;
            }

            try
            {
                FileIo.WriteAtomic(_path, bytes);
            }
            catch (Exception ex)
            {
                error = "恢复失败（覆盖目标文件出错）：" + ex.Message;
                return false;
            }

            int keep = SelectedRow == null ? -1 : SelectedRow.UnitIndex;
            string reloadError;
            bool ok = LoadInternal(_path, _goods, _human, keep, out reloadError);
            message = "已从备份恢复：" + Path.GetFileName(backupPath);
            if (!ok)
            {
                error = "恢复后重新解析失败：" + reloadError;
                return false;
            }
            return true;
        }

        /// <summary>备份选择器的预览文本：解析备份并 &amp; 与当前存档（内存值）比较差异（草图 §7.4）。</summary>
        public string DescribeBackup(string backupPath)
        {
            if (string.IsNullOrEmpty(backupPath)) return "（未选择）";
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("文件：" + backupPath);
            try
            {
                var fi = new FileInfo(backupPath);
                sb.AppendLine("大小：" + fi.Length.ToString("N0") + " 字节 · 修改时间：" + fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"));
            }
            catch (Exception) { }

            ShSave b;
            int rc = ShSave.Load(backupPath, out b);
            if (rc != ShErr.Ok)
            {
                sb.AppendLine("不是有效的存档文件：" + SaveErrorText(rc));
                return sb.ToString();
            }

            int playable = 0;
            for (int i = 0; i < b.Count; i++) { if (b.Units[i].IsPlayable) playable++; }
            sb.AppendLine("金钱：" + b.Money + " · 关卡：" + LevelDescript(b.Level) + " · 锚点：" + b.Count + " 个（可编辑 " + playable + " 个）");
            if (_save == null)
            {
                sb.AppendLine("当前无打开的存档，恢复将直接覆盖目标文件。");
                return sb.ToString();
            }

            var diffs = new List<string>();
            if (b.Money != _save.Money) diffs.Add("金钱 " + _save.Money + " → " + b.Money);
            if (b.Level != _save.Level) diffs.Add("关卡 " + _save.Level + " → " + b.Level);

            int n = Math.Min(b.Units.Count, _save.Units.Count);
            ShField[] cmp = { ShField.Level, ShField.Hp, ShField.HpMax, ShField.Mp, ShField.MpMax, ShField.Atk, ShField.Def };
            for (int i = 0; i < n && diffs.Count < 40; i++)
            {
                ShUnit bu = b.Units[i];
                ShUnit cu = _save.Units[i];
                if (bu.Id != cu.Id)
                {
                    diffs.Add("第 " + (i + 1) + " 个锚点类型 id " + cu.Id + " → " + bu.Id);
                    continue;
                }
                if (!bu.IsPlayable) continue;
                string who = NamesData.CharName(bu.Id);
                for (int k = 0; k < cmp.Length; k++)
                {
                    if (bu[cmp[k]] != cu[cmp[k]])
                    {
                        diffs.Add(who + " " + SaveFields.Label(cmp[k]) + " " + cu[cmp[k]] + " → " + bu[cmp[k]]);
                    }
                }
            }
            if (diffs.Count == 0)
            {
                sb.AppendLine("与当前存档（内存值）相比：未发现差异");
            }
            else
            {
                int show = Math.Min(5, diffs.Count);
                sb.AppendLine("与当前存档（内存值）的差异（最多列 5 项）：");
                for (int i = 0; i < show; i++) sb.AppendLine("  · " + diffs[i]);
                if (diffs.Count > show) sb.AppendLine("  …等 " + diffs.Count + " 处（其余按字段逐项比较）");
            }
            return sb.ToString();
        }

        // ---------------------------------------------------------------- 错误文案

        /// <summary>存档解析错误码 → 中文说明（沿用旧 CLI 的措辞）。</summary>
        public static string SaveErrorText(int rc)
        {
            switch (rc)
            {
                case SaveErr.Open: return "打不开文件（不存在 / 路径非法 / 无权限）";
                case SaveErr.Empty: return "文件长度为 0";
                case SaveErr.NoMem: return "内存不足";
                case SaveErr.Read: return "读取失败（文件损坏或被占用）";
                case SaveErr.NotSave: return "不是本游戏的存档文件（开头不是魔数 GAM，或文件太短）";
                default: return "未知错误（rc=" + rc + "）";
            }
        }

        /// <summary>写入错误码 → 中文说明（含下一步建议）。</summary>
        public static string WriteErrorText(int rc)
        {
            switch (rc)
            {
                case ShErr.BadArg: return "写入失败：没有打开的存档或路径为空。";
                case SaveErr.WriteBackupFailed: return "写入中止：备份创建失败（未写入任何内容）。\r\n请检查 Save\\backup_save 目录的权限与磁盘空间。";
                case SaveErr.WriteFailed: return "写入失败：写临时文件 / 覆盖目标出错，原文件应未被改动。";
                case SaveErr.WriteVerifyLoadFailed: return "写入后重新解析失败：文件可能已损坏，正在尝试用备份回滚。";
                case SaveErr.WriteVerifyMismatch: return "写入后重读校验不一致（长度 / 锚点数 / 类型 id / 金钱 / 关卡），正在尝试用备份回滚。";
                default: return "写入失败（rc=" + rc + "）。";
            }
        }

        // ---------------------------------------------------------------- 内部小工具

        private static int Signed16(int u16)
        {
            return (u16 & 0x8000) != 0 ? u16 - 0x10000 : u16;
        }

        private static string SignedText(int v)
        {
            return (v >= 0 ? "+" : string.Empty) + v;
        }

        private void NotifyAll()
        {
            RaisePropertyChanged(string.Empty);
            EventHandler h = DataChanged;
            if (h != null) h(this, EventArgs.Empty);
        }
    }
}
