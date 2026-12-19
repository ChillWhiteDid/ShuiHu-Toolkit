using System;
using System.Collections.Generic;
using System.IO;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.Tests
{
    /// <summary>
    /// 存档数据层测试套件（模块 save）。
    ///
    /// <para><b>样本</b>：<c>doc\reverse\evidence\</c> 的 8 个 .sav
    /// （<c>probe_stats.sav</c> 为主样本，7 个 <c>probe_skill*.sav</c> 是隐藏技差分实验样本，
    /// 报告 §4.32.3 的验证矩阵就是这 7 个文件）。</para>
    ///
    /// <para><b>跑的是什么</b>：</para>
    /// <list type="number">
    ///   <item>常量/偏移表/上限/标签表与旧 <c>save.h</c> / <c>save.c</c> 一致（含 <c>sh_field_offset</c> 全表）；</item>
    ///   <item>解析不变量（锚点升序且间距 ≥0x60、字段与原始字节一致、隐藏技块与原始字节一致、队别、可编辑判定）；</item>
    ///   <item>8 个样本「读入 → 原样写盘 → 与源文件逐字节相同」（无校验和 ⇒ 等长往返必须字节不变）；</item>
    ///   <item>编辑语义（-1/-2/-3 且失败时内存不变、SetMoney/SetSlot/SlotCache/UnlockHidden 落点、移动的派生折算）；</item>
    ///   <item>写盘副作用（backup_save\ 下备份生成且长度一致、写后 SHA-256、.tmp 不残留）；</item>
    ///   <item>加载错误码（-1/-3/-4/-5 语义）；</item>
    ///   <item>本机 <c>out\game\Save\</c> 的真实存档（没有则 SKIP，不算失败）。</item>
    /// </list>
    /// </summary>
    public sealed class SaveTests : ITestSuite
    {
        /// <summary>套件名（测试报告与命令行过滤用）。</summary>
        public string Name { get { return "save"; } }

        /// <summary>7 个隐藏技实验样本（报告 §4.32.3 矩阵）。</summary>
        private static readonly string[] SkillProbes =
        {
            "probe_skill.sav", "probe_skill_1.sav", "probe_skill_2.sav", "probe_skill_3.sav",
            "probe_skill_A.sav", "probe_skill_B.sav", "probe_skill_C.sav"
        };

        /// <summary>7 个样本里 id=0（武龍）记录的隐藏技标志块最后 3 格（报告 §4.32.3 的探针结论）。</summary>
        private static readonly int[][] SkillProbeLast3 =
        {
            new[] { 1, 1, 1 },   // probe_skill.sav   未改动
            new[] { 0, 1, 1 },   // probe_skill_1.sav 仅 rel+240 = 0
            new[] { 1, 0, 1 },   // probe_skill_2.sav 仅 rel+241 = 0（等级不足时面板不显示）
            new[] { 1, 1, 0 },   // probe_skill_3.sav 仅 rel+242 = 0
            new[] { 0, 0, 0 },   // probe_skill_A.sav rel+172=4 且标志块清零
            new[] { 0, 0, 0 },   // probe_skill_B.sav 仅标志块清零
            new[] { 1, 1, 1 }    // probe_skill_C.sav 只改了无关偏移（阴性对照）
        };

        public void Run(TestRunner t)
        {
            TestConstantsAndTables(t);
            TestMainSample(t);
            TestAllSamplesRoundTrip(t);
            TestHiddenFlagMatrix(t);
            TestSkillFlagsByClass(t);
            TestEditSemantics(t);
            TestMoveField(t);
            TestWriteSideEffects(t);
            TestLoadErrorCodes(t);
            TestRealGameSave(t);
        }

        // ==================== 1. 常量 / 偏移表 / 表数据 ====================

        private static void TestConstantsAndTables(TestRunner t)
        {
            t.Section("常量/表");

            // 旧 save.h 的 SH_* 宏
            t.EqInt(256, SaveLayout.MaxUnits, "SH_MAX_UNITS=256");
            t.EqInt(7, SaveLayout.SlotCount, "SH_SLOT_COUNT=7");
            t.EqInt(8, SaveLayout.HiddenMax, "SH_HIDDEN_MAX=8");
            t.EqInt(102, SaveLayout.SlotBase, "SH_SLOT_BASE=102");
            t.EqInt(10, SaveLayout.SlotStride, "SH_SLOT_STRIDE=10");
            t.EqInt(36, SaveLayout.MoveBonusRel, "SH_MOVE_BONUS_REL=36");
            t.EqInt(76, SaveLayout.MoveLeftRel, "SH_MOVE_LEFT_REL=76");
            t.EqInt(0, SaveLayout.CacheAtk, "SH_CACHE_ATK=0");
            t.EqInt(1, SaveLayout.CacheDef, "SH_CACHE_DEF=1");
            t.EqInt(0x1B, SaveLayout.MoneyOffset, "金钱 u32 @ 0x1B");
            t.EqInt(13, SaveLayout.LevelOffset, "关卡号 u16 @ 13");
            t.EqInt(14, SaveFields.FieldCount, "SH_F_COUNT=14");
            t.EqInt(14, (int)ShField.Count, "(int)ShField.Count=14");

            // 锚点扫描 / 判定阈值（旧 save.c 的 #define；改一个就会改变「哪些字节算角色」）
            t.EqInt(0x100, SaveLayout.ScanStart, "SH_SCAN_START=0x100");
            t.EqInt(0x60, SaveLayout.ScanGap, "SH_SCAN_GAP=0x60（同记录重复匹配的去重间距）");
            t.EqInt(0x20, SaveLayout.MinSize, "存档最小长度 0x20");
            t.EqInt(30, SaveLayout.HpMin, "SH_HP_MIN=30（上限必须 >30）");
            t.EqInt(600, SaveLayout.HpBound, "SH_HP_MAX=600（上限必须 <600）");
            t.EqInt(40, SaveLayout.IdMax, "SH_ID_MAX=40（排除错位假锚点）");
            t.EqInt(30, SaveLayout.LevelMax, "SH_LEVEL_MAX=30");
            t.EqInt(255, SaveLayout.StatMax, "SH_STAT_MAX=255");
            t.EqInt(230, SaveLayout.HiddenSearchFrom, "隐藏技块搜索起点 = 锚点+230");
            t.EqInt(270, SaveLayout.HiddenSearchTo, "隐藏技块搜索终点 = 锚点+270");
            t.EqInt(-5, SaveLayout.TeamOffset, "队别 = unit+0x3B = 锚点-5");
            t.EqInt(2, SaveLayout.CacheAtkDelta, "槽内攻击缓存 = +2");
            t.EqInt(6, SaveLayout.CacheDefDelta, "槽内防御缓存 = +6");
            bool goodsOffsetsOk = SaveLayout.SlotCacheGoodsOffsets.Length == 4
                                  && SaveLayout.SlotCacheGoodsOffsets[0] == 76
                                  && SaveLayout.SlotCacheGoodsOffsets[1] == 82
                                  && SaveLayout.SlotCacheGoodsOffsets[2] == 84
                                  && SaveLayout.SlotCacheGoodsOffsets[3] == 90;
            t.Check(goodsOffsetsOk, "槽位 4 项缓存对应 GOODS +76/+82/+84/+90");

            // 旧 save.h 的 SH_E_*（负值含义是行为的一部分）
            t.EqInt(-1, SaveErr.Open, "SH_E_OPEN=-1");
            t.EqInt(-2, SaveErr.NoMem, "SH_E_NOMEM=-2");
            t.EqInt(-3, SaveErr.NotSave, "SH_E_NOTSAVE=-3");
            t.EqInt(-4, SaveErr.Empty, "SH_E_EMPTY=-4");
            t.EqInt(-5, SaveErr.Read, "SH_E_READ=-5");
            t.Check(SaveErr.WriteBackupFailed != SaveErr.Open &&
                    SaveErr.WriteFailed != SaveErr.Open &&
                    SaveErr.WriteVerifyLoadFailed != SaveErr.Open &&
                    SaveErr.WriteVerifyMismatch != SaveErr.Open,
                    "写盘返回码与加载错误码不冲突");

            // 旧 save.c 的 s_field_rel（报告 §4.29.1 的 rel 口径）
            int[] expected =
            {
                -28, -4, 0, 2, 4, 6, 8, 10, 12, 14, 16, 54, 56, 74
            };
            int bad = 0;
            for (int i = 0; i < expected.Length; i++)
            {
                if (ShSave.FieldOffset((ShField)i) != expected[i]) bad++;
            }
            t.EqInt(0, bad, "14 个字段偏移与旧 s_field_rel 全表一致");
            t.EqInt(0, ShSave.FieldOffset((ShField)99), "非法字段偏移返回 0");

            // 旧 sh_field_max
            t.EqInt(30, ShSave.FieldMax(ShField.Level), "等级上限 30");
            t.EqInt(510, ShSave.FieldMax(ShField.Hp), "生命上限 510");
            t.EqInt(510, ShSave.FieldMax(ShField.HpMax), "生命上限字段上限 510");
            t.EqInt(510, ShSave.FieldMax(ShField.Mp), "气力上限 510");
            t.EqInt(510, ShSave.FieldMax(ShField.MpMax), "气力上限字段上限 510");
            t.EqInt(255, ShSave.FieldMax(ShField.Atk), "攻击上限 255");
            t.EqInt(255, ShSave.FieldMax(ShField.Agi), "敏捷上限 255");
            t.EqInt(255, ShSave.FieldMax(ShField.Move), "移动上限 255");
            t.EqInt(65535, ShSave.FieldMax(ShField.Exp), "经验上限 65535");
            t.EqInt(65535, ShSave.FieldMax((ShField)99), "未知字段上限 65535");

            // 旧 s_field_label / sh_team_label / sh_level_name / names_data.c
            t.EqStr("类型id", ShSave.FieldLabel(ShField.Id), "字段标签 Id");
            t.EqStr("等级", ShSave.FieldLabel(ShField.Level), "字段标签 Level");
            t.EqStr("升级所需", ShSave.FieldLabel(ShField.ExpNext), "字段标签 ExpNext");
            t.EqStr("?", ShSave.FieldLabel((ShField)99), "非法字段标签 ?");
            t.EqStr("我方", ShSave.TeamLabel(0), "队别 0=我方");
            t.EqStr("中立", ShSave.TeamLabel(1), "队别 1=中立");
            t.EqStr("敌方", ShSave.TeamLabel(2), "队别 2=敌方");
            t.EqStr("?", ShSave.TeamLabel(9), "未知队别 ?");

            t.EqInt(72, NamesData.CharNameCount, "角色名表 72 条（EXE PTR_DAT_00443A5C 全表）");
            t.EqInt(256, NamesData.SkillNameCount, "技能名表 256 条");
            t.EqInt(72, NamesData.CharNames.Length, "角色名数组长度 72");
            t.EqInt(256, NamesData.SkillNames.Length, "技能名数组长度 256");
            t.EqStr("武龍", NamesData.CharName(0), "角色名 0=武龍");
            t.EqStr("王進", NamesData.CharName(1), "角色名 1=王進");
            t.EqStr("劉唐", NamesData.CharName(17), "角色名 17=劉唐");
            t.EqStr("教頭", NamesData.CharName(39), "角色名 39=教頭");
            t.EqStr("李吉", NamesData.CharName(49), "角色名 49=李吉（≥40 也按 EXE 表解析）");
            t.EqStr("洪教頭", NamesData.CharName(71), "角色名 71=洪教頭（表尾）");
            t.EqStr("?", NamesData.CharName(72), "角色名越界 ?");
            t.EqStr("一鳴驚人", NamesData.SkillName(0), "技能名 0");
            t.EqStr("普通攻擊", NamesData.SkillName(221), "技能名 221=普通攻擊");
            t.EqStr("?", NamesData.SkillName(256), "技能名越界 ?");
            t.Check(NamesData.SkillName(186).IndexOf('\uFFFD') >= 0,
                    "技能名表下标 186 保留旧数据里的 U+FFFD 残码（与历史输出一致）");

            // 关卡名表：76 槽 / 63 有效
            t.EqInt(76, NamesData.LevelSlotCount, "关卡槽 76");
            t.EqInt(76, NamesData.LevelNames.Length, "关卡名数组长度 76");
            int valid = 0;
            foreach (string n in NamesData.LevelNames) if (n != null) valid++;
            t.EqInt(63, valid, "关卡表有效项 63");
            t.EqInt(NamesData.ValidLevelCount, valid, "ValidLevelCount 与表一致");
            t.EqStr("n01", ShSave.LevelName(0), "关卡 0 → n01");
            t.EqStr("n-add01", ShSave.LevelName(1), "关卡 1 → n-add01");
            t.Check(ShSave.LevelName(2) == null, "关卡 2 是空槽 → null");
            t.EqStr("n03", ShSave.LevelName(11), "关卡 11 → n03");
            t.EqStr("train1", ShSave.LevelName(24), "关卡 24 → train1");
            t.EqStr("n14", ShSave.LevelName(75), "关卡 75 → n14");
            t.Check(ShSave.LevelName(-1) == null && ShSave.LevelName(76) == null, "关卡越界 → null");
        }

        // ==================== 2. 主样本解析不变量 ====================

        private static void TestMainSample(TestRunner t)
        {
            t.Section("probe_stats 解析");
            string path = TestPaths.ProbeStats;
            if (!File.Exists(path))
            {
                t.Fail("缺少证据样本 " + path);
                return;
            }

            ShSave save = LoadOk(t, path);
            if (save == null) return;

            t.EqInt(File.ReadAllBytes(path).Length, save.Size, "Size 等于文件长度");
            t.EqInt(17617, save.Size, "probe_stats.sav 长度 17617（README 记录的样本）");
            t.EqInt(17617, save.Data.Length, "Data 长度等于 Size");
            t.EqInt(119333L, (long)save.Money, "金钱 u32 @0x1B = 119333");
            t.EqInt(32, save.Level, "关卡号 u16 @13 = 32");
            t.EqInt(58, save.Count, "锚点数 58（与旧实现同口径扫描）");
            t.Check(save.Count > 0 && save.Count <= SaveLayout.MaxUnits, "单位数在 (0, SH_MAX_UNITS] 内");

            ValidateAllUnits(t, save, "probe_stats.sav", true);

            // 字段值与「Data 原始字节」一致（字段偏移表在真实记录上闭合）
            ShUnit u0 = save.Units[0];
            t.EqInt(u0.F[(int)ShField.Hp], SafeU16(save.Data, u0.Anchor), "首个单位 rel+0 生命");
            t.EqInt(u0.F[(int)ShField.HpMax], SafeU16(save.Data, u0.Anchor + 2), "首个单位 rel+2 生命上限");
            t.EqInt(u0.F[(int)ShField.Level], SafeU16(save.Data, u0.Anchor - 4), "首个单位 rel-4 等级");
            t.EqInt(u0.F[(int)ShField.Id], SafeU16(save.Data, u0.Anchor - 28), "首个单位 rel-28 类型 id");
            t.EqInt(u0.Anchor, ShSave.UnitBase(u0), "UnitBase 返回锚点（anchor-relative）");

            // 报告 §4.29 的实例：anchor 0x245 = 王進(id 1)，各字段值
            t.EqInt(0, save.FindUnit(1), "FindUnit(1) = 下标 0（王進）");
            t.EqInt(1, u0.Id, "下标 0 的类型 id = 1");
            t.EqStr("王進", u0.Name, "下标 0 的名字 = 王進");
            t.EqInt(0x245, u0.Anchor, "王進锚点 = 0x245（报告 §4.29 实测）");
            t.EqInt(15, u0.Level, "王進等级 15");
            t.EqInt(5, save.FindUnit(0), "FindUnit(0) = 下标 5（武龍）");
            t.EqInt(30, save.Units[5].Level, "武龍等级 30");
            t.EqInt(-2, save.FindUnit(32), "FindUnit(32) = -2（士兵记录重复，不擅自选一条）");
            t.EqInt(-1, save.FindUnit(17), "FindUnit(17) = -1（本档没有劉唐）");
            t.EqInt(-1, save.FindUnit(-1), "FindUnit(-1) = -1");

            int playable = 0;
            for (int i = 0; i < save.Count; i++) if (ShSave.IsPlayable(save.Units[i])) playable++;
            t.EqInt(8, playable, "可编辑角色（id ≤ 17）8 个");
            t.Check(!ShSave.IsPlayable(save.Units[2]) && save.Units[2].Id == 19, "id 19（莊客）不可编辑");
            t.Check(ShSave.IsPlayable(save.Units[0]) && !ShSave.IsPlayable(null), "IsPlayable 边界");

            // 队别（unit+0x3B = 锚点−5，报告 §4.35.3）：本档我方 11 / 敌方 47、无中立
            int team0 = 0, team1 = 0, team2 = 0, teamBad = 0;
            for (int i = 0; i < save.Count; i++)
            {
                switch (save.Units[i].Team)
                {
                    case 0: team0++; break;
                    case 1: team1++; break;
                    case 2: team2++; break;
                    default: teamBad++; break;
                }
            }
            t.EqInt(11, team0, "队别 0（我方）11 个");
            t.EqInt(0, team1, "队别 1（中立）0 个");
            t.EqInt(47, team2, "队别 2（敌方）47 个");
            t.EqInt(0, teamBad, "队别只出现 0/1/2");

            // 隐藏技标志块：武龍（id 0，下标 5）块为 8 个 0（报告 §4.32.4d）
            ShUnit wu = save.Units[5];
            int start;
            byte[] block = RawHidden(save, wu, out start);
            t.EqInt(wu.HiddenLen, block.Length, "HiddenLen = 原始标志块长度");
            t.Check(block.Length == 8, "武龍标志块回溯到 8 字节（前面恰好是 0）");
            bool allZero = true;
            foreach (byte b in block) if (b != 0) allZero = false;
            t.Check(allZero, "武龍标志块全 0（已领悟）");

            // 固定基线：下面三组数值是对同一文件核定的逐字段基线，
            // 用来防止「解析器自洽但整体偏移」这类只看不变量的盲区。
            CheckBaselineUnit(t, save, 0, "基线 王進（stats）", 1, 15, 191, 191, 203, 203,
                            137, 144, 155, 150, 41, 99, 100, 5,
                            new[] { 14, 96, 113, 15, 162, 165, 84 });
            CheckBaselineUnit(t, save, 1, "基线 林沖（stats）", 11, 30, 452, 452, 424, 424,
                            255, 255, 255, 255, 50, 99, 100, 5,
                            new[] { 18, 99, 117, 0, 0, 0, 0 });
            CheckBaselineUnit(t, save, 5, "基线 武龍（stats）", 0, 30, 437, 437, 432, 432,
                            111, 122, 133, 144, 155, 86, 100, 7,
                            new[] { 5, 103, 127, 177, 0, 192, 0 });

            // 王進（职业 1）没有隐藏技，但仍有 3C 00 标记 → 旧实现报 8 个 0 块
            t.Check(save.Units[3].HiddenLen == 0, "下标 3（id 27）没有标志块 → HiddenLen=0");
            t.EqInt(0, save.UnlockHidden(3, 3), "没有标志块时 UnlockHidden 返回 0");
            t.EqInt(-1, save.UnlockHidden(-1, 3), "UnlockHidden 下标非法返回 -1");
        }

        // ==================== 3. 8 个样本：读入 → 原样写盘 → 逐字节相同 ====================

        private static void TestAllSamplesRoundTrip(TestRunner t)
        {
            t.Section("往返字节");
            string workDir = TestPaths.FreshWorkDir("save");
            var files = new List<string> { "probe_stats.sav" };
            files.AddRange(SkillProbes);

            foreach (string fileName in files)
            {
                string src = TestPaths.Evidence(fileName);
                if (!File.Exists(src))
                {
                    t.Fail("缺少证据样本 " + src);
                    continue;
                }

                string copy = TestPaths.CopyEvidence(fileName, workDir);
                ShSave save = LoadOk(t, copy);
                if (save == null) continue;

                int rc = save.Write(copy);
                t.EqInt(0, rc, fileName + " 原样写盘返回 0");

                // 等长往返：无校验和、不增删字节，写后必须与源文件逐字节相同
                byte[] want = File.ReadAllBytes(src);
                byte[] got = File.ReadAllBytes(copy);
                t.EqBytes(want, got, fileName + " 写后字节与源文件相同");
                t.EqStr(TestPaths.Sha256(src), TestPaths.Sha256(copy), fileName + " 写后 SHA-256 与源相同");

                // 备份副作用：<目录>\backup_save\<名>_YYYYMMDD-HHMMSS.sav，长度与源一致
                string bak = save.LastBackupPath;
                bool bakOk = !string.IsNullOrEmpty(bak) && File.Exists(bak);
                t.Check(bakOk, fileName + " 生成了备份文件");
                if (bakOk)
                {
                    t.EqInt(want.Length, (int)new FileInfo(bak).Length, fileName + " 备份长度与源相同");
                    t.EqStr(FileIo.SaveBackupDirName, Path.GetFileName(Path.GetDirectoryName(bak)),
                            fileName + " 备份在 backup_save\\ 目录下");
                    t.EqStr(TestPaths.Sha256(src), TestPaths.Sha256(bak), fileName + " 备份内容与源相同");
                }
                t.Check(!File.Exists(copy + ".tmp"), fileName + " 写入后无 .tmp 残留");
            }
        }

        // ==================== 4. 隐藏技标志块矩阵（报告 §4.32.3） ====================

        private static void TestHiddenFlagMatrix(TestRunner t)
        {
            t.Section("隐藏技矩阵");
            for (int i = 0; i < SkillProbes.Length; i++)
            {
                string fileName = SkillProbes[i];
                ShSave save = LoadOk(t, TestPaths.Evidence(fileName));
                if (save == null) continue;

                int idx = save.FindUnit(0);
                t.Check(idx >= 0, fileName + " 找到 id=0（武龍）");
                if (idx < 0) continue;

                ShUnit u = save.Units[idx];
                int start;
                byte[] block = RawHidden(save, u, out start);
                t.Check(block.Length >= 3, fileName + " 武龍有 ≥3 格的标志块");

                int[] expect = SkillProbeLast3[i];
                bool last3Ok = block.Length >= 3
                    && block[block.Length - 3] == expect[0]
                    && block[block.Length - 2] == expect[1]
                    && block[block.Length - 1] == expect[2];
                t.Check(last3Ok, fileName + " 标志块最后 3 格 = " + expect[0] + expect[1] + expect[2]);

                // API 暴露的 Hidden 数组必须与原始字节一致（长度与内容）
                bool same = u.HiddenLen == block.Length;
                for (int k = 0; same && k < block.Length; k++) if (u.Hidden[k] != block[k]) same = false;
                t.Check(same, fileName + " Hidden/HiddenLen 与原始标志块一致");
            }

            // probe_skill.sav 的王進：生命 131/151（当前 ≠ 上限）——固定基线取自已核定的 -list 输出，
            // 用来钉死「生命 cur / 生命上限」这两个相邻 u16 的先后顺序（其余样本全是 cur == max，分不出来）。
            ShSave p = LoadOk(t, TestPaths.Evidence("probe_skill.sav"));
            if (p != null)
            {
                int idx = p.FindUnit(1);
                t.Check(idx >= 0, "probe_skill.sav 找到王進（id 1）");
                if (idx >= 0)
                {
                    t.EqInt(0x265, p.Units[idx].Anchor, "probe_skill.sav 王進锚点 = 0x265（报告 §4.32.1）");
                    CheckBaselineUnit(t, p, idx, "基线 王進（probe_skill）", 1, 3, 131, 151, 163, 163,
                                    88, 47, 86, 52, 23, 41, 100, 5,
                                    new[] { 14, 84, 113, 156, 0, 0, 0 });
                }

                // 队别：本档 0→2 / 1→1 / 2→11；其中 id 18（王母）是中立（1）——语料上与「第三方 NPC」吻合
                int t0 = 0, t1 = 0, t2 = 0;
                for (int i = 0; i < p.Count; i++)
                {
                    if (p.Units[i].Team == 0) t0++;
                    else if (p.Units[i].Team == 1) t1++;
                    else if (p.Units[i].Team == 2) t2++;
                }
                t.EqInt(2, t0, "probe_skill 队别 0 共 2 个");
                t.EqInt(1, t1, "probe_skill 队别 1 共 1 个");
                t.EqInt(11, t2, "probe_skill 队别 2 共 11 个");
                int mom = p.FindUnit(18);
                t.Check(mom >= 0 && p.Units[mom].Team == 1, "id 18（王母）队别 = 1（中立）");
            }
        }

        // ==================== 4b. 按职业技能条数读取标志（楊志回归） ====================

        private static void TestSkillFlagsByClass(TestRunner t)
        {
            t.Section("技能标志数组");
            string humanPath = Path.Combine(TestPaths.GameDataDir, "HUMAN.HUM");
            if (!File.Exists(humanPath))
            {
                Console.WriteLine("  [SKIP] 缺 HUMAN.HUM");
                return;
            }
            ShHuman human;
            if (ShHuman.Load(humanPath, out human) != 0 || human == null)
            {
                t.Fail("HUMAN.HUM 读取失败");
                return;
            }

            // 楊志（职业 14）：7 条技能，隐藏技在下标 1..3，而不是数组最后 3 条。
            const int cls = 14;
            const int anchor = 256;
            int n = human.SkillCount(cls);
            t.EqInt(7, n, "楊志技能条数 = 7");
            t.EqInt(3, human.SkillHiddenCount(cls), "楊志隐藏技 = 3 段");

            byte[] initial = new byte[n];
            for (int i = 0; i < n; i++) initial[i] = (byte)(human.SkillHidden(cls, i) != 0 ? 1 : 0);
            int start = anchor + SaveLayout.SkillFlagsRel;
            ShSave s = new ShSave();
            s.Data = new byte[1024];
            s.Units.Add(new ShUnit { Anchor = anchor, Id = cls });
            Array.Copy(initial, 0, s.Data, start, n);
            s.Data[start + n] = 0x3C;
            s.Data[start + n + 1] = 0x00;

            byte[] flags;
            t.Check(s.TryGetSkillFlags(0, human, out flags), "TryGetSkillFlags 读取楊志");
            t.EqInt(n, flags.Length, "TryGetSkillFlags 长度 = 技能条数（不是隐藏技条数）");
            t.EqBytes(initial, flags, "TryGetSkillFlags 内容与初始隐藏标志一致");
            t.Check(!s.TryGetSkillFlags(99, human, out flags), "TryGetSkillFlags 越界返回 false");
            t.Check(!s.TryGetSkillFlags(0, null, out flags), "TryGetSkillFlags 无 HUMAN 返回 false");

            byte[] hidden;
            t.Check(s.TryGetHiddenSkillFlags(0, human, out hidden), "TryGetHiddenSkillFlags 读取楊志");
            t.EqInt(3, hidden.Length, "隐藏技标志条数 = 3");
            t.Check(hidden[0] == 1 && hidden[1] == 1 && hidden[2] == 1, "楊志初始隐藏技 = 111（不是末尾 3 格）");

            int cleared = s.UnlockHidden(0, human);
            t.EqInt(6, cleared, "解锁从首个非 0 标志（下标 1）清到数组尾（7−1=6）");
            t.EqInt(0, s.Data[start], "下标 0 的 0 保持不变");
            for (int i = 1; i < n; i++) t.EqInt(0, s.Data[start + i], "下标 " + i + " 已清零");
            t.Check(s.TryGetHiddenSkillFlags(0, human, out hidden), "解锁后可重读隐藏技标志");
            t.EqInt(0, hidden[0] + hidden[1] + hidden[2], "楊志隐藏技全部变为已领悟");
            t.EqInt(0, s.UnlockHidden(0, human), "再次解锁返回 0（无需改动）");
            t.EqInt(-1, s.UnlockHidden(-1, human), "解锁下标非法返回 -1");
            t.EqInt(0x3C, s.Data[start + n], "数组后的相邻字节不被改写");

            // 职业 0（武龍）：隐藏技本来就在数组末尾，解锁语义不应回退。
            const int wu = 0;
            int wn = human.SkillCount(wu);
            ShSave s2 = new ShSave();
            s2.Data = new byte[1024];
            s2.Units.Add(new ShUnit { Anchor = anchor, Id = wu });
            for (int i = 0; i < wn; i++) s2.Data[start + i] = (byte)(human.SkillHidden(wu, i) != 0 ? 1 : 0);
            t.EqInt(3, s2.UnlockHidden(0, human), "武龍从首个非 0 标志清到数组尾，共 3 格");
        }

        // ==================== 5. 编辑语义 ====================

        private static void TestEditSemantics(TestRunner t)
        {
            t.Section("编辑语义");
            string workDir = TestPaths.FreshWorkDir("save-edit");
            string copy = TestPaths.CopyEvidence("probe_stats.sav", workDir);
            ShSave save = LoadOk(t, copy);
            if (save == null) return;

            int idx = save.FindUnit(1);            // 王進（唯一）
            if (idx < 0) { t.Fail("probe_stats 里找不到王進，无法测编辑语义"); return; }
            ShUnit u = save.Units[idx];

            // --- 正常写入：值落到 Data 与 F，Level 往返可恢复 ---
            int oldLevel = u.Level;
            t.EqInt(0, save.SetField(idx, ShField.Level, 25), "SetField(Level,25) = 0");
            t.EqInt(25, SafeU16(save.Data, u.Anchor - 4), "Level 写入 Data rel-4");
            t.EqInt(25, u.F[(int)ShField.Level], "Level 写入 F");
            t.EqInt(0, save.SetField(idx, ShField.Level, oldLevel), "Level 恢复");

            // --- -1：下标/字段非法 ---
            t.EqInt(-1, save.SetField(-1, ShField.Level, 1), "下标 -1 → -1");
            t.EqInt(-1, save.SetField(save.Count, ShField.Level, 1), "下标越界 → -1");
            t.EqInt(-1, save.SetField(idx, (ShField)99, 1), "字段非法 → -1");

            // --- -2：值超范围，且内存不变 ---
            byte[] snap = (byte[])save.Data.Clone();
            t.EqInt(-2, save.SetField(idx, ShField.Level, 31), "等级 31 → -2");
            t.EqInt(-2, save.SetField(idx, ShField.Level, -1), "等级 -1 → -2（旧 C 入参 uint16_t，负值在调用点被截断）");
            t.EqInt(-2, save.SetField(idx, ShField.Hp, 511), "生命 511 → -2");
            t.EqBytes(snap, save.Data, "超范围被拒后 Data 未改动");
            t.EqInt(oldLevel, u.F[(int)ShField.Level], "超范围被拒后 F 未改动");

            // --- -3：会破坏「当前 ≤ 上限」，且内存一个字节都不改 ---
            int hp = u.F[(int)ShField.Hp];
            int hpmax = u.F[(int)ShField.HpMax];
            int mp = u.F[(int)ShField.Mp];
            int mpmax = u.F[(int)ShField.MpMax];

            snap = (byte[])save.Data.Clone();
            if (hp >= 2) t.EqInt(-3, save.SetField(idx, ShField.HpMax, hp - 1), "生命上限 < 当前生命 → -3");
            t.EqBytes(snap, save.Data, "破坏上限关系被拒后 Data 未改动");
            t.EqInt(hpmax, u.F[(int)ShField.HpMax], "破坏上限关系被拒后 F 未改动");

            if (hpmax < SaveFields.Max(ShField.Hp))
            {
                snap = (byte[])save.Data.Clone();
                t.EqInt(-3, save.SetField(idx, ShField.Hp, hpmax + 1), "当前生命 > 上限 → -3");
                t.EqBytes(snap, save.Data, "当前>上限被拒后 Data 未改动");
            }
            if (mp >= 2) t.EqInt(-3, save.SetField(idx, ShField.MpMax, mp - 1), "气力上限 < 当前气力 → -3");
            if (mpmax < SaveFields.Max(ShField.Mp))
                t.EqInt(-3, save.SetField(idx, ShField.Mp, mpmax + 1), "当前气力 > 上限 → -3");

            // --- 上限内允许写：当前值写到上限 ---
            t.EqInt(0, save.SetField(idx, ShField.Hp, hpmax), "当前生命写到上限 = 0");
            t.EqInt(hpmax, u.F[(int)ShField.Hp], "当前生命=上限");
            t.EqInt(0, save.SetField(idx, ShField.Hp, hp), "当前生命恢复");

            // --- SetFieldRaw：允许中途 cur > max，然后补上限 ---
            int rawIdx = -1;
            for (int i = 0; i < save.Count; i++)
            {
                if (save.Units[i].F[(int)ShField.HpMax] <= 500) { rawIdx = i; break; }
            }
            if (rawIdx >= 0)
            {
                ShUnit ru = save.Units[rawIdx];
                int rhm = ru.F[(int)ShField.HpMax];
                int newHp = rhm + 10;
                t.EqInt(0, save.SetFieldRaw(rawIdx, ShField.Hp, newHp), "Raw 允许当前生命 > 上限 = 0");
                t.EqInt(newHp, SafeU16(save.Data, ru.Anchor), "Raw 值已写入 Data");
                t.Check(ru.F[(int)ShField.Hp] > ru.F[(int)ShField.HpMax], "Raw 后确实处于 cur > max 状态");
                t.EqInt(0, save.SetFieldRaw(rawIdx, ShField.HpMax, newHp), "Raw 补上限 = 0");
                t.EqInt(ru.F[(int)ShField.Hp], ru.F[(int)ShField.HpMax], "Raw 后关系恢复 cur == max");
                t.EqInt(-2, save.SetFieldRaw(rawIdx, ShField.Hp, 511), "Raw 仍检查范围 → -2");
                t.EqInt(-1, save.SetFieldRaw(rawIdx, (ShField)99, 1), "Raw 字段非法 → -1");
            }
            else
            {
                TestRunner.Info("SKIP Raw 用例：没有生命上限 ≤500 的单位");
            }

            // --- SetMoney：u32 LE @0x1B ---
            t.EqInt(0, save.SetMoney(0x11223344u), "SetMoney = 0");
            t.EqInt(0x44, save.Data[0x1B], "金钱字节 0x1B = 0x44");
            t.EqInt(0x33, save.Data[0x1C], "金钱字节 0x1C = 0x33");
            t.EqInt(0x22, save.Data[0x1D], "金钱字节 0x1D = 0x22");
            t.EqInt(0x11, save.Data[0x1E], "金钱字节 0x1E = 0x11");
            t.EqInt(0x11223344L, (long)save.Money, "Money 同步");
            t.EqInt(0, save.SetMoney(0xFFFFFFFFu), "SetMoney 满量程 = 0");
            t.EqInt(0xFF, save.Data[0x1E], "金钱高位字节 0x1E = 0xFF");
            t.EqInt(0, save.SetMoney(77u), "SetMoney 改回 77");

            // --- SetSlot：槽内 +0 ---
            int anchor = u.Anchor;
            int slotOld = u.Slots[6];
            t.Check(slotOld != 0, "王進槽 6 原非空（probe_stats 里七格全满）");
            t.EqInt(0, save.SetSlot(idx, 6, 200), "SetSlot(槽6, 200) = 0");
            t.EqInt(200, save.Data[anchor + SaveLayout.SlotBase + 6 * SaveLayout.SlotStride], "槽 6 道具 id 落点");
            t.EqInt(200, u.Slots[6], "Slots[6] 同步");
            t.EqInt(0, save.SetSlot(idx, 6, 0), "SetSlot 清空 = 0");
            t.EqInt(0, save.Data[anchor + SaveLayout.SlotBase + 6 * SaveLayout.SlotStride], "槽 6 已清空");
            t.EqInt(0, save.SetSlot(idx, 6, slotOld), "槽 6 恢复原值 = 0");
            t.EqInt(-1, save.SetSlot(idx, -1, 1), "槽 -1 → -1");
            t.EqInt(-1, save.SetSlot(idx, 7, 1), "槽 7 → -1");
            t.EqInt(-1, save.SetSlot(-1, 0, 1), "SetSlot 下标非法 → -1");
            t.EqInt(-2, save.SetSlot(idx, 0, 256), "道具 id 256 → -2");

            // --- 槽位缓存 4 项：+2/+4/+6/+8 ---
            int cacheOff = anchor + SaveLayout.SlotBase + 2 * SaveLayout.SlotStride + SaveLayout.CacheAtkDelta;
            t.EqInt(0, save.SlotCacheSet4(idx, 2, new[] { 11, 22, 33, 44 }), "SlotCacheSet4 = 0");
            t.EqInt(11, SafeU16(save.Data, cacheOff), "缓存 +0（攻击） = 11");
            t.EqInt(22, SafeU16(save.Data, cacheOff + 2), "缓存 +2 = 22");
            t.EqInt(33, SafeU16(save.Data, cacheOff + 4), "缓存 +4（防御） = 33");
            t.EqInt(44, SafeU16(save.Data, cacheOff + 6), "缓存 +6 = 44");
            t.EqInt(11, save.SlotCacheGet(idx, 2, SaveLayout.CacheAtk), "SlotCacheGet 攻击 = 11");
            t.EqInt(33, save.SlotCacheGet(idx, 2, SaveLayout.CacheDef), "SlotCacheGet 防御 = 33");
            t.EqInt(0, save.SlotCacheSet(idx, 2, SaveLayout.CacheAtk, 123), "SlotCacheSet 攻击 = 0");
            t.EqInt(123, save.SlotCacheGet(idx, 2, SaveLayout.CacheAtk), "SlotCacheSet 后读回 123");
            t.EqInt(-2, save.SlotCacheSet(idx, 2, SaveLayout.CacheAtk, -1), "缓存值 -1 → -2");
            t.EqInt(-2, save.SlotCacheSet(idx, 2, SaveLayout.CacheAtk, 65536), "缓存值 65536 → -2");
            t.EqInt(-1, save.SlotCacheSet(idx, 7, SaveLayout.CacheAtk, 1), "缓存槽 7 → -1");
            t.EqInt(-1, save.SlotCacheSet4(idx, 7, new[] { 1, 2, 3, 4 }), "CacheSet4 槽 7 → -1");
            t.EqInt(-1, save.SlotCacheSet4(idx, 2, null), "CacheSet4 值数组 null → -1");
            t.EqInt(0, save.SlotCacheGet(-1, 0, SaveLayout.CacheAtk), "CacheGet 下标非法 → 0（旧 C 会误读偏移 2）");
            t.EqInt(0, save.SlotCacheGet(idx, 7, SaveLayout.CacheAtk), "CacheGet 槽非法 → 0");
        }

        // ==================== 6. 移动力（派生值折算） ====================

        private static void TestMoveField(TestRunner t)
        {
            t.Section("移动力折算");
            string workDir = TestPaths.FreshWorkDir("save-move");
            string copy = TestPaths.CopyEvidence("probe_stats.sav", workDir);
            ShSave save = LoadOk(t, copy);
            if (save == null) return;

            int idx = save.FindUnit(1);
            if (idx < 0) { t.Fail("probe_stats 里找不到王進，无法测移动折算"); return; }
            ShUnit u = save.Units[idx];

            Func<int, int> oldBase = ShSave.ClassBaseMoveLookup;
            Func<int, int> oldItem = ShSave.ItemMoveLookup;
            try
            {
                // 未接线（null）：加成 = 目标值，rel+36 与 rel+76 都写成目标值
                ShSave.ClassBaseMoveLookup = null;
                ShSave.ItemMoveLookup = null;
                t.EqInt(0, save.SetField(idx, ShField.Move, 9), "移动写 9 = 0");
                t.EqInt(9, SafeU16(save.Data, u.Anchor + SaveLayout.MoveBonusRel), "未接线时 rel+36 = 9");
                t.EqInt(9, SafeU16(save.Data, u.Anchor + SaveLayout.MoveLeftRel), "rel+76（剩余移动力） = 9");

                // 接线后：加成 = 目标 - 职业基础 - Σ装备加成
                int slotItems = 0;
                for (int k = 0; k < SaveLayout.SlotCount; k++) if (u.Slots[k] != 0) slotItems++;
                ShSave.ClassBaseMoveLookup = delegate(int id) { return 5; };
                ShSave.ItemMoveLookup = delegate(int item) { return 1; };
                t.EqInt(0, save.SetField(idx, ShField.Move, 20), "接线后移动写 20 = 0");
                t.EqInt(20 - 5 - slotItems, SafeU16(save.Data, u.Anchor + SaveLayout.MoveBonusRel),
                        "rel+36 = 目标 - 职业基础(5) - Σ装备(" + slotItems + ")");
                t.EqInt(20, SafeU16(save.Data, u.Anchor + SaveLayout.MoveLeftRel), "rel+76 = 20");

                // 同值重写不折算（旧 C 的 v != old 守卫：否则「什么都没改」会被误判为脏数据）
                ShSave.ClassBaseMoveLookup = null;
                ShSave.ItemMoveLookup = null;
                int bonusBefore = SafeU16(save.Data, u.Anchor + SaveLayout.MoveBonusRel);
                t.EqInt(0, save.SetField(idx, ShField.Move, 20), "同值重写 = 0");
                t.EqInt(bonusBefore, SafeU16(save.Data, u.Anchor + SaveLayout.MoveBonusRel), "同值重写不动 rel+36");

                // 折算结果按 s16 夹取（旧 C 的 -32768..32767）
                ShSave.ClassBaseMoveLookup = delegate(int id) { return 40000; };
                t.EqInt(0, save.SetField(idx, ShField.Move, 255), "移动写 255（极端基础值）= 0");
                t.EqInt(0x8000, SafeU16(save.Data, u.Anchor + SaveLayout.MoveBonusRel), "加成夹到 -32768（0x8000）");
                t.EqInt(255, SafeU16(save.Data, u.Anchor + SaveLayout.MoveLeftRel), "rel+76 = 255");
            }
            finally
            {
                ShSave.ClassBaseMoveLookup = oldBase;
                ShSave.ItemMoveLookup = oldItem;
            }
        }

        // ==================== 7. 写盘副作用 ====================

        private static void TestWriteSideEffects(TestRunner t)
        {
            t.Section("写盘副作用");
            string workDir = TestPaths.FreshWorkDir("save-write");
            string copy = TestPaths.CopyEvidence("probe_stats.sav", workDir);
            string sourceSha = TestPaths.Sha256(TestPaths.ProbeStats);
            int sourceLen = (int)new FileInfo(TestPaths.ProbeStats).Length;

            ShSave save = LoadOk(t, copy);
            if (save == null) return;

            // 第一次：未改动写回 → SHA 与源相同，且备份是改动前内容（= 源）
            t.EqInt(0, save.Write(copy), "未改动写回 = 0");
            t.EqStr(sourceSha, TestPaths.Sha256(copy), "未改动写回后 SHA = 源 SHA");
            string bak1 = save.LastBackupPath;
            t.Check(!string.IsNullOrEmpty(bak1) && File.Exists(bak1), "生成第 1 个备份");
            t.EqStr(sourceSha, TestPaths.Sha256(bak1), "第 1 个备份内容 = 源（改动前）");

            // 第二次：改金钱 + 保存，备份仍是「改动前」的内容
            t.EqInt(0, save.SetMoney(777u), "改金钱 777");
            t.EqInt(0, save.Write(copy), "改动后写回 = 0");
            t.Check(TestPaths.Sha256(copy) != sourceSha, "改动后 SHA 与源不同");
            string bak2 = save.LastBackupPath;
            t.Check(!string.IsNullOrEmpty(bak2) && File.Exists(bak2) && bak2 != bak1, "生成第 2 个备份");
            t.EqStr(sourceSha, TestPaths.Sha256(bak2), "第 2 个备份内容仍是改动前（= 源 SHA）");
            t.EqInt(sourceLen, (int)new FileInfo(copy).Length, "改动后文件长度不变（等长改写）");

            // 重读：改动已落盘
            ShSave reread = LoadOk(t, copy);
            if (reread != null)
            {
                t.EqInt(777L, (long)reread.Money, "重读后金钱 = 777");
                t.EqInt(save.Count, reread.Count, "重读后锚点数不变");
            }

            // Write() 无参重载写回 SourcePath
            t.EqInt(0, reread != null ? reread.SetMoney(888u) : -1, "改金钱 888");
            if (reread != null) t.EqInt(0, reread.Write(), "Write() 无参重载 = 0（写 SourcePath）");
            ShSave reread2 = LoadOk(t, copy);
            if (reread2 != null) t.EqInt(888L, (long)reread2.Money, "无参写回后金钱 = 888");

            // 失败路径：备份失败（目录不存在）→ -10，且不写任何内容
            ShSave save3 = LoadOk(t, copy);
            if (save3 != null)
            {
                string badPath = Path.Combine(workDir, "no-such-dir", "x.sav");
                string before = TestPaths.Sha256(copy);
                t.EqInt(SaveErr.WriteBackupFailed, save3.Write(badPath), "目标目录不存在 → -10（备份失败即中止）");
                t.Check(!File.Exists(badPath), "备份失败时未创建目标文件");
                t.EqStr(before, TestPaths.Sha256(copy), "备份失败时磁盘文件未变");
            }

            // 未加载就写 → -1
            t.EqInt(SaveErr.Open, new ShSave().Write(copy), "未加载就写 → -1");
            t.EqInt(SaveErr.Open, new ShSave().SetMoney(1u), "未加载就改金钱 → -1");
            t.Check(!File.Exists(copy + ".tmp"), "全部写盘后无 .tmp 残留");

            // 极端值破坏可解析性（当前生命 = 0 会让该记录不再是锚点）→ 写盘后重读校验失败（-13），
            // 但备份已在（= 改动前的完好内容），旧实现也是这个行为：先备份、再写、再校验。
            string dir2 = Path.Combine(workDir, "verify-fail");
            Directory.CreateDirectory(dir2);
            string copy2 = TestPaths.CopyEvidence("probe_stats.sav", dir2);
            ShSave save2 = LoadOk(t, copy2);
            if (save2 != null)
            {
                int idx2 = save2.FindUnit(1);
                t.EqInt(0, save2.SetField(idx2, ShField.Hp, 0), "把当前生命改成 0（SetField 本身允许）");
                string beforeSha = TestPaths.Sha256(copy2);
                t.EqInt(SaveErr.WriteVerifyMismatch, save2.Write(copy2), "破坏可解析性后写盘 → 重读校验失败 -13");
                string bak3 = save2.LastBackupPath;
                t.Check(!string.IsNullOrEmpty(bak3) && File.Exists(bak3), "校验失败时备份仍在（可恢复）");
                if (!string.IsNullOrEmpty(bak3) && File.Exists(bak3))
                    t.EqStr(beforeSha, TestPaths.Sha256(bak3), "校验失败场景的备份 = 改动前的完好内容");
                ShSave broken = LoadOk(t, copy2);
                if (broken != null)
                    t.Check(broken.Count != save2.Count, "破坏后的文件锚点数与内存不一致（" +
                                                        broken.Count + " vs " + save2.Count + "）");
            }
        }

        // ==================== 8. 加载错误码 ====================

        private static void TestLoadErrorCodes(TestRunner t)
        {
            t.Section("加载错误码");
            string workDir = TestPaths.FreshWorkDir("save-errors");

            string missing = Path.Combine(workDir, "missing.sav");
            t.EqInt(SaveErr.Open, ShSave.Load(missing, out _), "不存在的文件 → -1");
            t.EqInt(SaveErr.Open, ShSave.Load(null, out _), "路径 null → -1");
            t.EqInt(SaveErr.Open, ShSave.Load(string.Empty, out _), "路径空串 → -1");
            t.EqInt(SaveErr.Open, ShSave.Load(workDir, out _), "传目录 → -1");

            string empty = Path.Combine(workDir, "empty.sav");
            File.WriteAllBytes(empty, new byte[0]);
            t.EqInt(SaveErr.Empty, ShSave.Load(empty, out _), "0 字节文件 → -4");

            string tiny = Path.Combine(workDir, "tiny.sav");
            File.WriteAllBytes(tiny, new byte[] { (byte)'G', (byte)'A', (byte)'M', 2, 1, 0, 0, 0, 0, 0 });
            t.EqInt(SaveErr.NotSave, ShSave.Load(tiny, out _), "长度 < 0x20 → -3");

            string notSave = Path.Combine(workDir, "notsave.sav");
            byte[] garbage = new byte[64];
            for (int i = 0; i < garbage.Length; i++) garbage[i] = (byte)(i * 7);
            File.WriteAllBytes(notSave, garbage);
            t.EqInt(SaveErr.NotSave, ShSave.Load(notSave, out _), "开头不是 GAM → -3");

            // 最小合法存档：GAM + 长度 0x40，无锚点 → 成功但 0 个单位
            string headerOnly = Path.Combine(workDir, "headeronly.sav");
            byte[] head = new byte[0x40];
            head[0] = (byte)'G';
            head[1] = (byte)'A';
            head[2] = (byte)'M';
            File.WriteAllBytes(headerOnly, head);
            ShSave s;
            int rc = ShSave.Load(headerOnly, out s);
            t.EqInt(0, rc, "只有 21 B 头 + 填充的存档 → 0");
            if (rc == 0)
            {
                t.EqInt(0, s.Count, "无锚点时单位数为 0");
                t.EqInt(0x40, s.Size, "Size = 文件长度");
                t.EqInt(0L, (long)s.Money, "空档金钱 0");
            }
        }

        // ==================== 9. 本机真实存档（可能没有 → SKIP） ====================

        private static void TestRealGameSave(TestRunner t)
        {
            t.Section("真实存档");
            string dir = TestPaths.GameSaveDir;
            if (!Directory.Exists(dir))
            {
                TestRunner.Info("SKIP 本机没有 " + dir);
                return;
            }

            string[] files = Directory.GetFiles(dir, "save*.sav", SearchOption.TopDirectoryOnly);
            if (files.Length == 0)
            {
                TestRunner.Info("SKIP " + dir + " 下没有 save*.sav");
                return;
            }

            string workDir = TestPaths.FreshWorkDir("save-real");
            int tested = 0;
            foreach (string file in files)
            {
                if (tested >= 3) break;   // 只抽样最多 3 个，避免机器上存档很多时拖慢
                tested++;
                string name = Path.GetFileName(file);
                string copy = Path.Combine(workDir, name);
                File.Copy(file, copy, true);

                ShSave save = LoadOk(t, copy);
                if (save == null) continue;

                t.Check(save.Count > 0, name + " 解析到 >0 个单位（" + save.Count + " 个）");
                t.Check(save.Count <= SaveLayout.MaxUnits, name + " 单位数 ≤ SH_MAX_UNITS");
                ValidateAllUnits(t, save, name, false);

                byte[] before = File.ReadAllBytes(copy);
                t.EqInt(0, save.Write(copy), name + " 原样写盘 = 0");
                t.EqBytes(before, File.ReadAllBytes(copy), name + " 原样写盘后字节不变");
                TestRunner.Info(name + "：单位 " + save.Count + " 个、金钱 " + save.Money +
                                "、关卡 " + save.Level + "（" + (ShSave.LevelName(save.Level) ?? "空槽") + "）");
            }
        }

        // ==================== 测试侧工具 ====================

        /// <summary>
        /// 与固定基线逐字段比对。期望值是对证据样本核定的 14 字段 + 7 槽基线。
        /// 不符时把前 4 处差异（字段名/期望/实际）写进失败信息。
        /// </summary>
        private static void CheckBaselineUnit(TestRunner t, ShSave save, int idx, string tag,
                                            int id, int level, int hp, int hpmax, int mp, int mpmax,
                                            int atk, int def, int hit, int agi, int crit,
                                            int exp, int expNext, int move, int[] slots)
        {
            ShUnit u = save.Units[idx];
            var diffs = new List<string>();
            void Cmp(string name, int want, int got)
            {
                if (want != got) diffs.Add(name + "=" + got + "(期望 " + want + ")");
            }
            Cmp("id", id, u.Id);
            Cmp("等级", level, u.Level);
            Cmp("生命", hp, u.F[(int)ShField.Hp]);
            Cmp("生命上限", hpmax, u.F[(int)ShField.HpMax]);
            Cmp("气力", mp, u.F[(int)ShField.Mp]);
            Cmp("气力上限", mpmax, u.F[(int)ShField.MpMax]);
            Cmp("攻击", atk, u.F[(int)ShField.Atk]);
            Cmp("防御", def, u.F[(int)ShField.Def]);
            Cmp("命中", hit, u.F[(int)ShField.Hit]);
            Cmp("敏捷", agi, u.F[(int)ShField.Agi]);
            Cmp("必杀", crit, u.F[(int)ShField.Crit]);
            Cmp("经验", exp, u.F[(int)ShField.Exp]);
            Cmp("升级所需", expNext, u.F[(int)ShField.ExpNext]);
            Cmp("移动", move, u.F[(int)ShField.Move]);
            for (int k = 0; k < SaveLayout.SlotCount; k++) Cmp("槽" + k, slots[k], u.Slots[k]);

            string detail = diffs.Count == 0 ? string.Empty
                : "（" + string.Join("；", diffs.GetRange(0, Math.Min(4, diffs.Count)).ToArray())
                  + (diffs.Count > 4 ? " 等 " + diffs.Count + " 处" : string.Empty) + "）";
            t.Check(diffs.Count == 0, tag + " 14 字段 + 7 槽与基线一致" + detail);
        }

        /// <summary>加载并把失败记到 runner；失败返回 null。</summary>
        private static ShSave LoadOk(TestRunner t, string path)
        {
            ShSave save;
            int rc = ShSave.Load(path, out save);
            if (rc != 0)
            {
                t.Fail("加载失败 rc=" + rc + "：" + path);
                return null;
            }
            return save;
        }

        /// <summary>逐个单位检查结构不变量，汇总成 1 条断言（避免每单位刷多条失败）。</summary>
        private static void ValidateAllUnits(TestRunner t, ShSave save, string tag, bool strictTeam)
        {
            int bad = 0;
            string first = null;
            for (int i = 0; i < save.Count; i++)
            {
                string why = UnitProblem(save, i, save.Units[i], strictTeam);
                if (why == null) continue;
                bad++;
                if (first == null) first = why;
            }
            t.Check(bad == 0, tag + " 全部 " + save.Count + " 个单位结构自洽" +
                              (bad == 0 ? string.Empty : "（" + bad + " 处异常，首个：" + first + "）"));
        }

        /// <summary>检查一个单位的所有可见不变量；正常返回 null，否则返回问题描述。</summary>
        private static string UnitProblem(ShSave save, int index, ShUnit u, bool strictTeam)
        {
            string tag = "#" + index + "(anchor=0x" + u.Anchor.ToString("X") + ") ";
            if (u.Anchor < SaveLayout.ScanStart) return tag + "锚点 < 0x100";
            if (u.Anchor + 8 > save.Size) return tag + "锚点越界";
            if (index > 0)
            {
                ShUnit prev = save.Units[index - 1];
                if (u.Anchor <= prev.Anchor) return tag + "锚点未升序";
                if (u.Anchor - prev.Anchor < SaveLayout.ScanGap) return tag + "锚点间距 < 0x60";
            }
            if (u.F == null || u.F.Length != SaveFields.FieldCount) return tag + "F 长度不对";
            if (u.Slots == null || u.Slots.Length != SaveLayout.SlotCount) return tag + "Slots 长度不对";
            if (u.Hidden == null || u.Hidden.Length != SaveLayout.HiddenMax) return tag + "Hidden 长度不对";

            for (int k = 0; k < SaveFields.FieldCount; k++)
            {
                ShField f = (ShField)k;
                int off = u.Anchor + ShSave.FieldOffset(f);
                int raw = SafeU16(save.Data, off);
                if (raw != u.F[k]) return tag + "字段 " + f + " 与 Data 不一致";
            }
            if (u.Id > SaveLayout.IdMax) return tag + "类型 id > 40";
            if (u.Level < 1 || u.Level > SaveLayout.LevelMax) return tag + "等级不在 1..30";
            if (u.F[(int)ShField.Hp] <= 0 || u.F[(int)ShField.Hp] > u.F[(int)ShField.HpMax])
                return tag + "生命关系不成立";
            if (u.F[(int)ShField.Mp] <= 0 || u.F[(int)ShField.Mp] > u.F[(int)ShField.MpMax])
                return tag + "气力关系不成立";
            if (u.F[(int)ShField.HpMax] <= SaveLayout.HpMin || u.F[(int)ShField.HpMax] >= SaveLayout.HpBound)
                return tag + "生命上限不在 (30,600)";
            if (u.F[(int)ShField.MpMax] <= SaveLayout.HpMin || u.F[(int)ShField.MpMax] >= SaveLayout.HpBound)
                return tag + "气力上限不在 (30,600)";
            for (int k = (int)ShField.Atk; k <= (int)ShField.Crit; k++)
            {
                if (u.F[k] > SaveLayout.StatMax) return tag + "战斗属性 > 255";
            }
            if (u.Team != SafeU8(save.Data, u.Anchor + SaveLayout.TeamOffset)) return tag + "队别与 Data 不一致";
            if (strictTeam && (u.Team < 0 || u.Team > 2)) return tag + "队别不在 0..2";

            for (int k = 0; k < SaveLayout.SlotCount; k++)
            {
                int so = u.Anchor + SaveLayout.SlotBase + k * SaveLayout.SlotStride;
                if (SafeU8(save.Data, so) != u.Slots[k]) return tag + "槽 " + k + " 与 Data 不一致";
            }

            if (u.HiddenLen < 0 || u.HiddenLen > SaveLayout.HiddenMax) return tag + "HiddenLen 越界";
            int start;
            byte[] block = RawHidden(save, u, out start);
            if (block.Length != u.HiddenLen) return tag + "HiddenLen 与原始标志块长度不符";
            for (int k = 0; k < u.HiddenLen; k++)
            {
                if (u.Hidden[k] != block[k]) return tag + "Hidden[" + k + "] 与原始标志块不一致";
            }
            return null;
        }

        /// <summary>
        /// 测试侧独立实现「3C 00 之前连续 0/1 字节」的原始块提取（报告 §4.32.4c），
        /// 用于校验 API 的 Hidden/HiddenLen。找不到返回空数组。
        /// </summary>
        private static byte[] RawHidden(ShSave save, ShUnit u, out int startOffset)
        {
            startOffset = -1;
            int from = u.Anchor + SaveLayout.HiddenSearchFrom;
            int to = u.Anchor + SaveLayout.HiddenSearchTo;
            if (to > save.Size) to = save.Size;
            for (int i = from; i + 4 <= to; i++)
            {
                if (save.Data[i] != 0x3C || save.Data[i + 1] != 0x00) continue;
                int end = i;
                int start = end;
                while (start > u.Anchor && (end - start) < SaveLayout.HiddenMax && save.Data[start - 1] <= 1) start--;
                byte[] r = new byte[end - start];
                Array.Copy(save.Data, start, r, 0, r.Length);
                startOffset = start;
                return r;
            }
            return new byte[0];
        }

        /// <summary>越界返回 -1 的 u16 读取（测试断言用；正常数据不会越界）。</summary>
        private static int SafeU16(byte[] data, int off)
        {
            if (data == null || off < 0 || off + 2 > data.Length) return -1;
            return data[off] | (data[off + 1] << 8);
        }

        /// <summary>越界返回 -1 的 u8 读取。</summary>
        private static int SafeU8(byte[] data, int off)
        {
            if (data == null || off < 0 || off >= data.Length) return -1;
            return data[off];
        }
    }
}
