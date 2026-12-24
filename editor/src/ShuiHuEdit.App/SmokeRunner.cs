using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ShuiHuEdit.App.Infrastructure;
using ShuiHuEdit.App.Services;
using ShuiHuEdit.App.ViewModels;
using ShuiHuEdit.App.Views;
using ShuiHuEdit.App.Views.Human;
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

                    // 技能字段释义自检：31 个字段（16 标量 + 5 段 × 3）都必须有功能说明，且不得含技术标记
                    int withHint = 0;
                    string[] techMarkers = { "+0x", "FUN_", "u8", "u16", "s16", "u32" };
                    for (int k = 0; k < ViewModels.Human.SkillFields.Count; k++)
                    {
                        string hint = ViewModels.Human.SkillFields.All[k].Tooltip;
                        if (string.IsNullOrWhiteSpace(hint)) continue;
                        withHint++;
                        for (int m = 0; m < techMarkers.Length; m++)
                        {
                            if (hint.IndexOf(techMarkers[m], StringComparison.Ordinal) >= 0)
                            {
                                throw new InvalidOperationException(
                                    "技能字段释义仍含技术标记 " + techMarkers[m] + "：" +
                                    ViewModels.Human.SkillFields.All[k].Label);
                            }
                        }
                    }
                    if (withHint != ViewModels.Human.SkillFields.Count)
                    {
                        throw new InvalidOperationException(
                            "技能字段释义缺失：" + withHint + "/" + ViewModels.Human.SkillFields.Count);
                    }
                    sb.AppendLine("field hints OK : " + withHint + "/" + ViewModels.Human.SkillFields.Count +
                                  " 个技能字段均有释义（无技术标记；示例「范围半径」：" +
                                  ViewModels.Human.SkillFields.All[10].Tooltip + "）");
                    string attackPowerHelp = ViewModels.Human.SkillFieldGuide.PowerHelp(3, 0);
                    string recoveryPowerHelp = ViewModels.Human.SkillFieldGuide.PowerHelp(8, 0);
                    string critHelp = ViewModels.Human.SkillFieldGuide.CritHelp(0);
                    string statusHelp = ViewModels.Human.SkillFieldGuide.StatusHelp(0);
                    if (attackPowerHelp.IndexOf("普通伤害", StringComparison.Ordinal) < 0 ||
                        attackPowerHelp.IndexOf("暴击伤害", StringComparison.Ordinal) < 0 ||
                        recoveryPowerHelp.IndexOf("回复量除数", StringComparison.Ordinal) < 0 ||
                        recoveryPowerHelp.IndexOf("0 会按 1 处理", StringComparison.Ordinal) < 0 ||
                        critHelp.IndexOf("每 +2", StringComparison.Ordinal) < 0 ||
                        statusHelp.IndexOf("状态1", StringComparison.Ordinal) < 0 ||
                        statusHelp.IndexOf("状态2", StringComparison.Ordinal) < 0 ||
                        ViewModels.Human.SkillFieldGuide.PowerWarning(8, 0)
                            .IndexOf("按 1 处理", StringComparison.Ordinal) < 0 ||
                        ViewModels.Human.SkillFieldGuide.PowerWarning(9, -1)
                            .IndexOf("负", StringComparison.Ordinal) < 0)
                    {
                        throw new InvalidOperationException(
                            "技能字段说明/告警缺少关键语义：" + attackPowerHelp + " | " +
                            recoveryPowerHelp + " | " + critHelp + " | " + statusHelp);
                    }
                    sb.AppendLine("skill semantics OK : 威力/暴击/附加状态 的说明与告警已指向统一语义层");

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
                        TextBox pabA = pabWin.FindName("HeaderABox") as TextBox;
                        TextBox pabB = pabWin.FindName("HeaderBBox") as TextBox;
                        TextBox pabC = pabWin.FindName("HeaderCBox") as TextBox;
                        CheckWheelRange(pabA, 0, 65535, "PAB A");
                        CheckWheelRange(pabB, 0, 65535, "PAB B");
                        CheckWheelRange(pabC, 0, 65535, "PAB C");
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

                                if (eff2 != null && useSe > 0)
                                {
                                    int[] segIds = { useSe, 0, useSe, useSe, useSe };
                                    var shape = new List<SkillOverlayShapeCell>
                                    {
                                        new SkillOverlayShapeCell(0, 0)
                                    };
                                    var pwo = new Views.Dialogs.SkillPlayPreviewWindow(
                                        pal2, man2, eff2, useCls, 0, useK,
                                        useSe - 1, useReach, useMinReach, useAoe, useCat,
                                        "smoke — 拓展有效值预览",
                                        "smoke：逐段 fx + 自定义形状",
                                        segIds, shape);
                                    pwo.WindowStartupLocation = WindowStartupLocation.Manual;
                                    pwo.Left = -20000;
                                    pwo.Top = -20000;
                                    pwo.ShowInTaskbar = false;
                                    pwo.Show();
                                    Pump();
                                    pwo.UpdateLayout();

                                    var oprb = new RenderTargetBitmap(
                                        (int)Math.Round(pwo.ActualWidth), (int)Math.Round(pwo.ActualHeight),
                                        96, 96, PixelFormats.Pbgra32);
                                    oprb.Render(pwo);
                                    var oenc = new PngBitmapEncoder();
                                    oenc.Frames.Add(BitmapFrame.Create(oprb));
                                    string opath = Path.Combine(
                                        Path.GetDirectoryName(outPath) ?? ".", "smoke-extend-preview.png");
                                    using (var ofs = new FileStream(opath, FileMode.Create, FileAccess.Write))
                                    {
                                        oenc.Save(ofs);
                                    }

                                    int segCount = pwo.SegmentCount;
                                    int seg0Effect = pwo.CurrentEffectId;
                                    bool customShape = pwo.HasCustomShape;
                                    int customFootprint = pwo.FootprintCount;
                                    pwo.SelectPreviewSegment(1);
                                    Pump();
                                    int seg1Effect = pwo.CurrentEffectId;
                                    int seg1Frames = pwo.EffectFrameCount;
                                    pwo.Close();
                                    if (segCount != 5) throw new InvalidOperationException(
                                        "逐段预览段数不是 5：" + segCount);
                                    if (seg0Effect != useSe) throw new InvalidOperationException(
                                        "逐段预览第 1 段特效号不符：" + seg0Effect + " vs " + useSe);
                                    if (seg1Effect != 0 || seg1Frames != 0) throw new InvalidOperationException(
                                        "逐段预览切到无特效段失败：fx " + seg1Effect + " 帧 " + seg1Frames);
                                    if (!customShape || customFootprint != 1) throw new InvalidOperationException(
                                        "自定义形状预览覆盖格数不符：" + customFootprint);
                                    sb.AppendLine("extend preview OK : 段 " + segCount +
                                                  " 第1段 fx " + seg0Effect + " 切段后 fx " + seg1Effect +
                                                  " 帧 " + seg1Frames + " 形状覆盖 " + customFootprint +
                                                  " 格 → " + opath);
                                }

                                // 阶段链预览：挑一个阶段 2 可解码的三阶段/两阶段技能，
                                // 验证阶段帧加载、假设目标切换与结算帧。
                                string gameExe = Path.Combine(gameDir3, "ShuiHu.exe");
                                if (eff2 != null && hum != null && File.Exists(gameExe))
                                {
                                    int sc = -1, ss = -1, sse = 0, sst1 = 0, sst2 = 0;
                                    for (int pass = 0; pass < 2 && sc < 0; pass++)
                                    {
                                        for (int c = 0; c < hum.Count && sc < 0; c++)
                                        {
                                            int sn = hum.SkillCount(c);
                                            for (int i = 0; i < sn; i++)
                                            {
                                                int se0 = hum.SkillAoe(c, i);
                                                int st1 = hum.SkillStage1Effect(c, i);
                                                int st2 = hum.SkillStage2Effect(c, i);
                                                if (se0 <= 0 || st2 <= 0) continue;
                                                if (pass == 0 && (st1 <= 0 || st2 <= 0)) continue;
                                                if (se0 - 1 >= eff2.Nb || eff2.FrameCount(se0 - 1) <= 0) continue;
                                                if (st1 > 0 && (st1 - 1 >= eff2.Nb || eff2.FrameCount(st1 - 1) <= 0)) continue;
                                                if (st2 - 1 >= eff2.Nb || eff2.FrameCount(st2 - 1) <= 0) continue;
                                                sc = c; ss = i; sse = se0; sst1 = st1; sst2 = st2;
                                                break;
                                            }
                                        }
                                    }

                                    if (sc < 0)
                                    {
                                        sb.AppendLine("stage chain SKIP : HUMAN.HUM 没有阶段 2 帧可解码的技能");
                                    }
                                    else
                                    {
                                        int[] sHits = EffectHitTable.LoadOriginal(gameExe);
                                        var sw = new Views.Dialogs.SkillPlayPreviewWindow(
                                            pal2, man2, eff2, sc, 0, hum.SkillAction(sc, ss),
                                            sse - 1, hum.SkillReach(sc, ss), hum.SkillMinReach(sc, ss),
                                            hum.SkillRange(sc, ss), hum.SkillCat(sc, ss),
                                            "smoke — 阶段链预览",
                                            "smoke：职业 " + sc + " 技能 #" + ss +
                                            " fx " + sse + " / fx2 " + sst1 + " / fx3 " + sst2,
                                            null, null, sst1, sst2, sHits);
                                        sw.WindowStartupLocation = WindowStartupLocation.Manual;
                                        sw.Left = -20000;
                                        sw.Top = -20000;
                                        sw.ShowInTaskbar = false;
                                        sw.Show();
                                        Pump();
                                        sw.UpdateLayout();

                                        int sBefore = sw.StageChainStepCount;
                                        int sStage2Frames = sw.Stage2FrameCount;
                                        int sSettlement = sw.StageSettlementFrame;
                                        sw.SetStageTargetAssumed(false);
                                        Pump();
                                        int sAfter = sw.StageChainStepCount;
                                        int sNoTargetSettlement = sw.StageSettlementFrame;
                                        string sSummary = sw.StageChainSummary;
                                        sw.Close();

                                        if (sStage2Frames <= 0) throw new InvalidOperationException(
                                            "阶段链预览：阶段 2 帧数为 " + sStage2Frames);
                                        if (sBefore <= sAfter) throw new InvalidOperationException(
                                            "阶段链预览：假定无目标后仍保留阶段 2 步骤（" +
                                            sBefore + " → " + sAfter + "）");
                                        if (sSettlement < 0) throw new InvalidOperationException(
                                            "阶段链预览：假定有目标时没有结算帧");
                                        if (string.IsNullOrEmpty(sSummary) ||
                                            sSummary.IndexOf("假定无合法目标", StringComparison.Ordinal) < 0)
                                            throw new InvalidOperationException(
                                                "阶段链预览：目标假设提示未更新：" + sSummary);
                                        sb.AppendLine("stage chain OK : 职业 " + sc + " 技能 #" + ss +
                                                      " 阶段 fx " + sse + "/" + sst1 + "/" + sst2 +
                                                      " 阶段2帧 " + sStage2Frames +
                                                      " 步骤 " + sBefore + "→" + sAfter +
                                                      " 结算帧+" + sSettlement + "→+" + sNoTargetSettlement +
                                                      " · " + sSummary);
                                    }
                                }
                                else
                                {
                                    sb.AppendLine("stage chain SKIP : 缺 ShuiHu.exe / HUMAN.HUM / EFFECT.LIB");
                                }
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

                // 「拓展修改」页签：在人物编辑页切到该页签并离屏渲染。
                // 自检只读：不执行保存/资源追加；验证真实文档视图、形状网格与基础页资源选择器。
                try
                {
                    NavItemViewModel humanNav = vm.NavItems.FirstOrDefault(n => n.Title == "人物编辑");
                    if (humanNav == null)
                    {
                        errors.Add("拓展修改页签自检找不到「人物编辑」页面");
                    }
                    else
                    {
                        vm.NavigateTo(humanNav);
                        Pump();
                        window.UpdateLayout();

                        Views.Human.SkillTreePanel skillPanel =
                            FindVisualChild<Views.Human.SkillTreePanel>(window);
                        if (skillPanel == null)
                        {
                            errors.Add("拓展修改页签自检找不到 SkillTreePanel");
                        }
                        else
                        {
                            if (skillPanel.BaseTabLabel != "基础修改" ||
                                skillPanel.OverlayTabLabel != "拓展修改")
                            {
                                throw new InvalidOperationException("页签标签不符：" +
                                    skillPanel.BaseTabLabel + " / " + skillPanel.OverlayTabLabel);
                            }
                            if (skillPanel.IsOverlayTabActive)
                                throw new InvalidOperationException("初始页签不是基础修改");

                            ViewModels.Human.SkillTreeViewModel baseVm =
                                skillPanel.DataContext as ViewModels.Human.SkillTreeViewModel;
                            if (baseVm == null || !baseVm.HasSelection)
                            {
                                sb.AppendLine("extend UI SKIP : 人物页没有可用的技能数据");
                            }
                            else
                            {
                                // 类别下拉：12 个功能标签 + 当前值兜底 + 选中说明；用真实 ComboBox 选择回写再还原。
                                ViewModels.Human.FieldEditor catEditor =
                                    baseVm.Fields[ViewModels.Human.SkillFields.CategoryFieldIndex];
                                if (!catEditor.HasChoices || catEditor.IsNumericInput || !catEditor.WheelSelectionEnabled)
                                    throw new InvalidOperationException("技能类别没有切到带滚轮切换的下拉框");
                                if (catEditor.Choices.Count < 12)
                                    throw new InvalidOperationException("技能类别候选不足 12 项：" + catEditor.Choices.Count);
                                for (int v = 0; v <= 11; v++)
                                {
                                    ViewModels.Human.FieldChoice choice =
                                        catEditor.Choices.FirstOrDefault(c => c.Value == v);
                                    if (choice == null)
                                        throw new InvalidOperationException("技能类别缺少候选 " + v);
                                    string expected = v + " · " + ShHuman.SkillCategoryLabel(v);
                                    if (!string.Equals(choice.Display, expected, StringComparison.Ordinal))
                                        throw new InvalidOperationException(
                                            "技能类别候选文案不符：" + choice.Display + "（应为 " + expected + "）");
                                }
                                int currentCategory = baseVm.Human.SkillCat(baseVm.ClassIndex, baseVm.SelectedIndex);
                                if (catEditor.SelectedChoice == null || catEditor.SelectedChoice.Value != currentCategory)
                                    throw new InvalidOperationException("技能类别下拉未选中当前值 " + currentCategory);

                                ComboBox catCombo =
                                    FindVisualChildByDataContext<ComboBox>(window, catEditor);
                                if (catCombo == null)
                                    throw new InvalidOperationException("找不到技能类别的下拉框控件");
                                if (catCombo.Items.Count != catEditor.Choices.Count)
                                    throw new InvalidOperationException("技能类别下拉控件与 VM 候选数不同步");
                                if (!ReferenceEquals(catCombo.SelectedItem, catEditor.SelectedChoice))
                                    throw new InvalidOperationException("技能类别下拉控件当前选中项与 VM 不同步");

                                if (currentCategory >= 0 && currentCategory <= 11)
                                {
                                    int[] targetValues = { 8, 10, 3 };
                                    string[] targetHints = { "气力回复", "逐格推进", "追加攻击阶段" };
                                    for (int k = 0; k < targetValues.Length; k++)
                                    {
                                        int targetIndex = -1;
                                        for (int i = 0; i < catEditor.Choices.Count; i++)
                                        {
                                            if (catEditor.Choices[i].Value != targetValues[k]) continue;
                                            targetIndex = i;
                                            break;
                                        }
                                        if (targetIndex < 0)
                                            throw new InvalidOperationException("技能类别找不到候选 " + targetValues[k]);
                                        catCombo.SelectedIndex = targetIndex;
                                        Pump();
                                        if (baseVm.Human.SkillCat(baseVm.ClassIndex, baseVm.SelectedIndex) != targetValues[k] ||
                                            catEditor.Value != targetValues[k])
                                            throw new InvalidOperationException(
                                                "技能类别下拉选择没有提交到数据：" + targetValues[k]);
                                        if (baseVm.CategoryDescription.IndexOf(targetHints[k], StringComparison.Ordinal) < 0)
                                            throw new InvalidOperationException(
                                                "技能类别说明缺少预期内容：" + targetHints[k] + " / " +
                                                baseVm.CategoryDescription);
                                    }

                                    int restoreIndex = -1;
                                    for (int i = 0; i < catEditor.Choices.Count; i++)
                                    {
                                        if (catEditor.Choices[i].Value != currentCategory) continue;
                                        restoreIndex = i;
                                        break;
                                    }
                                    if (restoreIndex < 0)
                                        throw new InvalidOperationException("技能类别找不到原始值 " + currentCategory);
                                    catCombo.SelectedIndex = restoreIndex;
                                    Pump();
                                    if (baseVm.Human.SkillCat(baseVm.ClassIndex, baseVm.SelectedIndex) != currentCategory ||
                                        baseVm.ChangedCount != 0)
                                        throw new InvalidOperationException("技能类别测试后未还原为原始值/无修改状态");
                                }

                                // 类别下拉滚轮：未聚焦不改；聚焦后向下=下一项、向上=上一项；到首尾不循环。
                                Keyboard.ClearFocus();
                                Pump();
                                int wheelOriginal = baseVm.Human.SkillCat(baseVm.ClassIndex, baseVm.SelectedIndex);
                                RaisePreviewMouseWheel(catCombo, -120);
                                Pump();
                                if (baseVm.Human.SkillCat(baseVm.ClassIndex, baseVm.SelectedIndex) != wheelOriginal)
                                    throw new InvalidOperationException("类别下拉框未聚焦时滚轮仍改动了类别");

                                window.Activate();
                                Pump();
                                catCombo.Focus();
                                Keyboard.Focus(catCombo);
                                Pump();
                                if (catCombo.IsKeyboardFocusWithin)
                                {
                                    catCombo.SelectedIndex = 0;
                                    Pump();
                                    RaisePreviewMouseWheel(catCombo, 120);
                                    Pump();
                                    if (catCombo.SelectedIndex != 0 ||
                                        baseVm.Human.SkillCat(baseVm.ClassIndex, baseVm.SelectedIndex) != 0)
                                        throw new InvalidOperationException("类别下拉框向上越过了第一项");

                                    int lastIndex = catCombo.Items.Count - 1;
                                    catCombo.SelectedIndex = lastIndex;
                                    Pump();
                                    RaisePreviewMouseWheel(catCombo, -120);
                                    Pump();
                                    if (catCombo.SelectedIndex != lastIndex ||
                                        baseVm.Human.SkillCat(baseVm.ClassIndex, baseVm.SelectedIndex) !=
                                        catEditor.Choices[lastIndex].Value)
                                        throw new InvalidOperationException("类别下拉框向下越过了最后一项");

                                    catCombo.SelectedIndex = 4;
                                    Pump();
                                    RaisePreviewMouseWheel(catCombo, -120);
                                    Pump();
                                    if (catCombo.SelectedIndex != 5 ||
                                        baseVm.Human.SkillCat(baseVm.ClassIndex, baseVm.SelectedIndex) !=
                                        catEditor.Choices[5].Value)
                                        throw new InvalidOperationException("类别下拉框滚轮向下没有切到下一项");
                                    RaisePreviewMouseWheel(catCombo, 120);
                                    Pump();
                                    if (catCombo.SelectedIndex != 4 ||
                                        baseVm.Human.SkillCat(baseVm.ClassIndex, baseVm.SelectedIndex) !=
                                        catEditor.Choices[4].Value)
                                        throw new InvalidOperationException("类别下拉框滚轮向上没有切回上一项");

                                    int originalIndex = -1;
                                    for (int i = 0; i < catEditor.Choices.Count; i++)
                                    {
                                        if (catEditor.Choices[i].Value != wheelOriginal) continue;
                                        originalIndex = i;
                                        break;
                                    }
                                    catCombo.SelectedIndex = originalIndex;
                                    Pump();
                                    if (baseVm.Human.SkillCat(baseVm.ClassIndex, baseVm.SelectedIndex) != wheelOriginal ||
                                        baseVm.ChangedCount != 0)
                                        throw new InvalidOperationException("类别下拉滚轮测试后未还原");
                                    sb.AppendLine("category wheel OK : 仅在聚焦后切换；上/下逐项、首尾不循环");
                                }
                                else
                                {
                                    sb.AppendLine("category wheel SKIP : 当前环境无法取得键盘焦点");
                                }
                                sb.AppendLine("category OK : 12 个功能标签下拉；当前 " + currentCategory +
                                              "；说明「" + baseVm.CategoryDescription + "」");
                                string endTriggerHint =
                                    ViewModels.Human.SkillFieldGuide.CategoryDescription(9);
                                string segmentTriggerHint =
                                    ViewModels.Human.SkillFieldGuide.CategoryDescription(11);
                                if (endTriggerHint.IndexOf("动作结束", StringComparison.Ordinal) < 0 ||
                                    endTriggerHint.IndexOf("段表不参与", StringComparison.Ordinal) < 0 ||
                                    segmentTriggerHint.IndexOf("段表触发帧", StringComparison.Ordinal) < 0 ||
                                    segmentTriggerHint.IndexOf("动作结束不自动", StringComparison.Ordinal) < 0)
                                    throw new InvalidOperationException("回复类别 9/11 的触发差异说明不完整");
                                sb.AppendLine("recovery category trigger OK : 9 动作结束自动触发；11 段表触发帧触发");

                                // 通用说明条的选择控制器：悬停优先、聚焦清除悬停、失焦保留悬停、重置。
                                object helpKeyA = new object();
                                object helpKeyB = new object();
                                object helpKeyC = new object();
                                object helpKeyD = new object();
                                var helpController = new FieldHelpController();
                                helpController.SetFocused(helpKeyA);
                                helpController.SetHovered(helpKeyB);
                                if (!ReferenceEquals(helpController.Active, helpKeyB))
                                    throw new InvalidOperationException("字段说明控制器未优先显示悬停字段");
                                helpController.SetFocused(helpKeyC);
                                if (!ReferenceEquals(helpController.Active, helpKeyC) ||
                                    helpController.Hovered != null)
                                    throw new InvalidOperationException("字段说明控制器聚焦时没有清除悬停");
                                helpController.SetHovered(helpKeyD);
                                helpController.SetFocused(null);
                                if (!ReferenceEquals(helpController.Active, helpKeyD))
                                    throw new InvalidOperationException("字段说明控制器失焦时没有保留悬停");
                                helpController.Reset();
                                if (helpController.Active != null || helpController.Focused != null ||
                                    helpController.Hovered != null)
                                    throw new InvalidOperationException("字段说明控制器重置失败");
                                sb.AppendLine(
                                    "field help controller OK : 悬停优先、聚焦清悬停、失焦保留悬停、重置");

                                // 字段语义层：行内徽标随类别切换；聚焦/失焦切换说明条；恢复技威力 0/负数告警。
                                ViewModels.Human.FieldEditor powerEditor =
                                    baseVm.Fields[ViewModels.Human.SkillFields.PowerFieldIndex];
                                ViewModels.Human.FieldEditor critEditor =
                                    baseVm.Fields[ViewModels.Human.SkillFields.CritFieldIndex];
                                ViewModels.Human.FieldEditor statusEditor =
                                    baseVm.Fields[ViewModels.Human.SkillFields.StatusFieldIndex];
                                TextBox powerBox = FindVisualChildByDataContext<TextBox>(window, powerEditor);
                                if (powerBox == null)
                                    throw new InvalidOperationException("找不到威力数值输入框");
                                Views.Controls.FieldHelpBar helpBar =
                                    skillPanel.FindName("BaseFieldHelp") as Views.Controls.FieldHelpBar;
                                if (helpBar == null)
                                    throw new InvalidOperationException("找不到通用字段说明条控件");
                                StackPanel powerRow = FindVisualAncestor<StackPanel>(powerBox);
                                TextBlock powerLabel = powerRow != null
                                    ? powerRow.Children.OfType<TextBlock>().FirstOrDefault()
                                    : null;
                                Border powerBadge = powerRow != null
                                    ? powerRow.Children.OfType<Border>().FirstOrDefault()
                                    : null;
                                TextBox statusBoxForHover =
                                    FindVisualChildByDataContext<TextBox>(window, statusEditor);
                                StackPanel statusRow = FindVisualAncestor<StackPanel>(statusBoxForHover);
                                // 段表行的 DataContext 是 SegmentRowViewModel，数值框按绑定路径找。
                                TextBox segFrameBox = FindTextBoxByBindingPath(window, "Frame.Text");
                                if (powerRow == null || powerLabel == null || powerBadge == null ||
                                    statusBoxForHover == null || statusRow == null || segFrameBox == null)
                                {
                                    throw new InvalidOperationException(
                                        "找不到基础字段行/徽标或逐段表数值框：" +
                                        (powerRow == null ? "行 " : "") +
                                        (powerLabel == null ? "标签 " : "") +
                                        (powerBadge == null ? "徽标 " : "") +
                                        (statusBoxForHover == null ? "状态框 " : "") +
                                        (statusRow == null ? "状态行 " : "") +
                                        (segFrameBox == null ? "段表框" : ""));
                                }
                                if (powerLabel.ToolTip != null || powerBox.ToolTip != null ||
                                    powerBadge.ToolTip != null || catCombo.ToolTip != null ||
                                    statusBoxForHover.ToolTip != null)
                                    throw new InvalidOperationException(
                                        "基础页字段仍挂有 ToolTip（应只由说明条显示）");
                                if (segFrameBox.ToolTip == null)
                                    throw new InvalidOperationException("逐段表字段提示不应随基础页一起移除");
                                sb.AppendLine(
                                    "field tooltip removed OK : 基础页字段标签/输入/下拉/徽标无 ToolTip；逐段表提示保留");
                                TextBlock segmentRangeHint =
                                    skillPanel.FindName("SegmentTriggerRangeHint") as TextBlock;
                                TextBlock segmentDirectionLegend =
                                    skillPanel.FindName("SegmentDirectionLegend") as TextBlock;
                                if (segmentRangeHint == null || segmentDirectionLegend == null)
                                    throw new InvalidOperationException("找不到段表动作帧提示或方向注释");
                                if (segmentDirectionLegend.Text.IndexOf("0 = 当前瞄准格", StringComparison.Ordinal) < 0 ||
                                    segmentDirectionLegend.Text.IndexOf("左转90°", StringComparison.Ordinal) < 0 ||
                                    segmentDirectionLegend.Text.IndexOf("正后方", StringComparison.Ordinal) < 0 ||
                                    segmentDirectionLegend.Text.IndexOf("右转90°", StringComparison.Ordinal) < 0)
                                    throw new InvalidOperationException("方向 0/1/2/3 的文字注释不完整");
                                sb.AppendLine(
                                    "segment direction legend OK : 0 瞄准格 / 1 左转90° / 2 正后方 / 3 右转90°；标注仅单体分支生效");
                                if (baseVm.OverlayWorkspace == null || baseVm.OverlayWorkspace.Inventory == null)
                                {
                                    sb.AppendLine("segment range SKIP : MAN 动作帧清单不可用");
                                }
                                else
                                {
                                    int segAction =
                                        baseVm.Human.SkillAction(baseVm.ClassIndex, baseVm.SelectedIndex);
                                    ManActionGroupInfo segGroup = null;
                                    IReadOnlyList<ManActionGroupInfo> segGroups =
                                        baseVm.OverlayWorkspace.Inventory.ActionGroups;
                                    for (int gi = 0; gi < segGroups.Count; gi++)
                                    {
                                        ManActionGroupInfo candidate = segGroups[gi];
                                        if (candidate.ClassIndex == baseVm.ClassIndex &&
                                            candidate.ActionCode == 0 && candidate.GroupIndex == segAction)
                                        {
                                            segGroup = candidate;
                                            break;
                                        }
                                    }
                                    if (segGroup == null || segGroup.MinFrameCount <= 0)
                                        throw new InvalidOperationException("找不到当前动作组的 MAN 帧数据");
                                    int segLimit = Math.Max(0, segGroup.MinFrameCount - 1);
                                    for (int si = 0; si < baseVm.Segments.Count; si++)
                                    {
                                        if (baseVm.Segments[si].Frame.Max != segLimit)
                                            throw new InvalidOperationException("触发帧上限没有按动作帧数设置");
                                    }
                                    if (segmentRangeHint.Text.IndexOf("四朝向帧数", StringComparison.Ordinal) < 0)
                                        throw new InvalidOperationException("段表上方缺少动作帧数提示");
                                    double wheelMax = NumericWheel.GetMaximum(segFrameBox);
                                    if (double.IsNaN(wheelMax) || (int)Math.Round(wheelMax) != segLimit)
                                        throw new InvalidOperationException(
                                            "触发帧滚轮上限没有跟随动作帧数：" + wheelMax);
                                    ViewModels.Human.FieldEditor segFrameEditor = baseVm.Segments[0].Frame;
                                    int oldSegFrame = segFrameEditor.Value;
                                    segFrameEditor.Text = (segLimit + 1)
                                        .ToString(System.Globalization.CultureInfo.InvariantCulture);
                                    if (segFrameEditor.Value != oldSegFrame || !segFrameEditor.IsError)
                                        throw new InvalidOperationException("超出动作帧数的触发帧没有被拒绝");
                                    segFrameEditor.SetValue(oldSegFrame);
                                    sb.AppendLine(
                                        "segment range OK : 动作块 k=" + segAction + "，最短朝向 " +
                                        segGroup.MinFrameCount + " 帧 → 触发帧上限 " + segLimit +
                                        "；滚轮上限与输入拒绝生效");

                                    ViewModels.Human.FieldEditor actionEditor =
                                        baseVm.Fields[ViewModels.Human.SkillFields.ActionFieldIndex];
                                    ViewModels.Human.FieldChoice originalActionChoice =
                                        actionEditor.SelectedChoice;
                                    if (originalActionChoice != null)
                                    {
                                        ManActionGroupInfo altGroup = null;
                                        ViewModels.Human.FieldChoice altChoice = null;
                                        for (int ci = 0; ci < actionEditor.Choices.Count; ci++)
                                        {
                                            ViewModels.Human.FieldChoice choice = actionEditor.Choices[ci];
                                            if (choice.Value == segAction) continue;
                                            ManActionGroupInfo found = null;
                                            for (int gi = 0; gi < segGroups.Count; gi++)
                                            {
                                                ManActionGroupInfo candidate = segGroups[gi];
                                                if (candidate.ClassIndex != baseVm.ClassIndex ||
                                                    candidate.ActionCode != 0 ||
                                                    candidate.GroupIndex != choice.Value) continue;
                                                found = candidate;
                                                break;
                                            }
                                            if (found == null || found.MinFrameCount <= 0 ||
                                                found.MinFrameCount == segGroup.MinFrameCount) continue;
                                            altGroup = found;
                                            altChoice = choice;
                                            break;
                                        }
                                        if (altChoice != null)
                                        {
                                            actionEditor.SelectedChoice = altChoice;
                                            Pump();
                                            int altLimit = Math.Max(0, altGroup.MinFrameCount - 1);
                                            if (baseVm.Segments[0].Frame.Max != altLimit ||
                                                baseVm.TriggerFrameHint.IndexOf(
                                                    "k=" + altChoice.Value, StringComparison.Ordinal) < 0)
                                                throw new InvalidOperationException(
                                                    "换动作块后触发帧上限没有更新");
                                            actionEditor.SelectedChoice = originalActionChoice;
                                            Pump();
                                            if (baseVm.Human.SkillAction(baseVm.ClassIndex, baseVm.SelectedIndex) !=
                                                    segAction ||
                                                baseVm.Segments[0].Frame.Max != segLimit)
                                                throw new InvalidOperationException(
                                                    "换动作块测试后触发帧上限或动作块没有恢复");
                                            sb.AppendLine(
                                                "segment range action-change OK : k=" + segAction + " → " +
                                                altChoice.Value + " 时触发帧上限 " + segLimit + " → " +
                                                altLimit + "，并恢复");
                                        }
                                    }
                                }
                                if (currentCategory >= 0 && currentCategory <= 11)
                                {
                                    int originalPower =
                                        baseVm.Human.SkillPower(baseVm.ClassIndex, baseVm.SelectedIndex);
                                    int originalCategory = currentCategory;
                                    int attackChoiceIndex = -1;
                                    int recoveryChoiceIndex = -1;
                                    int originalChoiceIndex = -1;
                                    for (int i = 0; i < catEditor.Choices.Count; i++)
                                    {
                                        int v = catEditor.Choices[i].Value;
                                        if (v == 3) attackChoiceIndex = i;
                                        if (v == 8) recoveryChoiceIndex = i;
                                        if (v == originalCategory) originalChoiceIndex = i;
                                    }
                                    if (attackChoiceIndex < 0 || recoveryChoiceIndex < 0 || originalChoiceIndex < 0)
                                        throw new InvalidOperationException("字段说明测试找不到类别候选");
                                    Keyboard.ClearFocus();
                                    Pump();

                                    // 攻击类 + 威力 0：没有恢复技告警，徽标应为「伤害加成」。
                                    catCombo.SelectedIndex = attackChoiceIndex;
                                    Pump();
                                    powerEditor.Text = "0";
                                    Pump();
                                    if (baseVm.HasPowerWarning)
                                        throw new InvalidOperationException("攻击类技能威力 0 不应出现恢复技告警");
                                    if (!string.Equals(powerEditor.Badge, "伤害加成", StringComparison.Ordinal) ||
                                        !string.Equals(critEditor.Badge,
                                            ViewModels.Human.SkillFieldGuide.CritBadge, StringComparison.Ordinal) ||
                                        !string.Equals(statusEditor.Badge,
                                            ViewModels.Human.SkillFieldGuide.StatusBadge, StringComparison.Ordinal))
                                        throw new InvalidOperationException("攻击类字段徽标不符合预期：" +
                                            powerEditor.Badge + " / " + critEditor.Badge + " / " + statusEditor.Badge);

                                    window.Activate();
                                    Pump();
                                    powerBox.Focus();
                                    Keyboard.Focus(powerBox);
                                    Pump();
                                    if (powerBox.IsKeyboardFocusWithin)
                                    {
                                        if (!string.Equals(baseVm.ContextHelpTitle, "字段说明", StringComparison.Ordinal) ||
                                            baseVm.ContextHelpText.IndexOf("普通伤害", StringComparison.Ordinal) < 0 ||
                                            baseVm.ContextHelpText.IndexOf("暴击伤害", StringComparison.Ordinal) < 0)
                                            throw new InvalidOperationException(
                                                "威力获得焦点后说明条没有切到攻击公式：" + baseVm.ContextHelpText);
                                        Keyboard.ClearFocus();
                                        Pump();
                                        if (!string.Equals(baseVm.ContextHelpTitle, "类别说明", StringComparison.Ordinal) ||
                                            baseVm.ContextHelpText.IndexOf("攻击", StringComparison.Ordinal) < 0)
                                            throw new InvalidOperationException(
                                                "离开字段后没有恢复类别说明：" + baseVm.ContextHelpTitle +
                                                " / " + baseVm.ContextHelpText);
                                    }
                                    else
                                    {
                                        baseVm.SetFocusedField(powerEditor);
                                        Pump();
                                        if (!string.Equals(baseVm.ContextHelpTitle, "字段说明", StringComparison.Ordinal) ||
                                            baseVm.ContextHelpText.IndexOf("普通伤害", StringComparison.Ordinal) < 0)
                                            throw new InvalidOperationException(
                                                "威力字段说明没有攻击公式：" + baseVm.ContextHelpText);
                                        baseVm.SetFocusedField(null);
                                        Pump();
                                        if (!string.Equals(baseVm.ContextHelpTitle, "类别说明", StringComparison.Ordinal))
                                            throw new InvalidOperationException(
                                                "离开字段（直接设置）后没有恢复类别说明");
                                    }

                                    // 回复类 + 威力 0 / 负数：徽标、说明和告警都应切换。
                                    catCombo.SelectedIndex = recoveryChoiceIndex;
                                    Pump();
                                    if (!string.Equals(powerEditor.Badge, "回复除数", StringComparison.Ordinal))
                                        throw new InvalidOperationException(
                                            "回复类威力徽标不是「回复除数」：" + powerEditor.Badge);
                                    if (!baseVm.HasPowerWarning ||
                                        baseVm.PowerWarningText.IndexOf("按 1 处理", StringComparison.Ordinal) < 0)
                                        throw new InvalidOperationException(
                                            "回复类威力 0 没有给出按 1 处理告警：" + baseVm.PowerWarningText);
                                    baseVm.SetFocusedField(powerEditor);
                                    Pump();
                                    if (!string.Equals(baseVm.ContextHelpTitle, "字段说明", StringComparison.Ordinal) ||
                                        baseVm.ContextHelpText.IndexOf("回复量除数", StringComparison.Ordinal) < 0)
                                        throw new InvalidOperationException(
                                            "回复类威力说明没有切换到除数语义：" + baseVm.ContextHelpText);
                                    window.UpdateLayout();
                                    if (!string.Equals(helpBar.Title, baseVm.ContextHelpTitle,
                                            StringComparison.Ordinal) ||
                                        !string.Equals(helpBar.Text, baseVm.ContextHelpText,
                                            StringComparison.Ordinal) ||
                                        !string.Equals(helpBar.WarningText, baseVm.PowerWarningText,
                                            StringComparison.Ordinal) ||
                                        !helpBar.IsOpen || !helpBar.HasWarning ||
                                        !ReferenceEquals(helpBar.DataContext, baseVm))
                                    {
                                        throw new InvalidOperationException(
                                            "通用说明条控件没有随 ViewModel 刷新：" +
                                            helpBar.Title + " / " + helpBar.Text + " / " +
                                            helpBar.WarningText + " / open=" + helpBar.IsOpen +
                                            " / warning=" + helpBar.HasWarning);
                                    }
                                    int fieldHelpWidth = (int)Math.Round(window.ActualWidth);
                                    int fieldHelpHeight = (int)Math.Round(window.ActualHeight);
                                    var fieldHelpBitmap = new RenderTargetBitmap(
                                        fieldHelpWidth, fieldHelpHeight, 96, 96, PixelFormats.Pbgra32);
                                    fieldHelpBitmap.Render(window);
                                    var fieldHelpEncoder = new PngBitmapEncoder();
                                    fieldHelpEncoder.Frames.Add(BitmapFrame.Create(fieldHelpBitmap));
                                    string fieldHelpPath = Path.Combine(
                                        Path.GetDirectoryName(outPath) ?? ".", "smoke-field-help.png");
                                    using (var fieldHelpStream = new FileStream(
                                        fieldHelpPath, FileMode.Create, FileAccess.Write))
                                    {
                                        fieldHelpEncoder.Save(fieldHelpStream);
                                    }
                                    baseVm.SetFocusedField(null);
                                    Pump();
                                    if (!string.Equals(baseVm.ContextHelpTitle, "类别说明", StringComparison.Ordinal) ||
                                        baseVm.ContextHelpText.IndexOf("气力回复", StringComparison.Ordinal) < 0)
                                        throw new InvalidOperationException(
                                            "回复类离开字段后没有恢复类别说明：" + baseVm.ContextHelpText);

                                    powerEditor.Text = "-1";
                                    Pump();
                                    if (baseVm.PowerWarningText.IndexOf("负", StringComparison.Ordinal) < 0)
                                        throw new InvalidOperationException(
                                            "回复类威力负数没有告警：" + baseVm.PowerWarningText);

                                    // 还原原类别/威力，随后检查脏标记归零。
                                    powerEditor.Text =
                                        originalPower.ToString(System.Globalization.CultureInfo.InvariantCulture);
                                    Pump();
                                    catCombo.SelectedIndex = originalChoiceIndex;
                                    Pump();
                                    Keyboard.ClearFocus();
                                    Pump();
                                    baseVm.SetFocusedField(null);
                                    Pump();
                                    if (baseVm.Human.SkillPower(baseVm.ClassIndex, baseVm.SelectedIndex) != originalPower ||
                                        baseVm.Human.SkillCat(baseVm.ClassIndex, baseVm.SelectedIndex) != originalCategory ||
                                        baseVm.ChangedCount != 0)
                                        throw new InvalidOperationException("字段说明测试后未还原技能数据/脏标记");

                                    // 鼠标悬停与键盘焦点联动：悬停显示该字段说明；离开后回焦点字段/类别说明。
                                    baseVm.SetHoveredField(null);
                                    baseVm.SetFocusedField(null);
                                    Keyboard.ClearFocus();
                                    Pump();
                                    if (!string.Equals(baseVm.ContextHelpTitle, "类别说明", StringComparison.Ordinal) ||
                                        !string.Equals(baseVm.ContextHelpText, baseVm.CategoryDescription,
                                            StringComparison.Ordinal))
                                        throw new InvalidOperationException("悬停测试前没有回到类别说明");
                                    RaiseMouseEnter(powerRow);
                                    Pump();
                                    if (!string.Equals(baseVm.ContextHelpTitle, "字段说明", StringComparison.Ordinal) ||
                                        baseVm.ContextHelpText.IndexOf("威力", StringComparison.Ordinal) < 0)
                                        throw new InvalidOperationException(
                                            "悬停威力字段没有显示威力说明：" + baseVm.ContextHelpTitle +
                                            " / " + baseVm.ContextHelpText);
                                    window.UpdateLayout();
                                    if (!string.Equals(helpBar.Text, baseVm.ContextHelpText,
                                            StringComparison.Ordinal))
                                        throw new InvalidOperationException("悬停时说明条界面文字没有刷新");
                                    RaiseMouseLeave(powerRow);
                                    Pump();
                                    if (!string.Equals(baseVm.ContextHelpTitle, "类别说明", StringComparison.Ordinal) ||
                                        !string.Equals(baseVm.ContextHelpText, baseVm.CategoryDescription,
                                            StringComparison.Ordinal))
                                        throw new InvalidOperationException("鼠标离开字段后没有恢复类别说明");

                                    // 焦点字段是鼠标离开后的回退；悬停另一个字段时悬停优先。
                                    baseVm.SetFocusedField(powerEditor);
                                    Pump();
                                    RaiseMouseEnter(statusRow);
                                    Pump();
                                    if (!string.Equals(baseVm.ContextHelpTitle, "字段说明", StringComparison.Ordinal) ||
                                        baseVm.ContextHelpText.IndexOf("附加状态%", StringComparison.Ordinal) < 0)
                                        throw new InvalidOperationException(
                                            "悬停附加状态%时没有覆盖威力焦点说明：" + baseVm.ContextHelpText);
                                    RaiseMouseLeave(statusRow);
                                    Pump();
                                    if (!string.Equals(baseVm.ContextHelpTitle, "字段说明", StringComparison.Ordinal) ||
                                        baseVm.ContextHelpText.IndexOf("威力", StringComparison.Ordinal) < 0)
                                        throw new InvalidOperationException(
                                            "鼠标离开附加状态%后没有回到威力焦点说明：" + baseVm.ContextHelpText);
                                    baseVm.SetFocusedField(null);
                                    Pump();
                                    if (!string.Equals(baseVm.ContextHelpTitle, "类别说明", StringComparison.Ordinal) ||
                                        baseVm.ChangedCount != 0)
                                        throw new InvalidOperationException("悬停/焦点测试后没有恢复类别说明或出现脏标记");

                                    sb.AppendLine(
                                        "field help OK : 徽标、悬停/焦点说明、离开恢复、无基础字段 ToolTip 与回复技威力 0/负数告警均已校验");
                                }

                                // 方案 B：来源选择器列出全部职业的具体技能记录，支持筛选/搜索/预览；
                                // 加载整条技能只改内存，可由面板快照还原。
                                Button loadSkillBtn = skillPanel.FindName("BtnLoadWholeSkill") as Button;
                                if (loadSkillBtn == null)
                                    throw new InvalidOperationException("找不到「加载整条技能」入口按钮");
                                ViewModels.Human.FieldEditor sidEditor =
                                    baseVm.Fields[ViewModels.Human.SkillFields.SidFieldIndex];
                                ViewModels.Human.FieldEditor categoryEditor =
                                    baseVm.Fields[ViewModels.Human.SkillFields.CategoryFieldIndex];
                                WrapPanel sidRow = skillPanel.FindName("SidFieldRow") as WrapPanel;
                                StackPanel statusFieldRow = skillPanel.FindName("StatusFieldRow") as StackPanel;
                                TextBox sidValueBox = skillPanel.FindName("SidValueBox") as TextBox;
                                if (sidRow == null || sidValueBox == null || !ReferenceEquals(sidRow.DataContext, sidEditor) ||
                                    !ReferenceEquals(loadSkillBtn.DataContext, sidEditor) ||
                                    !ReferenceEquals(FindVisualAncestor<WrapPanel>(loadSkillBtn), sidRow) ||
                                    statusFieldRow == null || !ReferenceEquals(statusFieldRow.DataContext, statusEditor))
                                    throw new InvalidOperationException("首行没有同时显示只读技能号与附加状态%");
                                if (sidEditor.IsEnabled || sidValueBox.IsEnabled || !loadSkillBtn.IsEnabled ||
                                    !categoryEditor.IsEnabled)
                                    throw new InvalidOperationException(
                                        "技能号应只读，其它字段应可编辑：" + sidEditor.IsEnabled + "/" +
                                        sidValueBox.IsEnabled);
                                string[] expectedGridLabels =
                                {
                                    "动作块", "学习等级", "类别", "隐藏技", "特效号/SE", "气力消耗",
                                    "阶段1特效", "威力", "阶段2特效", "命中", "射程", "暴击",
                                    "范围半径", "最小射程"
                                };
                                if (baseVm.Fields.Count != 16 || baseVm.GridFields.Count != expectedGridLabels.Length ||
                                    baseVm.GridFields.Contains(sidEditor) || baseVm.GridFields.Contains(statusEditor) ||
                                    !baseVm.GridFields.Contains(categoryEditor))
                                    throw new InvalidOperationException("技能号/附加状态%未从字段网格首行拆出，或类别未回到字段网格");
                                for (int f = 0; f < expectedGridLabels.Length; f++)
                                {
                                    if (!string.Equals(baseVm.GridFields[f].Label, expectedGridLabels[f],
                                            StringComparison.Ordinal))
                                        throw new InvalidOperationException(
                                            "字段网格配对没有恢复：" + f + " → " + baseVm.GridFields[f].Label);
                                }
                                var panelButtons = new List<Button>();
                                CollectVisualChildren(skillPanel, panelButtons);
                                int loadButtonCount = panelButtons.Count(b =>
                                    string.Equals(b.Content as string, "加载整条技能…", StringComparison.Ordinal));
                                int legacyButtonCount = panelButtons.Count(b =>
                                    string.Equals(b.Content as string, "整条导入…", StringComparison.Ordinal));
                                if (loadButtonCount != 1 || legacyButtonCount != 0)
                                    throw new InvalidOperationException(
                                        "整条技能入口不唯一：加载=" + loadButtonCount + "，旧整条导入=" +
                                        legacyButtonCount);
                                baseVm.SetHoveredField(null);
                                baseVm.SetFocusedField(null);
                                Pump();
                                RaiseMouseEnter(sidRow);
                                Pump();
                                if (!string.Equals(baseVm.ContextHelpTitle, "字段说明", StringComparison.Ordinal) ||
                                    baseVm.ContextHelpText.IndexOf("不能单独修改", StringComparison.Ordinal) < 0)
                                    throw new InvalidOperationException(
                                        "悬停只读技能号时没有显示只读说明：" + baseVm.ContextHelpText);
                                RaiseMouseLeave(sidRow);
                                Pump();
                                if (!string.Equals(baseVm.ContextHelpTitle, "类别说明", StringComparison.Ordinal))
                                    throw new InvalidOperationException("离开只读技能号后没有恢复类别说明");
                                sb.AppendLine(
                                    "skill sid row OK : 技能号只读置灰；唯一「加载整条技能…」紧邻技能号；鼠标悬停说明正常");
                                sb.AppendLine(
                                    "field grid OK : 首行只读技能号+附加状态%；左列自上而下为 动作块/类别/特效号/阶段1特效/阶段2特效/射程/范围半径，其余字段在右列");
                                int totalSkillRecords = 0;
                                for (int c = 0; c < baseVm.Human.Count; c++)
                                {
                                    int sc = baseVm.Human.SkillCount(c);
                                    if (sc > ShHuman.SkillMax) sc = ShHuman.SkillMax;
                                    totalSkillRecords += sc;
                                }
                                Views.Dialogs.SkillImportWindow picker = null;
                                Views.Dialogs.SkillImportWindow.SkillPickRow sourceRow = null;
                                try
                                {
                                    picker = new Views.Dialogs.SkillImportWindow(
                                        baseVm.Human, baseVm.ClassIndex, baseVm.SelectedIndex,
                                        baseVm.SelectedInfo)
                                    {
                                        WindowStartupLocation = WindowStartupLocation.Manual,
                                        Left = -20000, Top = -20000, ShowInTaskbar = false
                                    };
                                    picker.Show();
                                    Pump();
                                    picker.UpdateLayout();
                                    ListBox pickList = picker.FindName("LstSkill") as ListBox;
                                    ComboBox pickClass = picker.FindName("CmbClass") as ComboBox;
                                    TextBox pickSearch = picker.FindName("SearchBox") as TextBox;
                                    TextBlock pickPreview = picker.FindName("TxtPreview") as TextBlock;
                                    TextBlock pickCount = picker.FindName("TxtCount") as TextBlock;
                                    if (pickList == null || pickClass == null || pickSearch == null ||
                                        pickPreview == null || pickCount == null)
                                        throw new InvalidOperationException("来源选择器缺少必要控件");
                                    if (totalSkillRecords < 1 || pickList.Items.Count != totalSkillRecords ||
                                        pickClass.Items.Count != baseVm.Human.Count + 1 ||
                                        pickClass.SelectedIndex != 0)
                                        throw new InvalidOperationException(
                                            "来源选择器未列出全部记录：" + pickList.Items.Count + "/" +
                                            totalSkillRecords + "，职业筛选 " + pickClass.Items.Count);

                                    var allPickRows = pickList.Items
                                        .Cast<Views.Dialogs.SkillImportWindow.SkillPickRow>().ToList();
                                    string firstDisplay = allPickRows[0].Display;
                                    pickSearch.Text = firstDisplay;
                                    Pump();
                                    if (pickList.Items.Count <= 0 || pickList.Items.Count >= totalSkillRecords)
                                        throw new InvalidOperationException(
                                            "来源搜索没有缩小列表：" + pickList.Items.Count);
                                    pickSearch.Text = string.Empty;
                                    Pump();
                                    if (pickList.Items.Count != totalSkillRecords)
                                        throw new InvalidOperationException("清空搜索后来源列表没有恢复");

                                    pickClass.SelectedIndex = 1;
                                    Pump();
                                    int expectedClassCount = baseVm.Human.SkillCount(0);
                                    if (expectedClassCount > ShHuman.SkillMax)
                                        expectedClassCount = ShHuman.SkillMax;
                                    if (pickList.Items.Count != expectedClassCount ||
                                        pickList.Items.Cast<Views.Dialogs.SkillImportWindow.SkillPickRow>()
                                            .Any(r => r.Cls != 0))
                                        throw new InvalidOperationException("来源职业筛选结果不正确");
                                    pickClass.SelectedIndex = 0;
                                    Pump();
                                    if (pickList.Items.Count != totalSkillRecords)
                                        throw new InvalidOperationException("切回全部职业后来源列表没有恢复");

                                    int currentTargetSid =
                                        baseVm.Human.SkillSid(baseVm.ClassIndex, baseVm.SelectedIndex);
                                    sourceRow = pickList.Items
                                        .Cast<Views.Dialogs.SkillImportWindow.SkillPickRow>()
                                        .FirstOrDefault(r => r.Sid != currentTargetSid);
                                    if (sourceRow == null)
                                        throw new InvalidOperationException("来源选择器里没有不同 SID 的记录");
                                    pickList.SelectedItem = sourceRow;
                                    Pump();
                                    if (picker.SourceClass != sourceRow.Cls ||
                                        picker.SourceSkillIndex != sourceRow.Index ||
                                        pickPreview.Text.IndexOf(
                                            NamesData.SkillName(sourceRow.Sid),
                                            StringComparison.Ordinal) < 0)
                                        throw new InvalidOperationException(
                                            "来源选择没有同步到 SourceClass/预览：" +
                                            picker.SourceClass + "/" + picker.SourceSkillIndex);
                                    int pickerWidth = (int)Math.Round(picker.ActualWidth);
                                    int pickerHeight = (int)Math.Round(picker.ActualHeight);
                                    if (pickerWidth <= 0 || pickerHeight <= 0)
                                        throw new InvalidOperationException("来源选择器尺寸非法");
                                    var pickerBitmap = new RenderTargetBitmap(
                                        pickerWidth, pickerHeight, 96, 96, PixelFormats.Pbgra32);
                                    pickerBitmap.Render(picker);
                                    var pickerEncoder = new PngBitmapEncoder();
                                    pickerEncoder.Frames.Add(BitmapFrame.Create(pickerBitmap));
                                    string pickerPath = Path.Combine(
                                        Path.GetDirectoryName(outPath) ?? ".", "smoke-skill-picker.png");
                                    using (var pickerStream = new FileStream(
                                        pickerPath, FileMode.Create, FileAccess.Write))
                                    {
                                        pickerEncoder.Save(pickerStream);
                                    }
                                    sb.AppendLine(
                                        "skill load picker OK : " + totalSkillRecords +
                                        " 条具体来源；职业筛选/搜索/预览；选中 职业 " + sourceRow.Cls +
                                        " 技能 " + (sourceRow.Index + 1) + "（SID " + sourceRow.Sid +
                                        "）→ " + pickerPath);
                                }
                                finally
                                {
                                    if (picker != null) picker.Close();
                                }
                                Pump();

                                if (sourceRow == null)
                                    throw new InvalidOperationException("来源选择器没有可测试的来源记录");
                                int targetSidBefore =
                                    baseVm.Human.SkillSid(baseVm.ClassIndex, baseVm.SelectedIndex);
                                int sourceCat = baseVm.Human.SkillCat(sourceRow.Cls, sourceRow.Index);
                                int sourcePower = baseVm.Human.SkillPower(sourceRow.Cls, sourceRow.Index);
                                if (!baseVm.ImportFrom(sourceRow.Cls, sourceRow.Index))
                                    throw new InvalidOperationException("整条技能导入返回失败");
                                if (baseVm.Human.SkillSid(baseVm.ClassIndex, baseVm.SelectedIndex) !=
                                        sourceRow.Sid ||
                                    baseVm.Human.SkillCat(baseVm.ClassIndex, baseVm.SelectedIndex) != sourceCat ||
                                    baseVm.Human.SkillPower(baseVm.ClassIndex, baseVm.SelectedIndex) != sourcePower ||
                                    baseVm.ChangedCount == 0)
                                    throw new InvalidOperationException("整条技能导入没有覆盖完整记录或未标脏");
                                baseVm.ResetWindowEdits();
                                Pump();
                                if (baseVm.Human.SkillSid(baseVm.ClassIndex, baseVm.SelectedIndex) !=
                                        targetSidBefore ||
                                    baseVm.ChangedCount != 0)
                                    throw new InvalidOperationException("加载整条技能后无法由面板快照还原原记录");
                                Keyboard.ClearFocus();
                                baseVm.SetFocusedField(null);
                                baseVm.SetHoveredField(null);
                                Pump();

                                // 数值框滚轮：未聚焦不改；聚焦后 ±1；到达范围边界不再变化。
                                if (NumericWheel.GetStepForModifiers(ModifierKeys.None) != 1 ||
                                    NumericWheel.GetStepForModifiers(ModifierKeys.Shift) != 10 ||
                                    NumericWheel.GetStepForModifiers(ModifierKeys.Control) != 100 ||
                                    NumericWheel.GetStepForModifiers(ModifierKeys.Shift | ModifierKeys.Control) != 100)
                                    throw new InvalidOperationException("数值滚轮步长不符合 1/10/100 约定");

                                ViewModels.Human.FieldEditor costEditor = baseVm.Fields[4];
                                if (!string.Equals(costEditor.Label, "气力消耗", StringComparison.Ordinal))
                                    throw new InvalidOperationException("基础页字段顺序意外变化：" + costEditor.Label);
                                TextBox costBox = FindVisualChildByDataContext<TextBox>(window, costEditor);
                                if (costBox == null)
                                    throw new InvalidOperationException("找不到气力消耗数值输入框");

                                int costOriginal = baseVm.Human.SkillCost(baseVm.ClassIndex, baseVm.SelectedIndex);
                                int costDisplayOriginal = costEditor.Value;
                                Keyboard.ClearFocus();
                                Pump();
                                RaisePreviewMouseWheel(costBox, -120);
                                Pump();
                                if (costEditor.Value != costDisplayOriginal ||
                                    baseVm.Human.SkillCost(baseVm.ClassIndex, baseVm.SelectedIndex) != costOriginal)
                                    throw new InvalidOperationException("数值输入框未聚焦时滚轮仍改动了数值");

                                window.Activate();
                                Pump();
                                costBox.Focus();
                                Keyboard.Focus(costBox);
                                Pump();
                                if (costBox.IsKeyboardFocusWithin)
                                {
                                    int direction = costEditor.Value < costEditor.Max ? 1 : -1;
                                    RaisePreviewMouseWheel(costBox, direction > 0 ? 120 : -120);
                                    Pump();
                                    int expectedCost = costOriginal + direction;
                                    if (costEditor.Value != expectedCost ||
                                        baseVm.Human.SkillCost(baseVm.ClassIndex, baseVm.SelectedIndex) != expectedCost)
                                        throw new InvalidOperationException("数值输入框聚焦后滚轮调整没有提交");
                                    RaisePreviewMouseWheel(costBox, direction > 0 ? -120 : 120);
                                    Pump();
                                    if (costEditor.Value != costOriginal ||
                                        baseVm.Human.SkillCost(baseVm.ClassIndex, baseVm.SelectedIndex) != costOriginal)
                                        throw new InvalidOperationException("数值输入框滚轮反向后未回到原值");

                                    costEditor.SetValue(costEditor.Max);
                                    Pump();
                                    RaisePreviewMouseWheel(costBox, 120);
                                    Pump();
                                    if (costEditor.Value != costEditor.Max ||
                                        baseVm.Human.SkillCost(baseVm.ClassIndex, baseVm.SelectedIndex) != costOriginal)
                                        throw new InvalidOperationException("数值输入框滚轮越过了字段上限");
                                    costEditor.SetValue(costOriginal);
                                    Pump();
                                    Keyboard.ClearFocus();
                                    Pump();
                                    if (costEditor.Value != costOriginal || baseVm.ChangedCount != 0)
                                        throw new InvalidOperationException("数值滚轮测试后未还原");
                                    sb.AppendLine("numeric wheel OK : 焦点生效；普通滚动 ±1；范围边界夹紧（步长 None/Shift/Ctrl = 1/10/100）");
                                }
                                else
                                {
                                    sb.AppendLine("numeric wheel SKIP : 当前环境无法取得键盘焦点");
                                }

                                ViewModels.Human.FieldEditor stage1Editor =
                                    baseVm.Fields[ViewModels.Human.SkillFields.Stage1EffectFieldIndex];
                                if (!string.Equals(stage1Editor.Label, "阶段1特效", StringComparison.Ordinal))
                                    throw new InvalidOperationException("基础页阶段1特效字段标签意外变化：" + stage1Editor.Label);
                                if (baseVm.OverlayWorkspace != null && baseVm.OverlayWorkspace.Inventory != null)
                                {
                                    System.Windows.Controls.ComboBox stage1Combo =
                                        FindVisualChildByDataContext<System.Windows.Controls.ComboBox>(window, stage1Editor);
                                    if (stage1Combo == null)
                                        throw new InvalidOperationException("找不到基础页阶段1特效下拉框");
                                    int originalStage1 =
                                        baseVm.Human.SkillStage1Effect(baseVm.ClassIndex, baseVm.SelectedIndex);
                                    ViewModels.Human.FieldChoice alternative =
                                        stage1Editor.Choices.FirstOrDefault(c => c.Value != originalStage1);
                                    if (alternative == null)
                                        throw new InvalidOperationException("基础页阶段1特效没有可切换的原版候选");
                                    stage1Combo.SelectedItem = alternative;
                                    Pump();
                                    if (baseVm.Human.SkillStage1Effect(baseVm.ClassIndex, baseVm.SelectedIndex) != alternative.Value ||
                                        stage1Editor.Value != alternative.Value)
                                        throw new InvalidOperationException("基础页阶段1特效下拉没有写入原版 HUMAN.HUM 字段");
                                    ViewModels.Human.FieldChoice originalChoice =
                                        stage1Editor.Choices.FirstOrDefault(c => c.Value == originalStage1);
                                    if (originalChoice == null)
                                        throw new InvalidOperationException("基础页阶段1特效无法还原原值");
                                    stage1Combo.SelectedItem = originalChoice;
                                    Pump();
                                    if (baseVm.Human.SkillStage1Effect(baseVm.ClassIndex, baseVm.SelectedIndex) != originalStage1 ||
                                        stage1Editor.Value != originalStage1 || baseVm.ChangedCount != 0)
                                        throw new InvalidOperationException("基础页阶段1特效还原后仍有脏修改");
                                    sb.AppendLine("base stage fields OK : 基础页阶段1/2特效可选择原版特效并写回原版字段");
                                }

                                skillPanel.SelectOverlayTab();
                                Pump();
                                window.UpdateLayout();

                                if (!skillPanel.IsOverlayTabActive)
                                    throw new InvalidOperationException("切换到拓展修改页签后未显示拓展内容");

                                var extendVm = skillPanel.OverlayVm;
                                if (extendVm == null)
                                    throw new InvalidOperationException("拓展修改页的 DataContext 类型不正确");
                                if (extendVm.Segments.Count != 5)
                                    throw new InvalidOperationException("拓展修改段数不是 5：" + extendVm.Segments.Count);
                                if (skillPanel.OverlayControl.ShapeCellTotal != 225)
                                    throw new InvalidOperationException("形状网格总格数不是 225：" +
                                        skillPanel.OverlayControl.ShapeCellTotal);
                                int selectedShape = skillPanel.OverlayControl.SelectedShapeCellCount;
                                if (selectedShape != extendVm.ShapeCellCount - extendVm.OutsideGridShapeCellCount)
                                    throw new InvalidOperationException("形状网格与模型不同步：网格选中 " + selectedShape +
                                        " / 模型 " + extendVm.ShapeCellCount + " / 网格外 " + extendVm.OutsideGridShapeCellCount);
                                if (baseVm.OverlayWorkspace != null && baseVm.OverlayWorkspace.Inventory != null)
                                {
                                    if (!baseVm.Fields[ViewModels.Human.SkillFields.ActionFieldIndex].HasChoices ||
                                        !baseVm.Fields[ViewModels.Human.SkillFields.EffectFieldIndex].HasChoices ||
                                        !baseVm.Fields[ViewModels.Human.SkillFields.Stage1EffectFieldIndex].HasChoices ||
                                        !baseVm.Fields[ViewModels.Human.SkillFields.Stage2EffectFieldIndex].HasChoices)
                                        throw new InvalidOperationException("基础页动作块/特效号/阶段1/2特效没有切到原版资源选择器");
                                }
                                if (baseVm.OverlayWorkspace != null && baseVm.OverlayWorkspace.IsDirty)
                                    throw new InvalidOperationException("仅打开拓展页就产生了未保存修改（绑定回写/模型自变更）");
                                System.Windows.Controls.ComboBox cmbAction =
                                    skillPanel.OverlayControl.FindName("CmbAction") as System.Windows.Controls.ComboBox;
                                System.Windows.Controls.ComboBox cmbEffect =
                                    skillPanel.OverlayControl.FindName("CmbEffect") as System.Windows.Controls.ComboBox;
                                System.Windows.Controls.ComboBox cmbStage1Effect =
                                    skillPanel.OverlayControl.FindName("CmbStage1Effect") as System.Windows.Controls.ComboBox;
                                System.Windows.Controls.ComboBox cmbStage2Effect =
                                    skillPanel.OverlayControl.FindName("CmbStage2Effect") as System.Windows.Controls.ComboBox;
                                if (extendVm.CanEdit && cmbAction == null &&
                                    extendVm.ActionChoices.Any(c => c.Value >= 0))
                                    throw new InvalidOperationException("找不到拓展页新增动作组下拉框");
                                if (extendVm.CanEdit && cmbEffect == null &&
                                    extendVm.EffectChoices.Any(c => c.Value >= 0))
                                    throw new InvalidOperationException("找不到拓展页新增特效下拉框");
                                if (extendVm.CanEdit && (cmbStage1Effect == null || cmbStage2Effect == null))
                                    throw new InvalidOperationException("找不到拓展页阶段 1/2 特效下拉框");
                                if (extendVm.CanEdit && cmbAction != null)
                                {
                                    var newAction = extendVm.ActionChoices.FirstOrDefault(c => c.Value >= 0);
                                    int currentAction = extendVm.SelectedActionChoice == null
                                        ? -1 : extendVm.SelectedActionChoice.Value;
                                    if (newAction != null && (currentAction == -1 || currentAction == newAction.Value))
                                    {
                                        if (currentAction == -1)
                                        {
                                            cmbAction.SelectedItem = newAction;
                                            Pump();
                                            if (extendVm.SelectedActionChoice == null ||
                                                extendVm.SelectedActionChoice.Value != newAction.Value)
                                                throw new InvalidOperationException("新增动作组下拉选择没有提交到模型");
                                        }
                                        var inheritAction = extendVm.ActionChoices.FirstOrDefault(c => c.Value == -1);
                                        cmbAction.SelectedItem = inheritAction;
                                        Pump();
                                        if (extendVm.SelectedActionChoice == null ||
                                            extendVm.SelectedActionChoice.Value != -1)
                                            throw new InvalidOperationException("切回继承动作组没有提交到模型");
                                        SkillOverlayDefinition actionDef =
                                            baseVm.OverlayWorkspace.Document.Find(baseVm.ClassIndex, baseVm.SelectedIndex);
                                        if (actionDef != null && actionDef.Action.HasValue)
                                            throw new InvalidOperationException("切回继承后文档仍保留 action 覆盖");
                                        if (currentAction >= 0)
                                        {
                                            var backAction = extendVm.ActionChoices.FirstOrDefault(
                                                c => c.Value == currentAction);
                                            cmbAction.SelectedItem = backAction;
                                            Pump();
                                            if (extendVm.SelectedActionChoice == null ||
                                                extendVm.SelectedActionChoice.Value != currentAction)
                                                throw new InvalidOperationException("恢复原新增动作组选择失败");
                                        }
                                    }
                                }
                                if (extendVm.CanEdit && cmbEffect != null)
                                {
                                    var newEffect = extendVm.EffectChoices.FirstOrDefault(c => c.Value >= 0);
                                    int currentEffect = extendVm.SelectedEffectChoice == null
                                        ? -1 : extendVm.SelectedEffectChoice.Value;
                                    if (newEffect != null && (currentEffect == -1 || currentEffect == newEffect.Value))
                                    {
                                        if (currentEffect == -1)
                                        {
                                            cmbEffect.SelectedItem = newEffect;
                                            Pump();
                                            if (extendVm.SelectedEffectChoice == null ||
                                                extendVm.SelectedEffectChoice.Value != newEffect.Value)
                                                throw new InvalidOperationException("新增特效下拉选择没有提交到模型");
                                        }
                                        var inheritEffect = extendVm.EffectChoices.FirstOrDefault(c => c.Value == -1);
                                        cmbEffect.SelectedItem = inheritEffect;
                                        Pump();
                                        if (extendVm.SelectedEffectChoice == null ||
                                            extendVm.SelectedEffectChoice.Value != -1)
                                            throw new InvalidOperationException("切回继承特效没有提交到模型");
                                        SkillOverlayDefinition effectDef =
                                            baseVm.OverlayWorkspace.Document.Find(baseVm.ClassIndex, baseVm.SelectedIndex);
                                        if (effectDef != null && effectDef.Effect.HasValue)
                                            throw new InvalidOperationException("切回继承后文档仍保留 effect 覆盖");
                                        if (currentEffect >= 0)
                                        {
                                            var backEffect = extendVm.EffectChoices.FirstOrDefault(
                                                c => c.Value == currentEffect);
                                            cmbEffect.SelectedItem = backEffect;
                                            Pump();
                                            if (extendVm.SelectedEffectChoice == null ||
                                                extendVm.SelectedEffectChoice.Value != currentEffect)
                                                throw new InvalidOperationException("恢复原新增特效选择失败");
                                        }
                                    }
                                }
                                if (extendVm.CanEdit && cmbStage1Effect != null && cmbStage2Effect != null)
                                {
                                    if (!extendVm.Stage1EffectChoices.Any(c => c.Value == -1) ||
                                        !extendVm.Stage1EffectChoices.Any(c => c.Value == 0) ||
                                        !extendVm.Stage2EffectChoices.Any(c => c.Value == -1) ||
                                        !extendVm.Stage2EffectChoices.Any(c => c.Value == 0))
                                        throw new InvalidOperationException("阶段特效候选缺少继承/无特效项");
                                    if (extendVm.SelectedStage1EffectChoice == null ||
                                        extendVm.SelectedStage2EffectChoice == null)
                                        throw new InvalidOperationException("阶段 1/2 特效下拉没有选中项");

                                    if (extendVm.SelectedStage1EffectChoice.Value == -1)
                                    {
                                        var zero = extendVm.Stage1EffectChoices.FirstOrDefault(c => c.Value == 0);
                                        cmbStage1Effect.SelectedItem = zero;
                                        Pump();
                                        if (extendVm.SelectedStage1EffectChoice == null ||
                                            extendVm.SelectedStage1EffectChoice.Value != 0)
                                            throw new InvalidOperationException("阶段 1 特效下拉选择没有提交到模型");
                                        SkillOverlayDefinition stage1Def =
                                            baseVm.OverlayWorkspace.Document.Find(baseVm.ClassIndex, baseVm.SelectedIndex);
                                        if (stage1Def == null || stage1Def.Stage1Effect != 0)
                                            throw new InvalidOperationException("阶段 1 特效选择没有写入 fx2 覆盖");
                                        if (baseVm.OverlayBaseWarningText.IndexOf("阶段1特效(fx2)", StringComparison.Ordinal) < 0)
                                            throw new InvalidOperationException("阶段1覆盖后基础页没有提示阶段1特效覆盖");
                                        var inherit = extendVm.Stage1EffectChoices.FirstOrDefault(c => c.Value == -1);
                                        cmbStage1Effect.SelectedItem = inherit;
                                        Pump();
                                        if (extendVm.SelectedStage1EffectChoice == null ||
                                            extendVm.SelectedStage1EffectChoice.Value != -1)
                                            throw new InvalidOperationException("阶段 1 特效切回继承没有提交到模型");
                                        stage1Def =
                                            baseVm.OverlayWorkspace.Document.Find(baseVm.ClassIndex, baseVm.SelectedIndex);
                                        if (stage1Def != null && stage1Def.Stage1Effect.HasValue)
                                            throw new InvalidOperationException("阶段 1 特效切回继承后仍保留 fx2 覆盖");
                                        if (baseVm.OverlayBaseWarningText.IndexOf("阶段1特效(fx2)", StringComparison.Ordinal) >= 0)
                                            throw new InvalidOperationException("阶段1覆盖切回继承后基础页仍提示阶段1特效覆盖");
                                    }
                                    if (extendVm.SelectedStage2EffectChoice.Value == -1)
                                    {
                                        var zero = extendVm.Stage2EffectChoices.FirstOrDefault(c => c.Value == 0);
                                        cmbStage2Effect.SelectedItem = zero;
                                        Pump();
                                        if (extendVm.SelectedStage2EffectChoice == null ||
                                            extendVm.SelectedStage2EffectChoice.Value != 0)
                                            throw new InvalidOperationException("阶段 2 特效下拉选择没有提交到模型");
                                        SkillOverlayDefinition stage2Def =
                                            baseVm.OverlayWorkspace.Document.Find(baseVm.ClassIndex, baseVm.SelectedIndex);
                                        if (stage2Def == null || stage2Def.Stage2Effect != 0)
                                            throw new InvalidOperationException("阶段 2 特效选择没有写入 fx3 覆盖");
                                        var inherit = extendVm.Stage2EffectChoices.FirstOrDefault(c => c.Value == -1);
                                        cmbStage2Effect.SelectedItem = inherit;
                                        Pump();
                                        if (extendVm.SelectedStage2EffectChoice == null ||
                                            extendVm.SelectedStage2EffectChoice.Value != -1)
                                            throw new InvalidOperationException("阶段 2 特效切回继承没有提交到模型");
                                        stage2Def =
                                            baseVm.OverlayWorkspace.Document.Find(baseVm.ClassIndex, baseVm.SelectedIndex);
                                        if (stage2Def != null && stage2Def.Stage2Effect.HasValue)
                                            throw new InvalidOperationException("阶段 2 特效切回继承后仍保留 fx3 覆盖");
                                    }
                                }
                                if (extendVm.CanEdit && !extendVm.Segments[0].IsOverridden)
                                {
                                    extendVm.Segments[0].IsOverridden = true;
                                    if (!baseVm.OverlayWorkspace.IsDirty)
                                        throw new InvalidOperationException("勾选逐段 fx 后文档没有变脏");
                                    extendVm.Segments[0].IsOverridden = false;
                                    if (baseVm.OverlayWorkspace.IsDirty)
                                        throw new InvalidOperationException("取消逐段 fx 勾选后文档仍为脏");
                                }
                                if (extendVm.CanEdit && !extendVm.IsShapeCellSelected(0, 0))
                                {
                                    if (!extendVm.TrySetShapeCell(0, 0, true) ||
                                        extendVm.ShapeCellCount <= 0)
                                        throw new InvalidOperationException("形状格编辑失败");
                                    if (!baseVm.OverlayWorkspace.IsDirty)
                                        throw new InvalidOperationException("添加形状格后文档没有变脏");
                                    if (!extendVm.TrySetShapeCell(0, 0, false) ||
                                        baseVm.OverlayWorkspace.IsDirty)
                                        throw new InvalidOperationException("移除形状格后文档还原失败");
                                }
                                skillPanel.OverlayControl.UpdateLayout();
                                Pump();
                                if (baseVm.OverlayWorkspace != null && baseVm.OverlayWorkspace.IsDirty)
                                    throw new InvalidOperationException("拓展页自检编辑后文档未还原为干净状态");

                                int ew = (int)Math.Round(window.ActualWidth);
                                int eh = (int)Math.Round(window.ActualHeight);
                                if (ew <= 0 || eh <= 0)
                                    throw new InvalidOperationException("拓展修改页窗口尺寸非法：" + ew + "x" + eh);

                                var erb = new RenderTargetBitmap(ew, eh, 96, 96, PixelFormats.Pbgra32);
                                erb.Render(window);
                                var eenc = new PngBitmapEncoder();
                                eenc.Frames.Add(BitmapFrame.Create(erb));
                                string ePath = Path.Combine(
                                    Path.GetDirectoryName(outPath) ?? ".", "smoke-extend-tab.png");
                                using (var efs = new FileStream(ePath, FileMode.Create, FileAccess.Write))
                                {
                                    eenc.Save(efs);
                                }
                                if (baseVm.Skills.Count > 1)
                                {
                                    int originalIndex = baseVm.SelectedIndex;
                                    baseVm.SelectedIndex = originalIndex == 0 ? 1 : 0;
                                    Pump();
                                    window.UpdateLayout();
                                    if (baseVm.ChangedCount != 0)
                                        throw new InvalidOperationException("切换技能后基础页控件产生了意外修改");
                                    if (baseVm.OverlayWorkspace != null && baseVm.OverlayWorkspace.IsDirty)
                                        throw new InvalidOperationException("切换技能后拓展文档产生了意外修改");
                                    baseVm.SelectedIndex = originalIndex;
                                    Pump();
                                    window.UpdateLayout();
                                    if (baseVm.ChangedCount != 0)
                                        throw new InvalidOperationException("切回原技能后基础页控件产生了意外修改");
                                    if (baseVm.OverlayWorkspace != null && baseVm.OverlayWorkspace.IsDirty)
                                        throw new InvalidOperationException("切回原技能后拓展文档产生了意外修改");
                                }
                                extendVm = skillPanel.OverlayVm;
                                if (extendVm == null)
                                    throw new InvalidOperationException("切回原技能后拓展 ViewModel 为空");
                                sb.AppendLine("extend UI OK : 职业 " + baseVm.ClassIndex +
                                              " 技能 #" + baseVm.SelectedIndex +
                                              " 标签 [" + skillPanel.BaseTabLabel + "] / [" + skillPanel.OverlayTabLabel + "]" +
                                              " 逐段 fx " + extendVm.Segments.Count +
                                              " 形状网格 " + skillPanel.OverlayControl.ShapeCellTotal +
                                              " 格 / 模型 " + extendVm.ShapeCellCount +
                                              " / 网格选中 " + selectedShape +
                                              " → " + ePath);
                                Button pngImportButton =
                                    skillPanel.OverlayControl.FindName("BtnImportPng") as Button;
                                Button packManagerButton =
                                    skillPanel.OverlayControl.FindName("BtnManageEffects") as Button;
                                if (pngImportButton == null || packManagerButton == null)
                                    throw new InvalidOperationException(
                                        "找不到拓展页 PNG 序列导入 / 特效包管理按钮");
                                if (extendVm.CanImportEffect && !pngImportButton.IsEnabled)
                                    throw new InvalidOperationException("PNG 序列导入按钮未启用");
                                if (extendVm.CanManageEffectPack && !packManagerButton.IsEnabled)
                                    throw new InvalidOperationException("特效包管理按钮未启用");

                                Views.Dialogs.PngSequenceImportWindow pngOptions = null;
                                try
                                {
                                    string pngDir = Path.GetDirectoryName(outPath) ?? ".";
                                    pngOptions = new Views.Dialogs.PngSequenceImportWindow(pngDir,
                                        "Smoke Frames");
                                    pngOptions.WindowStartupLocation = WindowStartupLocation.Manual;
                                    pngOptions.Left = -20000;
                                    pngOptions.Top = -20000;
                                    pngOptions.ShowInTaskbar = false;
                                    pngOptions.Show();
                                    Pump();
                                    ComboBox anchor = pngOptions.FindName("CmbAnchor") as ComboBox;
                                    TextBox hitBox = pngOptions.FindName("TxtHit") as TextBox;
                                    if (anchor == null || anchor.Items.Count != 3 || hitBox == null)
                                        throw new InvalidOperationException("PNG 序列导入窗口字段不完整");
                                    CheckWheelRange(hitBox, -32768, 32767, "PNG 序列命中帧");
                                }
                                finally
                                {
                                    if (pngOptions != null) pngOptions.Close();
                                }

                                Views.Dialogs.EffectPackManagerWindow packManager = null;
                                try
                                {
                                    packManager = new Views.Dialogs.EffectPackManagerWindow(
                                        baseVm.OverlayWorkspace);
                                    packManager.WindowStartupLocation = WindowStartupLocation.Manual;
                                    packManager.Left = -20000;
                                    packManager.Top = -20000;
                                    packManager.ShowInTaskbar = false;
                                    packManager.Show();
                                    Pump();
                                    ListBox effectList =
                                        packManager.FindName("LstEffects") as ListBox;
                                    if (effectList == null)
                                        throw new InvalidOperationException("特效包管理窗口缺少列表");
                                    int expected = baseVm.OverlayWorkspace.ExtensionPack != null
                                        ? baseVm.OverlayWorkspace.ExtensionPack.Effects.Count : 0;
                                    if (effectList.Items.Count != expected)
                                        throw new InvalidOperationException(
                                            "特效包管理列表数量不符：" + effectList.Items.Count +
                                            " / " + expected);
                                }
                                finally
                                {
                                    if (packManager != null) packManager.Close();
                                }
                                sb.AppendLine("pack mgmt dialogs OK : PNG 序列参数窗（3 种锚点、hit i16 范围）与特效包管理窗口可构造");
                                Button overlayPreviewButton =
                                    skillPanel.FindName("BtnOverlayEffectPreview") as Button;
                                if (overlayPreviewButton == null)
                                    throw new InvalidOperationException("找不到拓展页效果预览按钮");
                                if (overlayPreviewButton.IsEnabled &&
                                    baseVm.OverlayWorkspace != null &&
                                    baseVm.OverlayWorkspace.HasManLibrary &&
                                    !string.IsNullOrEmpty(baseVm.OverlayWorkspace.DataDirectory) &&
                                    File.Exists(Path.Combine(
                                        baseVm.OverlayWorkspace.DataDirectory, "DEFAULT.PAL")))
                                {
                                    overlayPreviewButton.RaiseEvent(
                                        new RoutedEventArgs(Button.ClickEvent));
                                    Pump();
                                    window.UpdateLayout();
                                    if (!skillPanel.IsInlinePreviewOpen)
                                        throw new InvalidOperationException("点击效果预览后页内预览没有打开");
                                    if (skillPanel.IsSkillListCollapsedForPreview)
                                        throw new InvalidOperationException("页内预览展开后不应自动收起左侧技能列表");
                                    if (!string.Equals(overlayPreviewButton.Content as string, "收起预览",
                                                       StringComparison.Ordinal))
                                        throw new InvalidOperationException("页内预览按钮没有切换为收起预览");
                                    Button overlayListButton =
                                        skillPanel.FindName("OverlayPreviewListButton") as Button;
                                    if (overlayListButton == null)
                                        throw new InvalidOperationException("找不到拓展页预览的隐藏列表按钮");
                                    if (!string.Equals(overlayListButton.Content as string, "隐藏列表",
                                                       StringComparison.Ordinal))
                                        throw new InvalidOperationException("左侧技能列表默认状态没有保留");
                                    overlayListButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                                    Pump();
                                    window.UpdateLayout();
                                    if (!skillPanel.IsSkillListCollapsedForPreview)
                                        throw new InvalidOperationException("点击隐藏列表后左侧技能列表没有收起");
                                    if (!string.Equals(overlayListButton.Content as string, "显示列表",
                                                       StringComparison.Ordinal))
                                        throw new InvalidOperationException("隐藏列表按钮没有切换为显示列表");
                                    overlayListButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                                    Pump();
                                    window.UpdateLayout();
                                    if (skillPanel.IsSkillListCollapsedForPreview)
                                        throw new InvalidOperationException("点击显示列表后左侧技能列表没有恢复");
                                    SkillPlayPreviewControl inline = skillPanel.InlinePreviewControl;
                                    if (inline == null)
                                        throw new InvalidOperationException("页内预览控件为空");
                                    if (inline.CasterFrameCount <= 0)
                                        throw new InvalidOperationException("页内预览没有解码到人物动作帧");

                                    Thumb overlayPreviewSplitter =
                                        skillPanel.FindName("OverlayPreviewSplitter") as Thumb;
                                    RowDefinition overlayPreviewRow =
                                        skillPanel.FindName("OverlayPreviewRow") as RowDefinition;
                                    RowDefinition overlayFieldsRow =
                                        skillPanel.FindName("OverlayFieldsRow") as RowDefinition;
                                    Border overlayPreviewPanel =
                                        skillPanel.FindName("OverlayPreviewPanel") as Border;
                                    if (overlayPreviewSplitter == null ||
                                        overlayPreviewRow == null || overlayFieldsRow == null ||
                                        overlayPreviewPanel == null)
                                        throw new InvalidOperationException("找不到拓展页预览分隔条或预览容器");
                                    if (!overlayPreviewSplitter.IsVisible)
                                        throw new InvalidOperationException("页内预览展开后没有显示高度调节条");
                                    double defaultPreviewHeight = overlayPreviewRow.ActualHeight;
                                    if (defaultPreviewHeight < 380)
                                        throw new InvalidOperationException("页内预览默认高度小于设计值");
                                    double adjustedPreviewHeight = Math.Max(220, defaultPreviewHeight - 60);
                                    overlayPreviewRow.Height =
                                        new GridLength(adjustedPreviewHeight, GridUnitType.Pixel);
                                    Pump();
                                    window.UpdateLayout();
                                    if (Math.Abs(overlayPreviewRow.ActualHeight - adjustedPreviewHeight) > 1 ||
                                        Math.Abs(overlayPreviewPanel.ActualHeight - adjustedPreviewHeight) > 1)
                                        throw new InvalidOperationException("调整预览行高度没有生效");

                                    // 走一次高度手柄的 DragDelta，确认上下拖动会改变预览高度且字段行保持为 *。
                                    double beforeDrag = overlayPreviewRow.ActualHeight;
                                    var dragDelta = new DragDeltaEventArgs(0, -30);
                                    dragDelta.RoutedEvent = Thumb.DragDeltaEvent;
                                    overlayPreviewSplitter.RaiseEvent(dragDelta);
                                    Pump();
                                    window.UpdateLayout();
                                    double afterDrag = overlayPreviewRow.ActualHeight;
                                    if (afterDrag <= beforeDrag + 1)
                                        throw new InvalidOperationException("高度手柄上下拖动没有改变预览高度");
                                    if (!overlayFieldsRow.Height.IsStar)
                                        throw new InvalidOperationException("拖动高度后字段行没有保持为 *");
                                    adjustedPreviewHeight = afterDrag;

                                    var irb = new RenderTargetBitmap(
                                        (int)Math.Round(window.ActualWidth), (int)Math.Round(window.ActualHeight),
                                        96, 96, PixelFormats.Pbgra32);
                                    irb.Render(window);
                                    var ienc = new PngBitmapEncoder();
                                    ienc.Frames.Add(BitmapFrame.Create(irb));
                                    string iPath = Path.Combine(
                                        Path.GetDirectoryName(outPath) ?? ".", "smoke-inline-preview.png");
                                    using (var ifs = new FileStream(iPath, FileMode.Create, FileAccess.Write))
                                    {
                                        ienc.Save(ifs);
                                    }

                                    // 页内预览应随字段/覆盖变化自动重建（切段覆盖是其中一个触发点）。
                                    if (extendVm.CanEdit)
                                    {
                                        int segmentToToggle = -1;
                                        for (int i = 0; i < extendVm.Segments.Count; i++)
                                        {
                                            if (!extendVm.Segments[i].IsOverridden)
                                            {
                                                segmentToToggle = i;
                                                break;
                                            }
                                        }
                                        if (segmentToToggle >= 0)
                                        {
                                            SkillPlayPreviewControl beforeRefresh =
                                                skillPanel.InlinePreviewControl;
                                            extendVm.Segments[segmentToToggle].IsOverridden = true;
                                            Pump();
                                            SkillPlayPreviewControl afterRefresh =
                                                skillPanel.InlinePreviewControl;
                                            if (!skillPanel.IsInlinePreviewOpen || afterRefresh == null)
                                                throw new InvalidOperationException("编辑逐段 fx 后页内预览被关闭");
                                            if (ReferenceEquals(beforeRefresh, afterRefresh))
                                                throw new InvalidOperationException("编辑逐段 fx 后页内预览没有重建");
                                            if (afterRefresh.SegmentCount != 5)
                                                throw new InvalidOperationException("页内预览自动刷新后没有读取逐段 fx");
                                            extendVm.Segments[segmentToToggle].IsOverridden = false;
                                            Pump();
                                            if (baseVm.OverlayWorkspace != null &&
                                                baseVm.OverlayWorkspace.IsDirty)
                                                throw new InvalidOperationException("页内预览自动刷新自检后文档仍为脏");
                                            inline = skillPanel.InlinePreviewControl;
                                            if (inline == null || !skillPanel.IsInlinePreviewOpen)
                                                throw new InvalidOperationException("页内预览自动刷新自检后预览为空");
                                        }
                                    }

                                    skillPanel.SelectBaseTab();
                                    Pump();
                                    window.UpdateLayout();
                                    if (!skillPanel.IsInlinePreviewOpen)
                                        throw new InvalidOperationException("切到基础修改页后页内预览被意外关闭");
                                    if (!ReferenceEquals(skillPanel.InlinePreviewControl, inline))
                                        throw new InvalidOperationException("切换标签页时页内预览控件被重建");
                                    ContentControl basePreviewHost =
                                        skillPanel.FindName("BasePreviewHost") as ContentControl;
                                    if (basePreviewHost == null ||
                                        !ReferenceEquals(basePreviewHost.Content, inline))
                                        throw new InvalidOperationException("切换标签页后预览控件没有移动到基础修改页");
                                    if (skillPanel.IsSkillListCollapsedForPreview)
                                        throw new InvalidOperationException("切换标签页后左侧技能列表意外收起");
                                    RowDefinition basePreviewRow =
                                        skillPanel.FindName("BasePreviewRow") as RowDefinition;
                                    Border basePreviewPanel =
                                        skillPanel.FindName("BasePreviewPanel") as Border;
                                    Thumb basePreviewSplitter =
                                        skillPanel.FindName("BasePreviewSplitter") as Thumb;
                                    if (basePreviewRow == null || basePreviewPanel == null ||
                                        basePreviewSplitter == null)
                                        throw new InvalidOperationException("找不到基础页预览分隔条或预览容器");
                                    if (basePreviewPanel.Visibility != Visibility.Visible ||
                                        !basePreviewSplitter.IsVisible)
                                        throw new InvalidOperationException("切到基础页后没有显示预览调节条");
                                    if (Math.Abs(basePreviewRow.ActualHeight - adjustedPreviewHeight) > 1)
                                        throw new InvalidOperationException("切换标签页后没有保留已经调整的预览高度");

                                    var brb = new RenderTargetBitmap(
                                        (int)Math.Round(window.ActualWidth), (int)Math.Round(window.ActualHeight),
                                        96, 96, PixelFormats.Pbgra32);
                                    brb.Render(window);
                                    var benc = new PngBitmapEncoder();
                                    benc.Frames.Add(BitmapFrame.Create(brb));
                                    string bPath = Path.Combine(
                                        Path.GetDirectoryName(outPath) ?? ".", "smoke-inline-preview-base.png");
                                    using (var bfs = new FileStream(bPath, FileMode.Create, FileAccess.Write))
                                    {
                                        benc.Save(bfs);
                                    }

                                    Button basePreviewButton = skillPanel.FindName("BtnEffectPreview") as Button;
                                    if (basePreviewButton == null)
                                        throw new InvalidOperationException("找不到基础页效果预览按钮");
                                    if (!string.Equals(basePreviewButton.Content as string, "收起预览",
                                                       StringComparison.Ordinal))
                                        throw new InvalidOperationException("基础页预览按钮没有同步为收起预览");
                                    Button baseListButton =
                                        skillPanel.FindName("BasePreviewListButton") as Button;
                                    if (baseListButton == null)
                                        throw new InvalidOperationException("找不到基础页预览的隐藏列表按钮");
                                    if (!string.Equals(baseListButton.Content as string, "隐藏列表",
                                                       StringComparison.Ordinal))
                                        throw new InvalidOperationException("切换标签页后隐藏列表按钮状态不正确");
                                    baseListButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                                    Pump();
                                    window.UpdateLayout();
                                    if (!skillPanel.IsSkillListCollapsedForPreview)
                                        throw new InvalidOperationException("基础页无法隐藏左侧技能列表");
                                    if (!string.Equals(baseListButton.Content as string, "显示列表",
                                                       StringComparison.Ordinal))
                                        throw new InvalidOperationException("基础页隐藏列表按钮没有切换为显示列表");
                                    basePreviewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                                    Pump();
                                    window.UpdateLayout();
                                    if (skillPanel.IsInlinePreviewOpen)
                                        throw new InvalidOperationException("点击收起预览后页内预览没有关闭");
                                    if (skillPanel.IsSkillListCollapsedForPreview)
                                        throw new InvalidOperationException("收起页内预览后左侧技能列表没有恢复");
                                    if (basePreviewSplitter.Visibility != Visibility.Collapsed)
                                        throw new InvalidOperationException("收起预览后高度调节条没有隐藏");
                                    window.UpdateLayout();
                                    if (basePreviewRow.ActualHeight > 0.5)
                                        throw new InvalidOperationException("收起预览后没有释放预览行高度");

                                    basePreviewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                                    Pump();
                                    window.UpdateLayout();
                                    if (!skillPanel.IsInlinePreviewOpen || skillPanel.InlinePreviewControl == null)
                                        throw new InvalidOperationException("基础修改页无法单独打开页内预览");
                                    if (skillPanel.IsSkillListCollapsedForPreview)
                                        throw new InvalidOperationException("重新打开页内预览后左侧技能列表没有恢复");
                                    if (Math.Abs(basePreviewRow.ActualHeight - adjustedPreviewHeight) > 1)
                                        throw new InvalidOperationException("重新打开预览后没有记住上次调整的高度");
                                    basePreviewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                                    Pump();
                                    window.UpdateLayout();
                                    if (skillPanel.IsInlinePreviewOpen)
                                        throw new InvalidOperationException("基础修改页无法单独关闭页内预览");
                                    sb.AppendLine("inline preview OK : 基础/拓展页内展开、默认保留列表并可手动隐藏/显示、上下拖动调高、切标签移动、自动刷新、收起释放预览 → " +
                                                  iPath + " / " + bPath);
                                }
                                else
                                {
                                    sb.AppendLine("inline preview SKIP : 预览按钮不可用或缺少资源/PAL");
                                }
                                skillPanel.SelectBaseTab();
                                Pump();
                                window.UpdateLayout();
                            }
                        }
                    }
                }
                catch (Exception eex)
                {
                    errors.Add("拓展修改页签构造失败：" + eex);
                }

                // 存档页数值滚轮：显式范围（含金钱 u32 / 当前生命上限）与 ValueChanged 提交桥。
                try
                {
                    NavItemViewModel saveNav = vm.NavItems.FirstOrDefault(n => n.Title == "存档");
                    if (saveNav == null)
                    {
                        errors.Add("存档页滚轮自检找不到「存档」页面");
                    }
                    else
                    {
                        vm.NavigateTo(saveNav);
                        Pump();
                        window.UpdateLayout();

                        Views.SavePage savePage = FindVisualChild<Views.SavePage>(window);
                        ViewModels.SavePageViewModel saveVm = savePage == null
                            ? null : savePage.DataContext as ViewModels.SavePageViewModel;
                        TextBox attrAtk = savePage == null ? null : savePage.FindName("AttrAtk") as TextBox;
                        TextBox attrHp = savePage == null ? null : savePage.FindName("AttrHp") as TextBox;
                        TextBox moneyBox = savePage == null ? null : savePage.FindName("MoneyBox") as TextBox;
                        TextBox levelBox = savePage == null ? null : savePage.FindName("LevelBox") as TextBox;
                        if (savePage == null || saveVm == null || attrAtk == null || attrHp == null ||
                            moneyBox == null || levelBox == null)
                        {
                            errors.Add("存档页滚轮自检找不到 SavePage / ViewModel / 数值框");
                        }
                        else if (!saveVm.HasSave || saveVm.SelectedUnit == null)
                        {
                            sb.AppendLine("save wheel SKIP : 没有可用的存档或选中角色");
                        }
                        else
                        {
                            CheckWheelRange(attrAtk, 0, SaveFields.Max(ShField.Atk), "存档攻击");
                            int hpMax = saveVm.SelectedUnit.F[(int)ShField.HpMax];
                            CheckWheelRange(attrHp, 0, Math.Min(hpMax, SaveFields.Max(ShField.Hp)), "存档当前生命");
                            CheckWheelRange(moneyBox, 0, 4294967295.0, "存档金钱");
                            CheckWheelRange(levelBox, 0, NamesData.LevelSlotCount - 1, "存档关卡号");

                            int atkOriginal = saveVm.SelectedUnit.F[(int)ShField.Atk];
                            bool wasDirty = saveVm.IsDirty;
                            Keyboard.ClearFocus();
                            Pump();
                            window.Activate();
                            Pump();
                            attrAtk.Focus();
                            Keyboard.Focus(attrAtk);
                            Pump();
                            if (attrAtk.IsKeyboardFocusWithin)
                            {
                                int direction = atkOriginal < SaveFields.Max(ShField.Atk) ? 1 : -1;
                                RaisePreviewMouseWheel(attrAtk, direction > 0 ? 120 : -120);
                                Pump();
                                if (saveVm.SelectedUnit.F[(int)ShField.Atk] != atkOriginal + direction)
                                    throw new InvalidOperationException(
                                        "存档字段滚轮没有通过 ValueChanged 提交到值：" + attrAtk.Text);
                                RaisePreviewMouseWheel(attrAtk, direction > 0 ? -120 : 120);
                                Pump();
                                if (saveVm.SelectedUnit.F[(int)ShField.Atk] != atkOriginal)
                                    throw new InvalidOperationException("存档字段滚轮反向未回到原值");
                                Keyboard.ClearFocus();
                                Pump();
                                if (saveVm.IsDirty != wasDirty)
                                    throw new InvalidOperationException("存档字段滚轮测试后脏标记没有还原");
                                sb.AppendLine("save wheel OK : 显式范围接管（含当前生命上限），" +
                                              "ValueChanged → CommitAttribute 提交并还原");
                            }
                            else
                            {
                                sb.AppendLine("save wheel SKIP : 当前环境无法取得存档字段键盘焦点");
                            }
                        }
                    }
                }
                catch (Exception swex)
                {
                    errors.Add("存档页数值滚轮自检失败：" + swex);
                }

                // 关卡页：`MaxCellX / MaxCellY / MaxTileId` 通过绑定进入显式滚轮范围。
                try
                {
                    NavItemViewModel mapNav = vm.NavItems.FirstOrDefault(n => n.Title == "关卡编辑");
                    if (mapNav != null)
                    {
                        vm.NavigateTo(mapNav);
                        Pump();
                        window.UpdateLayout();
                        Views.MapPage mapPage = FindVisualChild<Views.MapPage>(window);
                        ViewModels.MapPageViewModel mapVm = mapPage == null
                            ? null : mapPage.DataContext as ViewModels.MapPageViewModel;
                        if (mapPage != null && mapVm != null && mapVm.HasLevel)
                        {
                            TextBox locateX = mapPage.FindName("LocateXBox") as TextBox;
                            TextBox tileBox = mapPage.FindName("TileInputBox") as TextBox;
                            TextBox rowX = FindTextBoxByBindingPath(mapPage, "SelectedRow.X");
                            TextBox rowY = FindTextBoxByBindingPath(mapPage, "SelectedRow.Y");
                            CheckWheelRange(locateX, 0, mapVm.MaxCellX, "关卡定位 X");
                            CheckWheelRange(tileBox, 0, mapVm.MaxTileId, "关卡 tileId");
                            if (rowX == null || rowY == null)
                                throw new InvalidOperationException("找不到布阵 X/Y 数值输入框");
                            CheckWheelRange(rowX, 0, mapVm.MaxCellX, "布阵 X");
                            CheckWheelRange(rowY, 0, mapVm.MaxCellY, "布阵 Y");
                            sb.AppendLine("map wheel OK : 动态范围 " + mapVm.MaxCellX + "×" + mapVm.MaxCellY +
                                          " 与 tileId 上限 " + mapVm.MaxTileId + " 已绑定到数值框");
                        }
                        else
                        {
                            sb.AppendLine("map wheel SKIP : 当前没有载入关卡");
                        }
                    }
                }
                catch (Exception mwex)
                {
                    errors.Add("关卡页数值滚轮自检失败：" + mwex);
                }

                // 拓展特效包工作区集成：在临时游戏目录里验证删除/改编号时
                // logic-skills 引用重映射、自动保存与重读，不写真实 bin/effects-ext。
                try
                {
                    if (vm.HasGameDirectory)
                    {
                        SmokeEffectPackWorkspace(vm.GameDirectory,
                            Path.GetDirectoryName(outPath) ?? ".", sb);
                    }
                    else
                    {
                        sb.AppendLine("pack workspace SKIP : 未选择游戏目录");
                    }
                }
                catch (Exception pwex)
                {
                    errors.Add("拓展特效包工作区集成失败：" + pwex);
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

        /// <summary>沿可视树查找第一个指定类型的控件（smoke 用来拿到人物页里的技能面板）。</summary>
        private static T FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent == null) return null;
            int n = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < n; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                T hit = child as T;
                if (hit != null) return hit;
                hit = FindVisualChild<T>(child);
                if (hit != null) return hit;
            }
            return null;
        }

        /// <summary>沿可视树查找第一个 DataContext 等于指定对象的控件（类别下拉等）。</summary>
        private static T FindVisualChildByDataContext<T>(DependencyObject parent, object dataContext)
            where T : FrameworkElement
        {
            if (parent == null) return null;
            int n = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < n; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                T hit = child as T;
                if (hit != null && ReferenceEquals(hit.DataContext, dataContext)) return hit;
                hit = FindVisualChildByDataContext<T>(child, dataContext);
                if (hit != null) return hit;
            }
            return null;
        }

        /// <summary>沿可视树向上找第一个指定类型的祖先（smoke 用来从输入框拿到它的字段行）。</summary>
        private static T FindVisualAncestor<T>(DependencyObject child) where T : DependencyObject
        {
            if (child == null) return null;
            DependencyObject cur = VisualTreeHelper.GetParent(child);
            while (cur != null)
            {
                T hit = cur as T;
                if (hit != null) return hit;
                cur = VisualTreeHelper.GetParent(cur);
            }
            return null;
        }

        /// <summary>沿可视树查找 Text 绑定路径等于指定值的 TextBox（布阵 X/Y 等）。</summary>
        private static TextBox FindTextBoxByBindingPath(DependencyObject parent, string path)
        {
            if (parent == null) return null;
            int n = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < n; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                TextBox box = child as TextBox;
                if (box != null)
                {
                    var be = box.GetBindingExpression(TextBox.TextProperty);
                    if (be != null && be.ParentBinding != null && be.ParentBinding.Path != null &&
                        string.Equals(be.ParentBinding.Path.Path, path, StringComparison.Ordinal))
                        return box;
                }
                box = FindTextBoxByBindingPath(child, path);
                if (box != null) return box;
            }
            return null;
        }

        /// <summary>收集可视树中的指定类型后代（smoke 检查唯一入口按钮）。</summary>
        private static void CollectVisualChildren<T>(DependencyObject parent, List<T> result)
            where T : DependencyObject
        {
            if (parent == null) return;
            int n = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < n; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                T hit = child as T;
                if (hit != null) result.Add(hit);
                CollectVisualChildren(child, result);
            }
        }

        /// <summary>给控件抬一个滚轮事件（smoke 里用来验证聚焦后的滚轮行为，不依赖真实鼠标）。</summary>
        private static void RaisePreviewMouseWheel(UIElement target, int delta)
        {
            if (target == null) return;
            MouseWheelEventArgs args = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta);
            args.RoutedEvent = UIElement.PreviewMouseWheelEvent;
            target.RaiseEvent(args);
        }

        /// <summary>给字段行抬一个 MouseEnter（不依赖真实鼠标位置）。</summary>
        private static void RaiseMouseEnter(UIElement target)
        {
            if (target == null) return;
            MouseEventArgs args = new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount);
            args.RoutedEvent = Mouse.MouseEnterEvent;
            target.RaiseEvent(args);
        }

        /// <summary>给字段行抬一个 MouseLeave（不依赖真实鼠标位置）。</summary>
        private static void RaiseMouseLeave(UIElement target)
        {
            if (target == null) return;
            MouseEventArgs args = new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount);
            args.RoutedEvent = Mouse.MouseLeaveEvent;
            target.RaiseEvent(args);
        }

        /// <summary>确认显式挂接的 NumericWheel 是否启用且范围符合预期。</summary>
        private static void CheckWheelRange(TextBox box, double expectedMin, double expectedMax, string label)
        {
            if (box == null) throw new InvalidOperationException("找不到数值输入框：" + label);
            if (!NumericWheel.GetIsEnabled(box))
                throw new InvalidOperationException("数值输入框未启用滚轮：" + label);
            double min = NumericWheel.GetMinimum(box);
            double max = NumericWheel.GetMaximum(box);
            if (double.IsNaN(min) || double.IsNaN(max) ||
                Math.Abs(min - expectedMin) > 0.001 || Math.Abs(max - expectedMax) > 0.5)
                throw new InvalidOperationException(
                    "数值输入框范围不符：" + label + "（实际 " + min + ".." + max +
                    "，预期 " + expectedMin + ".." + expectedMax + "）");
        }

        /// <summary>
        /// 在临时游戏目录里跑一遍工作区级的拓展包管理：移动/删除后自动重映射并保存
        /// logic-skills，不触碰真实 bin\effects-ext 或原版资源。
        /// </summary>
        private static void SmokeEffectPackWorkspace(string gameDirectory, string outDirectory,
                                                     StringBuilder sb)
        {
            var sourceDir = new GameDirectoryService();
            if (!sourceDir.SetDirectory(gameDirectory))
            {
                sb.AppendLine("pack workspace SKIP : 游戏目录无效");
                return;
            }
            string effectPath = Path.Combine(sourceDir.DataDirectory, "EFFECT.LIB");
            string manPath = Path.Combine(sourceDir.DataDirectory, "MAN.LIB");
            string palettePath = Path.Combine(sourceDir.DataDirectory, "DEFAULT.PAL");
            string sourceBin = sourceDir.LogicDirectory;
            string sourcePackDir = string.IsNullOrEmpty(sourceBin)
                ? null : Path.Combine(sourceBin, EffectExtensionPack.DirectoryName);
            if (string.IsNullOrEmpty(sourcePackDir) || !Directory.Exists(sourcePackDir) ||
                !File.Exists(effectPath) || !File.Exists(manPath))
            {
                sb.AppendLine("pack workspace SKIP : 缺实际拓展包或原版资源");
                return;
            }

            EffectExtensionPack sourcePack = EffectExtensionPack.Load(sourcePackDir);
            if (sourcePack.Effects.Count == 0 || sourcePack.Effects[0].Frames.Count == 0)
            {
                sb.AppendLine("pack workspace SKIP : 实际拓展包没有可用特效");
                return;
            }
            ExtensionEffect sourceEffect = sourcePack.Effects[0];
            int originalCount;
            ShEffect original = null;
            try
            {
                if (ShEffect.Open(effectPath, out original) != 0 || original == null)
                {
                    sb.AppendLine("pack workspace SKIP : EFFECT.LIB 打不开");
                    return;
                }
                originalCount = original.Nb;
            }
            finally
            {
                if (original != null) original.Close();
            }
            int id1 = originalCount + 1;
            int id2 = id1 + 1;
            if (id2 > 255)
            {
                sb.AppendLine("pack workspace SKIP : 拓展编号空间不足");
                return;
            }
            int take = Math.Min(2, sourceEffect.Frames.Count);
            for (int i = 0; i < take; i++)
            {
                string srcFrame = Path.Combine(sourcePack.DirectoryPath,
                    sourceEffect.Frames[i].RelativePath.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(srcFrame))
                {
                    sb.AppendLine("pack workspace SKIP : 实际拓展包帧文件缺失");
                    return;
                }
            }

            string root = Path.Combine(outDirectory,
                "pack-workspace-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            string tempGame = Path.Combine(root, "game");
            string tempData = Path.Combine(tempGame, "Data");
            string tempBin = Path.Combine(root, "bin");
            string tempPackDir = Path.Combine(tempBin, EffectExtensionPack.DirectoryName);
            Directory.CreateDirectory(tempData);
            Directory.CreateDirectory(tempPackDir);
            File.Copy(manPath, Path.Combine(tempData, "MAN.LIB"), true);
            File.Copy(effectPath, Path.Combine(tempData, "EFFECT.LIB"), true);
            if (File.Exists(palettePath))
                File.Copy(palettePath, Path.Combine(tempData, "DEFAULT.PAL"), true);
            File.WriteAllText(Path.Combine(tempBin, "shim.ini"), "[shim]\r\n",
                new UTF8Encoding(false));

            var tempPack = new EffectExtensionPack();
            for (int n = 0; n < 2; n++)
            {
                int id = n == 0 ? id1 : id2;
                var effect = new ExtensionEffect
                {
                    EffectId = id,
                    Hit = sourceEffect.Hit,
                    Name = n == 0 ? "SmokeA" : "SmokeB"
                };
                for (int fi = 0; fi < take; fi++)
                {
                    ExtensionEffectFrame src = sourceEffect.Frames[fi];
                    string rel = "frames/" + id.ToString(CultureInfo.InvariantCulture) +
                                 "/frame_" + fi.ToString("D2", CultureInfo.InvariantCulture) + ".idx";
                    effect.Frames.Add(new ExtensionEffectFrame
                    {
                        Index = fi,
                        Width = src.Width,
                        Height = src.Height,
                        AnchorX = src.AnchorX,
                        AnchorY = src.AnchorY,
                        RelativePath = rel
                    });
                    string dest = Path.Combine(tempPackDir,
                        rel.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    File.Copy(Path.Combine(sourcePack.DirectoryPath,
                        src.RelativePath.Replace('/', Path.DirectorySeparatorChar)), dest, true);
                }
                if (!string.IsNullOrEmpty(sourceEffect.SoundRelativePath))
                {
                    string srcSound = Path.Combine(sourcePack.DirectoryPath,
                        sourceEffect.SoundRelativePath.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(srcSound))
                    {
                        sb.AppendLine("pack workspace SKIP : 实际拓展包音效文件缺失");
                        return;
                    }
                    string ext = Path.GetExtension(sourceEffect.SoundRelativePath);
                    if (string.IsNullOrEmpty(ext)) ext = ".wav";
                    string soundRel = "sound/" + id.ToString(CultureInfo.InvariantCulture) + ext;
                    string destSound = Path.Combine(tempPackDir,
                        soundRel.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(destSound));
                    File.Copy(srcSound, destSound, true);
                    effect.SoundRelativePath = soundRel;
                }
                tempPack.Effects.Add(effect);
            }
            tempPack.Save(tempPackDir);

            string logicPath = Path.Combine(tempBin, "logic-skills.txt");
            string logicText =
                "# smoke effect pack workspace\r\n" +
                "skill 1 1 effect=" + id1 + " fx2=" + id2 + " fx3=" + id1 + "\r\n" +
                "seg 1 1 0 frame=5 fx=" + id2 + "\r\n";
            File.WriteAllText(logicPath, logicText, new UTF8Encoding(false));

            var dir = new GameDirectoryService();
            if (!dir.SetDirectory(tempGame))
                throw new InvalidOperationException("临时游戏目录无法识别");
            if (!string.Equals(dir.LogicDirectory, tempBin, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("临时逻辑层目录未指向测试 bin：" + dir.LogicDirectory);
            var ctx = new PageContext(dir, null, null, null);
            var workspace = new SkillOverlayWorkspace(ctx);
            if (workspace.ExtensionPack == null || workspace.Inventory == null)
                throw new InvalidOperationException("临时工作区无法读取拓展包或资源清单：" +
                    workspace.ExtensionPackError + " / " + workspace.InventoryError);
            SkillOverlayDefinition def = workspace.Document.Find(1, 1);
            if (def == null || def.Effect != id1 || def.Stage1Effect != id2 ||
                def.Stage2Effect != id1 || def.Segments[0].Fx != id2)
                throw new InvalidOperationException("临时工作区初始 logic-skills 引用未按预期读入");

            int changed, cleared;
            bool saved;
            ExtensionEffectRenumberResult moved =
                workspace.MoveExtensionEffect(id1, 1, out changed, out cleared, out saved);
            if (moved.ResultEffectId != id2 || changed != 4 || cleared != 0 || !saved)
                throw new InvalidOperationException(
                    "工作区移动编号后引用重映射不符：result=" + moved.ResultEffectId +
                    " changed=" + changed + " cleared=" + cleared + " saved=" + saved);
            def = workspace.Document.Find(1, 1);
            if (def == null || def.Effect != id2 || def.Stage1Effect != id1 ||
                def.Stage2Effect != id2 || def.Segments[0].Fx != id1)
                throw new InvalidOperationException("工作区移动编号后 logic-skills 语义未保持");
            if (workspace.ExtensionPack.Effects.Count != 2 ||
                workspace.ExtensionPack.Effects[0].Name != "SmokeB" ||
                workspace.ExtensionPack.Effects[1].Name != "SmokeA")
                throw new InvalidOperationException("工作区移动编号后包内顺序不符");
            string afterMove = File.ReadAllText(logicPath, Encoding.UTF8);
            if (afterMove.IndexOf("effect=" + id2, StringComparison.Ordinal) < 0 ||
                afterMove.IndexOf("fx2=" + id1, StringComparison.Ordinal) < 0 ||
                afterMove.IndexOf("fx3=" + id2, StringComparison.Ordinal) < 0 ||
                afterMove.IndexOf("fx=" + id1, StringComparison.Ordinal) < 0)
                throw new InvalidOperationException("工作区移动编号后未把引用写回 logic-skills");

            ExtensionEffectRenumberResult removed =
                workspace.DeleteExtensionEffect(id1, out changed, out cleared, out saved);
            if (removed.ResultEffectId != 0 || changed != 4 || cleared != 2 || !saved)
                throw new InvalidOperationException(
                    "工作区删除特效后引用处理不符：changed=" + changed +
                    " cleared=" + cleared + " saved=" + saved);
            def = workspace.Document.Find(1, 1);
            if (def == null || def.Effect != id1 || def.Stage1Effect != null ||
                def.Stage2Effect != id1 || def.Segments[0].Fx != null)
                throw new InvalidOperationException("工作区删除特效后 logic-skills 引用未清除/重映射");
            if (workspace.ExtensionPack.Effects.Count != 1 ||
                workspace.ExtensionPack.Effects[0].EffectId != id1 ||
                workspace.ExtensionPack.Effects[0].Name != "SmokeA")
                throw new InvalidOperationException("工作区删除特效后包内容不符");
            if (workspace.IsDirty)
                throw new InvalidOperationException("工作区自动保存后文档仍标脏");

            workspace.RenameExtensionEffect(id1, "Smoke Renamed");
            if (workspace.ExtensionPack.Effects.Count != 1 ||
                workspace.ExtensionPack.Effects[0].Name != "Smoke_Renamed")
                throw new InvalidOperationException("工作区重命名未写回拓展包");
            sb.AppendLine("pack workspace OK : 临时包 effect " + id1 + "/" + id2 +
                          "；移动后引用重映射 4 处，删除后清除 2 处并自动保存；最终名称 Smoke_Renamed → " +
                          logicPath);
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
