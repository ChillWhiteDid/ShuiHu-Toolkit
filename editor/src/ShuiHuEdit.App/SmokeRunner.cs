using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ShuiHuEdit.App.ViewModels;
using ShuiHuEdit.App.Views;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App
{
    /// <summary>
    /// 无人值守自检（P4 起每个阶段都要能跑）：
    /// <code>
    /// ShuiHuEdit.exe --smoke [--game &lt;游戏目录&gt;] [--out &lt;png路径&gt;] [--page &lt;页面名&gt;]
    /// </code>
    /// 做的事：建壳 → 依次导航全部页面（验证 XAML/主题/页面实例化）→ 切到指定页 →
    /// 用 <see cref="RenderTargetBitmap"/> 离屏渲染一张 PNG（不依赖真实屏幕/不抓屏）→ 写日志 → 退出码 0/1。
    /// </summary>
    public static class SmokeRunner
    {
        /// <summary>参数里是否带 --smoke。</summary>
        public static bool IsSmoke(string[] args)
        {
            if (args == null) return false;
            foreach (string a in args)
            {
                if (string.Equals(a, "--smoke", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>跑一次自检，返回进程退出码。</summary>
        public static int Run(string[] args)
        {
            string gameDir = GetArg(args, "--game");
            string outArg = GetArg(args, "--out");
            string pageArg = GetArg(args, "--page") ?? "存档";
            string outPath = string.IsNullOrEmpty(outArg) ? DefaultOutputPath() : Path.GetFullPath(outArg);
            string logPath = Path.Combine(Path.GetDirectoryName(outPath) ?? ".", "smoke.log");

            var sb = new StringBuilder();
            var errors = new List<string>();
            ShellWindow window = null;

            try
            {
                if (!string.IsNullOrEmpty(gameDir))
                {
                    // 让 ShellViewModel 启动时直接恢复该目录
                    App.Settings.LastGameDir = gameDir;
                }

                window = new ShellWindow { Width = 1720, Height = 980, WindowStartupLocation = WindowStartupLocation.Manual, Left = 40, Top = 40 };
                window.Show();
                Pump();

                ShellViewModel vm = window.DataContext as ShellViewModel;
                if (vm == null) throw new InvalidOperationException("ShellWindow.DataContext 不是 ShellViewModel");

                sb.AppendLine("window = " + window.ActualWidth + "x" + window.ActualHeight);
                sb.AppendLine("title = " + window.Title);
                sb.AppendLine("gameDir = " + (vm.HasGameDirectory ? vm.GameDirectory : "（未选择 / 无效）"));
                sb.AppendLine("saveChoices = " + vm.SaveChoices.Count + " / goodsChoices = " + vm.GoodsChoices.Count + " / mapChoices = " + vm.MapChoices.Count);
                // 排序自检：下拉项顺序（自然排序下应为 ACT2-2 < ACT3-1 < … < ACT10-1）
                if (vm.MapChoices.Count > 0)
                {
                    var mapNames = vm.MapChoices.Select(m => m.BaseName).ToList();
                    string head = string.Join(", ", mapNames.Take(8));
                    string tail = mapNames.Count > 10 ? string.Join(", ", mapNames.Skip(mapNames.Count - 2)) : "";
                    sb.AppendLine("mapOrder = " + head + (tail.Length > 0 ? " … " + tail : ""));
                }
                if (vm.SaveChoices.Count > 0)
                {
                    sb.AppendLine("saveOrder = " + string.Join(", ", vm.SaveChoices.Select(c => c.Name)));
                }

                // 逐页导航：验证每个页面的 XAML 与 OnActivated/OnDirectoryChanged 不抛异常
                foreach (NavItemViewModel nav in vm.NavItems)
                {
                    try
                    {
                        vm.NavigateTo(nav);
                        Pump();
                        sb.AppendLine("page OK : " + nav.Title + "  title=" + vm.PageTitle + "  canWrite=" + vm.CanWrite);
                    }
                    catch (Exception ex)
                    {
                        errors.Add("页面 " + nav.Title + " 失败：" + ex.GetType().Name + " " + ex.Message);
                    }
                }

                // 切回目标页并渲染
                NavItemViewModel target = null;
                foreach (NavItemViewModel nav in vm.NavItems)
                {
                    if (string.Equals(nav.Title, pageArg, StringComparison.Ordinal)) { target = nav; break; }
                }
                if (target == null) throw new InvalidOperationException("找不到页面：" + pageArg);
                vm.NavigateTo(target);
                Pump();
                window.UpdateLayout();

                int w = (int)Math.Round(window.ActualWidth);
                int hh = (int)Math.Round(window.ActualHeight);
                if (w <= 0 || hh <= 0) throw new InvalidOperationException("窗口尺寸非法：" + w + "x" + hh);

                var rtb = new RenderTargetBitmap(w, hh, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(window);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(rtb));

                Directory.CreateDirectory(Path.GetDirectoryName(outPath) ?? ".");
                using (var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write))
                {
                    encoder.Save(fs);
                }
                sb.AppendLine("screenshot = " + outPath + " (" + w + "x" + hh + ")");
                sb.AppendLine("page = " + pageArg);

                // 代码构建的「写入前干跑预览」对话框：构造 + 离屏渲染一次。
                // 2026-11-27 用户点「写入」时报「指定的元素已经是另一个元素的逻辑子元素」：
                // 同一个 ListBox 先塞进 ScrollViewer 又设为 Border.Child；只跑页面导航的 smoke 抓不到，
                // 所以这里把对话框也构造一遍（不写盘、不弹给用户看，渲染到 smoke-dialog.png）。
                try
                {
                    var dlgLines = new List<string>
                    {
                        "生命 131 → 150", "攻击 88 → 95", "移动 5 → 6"
                    };
                    Window dlg = Views.Dialogs.Dialogs.CreateWritePreviewWindow(
                        "写入存档", "C:\\game\\Save\\save0.sav", dlgLines, "smoke：仅构造，不写盘", null);
                    dlg.WindowStartupLocation = WindowStartupLocation.Manual;
                    dlg.Left = -20000;
                    dlg.Top = -20000;
                    dlg.ShowInTaskbar = false;
                    dlg.Show();
                    Pump();
                    dlg.UpdateLayout();

                    int dw = (int)Math.Round(dlg.ActualWidth);
                    int dh = (int)Math.Round(dlg.ActualHeight);
                    if (dw <= 0 || dh <= 0) throw new InvalidOperationException("对话框尺寸非法：" + dw + "x" + dh);

                    var drb = new RenderTargetBitmap(dw, dh, 96, 96, PixelFormats.Pbgra32);
                    drb.Render(dlg);
                    var denc = new PngBitmapEncoder();
                    denc.Frames.Add(BitmapFrame.Create(drb));
                    string dlgPath = Path.Combine(Path.GetDirectoryName(outPath) ?? ".", "smoke-dialog.png");
                    using (var dfs = new FileStream(dlgPath, FileMode.Create, FileAccess.Write))
                    {
                        denc.Save(dfs);
                    }
                    dlg.Close();
                    sb.AppendLine("dialog OK : 写入预览 " + dw + "x" + dh + " → " + dlgPath);

                    // 技能字段 tooltip 自检：29 个字段（14 标量 + 5 段 × 3）都必须有释义
                    int withHint = 0;
                    for (int k = 0; k < ViewModels.Human.SkillFields.Count; k++)
                    {
                        string tip = ViewModels.Human.SkillFields.All[k].Tooltip;
                        if (!string.IsNullOrWhiteSpace(tip)) withHint++;
                    }
                    if (withHint != ViewModels.Human.SkillFields.Count)
                    {
                        throw new InvalidOperationException(
                            "技能字段 tooltip 缺失：" + withHint + "/" + ViewModels.Human.SkillFields.Count);
                    }
                    sb.AppendLine("tooltip OK : " + withHint + "/" + ViewModels.Human.SkillFields.Count +
                                  " 个技能字段均有释义（示例「范围半径」：" +
                                  ViewModels.Human.SkillFields.All[10].Tooltip + "）");

                    // PAB 编辑器窗口离屏自检：验证 XAML、解析、段/记录列表构造（不写盘）。
                    string mapDir = Path.Combine(gameDir ?? string.Empty, "Map");
                    string pabPath = null;
                    if (Directory.Exists(mapDir))
                    {
                        string preferred = Path.Combine(mapDir, "N01.PAB");
                        pabPath = File.Exists(preferred) ? preferred : Directory.GetFiles(mapDir, "*.PAB").FirstOrDefault();
                    }
                    if (!string.IsNullOrEmpty(pabPath))
                    {
                        var pabWin = new Views.PabEditorWindow(pabPath);
                        pabWin.WindowStartupLocation = WindowStartupLocation.Manual;
                        pabWin.Left = -20000;
                        pabWin.Top = -20000;
                        pabWin.ShowInTaskbar = false;
                        pabWin.Show();
                        Pump();
                        pabWin.UpdateLayout();
                        int pw = (int)Math.Round(pabWin.ActualWidth);
                        int ph = (int)Math.Round(pabWin.ActualHeight);
                        if (pw <= 0 || ph <= 0) throw new InvalidOperationException("PAB 窗口尺寸非法：" + pw + "x" + ph);
                        var prb = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
                        prb.Render(pabWin);
                        var penc = new PngBitmapEncoder();
                        penc.Frames.Add(BitmapFrame.Create(prb));
                        string pabPng = Path.Combine(Path.GetDirectoryName(outPath) ?? ".", "smoke-pab.png");
                        using (var pfs = new FileStream(pabPng, FileMode.Create, FileAccess.Write))
                        {
                            penc.Save(pfs);
                        }
                        pabWin.Close();
                        sb.AppendLine("pab editor OK : " + pabWin.Title + " " + pw + "x" + ph + " → " + pabPng);

                        // PAB 剧情预览窗口：构造/载入地图/渲染 640×480 对白框（不写盘）。
                        ShPab previewPab;
                        if (ShPab.Load(pabPath, out previewPab) == 0 &&
                            previewPab.Segments.Count > 0)
                        {
                            var previewWin = new Views.PabPreviewWindow(previewPab, pabPath, 0);
                            previewWin.WindowStartupLocation = WindowStartupLocation.Manual;
                            previewWin.Left = -20000;
                            previewWin.Top = -20000;
                            previewWin.ShowInTaskbar = false;
                            previewWin.Show();
                            Pump();
                            previewWin.UpdateLayout();
                            int vw = (int)Math.Round(previewWin.ActualWidth);
                            int vh = (int)Math.Round(previewWin.ActualHeight);
                            if (vw <= 0 || vh <= 0)
                                throw new InvalidOperationException("PAB 预览窗口尺寸非法：" + vw + "x" + vh);
                            var vrb = new RenderTargetBitmap(vw, vh, 96, 96, PixelFormats.Pbgra32);
                            vrb.Render(previewWin);
                            var venc = new PngBitmapEncoder();
                            venc.Frames.Add(BitmapFrame.Create(vrb));
                            string previewPng = Path.Combine(Path.GetDirectoryName(outPath) ?? ".", "smoke-pab-preview.png");
                            using (var vfs = new FileStream(previewPng, FileMode.Create, FileAccess.Write))
                            {
                                venc.Save(vfs);
                            }
                            previewWin.Close();
                            sb.AppendLine("pab preview OK : " + previewWin.Title + " " + vw + "x" + vh +
                                          " → " + previewPng);
                        }
                    }
                }
                catch (Exception dex)
                {
                    errors.Add("写入预览/PAB 对话框构造失败：" + dex);
                }

                // 技能释放预览窗：临时地图 + MAN.LIB 人物动作 + EFFECT.LIB 特效叠加 → 离屏渲染
                try
                {
                    string gameDir3 = vm.HasGameDirectory ? vm.GameDirectory : null;
                    string dataDir2 = null;
                    if (!string.IsNullOrEmpty(gameDir3))
                    {
                        string d3 = Path.Combine(gameDir3, "Data");
                        if (File.Exists(Path.Combine(d3, "MAN.LIB"))) dataDir2 = d3;
                        else if (File.Exists(Path.Combine(gameDir3, "MAN.LIB"))) dataDir2 = gameDir3;
                    }

                    if (dataDir2 == null)
                    {
                        sb.AppendLine("combo SKIP : 未找到 MAN.LIB（不计失败）");
                    }
                    else
                    {
                        ShPal pal2;
                        ShMan man2;
                        if (ShPal.Load(Path.Combine(dataDir2, "DEFAULT.PAL"), out pal2) != 0)
                        {
                            sb.AppendLine("combo SKIP : DEFAULT.PAL 读取失败");
                        }
                        else if (ShMan.Open(Path.Combine(dataDir2, "MAN.LIB"), out man2) != 0)
                        {
                            sb.AppendLine("combo SKIP : MAN.LIB 打开失败");
                        }
                        else
                        {
                            ShEffect eff2 = null;
                            try
                            {
                                if (File.Exists(Path.Combine(dataDir2, "EFFECT.LIB")))
                                {
                                    if (ShEffect.Open(Path.Combine(dataDir2, "EFFECT.LIB"), out eff2) != 0) eff2 = null;
                                }

                                // 从 HUMAN.HUM 里挑一个「真有特效」的技能（+0x06 > 0）来验证真实映射，
                                // 而不是拿固定特效号硬编码（2026-11-27 曾因把 +0x0A 附加状态% 当特效号而误判）。
                                int useCls = 0, useSkill = 0, useSe = eff2 != null ? 1 : 0, useK = 0;
                                int useReach = 1, useMinReach = 1, useAoe = 1, useCat = 0;
                                ShHuman hum = null;
                                if (ShHuman.Load(Path.Combine(dataDir2, "HUMAN.HUM"), out hum) == 0 && hum != null)
                                {
                                    bool found = false;
                                    for (int c = 0; c < hum.Count && !found; c++)
                                    {
                                        int n = hum.SkillCount(c);
                                        for (int i = 0; i < n; i++)
                                        {
                                            int se = hum.SkillAoe(c, i); // +0x06 = 特效号/SE
                                            if (se <= 0) continue;
                                            useCls = c;
                                            useSkill = i;
                                            useSe = se;
                                            useK = hum.SkillAction(c, i);
                                            useReach = hum.SkillReach(c, i);
                                            useMinReach = hum.SkillMinReach(c, i);
                                            useAoe = hum.SkillRange(c, i);
                                            useCat = hum.SkillCat(c, i);
                                            found = true;
                                            break;
                                        }
                                    }
                                }

                                var pw = new Views.Dialogs.SkillPlayPreviewWindow(pal2, man2, eff2, useCls, 0, useK,
                                    eff2 != null ? useSe - 1 : -1, useReach, useMinReach, useAoe, useCat,
                                    "smoke — 技能释放预览",
                                    "smoke：职业 " + useCls + " 技能 #" + useSkill + " · SE " + useSe + " · 动作组 " + useK);
                                pw.WindowStartupLocation = WindowStartupLocation.Manual;
                                pw.Left = -20000;
                                pw.Top = -20000;
                                pw.ShowInTaskbar = false;
                                pw.Show();
                                Pump();
                                pw.UpdateLayout();

                                int pww = (int)Math.Round(pw.ActualWidth);
                                int phh = (int)Math.Round(pw.ActualHeight);
                                if (pww <= 0 || phh <= 0) throw new InvalidOperationException("释放预览窗尺寸非法：" + pww + "x" + phh);
                                var prb = new RenderTargetBitmap(pww, phh, 96, 96, PixelFormats.Pbgra32);
                                prb.Render(pw);
                                var penc = new PngBitmapEncoder();
                                penc.Frames.Add(BitmapFrame.Create(prb));
                                string ppath = Path.Combine(Path.GetDirectoryName(outPath) ?? ".", "smoke-combo.png");
                                using (var pfs = new FileStream(ppath, FileMode.Create, FileAccess.Write))
                                {
                                    penc.Save(pfs);
                                }
                                int casterFrames = pw.CasterFrameCount;
                                int effectFrames = pw.EffectFrameCount;
                                pw.Close();
                                if (casterFrames <= 0) throw new InvalidOperationException("人物动作帧数为 0");
                                if (eff2 != null && effectFrames <= 0) throw new InvalidOperationException(
                                    "有 SE=" + useSe + " 却解不出特效帧（职业 " + useCls + " 技能 #" + useSkill + "）");
                                if (pw.CandidateCount <= 0) throw new InvalidOperationException("可选目标格为 0");
                                sb.AppendLine("combo OK : 职业 " + useCls + " 技能 #" + useSkill + " SE " + useSe +
                                              " 动作帧 " + casterFrames + " 特效帧 " + effectFrames +
                                              " 可选目标 " + pw.CandidateCount + " 格 默认目标 (" + pw.TargetCellX +
                                              "," + pw.TargetCellY + ") 距离 " + pw.TargetDistance +
                                              " 范围 " + useReach + "(最小" + useMinReach + ") 环数 " + useAoe +
                                              " 类别 " + useCat + "→图案 " + pw.PatternKind +
                                              " 覆盖 " + pw.FootprintCount + " 格 → " + ppath);
                            }
                            finally
                            {
                                if (eff2 != null) eff2.Close();
                                man2.Close();
                            }
                        }
                    }
                }
                catch (Exception pex)
                {
                    errors.Add("技能释放预览构造失败：" + pex);
                }
            }
            catch (Exception ex)
            {
                errors.Add("自检异常：" + ex);
            }
            finally
            {
                try { if (window != null) window.Close(); } catch (Exception) { }
            }

            sb.AppendLine(errors.Count == 0 ? "SMOKE: PASS" : "SMOKE: FAIL");
            foreach (string e in errors) sb.AppendLine("  - " + e);

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(logPath) ?? ".");
                File.WriteAllText(logPath, sb.ToString(), new UTF8Encoding(false));
                Console.WriteLine(sb.ToString());
            }
            catch (Exception)
            {
                // 日志写不出来时仍返回退出码
            }

            return errors.Count == 0 ? 0 : 1;
        }

        /// <summary>让 Dispatcher 处理一批消息（布局/渲染在 Show 之后需要它）。</summary>
        private static void Pump()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,
                new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            // 再让一轮 Loaded/布局跑完
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
        }

        private static string GetArg(string[] args, string name)
        {
            if (args == null) return null;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            }
            return null;
        }

        /// <summary>默认输出：&lt;repo&gt;\out\tmp\app-smoke\smoke.png（从 exe 位置向上找 editor\ShuiHuEdit.sln）。</summary>
        private static string DefaultOutputPath()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < 10 && dir != null; i++)
            {
                string marker = Path.Combine(dir, "editor", "ShuiHuEdit.sln");
                if (File.Exists(marker))
                {
                    return Path.Combine(dir, "out", "tmp", "app-smoke", "smoke.png");
                }
                DirectoryInfo parent = Directory.GetParent(dir);
                dir = parent == null ? null : parent.FullName;
            }
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "smoke.png");
        }
    }
}