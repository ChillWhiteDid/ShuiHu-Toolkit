using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ShuiHuEdit.App.Infrastructure;

namespace ShuiHuEdit.App.Services
{
    /// <summary>
    /// 游戏目录发现（v2 用户修订版，草图 §13.2）：
    /// 用户只在工具条里**选一个游戏目录**，本类按游戏目录结构自动发现
    /// <c>Save\*.sav</c>、<c>Data\GOODS*.DAB</c>、<c>Map\*.MAP</c>、<c>Data\HUMAN.HUM</c>，
    /// 供各页与下拉框使用。
    /// </summary>
    public sealed class GameDirectoryService : ObservableObject
    {
        private string _directory = string.Empty;
        private bool _isValid;
        private List<string> _saveFiles = new List<string>();
        private List<string> _goodsFiles = new List<string>();
        private List<string> _mapNames = new List<string>();

        /// <summary>当前游戏目录（绝对路径；空 = 未选择）。</summary>
        public string Directory
        {
            get { return _directory; }
            private set { SetField(ref _directory, value); }
        }

        /// <summary>目录看起来像《水浒传》游戏根（有 Data/Map/Save 之一）。</summary>
        public bool IsValid
        {
            get { return _isValid; }
            private set { SetField(ref _isValid, value); }
        }

        /// <summary><c>Save\*.sav</c>（绝对路径，按文件名排序）。</summary>
        public IReadOnlyList<string> SaveFiles { get { return _saveFiles; } }

        /// <summary><c>Data\GOODS*.DAB/.BIG/.DAT</c>（优先 GOODS.DAB）。</summary>
        public IReadOnlyList<string> GoodsFiles { get { return _goodsFiles; } }

        /// <summary><c>Map\*.MAP</c> 的基名（不含扩展名，按名字排序）。</summary>
        public IReadOnlyList<string> MapNames { get { return _mapNames; } }

        // ---- 当前选择（由壳在工具条下拉变化时写入；页面只读） ----

        /// <summary>当前选中的存档完整路径；无则 null。</summary>
        public string SelectedSavePath { get; private set; }

        /// <summary>当前选中的道具表完整路径；无则 null。</summary>
        public string SelectedGoodsPath { get; private set; }

        /// <summary>当前选中的地图基名（如 <c>N03</c>）；无则 null。</summary>
        public string SelectedMapName { get; private set; }

        /// <summary>壳更新工具条下拉选择后调用；页面在 <c>OnDirectoryChanged</c> 里读到新值。</summary>
        public void SetSelection(string savePath, string goodsPath, string mapName)
        {
            SelectedSavePath = savePath;
            SelectedGoodsPath = goodsPath;
            SelectedMapName = mapName;
        }

        /// <summary>当前地图的完整 MAP / ACT 路径（不存在返回 null）。</summary>
        public string SelectedMapPath(string extension)
        {
            if (!IsValid || string.IsNullOrEmpty(SelectedMapName)) return null;
            string p = Path.Combine(MapDirectory, SelectedMapName + extension);
            return File.Exists(p) ? p : null;
        }

        /// <summary><c>&lt;游戏目录&gt;\Data</c>。</summary>
        public string DataDirectory
        {
            get { return IsValid ? Path.Combine(Directory, "Data") : string.Empty; }
        }

        /// <summary><c>&lt;游戏目录&gt;\Map</c>。</summary>
        public string MapDirectory
        {
            get { return IsValid ? Path.Combine(Directory, "Map") : string.Empty; }
        }

        /// <summary><c>&lt;游戏目录&gt;\Save</c>。</summary>
        public string SaveDirectory
        {
            get { return IsValid ? Path.Combine(Directory, "Save") : string.Empty; }
        }

        /// <summary><c>Data\HUMAN.HUM</c>；不存在返回 null。</summary>
        public string HumanPath
        {
            get { return ResourcePath("HUMAN.HUM"); }
        }

        /// <summary>
        /// 逻辑层目录：从游戏目录开始向上查找包含 <c>shim.ini</c> 或
        /// <c>shuihu-hook.dll</c> 的 <c>bin</c> 子目录；找不到返回 null。
        ///
        /// <para>开发仓库的布局是 <c>&lt;repo&gt;\out\game</c> + <c>&lt;repo&gt;\bin</c>，
        /// 便携包通常是 <c>&lt;package&gt;\game</c> + <c>&lt;package&gt;\bin</c>；
        /// 因此游戏目录本身不是逻辑层目录，不能只是简单拼接。</para>
        /// </summary>
        public string LogicDirectory
        {
            get
            {
                if (!IsValid || string.IsNullOrEmpty(Directory)) return null;
                string dir = Directory;
                for (int i = 0; i < 6 && !string.IsNullOrEmpty(dir); i++)
                {
                    string bin = Path.Combine(dir, "bin");
                    if (System.IO.Directory.Exists(bin) &&
                        (File.Exists(Path.Combine(bin, "shim.ini")) ||
                         File.Exists(Path.Combine(bin, "shuihu-hook.dll"))))
                        return bin;

                    DirectoryInfo parent = System.IO.Directory.GetParent(dir);
                    if (parent == null) break;
                    dir = parent.FullName;
                }
                return null;
            }
        }

        /// <summary><c>&lt;逻辑层目录&gt;\shim.ini</c>；未找到逻辑层目录时为 null（不要求文件存在）。</summary>
        public string ShimIniPath
        {
            get
            {
                string logic = LogicDirectory;
                return string.IsNullOrEmpty(logic) ? null : Path.Combine(logic, "shim.ini");
            }
        }

        /// <summary><c>&lt;逻辑层目录&gt;\logic-skills.txt</c>；未找到逻辑层目录时为 null（不要求文件存在）。</summary>
        public string LogicSkillsPath
        {
            get
            {
                string logic = LogicDirectory;
                return string.IsNullOrEmpty(logic) ? null : Path.Combine(logic, "logic-skills.txt");
            }
        }

        /// <summary>Game.ini / music.ini 之类根目录文件。</summary>
        public string GameRootPath(string fileName)
        {
            if (!IsValid) return null;
            string p = Path.Combine(Directory, fileName);
            return File.Exists(p) ? p : null;
        }

        /// <summary>取 <c>Data\&lt;fileName&gt;</c> 的路径；不存在返回 null。</summary>
        public string ResourcePath(string fileName)
        {
            if (!IsValid) return null;
            string p = Path.Combine(Directory, "Data", fileName);
            return File.Exists(p) ? p : null;
        }

        /// <summary>
        /// 设置游戏目录并重新扫描。返回是否是一个可用的游戏目录。
        /// 允许用户选中 <c>Save</c> 子目录（会自动上溯到游戏根）。
        /// </summary>
        public bool SetDirectory(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir))
            {
                Directory = string.Empty;
                IsValid = false;
                ClearAll();
                RaisePropertyChanged("SaveFiles");
                RaisePropertyChanged("GoodsFiles");
                RaisePropertyChanged("MapNames");
                return false;
            }

            string full;
            try { full = Path.GetFullPath(dir.Trim().Trim('"')); }
            catch (Exception) { return false; }

            // 用户可能选到了 Save / Data / Map 子目录：上溯一层
            if (!System.IO.Directory.Exists(full)) return false;
            if (!LooksLikeGameRoot(full))
            {
                DirectoryInfo parent = System.IO.Directory.GetParent(full);
                if (parent != null && LooksLikeGameRoot(parent.FullName)) full = parent.FullName;
            }

            Directory = full;
            IsValid = LooksLikeGameRoot(full);
            Scan();
            return IsValid;
        }

        /// <summary>重新扫描当前目录（重载按钮用）。</summary>
        public void Refresh()
        {
            if (!IsValid) return;
            Scan();
        }

        /// <summary>目录是否像《水浒传》游戏根：含 Data / Map / Save 任意一个子目录，或含 ShuiHu*.exe。</summary>
        public static bool LooksLikeGameRoot(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !System.IO.Directory.Exists(dir)) return false;
            if (System.IO.Directory.Exists(Path.Combine(dir, "Data"))) return true;
            if (System.IO.Directory.Exists(Path.Combine(dir, "Map"))) return true;
            if (System.IO.Directory.Exists(Path.Combine(dir, "Save"))) return true;
            try
            {
                return System.IO.Directory.GetFiles(dir, "ShuiHu*.exe", SearchOption.TopDirectoryOnly).Length > 0;
            }
            catch (Exception) { return false; }
        }

        private void Scan()
        {
            _saveFiles = ScanSaves();
            _goodsFiles = ScanGoods();
            _mapNames = ScanMaps();
            RaisePropertyChanged("SaveFiles");
            RaisePropertyChanged("GoodsFiles");
            RaisePropertyChanged("MapNames");
            RaisePropertyChanged("DataDirectory");
            RaisePropertyChanged("MapDirectory");
            RaisePropertyChanged("SaveDirectory");
            RaisePropertyChanged("HumanPath");
        }

        private void ClearAll()
        {
            _saveFiles = new List<string>();
            _goodsFiles = new List<string>();
            _mapNames = new List<string>();
        }

        private List<string> ScanSaves()
        {
            var list = new List<string>();
            string saveDir = Path.Combine(Directory, "Save");
            if (System.IO.Directory.Exists(saveDir))
            {
                list.AddRange(SafeFiles(saveDir, "*.sav"));
                list.AddRange(SafeFiles(saveDir, "*.SAV"));
            }
            if (list.Count == 0) list.AddRange(SafeFiles(Directory, "*.sav"));
            return list.Distinct(StringComparer.OrdinalIgnoreCase)
                       .OrderBy(p => Path.GetFileName(p), NaturalStringComparer.Instance)
                       .ToList();
        }

        private List<string> ScanGoods()
        {
            string data = Path.Combine(Directory, "Data");
            var list = new List<string>();
            // 优先 GOODS.DAB；其次同族扩展名（游戏目录里可能只有 .BIG/.DAT 副本）
            foreach (string name in new[] { "GOODS.DAB", "GOODS.BIG", "GOODS.DAT" })
            {
                string p = Path.Combine(data, name);
                if (File.Exists(p)) list.Add(p);
            }
            return list;
        }

        private List<string> ScanMaps()
        {
            string mapDir = Path.Combine(Directory, "Map");
            var names = new List<string>();
            foreach (string f in SafeFiles(mapDir, "*.MAP"))
            {
                names.Add(Path.GetFileNameWithoutExtension(f));
            }
            return names.Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(n => n, NaturalStringComparer.Instance)
                        .ToList();
        }

        private static IEnumerable<string> SafeFiles(string dir, string pattern)
        {
            if (string.IsNullOrEmpty(dir) || !System.IO.Directory.Exists(dir)) return new string[0];
            try { return System.IO.Directory.GetFiles(dir, pattern); }
            catch (Exception) { return new string[0]; }
        }
    }
}
