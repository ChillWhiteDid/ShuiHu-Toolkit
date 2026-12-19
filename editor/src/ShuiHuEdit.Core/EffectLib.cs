using System;
using System.IO;

namespace ShuiHuEdit.Core
{
    /// <summary>
    /// EFFECT.LIB 战斗特效库（对应旧 C 里由 <c>FUN_0041BC70(&amp;DAT_004482B0,"data\effect.lib")</c>
    /// 加载的那份资源；分析报告 §4.33.16–18）。
    ///
    /// <para><b>容器</b>（LIB，与 MAN.LIB 同一套）：15 B 头 <c>"LIB\0" + ver</c> +
    /// u16 条目数@+5 + u16 表B 条数@+7 + u16 表A 条数@+9 + u32 表A 偏移@+0xB；
    /// 尾部是 <c>条目数 × 19 B</c> 索引，索引之前依次是表A、表B。</para>
    ///
    /// <para><b>EFFECT.LIB 实测</b>：条目数 <b>998</b>、表B <b>60</b>、表A <b>0</b>，闭合
    /// <c>4334443 + 0 + 60×8 + 998×19 = 4353885</c> = 文件大小。
    /// <b>没有「组」这一层</b>：表B 的 60 项直接就是特效编号（下标 = 特效号 − 1），
    /// 每项 <c>{u16 首条目, u16 末条目, ...}</c> 是一段连续帧区间（条目下标连续、首尾相接）。</para>
    ///
    /// <para><b>编号来源</b>：技能 58 B 子项的 <c>+0x06</c> = 特效号（1 基，0 = 无特效），
    /// 兼 SE 编号（Sound\&lt;N&gt;.wav）→ 特效下标 = 特效号 − 1。</para>
    ///
    /// <para>19 B 条目与像素编码与 MAN/GRP 相同（flag 0 = 原样，1/2 = <see cref="ShRleCodec"/> 逐行 RLE），
    /// 载荷按需 seek 读，不把 4 MB 全读进内存。</para>
    /// </summary>
    public sealed class ShEffect
    {
        /// <summary>19 B 条目结构尺寸（与 MAN/GRP 一致）。</summary>
        public const int EntrySize = 19;

        private const int TableItemSize = 8;

        private Stream _fp;          // 保持打开的 EFFECT.LIB / 内存合并库，载荷按需 seek 读
        private byte[] _idx;         // count × 19 B 条目索引
        private byte[] _tblB;        // nb × 8 B（特效号 → 条目区间）
        private long _size;          // 文件字节数

        /// <summary>条目数（本机 EFFECT.LIB = 998）。</summary>
        public int Count;

        /// <summary>表A 条数（EFFECT 恒 0，保留字段便于复用 LIB 结构）。</summary>
        public int Na;

        /// <summary>表B 条数（本机 EFFECT.LIB = 60，下标 = 特效号 − 1）。</summary>
        public int Nb;

        /// <summary>
        /// 打开 EFFECT.LIB：只读文件头 + 19 B 条目索引 + 表B，载荷在取帧时按需 seek 读。
        /// </summary>
        /// <returns>
        /// 0 = 成功；-1 = 打不开 / 不是 LIB / 结构不自洽（文件大小与「头 + 表A/表B + 索引」推导不一致）；
        /// -2 = 内存不足。
        /// </returns>
        public static int Open(string path, out ShEffect e)
        {
            e = null;
            if (string.IsNullOrEmpty(path)) return -1;

            FileStream fp = null;
            try
            {
                fp = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return OpenFromStream(fp, out e);
            }
            catch (IOException) { return -1; }
            catch (UnauthorizedAccessException) { return -1; }
            catch (ArgumentException) { return -1; }
            catch (NotSupportedException) { return -1; }
            catch (System.Security.SecurityException) { return -1; }
            catch (OutOfMemoryException) { e = null; return -2; }
            finally
            {
                if (e == null && fp != null) { try { fp.Dispose(); } catch (Exception) { } }
            }
        }

        /// <summary>
        /// 从内存中的完整 LIB 字节打开（预览合并库使用；不写临时文件）。
        /// 返回码与 <see cref="Open"/> 相同；调用方关闭 <see cref="Close"/> 后释放内存流。
        /// </summary>
        public static int OpenMemory(byte[] data, out ShEffect e)
        {
            e = null;
            if (data == null) return -1;
            MemoryStream fp = null;
            try
            {
                fp = new MemoryStream(data, false);
                return OpenFromStream(fp, out e);
            }
            catch (IOException) { return -1; }
            catch (ArgumentException) { return -1; }
            catch (NotSupportedException) { return -1; }
            catch (System.Security.SecurityException) { return -1; }
            catch (OutOfMemoryException) { e = null; return -2; }
            finally
            {
                if (e == null && fp != null) { try { fp.Dispose(); } catch (Exception) { } }
            }
        }

        private static int OpenFromStream(Stream fp, out ShEffect e)
        {
            e = null;
            long size = fp.Length;
            if (size < 15 + EntrySize) return -1;

            byte[] head = new byte[15];
            if (!ReadExact(fp, 0, head, head.Length)) return -1;
            if (head[0] != (byte)'L' || head[1] != (byte)'I' || head[2] != (byte)'B' || head[3] != 0)
                return -1;

            int count = ByteUtil.U16(head, 5);
            int nb = ByteUtil.U16(head, 7);
            int na = ByteUtil.U16(head, 9);
            long tblA = ByteUtil.U32(head, 11);

            // 结构自洽：表A(na×8) + 表B(nb×8) + 索引(count×19) 必须正好铺到文件尾
            long tableStart = tblA + (long)na * TableItemSize + (long)nb * TableItemSize;
            if (count <= 0 || nb <= 0 || tblA < 15) return -1;
            if (tableStart < 15 || tableStart > size) return -1;
            if (tableStart + (long)count * EntrySize != size) return -1;

            var idx = new byte[count * EntrySize];
            if (!ReadExact(fp, tableStart, idx, idx.Length)) return -1;

            var tblB = new byte[nb * TableItemSize];
            if (!ReadExact(fp, tblA + (long)na * TableItemSize, tblB, tblB.Length))
                return -1;

            // 每条目的载荷都必须落在 [15, tableStart) 内
            for (int i = 0; i < count; i++)
            {
                int b = i * EntrySize;
                long off = ByteUtil.U32(idx, b + 0);
                long len = ByteUtil.U32(idx, b + 15);
                if (off < 15 || len <= 0 || off > tableStart || len > tableStart - off)
                    return -1;
            }

            e = new ShEffect
            {
                _fp = fp,
                _idx = idx,
                _tblB = tblB,
                _size = size,
                Count = count,
                Na = na,
                Nb = nb
            };
            return 0;
        }

        /// <summary>关闭文件句柄（可重复调用）。</summary>
        public void Close()
        {
            if (_fp != null)
            {
                try { _fp.Dispose(); } catch (Exception) { }
                _fp = null;
            }
        }

        /// <summary>特效 <paramref name="effect"/>（0 基：= 技能 +0x06 − 1）的帧数；越界返回 0。</summary>
        public int FrameCount(int effect)
        {
            int first, last;
            if (!Range(effect, out first, out last)) return 0;
            return last - first + 1;
        }

        /// <summary>特效 <paramref name="effect"/> 的帧区间（条目下标，闭区间）；越界返回 false。</summary>
        public bool Range(int effect, out int first, out int last)
        {
            first = 0;
            last = 0;
            if (_tblB == null || effect < 0 || effect >= Nb) return false;
            first = ByteUtil.U16(_tblB, effect * TableItemSize + 0);
            last = ByteUtil.U16(_tblB, effect * TableItemSize + 2);
            if (first < 0 || last < first || last >= Count) return false;
            return true;
        }

        /// <summary>
        /// 取特效第 <paramref name="pos"/> 帧（0 基，&lt; <see cref="FrameCount"/>）。
        /// 输出 8bpp 索引像素（0 = 透明），尺寸放 <paramref name="w"/><paramref name="h"/>。
        /// </summary>
        /// <returns>0 = 成功；-1 = 参数非法 / 越界 / 解码失败。</returns>
        public int Frame(int effect, int pos, out byte[] px, out int w, out int h, out int entry)
        {
            px = null;
            w = 0;
            h = 0;
            entry = -1;

            int first, last;
            if (!Range(effect, out first, out last)) return -1;
            int n = last - first + 1;
            if (pos < 0 || pos >= n) return -1;

            entry = first + pos;
            return DecodeEntry(entry, out px, out w, out h);
        }

        /// <summary>解码一个 19 B 条目（与 MAN/GRP 同一套像素编码）。</summary>
        private int DecodeEntry(int entry, out byte[] px, out int w, out int h)
        {
            px = null;
            w = 0;
            h = 0;
            if (_fp == null || _idx == null || entry < 0 || entry >= Count) return -1;

            int b = entry * EntrySize;
            long off = ByteUtil.U32(_idx, b + 0);
            int ew = ByteUtil.U16(_idx, b + 4);
            int eh = ByteUtil.U16(_idx, b + 8);
            int flag = _idx[b + 14];
            long len = ByteUtil.U32(_idx, b + 15);

            // 特效帧都很小（本机最大 200×150 量级），上限放宽到 512 与 MAN 一致
            if (ew <= 0 || eh <= 0 || ew > 512 || eh > 512) return -1;
            if (len <= 0 || len > 262144) return -1;
            if (off < 0 || off >= _size || len > _size - off) return -1;

            var buf = new byte[(int)len];
            if (!ReadExact(_fp, off, buf, buf.Length)) return -1;

            if (flag == 0)
            {
                if (len < (long)ew * eh) return -1;
                var raw = new byte[ew * eh];
                Buffer.BlockCopy(buf, 0, raw, 0, raw.Length);
                px = raw;
                w = ew;
                h = eh;
                return 0;
            }

            if (flag != 1 && flag != 2) return -1;
            int rc = ShRleCodec.Decode(buf, 0, buf.Length, ew, eh, flag, out byte[] pixels);
            if (rc != 0) return -1;

            px = pixels;
            w = ew;
            h = eh;
            return 0;
        }

        private static bool ReadExact(Stream fp, long offset, byte[] buf, int count)
        {
            if (fp == null || buf == null) return false;
            if (offset < 0 || count < 0 || offset > fp.Length || count > fp.Length - offset) return false;
            fp.Seek(offset, SeekOrigin.Begin);
            int got = 0;
            while (got < count)
            {
                int n = fp.Read(buf, got, count - got);
                if (n <= 0) break;
                got += n;
            }
            return got == count;
        }
    }
}
