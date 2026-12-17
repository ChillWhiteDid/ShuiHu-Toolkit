using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using ShuiHuEdit.App.Infrastructure;
using ShuiHuEdit.App.Services;
using ShuiHuEdit.App.ViewModels;
using ShuiHuEdit.App.ViewModels.Human;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.Views
{
    /// <summary>
    /// 人物编辑页（P5）：HUMAN.HUM 的 72 个职业基础值 / 成长率 + 内嵌技能树面板（草图 §13.4）。
    ///
    /// <para>本类只做四件事：懒建 <see cref="HumanPageViewModel"/>（壳在构造后才 <c>Attach</c> 上下文）、
    /// 同步脏标记与上下文统计、把工具条/页内按钮转成 ViewModel 调用、按需重建内嵌技能树面板。</para>
    /// </summary>
    public partial class HumanPage : PageBase
    {
        private HumanPageViewModel _vm;
        private SkillOverlayWorkspace _overlayWorkspace;
        private string _overlayWorkspaceGameDir;

        public HumanPage()
        {
            InitializeComponent();
        }

        public override string Title { get { return "人物编辑"; } }

        public override string Subtitle { get { return "HUMAN.HUM · 72 个职业的基础值 / 成长率（游戏本体数据）"; } }

        /// <summary>人物编辑页可写（改游戏本体职业表）。</summary>
        public override bool CanWrite { get { return true; } }

        public override string WriteLabel { get { return "写入人物表"; } }

        private HumanPageViewModel Vm
        {
            get
            {
                if (_vm != null) return _vm;
                if (Ctx == null) return null;
                _vm = new HumanPageViewModel(Ctx);
                _vm.PropertyChanged += OnVmPropertyChanged;
                DataContext = _vm;
                return _vm;
            }
        }

        public override void OnActivated()
        {
            base.OnActivated();
            HumanPageViewModel vm = Vm;
            if (vm == null) return;
            vm.EnsureLoaded();
            SyncFromVm();
            EnsureOverlayWorkspace();
            RebuildSkillPanel();
        }

        public override void OnDirectoryChanged()
        {
            HumanPageViewModel vm = Vm;
            if (vm == null) return;
            vm.OnDirectoryChanged();
            SyncFromVm();
            _overlayWorkspace = null;
            _overlayWorkspaceGameDir = null;
            EnsureOverlayWorkspace();
            RebuildSkillPanel();
        }

        public override void Reload()
        {
            HumanPageViewModel vm = Vm;
            if (vm == null) return;
            vm.ReloadFromDisk();
            if (_overlayWorkspace != null) _overlayWorkspace.ReloadAll();
            SyncFromVm();
            RebuildSkillPanel();
        }

        public override bool RequestWrite()
        {
            HumanPageViewModel vm = Vm;
            if (vm == null) return false;
            bool ok = vm.RequestWrite(Window.GetWindow(this));
            SyncFromVm();
            return ok;
        }

        public override bool RequestRestore()
        {
            HumanPageViewModel vm = Vm;
            if (vm == null) return false;
            bool ok = vm.RequestRestore(Window.GetWindow(this));
            SyncFromVm();
            return ok;
        }

        private void OnVmPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "SelectedProfession")
            {
                RebuildSkillPanel();
                SyncFromVm();
                return;
            }
            if (e.PropertyName == "IsDirty" || e.PropertyName == "ContextStatusText") SyncFromVm();
        }

        /// <summary>
        /// 取得当前游戏目录对应的拓展工作区（logic-skills 文档 + MAN/EFFECT 清单）。
        /// 同一游戏目录内复用（保留未保存的拓展修改）；换了目录/外壳目录变空时重建。
        /// </summary>
        private SkillOverlayWorkspace EnsureOverlayWorkspace()
        {
            if (Ctx == null || Ctx.Dir == null || !Ctx.Dir.IsValid)
            {
                _overlayWorkspace = null;
                _overlayWorkspaceGameDir = null;
                return null;
            }
            string key = Ctx.Dir.Directory ?? string.Empty;
            if (_overlayWorkspace == null ||
                !string.Equals(key, _overlayWorkspaceGameDir, StringComparison.OrdinalIgnoreCase))
            {
                _overlayWorkspace = new SkillOverlayWorkspace(Ctx);
                _overlayWorkspaceGameDir = key;
            }
            return _overlayWorkspace;
        }

        private void SyncFromVm()
        {
            if (_vm == null) return;
            IsDirty = _vm.IsDirty;
            SetContextStatus(_vm.ContextStatusText);
        }

        // ------------------------------------------------------------ 页内按钮

        /// <summary>
        /// 把右列「技能树」面板重新绑到当前职业：面板与人物页共用同一个 <c>ShHuman</c> 实例，
        /// 面板里的改动只写内存；落盘仍走本页顶部「写入人物表」。
        /// </summary>
        private void RebuildSkillPanel()
        {
            HumanPageViewModel vm = _vm;
            if (SkillPanel == null) return;
            if (vm == null || vm.Human == null || vm.SelectedProfessionId < 0)
            {
                SkillPanel.DataContext = null;
                return;
            }

            int cls = vm.SelectedProfessionId;
            SkillOverlayWorkspace workspace = EnsureOverlayWorkspace();
            SkillPanel.DataContext = new SkillTreeViewModel(vm.Human, cls,
                delegate
                {
                    if (_vm != null) _vm.OnExternalSkillEdit();
                    SyncFromVm();
                }, workspace);
        }

        private void OnReloadClick(object sender, RoutedEventArgs e)
        {
            Reload();
        }

        /// <summary>字段输入框里按回车 = 失焦提交。</summary>
        private void OnFieldKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            var element = sender as UIElement;
            if (element == null) return;
            element.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            e.Handled = true;
        }
    }
}
