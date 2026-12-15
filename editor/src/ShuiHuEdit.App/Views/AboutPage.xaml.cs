using ShuiHuEdit.App.Infrastructure;

namespace ShuiHuEdit.App.Views
{
    /// <summary>关于页（静态信息）。</summary>
    public partial class AboutPage : PageBase
    {
        public AboutPage()
        {
            InitializeComponent();
            TxtVersion.Text = "版本 " + App.AppVersion + "  ·  net48 / WPF  ·  AnyCPU";
        }

        public override string Title { get { return "关于"; } }

        public override string Subtitle { get { return "版本 / 数据安全说明 / 技术依据"; } }
    }
}