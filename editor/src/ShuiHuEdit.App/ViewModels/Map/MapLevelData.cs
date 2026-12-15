using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.ViewModels.Map
{
    /// <summary>
    /// GRP 条目元数据（宽 / 高 / 绘制锚点）。Core 的 <see cref="ShGrp"/> 只暴露「解码像素 + 宽高」，
    /// 但地图渲染必须知道每条目的锚点（原版投影公式 <c>sx = ((h-gy+gx)*46 - 锚点X)</c>、
    /// <c>sy = ((gx+gy)*23 - 锚点Y - z)</c>），所以这里按 GRP 20 B 条目表自己读一遍元数据。
    ///
    /// <para>GRP 容器（报告 §4.17 / §4.34.3）：139 B 头，头内 "GRP"@+0、u16 条目数@+5、
    /// u32 条目表偏移@+7；条目 20 B：+0 u32 载荷偏移 / +6 u16 宽 / +8 u16 高 /
    /// +0x0A i16 锚点X / +0x0C i16 锚点Y / +0x0E u8 编码 / +0x10 u32 载荷长度。</para>
    /// </summary>
    public sealed class GrpMeta
    {
        /// <summary>条目数（= 头 u16@+5）。</summary>
        public int Count;

        /// <summary>每条目宽（像素）。</summary>
        public int[] W;

        /// <summary>每条目高（像素）。</summary>
        public int[] H;

        /// <summary>每条目锚点 X（i16；原版投影时从格子投影点里减掉它）。</summary>
        public int[] Ax;

        /// <summary>每条目锚点 Y（i16；原版投影时从格子投影点里减掉它，上层还要再减 z）。</summary>
        public int[] Ay;

        /// <summary>
        /// 读 GRP 的条目表（只读文件头 + 条目表，不读像素载荷）。失败返回 <c>null</c>（调用方退化为「按宽高居中」）。
        /// </summary>
        public static GrpMeta Read(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (fs.Length < 20) return null;
                    var head = new byte[11];
                    if (ReadExact(fs, 0, head, head.Length) < 0) return null;
                    if (head[0] != (byte)'G' || head[1] != (byte)'R' || head[2] != (byte)'P') return null;

                    int count = ByteUtil.U16(head, 5);
                    long table = ByteUtil.U32(head, 7);
                    if (count <= 0 || count > 4096) return null;
                    if (table < 0 || table + (long)count * ShGrp.EntrySize > fs.Length) return null;

                    var buf = new byte[count * ShGrp.EntrySize];
                    if (ReadExact(fs, table, buf, buf.Length) < 0) return null;

                    var meta = new GrpMeta
                    {
                        Count = count,
                        W = new int[count],
                        H = new int[count],
                        Ax = new int[count],
                        Ay = new int[count],
                    };
                    for (int i = 0; i < count; i++)
                    {
                        int e = i * ShGrp.EntrySize;
                        meta.W[i] = ByteUtil.U16(buf, e + 6);
                        meta.H[i] = ByteUtil.U16(buf, e + 8);
                        meta.Ax[i] = ByteUtil.S16(buf, e + 10);
                        meta.Ay[i] = ByteUtil.S16(buf, e + 12);
                    }
                    return meta;
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (System.Security.SecurityException) { return null; }
        }

        /// <summary>读满指定长度；短读返回 -1。</summary>
        private static int ReadExact(FileStream fs, long offset, byte[] buf, int count)
        {
            if (offset < 0 || count < 0 || count > buf.Length) return -1;
            if (offset + count > fs.Length) return -1;
            fs.Position = offset;
            int got = 0;
            while (got < count)
            {
                int n = fs.Read(buf, got, count - got);
                if (n <= 0) return -1;
                got += n;
            }
            return got;
        }
    }

    /// <summary>
    /// 一个已解码的 8bpp 图块 / 精灵：像素索引（0 = 透明）+ 尺寸 + 绘制锚点。
    ///
    /// <para>绘制规则（照原版 <c>FUN_00412C00</c> / <c>FUN_00412C70</c>）：
    /// 屏幕左上 = <c>(格子投影点X - Ax, 格子投影点Y - Ay - z)</c>；
    /// 地面图块的锚点实测是 (45,23)（= 半宽半高，等价于「居中」），上层图块锚点逐条不同（树/屋顶的基点）。</para>
    /// </summary>
    public sealed class GrpTile
    {
        /// <summary>图块在所属 GRP 里的 0 基下标（调试用）。</summary>
        public int Id;

        /// <summary>宽（像素）。</summary>
        public int W;

        /// <summary>高（像素）。</summary>
        public int H;

        /// <summary>锚点 X：绘制时从格子投影点减掉。</summary>
        public int Ax;

        /// <summary>锚点 Y：绘制时从格子投影点减掉（上层再减 z）。</summary>
        public int Ay;

        /// <summary>8bpp 调色板索引像素（0 = 透明），长度 = W×H。</summary>
        public byte[] Px;

        private BitmapSource _bmp;

        /// <summary>
        /// 转成 32bpp BGRA 位图（调色板索引 0 转成全透明）。用于图块板缩略图；创建后 Freeze，可跨线程缓存。
        /// </summary>
        public BitmapSource ToBitmap(byte[] paletteBgra)
        {
            if (_bmp != null) return _bmp;
            if (Px == null || W <= 0 || H <= 0) return null;
            if (paletteBgra == null || paletteBgra.Length < 1024) return null;

            var pixels = new byte[W * H * 4];
            for (int i = 0; i < W * H; i++)
            {
                byte c = Px[i];
                if (c == 0) continue;                 // 透明：全 0（A=0）
                int p = c * 4;
                int o = i * 4;
                pixels[o + 0] = paletteBgra[p + 0];
                pixels[o + 1] = paletteBgra[p + 1];
                pixels[o + 2] = paletteBgra[p + 2];
                pixels[o + 3] = 255;
            }
            BitmapSource bmp = BitmapSource.Create(W, H, 96, 96, PixelFormats.Bgra32, null, pixels, W * 4);
            bmp.Freeze();
            _bmp = bmp;
            return _bmp;
        }
    }

    /// <summary>
    /// 一张关卡（<c>Map\&lt;名&gt;.MAP</c> + 同名 <c>.ACT</c> + <c>Data\*.GRP</c> / <c>DEFAULT.PAL</c> / <c>MAN.LIB</c>）
    /// 的渲染数据集合：解码缓存、调色板 LUT、附加层 z 值、单位站立帧。
    ///
    /// <para>这是「关卡编辑页」唯一的数据入口：页面 VM 只持有本类，画布（<c>Controls\MapCanvas</c>）只渲染本类，
    /// 数据缺失（无 GRP / 无 PAL / 无 ACT / 无 MAN）都以 <see cref="Warning"/> + 对应字段为 null 表达，
    /// 由画布与 VM 降级处理（缺 GRP → 颜色菱形网格；缺 PAL → 灰度；缺 ACT → 布阵区只读；缺 MAN → 队别色块）。</para>
    ///
    /// <para><b>层 z</b>：Core 的 <see cref="ShMap"/> 只暴露格记录的 sub，不暴露「每条附加层自己的 sub」，
    /// 而渲染必须用层记录自己的 sub（定案 <c>z = sub</c>，取值 0/64/128/192 像素）。这里用
    /// <see cref="ShMap.ToArray"/> 的完整文件字节按同样的记录流再走一遍，把每格的附加层 sub 抽出来。</para>
    /// </summary>
    public sealed class MapLevelData
    {
        /// <summary>45° 菱形投影：横向步长（像素）。原版 <c>0x2E = 46</c>，不是 45。</summary>
        public const int StepX = 46;

        /// <summary>45° 菱形投影：纵向步长（像素）。原版 <c>0x17 = 23</c>。</summary>
        public const int StepY = 23;

        /// <summary>游戏目录（绝对路径）。</summary>
        public string GameDir;

        /// <summary>关卡名（地图基名，如 <c>N03</c>）。</summary>
        public string MapName;

        /// <summary>MAP 文件完整路径。</summary>
        public string MapPath;

        /// <summary>ACT 文件完整路径（不存在时为 null）。</summary>
        public string ActPath;

        /// <summary>棋盘（一定非 null，否则加载失败）。</summary>
        public ShMap Map;

        /// <summary>布阵表（缺文件时为 null）。</summary>
        public ShAct Act;

        /// <summary>地面图块库（缺文件时为 null）。</summary>
        public ShGrp Ground;

        /// <summary>上层图块库（缺文件时为 null）。</summary>
        public ShGrp Upper;

        /// <summary>光标图块库（缺文件时为 null）。</summary>
        public ShGrp Grid;

        /// <summary>768 B 调色板（缺文件时为 null → 灰度）。</summary>
        public ShPal Pal;

        /// <summary>人物形象库（缺文件时为 null → 队别色块）。</summary>
        public ShMan Man;

        /// <summary>GROUND.GRP 条目元数据（锚点）。</summary>
        public GrpMeta GroundMeta;

        /// <summary>UPPER.GRP 条目元数据（锚点）。</summary>
        public GrpMeta UpperMeta;

        /// <summary>GRID.GRP 条目元数据（锚点）。</summary>
        public GrpMeta GridMeta;

        /// <summary>256 项 BGRA 调色板 LUT（每项 4 字节，B/G/R/A）。缺 PAL 时为灰度。</summary>
        public byte[] PaletteBgra;

        /// <summary>资源缺失/降级说明（空串 = 全部齐全）。</summary>
        public string Warning = string.Empty;

        private int[] _layerStart;   // cells+1 项：格 c 的附加层区间 [_layerStart[c], _layerStart[c+1])
        private byte[] _layerSub;    // 每条附加层记录自己的 sub（= z 像素抬升，0/64/128/192）

        private readonly Dictionary<int, GrpTile> _groundCache = new Dictionary<int, GrpTile>();
        private readonly Dictionary<int, GrpTile> _upperCache = new Dictionary<int, GrpTile>();
        private readonly Dictionary<int, GrpTile> _gridCache = new Dictionary<int, GrpTile>();
        private readonly Dictionary<int, GrpTile> _manCache = new Dictionary<int, GrpTile>();
        private readonly HashSet<int> _failed = new HashSet<int>();

        /// <summary>是否已载入一张地图。</summary>
        public bool IsLoaded { get { return Map != null; } }

        /// <summary>地面图块/调色板是否齐全（不齐全时画布画「颜色网格」而不是真实图块）。</summary>
        public bool HasRealTiles { get { return Ground != null && PaletteBgra != null && Pal != null; } }

        // ------------------------------------------------------------------ 载入

        /// <summary>
        /// 载入一张关卡。缺 GRP / PAL / ACT / MAN 都不算失败（只是降级），
        /// 只有「找不到或读不了 MAP」才失败。
        /// </summary>
        /// <returns>0 成功；-1 参数非法 / MAP 读不了（<paramref name="error"/> 为可读原因）。</returns>
        public static int Load(string gameDir, string mapName, out MapLevelData data, out string error)
        {
            data = null;
            error = null;
            if (string.IsNullOrEmpty(gameDir)) { error = "未选择游戏目录"; return -1; }
            if (string.IsNullOrEmpty(mapName)) { error = "未选择关卡（工具条「地图」下拉）"; return -1; }

            string mapPath = Path.Combine(gameDir, "Map", mapName + ".MAP");
            if (!File.Exists(mapPath)) { error = "找不到地图文件：" + mapPath; return -1; }

            ShMap map;
            int rc = ShMap.Load(mapPath, out map);
            if (rc != 0)
            {
                error = "读不了地图 " + Path.GetFileName(mapPath) + "：" + MapLoadReason(rc);
                return -1;
            }

            var d = new MapLevelData
            {
                GameDir = gameDir,
                MapName = mapName,
                MapPath = mapPath,
                Map = map,
            };

            var notes = new List<string>();

            // ACT（同名）：缺了只是布阵区只读
            string actPath = Path.Combine(gameDir, "Map", mapName + ".ACT");
            if (File.Exists(actPath))
            {
                ShAct act;
                if (ShAct.Load(actPath, out act) == 0) d.Act = act;
                else notes.Add("ACT 读取失败（布阵只读）");
                if (d.Act != null) d.ActPath = actPath;
            }
            else
            {
                notes.Add("缺同名 ACT（布阵只读）");
            }

            // 图块库 + 调色板 + 人物库
            string dataDir = Path.Combine(gameDir, "Data");
            d.Ground = TryLoadGrp(Path.Combine(dataDir, "GROUND.GRP"), "GROUND.GRP", notes);
            d.Upper = TryLoadGrp(Path.Combine(dataDir, "UPPER.GRP"), "UPPER.GRP", notes);
            d.Grid = TryLoadGrp(Path.Combine(dataDir, "GRID.GRP"), "GRID.GRP", notes);

            if (d.Ground != null) d.GroundMeta = GrpMeta.Read(Path.Combine(dataDir, "GROUND.GRP"));
            if (d.Upper != null) d.UpperMeta = GrpMeta.Read(Path.Combine(dataDir, "UPPER.GRP"));
            if (d.Grid != null) d.GridMeta = GrpMeta.Read(Path.Combine(dataDir, "GRID.GRP"));

            string palPath = Path.Combine(dataDir, "DEFAULT.PAL");
            ShPal pal;
            if (File.Exists(palPath) && ShPal.Load(palPath, out pal) == 0) d.Pal = pal;
            else notes.Add("缺 DEFAULT.PAL（灰度降级）");

            d.PaletteBgra = BuildPalette(d.Pal);

            string manPath = Path.Combine(dataDir, "MAN.LIB");
            if (File.Exists(manPath))
            {
                ShMan man;
                if (ShMan.Open(manPath, out man) == 0) d.Man = man;
                // MAN 打不开不算问题（退化为队别色块），不进 warning
            }

            d.BuildLayerSub();
            if (notes.Count > 0) d.Warning = string.Join(" · ", notes.ToArray());
            data = d;
            return 0;
        }

        private static ShGrp TryLoadGrp(string path, string name, List<string> notes)
        {
            if (!File.Exists(path)) { notes.Add("缺 " + name); return null; }
            ShGrp g;
            if (ShGrp.Load(path, out g) != 0) { notes.Add(name + " 读取失败"); return null; }
            return g;
        }

        private static string MapLoadReason(int rc)
        {
            if (rc == -3) return "魔数/版本不对（不是 MAP，或 ver != 1）";
            if (rc == -4) return "长度不是 9+5n，或 n < w*h";
            if (rc == -5) return "按「格记录 + 附加层」解析走不完文件";
            return "文件打不开或太小";
        }

        private static byte[] BuildPalette(ShPal pal)
        {
            var lut = new byte[256 * 4];
            for (int i = 0; i < 256; i++)
            {
                byte r, g, b;
                if (pal != null && pal.Rgb != null && pal.Rgb.Length >= 768)
                {
                    r = pal.Rgb[i * 3 + 0];
                    g = pal.Rgb[i * 3 + 1];
                    b = pal.Rgb[i * 3 + 2];
                }
                else
                {
                    // 缺调色板：灰度降级（保证结构可见，颜色不可信）
                    r = g = b = (byte)i;
                }
                int o = i * 4;
                lut[o + 0] = b;
                lut[o + 1] = g;
                lut[o + 2] = r;
                lut[o + 3] = 0xFF;
            }
            return lut;
        }

        /// <summary>
        /// 用完整文件字节重建「每条附加层记录自己的 sub」。Core 已校验过结构，
        /// 这里按同一规则再走一遍：每格一条格记录，格记录 <c>flag&amp;2</c> 置位则紧跟 1 条层记录（可链式）。
        /// </summary>
        private void BuildLayerSub()
        {
            byte[] raw = Map.ToArray();
            if (raw == null) return;
            int cells = Map.Cells;
            int extra = Map.Layers;
            _layerStart = new int[cells + 1];
            _layerSub = new byte[extra];

            int off = ShMap.Hdr;
            int li = 0;
            for (int i = 0; i < cells; i++)
            {
                _layerStart[i] = li;
                while ((raw[off + ShMap.FlagOff] & ShMap.FlagHasLayer) != 0)
                {
                    off += ShMap.Rec;
                    if (li < extra) _layerSub[li] = raw[off + ShMap.SubOff];
                    li++;
                }
                off += ShMap.Rec;
            }
            _layerStart[cells] = li;
        }

        /// <summary>释放人物库文件句柄（重新载入关卡前必须调，否则 MAN.LIB 被占用）。</summary>
        public void Dispose()
        {
            if (Man != null)
            {
                Man.Close();
                Man = null;
            }
            _groundCache.Clear();
            _upperCache.Clear();
            _gridCache.Clear();
            _manCache.Clear();
            _failed.Clear();
        }

        // ------------------------------------------------------------------ 附加层

        /// <summary>格 (gx,gy) 的附加层条数（越界返回 0）。</summary>
        public int LayerCount(int gx, int gy)
        {
            if (Map == null || gx < 0 || gy < 0 || gx >= Map.W || gy >= Map.H) return 0;
            int c = gy * Map.W + gx;
            if (_layerStart == null || c + 1 >= _layerStart.Length) return Map.LayerCount(gx, gy);
            return _layerStart[c + 1] - _layerStart[c];
        }

        /// <summary>格 (gx,gy) 第 k 条附加层的 tileId（1 基，0 = 空；越界返回 -1）。</summary>
        public int LayerTileId(int gx, int gy, int k)
        {
            if (Map == null) return -1;
            return Map.LayerTile(gx, gy, k);
        }

        /// <summary>格 (gx,gy) 第 k 条附加层的 z 像素抬升（= 该层记录自己的 sub，0/64/128/192）。</summary>
        public int LayerZ(int gx, int gy, int k)
        {
            if (Map == null || gx < 0 || gy < 0 || gx >= Map.W || gy >= Map.H) return 0;
            int c = gy * Map.W + gx;
            if (_layerStart == null) return 0;
            int idx = _layerStart[c] + k;
            if (k < 0 || idx >= _layerStart[c + 1] || idx >= _layerSub.Length) return 0;
            return _layerSub[idx];
        }

        // ------------------------------------------------------------------ 图块解码（缓存）

        /// <summary>
        /// 取地面图块。<paramref name="tileId"/> 是 MAP 记录里的原值（<b>0 基</b>：tileId 直接就是 GROUND.GRP 条目下标，
        /// 0 = 空/不画）。该约定已由「C 重实现对实机帧 98.26% 逐像素」验证；全库实测 tileId 范围 1..757
        /// （GROUND.GRP 758 条 → 条目 0 从不被地图引用）。
        /// </summary>
        public GrpTile GetGroundTile(int tileId)
        {
            if (tileId <= 0) return null;
            return GetTileByIndex(Ground, GroundMeta, _groundCache, tileId);
        }

        /// <summary>取上层图块（tileId 同样 0 基直接索引；全库实测 1..1017，UPPER.GRP 1018 条）。</summary>
        public GrpTile GetUpperTile(int tileId)
        {
            if (tileId <= 0) return null;
            return GetTileByIndex(Upper, UpperMeta, _upperCache, tileId);
        }

        /// <summary>取光标图块（<paramref name="gridIndex"/> 是 GRID.GRP 条目下标，0 = 绿菱形 / 1 = 红菱形 …）。</summary>
        public GrpTile GetGridTile(int gridIndex)
        {
            return GetTileByIndex(Grid, GridMeta, _gridCache, gridIndex);
        }

        private GrpTile GetTileByIndex(ShGrp grp, GrpMeta meta, Dictionary<int, GrpTile> cache, int idx)
        {
            if (grp == null) return null;
            if (idx < 0 || idx >= grp.Count) return null;
            GrpTile t;
            if (cache.TryGetValue(idx, out t)) return t;
            int key = grp.GetHashCode() ^ (idx << 3);
            if (_failed.Contains(key)) return null;

            byte[] px;
            int w, h;
            if (grp.Decode(idx, out px, out w, out h) != 0 || px == null)
            {
                _failed.Add(key);
                return null;
            }
            int ax = w / 2, ay = h / 2;
            if (meta != null && idx < meta.Count)
            {
                ax = meta.Ax[idx];
                ay = meta.Ay[idx];
            }
            t = new GrpTile { Id = idx, W = w, H = h, Ax = ax, Ay = ay, Px = px };
            cache[idx] = t;
            return t;
        }

        /// <summary>
        /// 取形象类 <paramref name="cls"/> 的站立帧（MAN.LIB）。不可用时返回 null（画布退化为队别色块）。
        /// <para>落点沿用旧 mapedit 的约定：水平居中、脚底在格子中心下方 10 px，
        /// 即 GrpTile 的锚点记成 <c>(W/2, H-10)</c>。</para>
        /// </summary>
        public GrpTile GetUnitSprite(int cls)
        {
            if (Man == null || cls < 0) return null;
            GrpTile t;
            if (_manCache.TryGetValue(cls, out t)) return t;
            int key = 0x40000000 ^ cls;
            if (_failed.Contains(key)) return null;

            byte[] px;
            int w, h, entry;
            if (Man.Sprite(cls, out px, out w, out h, out entry) != 0 || px == null)
            {
                _failed.Add(key);
                return null;
            }
            t = new GrpTile { Id = entry, W = w, H = h, Ax = w / 2, Ay = h - 10, Px = px };
            _manCache[cls] = t;
            return t;
        }
    }
}