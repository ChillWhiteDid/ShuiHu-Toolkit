using System;
using System.IO;

namespace ShuiHuEdit.Core
{
    /// <summary>
    /// MAN.LIB 人物精灵（关卡页地图上显示单位模型用）。对应旧 C 的 <c>sh_man</c> /
    /// <c>sh_man_open</c> / <c>sh_man_close</c> / <c>sh_man_sprite</c>
    /// （<c>manimg.c</c>、<c>manimg.h</c>）。
    ///
    /// <para><b>容器</b>（LIB，分析报告 §4.17 加载器实测 + §4.36.3）：15 B 头
    /// <c>"LIB\0" + ver</c> + u16 条目数@+5 + u16 表B 条数@+7 + u16 表A 条数@+9 +
    /// u32 表A 偏移@+0xB；文件尾部是 <c>条目数 × 19 B</c> 的条目索引，
    /// 索引表之前依次是「表A（u16@+9 条）+ 表B（u16@+7 条）」两张 <c>4 × u16</c> 闭区间表。</para>
    ///
    /// <para><b>19 B 条目</b>（每个 19 B 的前 15 B 就是运行期 15 B 条目；旧 C 实际读取偏移，
    /// 见报告 §4.36.4 实现备注）：+0 u32 载荷偏移 / +4 u16 宽 / +8 u16 高 /
    /// +14 u8 格式（0 = 原样，1/2 = 与 GRP 同一套逐行 RLE）/ +15 u32 压缩字节数。</para>
    ///
    /// <para><b>取站立帧</b>（旧 C <c>sh_man_sprite</c> 语义，报告 §4.36.4 同法）：
    /// <c>表A[cls] = [首片段, 末片段, 数量, 动作/保留]</c> → 取首片段 <c>g0</c> →
    /// <c>表B[g0] = [首条目, 末条目, 帧数, 动作码]</c> → 取首条目 <c>e0</c> → 解码该 19 B 条目。
    /// 报告 §4.36.4 的实证即用此法导出 48 张人物小图（cls16 = 魯智深、cls18 = 王母、
    /// cls34 = 弓箭手、cls38 = 都頭…）。</para>
    ///
    /// <para><b>与旧 C 的差异只在错误处理</b>：① 旧 C 用 <c>FILE*</c> 按需 seek 读载荷，本类沿用
    /// <c>FileStream</c> 按需读（打开时只读头 + 两张 8 B 表 + 19 B 索引，不把 51 MB 全读进内存）；
    /// ② 旧 C 不校验 RLE 是否恰好用完载荷长度，本实现要求闭合（见 <see cref="ShRleCodec"/>），
    /// 并把条目载荷区连续、表闭区间等结构约束在 <c>Open</c> 里显式校验。</para>
    /// </summary>
    public sealed class ShMan
    {
        /// <summary>19 B 条目结构尺寸（分析报告 §4.17 / §4.36.3）。</summary>
        public const int EntrySize = 19;

        /// <summary>最后一张 8 B 区间表的项数 × 项宽。</summary>
        private const int TableItemSize = 8;

        private FileStream _fp;      // 保持打开的 MAN.LIB（旧 C 的 FILE*，载荷按需 seek 读）
        private byte[] _idx;         // count × 19 B 条目索引
        private byte[] _tblA;        // na × 8 B（形象类 → 动作片段区间）
        private byte[] _tblB;        // nb × 8 B（动作片段 → 条目区间）
        private long _size;          // 文件字节数
        private long _table;         // 19 B 索引表偏移

        /// <summary>条目数（旧 C <c>sh_man.count</c>；本机 MAN.LIB = 26021）。</summary>
        public int Count;

        /// <summary>表A 条数（旧 C <c>sh_man.na</c>；本机 MAN.LIB = 72，下标 = 形象类 cls）。</summary>
        public int Na;

        /// <summary>表B 条数（旧 C <c>sh_man.nb</c>；本机 MAN.LIB = 1620，下标 = 动作片段）。</summary>
        public int Nb;

        /// <summary>
        /// 打开 MAN.LIB：只读文件头 + 19 B 条目索引 + 两张 8 B 表，载荷在
        /// <see cref="Sprite"/> 时按需 seek 读。对应旧 C <c>sh_man_open</c>（manimg.c）。
        /// </summary>
        /// <returns>
        /// 0 = 成功；-1 = 打不开 / 不是 LIB / 结构不自洽（文件头与「尾部索引 + 两表」推导的偏移不一致）；
        /// -2 = 内存不足。
        /// </returns>
        public static int Open(string path, out ShMan m)
        {
            m = null;
            if (string.IsNullOrEmpty(path)) return -1;

            FileStream fp = null;
            try
            {
                fp = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                long size = fp.Length;

                var head = new byte[15];
                if (!ReadExact(fp, 0, head, head.Length)) { fp.Dispose(); return -1; }
                if (head[0] != (byte)'L' || head[1] != (byte)'I' || head[2] != (byte)'B')
                {
                    fp.Dispose();
                    return -1;
                }

                // 旧 C 在魔数之后才检查最小文件长
                if (size < 1000) { fp.Dispose(); return -1; }

                int count = ByteUtil.U16(head, 5);
                int nb = ByteUtil.U16(head, 7);
                int na = ByteUtil.U16(head, 9);
                long tblAOffset = ByteUtil.U32(head, 0x0B);

                // 旧 C：条目数 > 0、表B 非空，且「19 B 索引 + 15 B 头 + 两张 8 B 表」必须装得下
                if (count <= 0 || nb <= 0) { fp.Dispose(); return -1; }
                if ((long)count * EntrySize + 15 + (long)(na + nb) * TableItemSize > size)
                {
                    fp.Dispose();
                    return -1;
                }

                long table = size - (long)count * EntrySize;            // 19 B 索引表偏移（旧 C 由文件长反推）
                long derivedBase = table - (long)(na + nb) * TableItemSize; // 表A 偏移（旧 C 同样反推）
                if (derivedBase < 15) { fp.Dispose(); return -1; }

                // 文件头 u32@+0xB 就是「表A 偏移」；与反推值不一致 = 结构不自洽
                // （本机 MAN/PANEL/EFFECT 三个 LIB 实测均一致；旧 C 不读该字段，这里作为交叉校验）
                if (tblAOffset != (uint)derivedBase) { fp.Dispose(); return -1; }

                var idx = new byte[count * EntrySize];
                if (!ReadExact(fp, table, idx, idx.Length)) { fp.Dispose(); return -1; }

                // 表A 放在表B 之前（报告 §4.36.3：先 u16@+9 条、后 u16@+7 条）；na = 0 时旧 C 也分配 1 项占位
                var tblA = new byte[Math.Max(na, 1) * TableItemSize];
                if (na > 0 && !ReadExact(fp, derivedBase, tblA, na * TableItemSize))
                {
                    fp.Dispose();
                    return -1;
                }

                var tblB = new byte[nb * TableItemSize];
                if (!ReadExact(fp, derivedBase + (long)na * TableItemSize, tblB, tblB.Length))
                {
                    fp.Dispose();
                    return -1;
                }

                m = new ShMan();
                m._fp = fp;
                m._idx = idx;
                m._tblA = tblA;
                m._tblB = tblB;
                m._size = size;
                m._table = table;
                m.Count = count;
                m.Na = na;
                m.Nb = nb;
                return 0;
            }
            catch (OutOfMemoryException)
            {
                if (fp != null) fp.Dispose();
                return -2;
            }
            catch (IOException)
            {
                if (fp != null) fp.Dispose();
                return -1;
            }
            catch (UnauthorizedAccessException)
            {
                if (fp != null) fp.Dispose();
                return -1;
            }
            catch (ArgumentException)
            {
                if (fp != null) fp.Dispose();
                return -1;
            }
            catch (NotSupportedException)
            {
                if (fp != null) fp.Dispose();
                return -1;
            }
            catch (System.Security.SecurityException)
            {
                if (fp != null) fp.Dispose();
                return -1;
            }
        }

        /// <summary>
        /// 关闭文件句柄并释放索引/表（可重复调用）。对应旧 C <c>sh_man_close</c>（manimg.c）：
        /// 旧 C 用 <c>memset</c> 把结构清零，所以关闭后 <see cref="Count"/> / <see cref="Na"/> /
        /// <see cref="Nb"/> 归 0，再调 <see cref="Sprite"/> 返回 -1。
        /// </summary>
        public void Close()
        {
            FileStream fp = _fp;
            _fp = null;
            _idx = null;
            _tblA = null;
            _tblB = null;
            _size = 0;
            _table = 0;
            Count = 0;
            Na = 0;
            Nb = 0;
            if (fp != null)
            {
                try { fp.Dispose(); }
                catch (IOException) { /* 关闭失败不影响内存状态（旧 C fclose 也一样忽略） */ }
            }
        }

        /// <summary>
        /// 取「形象类 <paramref name="cls"/>」的站立帧。对应旧 C <c>sh_man_sprite</c>（manimg.c）：
        /// 表A[cls] 的首片段 → 表B 的首条目 → 解码该条目。
        /// </summary>
        /// <param name="cls">形象类（0..Na-1；MAN.LIB 为 0..71，与 HUMAN.HUM 职业索引同号）。</param>
        /// <param name="px">成功时为 w×h 的 8bpp 调色板索引像素（0 = 透明）。</param>
        /// <param name="w">图宽。</param>
        /// <param name="h">图高。</param>
        /// <param name="entry">选中并解码的 19 B 条目号（0..Count-1）；失败时旧 C 也会先写入该值。</param>
        /// <returns>0 = 成功；-1 = 未打开 / cls 越界 / 表指针越界 / 条目解码失败。</returns>
        public int Sprite(int cls, out byte[] px, out int w, out int h, out int entry)
        {
            px = null;
            w = 0;
            h = 0;
            entry = -1;

            if (_fp == null || _idx == null || _tblA == null || _tblB == null) return -1;
            if (cls < 0 || cls >= Na) return -1;

            // 表A 项 = [首片段, 末片段, 数量, 动作/保留]；站立帧只取首片段，旧 C 也读而不消费末片段
            int g0 = ByteUtil.U16(_tblA, cls * TableItemSize + 0);
            if (g0 < 0 || g0 >= Nb) return -1;

            // 表B 项 = [首条目, 末条目, 帧数, 动作码]；取首条目 = 该动作组第一帧
            int e0 = ByteUtil.U16(_tblB, g0 * TableItemSize + 0);
            if (e0 < 0 || e0 >= Count) return -1;

            entry = e0; // 旧 C 在解码前就写 *entry
            return DecodeEntry(e0, out px, out w, out h);
        }

        /// <summary>
        /// 取「职业 + 动作码 + 同动作码组序号 k + 朝向」的逐帧条目区间（闭区间，单位 = 19 B 条目下标）。
        /// <para>语义（分析报告 §4.36 / 动画时钟报告）：表A[cls] 给出段区间
        /// <c>[首片段, 末片段, 数量, 0]</c>；段按 <b>4 个一组（朝向 0..3）</b>排列，同组 4 段动作码相同。
        /// 技能 58 B 子项的 <c>+0x03</c> 就是「同动作码内的第几组（k）」：技能/待机动作码 = 0，
        /// 走路 = 1、受击 = 2、防御 = 3。</para>
        /// </summary>
        /// <param name="cls">形象类（= 职业 id）。</param>
        /// <param name="action">动作码（0 = 待机/技能，1 = 走路，2 = 受击，3 = 防御）。</param>
        /// <param name="groupK">同动作码内的第几组（0 基）。</param>
        /// <param name="facing">朝向 0..3。</param>
        /// <returns>0 = 成功；-1 = 未打开 / 参数越界 / 该职业没有该动作组。</returns>
        public int AnimRange(int cls, int action, int groupK, int facing, out int firstEntry, out int lastEntry)
        {
            firstEntry = 0;
            lastEntry = 0;
            if (_fp == null || _idx == null || _tblA == null || _tblB == null) return -1;
            if (cls < 0 || cls >= Na || facing < 0 || facing > 3 || groupK < 0) return -1;

            int a = cls * TableItemSize;
            int firstSeg = ByteUtil.U16(_tblA, a + 0);
            int segCount = ByteUtil.U16(_tblA, a + 4);
            if (firstSeg < 0 || segCount <= 0 || firstSeg + segCount > Nb) return -1;

            int groupStart = -1;
            int seen = 0;
            for (int g = firstSeg; g + 4 <= firstSeg + segCount; g += 4)
            {
                int act = ByteUtil.U16(_tblB, g * TableItemSize + 6);
                if (act != action) continue;
                if (seen == groupK) { groupStart = g; break; }
                seen++;
            }
            if (groupStart < 0) return -1;

            int seg = groupStart + facing;
            if (seg < firstSeg || seg >= firstSeg + segCount) return -1;
            if (ByteUtil.U16(_tblB, seg * TableItemSize + 6) != action) return -1;

            int fe = ByteUtil.U16(_tblB, seg * TableItemSize + 0);
            int le = ByteUtil.U16(_tblB, seg * TableItemSize + 2);
            if (fe < 0 || le < fe || le >= Count) return -1;

            firstEntry = fe;
            lastEntry = le;
            return 0;
        }

        /// <summary>
        /// 统计某个职业里指定动作码的完整动作组数（每组 4 个朝向段，四段动作码一致）。
        /// 用于枚举技能可用的动作组（动作码 0）以及资源管理；不解码帧载荷。
        /// </summary>
        /// <param name="cls">形象类（0..Na-1）。</param>
        /// <param name="action">动作码（技能 = 0；0 基，不允许负数）。</param>
        /// <returns>动作组数量；未打开/参数越界/表不自洽返回 -1。</returns>
        public int ActionGroupCount(int cls, int action)
        {
            if (_tblA == null || _tblB == null) return -1;
            if (cls < 0 || cls >= Na || action < 0) return -1;

            int a = cls * TableItemSize;
            int firstSeg = ByteUtil.U16(_tblA, a + 0);
            int segCount = ByteUtil.U16(_tblA, a + 4);
            if (firstSeg < 0 || segCount <= 0 || firstSeg + segCount > Nb) return -1;

            int groups = 0;
            int end = firstSeg + segCount;
            for (int g = firstSeg; g + 4 <= end; g += 4)
            {
                bool matches = true;
                for (int f = 0; f < 4; f++)
                {
                    if (ByteUtil.U16(_tblB, (g + f) * TableItemSize + 6) != action)
                    {
                        matches = false;
                        break;
                    }
                }
                if (matches) groups++;
            }
            return groups;
        }

        /// <summary>解码任意 19 B 条目（供动画预览按条目下标取帧）。返回 0 = 成功。</summary>
        public int FrameEntry(int entry, out byte[] px, out int w, out int h)
        {
            return DecodeEntry(entry, out px, out w, out h);
        }

        /// <summary>
        /// 解码一个 19 B 条目。对应旧 C <c>manimg.c::decode_entry</c>（静态函数）。
        /// 像素编码与 GRP 相同，统一走 <see cref="ShRleCodec"/>。
        /// </summary>
        private int DecodeEntry(int entry, out byte[] px, out int w, out int h)
        {
            px = null;
            w = 0;
            h = 0;
            if (_fp == null || _idx == null || entry < 0 || entry >= Count) return -1;

            int e = entry * EntrySize;
            long off = ByteUtil.U32(_idx, e + 0);
            int ew = ByteUtil.U16(_idx, e + 4);
            int eh = ByteUtil.U16(_idx, e + 8);
            int flag = _idx[e + 14];
            long len = ByteUtil.U32(_idx, e + 15);

            // 旧 C：尺寸上限 512（MAN 实测最大 186×189）、载荷 1..262144 B
            if (ew <= 0 || eh <= 0 || ew > 512 || eh > 512) return -1;
            if (len <= 0 || len > 262144) return -1;
            if (off < 0 || off >= _size || len > _size - off) return -1;

            var buf = new byte[(int)len];
            if (!ReadExact(_fp, off, buf, buf.Length)) return -1;

            if (flag == 0)
            {
                // 原样存放：旧 C 要求载荷不少于 W×H（多出的字节忽略）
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

        /// <summary>从指定偏移读满 <paramref name="count"/> 字节；短读/越界返回 false（对应旧 C fread != len 判失败）。</summary>
        private static bool ReadExact(FileStream fp, long offset, byte[] buf, int count)
        {
            if (fp == null || buf == null) return false;
            if (offset < 0 || count < 0 || count > buf.Length) return false;
            if (offset + count > fp.Length) return false;

            fp.Position = offset;
            int got = 0;
            while (got < count)
            {
                int n = fp.Read(buf, got, count - got);
                if (n <= 0) return false;
                got += n;
            }
            return true;
        }
    }
}
