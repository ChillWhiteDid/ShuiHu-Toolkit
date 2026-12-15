using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ShuiHuEdit.App.ViewModels.Human;

namespace ShuiHuEdit.App.Views.Human
{
    /// <summary>
    /// 技能树面板（内嵌在人物编辑页右列）。DataContext 由宿主页面设为 <see cref="SkillTreeViewModel"/>。
    ///
    /// <para>只改内存（与人物页共用同一个 ShHuman 实例）；落盘在人物页顶部工具条「写入人物表」。</para>
    /// </summary>
    public partial class SkillTreePanel : UserControl
    {
        public SkillTreePanel()
        {
            InitializeComponent();
        }

        private SkillTreeViewModel Vm { get { return DataContext as SkillTreeViewModel; } }

        /// <summary>请求预览当前技能的特效（参数 = 职业 id, 技能记录下标）；由宿主页面接住并弹窗。</summary>
        public event Action<int, int> PreviewEffectRequested;

        private void OnPreviewEffectClick(object sender, RoutedEventArgs e)
        {
            SkillTreeViewModel vm = Vm;
            if (vm == null || !vm.HasSelection)
            {
                MessageBox.Show("请先选择要预览的技能。", "ShuiHuEdit — 效果预览",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (PreviewEffectRequested != null) PreviewEffectRequested(vm.ClassIndex, vm.SelectedIndex);
        }

        /// <summary>字段输入框里按回车 = 失焦提交（与人物页字段一致的交互）。</summary>
        private void OnFieldKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            var element = sender as UIElement;
            if (element == null) return;
            element.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            e.Handled = true;
        }

        /// <summary>整条导入：选源职业 / 源技能，把其 58 B 整条覆盖到当前选中技能。</summary>
        private void OnImportClick(object sender, RoutedEventArgs e)
        {
            SkillTreeViewModel vm = Vm;
            if (vm == null || !vm.HasSelection)
            {
                MessageBox.Show("请先选择要被覆盖的目标技能。", "ShuiHuEdit — 整条导入",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dlg = new Views.Dialogs.SkillImportWindow(vm.Human, vm.ClassIndex, vm.SelectedIndex, vm.SelectedInfo)
            {
                Owner = Window.GetWindow(this)
            };
            if (dlg.ShowDialog() != true) return;

            if (!vm.ImportFrom(dlg.SourceClass, dlg.SourceSkillIndex))
            {
                MessageBox.Show("导入失败（源技能参数非法）。", "ShuiHuEdit — 整条导入",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        /// <summary>把本面板改过的技能字段还原成本页载入时的样子（只影响本职业内存）。</summary>
        private void OnResetClick(object sender, RoutedEventArgs e)
        {
            SkillTreeViewModel vm = Vm;
            if (vm == null) return;
            if (vm.ChangedCount == 0)
            {
                MessageBox.Show("目前没有技能修改。", "ShuiHuEdit — 技能",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            vm.ResetWindowEdits();
        }
    }
}