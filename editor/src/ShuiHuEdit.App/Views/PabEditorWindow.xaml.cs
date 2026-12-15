using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Dlg = ShuiHuEdit.App.Views.Dialogs.Dialogs;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.Views
{
    /// <summary>
    /// PAB 脚本编辑器（从「关卡编辑」工具栏打开）。
    ///
    /// <para>编辑范围：文件头 A/B/C、段内主流/副流记录的 payload。条件字节码只读展示；
    /// 段头中未解字段原样保留。记录长度/文件长度按 PAB 结构重建；文本按 Big5(cp950) 写回。</para>
    ///
    /// <para>安全：保存前用 <see cref="Dialogs.ConfirmWrite"/> 列变更清单；<see cref="ShPab.Write"/>
    /// 负责同目录 .bak 备份 + 原子写 + 重读校验。</para>
    /// </summary>
    public partial class PabEditorWindow : Window
    {
        private readonly string _path;
        private ShPab _pab;
        private byte[] _original;
        private readonly List<string> _changes = new List<string>();
        private bool _suppressSelection;
        private bool _loadFailed;
        private string _loadError;

        /// <summary>本次会话是否至少成功写盘一次。</summary>
        public bool Saved { get; private set; }

        public PabEditorWindow(string pabPath)
        {
            _path = pabPath;
            InitializeComponent();
            Loaded += PabEditorWindow_Loaded;
            Closing += PabEditorWindow_Closing;
            FileText.Text = pabPath;
        }

        private void PabEditorWindow_Loaded(object sender, RoutedEventArgs e)
        {
            LoadPab();
        }

        private void LoadPab()
        {
            int rc = ShPab.Load(_path, out _pab);
            if (rc != 0 || _pab == null)
            {
                _loadFailed = true;
                _loadError = "无法解析 PAB（返回码 " + rc + "）。请确认文件是原版 Map\\*.PAB：" + _path;
                MessageBox.Show(_loadError, "PAB 脚本编辑", MessageBoxButton.OK, MessageBoxImage.Warning);
                Close();
                return;
            }

            _original = File.ReadAllBytes(_path);
            _changes.Clear();
            HeaderABox.Text = _pab.A.ToString();
            HeaderBBox.Text = _pab.B.ToString();
            HeaderCBox.Text = _pab.C.ToString();
            SegmentList.ItemsSource = null;
            SegmentList.ItemsSource = _pab.Segments;
            SegmentCountText.Text = _pab.Segments.Count + " 段 · 文件 " + _pab.FileSize + " B";
            if (!string.IsNullOrEmpty(_pab.Warning))
                WarningText.Text = "结构告警：" + _pab.Warning;
            else
                WarningText.Text = "原版 PAB：A=剧情/旁白编号，B=下一关槽号，C=剧情关标志。";
            StatusText.Text = "已载入 " + Path.GetFileName(_path) + "。修改记录 payload 后点「应用」，再点「保存到 PAB」。";
            Title = "PAB 脚本编辑 — " + Path.GetFileName(_path);

            if (_pab.Segments.Count > 0)
                SegmentList.SelectedIndex = 0;
            else
                ShowRecord(null);
        }

        // ---------------------------------------------------------------- 选择联动

        private void SegmentList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSelection) return;
            ShPabSegment seg = SegmentList.SelectedItem as ShPabSegment;
            ShPabRecord selected = null;
            _suppressSelection = true;
            try
            {
                if (seg == null)
                {
                    MainGrid.ItemsSource = null;
                    SubGrid.ItemsSource = null;
                    ConditionBox.Text = string.Empty;
                    SegmentInfoText.Text = "未选择段";
                    return;
                }

                MainGrid.ItemsSource = seg.Main;
                SubGrid.ItemsSource = seg.Sub;
                SegmentInfoText.Text = "段 " + seg.Index + " · " + seg.Length + " B · N1=" + seg.N1 + " / N2=" + seg.N2;
                ConditionBox.Text = seg.ConditionHex;
                if (seg.Main.Count > 0)
                {
                    MainGrid.SelectedIndex = 0;
                    selected = seg.Main[0];
                }
                else if (seg.Sub.Count > 0)
                {
                    SubGrid.SelectedIndex = 0;
                    selected = seg.Sub[0];
                }
            }
            finally
            {
                _suppressSelection = false;
            }
            ShowRecord(selected);
        }

        private void RecordGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSelection) return;
            var grid = sender as DataGrid;
            if (grid == null) return;
            _suppressSelection = true;
            try
            {
                if (ReferenceEquals(grid, MainGrid)) SubGrid.SelectedItem = null;
                else MainGrid.SelectedItem = null;
                ShowRecord(grid.SelectedItem as ShPabRecord);
            }
            finally
            {
                _suppressSelection = false;
            }
        }

        private void ShowRecord(ShPabRecord rec)
        {
            if (rec == null)
            {
                RecordInfoText.Text = "未选择记录";
                TextEditor.Text = string.Empty;
                TextEditor.IsEnabled = false;
                ApplyTextBtn.IsEnabled = false;
                HexEditor.Text = string.Empty;
                ApplyHexBtn.IsEnabled = false;
                PayloadStatusText.Text = string.Empty;
                return;
            }

            RecordInfoText.Text = "#" + rec.Index + "  " + rec.TypeName +
                                  "  type=0x" + rec.Type.ToString("X2") +
                                  "  arg=" + rec.Arg +
                                  "  payload=" + rec.Length + " B";
            bool isText = rec.IsText;
            TextEditor.IsEnabled = isText;
            ApplyTextBtn.IsEnabled = isText;
            TextEditor.Text = isText ? rec.Text : string.Empty;
            HexEditor.Text = ToHex(rec.Payload);
            ApplyHexBtn.IsEnabled = true;
            PayloadStatusText.Text = isText ? "文本记录：可改文本；也可直接改十六进制。" : "非文本记录：请改十六进制 payload。";
        }

        // ---------------------------------------------------------------- 应用

        private void ApplyText_Click(object sender, RoutedEventArgs e)
        {
            ShPabRecord rec = CurrentRecord();
            if (rec == null || !rec.IsText) return;
            try
            {
                string text = NormalizeNewlines(TextEditor.Text ?? string.Empty);
                _pab.SetText(rec, text);
                _changes.Add("seg " + rec.SegmentIndex + " · " + rec.TypeName + " #" + rec.Index +
                             " 文本 → " + text.Length + " 字");
                HexEditor.Text = ToHex(rec.Payload);
                RefreshGrids();
                PayloadStatusText.Text = "已应用到内存（尚未写盘）。";
                StatusText.Text = "已应用文本修改；点「保存到 PAB」写盘。";
            }
            catch (Exception ex)
            {
                MessageBox.Show("文本应用失败：" + ex.Message, "PAB 脚本编辑",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void ApplyHex_Click(object sender, RoutedEventArgs e)
        {
            ShPabRecord rec = CurrentRecord();
            if (rec == null) return;
            byte[] payload;
            string error;
            if (!TryParseHex(HexEditor.Text, out payload, out error))
            {
                MessageBox.Show("十六进制解析失败：" + error, "PAB 脚本编辑",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            try
            {
                _pab.SetPayload(rec, payload);
                _changes.Add("seg " + rec.SegmentIndex + " · " + rec.TypeName + " #" + rec.Index +
                             " payload → " + payload.Length + " B");
                if (rec.IsText) TextEditor.Text = rec.Text;
                RefreshGrids();
                PayloadStatusText.Text = "已应用到内存（尚未写盘）。";
                StatusText.Text = "已应用 hex 修改；点「保存到 PAB」写盘。";
            }
            catch (Exception ex)
            {
                MessageBox.Show("payload 应用失败：" + ex.Message, "PAB 脚本编辑",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void Preview_Click(object sender, RoutedEventArgs e)
        {
            ShPabSegment seg = SegmentList.SelectedItem as ShPabSegment;
            if (seg == null)
            {
                MessageBox.Show("请先在左侧选择一个段，再预览。", "PAB 脚本编辑",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var win = new PabPreviewWindow(_pab, _path, seg.Index);
            win.Owner = this;
            win.ShowDialog();
        }

        // ---------------------------------------------------------------- 保存

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            if (_pab == null) return;

            int a, b, c;
            if (!TryParseU16(HeaderABox.Text, out a) ||
                !TryParseU16(HeaderBBox.Text, out b) ||
                !TryParseU16(HeaderCBox.Text, out c))
            {
                MessageBox.Show("A / B / C 必须是 0..65535 的整数。", "PAB 脚本编辑",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _pab.SetHeader(a, b, c);
            byte[] built;
            try { built = _pab.Build(); }
            catch (Exception ex)
            {
                MessageBox.Show("重建 PAB 失败：" + ex.Message, "PAB 脚本编辑",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (SameBytes(_original, built))
            {
                MessageBox.Show("没有检测到改动。\n\n提示：改文本/十六进制后要先点「应用」，再保存。",
                    "PAB 脚本编辑", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var lines = new List<string>();
            if (a != _pab.A || b != _pab.B || c != _pab.C)
            {
                // 此时 _pab 已写入新头，无法用 _pab 旧值；从 _original 读旧值。
                int oldA = ByteUtil.U16(_original, 9);
                int oldB = ByteUtil.U16(_original, 11);
                int oldC = ByteUtil.U16(_original, 13);
                if (a != oldA) lines.Add("A 剧情/旁白：" + oldA + " → " + a);
                if (b != oldB) lines.Add("B 下一关：" + oldB + " → " + b);
                if (c != oldC) lines.Add("C 剧情标志：" + oldC + " → " + c);
            }
            lines.AddRange(_changes);
            if (lines.Count == 0)
                lines.Add("文件字节长度 " + _original.Length + " → " + built.Length + "（结构重建）");

            bool ok = Dlg.ConfirmWrite(this, "保存 PAB 脚本", _path, lines,
                "写入前会生成同目录 .bak；写后重读校验。文本按 Big5。");
            if (!ok) return;

            string backup;
            int rc = _pab.Write(out backup);
            if (rc != 0)
            {
                MessageBox.Show("写盘失败（返回码 " + rc + "）。若已生成备份，原文件未被成功替换。",
                    "PAB 脚本编辑", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            Saved = true;
            string msg = "已写入 " + _path + "\n备份：" + backup;
            StatusText.Text = msg;
            MessageBox.Show(msg, "PAB 脚本编辑", MessageBoxButton.OK, MessageBoxImage.Information);
            LoadPab();
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void PabEditorWindow_Closing(object sender, CancelEventArgs e)
        {
            if (_loadFailed || _pab == null) return;
            if (!HasPendingChanges()) return;
            MessageBoxResult r = MessageBox.Show(
                "当前 PAB 有未写盘的改动（记录编辑需先点「应用」；头字段以当前输入为准）。\n关闭并放弃？",
                "PAB 脚本编辑", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) e.Cancel = true;
        }

        // ---------------------------------------------------------------- 辅助

        private ShPabRecord CurrentRecord()
        {
            if (MainGrid.SelectedItem is ShPabRecord) return (ShPabRecord)MainGrid.SelectedItem;
            if (SubGrid.SelectedItem is ShPabRecord) return (ShPabRecord)SubGrid.SelectedItem;
            return null;
        }

        private void RefreshGrids()
        {
            if (MainGrid.ItemsSource != null) MainGrid.Items.Refresh();
            if (SubGrid.ItemsSource != null) SubGrid.Items.Refresh();
        }

        private bool HasPendingChanges()
        {
            if (_pab == null || _original == null) return false;
            int a, b, c;
            if (!TryParseU16(HeaderABox.Text, out a) ||
                !TryParseU16(HeaderBBox.Text, out b) ||
                !TryParseU16(HeaderCBox.Text, out c)) return true;
            if (a != _pab.A || b != _pab.B || c != _pab.C) return true;

            // 当前记录编辑框里尚未点「应用」的内容也算未保存改动，避免关窗时静默丢失。
            ShPabRecord cur = CurrentRecord();
            if (cur != null)
            {
                if (cur.IsText && !string.Equals(NormalizeNewlines(TextEditor.Text ?? string.Empty),
                                                 NormalizeNewlines(cur.Text), StringComparison.Ordinal))
                    return true;
                byte[] hex;
                string err;
                if (TryParseHex(HexEditor.Text, out hex, out err))
                {
                    if (!SameBytes(hex, cur.Payload)) return true;
                }
                else if (!string.IsNullOrEmpty(HexEditor.Text))
                {
                    return true;
                }
            }

            try { return !SameBytes(_original, _pab.Build()); }
            catch { return true; }
        }

        private static string NormalizeNewlines(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text.Replace("\r\n", "\n").Replace('\r', '\n');
        }

        private static bool TryParseU16(string text, out int value)
        {
            value = 0;
            if (string.IsNullOrEmpty(text)) return false;
            if (!int.TryParse(text.Trim(), out value)) return false;
            return value >= 0 && value <= 65535;
        }

        private static string ToHex(byte[] data)
        {
            if (data == null || data.Length == 0) return string.Empty;
            var sb = new StringBuilder(data.Length * 3);
            for (int i = 0; i < data.Length; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(data[i].ToString("X2"));
            }
            return sb.ToString();
        }

        private static bool TryParseHex(string text, out byte[] data, out string error)
        {
            data = null;
            error = string.Empty;
            if (string.IsNullOrEmpty(text))
            {
                data = new byte[0];
                return true;
            }
            var digits = new StringBuilder();
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (char.IsWhiteSpace(ch) || ch == ',' || ch == '-' || ch == ':') continue;
                if (ch == 'x' || ch == 'X') continue;
                if (!Uri.IsHexDigit(ch))
                {
                    error = "非法字符 '" + ch + "'（位置 " + i + "）";
                    return false;
                }
                digits.Append(ch);
            }
            if (digits.Length % 2 != 0)
            {
                error = "十六进制位数为奇数（应有成对字节）";
                return false;
            }
            data = new byte[digits.Length / 2];
            for (int i = 0; i < data.Length; i++)
            {
                try { data[i] = Convert.ToByte(digits.ToString(i * 2, 2), 16); }
                catch (Exception ex)
                {
                    error = ex.Message;
                    data = null;
                    return false;
                }
            }
            return true;
        }

        private static bool SameBytes(byte[] a, byte[] b)
        {
            if (a == null || b == null) return false;
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }
}
