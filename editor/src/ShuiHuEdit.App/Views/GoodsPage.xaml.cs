using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using ShuiHuEdit.App.Infrastructure;
using ShuiHuEdit.App.ViewModels;

namespace ShuiHuEdit.App.Views
{
    /// <summary>
    /// 道具页（P5）：GOODS.DAB 200 件道具的表格 + 右列字段编辑面板（草图 §3）。
    ///
    /// <para>本类只做三件事：懒建 <see cref="GoodsPageViewModel"/>（壳在构造后才 <c>Attach</c> 上下文）、
    /// 把 ViewModel 的脏标记/上下文统计同步给壳、把工具栏与页内按钮转成 ViewModel 的写入/恢复调用。
    /// 数据读写语义全在 Core（<c>ShGoods</c>）与 ViewModel 里。</para>
    /// </summary>
    public partial class GoodsPage : PageBase
    {
        private GoodsPageViewModel _vm;

        public GoodsPage()
        {
            InitializeComponent();
        }

        public override string Title { get { return "道具"; } }

        public override string Subtitle
        {
            get
            {
                // 动态显示当前道具表文件名：GOODS.DAB（繁体，游戏加载）/ GOODS.BIG/.DAT（简体副本，不加载）
                string path = Ctx == null || Ctx.Dir == null ? null : Ctx.Dir.SelectedGoodsPath;
                string name = string.IsNullOrEmpty(path) ? "GOODS.DAB" : System.IO.Path.GetFileName(path);
                string suffix = string.Equals(name, "GOODS.DAB", StringComparison.OrdinalIgnoreCase)
                    ? ""
                    : "（简体副本 · 游戏实际加载的是 GOODS.DAB）";
                return name + " · 200 件道具的数值与分类（游戏本体数据）" + suffix;
            }
        }

        /// <summary>道具页可写（改游戏本体道具表）。</summary>
        public override bool CanWrite { get { return true; } }

        public override string WriteLabel { get { return "写入道具表"; } }

        /// <summary>ViewModel（首次访问时创建；Ctx 未注入前返回 null）。</summary>
        private GoodsPageViewModel Vm
        {
            get
            {
                if (_vm != null) return _vm;
                if (Ctx == null) return null;
                _vm = new GoodsPageViewModel(Ctx);
                _vm.PropertyChanged += OnVmPropertyChanged;
                DataContext = _vm;
                return _vm;
            }
        }

        public override void OnActivated()
        {
            base.OnActivated();
            GoodsPageViewModel vm = Vm;
            if (vm == null) return;
            vm.EnsureLoaded();
            SyncFromVm();
        }

        public override void OnDirectoryChanged()
        {
            GoodsPageViewModel vm = Vm;
            if (vm == null) return;
            vm.OnDirectoryChanged();
            SyncFromVm();
        }

        public override void Reload()
        {
            GoodsPageViewModel vm = Vm;
            if (vm == null) return;
            vm.ReloadFromDisk();
            SyncFromVm();
        }

        public override bool RequestWrite()
        {
            GoodsPageViewModel vm = Vm;
            if (vm == null) return false;
            bool ok = vm.RequestWrite(Window.GetWindow(this));
            SyncFromVm();
            return ok;
        }

        public override bool RequestRestore()
        {
            GoodsPageViewModel vm = Vm;
            if (vm == null) return false;
            bool ok = vm.RequestRestore(Window.GetWindow(this));
            SyncFromVm();
            return ok;
        }

        private void OnVmPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "IsDirty" || e.PropertyName == "ContextStatusText") SyncFromVm();
        }

        /// <summary>把 ViewModel 的脏标记与上下文统计同步给壳（状态栏）。</summary>
        private void SyncFromVm()
        {
            if (_vm == null) return;
            IsDirty = _vm.IsDirty;
            SetContextStatus(_vm.ContextStatusText);
        }

        // ------------------------------------------------------------ 页内按钮

        /// <summary>
        /// 字段输入框里按回车 = 失焦提交（绑定走 LostFocus，回车本身不移动焦点会让人以为没生效）。
        /// </summary>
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
