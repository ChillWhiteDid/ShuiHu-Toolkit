using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ShuiHuEdit.Cli
{
    /// <summary>
    /// 字节级 stdout 输出层。
    ///
    /// <para>为什么不用 <see cref="Console"/>：旧 CLI（C）是「进程级改代码页 + fwrite 字节」，
    /// 输出恒为 UTF-8、行尾恒为 <c>CR LF</c>（<c>-tree</c> 为 <c>CR CR LF</c>）。
    /// <c>Console.WriteLine</c> 受 <see cref="Console.OutputEncoding"/> 与重定向状态影响，
    /// 无法保证逐字节一致；这里直接对 stdout 句柄写 UTF-8 字节，行为与 C 版等同。</para>
    ///
    /// <para>控制台宽度 <c>g_wide</c>：<c>SH_WIDTH</c> 环境变量 &gt; 20 优先；
    /// 否则 <c>GetConsoleScreenBufferInfo</c> 的窗口宽；否则 80；<c>&gt;= 100</c> 用宽格式。</para>
    /// </summary>
    public static class CliOut
    {
        private const int StdOutputHandle = -11;

        [DllImport("kernel32.dll", SetLastError = false)]
        private static extern uint SetConsoleOutputCP(uint codePage);

        [DllImport("kernel32.dll", SetLastError = false)]
        private static extern IntPtr GetStdHandle(int nStdHandle);

        [DllImport("kernel32.dll", SetLastError = false)]
        private static extern bool GetConsoleScreenBufferInfo(IntPtr h, out ConsoleScreenBufferInfo info);

        [StructLayout(LayoutKind.Sequential)]
        private struct Coord
        {
            public short X;
            public short Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SmallRect
        {
            public short Left;
            public short Top;
            public short Right;
            public short Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ConsoleScreenBufferInfo
        {
            public Coord Size;
            public Coord CursorPosition;
            public ushort Attributes;
            public SmallRect Window;
            public Coord MaximumWindowSize;
        }

        private static TextWriter _out;
        private static StringBuilder _capture;
        private static bool _wide;
        private static bool _broken;

        /// <summary>控制台是否够宽（旧 <c>g_wide</c>）：决定 <c>-list</c> / <c>-verify</c> 的单位行格式。</summary>
        public static bool Wide { get { return _wide; } }

        /// <summary>初始化：改控制台代码页为 UTF-8（失败忽略）+ 打开 UTF-8 无 BOM 的 stdout 写入器 + 计算宽度。</summary>
        public static void Init()
        {
            try { SetConsoleOutputCP(65001); }
            catch (Exception) { /* 非 Windows 或权限不足：忽略，仍按 UTF-8 写字节 */ }

            _wide = ConsoleColumns() >= 100;

            try
            {
                var enc = new UTF8Encoding(false);
                var stream = Console.OpenStandardOutput();
                var writer = new StreamWriter(stream, enc, 8192);
                writer.AutoFlush = false;
                _out = writer;
            }
            catch (Exception)
            {
                _out = TextWriter.Null;
            }
        }

        /// <summary>算出控制台列数（旧 <c>console_cols</c>）：SH_WIDTH &gt; 20 优先，其次控制台窗口宽，最后 80。</summary>
        public static int ConsoleColumns()
        {
            string env = Environment.GetEnvironmentVariable("SH_WIDTH");
            if (!string.IsNullOrEmpty(env))
            {
                int w = CliArgs.Atoi(env);
                if (w > 20) return w;
            }

            try
            {
                ConsoleScreenBufferInfo info;
                if (GetConsoleScreenBufferInfo(GetStdHandle(StdOutputHandle), out info))
                {
                    int w = info.Window.Right - info.Window.Left + 1;
                    if (w > 0) return w;
                }
            }
            catch (Exception) { /* 无控制台（重定向）：落到 80 */ }

            return 80;
        }

        /// <summary>写一段原样文本（调用方保证行尾）。下游管道提前关闭时静默丢弃（C 的 fwrite 同样不报错）。</summary>
        public static void Write(string text)
        {
            if (string.IsNullOrEmpty(text) || _broken) return;
            if (_capture != null) { _capture.Append(text); return; }
            if (_out == null || _out == TextWriter.Null) return;
            try
            {
                _out.Write(text);
            }
            catch (IOException)
            {
                _broken = true;       // 例如 `| Select-Object -First N` 提前关闭管道
            }
            catch (ObjectDisposedException)
            {
                _broken = true;
            }
        }

        /// <summary>写一行（自动补 <c>CR LF</c>，等价 C 文本模式下 <c>printf("...\n")</c>）。</summary>
        public static void Line(string text)
        {
            Write(text ?? string.Empty);
            Write("\r\n");
        }

        /// <summary>空行。</summary>
        public static void Blank()
        {
            Write("\r\n");
        }

        /// <summary>
        /// 「C 文本模式」输出：把文本里的每个 <c>\n</c> 再翻成 <c>\r\n</c>。
        /// 旧 <c>-tree</c> 的 <c>tree.c</c> 写的是 <c>\r\n</c>，经 C 运行时文本模式变成 <c>CR CR LF</c>。
        /// </summary>
        public static void TextMode(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            var sb = new StringBuilder(text.Length + 16);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\n') sb.Append("\r\n");
                else sb.Append(c);
            }
            Write(sb.ToString());
        }

        /// <summary>把输出重定向到内存缓冲（<c>--script</c> 逐步汇总用）。</summary>
        public static void BeginCapture()
        {
            _capture = new StringBuilder();
        }

        /// <summary>结束重定向并取回捕获的文本。</summary>
        public static string EndCapture()
        {
            string s = _capture != null ? _capture.ToString() : string.Empty;
            _capture = null;
            return s;
        }

        /// <summary>是否处于捕获状态。</summary>
        public static bool Capturing { get { return _capture != null; } }

        /// <summary>刷盘（进程退出前必须调用）。</summary>
        public static void Flush()
        {
            try
            {
                if (_out != null && _out != TextWriter.Null) _out.Flush();
            }
            catch (Exception) { /* 管道已关（如被 head 截断）：忽略 */ }
        }
    }
}
