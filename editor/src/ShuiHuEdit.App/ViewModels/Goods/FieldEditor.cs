using System;
using System.Globalization;
using ShuiHuEdit.App.Infrastructure;

namespace ShuiHuEdit.App.ViewModels.Goods
{
    /// <summary>
    /// 一个「标签 + 数值输入框 + 范围提示」编辑单元（道具页右列字段编辑面板用，草图 §3.4）。
    ///
    /// <para>校验策略：绑定走 <c>TextBox.Text</c> 的默认 LostFocus 触发器；失焦时解析并做范围检查，
    /// 非法输入**不写数据**，直接把显示值还原成上一个合法值并置 <see cref="IsError"/>
    /// （模板用主题的 <c>Brush.Danger</c> 描边提示，见 <c>Views\GoodsPage.xaml</c> 的 <c>Style FieldBox</c>）。</para>
    ///
    /// <para><see cref="SetValue"/> 用于从 Core 回填（换选中行 / 写盘后刷新），不会触发 <c>commit</c>，
    /// 因此不会产生「回填即改」的脏标记。</para>
    /// </summary>
    public sealed class FieldEditor : ObservableObject, INumericRangeProvider
    {
        private readonly Func<int, bool> _commit;
        private string _text = "0";
        private bool _isError;
        private bool _isEnabled = true;
        private int _value;

        /// <param name="label">字段中文标签（如「攻击力」）。</param>
        /// <param name="min">允许下限（含）。</param>
        /// <param name="max">允许上限（含）。</param>
        /// <param name="commit">合法值回调：返回 true 表示已接受；false 表示被底层拒绝（会还原显示值）。</param>
        /// <param name="hint">悬停提示（字段功能说明，可空）。</param>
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

        /// <summary>悬停提示：字段功能说明（无提示时为 null）；偏移/公式等技术说明见文档。</summary>
        public string Hint { get; private set; }

        /// <summary>允许下限（含）。</summary>
        public int Min { get; private set; }

        /// <summary>允许上限（含）。</summary>
        public int Max { get; private set; }

        /// <summary>输入框右侧常显的范围提示（如 <c>0..255</c>）。</summary>
        public string RangeText
        {
            get
            {
                return Min.ToString(CultureInfo.InvariantCulture) + ".." +
                       Max.ToString(CultureInfo.InvariantCulture);
            }
        }

        int INumericRangeProvider.Minimum { get { return Min; } }
        int INumericRangeProvider.Maximum { get { return Max; } }

        /// <summary>当前已接受的数值（不在 range 内时保持上一次合法值）。</summary>
        public int Value { get { return _value; } }

        /// <summary>上一次输入非法（模板据此染红描边）。</summary>
        public bool IsError
        {
            get { return _isError; }
            private set { SetField(ref _isError, value); }
        }

        /// <summary>输入框是否可用（人类编辑页的「移动成长率」占位格会置 false）。</summary>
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

        /// <summary>只显示一个不可编辑的占位文本（如「—」）。</summary>
        public void SetDisplayOnly(string text)
        {
            _text = text ?? string.Empty;
            IsError = false;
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
        }

        /// <summary>还原为上一个合法值并标记这次输入非法。</summary>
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
