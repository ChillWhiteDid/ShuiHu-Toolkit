using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using ShuiHuEdit.App.Services;
using ShuiHuEdit.Core;
using DialogFx = ShuiHuEdit.App.Views.Dialogs.Dialogs;

namespace ShuiHuEdit.App.Views.Dialogs
{
    /// <summary>
    /// 拓展特效包管理窗：重命名、替换素材、上移/下移改编号和删除。
    /// 编号变化/删除后的 logic-skills 引用同步由 <see cref="SkillOverlayWorkspace"/> 完成。
    /// </summary>
    public partial class EffectPackManagerWindow : Window
    {
        private readonly SkillOverlayWorkspace _workspace;
        private readonly List<int> _ids = new List<int>();
        private bool _syncing;

        /// <summary>供 XAML 设计器使用。</summary>
        public EffectPackManagerWindow()
        {
            InitializeComponent();
        }

        public EffectPackManagerWindow(SkillOverlayWorkspace workspace)
            : this()
        {
            _workspace = workspace;
            TxtSummary.Text = "正在读取拓展特效包…";
            RefreshList(0);
        }

        /// <summary>本窗口是否成功修改过拓展包（关闭后主界面据此刷新）。</summary>
        public bool Changed { get; private set; }

        private int SelectedEffectId
        {
            get
            {
                int i = LstEffects.SelectedIndex;
                return i >= 0 && i < _ids.Count ? _ids[i] : 0;
            }
        }

        private ExtensionEffect SelectedEffect
        {
            get
            {
                int id = SelectedEffectId;
                EffectExtensionPack pack = _workspace != null ? _workspace.ExtensionPack : null;
                if (pack == null || id <= 0) return null;
                for (int i = 0; i < pack.Effects.Count; i++)
                    if (pack.Effects[i].EffectId == id) return pack.Effects[i];
                return null;
            }
        }

        private void RefreshList(int selectId)
        {
            _syncing = true;
            try
            {
                _ids.Clear();
                LstEffects.Items.Clear();
                if (_workspace == null)
                {
                    TxtSummary.Text = "没有可用的拓展特效工作区。";
                    TxtPackPath.Text = string.Empty;
                    TxtStatus.Text = string.Empty;
                    UpdateSelectionState();
                    return;
                }

                EffectExtensionPack pack = _workspace.ExtensionPack;
                TxtPackPath.Text = "目标包：" + (_workspace.ExtensionPackManifestPath ??
                    Path.Combine(_workspace.ExtensionPackDirectory ?? string.Empty,
                        EffectExtensionPack.ManifestFileName));
                if (!string.IsNullOrEmpty(_workspace.ExtensionPackError))
                {
                    TxtSummary.Text = "拓展特效包当前不可用。";
                    TxtStatus.Text = _workspace.ExtensionPackError;
                    UpdateSelectionState();
                    return;
                }
                if (pack == null)
                {
                    TxtSummary.Text = "尚未创建拓展特效包。";
                    TxtStatus.Text = "可在主界面先用「导入特效素材包…」或「导入 PNG 序列…」追加第一个特效。";
                    UpdateSelectionState();
                    return;
                }

                int count = pack.Effects.Count;
                TxtSummary.Text = count == 0
                    ? "拓展包为空（还没有特效）。"
                    : "共 " + count.ToString(CultureInfo.InvariantCulture) + " 个拓展特效；原版 " +
                      _workspace.OriginalEffectCount.ToString(CultureInfo.InvariantCulture) +
                      " 个；编号 " + pack.Effects[0].EffectId.ToString(CultureInfo.InvariantCulture) +
                      ".." + pack.Effects[count - 1].EffectId.ToString(CultureInfo.InvariantCulture) + "。";
                TxtStatus.Text = string.Empty;

                int selectedIndex = -1;
                for (int i = 0; i < pack.Effects.Count; i++)
                {
                    ExtensionEffect e = pack.Effects[i];
                    _ids.Add(e.EffectId);
                    string name = string.IsNullOrEmpty(e.Name) ? "（未命名）" : e.Name;
                    string line = e.EffectId.ToString(CultureInfo.InvariantCulture) + " · " + name +
                                  " · " + e.Frames.Count.ToString(CultureInfo.InvariantCulture) + " 帧" +
                                  " · hit=" + e.Hit.ToString(CultureInfo.InvariantCulture) +
                                  (string.IsNullOrEmpty(e.SoundRelativePath) ? " · 无音效" : " · 有音效");
                    LstEffects.Items.Add(line);
                    if (e.EffectId == selectId) selectedIndex = i;
                }
                if (selectedIndex < 0 && LstEffects.Items.Count > 0) selectedIndex = 0;
                LstEffects.SelectedIndex = selectedIndex;
            }
            finally
            {
                _syncing = false;
            }
            UpdateSelectionState();
        }

        private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncing) return;
            UpdateSelectionState();
        }

        private void UpdateSelectionState()
        {
            ExtensionEffect effect = SelectedEffect;
            bool has = effect != null;
            TxtName.IsEnabled = has;
            BtnRename.IsEnabled = has;
            BtnReplace.IsEnabled = has;
            BtnDelete.IsEnabled = has;
            int index = LstEffects.SelectedIndex;
            BtnUp.IsEnabled = has && index > 0;
            BtnDown.IsEnabled = has && index >= 0 && index < _ids.Count - 1;

            if (!has)
            {
                TxtName.Text = string.Empty;
                TxtDetails.Text = "未选择拓展特效。";
                return;
            }
            TxtName.Text = effect.Name ?? string.Empty;
            TxtDetails.Text =
                "编号 " + effect.EffectId.ToString(CultureInfo.InvariantCulture) +
                " · " + effect.Frames.Count.ToString(CultureInfo.InvariantCulture) + " 帧" +
                " · hit=" + effect.Hit.ToString(CultureInfo.InvariantCulture) +
                " · 音效：" + (string.IsNullOrEmpty(effect.SoundRelativePath) ? "无" : effect.SoundRelativePath);
        }

        private void OnRenameClick(object sender, RoutedEventArgs e)
        {
            EffectExtensionPack pack = _workspace != null ? _workspace.ExtensionPack : null;
            ExtensionEffect effect = SelectedEffect;
            if (pack == null || effect == null) return;
            ExtensionEffectImportResult result;
            try
            {
                result = _workspace.RenameExtensionEffect(effect.EffectId, TxtName.Text);
            }
            catch (Exception ex)
            {
                DialogFx.Error(this, "ShuiHuEdit — 重命名拓展特效", "重命名失败：" + ex.Message);
                return;
            }

            Changed = true;
            RefreshList(result.NewEffectId);
            string message = "已把拓展特效 " + result.NewEffectId.ToString(CultureInfo.InvariantCulture) +
                             " 的名称改为「" + (result.Name ?? string.Empty) + "」。";
            if (result.BackupPath != null)
                message += "\r\npack.txt 备份：" + Path.GetFileName(result.BackupPath);
            TxtStatus.Text = message;
        }

        private void OnReplaceClick(object sender, RoutedEventArgs e)
        {
            ExtensionEffect effect = SelectedEffect;
            if (_workspace == null || effect == null) return;
            string sourceDir = PickFolder("选择替换素材目录（含 manifest.json、frames_rgba 与可选 sound）");
            if (string.IsNullOrEmpty(sourceDir)) return;

            ExtensionEffectSourcePreview preview;
            try
            {
                preview = _workspace.PreviewImportEffect(sourceDir, effect.EffectId);
            }
            catch (Exception ex)
            {
                DialogFx.Error(this, "ShuiHuEdit — 替换拓展特效", "素材预检失败：" + ex.Message);
                return;
            }

            string question = BuildReplaceQuestion(preview, effect);
            if (MessageBox.Show(this, question, "ShuiHuEdit — 替换拓展特效",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;

            ExtensionEffectImportResult result;
            try
            {
                result = _workspace.ReplaceExtensionEffect(effect.EffectId, sourceDir);
            }
            catch (Exception ex)
            {
                DialogFx.Error(this, "ShuiHuEdit — 替换拓展特效",
                    "替换失败（旧素材已保留）：" + ex.Message);
                return;
            }

            Changed = true;
            RefreshList(effect.EffectId);
            string message = "已替换拓展特效 " + result.NewEffectId.ToString(CultureInfo.InvariantCulture) +
                             "（" + (string.IsNullOrEmpty(result.Name) ? "未命名" : result.Name) + "）：" +
                             result.FrameCount.ToString(CultureInfo.InvariantCulture) + " 帧，hit=" +
                             result.Hit.ToString(CultureInfo.InvariantCulture) +
                             (result.ResultHasSound ? "，带音效" : "，无音效") + "。";
            if (result.BackupDirectory != null)
                message += "\r\n旧包备份目录：" + result.BackupDirectory;
            TxtStatus.Text = message;
        }

        private void OnUpClick(object sender, RoutedEventArgs e)
        {
            MoveSelected(-1);
        }

        private void OnDownClick(object sender, RoutedEventArgs e)
        {
            MoveSelected(1);
        }

        private void MoveSelected(int direction)
        {
            ExtensionEffect effect = SelectedEffect;
            if (_workspace == null || effect == null) return;
            int index = LstEffects.SelectedIndex;
            int newIndex = index + direction;
            if (newIndex < 0 || newIndex >= _ids.Count) return;
            int newId = _ids[newIndex];
            string dirty = _workspace.IsDirty
                ? "\r\n\r\n⚠ 当前 logic-skills.txt 有未保存修改；若需要同步映射引用，这些修改也会一并保存。"
                : string.Empty;
            string question =
                "把特效 " + effect.EffectId.ToString(CultureInfo.InvariantCulture) + " 移到第 " +
                (newIndex + 1).ToString(CultureInfo.InvariantCulture) + " 个位置" +
                "（与特效 " + newId.ToString(CultureInfo.InvariantCulture) + " 换位）？\r\n\r\n" +
                "上移/下移会重新分配中间特效的编号，logic-skills 中 effect/fx/fx2/fx3 的引用会按新旧编号映射并立即保存。" +
                dirty;
            if (MessageBox.Show(this, question, "ShuiHuEdit — 调整拓展特效编号",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;

            ExtensionEffectRenumberResult result;
            int refChanged, refCleared;
            bool logicSaved;
            try
            {
                result = _workspace.MoveExtensionEffect(effect.EffectId, newIndex,
                    out refChanged, out refCleared, out logicSaved);
            }
            catch (Exception ex)
            {
                DialogFx.Error(this, "ShuiHuEdit — 调整拓展特效编号", "调整失败：" + ex.Message);
                return;
            }

            Changed = true;
            RefreshList(result.ResultEffectId);
            string message = "已调整编号：" + FormatMapChanges(result.IdMap) + "。";
            if (refChanged > 0)
                message += "\r\nlogic-skills 引用 " + refChanged.ToString(CultureInfo.InvariantCulture) +
                           " 处已重映射" + (logicSaved ? "并保存" : "但未保存") +
                           (refCleared > 0
                               ? "（其中 " + refCleared.ToString(CultureInfo.InvariantCulture) + " 处清除）"
                               : string.Empty) + "。";
            else
                message += "\r\nlogic-skills 无需更新。";
            if (result.BackupDirectory != null)
                message += "\r\n旧包备份目录：" + result.BackupDirectory;
            TxtStatus.Text = message;
        }

        private void OnDeleteClick(object sender, RoutedEventArgs e)
        {
            ExtensionEffect effect = SelectedEffect;
            if (_workspace == null || effect == null) return;
            int index = LstEffects.SelectedIndex;
            string dirty = _workspace.IsDirty
                ? "\r\n\r\n⚠ 当前 logic-skills.txt 有未保存修改；若需要处理引用，这些修改也会一并保存。"
                : string.Empty;
            string question =
                "删除拓展特效 " + effect.EffectId.ToString(CultureInfo.InvariantCulture) +
                "「" + (string.IsNullOrEmpty(effect.Name) ? "未命名" : effect.Name) + "」？\r\n\r\n" +
                "后续特效编号会整体前移 1；logic-skills 中指向被删除特效的 effect/fx/fx2/fx3 引用会被清除为继承，" +
                "其余受影响引用会按映射重写并立即保存。" + dirty;
            if (MessageBox.Show(this, question, "ShuiHuEdit — 删除拓展特效",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;

            ExtensionEffectRenumberResult result;
            int refChanged, refCleared;
            bool logicSaved;
            try
            {
                result = _workspace.DeleteExtensionEffect(effect.EffectId,
                    out refChanged, out refCleared, out logicSaved);
            }
            catch (Exception ex)
            {
                DialogFx.Error(this, "ShuiHuEdit — 删除拓展特效", "删除失败：" + ex.Message);
                return;
            }

            Changed = true;
            RefreshList(0);
            if (index >= 0 && LstEffects.Items.Count > 0)
                LstEffects.SelectedIndex = Math.Min(index, LstEffects.Items.Count - 1);
            string message = "已删除拓展特效 " + result.OriginalEffectId.ToString(CultureInfo.InvariantCulture) +
                             "；编号变化：" + FormatMapChanges(result.IdMap) + "。";
            if (refChanged > 0)
                message += "\r\nlogic-skills 引用 " + refChanged.ToString(CultureInfo.InvariantCulture) +
                           " 处已处理" + (logicSaved ? "并保存" : "但未保存") +
                           (refCleared > 0
                               ? "（其中 " + refCleared.ToString(CultureInfo.InvariantCulture) + " 处清除）"
                               : string.Empty) + "。";
            else
                message += "\r\nlogic-skills 无需更新。";
            if (result.BackupDirectory != null)
                message += "\r\n旧包备份目录：" + result.BackupDirectory;
            TxtStatus.Text = message;
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private string PickFolder(string description)
        {
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog())
            {
                dlg.Description = description;
                dlg.ShowNewFolderButton = false;
                if (_workspace != null && !string.IsNullOrEmpty(_workspace.DataDirectory))
                {
                    string parent = Path.GetDirectoryName(_workspace.DataDirectory);
                    if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
                        dlg.SelectedPath = parent;
                }
                return dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK
                    ? dlg.SelectedPath : null;
            }
        }

        private string BuildReplaceQuestion(ExtensionEffectSourcePreview preview,
                                            ExtensionEffect effect)
        {
            var sb = new StringBuilder();
            sb.AppendLine("将替换拓展特效 " + effect.EffectId.ToString(CultureInfo.InvariantCulture) +
                          "「" + (string.IsNullOrEmpty(effect.Name) ? "未命名" : effect.Name) + "」：");
            sb.AppendLine();
            sb.AppendLine("素材目录：" + preview.SourceDirectory);
            sb.AppendLine("格式：" + preview.Format);
            if (!string.IsNullOrEmpty(preview.SourceName))
                sb.AppendLine("来源：" + preview.SourceName +
                              (preview.SourceEffectId > 0
                                  ? "（原特效 " + preview.SourceEffectId.ToString(CultureInfo.InvariantCulture) + "）"
                                  : string.Empty));
            sb.AppendLine("名称：保持不变");
            sb.AppendLine("帧数：" + preview.PreviousFrameCount.ToString(CultureInfo.InvariantCulture) +
                          " → " + preview.FrameCount.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("命中帧：" + preview.PreviousHit.ToString(CultureInfo.InvariantCulture) +
                          " → " + preview.Hit.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("音效：" + (preview.HasSound ? "有（替换后采用新素材音效）" : "无（替换后移除旧音效）"));
            sb.AppendLine();
            sb.AppendLine("目标包：" + _workspace.ExtensionPackManifestPath);
            sb.AppendLine("旧包会保留为备份目录；原版 EFFECT.LIB / MAN.LIB 不改写。");
            AppendWarnings(sb, preview);
            if (_workspace.IsGameRunning)
                sb.AppendLine("\r\n⚠ 检测到游戏正在运行：替换后需重启游戏才生效。");
            return sb.ToString();
        }

        private static void AppendWarnings(StringBuilder sb, ExtensionEffectSourcePreview preview)
        {
            if (preview.Warnings == null || preview.Warnings.Count == 0) return;
            sb.AppendLine();
            sb.AppendLine("提示：");
            for (int i = 0; i < preview.Warnings.Count; i++)
                sb.AppendLine("· " + preview.Warnings[i]);
        }

        private static string FormatMapChanges(Dictionary<int, int> map)
        {
            if (map == null || map.Count == 0) return "无";
            var parts = new List<string>();
            var keys = new List<int>(map.Keys);
            keys.Sort();
            for (int i = 0; i < keys.Count; i++)
            {
                int oldId = keys[i];
                int newId = map[oldId];
                if (newId == oldId) continue;
                parts.Add(oldId.ToString(CultureInfo.InvariantCulture) +
                          (newId == 0 ? "→删除" : "→" + newId.ToString(CultureInfo.InvariantCulture)));
            }
            return parts.Count == 0 ? "无" : string.Join("、", parts.ToArray());
        }
    }
}
