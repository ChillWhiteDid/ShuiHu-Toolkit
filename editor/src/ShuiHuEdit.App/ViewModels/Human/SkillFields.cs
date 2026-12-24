using System;
using System.Collections.Generic;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.ViewModels.Human
{
    /// <summary>
    /// 58 B 技能子项的一个可编辑字段定义：中文标签 + 允许范围 + Core 读写委托。
    ///
    /// <para>委托直接指向 <see cref="ShHuman"/> 的公开访问器，因此**界面校验与 Core 校验不会出现两套口径**：
    /// 范围写成 Core 允许的范围，写失败（返回非 0）由 <see cref="FieldEditor"/> 负责还原显示值。</para>
    ///
    /// <para>字段偏移与语义见 <c>ShuiHuEdit.Core.Human.cs</c> 的类注释（技能子项 +0x00..+0x3A）；
    /// 段表 = +0x1C 起 5 段 × 6 B，Core 支持 seg 0..4（第 5 段在原版数据里恒 0）。</para>
    /// </summary>
    public sealed class SkillFieldDef
    {
        /// <summary>字段中文标签。</summary>
        public string Label { get; set; }

        /// <summary>字段功能说明（基础页说明条正文/逐段表 tooltip 用）；偏移、类型、公式等见 doc\editor\技能字段表.md。</summary>
        public string Tooltip { get; set; }

        /// <summary>允许下限（含）。</summary>
        public int Min { get; set; }

        /// <summary>允许上限（含）。</summary>
        public int Max { get; set; }

        /// <summary>读取：<c>(human, cls, i) =&gt; value</c>。</summary>
        public Func<ShHuman, int, int, int> Get { get; set; }

        /// <summary>写入：<c>(human, cls, i, v) =&gt; Core 返回码（0 = 成功）</c>。</summary>
        public Func<ShHuman, int, int, int, int> Set { get; set; }
    }

    /// <summary>
    /// 技能子项的可编辑字段表（16 个标量 + 5 段 × 3 项段表 = 31 项），技能树子窗与人物页共用。
    ///
    /// <para>刻意**不含**技能子项条数 <c>n</c>（记录 +0x2D）与记录 +0x2F 的 u32：那是文件布局 / 运行时指针，
    /// 增删条数会改变文件长度并破坏后续记录偏移，Core 也不提供写入口（草图 §5.7「隐藏技编辑边界」）。</para>
    /// </summary>
    public static class SkillFields
    {
        /// <summary>字段个数（31）。</summary>
        public const int Count = 31;

        /// <summary>前 16 项是标量字段，后 15 项是 5 段 × {触发帧, 倍率%, 方向}。</summary>
        public static readonly SkillFieldDef[] All = Build();

        /// <summary>段表在 <see cref="All"/> 里的起始下标。</summary>
        public const int SegmentStart = 16;

        /// <summary>技能号在 <see cref="All"/> 里的下标（基础页只读，由整条技能载入一起更换）。</summary>
        public const int SidFieldIndex = 0;

        /// <summary>类别在 <see cref="All"/> 里的下标（基础页用 0..11 的带标签下拉选择）。</summary>
        public const int CategoryFieldIndex = 1;

        /// <summary>威力在 <see cref="All"/> 里的下标（攻击技加伤害；回复技是回复量除数）。</summary>
        public const int PowerFieldIndex = 5;

        /// <summary>暴击修正在 <see cref="All"/> 里的下标（与角色必杀相加后除以 2）。</summary>
        public const int CritFieldIndex = 7;

        /// <summary>附加状态%在 <see cref="All"/> 里的下标（只对应状态 1）。</summary>
        public const int StatusFieldIndex = 12;

        /// <summary>射程在 <see cref="All"/> 里的下标。</summary>
        public const int ReachFieldIndex = 8;

        /// <summary>范围半径在 <see cref="All"/> 里的下标。</summary>
        public const int RangeFieldIndex = 10;

        /// <summary>特效号/SE 在 <see cref="All"/> 里的下标（基础页用原版特效选择一个原版值）。</summary>
        public const int EffectFieldIndex = 11;

        /// <summary>动作块在 <see cref="All"/> 里的下标（基础页用原版动作组选择一个原版值）。</summary>
        public const int ActionFieldIndex = 13;

        /// <summary>阶段 1 特效在 <see cref="All"/> 里的下标（基础页用原版特效选择一个原版值）。</summary>
        public const int Stage1EffectFieldIndex = 14;

        /// <summary>阶段 2 特效在 <see cref="All"/> 里的下标（基础页用原版特效选择一个原版值）。</summary>
        public const int Stage2EffectFieldIndex = 15;

        private static SkillFieldDef[] Build()
        {
            var list = new List<SkillFieldDef>();

            Add(list, "技能号", 0, 65535,
                delegate(ShHuman h, int c, int i) { return h.SkillSid(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillSid(c, i, v); }, "技能号：由整条技能决定，不能单独修改；用右侧「加载整条技能…」选择来源并预览后，技能号会和其它字段一起更换。");
            Add(list, "类别", 0, 11,
                delegate(ShHuman h, int c, int i) { return h.SkillCat(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillCat(c, i, v); }, "技能类别：决定范围图案、技能性质（攻击 / 气力回复 / 体力回复）、回复触发时机（动作结束 / 段表触发）、施放音效和 AI 是否使用。聚焦后可用滚轮切换。");
            Add(list, "学习等级", 1, 30,
                delegate(ShHuman h, int c, int i) { return h.SkillLevel(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillLevel(c, i, v); }, "学习等级：角色达到该等级后解锁并显示此技能。");
            Add(list, "隐藏技", 0, 1,
                delegate(ShHuman h, int c, int i) { return h.SkillHidden(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillHidden(c, i, v); }, "隐藏技：1 = 需秘籍或剧情条件习得的隐藏技（普通列表不显示）；0 = 普通技。");
            Add(list, "气力消耗", 0, 999,
                delegate(ShHuman h, int c, int i) { return h.SkillCost(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillCost(c, i, v); }, "气力消耗：施放技能时扣除的气力值。");
            Add(list, "威力", -32768, 32767,
                delegate(ShHuman h, int c, int i) { return h.SkillPower(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillPower(c, i, v); },
                SkillFieldGuide.PowerTooltip);
            Add(list, "命中", -999, 999,
                delegate(ShHuman h, int c, int i) { return h.SkillHit(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillHit(c, i, v); }, "命中修正：技能命中率的增减值（可为负）。");
            Add(list, "暴击", 0, 999,
                delegate(ShHuman h, int c, int i) { return h.SkillCrit(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillCrit(c, i, v); },
                SkillFieldGuide.CritTooltip);
            Add(list, "射程", 0, 99,
                delegate(ShHuman h, int c, int i) { return h.SkillReach(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillReach(c, i, v); }, "射程：可选目标的最大距离（格）。只能选择与施法者同行或同列的目标；0 = 自身/辅助技，只能选择自己的格子。");
            Add(list, "最小射程", 0, 99,
                delegate(ShHuman h, int c, int i) { return h.SkillMinReach(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillMinReach(c, i, v); }, "最小射程：可选目标的最小距离（格），通常为 1（不能选自己）；和射程一样只统计同行或同列。");
            Add(list, "范围半径", 0, 99,
                delegate(ShHuman h, int c, int i) { return h.SkillRange(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillRange(c, i, v); }, "范围半径：控制范围效果的扩张距离，数值越大范围越大；需要设置特效号才会生效，0 或 1 不产生范围格（单体技）；图案 4 的推进长度由施法者到目标的距离决定。");
            Add(list, "特效号/SE", 0, 999,
                delegate(ShHuman h, int c, int i) { return h.SkillAoe(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillAoe(c, i, v); }, "特效号：决定释放技能时播放的特效和音效；0 = 无特效（只播放人物动作）。");
            Add(list, "附加状态%", 0, 100,
                delegate(ShHuman h, int c, int i) { return h.SkillStatus(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillStatus(c, i, v); },
                SkillFieldGuide.StatusTooltip);
            Add(list, "动作块", 0, 255,
                delegate(ShHuman h, int c, int i) { return h.SkillAction(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillAction(c, i, v); }, "动作块：选择释放技能时人物的动作动画。");
            Add(list, "阶段1特效", 0, 999,
                delegate(ShHuman h, int c, int i) { return h.SkillStage1Effect(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillStage1Effect(c, i, v); },
                "阶段1特效：主特效命中后追加的第二段特效；0 = 该阶段不追加。基础页改原版记录，拓展页的覆盖优先。");
            Add(list, "阶段2特效", 0, 999,
                delegate(ShHuman h, int c, int i) { return h.SkillStage2Effect(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillStage2Effect(c, i, v); },
                "阶段2特效：阶段1（阶段1为0时为主特效）命中且当前格有合法目标时追加的最终阶段特效；0 = 该阶段不追加。基础页改原版记录，拓展页的覆盖优先。");

            // 5 段 × {触发帧, 倍率%, 方向}（Core 支持 seg 0..4，第 5 段数据恒 0）
            for (int seg = 0; seg < 5; seg++)
            {
                int s = seg;
                string prefix = "段" + (seg + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + " ";
                Add(list, prefix + "触发帧", 0, 9999,
                    delegate(ShHuman h, int c, int i) { return h.SkillSeg(c, i, s, 0); },
                    delegate(ShHuman h, int c, int i, int v) { return h.SetSkillSeg(c, i, s, 0, v); }, "触发帧：相对动作首帧的帧偏移；0 = 不触发（会卡住后续段），可用范围见段表上方提示，须按段递增。");
                Add(list, prefix + "倍率%", 0, 9999,
                    delegate(ShHuman h, int c, int i) { return h.SkillSeg(c, i, s, 1); },
                    delegate(ShHuman h, int c, int i, int v) { return h.SetSkillSeg(c, i, s, 1, v); }, "倍率%：本段伤害按该百分比计算（100 = 100%）；每段独立判定命中与暴击；倍率为 0 时不结算伤害，但仍推进段号。");
                Add(list, prefix + "方向", 0, 3,
                    delegate(ShHuman h, int c, int i) { return h.SkillSeg(c, i, s, 2); },
                    delegate(ShHuman h, int c, int i, int v) { return h.SetSkillSeg(c, i, s, 2, v); }, "方向：0 = 当前瞄准格；1/2/3 = 相对当前朝向的左转90°/正后方/右转90°相邻格；仅单体目标分支生效。");
            }

            return list.ToArray();
        }

        private static void Add(List<SkillFieldDef> list, string label, int min, int max,
                                Func<ShHuman, int, int, int> get, Func<ShHuman, int, int, int, int> set,
                                string tooltip = null)
        {
            list.Add(new SkillFieldDef { Label = label, Min = min, Max = max, Get = get, Set = set, Tooltip = tooltip });
        }
    }
}
