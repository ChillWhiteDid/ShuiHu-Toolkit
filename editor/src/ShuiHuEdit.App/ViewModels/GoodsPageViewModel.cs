using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Data;
using ShuiHuEdit.App.Infrastructure;
using ShuiHuEdit.App.Services;
using ShuiHuEdit.App.ViewModels.Goods;
using ShuiHuEdit.App.Views.Dialogs;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.ViewModels
{
    /// <summary>分类筛选下拉里的一项（<see cref="Kind"/> = -1 表示「全部分类」）。</summary>
    public sealed class GoodsKindChoice
    {
        /// <summary>归一化类别（<see cref="GoodsKinds"/>）或 -1 = 全部。</summary>
        public int Kind { get; set; }

        /// <summary>下拉显示文本。</summary>
        public string Label { get; set; }

        /// <summary>ComboBox 未设 DisplayMemberPath 时用 ToString 显示。</summary>
        public override string ToString() { return Label; }
    }

    /// <summary>
    /// 道具页（改游戏本体数据 <c>Data\GOODS*.DAB</c>）的 ViewModel。界面草图 §3 / §13.2。
    ///
    /// <para><b>编辑模型</b>：表格只读，右列 7 个数值字段直接写进内存里的 <see cref="ShGoods"/>（<c>Set</c>），
    /// 脏标记靠「与载入时逐字段快照比对」实现——因此**改回原值会自动恢复干净**，也不需要单独的撤销栈。</para>
    ///
    /// <para><b>写盘</b>（<see cref="RequestWrite"/>）= 变更清单 → <see cref="Dialogs.ConfirmWrite"/> →
    /// <see cref="ShGoods.Backup"/>（显式备份，好把备份文件名报给用户）→ <see cref="ShGoods.Write"/>
    /// （内部：写 <c>.tmp</c> → 替换 → 重读 200 件 × 7 字段校验）→ 刷新快照 + 状态栏。</para>
    ///
    /// <para><b>恢复</b>（<see cref="RequestRestore"/>）= <see cref="Dialogs.PickBackup"/> 选一个
    /// <c>GOODS*.bak</c> → 先给当前文件再备份一份 → 覆盖 → 重新载入（丢弃内存改动）。</para>
    /// </summary>
    public sealed class GoodsPageViewModel : ObservableObject
    {
        private const int FieldCount = (int)GoodsField.Count;

        private readonly PageContext _ctx;

        private ShGoods _goods;
        private string _path = string.Empty;
        private bool _loaded;
        private int[] _orig;                    // Count × 7：载入时的字段值（脏标记基线）
        private GoodsRowViewModel _selectedRow;
        private GoodsKindChoice _kindChoice;
        private string _searchText = string.Empty;
        private string _message = string.Empty;
        private string _emptyHint = string.Empty;
        private int _changeCount;
        private ListCollectionView _view;

        /// <param name="ctx">页面上下文（壳注入；道具表从 <see cref="PageContext.Goods"/> 取缓存实例）。</param>
        public GoodsPageViewModel(PageContext ctx)
        {
            if (ctx == null) throw new ArgumentNullException("ctx");
            _ctx = ctx;

            Rows = new ObservableCollection<GoodsRowViewModel>();
            Fields = new ObservableCollection<FieldEditor>();
            KindChoices = new List<GoodsKindChoice>
            {
                new GoodsKindChoice { Kind = -1, Label = "全部分类" },
                new GoodsKindChoice { Kind = GoodsKinds.Weapon, Label = "武器" },
                new GoodsKindChoice { Kind = GoodsKinds.Armor, Label = "衣服" },
                new GoodsKindChoice { Kind = GoodsKinds.Hat, Label = "帽子" },
                new GoodsKindChoice { Kind = GoodsKinds.Item, Label = "物品（消耗/特殊）" },
            };
            _kindChoice = KindChoices[0];

            // 面板顺序 = 草图 §3.4 的 2 列 × 4 行：攻/防、敏/必、体/气、移
            Fields.Add(MakeField(GoodsField.Atk));
            Fields.Add(MakeField(GoodsField.Def));
            Fields.Add(MakeField(GoodsField.Agi));
            Fields.Add(MakeField(GoodsField.Crit));
            Fields.Add(MakeField(GoodsField.HpMax));
            Fields.Add(MakeField(GoodsField.MpMax));
            Fields.Add(MakeField(GoodsField.Move));

            _view = (ListCollectionView)CollectionViewSource.GetDefaultView(Rows);
            _view.Filter = FilterRow;
        }

        // ---------------------------------------------------------------- 对外数据

        /// <summary>全部道具行（最多 200）。</summary>
        public ObservableCollection<GoodsRowViewModel> Rows { get; private set; }

        /// <summary>过滤后的视图（DataGrid.ItemsSource）。</summary>
        public ICollectionView FilteredRows { get { return _view; } }

        /// <summary>右列 7 个字段编辑单元。</summary>
        public ObservableCollection<FieldEditor> Fields { get; private set; }

        /// <summary>分类筛选下拉项。</summary>
        public List<GoodsKindChoice> KindChoices { get; private set; }

        /// <summary>当前分类筛选。</summary>
        public GoodsKindChoice KindChoice
        {
            get { return _kindChoice; }
            set
            {
                if (!SetField(ref _kindChoice, value)) return;
                ApplyFilter();
            }
        }

        /// <summary>名字 / ID 搜索框文本。</summary>
        public string SearchText
        {
            get { return _searchText; }
            set
            {
                if (!SetField(ref _searchText, value)) return;
                ApplyFilter();
            }
        }

        /// <summary>当前选中行；null = 未选（右列显示占位）。</summary>
        public GoodsRowViewModel SelectedRow
        {
            get { return _selectedRow; }
            set
            {
                if (!SetField(ref _selectedRow, value)) return;
                LoadFieldsFromSelection();
                RaisePropertyChanged("HasSelection");
                RaisePropertyChanged("SelectionPlaceholder");
            }
        }

        /// <summary>是否有选中行。</summary>
        public bool HasSelection { get { return _selectedRow != null; } }

        /// <summary>右列占位文本。</summary>
        public string SelectionPlaceholder
        {
            get { return _goods == null ? "（道具表未载入）" : "在左表中选择一件道具"; }
        }

        /// <summary>已载入道具表（可能为 null）。</summary>
        public ShGoods Goods { get { return _goods; } }

        /// <summary>道具表文件路径；未载入时为空串。</summary>
        public string FilePath { get { return _path; } }

        /// <summary>是否载入了数据（数据为空 / 文件缺失时为 false）。</summary>
        public bool HasData { get { return _goods != null; } }

        /// <summary>空状态覆盖层的提示文本。</summary>
        public string EmptyHint { get { return _emptyHint; } }

        /// <summary>表格可见性（无数据时显示空状态覆盖层）。</summary>
        public Visibility DataVisibility
        {
            get { return _goods != null ? Visibility.Visible : Visibility.Collapsed; }
        }

        /// <summary>空状态覆盖层可见性。</summary>
        public Visibility EmptyVisibility
        {
            get { return _goods != null ? Visibility.Collapsed : Visibility.Visible; }
        }

        /// <summary>页内提示（最近一次错误/说明）；状态栏另有一条。</summary>
        public string Message
        {
            get { return _message; }
            private set { SetField(ref _message, value); }
        }

        /// <summary>已修改字段数（= 与载入快照不同的字段个数）。</summary>
        public int ChangeCount { get { return _changeCount; } }

        /// <summary>是否有未落盘的修改。</summary>
        public bool IsDirty { get { return _changeCount > 0; } }

        /// <summary>状态栏上下文统计：<c>200 件 · 筛出 N · 已改 K 处</c>。</summary>
        public string ContextStatusText
        {
            get
            {
                string total = _goods == null
                    ? "道具表未载入"
                    : _goods.Count.ToString(CultureInfo.InvariantCulture) + " 件";
                return total + " · 筛出 " + FilteredCount.ToString(CultureInfo.InvariantCulture) +
                       " · 已改 " + _changeCount.ToString(CultureInfo.InvariantCulture) + " 处";
            }
        }

        private int FilteredCount
        {
            get { return _view == null ? 0 : _view.Count; }
        }

        // ---------------------------------------------------------------- 载入 / 刷新

        /// <summary>首次进入页面时载入（已载入则保留内存草稿，不重读）。</summary>
        public void EnsureLoaded()
        {
            if (_loaded) return;
            LoadCore();
        }

        /// <summary>从磁盘重读（丢弃内存改动）。</summary>
        public void ReloadFromDisk()
        {
            _ctx.InvalidateGameData();
            _loaded = false;
            LoadCore();
        }

        /// <summary>游戏目录 / 道具表选择变化：换的是同一个文件就保留草稿，否则重读。</summary>
        public void OnDirectoryChanged()
        {
            string want = ResolvePath();
            if (_loaded && string.Equals(want, _path, StringComparison.OrdinalIgnoreCase))
            {
                RaisePropertyChanged("HasData");
                RaisePropertyChanged("EmptyHint");
                return;
            }
            ReloadFromDisk();
        }

        /// <summary>取出当前应载入的 GOODS 路径（工具条选中的那个优先）。</summary>
        private string ResolvePath()
        {
            string p = _ctx.Dir.SelectedGoodsPath;
            if (string.IsNullOrEmpty(p) && _ctx.Dir.GoodsFiles.Count > 0) p = _ctx.Dir.GoodsFiles[0];
            return p ?? string.Empty;
        }

        private void LoadCore()
        {
            _loaded = true;
            try
            {
                // 注意：这里**不能**用 _view.DeferRefresh() 包住 Rows 的增删 ——
                // ListCollectionView 处理集合变更时会读 CurrentPosition，而延迟刷新期间该访问会抛
                // InvalidOperationException（症状：只加进 1 行、_orig 仍为 null，其余行静默丢失；
                // 若发生在 OnDirectoryChanged 阶段还会被壳的 try/catch 吞掉）。200 行的过滤开销可忽略。
                Rows.Clear();
                _selectedRow = null;
                _goods = _ctx.Goods;
                _path = _goods != null && _goods.Path != null ? _goods.Path : string.Empty;

                if (_goods == null)
                {
                    _orig = null;
                    _emptyHint = string.IsNullOrEmpty(_ctx.Dir.Directory)
                        ? "未选择游戏目录。先用工具条「浏览…」选中《水浒传》游戏目录（含 Data\\Map\\Save 的文件夹）。"
                        : "该目录里没有 Data\\GOODS*.DAB。道具页改的是游戏本体道具表，需要 Data\\GOODS.DAB。";
                    Message = _emptyHint;
                }
                else
                {
                    for (int id = 1; id <= _goods.Count; id++)
                    {
                        Rows.Add(new GoodsRowViewModel(_goods, id));
                    }
                    _orig = Snapshot(_goods);
                    _emptyHint = string.Empty;
                    Message = string.Empty;
                }
            }
            catch (Exception ex)
            {
                // 载入失败（文件被占用 / 中途被换掉 / 解码异常）：退化成空状态，不留半张表
                Rows.Clear();
                _goods = null;
                _orig = null;
                _path = string.Empty;
                _emptyHint = "载入道具表失败：" + ex.Message;
                Message = _emptyHint;
            }

            _view.Refresh();
            if (Rows.Count > 0)
            {
                SelectedRow = Rows[0];
            }
            else
            {
                _selectedRow = null;
                RaisePropertyChanged("SelectedRow");
                RaisePropertyChanged("HasSelection");
            }

            RaisePropertyChanged("HasData");
            RaisePropertyChanged("EmptyHint");
            RaisePropertyChanged("DataVisibility");
            RaisePropertyChanged("EmptyVisibility");
            RaisePropertyChanged("SelectionPlaceholder");
            RaisePropertyChanged("FilePath");
            RaisePropertyChanged("Message");
            RefreshState();
        }

        /// <summary>把载入时的 7 个字段值拍平成 <c>Count × 7</c> 基线数组（脏标记用）。</summary>
        private static int[] Snapshot(ShGoods g)
        {
            int[] snap = new int[g.Count * FieldCount];
            for (int id = 1; id <= g.Count; id++)
            {
                for (int f = 0; f < FieldCount; f++)
                {
                    snap[(id - 1) * FieldCount + f] = g.Get(id, (GoodsField)f);
                }
            }
            return snap;
        }

        private FieldEditor MakeField(GoodsField f)
        {
            GoodsField field = f;
            return new FieldEditor(
                ShGoods.FieldLabel(f),
                ShGoods.FieldMin(f),
                ShGoods.FieldMax(f),
                delegate(int v) { return ApplyField(field, v); });
        }

        /// <summary>把一次合法编辑写进内存里的道具表，并刷新显示与脏标记。</summary>
        private bool ApplyField(GoodsField f, int v)
        {
            if (_goods == null || _selectedRow == null) return false;
            int rc = _goods.Set(_selectedRow.Id, f, v);
            if (rc != 0) return false;

            _selectedRow.Refresh();
            Message = string.Empty;
            RefreshState();
            return true;
        }

        /// <summary>选中行变化后把 7 个字段值回填到编辑面板。</summary>
        private void LoadFieldsFromSelection()
        {
            if (_goods == null || _selectedRow == null)
            {
                foreach (FieldEditor fe in Fields) fe.IsEnabled = false;
                return;
            }
            foreach (FieldEditor fe in Fields) fe.IsEnabled = true;
            int id = _selectedRow.Id;
            // Fields 的顺序见构造函数（Atk/Def/Agi/Crit/HpMax/MpMax/Move）
            Fields[0].SetValue(_goods.Get(id, GoodsField.Atk));
            Fields[1].SetValue(_goods.Get(id, GoodsField.Def));
            Fields[2].SetValue(_goods.Get(id, GoodsField.Agi));
            Fields[3].SetValue(_goods.Get(id, GoodsField.Crit));
            Fields[4].SetValue(_goods.Get(id, GoodsField.HpMax));
            Fields[5].SetValue(_goods.Get(id, GoodsField.MpMax));
            Fields[6].SetValue(_goods.Get(id, GoodsField.Move));
        }

        private bool FilterRow(object item)
        {
            GoodsRowViewModel r = item as GoodsRowViewModel;
            if (r == null) return false;

            if (_kindChoice != null && _kindChoice.Kind >= 0 && r.Kind != _kindChoice.Kind) return false;

            string s = (_searchText ?? string.Empty).Trim();
            if (s.Length == 0) return true;
            if (r.Id.ToString(CultureInfo.InvariantCulture).IndexOf(s, StringComparison.Ordinal) >= 0) return true;
            return r.Name != null && r.Name.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void ApplyFilter()
        {
            if (_view == null) return;
            _view.Refresh();
            // 选中项被筛掉时清空右列（草图 §3.7）
            if (_selectedRow != null && !FilterRow(_selectedRow)) SelectedRow = null;
            RefreshState();
        }

        /// <summary>重算「已改 K 处」并通知状态栏/页面。</summary>
        public void RefreshState()
        {
            int changes = 0;
            if (_goods != null && _orig != null)
            {
                int n = _goods.Count * FieldCount;
                for (int i = 0; i < n; i++)
                {
                    GoodsField f = (GoodsField)(i % FieldCount);
                    int id = i / FieldCount + 1;
                    if (_goods.Get(id, f) != _orig[i]) changes++;
                }
            }
            if (_changeCount != changes) _changeCount = changes;
            RaisePropertyChanged("ChangeCount");
            RaisePropertyChanged("IsDirty");
            RaisePropertyChanged("ContextStatusText");
        }

        // ---------------------------------------------------------------- 变更清单

        /// <summary>生成「道具 id 名字 字段 旧→新」的变更清单（干跑预览用）。</summary>
        public List<string> BuildChangeLines()
        {
            var lines = new List<string>();
            if (_goods == null || _orig == null) return lines;

            for (int i = 0; i < _orig.Length; i++)
            {
                int id = i / FieldCount + 1;
                GoodsField f = (GoodsField)(i % FieldCount);
                int now = _goods.Get(id, f);
                if (now == _orig[i]) continue;
                lines.Add(string.Format(
                    "道具 {0,3} {1} · {2}：{3} → {4}",
                    id, _goods.ItemName(id), ShGoods.FieldLabel(f), _orig[i], now));
            }
            return lines;
        }

        // ---------------------------------------------------------------- 写入 / 恢复

        /// <summary>确认后真正执行写盘（备份 → 原子写 → 重读校验）。供自动化测试直接调用。</summary>
        public bool WriteConfirmed(out string message)
        {
            if (_goods == null)
            {
                message = "没有载入 GOODS.DAB，无法写入";
                return false;
            }
            int pending = _changeCount;

            string bak;
            if (_goods.Backup(out bak) != 0)
            {
                message = "备份失败，已中止（原文件未改动）";
                return false;
            }
            int rc = _goods.Write();
            if (rc != 0)
            {
                message = rc == -2
                    ? "写入后重读校验不一致（原文件已备份为 " + Path.GetFileName(bak) + "，可用「恢复」回滚）"
                    : "写入失败（检查文件是否只读/被占用）：" + _goods.Path;
                return false;
            }

            _orig = Snapshot(_goods);
            foreach (GoodsRowViewModel r in Rows) r.Refresh();
            RefreshState();

            message = string.Format(
                "已写入 {0}：{1} 处修改，重读校验通过（{2} 件 × 7 字段）；备份 {3}",
                Path.GetFileName(_goods.Path), pending, _goods.Count, Path.GetFileName(bak));
            return true;
        }

        /// <summary>工具条/页内「写入道具表」：干跑预览 → 确认 → 写盘。</summary>
        public bool RequestWrite(Window owner)
        {
            if (_goods == null)
            {
                _ctx.Status.Notify("未载入 GOODS.DAB，无法写入");
                Message = "未载入 GOODS.DAB，无法写入";
                return false;
            }
            if (_changeCount == 0)
            {
                _ctx.Status.Notify("没有修改，无需写入");
                Message = "没有修改，无需写入";
                return false;
            }

            List<string> lines = BuildChangeLines();
            const string extra =
                "改的是游戏本体数据（Data\\GOODS*.DAB），所有存档一起受影响，游戏需重启才生效；" +
                "攻击/防御对「已经拿在手里」的道具不生效（只在获得时复制进存档槽缓存）。";
            bool ok;
            try
            {
                ok = Dialogs.ConfirmWrite(owner, "写入道具表", _goods.Path, lines, extra);
            }
            catch (Exception ex)
            {
                Message = "打开写入确认失败：" + ex.Message;
                return false;
            }
            if (!ok) return false;

            string msg;
            bool written = WriteConfirmed(out msg);
            Message = msg;
            if (written)
            {
                _ctx.Status.LastOperation = msg;
                _ctx.Status.Notify(msg);
            }
            else
            {
                _ctx.Status.Notify(msg);
            }
            return written;
        }

        /// <summary>「恢复道具表」：选备份 → 先备份当前文件 → 覆盖 → 重新载入。</summary>
        public bool RequestRestore(Window owner)
        {
            if (_goods == null)
            {
                _ctx.Status.Notify("未载入 GOODS.DAB，无法恢复");
                return false;
            }

            string chosen;
            try
            {
                chosen = Dialogs.PickBackup(owner, _ctx.Dir.DataDirectory, "GOODS*.bak", "恢复道具表",
                                            DescribeBackup);
            }
            catch (Exception ex)
            {
                Message = "打开备份选择失败：" + ex.Message;
                return false;
            }
            if (string.IsNullOrEmpty(chosen)) return false;

            string current = _goods.Path;
            string pre;
            try
            {
                pre = FileIo.MakeSiblingBackup(current);        // 覆盖前再备份一份当前文件
            }
            catch (Exception ex)
            {
                Message = "恢复前备份当前文件失败，已中止：" + ex.Message;
                _ctx.Status.Notify(Message);
                return false;
            }

            try
            {
                File.Copy(chosen, current, true);
            }
            catch (Exception ex)
            {
                Message = "覆盖失败：" + ex.Message;
                _ctx.Status.Notify(Message);
                return false;
            }

            ReloadFromDisk();
            string msg = "已从 " + Path.GetFileName(chosen) + " 恢复道具表（恢复前的文件已备份为 " +
                         Path.GetFileName(pre) + "）";
            Message = msg;
            _ctx.Status.LastOperation = msg;
            _ctx.Status.Notify(msg);
            return true;
        }

        /// <summary>备份选择器的预览文本：文件信息 + 能否解析成 GOODS.DAB。</summary>
        private static string DescribeBackup(string path)
        {
            var sb = new StringBuilder();
            try
            {
                var fi = new FileInfo(path);
                sb.Append(Path.GetFileName(path))
                  .Append("    ").Append(fi.Length.ToString("N0", CultureInfo.InvariantCulture)).Append(" 字节")
                  .Append("    修改时间 ").Append(fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                ShGoods g;
                if (ShGoods.Load(path, out g) == 0)
                {
                    sb.Append('\n').Append("可解析：").Append(g.Count).Append(" 件 × 198 B");
                }
                else
                {
                    sb.Append('\n').Append("（不是可解析的 GOODS.DAB 备份）");
                }
            }
            catch (Exception ex)
            {
                sb.Append("读取失败：").Append(ex.Message);
            }
            return sb.ToString();
        }
    }
}