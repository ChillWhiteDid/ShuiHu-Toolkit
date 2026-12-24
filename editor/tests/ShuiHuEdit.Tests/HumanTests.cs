using System;
using System.IO;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.Tests
{
    /// <summary>
    /// HUMAN.HUM（职业 / 技能表）数据层测试套件（<see cref="Name"/> = "human"）。
    ///
    /// <para>覆盖：加载与错误码、结构闭合（13 + 72×51 + 302×58 = 21,201）、记录/技能字段
    /// getter 与源字节的独立对读、setter 原值写回后内存逐字节不变、越界负码且不改内存、
    /// SkillCopy、SE 统计与旧构建期表 <c>human_data.c</c> 语义一致、备份副作用、Write 往返与重读校验。</para>
    ///
    /// <para>游戏数据缺失（gitignore）时打印 SKIP 并 return，不判失败。</para>
    /// </summary>
    public sealed class HumanTests : ITestSuite
    {
        /// <summary>7 组基础值在 51 B 记录内的偏移（与 Core 内的私有表独立写一份，做交叉校验）。</summary>
        private static readonly int[] BaseOffsets = { 0x05, 0x07, 0x0A, 0x0D, 0x10, 0x13, 0x16 };

        /// <summary>7 组成长率在 51 B 记录内的偏移。</summary>
        private static readonly int[] GrowthOffsets = { 0x03, 0x04, 0x0C, 0x0F, 0x12, 0x15, 0x18 };

        public string Name
        {
            get { return "human"; }
        }

        public void Run(TestRunner t)
        {
            string gameHuman = Path.Combine(TestPaths.GameDataDir, "HUMAN.HUM");
            if (!File.Exists(gameHuman))
            {
                Console.WriteLine("  SKIP  HUMAN.HUM 缺失（gitignore 数据）：" + gameHuman);
                return;
            }

            byte[] orig = File.ReadAllBytes(gameHuman);
            string work = TestPaths.FreshWorkDir("human");

            // =============================================================== 1. 加载 / 常量
            t.Section("load");
            ShHuman h;
            int rc = ShHuman.Load(gameHuman, out h);
            t.EqInt(0, rc, "Load(HUMAN.HUM) 返回 0");
            if (!t.Check(h != null, "Load 成功时实例非 null"))
            {
                return;
            }

            t.EqStr(gameHuman, h.Path, "Path == 传入路径");
            t.EqInt(ShHuman.Size, h.DataSize, "DataSize == 21201");
            t.EqInt(13, ShHuman.Head, "常量 Head == 13");
            t.EqInt(51, ShHuman.Rec, "常量 Rec == 51");
            t.EqInt(58, ShHuman.Sub, "常量 Sub == 58");
            t.EqInt(72, ShHuman.Max, "常量 Max == 72");
            t.EqInt(21201, ShHuman.Size, "常量 Size == 21201");
            t.EqBytes(orig, h.ToArray(), "Load 后内部字节与源文件逐字节相同");

            t.EqStr("最大体力", ShHuman.FieldLabel(HumanField.Hp), "FieldLabel(Hp)");
            t.EqStr("最大气力", ShHuman.FieldLabel(HumanField.Mp), "FieldLabel(Mp)");
            t.EqStr("攻击", ShHuman.FieldLabel(HumanField.Atk), "FieldLabel(Atk)");
            t.EqStr("防御", ShHuman.FieldLabel(HumanField.Def), "FieldLabel(Def)");
            t.EqStr("命中", ShHuman.FieldLabel(HumanField.Hit), "FieldLabel(Hit)");
            t.EqStr("敏捷", ShHuman.FieldLabel(HumanField.Agi), "FieldLabel(Agi)");
            t.EqStr("必殺", ShHuman.FieldLabel(HumanField.Crit), "FieldLabel(Crit)");
            t.EqStr("?", ShHuman.FieldLabel((HumanField)99), "FieldLabel(非法) == \"?\"");
            t.EqStr("攻击（直线）", ShHuman.SkillCategoryLabel(0), "SkillCategoryLabel(0)");
            t.EqStr("攻击（扇形/宝塔）", ShHuman.SkillCategoryLabel(1), "SkillCategoryLabel(1)");
            t.EqStr("攻击（菱形环）", ShHuman.SkillCategoryLabel(2), "SkillCategoryLabel(2)");
            t.EqStr("攻击（菱形环）", ShHuman.SkillCategoryLabel(3), "SkillCategoryLabel(3)");
            t.EqStr("攻击（菱形环）", ShHuman.SkillCategoryLabel(4), "SkillCategoryLabel(4)");
            t.EqStr("攻击（直线）", ShHuman.SkillCategoryLabel(5), "SkillCategoryLabel(5)");
            t.EqStr("攻击（直线）", ShHuman.SkillCategoryLabel(6), "SkillCategoryLabel(6)");
            t.EqStr("攻击（菱形环）", ShHuman.SkillCategoryLabel(7), "SkillCategoryLabel(7)");
            t.EqStr("气力回复", ShHuman.SkillCategoryLabel(8), "SkillCategoryLabel(8)");
            t.EqStr("体力回复", ShHuman.SkillCategoryLabel(9), "SkillCategoryLabel(9)");
            t.EqStr("特殊（偷取类）", ShHuman.SkillCategoryLabel(10), "SkillCategoryLabel(10)");
            t.EqStr("体力回复", ShHuman.SkillCategoryLabel(11), "SkillCategoryLabel(11)");
            t.EqStr("未知类别", ShHuman.SkillCategoryLabel(12), "SkillCategoryLabel(12)");
            t.EqStr("hp", ShHuman.FieldKey(HumanField.Hp), "FieldKey(Hp)");
            t.EqStr("crit", ShHuman.FieldKey(HumanField.Crit), "FieldKey(Crit)");
            t.EqStr("", ShHuman.FieldKey((HumanField)99), "FieldKey(非法) == 空串");
            t.EqInt(65535, ShHuman.BaseMax(), "BaseMax == 65535");
            t.EqInt(255, ShHuman.GrowthMax(), "GrowthMax == 255");
            t.EqInt(255, ShHuman.MoveMax(), "MoveMax == 255");
            t.EqInt(30, ShHuman.SkillLevelMax(), "SkillLevelMax == 30");
            t.EqInt(64, ShHuman.SkillMax, "SkillMax == 64（旧 SH_HUMAN_SKILL_MAX）");

            // =============================================================== 2. 结构闭合
            t.Section("structure");
            t.EqInt(21201, orig.Length, "源文件长度 == 21201");
            t.EqInt(72, h.Count, "count == 72");
            t.EqInt(73, h.RecOff.Length, "RecOff 长度 == Count+1（尾部哨兵）");
            t.EqInt(21201, h.RecOff[72], "RecOff[72] == 21201");
            t.EqInt(13, h.RecOff[0], "RecOff[0] == 13（跳过 13 B 头）");

            int sumSkills = 0;
            int walk = ShHuman.Head;
            bool recOffOk = true;
            bool skillOffOk = true;
            bool boundOk = true;
            for (int i = 0; i < h.Count; i++)
            {
                int n = ByteUtil.U16(orig, walk + 0x2D);
                sumSkills += n;
                if (h.RecOff[i] != walk) recOffOk = false;
                if (h.SkillCount(i) != n) skillOffOk = false;

                int recEnd = h.RecOff[i] + ShHuman.Rec + n * ShHuman.Sub;
                if (h.RecOff[i + 1] != recEnd) recOffOk = false;
                for (int k = 0; k < n; k++)
                {
                    int so = h.SkillOff(i, k);
                    if (so != h.RecOff[i] + ShHuman.Rec + k * ShHuman.Sub) skillOffOk = false;
                    if (so < h.RecOff[i] + ShHuman.Rec || so >= h.RecOff[i + 1]) boundOk = false;
                }
                walk = recEnd;
            }
            t.Check(recOffOk, "RecOff 与「51 + n×58」独立走查一致");
            t.Check(skillOffOk, "SkillCount / SkillOff 与独立走查一致");
            t.Check(boundOk, "每条 SkillOff 落在 [RecOff[i]+51, RecOff[i+1])");
            t.EqInt(21201, walk, "走查终点 == 文件长度");
            t.EqInt(302, sumSkills, "各职业技能条数之和 == 302");

            t.EqInt(0, h.SkillCount(6), "职业 6 技能条数为 0（数据事实）");
            t.EqInt(-1, h.SkillOff(6, 0), "无技能职业的 SkillOff 返回 -1");
            t.EqInt(-1, h.SkillOff(72, 0), "职业下标越界 SkillOff 返回 -1");
            t.EqInt(-1, h.SkillOff(-1, 0), "职业下标负数 SkillOff 返回 -1");
            t.EqInt(-1, h.SkillOff(0, -1), "技能下标负数 SkillOff 返回 -1");
            t.EqInt(-1, h.SkillOff(0, 64), "技能下标 >= SkillMax 返回 -1");

            t.EqInt(0, h.U8(0, 0x00), "U8(0,+0x00) == 0（记录序号，数据事实）");
            t.EqInt(h.SkillCount(0), h.U16(0, 0x2D), "U16(0,+0x2D) == SkillCount(0)");
            t.Check(h.U16(0, 49) >= 0, "U16 偏移 49（最后一对字节）可用");
            t.EqInt(-1, h.U16(0, 50), "U16 偏移 50 越界（+50 只剩 1 字节）→ -1");
            t.EqInt(-1, h.U8(0, 51), "U8 偏移 51 越界 → -1");
            t.EqInt(-1, h.U8(-1, 0), "U8 职业负数 → -1");
            t.EqInt(-1, h.U8(72, 0), "U8 职业上界 → -1");

            bool idSeqOk = true;
            for (int i = 0; i < h.Count; i++)
            {
                if (h.U8(i, 0x00) != i || h.U8(i, 0x02) != i) idSeqOk = false;
            }
            t.Check(idSeqOk, "记录 +0x00/+0x02 == 职业序号（全 72 条）");

            // =============================================================== 3. SE 统计（先于任何「成功加载变体文件」）
            t.Section("se");
            int[] seCount = new int[100];
            int[] seFirstSid = new int[100];
            int[] seFirstClass = new int[100];
            int seUsedSkills = 0;
            int p = ShHuman.Head;
            for (int cls = 0; cls < h.Count; cls++)
            {
                int n = ByteUtil.U16(orig, p + 0x2D);
                for (int k = 0; k < n; k++)
                {
                    int so = p + ShHuman.Rec + k * ShHuman.Sub;
                    int se = ByteUtil.U16(orig, so + 0x06);
                    if (se <= 0 || se >= 100) continue;
                    seUsedSkills++;
                    seCount[se]++;
                    if (seFirstSid[se] == 0)
                    {
                        seFirstSid[se] = ByteUtil.U16(orig, so);
                        seFirstClass[se] = cls;
                    }
                }
                p += ShHuman.Rec + n * ShHuman.Sub;
            }
            int seMismatch = 0;
            for (int se = 0; se < 100; se++)
            {
                if (ShHuman.SeUsedCount(se) != seCount[se]) seMismatch++;
                if (ShHuman.SeFirstSid(se) != seFirstSid[se]) seMismatch++;
                if (ShHuman.SeFirstClass(se) != seFirstClass[se]) seMismatch++;
            }
            t.EqInt(0, seMismatch, "SeUsedCount/SeFirstSid/SeFirstClass 与独立扫描一致（0..99 全表）");
            t.EqInt(135, seUsedSkills, "使用非 0 SE 编号的技能条数 == 135");
            t.EqInt(0, ShHuman.SeUsedCount(0), "SeUsedCount(0) == 0（0 = 无特效，不入统计）");

            // 与旧构建期表 human_data.c 的已知值对拍（旧实现就是由 gen_data.py 从本文件生成）
            t.EqInt(8, ShHuman.SeUsedCount(2), "SeUsedCount(2) == 8");
            t.EqInt(16, ShHuman.SeFirstSid(2), "SeFirstSid(2) == 16");
            t.EqInt(1, ShHuman.SeFirstClass(2), "SeFirstClass(2) == 1");
            t.EqInt(22, ShHuman.SeUsedCount(39), "SeUsedCount(39) == 22");
            t.EqInt(15, ShHuman.SeFirstSid(39), "SeFirstSid(39) == 15");
            t.EqInt(1, ShHuman.SeFirstClass(39), "SeFirstClass(39) == 1");
            t.EqInt(11, ShHuman.SeUsedCount(57), "SeUsedCount(57) == 11");
            t.EqInt(48, ShHuman.SeFirstSid(57), "SeFirstSid(57) == 48");
            t.EqInt(4, ShHuman.SeFirstClass(57), "SeFirstClass(57) == 4");
            t.EqInt(1, ShHuman.SeUsedCount(53), "SeUsedCount(53) == 1");
            t.EqInt(222, ShHuman.SeFirstSid(53), "SeFirstSid(53) == 222");
            t.EqInt(34, ShHuman.SeFirstClass(53), "SeFirstClass(53) == 34");
            t.EqInt(3, ShHuman.SeUsedCount(31), "SeUsedCount(31) == 3");
            t.EqInt(4, ShHuman.SeFirstSid(31), "SeFirstSid(31) == 4");
            t.EqInt(0, ShHuman.SeUsedCount(-1), "SeUsedCount(-1) == 0");
            t.EqInt(-1, ShHuman.SeFirstSid(-1), "SeFirstSid(-1) == -1");
            t.EqInt(-1, ShHuman.SeFirstClass(-1), "SeFirstClass(-1) == -1");
            t.EqInt(0, ShHuman.SeUsedCount(100), "SeUsedCount(100) == 0");
            t.EqInt(-1, ShHuman.SeFirstSid(100), "SeFirstSid(100) == -1");
            t.EqInt(-1, ShHuman.SeFirstClass(100), "SeFirstClass(100) == -1");

            // =============================================================== 4. 51 B 记录字段
            t.Section("fields");
            int fieldMismatch = 0;
            for (int id = 0; id < h.Count; id++)
            {
                for (int f = 0; f < (int)HumanField.Count; f++)
                {
                    if (h.Base(id, (HumanField)f) != ByteUtil.U16(orig, h.RecOff[id] + BaseOffsets[f])) fieldMismatch++;
                    if (h.Growth(id, (HumanField)f) != orig[h.RecOff[id] + GrowthOffsets[f]]) fieldMismatch++;
                }
                if (h.Move(id) != orig[h.RecOff[id] + 0x09]) fieldMismatch++;
            }
            t.EqInt(0, fieldMismatch, "Base/Growth/Move 与源字节独立对读一致（72 职业 × 15 项）");

            byte[] snap = h.ToArray();
            bool fieldSetOk = true;
            for (int id = 0; id < h.Count; id++)
            {
                for (int f = 0; f < (int)HumanField.Count; f++)
                {
                    HumanField hf = (HumanField)f;
                    int b = h.Base(id, hf);
                    int g = h.Growth(id, hf);
                    if (h.SetBase(id, hf, b) != 0) fieldSetOk = false;
                    if (h.SetGrowth(id, hf, g) != 0) fieldSetOk = false;
                }
                int mv = h.Move(id);
                if (h.SetMove(id, mv) != 0) fieldSetOk = false;
            }
            t.Check(fieldSetOk, "72 职业 × 15 项原值写回全部返回 0");
            t.EqBytes(snap, h.ToArray(), "记录字段原值写回后内存逐字节不变");

            // 越界：负码 + 不改内存
            byte[] snap2 = h.ToArray();
            t.EqInt(-2, h.SetBase(0, HumanField.Hp, -1), "SetBase 值 -1 → -2");
            t.EqInt(-2, h.SetBase(0, HumanField.Hp, 65536), "SetBase 值 65536 → -2");
            t.EqInt(0, h.SetBase(0, HumanField.Hp, 65535), "SetBase 上界 65535 合法");
            t.EqInt(0, h.SetBase(0, HumanField.Hp, 0), "SetBase 下界 0 合法");
            t.EqInt(-1, h.SetBase(-1, HumanField.Hp, 0), "SetBase 职业负数 → -1");
            t.EqInt(-1, h.SetBase(72, HumanField.Hp, 0), "SetBase 职业上界 → -1");
            t.EqInt(-1, h.SetBase(0, (HumanField)7, 0), "SetBase 字段 Count → -1");
            t.EqInt(-1, h.SetBase(0, (HumanField)(-1), 0), "SetBase 字段负数 → -1");
            t.EqInt(-2, h.SetGrowth(0, HumanField.Hp, 256), "SetGrowth 256 → -2");
            t.EqInt(-2, h.SetGrowth(0, HumanField.Hp, -1), "SetGrowth -1 → -2");
            t.EqInt(0, h.SetGrowth(0, HumanField.Hp, 255), "SetGrowth 上界 255 合法");
            t.EqInt(-1, h.SetGrowth(72, HumanField.Hp, 0), "SetGrowth 职业越界 → -1");
            t.EqInt(-2, h.SetMove(0, -1), "SetMove -1 → -2");
            t.EqInt(-2, h.SetMove(0, 256), "SetMove 256 → -2");
            t.EqInt(0, h.SetMove(0, 255), "SetMove 上界 255 合法");
            t.EqInt(-1, h.SetMove(72, 0), "SetMove 职业越界 → -1");
            // 恢复（上界测试改过内存）
            for (int id = 0; id < h.Count; id++)
            {
                for (int f = 0; f < (int)HumanField.Count; f++)
                {
                    h.SetBase(id, (HumanField)f, ByteUtil.U16(orig, h.RecOff[id] + BaseOffsets[f]));
                    h.SetGrowth(id, (HumanField)f, orig[h.RecOff[id] + GrowthOffsets[f]]);
                }
                h.SetMove(id, orig[h.RecOff[id] + 0x09]);
            }
            t.EqBytes(snap2, h.ToArray(), "越界 setter 不改内存（恢复后回到快照）");

            // =============================================================== 5. 58 B 技能子项
            t.Section("skill");
            byte[] snap3 = h.ToArray();
            int skillVisited = 0;
            int skillMismatch = 0;
            int skillSetFail = 0;
            for (int cls = 0; cls < h.Count; cls++)
            {
                int n = h.SkillCount(cls);
                for (int i = 0; i < n; i++)
                {
                    int so = h.SkillOff(cls, i);
                    if (so < 0)
                    {
                        skillSetFail++;
                        continue;
                    }
                    skillVisited++;

                    // 独立对读（含旧 C 未暴露的 +0x03 / +0x08 / +0x0C）
                    if (h.SkillSid(cls, i) != ByteUtil.U16(orig, so)) skillMismatch++;
                    if (h.SkillAction(cls, i) != ByteUtil.U16(orig, so + 0x03)) skillMismatch++;
                    if (h.SkillCat(cls, i) != orig[so + 0x02]) skillMismatch++;
                    if (h.SkillHidden(cls, i) != orig[so + 0x05]) skillMismatch++;
                    if (h.SkillAoe(cls, i) != ByteUtil.U16(orig, so + 0x06)) skillMismatch++;
                    if (h.SkillPower(cls, i) != ByteUtil.S16(orig, so + 0x08)) skillMismatch++;
                    if (h.SkillStatus(cls, i) != orig[so + 0x0A]) skillMismatch++;
                    if (h.SkillMinReach(cls, i) != orig[so + 0x0C]) skillMismatch++;
                    if (h.SkillReach(cls, i) != orig[so + 0x0D]) skillMismatch++;
                    if (h.SkillRange(cls, i) != orig[so + 0x10]) skillMismatch++;
                    if (h.SkillLevel(cls, i) != orig[so + 0x11]) skillMismatch++;
                    if (h.SkillCost(cls, i) != ByteUtil.U16(orig, so + 0x12)) skillMismatch++;
                    if (h.SkillHit(cls, i) != ByteUtil.S16(orig, so + 0x14)) skillMismatch++;
                    if (h.SkillCrit(cls, i) != ByteUtil.U16(orig, so + 0x16)) skillMismatch++;
                    if (h.SkillStage1Effect(cls, i) != ByteUtil.U16(orig, so + 0x18)) skillMismatch++;
                    if (h.SkillStage2Effect(cls, i) != ByteUtil.U16(orig, so + 0x1A)) skillMismatch++;
                    for (int seg = 0; seg < 4; seg++)
                    {
                        for (int fd = 0; fd < 3; fd++)
                        {
                            if (h.SkillSeg(cls, i, seg, fd) != ByteUtil.U16(orig, so + 0x1C + seg * 6 + fd * 2))
                                skillMismatch++;
                        }
                    }

                    // 原值写回
                    if (h.SetSkillSid(cls, i, h.SkillSid(cls, i)) != 0) skillSetFail++;
                    if (h.SetSkillAction(cls, i, h.SkillAction(cls, i)) != 0) skillSetFail++;
                    if (h.SetSkillCat(cls, i, h.SkillCat(cls, i)) != 0) skillSetFail++;
                    if (h.SetSkillHidden(cls, i, h.SkillHidden(cls, i)) != 0) skillSetFail++;
                    if (h.SetSkillAoe(cls, i, h.SkillAoe(cls, i)) != 0) skillSetFail++;
                    if (h.SetSkillStage1Effect(cls, i, h.SkillStage1Effect(cls, i)) != 0) skillSetFail++;
                    if (h.SetSkillStage2Effect(cls, i, h.SkillStage2Effect(cls, i)) != 0) skillSetFail++;
                    if (h.SetSkillPower(cls, i, h.SkillPower(cls, i)) != 0) skillSetFail++;
                    if (h.SetSkillStatus(cls, i, h.SkillStatus(cls, i)) != 0) skillSetFail++;
                    if (h.SetSkillMinReach(cls, i, h.SkillMinReach(cls, i)) != 0) skillSetFail++;
                    if (h.SetSkillReach(cls, i, h.SkillReach(cls, i)) != 0) skillSetFail++;
                    if (h.SetSkillRange(cls, i, h.SkillRange(cls, i)) != 0) skillSetFail++;
                    if (h.SetSkillLevel(cls, i, h.SkillLevel(cls, i)) != 0) skillSetFail++;
                    if (h.SetSkillCost(cls, i, h.SkillCost(cls, i)) != 0) skillSetFail++;
                    if (h.SetSkillHit(cls, i, h.SkillHit(cls, i)) != 0) skillSetFail++;
                    if (h.SetSkillCrit(cls, i, h.SkillCrit(cls, i)) != 0) skillSetFail++;
                    for (int seg = 0; seg < 4; seg++)
                    {
                        for (int fd = 0; fd < 3; fd++)
                        {
                            if (h.SetSkillSeg(cls, i, seg, fd, h.SkillSeg(cls, i, seg, fd)) != 0) skillSetFail++;
                        }
                    }
                }
            }
            t.EqInt(302, skillVisited, "遍历到 302 条技能子项");
            t.EqInt(0, skillMismatch, "58 B 字段 getter 与源字节独立对读一致（全部 302 条）");
            t.EqInt(0, skillSetFail, "58 B 字段原值写回全部返回 0");
            t.EqBytes(snap3, h.ToArray(), "技能字段原值写回后内存逐字节不变");

            // 隐藏技：数据事实「69 条 / 23 个职业各 3 条 / 49 个职业 0 条」
            int hiddenTotal = 0;
            int hiddenCls3 = 0;
            int hiddenCls0 = 0;
            bool hiddenShapeOk = true;
            for (int cls = 0; cls < h.Count; cls++)
            {
                int hc = h.SkillHiddenCount(cls);
                if (hc < 0) hiddenShapeOk = false;
                hiddenTotal += hc;
                if (hc == 3) hiddenCls3++;
                else if (hc == 0) hiddenCls0++;
                else hiddenShapeOk = false;
            }
            t.EqInt(69, hiddenTotal, "隐藏技总数 == 69");
            t.EqInt(23, hiddenCls3, "23 个职业各有 3 条隐藏技");
            t.EqInt(49, hiddenCls0, "49 个职业无隐藏技");
            t.Check(hiddenShapeOk, "每职业隐藏技条数属于 {0,3}");
            t.EqInt(-1, h.SkillHiddenCount(72), "SkillHiddenCount 职业越界 == -1");

            // =============================================================== 6. 技能 setter 越界
            t.Section("skill-range");
            byte[] snap4 = h.ToArray();
            t.EqInt(-1, h.SetSkillSid(0, 12, 0), "SetSkillSid 技能下标越界（职业 0 只有 12 条）→ -1");
            t.EqInt(-2, h.SetSkillSid(0, 0, 65536), "SetSkillSid 65536 → -2");
            t.EqInt(0, h.SetSkillSid(0, 0, 65535), "SetSkillSid 上界 65535 合法");
            t.EqInt(-2, h.SetSkillLevel(0, 0, 0), "SetSkillLevel 0 → -2");
            t.EqInt(-2, h.SetSkillLevel(0, 0, 31), "SetSkillLevel 31 → -2");
            t.EqInt(0, h.SetSkillLevel(0, 0, 1), "SetSkillLevel 下界 1 合法");
            t.EqInt(0, h.SetSkillLevel(0, 0, 30), "SetSkillLevel 上界 30 合法");
            t.EqInt(-2, h.SetSkillHidden(0, 0, 2), "SetSkillHidden 2 → -2");
            t.EqInt(0, h.SetSkillHidden(0, 0, 1), "SetSkillHidden 1 合法");
            t.EqInt(-2, h.SetSkillCat(0, 0, -1), "SetSkillCat -1 → -2");
            t.EqInt(-2, h.SetSkillCat(0, 0, 12), "SetSkillCat 12 → -2");
            t.EqInt(0, h.SetSkillCat(0, 0, 11), "SetSkillCat 11 合法");
            t.EqInt(-2, h.SetSkillCost(0, 0, -1), "SetSkillCost -1 → -2");
            t.EqInt(-2, h.SetSkillCost(0, 0, 1000), "SetSkillCost 1000 → -2");
            t.EqInt(0, h.SetSkillCost(0, 0, 999), "SetSkillCost 999 合法");
            t.EqInt(-2, h.SetSkillRange(0, 0, 100), "SetSkillRange 100 → -2");
            t.EqInt(-2, h.SetSkillAoe(0, 0, 1000), "SetSkillAoe 1000 → -2");
            t.EqInt(-2, h.SetSkillStage1Effect(0, 0, 1000), "SetSkillStage1Effect 1000 → -2");
            t.EqInt(0, h.SetSkillStage1Effect(0, 0, 999), "SetSkillStage1Effect 999 合法");
            t.EqInt(-2, h.SetSkillStage2Effect(0, 0, 1000), "SetSkillStage2Effect 1000 → -2");
            t.EqInt(0, h.SetSkillStage2Effect(0, 0, 999), "SetSkillStage2Effect 999 合法");
            t.EqInt(-2, h.SetSkillReach(0, 0, 100), "SetSkillReach 100 → -2");
            t.EqInt(-2, h.SetSkillStatus(0, 0, 101), "SetSkillStatus 101 → -2");
            t.EqInt(-2, h.SetSkillHit(0, 0, -1000), "SetSkillHit -1000 → -2");
            t.EqInt(-2, h.SetSkillHit(0, 0, 1000), "SetSkillHit 1000 → -2");
            t.EqInt(0, h.SetSkillHit(0, 0, -999), "SetSkillHit -999 合法");
            t.EqInt(-2, h.SetSkillCrit(0, 0, 1000), "SetSkillCrit 1000 → -2");
            t.EqInt(0, h.SetSkillSeg(0, 0, 4, 0, 0), "SetSkillSeg seg=4 合法（Q10 放开到 5 段）");
            t.EqInt(-1, h.SetSkillSeg(0, 0, 5, 0, 0), "SetSkillSeg seg=5 → -1");
            t.EqInt(-1, h.SetSkillSeg(0, 0, 0, 3, 0), "SetSkillSeg field=3 → -1");
            t.EqInt(-2, h.SetSkillSeg(0, 0, 0, 0, 10000), "SetSkillSeg 值 10000 → -2");
            t.EqInt(0, h.SetSkillSeg(0, 0, 3, 2, 9999), "SetSkillSeg 上界（段 3 / 方向 / 9999）合法");
            t.EqInt(0, h.SkillSeg(0, 0, 4, 0), "SkillSeg seg=4 可读（第 5 段，数据恒 0）");
            t.EqInt(-1, h.SkillSeg(0, 0, 5, 0), "SkillSeg seg=5 → -1");
            t.EqInt(-2, h.SetSkillAction(0, 0, 256), "SetSkillAction 256 → -2");
            t.EqInt(-2, h.SetSkillPower(0, 0, 32768), "SetSkillPower 32768 → -2");
            t.EqInt(-2, h.SetSkillMinReach(0, 0, 100), "SetSkillMinReach 100 → -2");
            // 恢复被上界测试改动的技能字段
            for (int cls = 0; cls < h.Count; cls++)
            {
                int n = h.SkillCount(cls);
                for (int i = 0; i < n; i++)
                {
                    int so = h.SkillOff(cls, i);
                    h.SetSkillSid(cls, i, ByteUtil.U16(orig, so));
                    h.SetSkillAction(cls, i, ByteUtil.U16(orig, so + 0x03));
                    h.SetSkillCat(cls, i, orig[so + 0x02]);
                    h.SetSkillHidden(cls, i, orig[so + 0x05]);
                    h.SetSkillAoe(cls, i, ByteUtil.U16(orig, so + 0x06));
                    h.SetSkillStage1Effect(cls, i, ByteUtil.U16(orig, so + 0x18));
                    h.SetSkillStage2Effect(cls, i, ByteUtil.U16(orig, so + 0x1A));
                    h.SetSkillPower(cls, i, ByteUtil.S16(orig, so + 0x08));
                    h.SetSkillMinReach(cls, i, orig[so + 0x0C]);
                    h.SetSkillReach(cls, i, orig[so + 0x0D]);
                    h.SetSkillRange(cls, i, orig[so + 0x10]);
                    h.SetSkillLevel(cls, i, orig[so + 0x11]);
                    h.SetSkillCost(cls, i, ByteUtil.U16(orig, so + 0x12));
                    h.SetSkillHit(cls, i, ByteUtil.S16(orig, so + 0x14));
                    h.SetSkillCrit(cls, i, ByteUtil.U16(orig, so + 0x16));
                    for (int seg = 0; seg < 4; seg++)
                    {
                        for (int fd = 0; fd < 3; fd++)
                        {
                            h.SetSkillSeg(cls, i, seg, fd, ByteUtil.U16(orig, so + 0x1C + seg * 6 + fd * 2));
                        }
                    }
                }
            }
            t.EqBytes(snap4, h.ToArray(), "越界技能 setter 不改内存（恢复后回到快照）");

            // =============================================================== 7. SkillCopy
            t.Section("copy");
            string copyPath = Path.Combine(work, "copy.HUM");
            File.Copy(gameHuman, copyPath);
            ShHuman c;
            t.EqInt(0, ShHuman.Load(copyPath, out c), "SkillCopy 用实例加载 OK");
            if (c != null)
            {
                int srcOff = c.SkillOff(1, 0);
                int dstOff = c.SkillOff(2, 0);
                byte[] expectCopy = c.ToArray();
                Buffer.BlockCopy(orig, srcOff, expectCopy, dstOff, ShHuman.Sub);

                t.EqInt(0, c.SkillCopy(c, 2, 0, 1, 0), "同实例跨职业复制返回 0");
                t.EqBytes(expectCopy, c.ToArray(), "同实例复制只改目标 58 B");
                t.EqInt(0, c.SkillCopy(c, 1, 0, 1, 0), "同偏移自我复制返回 0");
                t.EqBytes(expectCopy, c.ToArray(), "自我复制（memmove 重叠安全）不改变内容");

                // 用另一份原文件实例把目标 58 B 复制回去 → 恢复原始字节（导入/还原窗口用到的路径）
                ShHuman restore;
                t.EqInt(0, ShHuman.Load(copyPath, out restore), "恢复用实例加载 OK");
                if (restore != null)
                {
                    t.EqInt(0, restore.SkillCopy(c, 2, 0, 2, 0), "从原文件实例复制回目标 → 0");
                    t.EqBytes(orig, c.ToArray(), "复制回后恢复原始字节");
                }

                ShHuman sa;
                ShHuman sb;
                t.EqInt(0, ShHuman.Load(copyPath, out sa), "跨实例复制：源实例加载 OK");
                t.EqInt(0, ShHuman.Load(copyPath, out sb), "跨实例复制：目标实例加载 OK");
                if (sa != null && sb != null)
                {
                    byte[] expectCross = sb.ToArray();
                    int crossDst = sb.SkillOff(0, 0);
                    int crossSrc = sa.SkillOff(1, 0);
                    Buffer.BlockCopy(orig, crossSrc, expectCross, crossDst, ShHuman.Sub);
                    t.EqInt(0, sa.SkillCopy(sb, 0, 0, 1, 0), "跨实例复制返回 0");
                    t.EqBytes(expectCross, sb.ToArray(), "跨实例复制只改目标实例 58 B");
                    t.EqBytes(orig, sa.ToArray(), "跨实例复制后源实例不变");
                }
                t.EqInt(-1, c.SkillCopy(null, 0, 0, 0, 0), "SkillCopy dst=null → -1");
                t.EqInt(-1, c.SkillCopy(c, 72, 0, 0, 0), "SkillCopy 目标职业越界 → -1");
                t.EqInt(-1, c.SkillCopy(c, 0, 12, 0, 0), "SkillCopy 目标技能下标越界 → -1");
                t.EqInt(-1, c.SkillCopy(c, 0, 0, 72, 0), "SkillCopy 源职业越界 → -1");
                t.EqInt(-1, c.SkillCopy(c, 0, 0, 0, 12), "SkillCopy 源技能下标越界 → -1");
            }

            // =============================================================== 8. 往返 / 备份 / 写盘
            t.Section("write");
            string rtDir = Path.Combine(work, "roundtrip");
            Directory.CreateDirectory(rtDir);
            string rtPath = Path.Combine(rtDir, "HUMAN.HUM");
            File.Copy(gameHuman, rtPath);
            ShHuman w;
            t.EqInt(0, ShHuman.Load(rtPath, out w), "往返：加载副本 OK");
            if (w != null)
            {
                t.EqInt(0, w.Write(), "未改动的 Write 返回 0");
                t.EqBytes(orig, File.ReadAllBytes(rtPath), "Load → Write 往返与源逐字节相同");
                t.Check(!File.Exists(rtPath + ".tmp"), "Write 不残留 .tmp");
            }

            string modDir = Path.Combine(work, "modified");
            Directory.CreateDirectory(modDir);
            string modPath = Path.Combine(modDir, "HUMAN.HUM");
            File.Copy(gameHuman, modPath);
            ShHuman wm;
            t.EqInt(0, ShHuman.Load(modPath, out wm), "改值：加载副本 OK");
            if (wm != null)
            {
                int oldHp = wm.Base(0, HumanField.Hp);
                int newHp = oldHp + 1;
                t.Check(newHp <= 65535, "构造的新 HP 值在范围内");
                t.EqInt(0, wm.SetBase(0, HumanField.Hp, newHp), "改值：SetBase 返回 0");

                string bak;
                t.EqInt(0, wm.Backup(out bak), "Backup 返回 0");
                t.Check(bak != null && File.Exists(bak), "备份文件存在");
                if (bak != null && File.Exists(bak))
                {
                    t.EqInt(orig.Length, new FileInfo(bak).Length, "备份文件长度等于源文件长度");
                    t.EqBytes(orig, File.ReadAllBytes(bak), "备份内容等于改前的源字节");
                }

                t.EqInt(0, wm.Write(), "改值后 Write 返回 0");
                byte[] expectMod = (byte[])orig.Clone();
                ByteUtil.SetU16(expectMod, wm.RecOff[0] + 0x05, newHp);
                t.EqBytes(expectMod, File.ReadAllBytes(modPath), "改动只落在目标字段（其余字节不变）");

                ShHuman rd;
                t.EqInt(0, ShHuman.Load(modPath, out rd), "改值后重读 OK");
                if (rd != null)
                {
                    t.EqInt(newHp, rd.Base(0, HumanField.Hp), "重读拿到新 HP 值");
                    t.EqBytes(wm.ToArray(), rd.ToArray(), "重读字节 == 内存字节");
                }

                string bak2;
                t.EqInt(0, wm.Backup(out bak2), "第二次备份返回 0");
                t.Check(bak2 != bak, "第二次备份使用新路径（不覆盖已有备份）");
                if (bak2 != null && File.Exists(bak2))
                {
                    t.EqInt(orig.Length, new FileInfo(bak2).Length, "第二次备份长度仍为 21201");
                }
            }

            // =============================================================== 9. Locate
            t.Section("locate");
            string locRoot = Path.Combine(work, "locate");
            Directory.CreateDirectory(Path.Combine(locRoot, "Save"));
            Directory.CreateDirectory(Path.Combine(locRoot, "Data"));
            File.WriteAllBytes(Path.Combine(locRoot, "Save", "save0.sav"), new byte[] { 0 });
            File.Copy(gameHuman, Path.Combine(locRoot, "Data", "HUMAN.HUM"));
            string locSave = Path.Combine(locRoot, "Save", "save0.sav");
            string expected = Path.GetFullPath(Path.Combine(locRoot, "Data", "HUMAN.HUM"));
            t.EqStr(expected, ShHuman.Locate(locSave), "Locate：Save\\..\\Data\\HUMAN.HUM");

            string flat = Path.Combine(work, "locate-flat");
            Directory.CreateDirectory(flat);
            File.WriteAllBytes(Path.Combine(flat, "save1.sav"), new byte[] { 0 });
            File.Copy(gameHuman, Path.Combine(flat, "HUMAN.HUM"));
            t.EqStr(
                Path.GetFullPath(Path.Combine(flat, "HUMAN.HUM")),
                ShHuman.Locate(Path.Combine(flat, "save1.sav")),
                "Locate：存档目录直接放 HUMAN.HUM");

            t.Check(ShHuman.Locate(Path.Combine(work, "nope", "save0.sav")) == null, "Locate 找不到返回 null");
            t.Check(ShHuman.Locate(null) == null, "Locate(null) 返回 null");

            // =============================================================== 10. 错误码 / LoadMem
            t.Section("errors");
            string errDir = Path.Combine(work, "errors");
            Directory.CreateDirectory(errDir);

            ShHuman hh;
            t.EqInt(-1, ShHuman.Load(Path.Combine(errDir, "missing.HUM"), out hh), "Load 不存在 → -1");
            t.Check(hh == null, "Load 失败时 out 为 null");
            t.EqInt(-1, ShHuman.Load(null, out hh), "Load(null) → -1");
            t.EqInt(-1, ShHuman.Load(string.Empty, out hh), "Load(\"\") → -1");
            t.EqInt(-1, ShHuman.Load(work, out hh), "Load(目录) → -1");

            File.WriteAllBytes(Path.Combine(errDir, "small.HUM"), new byte[63]);
            t.EqInt(-2, ShHuman.Load(Path.Combine(errDir, "small.HUM"), out hh), "Load 63 B → -2");
            File.WriteAllBytes(Path.Combine(errDir, "header13.HUM"), new byte[ShHuman.Head]);
            t.EqInt(-2, ShHuman.Load(Path.Combine(errDir, "header13.HUM"), out hh), "Load 仅 13 B 头 → -2");

            byte[] badMagic = (byte[])orig.Clone();
            badMagic[0] = (byte)'X';
            File.WriteAllBytes(Path.Combine(errDir, "badmagic.HUM"), badMagic);
            t.EqInt(-4, ShHuman.Load(Path.Combine(errDir, "badmagic.HUM"), out hh), "坏魔数 → -4");

            byte[] badCount = (byte[])orig.Clone();
            ByteUtil.SetU16(badCount, 5, 71);
            File.WriteAllBytes(Path.Combine(errDir, "badcount.HUM"), badCount);
            t.EqInt(-4, ShHuman.Load(Path.Combine(errDir, "badcount.HUM"), out hh), "count=71 → -4");

            byte[] badRecLen = (byte[])orig.Clone();
            ByteUtil.SetU16(badRecLen, 7, 50);
            File.WriteAllBytes(Path.Combine(errDir, "badreclen.HUM"), badRecLen);
            t.EqInt(-4, ShHuman.Load(Path.Combine(errDir, "badreclen.HUM"), out hh), "recLen=50 → -4");

            byte[] badHeadLen = (byte[])orig.Clone();
            ByteUtil.SetU32(badHeadLen, 9, 14);
            File.WriteAllBytes(Path.Combine(errDir, "badheadlen.HUM"), badHeadLen);
            t.EqInt(-4, ShHuman.Load(Path.Combine(errDir, "badheadlen.HUM"), out hh), "headLen=14 → -4");

            // 版本字节原版不校验（旧 humanfile.c 只查 'HUM'/count/recLen/headLen），保持同样的宽松
            byte[] ver2 = (byte[])orig.Clone();
            ver2[4] = 2;
            File.WriteAllBytes(Path.Combine(errDir, "ver2.HUM"), ver2);
            t.EqInt(0, ShHuman.Load(Path.Combine(errDir, "ver2.HUM"), out hh), "版本字节=2 仍可加载（与旧实现一致）");

            byte[] extra = new byte[orig.Length + 1];
            Buffer.BlockCopy(orig, 0, extra, 0, orig.Length);
            File.WriteAllBytes(Path.Combine(errDir, "extra.HUM"), extra);
            t.EqInt(-5, ShHuman.Load(Path.Combine(errDir, "extra.HUM"), out hh), "尾部多 1 字节 → -5");

            byte[] trunc64 = new byte[64];
            Buffer.BlockCopy(orig, 0, trunc64, 0, 64);
            File.WriteAllBytes(Path.Combine(errDir, "trunc64.HUM"), trunc64);
            t.EqInt(-5, ShHuman.Load(Path.Combine(errDir, "trunc64.HUM"), out hh), "截断到 64 B（走查越界）→ -5");

            // LoadMem：内部拷贝 / 错误码
            t.EqInt(-2, ShHuman.LoadMem(null, out hh), "LoadMem(null) → -2");
            t.EqInt(-2, ShHuman.LoadMem(new byte[63], out hh), "LoadMem(63 B) → -2");
            t.EqInt(-4, ShHuman.LoadMem(badMagic, out hh), "LoadMem(坏魔数) → -4");
            t.EqInt(-5, ShHuman.LoadMem(extra, out hh), "LoadMem(尾部多 1 字节) → -5");

            byte[] memSrc = (byte[])orig.Clone();
            ShHuman mem;
            t.EqInt(0, ShHuman.LoadMem(memSrc, out mem), "LoadMem(有效数据) → 0");
            if (mem != null)
            {
                t.EqStr(string.Empty, mem.Path, "LoadMem 实例 Path 为空串");
                t.EqBytes(orig, mem.ToArray(), "LoadMem 后字节与输入相同");
                memSrc[mem.RecOff[0] + 0x05] ^= 0xFF;
                t.EqBytes(orig, mem.ToArray(), "LoadMem 内部持有副本：改输入不影响实例");
                t.EqInt(-1, mem.Write(), "无路径实例 Write → -1");
                string memBak;
                t.EqInt(-1, mem.Backup(out memBak), "无路径实例 Backup → -1");
                t.Check(memBak == null, "Backup 失败时 out 为 null");
            }

            // =============================================================== 11. SE 统计跟随最近一次加载
            // SeUsedCount/SeFirstSid/SeFirstClass 是静态的（旧实现是构建期常量表）：这里把「运行期缓存」
            // 的语义钉住 —— 每次成功加载都会重算，最后再加载原文件恢复。
            t.Section("se-state");
            int probeOff = ShHuman.Head + ShHuman.Rec; // 职业 0 第 0 条技能子项
            byte[] seMod = (byte[])orig.Clone();
            ByteUtil.SetU16(seMod, probeOff + 0x06, 90);
            int oldCount90 = ShHuman.SeUsedCount(90);

            ShHuman seMem;
            t.EqInt(0, ShHuman.LoadMem(seMod, out seMem), "SE 统计：加载变体数据 → 0");
            t.EqInt(oldCount90 + 1, ShHuman.SeUsedCount(90), "SE 统计随最近一次加载更新（+1）");
            t.EqInt(ByteUtil.U16(orig, probeOff), ShHuman.SeFirstSid(90), "SE 统计：新编号 firstSid = 该技能 sid");
            t.EqInt(0, ShHuman.SeFirstClass(90), "SE 统计：新编号 firstClass = 0（职业 0 第一条）");

            ShHuman seRestore;
            t.EqInt(0, ShHuman.Load(gameHuman, out seRestore), "SE 统计：重新加载原文件 → 0");
            t.EqInt(oldCount90, ShHuman.SeUsedCount(90), "重新加载原文件后 SE 统计恢复");
        }
    }
}
