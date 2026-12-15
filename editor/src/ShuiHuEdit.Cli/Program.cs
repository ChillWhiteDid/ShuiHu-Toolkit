using System;

namespace ShuiHuEdit.Cli
{
    /// <summary>
    /// 命令行入口。
    ///
    /// <para><b>命令表面</b>（保留历史命令与参数）：</para>
    /// <code>
    /// -fields / -list / -m / -verify / -money / -set / -unlock-hidden / -items /
    /// -slot / -cache / -tree / -map / -map-set / -act / -act-set / -goods / -goods-set
    /// </code>
    /// <para><b>扩展</b>：<c>--script &lt;ops.json&gt; [-y]</c>（同一操作序列可复现）、<c>--version</c>、<c>--help</c>。</para>
    ///
    /// <para><b>分派顺序是行为的一部分</b>：<c>-fields</c> 最优先且不校验参数；
    /// GOODS / MAP / ACT 三个分支必须在「读存档」之前分流，否则数据文件会被当成存档解析；
    /// 存档命令的 path/-m/-y 扫描之后才判「缺 path」。**不要重排**。</para>
    /// </summary>
    public static class Program
    {
        /// <summary>CLI 版本（与编辑器数据层同步演进；不是产品版本号）。</summary>
        public const string CliVersion = "0.1.0";

        public static int Main(string[] args)
        {
            CliIo.InitConsole();    // UTF-8 控制台代码页 + 字节级 stdout + 控制台宽度（g_wide）
            int rc;
            try
            {
                rc = Run(args);
            }
            catch (Exception ex)
            {
                // 兜底：任何未捕获异常都转成可读消息 + 退出码 1（避免 MSVCRT 弹出崩溃对话框）。
                CliOut.Line("[内部错误] " + ex.GetType().Name + ": " + ex.Message);
                rc = 1;
            }
            finally
            {
                CliOut.Flush();
            }
            return rc;
        }

        /// <summary>命令分派（顺序见类注释）。</summary>
        private static int Run(string[] a)
        {
            int argc = CliArgs.Argc(a);
            if (argc < 2) { Formatters.PrintUsage(); return 2; }

            string cmd = CliArgs.Arg(a, 1);
            switch (cmd)
            {
                // ---- 扩展命令 ----
                case "--version":
                case "-version":
                    CliOut.Line("ShuiHuEdit.Cli " + CliVersion);
                    return 0;
                case "--help":
                case "-help":
                case "-h":
                    Formatters.PrintUsage();
                    return 0;
                case "--script":
                    return ScriptRunner.Run(a);
                case "-script":
                    return ScriptRunner.Run(a);

                // ---- 历史命令表面 ----
                case "-fields":
                    Formatters.PrintFieldTable();
                    return 0;
                case "-goods":
                case "-goods-set":
                    return WorldCommands.RunGoods(a);
                case "-map":
                case "-map-set":
                    return WorldCommands.RunMap(a);
                case "-act":
                case "-act-set":
                    return WorldCommands.RunAct(a);
                default:
                    return SaveCommands.Run(a);
            }
        }

        /// <summary>
        /// 供 <see cref="ScriptRunner"/> 复用同一套命令实现：把拼好的参数数组按 <see cref="Run"/> 的规则分派。
        /// （脚本模式里每个 op 就是一条等价命令行。）
        /// </summary>
        internal static int Dispatch(string[] a)
        {
            return Run(a);
        }
    }
}
