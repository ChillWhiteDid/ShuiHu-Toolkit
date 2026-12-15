using System;
using System.IO;

namespace ShuiHuEdit.Core
{
    /// <summary>
    /// GOODS.DAB 记录内可编辑的 7 个数值字段。对应旧 C <c>goodsfile.h</c> 的 <c>sh_goods_field</c>
    /// （<c>SH_GF_ATK</c> … <c>SH_GF_MPMAX</c>，末项 <c>SH_GF_COUNT</c>）。
    ///
    /// <para>偏移与语义见分析报告 §4.18「GOODS 数值区字段实测」与 §4.34.5「U12：GOODS 剩余字段全部定名」。
    /// 枚举序号就是旧 <c>sh_goods_field</c> 的值（CLI 的 <c>-goods-set &lt;id&gt; &lt;field&gt;</c> 用
    /// <see cref="ShGoods.FieldKey"/> 匹配字符串，但内部循环仍按本枚举 0..Count−1 走），**不要重排**。</para>
    /// </summary>
    public enum GoodsField
    {
        /// <summary>+76 u16 攻击力（装备永久值；药酒类则作临时加成值，报告 §4.34.5）。</summary>
        Atk = 0,

        /// <summary>+84 u16 防御力（装备永久值）。</summary>
        Def,

        /// <summary>
        /// +96 u16 敏捷。旧 API 按 u16 读；数据里重甲类存 s16 负修正
        /// （如 107 鑲銀生鐵甲 = 0xFFF6 → −10），本实现保持旧读法，见 <see cref="ShGoods"/> 类型注释。
        /// </summary>
        Agi,

        /// <summary>+100 u16 必殺。同 <see cref="Agi"/>：旧 API 按 u16 读（51 月牙鏟 = 0xFFFB → −5）。</summary>
        Crit,

        /// <summary>+104 s16 移动力加成（**有符号**，实测存在 −1 / −2；报告 §4.18 v1.39 修正）。</summary>
        Move,

        /// <summary>+110 u16 体力上限加成（→ 单位 <c>+0x42</c>；旧文件名「最大体力」）。</summary>
        HpMax,

        /// <summary>+112 u16 气力上限加成（→ 单位 <c>+0x46</c>；旧文件名「最大气力」）。</summary>
        MpMax,

        /// <summary>字段个数（旧 <c>SH_GF_COUNT</c> = 7）。</summary>
        Count
    }

    /// <summary>
    /// 道具归一化类别。对应旧 C <c>goods.h</c> 的 <c>SH_KIND_WEAPON</c> / <c>SH_KIND_ARMOR</c> /
    /// <c>SH_KIND_HAT</c> / <c>SH_KIND_ITEM</c>；判据见 <see cref="ShGoods.Kind"/>。
    /// </summary>
    public static class GoodsKinds
    {
        /// <summary>武器 / 拳套类（GOODS 记录 +0 &lt; 13）。</summary>
        public const int Weapon = 0;

        /// <summary>衣服（记录 +0 == 13）。</summary>
        public const int Armor = 1;

        /// <summary>帽子（记录 +0 == 14）。</summary>
        public const int Hat = 2;

        /// <summary>消耗品 / 特殊（记录 +0 &gt;= 15，以及越界 id 的兜底）。</summary>
        public const int Item = 3;
    }

    /// <summary>
    /// 道具表 <c>Data\GOODS.DAB</c> 的读取 / 校验 / 数值字段读写 / 名称与说明解码 / 安全写盘。
    ///
    /// <para>对应旧 C：<c>goodsfile.c</c> 的 <c>sh_goods_load</c> / <c>sh_goods_get</c> / <c>sh_goods_set</c> /
    /// <c>sh_goods_get_u16</c> / <c>sh_goods_locate</c> / <c>sh_goods_backup</c> / <c>sh_goods_write</c>
    /// 与结构体 <c>sh_goods</c>；以及 <c>goods.c</c> 的 <c>sh_item_name</c> / <c>sh_item_desc</c> /
    /// <c>sh_item_eqtype</c> / <c>sh_item_major</c> / <c>sh_item_move</c> / <c>sh_item_kind</c> /
    /// <c>sh_kind_label</c> / <c>sh_slot_kind</c>。</para>
    ///
    /// <para><b>格式</b>（分析报告 §4.9.3「GOODS（道具表）」；本机 200 条 / 39,611 B）：
    /// 11 B 头 <c>'G','O','O',0</c> + <c>u8 ver(=1)</c> + <c>u16 count(=200)</c> + <c>u32 数据偏移(=11)</c>，
    /// 之后 N 条 198 B 定长记录，<c>size == 11 + 198 × N</c>。<b>id 为 1 基</b>（id − 1 = 记录下标；0 = 空槽）。</para>
    ///
    /// <code>
    /// +0     u8     子类型 / 装备类型（实测取值 0..10、13、14、15..24；goods.h 的类别判据）
    /// +1     u8     大类（实测只有 0/1/2/4/5；报告 §4.18，FUN_00414a40 按它过滤「物品大类」）
    /// +2     u16    记录下标（**0 基**：全 200 条 == id − 1；报告 §4.9.3 写作「记录 id，与序号一致」）
    /// +4     u16    记录下标的副本（非空槽 == id − 1；8 条全零空槽记录处为 0）
    /// +6     char[20]  名称（Big5 / cp950，NUL 终止；实测最长 11 B）
    /// +26    说明文本（Big5，NUL 终止；实测可越过报告所说的 +46「第三文本字段」直到 +65，最长 39 B）
    /// +66..  +197   数值区（u16 数组，高字节多数为 0）
    ///   +76  u16 攻击力        +84  u16 防御力      +96  u16 敏捷
    ///   +100 u16 必殺          +104 s16 移动力加成  +110 u16 体力上限加成
    ///   +112 u16 气力上限加成
    ///   +146 13×u16 升级 / 合成链 A、+172 13×u16 链 B（报告 §4.18.1 / §4.34.5；本模块不解码）
    /// </code>
    ///
    /// <para><b>与旧实现的差异（决策 D-T2）</b>：名称与说明**运行时从 GOODS.DAB 用 Big5(cp950) 解码**
    /// （<see cref="TextCodec.DecodeBig5Z"/>），不再像旧实现那样由 <c>tools\gen_data.py</c> 在构建期把
    /// 200 条名字 / 说明编译进 <c>items_data.c</c>。好处：用户换一份 GOODS.DAB 也能正确显示，
    /// 且不需要维护第二份数据；代价：显示名字必须能读到 GOODS.DAB（旧实现离线也有一份名字表）。</para>
    ///
    /// <para><b>已知语义边界</b>（保持旧 API、只在此记录）：<c>+96</c> / <c>+100</c> 在数据里对重甲 / 重兵器
    /// 存的是 s16 负修正（107 鑲銀生鐵甲 <c>+96 = 0xFFF6</c> → −10、51 月牙鏟 <c>+100 = 0xFFFB</c> → −5），
    /// 但旧 API 一律按 u16 读，<see cref="Get"/> 会返回 65,526 这类值，<see cref="FieldMax"/> 又限制为 255。
    /// 本实现**保持旧行为**（兼容优先），未擅自改成有符号；若后续要支持「重甲减敏捷」编辑，
    /// 需另行决策要不要加一对 s16 访问器。</para>
    ///
    /// <para><b>数据安全</b>：GOODS.DAB 是**游戏本体数据**——改它**所有存档一起受影响**，且游戏不重启不生效。
    /// <see cref="Write"/> 流程 = 备份（未显式 <see cref="Backup"/> 时自动兜底）→
    /// <see cref="FileIo.WriteAtomic"/>（写 <c>.tmp</c> + 校验长度 + 覆盖）→ 重读校验（大小、count、
    /// 全 N 条 × 7 字段）。旧 C 的 <c>sh_goods_write</c> 本身<b>不</b>备份，由 CLI 先调 <c>sh_goods_backup</c>；
    /// 本实现保留该顺序的语义——显式备份过的那一次会被复用，不重复生成备份文件。</para>
    ///
    /// <para><b>返回码</b>（数值与旧 C 一致）：<c>0</c> 成功。<see cref="Load"/>：<c>-1</c> 打不开 / 读失败、
    /// <c>-2</c> 文件太小（&lt; 11 + 198）、<c>-3</c> 内存不足、<c>-4</c> 长度不是 <c>11 + n×198</c>。
    /// <see cref="Set"/>：<c>-1</c> 参数非法（id 或字段）、<c>-2</c> 数值超出 <see cref="FieldMin"/> /
    /// <see cref="FieldMax"/>。 <see cref="Backup"/> / <see cref="Write"/>：<c>-1</c> 失败、<c>-2</c> 写后校验不一致。
    /// <see cref="Get"/> / <see cref="GetU16"/> 越界**返回 0**（旧 C 的哨兵值，<b>不是</b>错误码）。</para>
    ///
    /// <para><b>静态方法的两处约定</b>：旧 C 的 <c>sh_item_kind</c> 读的是编译期表（<c>items_data.c</c>），
    /// 没有实例参数；C# 版在每次成功 <see cref="Load"/> 后按同一规则把各类别缓存到静态数组，因此
    /// <see cref="Kind"/> 只反映「最近一次成功加载」的那一份（与 HUMAN 模块的 SE 统计缓存同一约定）。
    /// <see cref="KindLabel"/> / <see cref="SlotKind"/> 是纯函数，不依赖数据。</para>
    /// </summary>
    public sealed class ShGoods
    {
        /// <summary>文件头长度（11 B，旧 <c>SH_GOODS_HEAD</c>）。</summary>
        public const int Head = 11;

        /// <summary>单条记录长度（198 B，旧 <c>SH_GOODS_REC</c>）。</summary>
        public const int Rec = 198;

        /// <summary>记录数上限（旧 <c>SH_GOODS_MAX</c>；超过时 <see cref="Count"/> 被夹到 200，文件字节不截断）。</summary>
        public const int Max = 200;

        /// <summary>Load：打不开 / 读失败。</summary>
        private const int ErrOpen = -1;

        /// <summary>Load：文件太小（小于一条记录 + 头）。</summary>
        private const int ErrTooSmall = -2;

        /// <summary>Load：内存不足。</summary>
        private const int ErrNoMemory = -3;

        /// <summary>Load：长度不是 <c>11 + n×198</c>。</summary>
        private const int ErrLayout = -4;

        /// <summary>Set / Backup / Write：参数非法。</summary>
        private const int ErrBadArg = -1;

        /// <summary>Set / Write：数值超范围、写后校验不一致。</summary>
        private const int ErrRange = -2;

        /// <summary>名称字段在记录内的偏移（char[20]）。</summary>
        private const int NameOff = 6;

        /// <summary>名称字段宽度（20 B；实测最长 11 B，含 3 个 ASCII 的 id 62「108魔星草人」）。</summary>
        private const int NameLen = 20;

        /// <summary>说明字段在记录内的偏移。</summary>
        private const int DescOff = 26;

        /// <summary>
        /// 说明字段可读窗口（40 B，即 +26..+65，到数值区起点 +66 为止）。
        /// <para>报告 §4.9.3 把 +46 起的 20 B 当成「第三文本字段（多数为空）」，实测是**说明的续行**：
        /// 19 条长说明（&gt; 20 B，最长 39 B）越过 +46 才遇 NUL，且 +26..+65 区内除说明外全为 0。
        /// 旧构建期生成器 <c>gen_data.py</c> 只取 34 B：6 条超长说明里 2 条被截在双字节中间（出替换符）、
        /// 另 4 条丢尾巴；本实现按 §4.18.3「NUL 结尾」读满 40 B 窗口，6 条全部完整解码。</para>
        /// </summary>
        private const int DescLen = 40;

        /// <summary>
        /// 归一化类别缓存（长度 = 最近一次成功 Load 的 <see cref="Count"/>，下标 = id − 1）。
        /// 旧实现是构建期常量表，见 <see cref="Kind"/>。
        /// </summary>
        private static int[] _kindCache;

        /// <summary>整个文件字节（只有 <see cref="Load"/> 能建立实例，故非 null）。</summary>
        private byte[] _data;

        /// <summary>来源文件路径。</summary>
        private string _path;

        /// <summary>最近一次 <see cref="Backup"/> 是否已经给下一次 <see cref="Write"/> 备过份。</summary>
        private bool _backupCoversNextWrite;

        /// <summary>只能通过 <see cref="Load"/> 取得实例（旧 C 的 <c>sh_goods</c> 也只有 load 填充这一条路径）。</summary>
        private ShGoods()
        {
        }

        // ------------------------------------------------------------------ 结构字段

        /// <summary>
        /// 记录数（旧 <c>g-&gt;count</c>）。由文件长度算出（<c>(size − 11) / 198</c>），
        /// 超过 <see cref="Max"/> 时按旧 C 夹到 200（文件字节仍完整保留，<see cref="Write"/> 照原长度写回）。
        /// </summary>
        public int Count;

        /// <summary>来源文件完整路径（旧 <c>g-&gt;path</c>）。</summary>
        public string Path
        {
            get { return _path; }
        }

        /// <summary>文件总长度（旧 <c>g-&gt;size</c>，等于 <c>11 + 198 × 记录总数</c>）。</summary>
        public int Size
        {
            get { return _data == null ? 0 : _data.Length; }
        }

        /// <summary>取内部字节副本（测试 / 导入导出 / 将来的撤销栈用；改副本不影响实例）。</summary>
        public byte[] ToArray()
        {
            if (_data == null) return new byte[0];
            byte[] copy = new byte[_data.Length];
            Buffer.BlockCopy(_data, 0, copy, 0, _data.Length);
            return copy;
        }

        // ------------------------------------------------------------------ 载入

        /// <summary>
        /// 读入整个 GOODS.DAB。对应旧 C <c>sh_goods_load</c>。
        ///
        /// <para>校验顺序与旧 C 完全一致：先判文件能否打开 / 长度，再按
        /// <c>(size − 11) % 198 == 0</c> 推记录数。<b>不校验</b>头里的 <c>'GOO\0'</c> / ver / count
        /// ——旧 C 也不校验（只把 count 字段当装饰），这里保持同样的宽松度以免改变错误码语义。</para>
        /// </summary>
        /// <param name="path">文件路径；null / 空串视为打不开。</param>
        /// <param name="g">成功时为解析结果；失败时为 null。</param>
        /// <returns>0 成功；-1 打不开 / 读失败；-2 文件太小（&lt; 209 B）；-3 内存不足；
        /// -4 长度不是 <c>11 + n×198</c>。</returns>
        public static int Load(string path, out ShGoods g)
        {
            g = null;
            if (string.IsNullOrEmpty(path)) return ErrOpen;

            // 旧 C 是 fseek/ftell 先看长度再 malloc/fread：小文件不进内存、给出 -2。
            long length;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) return ErrOpen;
                length = info.Length;
            }
            catch (Exception)
            {
                // 路径非法 / 权限 / 占用：旧 C 的 fopen 失败，一律 -1。
                return ErrOpen;
            }
            if (length < Head + Rec) return ErrTooSmall;

            byte[] data;
            try
            {
                data = FileIo.ReadAllBytes(path);
            }
            catch (OutOfMemoryException)
            {
                return ErrNoMemory;
            }
            catch (Exception)
            {
                return ErrOpen;
            }

            // FileInfo 与读取之间文件可能被换掉，按实际读到的长度再判一次。
            if (data.Length < Head + Rec) return ErrTooSmall;
            if ((data.Length - Head) % Rec != 0) return ErrLayout;

            var obj = new ShGoods();
            obj._data = data;
            obj._path = path;

            int total = (data.Length - Head) / Rec;
            obj.Count = total > Max ? Max : total;   // 旧 C 的防御性夹取
            obj.RebuildKindCache();

            g = obj;
            return 0;
        }

        // ------------------------------------------------------------------ 数值字段

        /// <summary>
        /// 读一件道具的一个数值字段。对应旧 C <c>sh_goods_get</c>（id 1 基）。
        /// </summary>
        /// <returns>字段值；id 越界或字段非法时返回 <b>0</b>（旧 C 的哨兵值，不是错误码）。
        /// 只有 <see cref="GoodsField.Move"/> 按 s16 符号扩展，其余按 u16。</returns>
        public int Get(int id, GoodsField f)
        {
            int rec = RecOffset(id);
            if (rec < 0) return 0;
            if (f < 0 || f >= GoodsField.Count) return 0;

            int off = rec + FieldOff(f);
            return f == GoodsField.Move ? ByteUtil.S16(_data, off) : ByteUtil.U16(_data, off);
        }

        /// <summary>
        /// 按记录内偏移直读一个 u16（访问未枚举字段用，如 +82/+90；旧 C <c>sh_goods_get_u16</c>）。
        /// </summary>
        /// <returns>字段值；id 越界或 off 非法（&lt; 0 或 &gt; 196）返回 0（旧 C 哨兵值）。</returns>
        public int GetU16(int id, int off)
        {
            int rec = RecOffset(id);
            if (rec < 0) return 0;
            if (off < 0 || off + 1 >= Rec) return 0;   // 旧 C：off + 1 >= SH_GOODS_REC 视为越界
            return ByteUtil.U16(_data, rec + off);
        }

        /// <summary>
        /// 改一件道具的一个数值字段（**只改内存**，不落盘；落盘要 <see cref="Backup"/> + <see cref="Write"/>）。
        /// 对应旧 C <c>sh_goods_set</c>。
        ///
        /// <para>旧 C 的写法是 <c>wr16(p, (uint16_t)(int16_t)v)</c>，即一律按 16 位补码写入：
        /// 负数（只有 <see cref="GoodsField.Move"/> 允许）写两字节补码，其它字段写低 16 位。</para>
        /// </summary>
        /// <returns>0 成功；-1 id / 字段非法；-2 数值超出
        /// [<see cref="FieldMin"/>, <see cref="FieldMax"/>]（此时内存**不变**）。</returns>
        public int Set(int id, GoodsField f, int v)
        {
            int rec = RecOffset(id);
            if (rec < 0) return ErrBadArg;
            if (f < 0 || f >= GoodsField.Count) return ErrBadArg;
            if (v < FieldMin(f) || v > FieldMax(f)) return ErrRange;

            ByteUtil.SetS16(_data, rec + FieldOff(f), v);
            return 0;
        }

        // ------------------------------------------------------------------ 有符号访问（Q10）

        /// <summary>
        /// 按 <b>s16</b> 读字段（敏捷/必杀/移动有负修正：107 鑲銀生鐵甲 敏捷 = <c>0xFFF6</c> → −10）。
        /// 与 <see cref="Get"/> 的区别只在返回值解释：<see cref="Get"/> 按模块旧口径返回 u16（65526），
        /// 本方法返回 −10。其它字段两者相同（数据本就非负）。
        /// </summary>
        public int GetSigned(int id, GoodsField f)
        {
            int rec = RecOffset(id);
            if (rec < 0) return 0;
            if (f < 0 || f >= GoodsField.Count) return 0;
            return ByteUtil.S16(_data, rec + FieldOff(f));
        }

        /// <summary>
        /// 按 <b>s16</b> 写字段（−32768..32767）。专给「敏捷/必杀/移动的负修正」用：
        /// <see cref="Set"/> 会按 <see cref="FieldMin"/>/<see cref="FieldMax"/> 拒绝负数（界面就把 −10 改不回去）。
        /// 成功 0；-1 下标/字段非法；-2 值超出 s16。
        /// </summary>
        public int SetSigned(int id, GoodsField f, int v)
        {
            int rec = RecOffset(id);
            if (rec < 0) return ErrBadArg;
            if (f < 0 || f >= GoodsField.Count) return ErrBadArg;
            if (v < -32768 || v > 32767) return ErrRange;
            ByteUtil.SetS16(_data, rec + FieldOff(f), v);
            return 0;
        }

        // ------------------------------------------------------------------ 字段元数据（纯函数）

        /// <summary>字段中文标签（CLI / 界面列名）。对应旧 C <c>sh_goods_field_label</c>；未知字段返回 "?"。</summary>
        public static string FieldLabel(GoodsField f)
        {
            switch (f)
            {
                case GoodsField.Atk: return "攻击力";
                case GoodsField.Def: return "防御力";
                case GoodsField.Agi: return "敏捷";
                case GoodsField.Crit: return "必殺";
                case GoodsField.Move: return "移动加成";
                case GoodsField.HpMax: return "最大体力";
                case GoodsField.MpMax: return "最大气力";
                default: return "?";
            }
        }

        /// <summary>字段命令行英文键（旧 CLI <c>-goods-set</c> 用它匹配参数）。对应旧 C <c>sh_goods_field_key</c>；未知字段返回空串。</summary>
        public static string FieldKey(GoodsField f)
        {
            switch (f)
            {
                case GoodsField.Atk: return "atk";
                case GoodsField.Def: return "def";
                case GoodsField.Agi: return "agi";
                case GoodsField.Crit: return "crit";
                case GoodsField.Move: return "move";
                case GoodsField.HpMax: return "hpmax";
                case GoodsField.MpMax: return "mpmax";
                default: return string.Empty;
            }
        }

        /// <summary>字段在 198 B 记录内的偏移。对应旧 C <c>sh_goods_field_off</c>；未知字段返回 0（旧 C 行为）。</summary>
        public static int FieldOff(GoodsField f)
        {
            switch (f)
            {
                case GoodsField.Atk: return 76;
                case GoodsField.Def: return 84;
                case GoodsField.Agi: return 96;
                case GoodsField.Crit: return 100;
                case GoodsField.Move: return 104;
                case GoodsField.HpMax: return 110;
                case GoodsField.MpMax: return 112;
                default: return 0;
            }
        }

        /// <summary>
        /// 字段允许的最小值。对应旧 C <c>sh_goods_field_min</c>：
        /// 只有移动加成可为负（旧注释「只出现小负值（实测 −1）」），下限给 −30 留编辑余量；
        /// 其余字段（含未知字段）为 0。
        /// </summary>
        public static int FieldMin(GoodsField f)
        {
            if (f == GoodsField.Move) return -30;
            return 0;
        }

        /// <summary>
        /// 字段允许的最大值。对应旧 C <c>sh_goods_field_max</c>：
        /// 攻击 / 防御 / 敏捷 / 必殺 = 255（角色属性上限），移动加成 = 30，
        /// 体力 / 气力上限加成 = 510（角色上限）；未知字段返回 0。
        /// </summary>
        public static int FieldMax(GoodsField f)
        {
            switch (f)
            {
                case GoodsField.Atk:
                case GoodsField.Def:
                case GoodsField.Agi:
                case GoodsField.Crit:
                    return 255;
                case GoodsField.Move:
                    return 30;
                case GoodsField.HpMax:
                case GoodsField.MpMax:
                    return 510;
                default:
                    return 0;
            }
        }

        // ------------------------------------------------------------------ 定位 / 备份 / 写盘

        /// <summary>
        /// 从存档路径推断 GOODS.DAB 的位置（<c>&lt;存档目录&gt;\..\Data\</c>、<c>&lt;存档目录&gt;\Data\</c>、
        /// <c>&lt;存档目录&gt;\</c> 依次尝试）。对应旧 C <c>sh_goods_locate</c>（C 版返回 0/1 + 出参，
        /// C# 版直接返回路径或 null）。
        /// </summary>
        /// <returns>命中时返回绝对路径；找不到返回 null。</returns>
        public static string Locate(string savePath)
        {
            return GameLocator.LocateGoods(savePath);
        }

        /// <summary>
        /// 在文件同目录生成 <c>&lt;原名&gt;_YYYYMMDD-HHMMSS.bak</c> 备份（不覆盖已有备份）。
        /// 对应旧 C <c>sh_goods_backup</c>（复制<b>磁盘上的原文件</b>，不是内存态）。
        /// 成功后紧接着的 <see cref="Write"/> 不再重复生成备份。
        /// </summary>
        /// <param name="path">备份文件完整路径；失败时为 null。</param>
        /// <returns>0 成功；-1 未载入 / 无来源路径 / 备份失败。</returns>
        public int Backup(out string path)
        {
            path = null;
            if (_data == null) return ErrBadArg;
            if (string.IsNullOrEmpty(_path)) return ErrBadArg;

            string bak;
            if (!TryMakeSiblingBackup(_path, out bak)) return ErrBadArg;
            _backupCoversNextWrite = true;
            path = bak;
            return 0;
        }

        /// <summary>
        /// 原子写回来源文件 + 重读校验。对应旧 C <c>sh_goods_write</c>。
        ///
        /// <para>流程：备份（<b>未先调 <see cref="Backup"/> 时自动兜底</b>，因为 GOODS.DAB 是游戏本体数据，
        /// 绝不能在无备份的情况下覆盖）→ <see cref="FileIo.WriteAtomic"/>（写 <c>.tmp</c>、校验长度、
        /// 覆盖目标）→ 重新 <see cref="Load"/> 比对大小 / count / 每条 7 个字段。</para>
        /// </summary>
        /// <returns>0 成功；-1 未载入 / 无路径 / 备份或写盘失败；-2 写后重读校验不一致。</returns>
        public int Write()
        {
            if (_data == null) return ErrBadArg;
            if (string.IsNullOrEmpty(_path)) return ErrBadArg;

            if (!_backupCoversNextWrite)
            {
                string ignored;
                if (!TryMakeSiblingBackup(_path, out ignored)) return ErrBadArg;
            }
            _backupCoversNextWrite = false;

            if (!TryWriteFile(_path, _data)) return ErrBadArg;

            // 重读校验：大小、count 与全表 7 个字段（旧 C 的 sh_goods_write 同样只比这些）。
            ShGoods chk;
            int rc = Load(_path, out chk);
            if (rc != 0) return ErrRange;
            if (chk.Size != Size || chk.Count != Count) return ErrRange;
            for (int id = 1; id <= Count; id++)
            {
                for (GoodsField f = GoodsField.Atk; f < GoodsField.Count; f++)
                {
                    if (chk.Get(id, f) != Get(id, f)) return ErrRange;
                }
            }
            return 0;
        }

        // ------------------------------------------------------------------ 道具访问（旧 goods.c）

        /// <summary>
        /// id → 名称。对应旧 C <c>sh_item_name</c>（旧版查编译期表，本实现运行时解 Big5，见 D-T2）。
        /// 记录 +6 起 Big5(cp950)、NUL 终止、窗口 20 B。
        /// </summary>
        /// <returns>名称；id 越界或该条为空槽时返回空串。</returns>
        public string ItemName(int id)
        {
            int rec = RecOffset(id);
            if (rec < 0) return string.Empty;
            return TextCodec.DecodeBig5Z(_data, rec + NameOff, NameLen);
        }

        /// <summary>
        /// id → 说明文本。对应旧 C <c>sh_item_desc</c>（旧版查编译期表，本实现运行时解 Big5，见 D-T2）。
        /// 记录 +26 起 Big5(cp950)、NUL 终止、窗口 40 B（到数值区 +66 为止，见 <see cref="DescLen"/>）。
        /// </summary>
        /// <returns>说明；id 越界或该条无说明（空槽 / 空串）时返回空串。</returns>
        public string ItemDesc(int id)
        {
            int rec = RecOffset(id);
            if (rec < 0) return string.Empty;
            return TextCodec.DecodeBig5Z(_data, rec + DescOff, DescLen);
        }

        /// <summary>id → 子类型 / 装备类型（记录 +0 u8）。对应旧 C <c>sh_item_eqtype</c>；越界返回 0。</summary>
        public int EqType(int id)
        {
            int rec = RecOffset(id);
            if (rec < 0) return 0;
            return _data[rec];
        }

        /// <summary>id → 大类（记录 +1 u8，实测只有 0/1/2/4/5）。对应旧 C <c>sh_item_major</c>；越界返回 0。</summary>
        public int Major(int id)
        {
            int rec = RecOffset(id);
            if (rec < 0) return 0;
            return _data[rec + 1];
        }

        /// <summary>id → 移动力加成（记录 +104 s16，可为负）。对应旧 C <c>sh_item_move</c>；越界返回 0。</summary>
        public int ItemMove(int id)
        {
            int rec = RecOffset(id);
            if (rec < 0) return 0;
            return ByteUtil.S16(_data, rec + 104);
        }

        /// <summary>
        /// id → 归一化类别。对应旧 C <c>sh_item_kind</c>（判据照 <c>goods.c</c>：
        /// <c>+0 &gt;= 15</c> → <see cref="GoodsKinds.Item"/>、<c>== 13</c> → <see cref="GoodsKinds.Armor"/>、
        /// <c>== 14</c> → <see cref="GoodsKinds.Hat"/>、其余 → <see cref="GoodsKinds.Weapon"/>）。
        ///
        /// <para><b>静态 + 依赖数据</b>：旧 C 读编译期表，没有实例参数；本实现在每次成功
        /// <see cref="Load"/> 后缓存各类别，故只反映「最近一次成功加载」的那一份。
        /// 从未加载过时一律返回 <see cref="GoodsKinds.Item"/>。</para>
        /// </summary>
        /// <returns><see cref="GoodsKinds"/> 常量；id 越界返回 <see cref="GoodsKinds.Item"/>（旧 C 行为）。</returns>
        public static int Kind(int id)
        {
            int[] cache = _kindCache;
            if (cache == null || id < 1 || id > cache.Length) return GoodsKinds.Item;
            return cache[id - 1];
        }

        /// <summary>类别 → 中文标签。对应旧 C <c>sh_kind_label</c>；未知类别按「物品」（旧 C 的 default 分支）。</summary>
        public static string KindLabel(int kind)
        {
            switch (kind)
            {
                case GoodsKinds.Weapon: return "武器";
                case GoodsKinds.Armor: return "衣服";
                case GoodsKinds.Hat: return "帽子";
                default: return "物品";
            }
        }

        /// <summary>
        /// 槽序号 → 该槽期望的类别。对应旧 C <c>sh_slot_kind</c>：
        /// 0 武器 / 1 衣服 / 2 帽子 / 3..6 物品；其它（含负数）按「物品」（旧 C 的 fallthrough）。
        /// </summary>
        public static int SlotKind(int slot)
        {
            if (slot == 0) return GoodsKinds.Weapon;
            if (slot == 1) return GoodsKinds.Armor;
            if (slot == 2) return GoodsKinds.Hat;
            return GoodsKinds.Item;
        }

        // ------------------------------------------------------------------ 内部

        /// <summary>
        /// id（1 基）→ 记录起始偏移；未载入或 id 越界返回 −1（旧 C <c>rec_of</c> 返回 NULL）。
        /// </summary>
        private int RecOffset(int id)
        {
            if (_data == null) return -1;
            if (id < 1 || id > Count) return -1;
            return Head + (id - 1) * Rec;
        }

        /// <summary>
        /// 按 <see cref="Count"/> 重算归一化类别缓存（旧实现是构建期常量表，见 <see cref="Kind"/>）。
        /// </summary>
        private void RebuildKindCache()
        {
            int[] cache = new int[Count];
            for (int i = 0; i < Count; i++)
            {
                cache[i] = NormalizeKind(_data[Head + i * Rec]);
            }
            _kindCache = cache;
        }

        /// <summary>子类型码 → 归一化类别（<c>goods.c</c> 的 <c>sh_item_kind</c> 判据）。</summary>
        private static int NormalizeKind(int eqType)
        {
            if (eqType >= 15) return GoodsKinds.Item;
            if (eqType == 13) return GoodsKinds.Armor;
            if (eqType == 14) return GoodsKinds.Hat;
            return GoodsKinds.Weapon;
        }

        /// <summary>同目录 <c>&lt;名&gt;_&lt;时间戳&gt;.bak</c> 备份（文件级，不接管异常）。</summary>
        private static bool TryMakeSiblingBackup(string path, out string backupPath)
        {
            backupPath = null;
            try
            {
                backupPath = FileIo.MakeSiblingBackup(path);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (ArgumentException) { return false; }
            catch (NotSupportedException) { return false; }
            catch (System.Security.SecurityException) { return false; }
        }

        /// <summary>原子写盘（<see cref="FileIo.WriteAtomic"/> 的异常包装）。</summary>
        private static bool TryWriteFile(string path, byte[] data)
        {
            try
            {
                FileIo.WriteAtomic(path, data);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (ArgumentException) { return false; }
            catch (NotSupportedException) { return false; }
            catch (System.Security.SecurityException) { return false; }
        }
    }
}
