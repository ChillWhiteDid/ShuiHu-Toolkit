using System;

namespace ShuiHuEdit.Core
{
    /// <summary>
    /// 存档角色字段。值与旧 <c>save.h</c> 的 <c>sh_field</c> 枚举一一对应，
    /// 同时是 <see cref="SaveFields.Offset"/> / <see cref="SaveFields.Max"/> 的下标。
    ///
    /// <para>坐标口径（报告 §4.29.1）：所有偏移都相对<b>锚点</b>，
    /// 锚点 =「体力当前 / 体力上限 / 气力当前 / 气力上限」四连 u16 的起点；
    /// 单位对象起点 = 锚点 − 0x40，所以 <c>rel −28</c> 等价于 <c>unit+0x24</c>。</para>
    /// </summary>
    public enum ShField
    {
        /// <summary>类型 id（0=武龍 … 17=劉唐，≥18 为 NPC/杂兵）。rel −28 = unit+0x24。</summary>
        Id = 0,

        /// <summary>等级（1..30）。rel −4 = unit+0x3C。</summary>
        Level,

        /// <summary>生命当前值。rel +0 = unit+0x40。</summary>
        Hp,

        /// <summary>生命上限。rel +2 = unit+0x42。</summary>
        HpMax,

        /// <summary>气力当前值。rel +4 = unit+0x44。</summary>
        Mp,

        /// <summary>气力上限。rel +6 = unit+0x46。</summary>
        MpMax,

        /// <summary>攻击。rel +8 = unit+0x48（顺序由报告 §4.30 探针实验确定）。</summary>
        Atk,

        /// <summary>防御。rel +10 = unit+0x4A。</summary>
        Def,

        /// <summary>命中。rel +12 = unit+0x4C。</summary>
        Hit,

        /// <summary>敏捷。rel +14 = unit+0x4E。</summary>
        Agi,

        /// <summary>必杀。rel +16 = unit+0x50。</summary>
        Crit,

        /// <summary>经验当前值。rel +54。</summary>
        Exp,

        /// <summary>升级所需经验。rel +56。</summary>
        ExpNext,

        /// <summary>移动力（派生值：职业基础 + 加成 + 装备；改它会同步 rel +36 / rel +76）。rel +74 = unit+0x8A。</summary>
        Move,

        /// <summary>字段个数（不是真字段；用作数组长度与越界判据）。</summary>
        Count
    }

    /// <summary>
    /// 存档结构常量。旧 <c>save.h</c> / <c>save.c</c> 的 <c>SH_*</c> 宏与 <c>#define</c> 的对应物。
    /// </summary>
    public static class SaveLayout
    {
        /// <summary>最多解析的单位数。对应旧 <c>SH_MAX_UNITS</c>。</summary>
        public const int MaxUnits = 256;

        /// <summary>装备/物品槽数。对应旧 <c>SH_SLOT_COUNT</c>。</summary>
        public const int SlotCount = 7;

        /// <summary>隐藏技标志块最多回溯的字节数。对应旧 <c>SH_HIDDEN_MAX</c>。</summary>
        public const int HiddenMax = 8;

        /// <summary>
        /// 存档记录里「技能标志数组」相对锚点的起点（锚点 +231）。数组长度 = 该职业技能条数
        /// （HUMAN.HUM 记录 +0x2D）；0=可用/已领悟，1=未领悟。隐藏技是其中 HUMAN 隐藏标志为 1
        /// 的那些下标，不一定在数组末尾（如楊志职业 14：7 条技能中下标 1..3 为隐藏技）。
        /// </summary>
        public const int SkillFlagsRel = 231;

        /// <summary>槽区相对锚点的偏移。对应旧 <c>SH_SLOT_BASE</c>（报告 §4.28：锚点 +102 起 7 个 10 B 槽）。</summary>
        public const int SlotBase = 102;

        /// <summary>每格槽的字节数。对应旧 <c>SH_SLOT_STRIDE</c>。</summary>
        public const int SlotStride = 10;

        /// <summary>移动加成（unit+0x64）相对锚点的偏移。对应旧 <c>SH_MOVE_BONUS_REL</c>。</summary>
        public const int MoveBonusRel = 36;

        /// <summary>本回合剩余移动力（unit+0x8C）相对锚点的偏移。对应旧 <c>SH_MOVE_LEFT_REL</c>。</summary>
        public const int MoveLeftRel = 76;

        /// <summary>槽内槽位缓存的「攻击」偏移（槽内 +2）。对应旧 <c>SH_CACHE_ATK</c> 的落点，取自 GOODS +76。</summary>
        public const int CacheAtkDelta = 2;

        /// <summary>槽内槽位缓存的「防御」偏移（槽内 +6）。对应旧 <c>SH_CACHE_DEF</c> 的落点，取自 GOODS +84。</summary>
        public const int CacheDefDelta = 6;

        /// <summary>槽位缓存 4 项的 GOODS 源偏移（+76 攻击 / +82 / +84 防御 / +90）。</summary>
        public static readonly int[] SlotCacheGoodsOffsets = { 76, 82, 84, 90 };

        /// <summary>金钱：u32 LE @ 文件偏移 0x1B（报告 §4.26）。</summary>
        public const int MoneyOffset = 0x1B;

        /// <summary>关卡号：u16 @ 文件偏移 13（报告 §4.36.1）。</summary>
        public const int LevelOffset = 0x0D;

        /// <summary>队别（unit+0x3B）相对锚点的偏移：锚点 −5（报告 §4.35.3：0=我方 / 1=中立 / 2=敌方）。</summary>
        public const int TeamOffset = -5;

        /// <summary>锚点扫描起点。对应旧 <c>SH_SCAN_START</c>（跳过 21 B 头与头部对象表）。</summary>
        public const int ScanStart = 0x100;

        /// <summary>相邻两个已接受锚点的最小间距（去重同一条记录的重复匹配）。对应旧 <c>SH_SCAN_GAP</c>。</summary>
        public const int ScanGap = 0x60;

        /// <summary>存档最小长度（21 B 头 + 至少一条记录）。对应旧 <c>sh_load</c> 的 0x20 判定。</summary>
        public const int MinSize = 0x20;

        /// <summary>锚点判定：生命/气力上限必须严格大于该值。对应旧 <c>SH_HP_MIN</c>。</summary>
        public const int HpMin = 30;

        /// <summary>锚点判定：生命/气力上限必须严格小于该值。对应旧 <c>SH_HP_MAX</c>。</summary>
        public const int HpBound = 600;

        /// <summary>锚点判定：类型 id 上限（排除错位假锚点）。对应旧 <c>SH_ID_MAX</c>。</summary>
        public const int IdMax = 40;

        /// <summary>锚点判定：等级上限（同时也是可写等级上限）。对应旧 <c>SH_LEVEL_MAX</c>。</summary>
        public const int LevelMax = 30;

        /// <summary>锚点判定：五项战斗属性上限。对应旧 <c>SH_STAT_MAX</c>。</summary>
        public const int StatMax = 255;

        /// <summary>隐藏技标志块搜索区间的起点（锚点 +230）。</summary>
        public const int HiddenSearchFrom = 230;

        /// <summary>隐藏技标志块搜索区间的终点（锚点 +270，不含）。</summary>
        public const int HiddenSearchTo = 270;

        /// <summary>槽位缓存选择器：攻击（对应旧 <c>SH_CACHE_ATK</c> = 0）。</summary>
        public const int CacheAtk = 0;

        /// <summary>槽位缓存选择器：防御（对应旧 <c>SH_CACHE_DEF</c> = 1）。</summary>
        public const int CacheDef = 1;
    }

    /// <summary>
    /// 字段元数据：偏移表 / 取值范围 / 中文标签 / CLI 名。
    /// 对应旧 <c>save.c</c> 的 <c>s_field_rel</c>、<c>s_field_label</c>、<c>sh_field_max</c>、<c>parse_field</c>。
    /// </summary>
    public static class SaveFields
    {
        /// <summary>字段个数（= <c>(int)ShField.Count</c> = 14）。</summary>
        public const int FieldCount = (int)ShField.Count;

        /// <summary>各字段相对锚点的偏移（旧 <c>s_field_rel</c>；报告 §4.29.1 的 rel 口径）。</summary>
        private static readonly int[] Rel =
        {
            -28,    // Id
            -4,     // Level
            0, 2,   // Hp / HpMax
            4, 6,   // Mp / MpMax
            8, 10, 12, 14, 16,  // Atk / Def / Hit / Agi / Crit
            54, 56, // Exp / ExpNext
            74      // Move
        };

        /// <summary>
        /// CLI 字段名（与旧 CLI <c>-set</c> 的 <c>level hp hpmax mp mpmax atk def hit agi crit exp expnext move</c> 一致）。
        /// <see cref="ShField.Id"/> 留 <c>null</c>：旧 CLI 的 <c>-set</c> 不接受改类型 id（避免把角色改成别的职业）。
        /// </summary>
        private static readonly string[] CliNameByField =
        {
            null, "level", "hp", "hpmax", "mp", "mpmax", "atk", "def",
            "hit", "agi", "crit", "exp", "expnext", "move"
        };

        /// <summary>全部字段（不含 <see cref="ShField.Count"/>）。</summary>
        public static readonly ShField[] All =
        {
            ShField.Id, ShField.Level, ShField.Hp, ShField.HpMax, ShField.Mp, ShField.MpMax,
            ShField.Atk, ShField.Def, ShField.Hit, ShField.Agi, ShField.Crit,
            ShField.Exp, ShField.ExpNext, ShField.Move
        };

        /// <summary>字段是否在枚举的有效范围内（不含 <see cref="ShField.Count"/>）。</summary>
        public static bool IsValid(ShField f)
        {
            int v = (int)f;
            return v >= 0 && v < FieldCount;
        }

        /// <summary>
        /// 字段相对<b>锚点</b>的字节偏移；非法字段返回 0。对应旧 <c>sh_field_offset</c>。
        /// </summary>
        public static int Offset(ShField f)
        {
            return IsValid(f) ? Rel[(int)f] : 0;
        }

        /// <summary>字段中文标签；非法字段返回 <c>"?"</c>。对应旧 <c>sh_field_label</c>（标签数据在 <see cref="NamesData.FieldLabels"/>）。</summary>
        public static string Label(ShField f)
        {
            return NamesData.FieldLabel((int)f);
        }

        /// <summary>
        /// 字段允许写入的上限；未知字段返回 65535。对应旧 <c>sh_field_max</c>。
        /// 生命/气力上限 510 是游戏内夹取值，五项属性与移动 255，等级 30，经验类不夹（u16 满量程）。
        /// </summary>
        public static int Max(ShField f)
        {
            switch (f)
            {
                case ShField.Level: return SaveLayout.LevelMax;          // 30
                case ShField.Hp:
                case ShField.HpMax:
                case ShField.Mp:
                case ShField.MpMax: return 510;                          // 游戏代码夹取值
                case ShField.Atk:
                case ShField.Def:
                case ShField.Hit:
                case ShField.Agi:
                case ShField.Crit: return SaveLayout.StatMax;            // 255
                case ShField.Move: return 255;                           // unit+0x8A 按 char 写入
                case ShField.Exp:
                case ShField.ExpNext: return 65535;
                default: return 65535;
            }
        }

        /// <summary>
        /// 字段的 CLI 名（旧 CLI <c>-set</c> 的口径）；<see cref="ShField.Id"/> 返回 <c>"id"</c>（仅供显示），
        /// 其余按旧 <c>parse_field</c> 的小写名。
        /// </summary>
        public static string CliName(ShField f)
        {
            if (!IsValid(f)) return "?";
            string n = CliNameByField[(int)f];
            return n ?? "id";
        }

        /// <summary>
        /// 解析旧 CLI 的字段名（小写、区分大小写，与旧 <c>parse_field</c> 的 <c>strcmp</c> 一致）。
        /// <see cref="ShField.Id"/> 不在可解析范围内（旧 CLI 不支持改 id）。
        /// </summary>
        public static bool TryParseCliName(string name, out ShField field)
        {
            field = ShField.Count;
            if (name == null) return false;
            for (int i = 0; i < CliNameByField.Length; i++)
            {
                if (CliNameByField[i] != null && string.Equals(CliNameByField[i], name, StringComparison.Ordinal))
                {
                    field = (ShField)i;
                    return true;
                }
            }
            return false;
        }
    }
}
