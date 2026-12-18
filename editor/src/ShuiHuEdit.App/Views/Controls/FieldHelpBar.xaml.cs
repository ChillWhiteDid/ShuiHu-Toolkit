using System.Windows;
using System.Windows.Controls;

namespace ShuiHuEdit.App.Views.Controls
{
    /// <summary>
    /// 通用字段说明条控件：只负责展示标题、字段说明和可选告警。
    /// 说明条何时打开、显示哪个字段由宿主决定；字段键的悬停/焦点优先级
    /// 可复用 <see cref="Infrastructure.FieldHelpController"/>。
    /// </summary>
    public partial class FieldHelpBar : UserControl
    {
        public FieldHelpBar()
        {
            InitializeComponent();
            Visibility = Visibility.Collapsed;
        }

        /// <summary>是否显示说明条。</summary>
        public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(
            "IsOpen", typeof(bool), typeof(FieldHelpBar), new PropertyMetadata(false, OnIsOpenChanged));

        /// <summary>标题（如「类别说明」「字段说明」）。</summary>
        public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
            "Title", typeof(string), typeof(FieldHelpBar), new PropertyMetadata(string.Empty));

        /// <summary>说明正文。</summary>
        public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
            "Text", typeof(string), typeof(FieldHelpBar), new PropertyMetadata(string.Empty));

        /// <summary>告警正文；HasWarning=false 时不显示。</summary>
        public static readonly DependencyProperty WarningTextProperty = DependencyProperty.Register(
            "WarningText", typeof(string), typeof(FieldHelpBar), new PropertyMetadata(string.Empty));

        /// <summary>是否显示黄色告警行。</summary>
        public static readonly DependencyProperty HasWarningProperty = DependencyProperty.Register(
            "HasWarning", typeof(bool), typeof(FieldHelpBar), new PropertyMetadata(false));

        public bool IsOpen
        {
            get { return (bool)GetValue(IsOpenProperty); }
            set { SetValue(IsOpenProperty, value); }
        }

        private static void OnIsOpenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((FieldHelpBar)d).Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed;
        }

        public string Title
        {
            get { return (string)GetValue(TitleProperty); }
            set { SetValue(TitleProperty, value); }
        }

        public string Text
        {
            get { return (string)GetValue(TextProperty); }
            set { SetValue(TextProperty, value); }
        }

        public string WarningText
        {
            get { return (string)GetValue(WarningTextProperty); }
            set { SetValue(WarningTextProperty, value); }
        }

        public bool HasWarning
        {
            get { return (bool)GetValue(HasWarningProperty); }
            set { SetValue(HasWarningProperty, value); }
        }
    }
}
