using System;
using System.Globalization;
using ShuiHuEdit.App.Infrastructure;

namespace ShuiHuEdit.App.ViewModels.Human
{
    /// <summary>
    /// 「逐段特效」一行：勾选 = 给该段写 seg fx=N；不勾选 = 继承当前有效特效
    /// （顶层 effect 覆盖或基础 SE）。输入框复用 <see cref="FieldEditor"/>，保留失焦校验。
    /// </summary>
    public sealed class SkillOverlaySegmentRow : ObservableObject
    {
        private readonly SkillOverlayViewModel _owner;
        private readonly int _segment;
        private bool _isOverridden;
        private bool _isEditable;
        private string _inheritText = string.Empty;
        private string _toolTip = string.Empty;

        public SkillOverlaySegmentRow(SkillOverlayViewModel owner, int segment)
        {
            if (owner == null) throw new ArgumentNullException("owner");
            _owner = owner;
            _segment = segment;
            Title = "段 " + (segment + 1).ToString(CultureInfo.InvariantCulture);
            Fx = new FieldEditor(
                "本段 fx", 0, 255,
                delegate(int v) { return CommitFx(v); },
                "本段单独使用的特效编号；0 = 无特效。未勾选时继承整招特效。");
        }

        public string Title { get; private set; }

        public FieldEditor Fx { get; private set; }

        /// <summary>是否设置了本段 fx。</summary>
        public bool IsOverridden
        {
            get { return _isOverridden; }
            set
            {
                if (!SetField(ref _isOverridden, value)) return;
                if (!_owner.SetSegmentOverride(_segment, value))
                {
                    SetField(ref _isOverridden, !value);
                    return;
                }
                _owner.NotifyEditedByRow();
            }
        }

        /// <summary>勾选框是否可操作（受 8 个定义上限/文件读取状态约束）。</summary>
        public bool IsEditable
        {
            get { return _isEditable; }
            private set { SetField(ref _isEditable, value); }
        }

        public string InheritText
        {
            get { return _inheritText; }
            private set { SetField(ref _inheritText, value); }
        }

        public string ToolTip
        {
            get { return _toolTip; }
            private set { SetField(ref _toolTip, value); }
        }

        /// <summary>从 owner/文档模型刷新本行显示。</summary>
        public void Refresh()
        {
            ShuiHuEdit.Core.SkillOverlaySegment seg = _owner.GetSegmentModel(_segment);
            bool overridden = seg != null && seg.Fx.HasValue;
            int inherited = _owner.InheritedEffectForSegments;
            SetField(ref _isOverridden, overridden);
            Fx.SetValue(overridden ? seg.Fx.Value : inherited);
            Fx.IsEnabled = overridden && _owner.CanEdit;
            IsEditable = _owner.CanEdit;
            InheritText = "继承 " + inherited.ToString(CultureInfo.InvariantCulture) +
                          (inherited == 0 ? "（无特效）" : string.Empty);
            ToolTip = string.Format(CultureInfo.InvariantCulture,
                "未勾选时继承整招特效 {0}；勾选后本段使用自己的 fx 值（0 = 无特效）。",
                inherited);
            RaisePropertyChanged("IsOverridden");
        }

        private bool CommitFx(int value)
        {
            if (!_owner.SetSegmentFxValue(_segment, value)) return false;
            _owner.NotifyEditedByRow();
            return true;
        }
    }

    /// <summary>logic-skills 字段键 → 界面中文标签（用于旧文件基础覆盖提示）。</summary>
    public static class SkillOverlayFieldLabels
    {
        public static string Describe(string key)
        {
            if (string.IsNullOrEmpty(key)) return string.Empty;
            switch (key)
            {
                case "action": return "动作块(action)";
                case "effect": return "特效号(effect)";
                case "fx2": return "阶段1特效(fx2)";
                case "fx3": return "阶段2特效(fx3)";
                case "width": return "范围半径(width)";
                case "category": return "类别(category)";
                case "mp": return "气力消耗(mp)";
                case "power": return "威力(power)";
                case "hit": return "命中(hit)";
                case "crit": return "暴击(crit)";
                case "range": return "射程(range)";
            }

            if (key.StartsWith("seg", StringComparison.Ordinal))
            {
                int dot = key.IndexOf('.');
                if (dot > 3)
                {
                    int seg;
                    if (int.TryParse(key.Substring(3, dot - 3), NumberStyles.Integer,
                                     CultureInfo.InvariantCulture, out seg))
                    {
                        string suffix = key.Substring(dot + 1);
                        string label = suffix == "frame" ? "触发帧(frame)"
                            : suffix == "mult" ? "倍率(mult)"
                            : suffix == "dir" ? "方向(dir)" : suffix;
                        return "段" + (seg + 1).ToString(CultureInfo.InvariantCulture) + " " + label;
                    }
                }
            }
            return key;
        }
    }
}
