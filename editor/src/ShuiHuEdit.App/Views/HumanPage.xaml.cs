using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using ShuiHuEdit.App.Infrastructure;
using ShuiHuEdit.App.ViewModels;
using ShuiHuEdit.App.ViewModels.Human;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.Views
{
    /// <summary>
    /// 人物编辑页（P5）：HUMAN.HUM 的 72 个职业基础值 / 成长率 + 技能树子窗（草图 §13.4）。
    ///
    /// <para>本类只做四件事：懒建 <see cref="HumanPageViewModel"/>（壳在构造后才 <c>Attach</c> 上下文）、
    /// 同步脏标记与上下文统计、把工具条/页内按钮转成 ViewModel 调用、按需打开技能树子窗。</para>
    /// </summary>
    public partial class HumanPage : PageBase
    {
        private HumanPageViewModel _vm;

        public HumanPage()
        {
            InitializeComponent();
            SkillPanel.PreviewEffectRequested += OnPreviewEffectRequested;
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
            RebuildSkillPanel();
        }

        public override void OnDirectoryChanged()
        {
            HumanPageViewModel vm = Vm;
            if (vm == null) return;
            vm.OnDirectoryChanged();
            SyncFromVm();
            RebuildSkillPanel();
        }

        public override void Reload()
        {
            HumanPageViewModel vm = Vm;
            if (vm == null) return;
            vm.ReloadFromDisk();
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
            SkillPanel.DataContext = new SkillTreeViewModel(vm.Human, cls,
                delegate
                {
                    if (_vm != null) _vm.OnExternalSkillEdit();
                    SyncFromVm();
                });
        }

        /// <summary>
        /// 技能释放预览：临时等距地图 + 人物释放动作（MAN.LIB，动作码 0 + 技能 +0x03 的组 k）
        /// + 必杀技特效（EFFECT.LIB，技能 +0x06 的特效号/SE − 1；SE = 0 时没有特效只播动作）。
        /// 只读，不写任何文件。
        /// </summary>
        private void OnPreviewEffectRequested(int cls, int skillIndex)
        {
            HumanPageViewModel vm = _vm;
            if (vm == null || vm.Human == null) return;

            string dataDir = Ctx != null && Ctx.Dir != null ? Ctx.Dir.DataDirectory : null;
            if (string.IsNullOrEmpty(dataDir))
            {
                MessageBox.Show("请先在工具条选择游戏目录（预览需要 Data\\MAN.LIB / EFFECT.LIB 与 DEFAULT.PAL）。",
                    "ShuiHuEdit — 效果预览", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            ShPal pal;
            if (ShPal.Load(System.IO.Path.Combine(dataDir, "DEFAULT.PAL"), out pal) != 0)
            {
                MessageBox.Show("找不到或读不了 " + System.IO.Path.Combine(dataDir, "DEFAULT.PAL") + "。",
                    "ShuiHuEdit — 效果预览", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            ShMan man;
            int manRc = ShMan.Open(System.IO.Path.Combine(dataDir, "MAN.LIB"), out man);
            if (manRc != 0)
            {
                MessageBox.Show("打不开 " + System.IO.Path.Combine(dataDir, "MAN.LIB") + "（Core 返回 " + manRc + "）。",
                    "ShuiHuEdit — 效果预览", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            int sid = vm.Human.SkillSid(cls, skillIndex);
            string skillName = NamesData.SkillName(sid);
            int se = vm.Human.SkillAoe(cls, skillIndex);   // +0x06 = 特效号/SE（0 = 无特效）
            int groupK = vm.Human.SkillAction(cls, skillIndex);

            ShEffect eff = null;
            try
            {
                if (se > 0)
                {
                    int effRc = ShEffect.Open(System.IO.Path.Combine(dataDir, "EFFECT.LIB"), out eff);
                    if (effRc != 0) eff = null; // 特效库缺失：仍可预览人物动作
                }

                string title = "技能释放预览 — " + skillName;
                string info = NamesData.CharName(cls) + "（职业 " + cls + "）· SID " + sid +
                              " · 类别 " + vm.Human.SkillCat(cls, skillIndex) +
                              " · 学习等级 " + vm.Human.SkillLevel(cls, skillIndex) +
                              " · 范围半径 " + vm.Human.SkillRange(cls, skillIndex) +
                              " · 射程 " + vm.Human.SkillReach(cls, skillIndex) +
                              " · 最小射程 " + vm.Human.SkillMinReach(cls, skillIndex) +
                              "\r\n动作组 " + groupK + "（MAN.LIB 动作码 0）；" +
                              (se > 0
                                   ? "特效号/SE " + se + "（EFFECT.LIB 第 " + se + " 号）"
                                   : "该技能没有特效（特效号/SE = 0），只播放人物动作") +
                              "\r\n背景为代码绘制的临时等距格子（与游戏 46×23 投影一致），不代表真实关卡。";

                var win = new Views.Dialogs.SkillPlayPreviewWindow(pal, man, eff, cls, 0, groupK,
                    se > 0 ? se - 1 : -1,
                    vm.Human.SkillReach(cls, skillIndex),
                    vm.Human.SkillMinReach(cls, skillIndex),
                    vm.Human.SkillRange(cls, skillIndex),
                    vm.Human.SkillCat(cls, skillIndex),
                    title, info)
                {
                    Owner = Window.GetWindow(this)
                };
                win.ShowDialog();
            }
            finally
            {
                if (eff != null) eff.Close();
                man.Close();
            }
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