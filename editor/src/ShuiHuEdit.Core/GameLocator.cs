using System;
using System.IO;

namespace ShuiHuEdit.Core
{
    /// <summary>
    /// 游戏数据文件定位。语义继承旧 <c>sh_goods_locate</c> / <c>sh_human_locate</c>：
    /// 从存档路径推导游戏目录，依次尝试
    /// <c>&lt;存档目录&gt;\..\Data\</c>、<c>&lt;存档目录&gt;\Data\</c>、<c>&lt;存档目录&gt;\</c>。
    ///
    /// <para>典型布局：<c>&lt;游戏根&gt;\Save\save0.sav</c> → 数据在 <c>&lt;游戏根&gt;\Data\GOODS.DAB</c>，
    /// 地图在 <c>&lt;游戏根&gt;\Map\N03.MAP</c>。</para>
    /// </summary>
    public static class GameLocator
    {
        /// <summary>GOODS.DAB 文件名。</summary>
        public const string GoodsFileName = "GOODS.DAB";

        /// <summary>HUMAN.HUM 文件名。</summary>
        public const string HumanFileName = "HUMAN.HUM";

        /// <summary>
        /// 从存档路径推导某个 Data\ 下文件的完整路径；找不到返回 null。
        /// </summary>
        public static string LocateDataFile(string savePath, string fileName)
        {
            foreach (string dir in CandidateDataDirs(savePath))
            {
                string candidate = Path.Combine(dir, fileName);
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
            return null;
        }

        /// <summary>定位 GOODS.DAB。</summary>
        public static string LocateGoods(string savePath)
        {
            return LocateDataFile(savePath, GoodsFileName);
        }

        /// <summary>定位 HUMAN.HUM。</summary>
        public static string LocateHuman(string savePath)
        {
            return LocateDataFile(savePath, HumanFileName);
        }

        /// <summary>
        /// 定位 Map\ 下的地图文件（<paramref name="baseName"/> 可带或不带扩展名）。
        /// 依次尝试 <c>&lt;根&gt;\Map\</c>、<c>&lt;存档目录&gt;\..\Map\</c> 等。
        /// </summary>
        public static string LocateMapFile(string savePath, string baseName, string extension)
        {
            if (string.IsNullOrEmpty(baseName)) return null;
            string name = baseName;
            if (!name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                name = name + extension;

            foreach (string root in CandidateRoots(savePath))
            {
                string candidate = Path.Combine(root, "Map", name);
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
            return null;
        }

        /// <summary>由存档路径推导游戏根目录（找不到返回 null）。</summary>
        public static string GameRoot(string savePath)
        {
            if (string.IsNullOrEmpty(savePath)) return null;
            string saveDir = Path.GetDirectoryName(Path.GetFullPath(savePath));
            if (saveDir == null) return null;
            string[] probes = { saveDir, Path.GetDirectoryName(saveDir) };
            foreach (string p in probes)
            {
                if (p == null) continue;
                if (Directory.Exists(Path.Combine(p, "Data")) || Directory.Exists(Path.Combine(p, "Map")))
                    return p;
            }
            return null;
        }

        /// <summary>候选「游戏根」目录（按优先级）。</summary>
        public static string[] CandidateRoots(string savePath)
        {
            if (string.IsNullOrEmpty(savePath)) return new string[0];
            string saveDir = Path.GetDirectoryName(Path.GetFullPath(savePath));
            if (saveDir == null) return new string[0];
            string parent = Path.GetDirectoryName(saveDir);
            if (parent == null) return new[] { saveDir };
            return new[] { saveDir, parent };
        }

        /// <summary>候选 Data 目录（按旧 locate 顺序）。</summary>
        public static string[] CandidateDataDirs(string savePath)
        {
            if (string.IsNullOrEmpty(savePath)) return new string[0];
            string saveDir = Path.GetDirectoryName(Path.GetFullPath(savePath));
            if (saveDir == null) return new string[0];
            string parent = Path.GetDirectoryName(saveDir);
            if (parent == null) return new[] { Path.Combine(saveDir, "Data"), saveDir };

            return new[]
            {
                Path.Combine(parent, "Data"),   // <根>\Data        （存档在 <根>\Save\ 下）
                Path.Combine(saveDir, "Data"),  // <存档目录>\Data
                saveDir                         // <存档目录> 本身
            };
        }
    }
}