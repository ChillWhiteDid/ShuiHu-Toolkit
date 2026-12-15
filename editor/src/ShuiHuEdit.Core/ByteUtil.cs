using System;

namespace ShuiHuEdit.Core
{
    /// <summary>
    /// 小端字节读写工具。
    /// 存档 / GOODS / HUMAN / MAP / ACT / GRP 全是 x86 小端定长记录；
    /// 旧实现直接做指针强转（<c>*(uint16_t*)(p+off)</c>），C# 侧统一走本类，
    /// 并保证「越界即抛」而不是静默读到别的字段。
    /// </summary>
    public static class ByteUtil
    {
        public static byte U8(byte[] b, int off)
        {
            if (b == null) throw new ArgumentNullException(nameof(b));
            if ((uint)off >= (uint)b.Length) throw new ArgumentOutOfRangeException(nameof(off));
            return b[off];
        }

        /// <summary>u16 LE → int（0..65535）。旧 C 里 u16 参与算术时会隐式提升，这里显式给 int。</summary>
        public static int U16(byte[] b, int off)
        {
            if (b == null) throw new ArgumentNullException(nameof(b));
            if (off < 0 || off + 2 > b.Length) throw new ArgumentOutOfRangeException(nameof(off));
            return b[off] | (b[off + 1] << 8);
        }

        /// <summary>u32 LE → uint。</summary>
        public static uint U32(byte[] b, int off)
        {
            if (b == null) throw new ArgumentNullException(nameof(b));
            if (off < 0 || off + 4 > b.Length) throw new ArgumentOutOfRangeException(nameof(off));
            return (uint)(b[off] | (b[off + 1] << 8) | (b[off + 2] << 16) | (b[off + 3] << 24));
        }

        /// <summary>s16 LE → int（符号扩展）。旧实现是 <c>*(int16_t*)</c>，如 GOODS +104 移动加成可负。</summary>
        public static int S16(byte[] b, int off)
        {
            int v = U16(b, off);
            return (v & 0x8000) != 0 ? v - 0x10000 : v;
        }

        /// <summary>写 u8（取低 8 位）。</summary>
        public static void SetU8(byte[] b, int off, int v)
        {
            if (b == null) throw new ArgumentNullException(nameof(b));
            if ((uint)off >= (uint)b.Length) throw new ArgumentOutOfRangeException(nameof(off));
            b[off] = (byte)(v & 0xFF);
        }

        /// <summary>写 u16（取低 16 位；对应旧 C 的 <c>*(uint16_t*)=v</c> 的截断语义）。</summary>
        public static void SetU16(byte[] b, int off, int v)
        {
            if (b == null) throw new ArgumentNullException(nameof(b));
            if (off < 0 || off + 2 > b.Length) throw new ArgumentOutOfRangeException(nameof(off));
            b[off] = (byte)(v & 0xFF);
            b[off + 1] = (byte)((v >> 8) & 0xFF);
        }

        /// <summary>写 u32。</summary>
        public static void SetU32(byte[] b, int off, uint v)
        {
            if (b == null) throw new ArgumentNullException(nameof(b));
            if (off < 0 || off + 4 > b.Length) throw new ArgumentOutOfRangeException(nameof(off));
            b[off] = (byte)(v & 0xFF);
            b[off + 1] = (byte)((v >> 8) & 0xFF);
            b[off + 2] = (byte)((v >> 16) & 0xFF);
            b[off + 3] = (byte)((v >> 24) & 0xFF);
        }

        /// <summary>写 s16（按 16 位补码截断）。</summary>
        public static void SetS16(byte[] b, int off, int v)
        {
            SetU16(b, off, v & 0xFFFF);
        }

        /// <summary>按 size（1/2/4）读一个无符号字段；其它 size 抛异常。用于 ACT 通用字段读写。</summary>
        public static int Read(byte[] b, int off, int size)
        {
            switch (size)
            {
                case 1: return U8(b, off);
                case 2: return U16(b, off);
                case 4: return (int)U32(b, off);
                default: throw new ArgumentOutOfRangeException(nameof(size), "size 只能为 1/2/4");
            }
        }

        /// <summary>按 size（1/2/4）写一个字段。</summary>
        public static void Write(byte[] b, int off, int size, int v)
        {
            switch (size)
            {
                case 1: SetU8(b, off, v); break;
                case 2: SetU16(b, off, v); break;
                case 4: SetU32(b, off, (uint)v); break;
                default: throw new ArgumentOutOfRangeException(nameof(size), "size 只能为 1/2/4");
            }
        }

        /// <summary>字节数组切片（越界抛）。</summary>
        public static byte[] Slice(byte[] b, int off, int len)
        {
            if (b == null) throw new ArgumentNullException(nameof(b));
            if (off < 0 || len < 0 || off + len > b.Length) throw new ArgumentOutOfRangeException(nameof(off));
            var r = new byte[len];
            Buffer.BlockCopy(b, off, r, 0, len);
            return r;
        }
    }
}