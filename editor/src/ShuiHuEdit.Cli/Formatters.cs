using System;
using System.Collections.Generic;
using System.IO;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.Cli
{
    /// <summary>
    /// 旧 CLI 的各类文本输出（usage / 字段表 / 单位行 / 表格头 / ACT 记录 / 道具表）。
    /// 每个方法都对应 <c>cli.c</c> 里的一段 <c>printf</c>，格式串与空格数照抄。
    /// </summary>
    public static class Formatters
    {
        /// <summary>分隔线：2 个空格 + 77 个 '-'（三处一致）。</summary>
        public const string Rule = "  -----------------------------------------------------------------------------";

        // ------------------------------------------------------------------ usage

        /// <summary>旧 <c>usage()</c> 全文（16 条命令 + 字段名尾注），逐字节照抄。</summary>
        public static void PrintUsage()
        {
            CliOut.Line("用法:");
            CliOut.Line("  shuihu-save -list <save> [-m]");
            CliOut.Line("  shuihu-save -m <save>");
            CliOut.Line("  shuihu-save -fields");
            CliOut.Line("  shuihu-save -verify <save>");
            CliOut.Line("  shuihu-save -money <save> <值> [-y]");
            CliOut.Line("  shuihu-save -set <save> <类型id> <字段> <值> [-y]");
            CliOut.Line("  shuihu-save -unlock-hidden <save> <类型id> [-y]");
            CliOut.Line("  shuihu-save -items <save> <类型id>               列出 7 个槽（含道具名）");
            CliOut.Line("  shuihu-save -slot <save> <类型id> <槽0-6> <道具id> [-y]   改某个槽");
            CliOut.Line("  shuihu-save -cache <save> <类型id> <槽0-6> <atk|def> <值> [-y]   改装备加成缓存");
            CliOut.Line("  shuihu-save -tree <save> <类型id>               查看技能树");
            CliOut.Line("");
            CliOut.Line("-- 关卡数据（改游戏本体数据，对所有存档与新开局生效）--");
            CliOut.Line("  shuihu-save -map <MAP>                          棋盘 MAP 汇总（尺寸/记录数/tileId 范围）");
            CliOut.Line("  shuihu-save -map <MAP> <x> <y>                  看一个格（含附加层链）");
            CliOut.Line("  shuihu-save -map-set <MAP> <x> <y> <tileId> [-y]  改格子的图块 id");
            CliOut.Line("  shuihu-save -act <ACT>                          布阵表 ACT 全部记录");
            CliOut.Line("  shuihu-save -act <ACT> <序号>                   看一条记录");
            CliOut.Line("  shuihu-save -act-set <ACT> <序号> <字段> <值> [-y]");
            CliOut.Line("    字段: type f2 f4 team x y fa level flag action f10 f12 f16 slot0..slot6");
            CliOut.Line("");
            CliOut.Line("-- 道具表（改游戏本体数据，不影响单个存档）--");
            CliOut.Line("  shuihu-save -goods <GOODS.DAB>                  列出 200 件道具");
            CliOut.Line("  shuihu-save -goods-set <GOODS.DAB> <id> <字段> <值> [-y]");
            CliOut.Line("    字段: atk def agi crit move hpmax mpmax");
            CliOut.Line("");
            CliOut.Line("字段名: level hp hpmax mp mpmax atk def hit agi crit exp expnext move");
            CliOut.Line("不加 -y 时只显示计划（干跑），不会改动任何文件。");
        }

        // ------------------------------------------------------------------ 字段表

        /// <summary>旧 <c>print_field_table()</c>：1 行标题 + 14 行字段 + 1 行槽区（共 16 行）。</summary>
        public static void PrintFieldTable()
        {
            CliOut.Line("相对锚点的偏移（锚点 = 生命当前值所在位置）：");
            for (int i = 0; i < SaveFields.FieldCount; i++)
            {
                ShField f = (ShField)i;
                // printf("  %-10s %+4d   上限 %d\n", label, offset, max)
                // %-10s 是**字节**宽度（中文 3 字节/字），%+4d 带符号右对齐 4。
                string body = "  " + CliIo.PadBytes(SaveFields.Label(f), 10) + " " +
                              SaveFields.Offset(f).ToString("+0;-0;+0").PadLeft(4) +
                              "   上限 " + SaveFields.Max(f);
                CliOut.Line(body);
            }
            CliOut.Line("  槽区       +" + SaveLayout.SlotBase + " 起，" + SaveLayout.SlotCount +
                        " 格 × " + SaveLayout.SlotStride + " 字节（槽内 +0 = 1 基道具 id）");
        }

        // ------------------------------------------------------------------ 存档头 / 单位行

        /// <summary><c>-list</c> / <c>-m</c> 的 4 行头部（<c>cli.c:768</c>）。</summary>
        public static void PrintListHeader(ShSave s, string path, int playable)
        {
            CliOut.Line("文件   : " + path);
            CliOut.Line("大小   : " + s.Size + " 字节");
            CliOut.Line("金钱   : " + s.Money + "  (u32 @ 0x1B)");
            CliOut.Line("锚点   : " + s.Count + " 个（可编辑角色 " + playable + " 个）");
        }

        /// <summary><c>-verify</c> 的 4 行头部（少「可编辑角色」、金钱行不带注释）。</summary>
        public static void PrintVerifyHeader(ShSave s, string path)
        {
            CliOut.Line("文件   : " + path);
            CliOut.Line("大小   : " + s.Size + " 字节");
            CliOut.Line("金钱   : " + s.Money);
            CliOut.Line("锚点   : " + s.Count + " 个");
        }

        /// <summary>表头（窄/宽两套，<c>cli.c:247</c>）。注意旧实现格式串以 <c>\n</c> 开头 → 表头前有一个空行。</summary>
        public static void PrintTableHead()
        {
            CliOut.Blank();
            if (!CliOut.Wide)
            {
                CliOut.Line("  ID 名字       等  生命      气力      攻  防  命  敏  杀  经验     移");
                CliOut.Line(Rule);
                return;
            }

            CliOut.Line("  id " + CliText.PadDisplay("名字", 9) +
                        "等  生命        气力        攻  防  命  敏  杀  经验     移  槽/隐藏技");
            CliOut.Line(Rule);
        }

        /// <summary>单位行（窄模式 2 行、宽模式 1 行，<c>cli.c:206</c>/<c>cli.c:227</c>）。</summary>
        public static void PrintUnit(ShUnit u, byte[] hiddenBits)
        {
            if (!CliOut.Wide)
            {
                PrintUnitRows(u, hiddenBits);
                return;
            }

            string line = CliText.RightU(u.Id, 4) + " " +
                          CliText.PadDisplay(u.Name, 9) +
                          // "%3u  %4u/%-4u %4u/%-4u  %3u %3u %3u %3u %3u  %3u/%-3u %3u "
                          CliText.RightU(u[ShField.Level], 3) + "  " +
                          CliText.RightU(u[ShField.Hp], 4) + "/" + CliText.LeftU(u[ShField.HpMax], 4) + " " +
                          CliText.RightU(u[ShField.Mp], 4) + "/" + CliText.LeftU(u[ShField.MpMax], 4) + "  " +
                          CliText.RightU(u[ShField.Atk], 3) + " " +
                          CliText.RightU(u[ShField.Def], 3) + " " +
                          CliText.RightU(u[ShField.Hit], 3) + " " +
                          CliText.RightU(u[ShField.Agi], 3) + " " +
                          CliText.RightU(u[ShField.Crit], 3) + "  " +
                          CliText.RightU(u[ShField.Exp], 3) + "/" + CliText.LeftU(u[ShField.ExpNext], 3) + " " +
                          CliText.RightU(u[ShField.Move], 3) + " ";

            line += PrintSlots(u);
            line += HiddenText(hiddenBits);
            CliOut.Line(line);
        }

        /// <summary>窄模式的单位行（<c>print_unit_rows</c>：固定 2 行，第 2 行是槽/隐藏技）。</summary>
        private static void PrintUnitRows(ShUnit u, byte[] hiddenBits)
        {
            string line1 = " " + CliText.RightU(u.Id, 2) + " " +
                           CliText.PadDisplay(u.Name, 9) +
                           // " %2u  %3u/%-3u %3u/%-3u  %3u %3u %3u %3u %3u  %3u/%-3u %2u"
                           " " + CliText.RightU(u[ShField.Level], 2) + "  " +
                           CliText.RightU(u[ShField.Hp], 3) + "/" + CliText.LeftU(u[ShField.HpMax], 3) + " " +
                           CliText.RightU(u[ShField.Mp], 3) + "/" + CliText.LeftU(u[ShField.MpMax], 3) + "  " +
                           CliText.RightU(u[ShField.Atk], 3) + " " +
                           CliText.RightU(u[ShField.Def], 3) + " " +
                           CliText.RightU(u[ShField.Hit], 3) + " " +
                           CliText.RightU(u[ShField.Agi], 3) + " " +
                           CliText.RightU(u[ShField.Crit], 3) + "  " +
                           CliText.RightU(u[ShField.Exp], 3) + "/" + CliText.LeftU(u[ShField.ExpNext], 3) + " " +
                           CliText.RightU(u[ShField.Move], 2);
            CliOut.Line(line1);

            string line2 = "      槽 " + PrintSlots(u);
            if (hiddenBits != null && hiddenBits.Length > 0) line2 += "   隐藏技" + HiddenText(hiddenBits);
            CliOut.Line(line2);
        }

        /// <summary>旧 <c>print_slots</c>：<c>[</c> + 非零槽以逗号连接 + <c>]</c>（空槽跳过、保留槽序）。</summary>
        public static string PrintSlots(ShUnit u)
        {
            var parts = new List<string>();
            for (int k = 0; k < SaveLayout.SlotCount; k++)
            {
                int id = u.Slots[k];
                if (id == 0) continue;
                parts.Add(id.ToString());
            }
            return "[" + string.Join(",", parts) + "]";
        }

        /// <summary>
        /// 隐藏技标志的紧凑文本（旧 <c>print_hidden</c> 格式）：无隐藏技→空串；全 0→<c>" 全解锁"</c>；
        /// 否则 <c>" "</c> + 从首个非 0 起的数字串。
        /// </summary>
        public static string HiddenText(byte[] hiddenBits)
        {
            if (hiddenBits == null || hiddenBits.Length <= 0) return string.Empty;
            int first = -1;
            for (int i = 0; i < hiddenBits.Length; i++)
            {
                if (hiddenBits[i] != 0) { first = i; break; }
            }
            if (first < 0) return " 全解锁";

            var sb = new System.Text.StringBuilder();
            sb.Append(' ');
            for (int i = first; i < hiddenBits.Length; i++) sb.Append(hiddenBits[i].ToString());
            return sb.ToString();
        }

        // ------------------------------------------------------------------ ACT 记录

        /// <summary>旧 <c>act_print_record</c>：固定 2 行（明细行 + 槽行）。</summary>
        public static void PrintActRecord(ShAct a, int i, ShGoods goods)
        {
            int type = a.Get(i, ActFields.Type, 2);
            string line = "  [" + i + "] 类型 " + CliText.LeftU(type, 4) +
                          "(" + CliIo.PadBytes(NamesData.CharName(type), 6) + ")" +
                          " 队别 " + a.Get(i, ActFields.Team, 1) +
                          "  坐标 (" + a.Get(i, ActFields.X, 2) + "," + a.Get(i, ActFields.Y, 2) + ")" +
                          "  等级 " + CliText.LeftU(a.Get(i, ActFields.Level, 2), 2) +
                          "  动作 " + a.Get(i, ActFields.Action, 1) +
                          "  标志 " + a.Get(i, ActFields.Flag, 1);
            CliOut.Line(line);

            var sb = new System.Text.StringBuilder();
            sb.Append("        槽:");
            for (int k = 0; k < ActFields.SlotN; k++)
            {
                int id = a.Get(i, ActFields.SlotOff(k), 2);
                if (id > 0) sb.Append(' ').Append(id).Append(':').Append(ItemName(goods, id));
                else sb.Append(" -");
            }
            CliOut.Line(sb.ToString());
        }

        /// <summary>道具名：运行期从 GOODS.DAB 解 Big5；数据不可用时退化成空串（旧实现有编译期表，见 D-T2）。</summary>
        public static string ItemName(ShGoods goods, int id)
        {
            return goods == null ? string.Empty : goods.ItemName(id);
        }

        // ------------------------------------------------------------------ 备份路径显示

        /// <summary>
        /// 旧 <c>split_dir</c>：取最后一个 <c>\</c> 或 <c>/</c> 之前的目录；没有分隔符返回 <c>"."</c>。
        /// </summary>
        public static string SplitDir(string path)
        {
            if (string.IsNullOrEmpty(path)) return ".";
            int last = -1;
            for (int i = 0; i < path.Length; i++)
            {
                if (path[i] == '\\' || path[i] == '/') last = i;
            }
            if (last < 0) return ".";
            int len = last;
            if (len == 0) len = 1;   // 根目录 "C:\" 情形
            return path.Substring(0, len);
        }

        /// <summary>
        /// 存档备份的显示路径：旧实现打印的是「输入路径的目录 + \backup_save\ + 备份文件名」，
        /// 而 <see cref="FileIo.MakeSaveBackup"/> 返回绝对路径。这里按旧口径重建，便于肉眼对拍。
        /// </summary>
        public static string DisplaySaveBackup(string inputPath, string backupFullPath)
        {
            string file = Path.GetFileName(backupFullPath ?? string.Empty);
            return SplitDir(inputPath) + "\\" + FileIo.SaveBackupDirName + "\\" + file;
        }

        /// <summary>本体数据备份的显示路径（同目录 <c>.bak</c>）：旧 <c>mapfile.c</c>/<c>goodsfile.c</c> 的口径。</summary>
        public static string DisplaySiblingBackup(string inputPath, string backupFullPath)
        {
            string file = Path.GetFileName(backupFullPath ?? string.Empty);
            return SplitDir(inputPath) + "\\" + file;
        }
    }
}
