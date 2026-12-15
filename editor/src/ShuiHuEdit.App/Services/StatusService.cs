using ShuiHuEdit.App.Infrastructure;

namespace ShuiHuEdit.App.Services
{
    /// <summary>
    /// 状态栏/即时提示的共享状态（壳与各页都通过它刷新）。
    /// 对应草图 §1.5：当前文件 / 脏标记 / 上下文统计 / 游戏进程提示 / 最近操作。
    /// </summary>
    public sealed class StatusService : ObservableObject
    {
        private string _currentFile = string.Empty;
        private string _contextStats = string.Empty;
        private string _lastOperation = string.Empty;
        private string _message = string.Empty;
        private bool _isDirty;

        /// <summary>当前打开的文件名（hover 显示全路径由壳处理）。</summary>
        public string CurrentFile
        {
            get { return _currentFile; }
            set { SetField(ref _currentFile, value ?? string.Empty); }
        }

        /// <summary>页面级上下文统计（如「锚点 58 / 可编辑 8」）。</summary>
        public string ContextStats
        {
            get { return _contextStats; }
            set { SetField(ref _contextStats, value ?? string.Empty); }
        }

        /// <summary>最近一次操作（如「改 林沖.等级 12→13」）。</summary>
        public string LastOperation
        {
            get { return _lastOperation; }
            set { SetField(ref _lastOperation, value ?? string.Empty); }
        }

        /// <summary>一次性消息（错误/提示）；由壳显示，页面不用清。</summary>
        public string Message
        {
            get { return _message; }
            set { SetField(ref _message, value ?? string.Empty); }
        }

        public bool IsDirty
        {
            get { return _isDirty; }
            set { SetField(ref _isDirty, value); }
        }

        /// <summary>记录一条提示（错误也走这里，不弹窗）。</summary>
        public void Notify(string message)
        {
            Message = message;
        }
    }
}