using System;

namespace ShuiHuEdit.Cli
{
    /// <summary>
    /// C 标准库数字解析的等价实现。**必须逐位复刻**，否则命令行行为与旧版不一致：
    ///
    /// <list type="bullet">
    ///   <item><c>atoi</c>：十进制、非数字即 0、<c>"0x10"</c> → 0、<c>"5x"</c> → 5、<c>"-y"</c> → 0。</item>
    ///   <item><c>strtoul(s, NULL, 0)</c>：自动判进制（<c>0x</c>=16 / <c>0</c>=8 / 否则 10）、
    ///         负数按补码回绕（<c>-1</c> → 4294967295）、溢出饱和成 32 位 <c>ULONG_MAX</c>。</item>
    /// </list>
    /// </summary>
    public static class CliArgs
    {
        /// <summary>取 argv[i]（1 基，i = 1 对应 <c>a[0]</c>）。越界返回 null。旧 CLI 里 <c>argc = a.Length + 1</c>。</summary>
        public static string Arg(string[] a, int i)
        {
            if (a == null) return null;
            if (i < 1 || i > a.Length) return null;
            return a[i - 1];
        }

        /// <summary>等价 C <c>argc</c>。</summary>
        public static int Argc(string[] a)
        {
            return a == null ? 1 : a.Length + 1;
        }

        /// <summary>参数是否以 <c>-</c> 开头（A 类扫描器用它整条丢弃，含负数）。</summary>
        public static bool IsDash(string s)
        {
            return !string.IsNullOrEmpty(s) && s[0] == '-';
        }

        private static bool IsSpace(char c)
        {
            return c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '\v' || c == '\f';
        }

        /// <summary>
        /// 等价 C <c>atoi</c>：跳过前导空白、可选正负号、十进制数字串，第一个非数字处停止。
        /// 无数字返回 0；溢出按 int 饱和（C 里是未定义行为，这里取可复现的保守值）。
        /// </summary>
        public static int Atoi(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            int i = 0;
            while (i < s.Length && IsSpace(s[i])) i++;
            int sign = 1;
            if (i < s.Length && (s[i] == '+' || s[i] == '-'))
            {
                if (s[i] == '-') sign = -1;
                i++;
            }

            long v = 0;
            bool any = false;
            while (i < s.Length && s[i] >= '0' && s[i] <= '9')
            {
                any = true;
                if (v < 100000000000L) v = v * 10 + (s[i] - '0');
                i++;
            }
            if (!any) return 0;

            long r = sign * v;
            if (r > int.MaxValue) return int.MaxValue;
            if (r < int.MinValue) return int.MinValue;
            return (int)r;
        }

        /// <summary>
        /// 等价 Win32 的 <c>strtoul(s, NULL, 0)</c>（<c>unsigned long</c> = 32 位）：
        /// 自动判进制、负数回绕、越界饱和成 4294967295。
        /// </summary>
        public static uint Strtoul(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            int i = 0;
            while (i < s.Length && IsSpace(s[i])) i++;

            bool negative = false;
            if (i < s.Length && (s[i] == '+' || s[i] == '-'))
            {
                if (s[i] == '-') negative = true;
                i++;
            }

            int radix = 10;
            if (i < s.Length && s[i] == '0')
            {
                if (i + 1 < s.Length && (s[i + 1] == 'x' || s[i + 1] == 'X'))
                {
                    radix = 16;
                    i += 2;
                }
                else
                {
                    radix = 8;
                }
            }

            ulong v = 0;
            bool any = false;
            bool overflow = false;
            while (i < s.Length)
            {
                int d = DigitValue(s[i]);
                if (d < 0 || d >= radix) break;
                any = true;
                if (v > (ulong.MaxValue - (ulong)d) / (ulong)radix) overflow = true;
                else v = v * (ulong)radix + (ulong)d;
                i++;
            }
            if (!any) return 0;
            if (overflow || v > uint.MaxValue) return uint.MaxValue;   // 32 位 ULONG_MAX

            uint value = (uint)v;
            return negative ? (uint)(0u - value) : value;               // C：取反后按 unsigned long 回绕
        }

        private static int DigitValue(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'z') return c - 'a' + 10;
            if (c >= 'A' && c <= 'Z') return c - 'A' + 10;
            return -1;
        }
    }
}
