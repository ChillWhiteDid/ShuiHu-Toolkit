using System;
using System.IO;

namespace ShuiHuEdit.Core
{
    /// <summary>
    /// ACT 38 B 记录内的字段偏移。对应旧 C <c>mapfile.h</c> 的 <c>SH_AREC_*</c> 宏；
    /// 语义依据分析报告 §4.19「ACT 记录字段实测」与 §4.19.1「尾部字段的去向与语义」（U18 已结案）。
    ///
    /// <para>记录与单位对象的对应（分析报告 §4.19 / §4.19.1）：
    /// <c>+0x00</c> 单位类型 id（= HUMAN.HUM 职业索引 / MAN 形象类）、<c>+0x05</c> 队别（0 我 / 1 中 / 2 敌 / 4 特殊）、
    /// <c>+0x06</c>/<c>+0x08</c> 格坐标 x/y、<c>+0x0C</c> 布置等级、<c>+0x0E</c> 布尔标志、
    /// <c>+0x0F</c> 初始行动状态码、<c>+0x18</c> 起 7 个 u16 物品/装备槽（1 基道具 id，0 = 空）。</para>
    /// </summary>
    public static class ActFields
    {
        /// <summary>u16 单位类型 id。</summary>
        public const int Type = 0x00;

        /// <summary>u16 → 单位对象 <c>+0x26</c>（用途未定，报告 §4.19.1）。</summary>
        public const int F2 = 0x02;

        /// <summary>u8 朝向 / 动画相位（0..3）→ 单位 <c>+0x122</c>。</summary>
        public const int F4 = 0x04;

        /// <summary>u8 队别：0 我方 / 1 中立（AI 友军）/ 2 敌方 / 4 特殊对象（不走单位绘制）。</summary>
        public const int Team = 0x05;

        /// <summary>u16 格坐标 x（63/63 张图严格小于对应 MAP 的 w）。</summary>
        public const int X = 0x06;

        /// <summary>u16 格坐标 y（63/63 张图严格小于对应 MAP 的 h）。</summary>
        public const int Y = 0x08;

        /// <summary>u16 第三坐标分量（全库 2,228 条恒 0）。</summary>
        public const int Fa = 0x0A;

        /// <summary>u16 布置等级（实测 0..42）。</summary>
        public const int Level = 0x0C;

        /// <summary>u8 布尔标志（0/1）→ 单位标志位 0x20000。</summary>
        public const int Flag = 0x0E;

        /// <summary>u8 初始行动状态码（0..9）→ 单位 <c>+0x94</c>。</summary>
        public const int Action = 0x0F;

        /// <summary>u16 → 单位 <c>+0x96</c>：目标 / 关联对象索引。</summary>
        public const int F10 = 0x10;

        /// <summary>u32 → 单位 <c>+0x98</c>：目标格坐标 X/Y（两个 u16）。</summary>
        public const int F12 = 0x12;

        /// <summary>u16 → 单位 <c>+0x9C</c>：目标第三坐标 Z（实测恒 0）。</summary>
        public const int F16 = 0x16;

        /// <summary>u16 物品 / 装备槽数组起点（7 槽，1 基道具 id，0 = 空）。</summary>
        public const int Slot0 = 0x18;

        /// <summary>物品 / 装备槽个数。</summary>
        public const int SlotN = 7;

        /// <summary>
        /// 第 k 个槽的字段偏移（k = 0..6，每槽 u16，到 <c>+0x25</c> 正好排满 38 B）。
        /// 对应旧 C CLI 里的 <c>s_slot_off[]</c>；k 越界时返回的偏移会让 <see cref="ShAct.Get"/>/<see cref="ShAct.Set"/> 返回 -1。
        /// </summary>
        public static int SlotOff(int k)
        {
            return Slot0 + 2 * k;
        }
    }

    /// <summary>
    /// 关卡布阵表 <c>Map\*.ACT</c> 的读取 / 校验 / 字段读写 / 增删记录 / 安全写盘。
    /// 对应旧 C <c>mapfile.c</c> 的 ACT 部分（<c>sh_act_load</c> / <c>sh_act_get</c> / <c>sh_act_set</c> /
    /// <c>sh_act_delete</c> / <c>sh_act_insert</c> / <c>sh_act_write</c>，结构体 <c>sh_act</c>）。
    ///
    /// <para><b>格式</b>（分析报告 §4.11.3「ACT（对象/事件表）」；63/63 全库闭合）：
    /// 11 B 头 <c>'A','C','T'</c> + u8 ver(=2) + u8 sub(=1) + u8 n + u8 0 + u32 dataOffset(=11)，
    /// 之后 n 条 38 B 记录，<c>size == 11 + 38n</c>（全库 n 范围 4..103，共 2,228 条）。</para>
    ///
    /// <para>38 B 记录字段见 <see cref="ActFields"/>；其中 <c>+6</c>/<c>+8</c> 是格坐标，
    /// 63/63 张图严格落在同名 MAP 的 w×h 内。</para>
    ///
    /// <para><b>数据安全</b>：ACT 是游戏本体数据（「关卡初始布阵」；分析报告 §4.19.2：只用于关卡初始化，
    /// 读档不重读 ACT），因此 <see cref="Write"/> 覆盖磁盘文件前<b>一定先备份</b>
    /// （同目录 <c>&lt;原名&gt;_YYYYMMDD-HHMMSS.bak</c>）；若调用方紧挨着先调用了 <see cref="Backup"/>，
    /// 则复用那次备份，不重复生成。</para>
    ///
    /// <para><b>返回码</b>（与旧 C 一致）：<c>0</c> 成功；<c>-1</c> 打不开 / 文件太短 / 参数或下标非法；
    /// <c>-2</c> 内存不足，或「只读未载入」的 Get/Set，或 <see cref="Delete"/> 时只剩 1 条（旧 C 拒绝清空文件），
    /// 或写后重读校验不一致；<c>-3</c> 魔数 / 版本 / dataOffset 不对，或 <see cref="Insert"/> 超过 255 条上限；
    /// <c>-4</c> 长度与记录数不自洽。</para>
    /// </summary>
    public sealed class ShAct
    {
        /// <summary>文件头长度（11 B）。</summary>
        public const int Hdr = 11;

        /// <summary>单条记录长度（38 B）。</summary>
        public const int Rec = 38;

        /// <summary>记录数上限（头部 count 是 u8）。</summary>
        public const int Max = 255;

        /// <summary>头部字段偏移：u8 ver。</summary>
        public const int HdrVer = 3;

        /// <summary>头部字段偏移：u8 sub。</summary>
        public const int HdrSub = 4;

        /// <summary>头部字段偏移：u8 记录数 n。</summary>
        public const int HdrCount = 5;

        /// <summary>头部字段偏移：u32 数据区偏移（固定 11）。</summary>
        public const int HdrDataOffset = 7;

        /// <summary>头部 dataOffset 字段的固定值（= 文件头长度 11）。</summary>
        public const int DataOffset = 11;

        private byte[] _data;
        private bool _backupCoversNextWrite;

        /// <summary>空实例（未载入）：Get/Set 返回 -2，写盘返回 -1。一般用 <see cref="Load"/> 取得实例。</summary>
        public ShAct()
        {
        }

        /// <summary>来源文件完整路径（<see cref="Adopt"/> 且未给 path 时为空串）。</summary>
        public string Path { get; private set; }

        /// <summary>记录数（= 头部 byte[5]；<see cref="Delete"/>/<see cref="Insert"/> 会同步改写它）。</summary>
        public int Count { get; private set; }

        /// <summary>文件总长度（字节）。恒等于 <c>Hdr + Rec * Count</c>。</summary>
        public int Size { get { return _data == null ? 0 : _data.Length; } }

        /// <summary>是否已载入数据。</summary>
        public bool IsLoaded { get { return _data != null; } }

        // ------------------------------------------------------------------ 载入

        /// <summary>
        /// 从文件读入并校验（魔数 / ver / sub / dataOffset / 长度与记录数自洽）。
        /// 对应旧 C <c>sh_act_load</c>。
        /// </summary>
        /// <returns>0 成功；-1 / -2 / -3 / -4 见类型注释。</returns>
        public static int Load(string path, out ShAct a)
        {
            a = null;
            if (string.IsNullOrEmpty(path)) return -1;

            byte[] data;
            if (!TryReadFile(path, out data)) return -1;
            if (data.Length < Hdr + Rec) return -1; // 旧 C 在读入前就按「太短」返回 -1
            return Parse(data, path, out a);
        }

        /// <summary>
        /// 从内存字节接管一份 ACT（撤销 / 重做 / 内存态构造测试用例用）。按约定<b>拷贝一份</b>传入数组。
        /// 旧 C 没有对应函数（C 版 ACT 无 adopt）；行为与 <see cref="Load"/> 的校验一致。
        /// </summary>
        public static int Adopt(out ShAct a, byte[] data)
        {
            return Adopt(out a, data, null);
        }

        /// <summary>
        /// <see cref="Adopt(out ShAct, byte[])"/> 的重载：额外保留来源路径，使恢复出来的实例仍可
        /// <see cref="Write"/> 回原文件。
        /// </summary>
        public static int Adopt(out ShAct a, byte[] data, string path)
        {
            a = null;
            if (data == null) return -1;

            byte[] copy;
            if (!TryClone(data, out copy)) return -2;
            return Parse(copy, path, out a);
        }

        /// <summary>
        /// 在<b>本实例内</b>用另一份字节替换数据，<see cref="Path"/> 保持不变（撤销/重做的「灌回」）。
        /// 失败时本实例保持原状。
        /// </summary>
        public int AdoptFrom(byte[] data)
        {
            if (data == null) return -1;

            byte[] copy;
            if (!TryClone(data, out copy)) return -2;
            ShAct tmp;
            int rc = Parse(copy, Path, out tmp);
            if (rc != 0) return rc;

            _data = tmp._data;
            Count = tmp.Count;
            _backupCoversNextWrite = false;
            return 0;
        }

        /// <summary>当前数据的完整文件字节（拷贝）。未载入时返回 null。</summary>
        public byte[] ToArray()
        {
            if (_data == null) return null;
            return (byte[])_data.Clone();
        }

        /// <summary>取第 idx 条记录的 38 B 拷贝（供界面明细 / 增删复制用）。越界或未载入返回 null。</summary>
        public byte[] GetRecord(int idx)
        {
            if (_data == null) return null;
            if (idx < 0 || idx >= Count) return null;
            return ByteUtil.Slice(_data, Hdr + idx * Rec, Rec);
        }

        // ------------------------------------------------------------------ 字段读写

        /// <summary>
        /// 读第 idx 条记录内偏移 off、宽度 size（1/2/4）字节的无符号字段。
        /// 对应旧 C <c>sh_act_get</c>。
        /// </summary>
        /// <returns>字段值；-1 下标 / 偏移 / 宽度非法；-2 未载入。</returns>
        public int Get(int idx, int off, int size)
        {
            if (_data == null) return -2;
            if (idx < 0 || idx >= Count) return -1;
            if (!IsValidField(off, size)) return -1;
            return ByteUtil.Read(_data, Hdr + idx * Rec + off, size);
        }

        /// <summary>
        /// 写第 idx 条记录内偏移 off、宽度 size（1/2/4）字节的字段。
        /// 对应旧 C <c>sh_act_set</c>。
        /// </summary>
        /// <returns>0 成功；-1 下标 / 偏移 / 宽度非法；-2 未载入或值超出该宽度（1 B: 0..255、2 B: 0..65535）。</returns>
        public int Set(int idx, int off, int size, int v)
        {
            if (_data == null) return -2;
            if (idx < 0 || idx >= Count) return -1;
            if (!IsValidField(off, size)) return -1;
            if (size == 1 && (v < 0 || v > 0xFF)) return -2;
            if (size == 2 && (v < 0 || v > 0xFFFF)) return -2;
            ByteUtil.Write(_data, Hdr + idx * Rec + off, size, v);
            return 0;
        }

        // ------------------------------------------------------------------ 增删记录

        /// <summary>
        /// 删除第 idx 条记录：后续记录整体前移，记录数与文件长度各减 38 B，并同步头部 count 字节。
        /// 对应旧 C <c>sh_act_delete</c>。
        /// </summary>
        /// <returns>0 成功；-1 未载入或下标非法；-2 只剩 1 条（旧 C 拒绝把文件清空成 0 条）。</returns>
        public int Delete(int idx)
        {
            if (_data == null) return -1;
            if (idx < 0 || idx >= Count) return -1;
            if (Count <= 1) return -2;

            Buffer.BlockCopy(_data, Hdr + (idx + 1) * Rec, _data, Hdr + idx * Rec, (Count - idx - 1) * Rec);
            Array.Resize(ref _data, _data.Length - Rec);
            Count--;
            _data[HdrCount] = (byte)Count;
            return 0;
        }

        /// <summary>
        /// 在第 idx 条处插入一条 38 B 记录（idx == Count 表示追加）：后续记录整体后移，
        /// 记录数与文件长度各加 38 B，并同步头部 count 字节。
        /// 对应旧 C <c>sh_act_insert</c>（C 版要求调用方给足 38 B；C# 版对 null / 短数组返回 -1）。
        /// </summary>
        /// <returns>0 成功；-1 未载入 / 下标非法 / rec38 为 null 或不足 38 B；-2 内存不足；-3 已达 255 条上限。</returns>
        public int Insert(int idx, byte[] rec38)
        {
            if (_data == null) return -1;
            if (rec38 == null || rec38.Length < Rec) return -1;
            if (idx < 0 || idx > Count) return -1;
            if (Count >= Max) return -3;

            byte[] grown;
            try
            {
                grown = new byte[_data.Length + Rec];
            }
            catch (OutOfMemoryException)
            {
                return -2;
            }

            int headLen = Hdr + idx * Rec;
            Buffer.BlockCopy(_data, 0, grown, 0, headLen);
            Buffer.BlockCopy(rec38, 0, grown, headLen, Rec);
            Buffer.BlockCopy(_data, headLen, grown, headLen + Rec, _data.Length - headLen);
            _data = grown;
            Count++;
            _data[HdrCount] = (byte)Count;
            return 0;
        }

        // ------------------------------------------------------------------ 备份 / 写盘

        /// <summary>
        /// 在文件同目录生成 <c>&lt;原名&gt;_YYYYMMDD-HHMMSS.bak</c> 备份（不覆盖已有备份）。
        /// 对应旧 C <c>sh_act_backup</c>；成功后下一次 <see cref="Write"/> 不再重复备份。
        /// </summary>
        /// <param name="path">备份文件完整路径；失败时为 null。</param>
        /// <returns>0 成功；-1 未载入 / 无来源路径 / 备份失败。</returns>
        public int Backup(out string path)
        {
            path = null;
            if (_data == null) return -1;
            if (string.IsNullOrEmpty(Path)) return -1;
            if (!TryMakeSiblingBackup(Path, out path)) return -1;
            _backupCoversNextWrite = true;
            return 0;
        }

        /// <summary>
        /// 原子写回来源文件 + 重读校验。对应旧 C <c>sh_act_write</c>。
        /// 流程：<b>备份</b>（未显式 Backup 时自动兜底）→ 写 <c>&lt;path&gt;.tmp</c> 并校验长度 → 覆盖目标 →
        /// 重新 <see cref="Load"/> 比对长度 / count 与全部记录字节。
        /// </summary>
        /// <returns>0 成功；-1 未载入 / 无路径 / 备份或写盘失败；-2 重读校验不一致。</returns>
        public int Write()
        {
            if (_data == null) return -1;
            if (string.IsNullOrEmpty(Path)) return -1;

            if (!_backupCoversNextWrite)
            {
                string ignored;
                if (!TryMakeSiblingBackup(Path, out ignored)) return -1; // 绝不在无备份的情况下覆盖游戏数据
            }
            _backupCoversNextWrite = false;

            if (!TryWriteFile(Path, _data)) return -1;

            ShAct chk;
            int rc = Load(Path, out chk);
            if (rc != 0) return -2;
            if (chk.Size != Size || chk.Count != Count) return -2;
            if (!BytesEqual(chk._data, _data)) return -2;
            return 0;
        }

        // ------------------------------------------------------------------ 内部

        private static bool IsValidField(int off, int size)
        {
            if (off < 0) return false;
            if (size != 1 && size != 2 && size != 4) return false; // 契约只接受 1/2/4（旧 C 的 size=3 怪癖不复制）
            return off + size <= Rec;
        }

        private static int Parse(byte[] data, string path, out ShAct a)
        {
            a = null;
            if (data == null) return -1;
            if (data.Length < Hdr + Rec) return -1;

            // 魔数 + 版本 + 子版本（旧 C：memcmp "ACT" 且 data[3]==2 且 data[4]==1）
            if (data[0] != (byte)'A' || data[1] != (byte)'C' || data[2] != (byte)'T' ||
                data[HdrVer] != 2 || data[HdrSub] != 1) return -3;

            // dataOffset 固定为 11（63/63）
            if (ByteUtil.U32(data, HdrDataOffset) != (uint)DataOffset) return -3;

            int n = data[HdrCount];
            if (data.Length != Hdr + Rec * n) return -4;

            ShAct r = new ShAct();
            r._data = data;
            r.Path = path;
            r.Count = n;

            a = r;
            return 0;
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }

        private static bool TryReadFile(string path, out byte[] data)
        {
            data = null;
            try
            {
                data = File.ReadAllBytes(path);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (ArgumentException) { return false; }
            catch (NotSupportedException) { return false; }
            catch (System.Security.SecurityException) { return false; }
        }

        private static bool TryClone(byte[] src, out byte[] copy)
        {
            copy = null;
            try
            {
                copy = (byte[])src.Clone();
                return true;
            }
            catch (OutOfMemoryException)
            {
                return false;
            }
        }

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