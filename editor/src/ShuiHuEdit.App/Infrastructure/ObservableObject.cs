using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ShuiHuEdit.App.Infrastructure
{
    /// <summary>MVVM 最小基类：属性变更通知。不引第三方 MVVM 库。</summary>
    public abstract class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected void RaisePropertyChanged([CallerMemberName] string name = null)
        {
            PropertyChangedEventHandler h = PropertyChanged;
            if (h != null) h(this, new PropertyChangedEventArgs(name));
        }

        /// <summary>值变化时赋值并发通知；返回是否真的变了。</summary>
        protected bool SetField<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (System.Collections.Generic.EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            RaisePropertyChanged(name);
            return true;
        }
    }
}
