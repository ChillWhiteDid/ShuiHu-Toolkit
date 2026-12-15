using System;
using System.Text;

namespace ShuiHuEdit.Core
{
    /// <summary>
    /// 文本编码工具。数据层只处理 byte[]；显示层才转字符串。
    ///
    /// 旧实现的教训：
    ///  - 存档 / GOODS / HUMAN / MAP / ACT 里的名字是 <b>Big5（cp950）</b>，不是 GBK；
    ///  - Win98 简体版没有 950 代码页，旧实现干脆在构建期把字符串解成 UTF-8 编译进 exe（names_data.c 等）；
    ///  - C# 版在 Win10/11 上可以直接 <c>Encoding.GetEncoding(950)</c> 运行时解码，
    ///    这样用户替换了 GOODS.DAB 也能正确显示，不必再把数据编译进代码。
    /// </summary>
    public static class TextCodec
    {
        private static readonly Encoding Big5Encoding = CreateBig5();

        private static Encoding CreateBig5()
        {
            try
            {
                // cp950 = Big5 + 部分扩展字。注意：这是 ANSI 代码页，net48 可用；
                // 不要在 .NET Core 上照搬（那边需要 CodePagesEncodingProvider）。
                return Encoding.GetEncoding(950);
            }
            catch (Exception)
            {
                // 极端环境（精简版系统）拿不到 cp950 时退回 Latin-1，保证不抛异常、不丢字节定位。
                return Encoding.GetEncoding(28591);
            }
        }

        /// <summary>Big5 编码器（调用方一般不需要）。</summary>
        public static Encoding Big5 { get { return Big5Encoding; } }

        /// <summary>
        /// 从 off 起解码到 NUL 或 maxLen 字节为止的 Big5 字符串（不含 NUL）。
        /// 对应旧 C 的 <c>strcpy</c>/<c>strncpy</c> + 构建期转码语义。
        /// </summary>
        public static string DecodeBig5Z(byte[] buf, int off, int maxLen)
        {
            if (buf == null) throw new ArgumentNullException(nameof(buf));
            if (off < 0 || off > buf.Length) throw new ArgumentOutOfRangeException(nameof(off));
            int limit = off + Math.Max(0, maxLen);
            if (limit > buf.Length) limit = buf.Length;
            int end = off;
            while (end < limit && buf[end] != 0) end++;
            if (end == off) return string.Empty;
            return Big5Encoding.GetString(buf, off, end - off);
        }

        /// <summary>从 off 起解码到 NUL（不限长）。</summary>
        public static string DecodeBig5Z(byte[] buf, int off)
        {
            return DecodeBig5Z(buf, off, buf == null ? 0 : buf.Length - off);
        }

        /// <summary>取一块定长区域的 Big5 文本（自动去掉首个 NUL 之后的内容）。</summary>
        public static string DecodeBig5Fixed(byte[] buf, int off, int fixedLen)
        {
            return DecodeBig5Z(buf, off, fixedLen);
        }

        /// <summary>
        /// 把字符串写成 Big5 定长字段：不足补 0，超长截断；
        /// 返回实际写入的字节数（不含补齐）。用于「回写名字」类操作（当前 CLI 不做，留给界面）。
        /// </summary>
        public static int EncodeBig5Fixed(string text, byte[] buf, int off, int fixedLen)
        {
            if (buf == null) throw new ArgumentNullException(nameof(buf));
            if (text == null) text = string.Empty;
            if (off < 0 || fixedLen < 0 || off + fixedLen > buf.Length) throw new ArgumentOutOfRangeException(nameof(off));

            byte[] raw = Big5Encoding.GetBytes(text);
            int n = Math.Min(raw.Length, fixedLen);
            Buffer.BlockCopy(raw, 0, buf, off, n);
            for (int i = n; i < fixedLen; i++) buf[off + i] = 0;
            return n;
        }

        /// <summary>
        /// 文件名安全化：把 Windows 文件名非法字符换成 '_'。仅用于备份文件命名。
        /// </summary>
        public static string SafeFileName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "_";
            char[] bad = System.IO.Path.GetInvalidFileNameChars();
            var chars = name.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                for (int k = 0; k < bad.Length; k++)
                {
                    if (chars[i] == bad[k]) { chars[i] = '_'; break; }
                }
            }
            return new string(chars);
        }
    }
}
