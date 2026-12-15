using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ShuiHuEdit.App.ViewModels.Map;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.Views
{
    /// <summary>
    /// PAB 当前段 N1 的“剧情播放”预览：
    /// 地图当背景（MapCanvas，原版 640×480 坐标系），按主流记录顺序显示 0x0C 焦点 + 0x0D 对白；
    /// 自动 2.5s/句，也可空格/回车/点击逐句。条件不参与求值，BGM/SE 不播放（MVP 边界）。
    /// </summary>
    public partial class PabPreviewWindow : Window
    {
        private sealed class PreviewLine
        {
            public string Speaker;
            public string Text;
            public int RecordIndex;
        }

        private readonly ShPab _pab;
        private readonly string _pabPath;
        private readonly int _segmentIndex;
        private readonly List<PreviewLine> _lines = new List<PreviewLine>();
        private readonly DispatcherTimer _timer;

        private MapLevelData _map;
        private int _lineIndex;
        private bool _playing;

        public PabPreviewWindow(ShPab pab, string pabPath, int segmentIndex)
        {
            if (pab == null) throw new ArgumentNullException(nameof(pab));
            _pab = pab;
            _pabPath = pabPath;
            _segmentIndex = segmentIndex;

            InitializeComponent();
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            _timer.Tick += Timer_Tick;
            Loaded += PabPreviewWindow_Loaded;
            Closed += delegate { _timer.Stop(); };
        }

        private void PabPreviewWindow_Loaded(object sender, RoutedEventArgs e)
        {
            LoadMap();
            BuildLines();
        }

        private void LoadMap()
        {
            try
            {
                string mapDir = Path.GetDirectoryName(_pabPath);
                string gameDir = mapDir == null ? null : Path.GetDirectoryName(mapDir);
                string mapName = Path.GetFileNameWithoutExtension(_pabPath);
                if (string.IsNullOrEmpty(gameDir)) return;

                string error;
                if (MapLevelData.Load(gameDir, mapName, out _map, out error) != 0 || _map == null)
                {
                    StatusText.Text = "地图背景不可用：" + (error ?? "未知原因") + "（对白仍可预览）";
                    MapView.Visibility = Visibility.Collapsed;
                    return;
                }

                MapView.Data = _map;
                MapView.ShowGrid = false;
                MapView.Zoom = 1.0;
                MapView.UpdateLayout();
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    MapView.CenterView();
                }), DispatcherPriority.Loaded);
            }
            catch (Exception ex)
            {
                StatusText.Text = "地图背景读取失败：" + ex.Message + "（对白仍可预览）";
                MapView.Visibility = Visibility.Collapsed;
            }
        }

        private void BuildLines()
        {
            _lines.Clear();
            if (_pab == null || _pab.Segments == null || _segmentIndex < 0 || _segmentIndex >= _pab.Segments.Count)
            {
                ShowNoLines("段下标无效。");
                return;
            }

            ShPabSegment seg = _pab.Segments[_segmentIndex];
            uint focus = 0xFFFFFFFF;
            foreach (ShPabRecord rec in seg.Main)
            {
                if (rec.Type == 0x0C)
                {
                    if (rec.Payload != null && rec.Payload.Length >= 4)
                        focus = ByteUtil.U32(rec.Payload, 0);
                    else
                        focus = 0xFFFFFFFF;
                }
                else if (rec.Type == 0x0D)
                {
                    _lines.Add(new PreviewLine
                    {
                        Speaker = DescribeFocus(focus),
                        Text = rec.Text,
                        RecordIndex = rec.Index
                    });
                }
            }

            HeaderInfoText.Text = "PAB " + Path.GetFileName(_pabPath) + " · 段 " + seg.Index +
                                  " · N1=" + seg.N1 + " · " + _lines.Count + " 句对白";
            if (_lines.Count == 0)
            {
                ShowNoLines("本段 N1 没有 0x0D 对白，只有状态/演出/条件脚本，无法播放剧情。");
                return;
            }

            EmptyBox.Visibility = Visibility.Collapsed;
            PlayBtn.IsEnabled = true;
            ShowLine(0);
            StatusText.Text = "就绪：点「播放」自动翻页，或空格/回车/点击逐句。条件不参与预览。";
        }

        private void ShowNoLines(string message)
        {
            EmptyText.Text = message;
            EmptyBox.Visibility = Visibility.Visible;
            PlayBtn.IsEnabled = false;
            SpeakerText.Text = "预览";
            DialogueText.Text = message;
            HintText.Text = "当前段没有可播放的对白。";
            StatusText.Text = message;
        }

        private string DescribeFocus(uint id)
        {
            if (id == 0xFFFFFFFF) return "旁白";
            if (id >= 1000)
            {
                int idx = (int)(id - 1000);
                try
                {
                    if (_map != null && _map.Act != null && idx >= 0 && idx < _map.Act.Count)
                    {
                        int type = _map.Act.Get(idx, ActFields.Type, 2);
                        if (type >= 0) return NamesData.CharName(type) + "（单位 #" + idx + "）";
                    }
                }
                catch (Exception) { /* 未加载 ACT 时退回编号 */ }
                return "单位 #" + idx;
            }
            return NamesData.CharName((int)id);
        }

        private void ShowLine(int index)
        {
            if (_lines.Count == 0) return;
            if (index < 0) index = 0;
            if (index >= _lines.Count) index = _lines.Count - 1;
            _lineIndex = index;
            PreviewLine line = _lines[index];
            SpeakerText.Text = string.IsNullOrEmpty(line.Speaker) ? "旁白" : line.Speaker;
            DialogueText.Text = line.Text;
            StatusText.Text = "第 " + (index + 1) + " / " + _lines.Count + " 句 · N1 记录 #" +
                              line.RecordIndex + " · 条件不参与预览";
            if (!_playing) PlayBtn.Content = "▶ 播放";
        }

        private void Next()
        {
            if (_lines.Count == 0) return;
            if (_lineIndex >= _lines.Count - 1)
            {
                Pause();
                StatusText.Text = "预览结束（第 " + _lines.Count + " / " + _lines.Count + " 句）。";
                return;
            }
            ShowLine(_lineIndex + 1);
        }

        private void Prev()
        {
            if (_lines.Count == 0) return;
            if (_lineIndex <= 0) return;
            ShowLine(_lineIndex - 1);
        }

        private void Play_Click(object sender, RoutedEventArgs e)
        {
            if (_lines.Count == 0) return;
            if (_playing)
            {
                Pause();
                return;
            }
            if (_lineIndex >= _lines.Count - 1) ShowLine(0);
            _playing = true;
            PlayBtn.Content = "⏸ 暂停";
            StatusText.Text = "播放中：自动 2.5 秒/句；点击「暂停」停止。";
            _timer.Start();
        }

        private void Pause()
        {
            _playing = false;
            _timer.Stop();
            PlayBtn.Content = "▶ 播放";
        }

        private void Prev_Click(object sender, RoutedEventArgs e)
        {
            Pause();
            Prev();
        }

        private void Next_Click(object sender, RoutedEventArgs e)
        {
            Pause();
            Next();
        }

        private void Timer_Tick(object sender, EventArgs e)
        {
            if (!_playing) return;
            if (_lineIndex >= _lines.Count - 1)
            {
                Pause();
                StatusText.Text = "预览结束（第 " + _lines.Count + " / " + _lines.Count + " 句）。";
                return;
            }
            ShowLine(_lineIndex + 1);
        }

        private void GameSurface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_lines.Count == 0) return;
            Pause();
            Next();
            e.Handled = true;
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Space || e.Key == Key.Enter || e.Key == Key.Right || e.Key == Key.PageDown)
            {
                Pause();
                Next();
                e.Handled = true;
            }
            else if (e.Key == Key.Left || e.Key == Key.PageUp)
            {
                Pause();
                Prev();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
