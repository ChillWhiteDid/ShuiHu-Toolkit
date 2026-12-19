using System;
using System.IO;

namespace ShuiHuEdit.Core
{
    /// <summary>
    /// 原版 EFFECT 命中表与拓展特效 hit 的合并视图。数组按 1 基特效号索引，
    /// 未命中的槽位为 <see cref="Unknown"/>（-1）。
    ///
    /// <para>原版命中表位于 <c>ShuiHu.exe</c> 文件偏移 <c>0x435E8</c>（VA <c>0x4435E8</c>），
    /// 是 60 个 little-endian u16，下标 = 特效号 − 1。它不是段表触发帧，而是特效自身
    /// 命中的相对帧偏移（<c>cur - first == hit</c>）。</para>
    /// </summary>
    public static class EffectHitTable
    {
        /// <summary>原版命中表在 ShuiHu.exe 中的文件偏移（VA 0x4435E8 - ImageBase）。</summary>
        public const int OriginalTableFileOffset = 0x435E8;

        /// <summary>技能特效字段允许的最大特效号（u8 覆盖范围）。</summary>
        public const int MaxEffectId = 255;

        /// <summary>未知 / 不可达的命中值。</summary>
        public const int Unknown = -1;

        /// <summary>返回按特效号索引、全部为 <see cref="Unknown"/> 的空表。</summary>
        public static int[] CreateEmpty()
        {
            int[] hits = new int[MaxEffectId + 1];
            for (int i = 0; i < hits.Length; i++) hits[i] = Unknown;
            return hits;
        }

        /// <summary>
        /// 从 <paramref name="gameExePath"/> 读取原版 1 基特效的命中表。
        /// 文件缺失、过短或参数非法时抛异常，调用方可退回空表。
        /// </summary>
        public static int[] LoadOriginal(string gameExePath,
                                         int originalEffectCount = SkillResourceBaseline.OriginalEffectCount)
        {
            if (string.IsNullOrEmpty(gameExePath)) throw new ArgumentNullException("gameExePath");
            if (originalEffectCount < 0 || originalEffectCount > MaxEffectId)
                throw new ArgumentOutOfRangeException("originalEffectCount");
            if (!File.Exists(gameExePath))
                throw new FileNotFoundException("找不到 ShuiHu.exe", gameExePath);

            byte[] data = File.ReadAllBytes(gameExePath);
            int need = OriginalTableFileOffset + originalEffectCount * 2;
            if (data.Length < need)
                throw new InvalidDataException("ShuiHu.exe 长度不足，读不到原版特效命中表。");

            int[] hits = CreateEmpty();
            for (int i = 0; i < originalEffectCount; i++)
                hits[i + 1] = ByteUtil.U16(data, OriginalTableFileOffset + i * 2);
            return hits;
        }

        /// <summary>把拓展特效包内的每个 <c>hit=</c> 覆盖进数组（原版 1..60 之外的新编号）。</summary>
        public static void ApplyExtensionPack(int[] hits, EffectExtensionPack pack)
        {
            if (hits == null || pack == null) return;
            for (int i = 0; i < pack.Effects.Count; i++)
            {
                ExtensionEffect effect = pack.Effects[i];
                if (effect == null || effect.EffectId <= 0 || effect.EffectId > MaxEffectId) continue;
                if (effect.EffectId < hits.Length) hits[effect.EffectId] = effect.Hit;
            }
        }
    }
}
