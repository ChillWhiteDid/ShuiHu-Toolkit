using System;
using System.Text;

namespace ShuiHuEdit.Core
{
    /// <summary>
    /// 技能树文本生成（对应旧 C 的 <c>tree.c\sh_build_tree_text</c>）。
    ///
    /// <para>数据来源：</para>
    /// <list type="bullet">
    ///   <item>职业技能表 = <see cref="ShHuman"/>（HUMAN.HUM，运行期解析）</item>
    ///   <item>技能名 = <see cref="NamesData.SkillName"/>（EXE 字符串表，D-T3 只嵌这一张表）</item>
    ///   <item>隐藏技状态 = 存档里该角色的技能标志数组，筛选出 HUMAN.HUM 隐藏标志对应的格（0=已领悟 1=未领悟）</item>
    /// </list>
    ///
    /// <para>技能标志数组长度为职业技能条数，隐藏技的位置由 HUMAN.HUM 每条技能的隐藏标志决定，
    /// 不一定在数组末尾（如楊志职业 14 的隐藏技在 7 条中的下标 1..3）。调用方须传入
    /// <see cref="ShSave.TryGetHiddenSkillFlags"/> 得到的隐藏技标志数组。</para>
    /// </summary>
    public static class SkillTree
    {
        /// <summary>技能条数上限（旧 <c>SH_MAX_SKILLS</c>）。</summary>
        public const int MaxSkills = 64;

        /// <summary>
        /// 生成某角色的技能树文本。行尾用 <c>\r\n</c>（与旧 CLI 输出一致）。
        /// </summary>
        /// <param name="u">存档里的角色（取 id / level）</param>
        /// <param name="human">职业技能表；为 null 时表示数据不可用（输出「没有技能数据」）</param>
        /// <param name="hiddenBits">按 HUMAN 隐藏技顺序取出的技能标志；null 表示读取失败</param>
        public static string Build(ShUnit u, ShHuman human, byte[] hiddenBits)
        {
            if (u == null) throw new ArgumentNullException(nameof(u));

            int cls = u.Id;
            int n = human == null ? 0 : human.SkillCount(cls);
            if (n > MaxSkills) n = MaxSkills;

            var sb = new StringBuilder(2048);
            string charName = NamesData.CharName(cls);

            sb.Append(charName).Append("（类型 id ").Append(cls).Append("）\r\n");
            sb.Append("职业技能表：记录 ").Append(cls).Append("，共 ").Append(n)
              .Append(" 条    当前等级 ").Append(u.F[(int)ShField.Level]).Append("\r\n");

            if (n == 0)
            {
                sb.Append("\r\n（该职业没有技能数据）\r\n");
                return sb.ToString();
            }

            int[] idx = SortedByLevel(human, cls, n);

            // ---- 普通必杀技 ----
            sb.Append("\r\n【普通必杀技】按学习等级排列\r\n");
            int shown = 0;
            for (int i = 0; i < n; i++)
            {
                int si = idx[i];
                if (human.SkillHidden(cls, si) != 0) continue;
                string note = si == 0 ? "   ←默认技，面板不显示" : string.Empty;
                sb.Append("  Lv ").Append(Pad2(human.SkillLevel(cls, si))).Append("   ")
                  .Append(NamesData.SkillName(human.SkillSid(cls, si))).Append(note).Append("\r\n");
                shown++;
            }
            if (shown == 0) sb.Append("  （无）\r\n");

            // ---- 隐藏必杀技 ----
            int hidN = human.SkillHiddenCount(cls);
            sb.Append("\r\n【隐藏必杀技】需「古武術祕笈」，该职业共 ").Append(hidN).Append(" 段\r\n");
            if (hidN == 0)
            {
                sb.Append("  （该职业没有隐藏技）\r\n");
                return sb.ToString();
            }

            for (int k = 0; k < hidN; k++)
            {
                int si = HiddenIndexOf(human, cls, k);
                if (si < 0) continue;
                string st;
                if (hiddenBits == null || k >= hiddenBits.Length) st = "状态未知";
                else st = (hiddenBits[k] == 0) ? "已领悟" : "未领悟";

                sb.Append("  Lv ").Append(Pad2(human.SkillLevel(cls, si))).Append("   ")
                  .Append(NamesData.SkillName(human.SkillSid(cls, si))).Append("    ")
                  .Append(st).Append("\r\n");
            }

            sb.Append("\r\n隐藏技标志：");
            if (hiddenBits == null)
            {
                sb.Append("（读取失败）\r\n");
                sb.Append("  缺少 HUMAN.HUM，或存档记录与技能表不匹配。\r\n");
            }
            else
            {
                int count = Math.Min(hidN, hiddenBits.Length);
                int first = -1;
                for (int k = 0; k < count; k++)
                {
                    if (hiddenBits[k] != 0 && first < 0) first = k;
                }
                if (first < 0)
                {
                    sb.Append("全 0（全部已领悟，共 ").Append(count).Append(" 格）\r\n");
                }
                else
                {
                    for (int k = first; k < count; k++)
                        sb.Append(hiddenBits[k]);
                    sb.Append("\r\n");
                }
                sb.Append("  每格对应上面一段（0=已领悟 1=未领悟）。\r\n");
                sb.Append("  「解锁隐藏技」会把它们全部清零，且不消耗道具。\r\n");
            }
            return sb.ToString();
        }

        /// <summary>按学习等级稳定排序技能下标（对应旧 <c>sort_by_level</c> 的插入排序）。</summary>
        private static int[] SortedByLevel(ShHuman human, int cls, int n)
        {
            int[] idx = new int[n];
            for (int i = 0; i < n; i++) idx[i] = i;
            for (int i = 1; i < n; i++)
            {
                int key = idx[i];
                int kl = human.SkillLevel(cls, key);
                int j = i - 1;
                while (j >= 0 && human.SkillLevel(cls, idx[j]) > kl)
                {
                    idx[j + 1] = idx[j];
                    j--;
                }
                idx[j + 1] = key;
            }
            return idx;
        }

        /// <summary>第 k 个隐藏技在技能列表里的下标（对应旧 human.c 的 <c>sh_class_hidden_index</c>）。</summary>
        public static int HiddenIndexOf(ShHuman human, int cls, int k)
        {
            if (human == null || k < 0) return -1;
            int n = human.SkillCount(cls);
            int seen = 0;
            for (int i = 0; i < n; i++)
            {
                if (human.SkillHidden(cls, i) == 0) continue;
                if (seen == k) return i;
                seen++;
            }
            return -1;
        }

        private static string Pad2(int v)
        {
            return v < 10 ? " " + v : v.ToString();
        }
    }
}
