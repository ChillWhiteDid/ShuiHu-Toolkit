using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace ShuiHuEdit.App.Infrastructure
{
    /// <summary>
    /// 给数值 TextBox 增加「获得焦点后用鼠标滚轮调值」的行为。
    ///
    /// <para>交互约定：只有键盘焦点在输入框内才响应，避免滚动页面时误改；
    /// 普通滚轮 ±1、Shift ±10、Ctrl ±100；结果按 Minimum / Maximum 夹紧。
    /// 未显式设置范围时，使用 DataContext（人物/道具的 FieldEditor）实现的
    /// <see cref="INumericRangeProvider"/>。文本没有有效整数或没有范围时不动作。</para>
    ///
    /// <para>改完文本后会自动调用 TextBox.Text 绑定的 UpdateSource；无绑定的页面
    /// （存档页）可监听 <see cref="ValueChangedEvent"/> 走自己的校验/提交路径。</para>
    /// </summary>
    public static class NumericWheel
    {
        /// <summary>是否启用该 TextBox 的滚轮调值。</summary>
        public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
            "IsEnabled", typeof(bool), typeof(NumericWheel),
            new PropertyMetadata(false, OnIsEnabledChanged));

        /// <summary>允许的最小值；NaN = 未设置（尝试用 DataContext 的 INumericRangeProvider）。</summary>
        public static readonly DependencyProperty MinimumProperty = DependencyProperty.RegisterAttached(
            "Minimum", typeof(double), typeof(NumericWheel),
            new PropertyMetadata(double.NaN));

        /// <summary>允许的最大值；NaN = 未设置。</summary>
        public static readonly DependencyProperty MaximumProperty = DependencyProperty.RegisterAttached(
            "Maximum", typeof(double), typeof(NumericWheel),
            new PropertyMetadata(double.NaN));

        /// <summary>滚轮已把文本改成新值（并尝试更新 Text 绑定）后抬起，冒泡路由事件。</summary>
        public static readonly RoutedEvent ValueChangedEvent = EventManager.RegisterRoutedEvent(
            "ValueChanged", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(NumericWheel));

        public static bool GetIsEnabled(DependencyObject d) { return (bool)d.GetValue(IsEnabledProperty); }
        public static void SetIsEnabled(DependencyObject d, bool value) { d.SetValue(IsEnabledProperty, value); }

        public static double GetMinimum(DependencyObject d) { return (double)d.GetValue(MinimumProperty); }
        public static void SetMinimum(DependencyObject d, double value) { d.SetValue(MinimumProperty, value); }

        public static double GetMaximum(DependencyObject d) { return (double)d.GetValue(MaximumProperty); }
        public static void SetMaximum(DependencyObject d, double value) { d.SetValue(MaximumProperty, value); }

        /// <summary>一次设置整数上下界（存档/地图等显式范围用）。</summary>
        public static void SetRange(DependencyObject d, long min, long max)
        {
            SetMinimum(d, (double)min);
            SetMaximum(d, (double)max);
        }

        public static void AddValueChangedHandler(DependencyObject d, RoutedEventHandler handler)
        {
            UIElement element = d as UIElement;
            if (element != null && handler != null) element.AddHandler(ValueChangedEvent, handler);
        }

        public static void RemoveValueChangedHandler(DependencyObject d, RoutedEventHandler handler)
        {
            UIElement element = d as UIElement;
            if (element != null && handler != null) element.RemoveHandler(ValueChangedEvent, handler);
        }

        private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            TextBox box = d as TextBox;
            if (box == null) return;
            box.PreviewMouseWheel -= OnPreviewMouseWheel;
            if ((bool)e.NewValue) box.PreviewMouseWheel += OnPreviewMouseWheel;
        }

        private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            TextBox box = sender as TextBox;
            if (box == null || e.Handled || !box.IsEnabled || box.IsReadOnly) return;
            if (!box.IsKeyboardFocusWithin || box.AcceptsReturn) return;

            long current;
            if (!TryParse(box.Text, out current)) return;

            long min, max;
            if (!TryGetRange(box, out min, out max)) return;

            long step = GetStep();
            long target = e.Delta > 0 ? current + step : current - step;
            if (target < min) target = min;
            if (target > max) target = max;

            if (target == current)
            {
                e.Handled = true;
                return;
            }

            string text = target.ToString(CultureInfo.InvariantCulture);
            box.Text = text;
            box.CaretIndex = text.Length;

            BindingExpression binding = box.GetBindingExpression(TextBox.TextProperty);
            if (binding != null) binding.UpdateSource();

            box.RaiseEvent(new RoutedEventArgs(ValueChangedEvent, box));
            e.Handled = true;
        }

        private static long GetStep()
        {
            return GetStepForModifiers(Keyboard.Modifiers);
        }

        /// <summary>按修饰键取步长（Ctrl 优先于 Shift）；独立方法便于 smoke 直接验证。</summary>
        internal static long GetStepForModifiers(ModifierKeys mods)
        {
            if ((mods & ModifierKeys.Control) != 0) return 100;
            if ((mods & ModifierKeys.Shift) != 0) return 10;
            return 1;
        }

        private static bool TryParse(string text, out long value)
        {
            return long.TryParse((text ?? string.Empty).Trim(), NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out value);
        }

        private static bool TryGetRange(TextBox box, out long min, out long max)
        {
            double minValue = GetMinimum(box);
            double maxValue = GetMaximum(box);
            INumericRangeProvider provider = box.DataContext as INumericRangeProvider;
            if (double.IsNaN(minValue) || double.IsNaN(maxValue))
            {
                if (provider == null) { min = 0; max = 0; return false; }
                if (double.IsNaN(minValue)) minValue = provider.Minimum;
                if (double.IsNaN(maxValue)) maxValue = provider.Maximum;
            }
            if (double.IsNaN(minValue) || double.IsNaN(maxValue) || minValue > maxValue)
            {
                min = 0;
                max = 0;
                return false;
            }
            // 这里的所有范围都远小于 double 能精确表示的整数上界（2^53）。
            min = (long)Math.Round(minValue, MidpointRounding.AwayFromZero);
            max = (long)Math.Round(maxValue, MidpointRounding.AwayFromZero);
            return true;
        }
    }
}
