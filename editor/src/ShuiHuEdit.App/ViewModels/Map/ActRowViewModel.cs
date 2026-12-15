using System;
using System.Collections.Generic;
using System.ComponentModel;
using ShuiHuEdit.App.Infrastructure;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.ViewModels.Map
{
    /// <summary>ComboBox 里的一项（Id ↔ 显示文本）。</summary>
    public sealed class ChoiceItem
    {
        /// <summary>取值。</summary>
        public int Id { get; set; }

        /// <summary>显示文本。</summary>
        public string Text { get; set; }

        /// <summary>ComboBox 没设 DisplayMemberPath 时的兜底显示。</summary>
        public override string ToString() { return Text; }
    }

    /// <summary>
    /// 布阵记录（ACT 38 B 记录）的一行。字段直接读写 <see cref="ShAct"/>（内存态），
    /// 改动前回调 <c>onBeforeEdit</c> 让上层压一次撤销快照，改动后回调 <c>onEdited</c> 让上层重算脏标记。
    ///
    /// <para><b>范围校验</b>（对应草图 §4.4 / CLI <c>-act-set</c> 的字段上限）：
    /// 类型 0..65535、单位号 0..65535、朝向 0..3、队别 0..4、X/Y 0..地图宽高-1、
    /// 等级 0..60、标志 0..1、动作 0..10。越界不写内存，通过 <see cref="IDataErrorInfo"/> 让输入框显示红框。</para>
    /// </summary>
    public sealed class ActRowViewModel : ObservableObject, IDataErrorInfo
    {
        private readonly ShAct _act;
        private readonly int _index;
        private readonly int _maxX;
        private readonly int _maxY;
        private readonly Action _onBeforeEdit;
        private readonly Action _onEdited;
        private readonly Dictionary<string, string> _errors = new Dictionary<string, string>();

        /// <summary>构造一行。</summary>
        /// <param name="act">布阵表（非 null）。</param>
        /// <param name="index">记录下标（0 基）。</param>
        /// <param name="maxX">地图宽（X 上限。</param>
        /// <param name="maxY">地图高（Y 上限）。</param>
        /// <param name="onBeforeEdit">写内存前回调（上层压撤销快照）。</param>
        /// <param name="onEdited">写内存后回调（上层重算脏标记）。</param>
        public ActRowViewModel(ShAct act, int index, int maxX, int maxY, Action onBeforeEdit, Action onEdited)
        {
            _act = act;
            _index = index;
            _maxX = maxX;
            _maxY = maxY;
            _onBeforeEdit = onBeforeEdit;
            _onEdited = onEdited;
        }

        /// <summary>记录下标（0 基）。</summary>
        public int Index { get { return _index; } }

        /// <summary>序号（1 基，界面显示）。</summary>
        public string NoText { get { return (_index + 1).ToString(); } }

        /// <summary>类型 id（u16，= HUMAN.HUM 职业索引 / MAN 形象类）。</summary>
        public int Type
        {
            get { return GetInt(ActFields.Type, 2); }
            set { SetInt("Type", "类型", ActFields.Type, 2, value, 0, 65535); }
        }

        /// <summary>类型名称（0..71 都有角色名；&gt;71 显示「特殊 N」）。</summary>
        public string TypeText
        {
            get
            {
                int t = Type;
                string n = t < NamesData.CharNameCount ? NamesData.CharName(t) : (t <= 71 ? "职业" + t : "特殊" + t);                return t + " " + n;
            }
        }

        /// <summary>单位号（记录 +2；PAB 脚本 0x0C 的 ≥1000 编号用）。</summary>
        public int UnitNo
        {
            get { return GetInt(ActFields.F2, 2); }
            set { SetInt("UnitNo", "单位号", ActFields.F2, 2, value, 0, 65535); }
        }

        /// <summary>朝向（记录 +4，0..3 = 上/左/下/右）。</summary>
        public int Facing
        {
            get { return GetInt(ActFields.F4, 1); }
            set { SetInt("Facing", "朝向", ActFields.F4, 1, value, 0, 3); }
        }

        /// <summary>朝向显示文本。</summary>
        public string FacingText
        {
            get
            {
                switch (Facing)
                {
                    case 0: return "0 上";
                    case 1: return "1 左";
                    case 2: return "2 下";
                    case 3: return "3 右";
                    default: return Facing.ToString();
                }
            }
        }

        /// <summary>队别（记录 +5：0 我方 / 1 中立 / 2 敌方 / 4 特殊对象）。</summary>
        public int Team
        {
            get { return GetInt(ActFields.Team, 1); }
            set { SetInt("Team", "队别", ActFields.Team, 1, value, 0, 4); }
        }

        /// <summary>队别显示文本。</summary>
        public string TeamText
        {
            get
            {
                switch (Team)
                {
                    case 0: return "0 我方";
                    case 1: return "1 中立";
                    case 2: return "2 敌方";
                    case 4: return "4 特殊";
                    default: return Team.ToString();
                }
            }
        }

        /// <summary>格坐标 X（记录 +6）。</summary>
        public int X
        {
            get { return GetInt(ActFields.X, 2); }
            set { SetInt("X", "X 坐标", ActFields.X, 2, value, 0, Math.Max(0, _maxX - 1)); }
        }

        /// <summary>格坐标 Y（记录 +8）。</summary>
        public int Y
        {
            get { return GetInt(ActFields.Y, 2); }
            set { SetInt("Y", "Y 坐标", ActFields.Y, 2, value, 0, Math.Max(0, _maxY - 1)); }
        }

        /// <summary>布置等级（记录 +0xC，实测 0..42）。</summary>
        public int Level
        {
            get { return GetInt(ActFields.Level, 2); }
            set { SetInt("Level", "等级", ActFields.Level, 2, value, 0, 60); }
        }

        /// <summary>初始行动状态码（记录 +0xF；0..10 有中文名）。</summary>
        public int Action
        {
            get { return GetInt(ActFields.Action, 1); }
            set { SetInt("Action", "动作", ActFields.Action, 1, value, 0, 10); }
        }

        /// <summary>动作显示文本。</summary>
        public string ActionText
        {
            get { return Action == 0 ? "0 无（默认）" : Action.ToString(); }
        }

        /// <summary>布尔标志（记录 +0xE，AI/脚本控制位；<b>不是</b>可见性标志）。</summary>
        public int Flag
        {
            get { return GetInt(ActFields.Flag, 1); }
            set { SetInt("Flag", "标志", ActFields.Flag, 1, value, 0, 1); }
        }

        /// <summary>7 个物品/装备槽（1 基道具 id，0 = 空）的紧凑显示。</summary>
        public string SlotsText
        {
            get
            {
                var parts = new List<string>(ActFields.SlotN);
                for (int k = 0; k < ActFields.SlotN; k++)
                {
                    parts.Add(GetInt(ActFields.SlotOff(k), 2).ToString());
                }
                return string.Join(",", parts.ToArray());
            }
        }

        // ------------------------------------------------------------ IDataErrorInfo

        /// <summary>整体错误（本类用不到，恒空）。</summary>
        public string Error { get { return string.Empty; } }

        /// <summary>按属性名返回范围校验错误（WPF 绑定时显示红框）。</summary>
        public string this[string columnName]
        {
            get
            {
                string msg;
                return _errors.TryGetValue(columnName ?? string.Empty, out msg) ? msg : null;
            }
        }

        // ------------------------------------------------------------ 内部

        private int GetInt(int off, int size)
        {
            int v = _act.Get(_index, off, size);
            return v < 0 ? 0 : v;
        }

        private void SetInt(string prop, string label, int off, int size, int value, int lo, int hi)
        {
            if (value < lo || value > hi)
            {
                _errors[prop] = string.Format("{0} 允许范围 {1}..{2}（当前输入 {3}）", label, lo, hi, value);
                // 不写内存；通知一次让绑定刷新错误状态（值仍是旧值）
                RaisePropertyChanged(prop);
                return;
            }
            _errors.Remove(prop);

            int old = GetInt(off, size);
            if (old == value)
            {
                RaisePropertyChanged(prop);
                return;
            }

            if (_onBeforeEdit != null) _onBeforeEdit();
            _act.Set(_index, off, size, value);
            RaiseAll();
            if (_onEdited != null) _onEdited();
        }

        private void RaiseAll()
        {
            RaisePropertyChanged("Index");
            RaisePropertyChanged("NoText");
            RaisePropertyChanged("Type");
            RaisePropertyChanged("TypeText");
            RaisePropertyChanged("UnitNo");
            RaisePropertyChanged("Facing");
            RaisePropertyChanged("FacingText");
            RaisePropertyChanged("Team");
            RaisePropertyChanged("TeamText");
            RaisePropertyChanged("X");
            RaisePropertyChanged("Y");
            RaisePropertyChanged("Level");
            RaisePropertyChanged("Action");
            RaisePropertyChanged("ActionText");
            RaisePropertyChanged("Flag");
            RaisePropertyChanged("SlotsText");
        }
    }
}