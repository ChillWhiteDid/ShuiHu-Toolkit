using System;
using System.Globalization;
using System.IO;
using System.Windows;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.Views.Dialogs
{
    /// <summary>PNG 序列导入的轻量参数窗：文件名排序、命中帧和统一锚点模式。</summary>
    public partial class PngSequenceImportWindow : Window
    {
        public PngSequenceImportWindow()
        {
            InitializeComponent();
            CmbAnchor.Items.Clear();
            CmbAnchor.Items.Add("左上角");
            CmbAnchor.Items.Add("中心");
            CmbAnchor.Items.Add("底部中心");
            CmbAnchor.SelectedIndex = 1;
        }

        public PngSequenceImportWindow(string pngDirectory, string suggestedName)
            : this()
        {
            TxtFolder.Text = pngDirectory ?? string.Empty;
            TxtName.Text = suggestedName ?? string.Empty;

            int count = 0;
            try
            {
                if (!string.IsNullOrEmpty(pngDirectory) && Directory.Exists(pngDirectory))
                {
                    string[] files = Directory.GetFiles(pngDirectory);
                    for (int i = 0; i < files.Length; i++)
                        if (string.Equals(Path.GetExtension(files[i]), ".png",
                                StringComparison.OrdinalIgnoreCase))
                            count++;
                }
            }
            catch (Exception) { }
            TxtInfo.Text = count > 0
                ? "目录中检测到 " + count.ToString(CultureInfo.InvariantCulture) +
                  " 张 PNG 帧；点击「下一步」会实际解码并按 DEFAULT.PAL 校验颜色后再确认。"
                : "目录中没有找到 PNG 帧，请返回选择别的目录。";
            BtnOk.IsEnabled = count > 0;
        }

        public string EffectName { get; private set; }
        public int HitValue { get; private set; }
        public EffectExtensionPngAnchorMode AnchorMode { get; private set; }

        private void OnOkClick(object sender, RoutedEventArgs e)
        {
            int hit;
            if (!int.TryParse((TxtHit.Text ?? string.Empty).Trim(),
                    NumberStyles.Integer, CultureInfo.InvariantCulture, out hit) ||
                hit < -32768 || hit > 32767)
            {
                MessageBox.Show(this, "命中帧必须是 -32768 到 32767 之间的整数。",
                    "ShuiHuEdit — PNG 序列导入", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            int anchorIndex = CmbAnchor.SelectedIndex;
            if (anchorIndex < 0 || anchorIndex > 2)
            {
                anchorIndex = 1;
            }
            EffectName = (TxtName.Text ?? string.Empty).Trim();
            HitValue = hit;
            AnchorMode = anchorIndex == 0 ? EffectExtensionPngAnchorMode.TopLeft
                : (anchorIndex == 1 ? EffectExtensionPngAnchorMode.Center
                    : EffectExtensionPngAnchorMode.BottomCenter);
            DialogResult = true;
            Close();
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
