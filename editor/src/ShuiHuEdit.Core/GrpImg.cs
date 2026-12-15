using System;
using System.IO;

namespace ShuiHuEdit.Core
{
    /// <summary>
    /// 768 B 调色板（256 项 × R/G/B）。对应旧 C 的 <c>sh_pal</c> / <c>sh_pal_load</c>
    /// （旧实现 <c>grpimg.c</c>）。
    ///
    /// <para>格式：本游戏调色板每个分量是 <b>8 bit</b>（0..255），不是 VGA 的 6 bit 需要左移
    /// （依据分析报告 §4.34.3：<c>DEFAULT.PAL</c> 768 B = 256×RGB，实测 max=255）。
    /// 旧 C 也是把 768 B 原样读出、不做 6→8 扩展，这里保持一致。</para>
    ///
    /// <para>数据层只产出 8bpp 索引 + 调色板本身，合成 24/32bpp 由界面层负责
    /// （本模块不引用 <c>System.Drawing</c>）。</para>
    /// </summary>
    public sealed class ShPal
    {
        /// <summary>调色板固定字节数：256 × 3。</summary>
        public const int ByteSize = 768;

        /// <summary>256×3 字节，顺序 R,G,B；下标 = 8bpp 像素值（0 视为透明）。</summary>
        public byte[] Rgb;

        /// <summary>
        /// 读 768 B 调色板。对应旧 C <c>sh_pal_load</c>（grpimg.c）。
        /// </summary>
        /// <returns>
        /// 0 = 成功；-1 = 打不开 / 不足 768 B。
        /// 文件比 768 B 长时只取前 768 B（旧 C 是 <c>fread(768)</c>，多余字节不影响返回值）。
        /// </returns>
        public static int Load(string path, out ShPal p)
        {
            p = null;
            if (string.IsNullOrEmpty(path)) return -1;

            byte[] rgb = new byte[ByteSize];
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    int got = 0;
                    while (got < ByteSize)
                    {
                        int n = fs.Read(rgb, got, ByteSize - got);
                        if (n <= 0) break;
                        got += n;
                    }
                    if (got != ByteSize) return -1;
                }
            }
            catch (IOException) { return -1; }
            catch (UnauthorizedAccessException) { return -1; }
            catch (ArgumentException) { return -1; }
            catch (NotSupportedException) { return -1; }
            catch (System.Security.SecurityException) { return -1; }

            p = new ShPal { Rgb = rgb };
            return 0;
        }
    }

    /// <summary>
    /// 8bpp 逐行 RLE 解码器。GRP 的「编码 1/2」与 LIB 的「格式 1/2」是<b>同一套算法</b>：
    /// 旧 C 在 <c>grpimg.c::decode_entry</c> 与 <c>manimg.c::decode_entry</c> 里各写了一份等价实现，
    /// 本模块合并为一处，避免两个模块的像素解码漂移。
    ///
    /// <para>编码规则（分析报告 §4.17；单位是「行」，行与行首尾相接、<b>无行长度前缀</b>，
    /// 解满本行宽度即自动换行）：</para>
    /// <list type="bullet">
    ///   <item>格式 1（RLE-A）：<c>tag &amp; 0xC0 == 0xC0</c> → 下一字节重复 <c>tag &amp; 0x3F</c> 次；
    ///   否则该字节就是 1 个像素。</item>
    ///   <item>格式 2（RLE-B）：<c>tag &lt; 0x80</c> → 后跟 <c>tag+1</c> 个字面像素；
    ///   <c>tag == 0x80</c> → 单像素 0x80（旧 C 语义）；<c>tag &gt; 0x80</c> → 后跟 1 字节，
    ///   重复 <c>0x101-tag</c> 次。</item>
    /// </list>
    ///
    /// <para>像素值 0 = 透明键（绘制时不写目标像素）；解码器只产出索引，不处理透明合成。</para>
    ///
    /// <para><b>与旧 C 的唯一差异</b>：旧 C 只检查「读指针不越界」，不校验整条目是否恰好用完
    /// 声明的载荷长度；这里要求 <c>p == endExclusive</c>，把「长度字段与实际流不符」当损坏返回 -1。
    /// 实测该约束在本机游戏数据上 100% 成立（GRID 5/5、GROUND 758/758、UPPER 1018/1018、
    /// MAN 26021/26021 条目全部恰好闭合），不改变任何正常文件的行为，但能抓住截断/错位的坏数据。</para>
    /// </summary>
    internal static class ShRleCodec
    {
        /// <summary>
        /// 解码一段逐行 RLE。对应旧 C <c>grpimg.c::decode_entry</c> 的 flag 1/2 分支
        /// 与 <c>manimg.c::decode_entry</c> 的 flag 1/2 分支。
        /// </summary>
        /// <param name="src">载荷所在缓冲区。</param>
        /// <param name="start">载荷起始下标（含）。</param>
        /// <param name="endExclusive">载荷结束下标（不含）= 起始 + 条目声明的载荷长度。</param>
        /// <param name="w">图宽（像素）。</param>
        /// <param name="h">图高（行数）。</param>
        /// <param name="flag">编码：1 = RLE-A，2 = RLE-B（其它值返回 -1）。</param>
        /// <param name="px">成功时为 w×h 的 8bpp 索引像素，0 = 透明；失败为 null。</param>
        /// <returns>0 = 成功；-1 = 编码非法 / 越界 / 未恰好用完载荷。</returns>
        internal static int Decode(byte[] src, int start, int endExclusive, int w, int h, int flag, out byte[] px)
        {
            px = null;
            if (src == null) return -1;
            if (w <= 0 || h <= 0) return -1;
            if (start < 0 || endExclusive > src.Length || start > endExclusive) return -1;
            if (flag != 1 && flag != 2) return -1;

            long total = (long)w * h;
            if (total <= 0 || total > int.MaxValue) return -1;

            byte[] outPx = new byte[(int)total];
            int p = start;

            for (int y = 0; y < h; y++)
            {
                int x = 0;
                int row = y * w;
                while (x < w)
                {
                    if (p >= endExclusive) return -1;
                    int tag = src[p];

                    if (flag == 1)
                    {
                        if ((tag & 0xC0) == 0xC0)
                        {
                            // 单色游程：长度 0..63（长度 0 合法但空转，旧 C 同）
                            int n = tag & 0x3F;
                            if (p + 1 >= endExclusive) return -1;
                            int v = src[p + 1];
                            p += 2;
                            for (int k = 0; k < n && x < w; k++) outPx[row + x++] = (byte)v;
                        }
                        else
                        {
                            // 字面单像素
                            outPx[row + x++] = src[p];
                            p += 1;
                        }
                    }
                    else
                    {
                        if (tag < 0x80)
                        {
                            // 字面游程：长度 1..128
                            int n = tag + 1;
                            if (p + 1 + n > endExclusive) return -1;
                            for (int k = 0; k < n && x < w; k++) outPx[row + x++] = src[p + 1 + k];
                            p += n + 1;
                        }
                        else if (tag == 0x80)
                        {
                            // 旧 C 把 0x80 当「单像素值 0x80」；报告 §4.34.3 的 PANEL 分析记为
                            // 「0x80 空操作、全库 0 次出现」——两种解释在游戏数据上等价（本 token 不出现）。
                            outPx[row + x++] = 0x80;
                            p += 1;
                        }
                        else
                        {
                            // 单色游程：长度 2..128
                            int n = 0x101 - tag;
                            if (p + 1 >= endExclusive) return -1;
                            int v = src[p + 1];
                            p += 2;
                            for (int k = 0; k < n && x < w; k++) outPx[row + x++] = (byte)v;
                        }
                    }
                }
            }

            // 整条目必须恰好用完声明的载荷长度（见类注释：旧 C 未校验，本实现作为损坏检测）
            if (p != endExclusive) return -1;

            px = outPx;
            return 0;
        }
    }

    /// <summary>
    /// GRP 图块库（关卡页真实地图渲染用）。对应旧 C 的 <c>sh_grp</c> / <c>sh_grp_load</c> /
    /// <c>sh_grp_decode</c> / <c>sh_grp_entry_wh</c>（<c>grpimg.c</c>、<c>grpimg.h</c>）。
    ///
    /// <para><b>容器</b>（分析报告 §4.17 的加载器实测 + §4.34.3）：文件头 <c>0x8B = 139 B</c>；
    /// 头内 <c>"GRP"</c>@+0、u16 版本@+3（=0x0100）、u16 条目数@+5、u32 条目表偏移@+7。</para>
    ///
    /// <para><b>条目 20 B</b>：+0 u32 载荷偏移 / +6 u16 宽 / +8 u16 高 / +10 i16 锚点X /
    /// +12 i16 锚点Y / +14 u8 编码（0 = 原样 W×H，1 = RLE-A，2 = RLE-B）/ +16 u32 载荷长度。
    /// 载荷在文件 +0 处起；像素 = 8bpp 调色板索引，0 视为透明。</para>
    ///
    /// <para>注：报告 §4.34.3 把 +4 记为「图宽」、+6 记为「第二宽度」；实测三个 GRP 的
    /// 全部 1,781 个条目上 <c>+4 == +6</c>，旧 C 用 +6 取宽（本实现照旧 C），两者等价。</para>
    /// </summary>
    public sealed class ShGrp
    {
        /// <summary>
        /// 任务书 API 保留常量（旧 <c>grpimg.h</c> 无此常量）。
        /// 占位值 0：本类定位条目表只依赖头里的 u32@+7，不依赖「头长」；
        /// GRP 实际文件头长度是 <c>0x8B = 139 B</c>（分析报告 §4.17），首个载荷偏移即 139。
        /// </summary>
        public const int HeaderSize = 0;

        /// <summary>单个条目结构尺寸：20 B（分析报告 §4.17）。</summary>
        public const int EntrySize = 20;

        /// <summary>整个 GRP 文件字节（旧 C 把文件一次读进内存，解码时按条目偏移取）。</summary>
        private byte[] _data;

        /// <summary>条目数（旧 C <c>sh_grp.count</c>）。</summary>
        public int Count;

        /// <summary>条目表在文件内的偏移（旧 C <c>sh_grp.table</c>，取自头 u32@+7）。</summary>
        public int Table;

        /// <summary>
        /// 读入 GRP。对应旧 C <c>sh_grp_load</c>（grpimg.c）。
        /// </summary>
        /// <returns>
        /// 0 = 成功；-1 = 打不开 / 文件不足 20 B；
        /// -2 = 内存不足；-3 = 不是 GRP（前三字节不是 <c>"GRP"</c>）；
        /// -4 = 结构不自洽（条目数不在 1..4096，或条目表越出文件末尾）。
        /// </returns>
        public static int Load(string path, out ShGrp g)
        {
            g = null;
            if (string.IsNullOrEmpty(path)) return -1;

            byte[] data;
            try
            {
                data = FileIo.ReadAllBytes(path);
            }
            catch (OutOfMemoryException) { return -2; }
            catch (IOException) { return -1; }
            catch (UnauthorizedAccessException) { return -1; }
            catch (ArgumentException) { return -1; }
            catch (NotSupportedException) { return -1; }
            catch (System.Security.SecurityException) { return -1; }

            // 旧 C：文件 < 20 B 直接当打不开（-1），连魔数都不看
            if (data.Length < 20) return -1;

            // 魔数检查放在长度检查之后，与旧 C 的检查顺序一致（错文件得到 -3 而不是 -1）
            if (data[0] != (byte)'G' || data[1] != (byte)'R' || data[2] != (byte)'P') return -3;

            int count = ByteUtil.U16(data, 5);
            uint table = ByteUtil.U32(data, 7);

            // 旧 C：1..4096 条；条目表必须完整落在文件内，否则 -4
            if (count <= 0 || count > 4096) return -4;
            if ((long)table + (long)count * EntrySize > data.Length) return -4;

            g = new ShGrp();
            g._data = data;
            g.Count = count;
            g.Table = (int)table;
            return 0;
        }

        /// <summary>
        /// 解码条目 <paramref name="idx"/>（0 基）。对应旧 C <c>sh_grp_decode</c>（grpimg.c）。
        /// </summary>
        /// <param name="idx">条目下标。</param>
        /// <param name="px">成功时为 w×h 的 8bpp 调色板索引像素（0 = 透明）。</param>
        /// <param name="w">图宽。</param>
        /// <param name="h">图高。</param>
        /// <returns>0 = 成功；-1 = 下标越界 / 条目损坏（尺寸非法、载荷越界、RLE 未闭合或编码未知）。</returns>
        public int Decode(int idx, out byte[] px, out int w, out int h)
        {
            px = null;
            w = 0;
            h = 0;
            if (_data == null || idx < 0 || idx >= Count) return -1;

            int e = Table + idx * EntrySize;
            long off = ByteUtil.U32(_data, e + 0);
            int ew = ByteUtil.U16(_data, e + 6);
            int eh = ByteUtil.U16(_data, e + 8);
            int flag = _data[e + 14];
            long len = ByteUtil.U32(_data, e + 16);

            // 旧 C 的尺寸上限（防止坏数据触发超大分配）
            if (ew <= 0 || eh <= 0 || ew > 4096 || eh > 4096) return -1;
            // 载荷必须整体落在文件内（旧 C 只对 flag=0 做该检查；这里统一收紧，理由见 ShRleCodec）
            if (off < 0 || off >= _data.Length || len > _data.Length - off) return -1;

            if (flag == 0)
            {
                // 原样存放：旧 C 要求 len 必须恰好等于 W×H
                if (len != (long)ew * eh) return -1;
                var raw = new byte[ew * eh];
                Buffer.BlockCopy(_data, (int)off, raw, 0, raw.Length);
                px = raw;
                w = ew;
                h = eh;
                return 0;
            }

            if (flag != 1 && flag != 2) return -1;
            int rc = ShRleCodec.Decode(_data, (int)off, (int)(off + len), ew, eh, flag, out byte[] pixels);
            if (rc != 0) return -1;

            px = pixels;
            w = ew;
            h = eh;
            return 0;
        }

        /// <summary>
        /// 只读条目头里的宽高（不解码载荷）。对应旧 C <c>sh_grp_entry_wh</c>（grpimg.c）。
        /// </summary>
        /// <returns>0 = 成功；-1 = 下标越界。</returns>
        public int EntryWh(int idx, out int w, out int h)
        {
            w = 0;
            h = 0;
            if (_data == null || idx < 0 || idx >= Count) return -1;

            int e = Table + idx * EntrySize;
            w = ByteUtil.U16(_data, e + 6);
            h = ByteUtil.U16(_data, e + 8);
            return 0;
        }

        /// <summary>
        /// 只读条目头里的<b>锚点</b>（条目 +0x0A / +0x0C，各 u16）。图块绘制时左上角 =
        /// <c>(格投影 x − ax, 格投影 y − ay − z)</c>；Q10 补充：旧 API 只有 <see cref="EntryWh"/>，
        /// 地图渲染器只能自己再解析一遍 20 B 条目表。
        /// </summary>
        /// <returns>0 = 成功；-1 = 下标越界 / 未载入。</returns>
        public int EntryAnchor(int idx, out int ax, out int ay)
        {
            ax = 0;
            ay = 0;
            if (_data == null || idx < 0 || idx >= Count) return -1;

            int e = Table + idx * EntrySize;
            ax = ByteUtil.U16(_data, e + 0x0A);
            ay = ByteUtil.U16(_data, e + 0x0C);
            return 0;
        }
    }
}
