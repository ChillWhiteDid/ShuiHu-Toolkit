using System;
using System.IO;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.Tests
{
    /// <summary>
    /// PAB 数据层测试。重点验「原字节 → 结构 → 重建」保真：
    /// 未修改时 Build() 必须与全库 63 个 .PAB 逐字节相等；文本/头字段改动后仍可重解析。
    /// </summary>
    public sealed class PabTests : ITestSuite
    {
        public string Name { get { return "pab"; } }

        public void Run(TestRunner t)
        {
            string mapDir = TestPaths.GameMapDir;
            if (!Directory.Exists(mapDir))
            {
                TestRunner.Info("SKIP pab：缺少游戏地图目录 " + mapDir);
                return;
            }
            string[] files = Directory.GetFiles(mapDir, "*.PAB");
            if (files.Length == 0)
            {
                TestRunner.Info("SKIP pab：" + mapDir + " 下没有 .PAB 文件");
                return;
            }

            string work = TestPaths.FreshWorkDir("pab");
            try
            {
                CheckRoundTrip(t, files);
                CheckHeaderEdit(t, work);
                CheckTextEdit(t, work);
            }
            catch (Exception ex)
            {
                t.Fail("套件异常：" + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static void CheckRoundTrip(TestRunner t, string[] files)
        {
            t.Section("pab/roundtrip");
            int ok = 0;
            int bad = 0;
            int segments = 0;
            int main = 0;
            int sub = 0;
            string firstBad = null;

            foreach (string path in files)
            {
                ShPab pab;
                int rc = ShPab.Load(path, out pab);
                if (rc != 0 || pab == null)
                {
                    bad++;
                    if (firstBad == null) firstBad = Path.GetFileName(path) + " load=" + rc;
                    continue;
                }
                byte[] raw = File.ReadAllBytes(path);
                byte[] built = pab.Build();
                if (built.Length != raw.Length)
                {
                    bad++;
                    if (firstBad == null)
                        firstBad = Path.GetFileName(path) + " buildLen=" + built.Length + " rawLen=" + raw.Length;
                    continue;
                }
                int diff = -1;
                for (int i = 0; i < raw.Length; i++)
                {
                    if (raw[i] != built[i]) { diff = i; break; }
                }
                if (diff >= 0)
                {
                    bad++;
                    if (firstBad == null) firstBad = Path.GetFileName(path) + " firstDiff=0x" + diff.ToString("X");
                    continue;
                }
                ok++;
                segments += pab.Segments.Count;
                foreach (ShPabSegment seg in pab.Segments)
                {
                    main += seg.Main.Count;
                    sub += seg.Sub.Count;
                }
            }

            t.EqInt(files.Length, ok + bad, "PAB 文件总数");
            t.EqInt(0, bad, "Build 与原件逐字节相同（失败示例：" + (firstBad ?? "无") + "）");
            t.Check(ok > 0, "至少一个 PAB 通过保真重建");
            TestRunner.Info("PAB 统计：文件 " + ok + "，段 " + segments + "，主流 " + main + "，副流 " + sub);
        }

        private static void CheckHeaderEdit(TestRunner t, string work)
        {
            t.Section("pab/header");
            string src = Path.Combine(TestPaths.GameMapDir, "N01.PAB");
            if (!File.Exists(src)) { TestRunner.Info("SKIP pab/header：缺少 N01.PAB"); return; }

            string dst = Path.Combine(work, "N01.PAB");
            File.Copy(src, dst, true);
            ShPab pab;
            t.EqInt(0, ShPab.Load(dst, out pab), "载入 N01.PAB");
            if (pab == null) return;

            int oldA = pab.A, oldB = pab.B, oldC = pab.C;
            pab.SetHeader(0, 76, 0);
            byte[] built = pab.Build();
            ShPab check;
            t.EqInt(0, ShPab.Adopt(built, dst, out check), "改头后重建可解析");
            if (check != null)
            {
                t.EqInt(0, check.A, "A=0");
                t.EqInt(76, check.B, "B=76");
                t.EqInt(0, check.C, "C=0");
            }
            pab.SetHeader(oldA, oldB, oldC);
            t.Check(SameBytes(File.ReadAllBytes(src), pab.Build()), "头字段还原后与原件相同");
        }

        private static void CheckTextEdit(TestRunner t, string work)
        {
            t.Section("pab/text");
            string src = Path.Combine(TestPaths.GameMapDir, "N01.PAB");
            if (!File.Exists(src)) { TestRunner.Info("SKIP pab/text：缺少 N01.PAB"); return; }

            string dst = Path.Combine(work, "N01-edit.PAB");
            File.Copy(src, dst, true);
            ShPab pab;
            t.EqInt(0, ShPab.Load(dst, out pab), "载入 N01.PAB（文本测试）");
            if (pab == null) return;

            ShPabRecord found = null;
            foreach (ShPabSegment seg in pab.Segments)
            {
                foreach (ShPabRecord r in seg.Main)
                {
                    if (r.IsText) { found = r; break; }
                }
                if (found != null) break;
            }
            t.Check(found != null, "找到一条可编辑文本记录");
            if (found == null) return;

            byte[] oldPayload = (byte[])found.Payload.Clone();
            string oldText = found.Text;
            pab.SetText(found, oldText + "〔測試〕");
            byte[] built = pab.Build();
            ShPab check;
            t.EqInt(0, ShPab.Adopt(built, dst, out check), "改文本后重建可解析");
            if (check != null)
            {
                ShPabRecord again = null;
                foreach (ShPabSegment seg in check.Segments)
                {
                    foreach (ShPabRecord r in seg.Main)
                    {
                        if (r.SegmentIndex == found.SegmentIndex && r.Index == found.Index) { again = r; break; }
                    }
                    if (again != null) break;
                }
                t.Check(again != null, "重解析后找到同一记录");
                if (again != null)
                    t.EqStr(oldText + "〔測試〕", again.Text, "文本修改可回读");
            }

            pab.SetPayload(found, oldPayload);
            t.Check(SameBytes(File.ReadAllBytes(src), pab.Build()), "文本还原后与原件相同");

            pab.SetText(found, oldText + "〔寫盤〕");
            string backup;
            int rc = pab.Write(out backup);
            t.EqInt(0, rc, "备份+原子写+重读校验");
            t.Check(!string.IsNullOrEmpty(backup) && File.Exists(backup), "生成备份文件");
            ShPab reread;
            t.EqInt(0, ShPab.Load(dst, out reread), "写后重新载入");
            if (reread != null) t.EqStr(oldText + "〔寫盤〕", FindText(reread, found), "写盘文本可回读");
        }

        private static string FindText(ShPab pab, ShPabRecord source)
        {
            foreach (ShPabSegment seg in pab.Segments)
            {
                foreach (ShPabRecord r in seg.Main)
                {
                    if (r.SegmentIndex == source.SegmentIndex && r.Index == source.Index) return r.Text;
                }
            }
            return null;
        }

        private static bool SameBytes(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }
}
