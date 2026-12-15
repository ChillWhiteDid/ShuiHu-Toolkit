using System;
using System.Collections.Generic;
using System.IO;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.Tests
{
    /// <summary>
    /// img 模块（图像解码数据层）自检：GRP 图块库 + MAN.LIB 人物精灵 + 768 B 调色板。
    ///
    /// <para>对应旧 C <c>grpimg.c</c> / <c>manimg.c</c>；格式依据《ShuiHu-分析报告》
    /// §4.17（GRP 头 / 20 B 条目 / 像素编码）、§4.34.3（调色板 8 bit 分量）、
    /// §4.36.3（LIB 双层区间表）、§4.36.4（用两表取站立帧）。</para>
    ///
    /// <para>数据文件在 <c>&lt;repo&gt;\out\game\Data</c>（gitignore，本机存在）；
    /// 任缺一个就打印 SKIP 并直接返回（不 FAIL），因为仓库里不含游戏本体。</para>
    ///
    /// <para>测试口径（吸取「能解码 != 解对了」的教训）：不只断言「返回 0」，
    /// 还验文件结构不变量（两表闭区间首尾相接、条目载荷区连续、表偏移自洽）、
    /// 手工构造的 flag 0/1/2 像素流逐字节比对、以及模块结果与原始文件解析的交叉一致性。</para>
    /// </summary>
    public sealed class ImgTests : ITestSuite
    {
        /// <summary>套件名（CLI 过滤用，如 <c>ShuiHuEdit.Tests.exe img</c>）。</summary>
        public string Name { get { return "img"; } }

        public void Run(TestRunner t)
        {
            string dataDir = TestPaths.GameDataDir;
            string palPath = Path.Combine(dataDir, "DEFAULT.PAL");
            string gridPath = Path.Combine(dataDir, "GRID.GRP");
            string groundPath = Path.Combine(dataDir, "GROUND.GRP");
            string upperPath = Path.Combine(dataDir, "UPPER.GRP");
            string manPath = Path.Combine(dataDir, "MAN.LIB");

            string[] required = { palPath, gridPath, groundPath, upperPath, manPath };
            var missing = new List<string>();
            foreach (string p in required)
                if (!File.Exists(p)) missing.Add(Path.GetFileName(p));
            if (missing.Count > 0)
            {
                TestRunner.Info("SKIP img：缺游戏数据文件 " + string.Join(", ", missing.ToArray()) +
                                "（目录 " + dataDir + "）");
                return;
            }

            string workDir = TestPaths.FreshWorkDir("img");

            RunPalette(t, palPath);
            RunGrpFile(t, "GRID.GRP", gridPath, 5);
            RunGrpFile(t, "GROUND.GRP", groundPath, 758);
            RunGrpFile(t, "UPPER.GRP", upperPath, 1018);
            RunGrpCodec(t, workDir);
            RunMan(t, manPath, workDir);
            RunErrorCodes(t, palPath, groundPath, workDir);

            TestRunner.Info("img：调色板 + 3 个 GRP + MAN.LIB 检查完成");
        }

        // ------------------------------------------------------------------
        // 调色板
        // ------------------------------------------------------------------

        private static void RunPalette(TestRunner t, string palPath)
        {
            t.Section("pal");
            int rc = ShPal.Load(palPath, out ShPal pal);
            t.EqInt(0, rc, "DEFAULT.PAL：ShPal.Load 返回 0");
            if (!t.Check(pal != null && pal.Rgb != null, "DEFAULT.PAL：Rgb 非空")) return;

            t.EqInt(ShPal.ByteSize, pal.Rgb.Length, "DEFAULT.PAL：Rgb 长度 = 768（256 项 × RGB）");

            byte[] raw = File.ReadAllBytes(palPath);
            t.EqInt(768, raw.Length, "DEFAULT.PAL：文件长度 768（实测不变量）");
            if (raw.Length >= 768 && pal.Rgb.Length == 768)
            {
                var expected = new byte[768];
                Buffer.BlockCopy(raw, 0, expected, 0, 768);
                t.EqBytes(expected, pal.Rgb,
                          "DEFAULT.PAL：逐字节等于文件前 768 B（8 bit 分量，无 6→8 扩展）");
            }
        }

        // ------------------------------------------------------------------
        // GRP：真实文件全条目遍历 + 与原始条目头交叉验证
        // ------------------------------------------------------------------

        private static void RunGrpFile(TestRunner t, string name, string path, int expectedCount)
        {
            t.Section(name);
            int rc = ShGrp.Load(path, out ShGrp g);
            t.EqInt(0, rc, name + "：ShGrp.Load 返回 0");
            if (rc != 0 || g == null) return;

            t.EqInt(expectedCount, g.Count, name + "：条目数（实测不变量）");

            byte[] raw = File.ReadAllBytes(path);
            int rCount = Rd16(raw, 5);
            long rTable = Rd32(raw, 7);
            t.EqInt(rCount, g.Count, name + "：文件头 u16@+5 条目数 与模块一致");
            t.EqInt(rTable, g.Table, name + "：文件头 u32@+7 条目表偏移 与模块一致");
            t.Check(rTable >= 0 && rTable + (long)rCount * 20 <= raw.Length,
                    name + "：条目表落在文件内");

            int decoded = 0, failed = 0, dimBad = 0, whBad = 0, flagBad = 0;
            long pixels = 0, nonzeroPixels = 0;
            int minNonZero = int.MaxValue;
            int firstBad = -1;

            for (int i = 0; i < g.Count; i++)
            {
                // 原始条目头（+6 宽 / +8 高 / +14 编码），用于和模块 Decode/EntryWh 交叉验证
                int e = (int)rTable + i * 20;
                int rw = Rd16(raw, e + 6);
                int rh = Rd16(raw, e + 8);
                int rflag = raw[e + 14];
                if (rflag < 0 || rflag > 2) flagBad++;

                int d = g.Decode(i, out byte[] px, out int w, out int h);
                if (d != 0)
                {
                    failed++;
                    if (firstBad < 0) firstBad = i;
                    continue;
                }
                decoded++;
                if (w <= 0 || h <= 0 || px == null || px.Length != w * h) { dimBad++; continue; }
                if (w != rw || h != rh) whBad++;
                int ew, eh;
                if (g.EntryWh(i, out ew, out eh) != 0 || ew != w || eh != h) whBad++;

                pixels += px.Length;
                int nz = 0;
                for (int k = 0; k < px.Length; k++)
                    if (px[k] != 0) nz++;
                nonzeroPixels += nz;
                if (nz < minNonZero) minNonZero = nz;
            }

            t.EqInt(g.Count, decoded, name + "：全部条目 Decode 返回 0（" + g.Count + "/" + g.Count + "）");
            t.EqInt(0, failed, name + "：无解码失败条目" +
                                 (firstBad >= 0 ? "（首个 #" + firstBad + "）" : string.Empty));
            t.EqInt(0, dimBad, name + "：每条 w>0 且 h>0 且 px.Length == w*h");
            t.EqInt(0, whBad, name + "：Decode 尺寸 / EntryWh 与原始条目 +6/+8 一致");
            t.EqInt(0, flagBad, name + "：全部条目编码 flag 都在 0/1/2 之内");
            t.Check(pixels > 0, name + "：解码像素总量 > 0");
            t.Check(nonzeroPixels > 0, name + "：解出的像素并非全 0（证明 RLE 真的落了像素）");

            TestRunner.Info(name + "：条目 " + decoded + "/" + g.Count + " 全部解码，像素 " + pixels +
                            "（非 0 " + nonzeroPixels + "，单条最少非 0 " + minNonZero + "）");
        }

        // ------------------------------------------------------------------
        // GRP 编码语义：手工构造 flag 0 / 1 / 2 的图块，逐字节比对解出的像素
        // ------------------------------------------------------------------

        private static void RunGrpCodec(TestRunner t, string workDir)
        {
            t.Section("grp-codec");
            string miniPath = Path.Combine(workDir, "mini.grp");
            File.WriteAllBytes(miniPath, BuildMiniGrp());

            int rc = ShGrp.Load(miniPath, out ShGrp g);
            t.EqInt(0, rc, "构造 GRP：Load 返回 0");
            if (rc != 0 || g == null) return;
            t.EqInt(3, g.Count, "构造 GRP：条目数 3");

            ExpectGrp(t, g, 0, 2, 2, new byte[] { 1, 2, 3, 4 },
                      "构造 GRP：flag=0 原样复制");
            ExpectGrp(t, g, 1, 4, 2, new byte[] { 1, 9, 9, 9, 1, 9, 9, 9 },
                      "构造 GRP：flag=1 RLE-A（字面像素 + 单色游程，行间不补齐）");
            ExpectGrp(t, g, 2, 4, 2, new byte[] { 5, 6, 7, 8, 11, 11, 11, 11 },
                      "构造 GRP：flag=2 RLE-B（字面游程 + 单色游程）");
        }

        private static void ExpectGrp(TestRunner t, ShGrp g, int idx, int w, int h, byte[] pixels, string what)
        {
            int rc = g.Decode(idx, out byte[] px, out int dw, out int dh);
            if (!t.EqInt(0, rc, what + "：Decode 返回 0")) return;
            t.EqInt(w, dw, what + "：宽");
            t.EqInt(h, dh, what + "：高");
            if (px == null) { t.Fail(what + "：px 为 null"); return; }
            t.EqBytes(pixels, px, what + "：像素");
        }

        /// <summary>
        /// 构造一个 97 B 的合法 GRP：3 个条目分别是 flag 0 / 1 / 2，尺寸与像素已知。
        /// 条目表 @20，载荷 @80/84/90。
        /// </summary>
        private static byte[] BuildMiniGrp()
        {
            byte[] b = new byte[80 + 4 + 6 + 7];
            b[0] = (byte)'G'; b[1] = (byte)'R'; b[2] = (byte)'P';
            b[3] = 0; b[4] = 1;
            PutU16(b, 5, 3);
            PutU32(b, 7, 20);

            // entry 0：flag=0，2×2，len=4，载荷 @80
            PutU32(b, 20 + 0, 80); PutU16(b, 20 + 4, 2); PutU16(b, 20 + 6, 2);
            PutU16(b, 20 + 8, 2); b[20 + 14] = 0; PutU32(b, 20 + 16, 4);
            // entry 1：flag=1（RLE-A），4×2，len=6，载荷 @84
            PutU32(b, 40 + 0, 84); PutU16(b, 40 + 4, 4); PutU16(b, 40 + 6, 4);
            PutU16(b, 40 + 8, 2); b[40 + 14] = 1; PutU32(b, 40 + 16, 6);
            // entry 2：flag=2（RLE-B），4×2，len=7，载荷 @90
            PutU32(b, 60 + 0, 90); PutU16(b, 60 + 4, 4); PutU16(b, 60 + 6, 4);
            PutU16(b, 60 + 8, 2); b[60 + 14] = 2; PutU32(b, 60 + 16, 7);

            byte[] p0 = { 1, 2, 3, 4 };
            byte[] p1 = { 0x01, 0xC3, 0x09, 0x01, 0xC3, 0x09 };  // 每行 [1, 9,9,9]
            byte[] p2 = { 0x03, 5, 6, 7, 8, 0xFD, 0x0B };       // 行1 [5,6,7,8]，行2 [11,11,11,11]
            Buffer.BlockCopy(p0, 0, b, 80, p0.Length);
            Buffer.BlockCopy(p1, 0, b, 84, p1.Length);
            Buffer.BlockCopy(p2, 0, b, 90, p2.Length);
            return b;
        }

        // ------------------------------------------------------------------
        // MAN.LIB：模块与原始文件（表闭合 / 载荷连续 / 站立帧）交叉验证
        // ------------------------------------------------------------------

        private static void RunMan(TestRunner t, string manPath, string workDir)
        {
            t.Section("man");
            byte[] raw = File.ReadAllBytes(manPath);
            int rc = ShMan.Open(manPath, out ShMan m);
            t.EqInt(0, rc, "MAN.LIB：ShMan.Open 返回 0");
            if (rc != 0 || m == null) return;

            try
            {
                RunManData(t, raw, m);
            }
            finally
            {
                m.Close();
            }

            // 旧 C sh_man_close 用 memset 清零结构：关闭后索引没了，取帧应失败
            t.EqInt(-1, m.Sprite(0, out _, out _, out _, out _), "MAN：Close 后 Sprite 返回 -1（旧 C 清零语义）");
            t.EqInt(0, m.Count, "MAN：Close 后 Count 归 0");
            t.EqInt(0, m.Na, "MAN：Close 后 Na 归 0");
            t.EqInt(0, m.Nb, "MAN：Close 后 Nb 归 0");

            RunManCrafted(t, workDir);
        }

        private static void RunManData(TestRunner t, byte[] raw, ShMan m)
        {
            int rCount = Rd16(raw, 5);
            int rNb = Rd16(raw, 7);
            int rNa = Rd16(raw, 9);
            long tblAOff = Rd32(raw, 0x0B);
            long indexOff = raw.Length - (long)rCount * 19;
            long derivedBase = indexOff - (long)(rNa + rNb) * 8;
            long tblBOff = tblAOff + (long)rNa * 8;

            // 计数（实测不变量；旧 C 从 u32@+7 拆出 nb/na，这里按头里两个 u16 读，等价）
            t.EqInt(26021, m.Count, "MAN.LIB：Count == 26021（实测不变量）");
            t.EqInt(72, m.Na, "MAN.LIB：表A 条数 Na == 72（实测不变量）");
            t.EqInt(1620, m.Nb, "MAN.LIB：表B 条数 Nb == 1620（实测不变量）");
            t.EqInt(rCount, m.Count, "MAN.LIB：文件头 u16@+5 条目数 与模块一致");
            t.EqInt(rNb, m.Nb, "MAN.LIB：文件头 u16@+7 表B 条数 与模块一致");
            t.EqInt(rNa, m.Na, "MAN.LIB：文件头 u16@+9 表A 条数 与模块一致");
            t.EqInt(derivedBase, tblAOff,
                    "MAN.LIB：文件头 u32@+0xB（表A 偏移）与「尾部 19 B 索引 + 两表」推导一致");

            // 表A：72 项闭区间，首尾相接，覆盖表B 的 0..1619（0 缺失 / 0 重叠）
            int prevEnd = -1;
            int aViolations = 0;
            for (int cls = 0; cls < rNa; cls++)
            {
                int at = (int)tblAOff + cls * 8;
                int s0 = Rd16(raw, at), s1 = Rd16(raw, at + 2), n = Rd16(raw, at + 4);
                if (s0 != prevEnd + 1) aViolations++;
                if (n != s1 - s0 + 1) aViolations++;
                prevEnd = s1;
            }
            t.EqInt(0, aViolations, "表A：72 项闭区间首尾相接且「数量 == 末-首+1」");
            t.EqInt(rNb - 1, prevEnd, "表A：末项末片段 == 表B 条数-1（覆盖全部 1620 项）");

            // 表B：1620 项闭区间，首尾相接，覆盖 26,021 条目（0 缺失 / 0 重叠）
            prevEnd = -1;
            int bViolations = 0;
            long frames = 0;
            for (int g = 0; g < rNb; g++)
            {
                int at = (int)tblBOff + g * 8;
                int s0 = Rd16(raw, at), s1 = Rd16(raw, at + 2), n = Rd16(raw, at + 4);
                if (s0 != prevEnd + 1) bViolations++;
                if (n != s1 - s0 + 1) bViolations++;
                frames += n;
                prevEnd = s1;
            }
            t.EqInt(0, bViolations, "表B：1620 项闭区间首尾相接且「数量 == 末-首+1」");
            t.EqInt(rCount - 1, prevEnd, "表B：末项末条目 == 条目数-1（覆盖全部 26021 条目，0 缺失/重叠）");
            t.EqInt(rCount, frames, "表B：帧数合计 == 条目总数（26021）");

            // 19 B 条目索引：载荷区紧跟 15 B 文件头连续铺满，最后恰好接上表A
            long expectedOff = 15;
            int idxViolations = 0;
            for (int e = 0; e < rCount; e++)
            {
                int at = (int)indexOff + e * 19;
                long off = Rd32(raw, at);
                long len = Rd32(raw, at + 15);
                if (off != expectedOff) idxViolations++;
                expectedOff = off + len;
            }
            t.EqInt(0, idxViolations, "19 B 条目：载荷偏移首尾相接（无空洞 / 无重叠）");
            t.EqInt(tblAOff, expectedOff, "19 B 条目：载荷区结束 == 表A 偏移（15 + Σ载荷长度）");

            // 站立帧：cls 0..71 全部可解码；条目号 / 尺寸与原始表交叉一致
            int ok = 0, bad = 0, dimBad = 0, entryBad = 0;
            long pixels = 0;
            int firstBad = -1;
            for (int cls = 0; cls < m.Na; cls++)
            {
                int spr = m.Sprite(cls, out byte[] px, out int w, out int h, out int entry);
                if (spr != 0)
                {
                    bad++;
                    if (firstBad < 0) firstBad = cls;
                    continue;
                }
                ok++;
                if (px == null || w <= 0 || h <= 0 || px.Length != w * h) { dimBad++; continue; }
                pixels += px.Length;

                // 表A[cls].首片段 → 表B.首条目（旧 C 取帧语义），并用原始 19 B 条目核对尺寸
                int g0 = Rd16(raw, (int)tblAOff + cls * 8);
                int e0 = Rd16(raw, (int)tblBOff + g0 * 8);
                if (entry != e0) entryBad++;
                int at = (int)indexOff + e0 * 19;
                if (Rd16(raw, at + 4) != w || Rd16(raw, at + 8) != h) dimBad++;
            }
            t.EqInt(m.Na, ok, "Sprite：cls 0..71 全部返回 0（" + m.Na + "/" + m.Na + "）");
            t.EqInt(0, bad, "Sprite：无失败" + (firstBad >= 0 ? "（首个 cls=" + firstBad + "）" : string.Empty));
            t.EqInt(0, dimBad, "Sprite：w>0 / h>0 / px.Length == w*h，且尺寸 == 原始条目 +4/+8");
            t.EqInt(0, entryBad, "Sprite：返回条目号 == 表B[表A[cls].首片段].首条目（旧 C 取帧语义）");
            t.Check(pixels > 0, "Sprite：站立帧像素总量 > 0");

            TestRunner.Info("MAN：站立帧 " + ok + "/" + m.Na + " 全部解码，像素合计 " + pixels);
        }

        /// <summary>
        /// 构造一个 1000 B 的合法小 LIB（count=2 / 表A=1 / 表B=1），验证 Open 的偏移推导、
        /// 表 A→表 B→条目 的取帧链和 19 B 条目解码；另造一份「表A 偏移字段不自洽」的坏文件验 -1。
        /// </summary>
        private static void RunManCrafted(TestRunner t, string workDir)
        {
            t.Section("man-crafted");
            string miniPath = Path.Combine(workDir, "mini.lib");
            File.WriteAllBytes(miniPath, BuildMiniLib());

            int rc = ShMan.Open(miniPath, out ShMan m);
            t.EqInt(0, rc, "构造 LIB：Open 返回 0");
            if (rc == 0 && m != null)
            {
                try
                {
                    t.EqInt(2, m.Count, "构造 LIB：条目数 2");
                    t.EqInt(1, m.Na, "构造 LIB：表A 条数 1");
                    t.EqInt(1, m.Nb, "构造 LIB：表B 条数 1");

                    int spr = m.Sprite(0, out byte[] px, out int w, out int h, out int entry);
                    if (t.EqInt(0, spr, "构造 LIB：Sprite(0) 返回 0"))
                    {
                        t.EqInt(0, entry, "构造 LIB：站立帧条目号 = 0");
                        t.EqInt(2, w, "构造 LIB：宽 2");
                        t.EqInt(2, h, "构造 LIB：高 2");
                        if (px == null) t.Fail("构造 LIB：px 为 null");
                        else t.EqBytes(new byte[] { 1, 5, 1, 5 }, px, "构造 LIB：flag=1 像素");
                    }
                    t.EqInt(-1, m.Sprite(1, out _, out _, out _, out _), "构造 LIB：cls == Na 返回 -1");
                    t.EqInt(-1, m.Sprite(-1, out _, out _, out _, out _), "构造 LIB：cls < 0 返回 -1");
                }
                finally
                {
                    m.Close();
                }
                t.EqInt(-1, m.Sprite(0, out _, out _, out _, out _), "构造 LIB：Close 后 Sprite 返回 -1");
            }

            byte[] bad = (byte[])BuildMiniLib().Clone();
            PutU32(bad, 0x0B, 945); // 正确值 946，故意差 1
            string badPath = Path.Combine(workDir, "bad-man.lib");
            File.WriteAllBytes(badPath, bad);
            int badRc = ShMan.Open(badPath, out ShMan badM);
            t.EqInt(-1, badRc, "构造 LIB：表A 偏移字段与结构推导不符 → Open 返回 -1");
            t.Check(badM == null, "构造 LIB：Open 失败时 out 参数为 null");
        }

        /// <summary>
        /// 构造合法小 LIB：15 B 头 + 载荷 + 表A(1×8) + 表B(1×8) + 2×19 B 索引，总长 1000 B
        /// （旧 C 有「文件 &lt; 1000 B 视为坏」的检查，所以构造文件必须 ≥ 1000）。
        /// 表A[0]=[0,0,1,0]、表B[0]=[0,1,2,1]；条目 0 = RLE-A 2×2 → [1,5,1,5]。
        /// </summary>
        private static byte[] BuildMiniLib()
        {
            const int size = 1000;
            const int na = 1, nb = 1, count = 2;
            long table = size - (long)count * 19;                // 962
            long baseOff = table - (long)(na + nb) * 8;          // 946
            byte[] b = new byte[size];

            b[0] = (byte)'L'; b[1] = (byte)'I'; b[2] = (byte)'B';
            b[3] = 0; b[4] = 1;
            PutU16(b, 5, count);
            PutU16(b, 7, nb);
            PutU16(b, 9, na);
            PutU32(b, 0x0B, (uint)baseOff);

            byte[] p0 = { 0x01, 0xC1, 0x05, 0x01, 0xC1, 0x05 }; // RLE-A 2×2 → 每行 [1,5]
            Buffer.BlockCopy(p0, 0, b, 15, p0.Length);
            byte[] p1 = { 0x01, 0x07, 0x08 };                    // RLE-B 2×1 → [7,8]
            Buffer.BlockCopy(p1, 0, b, 21, p1.Length);

            PutU16(b, (int)baseOff + 0, 0);
            PutU16(b, (int)baseOff + 2, 0);
            PutU16(b, (int)baseOff + 4, 1);
            PutU16(b, (int)baseOff + 6, 0);
            PutU16(b, (int)baseOff + 8 + 0, 0);
            PutU16(b, (int)baseOff + 8 + 2, 1);
            PutU16(b, (int)baseOff + 8 + 4, 2);
            PutU16(b, (int)baseOff + 8 + 6, 1);

            // 19 B 条目 0：off=15，w=2，h=2，flag=1，len=6
            PutU32(b, (int)table + 0, 15);
            PutU16(b, (int)table + 4, 2);
            PutU16(b, (int)table + 6, 2);
            PutU16(b, (int)table + 8, 2);
            b[(int)table + 14] = 1;
            PutU32(b, (int)table + 15, 6);
            // 19 B 条目 1：off=21，w=2，h=1，flag=2，len=3
            PutU32(b, (int)table + 19 + 0, 21);
            PutU16(b, (int)table + 19 + 4, 2);
            PutU16(b, (int)table + 19 + 6, 2);
            PutU16(b, (int)table + 19 + 8, 1);
            b[(int)table + 19 + 14] = 2;
            PutU32(b, (int)table + 19 + 15, 3);
            return b;
        }

        // ------------------------------------------------------------------
        // 错误码 / 边界（旧 C 的返回码语义是行为的一部分）
        // ------------------------------------------------------------------

        private static void RunErrorCodes(TestRunner t, string palPath, string grpPath, string workDir)
        {
            t.Section("err");

            // ---- 调色板 ----
            t.EqInt(-1, ShPal.Load(null, out _), "调色板：path 为 null 返回 -1");
            t.EqInt(-1, ShPal.Load(Path.Combine(workDir, "no-such.pal"), out _),
                    "调色板：文件不存在返回 -1");
            string shortPal = Path.Combine(workDir, "short.pal");
            File.WriteAllBytes(shortPal, new byte[767]);
            t.EqInt(-1, ShPal.Load(shortPal, out _), "调色板：767 B 返回 -1");

            string longPal = Path.Combine(workDir, "long.pal");
            byte[] lp = new byte[800];
            for (int i = 0; i < lp.Length; i++) lp[i] = (byte)(i * 7);
            File.WriteAllBytes(longPal, lp);
            int lprc = ShPal.Load(longPal, out ShPal lpp);
            t.EqInt(0, lprc, "调色板：800 B 返回 0（只取前 768 B，旧 C fread 语义）");
            if (lprc == 0 && lpp != null && lpp.Rgb != null && lpp.Rgb.Length == 768)
            {
                byte[] head = new byte[768];
                Buffer.BlockCopy(lp, 0, head, 0, 768);
                t.EqBytes(head, lpp.Rgb, "调色板：800 B 文件只取前 768 B");
            }

            // ---- GRP ----
            t.EqInt(-1, ShGrp.Load(null, out _), "GRP：path 为 null 返回 -1");
            t.EqInt(-1, ShGrp.Load(Path.Combine(workDir, "no-such.grp"), out _),
                    "GRP：文件不存在返回 -1");

            string shortGrp = Path.Combine(workDir, "short.grp");
            byte[] sg = new byte[19];
            sg[0] = (byte)'G'; sg[1] = (byte)'R'; sg[2] = (byte)'P';
            File.WriteAllBytes(shortGrp, sg);
            t.EqInt(-1, ShGrp.Load(shortGrp, out _), "GRP：19 B 文件返回 -1（旧 C 最小 20 B）");

            string notGrp = Path.Combine(workDir, "not.grp");
            File.WriteAllBytes(notGrp, new byte[40]);
            t.EqInt(-3, ShGrp.Load(notGrp, out _), "GRP：魔数不对返回 -3");

            string zeroCount = Path.Combine(workDir, "zero.grp");
            byte[] zg = new byte[40];
            zg[0] = (byte)'G'; zg[1] = (byte)'R'; zg[2] = (byte)'P'; zg[4] = 1;
            File.WriteAllBytes(zeroCount, zg);
            t.EqInt(-4, ShGrp.Load(zeroCount, out _), "GRP：条目数 0 返回 -4");

            string badTable = Path.Combine(workDir, "badtable.grp");
            byte[] bt = new byte[40];
            bt[0] = (byte)'G'; bt[1] = (byte)'R'; bt[2] = (byte)'P'; bt[4] = 1;
            PutU16(bt, 5, 1);
            PutU32(bt, 7, 40); // 40 + 1×20 > 40
            File.WriteAllBytes(badTable, bt);
            t.EqInt(-4, ShGrp.Load(badTable, out _), "GRP：条目表越界返回 -4");

            t.EqInt(-3, ShGrp.Load(palPath, out _), "GRP：把 DEFAULT.PAL 当 GRP 打开返回 -3");

            string badGrp = Path.Combine(workDir, "badentries.grp");
            File.WriteAllBytes(badGrp, BuildBadEntriesGrp());
            int brc = ShGrp.Load(badGrp, out ShGrp bg);
            t.EqInt(0, brc, "构造 GRP（坏条目）：Load 返回 0");
            if (brc == 0 && bg != null)
            {
                t.EqInt(4, bg.Count, "构造 GRP（坏条目）：条目数 4");
                t.EqInt(-1, bg.Decode(-1, out _, out _, out _), "GRP：Decode(-1) 返回 -1");
                t.EqInt(-1, bg.Decode(bg.Count, out _, out _, out _), "GRP：Decode(Count) 返回 -1");
                t.EqInt(-1, bg.EntryWh(-1, out _, out _), "GRP：EntryWh(-1) 返回 -1");
                t.EqInt(-1, bg.EntryWh(bg.Count, out _, out _), "GRP：EntryWh(Count) 返回 -1");
                t.EqInt(-1, bg.Decode(0, out _, out _, out _), "GRP：编码 flag=3 → -1");
                t.EqInt(-1, bg.Decode(1, out _, out _, out _), "GRP：RLE 截断（行未满就到载荷尾）→ -1");
                t.EqInt(-1, bg.Decode(2, out _, out _, out _), "GRP：宽 0 → -1");
                t.EqInt(-1, bg.Decode(3, out _, out _, out _), "GRP：flag=0 但 len != W×H → -1");
            }

            // ---- MAN ----
            t.EqInt(-1, ShMan.Open(null, out _), "MAN：path 为 null 返回 -1");
            t.EqInt(-1, ShMan.Open(Path.Combine(workDir, "no-such.lib"), out _),
                    "MAN：文件不存在返回 -1");

            string notLib = Path.Combine(workDir, "not.lib");
            File.WriteAllBytes(notLib, new byte[1000]);
            int nrc = ShMan.Open(notLib, out ShMan nm);
            t.EqInt(-1, nrc, "MAN：非 LIB（魔数不对）返回 -1");
            t.Check(nm == null, "MAN：Open 失败时 out 参数为 null");

            string tinyLib = Path.Combine(workDir, "tiny.lib");
            byte[] tl = new byte[10];
            tl[0] = (byte)'L'; tl[1] = (byte)'I'; tl[2] = (byte)'B';
            File.WriteAllBytes(tinyLib, tl);
            t.EqInt(-1, ShMan.Open(tinyLib, out _), "MAN：小于 15 B 返回 -1（头读不满）");

            t.EqInt(-1, ShMan.Open(grpPath, out _), "MAN：把 GROUND.GRP 当 LIB 打开返回 -1（魔数不对）");
        }

        /// <summary>
        /// 构造一个可被 Load 接受、但 4 个条目各带一种损坏的 GRP（条目表 @20，载荷 @100）。
        /// </summary>
        private static byte[] BuildBadEntriesGrp()
        {
            byte[] b = new byte[120];
            b[0] = (byte)'G'; b[1] = (byte)'R'; b[2] = (byte)'P';
            b[3] = 0; b[4] = 1;
            PutU16(b, 5, 4);
            PutU32(b, 7, 20);

            // e0：flag=3（未知编码），2×2，off=100，len=4
            PutU32(b, 20 + 0, 100); PutU16(b, 20 + 4, 2); PutU16(b, 20 + 6, 2);
            PutU16(b, 20 + 8, 2); b[20 + 14] = 3; PutU32(b, 20 + 16, 4);
            // e1：flag=1（RLE-A），4×2，off=104，len=3（不够一行，应判损坏）
            PutU32(b, 40 + 0, 104); PutU16(b, 40 + 4, 4); PutU16(b, 40 + 6, 4);
            PutU16(b, 40 + 8, 2); b[40 + 14] = 1; PutU32(b, 40 + 16, 3);
            // e2：宽 0
            PutU32(b, 60 + 0, 108); PutU16(b, 60 + 4, 0); PutU16(b, 60 + 6, 0);
            PutU16(b, 60 + 8, 2); b[60 + 14] = 1; PutU32(b, 60 + 16, 4);
            // e3：flag=0，2×2，但 len=3 != 4
            PutU32(b, 80 + 0, 112); PutU16(b, 80 + 4, 2); PutU16(b, 80 + 6, 2);
            PutU16(b, 80 + 8, 2); b[80 + 14] = 0; PutU32(b, 80 + 16, 3);

            // 载荷区：e1 用 3 个 0 字节，保证「行未解满就撞到载荷尾」
            byte[] pay = { 0x01, 0xC3, 0x09 };
            Buffer.BlockCopy(pay, 0, b, 104, pay.Length);
            return b;
        }

        // ------------------------------------------------------------------
        // 小工具：与模块无关的原始字节读写（闭区间表等校验不依赖被测实现）
        // ------------------------------------------------------------------

        private static int Rd16(byte[] b, int off)
        {
            return b[off] | (b[off + 1] << 8);
        }

        private static long Rd32(byte[] b, int off)
        {
            return (long)((uint)b[off] | ((uint)b[off + 1] << 8) |
                          ((uint)b[off + 2] << 16) | ((uint)b[off + 3] << 24));
        }

        private static void PutU16(byte[] b, int off, int v)
        {
            b[off] = (byte)(v & 0xFF);
            b[off + 1] = (byte)((v >> 8) & 0xFF);
        }

        private static void PutU32(byte[] b, int off, long v)
        {
            b[off] = (byte)(v & 0xFF);
            b[off + 1] = (byte)((v >> 8) & 0xFF);
            b[off + 2] = (byte)((v >> 16) & 0xFF);
            b[off + 3] = (byte)((v >> 24) & 0xFF);
        }
    }
}