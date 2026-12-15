using System;
using System.Globalization;
using ShuiHuEdit.App.Infrastructure;

namespace ShuiHuEdit.App.ViewModels.Human
{
    /// <summary>
    /// 一个「标签 + 数值输入框 + 范围提示」编辑单元（人物编辑页与技能树子窗共用）。
    ///
    /// <para>校验策略与道具页一致：绑定走 <c>TextBox.Text</c> 的默认 LostFocus 触发器，失焦时解析 + 范围检查；
    /// 非法输入**不写数据**，把显示值还原成上一个合法值并置 <see cref="IsError"/>（模板用主题 <c>Brush.Danger</c> 描边）。</para>
    /// </summary>
    public sealed class FieldEditor : ObservableObject
    {
        private readonly Func<int, bool> _commit;
        private string _text = "0";
        private string _rangeTextOverride;
        private bool _isError;
        private bool _isEnabled = true;
        private int _value;

        /// <param name="label">字段中文标签（如「最大体力」）。</param>
        /// <param name="min">允许下限（含）。</param>
        /// <param name="max">允许上限（含）。</param>
        /// <param name="commit">合法值回调：返回 true 表示已接受；false 表示被底层拒绝（会还原显示值）。</param>
        /// <param name="hint">悬停提示（字段详细释义，可空）。</param>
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

        /// <summary>悬停提示：字段详细释义（偏移/含义/对预览的影响），无提示时为 null。</summary>
        public string Hint { get; private set; }

        /// <summary>允许下限（含）。</summary>
        public int Min { get; private set; }

        /// <summary>允许上限（含）。</summary>
        public int Max { get; private set; }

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

        /// <summary>输入框是否可用（「移动成长率」占位格置 false）。</summary>
        public bool IsEnabled
        {
            get { return _isEnabled; }
            set { SetField(ref _isEnabled, value); }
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
            string s = v.ToString(CultureInfo.InvariantCulture);
            if (_text != s)
            {
                _text = s;
                RaisePropertyChanged("Text");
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