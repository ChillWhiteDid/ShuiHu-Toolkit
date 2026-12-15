using System;
using System.Text;

namespace ShuiHuEdit.Cli
{
    /// <summary>
    /// 文本排版工具，逐条对应旧 CLI 里的 C 手写格式（<c>padout</c> / <c>dwidth</c> / <c>printf</c> 宽度）。
    ///
    /// <para>两套宽度不能混：</para>
    /// <list type="bullet">
    ///   <item><c>printf("%-28s")</c> 数的是 **UTF-8 字节**（中文 3 字节/字）——用 <see cref="CliIo.PadBytes"/>。</item>
    ///   <item><c>padout()</c> 数的是 **显示宽度**（CJK 2 列）——用 <see cref="PadDisplay"/>。</item>
    /// </list>
    /// </summary>
    public static class CliText
    {
        /// <summary>UTF-8 单字符宽度（旧 <c>utf8_len</c>）：&lt;0x80→1、&lt;0x800→2、否则 3。</summary>
        private static int Utf8Len(char c)
        {
            if (c < 0x80) return 1;
            if (c < 0x800) return 2;
            return 3;
        }

        /// <summary>粗略显示宽度（旧 <c>dwidth</c>）：UTF-8 三字节（CJK）算 2 列，其余 1 列。</summary>
        public static int DisplayWidth(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            int w = 0;
            for (int i = 0; i < s.Length; i++)
            {
                int n = Utf8Len(s[i]);
                w += (n == 3) ? 2 : 1;
            }
            return w;
        }

        /// <summary>打印字符串并右补空格到指定**显示宽度**（旧 <c>padout</c>）。</summary>
        public static string PadDisplay(string s, int width)
        {
            if (s == null) s = string.Empty;
            int n = width - DisplayWidth(s);
            return n > 0 ? s + new string(' ', n) : s;
        }

        /// <summary>C <c>%Nu</c>：十进制右对齐。</summary>
        public static string RightU(int v, int width)
        {
            return v.ToString().PadLeft(width);
        }

        /// <summary>C <c>%-Nu</c>：十进制左对齐。</summary>
        public static string LeftU(int v, int width)
        {
            return v.ToString().PadRight(width);
        }

        /// <summary>C <c>%-Ns</c>（**字节**宽度）：与 <see cref="CliIo.PadBytes"/> 同义，便于阅读调用点。</summary>
        public static string LeftBytes(string s, int width)
        {
            return CliIo.PadBytes(s, width);
        }

        /// <summary>C <c>%02X</c>：大写十六进制补零到 2 位。</summary>
        public static string Hex2(int v)
        {
            return (v & 0xFF).ToString("X2");
        }

        /// <summary>重复字符（旧分隔线等）。</summary>
        public static string Repeat(char c, int n)
        {
            return n <= 0 ? string.Empty : new string(c, n);
        }

        /// <summary>在字符串后追加内容（避免频繁 <c>+</c> 造成的可读性问题）。</summary>
        public static string Append(string head, string tail)
        {
            return (head ?? string.Empty) + (tail ?? string.Empty);
        }

        /// <summary>把字符串数组按分隔符连接（<c>print_slots</c> / <c>-act</c> 槽行用）。</summary>
        public static string Join(string sep, System.Collections.Generic.IEnumerable<string> parts)
        {
            var sb = new StringBuilder();
            bool first = true;
            foreach (string p in parts)
            {
                if (!first) sb.Append(sep);
                sb.Append(p);
                first = false;
            }
            return sb.ToString();
        }
    }
}