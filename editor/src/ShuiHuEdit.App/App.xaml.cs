using System;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using ShuiHuEdit.App.Services;

namespace ShuiHuEdit.App
{
    /// <summary>
    /// 应用入口。负责：全局异常兜底、设置加载、主题应用、窗口创建、<c>--smoke</c> 自检。
    ///
    /// <para>净室约定：本工程只做「显示 + 交互」，所有数据读写都走
    /// <c>ShuiHuEdit.Core</c>（与 CLI 共享同一套语义）。</para>
    /// </summary>
    public partial class App : Application
    {
        /// <summary>全局设置（exe 同目录 ShuiHuEdit.ini，不可写时退 LocalAppData）。</summary>
        public static AppSettings Settings { get; private set; }

        /// <summary>应用版本（展示用，不是产品发版号）。</summary>
        public const string AppVersion = "2.1.0";

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            try { Console.OutputEncoding = new UTF8Encoding(false); } catch (Exception) { }

            // 必须先加载设置：ShellWindow 构造时会用它恢复上次的游戏目录/窗口几何
            Settings = AppSettings.Load();

            // 自检模式：不弹窗、只建窗渲染一张图、按结果返回退出码
            if (SmokeRunner.IsSmoke(e.Args))
            {
                int code = SmokeRunner.Run(e.Args);
                Shutdown(code);
                return;
            }

            ThemeService.Apply(Settings.Theme);

            // 便携包启动脚本会传 --game <解压目录>\game，直接定位到随包的游戏副本
            string gameArg = GetArg(e.Args, "--game");
            if (!string.IsNullOrEmpty(gameArg))
            {
                Settings.LastGameDir = gameArg;
                Settings.Save();
            }

            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

            var window = new Views.ShellWindow();
            MainWindow = window;
            window.Show();
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            ShowFatal(e.Exception, "界面线程未处理异常");
            e.Handled = true;
        }

        private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            ShowFatal(e.ExceptionObject as Exception, "后台线程未处理异常");
        }

        private static void ShowFatal(Exception ex, string title)
        {
            string msg = ex == null ? "（未知错误）" : (ex.GetType().Name + ": " + ex.Message);
            try
            {
                MessageBox.Show(
                    msg + "\n\n如果是打开文件失败，通常是数据文件缺失或路径不对；\n" +
                    "可以先在「设置」里重新选择游戏目录，或查看工具条上的路径提示。",
                    "ShuiHuEdit — " + title,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch (Exception)
            {
                // 连 MessageBox 都失败时只能吞掉，避免二次崩溃
            }
        }

        private static string GetArg(string[] args, string name)
        {
            if (args == null) return null;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            }
            return null;
        }
    }
}
