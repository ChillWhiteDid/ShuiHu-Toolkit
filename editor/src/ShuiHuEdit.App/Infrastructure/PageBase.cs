using System;
using System.Windows.Controls;
using ShuiHuEdit.App.Services;

namespace ShuiHuEdit.App.Infrastructure
{
    /// <summary>
    /// 页面基类：把 <see cref="IPage"/> 的样板（脏标记、状态栏同步、属性通知）集中一次，
    /// 页面只需覆写自己关心的成员。
    ///
    /// <para>XAML 写法：根元素用 <c>&lt;infra:PageBase x:Class="ShuiHuEdit.App.Views.XXX"&gt;</c>。</para>
    /// </summary>
    public abstract class PageBase : UserControl, IPage
    {
        private bool _isDirty;
        private string _contextStatus = string.Empty;

        protected PageBase()
        {
        }

        /// <summary>页面上下文（由壳注入）。</summary>
        protected PageContext Ctx { get; private set; }

        /// <summary>由壳在构造后调用一次，注入上下文。</summary>
        internal void Attach(PageContext context)
        {
            Ctx = context;
        }

        public abstract string Title { get; }

        public virtual string Subtitle { get { return string.Empty; } }

        public bool IsDirty
        {
            get { return _isDirty; }
            protected set
            {
                if (_isDirty == value) return;
                _isDirty = value;
                RaiseStateChanged();
            }
        }

        public string ContextStatus
        {
            get { return _contextStatus; }
            protected set
            {
                if (_contextStatus == value) return;
                _contextStatus = value;
                RaiseStateChanged();
            }
        }

        public event EventHandler StateChanged;

        /// <summary>更新状态栏「上下文统计」（页面自己概括数据规模）。</summary>
        protected void SetContextStatus(string text)
        {
            ContextStatus = text;
        }

        protected void RaiseStateChanged()
        {
            EventHandler h = StateChanged;
            if (h != null) h(this, EventArgs.Empty);
        }

        public virtual void OnActivated() { }

        public virtual void OnDeactivated() { }

        public virtual void OnDirectoryChanged() { }

        public virtual void Reload() { }

        public virtual bool CanWrite { get { return false; } }

        public virtual string WriteLabel { get { return "写入"; } }

        public virtual bool RequestWrite() { return false; }

        public virtual bool RequestRestore() { return false; }

        /// <summary>在状态栏/页内提示一条信息（不弹窗）。</summary>
        protected void Notify(string message)
        {
            if (Ctx != null) Ctx.Status.Notify(message);
        }

        /// <summary>在状态栏记录最近一次操作（如「改 林沖.等级 12→13」）。</summary>
        protected void SetLastOperation(string text)
        {
            if (Ctx != null) Ctx.Status.LastOperation = text;
        }

        /// <summary>统一的错误提示（页面级弹窗 + 状态栏）。</summary>
        protected void ShowError(string title, string message)
        {
            if (Ctx != null) Ctx.Status.Notify(title + "：" + message);
            System.Windows.MessageBox.Show(message, "ShuiHuEdit — " + title,
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
        }
    }
}