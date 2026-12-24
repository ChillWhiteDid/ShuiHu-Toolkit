using System;
using System.IO;

namespace ShuiHuEdit.Core
{
    /// <summary>
    /// HUMAN.HUM 的 7 组「基础值 + 成长率」字段。
    ///
    /// <para>对应旧 <c>humanfile.h</c> 的 <c>sh_human_field</c>：数值与顺序完全一致（Hp=0 … Crit=6、Count=7），
    /// 可直接与旧 CLI / UI 代码互转。每组在 51 B 记录里是一对字段：基础值 u16、成长率 u8（百分比样式，
    /// 实测 102..110），基础移动单独占 <c>+9</c>（u8）。</para>
    /// </summary>
    public enum HumanField
    {
        /// <summary>最大体力（记录 +0x05 基础 / +0x03 成长率）。</summary>
        Hp = 0,

        /// <summary>最大气力（记录 +0x07 基础 / +0x04 成长率）。</summary>
        Mp = 1,

        /// <summary>攻击（记录 +0x0A 基础 / +0x0C 成长率）。</summary>
        Atk = 2,

        /// <summary>防御（记录 +0x0D 基础 / +0x0F 成长率）。</summary>
        Def = 3,

        /// <summary>命中（记录 +0x10 基础 / +0x12 成长率）。</summary>
        Hit = 4,

        /// <summary>敏捷（记录 +0x13 基础 / +0x15 成长率）。</summary>
        Agi = 5,

        /// <summary>必殺（记录 +0x16 基础 / +0x18 成长率）。</summary>
        Crit = 6,

        /// <summary>字段个数（不是合法字段；越界值按参数错误处理）。</summary>
        Count = 7
    }

    /// <summary>
    /// 职业 / 技能表 <c>Data\HUMAN.HUM</c> 的解析、字段读写、备份与安全写盘。
    ///
    /// <para><b>文件格式</b>（旧 <c>humanfile.c</c> 与报告 <c>doc\reverse\core\ShuiHu-分析报告.md</c> §4.20 一致）：</para>
    /// <code>
    /// 13 B 头：'HUM' + u8 版本(=1) + u16 count(=72) + u16 recLen(=51) + u32 头长(=13)
    /// 之后 72 条，每条 = 51 B 定长记录 + n × 58 B 技能子项，n = u16@(记录 +0x2D)
    /// 总长自校验：13 + 72×51 + 302×58 = 21,201 = 文件长度（且 RecOff[72] == 21201）
    /// </code>
    ///
    /// <para><b>可编辑范围</b>：51 B 记录的 7 组「基础值/成长率」+ 基础移动；58 B 技能子项的全部标量字段。
    /// 子项条数 <c>n</c>（+0x2D）与记录 <c>+0x2F</c> 的 u32 是<b>文件布局 / 运行时指针</b>（原版加载时按 n 分配并回填指针，
    /// 文件里残留的是堆地址垃圾），本模块<b>不提供</b>修改它们的 API。</para>
    ///
    /// <para><b>错误码</b>（沿用旧 <c>humanfile.h</c> 语义，返回值而非抛异常）：</para>
    /// <list type="bullet">
    ///   <item><see cref="Load"/>：0 成功 / -1 打不开 / -2 文件太小 / -3 内存不足 / -4 头或步长不对 / -5 记录走查对不上文件长度。</item>
    ///   <item>getter：-1 = 职业 id 或下标 / 偏移非法（旧实现同样用 -1 表示「无此数据」）。</item>
    ///   <item>setter：-1 = 参数/下标非法，-2 = 数值超范围（成功不改内存的先决条件：返回 0）。</item>
    /// </list>
    ///
    /// <para><b>写盘</b>：<see cref="Write"/> 内部 = <see cref="FileIo.WriteAtomic"/> + 重读校验（大小、count、
    /// 每条 15 个可编辑字段、全部技能子项）。备份由调用方先调 <see cref="Backup"/>（旧 UI 的顺序也是「先备份、失败即取消写入」）。</para>
    ///
    /// <para><b>58 B 子项语义（偏移以旧 <c>humanfile.c</c> 实际读取的为准）</b>：</para>
    /// <code>
    /// +0x00 u16 sid     技能名字符串 id
    /// +0x02 u8  类别    0..11（旧 API 名 Cat）
    /// +0x03 u16 动作组  0..6（旧 C 未暴露；报告 §4.33.6 差分定为攻击动作/动画编号）
    /// +0x05 u8  隐藏    0/1 隐藏技标志
    /// +0x06 u16 Aoe     旧 API 名 Aoe；偏移/类型照旧，但语义已改判为「特效编号」
    ///                   （EFFECT.LIB 帧号+1，兼 SE 编号，0 = 无特效；报告 §4.33.16–18 /
    ///                   topics\ShuiHu-技能动作与防御.md §1）。它**不是半径**，真半径见 +0x10。
    /// +0x08 s16 威力    伤害加成（旧 C 未暴露；报告 §4.33.1 的 skill+0x08）
    /// +0x0A u8  状态%   附加状态 1 的概率（百分点）
    /// +0x0C u8  最小射程（旧 C 未暴露；报告 4.68 定案）
    /// +0x0D u8  射程    旧 API 名 Reach
    /// +0x10 u8  真半径  旧 API 名 Range（旧注释叫「范围宽度」）；报告 4.68 定为范围环数
    /// +0x11 u8  学习等级 1..30
    /// +0x12 u16 气力消耗
    /// +0x14 s16 命中修正
    /// +0x16 u16 暴击修正
    /// +0x18 u16 阶段1特效（1 基 EFFECT.LIB 特效号；0 = 该阶段不追加；logic-skills 键 fx2）
    /// +0x1A u16 阶段2特效（1 基 EFFECT.LIB 特效号；0 = 该阶段不追加；logic-skills 键 fx3）
    /// +0x1C 起 5 段 × 6 B {s16 触发帧, s16 倍率%, s16 方向偏移}（原版数据只用前 4 段；
///                   getter/setter 的 seg 参数沿用旧 API 的 0..3）
    /// </code>
    ///
    /// <para><b>SE 统计</b>（<see cref="SeUsedCount"/> / <see cref="SeFirstSid"/> / <see cref="SeFirstClass"/>）：
    /// 旧实现是构建期常量表（<c>human_data.c</c> 由 <c>tools\gen_data.py</c> 从原版 HUMAN.HUM 生成）；
    /// C# 版在每次成功加载后按同一规则重算并缓存，因此只有「最近一次成功加载」的那一份，
    /// 且 <see cref="LoadMem"/> 也会覆盖它（旧实现也只有一份全局表）。</para>
    /// </summary>
    public sealed class ShHuman
    {
        /// <summary>文件头长度（字节）。</summary>
        public const int Head = 13;

        /// <summary>51 B 定长记录长度。</summary>
        public const int Rec = 51;

        /// <summary>58 B 技能子项长度。</summary>
        public const int Sub = 58;

        /// <summary>职业记录数（头里的 count 必须等于它）。</summary>
        public const int Max = 72;

        /// <summary>文件总长度（13 + 72×51 + 302×58）。</summary>
        public const int Size = 21201;

        /// <summary>每条记录最多可访问的技能子项数（旧 <c>SH_HUMAN_SKILL_MAX</c>；本机数据每职业 0..13 条）。</summary>
        public const int SkillMax = 64;

        /// <summary>7 组字段的基础值在 51 B 记录内的偏移（u16）。</summary>
        private static readonly int[] BaseOffsets = { 0x05, 0x07, 0x0A, 0x0D, 0x10, 0x13, 0x16 };

        /// <summary>7 组字段的成长率在 51 B 记录内的偏移（u8，百分比）。</summary>
        private static readonly int[] GrowthOffsets = { 0x03, 0x04, 0x0C, 0x0F, 0x12, 0x15, 0x18 };

        /// <summary>通用「参数/下标非法」。</summary>
        private const int ErrBadArg = -1;

        /// <summary>通用「数值超范围」。</summary>
        private const int ErrRange = -2;

        /// <summary>SE 统计缓存（长度 100，下标 = 子项 +0x06 的值）。</summary>
        private static int[] _seUsedCount = new int[100];

        /// <summary>SE 统计缓存：首次出现该编号的技能 sid。</summary>
        private static int[] _seFirstSid = new int[100];

        /// <summary>SE 统计缓存：首次出现该编号的职业 id。</summary>
        private static int[] _seFirstClass = new int[100];

        /// <summary>整个文件字节（Load/LoadMem 内部持有；外部只能通过 <see cref="ToArray"/> 取副本）。</summary>
        private byte[] _data;

        private ShHuman()
        {
        }

        /// <summary>
        /// 记录数（旧 <c>h-&gt;count</c>）。由 Load/LoadMem 填充；本格式恒为 <see cref="Max"/>。
        /// </summary>
        public int Count;

        /// <summary>
        /// 每条记录的起始文件偏移（旧 <c>h-&gt;off[]</c>）。
        /// <para>长度 = <see cref="Count"/> + 1：<c>RecOff[0..Count-1]</c> 是各记录起点，
        /// 末尾多一个哨兵 <c>RecOff[Count]</c> = 文件长度，便于「rec_off(72) == 21201」的闭合校验
        /// （旧 C 的 <c>off[72]</c> 数组只有 0..71，这是本实现的唯一结构扩展）。</para>
        /// </summary>
        public int[] RecOff;

        /// <summary>源文件路径（旧 <c>h-&gt;path</c>）；LoadMem 建立的实例为空串。</summary>
        public string Path
        {
            get { return _path; }
        }

        private string _path = string.Empty;

        /// <summary>文件字节数（旧 <c>h-&gt;size</c>；与常量 <see cref="Size"/> 同名冲突，故命名为 DataSize）。</summary>
        public int DataSize
        {
            get { return _data == null ? 0 : _data.Length; }
        }

        // ------------------------------------------------------------------ 加载

        /// <summary>
        /// 读入整个 HUMAN.HUM。
        ///
        /// <para>对应旧 C：<c>sh_human_load</c>（humanfile.c）+ <c>human_parse</c>。</para>
        /// </summary>
        /// <param name="path">文件路径；空/null 视为打不开。</param>
        /// <param name="h">成功时为解析结果；失败时为 null。</param>
        /// <returns>0 成功；-1 打不开；-2 文件太小（&lt; 13+51）；-3 内存不足；-4 头/步长不对；-5 记录走查对不上文件长度。</returns>
        public static int Load(string path, out ShHuman h)
        {
            h = null;
            if (string.IsNullOrEmpty(path)) return -1;

            byte[] data;
            try
            {
                data = FileIo.ReadAllBytes(path);
            }
            catch (OutOfMemoryException)
            {
                return -3;
            }
            catch (Exception)
            {
                // 旧 C 用 fopen 判失败：权限/占用/路径非法一律 -1。
                return -1;
            }

            if (data.Length < Head + Rec) return -2;

            var obj = new ShHuman();
            int rc = obj.Parse(data);
            if (rc != 0) return rc;

            obj._path = path;
            h = obj;
            return 0;
        }

        /// <summary>
        /// 从内存缓冲解析（内部<b>拷贝一份</b>，调用方之后改 <paramref name="buf"/> 不影响实例）。
        /// <para>对应旧 C：<c>sh_human_load_mem</c>。</para>
        /// </summary>
        /// <returns>0 成功；-2 缓冲为 null 或太小；-3 内存不足；-4 头/步长不对；-5 记录走查对不上。</returns>
        public static int LoadMem(byte[] buf, out ShHuman h)
        {
            h = null;
            if (buf == null || buf.Length < Head + Rec) return -2;

            byte[] copy;
            try
            {
                copy = new byte[buf.Length];
                Buffer.BlockCopy(buf, 0, copy, 0, buf.Length);
            }
            catch (OutOfMemoryException)
            {
                return -3;
            }

            var obj = new ShHuman();
            int rc = obj.Parse(copy);
            if (rc != 0) return rc;

            obj._path = string.Empty;
            h = obj;
            return 0;
        }

        /// <summary>
        /// 校验头并走查记录（旧 C 的 <c>human_parse</c>）。
        /// <para>头校验与旧实现一致：只查 <c>'HUM'</c>、count==72、recLen==51、headLen==13；
        /// 版本字节（+3/+4）原版也不校验，这里同样宽松。</para>
        /// </summary>
        /// <returns>0 / -4 头不对 / -5 记录走查对不上。</returns>
        private int Parse(byte[] data)
        {
            if (data[0] != (byte)'H' || data[1] != (byte)'U' || data[2] != (byte)'M'
                || ByteUtil.U16(data, 5) != Max
                || ByteUtil.U16(data, 7) != Rec
                || ByteUtil.U32(data, 9) != (uint)Head)
            {
                return -4;
            }

            int count = ByteUtil.U16(data, 5); // 上面已限定等于 Max
            var off = new int[count + 1];
            long pos = Head;
            for (int i = 0; i < count; i++)
            {
                if (pos + Rec > data.Length) return -5;
                off[i] = (int)pos;
                int n = ByteUtil.U16(data, (int)pos + 0x2D);
                pos += Rec + (long)n * Sub;
                if (pos > int.MaxValue) return -5;
            }
            if (pos != data.Length) return -5;
            off[count] = data.Length;

            _data = data;
            Count = count;
            RecOff = off;
            ComputeSeStatistics();
            return 0;
        }

        /// <summary>
        /// 重算 SE 编号（子项 +0x06）统计，规则与旧构建期生成器 <c>tools\gen_data.py</c> 完全一致：
        /// 只统计 <c>0 &lt; se &lt; 100</c>；首次记录仅在 previous==0 时占位（原生成器也用 0 当哨兵）。
        /// </summary>
        private void ComputeSeStatistics()
        {
            var counts = new int[100];
            var firstSid = new int[100];
            var firstClass = new int[100];

            for (int cls = 0; cls < Count; cls++)
            {
                int n = SkillCount(cls);
                for (int i = 0; i < n && i < SkillMax; i++)
                {
                    int off = SkillOff(cls, i);
                    if (off < 0) continue;
                    int se = ByteUtil.U16(_data, off + 0x06);
                    if (se <= 0 || se >= 100) continue;
                    counts[se]++;
                    if (firstSid[se] == 0)
                    {
                        firstSid[se] = ByteUtil.U16(_data, off);
                        firstClass[se] = cls;
                    }
                }
            }

            _seUsedCount = counts;
            _seFirstSid = firstSid;
            _seFirstClass = firstClass;
        }

        /// <summary>取内部字节的副本（测试 / 诊断用；改副本不影响实例）。</summary>
        public byte[] ToArray()
        {
            if (_data == null) return new byte[0];
            var copy = new byte[_data.Length];
            Buffer.BlockCopy(_data, 0, copy, 0, _data.Length);
            return copy;
        }

        // ------------------------------------------------------------------ 标签 / 上限

        /// <summary>字段中文标签（旧 <c>sh_human_field_label</c>；非法字段返回 "?"）。</summary>
        public static string FieldLabel(HumanField f)
        {
            switch (f)
            {
                case HumanField.Hp: return "最大体力";
                case HumanField.Mp: return "最大气力";
                case HumanField.Atk: return "攻击";
                case HumanField.Def: return "防御";
                case HumanField.Hit: return "命中";
                case HumanField.Agi: return "敏捷";
                case HumanField.Crit: return "必殺";
                default: return "?";
            }
        }

        /// <summary>
        /// 技能类别（子项 +0x02，0..11）的中文功能标签；非法值返回「未知类别」。
        /// <para>标签描述该类别的主要行为（范围形状 / 回复 / 特殊）；更细的音效、AI 与待确认项见
        /// <c>doc\editor\技能字段表.md</c> 与逆向报告 4.33.19 节。</para>
        /// </summary>
        public static string SkillCategoryLabel(int cat)
        {
            switch (cat)
            {
                case 0:
                case 5:
                case 6: return "攻击（直线）";
                case 1: return "攻击（扇形/宝塔）";
                case 2:
                case 3:
                case 4:
                case 7: return "攻击（菱形环）";
                case 8: return "气力回复";
                case 9:
                case 11: return "体力回复";
                case 10: return "特殊（偷取类）";
                default: return "未知类别";
            }
        }

        /// <summary>字段英文 key（旧 <c>sh_human_field_key</c>；非法字段返回空串）。</summary>
        public static string FieldKey(HumanField f)
        {
            switch (f)
            {
                case HumanField.Hp: return "hp";
                case HumanField.Mp: return "mp";
                case HumanField.Atk: return "atk";
                case HumanField.Def: return "def";
                case HumanField.Hit: return "hit";
                case HumanField.Agi: return "agi";
                case HumanField.Crit: return "crit";
                default: return "";
            }
        }

        /// <summary>基础值上限（旧 <c>sh_human_base_max</c>）。</summary>
        public static int BaseMax()
        {
            return 65535;
        }

        /// <summary>成长率上限（旧 <c>sh_human_growth_max</c>）。</summary>
        public static int GrowthMax()
        {
            return 255;
        }

        /// <summary>基础移动上限（旧 <c>sh_human_move_max</c>）。</summary>
        public static int MoveMax()
        {
            return 255;
        }

        /// <summary>技能学习等级上限（旧 <c>sh_human_skill_level_max</c>）。</summary>
        public static int SkillLevelMax()
        {
            return 30;
        }

        // ------------------------------------------------------------------ 51 B 记录

        /// <summary>职业 id 是否可访问（旧 C 的 <c>valid_id</c>）。</summary>
        private bool ValidId(int id)
        {
            return _data != null && id >= 0 && id < Count;
        }

        /// <summary>
        /// 读记录内任意 u8（旧 <c>sh_human_u8</c>；off 必须落在 0..<see cref="Rec"/>-1）。
        /// 对应旧 C：<c>sh_human_u8</c>。
        /// </summary>
        public int U8(int id, int off)
        {
            if (!ValidId(id) || off < 0 || off >= Rec) return ErrBadArg;
            return _data[RecOff[id] + off];
        }

        /// <summary>
        /// 读记录内任意 u16（旧 <c>sh_human_u16</c>；off 必须满足 off+1 &lt; 51）。
        /// 对应旧 C：<c>sh_human_u16</c>。
        /// </summary>
        public int U16(int id, int off)
        {
            if (!ValidId(id) || off < 0 || off + 1 >= Rec) return ErrBadArg;
            return ByteUtil.U16(_data, RecOff[id] + off);
        }

        /// <summary>某职业 7 组字段之一的基础值（u16）。对应旧 <c>sh_human_base</c>。</summary>
        public int Base(int id, HumanField f)
        {
            if ((int)f < 0 || (int)f >= (int)HumanField.Count) return ErrBadArg;
            return U16(id, BaseOffsets[(int)f]);
        }

        /// <summary>某职业 7 组字段之一的成长率（u8 百分比）。对应旧 <c>sh_human_growth</c>。</summary>
        public int Growth(int id, HumanField f)
        {
            if ((int)f < 0 || (int)f >= (int)HumanField.Count) return ErrBadArg;
            return U8(id, GrowthOffsets[(int)f]);
        }

        /// <summary>
        /// 某职业的基础移动（记录 +9，u8）。对应旧 <c>sh_human_move</c>。
        /// <para>Q10：<paramref name="id"/> 非法（&lt;0 或 ≥ <see cref="Count"/>）返回 <b>0</b>，
        /// 与其它 <c>Get</c> 类 API 的哨兵值一致（旧实现返回 −1，调用方都得再包一层）。</para>
        /// </summary>
        public int Move(int id)
        {
            if (id < 0 || id >= Count) return 0;
            return U8(id, 0x09);
        }

        /// <summary>
        /// 职业记录里第 <paramref name="slot"/> 个技能槽（记录 +0x1F 起，7 个 u16；即
        /// <c>+0x1F + slot*2</c>，恰好结束在 <c>+0x2D</c> 的技能条数之前）。Q10 补充：
        /// 旧 API 没有这个入口，界面只能按裸偏移读。
        /// <para>实测数据里偶数槽是技能号（49/93/123 这类），奇数槽恒 0，语义见报告
        /// 「51 B 记录 +0x1F 起 7 技能槽」；本方法只做原始读取，不做语义解释。</para>
        /// </summary>
        /// <returns>槽值；<paramref name="cls"/> / <paramref name="slot"/> 非法返回 -1。</returns>
        public int SkillSlot(int cls, int slot)
        {
            if (cls < 0 || cls >= Count) return ErrBadArg;
            if (slot < 0 || slot >= 7) return ErrBadArg;
            return U16(cls, 0x1F + slot * 2);
        }

        /// <summary>某职业的技能子项条数（记录 +0x2D，u16）。对应旧 <c>sh_human_skill_count</c>。</summary>
        public int SkillCount(int id)
        {
            return U16(id, 0x2D);
        }

        /// <summary>
        /// 只改内存：写基础值。0 成功 / -1 参数非法 / -2 超范围（0..<see cref="BaseMax"/>）。
        /// 对应旧 C：<c>sh_human_set_base</c>。
        /// </summary>
        public int SetBase(int id, HumanField f, int v)
        {
            if (!ValidId(id) || (int)f < 0 || (int)f >= (int)HumanField.Count) return ErrBadArg;
            if (v < 0 || v > BaseMax()) return ErrRange;
            ByteUtil.SetU16(_data, RecOff[id] + BaseOffsets[(int)f], v);
            return 0;
        }

        /// <summary>
        /// 只改内存：写成长率。0 成功 / -1 参数非法 / -2 超范围（0..255）。
        /// 对应旧 C：<c>sh_human_set_growth</c>。
        /// </summary>
        public int SetGrowth(int id, HumanField f, int v)
        {
            if (!ValidId(id) || (int)f < 0 || (int)f >= (int)HumanField.Count) return ErrBadArg;
            if (v < 0 || v > GrowthMax()) return ErrRange;
            ByteUtil.SetU8(_data, RecOff[id] + GrowthOffsets[(int)f], v);
            return 0;
        }

        /// <summary>
        /// 只改内存：写基础移动。0 成功 / -1 参数非法 / -2 超范围（0..255）。
        /// 对应旧 C：<c>sh_human_set_move</c>。
        /// </summary>
        public int SetMove(int id, int v)
        {
            if (!ValidId(id)) return ErrBadArg;
            if (v < 0 || v > MoveMax()) return ErrRange;
            ByteUtil.SetU8(_data, RecOff[id] + 0x09, v);
            return 0;
        }

        // ------------------------------------------------------------------ 58 B 技能子项

        /// <summary>
        /// 第 <paramref name="cls"/> 职业第 <paramref name="i"/> 条技能子项在文件里的偏移；非法返回 -1。
        /// <para>对应旧 C：<c>sh_human_skill_off</c>。合法条件：cls 在 0..count-1、i 在 0..n-1 且 i &lt; <see cref="SkillMax"/>、
        /// 58 B 落在文件内。</para>
        /// </summary>
        public int SkillOff(int cls, int i)
        {
            if (!ValidId(cls) || i < 0) return ErrBadArg;

            int n = ByteUtil.U16(_data, RecOff[cls] + 0x2D);
            if (i >= n || i >= SkillMax) return ErrBadArg;

            int off = RecOff[cls] + Rec + i * Sub;
            if (off + Sub > _data.Length) return ErrBadArg;
            return off;
        }

        /// <summary>技能名字符串 id（子项 +0x00，u16）。对应旧 <c>sh_human_skill_sid</c>。</summary>
        public int SkillSid(int cls, int i)
        {
            int off = SkillOff(cls, i);
            return off < 0 ? ErrBadArg : ByteUtil.U16(_data, off);
        }

        /// <summary>学习等级（子项 +0x11，u8；数据 1..30）。对应旧 <c>sh_human_skill_level</c>。</summary>
        public int SkillLevel(int cls, int i)
        {
            int off = SkillOff(cls, i);
            return off < 0 ? ErrBadArg : _data[off + 0x11];
        }

        /// <summary>隐藏技标志（子项 +0x05，u8 0/1）。对应旧 <c>sh_human_skill_hidden</c>。</summary>
        public int SkillHidden(int cls, int i)
        {
            int off = SkillOff(cls, i);
            return off < 0 ? ErrBadArg : _data[off + 0x05];
        }

        /// <summary>技能类别（子项 +0x02，u8，0..11）。对应旧 <c>sh_human_skill_cat</c>。</summary>
        public int SkillCat(int cls, int i)
        {
            int off = SkillOff(cls, i);
            return off < 0 ? ErrBadArg : _data[off + 0x02];
        }

        /// <summary>气力消耗（子项 +0x12，u16）。对应旧 <c>sh_human_skill_cost</c>。</summary>
        public int SkillCost(int cls, int i)
        {
            int off = SkillOff(cls, i);
            return off < 0 ? ErrBadArg : ByteUtil.U16(_data, off + 0x12);
        }

        /// <summary>
        /// 旧 API 名 <c>Range</c>（旧注释「范围宽度」）：子项 +0x10，u8。
        /// <para>报告 §4.68 / topics\ShuiHu-技能动作与防御.md §1.4 定案：这是<b>真半径（范围环数）</b>，
        /// 会抄进 <c>unit+0x86</c> 与特效对象 <c>+0x41</c>。数据 0..8。对应旧 <c>sh_human_skill_range</c>。</para>
        /// </summary>
        public int SkillRange(int cls, int i)
        {
            int off = SkillOff(cls, i);
            return off < 0 ? ErrBadArg : _data[off + 0x10];
        }

        /// <summary>
        /// 旧 API 名 <c>Aoe</c>：子项 +0x06，u16。
        /// <para>偏移与类型照旧 <c>humanfile.c</c>，但语义已改判（报告 §4.33.16–18）：这是<b>特效编号</b>
        /// （EFFECT.LIB 帧号 +1，兼 SE 编号 Sound\&lt;N&gt;.wav；0 = 无特效），并充当「走特效对象路径」的开关，
        /// <b>不是范围半径</b>；真半径见 <see cref="SkillRange"/>。对应旧 <c>sh_human_skill_aoe</c>。</para>
        /// </summary>
        public int SkillAoe(int cls, int i)
        {
            int off = SkillOff(cls, i);
            return off < 0 ? ErrBadArg : ByteUtil.U16(_data, off + 0x06);
        }

        /// <summary>
        /// 阶段 1 特效（子项 +0x18，u16）：1 基 EFFECT.LIB 特效号，0 = 该阶段不追加。
        /// 这是特效对象三段链的中间阶段；logic-skills 的 <c>fx2=</c> 覆盖同一字段。
        /// </summary>
        public int SkillStage1Effect(int cls, int i)
        {
            int off = SkillOff(cls, i);
            return off < 0 ? ErrBadArg : ByteUtil.U16(_data, off + 0x18);
        }

        /// <summary>
        /// 阶段 2 特效（子项 +0x1A，u16）：1 基 EFFECT.LIB 特效号，0 = 该阶段不追加。
        /// 这是特效对象三段链的最终阶段；logic-skills 的 <c>fx3=</c> 覆盖同一字段。
        /// </summary>
        public int SkillStage2Effect(int cls, int i)
        {
            int off = SkillOff(cls, i);
            return off < 0 ? ErrBadArg : ByteUtil.U16(_data, off + 0x1A);
        }

        /// <summary>单体技射程（子项 +0x0D，u8）。对应旧 <c>sh_human_skill_reach</c>。</summary>
        public int SkillReach(int cls, int i)
        {
            int off = SkillOff(cls, i);
            return off < 0 ? ErrBadArg : _data[off + 0x0D];
        }

        /// <summary>附加状态 1 的概率%（子项 +0x0A，u8，0..100）。对应旧 <c>sh_human_skill_status</c>。</summary>
        public int SkillStatus(int cls, int i)
        {
            int off = SkillOff(cls, i);
            return off < 0 ? ErrBadArg : _data[off + 0x0A];
        }

        /// <summary>命中修正（子项 +0x14，s16，可为负）。对应旧 <c>sh_human_skill_hit</c>。</summary>
        public int SkillHit(int cls, int i)
        {
            int off = SkillOff(cls, i);
            return off < 0 ? ErrBadArg : ByteUtil.S16(_data, off + 0x14);
        }

        /// <summary>暴击修正（子项 +0x16，u16）。对应旧 <c>sh_human_skill_crit</c>。</summary>
        public int SkillCrit(int cls, int i)
        {
            int off = SkillOff(cls, i);
            return off < 0 ? ErrBadArg : ByteUtil.U16(_data, off + 0x16);
        }

        /// <summary>
        /// 攻击段表（子项 +0x1C 起，5 段 × 6 B，全部按 u16 读）。
        /// <paramref name="seg"/> 0..4、<paramref name="field"/> 0=触发帧 / 1=倍率% / 2=方向偏移。
        /// 参数非法返回 -1。对应旧 <c>sh_human_skill_seg</c>。
        /// <para>Q10：58 B 记录尾部 <c>+0x1C</c> 起实为 5×6 B，旧 API / 原版数据都只用前 4 段，
        /// 第 5 段恒 0；本方法放开到 5 段（seg 0..4），前 4 段行为不变。</para>
        /// </summary>
        public int SkillSeg(int cls, int i, int seg, int field)
        {
            int off = SkillOff(cls, i);
            if (off < 0 || seg < 0 || seg > 4 || field < 0 || field > 2) return ErrBadArg;
            return ByteUtil.U16(_data, off + 0x1C + seg * 6 + field * 2);
        }

        /// <summary>技能动作组号（子项 +0x03，u16，数据 0..6）。报告 §4.33.6 定为攻击动作/动画编号；旧 C 未暴露。</summary>
        public int SkillAction(int cls, int i)
        {
            int off = SkillOff(cls, i);
            return off < 0 ? ErrBadArg : ByteUtil.U16(_data, off + 0x03);
        }

        /// <summary>技能威力（子项 +0x08，s16 伤害加成）。报告 §4.33.1 的 <c>skill+0x08</c>；旧 C 未暴露。</summary>
        public int SkillPower(int cls, int i)
        {
            int off = SkillOff(cls, i);
            return off < 0 ? ErrBadArg : ByteUtil.S16(_data, off + 0x08);
        }

        /// <summary>技能最小射程（子项 +0x0C，u8）。报告 §4.68 定案；旧 C 未暴露。</summary>
        public int SkillMinReach(int cls, int i)
        {
            int off = SkillOff(cls, i);
            return off < 0 ? ErrBadArg : _data[off + 0x0C];
        }

        /// <summary>只改内存：写技能 sid（0..65535）。对应旧 <c>sh_human_set_skill_sid</c>。</summary>
        public int SetSkillSid(int cls, int i, int v)
        {
            int off = SkillOff(cls, i);
            if (off < 0) return ErrBadArg;
            if (v < 0 || v > 65535) return ErrRange;
            ByteUtil.SetU16(_data, off, v);
            return 0;
        }

        /// <summary>只改内存：写学习等级（1..30）。对应旧 <c>sh_human_set_skill_level</c>。</summary>
        public int SetSkillLevel(int cls, int i, int v)
        {
            int off = SkillOff(cls, i);
            if (off < 0) return ErrBadArg;
            if (v < 1 || v > SkillLevelMax()) return ErrRange;
            ByteUtil.SetU8(_data, off + 0x11, v);
            return 0;
        }

        /// <summary>只改内存：写隐藏标志（0/1）。对应旧 <c>sh_human_set_skill_hidden</c>。</summary>
        public int SetSkillHidden(int cls, int i, int v)
        {
            int off = SkillOff(cls, i);
            if (off < 0) return ErrBadArg;
            if (v != 0 && v != 1) return ErrRange;
            ByteUtil.SetU8(_data, off + 0x05, v);
            return 0;
        }

        /// <summary>只改内存：写气力消耗（0..999）。对应旧 <c>sh_human_set_skill_cost</c>。</summary>
        public int SetSkillCost(int cls, int i, int v)
        {
            int off = SkillOff(cls, i);
            if (off < 0) return ErrBadArg;
            if (v < 0 || v > 999) return ErrRange;
            ByteUtil.SetU16(_data, off + 0x12, v);
            return 0;
        }

        /// <summary>只改内存：写技能类别（0..11）。对应旧 <c>sh_human_set_skill_cat</c>。</summary>
        public int SetSkillCat(int cls, int i, int v)
        {
            int off = SkillOff(cls, i);
            if (off < 0) return ErrBadArg;
            if (v < 0 || v > 11) return ErrRange;
            ByteUtil.SetU8(_data, off + 0x02, v);
            return 0;
        }

        /// <summary>只改内存：写真半径 Range（+0x10，0..99）。对应旧 <c>sh_human_set_skill_range</c>。</summary>
        public int SetSkillRange(int cls, int i, int v)
        {
            int off = SkillOff(cls, i);
            if (off < 0) return ErrBadArg;
            if (v < 0 || v > 99) return ErrRange;
            ByteUtil.SetU8(_data, off + 0x10, v);
            return 0;
        }

        /// <summary>只改内存：写特效编号 Aoe（+0x06，0..999）。对应旧 <c>sh_human_set_skill_aoe</c>。</summary>
        public int SetSkillAoe(int cls, int i, int v)
        {
            int off = SkillOff(cls, i);
            if (off < 0) return ErrBadArg;
            if (v < 0 || v > 999) return ErrRange;
            ByteUtil.SetU16(_data, off + 0x06, v);
            return 0;
        }

        /// <summary>只改内存：写阶段 1 特效（+0x18，0..999）。</summary>
        public int SetSkillStage1Effect(int cls, int i, int v)
        {
            int off = SkillOff(cls, i);
            if (off < 0) return ErrBadArg;
            if (v < 0 || v > 999) return ErrRange;
            ByteUtil.SetU16(_data, off + 0x18, v);
            return 0;
        }

        /// <summary>只改内存：写阶段 2 特效（+0x1A，0..999）。</summary>
        public int SetSkillStage2Effect(int cls, int i, int v)
        {
            int off = SkillOff(cls, i);
            if (off < 0) return ErrBadArg;
            if (v < 0 || v > 999) return ErrRange;
            ByteUtil.SetU16(_data, off + 0x1A, v);
            return 0;
        }

        /// <summary>只改内存：写射程 Reach（+0x0D，0..99）。对应旧 <c>sh_human_set_skill_reach</c>。</summary>
        public int SetSkillReach(int cls, int i, int v)
        {
            int off = SkillOff(cls, i);
            if (off < 0) return ErrBadArg;
            if (v < 0 || v > 99) return ErrRange;
            ByteUtil.SetU8(_data, off + 0x0D, v);
            return 0;
        }

        /// <summary>只改内存：写附加状态 1 概率（+0x0A，0..100）。对应旧 <c>sh_human_set_skill_status</c>。</summary>
        public int SetSkillStatus(int cls, int i, int v)
        {
            int off = SkillOff(cls, i);
            if (off < 0) return ErrBadArg;
            if (v < 0 || v > 100) return ErrRange;
            ByteUtil.SetU8(_data, off + 0x0A, v);
            return 0;
        }

        /// <summary>只改内存：写命中修正（+0x14，-999..999，按 s16 存）。对应旧 <c>sh_human_set_skill_hit</c>。</summary>
        public int SetSkillHit(int cls, int i, int v)
        {
            int off = SkillOff(cls, i);
            if (off < 0) return ErrBadArg;
            if (v < -999 || v > 999) return ErrRange;
            ByteUtil.SetS16(_data, off + 0x14, v);
            return 0;
        }

        /// <summary>只改内存：写暴击修正（+0x16，0..999）。对应旧 <c>sh_human_set_skill_crit</c>。</summary>
        public int SetSkillCrit(int cls, int i, int v)
        {
            int off = SkillOff(cls, i);
            if (off < 0) return ErrBadArg;
            if (v < 0 || v > 999) return ErrRange;
            ByteUtil.SetU16(_data, off + 0x16, v);
            return 0;
        }

        /// <summary>
        /// 只改内存：写攻击段表（+0x1C 起）。seg 0..4、field 0..2、值 0..9999；参数非法 -1、超范围 -2。
        /// 对应旧 <c>sh_human_set_skill_seg</c>（Q10 放开到 5 段；前 4 段行为不变）。
        /// </summary>
        public int SetSkillSeg(int cls, int i, int seg, int field, int v)
        {
            int off = SkillOff(cls, i);
            if (off < 0 || seg < 0 || seg > 4 || field < 0 || field > 2) return ErrBadArg;
            if (v < 0 || v > 9999) return ErrRange;
            ByteUtil.SetU16(_data, off + 0x1C + seg * 6 + field * 2, v);
            return 0;
        }

        /// <summary>只改内存：写动作组号（+0x03，0..255）。旧 C 未暴露（扩展）。</summary>
        public int SetSkillAction(int cls, int i, int v)
        {
            int off = SkillOff(cls, i);
            if (off < 0) return ErrBadArg;
            if (v < 0 || v > 255) return ErrRange;
            ByteUtil.SetU16(_data, off + 0x03, v);
            return 0;
        }

        /// <summary>只改内存：写技能威力（+0x08，s16 全范围）。旧 C 未暴露（扩展）。</summary>
        public int SetSkillPower(int cls, int i, int v)
        {
            int off = SkillOff(cls, i);
            if (off < 0) return ErrBadArg;
            if (v < -32768 || v > 32767) return ErrRange;
            ByteUtil.SetS16(_data, off + 0x08, v);
            return 0;
        }

        /// <summary>只改内存：写最小射程（+0x0C，0..99）。旧 C 未暴露（扩展）。</summary>
        public int SetSkillMinReach(int cls, int i, int v)
        {
            int off = SkillOff(cls, i);
            if (off < 0) return ErrBadArg;
            if (v < 0 || v > 99) return ErrRange;
            ByteUtil.SetU8(_data, off + 0x0C, v);
            return 0;
        }

        /// <summary>
        /// 某职业隐藏技条数（旧 <c>sh_human_skill_hidden_count</c>；越界 id 返回 -1）。
        /// </summary>
        public int SkillHiddenCount(int id)
        {
            if (!ValidId(id)) return ErrBadArg;
            int n = SkillCount(id);
            int c = 0;
            for (int i = 0; i < n && i < SkillMax; i++)
            {
                int off = SkillOff(id, i);
                if (off >= 0 && _data[off + 0x05] != 0) c++;
            }
            return c;
        }

        /// <summary>
        /// 整条导入：把本实例（源）<paramref name="srcCls"/> 职业第 <paramref name="srcI"/> 条 58 B 子项
        /// 原样复制到 <paramref name="dst"/> 的 <paramref name="dstCls"/> 职业第 <paramref name="dstI"/> 条。
        /// <para>同实例内复制也允许（按 memmove 语义处理重叠）。成功 0 / 参数或越界 -1。</para>
        /// 对应旧 C：<c>sh_human_skill_copy</c>。
        /// </summary>
        public int SkillCopy(ShHuman dst, int dstCls, int dstI, int srcCls, int srcI)
        {
            if (dst == null) return ErrBadArg;
            int doff = dst.SkillOff(dstCls, dstI);
            int soff = SkillOff(srcCls, srcI);
            if (doff < 0 || soff < 0) return ErrBadArg;

            // Buffer.BlockCopy 对重叠区域的行为等价于 memmove（旧实现用 memmove）。
            Buffer.BlockCopy(_data, soff, dst._data, doff, Sub);
            return 0;
        }

        // ------------------------------------------------------------------ SE 统计

        /// <summary>
        /// 使用某个特效/SE 编号（子项 +0x06）的技能条数。越界编号返回 0。
        /// 对应旧 <c>sh_se_used_count</c>（旧实现读构建期 <c>SH_SE_COUNT[100]</c>）。
        /// </summary>
        public static int SeUsedCount(int se)
        {
            if (se < 0 || se > 99) return 0;
            return _seUsedCount[se];
        }

        /// <summary>
        /// 首次使用该编号的技能的 sid；无则 0（越界编号 -1）。对应旧 <c>sh_se_first_sid</c>。
        /// </summary>
        public static int SeFirstSid(int se)
        {
            if (se < 0 || se > 99) return ErrBadArg;
            return _seFirstSid[se];
        }

        /// <summary>
        /// 首次使用该编号的技能所属职业 id；无则 0（越界编号 -1）。对应旧 <c>sh_se_first_class</c>。
        /// </summary>
        public static int SeFirstClass(int se)
        {
            if (se < 0 || se > 99) return ErrBadArg;
            return _seFirstClass[se];
        }

        // ------------------------------------------------------------------ 定位 / 备份 / 写盘

        /// <summary>
        /// 从存档路径推导 HUMAN.HUM 的完整路径；找不到返回 null。
        /// <para>候选顺序沿用旧 <c>sh_human_locate</c>：<c>&lt;存档目录&gt;\..\Data\</c>、
        /// <c>&lt;存档目录&gt;\Data\</c>、<c>&lt;存档目录&gt;\</c>（由 <see cref="GameLocator"/> 实现）。</para>
        /// </summary>
        public static string Locate(string savePath)
        {
            if (string.IsNullOrEmpty(savePath)) return null;
            try
            {
                return GameLocator.LocateHuman(savePath);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// 备份到同目录 <c>&lt;原名&gt;_YYYYMMDD-HHMMSS.bak</c>（不覆盖已有文件）。
        /// <para>成功 0 且 <paramref name="path"/> = 备份完整路径；失败 -1（<paramref name="path"/> = null）。
        /// 对应旧 C：<c>sh_human_backup</c>。内存加载（无路径）的实例一律 -1。</para>
        /// </summary>
        public int Backup(out string path)
        {
            path = null;
            if (_data == null || string.IsNullOrEmpty(_path)) return ErrBadArg;
            try
            {
                path = FileIo.MakeSiblingBackup(_path);
                return 0;
            }
            catch (Exception)
            {
                path = null;
                return ErrBadArg;
            }
        }

        /// <summary>
        /// 原子写盘 + 重读校验。
        /// <para>流程：<see cref="FileIo.WriteAtomic"/>（先写 .tmp、校验长度、覆盖目标）→
        /// 重新 <see cref="Load"/> → 校验文件长度、count、每条 15 个可编辑字段与全部技能子项。</para>
        /// <para>成功 0；-1 写盘失败（无路径 / IO 错误）；-2 写入后重读校验失败。
        /// 对应旧 C：<c>sh_human_write</c>。<b>调用方必须先 <see cref="Backup"/> 成功再调本方法。</b></para>
        /// </summary>
        public int Write()
        {
            if (_data == null || string.IsNullOrEmpty(_path)) return ErrBadArg;

            try
            {
                FileIo.WriteAtomic(_path, _data);
            }
            catch (Exception)
            {
                return ErrBadArg;
            }

            ShHuman chk;
            int rc = Load(_path, out chk);
            if (rc != 0 || chk == null) return ErrRange;
            if (chk.DataSize != DataSize || chk.Count != Count) return ErrRange;
            if (!SameEditableValues(chk)) return ErrRange;
            return 0;
        }

        /// <summary>
        /// 换读出（<paramref name="other"/>）与内存逐字段比对——7 组基础/成长、基础移动、
        /// 每条技能子项的全部标量字段（含只读的阶段 1/2 特效与 4×3 段表）。
        /// </summary>
        private bool SameEditableValues(ShHuman other)
        {
            if (other == null || other.Count != Count || other.DataSize != DataSize) return false;

            for (int id = 0; id < Count; id++)
            {
                for (int f = 0; f < (int)HumanField.Count; f++)
                {
                    HumanField hf = (HumanField)f;
                    if (Base(id, hf) != other.Base(id, hf)) return false;
                    if (Growth(id, hf) != other.Growth(id, hf)) return false;
                }
                if (Move(id) != other.Move(id)) return false;

                int n = SkillCount(id);
                for (int i = 0; i < n; i++)
                {
                    if (SkillSid(id, i) != other.SkillSid(id, i)
                        || SkillLevel(id, i) != other.SkillLevel(id, i)
                        || SkillHidden(id, i) != other.SkillHidden(id, i)
                        || SkillCost(id, i) != other.SkillCost(id, i)
                        || SkillRange(id, i) != other.SkillRange(id, i)
                        || SkillAoe(id, i) != other.SkillAoe(id, i)
                        || SkillStage1Effect(id, i) != other.SkillStage1Effect(id, i)
                        || SkillStage2Effect(id, i) != other.SkillStage2Effect(id, i)
                        || SkillReach(id, i) != other.SkillReach(id, i)
                        || SkillStatus(id, i) != other.SkillStatus(id, i)
                        || SkillHit(id, i) != other.SkillHit(id, i)
                        || SkillCrit(id, i) != other.SkillCrit(id, i)
                        || SkillCat(id, i) != other.SkillCat(id, i))
                    {
                        return false;
                    }
                    for (int seg = 0; seg < 4; seg++)
                    {
                        for (int fd = 0; fd < 3; fd++)
                        {
                            if (SkillSeg(id, i, seg, fd) != other.SkillSeg(id, i, seg, fd)) return false;
                        }
                    }
                }
            }
            return true;
        }
    }
}
