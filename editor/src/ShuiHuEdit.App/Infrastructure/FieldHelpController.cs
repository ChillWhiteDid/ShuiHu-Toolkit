using System;

namespace ShuiHuEdit.App.Infrastructure
{
    /// <summary>
    /// 字段说明条的通用选择状态：悬停字段优先，焦点字段作为回退；
    /// 聚焦到新字段时取消悬停，鼠标离开后回到焦点字段。
    /// 与 WPF 控件无关，使用说明条的页面可共用这套优先级规则。
    /// </summary>
    public sealed class FieldHelpController
    {
        /// <summary>当前键盘焦点对应的字段键；无焦点为 null。</summary>
        public object Focused { get; private set; }

        /// <summary>当前鼠标悬停对应的字段键；无悬停为 null。</summary>
        public object Hovered { get; private set; }

        /// <summary>当前说明条应显示的字段键：悬停优先，其次焦点。</summary>
        public object Active { get { return Hovered ?? Focused; } }

        /// <summary>记录焦点字段；聚焦到具体字段时清除悬停状态。返回状态是否变化。</summary>
        public bool SetFocused(object field)
        {
            if (ReferenceEquals(Focused, field)) return false;
            Focused = field;
            if (field != null) Hovered = null;
            return true;
        }

        /// <summary>记录悬停字段；传 null 表示鼠标离开。返回状态是否变化。</summary>
        public bool SetHovered(object field)
        {
            if (ReferenceEquals(Hovered, field)) return false;
            Hovered = field;
            return true;
        }

        /// <summary>清空焦点与悬停（例如没有选中项时）。返回状态是否变化。</summary>
        public bool Reset()
        {
            if (Focused == null && Hovered == null) return false;
            Focused = null;
            Hovered = null;
            return true;
        }
    }
}
