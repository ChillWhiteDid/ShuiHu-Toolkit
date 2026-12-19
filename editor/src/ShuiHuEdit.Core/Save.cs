using System;
using System.Collections.Generic;
using System.IO;

namespace ShuiHuEdit.Core
{
    /// <summary>
    /// 存档解析错误码（旧 <c>save.h</c> 的 <c>SH_E_*</c>）。数值是行为的一部分，CLI/兼容性依赖。
    /// 另附本模块新增的写盘返回码（-10..-13）：旧 C 的写盘流程在 <c>cli.c</c> 的 <c>commit()</c> 里，
    /// 只打印提示并返回 -1，没有可区分的码；C# 版把各段失败分开，便于 CLI/界面精确定位。
    /// </summary>
    public static class SaveErr
    {
        /// <summary>打不开：文件不存在 / 路径非法 / 无权限。对应旧 <c>SH_E_OPEN</c>。</summary>
        public const int Open = -1;

        /// <summary>内存不足（C# 侧只在 <see cref="OutOfMemoryException"/> 时为该值）。对应旧 <c>SH_E_NOMEM</c>。</summary>
        public const int NoMem = -2;

        /// <summary>能打开但不是本游戏存档（长度 &lt; 0x20 或开头不是魔数 <c>GAM</c>）。对应旧 <c>SH_E_NOTSAVE</c>。</summary>
        public const int NotSave = -3;

        /// <summary>文件长度为 0。对应旧 <c>SH_E_EMPTY</c>。</summary>
        public const int Empty = -4;

        /// <summary>读取失败（文件存在但读不动/被独占）。对应旧 <c>SH_E_READ</c>。</summary>
        public const int Read = -5;

        /// <summary>写盘第 1 步失败：备份创建失败（不会写任何内容）。查备份目录/权限/宿主文件是否存在。</summary>
        public const int WriteBackupFailed = -10;

        /// <summary>写盘第 2 步失败：<see cref="FileIo.WriteAtomic"/> 写临时文件/覆盖失败。</summary>
        public const int WriteFailed = -11;

        /// <summary>写盘第 3 步失败：写成功后重新解析失败（文件可能损坏，用备份恢复）。</summary>
        public const int WriteVerifyLoadFailed = -12;

        /// <summary>写盘第 4 步失败：重读校验不一致（长度/锚点数/类型 id/金钱/关卡号）。</summary>
        public const int WriteVerifyMismatch = -13;
    }

    /// <summary>
    /// 存档里的一个角色记录（旧 <c>sh_unit</c>）。
    ///
    /// <para>坐标系（报告 §4.29.1）：<see cref="Anchor"/> 是「体力当前」的绝对偏移；
    /// 记录基址（单位对象起点）= 锚点 − 0x40。旧 <c>sh_unit_base</c> 返回的就是锚点，
    /// 本实现保持同一口径，所有 <see cref="ShField"/> 偏移都相对锚点。</para>
    ///
    /// <para>角色一律靠锚点扫描定位，<b>不能顺序遍历</b>：记录长度不固定
    /// （存档 = 计数 + 5 B 索引表 + 逐单位虚函数序列化，长度随物品栏浮动，报告 §4.35.2）。</para>
    /// </summary>
    public sealed class ShUnit
    {
        /// <summary>锚点绝对偏移（旧 <c>anchor</c>），= 单位对象起点 + 0x40。</summary>
        public int Anchor;

        /// <summary>类型 id（旧 <c>id</c>；0=武龍 … 17=劉唐，≥18 为 NPC/杂兵）。</summary>
        public int Id;

        /// <summary>14 个字段值，下标 = <c>(int)ShField</c>；旧 <c>f[SH_F_COUNT]</c>。</summary>
        public int[] F = new int[SaveFields.FieldCount];

        /// <summary>7 个槽的道具 id（1 基，0=空）；旧 <c>slots[SH_SLOT_COUNT]</c>。</summary>
        public byte[] Slots = new byte[SaveLayout.SlotCount];

        /// <summary>
        /// 旧“标志块”扫描结果（0=已领悟 / 1=未领悟，长度 = 旧 <c>hidden_len</c>，最多 8 字节）；
        /// 旧 <c>hidden[SH_HIDDEN_MAX]</c>。它可能把技能标志数组前面无关的 0 也带进来，且只覆盖尾部，
        /// 不能用于判断某职业全部隐藏技；请用 <see cref="ShSave.TryGetHiddenSkillFlags"/>。
        /// </summary>
        public byte[] Hidden = new byte[SaveLayout.HiddenMax];

        /// <summary>标志块实际长度；0 = 没找到标志块。旧 <c>hidden_len</c>。</summary>
        public int HiddenLen;

        /// <summary>队别（unit+0x3B，锚点 −5）：0=我方 / 1=中立 / 2=敌方。旧 <c>team</c>（报告 §4.35.3）。</summary>
        public int Team;

        /// <summary>按字段读写（越界抛，与 <see cref="F"/> 直读一致）。</summary>
        public int this[ShField f]
        {
            get { return F[(int)f]; }
            set { F[(int)f] = value; }
        }

        /// <summary>等级（= <c>F[Level]</c>）。</summary>
        public int Level { get { return F[(int)ShField.Level]; } }

        /// <summary>角色名（按类型 id 查内嵌表）。</summary>
        public string Name { get { return NamesData.CharName(Id); } }

        /// <summary>是否可编辑角色（类型 id ≤ 17）。对应旧 <c>sh_is_playable</c>。</summary>
        public bool IsPlayable { get { return Id <= 17; } }

        /// <summary>调试/CLI 用的一行摘要。</summary>
        public override string ToString()
        {
            return "id=" + Id + "(" + Name + ") lv=" + Level +
                   " hp=" + F[(int)ShField.Hp] + "/" + F[(int)ShField.HpMax] +
                   " mp=" + F[(int)ShField.Mp] + "/" + F[(int)ShField.MpMax] +
                   " move=" + F[(int)ShField.Move] + " team=" + Team +
                   " anchor=0x" + Anchor.ToString("X");
        }
    }

    /// <summary>
    /// 存档解析 / 编辑 / 备份写盘。对应旧 <c>save.c</c>（解析与编辑）+ <c>fileio.c</c> 的存档写盘部分
    /// + <c>cli.c</c> 的 <c>commit()</c>（备份 → 写入 → 重读校验）三段。
    ///
    /// <para><b>关键事实</b>（报告 §4.26–4.32 / §4.35）：</para>
    /// <list type="bullet">
    ///   <item>存档无校验和，可原位等长改写；金钱 = u32 LE @ 0x1B；关卡号 = u16 @ 13。</item>
    ///   <item>角色记录靠锚点扫描定位（记录长度不固定），锚点 = 生命cur/生命max/气力cur/气力max 四连 u16 的起点。</item>
    ///   <item>记录里没有名字，名字按类型 id 查内嵌表（<see cref="NamesData"/>）。</item>
    /// </list>
    ///
    /// <para><b>移动力的两个依赖（本模块不引入 Human/Goods 源文件）</b>：
    /// 旧 <c>sh_set_field(MOVE)</c> 会用 <c>sh_class_base_move()</c>（HUMAN 模块）与 <c>sh_item_move()</c>（GOODS 模块）
    /// 把目标值折算成 <c>rel+36</c> 的加成。C# 版通过 <see cref="ClassBaseMoveLookup"/> /
    /// <see cref="ItemMoveLookup"/> 两个回调接线；<b>未接线（null）时按 0 计</b>，
    /// 即「加成 = 目标值」——集成方接线后行为与旧 C 一致。</para>
    /// </summary>
    public sealed class ShSave
    {
        /// <summary>整个存档字节（写回时原地改；等长，不增删字节）。</summary>
        public byte[] Data;

        /// <summary>金钱（u32 LE @ 0x1B）。对应旧 <c>sh_save.money</c>。</summary>
        public uint Money;

        /// <summary>关卡号（存档头 u16 @ 13）。对应旧 <c>sh_save.level</c>；配 <see cref="LevelName"/> 得地图名。</summary>
        public int Level;

        /// <summary>解析到的单位（按锚点偏移升序）。对应旧 <c>sh_save.units[SH_MAX_UNITS]</c> 与 <c>count</c>。</summary>
        public List<ShUnit> Units = new List<ShUnit>();

        /// <summary>单位个数（= <c>Units.Count</c>）。对应旧 <c>sh_save.count</c>。</summary>
        public int Count { get { return Units.Count; } }

        /// <summary>存档字节数（= <c>Data.Length</c>）。对应旧 <c>sh_save.size</c>。</summary>
        public int Size { get { return Data == null ? 0 : Data.Length; } }

        /// <summary>最近一次成功 <see cref="Load"/> 的文件路径（用于 <see cref="Write()"/> 无参重载）。</summary>
        public string SourcePath { get; private set; }

        /// <summary>最近一次 <see cref="Write(string)"/> 生成的备份文件路径；无备份时为 <c>null</c>。</summary>
        public string LastBackupPath { get; private set; }

        /// <summary>
        /// 职业基础移动查询（旧 <c>sh_class_base_move</c>，HUMAN.HUM 记录 +9）。由集成方接线 Human 模块；
        /// 未接线（<c>null</c>）时按 0 计。只在 <see cref="SetField"/>/<see cref="SetFieldRaw"/> 改移动时用到。
        /// </summary>
        public static Func<int, int> ClassBaseMoveLookup { get; set; }

        /// <summary>
        /// 道具移动加成查询（旧 <c>sh_item_move</c>，GOODS 记录 +104，可负）。由集成方接线 Goods 模块；
        /// 未接线（<c>null</c>）时按 0 计。
        /// </summary>
        public static Func<int, int> ItemMoveLookup { get; set; }

        // ==================== 读入 / 释放 ====================

        /// <summary>
        /// 读入并解析存档。成功返回 0；失败返回 <see cref="SaveErr"/> 的负值。
        /// 对应旧 <c>sh_load</c>。
        ///
        /// <para>顺序与原实现一致：先看魔数 <c>GAM</c>，再读金钱与关卡号，最后从 0x100 起
        /// <b>逐字节</b>扫锚点（锚点常为奇数偏移，不能按 2/4 对齐推进），命中后跳过 8 字节，
        /// 与上一个锚点间距小于 <see cref="SaveLayout.ScanGap"/> 的匹配视为同一条记录的重复匹配。</para>
        /// </summary>
        public static int Load(string path, out ShSave save)
        {
            save = null;
            if (string.IsNullOrEmpty(path)) return SaveErr.Open;

            byte[] data;
            try
            {
                FileInfo info = new FileInfo(path);
                if (!info.Exists) return SaveErr.Open;
                if (info.Length == 0) return SaveErr.Empty;
                data = File.ReadAllBytes(path);
            }
            catch (OutOfMemoryException) { return SaveErr.NoMem; }
            catch (UnauthorizedAccessException) { return SaveErr.Open; }
            catch (FileNotFoundException) { return SaveErr.Open; }
            catch (DirectoryNotFoundException) { return SaveErr.Open; }
            catch (PathTooLongException) { return SaveErr.Open; }
            catch (ArgumentException) { return SaveErr.Open; }
            catch (NotSupportedException) { return SaveErr.Open; }
            catch (IOException) { return SaveErr.Read; }

            if (data.Length == 0) return SaveErr.Empty;
            if (data.Length < SaveLayout.MinSize) return SaveErr.NotSave;
            if (data[0] != (byte)'G' || data[1] != (byte)'A' || data[2] != (byte)'M') return SaveErr.NotSave;

            ShSave s = new ShSave();
            s.Data = data;
            try { s.SourcePath = Path.GetFullPath(path); }
            catch (Exception) { s.SourcePath = path; }
            s.Money = Rd32(data, SaveLayout.MoneyOffset);
            s.Level = Rd16(data, SaveLayout.LevelOffset);

            int n = data.Length;
            int last = 0;
            bool haveLast = false;
            for (int o = SaveLayout.ScanStart; o + 8 <= n && s.Units.Count < SaveLayout.MaxUnits; )
            {
                ShUnit u = TryUnit(data, o);
                if (u != null)
                {
                    if (haveLast && (o - last) < SaveLayout.ScanGap)
                    {
                        o += 1;   // 同一条记录的重复匹配（真锚点 +4 处会再次命中）
                        continue;
                    }
                    s.Units.Add(u);
                    last = o;
                    haveLast = true;
                    o += 8;
                }
                else
                {
                    o += 1;
                }
            }

            save = s;
            return ShErr.Ok;
        }

        /// <summary>
        /// 释放内部缓冲（不释放对象本身）。对应旧 <c>sh_free</c>。
        /// 与旧实现的差异：旧 C 只清 <c>data/size/count</c>（money/level 残留旧值），C# 一并清零以免读到脏状态。
        /// </summary>
        public void Free()
        {
            Data = null;
            Units.Clear();
            Money = 0;
            Level = 0;
            SourcePath = null;
            LastBackupPath = null;
        }

        // ==================== 查询 / 静态元数据 ====================

        /// <summary>
        /// 按类型 id 找单位下标：找到返回下标，找不到 -1，<b>重复返回 -2</b>（旧实现不擅自选一条）。
        /// 对应旧 <c>sh_find_unit</c>。
        /// </summary>
        public int FindUnit(int typeId)
        {
            int found = -1;
            for (int i = 0; i < Units.Count; i++)
            {
                if (Units[i].Id == typeId)
                {
                    if (found >= 0) return -2;
                    found = i;
                }
            }
            return found;
        }

        /// <summary>是否可编辑角色（类型 id ≤ 17）。对应旧 <c>sh_is_playable</c>。</summary>
        public static bool IsPlayable(ShUnit u)
        {
            return u != null && u.Id <= 17;
        }

        /// <summary>
        /// 取记录基址。对应旧 <c>sh_unit_base</c>：本实现返回<b>锚点本身</b>（anchor-relative 口径），
        /// 即 <c>Anchor</c>；写成单位对象偏移时需再 −0x40。
        /// </summary>
        public static int UnitBase(ShUnit u)
        {
            return u == null ? 0 : u.Anchor;
        }

        /// <summary>字段相对锚点的偏移；非法字段返回 0。对应旧 <c>sh_field_offset</c>。</summary>
        public static int FieldOffset(ShField f)
        {
            return SaveFields.Offset(f);
        }

        /// <summary>字段中文标签；非法字段返回 <c>"?"</c>。对应旧 <c>sh_field_label</c>。</summary>
        public static string FieldLabel(ShField f)
        {
            return SaveFields.Label(f);
        }

        /// <summary>字段取值范围上限；未知字段返回 65535。对应旧 <c>sh_field_max</c>。</summary>
        public static int FieldMax(ShField f)
        {
            return SaveFields.Max(f);
        }

        /// <summary>
        /// 关卡号 → 地图基名（如 0 → <c>"n01"</c>、11 → <c>"n03"</c>）；越界或空槽返回 <c>null</c>。
        /// 对应旧 <c>sh_level_name</c>（表来自 EXE VA 0x4430F0，报告 §4.36.1）。
        /// </summary>
        public static string LevelName(int level)
        {
            return NamesData.LevelName(level);
        }

        /// <summary>队别 → 标签（0=我方 / 1=中立 / 2=敌方 / 其它 <c>"?"</c>）。对应旧 <c>sh_team_label</c>。</summary>
        public static string TeamLabel(int team)
        {
            return NamesData.TeamLabel(team);
        }

        // ==================== 编辑 ====================

        /// <summary>
        /// 写入一个字段（带「当前 ≤ 上限」校验）。成功 0：
        /// <list type="bullet">
        ///   <item>-1 下标 / 字段非法（旧 <c>ShErr.BadArg</c>）</item>
        ///   <item>-2 值超范围（旧 <c>ShErr.OutOfRange</c>；C# 侧负值也归这一类，旧 C 的入参是 uint16_t 不会传负）</item>
        ///   <item>-3 会破坏「生命当前 ≤ 生命上限 / 气力当前 ≤ 气力上限」（内存一个字节也不改）</item>
        /// </list>
        /// 对应旧 <c>sh_set_field</c>。旧实现是「先写 → 检查 → 回滚」，这里改成「先算 → 检查 → 再写」，
        /// 最终内存状态相同但不会经历脏状态。<br/>
        /// 改 <see cref="ShField.Move"/> 且值确实变化时，同步写 rel +36（加成）与 rel +76（剩余移动力）。
        /// </summary>
        public int SetField(int idx, ShField f, int v)
        {
            if (Data == null) return ShErr.BadArg;
            if (idx < 0 || idx >= Units.Count) return ShErr.BadArg;
            if (!SaveFields.IsValid(f)) return ShErr.BadArg;
            if ((uint)v > (uint)SaveFields.Max(f)) return ShErr.OutOfRange;

            ShUnit u = Units[idx];
            int hp = (f == ShField.Hp) ? v : u.F[(int)ShField.Hp];
            int hpmax = (f == ShField.HpMax) ? v : u.F[(int)ShField.HpMax];
            int mp = (f == ShField.Mp) ? v : u.F[(int)ShField.Mp];
            int mpmax = (f == ShField.MpMax) ? v : u.F[(int)ShField.MpMax];
            if (hp > hpmax || mp > mpmax) return -3;

            int old = u.F[(int)f];
            WriteField(u, f, v);
            if (f == ShField.Move && v != old) WriteMoveBonus(u, v);
            return ShErr.Ok;
        }

        /// <summary>
        /// 同 <see cref="SetField"/>，但<b>不检查</b>「当前 ≤ 上限」（批量写入用：一次改「当前值 + 上限」时，
        /// 中途必然出现 cur &gt; max，逐字段检查会误拒；调用方应在全部写完后自行校验最终状态）。
        /// 返回码同 <see cref="SetField"/> 的 -1 / -2。对应旧 <c>sh_set_field_raw</c>。
        /// </summary>
        public int SetFieldRaw(int idx, ShField f, int v)
        {
            if (Data == null) return ShErr.BadArg;
            if (idx < 0 || idx >= Units.Count) return ShErr.BadArg;
            if (!SaveFields.IsValid(f)) return ShErr.BadArg;
            if ((uint)v > (uint)SaveFields.Max(f)) return ShErr.OutOfRange;

            ShUnit u = Units[idx];
            int old = u.F[(int)f];
            WriteField(u, f, v);
            // 只在移动值真的变化时折算加成：否则「重新应用同样的值」也会改 rel+36，
            // 让「什么都没改」被误判成脏数据（旧 C 注释里记录的 save6 不自洽问题）。
            if (f == ShField.Move && v != old) WriteMoveBonus(u, v);
            return ShErr.Ok;
        }

        /// <summary>
        /// 写入金钱（u32 LE @ 0x1B）。成功 0，-1 表示尚未加载。
        /// 对应旧 <c>sh_set_money</c>（旧实现不校验范围，C# 同样不校验）。
        /// </summary>
        public int SetMoney(uint v)
        {
            if (Data == null) return ShErr.BadArg;
            if (Data.Length < SaveLayout.MoneyOffset + 4) return ShErr.BadArg;
            ByteUtil.SetU32(Data, SaveLayout.MoneyOffset, v);
            Money = v;
            return ShErr.Ok;
        }

        /// <summary>
        /// 写「当前关卡号」（存档头 u16 @ 13，= <see cref="Level"/>）。成功 0，-1 表示尚未加载
        /// 或文件太短。值按 u16 截断（旧 C 入参就是 <c>unsigned short</c>）。
        /// <para>Q10 补充：之前只能通过 <see cref="SetField"/> 改单位字段，改关卡号要自己摸
        /// <see cref="SaveLayout.LevelOffset"/> 的字节。</para>
        /// </summary>
        public int SetLevel(int v)
        {
            if (Data == null) return ShErr.BadArg;
            if (Data.Length < SaveLayout.LevelOffset + 2) return ShErr.BadArg;
            ByteUtil.SetU16(Data, SaveLayout.LevelOffset, v & 0xFFFF);
            Level = v & 0xFFFF;
            return ShErr.Ok;
        }

        /// <summary>
        /// 写入第 <paramref name="slot"/> 格（0..6）的道具 id（1 基，0=清空）。
        /// 成功 0；-1 下标/槽/偏移非法；-2 道具 id 超过 255（旧 C 入参是 <c>uint8_t</c>，越界在调用点就被截断；
        /// C# 侧显式拒绝，避免静默写成别的道具）。
        /// 对应旧 <c>sh_set_slot</c>。注意：本方法只写槽内 +0，不改槽位缓存——按 GOODS 重填缓存请用
        /// <see cref="SlotCacheSet4"/>（旧实现就是这么做的）。
        /// </summary>
        public int SetSlot(int idx, int slot, int itemId)
        {
            if (Data == null) return ShErr.BadArg;
            if (idx < 0 || idx >= Units.Count) return ShErr.BadArg;
            if (slot < 0 || slot >= SaveLayout.SlotCount) return ShErr.BadArg;
            if ((uint)itemId > 255) return ShErr.OutOfRange;

            ShUnit u = Units[idx];
            int off = u.Anchor + SaveLayout.SlotBase + slot * SaveLayout.SlotStride;
            if (off < 0 || off >= Data.Length) return ShErr.BadArg;

            Data[off] = (byte)itemId;
            u.Slots[slot] = (byte)itemId;
            return ShErr.Ok;
        }

        /// <summary>
        /// 一次性写槽位的 4 个装备缓存字段（槽内 +2/+4/+6/+8，对应 GOODS +76/+82/+84/+90）。
        /// 调用方负责从 GOODS 取数；道具被「获得」时游戏就是这么填的。
        /// 成功 0；-1 参数/偏移非法。值按 16 位截断（旧 C 入参是 <c>unsigned short[4]</c>）。
        /// 对应旧 <c>sh_slot_cache_set4</c>。
        /// </summary>
        public int SlotCacheSet4(int idx, int slot, int[] v)
        {
            if (Data == null) return ShErr.BadArg;
            if (idx < 0 || idx >= Units.Count) return ShErr.BadArg;
            if (slot < 0 || slot >= SaveLayout.SlotCount) return ShErr.BadArg;
            if (v == null || v.Length < 4) return ShErr.BadArg;

            int off = Units[idx].Anchor + SaveLayout.SlotBase + slot * SaveLayout.SlotStride + SaveLayout.CacheAtkDelta;
            if (off < 0 || off + 7 >= Data.Length) return ShErr.BadArg;   // 旧 C 条件：off + 6 + 1 >= size

            for (int k = 0; k < 4; k++) Wr16(off + k * 2, v[k] & 0xFFFF);
            return ShErr.Ok;
        }

        /// <summary>
        /// 读槽位里的装备加成缓存（旧 C 的两个选择器）：
        /// <paramref name="which"/> = <see cref="SaveLayout.CacheAtk"/> → 槽内 +2（攻击）；
        /// <see cref="SaveLayout.CacheDef"/> → 槽内 +6（防御）。其它值按攻击处理（旧实现即如此）。
        /// 参数非法或偏移越界返回 0。对应旧 <c>sh_slot_cache_get</c>。
        /// 与旧实现的差异：旧 C 在下标越界时会去读文件偏移 2（未定义行为），C# 返回 0。
        /// </summary>
        public int SlotCacheGet(int idx, int slot, int which)
        {
            if (Data == null) return 0;
            if (idx < 0 || idx >= Units.Count) return 0;
            if (slot < 0 || slot >= SaveLayout.SlotCount) return 0;

            int off = Units[idx].Anchor + SaveLayout.SlotBase + slot * SaveLayout.SlotStride
                      + (which == SaveLayout.CacheDef ? SaveLayout.CacheDefDelta : SaveLayout.CacheAtkDelta);
            if (off < 0 || off + 1 >= Data.Length) return 0;
            return Rd16(Data, off);
        }

        /// <summary>
        /// 写槽位里的装备加成缓存。成功 0；-1 下标/槽/偏移非法；-2 值不在 0..65535。
        /// 对应旧 <c>sh_slot_cache_set</c>。
        /// </summary>
        public int SlotCacheSet(int idx, int slot, int which, int v)
        {
            if (Data == null) return ShErr.BadArg;
            if (idx < 0 || idx >= Units.Count) return ShErr.BadArg;
            if (slot < 0 || slot >= SaveLayout.SlotCount) return ShErr.BadArg;
            if (v < 0 || v > 65535) return ShErr.OutOfRange;

            int off = Units[idx].Anchor + SaveLayout.SlotBase + slot * SaveLayout.SlotStride
                      + (which == SaveLayout.CacheDef ? SaveLayout.CacheDefDelta : SaveLayout.CacheAtkDelta);
            if (off < 0 || off + 1 >= Data.Length) return ShErr.BadArg;
            Wr16(off, v);
            return ShErr.Ok;
        }

        /// <summary>
        /// 读槽位里的<b>任意</b>加成缓存（Q10）。<paramref name="delta"/> 是槽内相对
        /// <see cref="SaveLayout.SlotBase"/> 的字节偏移，只允许 2/4/6/8（对应攻/敏/防/必杀四项缓存）。
        /// 参数非法或越界返回 0。
        /// <para>旧 API 只有 +2（攻）/ +6（防）两个选择器（<see cref="SlotCacheGet"/>），
        /// 敏捷（+4）与必杀（+8）没有公开读取入口，界面只能自己算锚点偏移。</para>
        /// </summary>
        public int SlotCacheGetAt(int idx, int slot, int delta)
        {
            if (Data == null) return 0;
            if (!IsCacheDelta(delta)) return 0;
            if (idx < 0 || idx >= Units.Count) return 0;
            if (slot < 0 || slot >= SaveLayout.SlotCount) return 0;

            int off = Units[idx].Anchor + SaveLayout.SlotBase + slot * SaveLayout.SlotStride + delta;
            if (off < 0 || off + 1 >= Data.Length) return 0;
            return Rd16(Data, off);
        }

        /// <summary>
        /// 写槽位里的<b>任意</b>加成缓存（Q10）。<paramref name="delta"/> 只允许 2/4/6/8。
        /// 成功 0；-1 参数非法；-2 值不在 0..65535。
        /// </summary>
        public int SlotCacheSetAt(int idx, int slot, int delta, int v)
        {
            if (Data == null) return ShErr.BadArg;
            if (!IsCacheDelta(delta)) return ShErr.BadArg;
            if (idx < 0 || idx >= Units.Count) return ShErr.BadArg;
            if (slot < 0 || slot >= SaveLayout.SlotCount) return ShErr.BadArg;
            if (v < 0 || v > 65535) return ShErr.OutOfRange;

            int off = Units[idx].Anchor + SaveLayout.SlotBase + slot * SaveLayout.SlotStride + delta;
            if (off < 0 || off + 1 >= Data.Length) return ShErr.BadArg;
            Wr16(off, v);
            return ShErr.Ok;
        }

        /// <summary>缓存偏移白名单：2/4/6/8（攻/敏/防/必杀）。</summary>
        private static bool IsCacheDelta(int delta)
        {
            return delta == 2 || delta == 4 || delta == 6 || delta == 8;
        }

        /// <summary>
        /// 解锁该角色的隐藏必杀技：把 <c>3C 00</c> 标记<b>之前</b>的连续 0/1 字节清零（0 = 已领悟）。
        ///
        /// <para>标记的后两字节可变（实测 <c>01 00</c> / <c>03 C9</c> / <c>03 00</c>），所以只认 <c>3C 00</c>，
        /// 不要硬编码 <c>3C 00 03 00</c>（报告 §4.32.4c）。
        /// <paramref name="slots"/> &gt; 0 时只清「标记前最后 slots 格」（= 该职业隐藏技条数，来自 HUMAN 模块）；
        /// <paramref name="slots"/> ≤ 0 时清空整个回溯到的块。</para>
        ///
        /// <para><b>旧模型，仅保留兼容</b>：把隐藏技当成标志块末尾的 slots 格。实际游戏的技能标志数组
        /// 长度 = 职业全部技能条数，隐藏技可能位于中间（如楊志职业 14 的隐藏技在 7 条中的下标 1..3）。
        /// 这种尾部清零会失败；界面/CLI 应使用 <see cref="UnlockHidden(int, ShHuman)"/>。</para>
        ///
        /// <returns>实际清零的格数；0 = 没找到标志块；-1 = 下标非法。对应旧 <c>sh_unlock_hidden</c>。</returns>
        /// </summary>
        public int UnlockHidden(int idx, int slots)
        {
            if (Data == null) return ShErr.BadArg;
            if (idx < 0 || idx >= Units.Count) return ShErr.BadArg;

            ShUnit u = Units[idx];
            int baseOff = u.Anchor;
            int from = baseOff + SaveLayout.HiddenSearchFrom;
            int to = baseOff + SaveLayout.HiddenSearchTo;
            if (to > Data.Length) to = Data.Length;

            for (int i = from; i + 4 <= to; i++)
            {
                if (Data[i] != 0x3C || Data[i + 1] != 0x00) continue;

                int end = i;
                int start = end;
                while (start > baseOff && (end - start) < SaveLayout.HiddenMax && Data[start - 1] <= 1) start--;
                if (start == end) return 0;          // 有标记但前面没有标志块

                int cnt = end - start;
                int clearFrom = start;
                if (slots > 0 && slots < cnt) clearFrom = end - slots;   // 只清最后 slots 格
                int cleared = end - clearFrom;

                Array.Clear(Data, clearFrom, cleared);   // 清零 = 已领悟
                // Q10：改完必须重扫，让 u.Hidden / u.HiddenLen 与数据一致。
                // 旧写法把 HiddenLen 设为「清掉的格数」并整体清空 Hidden，partial 解锁时
                // （slots > 0 且小于块长）会把块长写错，调用方只能再抄一遍 find_hidden。
                FindHidden(Data, u);
                return cleared;
            }
            return 0;
        }

        /// <summary>
        /// 读取某角色的技能标志数组（长度为该职业技能条数，位于锚点 +<see cref="SaveLayout.SkillFlagsRel"/>）。
        /// 0 = 可用/已领悟，1 = 未领悟。隐藏技的位置由 HUMAN.HUM 每条技能的隐藏标志决定，
        /// 不能按“末尾 N 格”推断。数据不是 0/1、职业无技能或偏移越界时返回 false。
        /// </summary>
        public bool TryGetSkillFlags(int idx, ShHuman human, out byte[] flags)
        {
            flags = null;
            if (Data == null || human == null) return false;
            if (idx < 0 || idx >= Units.Count) return false;

            ShUnit u = Units[idx];
            int n;
            try { n = human.SkillCount(u.Id); }
            catch (Exception) { return false; }
            if (n <= 0) return false;

            int start = u.Anchor + SaveLayout.SkillFlagsRel;
            if (start < 0 || start + n > Data.Length) return false;

            byte[] tmp = new byte[n];
            for (int i = 0; i < n; i++)
            {
                byte b = Data[start + i];
                if (b > 1) return false;
                tmp[i] = b;
            }
            flags = tmp;
            return true;
        }

        /// <summary>
        /// 读取某角色“隐藏技”对应的标志（只挑 HUMAN.HUM 中隐藏标志为 1 的技能下标），
        /// 顺序与技能表/技能树一致。职业没有隐藏技时返回长度为 0 的数组。
        /// </summary>
        public bool TryGetHiddenSkillFlags(int idx, ShHuman human, out byte[] hiddenFlags)
        {
            hiddenFlags = null;
            byte[] flags;
            if (!TryGetSkillFlags(idx, human, out flags)) return false;

            ShUnit u = Units[idx];
            byte[] tmp = new byte[flags.Length];
            int count = 0;
            for (int i = 0; i < flags.Length; i++)
            {
                bool hidden;
                try { hidden = human.SkillHidden(u.Id, i) != 0; }
                catch (Exception) { return false; }
                if (hidden) tmp[count++] = flags[i];
            }
            if (count != tmp.Length)
            {
                byte[] exact = new byte[count];
                Array.Copy(tmp, exact, count);
                tmp = exact;
            }
            hiddenFlags = tmp;
            return true;
        }

        /// <summary>
        /// 按游戏规则解锁隐藏技：在技能标志数组里找到第一个非 0 标志，从该格清到数组末尾。
        /// 对应 REA 反编译 <c>FUN_00408DC0</c> 使用古武術祕笈时的循环（不是“清最后 N 格”）。
        /// 这样楊志等隐藏技不在末尾的职业也能正确解锁。
        /// </summary>
        /// <returns>实际清零的字节数；0 = 已全部领悟/无隐藏技；-1 = 下标非法。</returns>
        public int UnlockHidden(int idx, ShHuman human)
        {
            if (Data == null) return ShErr.BadArg;
            if (idx < 0 || idx >= Units.Count) return ShErr.BadArg;

            ShUnit u = Units[idx];
            byte[] flags;
            if (!TryGetSkillFlags(idx, human, out flags)) return 0;

            int hidN;
            try { hidN = human.SkillHiddenCount(u.Id); }
            catch (Exception) { return 0; }
            if (hidN <= 0) return 0;

            int first = -1;
            for (int i = 0; i < flags.Length; i++)
            {
                if (flags[i] == 0) continue;
                first = i;
                break;
            }
            if (first < 0) return 0;

            int start = u.Anchor + SaveLayout.SkillFlagsRel;
            int count = flags.Length - first;
            Array.Clear(Data, start + first, count);
            FindHidden(Data, u);
            return count;
        }

        // ==================== 写盘 ====================

        /// <summary>
        /// 备份 → 写入 → 重读校验（旧 <c>cli.c</c> 的 <c>commit()</c> 语义）：
        /// <list type="number">
        ///   <item>先 <see cref="FileIo.MakeSaveBackup"/>：&lt;存档目录&gt;\backup_save\&lt;名&gt;_YYYYMMDD-HHMMSS.sav；
        ///         备份失败就中止，<b>不写任何内容</b>；</item>
        ///   <item><see cref="FileIo.WriteAtomic"/> 写 <c>.tmp</c> 并覆盖目标（等长）；</item>
        ///   <item>重新 <see cref="Load"/> 校验长度、锚点数、类型 id、金钱、关卡号一致。</item>
        /// </list>
        /// <returns>0 成功；-1 未加载/路径空；-10 备份失败；-11 写入失败；-12 重读解析失败；-13 重读校验不一致。</returns>
        /// <para><paramref name="path"/> 传 <c>null</c>/空串时写回 <see cref="SourcePath"/>。</para>
        /// </summary>
        public int Write(string path)
        {
            if (Data == null) return ShErr.BadArg;
            string target = string.IsNullOrEmpty(path) ? SourcePath : path;
            if (string.IsNullOrEmpty(target)) return ShErr.BadArg;

            try
            {
                LastBackupPath = FileIo.MakeSaveBackup(target);
            }
            catch (Exception)
            {
                LastBackupPath = null;
                return SaveErr.WriteBackupFailed;
            }

            try
            {
                FileIo.WriteAtomic(target, Data);
            }
            catch (Exception)
            {
                return SaveErr.WriteFailed;
            }

            ShSave chk;
            int rc = Load(target, out chk);
            if (rc != ShErr.Ok) return SaveErr.WriteVerifyLoadFailed;
            if (chk.Data.Length != Data.Length) return SaveErr.WriteVerifyMismatch;
            if (chk.Units.Count != Units.Count) return SaveErr.WriteVerifyMismatch;
            for (int i = 0; i < Units.Count; i++)
            {
                if (chk.Units[i].Id != Units[i].Id) return SaveErr.WriteVerifyMismatch;
            }
            if (chk.Money != Money) return SaveErr.WriteVerifyMismatch;
            if (chk.Level != Level) return SaveErr.WriteVerifyMismatch;

            SourcePath = target;
            return ShErr.Ok;
        }

        /// <summary>写回 <see cref="SourcePath"/>（加载时的文件）。见 <see cref="Write(string)"/>。</summary>
        public int Write()
        {
            return Write(SourcePath);
        }

        // ==================== 内部：扫描 / 写入小工具 ====================

        /// <summary>安全读 u16：越界返回 0（旧 <c>rd16</c> 的语义，不抛异常）。</summary>
        private static int Rd16(byte[] p, int off)
        {
            if (p == null || off < 0 || off + 2 > p.Length) return 0;
            return p[off] | (p[off + 1] << 8);
        }

        /// <summary>安全读 u32：越界返回 0（旧 <c>rd32</c> 的语义）。</summary>
        private static uint Rd32(byte[] p, int off)
        {
            if (p == null || off < 0 || off + 4 > p.Length) return 0;
            return (uint)(p[off] | (p[off + 1] << 8) | (p[off + 2] << 16) | (p[off + 3] << 24));
        }

        /// <summary>安全写 u16：越界静默忽略（旧 <c>wr16</c> 的语义，保持行为一致）。</summary>
        private void Wr16(int off, int v)
        {
            if (Data == null || off < 0 || off + 2 > Data.Length) return;
            Data[off] = (byte)(v & 0xFF);
            Data[off + 1] = (byte)((v >> 8) & 0xFF);
        }

        /// <summary>写字段到内存并同步 <see cref="ShUnit.F"/>。</summary>
        private void WriteField(ShUnit u, ShField f, int v)
        {
            Wr16(u.Anchor + SaveFields.Offset(f), v);
            u.F[(int)f] = v;
        }

        /// <summary>
        /// 移动是派生值：unit+0x8A = 职业基础 + unit+0x64 + Σ装备（GOODS +104）。
        /// 存档 rel+74 只是当前值，游戏重算会覆盖；持久的是 rel+36。
        /// 设移动时把差值同步写进 rel+36，重算后仍等于目标值；同时写 rel+76
        /// （棋盘实际可走的「剩余移动力」，回合开始才从 +0x8A 复制；不写会出现
        /// 「面板新值、棋盘旧值」直到下一回合）。对应旧 <c>write_move_bonus</c>。
        /// </summary>
        private void WriteMoveBonus(ShUnit u, int target)
        {
            int baseMove = ClassBaseMoveLookup != null ? ClassBaseMoveLookup(u.Id) : 0;
            int eq = 0;
            if (ItemMoveLookup != null)
            {
                for (int k = 0; k < SaveLayout.SlotCount; k++)
                {
                    int item = u.Slots[k];
                    if (item != 0) eq += ItemMoveLookup(item);
                }
            }

            int bonus = target - baseMove - eq;
            if (bonus < short.MinValue) bonus = short.MinValue;
            if (bonus > short.MaxValue) bonus = short.MaxValue;

            Wr16(u.Anchor + SaveLayout.MoveBonusRel, bonus);
            Wr16(u.Anchor + SaveLayout.MoveLeftRel, target);
        }

        /// <summary>
        /// 在偏移 <paramref name="o"/> 处尝试解析一条角色记录；成功返回新单位，失败返回 null。
        /// 对应旧 <c>try_unit</c>。
        ///
        /// <para>判定（报告 §4.29 / §4.32.4d，实测校准）：</para>
        /// <list type="number">
        ///   <item>四个 u16：上限在 31..599，当前 ≤ 上限且当前 &gt; 0，生命上限 ≠ 气力上限；</item>
        ///   <item>锚点 −28 的类型 id ≤ 40（排除错位假锚点）；</item>
        ///   <item>锚点 −4 的等级 1..30；</item>
        ///   <item>+8..+16 的五项属性都 ≤ 255（<b>这条不是可选项</b>：去掉它同一文件会多出 4 个假锚点）。</item>
        /// </list>
        /// </summary>
        private static ShUnit TryUnit(byte[] p, int o)
        {
            int n = p.Length;
            if (o < 28 || o + 8 > n) return null;

            int hp = Rd16(p, o);
            int hpmax = Rd16(p, o + 2);
            int mp = Rd16(p, o + 4);
            int mpmax = Rd16(p, o + 6);

            if (hpmax <= SaveLayout.HpMin || hpmax >= SaveLayout.HpBound) return null;
            if (mpmax <= SaveLayout.HpMin || mpmax >= SaveLayout.HpBound) return null;
            if (hp == 0 || hp > hpmax) return null;
            if (mp == 0 || mp > mpmax) return null;
            if (hpmax == mpmax) return null;

            int id = Rd16(p, o - 28);
            if (id > SaveLayout.IdMax) return null;

            int level = Rd16(p, o - 4);
            if (level < 1 || level > SaveLayout.LevelMax) return null;

            for (int k = 0; k < 5; k++)
            {
                if (Rd16(p, o + 8 + 2 * k) > SaveLayout.StatMax) return null;
            }

            ShUnit u = new ShUnit();
            u.Anchor = o;
            u.Id = id;
            for (int k = 0; k < SaveFields.FieldCount; k++)
            {
                u.F[k] = Rd16(p, o + SaveFields.Offset((ShField)k));
            }
            for (int k = 0; k < SaveLayout.SlotCount; k++)
            {
                int so = o + SaveLayout.SlotBase + k * SaveLayout.SlotStride;
                u.Slots[k] = (so >= 0 && so < n) ? p[so] : (byte)0;
            }
            u.Team = (o >= 5 && (o - 5) < n) ? p[o - 5] : 0;
            FindHidden(p, u);
            return u;
        }

        /// <summary>
        /// 找隐藏技标志块：<c>3C 00</c> 之前连续的 0/1 字节（最多 <see cref="SaveLayout.HiddenMax"/> 个）。
        /// 对应旧 <c>find_hidden</c>；区间 = 锚点 +230 .. +270（报告 §4.32.4c）。
        /// </summary>
        private static void FindHidden(byte[] p, ShUnit u)
        {
            int baseOff = u.Anchor;
            int from = baseOff + SaveLayout.HiddenSearchFrom;
            int to = baseOff + SaveLayout.HiddenSearchTo;
            u.HiddenLen = 0;
            if (to > p.Length) to = p.Length;

            for (int i = from; i + 4 <= to; i++)
            {
                if (p[i] != 0x3C || p[i + 1] != 0x00) continue;

                int end = i;
                int start = end;
                while (start > baseOff && (end - start) < SaveLayout.HiddenMax && p[start - 1] <= 1) start--;
                u.HiddenLen = end - start;
                if (u.HiddenLen > 0) Array.Copy(p, start, u.Hidden, 0, u.HiddenLen);
                return;
            }
        }
    }
}
