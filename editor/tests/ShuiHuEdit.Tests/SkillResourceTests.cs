using System;
using System.IO;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.Tests
{
    /// <summary>
    /// 拓展资源数据层第一阶段自检：
    /// ① 原版 MAN 动作组基线 / EFFECT 特效号基线；
    /// ② ShMan 动作组枚举；
    /// ③ SkillResourceInventory 的原版 vs 新增分类。
    ///
    /// <para>测试游戏文件要求仍是原版或仅追加过资源：原版基线必须全部存在，
    /// 但允许新资源追加在原版之后。</para>
    /// </summary>
    public sealed class SkillResourceTests : ITestSuite
    {
        public string Name { get { return "skillres"; } }

        public void Run(TestRunner t)
        {
            RunBaseline(t);

            string manPath = Path.Combine(TestPaths.GameDataDir, "MAN.LIB");
            string effectPath = Path.Combine(TestPaths.GameDataDir, "EFFECT.LIB");
            if (!File.Exists(manPath) || !File.Exists(effectPath))
            {
                TestRunner.Info("SKIP skillres：缺游戏数据文件 MAN.LIB / EFFECT.LIB（目录 " +
                                TestPaths.GameDataDir + "）");
                return;
            }

            ShMan man = null;
            ShEffect effect = null;
            try
            {
                int rc = ShMan.Open(manPath, out man);
                t.EqInt(0, rc, "skillres：ShMan.Open 返回 0");
                if (rc != 0 || man == null) return;

                int erc = ShEffect.Open(effectPath, out effect);
                t.EqInt(0, erc, "skillres：ShEffect.Open 返回 0");
                if (erc != 0 || effect == null) return;

                t.Check(effect.Nb >= SkillResourceBaseline.OriginalEffectCount,
                        "EFFECT.LIB：至少包含原版 60 个特效槽位");

                RunGroupCounts(t, man);
                RunInventory(t, man, effect);
                RunSyntheticNewGroup(t, TestPaths.FreshWorkDir("skillres"), effect);
            }
            finally
            {
                if (man != null) man.Close();
                if (effect != null) effect.Close();
            }
        }

        private static void RunBaseline(TestRunner t)
        {
            t.Section("baseline");
            int[] counts = SkillResourceBaseline.GetOriginalAction0GroupCounts();
            t.EqInt(72, counts.Length, "原版 MAN 职业基线数量 = 72");
            t.EqInt(SkillResourceBaseline.OriginalManClassCount, counts.Length,
                    "OriginalManClassCount 与基线表长度一致");

            int sum = 0;
            for (int i = 0; i < counts.Length; i++) sum += counts[i];
            t.EqInt(209, sum, "原版 MAN 动作码 0 动作组总数 = 209");
            t.EqInt(SkillResourceBaseline.OriginalManAction0GroupTotal, sum,
                    "OriginalManAction0GroupTotal 与基线求和一致");
            t.EqInt(60, SkillResourceBaseline.OriginalEffectCount,
                    "原版 EFFECT 特效数 = 60");

            t.EqInt(7, SkillResourceBaseline.GetOriginalAction0GroupCount(0), "职业 0 原版动作组 = 7");
            t.EqInt(4, SkillResourceBaseline.GetOriginalAction0GroupCount(1), "职业 1 原版动作组 = 4");
            t.EqInt(0, SkillResourceBaseline.GetOriginalAction0GroupCount(6), "职业 6 原版无动作码 0 组");
            t.EqInt(5, SkillResourceBaseline.GetOriginalAction0GroupCount(71), "职业 71 原版动作组 = 5");
            t.EqInt(-1, SkillResourceBaseline.GetOriginalAction0GroupCount(-1), "职业 -1 返回 -1");
            t.EqInt(-1, SkillResourceBaseline.GetOriginalAction0GroupCount(72), "职业 72 返回 -1");

            counts[0] = 999;
            t.EqInt(7, SkillResourceBaseline.GetOriginalAction0GroupCount(0),
                    "基线副本被外部修改后不影响内置基线");

            t.Check(SkillResourceBaseline.IsOriginalAction0Group(0, 0), "职业 0 组 0 属原版");
            t.Check(SkillResourceBaseline.IsOriginalAction0Group(0, 6), "职业 0 组 6 属原版");
            t.Check(!SkillResourceBaseline.IsOriginalAction0Group(0, 7), "职业 0 组 7 是新增");
            t.Check(!SkillResourceBaseline.IsOriginalAction0Group(6, 0), "职业 6 的组 0 是新增");
            t.Check(SkillResourceBaseline.IsOriginalAction0Group(71, 4), "职业 71 组 4 属原版");
            t.Check(!SkillResourceBaseline.IsOriginalAction0Group(71, 5), "职业 71 组 5 是新增");
            t.Check(!SkillResourceBaseline.IsOriginalAction0Group(-1, 0), "职业 -1 不是原版组");
            t.Check(!SkillResourceBaseline.IsOriginalAction0Group(72, 0), "职业 72 不是原版组");

            t.Check(!SkillResourceBaseline.IsOriginalEffect(0), "特效号 0 不是原版特效");
            t.Check(SkillResourceBaseline.IsOriginalEffect(1), "特效号 1 属原版");
            t.Check(SkillResourceBaseline.IsOriginalEffect(60), "特效号 60 属原版");
            t.Check(!SkillResourceBaseline.IsOriginalEffect(61), "特效号 61 是新增");
        }

        private static void RunGroupCounts(TestRunner t, ShMan man)
        {
            t.Section("man-groups");
            int[] baseline = SkillResourceBaseline.GetOriginalAction0GroupCounts();

            int currentTotal = 0;
            int originalTotal = 0;
            bool coversBaseline = true;
            for (int cls = 0; cls < man.Na; cls++)
            {
                int count = man.ActionGroupCount(cls, 0);
                if (count < 0)
                {
                    t.Check(false, "MAN 动作组计数失败：class " + cls);
                    continue;
                }
                currentTotal += count;
                if (cls < baseline.Length)
                {
                    if (count < baseline[cls]) coversBaseline = false;
                    originalTotal += Math.Min(count, baseline[cls]);
                }
            }

            t.Check(coversBaseline, "当前 MAN 至少包含每个职业的原版动作码 0 组");
            t.EqInt(209, originalTotal, "当前文件可识别的原版动作组总数 = 209");
            t.Check(currentTotal >= 209, "当前 MAN 动作码 0 总组数不少于原版 209");
            t.EqInt(-1, man.ActionGroupCount(-1, 0), "MAN 动作组计数：职业 -1 返回 -1");
            t.EqInt(-1, man.ActionGroupCount(0, -1), "MAN 动作组计数：动作码 -1 返回 -1");
            t.EqInt(-1, man.ActionGroupCount(man.Na, 0), "MAN 动作组计数：职业越界返回 -1");
            t.Check(man.ActionGroupCount(0, 1) > 0, "MAN 动作组计数：动作码 1 可用");

            TestRunner.Info("skillres：MAN 动作码 0 当前 " + currentTotal + " 组（原版基线 209）");
        }

        private static void RunInventory(TestRunner t, ShMan man, ShEffect effect)
        {
            t.Section("inventory");
            SkillResourceInventory inv = SkillResourceInventory.Read(man, effect);
            t.Check(inv != null, "SkillResourceInventory.Read 返回对象");
            if (inv == null) return;

            int expectedActionGroups = 0;
            for (int cls = 0; cls < man.Na; cls++)
            {
                int count = man.ActionGroupCount(cls, 0);
                if (count > 0) expectedActionGroups += count;
            }

            t.EqInt(expectedActionGroups, inv.ActionGroups.Count,
                    "资源清单动作组数 = 当前 MAN 动作码 0 组数");
            t.EqInt(209, inv.OriginalActionGroups.Count,
                    "资源清单原版动作组数 = 209");

            int groupClassificationMismatches = 0;
            for (int i = 0; i < inv.ActionGroups.Count; i++)
            {
                ManActionGroupInfo g = inv.ActionGroups[i];
                bool expected = SkillResourceBaseline.IsOriginalAction0Group(g.ClassIndex, g.GroupIndex);
                if (g.ActionCode != 0) groupClassificationMismatches++;
                if (g.IsOriginal != expected) groupClassificationMismatches++;
            }
            t.EqInt(0, groupClassificationMismatches,
                    "每个 MAN 动作组的原版/新增标记与基线一致");

            int frameCountErrors = 0;
            for (int i = 0; i < inv.ActionGroups.Count; i++)
            {
                ManActionGroupInfo g = inv.ActionGroups[i];
                if (g.FacingFrameCounts == null || g.FacingFrameCounts.Count != 4 || g.MinFrameCount <= 0)
                    frameCountErrors++;
                else
                {
                    for (int face = 0; face < g.FacingFrameCounts.Count; face++)
                        if (g.FacingFrameCounts[face] <= 0) frameCountErrors++;
                }
            }
            t.EqInt(0, frameCountErrors, "每个 MAN 动作组带四朝向帧数且最短帧数 > 0");

            t.EqInt(effect.Nb, inv.Effects.Count, "资源清单特效数 = 当前 EFFECT 表B 项数");
            t.EqInt(60, inv.OriginalEffects.Count, "资源清单原版特效数 = 60");

            int effectClassificationMismatches = 0;
            for (int i = 0; i < inv.Effects.Count; i++)
            {
                EffectResourceInfo e = inv.Effects[i];
                if (e.IsOriginal != SkillResourceBaseline.IsOriginalEffect(e.EffectId))
                    effectClassificationMismatches++;
            }
            t.EqInt(0, effectClassificationMismatches,
                    "每个 EFFECT 编号的原版/新增标记与 1..60 基线一致");

            t.EqInt(1, inv.Effects[0].EffectId, "资源清单第一个特效编号 = 1");
            t.EqInt(effect.FrameCount(0), inv.Effects[0].FrameCount,
                    "资源清单特效 1 的帧数与 ShEffect 一致");
            TestRunner.Info("skillres：资源清单 动作组 " + inv.ActionGroups.Count +
                            "（原版 " + inv.OriginalActionGroups.Count + "），特效 " +
                            inv.Effects.Count + "（原版 " + inv.OriginalEffects.Count + "）");
        }

        /// <summary>
        /// 用合成 MAN 验证「基线之后追加的组」会被标为新增。文件只需要通过 ShMan.Open 的表结构校验，
        /// 不用于解码帧；实际资源追加工具的行为由后续资源写入测试覆盖。
        /// </summary>
        private static void RunSyntheticNewGroup(TestRunner t, string workDir, ShEffect effect)
        {
            t.Section("synthetic-new-group");
            string path = Path.Combine(workDir, "MAN-newgroup.LIB");
            File.WriteAllBytes(path, BuildManWithEightAction0Groups());

            ShMan man = null;
            try
            {
                int rc = ShMan.Open(path, out man);
                t.EqInt(0, rc, "合成 MAN：ShMan.Open 返回 0");
                if (rc != 0 || man == null) return;

                t.EqInt(8, man.ActionGroupCount(0, 0), "合成 MAN：职业 0 有 8 个动作码 0 组");

                SkillResourceInventory inv = SkillResourceInventory.Read(man, effect);
                t.EqInt(8, inv.ActionGroups.Count, "合成 MAN：资源清单列出 8 个动作组");
                t.EqInt(7, inv.OriginalActionGroups.Count, "合成 MAN：其中原版基线组为 7 个");
                t.Check(!inv.ActionGroups[7].IsOriginal, "合成 MAN：第 8 组（序号 7）被标为新增");
                t.EqInt(7, inv.ActionGroups[7].GroupIndex, "合成 MAN：新增组序号为 7");
            }
            finally
            {
                if (man != null) man.Close();
            }
        }

        /// <summary>构造最小合法 MAN 头/两表：1 个职业、32 段 = 8 个动作码 0 组、1 个占位条目。</summary>
        private static byte[] BuildManWithEightAction0Groups()
        {
            const int fileSize = 1000;
            const int entryCount = 1;
            const int tableBCount = 32;
            const int tableACount = 1;
            int tableAOffset = fileSize - entryCount * 19 - (tableACount + tableBCount) * 8;
            var b = new byte[fileSize];
            b[0] = (byte)'L';
            b[1] = (byte)'I';
            b[2] = (byte)'B';
            b[3] = 0;
            b[4] = 1;
            PutU16(b, 5, entryCount);
            PutU16(b, 7, tableBCount);
            PutU16(b, 9, tableACount);
            PutU32(b, 0x0B, (uint)tableAOffset);

            PutU16(b, tableAOffset, 0);
            PutU16(b, tableAOffset + 2, tableBCount - 1);
            PutU16(b, tableAOffset + 4, tableBCount);
            PutU16(b, tableAOffset + 6, 0);

            int tableB = tableAOffset + 8;
            for (int g = 0; g < tableBCount; g++)
            {
                int off = tableB + g * 8;
                PutU16(b, off, 0);
                PutU16(b, off + 2, 0);
                PutU16(b, off + 4, 1);
                PutU16(b, off + 6, 0);
            }
            return b;
        }

        private static void PutU16(byte[] b, int offset, int value)
        {
            b[offset] = (byte)(value & 0xFF);
            b[offset + 1] = (byte)((value >> 8) & 0xFF);
        }

        private static void PutU32(byte[] b, int offset, uint value)
        {
            b[offset] = (byte)(value & 0xFF);
            b[offset + 1] = (byte)((value >> 8) & 0xFF);
            b[offset + 2] = (byte)((value >> 16) & 0xFF);
            b[offset + 3] = (byte)((value >> 24) & 0xFF);
        }
    }
}
