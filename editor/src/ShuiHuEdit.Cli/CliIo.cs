using System;
using System.Text;

namespace ShuiHuEdit.Cli
{
    /// <summary>
    /// CLI 输出与格式工具。
    ///
    /// <para>旧 CLI 用 C 的 <c>printf("%-30s", utf8_bytes)</c> 排版 —— 对 UTF-8 而言
    /// 「宽度」数的是**字节**不是显示列，所以中文列看起来会略歪。为了与旧输出尽量一致，
    /// 本类也按 **UTF-8 字节数**补齐（<see cref="PadBytes"/> / <see cref="PadLeftBytes"/>），
    /// 而不是按字符数。</para>
    ///
    /// <para>实际写盘走 <see cref="CliOut"/>（UTF-8 字节 + <c>CR LF</c>，<c>-tree</c> 走 <c>CR CR LF</c>），
    /// 不用 <see cref="Console.WriteLine"/>，否则重定向时会受 <c>OutputEncoding</c> 影响。</para>
    /// </summary>
    public static class CliIo
    {
        /// <summary>把控制台输出设为 UTF-8（旧 CLI 在 NT 上也是 SetConsoleOutputCP(65001)）。</summary>
        public static void InitConsole()
        {
            CliOut.Init();
        }

        /// <summary>UTF-8 字节数（C 侧 <c>strlen</c> 的口径）。</summary>
        public static int ByteLen(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            return Encoding.UTF8.GetByteCount(s);
        }

        /// <summary>按 UTF-8 字节数右补空格（对应 C 的 <c>%-Ns</c>）。</summary>
        public static string PadBytes(string s, int width)
        {
            if (s == null) s = string.Empty;
            int n = width - ByteLen(s);
            return n > 0 ? s + new string(' ', n) : s;
        }

        /// <summary>按 UTF-8 字节数左补空格（对应 C 的 <c>%Ns</c>）。</summary>
        public static string PadLeftBytes(string s, int width)
        {
            if (s == null) s = string.Empty;
            int n = width - ByteLen(s);
            return n > 0 ? new string(' ', n) + s : s;
        }

        /// <summary>按 UTF-8 字节数居中（对应 C 的手写居中）。</summary>
        public static string CenterBytes(string s, int width)
        {
            if (s == null) s = string.Empty;
            int n = width - ByteLen(s);
            if (n <= 0) return s;
            int left = n / 2;
            return new string(' ', left) + s + new string(' ', n - left);
        }

        /// <summary>截断到指定 UTF-8 字节数（不切断多字节字符的语义由调用方保证宽字符不跨界）。</summary>
        public static string TruncateBytes(string s, int maxBytes)
        {
            if (string.IsNullOrEmpty(s) || ByteLen(s) <= maxBytes) return s;
            var sb = new StringBuilder();
            int used = 0;
            foreach (char c in s)
            {
                int n = Encoding.UTF8.GetByteCount(new[] { c });
                if (used + n > maxBytes) break;
                sb.Append(c);
                used += n;
            }
            return sb.ToString();
        }

        // ---- 旧 CLI 的四种行前缀（沿用文案，便于肉眼比对）----

        /// <summary>[计划] …</summary>
        public static void Plan(string message) { CliOut.Line("[计划] " + message); }

        /// <summary>[备份] …</summary>
        public static void Backup(string message) { CliOut.Line("[备份] " + message); }

        /// <summary>[校验] …</summary>
        public static void Verify(string message) { CliOut.Line("[校验] " + message); }

        /// <summary>[缓存] …</summary>
        public static void Cache(string message) { CliOut.Line("[缓存] " + message); }

        /// <summary>[拒绝] …（业务失败；调用方随后返回 1）</summary>
        public static void Reject(string message) { CliOut.Line("[拒绝] " + message); }

        /// <summary>[干跑] …</summary>
        public static void DryRun() { CliOut.Line("[干跑] 未加 -y，未改动任何文件。"); }

        /// <summary>分节标题（无前缀）。</summary>
        public static void Line(string message) { CliOut.Line(message); }

        /// <summary>空行。</summary>
        public static void Blank() { CliOut.Blank(); }

        /// <summary>把路径统一成 <c>.\a\b</c> 形式输出（旧 CLI 用相对路径打印备份位置）。</summary>
        public static string DisplayPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            string p = path.Replace('/', '\\');
            if (p.StartsWith(".\\", StringComparison.Ordinal)) return p;
            string cwd = Environment.CurrentDirectory.TrimEnd('\\') + "\\";
            if (p.StartsWith(cwd, StringComparison.OrdinalIgnoreCase)) return ".\\" + p.Substring(cwd.Length);
            return p;
        }

        /// <summary>SHA-256 大写十六进制（输出/校验用）。</summary>
        public static string Sha256Hex(byte[] data)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] h = sha.ComputeHash(data ?? new byte[0]);
                var sb = new StringBuilder(h.Length * 2);
                foreach (byte b in h) sb.Append(b.ToString("X2"));
                return sb.ToString();
            }
        }

        /// <summary>打印「相对锚点的字段偏移表」用：+0 / -28 这种带符号格式。</summary>
        public static string SignedOffset(int v)
        {
            return v < 0 ? v.ToString() : "+" + v;
        }
    }
}
