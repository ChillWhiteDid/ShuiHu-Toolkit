using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ShuiHuEdit.App.Services;
using ShuiHuEdit.App.ViewModels;

namespace ShuiHuEdit.App.Views
{
    /// <summary>
    /// 主窗口（壳）：工具条 + 左导航 + 页面区 + 状态栏。
    /// 页面全部是 UserControl（实现 <see cref="Infrastructure.IPage"/>），由壳按导航切换。
    /// </summary>
    public partial class ShellWindow : Window
    {
        private readonly ShellViewModel _vm;
        private bool _closing;

        public ShellWindow()
        {
            InitializeComponent();

            _vm = new ShellViewModel();
            DataContext = _vm;

            RestoreWindowGeometry();

            // 左导航分组（Group 属性 → 分组标题）
            var view = new ListCollectionView(_vm.NavItems);
            view.GroupDescriptions.Add(new PropertyGroupDescription("Group"));
            NavList.ItemsSource = view;
            NavList.SelectedItem = _vm.CurrentNav;

            _vm.PropertyChanged += VmOnPropertyChanged;

            Closing += OnClosing;
            Loaded += OnLoaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            // 首次启动没有游戏目录时，直接把焦点给路径框，方便用户马上选目录
            if (!_vm.HasGameDirectory)
            {
                var tb = FindFirstTextBox();
                if (tb != null) tb.Focus();
            }
        }

        private TextBox FindFirstTextBox()
        {
            // 工具条第一个 TextBox 就是「游戏目录」框
            return FindChild<TextBox>(this);
        }

        private static T FindChild<T>(DependencyObject parent) where T : DependencyObject
        {
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < n; i++)
            {
                DependencyObject child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                T hit = child as T;
                if (hit != null) return hit;
                T deep = FindChild<T>(child);
                if (deep != null) return deep;
            }
            return null;
        }

        private void RestoreWindowGeometry()
        {
            AppSettings s = App.Settings;
            if (s == null) return;
            Width = Math.Max(MinWidth, s.WindowWidth);
            Height = Math.Max(MinHeight, s.WindowHeight);

            if (!double.IsNaN(s.WindowLeft) && !double.IsNaN(s.WindowTop))
            {
                // 只接受落在当前虚拟屏幕内的位置（防止显示器换了导致窗口跑到屏幕外）
                double vx = SystemParameters.VirtualScreenLeft;
                double vy = SystemParameters.VirtualScreenTop;
                double vw = SystemParameters.VirtualScreenWidth;
                double vh = SystemParameters.VirtualScreenHeight;
                if (s.WindowLeft >= vx - 50 && s.WindowLeft < vx + vw - 100 &&
                    s.WindowTop >= vy - 30 && s.WindowTop < vy + vh - 100)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual;
                    Left = s.WindowLeft;
                    Top = s.WindowTop;
                }
            }
            if (s.WindowMaximized) WindowState = WindowState.Maximized;
        }

        private void VmOnPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "CurrentNav" || e.PropertyName == "CurrentPage")
            {
                if (!ReferenceEquals(NavList.SelectedItem, _vm.CurrentNav))
                {
                    NavList.SelectedItem = _vm.CurrentNav;
                }
            }
        }

        private void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var item = NavList.SelectedItem as NavItemViewModel;
            if (item == null) return;
            _vm.NavigateTo(item);
        }

        private void OnClosing(object sender, CancelEventArgs e)
        {
            if (_closing) return;
            _closing = true;
            try { _vm.OnWindowClosing(this); }
            catch (Exception) { /* 关闭时不再骚扰用户 */ }
        }
    }
}