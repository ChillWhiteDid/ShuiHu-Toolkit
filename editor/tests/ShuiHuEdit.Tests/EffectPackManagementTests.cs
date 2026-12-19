using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.Tests
{
    /// <summary>
    /// 拓展特效包管理：重命名、替换素材、删除/编号前移、移动/改编号、
    /// PNG 序列直接导入、导入预览冲突提示与备份恢复。
    /// </summary>
    public sealed class EffectPackManagementTests : ITestSuite
    {
        public string Name { get { return "effectmgmt"; } }

        public void Run(TestRunner t)
        {
            string effectPath = Path.Combine(TestPaths.GameDataDir, "EFFECT.LIB");
            string palPath = Path.Combine(TestPaths.GameDataDir, "DEFAULT.PAL");
            if (!File.Exists(effectPath) || !File.Exists(palPath))
            {
                TestRunner.Info("SKIP effectmgmt：缺 EFFECT.LIB / DEFAULT.PAL");
                return;
            }

            ShPal pal;
            if (ShPal.Load(palPath, out pal) != 0)
            {
                t.Fail("management：DEFAULT.PAL 无法读取");
                return;
            }
            int[] colors = PickUniqueColors(pal, 3);
            if (colors == null)
            {
                t.Fail("management：DEFAULT.PAL 颜色不足");
                return;
            }

            int originalNb;
            ShEffect opened = null;
            try
            {
                int rc = ShEffect.Open(effectPath, out opened);
                t.EqInt(0, rc, "management：EFFECT.LIB 可打开");
                if (rc != 0 || opened == null) return;
                originalNb = opened.Nb;
            }
            finally
            {
                if (opened != null) opened.Close();
            }

            string work = TestPaths.FreshWorkDir("effectmgmt");
            string packDir = Path.Combine(work, "effects-ext");
            string sourceA = Path.Combine(work, "sourceA");
            string sourceB = Path.Combine(work, "sourceB");
            string pngDir = Path.Combine(work, "pngseq");
            Directory.CreateDirectory(packDir);
            Directory.CreateDirectory(sourceA);
            Directory.CreateDirectory(sourceB);
            Directory.CreateDirectory(pngDir);

            BuildSource(pal, colors, sourceA, "PackTest", 16, 7, true);
            BuildSource(pal, colors, sourceB, "ReplaceTest", 17, 2, false);

            ExtensionEffectImportResult first =
                EffectExtensionPack.ImportFromExportFolder(packDir, sourceA, originalNb, palPath);
            ExtensionEffectImportResult second =
                EffectExtensionPack.ImportFromExportFolder(packDir, sourceA, originalNb, palPath);
            ExtensionEffectImportResult third =
                EffectExtensionPack.ImportFromExportFolder(packDir, sourceA, originalNb, palPath);
            t.EqInt(originalNb + 1, first.NewEffectId, "management：首次导入编号");
            t.EqInt(originalNb + 2, second.NewEffectId, "management：第二次导入编号");
            t.EqInt(originalNb + 3, third.NewEffectId, "management：第三次导入编号");

            EffectExtensionPack pack = LoadPack(packDir, originalNb, t, "三次导入");
            t.EqInt(3, pack.Effects.Count, "management：已有 3 个拓展特效");

            ExtensionEffectSourcePreview appendPreview =
                EffectExtensionPack.InspectExportFolder(packDir, sourceA, originalNb, palPath);
            t.EqInt(originalNb + 4, appendPreview.EffectId, "预览追加：目标编号为下一个");
            t.EqInt(2, appendPreview.FrameCount, "预览追加：帧数来自素材");
            t.EqInt(7, appendPreview.Hit, "预览追加：hit 来自素材");
            t.Check(appendPreview.HasSound, "预览追加：检测到音效");
            t.Check(!appendPreview.IsReplacement, "预览追加：不是替换");
            t.EqStr("PackTest_fx16_" + (originalNb + 4).ToString(CultureInfo.InvariantCulture),
                appendPreview.SuggestedName, "预览追加：建议名称含新编号");
            t.EqInt(0, appendPreview.SameNameEffectIds.Count, "预览追加：初始无同名冲突");

            ExtensionEffectImportResult renamed =
                EffectExtensionPack.RenameEffect(packDir, originalNb + 2, "PackTest fx16 64", originalNb);
            t.EqStr("PackTest_fx16_64", renamed.Name, "重命名：空白替换为下划线");
            t.Check(renamed.BackupPath != null && File.Exists(renamed.BackupPath),
                "重命名：备份 pack.txt");
            pack = LoadPack(packDir, originalNb, t, "重命名后");
            ExtensionEffect renamedEffect = FindEffect(pack, originalNb + 2);
            t.Check(renamedEffect != null && renamedEffect.Name == "PackTest_fx16_64",
                "重命名：新名称写回");
            t.EqInt(2, renamedEffect.Frames.Count, "重命名：帧数不变");
            t.EqInt(7, renamedEffect.Hit, "重命名：hit 不变");

            appendPreview = EffectExtensionPack.InspectExportFolder(packDir, sourceA, originalNb, palPath);
            t.Check(appendPreview.SameNameEffectIds.Contains(originalNb + 2),
                "预览追加：检测到同名特效冲突");
            t.Check(appendPreview.Warnings.Count > 0 &&
                    appendPreview.Warnings[0].IndexOf("同名", StringComparison.Ordinal) >= 0,
                "预览追加：给出同名冲突提示");

            ExtensionEffectSourcePreview replacePreview =
                EffectExtensionPack.InspectExportFolder(packDir, sourceB, originalNb, palPath,
                    originalNb + 2);
            t.Check(replacePreview.IsReplacement, "预览替换：标记为替换");
            t.EqInt(originalNb + 2, replacePreview.EffectId, "预览替换：编号保持");
            t.EqInt(1, replacePreview.FrameCount, "预览替换：新帧数");
            t.EqInt(2, replacePreview.Hit, "预览替换：新 hit");
            t.Check(!replacePreview.HasSound, "预览替换：新素材无音效");
            t.EqInt(2, replacePreview.PreviousFrameCount, "预览替换：记录旧帧数");
            t.EqInt(7, replacePreview.PreviousHit, "预览替换：记录旧 hit");
            t.EqStr("PackTest_fx16_64", replacePreview.PreviousName, "预览替换：记录旧名称");
            t.EqStr("PackTest_fx16_64", replacePreview.SuggestedName, "预览替换：保留已有名称");

            ExtensionEffectImportResult replaced =
                EffectExtensionPack.ReplaceFromExportFolder(packDir, originalNb + 2, sourceB,
                    originalNb, palPath);
            t.Check(replaced.ReplacedExisting, "替换：结果标记为替换");
            t.EqInt(originalNb + 2, replaced.NewEffectId, "替换：编号不变");
            t.EqStr("PackTest_fx16_64", replaced.Name, "替换：名称保持");
            t.EqInt(1, replaced.FrameCount, "替换：帧数更新");
            t.EqInt(2, replaced.Hit, "替换：hit 更新");
            t.Check(!replaced.ResultHasSound, "替换：无音效");
            t.Check(replaced.BackupDirectory != null && Directory.Exists(replaced.BackupDirectory),
                "替换：旧包保存在备份目录");
            pack = LoadPack(packDir, originalNb, t, "替换后");
            ExtensionEffect replacedEffect = FindEffect(pack, originalNb + 2);
            t.Check(replacedEffect != null && replacedEffect.Frames.Count == 1 &&
                    replacedEffect.Hit == 2 && string.IsNullOrEmpty(replacedEffect.SoundRelativePath),
                "替换：帧、hit、音效按素材更新");
            t.Check(FindEffect(pack, originalNb + 1).Frames.Count == 2 &&
                    FindEffect(pack, originalNb + 1).Hit == 7,
                "替换：其它特效不受影响");

            EffectExtensionPack.RenameEffect(packDir, originalNb + 2, "RenamedFx", originalNb);
            ExtensionEffectRenumberResult moved =
                EffectExtensionPack.MoveEffect(packDir, originalNb + 1, 2, originalNb);
            t.EqInt(originalNb + 1, moved.OriginalEffectId, "移动：返回旧编号");
            t.EqInt(originalNb + 3, moved.ResultEffectId, "移动：返回新编号");
            t.EqInt(originalNb + 3, moved.IdMap[originalNb + 1], "移动：映射 61→63");
            t.EqInt(originalNb + 1, moved.IdMap[originalNb + 2], "移动：映射 62→61");
            t.EqInt(originalNb + 2, moved.IdMap[originalNb + 3], "移动：映射 63→62");
            t.Check(moved.BackupDirectory != null && Directory.Exists(moved.BackupDirectory),
                "移动：生成旧包备份目录");
            pack = LoadPack(packDir, originalNb, t, "移动后");
            t.EqStr("RenamedFx", FindEffect(pack, originalNb + 1).Name, "移动：原特效 62 到 61");
            t.EqStr("PackTest_fx16_" + (originalNb + 3).ToString(CultureInfo.InvariantCulture),
                FindEffect(pack, originalNb + 2).Name,
                "移动：原特效 63 到 62");
            t.EqStr("PackTest_fx16_" + (originalNb + 1).ToString(CultureInfo.InvariantCulture),
                FindEffect(pack, originalNb + 3).Name,
                "移动：原特效 61 到 63");
            t.Check(FindEffect(pack, originalNb + 1).Frames.Count == 1 &&
                    FindEffect(pack, originalNb + 1).Hit == 2,
                "移动：帧和 hit 跟随特效");
            t.EqStr("frames/" + (originalNb + 1).ToString(CultureInfo.InvariantCulture) +
                    "/frame_00.idx",
                FindEffect(pack, originalNb + 1).Frames[0].RelativePath,
                "移动：帧路径规范到新编号");
            t.EqStr("sound/" + (originalNb + 2).ToString(CultureInfo.InvariantCulture) + ".wav",
                FindEffect(pack, originalNb + 2).SoundRelativePath,
                "移动：音效路径规范到新编号");

            ExtensionEffectRenumberResult deleted =
                EffectExtensionPack.DeleteEffect(packDir, originalNb + 2, originalNb);
            t.EqInt(0, deleted.ResultEffectId, "删除：结果编号为 0");
            t.EqInt(originalNb + 1, deleted.IdMap[originalNb + 1], "删除：61 保持");
            t.EqInt(0, deleted.IdMap[originalNb + 2], "删除：62 映射为 0");
            t.EqInt(originalNb + 2, deleted.IdMap[originalNb + 3], "删除：63 前移到 62");
            pack = LoadPack(packDir, originalNb, t, "删除后");
            t.EqInt(2, pack.Effects.Count, "删除：数量减少 1");
            t.EqStr("RenamedFx", FindEffect(pack, originalNb + 1).Name, "删除：61 内容保持");
            t.EqStr("PackTest_fx16_" + (originalNb + 1).ToString(CultureInfo.InvariantCulture),
                FindEffect(pack, originalNb + 2).Name,
                "删除：后续特效前移");

            BuildPngSequence(pal, colors, pngDir);
            ExtensionEffectSourcePreview pngPreview =
                EffectExtensionPack.InspectPngSequence(packDir, pngDir, originalNb, palPath, 4,
                    "Png Frames", EffectExtensionPngAnchorMode.Center);
            t.EqInt(originalNb + 3, pngPreview.EffectId, "PNG 预览：编号为下一个");
            t.EqStr("Png_Frames", pngPreview.SuggestedName, "PNG 预览：名称空白被规范化");
            t.EqInt(3, pngPreview.FrameCount, "PNG 预览：帧数正确");
            t.EqInt(4, pngPreview.Hit, "PNG 预览：hit 传入");
            t.Check(pngPreview.Warnings.Count > 0 &&
                    pngPreview.Warnings[pngPreview.Warnings.Count - 1].IndexOf("锚点", StringComparison.Ordinal) >= 0,
                "PNG 预览：提示锚点按统一规则");

            ExtensionEffectImportResult pngImported =
                EffectExtensionPack.ImportFromPngSequence(packDir, pngDir, originalNb, palPath, 4,
                    "Png Frames", EffectExtensionPngAnchorMode.Center);
            t.EqInt(originalNb + 3, pngImported.NewEffectId, "PNG 导入：编号正确");
            t.EqStr("Png_Frames", pngImported.Name, "PNG 导入：名称正确");
            pack = LoadPack(packDir, originalNb, t, "PNG 导入后");
            t.EqInt(3, pack.Effects.Count, "PNG 导入：追加一个特效");
            ExtensionEffect pngEffect = FindEffect(pack, originalNb + 3);
            t.EqInt(3, pngEffect.Frames.Count, "PNG 导入：帧数正确");
            t.EqInt(1, pngEffect.Frames[0].Width, "PNG 导入：自然排序第 1 帧宽");
            t.EqInt(2, pngEffect.Frames[1].Width, "PNG 导入：自然排序第 2 帧宽");
            t.EqInt(3, pngEffect.Frames[2].Width, "PNG 导入：自然排序 frame_10 在最后");
            t.EqInt(0, pngEffect.Frames[0].AnchorX, "PNG 导入：中心锚点 X 第 1 帧");
            t.EqInt(1, pngEffect.Frames[1].AnchorX, "PNG 导入：中心锚点 X 第 2 帧");
            t.EqInt(1, pngEffect.Frames[2].AnchorX, "PNG 导入：中心锚点 X 第 3 帧");
            t.EqInt(0, pngEffect.Frames[1].AnchorY, "PNG 导入：中心锚点 Y");
            t.EqInt(4, pngEffect.Hit, "PNG 导入：hit 正确");
            t.Check(string.IsNullOrEmpty(pngEffect.SoundRelativePath), "PNG 导入：无音效");

            byte[] originalEffectLib = File.ReadAllBytes(effectPath);
            byte[] mergedBytes = pack.BuildMergedEffectLibrary(originalEffectLib);
            ShEffect merged = null;
            try
            {
                t.EqInt(0, ShEffect.OpenMemory(mergedBytes, out merged), "管理后合并库：可打开");
                if (merged != null)
                {
                    t.EqInt(originalNb + 3, merged.Nb, "管理后合并库：表B 数量正确");
                    t.EqInt(1, merged.FrameCount(originalNb), "管理后合并库：特效 61 帧数");
                    t.EqInt(2, merged.FrameCount(originalNb + 1), "管理后合并库：特效 62 帧数");
                    t.EqInt(3, merged.FrameCount(originalNb + 2), "管理后合并库：特效 63 帧数");
                }
            }
            finally
            {
                if (merged != null) merged.Close();
            }

            string packPath = Path.Combine(packDir, "pack.txt");
            byte[] beforeDeleteAll = File.ReadAllBytes(packPath);
            ExtensionEffectRenumberResult lastDelete =
                EffectExtensionPack.DeleteEffect(packDir, originalNb + 1, originalNb);
            t.Check(lastDelete.BackupDirectory != null && Directory.Exists(lastDelete.BackupDirectory),
                "恢复前：删除留下旧包备份");
            string restoreError;
            bool restored = EffectExtensionPack.RestorePackDirectory(packDir,
                lastDelete.BackupDirectory, out restoreError);
            t.Check(restored, "恢复：可用备份目录恢复拓展包" +
                    (restoreError != null ? "（" + restoreError + "）" : string.Empty));
            if (restored)
            {
                t.EqBytes(beforeDeleteAll, File.ReadAllBytes(packPath),
                    "恢复：pack.txt 逐字节回到删除前");
                t.Check(!Directory.Exists(lastDelete.BackupDirectory),
                    "恢复：备份目录已被移回/消耗");
            }
        }

        private static EffectExtensionPack LoadPack(string packDir, int originalNb, TestRunner t,
                                                    string label)
        {
            EffectExtensionPack pack = EffectExtensionPack.Load(packDir);
            t.Check(string.IsNullOrEmpty(pack.ValidateAgainstEffectCount(originalNb)),
                "management：编号连续（" + label + "）");
            return pack;
        }

        private static ExtensionEffect FindEffect(EffectExtensionPack pack, int id)
        {
            for (int i = 0; i < pack.Effects.Count; i++)
                if (pack.Effects[i].EffectId == id) return pack.Effects[i];
            return null;
        }

        private static void BuildSource(ShPal pal, int[] colors, string sourceDir, string skillName,
                                        int sourceEffectId, int hit, bool twoFrames)
        {
            Directory.CreateDirectory(Path.Combine(sourceDir, "frames_rgba"));
            Directory.CreateDirectory(Path.Combine(sourceDir, "sound"));
            if (twoFrames)
            {
                CreatePng(Path.Combine(sourceDir, "frames_rgba", "frame_00.png"), 3, 2,
                    new[] { 0, colors[0], colors[1], colors[2], 0, colors[0] }, pal);
                CreatePng(Path.Combine(sourceDir, "frames_rgba", "frame_01.png"), 2, 1,
                    new[] { colors[1], 0 }, pal);
                File.WriteAllBytes(Path.Combine(sourceDir, "sound", "16.wav"),
                    new byte[] { 1, 2, 3, 4 });
                WriteManifest(sourceDir, skillName, sourceEffectId, hit, "sound/16.wav", true);
            }
            else
            {
                CreatePng(Path.Combine(sourceDir, "frames_rgba", "frame_00.png"), 1, 1,
                    new[] { colors[0] }, pal);
                WriteManifest(sourceDir, skillName, sourceEffectId, hit, null, false);
            }
        }

        private static void BuildPngSequence(ShPal pal, int[] colors, string dir)
        {
            CreatePng(Path.Combine(dir, "frame_1.png"), 1, 1, new[] { colors[0] }, pal);
            CreatePng(Path.Combine(dir, "frame_2.png"), 2, 1, new[] { colors[0], colors[1] }, pal);
            CreatePng(Path.Combine(dir, "frame_10.png"), 3, 1,
                new[] { colors[0], colors[1], colors[2] }, pal);
        }

        private static int[] PickUniqueColors(ShPal pal, int count)
        {
            var seen = new HashSet<int>();
            var picked = new List<int>();
            for (int idx = 1; idx < 256 && picked.Count < count; idx++)
            {
                int c = idx * 3;
                int rgb = (pal.Rgb[c] << 16) | (pal.Rgb[c + 1] << 8) | pal.Rgb[c + 2];
                if (!seen.Add(rgb)) continue;
                picked.Add(idx);
            }
            return picked.Count == count ? picked.ToArray() : null;
        }

        private static void CreatePng(string path, int width, int height, int[] indices, ShPal pal)
        {
            using (var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb))
            {
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++)
                    {
                        int idx = indices[y * width + x];
                        if (idx == 0)
                            bmp.SetPixel(x, y, Color.FromArgb(0, 0, 0, 0));
                        else
                        {
                            int c = idx * 3;
                            bmp.SetPixel(x, y, Color.FromArgb(255, pal.Rgb[c], pal.Rgb[c + 1],
                                pal.Rgb[c + 2]));
                        }
                    }
                bmp.Save(path, ImageFormat.Png);
            }
        }

        private static void WriteManifest(string sourceDir, string skillName, int sourceEffectId,
                                          int hit, string soundRelative, bool twoFrames)
        {
            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine("  \"frames\": [");
            if (twoFrames)
            {
                sb.AppendLine("    {\"index\":0,\"width\":3,\"height\":2,\"anchorX\":-1,\"anchorY\":4," +
                              "\"fileRgba\":\"frames_rgba/frame_00.png\"},");
                sb.AppendLine("    {\"index\":1,\"width\":2,\"height\":1,\"anchorX\":3,\"anchorY\":-2," +
                              "\"fileRgba\":\"frames_rgba/frame_01.png\"}");
            }
            else
            {
                sb.AppendLine("    {\"index\":0,\"width\":1,\"height\":1,\"anchorX\":0,\"anchorY\":0," +
                              "\"fileRgba\":\"frames_rgba/frame_00.png\"}");
            }
            sb.AppendLine("  ],");
            sb.AppendLine("  \"hitTiming\": {\"rawValue\": " +
                          hit.ToString(CultureInfo.InvariantCulture) + "},");
            if (!string.IsNullOrEmpty(soundRelative))
                sb.AppendLine("  \"sound\": {\"packagedFile\": \"" + soundRelative + "\"},");
            else
                sb.AppendLine("  \"sound\": null,");
            sb.AppendLine("  \"target\": {\"skillName\": \"" + skillName + "\"},");
            sb.AppendLine("  \"source\": {\"effectId\": " +
                          sourceEffectId.ToString(CultureInfo.InvariantCulture) + "}");
            sb.AppendLine("}");
            File.WriteAllText(Path.Combine(sourceDir, "manifest.json"), sb.ToString(),
                new UTF8Encoding(false));
        }
    }
}
