using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShuiHuEdit.App.ViewModels.Map;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.Controls
{
    /// <summary>
    /// 地图画布：45° 菱形投影（步长 46/23）+ 三层绘制顺序（地面 → 上层按格层链 → 布阵单位）的 C# 自绘控件。
    ///
    /// <para><b>投影</b>（原版 <c>FUN_00412C00</c>/<c>FUN_00412C70</c>，报告《Win11 重实现规格》§3.1）：
    /// 格子投影点 <c>px = (h - gy + gx) × 46</c>、<c>py = (gx + gy) × 23</c>；
    /// 图块左上 = <c>(px - 条目锚点X, py - 条目锚点Y - z)</c>，其中上层 z = 该层记录自己的 sub（0/64/128/192）。</para>
    ///
    /// <para><b>渲染方式</b>：每帧把「当前视口」按缩放合成到一张 <see cref="WriteableBitmap"/>（视口大小），
    /// 再一次性 <see cref="DrawingContext.DrawImage"/>；不做整张地图的超大位图（54×54 的最大图若 1:1 合成要 49 MB）。
    /// 图块像素按需解码并缓存（<see cref="MapLevelData"/>），平移/缩放时只重合成、不重复解码 GRP。</para>
    ///
    /// <para><b>高亮</b>：绿框 = 鼠标悬停格，红框 = 选中布阵记录所在格，都是**只有边框**（内部透明，保持地图内容）；</para>
        /// <para><b>交互</b>：左键单击 = 选格（画布把 (gx,gy) 通过 <see cref="CellClicked"/> 抛出）；
    /// 左键拖动 = 平移（图块板选中图块后 = 连续涂格，通过 <see cref="CellClicked"/> 逐格抛出）；
    /// 中键/右键拖动 = 平移；滚轮 = 以鼠标位置为锚在 25%/100%/200%/400% 之间缩放。</para>
    /// </summary>
    public sealed class MapCanvas : FrameworkElement
    {
        // ---------------------------------------------------------------- 依赖属性

        /// <summary>渲染数据（null = 空画布）。</summary>
        public static readonly DependencyProperty DataProperty = DependencyProperty.Register(
            "Data", typeof(MapLevelData), typeof(MapCanvas),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnDataChanged));

        /// <summary>缩放档位（0.25 / 1 / 2 / 4）。</summary>
        public static readonly DependencyProperty ZoomProperty = DependencyProperty.Register(
            "Zoom", typeof(double), typeof(MapCanvas),
            new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender, OnZoomPropertyChanged));

        /// <summary>是否画菱形网格线。</summary>
        public static readonly DependencyProperty ShowGridProperty = DependencyProperty.Register(
            "ShowGrid", typeof(bool), typeof(MapCanvas),
            new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>当前格 GX（-1 = 无）。</summary>
        public static readonly DependencyProperty CurrentXProperty = DependencyProperty.Register(
            "CurrentX", typeof(int), typeof(MapCanvas),
            new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>当前格 GY（-1 = 无）。</summary>
        public static readonly DependencyProperty CurrentYProperty = DependencyProperty.Register(
            "CurrentY", typeof(int), typeof(MapCanvas),
            new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>当前选中的布阵记录下标（-1 = 无），画布会把该单位的格子高亮。</summary>
        public static readonly DependencyProperty SelectedUnitProperty = DependencyProperty.Register(
            "SelectedUnit", typeof(int), typeof(MapCanvas),
            new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>画笔 tileId（&gt;0 = 左键拖动连续涂格；0 = 左键拖动平移）。</summary>
        public static readonly DependencyProperty PaintTileProperty = DependencyProperty.Register(
            "PaintTile", typeof(int), typeof(MapCanvas),
            new FrameworkPropertyMetadata(0));

        /// <summary>矩形选择起点 X（-1 = 无）；区域内每格画蓝框、起点画红框。</summary>
        public static readonly DependencyProperty RectX0Property = DependencyProperty.Register(
            "RectX0", typeof(int), typeof(MapCanvas),
            new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>矩形选择起点 Y（-1 = 无）。</summary>
        public static readonly DependencyProperty RectY0Property = DependencyProperty.Register(
            "RectY0", typeof(int), typeof(MapCanvas),
            new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>矩形选择终点 X（-1 = 无）。</summary>
        public static readonly DependencyProperty RectX1Property = DependencyProperty.Register(
            "RectX1", typeof(int), typeof(MapCanvas),
            new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>矩形选择终点 Y（-1 = 无）。</summary>
        public static readonly DependencyProperty RectY1Property = DependencyProperty.Register(
            "RectY1", typeof(int), typeof(MapCanvas),
            new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender));

        // ---------------------------------------------------------------- 事件

        /// <summary>左键单击选格 / 画笔涂格：参数 (gx,gy)。</summary>
        public event EventHandler<MapCellEventArgs> CellClicked;

        /// <summary>鼠标悬停格变化：参数 (gx,gy)，离开地图时 (-1,-1)。</summary>
        public event EventHandler<MapCellEventArgs> HoverCellChanged;

        /// <summary>相机 / 缩放变化（HUD 刷新用）。</summary>
        public event EventHandler ViewChanged;

        // ---------------------------------------------------------------- 内部状态

        private WriteableBitmap _bmp;
        private byte[] _buf;
        private int _vw;
        private int _vh;

        private int _camX;
        private int _camY;
        private bool _needCenter = true;
        private bool _renderedOnce;
        private int _pendingFocusGx = -1;
        private int _pendingFocusGy = -1;
        private bool _suppressZoomAnchor;

        // 鼠标悬停格（绿框，-1 = 无）；只画菱形边框，不遮挡格内地图内容
        private int _hoverGx = -1;
        private int _hoverGy = -1;

        // 合成缓存：记录上次合成时的相机/缩放/数据/网格/视口；悬停时只重画覆盖层，不重新合成整图
        private MapLevelData _cmpData;
        private int _cmpCamX;
        private int _cmpCamY;
        private double _cmpZoom = double.NaN;
        private bool _cmpGrid;
        private int _cmpVw;
        private int _cmpVh;
        private bool _composeDirty = true;

        private bool _leftDown;
        private bool _paintDragging;
        private bool _panning;
        private Point _pressPos;
        private Point _lastPos;
        private int _lastPaintedGx = -1;
        private int _lastPaintedGy = -1;

        // 每帧复用的临时数组（避免每次分配）
        private int[] _unitOrder;
        private int[] _dupSeen;

        /// <summary>构造：默认背景不透明、可聚焦（滚轮/键盘）。</summary>
        public MapCanvas()
        {
            Focusable = true;
            ClipToBounds = true;
        }

        /// <summary>渲染数据。</summary>
        public MapLevelData Data
        {
            get { return (MapLevelData)GetValue(DataProperty); }
            set { SetValue(DataProperty, value); }
        }

        /// <summary>缩放档位。</summary>
        public double Zoom
        {
            get { return (double)GetValue(ZoomProperty); }
            set { SetValue(ZoomProperty, value); }
        }

        /// <summary>是否画网格。</summary>
        public bool ShowGrid
        {
            get { return (bool)GetValue(ShowGridProperty); }
            set { SetValue(ShowGridProperty, value); }
        }

        /// <summary>当前格 X。</summary>
        public int CurrentX
        {
            get { return (int)GetValue(CurrentXProperty); }
            set { SetValue(CurrentXProperty, value); }
        }

        /// <summary>当前格 Y。</summary>
        public int CurrentY
        {
            get { return (int)GetValue(CurrentYProperty); }
            set { SetValue(CurrentYProperty, value); }
        }

        /// <summary>选中布阵记录下标。</summary>
        public int SelectedUnit
        {
            get { return (int)GetValue(SelectedUnitProperty); }
            set { SetValue(SelectedUnitProperty, value); }
        }

        /// <summary>画笔 tileId。</summary>
        public int PaintTile
        {
            get { return (int)GetValue(PaintTileProperty); }
            set { SetValue(PaintTileProperty, value); }
        }

        /// <summary>矩形选择起点 X（-1 = 无）。</summary>
        public int RectX0
        {
            get { return (int)GetValue(RectX0Property); }
            set { SetValue(RectX0Property, value); }
        }

        /// <summary>矩形选择起点 Y（-1 = 无）。</summary>
        public int RectY0
        {
            get { return (int)GetValue(RectY0Property); }
            set { SetValue(RectY0Property, value); }
        }

        /// <summary>矩形选择终点 X（-1 = 无）。</summary>
        public int RectX1
        {
            get { return (int)GetValue(RectX1Property); }
            set { SetValue(RectX1Property, value); }
        }

        /// <summary>矩形选择终点 Y（-1 = 无）。</summary>
        public int RectY1
        {
            get { return (int)GetValue(RectY1Property); }
            set { SetValue(RectY1Property, value); }
        }

        // ---------------------------------------------------------------- 公开方法

        /// <summary>请求重绘（数据在外部改过之后调用）。会强制重新合成整张地图。</summary>
        public void Refresh()
        {
            _composeDirty = true;
            InvalidateVisual();
        }

        /// <summary>直接设置相机（世界像素的视口左上角），并夹到内容范围；调试/对拍用。</summary>
        public void SetCamera(int camX, int camY)
        {
            EnsureViewportSize();
            if (ActualWidth < 2 || ActualHeight < 2) return;   // 还没排版：等 OnRender 里居中
            _renderedOnce = true;
            _needCenter = false;
            _pendingFocusGx = -1;
            _camX = camX;
            _camY = camY;
            ClampCamera();
            RaiseViewChanged();
            InvalidateVisual();
        }

        /// <summary>把镜头移到指定格（居中），用于「布阵列表点某行 → 画布定位」。</summary>
        public void FocusCell(int gx, int gy)
        {
            MapLevelData data = Data;
            if (data == null || data.Map == null) return;
            if (gx < 0 || gy < 0 || gx >= data.Map.W || gy >= data.Map.H) return;
            if (ActualWidth < 2 || ActualHeight < 2)
            {
                // 页面刚 Loaded、还没排版：先记下来，等第一次真正渲染（有视口尺寸）时再定位，
                // 否则会按 1×1 视口算出一个飞到地图外的相机（smoke 里就是这么翻车的）。
                _pendingFocusGx = gx;
                _pendingFocusGy = gy;
                _needCenter = false;
                return;
            }
            ApplyFocus(gx, gy);
        }

        private void ApplyFocus(int gx, int gy)
        {
            MapLevelData data = Data;
            if (data == null || data.Map == null) return;
            if (gx < 0 || gy < 0 || gx >= data.Map.W || gy >= data.Map.H) return;
            EnsureViewportSize();
            _renderedOnce = true;
            _needCenter = false;
            double zoom = NormalizedZoom();
            int px = (data.Map.H - gy + gx) * MapLevelData.StepX;
            int py = (gx + gy) * MapLevelData.StepY;
            _camX = (int)Math.Round(px - (_vw / zoom) / 2.0);
            _camY = (int)Math.Round(py - (_vh / zoom) / 2.0);
            ClampCamera();
            RaiseViewChanged();
            InvalidateVisual();
        }

        /// <summary>回到整图居中。</summary>
        public void CenterView()
        {
            _needCenter = true;
            InvalidateVisual();
        }

        /// <summary>屏幕坐标（控件内 DIP）→ 格坐标。命中返回 true。</summary>
        public bool TryGetCell(Point p, out int gx, out int gy)
        {
            gx = -1;
            gy = -1;
            MapLevelData data = Data;
            if (data == null || data.Map == null) return false;
            if (p.X < 0 || p.Y < 0 || p.X > _vw || p.Y > _vh) return false;

            double zoom = NormalizedZoom();
            double wx = _camX + p.X / zoom;
            double wy = _camY + p.Y / zoom;

            int h = data.Map.H;
            double u = wx / MapLevelData.StepX;
            double v = wy / MapLevelData.StepY;
            double fgx = (u + v - h) / 2.0;
            double fgy = (v - u + h) / 2.0;

            // 取整后 u/v 是分数：必须在 2×2 邻域里用菱形包含判定（|dx|/46 + |dy|/23 <= 1），
            // 否则格子边缘会错一格（与原版 scene_cell_from_screen 同一算法）。
            int baseX = (int)Math.Floor(fgx);
            int baseY = (int)Math.Floor(fgy);
            for (int dy = 0; dy < 2; dy++)
            {
                for (int dx = 0; dx < 2; dx++)
                {
                    int cx = baseX + dx;
                    int cy = baseY + dy;
                    if (cx < 0 || cy < 0 || cx >= data.Map.W || cy >= data.Map.H) continue;
                    double pcx = (h - cy + cx) * MapLevelData.StepX;
                    double pcy = (cx + cy) * MapLevelData.StepY;
                    if (Math.Abs(wx - pcx) / MapLevelData.StepX + Math.Abs(wy - pcy) / MapLevelData.StepY <= 1.0)
                    {
                        gx = cx;
                        gy = cy;
                        return true;
                    }
                }
            }

            int rx = (int)Math.Round(fgx);
            int ry = (int)Math.Round(fgy);
            if (rx >= 0 && ry >= 0 && rx < data.Map.W && ry < data.Map.H)
            {
                gx = rx;
                gy = ry;
                return true;
            }
            return false;
        }

        /// <summary>当前相机（世界像素）；状态栏显示用。</summary>
        public int CameraX { get { return _camX; } }

        /// <summary>当前相机（世界像素）；状态栏显示用。</summary>
        public int CameraY { get { return _camY; } }

        // ---------------------------------------------------------------- 属性回调

        private static void OnDataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var c = (MapCanvas)d;
            c._needCenter = true;
            c._renderedOnce = false;
            c._pendingFocusGx = -1;
            c._pendingFocusGy = -1;
            c._unitOrder = null;
            c._dupSeen = null;
            c._composeDirty = true;
            c.InvalidateVisual();
            c.RaiseViewChanged();
        }

        private static void OnZoomPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var c = (MapCanvas)d;
            if (c._suppressZoomAnchor) return;
            if (c.Data == null || c.Data.Map == null) return;

            // 程序改缩放（下拉/按钮）：以视口中心为锚
            double oldZoom = (double)e.OldValue;
            double newZoom = (double)e.NewValue;
            if (oldZoom <= 0) oldZoom = 1;
            if (newZoom <= 0) newZoom = 1;
            c.EnsureViewportSize();
            double wx = c._camX + (c._vw / 2.0) / oldZoom;
            double wy = c._camY + (c._vh / 2.0) / oldZoom;
            c._camX = (int)Math.Round(wx - (c._vw / 2.0) / newZoom);
            c._camY = (int)Math.Round(wy - (c._vh / 2.0) / newZoom);
            c.ClampCamera();
            c.RaiseViewChanged();
        }

        // ---------------------------------------------------------------- 鼠标 / 键盘

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            Focus();
            Point pos = e.GetPosition(this);
            _pressPos = pos;
            _lastPos = pos;
            _leftDown = true;
            CaptureMouse();

            if (PaintTile > 0)
            {
                _paintDragging = true;
                PaintAt(pos);
            }
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Point pos = e.GetPosition(this);

            if (_panning || (_leftDown && !_paintDragging))
            {
                double dx = pos.X - _lastPos.X;
                double dy = pos.Y - _lastPos.Y;
                // 超过 3 px 才认为是拖动，避免单击时抖动导致画面乱跑
                if (_panning || Math.Abs(pos.X - _pressPos.X) + Math.Abs(pos.Y - _pressPos.Y) > 3)
                {
                    double zoom = NormalizedZoom();
                    _camX -= (int)Math.Round(dx / zoom);
                    _camY -= (int)Math.Round(dy / zoom);
                    ClampCamera();
                    RaiseViewChanged();
                    InvalidateVisual();
                    _lastPos = pos;
                    return;
                }
            }

            if (_paintDragging)
            {
                PaintAt(pos);
                _lastPos = pos;
                return;
            }

            _lastPos = pos;
            RaiseHover(pos);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            Point pos = e.GetPosition(this);
            bool moved = Math.Abs(pos.X - _pressPos.X) + Math.Abs(pos.Y - _pressPos.Y) > 3;
            if (_paintDragging)
            {
                _paintDragging = false;
                _lastPaintedGx = -1;
                _lastPaintedGy = -1;
            }
            else if (!moved)
            {
                // 单击：选格（画笔模式下 = 涂一格）
                int gx, gy;
                if (TryGetCell(pos, out gx, out gy)) RaiseCellClicked(gx, gy);
            }
            _leftDown = false;
            ReleaseMouseCapture();
            e.Handled = true;
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.ChangedButton == MouseButton.Middle || e.ChangedButton == MouseButton.Right)
            {
                _panning = true;
                _pressPos = e.GetPosition(this);
                _lastPos = _pressPos;
                CaptureMouse();
                Cursor = Cursors.ScrollAll;
                e.Handled = true;
            }
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            base.OnMouseUp(e);
            if (_panning && (e.ChangedButton == MouseButton.Middle || e.ChangedButton == MouseButton.Right))
            {
                _panning = false;
                ReleaseMouseCapture();
                Cursor = Cursors.Arrow;
                e.Handled = true;
            }
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            double[] levels = { 0.25, 1.0, 2.0, 4.0 };
            double zoom = NormalizedZoom();
            int idx = 1;
            double best = double.MaxValue;
            for (int i = 0; i < levels.Length; i++)
            {
                double diff = Math.Abs(levels[i] - zoom);
                if (diff < best) { best = diff; idx = i; }
            }
            int ni = idx + (e.Delta > 0 ? 1 : -1);
            if (ni < 0) ni = 0;
            if (ni >= levels.Length) ni = levels.Length - 1;
            if (ni == idx) return;
            ZoomAt(levels[ni], e.GetPosition(this));
            e.Handled = true;
        }

        private void ZoomAt(double newZoom, Point anchor)
        {
            MapLevelData data = Data;
            if (data == null || data.Map == null)
            {
                SetValue(ZoomProperty, newZoom);
                return;
            }
            EnsureViewportSize();
            double oldZoom = NormalizedZoom();
            double wx = _camX + anchor.X / oldZoom;
            double wy = _camY + anchor.Y / oldZoom;
            _camX = (int)Math.Round(wx - anchor.X / newZoom);
            _camY = (int)Math.Round(wy - anchor.Y / newZoom);
            _suppressZoomAnchor = true;
            try { SetValue(ZoomProperty, newZoom); }
            finally { _suppressZoomAnchor = false; }
            ClampCamera();
            RaiseViewChanged();
            InvalidateVisual();
        }

        private void PaintAt(Point pos)
        {
            int gx, gy;
            if (!TryGetCell(pos, out gx, out gy)) return;
            if (gx == _lastPaintedGx && gy == _lastPaintedGy) return;
            _lastPaintedGx = gx;
            _lastPaintedGy = gy;
            RaiseCellClicked(gx, gy);
        }

        private void RaiseHover(Point pos)
        {
            int gx, gy;
            bool onCell = TryGetCell(pos, out gx, out gy);
            if (!onCell)
            {
                gx = -1;
                gy = -1;
            }
            // 绿框跟随鼠标：悬停格变化时重绘（只在边框层重画，见 DrawCellFrames）
            if (gx != _hoverGx || gy != _hoverGy)
            {
                _hoverGx = gx;
                _hoverGy = gy;
                InvalidateVisual();
            }
            var h = HoverCellChanged;
            if (h != null) h(this, new MapCellEventArgs(gx, gy));
        }

        /// <summary>鼠标离开画布：清掉悬停绿框。</summary>
        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverGx != -1 || _hoverGy != -1)
            {
                _hoverGx = -1;
                _hoverGy = -1;
                InvalidateVisual();
            }
            var h = HoverCellChanged;
            if (h != null) h(this, new MapCellEventArgs(-1, -1));
        }

        private void RaiseCellClicked(int gx, int gy)
        {
            var h = CellClicked;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            if (h != null) h(this, new MapCellEventArgs(gx, gy, shift));
        }

        private void RaiseViewChanged()
        {
            var h = ViewChanged;
            if (h != null) h(this, EventArgs.Empty);
        }

        private double NormalizedZoom()
        {
            double z = Zoom;
            return z <= 0 ? 1.0 : z;
        }

        // ---------------------------------------------------------------- 渲染

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            EnsureViewportSize();
            if (_vw <= 0 || _vh <= 0) return;

            MapLevelData data = Data;
            if (data != null && data.Map != null)
            {
                // 页面 Loaded 时可能先来了一次「定位」，但那时还没排版（视口 0×0）；这里补做
                if (_pendingFocusGx >= 0)
                {
                    int pgx = _pendingFocusGx;
                    int pgy = _pendingFocusGy;
                    _pendingFocusGx = -1;
                    _pendingFocusGy = -1;
                    ApplyFocus(pgx, pgy);
                }
                else if (!_renderedOnce)
                {
                    // 第一次拿到真实视口尺寸：无条件居中，避免用 0×0 视口算出的坏相机
                    _renderedOnce = true;
                    _needCenter = true;
                }
                if (_needCenter)
                {
                    _needCenter = false;
                    CenterCamera();
                }
                ClampCamera();
                // 合成结果缓存：只有相机/缩放/数据/网格/视口变化时才重新合成整张地图。
                // 悬停绿框只重画覆盖层（DrawCellFrames），鼠标移动不再触发整图重绘（否则 54×54 图约 23 ms/次）。
                bool sizeChanged = _vw != _cmpVw || _vh != _cmpVh;
                bool needCompose = _composeDirty || sizeChanged
                    || !ReferenceEquals(_cmpData, data)
                    || _cmpCamX != _camX || _cmpCamY != _camY
                    || Math.Abs(_cmpZoom - NormalizedZoom()) > 1e-9
                    || _cmpGrid != ShowGrid;
                if (needCompose)
                {
                    ComposeMap(data);
                    if (ShowGrid && NormalizedZoom() >= 1.0) DrawGrid(data);
                    DrawUnits(data);
                    _cmpData = data;
                    _cmpCamX = _camX;
                    _cmpCamY = _camY;
                    _cmpZoom = NormalizedZoom();
                    _cmpGrid = ShowGrid;
                    _cmpVw = _vw;
                    _cmpVh = _vh;
                    _composeDirty = false;
                    _bmp.WritePixels(new Int32Rect(0, 0, _vw, _vh), _buf, _vw * 4, 0);
                }
            }
            else
            {
                FillBuffer(0x12, 0x14, 0x18);
                _bmp.WritePixels(new Int32Rect(0, 0, _vw, _vh), _buf, _vw * 4, 0);
                _cmpData = null;
                _composeDirty = false;
            }

            dc.DrawImage(_bmp, new Rect(0, 0, _vw, _vh));

            // 高亮框画在合成图之上：**只有菱形边框**（绿=鼠标悬停格，红=选中布阵记录格），
            // 边框内部不填色，仍然显示地图格内容。
            DrawCellFrames(dc);
        }

        private void EnsureViewportSize()
        {
            int vw = (int)Math.Ceiling(ActualWidth);
            int vh = (int)Math.Ceiling(ActualHeight);
            if (vw < 1) vw = 1;
            if (vh < 1) vh = 1;
            if (vw == _vw && vh == _vh && _bmp != null) return;

            _vw = vw;
            _vh = vh;
            _buf = new byte[vw * vh * 4];
            _bmp = new WriteableBitmap(vw, vh, 96, 96, PixelFormats.Bgra32, null);
        }

        private void CenterCamera()
        {
            MapLevelData data = Data;
            if (data == null || data.Map == null) return;
            double zoom = NormalizedZoom();
            double contentW = (data.Map.W + data.Map.H) * (double)MapLevelData.StepX;
            double contentH = (data.Map.W + data.Map.H) * (double)MapLevelData.StepY + MapLevelData.StepX;
            _camX = (int)Math.Round((contentW - _vw / zoom) / 2.0);
            _camY = (int)Math.Round((contentH - _vh / zoom) / 2.0);
            ClampCamera();
            RaiseViewChanged();
        }

        private void ClampCamera()
        {
            MapLevelData data = Data;
            if (data == null || data.Map == null) return;
            double zoom = NormalizedZoom();
            double viewW = _vw / zoom;
            double viewH = _vh / zoom;

            // 内容包围盒（世界像素）：最左图块左边 = 46-45 = 1；最下图块底下 = (w+h-2)*23 + 23
            double minX = 1;
            double maxX = (data.Map.W + data.Map.H - 1) * (double)MapLevelData.StepX + MapLevelData.StepX / 2.0;
            double minY = -(double)MapLevelData.StepY;
            double maxY = (data.Map.W + data.Map.H - 1) * (double)MapLevelData.StepY + MapLevelData.StepY;
            const double pad = 100;

            if (maxX - minX + 2 * pad <= viewW)
            {
                _camX = (int)Math.Round((minX + maxX) / 2.0 - viewW / 2.0);
            }
            else
            {
                double lo = minX + pad - viewW;
                double hi = maxX - pad;
                if (_camX < lo) _camX = (int)Math.Round(lo);
                if (_camX > hi) _camX = (int)Math.Round(hi);
            }

            if (maxY - minY + 2 * pad <= viewH)
            {
                _camY = (int)Math.Round((minY + maxY) / 2.0 - viewH / 2.0);
            }
            else
            {
                double lo = minY + pad - viewH;
                double hi = maxY - pad;
                if (_camY < lo) _camY = (int)Math.Round(lo);
                if (_camY > hi) _camY = (int)Math.Round(hi);
            }
        }

        private void FillBuffer(byte r, byte g, byte b)
        {
            if (_buf == null) return;
            for (int i = 0; i < _buf.Length; i += 4)
            {
                _buf[i + 0] = b;
                _buf[i + 1] = g;
                _buf[i + 2] = r;
                _buf[i + 3] = 0xFF;
            }
        }

        /// <summary>合成一帧：地面全部 → 上层按格层链 → （单位在 <see cref="DrawUnits"/> 里单独画）。</summary>
        private void ComposeMap(MapLevelData data)
        {
            FillBuffer(0x12, 0x14, 0x18);

            int w = data.Map.W;
            int h = data.Map.H;
            double zoom = NormalizedZoom();
            double cullX = 300 * zoom;
            double cullTop = 620 * zoom;
            double cullBottom = 240 * zoom;

            for (int gy = 0; gy < h; gy++)
            {
                for (int gx = 0; gx < w; gx++)
                {
                    int px = (h - gy + gx) * MapLevelData.StepX;
                    int py = (gx + gy) * MapLevelData.StepY;
                    double sx = (px - _camX) * zoom;
                    double sy = (py - _camY) * zoom;
                    if (sx < -cullX || sx > _vw + cullX) continue;
                    if (sy < -cullTop || sy > _vh + cullBottom) continue;

                    int tile = data.Map.Tile(gx, gy);
                    if (tile > 0)
                    {
                        GrpTile gt = data.GetGroundTile(tile);
                        if (gt != null) Blit(gt, px, py, 0);
                        else DrawColorDiamond(px, py, tile);   // 缺 GROUND.GRP / 解码失败：颜色菱形降级
                    }

                    int layers = data.LayerCount(gx, gy);
                    for (int k = 0; k < layers; k++)
                    {
                        int lt = data.LayerTileId(gx, gy, k);
                        if (lt <= 0) continue;
                        GrpTile ut = data.GetUpperTile(lt);
                        if (ut == null) continue;
                        Blit(ut, px, py, data.LayerZ(gx, gy, k));
                    }
                }
            }
        }

        /// <summary>
        /// 缺 GROUND.GRP（或图块解码失败）时的降级：按 tileId 生成颜色的实心菱形，
        /// 保证「地图结构 / tileId 分布」仍然可见（对应旧界面的「找不到 Data\GROUND.GRP 时退化为颜色网格」）。
        /// </summary>
        private void DrawColorDiamond(int pointWorldX, int pointWorldY, int tileId)
        {
            double zoom = NormalizedZoom();
            int cx = (int)Math.Round((pointWorldX - _camX) * zoom);
            int cy = (int)Math.Round((pointWorldY - _camY) * zoom);
            int rx = (int)Math.Round(MapLevelData.StepX * zoom);
            int ry = (int)Math.Round(MapLevelData.StepY * zoom);
            if (cx + rx < 0 || cx - rx > _vw || cy + ry < 0 || cy - ry > _vh) return;

            byte r = (byte)(64 + ((tileId * 37) & 0x7F));
            byte g = (byte)(64 + ((tileId * 91) & 0x7F));
            byte b = (byte)(64 + ((tileId * 17) & 0x7F));
            for (int dy = -ry; dy <= ry; dy++)
            {
                int y = cy + dy;
                if (y < 0 || y >= _vh) continue;
                // 菱形半宽 = rx * (1 - |dy|/ry)
                int half = (int)(rx * (1.0 - Math.Abs(dy) / (double)ry));
                int x0 = Math.Max(0, cx - half);
                int x1 = Math.Min(_vw - 1, cx + half);
                int row = y * _vw * 4;
                for (int x = x0; x <= x1; x++)
                {
                    int o = row + x * 4;
                    _buf[o + 0] = b;
                    _buf[o + 1] = g;
                    _buf[o + 2] = r;
                }
            }
        }

        /// <summary>把一个图块/精灵按「锚点 + z」贴到视口缓冲里（最近邻整数倍放大 / 25% 抽样）。</summary>
        private void Blit(GrpTile t, int pointWorldX, int pointWorldY, int z)
        {
            if (t == null || t.Px == null || t.W <= 0 || t.H <= 0) return;
            double zoom = NormalizedZoom();
            int x0 = (int)Math.Round((pointWorldX - t.Ax - _camX) * zoom);
            int y0 = (int)Math.Round((pointWorldY - t.Ay - z - _camY) * zoom);
            byte[] pal = Data != null ? Data.PaletteBgra : null;
            if (pal == null || pal.Length < 1024) return;

            if (zoom >= 1.0 - 1e-6)
            {
                int s = (int)Math.Round(zoom);
                int shift = s <= 1 ? 0 : (s == 2 ? 1 : 2);
                int dw = t.W * s;
                int dh = t.H * s;
                int minDx = Math.Max(0, -x0);
                int maxDx = Math.Min(dw, _vw - x0);
                int minDy = Math.Max(0, -y0);
                int maxDy = Math.Min(dh, _vh - y0);
                if (minDx >= maxDx || minDy >= maxDy) return;

                byte[] px = t.Px;
                int tw = t.W;
                for (int dy = minDy; dy < maxDy; dy++)
                {
                    int rowOut = ((y0 + dy) * _vw) * 4;
                    int rowSrc = (dy >> shift) * tw;
                    for (int dx = minDx; dx < maxDx; dx++)
                    {
                        byte c = px[rowSrc + (dx >> shift)];
                        if (c == 0) continue;
                        int o = rowOut + (x0 + dx) * 4;
                        int p = c * 4;
                        _buf[o + 0] = pal[p + 0];
                        _buf[o + 1] = pal[p + 1];
                        _buf[o + 2] = pal[p + 2];
                        // alpha 保持 0xFF（背景不透明）
                    }
                }
                return;
            }

            // 25% 概览：每 4 像素抽样 1 次
            const int step = 4;
            int dww = (t.W + step - 1) / step;
            int dhh = (t.H + step - 1) / step;
            int mMinDx = Math.Max(0, -x0);
            int mMaxDx = Math.Min(dww, _vw - x0);
            int mMinDy = Math.Max(0, -y0);
            int mMaxDy = Math.Min(dhh, _vh - y0);
            if (mMinDx >= mMaxDx || mMinDy >= mMaxDy) return;

            byte[] pxs = t.Px;
            for (int dy = mMinDy; dy < mMaxDy; dy++)
            {
                int sy = dy * step;
                if (sy >= t.H) continue;
                int rowOut = ((y0 + dy) * _vw) * 4;
                int rowSrc = sy * t.W;
                for (int dx = mMinDx; dx < mMaxDx; dx++)
                {
                    int sx = dx * step;
                    if (sx >= t.W) continue;
                    byte c = pxs[rowSrc + sx];
                    if (c == 0) continue;
                    int o = rowOut + (x0 + dx) * 4;
                    int p = c * 4;
                    _buf[o + 0] = pal[p + 0];
                    _buf[o + 1] = pal[p + 1];
                    _buf[o + 2] = pal[p + 2];
                }
            }
        }

        /// <summary>
        /// 网格线：每格画「左顶点→上顶点→右顶点」两条边（菱形网格里每条边恰好是某一格的上边，不会重复画）。
        /// </summary>
        private void DrawGrid(MapLevelData data)
        {
            int w = data.Map.W;
            int h = data.Map.H;
            double zoom = NormalizedZoom();
            double hx = MapLevelData.StepX * zoom;
            double hy = MapLevelData.StepY * zoom;

            for (int gy = 0; gy < h; gy++)
            {
                for (int gx = 0; gx < w; gx++)
                {
                    double sx = ((h - gy + gx) * MapLevelData.StepX - _camX) * zoom;
                    double sy = ((gx + gy) * MapLevelData.StepY - _camY) * zoom;
                    if (sx < -hx || sx > _vw + hx) continue;
                    if (sy < -hy || sy > _vh + hy) continue;

                    int cx = (int)Math.Round(sx);
                    int cy = (int)Math.Round(sy);
                    int ry = (int)Math.Round(hy);
                    int rx = (int)Math.Round(hx);
                    DrawLine(cx, cy - ry, cx - rx, cy, 0x9A, 0xB4, 0xD2, 64);
                    DrawLine(cx, cy - ry, cx + rx, cy, 0x9A, 0xB4, 0xD2, 64);
                }
            }
        }

        /// <summary>悬停格绿框 / 选中布阵记录格红框 / 矩形选择蓝框的画笔（只画边框、不填充）。</summary>
        private static readonly Pen HoverFramePen = MakeFramePen(Color.FromRgb(0x5C, 0xE8, 0x7A));
        private static readonly Pen SelectedFramePen = MakeFramePen(Color.FromRgb(0xFF, 0x52, 0x52));
        private static readonly Pen RectFramePen = MakeFrameThinPen(Color.FromRgb(0x4E, 0xA1, 0xFF));

        private static Pen MakeFramePen(Color color)
        {
            var pen = new Pen(new SolidColorBrush(color), 2.0);
            pen.Freeze();
            return pen;
        }

        private static Pen MakeFrameThinPen(Color color)
        {
            var pen = new Pen(new SolidColorBrush(color), 1.4);
            pen.Freeze();
            return pen;
        }

        /// <summary>
        /// 在合成图之上画高亮框（**只有菱形边框**，内部透明、保留地图格内容）：
        /// <list type="bullet">
        ///   <item>绿框 = 鼠标当前悬停格（真正的“光标”，跟着鼠标走）；</item>
        ///   <item>红框 = 选中布阵记录所在格；没有选中记录时 = 当前格；有矩形选择时 = 矩形起点格；</item>
        ///   <item>蓝框 = 矩形多选区域内的每一格（Shift+点击定义，用于批量新增/删除/设置图块）。</item>
        /// </list>
        /// </summary>
        private void DrawCellFrames(DrawingContext dc)
        {
            MapLevelData data = Data;
            if (data == null || data.Map == null || _bmp == null) return;
            int h = data.Map.H;
            int w = data.Map.W;
            double zoom = NormalizedZoom();

            int rx0 = RectX0, ry0 = RectY0, rx1 = RectX1, ry1 = RectY1;
            bool hasRect = rx0 >= 0 && ry0 >= 0 && rx1 >= 0 && ry1 >= 0
                           && rx0 <= rx1 && ry0 <= ry1 && rx0 < w && ry0 < h;

            if (hasRect)
            {
                for (int gy2 = ry0; gy2 <= ry1 && gy2 < h; gy2++)
                    for (int gx2 = rx0; gx2 <= rx1 && gx2 < w; gx2++)
                        DrawCellFrame(dc, gx2, gy2, h, zoom, RectFramePen);
                DrawCellFrame(dc, rx0, ry0, h, zoom, SelectedFramePen);
            }
            else
            {
                // 红框：有选中布阵记录 → 该记录所在格；没有选中记录 → 当前格（点空白格选中的「待新增」位置）
                int sel = SelectedUnit;
                bool drewRed = false;
                if (sel >= 0 && data.Act != null && sel < data.Act.Count)
                {
                    int ux = data.Act.Get(sel, ActFields.X, 2);
                    int uy = data.Act.Get(sel, ActFields.Y, 2);
                    if (ux >= 0 && uy >= 0 && ux < w && uy < h)
                    {
                        DrawCellFrame(dc, ux, uy, h, zoom, SelectedFramePen);
                        drewRed = true;
                    }
                }
                if (!drewRed)
                {
                    int cx0 = CurrentX, cy0 = CurrentY;
                    if (cx0 >= 0 && cy0 >= 0 && cx0 < w && cy0 < h)
                        DrawCellFrame(dc, cx0, cy0, h, zoom, SelectedFramePen);
                }
            }

            if (_hoverGx >= 0 && _hoverGy >= 0 && _hoverGx < w && _hoverGy < h)
                DrawCellFrame(dc, _hoverGx, _hoverGy, h, zoom, HoverFramePen);
        }

        /// <summary>画一个格子的菱形边框（四边线，不填色）。</summary>
        private void DrawCellFrame(DrawingContext dc, int gx, int gy, int h, double zoom, Pen pen)
        {
            double cx = ((h - gy + gx) * MapLevelData.StepX - _camX) * zoom;
            double cy = ((gx + gy) * MapLevelData.StepY - _camY) * zoom;
            double rx = MapLevelData.StepX * zoom;
            double ry = MapLevelData.StepY * zoom;
            var top = new Point(cx, cy - ry);
            var right = new Point(cx + rx, cy);
            var bottom = new Point(cx, cy + ry);
            var left = new Point(cx - rx, cy);
            dc.DrawLine(pen, top, right);
            dc.DrawLine(pen, right, bottom);
            dc.DrawLine(pen, bottom, left);
            dc.DrawLine(pen, left, top);
        }

        /// <summary>画一个格子的菱形轮廓（缺 GRID.GRP 时的降级）。</summary>
        private void DrawDiamondOutline(int pointWorldX, int pointWorldY, byte r, byte g, byte b)
        {
            double zoom = NormalizedZoom();
            int cx = (int)Math.Round((pointWorldX - _camX) * zoom);
            int cy = (int)Math.Round((pointWorldY - _camY) * zoom);
            int rx = (int)Math.Round(MapLevelData.StepX * zoom);
            int ry = (int)Math.Round(MapLevelData.StepY * zoom);
            DrawLine(cx, cy - ry, cx + rx, cy, r, g, b, 255);
            DrawLine(cx + rx, cy, cx, cy + ry, r, g, b, 255);
            DrawLine(cx, cy + ry, cx - rx, cy, r, g, b, 255);
            DrawLine(cx - rx, cy, cx, cy - ry, r, g, b, 255);
        }

        /// <summary>
        /// 布阵单位：按 (x+y) 升序绘制（近处的后画，盖住远处），站立帧来自 MAN.LIB；
        /// MAN.LIB 不可用 / 类型解码失败时退化为队别色块（蓝=我方 黄=中立 红=敌方 灰=特殊）。
        /// </summary>
        private void DrawUnits(MapLevelData data)
        {
            ShAct act = data.Act;
            if (act == null || act.Count <= 0) return;
            int n = act.Count;
            int w = data.Map.W;
            int h = data.Map.H;

            if (_unitOrder == null || _unitOrder.Length < n) _unitOrder = new int[n];
            for (int i = 0; i < n; i++) _unitOrder[i] = i;

            // 插入排序：键 = X+Y（同键保持原序）
            for (int i = 1; i < n; i++)
            {
                int cur = _unitOrder[i];
                int key = act.Get(cur, ActFields.X, 2) + act.Get(cur, ActFields.Y, 2);
                int j = i - 1;
                while (j >= 0)
                {
                    int prev = _unitOrder[j];
                    int pk = act.Get(prev, ActFields.X, 2) + act.Get(prev, ActFields.Y, 2);
                    if (pk <= key) break;
                    _unitOrder[j + 1] = prev;
                    j--;
                }
                _unitOrder[j + 1] = cur;
            }

            int cells = w * h;
            if (_dupSeen == null || _dupSeen.Length < cells) _dupSeen = new int[cells];
            else Array.Clear(_dupSeen, 0, cells);

            int selected = SelectedUnit;
            for (int i = 0; i < n; i++)
            {
                int idx = _unitOrder[i];
                int gx = act.Get(idx, ActFields.X, 2);
                int gy = act.Get(idx, ActFields.Y, 2);
                if (gx < 0 || gy < 0 || gx >= w || gy >= h) continue;

                int team = act.Get(idx, ActFields.Team, 1);
                int type = act.Get(idx, ActFields.Type, 2);
                int cellKey = gy * w + gx;
                int dup = _dupSeen[cellKey]++;
                int ox = dup > 0 ? (dup % 4) * 8 : 0;
                int oy = dup > 0 ? (dup % 4) * 5 : 0;

                int px = (h - gy + gx) * MapLevelData.StepX + ox;
                int py = (gx + gy) * MapLevelData.StepY + oy;

                if (team == 4)
                {
                    // 特殊对象（原版不按单位精灵画）：画灰框小方块，让编辑器能看到
                    DrawSpecialMarker(px, py);
                    continue;
                }

                GrpTile sprite = data.GetUnitSprite(type);
                if (sprite != null) Blit(sprite, px, py, 0);
                else DrawTeamBlock(px, py, team);
            }
        }

        /// <summary>队别色块（7×7）：蓝=我方 黄=中立 红=敌方 灰=其它。</summary>
        private void DrawTeamBlock(int pointWorldX, int pointWorldY, int team)
        {
            byte r, g, b;
            if (team == 0) { r = 0x3C; g = 0x78; b = 0xFF; }
            else if (team == 2) { r = 0xFF; g = 0x50; b = 0x50; }
            else if (team == 1) { r = 0xFF; g = 0xDC; b = 0x3C; }
            else { r = 0x9B; g = 0xA0; b = 0xA8; }

            double zoom = NormalizedZoom();
            int cx = (int)Math.Round((pointWorldX - _camX) * zoom);
            int cy = (int)Math.Round((pointWorldY - _camY) * zoom);
            int half = 4;
            for (int y = cy - half; y <= cy + half; y++)
            {
                if (y < 0 || y >= _vh) continue;
                int row = y * _vw * 4;
                for (int x = cx - half; x <= cx + half; x++)
                {
                    if (x < 0 || x >= _vw) continue;
                    int o = row + x * 4;
                    _buf[o + 0] = b; _buf[o + 1] = g; _buf[o + 2] = r;
                }
            }
        }

        /// <summary>特殊对象标记（team==4）：灰色空心小方框。</summary>
        private void DrawSpecialMarker(int pointWorldX, int pointWorldY)
        {
            double zoom = NormalizedZoom();
            int cx = (int)Math.Round((pointWorldX - _camX) * zoom);
            int cy = (int)Math.Round((pointWorldY - _camY) * zoom);
            DrawLine(cx - 3, cy - 3, cx + 3, cy - 3, 0xB0, 0xB4, 0xBC, 220);
            DrawLine(cx + 3, cy - 3, cx + 3, cy + 3, 0xB0, 0xB4, 0xBC, 220);
            DrawLine(cx + 3, cy + 3, cx - 3, cy + 3, 0xB0, 0xB4, 0xBC, 220);
            DrawLine(cx - 3, cy + 3, cx - 3, cy - 3, 0xB0, 0xB4, 0xBC, 220);
        }

        /// <summary>Bresenham 直线 + alpha 混合（写视口缓冲）。</summary>
        private void DrawLine(int x0, int y0, int x1, int y1, byte r, byte g, byte b, int alpha)
        {
            if (alpha <= 0) return;
            int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
            int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
            int err = dx + dy;
            int guard = 0;
            int guardMax = dx - dy + 8;
            while (true)
            {
                if (x0 >= 0 && y0 >= 0 && x0 < _vw && y0 < _vh)
                {
                    int o = (y0 * _vw + x0) * 4;
                    if (alpha >= 255)
                    {
                        _buf[o + 0] = b; _buf[o + 1] = g; _buf[o + 2] = r;
                    }
                    else
                    {
                        int ia = 255 - alpha;
                        _buf[o + 0] = (byte)((_buf[o + 0] * ia + b * alpha) / 255);
                        _buf[o + 1] = (byte)((_buf[o + 1] * ia + g * alpha) / 255);
                        _buf[o + 2] = (byte)((_buf[o + 2] * ia + r * alpha) / 255);
                    }
                }
                if (x0 == x1 && y0 == y1) break;
                if (++guard > guardMax + 16) break;
                int e2 = 2 * err;
                if (e2 >= dy) { err += dy; x0 += sx; }
                if (e2 <= dx) { err += dx; y0 += sy; }
            }
        }
    }

    /// <summary>画布格事件参数（gx/gy = -1 表示离开地图）。</summary>
    public sealed class MapCellEventArgs : EventArgs
    {
        /// <summary>构造（无修饰键）。</summary>
        public MapCellEventArgs(int gx, int gy) : this(gx, gy, false)
        {
        }

        /// <summary>构造。</summary>
        public MapCellEventArgs(int gx, int gy, bool shift)
        {
            Gx = gx;
            Gy = gy;
            Shift = shift;
        }

        /// <summary>格 X。</summary>
        public int Gx { get; private set; }

        /// <summary>格 Y。</summary>
        public int Gy { get; private set; }

        /// <summary>点击时是否按住 Shift（用于矩形多选）。</summary>
        public bool Shift { get; private set; }
    }
}