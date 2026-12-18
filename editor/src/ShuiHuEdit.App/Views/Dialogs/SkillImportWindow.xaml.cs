using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.Views.Dialogs
{
    /// <summary>
    /// 「加载整条技能」对话框（原「整条导入」）：按职业筛选或搜索全部具体技能记录（职业 + 技能下标），
    /// 把选中的一条 58 B 子项整条覆盖到目标技能。
    ///
    /// <para>本窗只负责选源与预览；真正写入由 <c>SkillTreeViewModel.ImportFrom</c> 调
    /// <see cref="ShHuman.SkillCopy"/> 完成（在同一份内存职业表上操作）。</para>
    /// </summary>
    public partial class SkillImportWindow : Window
    {
        private readonly ShHuman _human;
        private readonly List<SkillPickRow> _allRows = new List<SkillPickRow>();
        private int _classFilter = -1;

        /// <summary>供 XAML 设计器使用。</summary>
        public SkillImportWindow()
        {
            InitializeComponent();
        }

        /// <param name="human">当前职业表（与技能树子窗同一实例）。</param>
        /// <param name="targetCls">目标职业 id。</param>
        /// <param name="targetIndex">目标技能在职业记录里的下标。</param>
        /// <param name="targetInfo">目标描述（技能树窗给的摘要，用于显示）。</param>
        public SkillImportWindow(ShHuman human, int targetCls, int targetIndex, string targetInfo)
            : this()
        {
            if (human == null) throw new ArgumentNullException("human");
            _human = human;

            BuildAllRows();
            string targetWhere = targetCls >= 0 && targetIndex >= 0
                ? "（职业 " + targetCls.ToString(CultureInfo.InvariantCulture) +
                  " · 第 " + (targetIndex + 1).ToString(CultureInfo.InvariantCulture) + " 条）"
                : string.Empty;
            TxtTarget.Text = "目标技能" + targetWhere + "：" + (targetInfo ?? "（无）") +
                             "\r\n来源：共 " + _allRows.Count +
                             " 条具体技能记录（职业 + 技能下标）；可筛选职业或搜索技能名 / SID / 职业，选中一条先看预览，再点「导入（覆盖目标）」。" +
                             "同一技能号可能有多条不同数据，因此这里不按 SID 自动加载。";
            BuildClassList();
            ApplyFilter();
        }

        /// <summary>用户选择的源职业 id（未选为 -1）。</summary>
        public int SourceClass { get; private set; } = -1;

        /// <summary>用户选择的源技能下标（未选为 -1）。</summary>
        public int SourceSkillIndex { get; private set; } = -1;

        // ---------------------------------------------------------------- 构建

        /// <summary>构建全部职业的全部技能记录（具体来源 = 职业 + 技能下标）。</summary>
        private void BuildAllRows()
        {
            _allRows.Clear();
            for (int cls = 0; cls < _human.Count; cls++)
            {
                int n = _human.SkillCount(cls);
                if (n > ShHuman.SkillMax) n = ShHuman.SkillMax;
                for (int i = 0; i < n; i++)
                {
                    int sid = _human.SkillSid(cls, i);
                    int lv = _human.SkillLevel(cls, i);
                    int cat = _human.SkillCat(cls, i);
                    int pw = _human.SkillPower(cls, i);
                    int hidden = _human.SkillHidden(cls, i);
                    string display = string.Format(CultureInfo.InvariantCulture,
                        "{0:D2} {1} · 技能 {2:D2} · Lv{3} · {4}{5}",
                        cls, NamesData.CharName(cls), i + 1, lv, NamesData.SkillName(sid),
                        hidden != 0 ? " · 隐" : "");
                    string detail = string.Format(CultureInfo.InvariantCulture,
                        "SID {0} · 类别 {1} · 威力 {2}", sid, cat, pw);
                    _allRows.Add(new SkillPickRow
                    {
                        Cls = cls,
                        Index = i,
                        Sid = sid,
                        Display = display,
                        Detail = detail,
                        SearchKey = string.Format(CultureInfo.InvariantCulture,
                            "职业{0} {1} 技能{2} {3} SID{4} {5} {6}",
                            cls, NamesData.CharName(cls), i + 1, NamesData.SkillName(sid),
                            sid, display, detail)
                    });
                }
            }
        }

        private void BuildClassList()
        {
            var items = new List<ClassPickRow>
            {
                new ClassPickRow
                {
                    Cls = -1,
                    Display = string.Format(CultureInfo.InvariantCulture,
                        "全部职业（{0} 条技能）", _allRows.Count)
                }
            };
            for (int cls = 0; cls < _human.Count; cls++)
            {
                int n = _human.SkillCount(cls);
                if (n > ShHuman.SkillMax) n = ShHuman.SkillMax;
                items.Add(new ClassPickRow
                {
                    Cls = cls,
                    Display = string.Format(CultureInfo.InvariantCulture,
                        "{0:D2}  {1}（{2} 条技能）",
                        cls, NamesData.CharName(cls), n)
                });
            }
            CmbClass.ItemsSource = items;
            CmbClass.SelectedIndex = 0;
        }

        /// <summary>按当前职业筛选和搜索词重建可见来源列表。</summary>
        private void ApplyFilter()
        {
            string query = SearchBox.Text ?? string.Empty;
            string[] terms = query.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            var filtered = new List<SkillPickRow>();
            for (int r = 0; r < _allRows.Count; r++)
            {
                SkillPickRow row = _allRows[r];
                if (_classFilter >= 0 && row.Cls != _classFilter) continue;
                bool matched = true;
                for (int t = 0; t < terms.Length; t++)
                {
                    if (row.SearchKey.IndexOf(terms[t], StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    matched = false;
                    break;
                }
                if (matched) filtered.Add(row);
            }

            LstSkill.ItemsSource = filtered;
            TxtCount.Text = "显示 " + filtered.Count.ToString(CultureInfo.InvariantCulture) + " / " +
                            _allRows.Count.ToString(CultureInfo.InvariantCulture) + " 条具体记录";
            if (filtered.Count == 0)
            {
                SourceClass = -1;
                SourceSkillIndex = -1;
                LstSkill.SelectedIndex = -1;
                TxtPreview.Text = "没有匹配的来源记录。可清空搜索或改选职业。";
            }
            else
            {
                LstSkill.SelectedIndex = -1;
                LstSkill.SelectedIndex = 0;
            }
        }

        // ---------------------------------------------------------------- 事件

        private void OnClassChanged(object sender, SelectionChangedEventArgs e)
        {
            var item = CmbClass.SelectedItem as ClassPickRow;
            _classFilter = item == null ? -1 : item.Cls;
            ApplyFilter();
        }

        private void OnSearchChanged(object sender, TextChangedEventArgs e)
        {
            ApplyFilter();
        }

        private void OnSkillChanged(object sender, SelectionChangedEventArgs e)
        {
            var row = LstSkill.SelectedItem as SkillPickRow;
            if (row == null)
            {
                SourceClass = -1;
                SourceSkillIndex = -1;
                TxtPreview.Text = _allRows.Count == 0
                    ? "没有来源记录。"
                    : "请选择一条来源记录查看 58 B 预览。";
                return;
            }
            SourceClass = row.Cls;
            SourceSkillIndex = row.Index;
            TxtPreview.Text = BuildPreview(row.Cls, row.Index);
        }

        /// <summary>预览：源技能 58 B 里可读字段的摘要（与技能树窗字段一致）。</summary>
        private string BuildPreview(int cls, int i)
        {
            var sb = new System.Text.StringBuilder();
            int sid = _human.SkillSid(cls, i);
            sb.AppendLine("源：" + NamesData.CharName(cls) + "（职业 " + cls + "）· 第 " + (i + 1) + " 条");
            sb.AppendLine("技能号 / SID : " + sid + "  （" + NamesData.SkillName(sid) + "）");
            sb.AppendLine("类别         : " + _human.SkillCat(cls, i));
            sb.AppendLine("学习等级     : " + _human.SkillLevel(cls, i));
            sb.AppendLine("隐藏技       : " + _human.SkillHidden(cls, i));
            sb.AppendLine("气力消耗     : " + _human.SkillCost(cls, i));
            sb.AppendLine("威力         : " + _human.SkillPower(cls, i));
            sb.AppendLine("命中 / 暴击  : " + _human.SkillHit(cls, i) + " / " + _human.SkillCrit(cls, i));
            sb.AppendLine("射程 / 最小射程 : " + _human.SkillReach(cls, i) + " / " + _human.SkillMinReach(cls, i));
            sb.AppendLine("范围半径     : " + _human.SkillRange(cls, i));
            sb.AppendLine("特效号 / SE  : " + _human.SkillAoe(cls, i));
            sb.AppendLine("动作块       : " + _human.SkillAction(cls, i));
            sb.AppendLine();
            sb.AppendLine("攻击段表（触发帧 / 倍率% / 方向）：");
            for (int seg = 0; seg < 5; seg++)
            {
                int frame = _human.SkillSeg(cls, i, seg, 0);
                int rate = _human.SkillSeg(cls, i, seg, 1);
                int dir = _human.SkillSeg(cls, i, seg, 2);
                string note = (frame == 0 && rate == 0) ? "  （不触发）" : "";
                sb.AppendLine("  段 " + (seg + 1) + " : " + frame + " / " + rate + " / " + dir + note);
            }
            sb.AppendLine();
            sb.AppendLine("⬇ 导入后，上面这些字段将全部覆盖到目标技能（58 B 原样拷贝）。");
            return sb.ToString();
        }

        private void OnImportClick(object sender, RoutedEventArgs e)
        {
            var row = LstSkill.SelectedItem as SkillPickRow;
            if (row == null || row.Cls < 0 || row.Index < 0)
            {
                MessageBox.Show("请先选择一条来源技能记录。", "ShuiHuEdit — 加载整条技能",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            SourceClass = row.Cls;
            SourceSkillIndex = row.Index;
            DialogResult = true;
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        // ---------------------------------------------------------------- 列表项

        /// <summary>源职业下拉项。</summary>
        public sealed class ClassPickRow
        {
            public int Cls { get; set; }
            public string Display { get; set; }
        }

        /// <summary>源技能列表项。</summary>
        public sealed class SkillPickRow
        {
            public int Cls { get; set; }
            public int Index { get; set; }
            public int Sid { get; set; }
            public string Display { get; set; }
            public string Detail { get; set; }
            public string SearchKey { get; set; }
        }
    }
}
