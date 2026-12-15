using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ShuiHuEdit.App.Views.Dialogs
{
    /// <summary>
    /// 共享对话框（代码构建，不走 XAML，避免与各页面的 XAML 命名空间纠缠）：
    /// <list type="bullet">
    ///   <item><see cref="ConfirmWrite"/>：写入前的「干跑预览」确认</item>
    ///   <item><see cref="PickBackup"/>：从备份目录挑一个备份（恢复存档/道具/地图通用）</item>
    ///   <item><see cref="Error"/> / <see cref="Info"/>：统一错误/提示</item>
    /// </list>
    /// 所有页面（存档/道具/人物/关卡）都调这里，保证行为与观感一致。
    /// </summary>
    public static class Dialogs
    {
        // ---------------------------------------------------------------- 干跑预览

        /// <summary>
        /// 写入前确认：列出「字段 旧→新」与目标文件，用户点「写入并备份」才返回 true。
        /// </summary>
        public static bool ConfirmWrite(Window owner, string title, string targetFile,
                                        IList<string> changeLines, string extraNote = null)
        {
            bool ok = false;
            Window dlg = CreateWritePreviewWindow(title, targetFile, changeLines, extraNote,
                                                  delegate(bool v) { ok = v; });
            dlg.Owner = owner;
            dlg.ShowDialog();
            return ok;
        }

        /// <summary>
        /// 构造「写入前干跑预览」窗口（只构造、不显示）。
        /// <para>抽成公开方法是为了能**离屏渲染自检**：之前在同一个 ListBox 上先塞进 ScrollViewer、
        /// 又设为 Border.Child，运行到用户点「写入」时才抛
        /// “指定的元素已经是另一个元素的逻辑子元素”，smoke 抓不到。现在可以在验证脚本里
        /// 直接构造并渲染这个窗口。</para>
        /// </summary>
        /// <param name="resultSink">点「写入并备份」时回调 true；取消/关窗不回调。</param>
        public static Window CreateWritePreviewWindow(string title, string targetFile,
                                                      IList<string> changeLines, string extraNote,
                                                      Action<bool> resultSink)
        {
            Window dlg = CreateDialog(null, title, 640, 520);

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 目标文件
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 变更列表
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 提示 + 按钮

            var head = new StackPanel { Margin = new Thickness(16, 14, 16, 6) };
            head.Children.Add(Label("目标文件", dim: true, size: 11));
            head.Children.Add(Label(targetFile, dim: false, size: 12, wrap: true));
            Grid.SetRow(head, 0);
            root.Children.Add(head);

            var list = new ListBox
            {
                ItemsSource = changeLines,
                FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
                FontSize = 12,
                BorderThickness = new Thickness(0),
                Background = Brush("Brush.Panel", Color.FromRgb(0x2B, 0x2D, 0x31))
            };
            var border = new Border
            {
                Background = Brush("Brush.Panel", Color.FromRgb(0x2B, 0x2D, 0x31)),
                BorderBrush = Brush("Brush.Border", Color.FromRgb(0x3F, 0x41, 0x47)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(16, 4, 16, 8),
                Child = list
            };
            Grid.SetRow(border, 1);
            root.Children.Add(border);

            var foot = new StackPanel { Margin = new Thickness(16, 4, 16, 14) };
            if (!string.IsNullOrEmpty(extraNote))
            {
                foot.Children.Add(Label(extraNote, dim: true, size: 11, wrap: true));
            }
            foot.Children.Add(Label("写入流程：备份 → 写临时文件 → 替换 → 重读校验（失败可从未被覆盖的备份恢复）",
                                    dim: true, size: 11, wrap: true));

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };
            var btnOk = MakeButton("写入并备份", accent: true);
            btnOk.Click += delegate
            {
                if (resultSink != null) resultSink(true);
                dlg.Close();
            };
            var btnCancel = MakeButton("取消", accent: false);
            btnCancel.Click += delegate { dlg.Close(); };
            buttons.Children.Add(btnCancel);
            buttons.Children.Add(btnOk);
            foot.Children.Add(buttons);

            Grid.SetRow(foot, 2);
            root.Children.Add(foot);

            dlg.Content = root;
            return dlg;
        }

        // ---------------------------------------------------------------- 备份选择

        /// <summary>
        /// 列出 <paramref name="dir"/> 下匹配 <paramref name="pattern"/> 的备份文件（按时间倒序），
        /// 用户选中后返回完整路径；取消返回 null。
        /// <paramref name="describe"/> 用于生成预览文本（传入备份路径，返回一段说明；可为 null）。
        /// </summary>
        public static string PickBackup(Window owner, string dir, string pattern, string title,
                                        Func<string, string> describe)
        {
            List<string> files;
            try
            {
                files = Directory.Exists(dir)
                    ? Directory.GetFiles(dir, pattern).OrderByDescending(f => File.GetLastWriteTime(f)).ToList()
                    : new List<string>();
            }
            catch (Exception)
            {
                files = new List<string>();
            }

            Window dlg = CreateDialog(owner, title, 720, 520);
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var head = new StackPanel { Margin = new Thickness(16, 14, 16, 6) };
            head.Children.Add(Label("备份目录：" + dir, dim: true, size: 11, wrap: true));
            head.Children.Add(Label("共 " + files.Count + " 个备份（按时间倒序，最新在上）", dim: true, size: 11));
            Grid.SetRow(head, 0);
            root.Children.Add(head);

            var list = new ListBox { FontSize = 12 };
            foreach (string f in files)
            {
                var item = new ListBoxItem
                {
                    Content = string.Format("{0}    {1}    {2:N0} 字节",
                        Path.GetFileName(f), File.GetLastWriteTime(f).ToString("yyyy-MM-dd HH:mm:ss"),
                        new FileInfo(f).Length),
                    Tag = f
                };
                list.Items.Add(item);
            }
            if (files.Count > 0) list.SelectedIndex = 0;

            var preview = new TextBox
            {
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                Height = 110,
                Margin = new Thickness(16, 8, 16, 8),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
                FontSize = 11
            };

            list.SelectionChanged += (s, e) =>
            {
                var sel = list.SelectedItem as ListBoxItem;
                if (sel == null || describe == null) { preview.Text = string.Empty; return; }
                try { preview.Text = describe((string)sel.Tag) ?? string.Empty; }
                catch (Exception ex) { preview.Text = "预览失败：" + ex.Message; }
            };

            var listBorder = new Border
            {
                Background = Brush("Brush.Panel", Color.FromRgb(0x2B, 0x2D, 0x31)),
                BorderBrush = Brush("Brush.Border", Color.FromRgb(0x3F, 0x41, 0x47)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(16, 4, 16, 4),
                Child = list
            };
            Grid.SetRow(listBorder, 1);
            root.Children.Add(listBorder);

            var foot = new StackPanel { Margin = new Thickness(16, 2, 16, 14) };
            foot.Children.Add(Label("预览：", dim: true, size: 11));
            foot.Children.Add(preview);
            foot.Children.Add(Label("恢复会用备份覆盖当前文件；覆盖前会再生成一份当前文件的备份。", dim: true, size: 11, wrap: true));

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 8, 0, 0)
            };
            string chosen = null;
            var btnOk = MakeButton("从该备份恢复", accent: true);
            btnOk.IsEnabled = files.Count > 0;
            btnOk.Click += (s, e) =>
            {
                var sel = list.SelectedItem as ListBoxItem;
                if (sel != null) { chosen = (string)sel.Tag; dlg.Close(); }
            };
            var btnCancel = MakeButton("取消", accent: false);
            btnCancel.Click += (s, e) => dlg.Close();
            buttons.Children.Add(btnCancel);
            buttons.Children.Add(btnOk);
            foot.Children.Add(buttons);

            Grid.SetRow(foot, 2);
            root.Children.Add(foot);

            dlg.Content = root;
            dlg.ShowDialog();
            return chosen;
        }

        // ---------------------------------------------------------------- 简提示

        public static void Error(Window owner, string title, string message)
        {
            var dlg = CreateDialog(owner, title, 560, 0);
            var panel = new StackPanel { Margin = new Thickness(18) };
            panel.Children.Add(Label(message, dim: false, size: 12, wrap: true));
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            var ok = MakeButton("确定", accent: true);
            ok.Click += (s, e) => dlg.Close();
            buttons.Children.Add(ok);
            panel.Children.Add(buttons);
            dlg.Content = panel;
            dlg.ShowDialog();
        }

        public static void Info(Window owner, string title, string message)
        {
            Error(owner, title, message);
        }

        // ---------------------------------------------------------------- 构建辅助

        private static Window CreateDialog(Window owner, string title, double width, double height)
        {
            var dlg = new Window
            {
                Title = title,
                Width = width,
                SizeToContent = height <= 0 ? SizeToContent.Height : SizeToContent.Manual,
                Height = height <= 0 ? 0 : height,
                WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
                Owner = owner,
                Background = Brush("Brush.Bg", Color.FromRgb(0x1E, 0x1F, 0x22)),
                Foreground = Brush("Brush.Text", Color.FromRgb(0xE3, 0xE5, 0xE8)),
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.SingleBorderWindow,
                UseLayoutRounding = true,
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 12
            };
            if (height <= 0) dlg.MinHeight = 160;
            return dlg;
        }

        private static TextBlock Label(string text, bool dim, double size, bool wrap = false)
        {
            var tb = new TextBlock
            {
                Text = text ?? string.Empty,
                FontSize = size,
                TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
                Margin = new Thickness(0, 2, 0, 2),
                Foreground = dim
                    ? Brush("Brush.TextDim", Color.FromRgb(0x9B, 0xA0, 0xA8))
                    : Brush("Brush.Text", Color.FromRgb(0xE3, 0xE5, 0xE8))
            };
            return tb;
        }

        private static Button MakeButton(string text, bool accent)
        {
            var btn = new Button
            {
                Content = text,
                Width = 120,
                Height = 30,
                Margin = new Thickness(8, 0, 0, 0)
            };
            object key = accent ? (object)"Button.Accent" : typeof(Button);
            var style = Application.Current == null ? null : Application.Current.TryFindResource(key) as Style;
            if (style != null) btn.Style = style;
            return btn;
        }

        private static Brush Brush(string key, Color fallback)
        {
            object v = Application.Current == null ? null : Application.Current.TryFindResource(key);
            return v as Brush ?? new SolidColorBrush(fallback);
        }
    }
}
