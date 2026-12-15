using System;
using System.Collections.Generic;
using System.IO;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.Tests
{
    /// <summary>
    /// MAP（棋盘）/ ACT（布阵表）数据层测试套件，套件名 <c>mapact</c>。
    ///
    /// <para>依据：<c>doc\reverse\core\ShuiHu-分析报告.md</c> §4.11.1 / §4.11.3 / §4.19 / §4.36.2
    /// （格式已 63/63 全库闭合），以及旧 C <c>mapfile.c/h</c> 的返回码契约。</para>
    ///
    /// <para><b>强不变量优先</b>：本套件不只验「不报错」，而是逐文件重算
    /// 「size == 9 + 5n」「n &gt;= w*h」「记录流恰好铺满、0 残留」，
    /// 以及 ACT「size == 11 + 38n」「记录坐标严格落在同名 MAP 的 w×h 内」。
    /// 结构测试都跑在 <c>out\game\Map\</c> 原件上（只读）；所有写盘测试都先复制到
    /// <c>out\tmp\tests\mapact\</c>，绝不改游戏本体数据。</para>
    /// </summary>
    public sealed class MapActTests : ITestSuite
    {
        /// <summary>套件名。</summary>
        public string Name { get { return "mapact"; } }

        /// <summary>执行套件。</summary>
        public void Run(TestRunner t)
        {
            string mapDir = TestPaths.GameMapDir;
            if (!Directory.Exists(mapDir))
            {
                TestRunner.Info("SKIP mapact：缺少游戏地图目录 " + mapDir + "（out\\game 是 gitignore 的本机副本）");
                return;
            }
            string[] maps = ListByExtension(mapDir, ".MAP");
            string[] acts = ListByExtension(mapDir, ".ACT");
            if (maps.Length == 0 && acts.Length == 0)
            {
                TestRunner.Info("SKIP mapact：" + mapDir + " 下没有 .MAP / .ACT 文件");
                return;
            }

            string work = TestPaths.FreshWorkDir("mapact");
            try
            {
                CheckMapClosure(t, maps);
                CheckActClosure(t, acts, mapDir);
                CheckRoundTrip(t, mapDir, work);
                CheckMapEdit(t, mapDir, work);
                CheckActFields(t, mapDir, work);
                CheckActInsertDelete(t, mapDir, work);
                CheckBackup(t, mapDir, work);
                CheckSynthetic(t, work);
                CheckErrorCodes(t, work);
            }
            catch (Exception ex)
            {
                t.Fail("套件异常：" + ex.GetType().Name + ": " + ex.Message);
            }
        }

        // ================================================================ 全库闭合

        private static void CheckMapClosure(TestRunner t, string[] maps)
        {
            t.Section("closure/MAP");
            if (maps.Length == 0)
            {
                TestRunner.Info("SKIP closure/MAP：Map 目录没有 .MAP 文件");
                return;
            }

            int loaded = 0;
            int bad = 0;
            long cellsTotal = 0;
            long layersTotal = 0;
            long recordsTotal = 0;
            int flagViol = 0;
            int subViol = 0;
            int tailViol = 0;
            string firstBad = null;

            foreach (string path in maps)
            {
                string name = Path.GetFileName(path);

                ShMap m;
                int rc = ShMap.Load(path, out m);
                if (rc != 0)
                {
                    bad++;
                    if (firstBad == null) firstBad = name + " Load=" + rc;
                    continue;
                }
                loaded++;

                byte[] raw;
                try { raw = File.ReadAllBytes(path); }
                catch (Exception ex)
                {
                    bad++;
                    if (firstBad == null) firstBad = name + " 读文件失败 " + ex.GetType().Name;
                    continue;
                }

                // ---- 独立重算：不依赖 ShMap 的内部索引，按报告 §4.36.2 的链式读法走一遍 ----
                bool ok = raw.Length >= ShMap.Hdr + ShMap.Rec;
                string why = ok ? null : "太短";
                int w = 0, h = 0, cells = 0, n = 0, layers = 0;
                if (ok)
                {
                    w = ByteUtil.U16(raw, 5);
                    h = ByteUtil.U16(raw, 7);
                    if (w <= 0 || h <= 0)
                    {
                        ok = false;
                        why = "w/h 非正";
                    }
                    else
                    {
                        cells = w * h;
                        if ((raw.Length - ShMap.Hdr) % ShMap.Rec != 0)
                        {
                            ok = false;
                            why = "长度不是 9+5n";
                        }
                        else
                        {
                            n = (raw.Length - ShMap.Hdr) / ShMap.Rec;
                            if (n < cells)
                            {
                                ok = false;
                                why = "n < w*h";
                            }
                            else
                            {
                                int off = ShMap.Hdr;
                                for (int i = 0; i < cells && ok; i++)
                                {
                                    if (off + ShMap.Rec > raw.Length)
                                    {
                                        ok = false;
                                        why = "记录流提前结束";
                                        break;
                                    }
                                    CheckMapRecordFacts(raw, off, ref flagViol, ref subViol, ref tailViol);
                                    while ((raw[off + ShMap.FlagOff] & ShMap.FlagHasLayer) != 0)
                                    {
                                        off += ShMap.Rec;
                                        if (off + ShMap.Rec > raw.Length)
                                        {
                                            ok = false;
                                            why = "附加层链越界";
                                            break;
                                        }
                                        CheckMapRecordFacts(raw, off, ref flagViol, ref subViol, ref tailViol);
                                        layers++;
                                    }
                                    if (!ok) break;
                                    off += ShMap.Rec;
                                }
                                if (ok && off != raw.Length)
                                {
                                    ok = false;
                                    why = "尾部残留 " + (raw.Length - off) + " B";
                                }
                                if (ok && n != cells + layers)
                                {
                                    ok = false;
                                    why = "n != w*h+附加层数";
                                }
                            }
                        }
                    }
                }

                if (!ok)
                {
                    bad++;
                    if (firstBad == null) firstBad = name + " 记录流未闭合（" + why + "）";
                    continue;
                }
                if (w != m.W || h != m.H || cells != m.Cells || n != m.N ||
                    layers != m.Layers || raw.Length != m.Size)
                {
                    bad++;
                    if (firstBad == null)
                        firstBad = name + " 解析结果与独立重算不一致（W/H/Cells/N/Layers/Size）";
                    continue;
                }

                recordsTotal += n;
                cellsTotal += cells;
                layersTotal += layers;
            }

            t.EqInt(maps.Length, loaded, "MAP 全库 " + maps.Length + " 张全部 Load 成功");
            t.Check(bad == 0,
                "MAP 全库记录流恰好铺满（size==9+5n、n>=w*h、0 残留）" +
                (firstBad == null ? "" : "；首个问题：" + firstBad));
            t.EqInt(0, flagViol, "MAP flag 只出现 0 / 2（分析报告 §4.11.1 全库事实）");
            t.EqInt(0, subViol, "MAP sub 只出现 0 / 0x40 / 0x80 / 0xC0（同上）");
            t.EqInt(0, tailViol, "MAP 记录 +4 恒 0（同上）");
            TestRunner.Info("MAP 全库统计：文件 " + maps.Length + " 个，格 " + cellsTotal +
                " 个，记录 " + recordsTotal + " 条，附加层 " + layersTotal + " 条，闭合异常 " + bad + " 个");
        }

        /// <summary>累计单条 5 B 记录的数据事实违规（flag 只取 0/2、sub 只取 0/40/80/C0、tail 恒 0）。</summary>
        private static void CheckMapRecordFacts(byte[] raw, int off, ref int flagViol, ref int subViol, ref int tailViol)
        {
            int f = raw[off + ShMap.FlagOff];
            if (f != 0 && f != 2) flagViol++;
            int s = raw[off + ShMap.SubOff];
            if (s != 0 && s != 0x40 && s != 0x80 && s != 0xC0) subViol++;
            if (raw[off + ShMap.TailOff] != 0) tailViol++;
        }

        private static void CheckActClosure(TestRunner t, string[] acts, string mapDir)
        {
            t.Section("closure/ACT");
            if (acts.Length == 0)
            {
                TestRunner.Info("SKIP closure/ACT：Map 目录没有 .ACT 文件");
                return;
            }

            var mapDims = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
            int loaded = 0;
            int bad = 0;
            int noMap = 0;
            int oobViol = 0;
            int teamViol = 0;
            int f4Viol = 0;
            int faViol = 0;
            int flagViol = 0;
            int actionViol = 0;
            int typeViol = 0;
            int slotViol = 0;
            long records = 0;
            string firstBad = null;
            string firstOob = null;
            string firstTeam = null;
            string firstF4 = null;
            string firstFa = null;
            string firstFlag = null;
            string firstAction = null;
            string firstType = null;
            string firstSlot = null;

            foreach (string path in acts)
            {
                string name = Path.GetFileName(path);
                string baseName = Path.GetFileNameWithoutExtension(path);

                ShAct a;
                int rc = ShAct.Load(path, out a);
                if (rc != 0)
                {
                    bad++;
                    if (firstBad == null) firstBad = name + " Load=" + rc;
                    continue;
                }
                loaded++;

                byte[] raw;
                try { raw = File.ReadAllBytes(path); }
                catch (Exception ex)
                {
                    bad++;
                    if (firstBad == null) firstBad = name + " 读文件失败 " + ex.GetType().Name;
                    continue;
                }

                // ---- 独立的「size == 11+38n」重算 ----
                int n = raw.Length >= ShAct.Hdr ? raw[ShAct.HdrCount] : -1;
                if (raw.Length != ShAct.Hdr + ShAct.Rec * n || a.Count != n || a.Size != raw.Length)
                {
                    bad++;
                    if (firstBad == null)
                        firstBad = name + " 长度 " + raw.Length + " != 11+38*" + n;
                    continue;
                }

                // ---- 同名 MAP 的 w/h（找不到就跳过 X/Y 检查）----
                int mw = -1;
                int mh = -1;
                int[] wh;
                if (!mapDims.TryGetValue(baseName, out wh))
                {
                    wh = null;
                    string mapPath = Path.Combine(mapDir, baseName + ".MAP");
                    if (File.Exists(mapPath))
                    {
                        ShMap mm;
                        if (ShMap.Load(mapPath, out mm) == 0) wh = new int[] { mm.W, mm.H };
                    }
                    mapDims[baseName] = wh;
                }
                if (wh != null)
                {
                    mw = wh[0];
                    mh = wh[1];
                }
                else
                {
                    noMap++;
                }

                for (int i = 0; i < n; i++)
                {
                    int type = a.Get(i, ActFields.Type, 2);
                    int f4 = a.Get(i, ActFields.F4, 1);
                    int team = a.Get(i, ActFields.Team, 1);
                    int x = a.Get(i, ActFields.X, 2);
                    int y = a.Get(i, ActFields.Y, 2);
                    int fa = a.Get(i, ActFields.Fa, 2);
                    int flag = a.Get(i, ActFields.Flag, 1);
                    int action = a.Get(i, ActFields.Action, 1);

                    if (mw >= 0 && (x < 0 || x >= mw || y < 0 || y >= mh))
                    {
                        oobViol++;
                        if (firstOob == null)
                            firstOob = name + " idx " + i + " (" + x + "," + y + ") 越出 " + mw + "x" + mh;
                    }
                    if (team != 0 && team != 1 && team != 2 && team != 4)
                    {
                        teamViol++;
                        if (firstTeam == null) firstTeam = name + " idx " + i + " team=" + team;
                    }
                    if (f4 < 0 || f4 > 3)
                    {
                        f4Viol++;
                        if (firstF4 == null) firstF4 = name + " idx " + i + " +4=" + f4;
                    }
                    if (fa != 0)
                    {
                        faViol++;
                        if (firstFa == null) firstFa = name + " idx " + i + " +0xA=" + fa;
                    }
                    if (flag != 0 && flag != 1)
                    {
                        flagViol++;
                        if (firstFlag == null) firstFlag = name + " idx " + i + " +0xE=" + flag;
                    }
                    if (action < 0 || action > 9)
                    {
                        actionViol++;
                        if (firstAction == null) firstAction = name + " idx " + i + " +0xF=" + action;
                    }
                    if (type < 0 || type > 1000)
                    {
                        typeViol++;
                        if (firstType == null) firstType = name + " idx " + i + " type=" + type;
                    }
                    for (int k = 0; k < ActFields.SlotN; k++)
                    {
                        if (a.Get(i, ActFields.SlotOff(k), 2) > 200)
                        {
                            slotViol++;
                            if (firstSlot == null) firstSlot = name + " idx " + i + " slot" + k;
                        }
                    }
                    records++;
                }
            }

            t.EqInt(acts.Length, loaded, "ACT 全库 " + acts.Length + " 个全部 Load 成功");
            t.Check(bad == 0,
                "ACT 全库长度 == 11+38n 且 count 一致" + (firstBad == null ? "" : "；首个问题：" + firstBad));
            t.EqInt(0, oobViol,
                "ACT 全库格坐标 X<w 且 Y<h（用同名 MAP 校验；无同名 MAP 的跳过 " + noMap + " 个）" +
                (firstOob == null ? "" : "；首个问题：" + firstOob));
            t.EqInt(0, teamViol, "ACT 队别只取 0/1/2/4（分析报告 §4.19）" + ViolSuffix(firstTeam));
            t.EqInt(0, f4Viol, "ACT +4 朝向只取 0..3" + ViolSuffix(firstF4));
            t.EqInt(0, faViol, "ACT +0xA 第三坐标恒 0" + ViolSuffix(firstFa));
            t.EqInt(0, flagViol, "ACT +0xE 布尔只取 0/1" + ViolSuffix(firstFlag));
            t.EqInt(0, actionViol, "ACT +0xF 状态码只取 0..9" + ViolSuffix(firstAction));
            t.EqInt(0, typeViol, "ACT +0 类型 id 在 0..1000" + ViolSuffix(firstType));
            t.EqInt(0, slotViol, "ACT 7 个物品槽取值 <= 200（GOODS 200 条 id 空间）" + ViolSuffix(firstSlot));
            TestRunner.Info("ACT 全库统计：文件 " + acts.Length + " 个，记录 " + records +
                " 条，无同名 MAP " + noMap + " 个，长度异常 " + bad + " 个");
        }

        private static string ViolSuffix(string first)
        {
            return first == null ? "" : "；首个问题：" + first;
        }

        // ================================================================ 往返字节

        private static void CheckRoundTrip(TestRunner t, string mapDir, string workRoot)
        {
            t.Section("roundtrip");
            string dir = SubDir(workRoot, "roundtrip");
            string[] bases = { "N03", "N01", "N-ADD01" };
            int samples = 0;

            foreach (string b in bases)
            {
                string srcMap = Path.Combine(mapDir, b + ".MAP");
                if (File.Exists(srcMap))
                {
                    string dst = Path.Combine(dir, b + ".MAP");
                    File.Copy(srcMap, dst, true);
                    byte[] before = File.ReadAllBytes(dst);
                    ShMap m;
                    int rc = ShMap.Load(dst, out m);
                    t.EqInt(0, rc, b + ".MAP Load（往返样本）");
                    if (rc == 0 && m != null)
                    {
                        t.EqInt(0, m.Write(), b + ".MAP Load 后原样 Write");
                        t.EqBytes(before, File.ReadAllBytes(dst), b + ".MAP 往返后与源逐字节相同");
                        ShMap back;
                        t.EqInt(0, ShMap.Load(dst, out back), b + ".MAP 写后可重读");
                        if (back != null)
                            t.EqInt(m.N, back.N, b + ".MAP 重读记录数一致");
                        samples++;
                    }
                }

                string srcAct = Path.Combine(mapDir, b + ".ACT");
                if (File.Exists(srcAct))
                {
                    string dst = Path.Combine(dir, b + ".ACT");
                    File.Copy(srcAct, dst, true);
                    byte[] before = File.ReadAllBytes(dst);
                    ShAct a;
                    int rc = ShAct.Load(dst, out a);
                    t.EqInt(0, rc, b + ".ACT Load（往返样本）");
                    if (rc == 0 && a != null)
                    {
                        t.EqInt(0, a.Write(), b + ".ACT Load 后原样 Write");
                        t.EqBytes(before, File.ReadAllBytes(dst), b + ".ACT 往返后与源逐字节相同");
                        ShAct back;
                        t.EqInt(0, ShAct.Load(dst, out back), b + ".ACT 写后可重读");
                        if (back != null)
                            t.EqInt(a.Count, back.Count, b + ".ACT 重读记录数一致");
                        samples++;
                    }
                }
            }

            if (samples == 0)
                TestRunner.Info("SKIP roundtrip：N03 / N01 / N-ADD01 都不存在");
            else
                TestRunner.Info("往返样本：完成 " + samples + " 个文件的 Load→Write→逐字节比对");
        }

        // ================================================================ MAP 编辑语义

        private static void CheckMapEdit(TestRunner t, string mapDir, string workRoot)
        {
            t.Section("edit/MAP");
            string src = Path.Combine(mapDir, "N03.MAP");
            if (!File.Exists(src))
            {
                TestRunner.Info("SKIP edit/MAP：缺 N03.MAP");
                return;
            }

            string dir = SubDir(workRoot, "edit-map");
            string dst = Path.Combine(dir, "N03.MAP");
            File.Copy(src, dst, true);

            ShMap baseline;
            t.EqInt(0, ShMap.Load(src, out baseline), "原始 N03.MAP 基线 Load");

            // ---- 未载入实例（旧 C 空结构体路径）----
            ShMap empty = new ShMap();
            t.EqInt(-2, empty.Tile(0, 0), "未载入实例 Tile → -2");
            t.EqInt(-2, empty.LayerCount(0, 0), "未载入实例 LayerCount → -2");
            t.EqInt(-1, empty.SetTile(0, 0, 1), "未载入实例 SetTile → -1（旧 C 把 -2 归为 -1）");
            t.EqInt(-1, empty.Write(), "未载入实例 Write → -1");
            string ignored;
            t.EqInt(-1, empty.Backup(out ignored), "未载入实例 Backup → -1");
            t.Check(empty.ToArray() == null, "未载入实例 ToArray → null");

            ShMap m;
            t.EqInt(0, ShMap.Load(dst, out m), "N03.MAP 可写副本 Load");
            if (m == null) return;

            int w = m.W;
            int h = m.H;
            t.Check(w > 0 && h > 0, "尺寸有效（" + w + "x" + h + "）");
            long rawLen = new FileInfo(dst).Length;

            // ---- 越界读 ----
            t.EqInt(-1, m.Tile(-1, 0), "Tile x=-1 → -1");
            t.EqInt(-1, m.Tile(0, -1), "Tile y=-1 → -1");
            t.EqInt(-1, m.Tile(w, 0), "Tile x=W → -1");
            t.EqInt(-1, m.Tile(0, h), "Tile y=H → -1");
            t.EqInt(-1, m.Flag(-1, 0), "Flag 越界 → -1");
            t.EqInt(-1, m.Sub(w, 0), "Sub 越界 → -1");
            t.EqInt(-1, m.LayerCount(-1, -1), "LayerCount 越界 → -1");

            // ---- 越界写 / 值域（要求：SetTile 越界返回 -1）----
            t.EqInt(-1, m.SetTile(-1, 0, 1), "SetTile x=-1 → -1");
            t.EqInt(-1, m.SetTile(0, -1, 1), "SetTile y=-1 → -1");
            t.EqInt(-1, m.SetTile(w, 0, 1), "SetTile x=W → -1");
            t.EqInt(-1, m.SetTile(0, h, 1), "SetTile y=H → -1");
            t.EqInt(-2, m.SetTile(0, 0, -1), "SetTile 值 -1 → -2");
            t.EqInt(-2, m.SetTile(0, 0, 65536), "SetTile 值 65536 → -2");
            t.EqInt(baseline.Tile(0, 0), m.Tile(0, 0), "失败的写入不改变原值");

            // ---- 设置 → 读回 ----
            int old1 = m.Tile(1, 1);
            int new1 = old1 == 0 ? 1 : 0;
            t.EqInt(0, m.SetTile(1, 1, new1), "SetTile(1,1) 成功");
            t.EqInt(new1, m.Tile(1, 1), "Tile(1,1) 读回一致");

            int old2 = m.Tile(2, 2);
            t.EqInt(0, m.SetTile(2, 2, 65535), "SetTile(2,2)=65535（u16 上界）成功");
            t.EqInt(65535, m.Tile(2, 2), "u16 上界读回一致");
            t.EqInt(0, m.SetTile(2, 2, old2 == 0 ? 3 : 0), "SetTile(2,2) 改成稳定值");
            int new2 = m.Tile(2, 2);

            // ---- SetTile 不应动附加层（找一格带层的）----
            int probeX = -1;
            int probeY = -1;
            int probeLayers = 0;
            for (int y = 0; y < h && probeX < 0; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int ln = m.LayerCount(x, y);
                    if (ln > 0)
                    {
                        probeX = x;
                        probeY = y;
                        probeLayers = ln;
                        break;
                    }
                }
            }
            t.Check(probeX >= 0, "N03 至少有一格带附加层（用于验证 SetTile 不动层）");
            if (probeX >= 0)
            {
                t.EqInt(probeLayers, m.LayerCount(probeX, probeY), "附加层条数不变");
                t.EqInt(baseline.LayerTile(probeX, probeY, 0), m.LayerTile(probeX, probeY, 0), "首条附加层 tile 不变");
                t.EqInt(-1, m.LayerTile(probeX, probeY, probeLayers), "LayerTile(k=层数) → -1");
                t.EqInt(-1, m.LayerTile(probeX, probeY, -1), "LayerTile(k=-1) → -1");
            }

            // ---- Write → 重读（要求：Write 后重读一致）----
            t.EqInt(0, m.Write(), "改 tile 后 Write");
            t.EqInt(rawLen, new FileInfo(dst).Length, "改 tile 不改变文件长度");

            ShMap back;
            t.EqInt(0, ShMap.Load(dst, out back), "Write 后重读");
            if (back != null)
            {
                t.EqInt(new1, back.Tile(1, 1), "重读后 Tile(1,1) 一致");
                t.EqInt(new2, back.Tile(2, 2), "重读后 Tile(2,2) 一致");
                string diff;
                t.Check(SameExceptTwoTiles(back, baseline, 1, 1, 2, 2, out diff),
                    "重读后除被改的两格外，flag/sub/附加层全部不变" +
                    (diff == null ? "" : "（" + diff + "）"));
            }

            // ---- Adopt / AdoptFrom（撤销 / 重做）----
            byte[] snapshot = m.ToArray();
            int beforeUndo = m.Tile(3, 3);
            t.EqInt(0, m.SetTile(3, 3, beforeUndo == 0 ? 7 : 0), "撤销测试：先改 (3,3)");
            t.Check(m.Tile(3, 3) != beforeUndo, "撤销测试：值确实变了");
            t.EqInt(0, m.AdoptFrom(snapshot), "AdoptFrom(快照) 成功");
            t.EqInt(beforeUndo, m.Tile(3, 3), "AdoptFrom 后 tile 回到快照值");
            t.EqStr(dst, m.Path, "AdoptFrom 保留 Path");
            t.EqInt(-1, m.AdoptFrom(null), "AdoptFrom(null) → -1");

            ShMap adopted;
            t.EqInt(0, ShMap.Adopt(out adopted, snapshot, dst), "ShMap.Adopt(快照, path) 成功");
            if (adopted != null)
            {
                t.EqStr(dst, adopted.Path, "Adopt 保留传入 path");
                t.EqInt(beforeUndo, adopted.Tile(3, 3), "Adopt 出来的实例内容正确");
                t.EqInt(0, adopted.Write(), "Adopt 出来的实例可 Write");
            }

            ShMap noPath;
            t.EqInt(0, ShMap.Adopt(out noPath, snapshot), "Adopt（无 path）成功");
            if (noPath != null) t.EqInt(-1, noPath.Write(), "Adopt 无 path 时 Write → -1");

            ShMap badAdopt;
            t.EqInt(-1, ShMap.Adopt(out badAdopt, null), "Adopt(null) → -1");
            t.Check(badAdopt == null, "Adopt 失败时 out 参数为 null");
        }

        /// <summary>比较两个 MAP 的语义内容，允许指定的两格 tile 不同（MAP 编辑测试用）。</summary>
        private static bool SameExceptTwoTiles(ShMap a, ShMap b, int ax, int ay, int bx, int by, out string diff)
        {
            diff = null;
            if (a.W != b.W || a.H != b.H || a.N != b.N || a.Layers != b.Layers)
            {
                diff = "尺寸 / 记录数不同";
                return false;
            }
            for (int y = 0; y < a.H; y++)
            {
                for (int x = 0; x < a.W; x++)
                {
                    bool edited = (x == ax && y == ay) || (x == bx && y == by);
                    if (!edited && a.Tile(x, y) != b.Tile(x, y))
                    {
                        diff = "tile @" + x + "," + y;
                        return false;
                    }
                    if (a.Flag(x, y) != b.Flag(x, y))
                    {
                        diff = "flag @" + x + "," + y;
                        return false;
                    }
                    if (a.Sub(x, y) != b.Sub(x, y))
                    {
                        diff = "sub @" + x + "," + y;
                        return false;
                    }
                    int ln = a.LayerCount(x, y);
                    if (ln != b.LayerCount(x, y))
                    {
                        diff = "附加层数 @" + x + "," + y;
                        return false;
                    }
                    for (int k = 0; k < ln; k++)
                    {
                        if (a.LayerTile(x, y, k) != b.LayerTile(x, y, k))
                        {
                            diff = "附加层 tile @" + x + "," + y + "#" + k;
                            return false;
                        }
                    }
                }
            }
            return true;
        }

        // ================================================================ ACT 字段读写

        private static void CheckActFields(TestRunner t, string mapDir, string workRoot)
        {
            t.Section("field/ACT");
            string src = Path.Combine(mapDir, "N03.ACT");
            if (!File.Exists(src))
            {
                TestRunner.Info("SKIP field/ACT：缺 N03.ACT");
                return;
            }

            string dir = SubDir(workRoot, "field-act");
            string dst = Path.Combine(dir, "N03.ACT");
            File.Copy(src, dst, true);

            // ---- 未载入实例 ----
            ShAct empty = new ShAct();
            t.EqInt(-2, empty.Get(0, ActFields.Type, 2), "未载入实例 Get → -2");
            t.EqInt(-2, empty.Set(0, ActFields.Type, 2, 0), "未载入实例 Set → -2");
            t.EqInt(-1, empty.Delete(0), "未载入实例 Delete → -1");
            t.EqInt(-1, empty.Insert(0, new byte[ShAct.Rec]), "未载入实例 Insert → -1");
            t.EqInt(-1, empty.Write(), "未载入实例 Write → -1");
            string ignored;
            t.EqInt(-1, empty.Backup(out ignored), "未载入实例 Backup → -1");
            t.Check(empty.ToArray() == null, "未载入实例 ToArray → null");
            t.Check(empty.GetRecord(0) == null, "未载入实例 GetRecord → null");

            ShAct a;
            t.EqInt(0, ShAct.Load(dst, out a), "N03.ACT Load");
            if (a == null) return;
            int n = a.Count;
            t.Check(n > 0, "记录数 > 0（实际 " + n + " 条，" + a.Size + " B）");
            t.EqInt(ShAct.Hdr + ShAct.Rec * n, a.Size, "Size == 11+38n");
            t.Check(a.GetRecord(-1) == null, "GetRecord(-1) → null");
            t.Check(a.GetRecord(n) == null, "GetRecord(Count) → null");
            t.Check(a.GetRecord(0) != null && a.GetRecord(0).Length == ShAct.Rec, "GetRecord(0) 返回 38 B");

            int idx = n / 2;

            // ---- 1 字节字段 ----
            int oldTeam = a.Get(idx, ActFields.Team, 1);
            int newTeam = oldTeam == 1 ? 2 : 1;
            t.Check(oldTeam >= 0 && oldTeam <= 4, "队别初值在 0..4（实际 " + oldTeam + "）");
            t.EqInt(0, a.Set(idx, ActFields.Team, 1, newTeam), "Set 1 字节（team）");
            t.EqInt(newTeam, a.Get(idx, ActFields.Team, 1), "Get 1 字节读回");

            // ---- 2 字节字段 ----
            t.EqInt(0, a.Set(idx, ActFields.Type, 2, 1234), "Set 2 字节（type=1234）");
            t.EqInt(1234, a.Get(idx, ActFields.Type, 2), "Get 2 字节读回");

            // ---- 4 字节字段（高位按旧 C 的 (int)rd32 语义）----
            t.EqInt(0, a.Set(idx, ActFields.F12, 4, -1), "Set 4 字节 0xFFFFFFFF");
            t.EqInt(-1, a.Get(idx, ActFields.F12, 4), "Get 4 字节 0xFFFFFFFF → -1（与旧 C 一致）");
            t.EqInt(0, a.Set(idx, ActFields.F12, 4, 0x12345678), "Set 4 字节 0x12345678");
            t.EqInt(0x12345678, a.Get(idx, ActFields.F12, 4), "Get 4 字节读回");

            // ---- Set 落点核对（直接看字节）----
            byte[] bytes = a.ToArray();
            int p = ShAct.Hdr + idx * ShAct.Rec;
            t.EqInt(1234, ByteUtil.U16(bytes, p + ActFields.Type), "Set 2B 落在记录 +0x00");
            t.EqInt(newTeam, bytes[p + ActFields.Team], "Set 1B 落在记录 +0x05");
            t.EqInt(0x12345678, unchecked((int)ByteUtil.U32(bytes, p + ActFields.F12)), "Set 4B 落在记录 +0x12");
            t.EqInt(n, bytes[ShAct.HdrCount], "头部 count 字节 == n");

            // ---- 值域 / 非法参数 ----
            t.EqInt(-2, a.Set(idx, ActFields.Team, 1, 256), "Set 1B 256 → -2");
            t.EqInt(-2, a.Set(idx, ActFields.Team, 1, -1), "Set 1B -1 → -2");
            t.EqInt(-2, a.Set(idx, ActFields.Type, 2, 65536), "Set 2B 65536 → -2");
            t.EqInt(-2, a.Set(idx, ActFields.Type, 2, -1), "Set 2B -1 → -2");
            t.EqInt(-1, a.Get(-1, ActFields.Type, 2), "Get idx=-1 → -1");
            t.EqInt(-1, a.Get(n, ActFields.Type, 2), "Get idx=Count → -1");
            t.EqInt(-1, a.Set(n, ActFields.Type, 2, 0), "Set idx=Count → -1");
            t.EqInt(-1, a.Get(idx, -1, 2), "Get off=-1 → -1");
            t.EqInt(-1, a.Get(idx, 0, 3), "Get size=3 → -1（契约只接受 1/2/4）");
            t.EqInt(-1, a.Set(idx, 0, 3, 0), "Set size=3 → -1");
            t.EqInt(-1, a.Get(idx, ShAct.Rec - 1, 2), "Get off+size 超出 38 → -1");
            t.Check(a.Get(idx, ShAct.Rec - 2, 2) >= 0, "Get 末尾 2 字节字段（off=36）合法");
            t.EqInt(-1, a.Set(idx, ShAct.Rec, 1, 0), "Set off=38 → -1");

            // ---- 槽位偏移辅助 ----
            t.EqInt(ActFields.Slot0, ActFields.SlotOff(0), "SlotOff(0) == 0x18");
            t.EqInt(ActFields.Slot0 + 12, ActFields.SlotOff(6), "SlotOff(6) == 0x24");
            t.Check(a.Get(idx, ActFields.SlotOff(6), 2) >= 0, "第 7 个槽可读");
            t.EqInt(-1, a.Get(idx, ActFields.SlotOff(7), 2), "SlotOff(7) 越出记录 → -1");

            // ---- 写盘 → 重读 ----
            long lenBefore = new FileInfo(dst).Length;
            t.EqInt(0, a.Write(), "ACT 字段改动 Write");
            t.EqInt(lenBefore, new FileInfo(dst).Length, "改字段不改变文件长度");

            ShAct a2;
            t.EqInt(0, ShAct.Load(dst, out a2), "ACT 写后重读");
            if (a2 != null)
            {
                t.EqInt(newTeam, a2.Get(idx, ActFields.Team, 1), "重读后 1B 字段一致");
                t.EqInt(1234, a2.Get(idx, ActFields.Type, 2), "重读后 2B 字段一致");
                t.EqInt(0x12345678, a2.Get(idx, ActFields.F12, 4), "重读后 4B 字段一致");
                t.EqInt(n, a2.Count, "重读后记录数不变");
            }
        }

        // ================================================================ ACT 增删记录

        private static void CheckActInsertDelete(TestRunner t, string mapDir, string workRoot)
        {
            t.Section("act/insert-delete");
            string src = Path.Combine(mapDir, "N03.ACT");
            if (!File.Exists(src))
            {
                TestRunner.Info("SKIP act/insert-delete：缺 N03.ACT");
                return;
            }

            string dir = SubDir(workRoot, "act-insert");
            string dst = Path.Combine(dir, "N03.ACT");
            File.Copy(src, dst, true);

            ShAct a;
            t.EqInt(0, ShAct.Load(dst, out a), "N03.ACT Load（增删样本）");
            if (a == null) return;

            int c0 = a.Count;
            int s0 = a.Size;
            byte[] baseline = a.ToArray();
            t.EqInt(ShAct.Hdr + ShAct.Rec * c0, s0, "初始长度 == 11+38n");

            byte[] rec = new byte[ShAct.Rec];
            ByteUtil.SetU16(rec, ActFields.Type, 1234);
            rec[ActFields.F4] = 1;
            rec[ActFields.Team] = 2;
            ByteUtil.SetU16(rec, ActFields.X, 3);
            ByteUtil.SetU16(rec, ActFields.Y, 4);
            ByteUtil.SetU16(rec, ActFields.Level, 7);

            // ---- 追加（idx == Count）----
            t.EqInt(0, a.Insert(c0, rec), "Insert(idx=Count) 追加");
            t.EqInt(c0 + 1, a.Count, "追加后 Count+1");
            t.EqInt(s0 + ShAct.Rec, a.Size, "追加后文件长度+38");
            t.EqInt(c0 + 1, a.ToArray()[ShAct.HdrCount], "追加后头部 count 字节同步");
            t.EqInt(1234, a.Get(c0, ActFields.Type, 2), "追加记录可读");
            t.EqBytes(rec, a.GetRecord(c0), "追加记录 38 B 原样");

            t.EqInt(0, a.Write(), "追加后 Write");
            t.EqInt(s0 + ShAct.Rec, new FileInfo(dst).Length, "磁盘文件长度 = 11+38(n+1)");
            ShAct a2;
            t.EqInt(0, ShAct.Load(dst, out a2), "追加后重载");
            if (a2 != null)
            {
                t.EqInt(c0 + 1, a2.Count, "重载 count+1");
                t.EqBytes(rec, a2.GetRecord(c0), "重载追加记录字节一致");
            }

            // ---- 中间插入（原首条后移）----
            byte[] firstRec = a.GetRecord(0);
            t.EqInt(0, a.Insert(0, rec), "Insert(idx=0) 头插");
            t.EqInt(c0 + 2, a.Count, "头插后 Count+1");
            t.EqInt(s0 + 2 * ShAct.Rec, a.Size, "头插后长度+38");
            t.EqBytes(rec, a.GetRecord(0), "头插记录在 idx 0");
            t.EqBytes(firstRec, a.GetRecord(1), "原首条后移到 idx 1");

            // ---- 删除头部 → 回到「追加后」状态 ----
            t.EqInt(0, a.Delete(0), "Delete(0)");
            t.EqInt(c0 + 1, a.Count, "删头后 Count-1");
            t.EqInt(s0 + ShAct.Rec, a.Size, "删头后长度-38");
            t.EqBytes(rec, a.GetRecord(c0), "删头不影响追加记录");

            // ---- 删掉追加记录 → 回到原始字节 ----
            t.EqInt(0, a.Delete(c0), "Delete(刚追加的那条)");
            t.EqInt(c0, a.Count, "回到原记录数");
            t.EqInt(s0, a.Size, "回到原文件长度");
            t.EqBytes(baseline, a.ToArray(), "一插一删后内存字节回到原始");
            t.EqInt(0, a.Write(), "回到原始后 Write");
            t.EqInt(s0, new FileInfo(dst).Length, "磁盘文件长度回到 11+38n");

            // ---- 边界 ----
            t.EqInt(-1, a.Delete(-1), "Delete(-1) → -1");
            t.EqInt(-1, a.Delete(a.Count), "Delete(Count) → -1");
            t.EqInt(-1, a.Insert(-1, rec), "Insert(-1) → -1");
            t.EqInt(-1, a.Insert(a.Count + 1, rec), "Insert(Count+1) → -1");
            t.EqInt(-1, a.Insert(0, null), "Insert(null) → -1");
            t.EqInt(-1, a.Insert(0, new byte[ShAct.Rec - 1]), "Insert(37 B) → -1");

            // ---- 删到只剩 1 条：旧 C 拒绝清空文件 ----
            int delFail = 0;
            while (a.Count > 1)
            {
                if (a.Delete(a.Count - 1) != 0) { delFail++; break; }
            }
            t.EqInt(0, delFail, "逐条删除到只剩 1 条全部成功");
            t.EqInt(1, a.Count, "只剩 1 条");
            t.EqInt(ShAct.Hdr + ShAct.Rec, a.Size, "1 条时长度 == 49");
            t.EqInt(-2, a.Delete(0), "只剩 1 条时 Delete → -2");

            // ---- 255 条上限 ----
            ShAct b;
            t.EqInt(0, ShAct.Load(dst, out b), "重新 Load（255 上限测试）");
            if (b != null)
            {
                int added = 0;
                while (b.Count < ShAct.Max && b.Insert(b.Count, rec) == 0) added++;
                t.EqInt(ShAct.Max - c0, added, "可一路插入到 255 条上限");
                t.EqInt(ShAct.Max, b.Count, "Count == 255");
                t.EqInt(ShAct.Hdr + ShAct.Rec * ShAct.Max, b.Size, "255 条时长 11+38*255");
                t.EqInt(-3, b.Insert(0, rec), "Count=255 时 Insert → -3");
                t.EqInt(ShAct.Max, b.Count, "失败的 Insert 不改变 Count");
                t.EqInt(0, b.Delete(0), "255 条时仍可 Delete");
                t.EqInt(ShAct.Max - 1, b.Count, "删除后 Count-1");
                t.EqInt(ShAct.Hdr + ShAct.Rec * (ShAct.Max - 1), b.Size, "删除后长度-38");
            }
        }

        // ================================================================ 备份副作用

        private static void CheckBackup(TestRunner t, string mapDir, string workRoot)
        {
            t.Section("backup");
            string root = SubDir(workRoot, "backup");
            string mapWork = SubDir(root, "map");
            string actWork = SubDir(root, "act");

            // ---- MAP：显式 Backup（要求：备份文件长度等于源）----
            string mapSrc = Path.Combine(mapDir, "N03.MAP");
            if (File.Exists(mapSrc))
            {
                string dst = Path.Combine(mapWork, "N03.MAP");
                File.Copy(mapSrc, dst, true);
                ShMap m;
                t.EqInt(0, ShMap.Load(dst, out m), "MAP 备份样本 Load");
                if (m != null)
                {
                    string bak;
                    t.EqInt(0, m.Backup(out bak), "MAP Backup 成功");
                    bool exists = !string.IsNullOrEmpty(bak) && File.Exists(bak);
                    t.Check(exists, "MAP 备份文件存在于同目录：" + bak);
                    if (exists)
                    {
                        t.EqInt(new FileInfo(mapSrc).Length, new FileInfo(bak).Length, "MAP 备份长度 == 源长度");
                        t.EqBytes(File.ReadAllBytes(mapSrc), File.ReadAllBytes(bak), "MAP 备份内容 == 源内容");
                    }

                    t.EqInt(0, m.SetTile(0, 0, m.Tile(0, 0) == 0 ? 1 : 0), "MAP 改一格（测备份副作用）");
                    t.EqInt(0, m.Write(), "MAP Write（已显式 Backup）");
                    t.EqInt(1, CountFiles(mapWork, "*.bak"), "显式 Backup 后 Write 不重复备份");
                }
            }
            else
            {
                TestRunner.Info("SKIP backup/MAP：缺 N03.MAP");
            }

            // ---- MAP：Write 的自动兜底备份 ----
            string mapSrc2 = Path.Combine(mapDir, "N01.MAP");
            if (File.Exists(mapSrc2))
            {
                string dst = Path.Combine(mapWork, "AUTO.MAP");
                File.Copy(mapSrc2, dst, true);
                ShMap m;
                t.EqInt(0, ShMap.Load(dst, out m), "MAP 自动备份样本 Load");
                if (m != null)
                {
                    t.EqInt(0, m.SetTile(0, 0, m.Tile(0, 0) == 0 ? 1 : 0), "MAP 改一格（测自动备份）");
                    t.EqInt(0, m.Write(), "MAP Write（未显式 Backup）");
                    t.EqInt(2, CountFiles(mapWork, "*.bak"), "未显式 Backup 时 Write 自动兜底备份一次");
                    string newest = NewestFile(mapWork, "AUTO_*.bak");
                    if (newest != null)
                    {
                        t.EqInt(new FileInfo(mapSrc2).Length, new FileInfo(newest).Length, "自动备份长度 == 写前长度");
                        t.EqBytes(File.ReadAllBytes(mapSrc2), File.ReadAllBytes(newest), "自动备份内容 == 写前内容");
                    }
                }
            }

            // ---- ACT：显式 Backup ----
            string actSrc = Path.Combine(mapDir, "N03.ACT");
            if (File.Exists(actSrc))
            {
                string dst = Path.Combine(actWork, "N03.ACT");
                File.Copy(actSrc, dst, true);
                ShAct a;
                t.EqInt(0, ShAct.Load(dst, out a), "ACT 备份样本 Load");
                if (a != null)
                {
                    string bak;
                    t.EqInt(0, a.Backup(out bak), "ACT Backup 成功");
                    bool exists = !string.IsNullOrEmpty(bak) && File.Exists(bak);
                    t.Check(exists, "ACT 备份文件存在于同目录：" + bak);
                    if (exists)
                    {
                        t.EqInt(new FileInfo(actSrc).Length, new FileInfo(bak).Length, "ACT 备份长度 == 源长度");
                        t.EqBytes(File.ReadAllBytes(actSrc), File.ReadAllBytes(bak), "ACT 备份内容 == 源内容");
                    }
                    t.EqInt(0, a.Set(0, ActFields.Team, 1, a.Get(0, ActFields.Team, 1) == 1 ? 2 : 1),
                        "ACT 改一个字段（测备份副作用）");
                    t.EqInt(0, a.Write(), "ACT Write（已显式 Backup）");
                    t.EqInt(1, CountFiles(actWork, "*.bak"), "ACT 显式 Backup 后 Write 不重复备份");
                }
            }
            else
            {
                TestRunner.Info("SKIP backup/ACT：缺 N03.ACT");
            }
        }

        // ================================================================ 合成数据（内存态边界）

        private static void CheckSynthetic(TestRunner t, string workRoot)
        {
            t.Section("synthetic");
            string dir = SubDir(workRoot, "synthetic");

            // ---- 1x1 MAP，无附加层 ----
            byte[] map1 = MakeMapBytes(1, 1, 1);
            ByteUtil.SetU16(map1, ShMap.Hdr + ShMap.TileOff, 42);
            string p1 = SaveTemp(dir, "min1.MAP", map1);
            ShMap m1;
            t.EqInt(0, ShMap.Load(p1, out m1), "1x1 MAP Load");
            if (m1 != null)
            {
                t.EqInt(1, m1.W, "W==1");
                t.EqInt(1, m1.H, "H==1");
                t.EqInt(1, m1.Cells, "Cells==1");
                t.EqInt(1, m1.N, "N==1");
                t.EqInt(0, m1.Layers, "Layers==0");
                t.EqInt(42, m1.Tile(0, 0), "Tile==42");
                t.EqInt(0, m1.Flag(0, 0), "Flag==0");
                t.EqInt(0, m1.Sub(0, 0), "Sub==0");
                t.EqInt(0, m1.LayerCount(0, 0), "LayerCount==0");
                t.EqInt(-1, m1.LayerTile(0, 0, 0), "无附加层时 LayerTile → -1");
                t.EqInt(-1, m1.LayerTile(0, 0, int.MaxValue), "LayerTile(k=int.MaxValue) → -1（先比条数，不溢出）");
                t.Check(m1.ToArray() != null, "载入实例 ToArray 非 null");
            }

            // ---- 1x1 MAP + 2 条链式附加层 ----
            byte[] layered = MakeMapBytes(1, 1, 3);
            ByteUtil.SetU16(layered, ShMap.Hdr + 0 * ShMap.Rec + ShMap.TileOff, 7);
            layered[ShMap.Hdr + 0 * ShMap.Rec + ShMap.FlagOff] = 2;
            ByteUtil.SetU16(layered, ShMap.Hdr + 1 * ShMap.Rec + ShMap.TileOff, 8);
            layered[ShMap.Hdr + 1 * ShMap.Rec + ShMap.FlagOff] = 2;
            layered[ShMap.Hdr + 1 * ShMap.Rec + ShMap.SubOff] = 0x40;
            ByteUtil.SetU16(layered, ShMap.Hdr + 2 * ShMap.Rec + ShMap.TileOff, 9);
            layered[ShMap.Hdr + 2 * ShMap.Rec + ShMap.SubOff] = 0x80;
            string p3 = SaveTemp(dir, "layered.MAP", layered);
            ShMap m3;
            t.EqInt(0, ShMap.Load(p3, out m3), "带 2 条链式附加层的 1x1 MAP Load");
            if (m3 != null)
            {
                t.EqInt(1, m3.Cells, "Cells==1");
                t.EqInt(3, m3.N, "N==3");
                t.EqInt(2, m3.Layers, "Layers==2");
                t.EqInt(7, m3.Tile(0, 0), "格记录 tile==7");
                t.EqInt(2, m3.LayerCount(0, 0), "附加层数==2");
                t.EqInt(8, m3.LayerTile(0, 0, 0), "层 0 tile==8（链序）");
                t.EqInt(9, m3.LayerTile(0, 0, 1), "层 1 tile==9");
                t.EqInt(-1, m3.LayerTile(0, 0, 2), "层 2 越界 → -1");
                t.EqInt(-1, m3.LayerTile(0, 0, int.MaxValue), "链式层 LayerTile(k=int.MaxValue) → -1");

                byte[] snap = m3.ToArray();
                ShMap m3b;
                t.EqInt(0, ShMap.Adopt(out m3b, snap), "Adopt 合成 MAP");
                if (m3b != null) t.EqBytes(layered, m3b.ToArray(), "Adopt 后字节与输入相同");
            }

            // ---- 只有 1 条记录的 ACT：Delete 拒绝清空 ----
            byte[] act1 = MakeActBytes(1);
            string pa = SaveTemp(dir, "one.ACT", act1);
            ShAct sa;
            t.EqInt(0, ShAct.Load(pa, out sa), "1 条记录的 ACT Load");
            if (sa != null)
            {
                t.EqInt(1, sa.Count, "Count==1");
                t.EqInt(ShAct.Hdr + ShAct.Rec, sa.Size, "Size==49");
                t.EqInt(-2, sa.Delete(0), "仅 1 条时 Delete → -2");
                byte[] rec = new byte[ShAct.Rec];
                t.EqInt(0, sa.Insert(1, rec), "1 条时允许 Insert(1) 追加");
                t.EqInt(2, sa.Count, "插入后 Count==2");
                t.EqInt(2, sa.ToArray()[ShAct.HdrCount], "头部 count==2");
                t.EqInt(ShAct.Hdr + ShAct.Rec * 2, sa.Size, "插入后 Size==87");
                t.EqInt(0, sa.Delete(0), "2 条时可 Delete");
                t.EqInt(1, sa.Count, "回到 1 条");
            }
        }

        // ================================================================ 错误码 / 坏输入

        private static void CheckErrorCodes(TestRunner t, string workRoot)
        {
            t.Section("errors");
            string dir = SubDir(workRoot, "errors");

            // ---------- MAP ----------
            t.EqInt(-1, ShMap.Load(null, out _), "MAP path=null → -1");
            t.EqInt(-1, ShMap.Load(Path.Combine(dir, "missing.MAP"), out _), "MAP 文件不存在 → -1");
            t.EqInt(-1, ShMap.Load(dir, out _), "MAP 路径是目录 → -1");
            t.EqInt(-1, ShMap.Load(SaveTemp(dir, "short.MAP", new byte[ShMap.Hdr + ShMap.Rec - 2]), out _),
                "MAP 太短（13 B）→ -1");

            byte[] badMagic = MakeMapBytes(1, 1, 1);
            badMagic[0] = (byte)'X';
            t.EqInt(-3, ShMap.Load(SaveTemp(dir, "magic.MAP", badMagic), out _), "MAP 魔数错 → -3");

            byte[] badVer = MakeMapBytes(1, 1, 1);
            badVer[4] = 2;
            t.EqInt(-3, ShMap.Load(SaveTemp(dir, "ver.MAP", badVer), out _), "MAP 版本 != 1 → -3");

            t.EqInt(-4, ShMap.Load(SaveTemp(dir, "w0.MAP", MakeMapBytes(0, 1, 1)), out _), "MAP w=0 → -4");
            t.EqInt(-4, ShMap.Load(SaveTemp(dir, "h0.MAP", MakeMapBytes(1, 0, 1)), out _), "MAP h=0 → -4");
            t.EqInt(-4, ShMap.Load(SaveTemp(dir, "w256.MAP", MakeMapBytes(256, 1, 1)), out _), "MAP w=256 超上限 → -4");

            byte[] ragged = new byte[ShMap.Hdr + 6];
            Array.Copy(MakeMapBytes(1, 1, 1), ragged, ShMap.Hdr);
            t.EqInt(-4, ShMap.Load(SaveTemp(dir, "ragged.MAP", ragged), out _), "MAP 长度不是 9+5n → -4");

            t.EqInt(-4, ShMap.Load(SaveTemp(dir, "few.MAP", MakeMapBytes(2, 2, 1)), out _), "MAP n < w*h → -4");

            byte[] overflow = MakeMapBytes(1, 1, 2);
            overflow[ShMap.Hdr + ShMap.FlagOff] = 2;
            overflow[ShMap.Hdr + ShMap.Rec + ShMap.FlagOff] = 2;
            t.EqInt(-5, ShMap.Load(SaveTemp(dir, "overflow.MAP", overflow), out _), "MAP 附加层链越界 → -5");

            t.EqInt(-5, ShMap.Load(SaveTemp(dir, "leftover.MAP", MakeMapBytes(1, 1, 2)), out _),
                "MAP 尾部残留记录 → -5");

            t.EqInt(-1, ShMap.Adopt(out _, null), "MAP Adopt(null) → -1");
            t.EqInt(-1, ShMap.Adopt(out _, new byte[ShMap.Hdr + ShMap.Rec - 2]), "MAP Adopt 太短 → -1");
            t.EqInt(-3, ShMap.Adopt(out _, badMagic), "MAP Adopt 魔数错 → -3");

            // ---------- ACT ----------
            t.EqInt(-1, ShAct.Load(null, out _), "ACT path=null → -1");
            t.EqInt(-1, ShAct.Load(Path.Combine(dir, "missing.ACT"), out _), "ACT 文件不存在 → -1");
            t.EqInt(-1, ShAct.Load(dir, out _), "ACT 路径是目录 → -1");
            t.EqInt(-1, ShAct.Load(SaveTemp(dir, "short.ACT", new byte[ShAct.Hdr + ShAct.Rec - 2]), out _),
                "ACT 太短（48 B）→ -1");

            byte[] actMagic = MakeActBytes(1);
            actMagic[1] = (byte)'X';
            t.EqInt(-3, ShAct.Load(SaveTemp(dir, "actm.ACT", actMagic), out _), "ACT 魔数错 → -3");

            byte[] actVer = MakeActBytes(1);
            actVer[ShAct.HdrVer] = 3;
            t.EqInt(-3, ShAct.Load(SaveTemp(dir, "actv.ACT", actVer), out _), "ACT ver != 2 → -3");

            byte[] actSub = MakeActBytes(1);
            actSub[ShAct.HdrSub] = 2;
            t.EqInt(-3, ShAct.Load(SaveTemp(dir, "acts.ACT", actSub), out _), "ACT sub != 1 → -3");

            byte[] actOff = MakeActBytes(1);
            ByteUtil.SetU32(actOff, ShAct.HdrDataOffset, 12);
            t.EqInt(-3, ShAct.Load(SaveTemp(dir, "acto.ACT", actOff), out _), "ACT dataOffset != 11 → -3");

            byte[] actTrunc = new byte[ShAct.Hdr + ShAct.Rec];
            Array.Copy(MakeActBytes(2), actTrunc, actTrunc.Length);
            t.EqInt(-4, ShAct.Load(SaveTemp(dir, "actt.ACT", actTrunc), out _), "ACT 长度比 count 短 → -4");

            byte[] actLong = new byte[ShAct.Hdr + ShAct.Rec * 2];
            Array.Copy(MakeActBytes(1), actLong, ShAct.Hdr + ShAct.Rec);
            t.EqInt(-4, ShAct.Load(SaveTemp(dir, "actl.ACT", actLong), out _), "ACT 长度比 count 长 → -4");

            t.EqInt(-1, ShAct.Adopt(out _, null), "ACT Adopt(null) → -1");
            t.EqInt(-3, ShAct.Adopt(out _, actMagic), "ACT Adopt 魔数错 → -3");
        }

        // ================================================================ 小工具

        private static byte[] MakeMapBytes(int w, int h, int n)
        {
            var b = new byte[ShMap.Hdr + ShMap.Rec * n];
            b[0] = (byte)'M';
            b[1] = (byte)'A';
            b[2] = (byte)'P';
            b[3] = 0;
            b[4] = 1;
            ByteUtil.SetU16(b, 5, w);
            ByteUtil.SetU16(b, 7, h);
            return b;
        }

        private static byte[] MakeActBytes(int n)
        {
            var b = new byte[ShAct.Hdr + ShAct.Rec * n];
            b[0] = (byte)'A';
            b[1] = (byte)'C';
            b[2] = (byte)'T';
            b[ShAct.HdrVer] = 2;
            b[ShAct.HdrSub] = 1;
            b[ShAct.HdrCount] = (byte)n;
            b[6] = 0;
            ByteUtil.SetU32(b, ShAct.HdrDataOffset, (uint)ShAct.DataOffset);
            return b;
        }

        private static string SaveTemp(string dir, string name, byte[] bytes)
        {
            string p = Path.Combine(dir, name);
            File.WriteAllBytes(p, bytes);
            return p;
        }

        private static string SubDir(string root, string name)
        {
            string d = Path.Combine(root, name);
            Directory.CreateDirectory(d);
            return d;
        }

        private static string[] ListByExtension(string dir, string ext)
        {
            var list = new List<string>();
            if (Directory.Exists(dir))
            {
                foreach (string p in Directory.GetFiles(dir))
                {
                    if (string.Equals(Path.GetExtension(p), ext, StringComparison.OrdinalIgnoreCase))
                        list.Add(p);
                }
            }
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list.ToArray();
        }

        private static int CountFiles(string dir, string searchPattern)
        {
            if (!Directory.Exists(dir)) return 0;
            return Directory.GetFiles(dir, searchPattern).Length;
        }

        private static string NewestFile(string dir, string searchPattern)
        {
            if (!Directory.Exists(dir)) return null;
            string best = null;
            DateTime bestTime = DateTime.MinValue;
            foreach (string p in Directory.GetFiles(dir, searchPattern))
            {
                DateTime w = File.GetLastWriteTimeUtc(p);
                if (best == null || w >= bestTime)
                {
                    best = p;
                    bestTime = w;
                }
            }
            return best;
        }
    }
}