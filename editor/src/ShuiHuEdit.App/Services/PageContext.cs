using System.IO;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.Services
{
    /// <summary>
    /// 页面上下文：壳把「共享服务」一次性交给每个页面，页面之间不互相引用。
    ///
    /// <para>还提供**按需缓存的游戏数据对象**（HUMAN.HUM / GOODS.DAB）：多个页面都要用，
    /// 避免每页各读一遍文件。游戏目录变化时由壳调 <see cref="InvalidateGameData"/> 失效。</para>
    /// </summary>
    public sealed class PageContext
    {
        private ShHuman _human;
        private ShGoods _goods;
        private bool _humanTried;
        private bool _goodsTried;

        public PageContext(GameDirectoryService dir, StatusService status,
                           AppSettings settings, GameProcessWatcher gameWatcher)
        {
            Dir = dir;
            Status = status;
            Settings = settings;
            GameWatcher = gameWatcher;
        }

        /// <summary>游戏目录与文件发现。</summary>
        public GameDirectoryService Dir { get; private set; }

        /// <summary>状态栏 / 最近操作。</summary>
        public StatusService Status { get; private set; }

        /// <summary>持久化设置（窗口尺寸、上次游戏目录、主题…）。</summary>
        public AppSettings Settings { get; private set; }

        /// <summary>游戏进程检测（U3：非阻塞提示，不拦保存）。</summary>
        public GameProcessWatcher GameWatcher { get; private set; }

        // ------------------------------------------------------------ 按需加载的游戏数据

        /// <summary>HUMAN.HUM（职业表）；文件缺失或解析失败返回 null。</summary>
        public ShHuman Human
        {
            get
            {
                if (!_humanTried)
                {
                    _humanTried = true;
                    string path = Dir.HumanPath;
                    if (!string.IsNullOrEmpty(path))
                    {
                        ShHuman h;
                        if (ShHuman.Load(path, out h) == 0) _human = h;
                    }
                }
                return _human;
            }
        }

        /// <summary>GOODS 道具表（取工具条选中的那个）；缺失返回 null。</summary>
        public ShGoods Goods
        {
            get
            {
                if (!_goodsTried)
                {
                    _goodsTried = true;
                    string path = Dir.SelectedGoodsPath;
                    if (string.IsNullOrEmpty(path) && Dir.GoodsFiles.Count > 0) path = Dir.GoodsFiles[0];
                    if (!string.IsNullOrEmpty(path))
                    {
                        ShGoods g;
                        if (ShGoods.Load(path, out g) == 0) _goods = g;
                    }
                }
                return _goods;
            }
        }

        /// <summary>游戏目录/选择变化后让缓存失效（下次访问重新读）。</summary>
        public void InvalidateGameData()
        {
            _human = null;
            _goods = null;
            _humanTried = false;
            _goodsTried = false;
        }
    }
}