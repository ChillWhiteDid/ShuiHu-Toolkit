using System;
using System.IO;

namespace ShuiHuEdit.Core
{
    /// <summary>
    /// 关卡棋盘 <c>Map\*.MAP</c> 的读取 / 校验 / 内存改写 / 安全写盘。
    /// 对应旧 C <c>mapfile.c</c> 的 MAP 部分（<c>sh_map_load</c> / <c>sh_map_adopt</c> / <c>sh_map_tile</c> 等，
    /// 结构体 <c>sh_map</c>）。
    ///
    /// <para><b>格式</b>（分析报告 §4.11.1「MAP（棋盘）」+ §4.36.2「U15 结案」；63/63 全库闭合）：
    /// 9 B 头 <c>'M','A','P',0x00</c> + u8 ver(=1) + u16 w + u16 h；之后是 n 条 5 B 记录，
    /// <c>size == 9 + 5n</c> 且 <c>n = w*h + 附加层条数</c>。</para>
    ///
    /// <para>记录流<b>不是</b>「先 w*h 条格记录、再一段层记录」，而是<b>单一交织流</b>：
    /// 读格 0 的格记录，若这条记录 <c>+2</c> 的 bit1（值 2）置位，则紧跟 1 条属于格 0 的附加层记录
    /// （附加层记录自带同一位，可继续向后链）；链完才是格 1 的格记录，依此类推。</para>
    ///
    /// <para>5 B 记录：<c>+0</c> u16 tileId、<c>+2</c> u8 flag（全库只出现 0 / 2）、
    /// <c>+3</c> u8 sub（全库只出现 0 / 0x40 / 0x80 / 0xC0）、<c>+4</c> u8 恒 0。</para>
    ///
    /// <para>棋盘坐标行优先 <c>idx = y*w + x</c>，与 ACT 记录 <c>+6/+8</c> 的 (x,y) 同一坐标系。</para>
    ///
    /// <para><b>数据安全</b>：MAP 是游戏本体数据（改动对所有存档与新开局生效），
    /// 因此 <see cref="Write"/> 覆盖磁盘文件前<b>一定先备份</b>（同目录
    /// <c>&lt;原名&gt;_YYYYMMDD-HHMMSS.bak</c>，由 <see cref="FileIo.MakeSiblingBackup"/> 完成）；
    /// 若调用方紧挨着先调用了 <see cref="Backup"/>，则复用那次备份，不重复生成。</para>
    ///
    /// <para><b>返回码</b>（与旧 C 一致）：<c>0</c> 成功；<c>-1</c> 打不开 / 文件太短 / 参数非法；
    /// <c>-2</c> 内存不足（或写后重读校验不一致）；<c>-3</c> 魔数或版本不对；
    /// <c>-4</c> 尺寸或长度不自洽；<c>-5</c> 记录流走不完（未被 w*h 个格恰好铺满）。</para>
    /// </summary>
    public sealed class ShMap
    {
        /// <summary>文件头长度（9 B）。</summary>
        public const int Hdr = 9;

        /// <summary>单条记录长度（5 B，格记录与附加层记录同长）。</summary>
        public const int Rec = 5;

        /// <summary>宽度上限（旧实现按 1..255 做自洽校验）。</summary>
        public const int MaxW = 255;

        /// <summary>高度上限（旧实现按 1..255 做自洽校验）。</summary>
        public const int MaxH = 255;

        /// <summary>原版全库实测最大 tileId（0..1017）；写入允许 0..65535，此值仅供界面提示用。</summary>
        public const int MaxTileHint = 1017;

        /// <summary>5 B 记录内字段偏移：tileId（u16）。</summary>
        public const int TileOff = 0;

        /// <summary>5 B 记录内字段偏移：flag（u8）。</summary>
        public const int FlagOff = 2;

        /// <summary>5 B 记录内字段偏移：sub（u8，取值 0 / 0x40 / 0x80 / 0xC0）。</summary>
        public const int SubOff = 3;

        /// <summary>5 B 记录内字段偏移：tail（u8，恒 0）。</summary>
        public const int TailOff = 4;

        /// <summary>flag 的 bit1：该记录后面还有属于同一格的附加层记录。</summary>
        public const int FlagHasLayer = 0x02;

        private byte[] _data;
        private int[] _cellOff;    // cells 项：每个格记录在 _data 内的偏移
        private int[] _layerOff;   // layers 项：附加层记录在 _data 内的偏移（按格顺序、按链序）
        private int[] _layerStart; // cells+1 项：格 c 的附加层区间是 [_layerStart[c], _layerStart[c+1])
        private bool _backupCoversNextWrite;

        /// <summary>空实例（未载入）：所有读取返回 -2，写盘返回 -1。一般用 <see cref="Load"/> 取得实例。</summary>
        public ShMap()
        {
        }

        /// <summary>来源文件完整路径（<see cref="Adopt"/> 且未给 path 时为空串）。</summary>
        public string Path { get; private set; }

        /// <summary>文件总长度（字节，含 9 B 头）。</summary>
        public int Size { get { return _data == null ? 0 : _data.Length; } }

        /// <summary>棋盘宽（格数）。</summary>
        public int W { get; private set; }

        /// <summary>棋盘高（格数）。</summary>
        public int H { get; private set; }

        /// <summary>记录总数 n（= w*h + 附加层条数）。</summary>
        public int N { get; private set; }

        /// <summary>格子数 w*h。</summary>
        public int Cells { get; private set; }

        /// <summary>附加层记录条数（= N - Cells）。</summary>
        public int Layers { get; private set; }

        /// <summary>是否已载入数据。</summary>
        public bool IsLoaded { get { return _data != null; } }

        // ------------------------------------------------------------------ 载入

        /// <summary>
        /// 从文件读入并做全量校验（9+5n 闭合、n &gt;= w*h、记录流恰好铺满、魔数/版本、尺寸上限）。
        /// 对应旧 C <c>sh_map_load</c>。
        /// </summary>
        /// <returns>0 成功；-1 / -2 / -3 / -4 / -5 见类型注释。</returns>
        public static int Load(string path, out ShMap m)
        {
            m = null;
            if (string.IsNullOrEmpty(path)) return -1;

            byte[] data;
            if (!TryReadFile(path, out data)) return -1;
            if (data.Length < Hdr + Rec) return -1; // 旧 C 在读入前就按「太短」返回 -1
            return Parse(data, path, out m);
        }

        /// <summary>
        /// 从内存字节接管一份 MAP（撤销/重做用）。与旧 C <c>sh_map_adopt</c> 的差别：
        /// C 版转移指针所有权，C# 版按约定<b>拷贝一份</b>，调用方的数组不受影响。
        /// 对应旧 C <c>sh_map_adopt</c>。
        /// </summary>
        /// <param name="m">成功时为新实例；失败时为 null。</param>
        /// <param name="data">完整文件字节（含 9 B 头）。</param>
        /// <returns>0 成功；-1 / -2 / -3 / -4 / -5 见类型注释。</returns>
        public static int Adopt(out ShMap m, byte[] data)
        {
            return Adopt(out m, data, null);
        }

        /// <summary>
        /// <see cref="Adopt(out ShMap, byte[])"/> 的重载：额外保留来源路径，
        /// 使撤销/重做恢复出来的实例仍可 <see cref="Write"/> 回原文件。
        /// </summary>
        public static int Adopt(out ShMap m, byte[] data, string path)
        {
            m = null;
            if (data == null) return -1;

            byte[] copy;
            if (!TryClone(data, out copy)) return -2;
            return Parse(copy, path, out m);
        }

        /// <summary>
        /// 在<b>本实例内</b>用另一份字节替换数据，<see cref="Path"/> 保持不变。
        /// 这是旧 C <c>sh_map_adopt(&amp;m, data, size)</c> 的等价物（C 版不改 <c>m-&gt;path</c>），
        /// 供撤销/重做把快照灌回同一个对象。失败时本实例保持原状。
        /// </summary>
        /// <returns>0 成功；-1 / -2 / -3 / -4 / -5 见类型注释。</returns>
        public int AdoptFrom(byte[] data)
        {
            if (data == null) return -1;

            byte[] copy;
            if (!TryClone(data, out copy)) return -2;
            ShMap tmp;
            int rc = Parse(copy, Path, out tmp);
            if (rc != 0) return rc;

            CopyStateFrom(tmp);
            _backupCoversNextWrite = false;
            return 0;
        }

        /// <summary>
        /// 当前数据的完整文件字节（拷贝）。撤销/重做时用它做快照。
        /// 未载入时返回 null。
        /// </summary>
        public byte[] ToArray()
        {
            if (_data == null) return null;
            return (byte[])_data.Clone();
        }

        // ------------------------------------------------------------------ 读格

        /// <summary>取格 (x,y) 的格记录 tileId。对应旧 C <c>sh_map_tile</c>。越界返回 -1，未载入返回 -2。</summary>
        public int Tile(int x, int y)
        {
            int c = CellIndex(x, y);
            if (c < 0) return c;
            return ByteUtil.U16(_data, _cellOff[c] + TileOff);
        }

        /// <summary>取格 (x,y) 的格记录 flag。对应旧 C <c>sh_map_flag</c>。越界返回 -1，未载入返回 -2。</summary>
        public int Flag(int x, int y)
        {
            int c = CellIndex(x, y);
            if (c < 0) return c;
            return _data[_cellOff[c] + FlagOff];
        }

        /// <summary>取格 (x,y) 的格记录 sub。对应旧 C <c>sh_map_sub</c>。越界返回 -1，未载入返回 -2。</summary>
        public int Sub(int x, int y)
        {
            int c = CellIndex(x, y);
            if (c < 0) return c;
            return _data[_cellOff[c] + SubOff];
        }

        /// <summary>
        /// 格 (x,y) 的附加层条数。对应旧 C <c>sh_map_layer_n</c>。
        /// 越界返回 -1，未载入返回 -2。
        /// </summary>
        public int LayerCount(int x, int y)
        {
            int c = CellIndex(x, y);
            if (c < 0) return c;
            return _layerStart[c + 1] - _layerStart[c];
        }

        /// <summary>
        /// 格 (x,y) 第 k 条附加层（k 从 0 起，按文件链序）的 tileId。
        /// 对应旧 C <c>sh_map_layer_tile</c>。k 越界返回 -1；坐标越界返回 -1，未载入返回 -2。
        /// </summary>
        public int LayerTile(int x, int y, int k)
        {
            int c = CellIndex(x, y);
            if (c < 0) return c;
            int first = _layerStart[c];
            int count = _layerStart[c + 1] - first;
            if (k < 0 || k >= count) return -1; // 先比条数再相加，避免 k 极大时 int 溢出
            return ByteUtil.U16(_data, _layerOff[first + k] + TileOff);
        }

        /// <summary>
        /// 格 (x,y) 第 k 条附加层的 <b>sub</b> 字节（图层抬升，实测取值 0/64/128/192 像素）。
        /// Q10 补充：旧 API 只有 <see cref="Sub"/>（格记录自己的 sub，实测恒 0）与
        /// <see cref="LayerTile"/>，拿不到「每条层自己的 z」——渲染器只能自己再解析一遍 5 B 记录流。
        /// 越界返回 -1，未载入返回 -2。
        /// </summary>
        public int LayerSub(int x, int y, int k)
        {
            int c = CellIndex(x, y);
            if (c < 0) return c;
            int first = _layerStart[c];
            int count = _layerStart[c + 1] - first;
            if (k < 0 || k >= count) return -1;
            return _data[_layerOff[first + k] + SubOff];
        }

        // ------------------------------------------------------------------ 改格

        /// <summary>
        /// 只改内存中的格 tileId（不动 flag/sub/附加层，也不写盘）。对应旧 C <c>sh_map_set_tile</c>。
        /// </summary>
        /// <returns>0 成功；-1 坐标越界或未载入（旧 C 把 -2 也归为 -1）；-2 值超出 u16。</returns>
        public int SetTile(int x, int y, int v)
        {
            int c = CellIndex(x, y);
            if (c < 0) return -1;
            if (v < 0 || v > 65535) return -2;
            ByteUtil.SetU16(_data, _cellOff[c] + TileOff, v);
            return 0;
        }

        // ------------------------------------------------------------------ 备份 / 写盘

        /// <summary>
        /// 在文件同目录生成 <c>&lt;原名&gt;_YYYYMMDD-HHMMSS.bak</c> 备份（不覆盖已有备份）。
        /// 对应旧 C <c>sh_map_backup</c>；成功后下一次 <see cref="Write"/> 不再重复备份。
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
        /// 原子写回来源文件 + 重读校验。对应旧 C <c>sh_map_write</c>。
        /// 流程：<b>备份</b>（未显式 Backup 时自动兜底）→ 写 <c>&lt;path&gt;.tmp</c> 并校验长度 → 覆盖目标 →
        /// 重新 <see cref="Load"/> 比对长度 / w / h / n / layers / 每格 tile / 每格附加层数与 tile，
        /// 最后做整体字节比较（等价旧 C 的 <c>memcmp</c>）。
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

            ShMap chk;
            int rc = Load(Path, out chk);
            if (rc != 0) return -2;
            if (chk.Size != Size || chk.W != W || chk.H != H || chk.N != N || chk.Layers != Layers) return -2;

            for (int y = 0; y < H; y++)
            {
                for (int x = 0; x < W; x++)
                {
                    if (chk.Tile(x, y) != Tile(x, y)) return -2;
                    int ln = LayerCount(x, y);
                    if (chk.LayerCount(x, y) != ln) return -2;
                    for (int k = 0; k < ln; k++)
                    {
                        if (chk.LayerTile(x, y, k) != LayerTile(x, y, k)) return -2;
                    }
                }
            }

            if (!BytesEqual(chk._data, _data)) return -2;
            return 0;
        }

        // ------------------------------------------------------------------ 内部

        private int CellIndex(int x, int y)
        {
            if (_data == null) return -2;
            if (x < 0 || y < 0 || x >= W || y >= H) return -1;
            return y * W + x;
        }

        private void CopyStateFrom(ShMap src)
        {
            _data = src._data;
            _cellOff = src._cellOff;
            _layerOff = src._layerOff;
            _layerStart = src._layerStart;
            W = src.W;
            H = src.H;
            N = src.N;
            Cells = src.Cells;
            Layers = src.Layers;
        }

        /// <summary>校验并建立索引；data 的所有权交给返回的实例（调用方不要再改它）。</summary>
        private static int Parse(byte[] data, string path, out ShMap m)
        {
            m = null;
            if (data == null) return -1;
            if (data.Length < Hdr + Rec) return -1;

            // 魔数 + 版本（旧 C：memcmp "MAP" 且 data[3]==0 且 data[4]==1）
            if (data[0] != (byte)'M' || data[1] != (byte)'A' || data[2] != (byte)'P' ||
                data[3] != 0 || data[4] != 1) return -3;

            int w = ByteUtil.U16(data, 5);
            int h = ByteUtil.U16(data, 7);
            if (w <= 0 || h <= 0 || w > MaxW || h > MaxH) return -4;

            int cells = w * h;
            if ((data.Length - Hdr) % Rec != 0) return -4;
            int n = (data.Length - Hdr) / Rec;
            if (n < cells) return -4;

            int extra = n - cells;
            int[] cellOff;
            int[] layerOff;
            int[] layerStart;
            try
            {
                cellOff = new int[cells];
                layerOff = new int[extra];
                layerStart = new int[cells + 1];
            }
            catch (OutOfMemoryException)
            {
                return -2;
            }

            // 记录流：每个格一条格记录，flag 的 bit1 置位则继续读该格的附加层（可链式）
            int off = Hdr;
            int li = 0;
            for (int i = 0; i < cells; i++)
            {
                if (off + Rec > data.Length) return -5;
                cellOff[i] = off;
                layerStart[i] = li;
                while ((data[off + FlagOff] & FlagHasLayer) != 0)
                {
                    off += Rec;
                    if (li >= extra) return -5; // 附加层条数超过 n - cells
                    if (off + Rec > data.Length) return -5;
                    layerOff[li] = off;
                    li++;
                }
                off += Rec;
            }
            layerStart[cells] = li;

            if (li != extra) return -5;   // 记录数不等于 w*h + 附加层条数
            if (off != data.Length) return -5; // 尾部还有残留记录

            ShMap r = new ShMap();
            r._data = data;
            r.Path = path;
            r.W = w;
            r.H = h;
            r.N = n;
            r.Cells = cells;
            r.Layers = li;
            r._cellOff = cellOff;
            r._layerOff = layerOff;
            r._layerStart = layerStart;

            m = r;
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