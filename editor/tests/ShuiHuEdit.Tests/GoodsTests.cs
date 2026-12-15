using System;
using System.Collections.Generic;
using System.IO;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.Tests
{
    /// <summary>
    /// GOODS.DAB（道具表）数据层测试套件（<see cref="Name"/> = "goods"）。
    ///
    /// <para>覆盖：加载与全部错误码（−1/−2/−4；−3 是内存不足，无法构造）、结构闭合（<c>size == 11 + 198×n</c>、
    /// 头字段、<c>+2</c> 的 0 基下标、<c>+4</c> 的副本与 8 条全零空槽）、7 个字段的元数据与
    /// 「Get 与源字节独立复算一致」（含 <c>Move</c> 的 s16 符号扩展）、越界哨兵、
    /// 名称 / 说明的运行时 Big5 解码（含 6 条 &gt;34 B 长说明不被截断）、类别判据与静态缓存刷新、
    /// Set 的边界 / 越界拒改 / 只改内存、备份副作用（同目录、长度与字节等于源、显式备份被 Write 复用）、
    /// Write 往返（无改动时逐字节不变）、改动落盘后重读、记录数夹取时按原长度写回、
    /// 写盘失败（文件被独占）返回 −1 且不破坏数据、历史基线 SHA-256、
    /// GameLocator 定位的三条候选路径，以及「全程不碰游戏本体」的安全性断言。</para>
    ///
    /// <para>本套件自带一份与 Core 私有常量独立的偏移表，用来交叉校验（不用生产的常量自证）。</para>
    ///
    /// <para><b>未覆盖（已知）</b>：<see cref="ShGoods.Write"/> 的 <c>−2</c> 分支（写后重读校验不一致）
    /// 无法从公开 API 构造失败（没有注入点），变异测试确认把它整段删掉本套件抓不到；
    /// 写入失败走的是 <c>−1</c>（已覆盖）。如需覆盖 <c>−2</c>，得加 internal 测试钩子或可注入的写入器。</para>
    ///
    /// <para>游戏数据缺失（<c>out\game\Data\GOODS.DAB</c> 被 gitignore）时打印 SKIP 并 return，不判失败。</para>
    /// </summary>
    public sealed class GoodsTests : ITestSuite
    {
        // ---- 与 Core 内私有常量各写一份，做交叉校验 ----
        private const int HdrLen = 11;
        private const int RecLen = 198;
        private const int NameOff = 6;
        private const int NameLen = 20;
        private const int DescOff = 26;
        private const int DescLen = 40;

        // ---- 本机原版 GOODS.DAB 的数据事实（报告 §4.9.3 / §4.18 / §4.18.3 / §4.34.5）----
        /// <summary>8 条「全零空槽」记录（整条记录除 +2/+3 的记录下标外全 0 → 名字与说明皆为空串）。</summary>
        private static readonly int[] BlankIds = { 72, 81, 82, 83, 161, 171, 187, 194 };

        /// <summary>移动加成为负的 11 条记录（重甲/盔类；s16 符号扩展的正确性判据）。</summary>
        private static readonly int[] NegativeMoveIds = { 106, 107, 108, 109, 130, 131, 132, 133, 134, 110, 129 };

        /// <summary>原版 200 条 GOODS.DAB 的 SHA-256（后续基线以此字节流为准）。</summary>
        private const string CanonicalSha =
            "7E8CC85B6FA9E870DC2A46D404B685278AA3BC6F30F17635A0840002F5D24440";

        /// <summary>固定基线：<c>-goods-set 5 atk 99 -y</c> 的目标文件 SHA-256 前 16 位。</summary>
        private const string BaselineAtkSha16 = "187ECA7A830CB6A5";

        /// <summary>固定基线：<c>-goods-set 7 move -1 -y</c> 的目标文件 SHA-256 前 16 位。</summary>
        private const string BaselineMoveSha16 = "052F0A2FA252CDB6";

        public string Name
        {
            get { return "goods"; }
        }

        public void Run(TestRunner t)
        {
            string gameGoods = Path.Combine(TestPaths.GameDataDir, "GOODS.DAB");
            if (!File.Exists(gameGoods))
            {
                Console.WriteLine("  SKIP  GOODS.DAB 缺失（gitignore 数据）：" + gameGoods);
                return;
            }

            byte[] orig = File.ReadAllBytes(gameGoods);
            string work = TestPaths.FreshWorkDir("goods");
            string sourceSha = TestPaths.Sha256(gameGoods);
            string gameDataDir = Path.GetDirectoryName(Path.GetFullPath(gameGoods));
            int gameBaksBefore = Directory.GetFiles(gameDataDir, "*GOODS*.bak").Length;

            // =============================================================== 1. 载入 / 错误码
            t.Section("load");
            ShGoods g;
            int rc = ShGoods.Load(gameGoods, out g);
            t.EqInt(0, rc, "Load(GOODS.DAB) 返回 0");
            if (!t.Check(g != null, "Load 成功时实例非 null"))
            {
                return;
            }

            t.EqStr(gameGoods, g.Path, "Path == 传入路径");
            t.EqInt(orig.Length, g.Size, "Size == 源文件长度");
            t.EqInt(200, g.Count, "Count == 200（本机数据实测）");
            t.EqInt(11, ShGoods.Head, "常量 Head == 11");
            t.EqInt(198, ShGoods.Rec, "常量 Rec == 198");
            t.EqInt(200, ShGoods.Max, "常量 Max == 200");
            t.EqBytes(orig, g.ToArray(), "Load 后内部字节与源文件逐字节相同");

            // ---- 错误码：-1 打不开 / -2 太小 / -4 长度不自洽 ----
            ShGoods bad;
            t.EqInt(-1, ShGoods.Load(null, out bad), "Load(null) == -1");
            t.Check(bad == null, "Load 失败时 out 实例为 null");
            t.EqInt(-1, ShGoods.Load(string.Empty, out bad), "Load(\"\") == -1");
            t.EqInt(-1, ShGoods.Load(Path.Combine(work, "根本不存在.DAB"), out bad), "Load(不存在) == -1");

            string zeroLen = Path.Combine(work, "zero.dab");
            File.WriteAllBytes(zeroLen, new byte[0]);
            t.EqInt(-2, ShGoods.Load(zeroLen, out bad), "Load(0 B，能打开但太小) == -2");

            string tooSmall = Path.Combine(work, "too-small.dab");
            File.WriteAllBytes(tooSmall, new byte[HdrLen + RecLen - 1]);
            t.EqInt(-2, ShGoods.Load(tooSmall, out bad), "Load(208 B) == -2（比一条记录少 1 B）");

            string ragged = Path.Combine(work, "ragged.dab");
            File.WriteAllBytes(ragged, new byte[HdrLen + RecLen + 1]);
            t.EqInt(-4, ShGoods.Load(ragged, out bad), "Load(11+198+1 B) == -4（长度不是 11+n×198）");

            // ---- 旧 C 不校验头（'GOO\0' / ver / count 都不看，只按长度算 count）----
            string minimal = Path.Combine(work, "minimal.dab");
            byte[] oneRec = new byte[HdrLen + RecLen];
            for (int i = 0; i < HdrLen; i++) oneRec[i] = 0x5A;      // 故意写坏的「头」
            File.WriteAllBytes(minimal, oneRec);
            ShGoods m;
            t.EqInt(0, ShGoods.Load(minimal, out m), "Load(11+198，头是垃圾) == 0（旧 C 同样不校验头）");
            t.EqInt(1, m.Count, "单条文件 Count == 1");
            t.EqInt(HdrLen + RecLen, m.Size, "单条文件 Size == 209");
            t.EqStr(string.Empty, m.ItemName(1), "全零记录 ItemName == 空串");
            t.EqStr(string.Empty, m.ItemDesc(1), "全零记录 ItemDesc == 空串");
            t.EqInt(0, m.Get(1, GoodsField.Atk), "全零记录 Get(Atk) == 0");

            // ---- 旧 C 的防御性夹取：> 200 条时 Count 夹到 200，但文件字节不截断 ----
            string over = Path.Combine(work, "over.dab");
            File.WriteAllBytes(over, new byte[HdrLen + RecLen * 201]);
            ShGoods o;
            t.EqInt(0, ShGoods.Load(over, out o), "Load(201 条) == 0");
            t.EqInt(200, o.Count, "201 条时 Count 夹到 Max(200)（旧 SH_GOODS_MAX）");
            t.EqInt(HdrLen + RecLen * 201, o.Size, "201 条时 Size 仍为完整文件长度（不截断字节）");

            // ---- Kind 的静态缓存随「最近一次成功 Load」刷新（旧实现是编译期表）----
            string armorOnly = Path.Combine(work, "armor-only.dab");
            byte[] armorRec = new byte[HdrLen + RecLen];
            armorRec[HdrLen] = 13;                                  // +0 == 13 → 衣服
            File.WriteAllBytes(armorOnly, armorRec);
            ShGoods a2;
            t.EqInt(0, ShGoods.Load(armorOnly, out a2), "Load(合成：1 条 +0==13) == 0");
            t.EqInt(GoodsKinds.Armor, ShGoods.Kind(1), "合成文件加载后 Kind(1) == Armor（静态缓存已刷新）");

            t.EqInt(0, ShGoods.Load(gameGoods, out g), "重新 Load 原文件（恢复静态类别缓存）");
            t.EqInt(GoodsKinds.Weapon, ShGoods.Kind(1), "重载原文件后 Kind(1) == Weapon（缓存只跟最近一次 Load）");
            t.EqBytes(orig, g.ToArray(), "重载后内部字节仍与源文件相同");

            // =============================================================== 2. 结构闭合
            t.Section("structure");
            t.EqInt(HdrLen + RecLen * g.Count, orig.Length, "结构闭合：源文件长度 == 11 + 198 × Count");
            t.EqInt(39611, orig.Length, "源文件长度 == 39,611 B（11 + 200×198，数据事实）");

            // 头字段（独立按字节读，不使用 Core 的常量）
            t.EqInt('G', orig[0], "头 +0 == 'G'");
            t.EqInt('O', orig[1], "头 +1 == 'O'");
            t.EqInt('O', orig[2], "头 +2 == 'O'");
            t.EqInt(0, orig[3], "头 +3 == 0 → 魔数 'GOO\\0'");
            t.EqInt(1, orig[4], "头 +4 ver == 1");
            t.EqInt(200, Rd16(orig, 5), "头 +5 u16 count == 200 == Count（本机数据）");
            t.EqInt(11, (int)Rd32(orig, 7), "头 +7 u32 数据偏移 == 11（等于头长度）");

            // +2 是**0 基**记录下标（报告 §4.9.3 写作「记录 id，与序号一致」，实测是 id−1）；
            // +4 是它的副本，但 8 条全零空槽记录处为 0（不是 id−1）。
            bool idxOk = true;
            bool dupOk = true;
            for (int i = 0; i < g.Count; i++)
            {
                int rec = HdrLen + i * RecLen;
                if (Rd16(orig, rec + 2) != i) idxOk = false;
                bool isBlank = false;
                for (int k = 0; k < BlankIds.Length; k++)
                {
                    if (BlankIds[k] == i + 1) { isBlank = true; break; }
                }
                int v4 = Rd16(orig, rec + 4);
                if (isBlank)
                {
                    if (v4 != 0) dupOk = false;
                }
                else if (v4 != i) dupOk = false;
            }
            t.Check(idxOk, "全 200 条 +2 == id−1（0 基记录下标）");
            t.Check(dupOk, "非空槽 +4 == id−1（重复存两份）；8 条空槽的 +4 == 0");

            // 8 条空槽：整条记录除 +2/+3 外全 0
            bool blankOk = true;
            for (int k = 0; k < BlankIds.Length; k++)
            {
                int id = BlankIds[k];
                int rec = HdrLen + (id - 1) * RecLen;
                for (int b = 0; b < RecLen; b++)
                {
                    if (b == 2 || b == 3) continue;
                    if (orig[rec + b] != 0) { blankOk = false; break; }
                }
                if (Rd16(orig, rec + 2) != id - 1) blankOk = false;
            }
            t.Check(blankOk, "8 条空槽记录除 +2/+3 外全 0（独立逐字节扫描）");

            // =============================================================== 3. 字段元数据
            t.Section("fields");
            t.EqInt(76, ShGoods.FieldOff(GoodsField.Atk), "FieldOff(Atk) == 76（+0x4C）");
            t.EqInt(84, ShGoods.FieldOff(GoodsField.Def), "FieldOff(Def) == 84（+0x54）");
            t.EqInt(96, ShGoods.FieldOff(GoodsField.Agi), "FieldOff(Agi) == 96（+0x60）");
            t.EqInt(100, ShGoods.FieldOff(GoodsField.Crit), "FieldOff(Crit) == 100（+0x64）");
            t.EqInt(104, ShGoods.FieldOff(GoodsField.Move), "FieldOff(Move) == 104（+0x68）");
            t.EqInt(110, ShGoods.FieldOff(GoodsField.HpMax), "FieldOff(HpMax) == 110（+0x6E）");
            t.EqInt(112, ShGoods.FieldOff(GoodsField.MpMax), "FieldOff(MpMax) == 112（+0x70）");
            t.EqInt(0, ShGoods.FieldOff((GoodsField)99), "FieldOff(非法字段) == 0（旧 C default）");

            t.EqInt(0, ShGoods.FieldMin(GoodsField.Atk), "FieldMin(Atk) == 0");
            t.EqInt(-30, ShGoods.FieldMin(GoodsField.Move), "FieldMin(Move) == −30（唯一可为负的字段）");
            t.EqInt(0, ShGoods.FieldMin(GoodsField.MpMax), "FieldMin(MpMax) == 0");
            t.EqInt(0, ShGoods.FieldMin((GoodsField)99), "FieldMin(非法字段) == 0");

            t.EqInt(255, ShGoods.FieldMax(GoodsField.Atk), "FieldMax(Atk) == 255");
            t.EqInt(255, ShGoods.FieldMax(GoodsField.Def), "FieldMax(Def) == 255");
            t.EqInt(255, ShGoods.FieldMax(GoodsField.Agi), "FieldMax(Agi) == 255");
            t.EqInt(255, ShGoods.FieldMax(GoodsField.Crit), "FieldMax(Crit) == 255");
            t.EqInt(30, ShGoods.FieldMax(GoodsField.Move), "FieldMax(Move) == 30");
            t.EqInt(510, ShGoods.FieldMax(GoodsField.HpMax), "FieldMax(HpMax) == 510");
            t.EqInt(510, ShGoods.FieldMax(GoodsField.MpMax), "FieldMax(MpMax) == 510");
            t.EqInt(0, ShGoods.FieldMax((GoodsField)99), "FieldMax(非法字段) == 0");

            t.EqStr("攻击力", ShGoods.FieldLabel(GoodsField.Atk), "FieldLabel(Atk)");
            t.EqStr("防御力", ShGoods.FieldLabel(GoodsField.Def), "FieldLabel(Def)");
            t.EqStr("敏捷", ShGoods.FieldLabel(GoodsField.Agi), "FieldLabel(Agi)");
            t.EqStr("必殺", ShGoods.FieldLabel(GoodsField.Crit), "FieldLabel(Crit)");
            t.EqStr("移动加成", ShGoods.FieldLabel(GoodsField.Move), "FieldLabel(Move)");
            t.EqStr("最大体力", ShGoods.FieldLabel(GoodsField.HpMax), "FieldLabel(HpMax)");
            t.EqStr("最大气力", ShGoods.FieldLabel(GoodsField.MpMax), "FieldLabel(MpMax)");
            t.EqStr("?", ShGoods.FieldLabel((GoodsField)99), "FieldLabel(非法字段) == \"?\"");

            t.EqStr("atk", ShGoods.FieldKey(GoodsField.Atk), "FieldKey(Atk)");
            t.EqStr("def", ShGoods.FieldKey(GoodsField.Def), "FieldKey(Def)");
            t.EqStr("agi", ShGoods.FieldKey(GoodsField.Agi), "FieldKey(Agi)");
            t.EqStr("crit", ShGoods.FieldKey(GoodsField.Crit), "FieldKey(Crit)");
            t.EqStr("move", ShGoods.FieldKey(GoodsField.Move), "FieldKey(Move)");
            t.EqStr("hpmax", ShGoods.FieldKey(GoodsField.HpMax), "FieldKey(HpMax)");
            t.EqStr("mpmax", ShGoods.FieldKey(GoodsField.MpMax), "FieldKey(MpMax)");
            t.EqStr(string.Empty, ShGoods.FieldKey((GoodsField)99), "FieldKey(非法字段) == 空串");
            var keys = new List<string>();
            for (GoodsField f = GoodsField.Atk; f < GoodsField.Count; f++)
            {
                string key = ShGoods.FieldKey(f);
                if (key.Length == 0 || keys.Contains(key)) t.Fail("FieldKey 为空或重复：" + f);
                keys.Add(key);
            }
            t.EqInt(7, keys.Count, "7 个字段都有唯一、非空的命令行 key");

            // ---- 全表 × 7 字段：Get 与源字节独立复算一致 ----
            int[] offs = { 76, 84, 96, 100, 104, 110, 112 };
            bool getOk = true;
            long sum = 0;
            for (int id = 1; id <= g.Count; id++)
            {
                int rec = HdrLen + (id - 1) * RecLen;
                for (int k = 0; k < offs.Length; k++)
                {
                    int expect = (k == (int)GoodsField.Move) ? RdS16(orig, rec + offs[k]) : Rd16(orig, rec + offs[k]);
                    if (g.Get(id, (GoodsField)k) != expect) getOk = false;
                    sum += expect;
                }
            }
            t.Check(getOk, "全 200 条 × 7 字段 Get 与源字节独立复算一致");
            t.Check(sum > 0, "字段总和非零（防止「全 0 也算一致」的假通过）");
            TestRunner.Info("7 字段全表总和 = " + sum);

            // ---- 具体数值（数据事实，兼防偏移整体错位）----
            t.EqInt(7, g.Get(1, GoodsField.Atk), "Get(1,Atk) == 7（皮手套「攻擊力加7」）");
            t.EqInt(16, g.Get(5, GoodsField.Atk), "Get(5,Atk) == 16（鐵拳）");
            t.EqInt(30, g.Get(22, GoodsField.Atk), "Get(22,Atk) == 30（打狗棒）");
            t.EqInt(6, g.Get(84, GoodsField.Def), "Get(84,Def) == 6（布衣）");
            t.EqInt(40, g.Get(110, GoodsField.Def), "Get(110,Def) == 40（鐵葉攢鎧）");
            t.EqInt(10, g.Get(22, GoodsField.Agi), "Get(22,Agi) == 10（打狗棒）");
            t.EqInt(20, g.Get(22, GoodsField.Crit), "Get(22,Crit) == 20（打狗棒）");
            t.EqInt(1, g.Get(22, GoodsField.Move), "Get(22,Move) == +1");
            t.EqInt(-1, g.Get(106, GoodsField.Move), "Get(106,Move) == −1（裹金生鐵甲，s16）");
            t.EqInt(-1, g.Get(107, GoodsField.Move), "Get(107,Move) == −1（鑲銀生鐵甲）");
            t.EqInt(-2, g.Get(110, GoodsField.Move), "Get(110,Move) == −2（鐵葉攢鎧）");
            t.EqInt(20, g.Get(22, GoodsField.HpMax), "Get(22,HpMax) == 20");
            t.EqInt(50, g.Get(22, GoodsField.MpMax), "Get(22,MpMax) == 50");

            // +96/+100 的旧 API 读法是 u16：重甲/重兵器存的是 s16 负修正，Get 会读到 6 万余
            t.EqInt(65526, g.Get(107, GoodsField.Agi), "Get(107,Agi) == 65,526（0xFFF6；旧 API 按 u16 读，语义上是 −10）");
            t.EqInt(65516, g.Get(110, GoodsField.Agi), "Get(110,Agi) == 65,516（0xFFEC → −20）");
            t.EqInt(65531, g.Get(51, GoodsField.Crit), "Get(51,Crit) == 65,531（0xFFFB → −5）");

            // ---- 负移动的 11 条（s16 符号扩展正确性）----
            int negCount = 0;
            bool negOk = true;
            var negIds = new List<int>();
            for (int id = 1; id <= g.Count; id++)
            {
                int mv = RdS16(orig, HdrLen + (id - 1) * RecLen + 104);
                if (mv >= 0) continue;
                negCount++;
                negIds.Add(id);
                if (g.Get(id, GoodsField.Move) != mv || g.ItemMove(id) != mv) negOk = false;
            }
            t.EqInt(NegativeMoveIds.Length, negCount, "源数据里移动加成为负的共 11 条");
            t.Check(SameIdSet(negIds, NegativeMoveIds),
                    "负移动的 id 恰为 106/107/108/109/110/129/130/131/132/133/134（重甲与盔类）");
            t.Check(negOk, "11 条负移动：Get(Move) 与 ItemMove 都等于源字节 s16");

            // ---- 越界哨兵（旧 C 返回 0，不是错误码）----
            t.EqInt(0, g.Get(0, GoodsField.Atk), "Get(0,Atk) == 0（旧 C 越界哨兵）");
            t.EqInt(0, g.Get(g.Count + 1, GoodsField.Atk), "Get(count+1,Atk) == 0");
            t.EqInt(0, g.Get(-1, GoodsField.Atk), "Get(-1,Atk) == 0");
            t.EqInt(0, g.Get(1, (GoodsField)99), "Get(id,非法字段) == 0");
            t.EqInt(0, g.Get(1, GoodsField.Count), "Get(id,GoodsField.Count) == 0");

            // ---- GetU16：未枚举字段直读 ----
            t.EqInt(g.Get(1, GoodsField.Atk), g.GetU16(1, 76), "GetU16(1,76) == Get(Atk)");
            t.EqInt(0xFFFF, g.GetU16(106, 104), "GetU16(106,104) == 0xFFFF（Move 的低 16 位补码）");
            t.EqInt(g.Get(106, GoodsField.Move) & 0xFFFF, g.GetU16(106, 104), "GetU16 == Get(Move) & 0xFFFF（全 id 抽样）");
            t.Check(g.GetU16(1, 196) >= 0, "GetU16 偏移 196（最后一对字节）可用");
            t.EqInt(0, g.GetU16(1, 197), "GetU16 偏移 197 越界 → 0");
            t.EqInt(0, g.GetU16(1, -1), "GetU16 偏移 −1 越界 → 0");
            t.EqInt(0, g.GetU16(0, 76), "GetU16 id 0 → 0");
            t.EqInt(0, g.GetU16(g.Count + 1, 76), "GetU16 id count+1 → 0");

            // =============================================================== 4. 名称解码
            // 注意：任务书要求「id 1..count 全非空」，但**真实数据**有 8 条全零空槽（名字与说明皆空，
            // 旧 items_data.c 对它们也是 ""），所以断言按「非空 192 + 空槽 8」的数据事实写，
            // 并额外要求「空名 ⟺ 整条空槽」，比单纯"非空"更强。
            t.Section("names");
            bool nameOk = true;
            bool nameClean = true;
            var emptyNameIds = new List<int>();
            for (int id = 1; id <= g.Count; id++)
            {
                string name = g.ItemName(id);
                string expect = TextCodec.DecodeBig5Z(orig, HdrLen + (id - 1) * RecLen + NameOff, NameLen);
                if (!string.Equals(name, expect, StringComparison.Ordinal)) nameOk = false;
                if (name.Length == 0) emptyNameIds.Add(id);
                for (int i = 0; i < name.Length; i++)
                {
                    if (name[i] == '\uFFFD' || name[i] == '?') nameClean = false;
                }
            }
            t.Check(nameOk, "全 200 条 ItemName == 源字节 Big5 独立解码（20 B 窗口）");
            t.Check(nameClean, "名字里既无 U+FFFD 也无 '?'（cp950 完整解码，无替换符）");
            t.EqInt(BlankIds.Length, emptyNameIds.Count, "空名字条数 == 8（全零空槽记录）");
            t.Check(SameIdSet(emptyNameIds, BlankIds), "空名字的 id 恰好是 8 条空槽记录（72/81/82/83/161/171/187/194）");
            t.EqInt(192, g.Count - emptyNameIds.Count, "非空名字 192 条");

            t.EqStr("皮手套", g.ItemName(1), "ItemName(1) == 皮手套");
            t.EqStr("青絲手套", g.ItemName(2), "ItemName(2) == 青絲手套");
            t.EqStr("鐵拳", g.ItemName(5), "ItemName(5) == 鐵拳");
            t.EqStr("打狗棒", g.ItemName(22), "ItemName(22) == 打狗棒");
            t.EqStr("108魔星草人", g.ItemName(62), "ItemName(62) == 108魔星草人（ASCII + Big5 混排、11 B）");
            t.EqStr("古武術祕笈", g.ItemName(150), "ItemName(150) == 古武術祕笈");
            t.EqStr("人肉包子", g.ItemName(177), "ItemName(177) == 人肉包子");
            t.EqStr("三碗不過崗", g.ItemName(200), "ItemName(200) == 三碗不過崗");
            t.EqStr(string.Empty, g.ItemName(0), "ItemName(0) == 空串");
            t.EqStr(string.Empty, g.ItemName(g.Count + 1), "ItemName(count+1) == 空串");
            t.EqStr(string.Empty, g.ItemName(-1), "ItemName(-1) == 空串");
            t.EqStr(string.Empty, g.ItemName(72), "ItemName(72) == 空串（空槽）");

            // =============================================================== 5. 说明解码
            t.Section("descs");
            bool descOk = true;
            bool descClean = true;
            int longDesc = 0;
            var emptyDescIds = new List<int>();
            for (int id = 1; id <= g.Count; id++)
            {
                string desc = g.ItemDesc(id);
                string expect = TextCodec.DecodeBig5Z(orig, HdrLen + (id - 1) * RecLen + DescOff, DescLen);
                if (!string.Equals(desc, expect, StringComparison.Ordinal)) descOk = false;
                if (desc.Length == 0) emptyDescIds.Add(id);
                if (desc.IndexOf('\uFFFD') >= 0) descClean = false;
                if (TextCodec.Big5.GetByteCount(desc) > 34) longDesc++;
            }
            t.Check(descOk, "全 200 条 ItemDesc == 源字节 Big5 独立解码（40 B 窗口）");
            t.Check(descClean, "说明里没有 U+FFFD（19 条越过 +46 的长说明都完整解码）");
            t.EqInt(BlankIds.Length, emptyDescIds.Count, "无说明条数 == 8（与空槽记录同一批）");
            t.Check(SameIdSet(emptyDescIds, BlankIds), "无说明的 id 与空名字的 id 完全一致");
            t.EqInt(6, longDesc,
                    "6 条说明长于旧生成器 34 B 窗口（按 NUL 读满 40 B 才不截断；旧实现有 2 条会出替换符）");

            t.EqStr("攻擊力加7，無法提升", g.ItemDesc(1), "ItemDesc(1)");
            t.EqStr("攻擊力加30，可提升", g.ItemDesc(22), "ItemDesc(22)");
            t.EqStr("???", g.ItemDesc(62), "ItemDesc(62) == \"???\"（原版数据如此，允许 '?' 但不是替换符）");
            t.EqStr("記載著失傳武術的武學寶典", g.ItemDesc(150), "ItemDesc(150)");
            t.EqStr("金銀財寶，可典當", g.ItemDesc(172), "ItemDesc(172)");
            t.EqStr("回復氣力全滿", g.ItemDesc(177), "ItemDesc(177)");
            t.EqStr("3回合內攻、防、命、敏、必五屬性提升30點", g.ItemDesc(200),
                    "ItemDesc(200) 完整解码（39 B，旧生成器 34 B 窗口会截成半个 Big5 字）");
            t.EqStr(string.Empty, g.ItemDesc(0), "ItemDesc(0) == 空串");
            t.EqStr(string.Empty, g.ItemDesc(g.Count + 1), "ItemDesc(count+1) == 空串");

            // =============================================================== 6. 类别
            t.Section("items");
            t.EqInt(0, g.EqType(1), "EqType(1) == 0（拳套类）");
            t.EqInt(1, g.EqType(22), "EqType(22) == 1（打狗棒）");
            t.EqInt(13, g.EqType(84), "EqType(84) == 13（布衣 → 衣服）");
            t.EqInt(14, g.EqType(127), "EqType(127) == 14（紅纓氈笠 → 帽子）");
            t.EqInt(23, g.EqType(172), "EqType(172) == 23（黃金綱 → 物品）");
            t.EqInt(2, g.Major(1), "Major(1) == 2");
            t.EqInt(0, g.Major(22), "Major(22) == 0");
            t.EqInt(1, g.Major(177), "Major(177) == 1");
            t.EqInt(0, g.ItemMove(1), "ItemMove(1) == 0");
            t.EqInt(-1, g.ItemMove(106), "ItemMove(106) == −1");
            t.EqInt(-2, g.ItemMove(110), "ItemMove(110) == −2");
            t.EqInt(0, g.EqType(0), "EqType(0) == 0（越界哨兵）");
            t.EqInt(0, g.Major(g.Count + 1), "Major(count+1) == 0");
            t.EqInt(0, g.ItemMove(-1), "ItemMove(-1) == 0");

            // 全表类别独立复算（goods.c 的 sh_item_kind 判据）
            int[] kindCount = new int[4];
            bool kindOk = true;
            for (int id = 1; id <= g.Count; id++)
            {
                int eqType = orig[HdrLen + (id - 1) * RecLen];
                int expect;
                if (eqType >= 15) expect = GoodsKinds.Item;
                else if (eqType == 13) expect = GoodsKinds.Armor;
                else if (eqType == 14) expect = GoodsKinds.Hat;
                else expect = GoodsKinds.Weapon;
                kindCount[expect]++;
                if (ShGoods.Kind(id) != expect) kindOk = false;
            }
            t.Check(kindOk, "全 200 条 Kind 与 goods.c 判据独立复算一致");
            t.EqInt(86, kindCount[GoodsKinds.Weapon], "武器类 86 条（+0 < 13）");
            t.EqInt(29, kindCount[GoodsKinds.Armor], "衣服 29 条（+0 == 13）");
            t.EqInt(43, kindCount[GoodsKinds.Hat], "帽子 43 条（+0 == 14）");
            t.EqInt(42, kindCount[GoodsKinds.Item], "物品 42 条（+0 >= 15）");
            t.EqInt(g.Count,
                    kindCount[0] + kindCount[1] + kindCount[2] + kindCount[3],
                    "四类之和 == Count（无漏算）");

            t.EqInt(GoodsKinds.Weapon, ShGoods.Kind(1), "Kind(1) == Weapon");
            t.EqInt(GoodsKinds.Armor, ShGoods.Kind(84), "Kind(84) == Armor（布衣）");
            t.EqInt(GoodsKinds.Hat, ShGoods.Kind(127), "Kind(127) == Hat（紅纓氈笠）");
            t.EqInt(GoodsKinds.Item, ShGoods.Kind(177), "Kind(177) == Item（人肉包子）");
            t.EqInt(GoodsKinds.Item, ShGoods.Kind(0), "Kind(0) == Item（越界兜底，旧 C 行为）");
            t.EqInt(GoodsKinds.Item, ShGoods.Kind(g.Count + 1), "Kind(count+1) == Item");

            t.EqStr("武器", ShGoods.KindLabel(GoodsKinds.Weapon), "KindLabel(Weapon)");
            t.EqStr("衣服", ShGoods.KindLabel(GoodsKinds.Armor), "KindLabel(Armor)");
            t.EqStr("帽子", ShGoods.KindLabel(GoodsKinds.Hat), "KindLabel(Hat)");
            t.EqStr("物品", ShGoods.KindLabel(GoodsKinds.Item), "KindLabel(Item)");
            t.EqStr("物品", ShGoods.KindLabel(99), "KindLabel(未知) == 物品（旧 C 的 default）");

            t.EqInt(GoodsKinds.Weapon, ShGoods.SlotKind(0), "SlotKind(0) == Weapon");
            t.EqInt(GoodsKinds.Armor, ShGoods.SlotKind(1), "SlotKind(1) == Armor");
            t.EqInt(GoodsKinds.Hat, ShGoods.SlotKind(2), "SlotKind(2) == Hat");
            for (int k = 3; k <= 6; k++)
            {
                t.EqInt(GoodsKinds.Item, ShGoods.SlotKind(k), "SlotKind(" + k + ") == Item");
            }
            t.EqInt(GoodsKinds.Item, ShGoods.SlotKind(-1), "SlotKind(-1) == Item（旧 C fallthrough）");
            t.EqInt(GoodsKinds.Item, ShGoods.SlotKind(7), "SlotKind(7) == Item");

            // =============================================================== 7. Set（只改内存）
            t.Section("set");
            string mutable = Path.Combine(work, "mutable.DAB");
            File.Copy(gameGoods, mutable, true);
            byte[] mutableOrig = File.ReadAllBytes(mutable);
            ShGoods w;
            t.EqInt(0, ShGoods.Load(mutable, out w), "Load(可变副本) == 0");

            t.EqInt(0, w.Set(1, GoodsField.Atk, 250), "Set(1,Atk,250) == 0");
            t.EqInt(250, w.Get(1, GoodsField.Atk), "Get(1,Atk) == 250（内存已改）");
            t.EqInt(-2, w.Set(1, GoodsField.Atk, 256), "Set(1,Atk,256) == −2（超 FieldMax）");
            t.EqInt(250, w.Get(1, GoodsField.Atk), "被拒后内存不变（仍 250）");
            t.EqInt(-2, w.Set(1, GoodsField.Atk, -1), "Set(1,Atk,−1) == −2（小于 FieldMin）");
            t.EqInt(-1, w.Set(0, GoodsField.Atk, 1), "Set(0,…) == −1（id 非法）");
            t.EqInt(-1, w.Set(w.Count + 1, GoodsField.Atk, 1), "Set(count+1,…) == −1");
            t.EqInt(-1, w.Set(1, (GoodsField)99, 1), "Set(id,非法字段) == −1");
            t.EqInt(-1, w.Set(1, GoodsField.Count, 1), "Set(id,GoodsField.Count) == −1");

            // ---- 移动有符号：Additive s16 上下界 ----
            t.EqInt(0, w.Set(2, GoodsField.Move, -1), "Set(2,Move,−1) == 0");
            t.EqInt(-1, w.Get(2, GoodsField.Move), "Get(2,Move) == −1（s16 符号扩展）");
            t.EqInt(0xFFFF, w.GetU16(2, 104), "GetU16(2,104) == 0xFFFF（负值写两字节补码）");
            t.EqInt(0, w.Set(2, GoodsField.Move, -30), "Set(2,Move,−30)（下限）== 0");
            t.EqInt(-30, w.Get(2, GoodsField.Move), "…Get == −30");
            t.EqInt(-2, w.Set(2, GoodsField.Move, -31), "Set(2,Move,−31) == −2（超下限）");
            t.EqInt(-30, w.Get(2, GoodsField.Move), "…被拒后内存仍 −30");
            t.EqInt(0, w.Set(2, GoodsField.Move, 30), "Set(2,Move,30)（上限）== 0");
            t.EqInt(-2, w.Set(2, GoodsField.Move, 31), "Set(2,Move,31) == −2（超上限）");
            t.EqInt(30, w.Get(2, GoodsField.Move), "…被拒后内存仍 30");

            // ---- 7 个字段各自的 min/max 边界 ----
            for (GoodsField f = GoodsField.Atk; f < GoodsField.Count; f++)
            {
                string key = ShGoods.FieldKey(f);
                int mn = ShGoods.FieldMin(f);
                int mx = ShGoods.FieldMax(f);
                t.EqInt(0, w.Set(3, f, mn), "Set(3," + key + ",FieldMin) == 0");
                t.EqInt(mn, w.Get(3, f), "…Get == FieldMin");
                t.EqInt(0, w.Set(3, f, mx), "Set(3," + key + ",FieldMax) == 0");
                t.EqInt(mx, w.Get(3, f), "…Get == FieldMax");
                t.EqInt(-2, w.Set(3, f, mn - 1), "Set(3," + key + ",FieldMin−1) == −2");
                t.EqInt(mx, w.Get(3, f), "…被拒后内存不变");
                t.EqInt(-2, w.Set(3, f, mx + 1), "Set(3," + key + ",FieldMax+1) == −2");
                t.EqInt(mx, w.Get(3, f), "…被拒后内存不变");
            }

            // ---- 原值写回：范围内的 0 且内存不变；源数据越界的 16 个值 → −2 且不变 ----
            int outOfRangeCurrent = 0;
            bool keepOk = true;
            for (int id = 1; id <= w.Count; id++)
            {
                for (GoodsField f = GoodsField.Atk; f < GoodsField.Count; f++)
                {
                    int cur = w.Get(id, f);
                    int back = w.Set(id, f, cur);
                    if (cur < ShGoods.FieldMin(f) || cur > ShGoods.FieldMax(f))
                    {
                        outOfRangeCurrent++;
                        if (back != -2) keepOk = false;
                    }
                    else
                    {
                        if (back != 0) keepOk = false;
                    }
                    if (w.Get(id, f) != cur) keepOk = false;
                }
            }
            t.Check(keepOk, "原值写回：范围内 → 0；范围外 → −2；两种情况内存都不变");
            t.EqInt(16, outOfRangeCurrent,
                    "源数据的当前值超出 FieldMax 的共 16 个（13 条 +96 / 3 条 +100 的负修正按 u16 读）");

            byte[] mutableNow = File.ReadAllBytes(mutable);
            t.EqBytes(mutableOrig, mutableNow, "Set 只改内存：磁盘文件逐字节未变");

            // =============================================================== 8. 备份
            t.Section("backup");
            string bakDir = Path.Combine(work, "backup");
            Directory.CreateDirectory(bakDir);
            string bakSrc = Path.Combine(bakDir, "GOODS.DAB");
            File.Copy(gameGoods, bakSrc, true);
            ShGoods bg;
            t.EqInt(0, ShGoods.Load(bakSrc, out bg), "Load(备份用例副本) == 0");

            string bakPath;
            t.EqInt(0, bg.Backup(out bakPath), "Backup == 0");
            bool bakOk = bakPath != null && File.Exists(bakPath);
            t.Check(bakOk, "备份文件已生成：" + bakPath);
            if (bakOk)
            {
                t.EqStr(".bak", Path.GetExtension(bakPath), "备份扩展名 == .bak（本体数据走 sibling 备份）");
                t.EqStr(Path.GetFullPath(bakDir),
                        Path.GetFullPath(Path.GetDirectoryName(bakPath)),
                        "备份与源文件同目录（不进 backup_save\\）");
                t.EqInt(new FileInfo(bakSrc).Length, new FileInfo(bakPath).Length, "备份长度 == 源文件长度");
                t.EqBytes(File.ReadAllBytes(bakSrc), File.ReadAllBytes(bakPath), "备份内容与源文件逐字节相同");
                t.Check(Path.GetFileName(bakPath).StartsWith("GOODS.DAB_", StringComparison.Ordinal),
                        "备份名 == <源文件名>_<时间戳>.bak（与旧 C goodsfile.c 一致）");
            }

            int baksAfterExplicit = Directory.GetFiles(bakDir, "*.bak").Length;
            t.EqInt(0, bg.Write(), "Write（内容未改动）== 0");
            t.EqBytes(orig, File.ReadAllBytes(bakSrc), "未改动时 Write 后文件与源文件逐字节相同（往返字节）");
            t.EqInt(baksAfterExplicit,
                    Directory.GetFiles(bakDir, "*.bak").Length,
                    "显式 Backup 后紧接 Write 会复用它，不重复生成备份");

            // =============================================================== 9. 写盘 / 基线
            t.Section("write");
            // ---- 9.1 全量往返：Load → Write 后与源逐字节相同 ----
            string rt = Path.Combine(work, "roundtrip.DAB");
            File.Copy(gameGoods, rt, true);
            ShGoods r;
            t.EqInt(0, ShGoods.Load(rt, out r), "Load(往返用例副本) == 0");
            t.EqInt(0, r.Write(), "Write（未显式 Backup，走兜底备份）== 0");
            t.EqBytes(orig, File.ReadAllBytes(rt), "往返：Load → Write 后与源文件逐字节相同");
            t.EqStr(sourceSha, TestPaths.Sha256(rt), "往返后副本 SHA-256 == 源文件 SHA-256");
            t.EqInt(1, Directory.GetFiles(work, "roundtrip.DAB_*.bak").Length,
                    "Write 在无显式 Backup 时兜底生成了 1 份备份");

            // ---- 9.2 改动落盘 + 重读校验 ----
            t.EqInt(0, r.Set(1, GoodsField.Atk, 99), "Set(1,Atk,99) == 0");
            t.EqInt(0, r.Write(), "Write（有改动）== 0");
            ShGoods rr;
            t.EqInt(0, ShGoods.Load(rt, out rr), "写后重新 Load == 0");
            t.EqInt(99, rr.Get(1, GoodsField.Atk), "写后重读 Get(1,Atk) == 99（确实落盘）");

            List<int> diffs = DiffPositions(orig, File.ReadAllBytes(rt));
            int atkOff = HdrLen + 0 * RecLen + 76;
            t.Check(diffs.Count > 0, "改动后的文件与源确实不同（差异字节数 " + diffs.Count + "）");
            bool onlyAtk = diffs.Count > 0;
            for (int i = 0; i < diffs.Count; i++)
            {
                if (diffs[i] != atkOff && diffs[i] != atkOff + 1) onlyAtk = false;
            }
            t.Check(onlyAtk, "所有差异字节都落在 id 1 的 +76/+77（攻击力）");

            // ---- 9.3 固定基线（-goods-set …）----
            bool canonical = string.Equals(sourceSha, CanonicalSha, StringComparison.Ordinal);
            if (!canonical)
            {
                TestRunner.Info("源 GOODS.DAB 非原版（SHA-256 不匹配），跳过固定基线前缀断言");
            }
            else
            {
                string gp = Path.Combine(work, "baseline-atk.DAB");
                File.Copy(gameGoods, gp, true);
                ShGoods gg;
                t.EqInt(0, ShGoods.Load(gp, out gg), "baseline(atk): Load 副本 == 0");
                t.EqInt(0, gg.Set(5, GoodsField.Atk, 99), "baseline(atk): Set(5,Atk,99) == 0");
                t.EqInt(0, gg.Write(), "baseline(atk): Write == 0");
                t.EqStr(BaselineAtkSha16, TestPaths.Sha256(gp).Substring(0, 16),
                        "baseline(atk): SHA-256 前 16 位 == 固定基线");

                string gm = Path.Combine(work, "baseline-move.DAB");
                File.Copy(gameGoods, gm, true);
                ShGoods gmObj;
                t.EqInt(0, ShGoods.Load(gm, out gmObj), "baseline(move): Load 副本 == 0");
                t.EqInt(0, gmObj.Set(7, GoodsField.Move, -1), "baseline(move): Set(7,Move,−1) == 0");
                t.EqInt(0, gmObj.Write(), "baseline(move): Write == 0");
                t.EqStr(BaselineMoveSha16, TestPaths.Sha256(gm).Substring(0, 16),
                        "baseline(move): SHA-256 前 16 位 == 固定基线");

                int mvOff = HdrLen + 6 * RecLen + 104;
                List<int> moveDiffs = DiffPositions(orig, File.ReadAllBytes(gm));
                bool onlyMove = moveDiffs.Count > 0;
                for (int i = 0; i < moveDiffs.Count; i++)
                {
                    if (moveDiffs[i] != mvOff && moveDiffs[i] != mvOff + 1) onlyMove = false;
                }
                t.Check(onlyMove, "baseline(move): 所有差异字节都落在 id 7 的 +104/+105（移动加成）");
            }

            // ---- 9.4 记录数被夹取时写盘仍按原长度写回（不截断）----
            string overWrite = Path.Combine(work, "over-write.dab");
            byte[] overBytes = new byte[HdrLen + RecLen * 201];
            for (int i = 0; i < overBytes.Length; i++) overBytes[i] = (byte)(i * 7);
            File.WriteAllBytes(overWrite, overBytes);
            ShGoods ow;
            t.EqInt(0, ShGoods.Load(overWrite, out ow), "Load(201 条，写入用例) == 0");
            t.EqInt(200, ow.Count, "…Count 夹到 200");
            t.EqInt(0, ow.Write(), "Write(201 条) == 0（重读校验按 Size/Count 通过）");
            t.EqBytes(overBytes, File.ReadAllBytes(overWrite), "201 条文件 Write 后逐字节不变（不截断到 200 条）");

            // ---- 9.5 写盘失败路径：文件被独占占用时 Backup / Write 返回 -1，且不破坏数据 ----
            string locked = Path.Combine(work, "locked.DAB");
            File.Copy(gameGoods, locked, true);
            ShGoods lg;
            t.EqInt(0, ShGoods.Load(locked, out lg), "Load(独占用例副本) == 0");
            using (var hold = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                string bakFail;
                t.EqInt(-1, lg.Backup(out bakFail), "文件被独占时 Backup == −1（不抛异常）");
                t.Check(bakFail == null, "Backup 失败时 out 路径为 null");
                t.EqInt(-1, lg.Write(), "文件被独占时 Write == −1（备份/写盘失败）");
            }
            t.EqBytes(orig, File.ReadAllBytes(locked), "写盘失败后文件仍与源逐字节相同（未破坏数据）");

            // =============================================================== 10. 定位
            t.Section("locate");
            // 候选 1：<根>\Save\save0.sav → <根>\Data\GOODS.DAB
            string loc1 = Path.Combine(work, "locate1");
            string loc1SaveDir = Path.Combine(loc1, "Save");
            string loc1DataDir = Path.Combine(loc1, "Data");
            Directory.CreateDirectory(loc1SaveDir);
            Directory.CreateDirectory(loc1DataDir);
            string loc1Save = Path.Combine(loc1SaveDir, "save0.sav");
            File.WriteAllBytes(loc1Save, new byte[21]);
            File.Copy(gameGoods, Path.Combine(loc1DataDir, "GOODS.DAB"), true);
            t.EqStr(Path.Combine(loc1DataDir, "GOODS.DAB"), ShGoods.Locate(loc1Save),
                    "Locate: <根>\\Save\\save0.sav → <根>\\Data\\GOODS.DAB");

            // 候选 2：<存档目录>\Data\GOODS.DAB
            string loc2 = Path.Combine(work, "locate2");
            string loc2SaveDir = Path.Combine(loc2, "Save");
            Directory.CreateDirectory(Path.Combine(loc2SaveDir, "Data"));
            string loc2Save = Path.Combine(loc2SaveDir, "save0.sav");
            File.WriteAllBytes(loc2Save, new byte[0]);
            File.Copy(gameGoods, Path.Combine(loc2SaveDir, "Data", "GOODS.DAB"), true);
            t.EqStr(Path.Combine(loc2SaveDir, "Data", "GOODS.DAB"), ShGoods.Locate(loc2Save),
                    "Locate: <存档目录>\\Data\\GOODS.DAB 候选");

            // 候选 3：<存档目录>\GOODS.DAB
            string loc3 = Path.Combine(work, "locate3");
            Directory.CreateDirectory(loc3);
            string loc3Save = Path.Combine(loc3, "save0.sav");
            File.WriteAllBytes(loc3Save, new byte[0]);
            File.Copy(gameGoods, Path.Combine(loc3, "GOODS.DAB"), true);
            t.EqStr(Path.Combine(loc3, "GOODS.DAB"), ShGoods.Locate(loc3Save),
                    "Locate: <存档目录>\\GOODS.DAB 候选");

            t.Check(ShGoods.Locate(Path.Combine(work, "nope", "save0.sav")) == null,
                    "Locate(没有游戏数据) == null");
            t.Check(ShGoods.Locate(null) == null, "Locate(null) == null");
            t.Check(ShGoods.Locate(string.Empty) == null, "Locate(\"\") == null");

            // =============================================================== 11. 安全性
            t.Section("safety");
            t.EqStr(sourceSha, TestPaths.Sha256(gameGoods),
                    "全程未改动游戏本体 GOODS.DAB（SHA-256 与开始一致）");
            t.EqInt(gameBaksBefore, Directory.GetFiles(gameDataDir, "*GOODS*.bak").Length,
                    "未在游戏数据目录新增备份/文件（写入都发生在工作副本）");
            t.Check(!File.Exists(gameGoods + ".tmp"), "游戏目录没有残留 .tmp");
        }

        // ------------------------------------------------------------------ 私有工具

        /// <summary>小端 u16 独立读取（不用 ByteUtil，避免与被测代码共用同一实现）。</summary>
        private static int Rd16(byte[] b, int off)
        {
            return b[off] | (b[off + 1] << 8);
        }

        /// <summary>小端 s16 独立读取（符号扩展）。</summary>
        private static int RdS16(byte[] b, int off)
        {
            int v = Rd16(b, off);
            return (v & 0x8000) != 0 ? v - 0x10000 : v;
        }

        /// <summary>小端 u32 独立读取。</summary>
        private static uint Rd32(byte[] b, int off)
        {
            return (uint)(b[off] | (b[off + 1] << 8) | (b[off + 2] << 16) | (b[off + 3] << 24));
        }

        /// <summary>比较「实际得到的 id 列表」与「期望的 id 集合」是否完全一致（与顺序无关）。</summary>
        private static bool SameIdSet(List<int> got, int[] expect)
        {
            if (got.Count != expect.Length) return false;
            for (int i = 0; i < expect.Length; i++)
            {
                if (!got.Contains(expect[i])) return false;
            }
            return true;
        }

        /// <summary>逐字节比较，返回所有不同的偏移（长度不同时把多出的部分也算差异）。</summary>
        private static List<int> DiffPositions(byte[] a, byte[] b)
        {
            var list = new List<int>();
            int n = Math.Min(a.Length, b.Length);
            for (int i = 0; i < n; i++)
            {
                if (a[i] != b[i]) list.Add(i);
            }
            for (int i = n; i < Math.Max(a.Length, b.Length); i++) list.Add(i);
            return list;
        }
    }
}
