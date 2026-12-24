using System.Globalization;

namespace ShuiHuEdit.App.ViewModels.Human
{
    /// <summary>
    /// 技能字段的显示语义层：集中维护“威力 / 暴击 / 附加状态%”的短释义、短徽标、
    /// 上下文说明和恢复技威力告警，以及类别说明。
    ///
    /// <para>这些文字按“当前类别 + 当前值”生成，界面只负责显示；不要把同一套规则再抄进
    /// XAML 或 ViewModel。这里只写功能语义，不写偏移、函数名等技术细节。</para>
    /// </summary>
    public static class SkillFieldGuide
    {
        public const string PowerTooltip =
            "威力：攻击技中增加伤害（可为负）；气力/体力回复技中作为回复量除数（越大回复越少，0 按 1 处理）。";

        public const string CritTooltip =
            "暴击修正：提高暴击率（与角色必杀之和除以 2；每 +2 约 +1 个百分点）。";

        public const string StatusTooltip =
            "附加状态概率：命中后触发状态1的概率（0–100%）；实际还会加装备加成，状态2另有独立字段。";

        public const string CritBadge = "暴击率÷2";

        public const string StatusBadge = "状态1";

        /// <summary>常规攻击类别（0..7）。</summary>
        public static bool IsAttackCategory(int category)
        {
            return category >= 0 && category <= 7;
        }

        /// <summary>回复类别（8 = 气力回复；9 = 体力回复·动作结束触发；11 = 体力回复·段表触发）。</summary>
        public static bool IsRecoveryCategory(int category)
        {
            return category == 8 || category == 9 || category == 11;
        }

        /// <summary>威力的行内短徽标；类别 10（特殊/偷取类）和非法类别不给出未确认的用法。</summary>
        public static string PowerBadge(int category)
        {
            if (IsAttackCategory(category)) return "伤害加成";
            if (IsRecoveryCategory(category)) return "回复除数";
            return string.Empty;
        }

        /// <summary>类别说明（未选中技能时返回空串；由 ViewModel 负责）。</summary>
        public static string CategoryDescription(int category)
        {
            switch (category)
            {
                case 0: return "攻击；影响范围为直线。";
                case 1: return "攻击；影响范围为扇形（宝塔）。";
                case 2: return "攻击；影响范围为菱形环；施放时有固定音效。";
                case 3: return "攻击；影响范围为菱形环；追加攻击阶段还取决于其他字段。";
                case 4: return "攻击；影响范围为菱形环。";
                case 5:
                case 6: return "攻击；影响范围为直线；施放时有固定音效。";
                case 7: return "攻击；影响范围为菱形环；施放时有固定音效。";
                case 8: return "气力回复；动作结束时自动触发，段表不参与结算；AI 自动选技不使用。";
                case 9: return "体力回复；动作结束时自动触发，段表不参与结算；AI 自动选技不使用。";
                case 10: return "特殊（偷取类）；范围效果从施法者向目标逐格推进，到目标或路径上的首个合法目标为止。";
                case 11: return "体力回复；由段表触发帧触发（需特效号非 0 且有非 0 倍率段），动作结束不自动触发；AI 自动选技不使用。";
                default:
                    return "当前类别值 " + category.ToString(CultureInfo.InvariantCulture) +
                           " 不在标准范围 0–11 内；请改选标准类别。";
            }
        }

        /// <summary>“威力”的上下文说明；按类别区分攻击加成 / 回复除数。</summary>
        public static string PowerHelp(int category, int power)
        {
            string value = power.ToString(CultureInfo.InvariantCulture);
            if (IsAttackCategory(category))
            {
                return "威力（攻击类）：普通伤害 =（攻击 − 防御）+ 威力；暴击伤害 =（攻击 + 威力）× 2 − 防御。" +
                       "当前威力 " + value + "；低于 1 时先取 10–59 保底，再乘段倍率和防御姿态减伤。";
            }
            if (category == 8)
            {
                return "威力（气力回复）：这里作为回复量除数，回复气力 = 最大气力 ÷ 威力；" +
                       "当前威力 " + value + "，数值越大回复越少。0 会按 1 处理；负值效果未确认。";
            }
            if (category == 9)
            {
                return "威力（体力回复，动作结束触发）：这里作为回复量除数，回复体力 = 最大体力 ÷ 威力；" +
                       "当前威力 " + value + "，数值越大回复越少。0 会按 1 处理；负值效果未确认。";
            }
            if (category == 11)
            {
                return "威力（体力回复，段表触发）：这里作为回复量除数，" +
                       "回复体力 = 最大体力 ÷ 威力；当前威力 " + value +
                       "，数值越大回复越少。触发帧倍率非 0 只决定是否触发，不缩放回复量；" +
                       "0 会按 1 处理；负值效果未确认。";
            }
            if (category == 10)
            {
                return "威力（特殊/偷取类）：『威力』在这条结算路径中的用法仍待确认，请以实际效果为准。";
            }
            return "威力：当前类别不在标准范围 0–11 内，无法确认『威力』的用法。";
        }

        /// <summary>“暴击”的上下文说明。</summary>
        public static string CritHelp(int crit)
        {
            return "暴击：攻击结算中，暴击率 =（角色必杀 + 当前值 " +
                   crit.ToString(CultureInfo.InvariantCulture) +
                   "）÷ 2，每 +2 约 +1 个百分点；暴击伤害 =（攻击 + 威力）× 2 − 防御。";
        }

        /// <summary>“附加状态%”的上下文说明（只对应状态 1）。</summary>
        public static string StatusHelp(int status)
        {
            return "附加状态%：攻击结算中，命中后触发状态1的概率 = 当前值 " +
                   status.ToString(CultureInfo.InvariantCulture) +
                   "% + 装备加成；已有状态1时不叠加、不刷新。" +
                   "状态1持续 2–4 回合：每回合最大体力/20 伤害，攻击、防御减半。" +
                   "状态2概率是另一个字段，本页未显示。";
        }

        /// <summary>恢复技威力 0 / 负数的告警；无风险时返回空串。</summary>
        public static string PowerWarning(int category, int power)
        {
            if (!IsRecoveryCategory(category)) return string.Empty;
            if (power == 0)
                return "威力为 0：回复技中游戏会按 1 处理，回复量会接近满值。";
            if (power < 0)
                return "威力为负数：回复技的负值效果尚未确认，建议改成正数。";
            return string.Empty;
        }
    }
}
