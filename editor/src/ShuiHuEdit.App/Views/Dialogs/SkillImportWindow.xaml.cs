using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.Views.Dialogs
{
    /// <summary>
    /// 「整条导入」对话框（复刻旧版技能表同功能）：选源职业 + 源技能，把其 58 B 子项整条覆盖到目标技能。
    ///
    /// <para>本窗只负责选源与预览；真正写入由 <c>SkillTreeViewModel.ImportFrom</c> 调
    /// <see cref="ShHuman.SkillCopy"/> 完成（在同一份内存职业表上操作）。</para>
    /// </summary>
    public partial class SkillImportWindow : Window
    {
        private readonly ShHuman _human;
        private readonly int _targetCls;
        private readonly int _targetIndex;
        private List<SkillPickRow> _rows = new List<SkillPickRow>();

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
            _targetCls = targetCls;
            _targetIndex = targetIndex;

            TxtTarget.Text = "目标技能：" + (targetInfo ?? "（无）") +
                             "\r\n来源：选择一个职业的技能后点「导入（覆盖目标）」——目标技能的整条 58 B 会被源技能覆盖。";
            BuildClassList();
        }

        /// <summary>用户选择的源职业 id（未选为 -1）。</summary>
        public int SourceClass { get; private set; }

        /// <summary>用户选择的源技能下标（未选为 -1）。</summary>
        public int SourceSkillIndex { get; private set; }

        // ---------------------------------------------------------------- 构建

        private void BuildClassList()
        {
            var items = new List<ClassPickRow>();
            for (int cls = 0; cls < _human.Count; cls++)
            {
                items.Add(new ClassPickRow
                {
                    Cls = cls,
                    Display = string.Format("{0:D2}  {1}（{2} 条技能）",
                        cls, NamesData.CharName(cls), _human.SkillCount(cls))
                });
            }
            CmbClass.ItemsSource = items;
            if (items.Count > 0)
            {
                int sel = _targetCls >= 0 && _targetCls < items.Count ? _targetCls : 0;
                CmbClass.SelectedIndex = sel;
                LoadSkills(sel);
            }
            SourceClass = _targetCls >= 0 && _targetCls < items.Count ? _targetCls : -1;
        }

        private void LoadSkills(int cls)
        {
            _rows = new List<SkillPickRow>();
            int n = cls < 0 ? 0 : _human.SkillCount(cls);
            if (n > ShHuman.SkillMax) n = ShHuman.SkillMax;
            for (int i = 0; i < n; i++)
            {
                int sid = _human.SkillSid(cls, i);
                int lv = _human.SkillLevel(cls, i);
                int pw = _human.SkillPower(cls, i);
                int hidden = _human.SkillHidden(cls, i);
                _rows.Add(new SkillPickRow
                {
                    Index = i,
                    Display = string.Format("{0:D2} · Lv{1} · {2} · 威力{3}{4}",
                        i + 1, lv, NamesData.SkillName(sid), pw, hidden != 0 ? " 【隐】" : "")
                });
            }
            LstSkill.ItemsSource = _rows;
            SourceClass = cls;
            SourceSkillIndex = -1;
            if (_rows.Count > 0) LstSkill.SelectedIndex = 0;
            else TxtPreview.Text = "该职业没有技能子项。";
        }

        // ---------------------------------------------------------------- 事件

        private void OnClassChanged(object sender, SelectionChangedEventArgs e)
        {
            var item = CmbClass.SelectedItem as ClassPickRow;
            if (item == null) return;
            LoadSkills(item.Cls);
        }

        private void OnSkillChanged(object sender, SelectionChangedEventArgs e)
        {
            var row = LstSkill.SelectedItem as SkillPickRow;
            if (row == null)
            {
                SourceSkillIndex = -1;
                TxtPreview.Text = string.Empty;
                return;
            }
            SourceSkillIndex = row.Index;
            TxtPreview.Text = BuildPreview(SourceClass, row.Index);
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
            sb.AppendLine("射程 / 最小射程 : " + _human.SkillRange(cls, i) + " / " + _human.SkillMinReach(cls, i));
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
            if (row == null || SourceClass < 0)
            {
                MessageBox.Show("请先选择源职业和源技能。", "ShuiHuEdit — 整条导入",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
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
            public int Index { get; set; }
            public string Display { get; set; }
        }
    }
}