using System;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.Cli
{
    /// <summary>
    /// 本体数据命令：<c>-goods</c> / <c>-goods-set</c>（GOODS.DAB）、<c>-map</c> / <c>-map-set</c>（*.MAP）、
    /// <c>-act</c> / <c>-act-set</c>（*.ACT）。
    ///
    /// <para>三个分支都在读存档**之前**分流（否则数据文件会被当存档解析）。</para>
    /// </summary>
    public static class WorldCommands
    {
        // ================================================================== GOODS

        /// <summary><c>-goods</c>/<c>-goods-set</c> 入口（A 类参数扫描：-y 任意位置、其余 "-" 开头整条丢弃）。</summary>
        public static int RunGoods(string[] a)
        {
            int argc = CliArgs.Argc(a);
            string cmd = CliArgs.Arg(a, 1);

            string gp = null;
            bool yes = false;
            for (int i = 2; i < argc; i++)
            {
                string s = CliArgs.Arg(a, i);
                if (s == null) continue;
                if (s == "-y") yes = true;
                else if (!CliArgs.IsDash(s) && gp == null) gp = s;
            }
            if (gp == null) { CliOut.Line("缺少 GOODS.DAB 路径。"); return 1; }

            ShGoods g;
            int rc = ShGoods.Load(gp, out g);
            if (rc != 0)
            {
                CliOut.Line("无法读入道具表：" +
                            (rc == -4 ? "长度不是 11+n×198（不是 GOODS.DAB？）" : "文件打不开或太小"));
                return 1;
            }

            if (cmd == "-goods") return GoodsList(a, argc, gp, g);
            return GoodsSet(a, argc, gp, g, yes);
        }

        private static int GoodsList(string[] a, int argc, string gp, ShGoods g)
        {
            // 旧行为：只有 id 恰好落在 argv[3] 且首字符是数字才走「看一件」。
            if (argc >= 4)
            {
                string arg3 = CliArgs.Arg(a, 3);
                if (!string.IsNullOrEmpty(arg3) && arg3[0] >= '0' && arg3[0] <= '9')
                {
                    int want = CliArgs.Atoi(arg3);
                    if (want < 1 || want > g.Count)
                    {
                        CliOut.Line("道具 id 必须 1.." + g.Count);
                        return 1;
                    }
                    CliOut.Line("ID    : " + want);
                    CliOut.Line("名字  : " + g.ItemName(want));
                    CliOut.Line("说明  : " + g.ItemDesc(want));
                    CliOut.Line("攻击  : " + g.Get(want, GoodsField.Atk));
                    CliOut.Line("防御  : " + g.Get(want, GoodsField.Def));
                    CliOut.Line("敏捷  : " + g.Get(want, GoodsField.Agi));
                    CliOut.Line("必殺  : " + g.Get(want, GoodsField.Crit));
                    CliOut.Line("移动  : " + g.Get(want, GoodsField.Move));
                    CliOut.Line("最大体: " + g.Get(want, GoodsField.HpMax));
                    CliOut.Line("最大气: " + g.Get(want, GoodsField.MpMax));
                    return 0;
                }
            }

            CliOut.Line("文件   : " + gp);
            CliOut.Line("大小   : " + g.Size + " 字节（11 + " + g.Count + " × 198）");
            CliOut.Blank();
            CliOut.Line("  ID 名字                          类型   攻击  防御  敏捷  必殺  移动  最大体 最大气");
            CliOut.Line(Formatters.Rule);
            for (int id = 1; id <= g.Count; id++)
            {
                // printf("  %3d %-28s %4d %5d %5d %5d %5d %5d %5d %5d\n", ...)
                string line = "  " + CliText.RightU(id, 3) + " " +
                              CliIo.PadBytes(g.ItemName(id), 28) + " " +
                              CliText.RightU(g.EqType(id), 4) + " " +
                              CliText.RightU(g.Get(id, GoodsField.Atk), 5) + " " +
                              CliText.RightU(g.Get(id, GoodsField.Def), 5) + " " +
                              CliText.RightU(g.Get(id, GoodsField.Agi), 5) + " " +
                              CliText.RightU(g.Get(id, GoodsField.Crit), 5) + " " +
                              CliText.RightU(g.Get(id, GoodsField.Move), 5) + " " +
                              CliText.RightU(g.Get(id, GoodsField.HpMax), 5) + " " +
                              CliText.RightU(g.Get(id, GoodsField.MpMax), 5);
                CliOut.Line(line);
            }
            CliOut.Blank();
            CliOut.Line("改道具请用 -goods-set（会先备份原文件）。");
            return 0;
        }

        private static int GoodsSet(string[] a, int argc, string gp, ShGoods g, bool yes)
        {
            // 注意：旧实现这里 argc<6 返回 **1**（不是 2）。
            if (argc < 6)
            {
                CliOut.Line("用法: -goods-set <GOODS.DAB> <id> <字段> <值> [-y]");
                CliOut.Line("字段: atk def agi crit move hpmax mpmax");
                return 1;
            }

            GoodsField fld = GoodsField.Count;
            bool found = false;
            for (int i = 0; i < (int)GoodsField.Count; i++)
            {
                if (ShGoods.FieldKey((GoodsField)i) == CliArgs.Arg(a, 4))
                {
                    fld = (GoodsField)i;
                    found = true;
                    break;
                }
            }
            if (!found)
            {
                CliOut.Line("未知字段: " + CliArgs.Arg(a, 4) + "（可用 atk def agi crit move hpmax mpmax）");
                return 1;
            }

            int id = CliArgs.Atoi(CliArgs.Arg(a, 3));
            int v = CliArgs.Atoi(CliArgs.Arg(a, 5));
            if (id < 1 || id > g.Count)
            {
                CliOut.Line("道具 id 必须 1.." + g.Count);
                return 1;
            }

            CliOut.Line("[计划] 道具 " + id + "「" + g.ItemName(id) + "」 " + ShGoods.FieldLabel(fld) +
                        ": " + g.Get(id, fld) + " → " + v +
                        "  (范围 " + ShGoods.FieldMin(fld) + ".." + ShGoods.FieldMax(fld) + ")");

            if (g.Set(id, fld, v) != 0)
            {
                CliOut.Line("[拒绝] 超出允许范围。");
                return 1;
            }
            if (!yes)
            {
                CliOut.Line("[干跑] 未加 -y，未改动任何文件。");
                return 0;
            }

            string bak;
            if (g.Backup(out bak) != 0)
            {
                CliOut.Line("[失败] 备份失败，已中止（原文件未改动）。");
                return 1;
            }
            CliOut.Line("[备份] " + Formatters.DisplaySiblingBackup(gp, bak));

            // 旧行为：目标只读时 sh_write_file 的 CopyFileA 失败 → 打印「写入失败」并中止。
            if (CliFs.IsReadOnly(gp))
            {
                CliOut.Line("[失败] 写入失败");
                return 1;
            }

            int rc = g.Write();
            if (rc != 0)
            {
                CliOut.Line("[失败] " + (rc == -1 ? "写入失败" : "写后校验不一致"));
                return 1;
            }
            CliOut.Line("[校验] 通过：重读后 " + g.Count + " 件道具字段一致");
            return 0;
        }

        // ================================================================== MAP

        /// <summary><c>-map</c>/<c>-map-set</c> 入口。位置参数上限 4（<c>pos[4]</c>），超出只计数不保存。</summary>
        public static int RunMap(string[] a)
        {
            int argc = CliArgs.Argc(a);
            string cmd = CliArgs.Arg(a, 1);

            var pos = new string[4];
            int np = 0;
            bool yes = false;
            for (int i = 2; i < argc; i++)
            {
                string s = CliArgs.Arg(a, i);
                if (s == null) continue;
                if (s == "-y") { yes = true; continue; }
                if (CliArgs.IsDash(s)) continue;
                if (np < 4) pos[np] = s;
                np++;
            }
            if (np < 1) { Formatters.PrintUsage(); return 2; }

            ShMap m;
            int lrc = ShMap.Load(pos[0], out m);
            if (lrc != 0)
            {
                CliOut.Line("无法读入棋盘 MAP：" + MapLoadReason(lrc));
                return 1;
            }

            if (cmd == "-map-set") return MapSet(pos, np, m, yes);
            if (np >= 3) return MapCell(pos, m);   // np==2 静默走汇总
            return MapSummary(pos, m);
        }

        private static string MapLoadReason(int lrc)
        {
            if (lrc == -3) return "魔数/版本不对（不是 MAP，或 ver != 1）";
            if (lrc == -4) return "长度不是 9+5n，或 n < w*h";
            if (lrc == -5) return "按「格记录 + 附加层」解析走不完文件";
            return "文件打不开或太小";
        }

        private static int MapSet(string[] pos, int np, ShMap m, bool yes)
        {
            // 注意：参数个数检查在加载文件**之后**。
            if (np < 4)
            {
                CliOut.Line("用法: -map-set <MAP> <x> <y> <tileId> [-y]");
                return 2;
            }

            int x = CliArgs.Atoi(pos[1]);
            int y = CliArgs.Atoi(pos[2]);
            int tv = CliArgs.Atoi(pos[3]);

            if (x < 0 || y < 0 || x >= m.W || y >= m.H)
            {
                CliOut.Line("[拒绝] 坐标越界：本图 " + m.W + " x " + m.H +
                            "（x 0.." + (m.W - 1) + ", y 0.." + (m.H - 1) + "）");
                return 1;
            }

            int old = m.Tile(x, y);
            CliOut.Line("[计划] 格 (" + x + "," + y + ") tileId: " + old + " -> " + tv);
            if (tv > ShMap.MaxTileHint)
            {
                CliOut.Line("[注意] 超过原版实测最大值 " + ShMap.MaxTileHint + "（多半显示为空图块）");
            }
            if (m.SetTile(x, y, tv) != 0)
            {
                CliOut.Line("[拒绝] tileId 必须在 0..65535");
                return 1;
            }
            if (!yes)
            {
                CliOut.Line("[干跑] 未加 -y，未改动任何文件。");
                return 0;
            }

            string bak;
            if (m.Backup(out bak) != 0)
            {
                CliOut.Line("[失败] 备份失败，已中止（原文件未改动）。");
                return 1;
            }
            CliOut.Line("[备份] " + Formatters.DisplaySiblingBackup(pos[0], bak));

            if (CliFs.IsReadOnly(pos[0]))
            {
                CliOut.Line("[失败] 写入失败");
                return 1;
            }

            int lrc = m.Write();
            if (lrc != 0)
            {
                CliOut.Line("[失败] " + (lrc == -1 ? "写入失败" : "写后校验不一致"));
                return 1;
            }
            CliOut.Line("[校验] 通过：重读后 " + m.W + " x " + m.H + "、" + m.N +
                        " 条记录、该格 tileId=" + m.Tile(x, y));
            return 0;
        }

        private static int MapCell(string[] pos, ShMap m)
        {
            int x = CliArgs.Atoi(pos[1]);
            int y = CliArgs.Atoi(pos[2]);
            if (x < 0 || y < 0 || x >= m.W || y >= m.H)
            {
                CliOut.Line("[拒绝] 坐标越界：本图 " + m.W + " x " + m.H +
                            "（x 0.." + (m.W - 1) + ", y 0.." + (m.H - 1) + "）");
                return 1;
            }

            int ln = m.LayerCount(x, y);
            CliOut.Line("格 (" + x + "," + y + ")  tileId=" + m.Tile(x, y) +
                        "  flag=0x" + CliText.Hex2(m.Flag(x, y)) +
                        "  sub=0x" + CliText.Hex2(m.Sub(x, y)) +
                        "  附加层 " + ln + " 条");
            for (int k = 0; k < ln; k++)
            {
                CliOut.Line("  [附加层 " + k + "] tileId=" + m.LayerTile(x, y, k));
            }
            return 0;
        }

        private static int MapSummary(string[] pos, ShMap m)
        {
            int tmin = 65536;
            int tmax = -1;
            int withlay = 0;
            for (int y = 0; y < m.H; y++)
            {
                for (int x = 0; x < m.W; x++)
                {
                    int t = m.Tile(x, y);
                    if (t < tmin) tmin = t;
                    if (t > tmax) tmax = t;
                    if ((m.Flag(x, y) & ShMap.FlagHasLayer) != 0) withlay++;
                }
            }

            CliOut.Line("棋盘  : " + pos[0]);
            CliOut.Line("尺寸  : " + m.W + " x " + m.H + " = " + m.Cells + " 格");
            CliOut.Line("记录  : " + m.N + " 条（格 " + m.Cells + " + 附加层 " + m.Layers + "）");
            CliOut.Line("tileId: " + tmin + " .. " + tmax + "（原版全库实测 0.." + ShMap.MaxTileHint + "）");
            CliOut.Line("附加层: " + withlay + " 个格带附加层");
            return 0;
        }

        // ================================================================== ACT

        /// <summary><c>-act-set</c> 的 20 个字段定义（旧 <c>cli.c:634</c> 的 <c>ftab</c>）。</summary>
        private struct ActFieldDef
        {
            public string Name;
            public int Off;
            public int Size;
            public int Lo;
            public int Hi;
        }

        private static readonly ActFieldDef[] ActFieldTable =
        {
            new ActFieldDef { Name = "type",   Off = ActFields.Type,   Size = 2, Lo = 0, Hi = 65535 },
            new ActFieldDef { Name = "f2",     Off = ActFields.F2,     Size = 2, Lo = 0, Hi = 65535 },
            new ActFieldDef { Name = "f4",     Off = ActFields.F4,     Size = 1, Lo = 0, Hi = 3 },
            new ActFieldDef { Name = "team",   Off = ActFields.Team,   Size = 1, Lo = 0, Hi = 4 },
            new ActFieldDef { Name = "x",      Off = ActFields.X,      Size = 2, Lo = 0, Hi = 255 },
            new ActFieldDef { Name = "y",      Off = ActFields.Y,      Size = 2, Lo = 0, Hi = 255 },
            new ActFieldDef { Name = "fa",     Off = ActFields.Fa,     Size = 2, Lo = 0, Hi = 65535 },
            new ActFieldDef { Name = "level",  Off = ActFields.Level,  Size = 2, Lo = 0, Hi = 60 },
            new ActFieldDef { Name = "flag",   Off = ActFields.Flag,   Size = 1, Lo = 0, Hi = 1 },
            new ActFieldDef { Name = "action", Off = ActFields.Action, Size = 1, Lo = 0, Hi = 9 },
            new ActFieldDef { Name = "f10",    Off = ActFields.F10,    Size = 2, Lo = 0, Hi = 65535 },
            new ActFieldDef { Name = "f12",    Off = ActFields.F12,    Size = 4, Lo = 0, Hi = 2147483647 },
            new ActFieldDef { Name = "f16",    Off = ActFields.F16,    Size = 2, Lo = 0, Hi = 65535 },
            new ActFieldDef { Name = "slot0",  Off = ActFields.SlotOff(0), Size = 2, Lo = 0, Hi = 255 },
            new ActFieldDef { Name = "slot1",  Off = ActFields.SlotOff(1), Size = 2, Lo = 0, Hi = 255 },
            new ActFieldDef { Name = "slot2",  Off = ActFields.SlotOff(2), Size = 2, Lo = 0, Hi = 255 },
            new ActFieldDef { Name = "slot3",  Off = ActFields.SlotOff(3), Size = 2, Lo = 0, Hi = 255 },
            new ActFieldDef { Name = "slot4",  Off = ActFields.SlotOff(4), Size = 2, Lo = 0, Hi = 255 },
            new ActFieldDef { Name = "slot5",  Off = ActFields.SlotOff(5), Size = 2, Lo = 0, Hi = 255 },
            new ActFieldDef { Name = "slot6",  Off = ActFields.SlotOff(6), Size = 2, Lo = 0, Hi = 255 }
        };

        /// <summary><c>-act</c>/<c>-act-set</c> 入口。位置参数上限 5（<c>pos[5]</c>）。</summary>
        public static int RunAct(string[] a)
        {
            int argc = CliArgs.Argc(a);
            string cmd = CliArgs.Arg(a, 1);

            var pos = new string[5];
            int np = 0;
            bool yes = false;
            for (int i = 2; i < argc; i++)
            {
                string s = CliArgs.Arg(a, i);
                if (s == null) continue;
                if (s == "-y") { yes = true; continue; }
                if (CliArgs.IsDash(s)) continue;
                if (np < 5) pos[np] = s;
                np++;
            }
            if (np < 1) { Formatters.PrintUsage(); return 2; }

            ShAct ac;
            int lrc = ShAct.Load(pos[0], out ac);
            if (lrc != 0)
            {
                CliOut.Line("无法读入布阵表 ACT：" + ActLoadReason(lrc));
                return 1;
            }

            // 槽行要显示道具名：旧 CLI 用编译期内嵌表，这里按 ACT 路径反推 GOODS.DAB（找不到则只显示 id）。
            ShGoods goods = null;
            string gp = GameLocator.LocateGoods(pos[0]);
            if (gp != null)
            {
                ShGoods g;
                if (ShGoods.Load(gp, out g) == 0) goods = g;
            }

            if (cmd == "-act-set") return ActSet(pos, np, ac, yes);
            if (np >= 2) return ActOne(pos, ac, goods);   // np<2 → 全部记录
            return ActAll(pos, ac, goods);
        }

        private static string ActLoadReason(int lrc)
        {
            if (lrc == -3) return "魔数/版本/dataOffset 不对（不是 ACT 2/1，或 dataOffset != 11）";
            if (lrc == -4) return "长度不是 11+38n，或 n 与文件长度对不上";
            return "文件打不开或太小";
        }

        private static int ActAll(string[] pos, ShAct ac, ShGoods goods)
        {
            CliOut.Line("布阵表: " + pos[0]);
            CliOut.Line("记录  : " + ac.Count + " 条（11 B 头 + 38 B x n）");
            for (int k = 0; k < ac.Count; k++) Formatters.PrintActRecord(ac, k, goods);
            return 0;
        }

        private static int ActOne(string[] pos, ShAct ac, ShGoods goods)
        {
            int idx = CliArgs.Atoi(pos[1]);
            if (idx < 0 || idx >= ac.Count)
            {
                CliOut.Line("[拒绝] 序号越界：本表 " + ac.Count + " 条（0.." + (ac.Count - 1) + "）");
                return 1;
            }
            Formatters.PrintActRecord(ac, idx, goods);
            return 0;
        }

        private static int ActSet(string[] pos, int np, ShAct ac, bool yes)
        {
            // 注意：参数个数检查在加载文件**之后**。
            if (np < 4)
            {
                CliOut.Line("用法: -act-set <ACT> <序号> <字段> <值> [-y]");
                CliOut.Line("字段: type f2 f4 team x y fa level flag action f10 f12 f16 slot0..slot6");
                return 2;
            }

            int idx = CliArgs.Atoi(pos[1]);
            string fname = pos[2];
            int val = CliArgs.Atoi(pos[3]);

            if (idx < 0 || idx >= ac.Count)
            {
                CliOut.Line("[拒绝] 序号越界：本表 " + ac.Count + " 条（0.." + (ac.Count - 1) + "）");
                return 1;
            }

            int fi = -1;
            for (int i = 0; i < ActFieldTable.Length; i++)
            {
                if (ActFieldTable[i].Name == fname) { fi = i; break; }
            }
            if (fi < 0)
            {
                CliOut.Line("[拒绝] 未知字段「" + fname + "」");   // 退出码 2
                return 2;
            }

            ActFieldDef def = ActFieldTable[fi];
            int old = ac.Get(idx, def.Off, def.Size);
            CliOut.Line("[计划] 记录 " + idx + " 的 " + def.Name + ": " + old + " -> " + val);   // 先打印再查范围
            if (val < def.Lo || val > def.Hi)
            {
                CliOut.Line("[拒绝] " + def.Name + " 允许范围 " + def.Lo + ".." + def.Hi);
                return 1;
            }
            if (ac.Set(idx, def.Off, def.Size, val) != 0)
            {
                CliOut.Line("[拒绝] 写入失败");
                return 1;
            }
            if (!yes)
            {
                CliOut.Line("[干跑] 未加 -y，未改动任何文件。");
                return 0;
            }

            string bak;
            if (ac.Backup(out bak) != 0)
            {
                CliOut.Line("[失败] 备份失败，已中止（原文件未改动）。");
                return 1;
            }
            CliOut.Line("[备份] " + Formatters.DisplaySiblingBackup(pos[0], bak));

            if (CliFs.IsReadOnly(pos[0]))
            {
                CliOut.Line("[失败] 写入失败");
                return 1;
            }

            int lrc = ac.Write();
            if (lrc != 0)
            {
                CliOut.Line("[失败] " + (lrc == -1 ? "写入失败" : "写后校验不一致"));
                return 1;
            }
            CliOut.Line("[校验] 通过：重读后 " + ac.Count + " 条记录、记录 " + idx + " 的 " +
                        def.Name + " = " + ac.Get(idx, def.Off, def.Size));
            return 0;
        }
    }
}
