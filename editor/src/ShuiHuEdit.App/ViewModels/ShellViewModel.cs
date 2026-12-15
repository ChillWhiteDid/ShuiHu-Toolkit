using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using ShuiHuEdit.App.Infrastructure;
using ShuiHuEdit.App.Services;

namespace ShuiHuEdit.App.ViewModels
{
    /// <summary>导航项（左导航一行）。</summary>
    public sealed class NavItemViewModel
    {
        public string Group { get; set; }
        public string Title { get; set; }
        public string Badge { get; set; }
        public string Icon { get; set; }
        public IPage Page { get; set; }
        public bool IsGroupHeader { get; set; }

        /// <summary>没有徽标时隐藏徽标边框。</summary>
        public System.Windows.Visibility BadgeVisibility
        {
            get
            {
                return string.IsNullOrEmpty(Badge)
                    ? System.Windows.Visibility.Collapsed
                    : System.Windows.Visibility.Visible;
            }
        }
    }

    /// <summary>下拉框里的一项（存档/道具文件）。</summary>
    public sealed class FileChoice
    {
        public string Path { get; set; }
        public string Name { get; set; }
        public override string ToString() { return Name; }
    }

    /// <summary>下拉框里的一项（地图基名）。</summary>
    public sealed class MapChoice
    {
        public string BaseName { get; set; }
        public bool HasAct { get; set; }
        public string Display
        {
            get { return HasAct ? BaseName : BaseName + "（无 ACT）"; }
        }
        public override string ToString() { return Display; }
    }

    /// <summary>
    /// 壳的 ViewModel：左导航、工具条（游戏目录 + 文件下拉）、状态栏、页面切换。
    /// 页面内部布局与业务由各页面自己负责（见 <see cref="IPage"/>）。
    /// </summary>
    public sealed class ShellViewModel : ObservableObject
    {
        private readonly AppSettings _settings;
        private readonly GameDirectoryService _dir;
        private readonly StatusService _status;
        private readonly GameProcessWatcher _gameWatcher;
        private readonly PageContext _context;

        private NavItemViewModel _currentNav;
        private object _currentPageView;
        private string _gameDirectory = string.Empty;
        private FileChoice _selectedSave;
        private FileChoice _selectedGoods;
        private MapChoice _selectedMap;
        private bool _suppressSelectionEvents;

        public ShellViewModel()
        {
            _settings = App.Settings ?? AppSettings.Load();
            _dir = new GameDirectoryService();
            _status = new StatusService();
            _gameWatcher = new GameProcessWatcher();
            _context = new PageContext(_dir, _status, _settings, _gameWatcher);

            SaveChoices = new List<FileChoice>();
            GoodsChoices = new List<FileChoice>();
            MapChoices = new List<MapChoice>();

            BuildNavigation();

            BrowseCommand = new RelayCommand(BrowseGameDirectory);
            ReloadCommand = new RelayCommand(ReloadDirectory);
            WriteCommand = new RelayCommand(ExecuteWrite, () => CurrentPage != null && CurrentPage.CanWrite);
            RestoreCommand = new RelayCommand(ExecuteRestore);

            _dir.PropertyChanged += (s, e) => { if (e.PropertyName == "SaveFiles" || e.PropertyName == "GoodsFiles" || e.PropertyName == "MapNames") RefreshChoices(); };
            _gameWatcher.PropertyChanged += (s, e) => { RaisePropertyChanged("GameHint"); };
            _status.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == "ContextStats") RaisePropertyChanged("ContextStats");
                if (e.PropertyName == "LastOperation") RaisePropertyChanged("LastOperation");
                if (e.PropertyName == "IsDirty") RaisePropertyChanged("DirtyText");
                if (e.PropertyName == "CurrentFile") RaisePropertyChanged("CurrentFileText");
                if (e.PropertyName == "Message") RaisePropertyChanged("MessageText");
            };

            // 启动时恢复上次的游戏目录（不弹任何错误：目录没了就当没选）
            string last = _settings.LastGameDir;
            if (!string.IsNullOrEmpty(last) && System.IO.Directory.Exists(last))
            {
                _dir.SetDirectory(last);
                _gameDirectory = _dir.IsValid ? _dir.Directory : last;
                RefreshChoices();
            }
            else
            {
                _gameDirectory = last ?? string.Empty;
            }

            NavigateTo(NavItems.First(n => !n.IsGroupHeader && n.Title == "存档"));
            if (_settings.WatchGameProcess) _gameWatcher.Start();
        }

        // ------------------------------------------------------------ 导航

        public List<NavItemViewModel> NavItems { get; private set; }

        public NavItemViewModel CurrentNav
        {
            get { return _currentNav; }
            private set
            {
                if (SetField(ref _currentNav, value))
                {
                    RaisePropertyChanged("CurrentPage");
                    RaisePropertyChanged("PageTitle");
                    RaisePropertyChanged("PageSubtitle");
                    RaisePropertyChanged("CanWrite");
                    RaisePropertyChanged("WriteLabel");
                }
            }
        }

        public IPage CurrentPage
        {
            get { return _currentNav == null ? null : _currentNav.Page; }
        }

        /// <summary>页面视图（ContentControl.Content）。</summary>
        public object CurrentPageView
        {
            get { return _currentPageView; }
            private set { SetField(ref _currentPageView, value); }
        }

        public string PageTitle
        {
            get { return CurrentPage == null ? string.Empty : CurrentPage.Title; }
        }

        public string PageSubtitle
        {
            get { return CurrentPage == null ? string.Empty : CurrentPage.Subtitle; }
        }

        public bool CanWrite
        {
            get { return CurrentPage != null && CurrentPage.CanWrite; }
        }

        public string WriteLabel
        {
            get { return CurrentPage == null ? "写入" : CurrentPage.WriteLabel; }
        }

        private void BuildNavigation()
        {
            NavItems = new List<NavItemViewModel>
            {
                new NavItemViewModel { Group = "工作区", Title = "存档", Icon = "\uE74E", Page = new Views.SavePage() },
                new NavItemViewModel { Group = "工作区", Title = "道具", Icon = "\uE7BF", Page = new Views.GoodsPage() },
                new NavItemViewModel { Group = "数据（游戏本体）", Title = "人物编辑", Icon = "\uE716", Page = new Views.HumanPage() },
                new NavItemViewModel { Group = "数据（游戏本体）", Title = "关卡编辑", Icon = "\uE81E", Page = new Views.MapPage() },
                new NavItemViewModel { Group = "其他", Title = "设置", Icon = "\uE713", Page = new Views.SettingsPage() },
                new NavItemViewModel { Group = "其他", Title = "关于", Icon = "\uE946", Page = new Views.AboutPage() },
            };

            foreach (NavItemViewModel item in NavItems)
            {
                if (item.Page is PageBase)
                {
                    ((PageBase)item.Page).Attach(_context);
                }
                item.Page.StateChanged += OnPageStateChanged;
            }
        }

        /// <summary>导航到某一项（可空项忽略）。</summary>
        public void NavigateTo(NavItemViewModel item)
        {
            if (item == null || item.IsGroupHeader || ReferenceEquals(item, CurrentNav)) return;

            if (CurrentNav != null)
            {
                CurrentNav.Page.OnDeactivated();
            }

            CurrentNav = item;
            CurrentPageView = item.Page;
            item.Page.OnActivated();
            RefreshStatusFromPage();
        }

        private void OnPageStateChanged(object sender, EventArgs e)
        {
            if (ReferenceEquals(sender, CurrentPage)) RefreshStatusFromPage();
        }

        private void RefreshStatusFromPage()
        {
            IPage page = CurrentPage;
            if (page == null) return;
            _status.IsDirty = page.IsDirty;
            _status.ContextStats = page.ContextStatus;
            _status.CurrentFile = _gameDirectory;
            RaisePropertyChanged("CanWrite");
            RaisePropertyChanged("WriteLabel");
            RaisePropertyChanged("DirtyText");
        }

        // ------------------------------------------------------------ 工具条

        /// <summary>游戏目录（可手输，回车即扫描）。</summary>
        public string GameDirectory
        {
            get { return _gameDirectory; }
            set
            {
                if (SetField(ref _gameDirectory, value))
                {
                    TryApplyGameDirectory(value, false);
                }
            }
        }

        public List<FileChoice> SaveChoices { get; private set; }
        public List<FileChoice> GoodsChoices { get; private set; }
        public List<MapChoice> MapChoices { get; private set; }

        public FileChoice SelectedSave
        {
            get { return _selectedSave; }
            set
            {
                if (SetField(ref _selectedSave, value)) OnSelectionChanged();
            }
        }

        public FileChoice SelectedGoods
        {
            get { return _selectedGoods; }
            set
            {
                if (SetField(ref _selectedGoods, value)) OnSelectionChanged();
            }
        }

        public MapChoice SelectedMap
        {
            get { return _selectedMap; }
            set
            {
                if (SetField(ref _selectedMap, value)) OnSelectionChanged();
            }
        }

        /// <summary>下拉框可用性（目录没选 / 没找到文件时禁用并显示提示）。</summary>
        public bool HasGameDirectory
        {
            get { return _dir.IsValid; }
        }

        public string DirectoryHint
        {
            get
            {
                if (string.IsNullOrEmpty(_gameDirectory)) return "请选择游戏目录（含 Data\\Map\\Save 的文件夹）";
                if (!_dir.IsValid) return "该目录不像《水浒传》游戏目录：需要含 Data / Map / Save 子目录";
                int s = SaveChoices.Count, g = GoodsChoices.Count, m = MapChoices.Count;
                return string.Format("已识别：存档 {0} 个 · 道具表 {1} 个 · 地图 {2} 个", s, g, m);
            }
        }

        public string GameHint
        {
            get { return _gameWatcher.Hint; }
        }

        public string DirtyText
        {
            get { return _status.IsDirty ? "● 未保存" : "✓ 已保存"; }
        }

        public string ContextStats
        {
            get { return _status.ContextStats; }
        }

        public string CurrentFileText
        {
            get
            {
                string f = _status.CurrentFile;
                if (string.IsNullOrEmpty(f)) return "（未选择游戏目录）";
                return f;
            }
        }

        public string LastOperation
        {
            get { return _status.LastOperation; }
        }

        public string MessageText
        {
            get { return _status.Message; }
        }

        public string WindowTitle
        {
            get { return "水浒传之梁山好汉 — 数据编辑器 " + App.AppVersion; }
        }

        // ------------------------------------------------------------ 命令

        public ICommand BrowseCommand { get; private set; }
        public ICommand ReloadCommand { get; private set; }
        public ICommand WriteCommand { get; private set; }
        public ICommand RestoreCommand { get; private set; }

        private void BrowseGameDirectory()
        {
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog())
            {
                dlg.Description = "选择《水浒传之梁山好汉》游戏目录（含 Data\\Map\\Save 的文件夹）";
                dlg.ShowNewFolderButton = false;
                if (System.IO.Directory.Exists(_gameDirectory)) dlg.SelectedPath = _gameDirectory;
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    TryApplyGameDirectory(dlg.SelectedPath, true);
                }
            }
        }

        private void TryApplyGameDirectory(string value, bool persist)
        {
            bool ok = _dir.SetDirectory(value);
            if (ok)
            {
                _gameDirectory = _dir.Directory;
                RaisePropertyChanged("GameDirectory");
                RefreshChoices();
                if (persist)
                {
                    _settings.LastGameDir = _dir.Directory;
                    _settings.Save();
                }
                NotifyPagesDirectoryChanged();
            }
            else if (!string.IsNullOrEmpty(value))
            {
                _status.Notify("目录无效：" + value + "（需要含 Data / Map / Save 子目录）");
            }
            RaisePropertyChanged("HasGameDirectory");
            RaisePropertyChanged("DirectoryHint");
        }

        private void ReloadDirectory()
        {
            if (!HasGameDirectory)
            {
                BrowseGameDirectory();
                return;
            }
            _dir.Refresh();
            RefreshChoices();
            NotifyPagesDirectoryChanged();
            _status.Notify("已重新扫描游戏目录");
        }

        private void RefreshChoices()
        {
            string keepSave = _selectedSave == null ? null : _selectedSave.Path;
            string keepGoods = _selectedGoods == null ? null : _selectedGoods.Path;
            string keepMap = _selectedMap == null ? null : _selectedMap.BaseName;

            SaveChoices = _dir.SaveFiles.Select(p => new FileChoice { Path = p, Name = Path.GetFileName(p) }).ToList();
            // 道具表有三份近似副本（报告 §4.3/§4.9.3）：只有 GOODS.DAB 是游戏实际加载的 Big5 繁体版；
            // GOODS.BIG / GOODS.DAT 是 GBK 简体副本（数值区相同、文本编码不同）。这里在标签上直接标注，
            // 避免用户误选后把简体文本按 Big5 显示成乱码、又写回去。
            GoodsChoices = _dir.GoodsFiles.Select(p =>
            {
                string fileName = Path.GetFileName(p);
                bool isLoadedByGame = string.Equals(fileName, "GOODS.DAB", StringComparison.OrdinalIgnoreCase);
                return new FileChoice
                {
                    Path = p,
                    Name = isLoadedByGame ? fileName : fileName + "（简体·游戏不加载）"
                };
            }).ToList();
            MapChoices = _dir.MapNames.Select(n => new MapChoice
            {
                BaseName = n,
                HasAct = File.Exists(Path.Combine(_dir.MapDirectory, n + ".ACT"))
            }).ToList();

            _suppressSelectionEvents = true;
            SelectedSave = SaveChoices.FirstOrDefault(c => string.Equals(c.Path, keepSave, StringComparison.OrdinalIgnoreCase))
                           ?? SaveChoices.FirstOrDefault();
            SelectedGoods = GoodsChoices.FirstOrDefault(c => string.Equals(c.Path, keepGoods, StringComparison.OrdinalIgnoreCase))
                            ?? GoodsChoices.FirstOrDefault();
            SelectedMap = MapChoices.FirstOrDefault(c => string.Equals(c.BaseName, keepMap, StringComparison.OrdinalIgnoreCase))
                          ?? MapChoices.FirstOrDefault();
            _suppressSelectionEvents = false;

            RaisePropertyChanged("SaveChoices");
            RaisePropertyChanged("GoodsChoices");
            RaisePropertyChanged("MapChoices");
            RaisePropertyChanged("HasGameDirectory");
            RaisePropertyChanged("DirectoryHint");
            OnSelectionChanged();
        }

        private void OnSelectionChanged()
        {
            if (_suppressSelectionEvents) return;
            // 把「当前选中的存档/道具/地图」写进共享服务，页面在 OnDirectoryChanged 里读取
            _dir.SetSelection(
                _selectedSave == null ? null : _selectedSave.Path,
                _selectedGoods == null ? null : _selectedGoods.Path,
                _selectedMap == null ? null : _selectedMap.BaseName);

            // 选到简体的 GOODS.BIG / GOODS.DAT 时提示一句（这两份游戏不加载，文本是 GBK 会按 Big5 显示成乱码）
            if (_selectedGoods != null)
            {
                string name = Path.GetFileName(_selectedGoods.Path);
                if (!string.Equals(name, "GOODS.DAB", StringComparison.OrdinalIgnoreCase))
                {
                    _status.Notify("当前道具表是 " + name +
                        "：GBK 简体副本，游戏实际加载的是 GOODS.DAB；改它不影响游戏，且文本可能显示乱码");
                }
            }
            NotifyPagesDirectoryChanged();
        }

        private void NotifyPagesDirectoryChanged()
        {
            _context.InvalidateGameData();
            foreach (NavItemViewModel item in NavItems)
            {
                try { item.Page.OnDirectoryChanged(); }
                catch (Exception ex) { _status.Notify("页面刷新失败（" + item.Title + "）：" + ex.Message); }
            }
            RefreshStatusFromPage();
        }

        private void ExecuteWrite()
        {
            IPage page = CurrentPage;
            if (page == null || !page.CanWrite) return;
            try
            {
                page.RequestWrite();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "写入失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            RefreshStatusFromPage();
        }

        private void ExecuteRestore()
        {
            IPage page = CurrentPage;
            if (page == null) return;
            try
            {
                page.RequestRestore();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "恢复失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            RefreshStatusFromPage();
        }

        /// <summary>窗口关闭前：保存窗口几何与目录设置。</summary>
        public void OnWindowClosing(Window window)
        {
            try
            {
                _settings.WindowMaximized = window.WindowState == WindowState.Maximized;
                if (window.WindowState == WindowState.Normal)
                {
                    _settings.WindowWidth = window.Width;
                    _settings.WindowHeight = window.Height;
                    _settings.WindowLeft = window.Left;
                    _settings.WindowTop = window.Top;
                }
                if (_dir.IsValid) _settings.LastGameDir = _dir.Directory;
                _settings.Save();
            }
            catch (Exception) { }
            _gameWatcher.Dispose();
        }
    }
}