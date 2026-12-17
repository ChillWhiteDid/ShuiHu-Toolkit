using System;
using System.IO;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.Tests
{
    /// <summary>
    /// 资源追加写入测试（阶段 2）：只操作临时副本，不改 out\game 下的原资源。
    /// 验证 MAN 新动作组（复制源组帧）/ EFFECT 新特效（测试图形帧）的备份、
    /// 结构闭合、计数与帧数据。
    /// </summary>
    public sealed class SkillResourceWriterTests : ITestSuite
    {
        public string Name { get { return "skillwrite"; } }

        public void Run(TestRunner t)
        {
            string manPath = Path.Combine(TestPaths.GameDataDir, "MAN.LIB");
            string effectPath = Path.Combine(TestPaths.GameDataDir, "EFFECT.LIB");
            if (!File.Exists(manPath) || !File.Exists(effectPath))
            {
                TestRunner.Info("SKIP skillwrite：缺游戏数据文件 MAN.LIB / EFFECT.LIB（目录 " +
                                TestPaths.GameDataDir + "）");
                return;
            }

            string work = TestPaths.FreshWorkDir("skillwrite");
            RunManAppend(t, manPath, work);
            RunEffectAppend(t, effectPath, work);
        }

        private static void RunManAppend(TestRunner t, string gameManPath, string work)
        {
            t.Section("man-write");
            string tempPath = Path.Combine(work, "MAN.LIB");
            File.Copy(gameManPath, tempPath, true);
            byte[] beforeBytes = File.ReadAllBytes(tempPath);

            ShMan source = null;
            try
            {
                int rc = ShMan.Open(gameManPath, out source);
                t.EqInt(0, rc, "源 MAN.LIB 可打开");
                if (rc != 0 || source == null) return;

                int oldGroups = source.ActionGroupCount(1, 0);
                t.Check(oldGroups > 0, "职业 1 有动作码 0 组");
                int sourceGroup = oldGroups - 1;

                bool threw = false;
                try
                {
                    SkillResourceWriter.AppendManActionGroup(tempPath, 1, 0, oldGroups + 3);
                }
                catch (ArgumentOutOfRangeException)
                {
                    threw = true;
                }
                t.Check(threw, "MAN 追加：源动作组越界时抛参数异常");
                t.EqBytes(beforeBytes, File.ReadAllBytes(tempPath),
                    "MAN 追加：失败的追加不修改原文件");

                ManActionAppendResult result =
                    SkillResourceWriter.AppendManActionGroup(tempPath, 1, 0, sourceGroup);
                t.EqInt(1, result.ClassIndex, "MAN 追加：目标职业 = 1");
                t.EqInt(0, result.ActionCode, "MAN 追加：动作码 = 0");
                t.EqInt(sourceGroup, result.SourceGroupIndex, "MAN 追加：源组序号原样记录");
                t.EqInt(oldGroups, result.NewActionGroupIndex, "MAN 追加：新组序号 = 原同动作码组数");
                t.Check(!string.IsNullOrEmpty(result.BackupPath) && File.Exists(result.BackupPath),
                    "MAN 追加：生成了备份文件");
                t.EqBytes(beforeBytes, File.ReadAllBytes(result.BackupPath),
                    "MAN 追加：备份逐字节等于写入前文件");
                t.EqInt(beforeBytes.Length, result.FileSizeBefore, "MAN 追加：FileSizeBefore 正确");
                t.Check(result.FileSizeAfter > beforeBytes.Length, "MAN 追加：文件变大");
                t.Check(result.EntryCountAfter > result.EntryCountBefore, "MAN 追加：条目数增加");
                t.EqInt(result.TableBItemCountBefore + 4, result.TableBItemCountAfter,
                    "MAN 追加：表B 增加 4 段");

                ShMan after = null;
                try
                {
                    rc = ShMan.Open(tempPath, out after);
                    t.EqInt(0, rc, "MAN 追加：新文件可打开");
                    if (rc == 0 && after != null)
                    {
                        t.EqInt(oldGroups + 1, after.ActionGroupCount(1, 0),
                            "MAN 追加：职业 1 动作码 0 组数增加 1");
                        t.EqInt(result.EntryCountAfter, after.Count,
                            "MAN 追加：ShMan.Count 与结果一致");
                        t.EqInt(result.TableBItemCountAfter, after.Nb,
                            "MAN 追加：ShMan.Nb 与结果一致");

                        for (int facing = 0; facing < 4; facing++)
                        {
                            int sf, sl, nf, nl;
                            int srcRc = source.AnimRange(1, 0, sourceGroup, facing, out sf, out sl);
                            int newRc = after.AnimRange(1, 0, oldGroups, facing, out nf, out nl);
                            t.EqInt(0, srcRc, "MAN 追加：源组朝向 " + facing + " 可读");
                            t.EqInt(0, newRc, "MAN 追加：新组朝向 " + facing + " 可读");
                            if (srcRc == 0 && newRc == 0)
                            {
                                t.EqInt(sl - sf + 1, nl - nf + 1,
                                    "MAN 追加：新组朝向 " + facing + " 帧数 = 源组");
                                byte[] spx, npx;
                                int sw, sh, nw, nh;
                                int sfr = source.FrameEntry(sf, out spx, out sw, out sh);
                                int nfr = after.FrameEntry(nf, out npx, out nw, out nh);
                                t.EqInt(0, sfr, "MAN 追加：源组首帧可解码 朝向 " + facing);
                                t.EqInt(0, nfr, "MAN 追加：新组首帧可解码 朝向 " + facing);
                                if (sfr == 0 && nfr == 0)
                                {
                                    t.EqInt(sw, nw, "MAN 追加：首帧宽相同 朝向 " + facing);
                                    t.EqInt(sh, nh, "MAN 追加：首帧高相同 朝向 " + facing);
                                    t.EqBytes(spx, npx, "MAN 追加：首帧像素相同 朝向 " + facing);
                                }
                            }
                        }
                    }
                }
                finally
                {
                    if (after != null) after.Close();
                }
                TestRunner.Info("skillwrite：MAN 新动作组校验通过（职业 1，源组 " + sourceGroup +
                                " → 新组 " + oldGroups + "）");
            }
            finally
            {
                if (source != null) source.Close();
            }
        }

        private static void RunEffectAppend(TestRunner t, string gameEffectPath, string work)
        {
            t.Section("effect-write");
            string tempPath = Path.Combine(work, "EFFECT.LIB");
            File.Copy(gameEffectPath, tempPath, true);
            byte[] beforeBytes = File.ReadAllBytes(tempPath);

            ShEffect before = null;
            try
            {
                int rc = ShEffect.Open(gameEffectPath, out before);
                t.EqInt(0, rc, "源 EFFECT.LIB 可打开");
                if (rc != 0 || before == null) return;
                int oldNb = before.Nb;
                int oldFrames = before.FrameCount(0);

                bool threw = false;
                try { SkillResourceWriter.AppendEffect(tempPath, 0); }
                catch (ArgumentOutOfRangeException) { threw = true; }
                t.Check(threw, "EFFECT 追加：帧数 0 抛参数异常");
                threw = false;
                try { SkillResourceWriter.AppendEffect(tempPath, 256); }
                catch (ArgumentOutOfRangeException) { threw = true; }
                t.Check(threw, "EFFECT 追加：帧数 256 抛参数异常");
                t.EqBytes(beforeBytes, File.ReadAllBytes(tempPath),
                    "EFFECT 追加：失败的追加不修改原文件");

                EffectAppendResult result = SkillResourceWriter.AppendEffect(tempPath, 3);
                t.EqInt(oldNb + 1, result.NewEffectId, "EFFECT 追加：新特效号 = 原表B 项数 + 1");
                t.EqInt(3, result.Frames, "EFFECT 追加：帧数 = 3");
                t.Check(!string.IsNullOrEmpty(result.BackupPath) && File.Exists(result.BackupPath),
                    "EFFECT 追加：生成了备份文件");
                t.EqBytes(beforeBytes, File.ReadAllBytes(result.BackupPath),
                    "EFFECT 追加：备份逐字节等于写入前文件");
                t.Check(result.FileSizeAfter > beforeBytes.Length, "EFFECT 追加：文件变大");
                t.EqInt(result.TableBItemCountBefore + 1, result.TableBItemCountAfter,
                    "EFFECT 追加：表B 增加 1 项");
                t.EqInt(result.EntryCountBefore + 3, result.EntryCountAfter,
                    "EFFECT 追加：条目数增加 3");

                ShEffect after = null;
                try
                {
                    rc = ShEffect.Open(tempPath, out after);
                    t.EqInt(0, rc, "EFFECT 追加：新文件可打开");
                    if (rc == 0 && after != null)
                    {
                        t.EqInt(oldNb + 1, after.Nb, "EFFECT 追加：ShEffect.Nb 增加 1");
                        t.EqInt(3, after.FrameCount(result.NewEffectId - 1),
                            "EFFECT 追加：新特效帧数为 3");
                        t.EqInt(oldFrames, after.FrameCount(0), "EFFECT 追加：原特效 1 帧数不变");

                        for (int pos = 0; pos < 3; pos++)
                        {
                            byte[] px;
                            int w, h, entry;
                            int frc = after.Frame(result.NewEffectId - 1, pos, out px, out w, out h, out entry);
                            t.EqInt(0, frc, "EFFECT 追加：新特效第 " + pos + " 帧可解码");
                            if (frc == 0)
                            {
                                t.EqInt(result.FrameWidth, w, "EFFECT 追加：第 " + pos + " 帧宽正确");
                                t.EqInt(result.FrameHeight, h, "EFFECT 追加：第 " + pos + " 帧高正确");
                                t.Check(px != null && px.Length == w * h,
                                    "EFFECT 追加：第 " + pos + " 帧像素长度正确");
                            }
                        }
                    }
                }
                finally
                {
                    if (after != null) after.Close();
                }
            }
            finally
            {
                if (before != null) before.Close();
            }
        }
    }
}
