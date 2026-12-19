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
    /// 拓展特效独立包（A 方案）：pack.txt 读写、从导出素材包导入、精确调色板映射、
    /// 编号连续性，以及失败时不改原版 EFFECT.LIB/MAN.LIB。
    /// </summary>
    public sealed class EffectExtensionPackTests : ITestSuite
    {
        public string Name { get { return "effectext"; } }

        public void Run(TestRunner t)
        {
            string effectPath = Path.Combine(TestPaths.GameDataDir, "EFFECT.LIB");
            string manPath = Path.Combine(TestPaths.GameDataDir, "MAN.LIB");
            string palPath = Path.Combine(TestPaths.GameDataDir, "DEFAULT.PAL");
            if (!File.Exists(effectPath) || !File.Exists(manPath) || !File.Exists(palPath))
            {
                TestRunner.Info("SKIP effectext：缺游戏数据文件 EFFECT.LIB / MAN.LIB / DEFAULT.PAL（目录 " +
                                TestPaths.GameDataDir + "）");
                return;
            }

            ShPal pal;
            if (ShPal.Load(palPath, out pal) != 0)
            {
                t.Fail("DEFAULT.PAL 无法读取");
                return;
            }
            int[] colors = PickUniqueColors(pal, 3);
            if (colors == null)
            {
                t.Fail("DEFAULT.PAL 没有足够的唯一颜色做导入测试");
                return;
            }

            string work = TestPaths.FreshWorkDir("effectext");
            string source = Path.Combine(work, "source");
            string packDir = Path.Combine(work, "effects-ext");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(Path.Combine(source, "frames_rgba"));
            Directory.CreateDirectory(Path.Combine(source, "sound"));

            CreatePng(Path.Combine(source, "frames_rgba", "frame_00.png"), 3, 2,
                new[] { 0, colors[0], colors[1], colors[2], 0, colors[0] }, pal);
            CreatePng(Path.Combine(source, "frames_rgba", "frame_01.png"), 2, 1,
                new[] { colors[1], 0 }, pal);
            File.WriteAllBytes(Path.Combine(source, "sound", "16.wav"), new byte[] { 1, 2, 3, 4 });
            WriteManifest(source, "PackTest", 16, 7, "sound/16.wav", true);

            int originalNb;
            ShEffect effect = null;
            try
            {
                int rc = ShEffect.Open(effectPath, out effect);
                t.EqInt(0, rc, "拓展特效：原版 EFFECT.LIB 可打开");
                if (rc != 0 || effect == null) return;
                originalNb = effect.Nb;
            }
            finally
            {
                if (effect != null) effect.Close();
            }

            string effectHashBefore = TestPaths.Sha256(effectPath);
            string manHashBefore = TestPaths.Sha256(manPath);
            ExtensionEffectImportResult first =
                EffectExtensionPack.ImportFromExportFolder(packDir, source, originalNb, palPath);
            t.EqInt(originalNb + 1, first.NewEffectId, "拓展特效：首次导入编号 = 原版数量 + 1");
            t.EqInt(2, first.FrameCount, "拓展特效：导入帧数 = 素材 manifest 帧数");
            t.EqInt(7, first.Hit, "拓展特效：hit 取自 manifest");
            t.Check(first.SoundCopied, "拓展特效：音效复制到拓展包");
            t.EqStr("PackTest_fx16_" + (originalNb + 1).ToString(CultureInfo.InvariantCulture),
                first.Name, "拓展特效：名称由素材目标与编号组成");
            t.Check(first.BackupPath == null, "拓展特效：首次创建 pack.txt 没有备份");
            t.Check(File.Exists(Path.Combine(packDir, "pack.txt")), "拓展特效：写入了 pack.txt");

            EffectExtensionPack pack = EffectExtensionPack.Load(packDir);
            t.EqInt(1, pack.Effects.Count, "拓展特效：pack.txt 重读 1 个特效");
            t.EqInt(originalNb + 1, pack.Effects[0].EffectId, "拓展特效：重读编号一致");
            t.EqInt(2, pack.Effects[0].Frames.Count, "拓展特效：重读帧数一致");
            t.Check(string.IsNullOrEmpty(pack.ValidateAgainstEffectCount(originalNb)),
                "拓展特效：编号连续性与原版数量匹配");
            byte[] expected0 = new byte[] { 0, (byte)colors[0], (byte)colors[1],
                                             (byte)colors[2], 0, (byte)colors[0] };
            byte[] expected1 = new byte[] { (byte)colors[1], 0 };
            t.EqBytes(expected0, File.ReadAllBytes(Path.Combine(packDir,
                pack.Effects[0].Frames[0].RelativePath.Replace('/', Path.DirectorySeparatorChar))),
                "拓展特效：第 0 帧精确映射回原调色板索引");
            t.EqBytes(expected1, File.ReadAllBytes(Path.Combine(packDir,
                pack.Effects[0].Frames[1].RelativePath.Replace('/', Path.DirectorySeparatorChar))),
                "拓展特效：第 1 帧精确映射回原调色板索引");
            t.EqStr("sound/" + (originalNb + 1).ToString(CultureInfo.InvariantCulture) + ".wav",
                pack.Effects[0].SoundRelativePath, "拓展特效：音效存为 sound/<新编号>.wav");

            ShMan man = null;
            ShEffect opened = null;
            try
            {
                t.EqInt(0, ShMan.Open(manPath, out man), "拓展特效：MAN 可打开以校验清单");
                t.EqInt(0, ShEffect.Open(effectPath, out opened), "拓展特效：EFFECT 可打开以校验清单");
                if (man != null && opened != null)
                {
                    SkillResourceInventory inv = SkillResourceInventory.Read(man, opened, pack);
                    EffectResourceInfo found = null;
                    for (int i = 0; i < inv.Effects.Count; i++)
                        if (inv.Effects[i].EffectId == pack.Effects[0].EffectId) found = inv.Effects[i];
                    t.Check(found != null, "拓展特效：资源清单包含新特效");
                    if (found != null)
                    {
                        t.Check(!found.IsOriginal, "拓展特效：资源清单把新特效标为非原版");
                        t.EqInt(2, found.FrameCount, "拓展特效：资源清单帧数正确");
                        t.EqStr(pack.Effects[0].Name, found.Name, "拓展特效：资源清单保留名称");
                    }
                }
            }
            finally
            {
                if (opened != null) opened.Close();
                if (man != null) man.Close();
            }

            byte[] packBeforeSecond = File.ReadAllBytes(Path.Combine(packDir, "pack.txt"));
            ExtensionEffectImportResult second =
                EffectExtensionPack.ImportFromExportFolder(packDir, source, originalNb, palPath);
            t.EqInt(originalNb + 2, second.NewEffectId, "拓展特效：再次导入追加到下一个编号");
            t.EqInt(2, second.FrameCount, "拓展特效：第二次导入帧数一致");
            t.Check(second.BackupPath != null && File.Exists(second.BackupPath),
                "拓展特效：再次导入前备份 pack.txt");
            if (second.BackupPath != null && File.Exists(second.BackupPath))
                t.EqBytes(packBeforeSecond, File.ReadAllBytes(second.BackupPath),
                    "拓展特效：pack.txt 备份逐字节等于导入前");
            t.Check(File.Exists(Path.Combine(packDir, "frames", second.NewEffectId.ToString(
                CultureInfo.InvariantCulture), "frame_00.idx")), "拓展特效：第二次导入写入新帧目录");

            t.Section("preview-merge");
            EffectExtensionPack packForMerge = EffectExtensionPack.Load(packDir);
            byte[] mergedBytes = packForMerge.BuildMergedEffectLibrary(File.ReadAllBytes(effectPath));
            string mergedPath = Path.Combine(work, "preview-merged.lib");
            File.WriteAllBytes(mergedPath, mergedBytes);
            ShEffect merged = null;
            try
            {
                t.EqInt(0, ShEffect.Open(mergedPath, out merged), "预览合并：C# 合并结果可被 ShEffect 打开");
                if (merged != null)
                {
                    t.EqInt(originalNb + 2, merged.Nb, "预览合并：表B 增加两个拓展特效");
                    t.EqInt(2, merged.FrameCount(originalNb), "预览合并：第一个拓展特效帧数正确");
                    t.EqInt(2, merged.FrameCount(originalNb + 1), "预览合并：第二个拓展特效帧数正确");
                    byte[] px; int w = 0, h = 0, entry = 0;
                    int rc = merged.Frame(originalNb, 0, out px, out w, out h, out entry);
                    t.EqInt(0, rc, "预览合并：第一个拓展特效首帧可解码");
                    if (rc == 0)
                    {
                        t.EqInt(3, w, "预览合并：首帧宽正确");
                        t.EqInt(2, h, "预览合并：首帧高正确");
                        t.EqBytes(expected0, px, "预览合并：首帧像素正确");
                    }
                }
            }
            finally
            {
                if (merged != null) merged.Close();
            }
            ShEffect mergedMem = null;
            try
            {
                t.EqInt(0, ShEffect.OpenMemory(mergedBytes, out mergedMem),
                    "预览合并：内存打开成功（不需要写临时文件）");
                if (mergedMem != null)
                {
                    t.EqInt(originalNb + 2, mergedMem.Nb, "预览合并：内存打开的表B 数量正确");
                    t.EqInt(2, mergedMem.FrameCount(originalNb), "预览合并：内存打开的帧数正确");
                    byte[] mpx; int mw = 0, mh = 0, mentry = 0;
                    t.EqInt(0, mergedMem.Frame(originalNb, 0, out mpx, out mw, out mh, out mentry),
                        "预览合并：内存打开的帧可解码");
                    t.EqInt(3, mw, "预览合并：内存打开的帧宽正确");
                    t.EqInt(2, mh, "预览合并：内存打开的帧高正确");
                    t.EqBytes(expected0, mpx, "预览合并：内存打开的帧像素正确");
                }
            }
            finally
            {
                if (mergedMem != null) mergedMem.Close();
            }

            string badSource = Path.Combine(work, "bad-source");
            Directory.CreateDirectory(Path.Combine(badSource, "frames_rgba"));
            WriteManifest(badSource, "BadColor", 16, 7, null, false);
            // 非法颜色的素材：验证转换在写包前失败。
            int missingRgb;
            FindMissingColor(pal, out missingRgb);
            using (var bmp = new Bitmap(1, 1, PixelFormat.Format32bppArgb))
            {
                bmp.SetPixel(0, 0, Color.FromArgb(255, (missingRgb >> 16) & 0xFF,
                    (missingRgb >> 8) & 0xFF, missingRgb & 0xFF));
                bmp.Save(Path.Combine(badSource, "frames_rgba", "frame_00.png"), ImageFormat.Png);
            }
            byte[] packBeforeBad = File.ReadAllBytes(Path.Combine(packDir, "pack.txt"));
            bool threw = false;
            try
            {
                EffectExtensionPack.ImportFromExportFolder(packDir, badSource, originalNb, palPath);
            }
            catch (InvalidOperationException)
            {
                threw = true;
            }
            t.Check(threw, "拓展特效：调色板外颜色导致导入失败");
            t.EqBytes(packBeforeBad, File.ReadAllBytes(Path.Combine(packDir, "pack.txt")),
                "拓展特效：失败导入不改 pack.txt");
            t.Check(!Directory.Exists(Path.Combine(packDir, "frames",
                    (originalNb + 3).ToString(CultureInfo.InvariantCulture))),
                "拓展特效：失败导入不留下帧目录");
            t.EqStr(effectHashBefore, TestPaths.Sha256(effectPath),
                "拓展特效：导入期间原版 EFFECT.LIB 哈希不变");
            t.EqStr(manHashBefore, TestPaths.Sha256(manPath),
                "拓展特效：导入期间原版 MAN.LIB 哈希不变");

            t.Section("pack-format");
            EffectExtensionPack roundTrip = new EffectExtensionPack();
            var roundEffect = new ExtensionEffect { EffectId = originalNb + 1, Hit = 9, Name = "RoundTrip" };
            roundEffect.Frames.Add(new ExtensionEffectFrame
            {
                Index = 0, Width = 1, Height = 1, AnchorX = -2, AnchorY = 3,
                RelativePath = "frames/round/frame_00.idx"
            });
            roundTrip.Effects.Add(roundEffect);
            string roundDir = Path.Combine(work, "roundtrip");
            roundTrip.Save(roundDir);
            EffectExtensionPack reloaded = EffectExtensionPack.Load(roundDir);
            t.EqInt(1, reloaded.Effects.Count, "拓展包格式：Save/Load 往返 1 个特效");
            if (reloaded.Effects.Count == 1)
            {
                t.EqInt(roundEffect.EffectId, reloaded.Effects[0].EffectId, "拓展包格式：编号往返");
                t.EqInt(9, reloaded.Effects[0].Hit, "拓展包格式：hit 往返");
                t.EqStr("RoundTrip", reloaded.Effects[0].Name, "拓展包格式：名称往返");
                t.EqInt(1, reloaded.Effects[0].Frames.Count, "拓展包格式：帧数往返");
                if (reloaded.Effects[0].Frames.Count == 1)
                {
                    ExtensionEffectFrame fr = reloaded.Effects[0].Frames[0];
                    t.EqInt(1, fr.Width, "拓展包格式：帧宽往返");
                    t.EqInt(1, fr.Height, "拓展包格式：帧高往返");
                    t.EqInt(-2, fr.AnchorX, "拓展包格式：锚点 X 往返");
                    t.EqInt(3, fr.AnchorY, "拓展包格式：锚点 Y 往返");
                    t.EqStr("frames/round/frame_00.idx", fr.RelativePath, "拓展包格式：帧路径往返");
                }
                t.Check(string.IsNullOrEmpty(reloaded.ValidateAgainstEffectCount(originalNb)),
                    "拓展包格式：编号与原版数量匹配");
            }

            string badPackDir = Path.Combine(work, "bad-pack");
            Directory.CreateDirectory(badPackDir);
            File.WriteAllText(Path.Combine(badPackDir, "pack.txt"),
                "version 1\neffect 61 hit=1\nframe 61 0 1 1 0 0 frames/a.idx\neffect 63 hit=1\n" +
                "frame 63 0 1 1 0 0 frames/b.idx\n", new UTF8Encoding(false));
            bool formatThrew = false;
            try { EffectExtensionPack.Load(badPackDir); }
            catch (FormatException) { formatThrew = true; }
            t.Check(formatThrew, "拓展包格式：不连续编号被拒绝");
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

        private static void FindMissingColor(ShPal pal, out int rgb)
        {
            var used = new HashSet<int>();
            for (int idx = 0; idx < 256; idx++)
            {
                int c = idx * 3;
                used.Add((pal.Rgb[c] << 16) | (pal.Rgb[c + 1] << 8) | pal.Rgb[c + 2]);
            }
            for (int r = 0; r < 256; r++)
                for (int g = 0; g < 256; g++)
                    for (int b = 0; b < 256; b++)
                    {
                        int candidate = (r << 16) | (g << 8) | b;
                        if (!used.Contains(candidate)) { rgb = candidate; return; }
                    }
            throw new InvalidOperationException("调色板覆盖了所有 RGB 颜色");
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
                        {
                            bmp.SetPixel(x, y, Color.FromArgb(0, 0, 0, 0));
                        }
                        else
                        {
                            int c = idx * 3;
                            bmp.SetPixel(x, y, Color.FromArgb(255, pal.Rgb[c], pal.Rgb[c + 1], pal.Rgb[c + 2]));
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
            sb.AppendLine("  \"hitTiming\": {\"rawValue\": " + hit.ToString(CultureInfo.InvariantCulture) + "},");
            if (!string.IsNullOrEmpty(soundRelative))
                sb.AppendLine("  \"sound\": {\"packagedFile\": \"" + soundRelative + "\"},");
            else
                sb.AppendLine("  \"sound\": null,");
            sb.AppendLine("  \"target\": {\"skillName\": \"" + skillName + "\"},");
            sb.AppendLine("  \"source\": {\"effectId\": " + sourceEffectId.ToString(CultureInfo.InvariantCulture) + "}");
            sb.AppendLine("}");
            File.WriteAllText(Path.Combine(sourceDir, "manifest.json"), sb.ToString(),
                new UTF8Encoding(false));
        }
    }
}
