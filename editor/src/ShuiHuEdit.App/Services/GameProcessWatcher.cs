using System;
using System.Diagnostics;
using System.Windows.Threading;
using ShuiHuEdit.App.Infrastructure;

namespace ShuiHuEdit.App.Services
{
    /// <summary>
    /// 游戏进程检测：**只做非阻塞提示，不拦截保存**。
    ///
    /// <para>改 <c>Save\*.sav</c> 会被游戏内存存档覆盖；改 <c>Data\*</c> / <c>Map\*</c> 要重启游戏生效。
    /// 提示文案由状态栏/页面按当前操作选择。</para>
    /// </summary>
    public sealed class GameProcessWatcher : ObservableObject, IDisposable
    {
        private static readonly string[] ProcessNames = { "ShuiHu", "ShuiHu_org" };

        private readonly DispatcherTimer _timer;
        private bool _isRunning;
        private string _processName = string.Empty;

        public GameProcessWatcher()
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(2)
            };
            _timer.Tick += (s, e) => Poll();
        }

        /// <summary>是否检测到游戏正在运行。</summary>
        public bool IsRunning
        {
            get { return _isRunning; }
            private set
            {
                if (SetField(ref _isRunning, value)) RaisePropertyChanged("Hint");
            }
        }

        /// <summary>检测到的进程名（如 <c>ShuiHu</c>）。</summary>
        public string ProcessName
        {
            get { return _processName; }
            private set { SetField(ref _processName, value); }
        }

        /// <summary>状态栏提示文案；未运行返回空串。</summary>
        public string Hint
        {
            get
            {
                if (!_isRunning) return string.Empty;
                return "⚠ 检测到游戏正在运行（" + ProcessName + "）：改存档会被游戏内存覆盖；改 Data/Map 需重启游戏才生效";
            }
        }

        /// <summary>启动轮询（壳启动时调一次）。</summary>
        public void Start()
        {
            _timer.Start();
            Poll();
        }

        /// <summary>停止轮询（窗口关闭时调）。</summary>
        public void Stop()
        {
            _timer.Stop();
        }

        private void Poll()
        {
            try
            {
                foreach (string name in ProcessNames)
                {
                    Process[] ps = Process.GetProcessesByName(name);
                    try
                    {
                        if (ps.Length > 0)
                        {
                            ProcessName = name + ".exe";
                            IsRunning = true;
                            return;
                        }
                    }
                    finally
                    {
                        foreach (Process p in ps) p.Dispose();
                    }
                }
                IsRunning = false;
                ProcessName = string.Empty;
            }
            catch (Exception)
            {
                // 某些受限环境枚举进程会抛异常；静默当「未运行」，不影响编辑功能
                IsRunning = false;
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
