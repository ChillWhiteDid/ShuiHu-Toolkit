using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.Views.Human
{
    /// <summary>
    /// 技能释放预览：临时等距地图 + 人物释放动作 + 必杀技特效 + 施放范围。
    /// <list type="bullet">
    ///   <item>地图：代码画的 46×23 菱形格子（与游戏投影同系数），仅作背景；</item>
    ///   <item>人物：MAN.LIB「动作码 0 + 技能 +0x03 组 k + 朝向」逐帧精灵，40 ms/帧，站在地图中心；</item>
    ///   <item>范围：按技能「射程(单体 +0x0D)/最小射程(+0x0C)」算出的曼哈顿环 = **可选目标格**（蓝），
    ///         默认选**右上角第一格**（屏幕上最上、同高取最右），可鼠标点选；</item>
    ///   <item>影响范围：技能「范围半径(+0x10)」以选中目标格为中心的曼哈顿邻域（红）；</item>
    ///   <item>特效：EFFECT.LIB 按「特效号/SE − 1」逐帧动画，画在**选中目标格**上。</item>
    /// </list>
    /// <para>只读：不写盘、不改内存。<see cref="ShMan"/> / <see cref="ShEffect"/> 由调用方打开并在关窗后关闭。</para>
    /// </summary>
    public partial class SkillPlayPreviewControl : UserControl
    {
        private const int CellW = 46;   // 横向步长（与游戏投影一致，不是 45）
        private const int CellH = 23;   // 纵向步长
        private const int GridN = 15;   // 临时地图格数 N×N（够放 7 环图案且留边）
        private const double CanvasW = 1300;
        private const double CanvasH = 700;

        private readonly ShPal _pal;
        private readonly ShMan _man;
        private readonly ShEffect _eff;
        private readonly int _cls;
        private readonly int _action;
        private readonly int _groupK;
        private int _effect;              // -1 = 当前预览段没有特效（SE = 0）
        private readonly int _reach;      // 射程（单体技 +0x0D）
        private readonly int _minReach;   // 最小射程（+0x0C）
        private readonly int _aoe;        // 范围环数（+0x10，仅范围图案 3 生效）
        private readonly int _cat;        // 技能类别（+0x02）→ 决定范围图案 kind（1..4）
        private readonly DispatcherTimer _timer;
        private readonly int[] _segmentEffectIds;      // 生效值（1 基；null = 不分段）
        private readonly List<SkillOverlayShapeCell> _shapeCells; // null/空 = 原版范围图案
        private readonly int _stage1EffectId;          // 阶段 1 特效号（1 基；0 = 无）
        private readonly int _stage2EffectId;          // 阶段 2 特效号（1 基；0 = 无）
        private readonly int[] _effectHits;            // 按特效号索引的命中帧；null/缺失 = -1
        private int _previewSegment;
        private bool _suppressSegmentChange;
        private bool _assumeStageTargets = true;
        private bool _stageTargetToggleReady;

        private readonly List<BitmapSource> _casterFrames = new List<BitmapSource>();
        private readonly List<BitmapSource> _effectFrames = new List<BitmapSource>();
        private readonly List<BitmapSource> _stage1Frames = new List<BitmapSource>();
        private readonly List<BitmapSource> _stage2Frames = new List<BitmapSource>();
        private EffectStageChainPlan _stagePlan;
        private string _stageChainSummary = string.Empty;

        private readonly double[, ,] _centers = new double[GridN, GridN, 2];
        private readonly List<Point> _candidates = new List<Point>();   // 可选目标格（gx,gy 整数）
        private readonly List<Point> _affected = new List<Point>();     // 当前目标的影响范围（= 范围图案铺开的格子）
        private readonly List<int> _affectedSteps = new List<int>();    // 每格所属的扩张步/环（用于错帧铺开）
        private int _targetX;
        private int _targetY;
        private int _targetDist;
        private int _facing;
        private int _casterPos;

        // 特效按「影响范围」每格一份：一格一个 Image，按到目标格的距离错帧铺开（模拟母特效逐格扩张）
        private readonly List<Image> _effectImages = new List<Image>();
        private readonly List<int> _effectDists = new List<int>();
        private int _effectTick;
        private int _effectCycle = 1;
        private const int EffectDelayPerCell = 1;   // 每格延迟 1 帧（40 ms）
        private double _casterX;   // 人物所在格屏幕中心
        private double _casterY;

        /// <summary>供 XAML 设计器使用。</summary>
        public SkillPlayPreviewControl()
        {
            InitializeComponent();
        }

        /// <param name="pal">DEFAULT.PAL。</param>
        /// <param name="man">已打开的 MAN.LIB。</param>
        /// <param name="eff">已打开的 EFFECT.LIB；该技能没有特效时可为 null。</param>
        /// <param name="cls">职业 id（= 形象类）。</param>
        /// <param name="action">动作码（技能用 0）。</param>
        /// <param name="groupK">同动作码内组序号（技能 58 B 子项 +0x03）。</param>
        /// <param name="effect">特效下标（= SE − 1）；-1 表示没有特效。</param>
        /// <param name="reach">射程（技能 +0x0D）。</param>
        /// <param name="minReach">最小射程（技能 +0x0C）。</param>
        /// <param name="aoe">范围半径（技能 +0x10）。</param>
        public SkillPlayPreviewControl(ShPal pal, ShMan man, ShEffect eff, int cls, int action,
                                       int groupK, int effect, int reach, int minReach, int aoe, int cat,
                                       string title, string info,
                                       int[] segmentEffectIds = null,
                                       IList<SkillOverlayShapeCell> shapeCells = null,
                                       int stage1EffectId = 0,
                                       int stage2EffectId = 0,
                                       int[] effectHits = null)
            : this()
        {
            if (pal == null) throw new ArgumentNullException("pal");
            if (man == null) throw new ArgumentNullException("man");

            _pal = pal;
            _man = man;
            _eff = eff;
            _cls = cls;
            _action = action;
            _groupK = groupK;
            _effect = eff != null ? effect : -1;
            _segmentEffectIds = segmentEffectIds != null && segmentEffectIds.Length > 0
                ? (int[])segmentEffectIds.Clone() : null;
            _shapeCells = shapeCells != null && shapeCells.Count > 0
                ? new List<SkillOverlayShapeCell>(shapeCells) : null;
            _stage1EffectId = stage1EffectId < 0 ? 0 : stage1EffectId;
            _stage2EffectId = stage2EffectId < 0 ? 0 : stage2EffectId;
            _effectHits = effectHits != null ? (int[])effectHits.Clone() : null;
            _previewSegment = 0;
            if (_segmentEffectIds != null)
            {
                _previewSegment = ChooseDefaultSegment();
                int id = _segmentEffectIds[_previewSegment];
                _effect = id > 0 ? id - 1 : -1;
            }
            _reach = reach < 0 ? 0 : reach;
            _minReach = minReach < 0 ? 0 : minReach;
            _aoe = aoe < 0 ? 0 : aoe;
            _cat = cat;

            TxtTitle.Text = title ?? "技能释放预览";
            TxtInfo.Text = info ?? string.Empty;
            _facing = 0;

            BuildGrid();
            ComputeCandidates();
            SelectDefaultTarget();
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            _timer.Tick += delegate { Tick(); };
            SetupSegmentSelector();
            SetupStageTargetToggle();
            ReloadFrames();
        }

        /// <summary>人物动作帧数。</summary>
        public int CasterFrameCount { get { return _casterFrames.Count; } }

        /// <summary>特效帧数（没有特效为 0）。</summary>
        public int EffectFrameCount { get { return _effectFrames.Count; } }

        /// <summary>释放范围铺开的格子数（按类别对应的范围图案算，不论是否有特效）。</summary>
        public int FootprintCount { get { return _affected.Count; } }

        /// <summary>范围图案 kind（1..4，由技能类别决定）。</summary>
        public int PatternKind { get { return Kind; } }

        /// <summary>设定预览目标格（地图坐标；越界忽略）。供自检/脚本用。</summary>
        public void SetTargetCell(int gx, int gy)
        {
            if (gx < 0 || gy < 0 || gx >= GridN || gy >= GridN) return;
            SetTarget(gx, gy, true);
        }

        /// <summary>可选目标格数量。</summary>
        public int CandidateCount { get { return _candidates.Count; } }

        /// <summary>默认/当前选中的目标格（地图坐标，0 基）。</summary>
        public int TargetCellX { get { return _targetX; } }

        /// <summary>默认/当前选中的目标格（地图坐标，0 基）。</summary>
        public int TargetCellY { get { return _targetY; } }

        /// <summary>目标格到施法者的曼哈顿距离。</summary>
        public int TargetDistance { get { return _targetDist; } }

        /// <summary>当前朝向。</summary>
        public int Facing { get { return _facing; } }

        /// <summary>逐段 fx 预览的段数（未传入逐段数组时为 0）。</summary>
        public int SegmentCount { get { return _segmentEffectIds == null ? 0 : _segmentEffectIds.Length; } }

        /// <summary>当前预览段（0 基；逐段模式下有效）。</summary>
        public int CurrentSegment { get { return _previewSegment; } }

        /// <summary>当前预览段的特效号（1 基；0 = 无特效）。</summary>
        public int CurrentEffectId { get { return _effect >= 0 ? _effect + 1 : 0; } }

        /// <summary>是否传入自定义命中形状。</summary>
        public bool HasCustomShape { get { return _shapeCells != null && _shapeCells.Count > 0; } }

        public int Stage1EffectId { get { return _stage1EffectId; } }
        public int Stage2EffectId { get { return _stage2EffectId; } }
        public int Stage1FrameCount { get { return _stage1Frames.Count; } }
        public int Stage2FrameCount { get { return _stage2Frames.Count; } }
        public bool StageTargetAssumed { get { return _assumeStageTargets; } }
        public int StageChainStepCount { get { return _stagePlan == null ? 0 : _stagePlan.Steps.Count; } }
        public int StageChainEndFrame { get { return _stagePlan == null ? 0 : _stagePlan.EndFrame; } }
        public int StageSettlementFrame { get { return _stagePlan == null ? -1 : _stagePlan.SettlementFrame; } }
        public int StageSettlementStage { get { return _stagePlan == null ? -1 : _stagePlan.SettlementStage; } }
        public string StageChainSummary { get { return _stageChainSummary ?? string.Empty; } }

        /// <summary>仅供自检：切换阶段 2 的“当前格有合法目标”假定。</summary>
        public void SetStageTargetAssumed(bool assumed)
        {
            if (ChkStageTarget != null)
                ChkStageTarget.IsChecked = assumed;
        }

        /// <summary>页内预览隐藏标题/详细说明，把高度留给地图和控制条。</summary>
        public bool ShowHeader
        {
            get { return HeaderPanel.Visibility == Visibility.Visible; }
            set { HeaderPanel.Visibility = value ? Visibility.Visible : Visibility.Collapsed; }
        }

        /// <summary>停止动画计时器（隐藏/关闭预览时调用）。</summary>
        public void StopTimer()
        {
            if (_timer != null) _timer.Stop();
            if (BtnPlay != null) BtnPlay.Content = "播放";
        }

        private int ChooseDefaultSegment()
        {
            for (int i = 0; i < _segmentEffectIds.Length; i++)
                if (_segmentEffectIds[i] > 0) return i;
            return 0;
        }

        private void SetupSegmentSelector()
        {
            if (LblSegment == null || CmbSegment == null) return;
            if (_segmentEffectIds == null)
            {
                if (SegmentPanel != null) SegmentPanel.Visibility = Visibility.Collapsed;
                LblSegment.Visibility = Visibility.Collapsed;
                CmbSegment.Visibility = Visibility.Collapsed;
                return;
            }
            _suppressSegmentChange = true;
            CmbSegment.Items.Clear();
            for (int i = 0; i < _segmentEffectIds.Length; i++)
            {
                int id = _segmentEffectIds[i];
                CmbSegment.Items.Add("段 " + (i + 1) + " · fx " +
                                     (id > 0 ? id.ToString(CultureInfo.InvariantCulture) : "无"));
            }
            if (SegmentPanel != null) SegmentPanel.Visibility = Visibility.Visible;
            LblSegment.Visibility = Visibility.Visible;
            CmbSegment.Visibility = Visibility.Visible;
            CmbSegment.SelectedIndex = _previewSegment;
            _suppressSegmentChange = false;
        }

        /// <summary>切到指定段（0 基）；仅逐段 fx 预览模式有效。供自检/脚本使用。</summary>
        public void SelectPreviewSegment(int index)
        {
            if (_segmentEffectIds == null || index < 0 || index >= _segmentEffectIds.Length) return;
            if (CmbSegment != null) CmbSegment.SelectedIndex = index;
        }

        private void OnSegmentChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSegmentChange || _segmentEffectIds == null) return;
            int index = CmbSegment.SelectedIndex;
            if (index < 0 || index >= _segmentEffectIds.Length) return;
            _previewSegment = index;
            int id = _segmentEffectIds[index];
            _effect = id > 0 ? id - 1 : -1;
            ReloadFrames();
        }

        private void SetupStageTargetToggle()
        {
            if (ChkStageTarget == null) return;
            _assumeStageTargets = true;
            ChkStageTarget.IsChecked = true;
            ChkStageTarget.Visibility = _stage2EffectId > 0 ? Visibility.Visible : Visibility.Collapsed;
            ChkStageTarget.Checked += OnStageTargetChanged;
            ChkStageTarget.Unchecked += OnStageTargetChanged;
            _stageTargetToggleReady = true;
        }

        private void OnStageTargetChanged(object sender, RoutedEventArgs e)
        {
            if (!_stageTargetToggleReady) return;
            bool assumed = ChkStageTarget.IsChecked == true;
            if (assumed == _assumeStageTargets) return;
            _assumeStageTargets = assumed;
            _effectTick = 0;
            BuildStagePlan();
            BuildEffectCells();
            Render();
        }

        // ---------------------------------------------------------------- 地图与范围

        /// <summary>临时等距格子：46×23 菱形，两种深浅交错；同时记下每格屏幕中心。</summary>
        private void BuildGrid()
        {
            GridLayer.Children.Clear();

            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            for (int gx = 0; gx < GridN; gx++)
            {
                for (int gy = 0; gy < GridN; gy++)
                {
                    double cx = (GridN - 1 - gy + gx) * CellW;
                    double cy = (gx + gy) * CellH;
                    _centers[gx, gy, 0] = cx;
                    _centers[gx, gy, 1] = cy;
                    if (cx < minX) minX = cx;
                    if (cy < minY) minY = cy;
                    if (cx > maxX) maxX = cx;
                    if (cy > maxY) maxY = cy;
                }
            }

            double offX = CanvasW / 2.0 - (minX + maxX) / 2.0;
            double offY = CanvasH / 2.0 - (minY + maxY) / 2.0;
            for (int gx = 0; gx < GridN; gx++)
            {
                for (int gy = 0; gy < GridN; gy++)
                {
                    _centers[gx, gy, 0] += offX;
                    _centers[gx, gy, 1] += offY;
                }
            }

            Brush light = Freeze(new SolidColorBrush(Color.FromRgb(0x3A, 0x4A, 0x3C)));
            Brush dark = Freeze(new SolidColorBrush(Color.FromRgb(0x30, 0x3D, 0x32)));
            Brush edge = Freeze(new SolidColorBrush(Color.FromRgb(0x22, 0x2A, 0x24)));

            for (int gx = 0; gx < GridN; gx++)
            {
                for (int gy = 0; gy < GridN; gy++)
                {
                    double cx = _centers[gx, gy, 0];
                    double cy = _centers[gx, gy, 1];
                    GridLayer.Children.Add(MakeDiamond(cx, cy, ((gx + gy) & 1) == 0 ? light : dark, edge));
                }
            }

            int mid = GridN / 2;
            _casterX = _centers[mid, mid, 0];
            _casterY = _centers[mid, mid, 1];
        }

        /// <summary>
        /// 算可选目标格。判定完全照原版 **FUN_0041E410**（目标是否在攻击范围内）：
        /// <code>
        /// dx = t.x - a.x; dy = t.y - a.y;
        /// if (dx != 0 &amp;&amp; dy != 0) return false;      // 只允许同行或同列（不是曼哈顿环！）
        /// dist = |dx| + |dy| + (|dz| >> 6);
        /// return dist &lt;= R;
        /// </code>
        /// 再叠加「最小射程」下限（原版该值抄进 unit+0x7E，用于排除太近的格子）。
        /// 因此可选格在格坐标里是**十字形**（四条正交臂），投影到 45° 视角后看起来像 X。
        /// 射程 = 0（自身/辅助技）时只有中心格可选。
        /// </summary>
        private void ComputeCandidates()
        {
            _candidates.Clear();
            int mid = GridN / 2;
            if (_reach <= 0)
            {
                _candidates.Add(new Point(mid, mid));
                return;
            }
            int lo = Math.Max(_minReach, 1);
            for (int gx = 0; gx < GridN; gx++)
            {
                for (int gy = 0; gy < GridN; gy++)
                {
                    int dx = gx - mid, dy = gy - mid;
                    if (dx != 0 && dy != 0) continue;   // FUN_0041E410：必须同行或同列
                    int d = Math.Abs(dx) + Math.Abs(dy);
                    if (d < lo || d > _reach) continue;
                    _candidates.Add(new Point(gx, gy));
                }
            }
            if (_candidates.Count == 0) _candidates.Add(new Point(mid, mid));
        }

        /// <summary>默认目标：**右上角第一格** —— 屏幕上最靠上（y 最小），同高取最右（x 最大）。</summary>
        private void SelectDefaultTarget()
        {
            if (_candidates.Count == 0) return;
            int best = 0;
            for (int i = 1; i < _candidates.Count; i++)
            {
                int bx = (int)_candidates[best].X, by = (int)_candidates[best].Y;
                int cx = (int)_candidates[i].X, cy = (int)_candidates[i].Y;
                double bestY = _centers[bx, by, 1], curY = _centers[cx, cy, 1];
                if (curY < bestY - 0.5) { best = i; continue; }
                if (Math.Abs(curY - bestY) <= 0.5 && _centers[cx, cy, 0] > _centers[bx, by, 0]) best = i;
            }
            SetTarget((int)_candidates[best].X, (int)_candidates[best].Y, false);
        }

        private void SetTarget(int gx, int gy, bool resetEffect)
        {
            _targetX = gx;
            _targetY = gy;
            int mid = GridN / 2;
            _targetDist = Math.Abs(gx - mid) + Math.Abs(gy - mid);

            ComputeFootprint();

            DrawRange();
            _effectTick = 0;
            BuildEffectCells();
            Render();
        }

        /// <summary>画范围高亮：可选目标格（蓝）、影响范围（红）、选中目标（黄）。</summary>
        private void DrawRange()
        {
            RangeLayer.Children.Clear();
            Brush candBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x88, 0x3C, 0x78, 0xFF)));
            Brush candEdge = Freeze(new SolidColorBrush(Color.FromArgb(0xCC, 0x8F, 0xB4, 0xFF)));
            Brush aoeBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x3C, 0xFF, 0x4A, 0x4A)));
            Brush aoeEdge = Freeze(new SolidColorBrush(Color.FromArgb(0xBB, 0xFF, 0x8A, 0x8A)));
            Brush tgtBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x88, 0xFF, 0xD2, 0x3C)));
            Brush tgtEdge = Freeze(new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xE9, 0x8A)));

            // 先画影响范围（红），再画可选目标格（蓝），最后目标格（黄）——保证可选格不被红格盖住
            for (int i = 0; i < _affected.Count; i++)
            {
                int gx = (int)_affected[i].X, gy = (int)_affected[i].Y;
                RangeLayer.Children.Add(MakeDiamond(_centers[gx, gy, 0], _centers[gx, gy, 1], aoeBrush, aoeEdge));
            }
            for (int i = 0; i < _candidates.Count; i++)
            {
                int gx = (int)_candidates[i].X, gy = (int)_candidates[i].Y;
                RangeLayer.Children.Add(MakeDiamond(_centers[gx, gy, 0], _centers[gx, gy, 1], candBrush, candEdge));
            }
            RangeLayer.Children.Add(MakeDiamond(_centers[_targetX, _targetY, 0], _centers[_targetX, _targetY, 1],
                tgtBrush, tgtEdge));
        }

        private static Polygon MakeDiamond(double cx, double cy, Brush fill, Brush stroke)
        {
            var diamond = new Polygon
            {
                Points = new PointCollection
                {
                    new Point(cx, cy - CellH),
                    new Point(cx + CellW, cy),
                    new Point(cx, cy + CellH),
                    new Point(cx - CellW, cy)
                },
                Fill = fill,
                Stroke = stroke,
                StrokeThickness = 1
            };
            return diamond;
        }

        private static Brush Freeze(Brush b)
        {
            if (b != null && b.CanFreeze) b.Freeze();
            return b;
        }

        // ---------------------------------------------------------------- 范围图案（数据层）

        /// <summary>
        /// 技能类别（+0x02）→ 范围图案 kind（与游戏 <c>FUN_004041A0</c> 的分派一致）：
        /// 0/5/6→1（单向直线）、1→2（两方向对称）、2/3/4/7/8/9/11→3（菱形环）、10→4（两点）。
        /// </summary>
        public static int PatternOfCategory(int cat)
        {
            if (cat == 0 || cat == 5 || cat == 6) return 1;
            if (cat == 1) return 2;
            if (cat == 10) return 4;
            return 3;
        }

        private int Kind { get { return PatternOfCategory(_cat); } }

        /// <summary>
        /// 按数据层定义算「释放范围」铺开的格子：
        /// <list type="bullet">
        ///   <item>kind1（类别 0/5/6）：从施法者沿目标方向**直线**推进 1..环数 格；</item>
        ///   <item>kind2（类别 1）：沿目标方向与下一个方向**两路对称**推进 1..环数/2 格；</item>
        ///   <item>kind3（类别 2/3/4/7/8/9/11）：以目标格为中心、**半径 = 环数**的菱形环（含中心）；</item>
        ///   <item>kind4（类别 10）：实机为施法者→目标逐格链；当前预览仍按目标单格近似。</item>
        /// </list>
        /// 每格同时记「扩张步/环」，用于错帧铺开。
        /// </summary>
        private void ComputeFootprint()
        {
            _affected.Clear();
            _affectedSteps.Clear();

            if (_shapeCells != null && _shapeCells.Count > 0)
            {
                // hook 在 logic-skills 有 shape 时直接按相对目标格的偏移生成命中/特效格；
                // 不改变目标选择、射程与高亮，所以这里只替换“影响范围”的来源。
                for (int i = 0; i < _shapeCells.Count; i++)
                {
                    SkillOverlayShapeCell c = _shapeCells[i];
                    AddCell(_targetX + c.Dx, _targetY + c.Dy, 0);
                }
                return;
            }

            int mid = GridN / 2;
            int cx = mid, cy = mid;
            int kind = Kind;
            int rings = _aoe < 0 ? 0 : _aoe;

            if (kind == 1)
            {
                // 图案 1（0x403BD0）：step=1..R-1，每步在 target + 施法方向×step 生成 1 格
                int dx, dy;
                DirFromTo(cx, cy, _targetX, _targetY, out dx, out dy);
                int steps = rings - 1;
                for (int s = 1; s <= steps; s++) AddCell(_targetX + dx * s, _targetY + dy * s, s);
            }
            else if (kind == 2)
            {
                // 图案 2（0x403CF0，万夫莫敌的「宝塔形」）：
                // step=1..R-1；p = 目标格 + 施法方向×step；half = step/2；
                // step=1 → 只生成 p；step≥2 → 沿「下一方向」生成奇数长横条 n=2*half+1，
                // 起点 = p − 下一方向×half，共 n 格。R=7 时总格数 1+3+3+5+5+7 = 24。
                int dx, dy;
                DirFromTo(cx, cy, _targetX, _targetY, out dx, out dy);
                int dx2, dy2;
                NextDir(dx, dy, out dx2, out dy2);
                int steps = rings - 1;
                for (int s = 1; s <= steps; s++)
                {
                    int px = _targetX + dx * s;
                    int py = _targetY + dy * s;
                    int half = s / 2;
                    if (half < 1)
                    {
                        AddCell(px, py, s);
                    }
                    else
                    {
                        int n = half * 2 + 1;
                        int sx = px - dx2 * half;
                        int sy = py - dy2 * half;
                        for (int i = 0; i < n; i++) AddCell(sx + dx2 * i, sy + dy2 * i, s);
                    }
                }
            }
            else if (kind == 3)
            {
                // 图案 3（0x403F20）：step=1..R-1，取「与目标格曼哈顿距离 == step」的所有格（环）
                int steps = rings - 1;
                for (int x = 0; x < GridN; x++)
                {
                    for (int y = 0; y < GridN; y++)
                    {
                        int ring = Math.Abs(x - _targetX) + Math.Abs(y - _targetY);
                        if (ring >= 1 && ring <= steps) AddCell(x, y, ring);
                    }
                }
            }
            else
            {
                // 图案 4：实机为施法者→目标逐格链（见技能字段表）；当前预览仍按目标单格近似
                AddCell(_targetX, _targetY, 0);
            }

            // 图案 1/2/3 在 R<=1 时可以没有任何影响格（原版 step 从 1 起、仅 step<R 才生成）：
            // 此时红区为空、目标格仍用黄色高亮 —— 与实机单体技一致（例：隔山打虎 类别6/R=1/无特效）。
        }

        private void AddCell(int gx, int gy, int step)
        {
            if (gx < 0 || gy < 0 || gx >= GridN || gy >= GridN) return;
            for (int i = 0; i < _affected.Count; i++)
            {
                if ((int)_affected[i].X == gx && (int)_affected[i].Y == gy) return;
            }
            _affected.Add(new Point(gx, gy));
            _affectedSteps.Add(step);
        }

        /// <summary>施法者 → 目标的 4 方向（0=(0,-1) 1=(-1,0) 2=(0,+1) 3=(+1,0)，与游戏一致）。</summary>
        private static void DirFromTo(int cx, int cy, int tx, int ty, out int dx, out int dy)
        {
            int ddx = tx - cx, ddy = ty - cy;
            if (Math.Abs(ddx) >= Math.Abs(ddy))
            {
                dx = ddx >= 0 ? 1 : -1;
                dy = 0;
            }
            else
            {
                dx = 0;
                dy = ddy >= 0 ? 1 : -1;
            }
        }

        private static void NextDir(int dx, int dy, out int nx, out int ny)
        {
            // 方向序列 0=(0,-1) 1=(-1,0) 2=(0,+1) 3=(+1,0)：kind2 用「下一步方向」
            if (dx == 0 && dy == -1) { nx = -1; ny = 0; }
            else if (dx == -1 && dy == 0) { nx = 0; ny = 1; }
            else if (dx == 0 && dy == 1) { nx = 1; ny = 0; }
            else { nx = 0; ny = -1; }
        }

        // ---------------------------------------------------------------- 特效铺格

        private int GetStageHit(int effectId)
        {
            if (effectId <= 0 || _effectHits == null || effectId >= _effectHits.Length)
                return EffectHitTable.Unknown;
            return _effectHits[effectId];
        }

        private void LoadEffectFramesById(int effectId, List<BitmapSource> target)
        {
            target.Clear();
            if (_eff == null || effectId <= 0) return;
            int index = effectId - 1;
            if (index < 0 || index >= _eff.Nb) return;
            int n = _eff.FrameCount(index);
            for (int i = 0; i < n; i++)
            {
                byte[] px;
                int w, h, entry;
                if (_eff.Frame(index, i, out px, out w, out h, out entry) != 0) continue;
                BitmapSource bmp = BuildBitmap(px, w, h, _pal);
                if (bmp != null) target.Add(bmp);
            }
        }

        private void BuildStagePlan()
        {
            int mainId = _effect >= 0 ? _effect + 1 : 0;
            EffectStageInfo stage0 = new EffectStageInfo(mainId, _effectFrames.Count, GetStageHit(mainId));
            EffectStageInfo stage1 = new EffectStageInfo(_stage1EffectId, _stage1Frames.Count,
                GetStageHit(_stage1EffectId));
            EffectStageInfo stage2 = new EffectStageInfo(_stage2EffectId, _stage2Frames.Count,
                GetStageHit(_stage2EffectId));
            _stagePlan = EffectStageChainPlanner.Build(stage0, stage1, stage2, _assumeStageTargets);
            UpdateStageStatusText();
        }

        private List<BitmapSource> GetStageFrames(int stage)
        {
            if (stage == 0) return _effectFrames;
            if (stage == 1) return _stage1Frames;
            if (stage == 2) return _stage2Frames;
            return null;
        }

        private EffectStageChainStep FindStageStep(int localFrame)
        {
            if (_stagePlan == null || localFrame < 0) return null;
            for (int i = 0; i < _stagePlan.Steps.Count; i++)
            {
                EffectStageChainStep s = _stagePlan.Steps[i];
                if (localFrame >= s.StartFrame && localFrame < s.EndFrame) return s;
            }
            return null;
        }

        private void UpdateStageStatusText()
        {
            if (TxtStage == null) return;
            if (_stage1EffectId <= 0 && _stage2EffectId <= 0)
            {
                _stageChainSummary = string.Empty;
                TxtStage.Text = string.Empty;
                TxtStage.Visibility = Visibility.Collapsed;
                return;
            }

            var sb = new StringBuilder("阶段链：");
            if (_stagePlan != null && _stagePlan.Steps.Count > 0)
            {
                for (int i = 0; i < _stagePlan.Steps.Count; i++)
                {
                    if (i > 0) sb.Append(" → ");
                    EffectStageChainStep step = _stagePlan.Steps[i];
                    sb.Append("阶段 ").Append(step.Stage)
                      .Append("（fx ").Append(step.EffectId).Append("）");
                }
            }
            else
            {
                sb.Append("当前主特效无可解码帧");
            }

            if (_stage2EffectId > 0)
                sb.Append(_assumeStageTargets
                    ? " · 阶段 2 目标：假定有合法目标"
                    : " · 阶段 2 目标：假定无合法目标（不生成阶段 2）");
            if (_stagePlan != null)
            {
                if (_stagePlan.SettlementFrame >= 0)
                {
                    sb.Append(" · 结算：每格链起点 +").Append(_stagePlan.SettlementFrame)
                      .Append(" 帧（阶段 ").Append(_stagePlan.SettlementStage).Append(" 命中）");
                }
                else
                {
                    sb.Append(" · 没有可到达的命中帧");
                }
            }
            _stageChainSummary = sb.ToString();
            TxtStage.Text = _stageChainSummary;
            TxtStage.Visibility = Visibility.Visible;
        }

        /// <summary>
        /// 按「数据层定义的释放范围」给每格造一个特效 Image（模拟原版母特效逐格生成子特效）：
        /// 扩张步/环越晚，起始帧越晚（每步 1 帧 = 40 ms），形成按图案逐格铺开的观感。
        /// 没有特效 / 没有影响格时清空。
        /// </summary>
        private void BuildEffectCells()
        {
            EffectLayer.Children.Clear();
            _effectImages.Clear();
            _effectDists.Clear();
            _effectTick = 0;
            _effectCycle = 1;

            if (_stagePlan == null || _stagePlan.Steps.Count == 0 || _eff == null || _effect < 0) return;

            int maxStep = 0;
            for (int i = 0; i < _affected.Count; i++)
            {
                int step = i < _affectedSteps.Count ? _affectedSteps[i] : 0;
                if (step > maxStep) maxStep = step;

                var img = new Image();
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
                img.Visibility = Visibility.Hidden;
                EffectLayer.Children.Add(img);
                _effectImages.Add(img);
                _effectDists.Add(step);
            }

            // 一轮播放长度 = 阶段链总长度 + 最大扩张步；播完从头循环
            _effectCycle = _stagePlan.EndFrame + maxStep * EffectDelayPerCell;
            if (_effectCycle <= 0) _effectCycle = 1;
        }

        /// <summary>按当前 tick 更新每格特效的帧（未到起始帧 / 播完的格子隐藏）。</summary>
        private void UpdateEffectFrames()
        {
            if (_effectImages.Count == 0) return;
            for (int i = 0; i < _effectImages.Count; i++)
            {
                int local = _effectTick - _effectDists[i] * EffectDelayPerCell;
                EffectStageChainStep step = FindStageStep(local);
                List<BitmapSource> frames = step == null ? null : GetStageFrames(step.Stage);
                int fi = step == null ? -1 : local - step.StartFrame;
                if (frames == null || fi < 0 || fi >= frames.Count)
                {
                    _effectImages[i].Visibility = Visibility.Hidden;
                    continue;
                }
                BitmapSource bmp = frames[fi];
                Image img = _effectImages[i];
                img.Source = bmp;
                img.Visibility = Visibility.Visible;
                int gx = _effectCellX(i), gy = _effectCellY(i);
                double cx = _centers[gx, gy, 0];
                double cy = _centers[gx, gy, 1];
                Canvas.SetLeft(img, Math.Round(cx - bmp.PixelWidth / 2.0));
                // 高特效（火柱/雷柱这类比一格还高的）以「格心 + 13 px」为落脚点向上长；
                // 矮特效（星爆/火花）则居中，避免看起来浮在半空。
                Canvas.SetTop(img, bmp.PixelHeight > CellH * 2
                    ? Math.Round(cy + 13 - bmp.PixelHeight)
                    : Math.Round(cy - bmp.PixelHeight / 2.0));
            }
        }

        private int _effectCellX(int i) { return (int)(_affected.Count > 0 ? _affected[i].X : _targetX); }
        private int _effectCellY(int i) { return (int)(_affected.Count > 0 ? _affected[i].Y : _targetY); }

        // ---------------------------------------------------------------- 帧

        /// <summary>解码当前朝向的人物动作帧与特效帧。</summary>
        private void ReloadFrames()
        {
            _casterFrames.Clear();
            int firstEntry, lastEntry;
            string casterErr = null;
            if (_man.AnimRange(_cls, _action, _groupK, _facing, out firstEntry, out lastEntry) != 0)
            {
                casterErr = "（MAN.LIB 查不到 动作码 " + _action + " / 第 " + _groupK + " 组 / 朝向 " + _facing + "）";
            }
            else
            {
                for (int e = firstEntry; e <= lastEntry; e++)
                {
                    byte[] px;
                    int w, h;
                    if (_man.FrameEntry(e, out px, out w, out h) != 0) continue;
                    BitmapSource bmp = BuildBitmap(px, w, h, _pal);
                    if (bmp != null) _casterFrames.Add(bmp);
                }
            }

            _effectFrames.Clear();
            LoadEffectFramesById(_effect >= 0 ? _effect + 1 : 0, _effectFrames);
            LoadEffectFramesById(_stage1EffectId, _stage1Frames);
            LoadEffectFramesById(_stage2EffectId, _stage2Frames);
            BuildStagePlan();

            string noEffect = string.Empty;
            if (_effectFrames.Count == 0)
            {
                if (casterErr != null)
                {
                    noEffect = "该职业没有这个动作组" + casterErr;
                }
                else if (_segmentEffectIds != null)
                {
                    int id = CurrentEffectId;
                    noEffect = id <= 0
                        ? "第 " + (_previewSegment + 1) + " 段无特效（可在下方切换段）"
                        : (_eff == null
                            ? "缺少 EFFECT.LIB：第 " + (_previewSegment + 1) + " 段 fx " + id + " 无法显示"
                            : "EFFECT.LIB 中没有第 " + (_previewSegment + 1) + " 段特效 fx " + id);
                }
                else if (_effect >= 0)
                {
                    noEffect = _eff == null
                        ? "缺少 EFFECT.LIB：特效 " + (_effect + 1) + " 无法显示"
                        : "EFFECT.LIB 中没有特效 " + (_effect + 1) + "（仅播放人物动作）";
                }
                else
                {
                    noEffect = "该技能没有特效（仅播放人物动作）";
                }
            }
            SceneNoEffect.Text = noEffect;

            bool canAnimate = _casterFrames.Count > 1 ||
                              (_stagePlan != null && _stagePlan.EndFrame > 1);
            BtnPlay.IsEnabled = canAnimate;
            BtnF0.FontWeight = _facing == 0 ? FontWeights.Bold : FontWeights.Normal;
            BtnF1.FontWeight = _facing == 1 ? FontWeights.Bold : FontWeights.Normal;
            BtnF2.FontWeight = _facing == 2 ? FontWeights.Bold : FontWeights.Normal;
            BtnF3.FontWeight = _facing == 3 ? FontWeights.Bold : FontWeights.Normal;

            _casterPos = 0;
            _effectTick = 0;
            BuildEffectCells();
            Render();
            if (_timer != null && !_timer.IsEnabled && canAnimate)
            {
                _timer.Start();
                BtnPlay.Content = "暂停";
            }
        }

        private void Tick()
        {
            bool any = false;
            if (_casterFrames.Count > 1)
            {
                _casterPos = (_casterPos + 1) % _casterFrames.Count;
                any = true;
            }
            if (_effectImages.Count > 0)
            {
                _effectTick++;
                if (_effectTick >= _effectCycle) _effectTick = 0;
                any = true;
            }
            if (any) Render();
        }

        private void Render()
        {
            if (_casterFrames.Count > 0)
            {
                BitmapSource bmp = _casterFrames[_casterPos];
                CasterImage.Source = bmp;
                // 脚底对齐格子中心：水平居中、脚在格心 + 13 px（沿用旧 C 的单位落点约定）
                Canvas.SetLeft(CasterImage, Math.Round(_casterX - bmp.PixelWidth / 2.0));
                Canvas.SetTop(CasterImage, Math.Round(_casterY + 13 - bmp.PixelHeight));
            }
            else
            {
                CasterImage.Source = null;
            }

            UpdateEffectFrames();

            int cf = _casterFrames.Count == 0 ? 0 : _casterPos + 1;
            TxtFrame.Text = string.Format(CultureInfo.InvariantCulture,
                "动作 {0}/{1} · 特效 {2}格 {3}帧 · 朝向 {4} · 目标 ({5},{6}) d{7} · 可选 {8} 格 · 射程 {9}/{10} · 类别 {11}→图案 {12} 环数 {13} · 覆盖 {14} 格",
                cf, _casterFrames.Count, _effectImages.Count, _effectFrames.Count, _facing,
                _targetX, _targetY, _targetDist, _candidates.Count,
                _reach, _minReach, _cat, Kind, _aoe, _affected.Count);
            if (_segmentEffectIds != null)
            {
                TxtFrame.Text += " · 段 " + (_previewSegment + 1) + " fx " + CurrentEffectId;
            }
        }

        private static BitmapSource BuildBitmap(byte[] px, int w, int h, ShPal pal)
        {
            if (px == null || w <= 0 || h <= 0 || px.Length < w * h) return null;
            var buf = new byte[w * h * 4];
            byte[] rgb = pal.Rgb;
            for (int i = 0; i < w * h; i++)
            {
                int idx = px[i];
                if (idx == 0) continue;
                int o = i * 4;
                int c = idx * 3;
                buf[o + 0] = rgb[c + 2];
                buf[o + 1] = rgb[c + 1];
                buf[o + 2] = rgb[c + 0];
                buf[o + 3] = 0xFF;
            }
            BitmapSource bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, buf, w * 4);
            bmp.Freeze();
            return bmp;
        }

        // ---------------------------------------------------------------- 交互

        private void OnSceneClick(object sender, MouseButtonEventArgs e)
        {
            if (_candidates.Count == 0) return;
            Point p = e.GetPosition(SceneCanvas);
            int hitX = -1, hitY = -1;
            double bestDelta = double.MaxValue;
            for (int i = 0; i < _candidates.Count; i++)
            {
                int gx = (int)_candidates[i].X, gy = (int)_candidates[i].Y;
                double cx = _centers[gx, gy, 0], cy = _centers[gx, gy, 1];
                double d = Math.Abs(p.X - cx) / CellW + Math.Abs(p.Y - cy) / CellH;
                if (d > 1.0) continue;
                if (d < bestDelta) { bestDelta = d; hitX = gx; hitY = gy; }
            }
            if (hitX >= 0) SetTarget(hitX, hitY, true);
        }

        private void OnPlayPauseClick(object sender, RoutedEventArgs e)
        {
            if (_timer == null || (_casterFrames.Count <= 1 && _effectFrames.Count <= 1)) return;
            if (_timer.IsEnabled)
            {
                _timer.Stop();
                BtnPlay.Content = "播放";
            }
            else
            {
                _timer.Start();
                BtnPlay.Content = "暂停";
            }
        }

        private void OnReplayClick(object sender, RoutedEventArgs e)
        {
            _casterPos = 0;
            _effectTick = 0;
            Render();
        }

        private void OnFacingClick(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            if (btn == null) return;
            int f;
            if (!int.TryParse(Convert.ToString(btn.Tag, CultureInfo.InvariantCulture), out f)) return;
            if (f < 0 || f > 3 || f == _facing) return;
            _facing = f;
            ReloadFrames();
        }

    }
}
