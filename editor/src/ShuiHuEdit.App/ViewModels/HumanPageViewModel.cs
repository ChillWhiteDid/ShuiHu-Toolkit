using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using ShuiHuEdit.App.Infrastructure;
using ShuiHuEdit.App.Services;
using ShuiHuEdit.App.ViewModels.Human;
using ShuiHuEdit.App.Views.Dialogs;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.ViewModels
{
    /// <summary>
    /// 人物编辑页（<c>Data\HUMAN.HUM</c>，改游戏本体数据）的 ViewModel。
    ///
    /// <para><b>数据模型</b>（草图 §13.4 + 旧界面截图的信息结构）：</para>
    /// <list type="bullet">
    ///   <item>左侧 72 个职业的列表（职业号 + 名字 + 攻/防/移 摘要）；</item>
    ///   <item>中间 8 行 ×「基础值 / 成长率%」两列（最大体力/最大气力/攻击/防御/命中/敏捷/必杀/移动）；
    ///         移动没有成长率，第二列最后一格是占位；</item>
    ///   <item>右侧只读信息卡（职业名 / 技能条数 / 可装备类型 <c>+0x19</c> / <c>+0x1D</c> / 记录偏移）；</item>
    ///   <item>页内「人物技能表」按钮打开 <see cref="Views.Dialogs.SkillTreeWindow"/>。</item>
    /// </list>
    ///
    /// <para><b>脏标记</b>：与道具页同策略 —— 载入时把 15 个记录字段 + 全部 58 B 技能子项拍平存快照，
    /// 每次编辑后与快照比对，改回原值即自动干净（因此不需要撤销栈）。</para>
    ///
    /// <para><b>属性公式</b>（旧界面提示、新报告口径）：<c>属性 = 基础 × (成长率/100)^等级</c>，
    /// 生命/气力夹 510、攻/防/命中/敏捷/必杀夹 255。本页只改基础值与成长率，不负责算面板值。</para>
    /// </summary>
    public sealed class HumanPageViewModel : ObservableObject
    {
        private const int FieldCount = (int)HumanField.Count;   // 7

        private readonly PageContext _ctx;

        private ShHuman _human;
        private string _path = string.Empty;
        private bool _loaded;
        private int[] _origBase;        // Max × 7
        private int[] _origGrowth;      // Max × 7
        private int[] _origMove;        // Max
        private int[] _origSkill;       // Σ(n) × SkillFields.Count（逐职业前缀排布）
        private int[] _skillStart;      // Max：该职业技能快照在 _origSkill 里的起始下标
        private ProfessionRowViewModel _selectedProfession;
        private string _message = string.Empty;
        private string _emptyHint = string.Empty;
        private int _changeCount;

        /// <param name="ctx">页面上下文（职业表从 <see cref="PageContext.Human"/> 取缓存实例）。</param>
        public HumanPageViewModel(PageContext ctx)
        {
            if (ctx == null) throw new ArgumentNullException("ctx");
            _ctx = ctx;

            Professions = new ObservableCollection<ProfessionRowViewModel>();
            BaseFields = new ObservableCollection<FieldEditor>();
            GrowthFields = new ObservableCollection<FieldEditor>();

            for (int f = 0; f < FieldCount; f++)
            {
                HumanField hf = (HumanField)f;
                BaseFields.Add(MakeBaseField(hf));
                GrowthFields.Add(MakeGrowthField(hf));
            }

            // 第 8 行：基础移动有值，成长率列没有对应字段（旧界面就是只给一个空框）
            MoveField = new FieldEditor("移动", 0, ShHuman.MoveMax(), delegate(int v) { return ApplyMove(v); });
            BaseFields.Add(MoveField);

            var placeholder = new FieldEditor("移动", 0, 0, null);
            placeholder.IsEnabled = false;
            placeholder.SetDisplayOnly("—");
            GrowthFields.Add(placeholder);
        }

        // ---------------------------------------------------------------- 对外数据

        /// <summary>72 个职业行。</summary>
        public ObservableCollection<ProfessionRowViewModel> Professions { get; private set; }

        /// <summary>「基础值」列（8 项：7 组 + 基础移动）。</summary>
        public ObservableCollection<FieldEditor> BaseFields { get; private set; }

        /// <summary>「成长率%」列（7 项 + 1 个占位）。</summary>
        public ObservableCollection<FieldEditor> GrowthFields { get; private set; }

        /// <summary>基础移动（同时也在 <see cref="BaseFields"/> 末尾）。</summary>
        public FieldEditor MoveField { get; private set; }

        /// <summary>当前选中职业；null = 未选。</summary>
        public ProfessionRowViewModel SelectedProfession
        {
            get { return _selectedProfession; }
            set
            {
                if (!SetField(ref _selectedProfession, value)) return;
                LoadFieldsFromSelection();
                RaisePropertyChanged("HasSelection");
                RaisePropertyChanged("InfoName");
                RaisePropertyChanged("InfoIdText");
                RaisePropertyChanged("InfoSkillCount");
                RaisePropertyChanged("InfoHiddenCount");
                RaisePropertyChanged("InfoEquipType");
                RaisePropertyChanged("InfoUnk1D");
                RaisePropertyChanged("InfoOffsetText");
            }
        }

        /// <summary>是否有选中职业。</summary>
        public bool HasSelection { get { return _selectedProfession != null; } }

        /// <summary>已载入职业表（可能为 null）。</summary>
        public ShHuman Human { get { return _human; } }

        /// <summary>当前选中职业 id；未选返回 -1（技能树子窗用）。</summary>
        public int SelectedProfessionId { get { return _selectedProfession == null ? -1 : _selectedProfession.Id; } }

        /// <summary>职业表文件路径。</summary>
        public string FilePath { get { return _path; } }

        /// <summary>是否载入了数据。</summary>
        public bool HasData { get { return _human != null; } }

        /// <summary>表格/面板可见性。</summary>
        public Visibility DataVisibility
        {
            get { return _human != null ? Visibility.Visible : Visibility.Collapsed; }
        }

        /// <summary>空状态可见性。</summary>
        public Visibility EmptyVisibility
        {
            get { return _human != null ? Visibility.Collapsed : Visibility.Visible; }
        }

        /// <summary>空状态提示。</summary>
        public string EmptyHint { get { return _emptyHint; } }

        /// <summary>页内提示（最近一次错误/说明）。</summary>
        public string Message
        {
            get { return _message; }
            private set { SetField(ref _message, value); }
        }

        /// <summary>已改字段数（含技能子项字段）。</summary>
        public int ChangeCount { get { return _changeCount; } }

        /// <summary>是否有未落盘的修改。</summary>
        public bool IsDirty { get { return _changeCount > 0; } }

        /// <summary>状态栏上下文统计：<c>72 职业 · 302 技能子项 · 已改 K 处</c>。</summary>
        public string ContextStatusText
        {
            get
            {
                if (_human == null) return "职业表未载入";
                return _human.Count.ToString(CultureInfo.InvariantCulture) + " 职业 · " +
                       TotalSkillCount.ToString(CultureInfo.InvariantCulture) + " 技能子项 · 已改 " +
                       _changeCount.ToString(CultureInfo.InvariantCulture) + " 处";
            }
        }

        // ---- 右侧只读信息卡 ----

        /// <summary>信息卡：职业名。</summary>
        public string InfoName
        {
            get { return _selectedProfession == null ? "（未选）" : _selectedProfession.Name; }
        }

        /// <summary>信息卡：职业 id（两位）。</summary>
        public string InfoIdText
        {
            get { return _selectedProfession == null ? "—" : _selectedProfession.Id.ToString("00", CultureInfo.InvariantCulture); }
        }

        /// <summary>信息卡：技能子项条数。</summary>
        public string InfoSkillCount
        {
            get
            {
                if (_human == null || _selectedProfession == null) return "—";
                return _human.SkillCount(_selectedProfession.Id).ToString(CultureInfo.InvariantCulture) + " 条";
            }
        }

        /// <summary>信息卡：隐藏技条数（原版 72 职业里 49 个 0 条、23 个 3 条）。</summary>
        public string InfoHiddenCount
        {
            get
            {
                if (_human == null || _selectedProfession == null) return "—";
                return _human.SkillHiddenCount(_selectedProfession.Id).ToString(CultureInfo.InvariantCulture) + " 条";
            }
        }

        /// <summary>信息卡：可装备主类型（记录 +0x19，只读）。</summary>
        public string InfoEquipType
        {
            get
            {
                if (_human == null || _selectedProfession == null) return "—";
                return _human.U8(_selectedProfession.Id, 0x19).ToString(CultureInfo.InvariantCulture);
            }
        }

        /// <summary>信息卡：记录 +0x1D（未定，取值全是 50 的倍数，只读）。</summary>
        public string InfoUnk1D
        {
            get
            {
                if (_human == null || _selectedProfession == null) return "—";
                return _human.U8(_selectedProfession.Id, 0x1D).ToString(CultureInfo.InvariantCulture);
            }
        }

        /// <summary>信息卡：该职业 51 B 记录在文件里的起始偏移（如 <c>0x1DBF</c>）。</summary>
        public string InfoOffsetText
        {
            get
            {
                if (_human == null || _selectedProfession == null) return "—";
                return "0x" + _human.RecOff[_selectedProfession.Id].ToString("X4", CultureInfo.InvariantCulture);
            }
        }

        /// <summary>技能子项总数（302）。</summary>
        public int TotalSkillCount
        {
            get
            {
                if (_human == null) return 0;
                int total = 0;
                for (int cls = 0; cls < _human.Count; cls++) total += _human.SkillCount(cls);
                return total;
            }
        }

        // ---------------------------------------------------------------- 载入 / 刷新

        /// <summary>首次进入页面时载入（已载入则保留内存草稿）。</summary>
        public void EnsureLoaded()
        {
            if (_loaded) return;
            LoadCore();
        }

        /// <summary>从磁盘重读（丢弃内存改动）。</summary>
        public void ReloadFromDisk()
        {
            _ctx.InvalidateGameData();
            _loaded = false;
            LoadCore();
        }

        /// <summary>游戏目录变化：同一文件保留草稿，否则重读。</summary>
        public void OnDirectoryChanged()
        {
            string want = _ctx.Dir.HumanPath ?? string.Empty;
            if (_loaded && string.Equals(want, _path, StringComparison.OrdinalIgnoreCase))
            {
                RaisePropertyChanged("HasData");
                RaisePropertyChanged("EmptyHint");
                return;
            }
            ReloadFromDisk();
        }

        private void LoadCore()
        {
            _loaded = true;
            try
            {
                Professions.Clear();
                _selectedProfession = null;
                _human = _ctx.Human;
                _path = _human != null && _human.Path != null ? _human.Path : string.Empty;

                if (_human == null)
                {
                    _origBase = null;
                    _origGrowth = null;
                    _origMove = null;
                    _origSkill = null;
                    _skillStart = null;
                    _emptyHint = string.IsNullOrEmpty(_ctx.Dir.Directory)
                        ? "未选择游戏目录。先用工具条「浏览…」选中《水浒传》游戏目录（含 Data\\Map\\Save 的文件夹）。"
                        : "该目录里没有 Data\\HUMAN.HUM。人物编辑页改的是游戏本体职业表，需要 Data\\HUMAN.HUM。";
                    Message = _emptyHint;
                }
                else
                {
                    for (int cls = 0; cls < _human.Count; cls++)
                    {
                        Professions.Add(new ProfessionRowViewModel(_human, cls));
                    }
                    Snapshot();
                    _emptyHint = string.Empty;
                    Message = string.Empty;
                }
            }
            catch (Exception ex)
            {
                Professions.Clear();
                _human = null;
                _path = string.Empty;
                _origBase = null;
                _origGrowth = null;
                _origMove = null;
                _origSkill = null;
                _skillStart = null;
                _emptyHint = "载入职业表失败：" + ex.Message;
                Message = _emptyHint;
            }

            if (Professions.Count > 0) SelectedProfession = Professions[0];
            else
            {
                _selectedProfession = null;
                RaisePropertyChanged("SelectedProfession");
                RaisePropertyChanged("HasSelection");
            }

            RaisePropertyChanged("HasData");
            RaisePropertyChanged("EmptyHint");
            RaisePropertyChanged("DataVisibility");
            RaisePropertyChanged("EmptyVisibility");
            RaisePropertyChanged("FilePath");
            RaisePropertyChanged("Message");
            RaisePropertyChanged("InfoName");
            RaisePropertyChanged("InfoIdText");
            RaisePropertyChanged("InfoSkillCount");
            RaisePropertyChanged("InfoHiddenCount");
            RaisePropertyChanged("InfoEquipType");
            RaisePropertyChanged("InfoUnk1D");
            RaisePropertyChanged("InfoOffsetText");
            RefreshState();
        }

        /// <summary>把 15 个记录字段 + 全部技能子项字段拍平成基线数组（脏标记与变更清单用）。</summary>
        private void Snapshot()
        {
            int max = _human.Count;
            _origBase = new int[max * FieldCount];
            _origGrowth = new int[max * FieldCount];
            _origMove = new int[max];
            _skillStart = new int[max];

            int total = 0;
            for (int cls = 0; cls < max; cls++) total += _human.SkillCount(cls);
            _origSkill = new int[total * SkillFields.Count];

            int flat = 0;
            for (int cls = 0; cls < max; cls++)
            {
                int n = _human.SkillCount(cls);
                _skillStart[cls] = flat;
                for (int f = 0; f < FieldCount; f++)
                {
                    HumanField hf = (HumanField)f;
                    _origBase[cls * FieldCount + f] = _human.Base(cls, hf);
                    _origGrowth[cls * FieldCount + f] = _human.Growth(cls, hf);
                }
                _origMove[cls] = _human.Move(cls);

                for (int i = 0; i < n; i++)
                {
                    int slot = flat + i * SkillFields.Count;
                    for (int k = 0; k < SkillFields.Count; k++)
                    {
                        _origSkill[slot + k] = SkillFields.All[k].Get(_human, cls, i);
                    }
                }
                flat += n * SkillFields.Count;
            }
        }

        private FieldEditor MakeBaseField(HumanField f)
        {
            HumanField field = f;
            return new FieldEditor(
                ShHuman.FieldLabel(f), 0, ShHuman.BaseMax(),
                delegate(int v) { return ApplyBase(field, v); });
        }

        private FieldEditor MakeGrowthField(HumanField f)
        {
            HumanField field = f;
            return new FieldEditor(
                ShHuman.FieldLabel(f), 0, ShHuman.GrowthMax(),
                delegate(int v) { return ApplyGrowth(field, v); });
        }

        /// <summary>写基础值（成功返回 true，失败由 FieldEditor 还原显示值）。</summary>
        private bool ApplyBase(HumanField f, int v)
        {
            if (_human == null || _selectedProfession == null) return false;
            if (_human.SetBase(_selectedProfession.Id, f, v) != 0) return false;
            AfterEdit();
            return true;
        }

        /// <summary>写成长率（%）。</summary>
        private bool ApplyGrowth(HumanField f, int v)
        {
            if (_human == null || _selectedProfession == null) return false;
            if (_human.SetGrowth(_selectedProfession.Id, f, v) != 0) return false;
            AfterEdit();
            return true;
        }

        /// <summary>写基础移动。</summary>
        private bool ApplyMove(int v)
        {
            if (_human == null || _selectedProfession == null) return false;
            if (_human.SetMove(_selectedProfession.Id, v) != 0) return false;
            AfterEdit();
            return true;
        }

        /// <summary>一次成功编辑之后：刷新左列摘要 + 会话状态。</summary>
        private void AfterEdit()
        {
            if (_selectedProfession != null)
            {
                _selectedProfession.Refresh();
                if (_human != null) RefreshProfessionRow(_selectedProfession.Id);
            }
            Message = string.Empty;
            RefreshState();
        }

        /// <summary>重读某个职业行的摘要（技能条数变化时也要刷）。</summary>
        private void RefreshProfessionRow(int cls)
        {
            if (cls < 0 || cls >= Professions.Count) return;
            Professions[cls].Refresh();
        }

        /// <summary>把选中职业的 15 个字段回填到输入面板。</summary>
        private void LoadFieldsFromSelection()
        {
            if (_human == null || _selectedProfession == null)
            {
                foreach (FieldEditor fe in BaseFields) fe.IsEnabled = false;
                foreach (FieldEditor fe in GrowthFields) fe.IsEnabled = false;
                return;
            }
            int cls = _selectedProfession.Id;
            for (int f = 0; f < FieldCount; f++)
            {
                HumanField hf = (HumanField)f;
                BaseFields[f].IsEnabled = true;
                BaseFields[f].SetValue(_human.Base(cls, hf));
                GrowthFields[f].IsEnabled = true;
                GrowthFields[f].SetValue(_human.Growth(cls, hf));
            }
            MoveField.IsEnabled = true;
            MoveField.SetValue(_human.Move(cls));
        }

        /// <summary>技能树子窗改过数据后的回调（刷新摘要 + 脏标记 + 信息卡）。</summary>
        public void OnExternalSkillEdit()
        {
            if (_human == null) return;
            if (_selectedProfession != null) RefreshProfessionRow(_selectedProfession.Id);
            RaisePropertyChanged("InfoSkillCount");
            RaisePropertyChanged("InfoHiddenCount");
            RefreshState();
        }

        /// <summary>重算「已改 K 处」并通知页面/状态栏。</summary>
        public void RefreshState()
        {
            int changes = 0;
            if (_human != null && _origBase != null)
            {
                int max = _human.Count;
                for (int cls = 0; cls < max; cls++)
                {
                    for (int f = 0; f < FieldCount; f++)
                    {
                        HumanField hf = (HumanField)f;
                        if (_human.Base(cls, hf) != _origBase[cls * FieldCount + f]) changes++;
                        if (_human.Growth(cls, hf) != _origGrowth[cls * FieldCount + f]) changes++;
                    }
                    if (_human.Move(cls) != _origMove[cls]) changes++;

                    int n = _human.SkillCount(cls);
                    int flat = _skillStart[cls];
                    for (int i = 0; i < n; i++)
                    {
                        int slot = flat + i * SkillFields.Count;
                        for (int k = 0; k < SkillFields.Count; k++)
                        {
                            if (SkillFields.All[k].Get(_human, cls, i) != _origSkill[slot + k]) changes++;
                        }
                    }
                }
            }
            _changeCount = changes;
            RaisePropertyChanged("ChangeCount");
            RaisePropertyChanged("IsDirty");
            RaisePropertyChanged("ContextStatusText");
        }

        // ---------------------------------------------------------------- 变更清单

        /// <summary>生成「职业 名字 · 字段 旧→新」的变更清单（干跑预览用）。</summary>
        public List<string> BuildChangeLines()
        {
            var lines = new List<string>();
            if (_human == null || _origBase == null) return lines;

            for (int cls = 0; cls < _human.Count; cls++)
            {
                string who = string.Format("职业 {0:00} {1}", cls, NamesData.CharName(cls));
                for (int f = 0; f < FieldCount; f++)
                {
                    HumanField hf = (HumanField)f;
                    int b = _human.Base(cls, hf);
                    int ob = _origBase[cls * FieldCount + f];
                    if (b != ob)
                    {
                        lines.Add(string.Format("{0} · {1} 基础：{2} → {3}", who, ShHuman.FieldLabel(hf), ob, b));
                    }
                    int g = _human.Growth(cls, hf);
                    int og = _origGrowth[cls * FieldCount + f];
                    if (g != og)
                    {
                        lines.Add(string.Format("{0} · {1} 成长率%：{2} → {3}", who, ShHuman.FieldLabel(hf), og, g));
                    }
                }
                int m = _human.Move(cls);
                if (m != _origMove[cls])
                {
                    lines.Add(string.Format("{0} · 基础移动：{1} → {2}", who, _origMove[cls], m));
                }

                int n = _human.SkillCount(cls);
                int flat = _skillStart[cls];
                for (int i = 0; i < n; i++)
                {
                    int slot = flat + i * SkillFields.Count;
                    int sid = _human.SkillSid(cls, i);
                    for (int k = 0; k < SkillFields.Count; k++)
                    {
                        int now = SkillFields.All[k].Get(_human, cls, i);
                        int old = _origSkill[slot + k];
                        if (now == old) continue;
                        lines.Add(string.Format("{0} · 技能 {1}「{2}」· {3}：{4} → {5}",
                            who, i + 1, NamesData.SkillName(sid), SkillFields.All[k].Label, old, now));
                    }
                }
            }

            // 变更可能很多（例如整职业导入）：对话框只显示前 400 行，其余汇总成一行
            const int limit = 400;
            if (lines.Count > limit)
            {
                int more = lines.Count - limit;
                lines.RemoveRange(limit, more);
                lines.Add("…（另有 " + more.ToString(CultureInfo.InvariantCulture) + " 处修改未列出）");
            }
            return lines;
        }

        // ---------------------------------------------------------------- 写入 / 恢复

        /// <summary>确认后真正执行写盘（备份 → 原子写 → 重读校验）。供自动化测试直接调用。</summary>
        public bool WriteConfirmed(out string message)
        {
            if (_human == null)
            {
                message = "没有载入 HUMAN.HUM，无法写入";
                return false;
            }
            int pending = _changeCount;

            string bak;
            if (_human.Backup(out bak) != 0)
            {
                message = "备份失败，已中止（原文件未改动）";
                return false;
            }
            int rc = _human.Write();
            if (rc != 0)
            {
                message = rc == -2
                    ? "写入后重读校验不一致（原文件已备份为 " + Path.GetFileName(bak) + "，可用「恢复」回滚）"
                    : "写入失败（检查文件是否只读/被占用）：" + _human.Path;
                return false;
            }

            Snapshot();
            foreach (ProfessionRowViewModel p in Professions) p.Refresh();
            RefreshState();

            message = string.Format(
                "已写入 {0}：{1} 处修改，重读校验通过（{2} 条记录 × 15 字段 + 全部技能子项）；备份 {3}",
                Path.GetFileName(_human.Path), pending, _human.Count, Path.GetFileName(bak));
            return true;
        }

        /// <summary>工具条/页内「写入人物表」：干跑预览 → 确认 → 写盘。</summary>
        public bool RequestWrite(Window owner)
        {
            if (_human == null)
            {
                _ctx.Status.Notify("未载入 HUMAN.HUM，无法写入");
                Message = "未载入 HUMAN.HUM，无法写入";
                return false;
            }
            if (_changeCount == 0)
            {
                _ctx.Status.Notify("没有修改，无需写入");
                Message = "没有修改，无需写入";
                return false;
            }

            List<string> lines = BuildChangeLines();
            const string extra =
                "改的是游戏本体数据（Data\\HUMAN.HUM）：72 个职业一起生效，不是某个存档；游戏需重启才生效。";
            bool ok;
            try
            {
                ok = Dialogs.ConfirmWrite(owner, "写入人物表", _human.Path, lines, extra);
            }
            catch (Exception ex)
            {
                Message = "打开写入确认失败：" + ex.Message;
                return false;
            }
            if (!ok) return false;

            string msg;
            bool written = WriteConfirmed(out msg);
            Message = msg;
            if (written) _ctx.Status.LastOperation = msg;
            _ctx.Status.Notify(msg);
            return written;
        }

        /// <summary>「恢复人物表」：选备份 → 先备份当前文件 → 覆盖 → 重新载入。</summary>
        public bool RequestRestore(Window owner)
        {
            if (_human == null)
            {
                _ctx.Status.Notify("未载入 HUMAN.HUM，无法恢复");
                return false;
            }

            string chosen;
            try
            {
                chosen = Dialogs.PickBackup(owner, _ctx.Dir.DataDirectory, "HUMAN*.bak", "恢复人物表",
                                            DescribeBackup);
            }
            catch (Exception ex)
            {
                Message = "打开备份选择失败：" + ex.Message;
                return false;
            }
            if (string.IsNullOrEmpty(chosen)) return false;

            string current = _human.Path;
            string pre;
            try
            {
                pre = FileIo.MakeSiblingBackup(current);
            }
            catch (Exception ex)
            {
                Message = "恢复前备份当前文件失败，已中止：" + ex.Message;
                _ctx.Status.Notify(Message);
                return false;
            }

            try
            {
                File.Copy(chosen, current, true);
            }
            catch (Exception ex)
            {
                Message = "覆盖失败：" + ex.Message;
                _ctx.Status.Notify(Message);
                return false;
            }

            ReloadFromDisk();
            string msg = "已从 " + Path.GetFileName(chosen) + " 恢复人物表（恢复前的文件已备份为 " +
                         Path.GetFileName(pre) + "）";
            Message = msg;
            _ctx.Status.LastOperation = msg;
            _ctx.Status.Notify(msg);
            return true;
        }

        /// <summary>备份选择器的预览文本：文件信息 + 能否解析成 HUMAN.HUM。</summary>
        private static string DescribeBackup(string path)
        {
            var sb = new StringBuilder();
            try
            {
                var fi = new FileInfo(path);
                sb.Append(Path.GetFileName(path))
                  .Append("    ").Append(fi.Length.ToString("N0", CultureInfo.InvariantCulture)).Append(" 字节")
                  .Append("    修改时间 ").Append(fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                ShHuman h;
                if (ShHuman.Load(path, out h) == 0)
                {
                    int skills = 0;
                    for (int i = 0; i < h.Count; i++) skills += h.SkillCount(i);
                    sb.Append('\n').Append("可解析：").Append(h.Count).Append(" 个职业 · ")
                      .Append(skills).Append(" 条技能子项");
                }
                else
                {
                    sb.Append('\n').Append("（不是可解析的 HUMAN.HUM 备份）");
                }
            }
            catch (Exception ex)
            {
                sb.Append("读取失败：").Append(ex.Message);
            }
            return sb.ToString();
        }
    }
}