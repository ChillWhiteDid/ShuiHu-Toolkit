using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ShuiHuEdit.App.Infrastructure;
using ShuiHuEdit.App.Services;

namespace ShuiHuEdit.App.Views
{
    /// <summary>设置页：路径、行为开关、主题。设置落到 exe 同目录的 <c>ShuiHuEdit.ini</c>。</summary>
    public partial class SettingsPage : PageBase
    {
        public SettingsPage()
        {
            InitializeComponent();
            Loaded += (s, e) => LoadFromSettings();
        }

        public override string Title { get { return "设置"; } }

        public override string Subtitle { get { return "路径 / 行为 / 主题"; } }

        public override void OnActivated()
        {
            LoadFromSettings();
        }

        private void LoadFromSettings()
        {
            AppSettings s = App.Settings;
            if (s == null) return;

            if (Ctx != null && Ctx.Dir.IsValid) TxtGameDir.Text = Ctx.Dir.Directory;
            else TxtGameDir.Text = string.IsNullOrEmpty(s.LastGameDir) ? "（未选择）" : s.LastGameDir + "（当前不可用）";

            TxtConfigPath.Text = s.FilePath;
            ChkWatchGame.IsChecked = s.WatchGameProcess;

            string theme = s.Theme ?? "dark";
            foreach (ComboBoxItem item in CmbTheme.Items)
            {
                if (string.Equals((string)item.Tag, theme, StringComparison.OrdinalIgnoreCase))
                {
                    CmbTheme.SelectedItem = item;
                    break;
                }
            }
            if (CmbTheme.SelectedItem == null) CmbTheme.SelectedIndex = 0;
            TxtSaved.Text = string.Empty;
        }

        private void OnSaveClick(object sender, RoutedEventArgs e)
        {
            AppSettings s = App.Settings;
            if (s == null) return;

            s.WatchGameProcess = ChkWatchGame.IsChecked == true;
            ComboBoxItem item = CmbTheme.SelectedItem as ComboBoxItem;
            s.Theme = item == null ? "dark" : (string)item.Tag;
            s.Save();

            ThemeService.Apply(s.Theme);
            TxtSaved.Text = "已保存（" + DateTime.Now.ToString("HH:mm:ss") + "）";
            Notify("设置已保存");
        }
    }
}