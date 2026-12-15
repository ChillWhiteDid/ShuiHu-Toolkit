using System;
using System.IO;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.Tests
{
    /// <summary>
    /// Q10「数据层打磨」新增 API 的回归测试（套件名 <c>q10</c>）。
    ///
    /// <para>覆盖 8 项：Goods s16 访问器、Save.SetLevel、Save 槽缓存 +4/+8 访问器、
    /// Save.UnlockHidden 的 Hidden/HiddenLen 同步、Human.Move 越界返回 0、Human 技能槽与 5 段表、
    /// Map.LayerSub（每条附加层自己的 z）、Grp.EntryAnchor（条目锚点）、
    /// FileIo.WriteAtomic 的 <c>allowClearReadOnly</c>。</para>
    /// </summary>
    public sealed class CoreApiQ10Tests : ITestSuite
    {
        public string Name { get { return "q10"; } }

        public void Run(TestRunner t)
        {
            GoodsSigned(t);
            SaveApi(t);
            HumanApi(t);
            MapApi(t);
            GrpApi(t);
            FileIoApi(t);
        }

        // ---------------------------------------------------------------- Goods s16

        private static void GoodsSigned(TestRunner t)
        {
            t.Section("q10 goods s16");
            string path = Path.Combine(TestPaths.GameDataDir, "GOODS.DAB");
            if (!File.Exists(path)) { Console.WriteLine("  [SKIP] 缺 GOODS.DAB"); return; }

            ShGoods g;
            t.EqInt(0, ShGoods.Load(path, out g), "GOODS 载入");
            if (g == null) return;

            // 找一件「敏捷按 s16 是负数」的道具（107 鑲銀生鐵甲 = 0xFFF6 → −10）
            int negAgiId = -1;
            int negAgiRaw = 0;
            for (int id = 0; id < 200; id++)
            {
                int raw = g.Get(id, GoodsField.Agi);
                if (raw > 0x7FFF) { negAgiId = id; negAgiRaw = raw; break; }
            }
            t.Check(negAgiId >= 0, "存在敏捷为负修正的道具");
            if (negAgiId >= 0)
            {
                int signed = g.GetSigned(negAgiId, GoodsField.Agi);
                t.EqInt(negAgiRaw - 0x10000, signed, "GetSigned = u16 − 65536（负修正）");
                t.Check(signed < 0, "GetSigned 返回负数");

                // 写回同一个值：不得改变文件字节
                t.EqInt(0, g.SetSigned(negAgiId, GoodsField.Agi, signed), "SetSigned 写回原值");
                t.EqInt(signed, g.GetSigned(negAgiId, GoodsField.Agi), "SetSigned 后 GetSigned 一致");
                t.EqInt(negAgiRaw, g.Get(negAgiId, GoodsField.Agi), "SetSigned 后 Get 仍为原 u16");
            }
            // 范围校验：超出 s16 拒绝，且内存不变
            t.EqInt(ShErr.OutOfRange, g.SetSigned(1, GoodsField.Atk, 40000), "SetSigned 超出 s16 → OutOfRange");
            t.EqInt(ShErr.BadArg, g.SetSigned(9999, GoodsField.Atk, 1), "SetSigned 道具 id 非法 → BadArg");
            int before = g.Get(1, GoodsField.Move);
            g.SetSigned(1, GoodsField.Move, -2);
            t.EqInt(-2, g.GetSigned(1, GoodsField.Move), "SetSigned(Move, -2) 生效");
            g.SetSigned(1, GoodsField.Move, before);
            t.EqInt(before, g.Get(1, GoodsField.Move), "恢复 Move 原值");
        }

        // ---------------------------------------------------------------- Save 新 API

        private static void SaveApi(TestRunner t)
        {
            t.Section("q10 save api");

            // ---- SetLevel（关卡号 u16 @13）
            string work = TestPaths.FreshWorkDir("q10");
            string sav = TestPaths.CopyEvidence("probe_stats.sav", work);
            ShSave s;
            t.EqInt(0, ShSave.Load(sav, out s), "载入 probe_stats");
            if (s == null) return;

            int oldLevel = s.Level;
            t.EqInt(0, s.SetLevel(11), "SetLevel(11)");
            t.EqInt(11, s.Level, "Level 属性已更新");
            t.EqInt(11, ByteUtil.U16(s.Data, SaveLayout.LevelOffset), "数据头 u16@13 = 11");
            t.EqInt(0, s.SetLevel(oldLevel), "SetLevel 还原");
            t.EqInt(oldLevel, ByteUtil.U16(s.Data, SaveLayout.LevelOffset), "还原后数据头一致");

            // ---- 槽缓存 +2/+4/+6/+8
            if (s.Units.Count > 0)
            {
                int v2 = s.SlotCacheGet(0, 0, SaveLayout.CacheAtk);
                t.EqInt(v2, s.SlotCacheGetAt(0, 0, 2), "SlotCacheGetAt(+2) = SlotCacheGet(Atk)");
                int v6 = s.SlotCacheGet(0, 0, SaveLayout.CacheDef);
                t.EqInt(v6, s.SlotCacheGetAt(0, 0, 6), "SlotCacheGetAt(+6) = SlotCacheGet(Def)");
                t.Check(s.SlotCacheGetAt(0, 0, 4) >= 0, "SlotCacheGetAt(+4) 可读");
                t.Check(s.SlotCacheGetAt(0, 0, 8) >= 0, "SlotCacheGetAt(+8) 可读");
                t.EqInt(0, s.SlotCacheGetAt(0, 0, 5), "非法 delta → 0");

                int old4 = s.SlotCacheGetAt(0, 0, 4);
                t.EqInt(0, s.SlotCacheSetAt(0, 0, 4, 12), "SlotCacheSetAt(+4, 12)");
                t.EqInt(12, s.SlotCacheGetAt(0, 0, 4), "回读 +4 = 12");
                t.EqInt(0, s.SlotCacheSetAt(0, 0, 4, old4), "还原 +4");
                t.EqInt(ShErr.OutOfRange, s.SlotCacheSetAt(0, 0, 4, 70000), "超 u16 → OutOfRange");
                t.EqInt(ShErr.BadArg, s.SlotCacheSetAt(0, 0, 3, 1), "delta 非白名单 → BadArg");
            }

            // ---- UnlockHidden 后 Hidden / HiddenLen 必须与数据同步
            string skillSav = TestPaths.CopyEvidence("probe_skill.sav", work);
            ShSave s2;
            t.EqInt(0, ShSave.Load(skillSav, out s2), "载入 probe_skill");
            if (s2 != null)
            {
                int idx = s2.FindUnit(0);   // 武龍：隐藏技标志 111
                t.Check(idx >= 0, "probe_skill 有 type 0 单位");
                if (idx >= 0)
                {
                    int lenBefore = s2.Units[idx].HiddenLen;
                    t.Check(lenBefore > 0, "武龍隐藏技块长 > 0（实测 " + lenBefore + "）");
                    int cleared = s2.UnlockHidden(idx, 0);
                    t.EqInt(lenBefore, cleared, "UnlockHidden 清整块");
                    t.EqInt(lenBefore, s2.Units[idx].HiddenLen, "HiddenLen 保持块长（不写成 cleared）");
                    for (int k = 0; k < s2.Units[idx].HiddenLen; k++)
                        t.EqInt(0, s2.Units[idx].Hidden[k], "Hidden[" + k + "] 已同步为 0");
                    t.EqInt(-1, s2.UnlockHidden(999, 0), "UnlockHidden 下标非法 → -1");
                }
            }

            // ---- 部分解锁（slots < 块长）时 HiddenLen 也不得缩水
            ShSave s3;
            if (ShSave.Load(TestPaths.CopyEvidence("probe_skill.sav", work), out s3) == 0 && s3 != null)
            {
                int idx = s3.FindUnit(0);
                if (idx >= 0)
                {
                    int blockLen = s3.Units[idx].HiddenLen;
                    var beforeHidden = new byte[blockLen];
                    Array.Copy(s3.Units[idx].Hidden, beforeHidden, blockLen);
                    int cleared = s3.UnlockHidden(idx, 1);
                    t.EqInt(1, cleared, "只清 1 格");
                    t.EqInt(blockLen, s3.Units[idx].HiddenLen, "部分解锁后 HiddenLen == 块长");
                    t.EqInt(0, s3.Units[idx].Hidden[blockLen - 1], "最后 1 格已清零");
                    for (int k = 0; k < blockLen - 1; k++)
                        t.EqInt(beforeHidden[k], s3.Units[idx].Hidden[k], "前面的格保持原值 k=" + k);
                }
            }
            s.Free();
        }

        // ---------------------------------------------------------------- Human

        private static void HumanApi(TestRunner t)
        {
            t.Section("q10 human api");
            string path = Path.Combine(TestPaths.GameDataDir, "HUMAN.HUM");
            if (!File.Exists(path)) { Console.WriteLine("  [SKIP] 缺 HUMAN.HUM"); return; }

            ShHuman h;
            t.EqInt(0, ShHuman.Load(path, out h), "HUMAN 载入");
            if (h == null) return;

            // Move 越界返回 0（旧实现 -1）
            t.EqInt(0, h.Move(-1), "Move(-1) = 0");
            t.EqInt(0, h.Move(9999), "Move(9999) = 0");
            t.Check(h.Move(0) >= 0, "Move(0) 正常");
            t.Check(h.Move(11) == h.U8(11, 0x09), "Move(11) = 记录 +9");

            // 技能槽 7 个
            for (int slot = 0; slot < 7; slot++)
            {
                int v = h.SkillSlot(0, slot);
                t.Check(v >= 0, "SkillSlot(0," + slot + ") 可读");
                t.EqInt(h.U16(0, 0x1F + slot * 2), v, "SkillSlot 与裸偏移一致 slot=" + slot);
            }
            t.EqInt(-1, h.SkillSlot(999, 0), "SkillSlot cls 非法 → -1");
            t.EqInt(-1, h.SkillSlot(0, 7), "SkillSlot slot 非法 → -1");

            // 段表放开到 5 段（第 5 段在原版数据里恒 0）
            int clsWithSkill = -1;
            for (int c = 0; c < h.Count; c++)
            {
                if (h.SkillCount(c) > 0) { clsWithSkill = c; break; }
            }
            t.Check(clsWithSkill >= 0, "存在带技能的职业");
            if (clsWithSkill >= 0)
            {
                for (int seg = 0; seg < 5; seg++)
                {
                    int v = h.SkillSeg(clsWithSkill, 0, seg, 0);
                    t.Check(v >= 0, "SkillSeg seg=" + seg + " 可读");
                }
                t.EqInt(0, h.SkillSeg(clsWithSkill, 0, 4, 0), "第 5 段触发帧为 0（数据现况）");
                t.EqInt(-1, h.SkillSeg(clsWithSkill, 0, 5, 0), "seg 5 越界 → -1");
                t.EqInt(0, h.SetSkillSeg(clsWithSkill, 0, 4, 0, 0), "SetSkillSeg 第 5 段可写");
            }
        }

        // ---------------------------------------------------------------- Map

        private static void MapApi(TestRunner t)
        {
            t.Section("q10 map layer sub");
            string mapPath = Path.Combine(TestPaths.GameMapDir, "N03.MAP");
            if (!File.Exists(mapPath)) { Console.WriteLine("  [SKIP] 缺 N03.MAP"); return; }

            ShMap m;
            t.EqInt(0, ShMap.Load(mapPath, out m), "N03 载入");
            if (m == null) return;

            int withLayer = 0, withZ = 0;
            for (int y = 0; y < m.H && y < 12; y++)
            {
                for (int x = 0; x < m.W && x < 12; x++)
                {
                    int n = m.LayerCount(x, y);
                    if (n <= 0) continue;
                    withLayer++;
                    for (int k = 0; k < n; k++)
                    {
                        int sub = m.LayerSub(x, y, k);
                        t.Check(sub == 0 || sub == 64 || sub == 128 || sub == 192,
                                "LayerSub 取值 ∈ {0,64,128,192}，实得 " + sub);
                        if (sub != 0) withZ++;
                    }
                }
            }
            t.Check(withLayer > 0, "抽样区域存在附加层");
            t.Check(withZ > 0, "抽样区域存在 z>0 的层");
            t.EqInt(-1, m.LayerSub(0, 0, 999), "LayerSub k 越界 → -1");
            t.EqInt(-1, m.LayerSub(-1, 0, 0), "LayerSub 坐标越界 → -1");
        }

        // ---------------------------------------------------------------- Grp

        private static void GrpApi(TestRunner t)
        {
            t.Section("q10 grp anchors");
            string grpPath = Path.Combine(TestPaths.GameDataDir, "GROUND.GRP");
            if (!File.Exists(grpPath)) { Console.WriteLine("  [SKIP] 缺 GROUND.GRP"); return; }

            ShGrp g;
            t.EqInt(0, ShGrp.Load(grpPath, out g), "GROUND 载入");
            if (g == null) return;

            int ax, ay;
            t.EqInt(0, g.EntryAnchor(1, out ax, out ay), "EntryAnchor(1) 可读");
            t.Check(ax >= 0 && ax <= 4096 && ay >= 0 && ay <= 4096, "锚点在合理范围（" + ax + "," + ay + "）");

            int nonZero = 0;
            for (int i = 0; i < g.Count; i++)
            {
                if (g.EntryAnchor(i, out ax, out ay) != 0) continue;
                if (ax != 0 || ay != 0) nonZero++;
            }
            t.Check(nonZero > 0, "存在非零锚点条目（" + nonZero + "/" + g.Count + "）");
            t.EqInt(-1, g.EntryAnchor(-1, out ax, out ay), "EntryAnchor(-1) → -1");
            t.EqInt(-1, g.EntryAnchor(g.Count, out ax, out ay), "EntryAnchor(Count) → -1");
        }

        // ---------------------------------------------------------------- FileIo

        private static void FileIoApi(TestRunner t)
        {
            t.Section("q10 fileio readonly");
            string dir = TestPaths.FreshWorkDir("q10-fileio");
            string path = Path.Combine(dir, "ro.dat");
            File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4 });
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);

            bool threw = false;
            try
            {
                FileIo.WriteAtomic(path, new byte[] { 9, 9, 9, 9 }, false);
            }
            catch (UnauthorizedAccessException)
            {
                threw = true;
            }
            t.Check(threw, "allowClearReadOnly=false + 只读目标 → UnauthorizedAccessException");
            t.EqBytes(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(path), "失败时目标文件未被改动");
            t.Check(!File.Exists(path + ".tmp"), "失败时不留 .tmp");

            // 默认参数（true）= 旧行为：清只读位后写成功
            FileIo.WriteAtomic(path, new byte[] { 5, 5, 5, 5 });
            t.EqBytes(new byte[] { 5, 5, 5, 5 }, File.ReadAllBytes(path), "默认参数可写只读目标");
            t.Check(!File.Exists(path + ".tmp"), "成功后不残留 .tmp");
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }
}
