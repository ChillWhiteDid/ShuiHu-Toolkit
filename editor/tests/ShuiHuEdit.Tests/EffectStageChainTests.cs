using System;
using System.IO;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.Tests
{
    /// <summary>阶段链预览的基础数据：原版命中表读取与阶段状态机计划。</summary>
    public sealed class EffectStageChainTests : ITestSuite
    {
        public string Name { get { return "effectchain"; } }

        public void Run(TestRunner t)
        {
            HitTable(t);
            Planner(t);
        }

        private static void HitTable(TestRunner t)
        {
            string exe = Path.Combine(TestPaths.GameDir, "ShuiHu.exe");
            if (!File.Exists(exe))
            {
                TestRunner.Info("SKIP 原版命中表：缺 " + exe);
                return;
            }

            int[] hits = EffectHitTable.LoadOriginal(exe);
            t.EqInt(EffectHitTable.MaxEffectId + 1, hits.Length, "命中表：数组覆盖 0..255 且按特效号索引");
            t.EqInt(3, hits[9], "命中表：特效 9 hit=3");
            t.EqInt(6, hits[14], "命中表：特效 14 hit=6");
            t.EqInt(9, hits[16], "命中表：特效 16 hit=9");
            t.EqInt(4, hits[25], "命中表：特效 25 hit=4");
            t.EqInt(3, hits[39], "命中表：特效 39 hit=3");
            t.EqInt(3, hits[43], "命中表：特效 43 hit=3");
            t.EqInt(41, hits[45], "命中表：特效 45 hit=41");
            t.EqInt(EffectHitTable.Unknown, hits[0], "命中表：0 号为未知");
            t.EqInt(EffectHitTable.Unknown, hits[61], "命中表：未加载拓展包时 61 为未知");

            var pack = new EffectExtensionPack();
            pack.Effects.Add(new ExtensionEffect { EffectId = 61, Hit = 9 });
            EffectHitTable.ApplyExtensionPack(hits, pack);
            t.EqInt(9, hits[61], "命中表：拓展包 hit 覆盖进合并表");
        }

        private static void Planner(TestRunner t)
        {
            // 无阶段字段：主特效 hit 处结算，但仍播完本阶段帧。
            EffectStageChainPlan p = EffectStageChainPlanner.Build(
                new EffectStageInfo(25, 14, 4), null, null, false);
            t.EqInt(1, p.Steps.Count, "阶段链：仅主特效时 1 步");
            t.EqInt(4, p.SettlementFrame, "阶段链：无阶段字段时在主特效 hit 结算");
            t.EqInt(0, p.SettlementStage, "阶段链：无阶段字段时结算于阶段 0");
            t.EqInt(14, p.EndFrame, "阶段链：无阶段字段时显示完整主特效帧");

            // 25(14,4) → 9(29,3)，无阶段 2。
            p = EffectStageChainPlanner.Build(
                new EffectStageInfo(25, 14, 4), new EffectStageInfo(9, 29, 3), null, true);
            t.EqInt(2, p.Steps.Count, "阶段链：0→1 两步");
            t.EqInt(4, p.Steps[0].EndFrame, "阶段链：阶段 0 在 hit=4 切换");
            t.EqInt(1, p.Steps[1].Stage, "阶段链：第二步是阶段 1");
            t.EqInt(4, p.Steps[1].StartFrame, "阶段链：阶段 1 从阶段 0 hit 帧开始");
            t.EqInt(7, p.SettlementFrame, "阶段链：阶段 1 hit=3 时结算");
            t.EqInt(1, p.SettlementStage, "阶段链：结算落在阶段 1");
            t.EqInt(33, p.EndFrame, "阶段链：显示完阶段 1 帧");

            // 25 → 9 → 43，假定有合法目标。
            p = EffectStageChainPlanner.Build(
                new EffectStageInfo(25, 14, 4), new EffectStageInfo(9, 29, 3),
                new EffectStageInfo(43, 9, 3), true);
            t.EqInt(3, p.Steps.Count, "阶段链：0→1→2 三步");
            t.EqInt(2, p.Steps[2].Stage, "阶段链：第三步是阶段 2");
            t.EqInt(7, p.Steps[2].StartFrame, "阶段链：阶段 2 从阶段 1 hit 帧开始");
            t.EqInt(10, p.SettlementFrame, "阶段链：阶段 2 hit=3 时最终结算");
            t.EqInt(2, p.SettlementStage, "阶段链：结算落在阶段 2");
            t.EqInt(16, p.EndFrame, "阶段链：阶段 2 播完");

            // 同样的链，但假定无合法目标：阶段 1 不生成阶段 2，在阶段 1 命中时结算。
            p = EffectStageChainPlanner.Build(
                new EffectStageInfo(25, 14, 4), new EffectStageInfo(9, 29, 3),
                new EffectStageInfo(43, 9, 3), false);
            t.EqInt(2, p.Steps.Count, "阶段链：无目标时不生成阶段 2");
            t.EqInt(7, p.SettlementFrame, "阶段链：无目标时在阶段 1 hit 处结算");
            t.EqInt(1, p.SettlementStage, "阶段链：无目标时结算落在阶段 1");
            t.EqInt(33, p.EndFrame, "阶段链：无目标时阶段 1 播完");

            // 阶段 1 为 0，直接 45(57,41) → 39(12,3)。
            p = EffectStageChainPlanner.Build(
                new EffectStageInfo(45, 57, 41), null, new EffectStageInfo(39, 12, 3), true);
            t.EqInt(2, p.Steps.Count, "阶段链：跳过阶段 1 的两步");
            t.EqInt(41, p.Steps[1].StartFrame, "阶段链：阶段 2 从主特效 hit 帧开始");
            t.EqInt(44, p.SettlementFrame, "阶段链：跳过阶段 1 后阶段 2 hit=3 结算");
            t.EqInt(2, p.SettlementStage, "阶段链：跳过阶段 1 后结算落在阶段 2");
            t.EqInt(53, p.EndFrame, "阶段链：跳过阶段 1 后阶段 2 播完");

            p = EffectStageChainPlanner.Build(
                new EffectStageInfo(45, 57, 41), null, new EffectStageInfo(39, 12, 3), false);
            t.EqInt(1, p.Steps.Count, "阶段链：跳过阶段 1 且无目标时不生成阶段 2");
            t.EqInt(41, p.SettlementFrame, "阶段链：跳过阶段 1 且无目标时在主特效 hit 结算");
            t.EqInt(0, p.SettlementStage, "阶段链：跳过阶段 1 且无目标时结算落在阶段 0");
            t.EqInt(57, p.EndFrame, "阶段链：无目标时主特效播完");

            // 命中帧不可达：不切换、不结算，只播完当前阶段。
            p = EffectStageChainPlanner.Build(
                new EffectStageInfo(25, 14, 14), new EffectStageInfo(9, 29, 3), null, true);
            t.EqInt(1, p.Steps.Count, "阶段链：命中帧 == 帧数时不可达，不切换阶段");
            t.EqInt(-1, p.SettlementFrame, "阶段链：命中不可达时不结算");
            t.EqInt(14, p.EndFrame, "阶段链：命中不可达时播完当前帧数");

            p = EffectStageChainPlanner.Build(
                new EffectStageInfo(25, 14, 4), new EffectStageInfo(9, 29, 29), null, true);
            t.EqInt(2, p.Steps.Count, "阶段链：阶段 1 命中不可达仍会切到阶段 1");
            t.EqInt(-1, p.SettlementFrame, "阶段链：阶段 1 命中不可达时不结算");
            t.EqInt(33, p.EndFrame, "阶段链：阶段 1 命中不可达时播完阶段 1");
        }
    }
}
