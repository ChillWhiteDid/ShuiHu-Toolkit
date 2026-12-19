using System;
using System.Collections.Generic;

namespace ShuiHuEdit.Core
{
    /// <summary>阶段链仿真输入：一个阶段的特效号、可用帧数与命中帧。</summary>
    public sealed class EffectStageInfo
    {
        public EffectStageInfo()
        {
            Hit = -1;
        }

        public EffectStageInfo(int effectId, int frameCount, int hit)
        {
            EffectId = effectId;
            FrameCount = frameCount;
            Hit = hit;
        }

        public int EffectId { get; set; }
        public int FrameCount { get; set; }
        public int Hit { get; set; }
    }

    /// <summary>阶段链里一个可视阶段：[StartFrame, EndFrame) 内逐帧显示。</summary>
    public sealed class EffectStageChainStep
    {
        /// <summary>0 = 阶段 0，1 = 阶段 1，2 = 阶段 2。</summary>
        public int Stage { get; internal set; }
        public int EffectId { get; internal set; }
        public int StartFrame { get; internal set; }
        public int EndFrame { get; internal set; }
        /// <summary>本阶段命中帧相对链起点的偏移；不可达为 -1。</summary>
        public int HitFrame { get; internal set; }
    }

    /// <summary>
    /// 仿真的阶段切换计划。帧号均相对“这个特效格开始播放”的 tick；
    /// 调用方再叠加每格的扩张延迟。
    /// </summary>
    public sealed class EffectStageChainPlan
    {
        public EffectStageChainPlan()
        {
            Steps = new List<EffectStageChainStep>();
            SettlementFrame = -1;
            SettlementStage = -1;
        }

        public IList<EffectStageChainStep> Steps { get; internal set; }
        public int EndFrame { get; internal set; }

        /// <summary>最终结算发生的帧；没有可到达的命中帧时为 -1。</summary>
        public int SettlementFrame { get; internal set; }

        /// <summary>触发结算时正在显示的阶段（0/1/2）；无结算为 -1。</summary>
        public int SettlementStage { get; internal set; }

        /// <summary>阶段 1 → 阶段 2（以及跳过阶段 1 时阶段 0 → 阶段 2）的目标条件是否假定成立。</summary>
        public bool TargetAvailable { get; internal set; }
    }

    /// <summary>
    /// 原版 <c>FUN_004041E0</c> 阶段状态机的最小预览模型：
    /// 阶段 0 命中 → 若阶段 1 存在则切到阶段 1（不检查目标）；
    /// 阶段 1 / 阶段 0 跳过阶段 1 后命中 → 若阶段 2 存在且当前格有合法目标则切到阶段 2，
    /// 否则在该命中帧结算；阶段 2 命中时结算。
    /// 因此阶段 2 可生成时最终结算只在阶段 2；阶段 2 不可生成时，
    /// 原版状态机在当前阶段命中处收尾（与 <c>FUN_004041E0</c> 的 act+0x45 状态机一致）。
    ///
    /// <para>预览没有战场单位，目标条件由调用方以 <c>targetAvailable</c> 假定；
    /// 阶段特效缺少可解码帧时按“不可用”处理。</para>
    /// </summary>
    public static class EffectStageChainPlanner
    {
        public static EffectStageChainPlan Build(EffectStageInfo stage0, EffectStageInfo stage1,
                                                 EffectStageInfo stage2, bool targetAvailable)
        {
            var plan = new EffectStageChainPlan { TargetAvailable = targetAvailable };
            EffectStageInfo[] info =
            {
                stage0 ?? new EffectStageInfo(),
                stage1 ?? new EffectStageInfo(),
                stage2 ?? new EffectStageInfo()
            };
            if (!Usable(info[0])) return plan;

            int current = 0;
            int start = 0;
            while (true)
            {
                EffectStageInfo cur = info[current];
                int frames = cur.FrameCount;
                int hit = cur.Hit;
                bool hitOk = frames > 0 && hit >= 0 && hit < frames;
                int childStage = -1;
                bool settle = false;

                if (current == 0)
                {
                    if (Usable(info[1]))
                    {
                        if (hitOk) childStage = 1;
                    }
                    else if (Usable(info[2]))
                    {
                        if (hitOk && targetAvailable) childStage = 2;
                        else if (hitOk) settle = true;
                    }
                    else if (hitOk)
                    {
                        settle = true;
                    }
                }
                else if (current == 1)
                {
                    if (Usable(info[2]))
                    {
                        if (hitOk && targetAvailable) childStage = 2;
                        else if (hitOk) settle = true;
                    }
                    else if (hitOk)
                    {
                        settle = true;
                    }
                }
                else if (hitOk)
                {
                    settle = true;
                }

                if (childStage >= 0)
                {
                    plan.Steps.Add(new EffectStageChainStep
                    {
                        Stage = current,
                        EffectId = cur.EffectId,
                        StartFrame = start,
                        EndFrame = start + hit,
                        HitFrame = start + hit
                    });
                    start += hit;
                    current = childStage;
                    continue;
                }

                plan.Steps.Add(new EffectStageChainStep
                {
                    Stage = current,
                    EffectId = cur.EffectId,
                    StartFrame = start,
                    EndFrame = start + frames,
                    HitFrame = hitOk ? start + hit : -1
                });
                if (settle)
                {
                    plan.SettlementFrame = start + hit;
                    plan.SettlementStage = current;
                }
                break;
            }

            if (plan.Steps.Count > 0)
                plan.EndFrame = plan.Steps[plan.Steps.Count - 1].EndFrame;
            return plan;
        }

        public static bool Usable(EffectStageInfo info)
        {
            return info != null && info.EffectId > 0 && info.FrameCount > 0;
        }
    }
}
