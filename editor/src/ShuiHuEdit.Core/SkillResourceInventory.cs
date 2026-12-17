using System;
using System.Collections.Generic;

namespace ShuiHuEdit.Core
{
    /// <summary>
    /// 从已打开的 MAN / EFFECT 读取「技能可用资源」清单，并用
    /// <see cref="SkillResourceBaseline"/> 标记原版/新增。
    ///
    /// <para>只读快照：不保留文件句柄；调用方可随后关闭 <see cref="ShMan"/>/<see cref="ShEffect"/>。
    /// 当前技能动作只枚举 MAN 动作码 0 的动作组（技能 +0x03 的组序号 k），不是 MAN 的所有动作码。
    /// 原版/新增按基线序号判断：原版之后的组/特效号视为编辑器追加或外部追加资源。</para>
    /// </summary>
    public sealed class SkillResourceInventory
    {
        private readonly List<ManActionGroupInfo> _actionGroups;
        private readonly List<ManActionGroupInfo> _originalActionGroups;
        private readonly List<EffectResourceInfo> _effects;
        private readonly List<EffectResourceInfo> _originalEffects;

        private SkillResourceInventory(
            List<ManActionGroupInfo> actionGroups,
            List<ManActionGroupInfo> originalActionGroups,
            List<EffectResourceInfo> effects,
            List<EffectResourceInfo> originalEffects)
        {
            _actionGroups = actionGroups;
            _originalActionGroups = originalActionGroups;
            _effects = effects;
            _originalEffects = originalEffects;
        }

        /// <summary>当前 MAN 中所有动作码 0 的动作组（含新增）。</summary>
        public IReadOnlyList<ManActionGroupInfo> ActionGroups { get { return _actionGroups; } }

        /// <summary>其中落在原版基线内的动作组（基础修改页资源选择器的候选）。</summary>
        public IReadOnlyList<ManActionGroupInfo> OriginalActionGroups { get { return _originalActionGroups; } }

        /// <summary>当前 EFFECT.LIB 中所有特效编号（1 基，含新增）。</summary>
        public IReadOnlyList<EffectResourceInfo> Effects { get { return _effects; } }

        /// <summary>其中原版 1..60 特效（基础修改页资源选择器的候选）。</summary>
        public IReadOnlyList<EffectResourceInfo> OriginalEffects { get { return _originalEffects; } }

        /// <summary>
        /// 读取资源清单。需要调用方以只读方式打开 <paramref name="man"/> 与
        /// <paramref name="effect"/>；不会关闭它们。
        /// </summary>
        /// <exception cref="ArgumentNullException">任一库为 null。</exception>
        /// <exception cref="InvalidOperationException">MAN/EFFECT 未打开/为空，或动作组读取失败。</exception>
        public static SkillResourceInventory Read(ShMan man, ShEffect effect)
        {
            if (man == null) throw new ArgumentNullException("man");
            if (effect == null) throw new ArgumentNullException("effect");
            if (man.Na <= 0 || man.Nb <= 0 || man.Count <= 0)
                throw new InvalidOperationException("MAN.LIB 未打开或表为空");
            if (effect.Nb <= 0)
                throw new InvalidOperationException("EFFECT.LIB 未打开或表为空");

            var actionGroups = new List<ManActionGroupInfo>();
            var originalActionGroups = new List<ManActionGroupInfo>();
            for (int cls = 0; cls < man.Na; cls++)
            {
                int count = man.ActionGroupCount(cls, 0);
                if (count < 0)
                    throw new InvalidOperationException("MAN.LIB 动作组读取失败：class " + cls);

                for (int k = 0; k < count; k++)
                {
                    bool isOriginal = SkillResourceBaseline.IsOriginalAction0Group(cls, k);
                    var info = new ManActionGroupInfo(cls, 0, k, isOriginal);
                    actionGroups.Add(info);
                    if (isOriginal) originalActionGroups.Add(info);
                }
            }

            var effects = new List<EffectResourceInfo>();
            var originalEffects = new List<EffectResourceInfo>();
            for (int effectId = 1; effectId <= effect.Nb; effectId++)
            {
                bool isOriginal = SkillResourceBaseline.IsOriginalEffect(effectId);
                var info = new EffectResourceInfo(effectId, effect.FrameCount(effectId - 1), isOriginal);
                effects.Add(info);
                if (isOriginal) originalEffects.Add(info);
            }

            return new SkillResourceInventory(actionGroups, originalActionGroups, effects, originalEffects);
        }
    }

    /// <summary>一个 MAN 动作组（4 个朝向段）的只读描述。</summary>
    public sealed class ManActionGroupInfo
    {
        internal ManActionGroupInfo(int classIndex, int actionCode, int groupIndex, bool isOriginal)
        {
            ClassIndex = classIndex;
            ActionCode = actionCode;
            GroupIndex = groupIndex;
            IsOriginal = isOriginal;
        }

        /// <summary>职业（= MAN 表A 下标 / 形象类）。</summary>
        public int ClassIndex { get; private set; }

        /// <summary>动作码；技能动作组当前固定为 0。</summary>
        public int ActionCode { get; private set; }

        /// <summary>同动作码内的组序号 k（技能记录 +0x03 的值）。</summary>
        public int GroupIndex { get; private set; }

        /// <summary>是否落在原版 MAN 基线内。</summary>
        public bool IsOriginal { get; private set; }
    }

    /// <summary>一个 EFFECT 特效编号的只读描述。</summary>
    public sealed class EffectResourceInfo
    {
        internal EffectResourceInfo(int effectId, int frameCount, bool isOriginal)
        {
            EffectId = effectId;
            FrameCount = frameCount;
            IsOriginal = isOriginal;
        }

        /// <summary>特效号（1 基；= 技能 +0x06 / 每段 fx 的值）。</summary>
        public int EffectId { get; private set; }

        /// <summary>该特效的帧数；0 表示当前资源表里的区间无效或为空。</summary>
        public int FrameCount { get; private set; }

        /// <summary>是否落在原版 EFFECT 基线（1..60）内。</summary>
        public bool IsOriginal { get; private set; }
    }
}
