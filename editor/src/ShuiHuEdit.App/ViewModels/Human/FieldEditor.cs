using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using ShuiHuEdit.App.Infrastructure;

namespace ShuiHuEdit.App.ViewModels.Human
{
    /// <summary>一个下拉候选项（值为写回 Core 的整数，显示为本地化文本）。</summary>
    public sealed class FieldChoice
    {
        public int Value { get; set; }
        public string Display { get; set; }

        public override string ToString()
        {
            return Display ?? Value.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// 一个「标签 + 数值输入框 + 范围提示」编辑单元（人物编辑页与技能树子窗共用）。
    ///
    /// <para>校验策略与道具页一致：绑定走 <c>TextBox.Text</c> 的默认 LostFocus 触发器，失焦时解析 + 范围检查；
    /// 非法输入**不写数据**，把显示值还原成上一个合法值并置 <see cref="IsError"/>（模板用主题 <c>Brush.Danger</c> 描边）。</para>
    /// </summary>
    public sealed class FieldEditor : ObservableObject, INumericRangeProvider
    {
        private readonly Func<int, bool> _commit;
        private readonly ObservableCollection<FieldChoice> _choices = new ObservableCollection<FieldChoice>();
        private string _text = "0";
        private string _rangeTextOverride;
        private string _badge = string.Empty;
        private bool _isError;
        private bool _isEnabled = true;
        private int _value;
        private bool _hasChoices;
        private FieldChoice _selectedChoice;

        /// <param name="label">字段中文标签（如「最大体力」）。</param>
        /// <param name="min">允许下限（含）。</param>
        /// <param name="max">允许上限（含）。</param>
        /// <param name="commit">合法值回调：返回 true 表示已接受；false 表示被底层拒绝（会还原显示值）。</param>
        /// <param name="hint">字段功能说明（界面可按需显示为说明条或悬停提示，可空）。</param>
        public FieldEditor(string label, int min, int max, Func<int, bool> commit, string hint = null)
        {
            Label = label ?? string.Empty;
            Min = min;
            Max = max;
            _commit = commit;
            Hint = hint;
        }

        /// <summary>字段中文标签。</summary>
        public string Label { get; private set; }

        /// <summary>字段功能说明（无提示时为 null）；基础页说明条与其它页面悬停提示使用；偏移/公式等技术说明见文档。</summary>
        public string Hint { get; private set; }

        /// <summary>
        /// 字段的极短语义徽标（如「伤害加成」「回复除数」「状态1」）；空串表示不显示。
        /// 由技能树按当前类别设置，其它使用 <see cref="FieldEditor"/> 的页面不设置。
        /// </summary>
        public string Badge
        {
            get { return _badge; }
            set
            {
                if (!SetField(ref _badge, value ?? string.Empty)) return;
                RaisePropertyChanged("HasBadge");
            }
        }

        /// <summary>界面是否显示 <see cref="Badge"/>。</summary>
        public bool HasBadge { get { return _badge.Length > 0; } }

        /// <summary>允许下限（含）。</summary>
        public int Min { get; private set; }

        /// <summary>允许上限（含）。</summary>
        public int Max { get; private set; }

        /// <summary>
        /// 运行时调整输入范围（技能段表的触发帧会随当前动作的 MAN 帧数变化）。
        /// 不自动改写当前值；当前值超范围时由调用方另行提示，用户下次编辑时仍按新范围校验。
        /// </summary>
        public void SetLimits(int min, int max)
        {
            if (max < min) max = min;
            if (Min == min && Max == max) return;
            Min = min;
            Max = max;
            RaisePropertyChanged("Min");
            RaisePropertyChanged("Max");
            RaisePropertyChanged("RangeText");
        }

        /// <summary>输入框右侧常显的范围提示（如 <c>0..255</c>）；占位格为空串。</summary>
        public string RangeText
        {
            get
            {
                if (_rangeTextOverride != null) return _rangeTextOverride;
                return Min.ToString(CultureInfo.InvariantCulture) + ".." +
                       Max.ToString(CultureInfo.InvariantCulture);
            }
        }

        /// <summary>当前已接受的数值。</summary>
        public int Value { get { return _value; } }

        /// <summary>上一次输入非法（模板据此染红描边）。</summary>
        public bool IsError
        {
            get { return _isError; }
            private set { SetField(ref _isError, value); }
        }

        /// <summary>字段是否可编辑（「移动成长率」占位格、只读技能号等置 false）。</summary>
        public bool IsEnabled
        {
            get { return _isEnabled; }
            set { SetField(ref _isEnabled, value); }
        }

        /// <summary>是否改用下拉选择（本体仍读写同一个整数）。</summary>
        public bool HasChoices
        {
            get { return _hasChoices; }
            private set
            {
                if (!SetField(ref _hasChoices, value)) return;
                RaisePropertyChanged("IsNumericInput");
            }
        }

        /// <summary>下拉输入的反面：模板用它决定显示 TextBox 还是 ComboBox。</summary>
        public bool IsNumericInput { get { return !_hasChoices; } }

        /// <summary>获得焦点时滚轮是否切换下拉候选（类别下拉使用）。</summary>
        public bool WheelSelectionEnabled { get; set; }

        int INumericRangeProvider.Minimum { get { return Min; } }
        int INumericRangeProvider.Maximum { get { return Max; } }

        /// <summary>下拉候选（仅 <see cref="HasChoices"/> 为 true 时使用）。</summary>
        public ObservableCollection<FieldChoice> Choices { get { return _choices; } }

        /// <summary>绑到 ComboBox.SelectedItem；为 null（候选列表刷新中）时不做数据写入。</summary>
        public FieldChoice SelectedChoice
        {
            get { return _selectedChoice; }
            set
            {
                if (ReferenceEquals(_selectedChoice, value)) return;
                if (value == null)
                {
                    // ItemsSource 刷新时 WPF 会临时清空 SelectedItem；这不是用户编辑，不能借此改数据。
                    // 保持源值不变；随后的 SetChoices/SetValue 会重新通知绑定的选中项。
                    return;
                }
                if (value.Value == _value)
                {
                    _selectedChoice = value;
                    RaisePropertyChanged("SelectedChoice");
                    return;
                }
                bool accepted = _commit == null || _commit(value.Value);
                if (!accepted)
                {
                    IsError = true;
                    RaisePropertyChanged("SelectedChoice");
                    return;
                }
                _value = value.Value;
                SetTextSilently(value.Value.ToString(CultureInfo.InvariantCulture));
                _selectedChoice = value;
                IsError = false;
                RaisePropertyChanged("SelectedChoice");
            }
        }

        /// <summary>绑定到 <c>TextBox.Text</c> 的显示文本；写入即尝试提交（LostFocus 触发）。</summary>
        public string Text
        {
            get { return _text; }
            set
            {
                if (!SetField(ref _text, value)) return;
                Commit();
            }
        }

        /// <summary>从数据源回填（不触发 <c>commit</c>，不产生脏标记）。</summary>
        public void SetValue(int v)
        {
            _value = v;
            IsError = false;
            SetTextSilently(v.ToString(CultureInfo.InvariantCulture));
            if (_hasChoices)
            {
                _selectedChoice = FindChoice(v);
                RaisePropertyChanged("SelectedChoice");
            }
        }

        /// <summary>只显示一个不可编辑的占位文本（如「—」），范围提示同时清空。</summary>
        public void SetDisplayOnly(string text)
        {
            _text = text ?? string.Empty;
            _rangeTextOverride = string.Empty;
            IsError = false;
            RaisePropertyChanged("Text");
            RaisePropertyChanged("RangeText");
        }

        /// <summary>替换下拉候选；调用方应保证当前值也在候选里（否则显示为空）。</summary>
        public void SetChoices(IEnumerable<FieldChoice> choices)
        {
            _choices.Clear();
            if (choices != null)
            {
                foreach (FieldChoice c in choices)
                    if (c != null) _choices.Add(c);
            }
            HasChoices = _choices.Count > 0;
            _selectedChoice = _hasChoices ? FindChoice(_value) : null;
            RaisePropertyChanged("SelectedChoice");
        }

        /// <summary>覆盖右侧范围提示（如资源下拉里显示「原版」）；传 null 恢复 Min..Max。</summary>
        public void SetRangeText(string text)
        {
            _rangeTextOverride = text;
            RaisePropertyChanged("RangeText");
        }

        private FieldChoice FindChoice(int value)
        {
            for (int i = 0; i < _choices.Count; i++)
                if (_choices[i].Value == value) return _choices[i];
            return null;
        }

        private void SetTextSilently(string s)
        {
            if (_text == s) return;
            _text = s;
            RaisePropertyChanged("Text");
        }

        private void Commit()
        {
            string s = (_text ?? string.Empty).Trim();
            int v;
            if (!int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out v)
                || v < Min || v > Max)
            {
                Revert();
                return;
            }
            if (v == _value)
            {
                IsError = false;
                return;
            }
            bool accepted = _commit == null || _commit(v);
            if (!accepted)
            {
                Revert();
                return;
            }
            _value = v;
            IsError = false;
            if (_hasChoices) RaisePropertyChanged("SelectedChoice");
        }

        private void Revert()
        {
            IsError = true;
            string s = _value.ToString(CultureInfo.InvariantCulture);
            if (_text != s)
            {
                _text = s;
                RaisePropertyChanged("Text");
            }
        }
    }
}
