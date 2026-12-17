namespace ShuiHuEdit.Core
{
    /// <summary>
    /// 原版 MAN / EFFECT 资源基线（2026-12-17 观测）：
    /// 只用于判断某个动作组/特效编号是原版资源还是编辑器追加的新资源，
    /// 不限制当前文件实际包含多少资源，也不参与运行期。
    ///
    /// <para><b>来源</b>：原版 <c>Data\MAN.LIB</c>（条目 26021、表B 1620、表A 72）
    /// 按职业统计「动作码 0 的动作组数」，合计 209 组；原版 <c>Data\EFFECT.LIB</c>
    /// 的表B 为 60 项（特效号 1..60）。新增资源由 <c>tools\man-effect-pack.ps1</c>
    /// 的语义只追加在末尾，因此可用“序号/编号是否达到原版基线”区分。</para>
    ///
    /// <para>原版组数随职业不同（0..9；部分职业没有动作码 0 组）。这里按职业下标
    /// 0..71 保存，不能用总组数或当前文件的组数反推。</para>
    /// </summary>
    public static class SkillResourceBaseline
    {
        /// <summary>原版 MAN 的职业（表A）数量。</summary>
        public const int OriginalManClassCount = 72;

        /// <summary>原版技能动作组（MAN 动作码 0）总数。</summary>
        public const int OriginalManAction0GroupTotal = 209;

        /// <summary>原版 EFFECT.LIB 的表B 项数；特效号 1..60 为原版。</summary>
        public const int OriginalEffectCount = 60;

        // 72 个职业的原版动作码 0 组数，按 class 下标排列（来源：原版 MAN.LIB）。
        private static readonly int[] OriginalAction0GroupCountsByClass =
        {
            7, 4, 9, 6, 3, 2, 0, 3, 3, 3, 2, 7, 4, 2, 5, 3,
            6, 4, 1, 2, 2, 2, 2, 1, 0, 0, 0, 0, 0, 0, 0, 0,
            1, 2, 1, 0, 2, 2, 3, 4, 2, 2, 4, 2, 2, 1, 9, 3,
            1, 2, 3, 3, 3, 2, 4, 2, 5, 4, 4, 2, 3, 4, 3, 4,
            5, 4, 3, 2, 6, 6, 6, 5
        };

        /// <summary>取一个职业的原版动作码 0 组数；职业越界返回 -1。</summary>
        public static int GetOriginalAction0GroupCount(int cls)
        {
            if (cls < 0 || cls >= OriginalAction0GroupCountsByClass.Length) return -1;
            return OriginalAction0GroupCountsByClass[cls];
        }

        /// <summary>复制一份原版组数表（按 class 下标），供调用方只读使用。</summary>
        public static int[] GetOriginalAction0GroupCounts()
        {
            var copy = new int[OriginalAction0GroupCountsByClass.Length];
            System.Array.Copy(OriginalAction0GroupCountsByClass, copy, copy.Length);
            return copy;
        }

        /// <summary>动作组（动作码 0，组序号 0 基）是否仍在原版范围内。</summary>
        public static bool IsOriginalAction0Group(int cls, int groupIndex)
        {
            int count = GetOriginalAction0GroupCount(cls);
            return count >= 0 && groupIndex >= 0 && groupIndex < count;
        }

        /// <summary>特效号（1 基）是否为原版 1..60。</summary>
        public static bool IsOriginalEffect(int effectId)
        {
            return effectId >= 1 && effectId <= OriginalEffectCount;
        }
    }
}
