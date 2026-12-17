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

        /// <summary>字段详细释义（编辑器 tooltip 用；见 doc\editor\技能字段表.md）。</summary>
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
    /// 技能子项的可编辑字段表（14 个标量 + 4 段 × 3 项段表 = 26 项），技能树子窗与人物页共用。
    ///
    /// <para>刻意**不含**技能子项条数 <c>n</c>（记录 +0x2D）与记录 +0x2F 的 u32：那是文件布局 / 运行时指针，
    /// 增删条数会改变文件长度并破坏后续记录偏移，Core 也不提供写入口（草图 §5.7「隐藏技编辑边界」）。</para>
    /// </summary>
    public static class SkillFields
    {
        /// <summary>字段个数（26）。</summary>
        public const int Count = 29;

        /// <summary>前 14 项是标量字段，后 15 项是 5 段 × {触发帧, 倍率%, 方向}。</summary>
        public static readonly SkillFieldDef[] All = Build();

        /// <summary>段表在 <see cref="All"/> 里的起始下标。</summary>
        public const int SegmentStart = 14;

        /// <summary>特效号/SE 在 <see cref="All"/> 里的下标（基础页用原版特效选择一个原版值）。</summary>
        public const int EffectFieldIndex = 11;

        /// <summary>动作块在 <see cref="All"/> 里的下标（基础页用原版动作组选择一个原版值）。</summary>
        public const int ActionFieldIndex = 13;

        private static SkillFieldDef[] Build()
        {
            var list = new List<SkillFieldDef>();

            Add(list, "技能号", 0, 65535,
                delegate(ShHuman h, int c, int i) { return h.SkillSid(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillSid(c, i, v); }, "技能名表索引（+0x00 u16）。原版用它从 EXE 字符串表取技能名/特效名；改 SID 会连带换名字，不改其它数据。");
            Add(list, "类别", 0, 11,
                delegate(ShHuman h, int c, int i) { return h.SkillCat(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillCat(c, i, v); }, "技能类别（+0x02 u8，0–11）。一个字节四用：范围图案（0/5/6→直线；1→扇形/宝塔；2/3/4/7/8/9/11→菱形环；10→两点）、技能性质（8=回气；9/11=回血；其余=攻击）、施放音效、AI 是否使用。");
            Add(list, "学习等级", 1, 30,
                delegate(ShHuman h, int c, int i) { return h.SkillLevel(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillLevel(c, i, v); }, "学习等级（+0x11 u8，1–30）。角色达到该等级才解锁/显示这个技能。");
            Add(list, "隐藏技", 0, 1,
                delegate(ShHuman h, int c, int i) { return h.SkillHidden(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillHidden(c, i, v); }, "隐藏技标志（+0x05 u8，0/1）。1 = 隐藏技（需秘籍或剧情条件习得），普通列表里不显示。");
            Add(list, "气力消耗", 0, 999,
                delegate(ShHuman h, int c, int i) { return h.SkillCost(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillCost(c, i, v); }, "气力消耗（+0x12 u16）。施放该技能时扣除的气力值。");
            Add(list, "威力", -32768, 32767,
                delegate(ShHuman h, int c, int i) { return h.SkillPower(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillPower(c, i, v); }, "威力（+0x08 s16）。伤害公式的技能加成：普通伤害 = 攻击 − 防御 + 威力；暴击 = (攻击 + 威力) × 2 − 防御。");
            Add(list, "命中", -999, 999,
                delegate(ShHuman h, int c, int i) { return h.SkillHit(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillHit(c, i, v); }, "命中修正（+0x14 s16，可为负）。命中判定加成：命中率 ≈ 自身命中 − 敌敏捷/2 + 本值，同向 ×1.5、异向 ×1.3 修正。");
            Add(list, "暴击", 0, 999,
                delegate(ShHuman h, int c, int i) { return h.SkillCrit(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillCrit(c, i, v); }, "暴击修正（+0x16 u16）。暴击率加成：暴击判定 rand%100 < (必杀 + 本值)/2。");
            Add(list, "射程", 0, 99,
                delegate(ShHuman h, int c, int i) { return h.SkillReach(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillReach(c, i, v); }, "射程（+0x0D u8，格）。可选目标格的最大距离。判定照原版 FUN_0041E410：只能选「同行或同列」的格子（斜向不可选），距离 = |dx|+|dy| ≤ 本值；0 = 自身/辅助技（只能选自己那格）。所以可选格在格坐标里是十字形（投影后像 X）。");
            Add(list, "最小射程", 0, 99,
                delegate(ShHuman h, int c, int i) { return h.SkillMinReach(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillMinReach(c, i, v); }, "最小射程（+0x0C u8，格）。可选目标格的最小距离（同样只统计同行/同列，见「射程」）；通常为 1（不能选自己）。");
            Add(list, "范围半径", 0, 99,
                delegate(ShHuman h, int c, int i) { return h.SkillRange(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillRange(c, i, v); }, "范围半径（+0x10 u8）＝母特效最大扩张步数 R，不是“半径几格”。释放时每帧 step+1，仅 step<R 时生成子特效（实际 step=1..R−1），目标格本身不生成；铺开形状由“类别”决定：直线 / 扇形（宝塔，如万夫莫敌 R=7 → 24 格）/ 菱形环（如回风返火 → 84 格）。仅“特效号/SE≠0”时有效；R≤1 时不生成任何范围格（单体技，如隔山打虎）。");
            Add(list, "特效号/SE", 0, 999,
                delegate(ShHuman h, int c, int i) { return h.SkillAoe(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillAoe(c, i, v); }, "特效号/SE（+0x06 u16）＝EFFECT.LIB 的特效编号（播放帧号 = 值 − 1；0 = 无特效）。同值也是音效编号（Sound\\<值>.wav）。决定释放时播放的动画与声音。");
            Add(list, "附加状态%", 0, 100,
                delegate(ShHuman h, int c, int i) { return h.SkillStatus(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillStatus(c, i, v); }, "附加状态概率（+0x0A u8，0–100）。命中后给目标附加状态 1 的百分比概率；不是特效号。");
            Add(list, "动作块", 0, 255,
                delegate(ShHuman h, int c, int i) { return h.SkillAction(c, i); },
                delegate(ShHuman h, int c, int i, int v) { return h.SetSkillAction(c, i, v); }, "动作块（+0x03 u16）＝MAN.LIB 中“同动作码内第 k 组”技能动作，决定释放时人物的动作动画；原版多数职业的块 0/1 美术可能重复。");

            // 5 段 × {触发帧, 倍率%, 方向}（Core 支持 seg 0..4，第 5 段数据恒 0）
            for (int seg = 0; seg < 5; seg++)
            {
                int s = seg;
                string prefix = "段" + (seg + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + " ";
                Add(list, prefix + "触发帧", 0, 9999,
                    delegate(ShHuman h, int c, int i) { return h.SkillSeg(c, i, s, 0); },
                    delegate(ShHuman h, int c, int i, int v) { return h.SetSkillSeg(c, i, s, 0, v); }, "段表·触发帧（+0x1C 起每段 6 B 的第 1 项）。动画播放到该帧时结算这一段的伤害。");
                Add(list, prefix + "倍率%", 0, 9999,
                    delegate(ShHuman h, int c, int i) { return h.SkillSeg(c, i, s, 1); },
                    delegate(ShHuman h, int c, int i, int v) { return h.SetSkillSeg(c, i, s, 1, v); }, "段表·倍率%（第 2 项）。该段伤害 = 基础伤害 × 倍率 / 100；每段独立重掷命中/暴击。");
                Add(list, prefix + "方向", 0, 3,
                    delegate(ShHuman h, int c, int i) { return h.SkillSeg(c, i, s, 2); },
                    delegate(ShHuman h, int c, int i, int v) { return h.SetSkillSeg(c, i, s, 2, v); }, "段表·方向增量（第 3 项，0–3）。该段动画相对施法方向的朝向偏移。");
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
