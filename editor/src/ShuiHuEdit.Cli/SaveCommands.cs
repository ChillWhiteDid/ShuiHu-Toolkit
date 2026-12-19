using System;
using System.Collections.Generic;
using System.IO;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.Cli
{
    /// <summary>
    /// 存档类命令（<c>-list</c>/<c>-m</c>/<c>-verify</c>/<c>-money</c>/<c>-set</c>/<c>-items</c>/
    /// <c>-tree</c>/<c>-slot</c>/<c>-cache</c>/<c>-unlock-hidden</c>）以及存档写盘的 <c>commit()</c>。
    ///
    /// <para>行为细节见各方法注释；每个「怪行为」都在注释里标明了原因，便于日后核对。</para>
    /// </summary>
    public static class SaveCommands
    {
        // ================================================================== 入口

        /// <summary>存档命令统一入口：扫描 path/-m/-y → 读存档 → 分派（顺序与 <c>cli.c:737</c> 一致）。</summary>
        public static int Run(string[] a)
        {
            int argc = CliArgs.Argc(a);
            string cmd = CliArgs.Arg(a, 1);

            // B 类扫描器：-list 空操作、-m/-y 任意位置、path 只取第一个非 '-' 参数。
            string path = null;
            bool doMeta = false;
            bool doYes = false;
            for (int i = 2; i < argc; i++)
            {
                string arg = CliArgs.Arg(a, i);
                if (arg == null) continue;
                if (arg == "-list") { /* 由 cmd 决定 */ }
                else if (arg == "-m") doMeta = true;
                else if (arg == "-y") doYes = true;
                else if ((arg.Length == 0 || arg[0] != '-') && path == null) path = arg;
            }
            if (path == null) { Formatters.PrintUsage(); return 2; }

            ShSave s;
            int rc = ShSave.Load(path, out s);
            if (rc != 0) { PrintLoadError(path, rc); return 1; }

            // 移动折算 / 道具名 / 隐藏技条数需要本体数据；找不到时按「数据不可用」降级（不报错）。
            ShHuman human = null;
            ShGoods goods = null;
            LoadDataFiles(path, out human, out goods);
            WireMoveLookups(human, goods);

            if (cmd == "-list" || cmd == "-m") return CmdList(s, path, cmd, doMeta, human);
            if (cmd == "-verify") return CmdVerify(s, path, human);
            if (cmd == "-money") return CmdMoney(a, argc, s, path, doYes);
            if (cmd == "-set") return CmdSet(a, argc, s, path, doYes);
            if (cmd == "-items") return CmdItems(a, argc, s, goods);
            if (cmd == "-tree") return CmdTree(a, argc, s, human);
            if (cmd == "-slot") return CmdSlot(a, argc, s, path, goods, doYes);
            if (cmd == "-cache") return CmdCache(a, argc, s, path, doYes);
            if (cmd == "-unlock-hidden") return CmdUnlockHidden(a, argc, s, human, path, doYes);

            CliOut.Line("未知命令: " + cmd);
            Formatters.PrintUsage();
            return 2;
        }

        // ================================================================== 公共

        /// <summary>读入存档失败时的诊断输出（<c>cli.c:746</c>–762）。</summary>
        public static void PrintLoadError(string path, int rc)
        {
            CliOut.Line("解析失败: " + path);
            switch (rc)
            {
                case SaveErr.Open:
                    CliOut.Line("  原因: 打不开文件。请确认文件名与路径（当前目录下是否有这个 .sav）。");
                    CliOut.Line("  提示: 先执行 DIR *.SAV 看看当前目录里有哪些存档。");
                    break;
                case SaveErr.Empty:
                    CliOut.Line("  原因: 文件长度为 0。");
                    break;
                case SaveErr.NoMem:
                    CliOut.Line("  原因: 内存不足。");
                    break;
                case SaveErr.Read:
                    CliOut.Line("  原因: 读取失败（文件损坏或被占用）。");
                    break;
                case SaveErr.NotSave:
                    CliOut.Line("  原因: 能打开，但开头不是 GAM —— 这不是本游戏的存档文件。");
                    break;
                default:
                    CliOut.Line("  原因: 未知错误 (rc=" + rc + ")。");
                    break;
            }
        }

        /// <summary>按存档路径定位并读入 HUMAN.HUM / GOODS.DAB（找到才算；失败当作不可用）。</summary>
        private static void LoadDataFiles(string savePath, out ShHuman human, out ShGoods goods)
        {
            human = null;
            goods = null;

            string hp = ShHuman.Locate(savePath);
            if (hp != null)
            {
                ShHuman h;
                if (ShHuman.Load(hp, out h) == 0) human = h;
            }

            string gp = ShGoods.Locate(savePath);
            if (gp != null)
            {
                ShGoods g;
                if (ShGoods.Load(gp, out g) == 0) goods = g;
            }
        }

        /// <summary>
        /// 接线「移动 = 职业基础 + 加成 + Σ装备」用的两个查询回调（<see cref="ShSave.ClassBaseMoveLookup"/> 等）。
        /// 数据不可用时置 null → Core 按 0 计（等价旧 CLI 的降级：拿不到职业表就当基础 0）。
        /// </summary>
        private static void WireMoveLookups(ShHuman human, ShGoods goods)
        {
            int count = human == null ? 0 : human.Count;
            ShSave.ClassBaseMoveLookup = (human == null)
                ? (Func<int, int>)null
                : (id => (id >= 0 && id < count) ? human.Move(id) : 0);
            ShSave.ItemMoveLookup = (goods == null) ? (Func<int, int>)null : (id => goods.ItemMove(id));
        }

        /// <summary>按 HUMAN 隐藏技顺序读取某单位的标志；读不到时返回 null。</summary>
        private static byte[] HiddenBitsOf(ShSave s, int idx, ShHuman human)
        {
            if (human == null) return null;
            byte[] bits;
            return s.TryGetHiddenSkillFlags(idx, human, out bits) ? bits : null;
        }

        // ================================================================== -list / -m

        private static int CmdList(ShSave s, string path, string cmd, bool doMeta, ShHuman human)
        {
            int playable = 0;
            for (int i = 0; i < s.Count; i++) if (s.Units[i].IsPlayable) playable++;

            Formatters.PrintListHeader(s, path, playable);
            if (cmd != "-list") return 0;

            Formatters.PrintTableHead();
            for (int i = 0; i < s.Count; i++)
            {
                if (!s.Units[i].IsPlayable) continue;
                Formatters.PrintUnit(s.Units[i], HiddenBitsOf(s, i, human));
            }

            // 同一 type id 多条记录时提示一次（只对可编辑 id；<c>cli.c:778</c>–802）。
            for (int ia = 0; ia < s.Count; ia++)
            {
                ShUnit ua = s.Units[ia];
                if (!ua.IsPlayable) continue;
                int n = 0;
                for (int ib = 0; ib < s.Count; ib++) if (s.Units[ib].Id == ua.Id) n++;
                if (n <= 1) continue;

                bool first = true;
                for (int c = 0; c < ia; c++)
                {
                    if (s.Units[c].Id == ua.Id) { first = false; break; }
                }
                if (!first) continue;

                CliOut.Blank();
                CliOut.Line("  [注意] type id " + ua.Id + "（" + ua.Name + "）在存档里有 " + n + " 条记录，");
                CliOut.Line("上面的表会重复列出；用 -tree " + ua.Id + " 可逐条查看差异。");
            }

            if (doMeta)
            {
                CliOut.Blank();
                CliOut.Line("  -- 其他单位（NPC/杂兵）--");
                for (int i = 0; i < s.Count; i++)
                {
                    if (s.Units[i].IsPlayable) continue;
                    Formatters.PrintUnit(s.Units[i], HiddenBitsOf(s, i, human));
                }
            }
            return 0;
        }

        // ================================================================== -verify

        private static int CmdVerify(ShSave s, string path, ShHuman human)
        {
            Formatters.PrintVerifyHeader(s, path);
            for (int i = 0; i < s.Count; i++)
            {
                if (!s.Units[i].IsPlayable) continue;
                Formatters.PrintUnit(s.Units[i], HiddenBitsOf(s, i, human));
            }
            CliOut.Line("结论   : 结构完整（锚点与类型 id 均可解析）");
            return 0;
        }

        // ================================================================== -money

        private static int CmdMoney(string[] a, int argc, ShSave s, string path, bool doYes)
        {
            if (argc < 4) { Formatters.PrintUsage(); return 2; }
            uint v = CliArgs.Strtoul(CliArgs.Arg(a, 3));

            CliOut.Line("[计划] 金钱 " + s.Money + " → " + v);
            if (!doYes)
            {
                CliOut.Line("[干跑] 未加 -y，未改动任何文件。");
                return 0;
            }

            s.SetMoney(v);
            return Commit(s, path) == 0 ? 0 : 1;
        }

        // ================================================================== -set

        private static int CmdSet(string[] a, int argc, ShSave s, string path, bool doYes)
        {
            if (argc < 6) { Formatters.PrintUsage(); return 2; }

            int id = CliArgs.Atoi(CliArgs.Arg(a, 3));
            ShField f;
            if (!SaveFields.TryParseCliName(CliArgs.Arg(a, 4), out f))
            {
                CliOut.Line("未知字段: " + CliArgs.Arg(a, 4));
                return 2;
            }
            uint v = CliArgs.Strtoul(CliArgs.Arg(a, 5));

            int idx = s.FindUnit(id);
            if (idx < 0)
            {
                CliOut.Line("存档里没有类型 id = " + id + " 的角色（" + NamesData.CharName(id) + "）");
                return 1;
            }

            ShUnit u = s.Units[idx];
            CliOut.Line("[计划] " + u.Name + "(id " + id + ") " + SaveFields.Label(f) + ": " +
                        u[f] + " → " + v + "  (上限 " + SaveFields.Max(f) + ")");

            // 旧行为：计划行用 strtoul 的完整值，落盘用 (uint16_t) 截断值。
            // 移动力：Core 用 human/goods 两个回调精确折算 rel+36 / rel+76。
            // 数据文件缺失时回调为 null → Core 按「基础 0、装备 0」计（旧实现用构建期内嵌表，从不读 HUMAN.HUM / GOODS.DAB）。
            int rc = s.SetField(idx, f, (int)(ushort)v);
            if (rc != 0)
            {
                CliOut.Line("[拒绝] " + (rc == -2 ? "超出允许范围" : (rc == -3 ? "会破坏 当前≤上限" : "参数非法")));
                return 1;
            }

            if (f == ShField.Move)
            {
                CliOut.Line("[提示] 移动是每回合重算的派生值（职业基础+加成+装备）；");
                CliOut.Line("       已把差值折算进 rel+36，并同步写剩余移动力 rel+76，");
                CliOut.Line("       面板与棋盘都立即生效（否则棋盘要等下一回合）。");
            }

            if (!doYes)
            {
                CliOut.Line("[干跑] 未加 -y，未改动任何文件。");
                return 0;
            }
            return Commit(s, path) == 0 ? 0 : 1;
        }

        // ================================================================== -items

        private static int CmdItems(string[] a, int argc, ShSave s, ShGoods goods)
        {
            if (argc < 4) { Formatters.PrintUsage(); return 2; }
            int id = CliArgs.Atoi(CliArgs.Arg(a, 3));

            int idx = s.FindUnit(id);
            if (idx < 0)
            {
                CliOut.Line("存档里没有类型 id = " + id + " 的角色（" + NamesData.CharName(id) + "）");
                return 1;
            }

            ShUnit u = s.Units[idx];
            CliOut.Line(u.Name + "(id " + id + ") 的 7 个槽：");
            for (int k = 0; k < SaveLayout.SlotCount; k++)
            {
                int want = ShGoods.SlotKind(k);
                CliOut.Write("  槽" + k + " " + CliIo.PadBytes(ShGoods.KindLabel(want), 4) + " ");
                int iid = u.Slots[k];
                if (iid == 0)
                {
                    CliOut.Line("(空)");
                    continue;
                }
                CliOut.Write(CliText.RightU(iid, 3) + "  " + Formatters.ItemName(goods, iid));
                // 类别判断需要 GOODS 的 +0 字段；数据不可用时不做判断（旧 CLI 用编译期表，此处按 D-T2 降级）。
                if (goods != null)
                {
                    int actual = ShGoods.Kind(iid);
                    if (actual != want)
                    {
                        CliOut.Write("   [注意] 该道具属于「" + ShGoods.KindLabel(actual) +
                                     "」，本槽期望「" + ShGoods.KindLabel(want) + "」");
                    }
                }
                CliOut.Line("");
            }
            return 0;
        }

        // ================================================================== -tree

        private static int CmdTree(string[] a, int argc, ShSave s, ShHuman human)
        {
            if (argc < 4) { Formatters.PrintUsage(); return 2; }
            int id = CliArgs.Atoi(CliArgs.Arg(a, 3));

            int hits = 0;
            for (int i = 0; i < s.Count; i++)
            {
                if (s.Units[i].Id != id) continue;
                hits++;
                if (hits > 1)
                {
                    // 旧 <c>cli.c:913</c> 写的是 "\r\n===== ..."，经文本模式迭代成 CR CR LF。
                    CliOut.TextMode("\r\n===== 同 id 的第 " + hits + " 条记录（等级 " +
                                    s.Units[i][ShField.Level] + "）=====\r\n");
                }
                // 树文本本身行尾是 \r\n，再经文本模式 → CR CR LF。
                CliOut.TextMode(SkillTree.Build(s.Units[i], human, HiddenBitsOf(s, i, human)));
            }

            if (hits == 0)
            {
                CliOut.Line("存档里没有类型 id = " + id + " 的角色（" + NamesData.CharName(id) + "）");
                return 1;
            }
            return 0;
        }

        // ================================================================== -slot

        private static int CmdSlot(string[] a, int argc, ShSave s, string path, ShGoods goods, bool doYes)
        {
            if (argc < 6) { Formatters.PrintUsage(); return 2; }

            int id = CliArgs.Atoi(CliArgs.Arg(a, 3));
            int slot = CliArgs.Atoi(CliArgs.Arg(a, 4));
            int item = CliArgs.Atoi(CliArgs.Arg(a, 5));

            if (slot < 0 || slot >= SaveLayout.SlotCount)
            {
                CliOut.Line("槽序号应为 0.." + (SaveLayout.SlotCount - 1));
                return 2;
            }
            // 旧实现用编译期内嵌道具数（= 200）；这里用 GOODS 上限常量，数值相同。
            if (item < 0 || item > ShGoods.Max)
            {
                CliOut.Line("道具 id 应为 0.." + ShGoods.Max + "（0=清空）");
                return 2;
            }

            int idx = s.FindUnit(id);
            if (idx < 0)
            {
                CliOut.Line("存档里没有类型 id = " + id + " 的角色（" + NamesData.CharName(id) + "）");
                return 1;
            }

            ShUnit u = s.Units[idx];
            int wantKind = ShGoods.SlotKind(slot);

            // [计划] …: <旧值或(空)>  →  <新值或(清空)>   （箭头两侧各 2 个空格）
            string line = "[计划] " + u.Name + "(id " + id + ") 槽" + slot + " " +
                          ShGoods.KindLabel(wantKind) + ": ";
            int oldItem = u.Slots[slot];
            line += (oldItem == 0) ? "(空)" : (oldItem + " " + Formatters.ItemName(goods, oldItem));
            line += "  →  ";
            line += (item == 0) ? "(清空)" : (item + " " + Formatters.ItemName(goods, item));
            CliOut.Line(line);

            if (item != 0 && goods != null && ShGoods.Kind(item) != wantKind)
            {
                CliOut.Line("[注意] 新道具属于「" + ShGoods.KindLabel(ShGoods.Kind(item)) +
                            "」，本槽期望「" + ShGoods.KindLabel(wantKind) + "」——可以写，但游戏内未必生效。");
            }

            if (s.SetSlot(idx, slot, item) != 0)
            {
                CliOut.Line("[拒绝] 写入失败（槽或下标非法）");
                return 1;
            }

            // 道具换了就按 GOODS 重填 4 个装备缓存（旧行为：干跑也执行并打印）。
            if (item != oldItem)
            {
                int[] offs = SaveLayout.SlotCacheGoodsOffsets;
                if (goods != null)
                {
                    int[] c4 = new int[4];
                    for (int k = 0; k < 4; k++) c4[k] = goods.GetU16(item, offs[k]);
                    s.SlotCacheSet4(idx, slot, c4);
                    CliOut.Line("[缓存] 装备加成已按 GOODS 重填：攻击 +" + c4[0]);
                }
                else
                {
                    s.SlotCacheSet4(idx, slot, new int[] { 0, 0, 0, 0 });
                    CliOut.Line("[警告] 找不到 GOODS.DAB，槽位缓存已清零（可用 -cache 手动设置）");
                }
            }

            if (!doYes)
            {
                CliOut.Line("[干跑] 未加 -y，未改动任何文件。");
                return 0;
            }
            return Commit(s, path) == 0 ? 0 : 1;
        }

        // ================================================================== -cache

        private static int CmdCache(string[] a, int argc, ShSave s, string path, bool doYes)
        {
            if (argc < 7)
            {
                // 旧实现这里是专用用法（不是 usage()）。
                CliOut.Line("用法: -cache <save> <类型id> <槽0-6> <atk|def> <值> [-y]");
                return 2;
            }

            int id = CliArgs.Atoi(CliArgs.Arg(a, 3));
            int slot = CliArgs.Atoi(CliArgs.Arg(a, 4));

            // 注意顺序：先查 atk/def，再查槽号。
            int which;
            string w = CliArgs.Arg(a, 5);
            if (w == "atk") which = SaveLayout.CacheAtk;
            else if (w == "def") which = SaveLayout.CacheDef;
            else
            {
                CliOut.Line("第 5 个参数应为 atk 或 def");
                return 2;
            }

            int v = CliArgs.Atoi(CliArgs.Arg(a, 6));
            if (slot < 0 || slot >= SaveLayout.SlotCount)
            {
                CliOut.Line("槽序号应为 0.." + (SaveLayout.SlotCount - 1));
                return 2;
            }

            int idx = s.FindUnit(id);
            if (idx < 0)
            {
                CliOut.Line("存档里没有类型 id = " + id + " 的角色（" + NamesData.CharName(id) + "）");
                return 1;
            }

            ShUnit u = s.Units[idx];
            int old = s.SlotCacheGet(idx, slot, which);
            CliOut.Write("[计划] " + u.Name + "(id " + id + ") 槽" + slot + " " +
                         (which == SaveLayout.CacheAtk ? "攻击" : "防御") + "缓存: " + old + " → " + v);
            if (u.Slots[slot] == 0)
            {
                CliOut.Write("  [注意] 该槽是空的，缓存不参与面板计算");
            }
            CliOut.Line("");

            if (v < 0 || v > 65535)
            {
                CliOut.Line("[拒绝] 超出范围 0..65535");
                return 1;
            }
            if (s.SlotCacheSet(idx, slot, which, v) != 0)
            {
                CliOut.Line("[拒绝] 写入失败");
                return 1;
            }

            if (!doYes)
            {
                CliOut.Line("[干跑] 未加 -y，未改动任何文件。");
                return 0;
            }
            return Commit(s, path) == 0 ? 0 : 1;
        }

        // ================================================================== -unlock-hidden

        private static int CmdUnlockHidden(string[] a, int argc, ShSave s, ShHuman human, string path, bool doYes)
        {
            if (argc < 4) { Formatters.PrintUsage(); return 2; }
            int id = CliArgs.Atoi(CliArgs.Arg(a, 3));

            int idx = s.FindUnit(id);
            if (idx < 0)
            {
                CliOut.Line("存档里没有类型 id = " + id + " 的角色（" + NamesData.CharName(id) + "）");
                return 1;
            }

            CliOut.Line("[计划] 解锁 " + s.Units[idx].Name + "(id " + id + ") 的隐藏必杀技");

            int cls = s.Units[idx].Id;
            int hidN = (human == null) ? 0 : human.SkillHiddenCount(cls);
            if (hidN <= 0)
            {
                CliOut.Line("[拒绝] 该职业的技能表里没有隐藏技（HUMAN.HUM 记录 " + cls + "）");
                return 1;
            }

            byte[] bits = HiddenBitsOf(s, idx, human);
            bool any = false;
            if (bits != null)
            {
                for (int k = 0; k < bits.Length; k++) { if (bits[k] != 0) { any = true; break; } }
                if (!any)
                {
                    CliOut.Line("[计划] 该角色的隐藏技已经全部领悟，无需解锁。");
                    return 0;
                }
            }

            int n = s.UnlockHidden(idx, human);
            if (n <= 0)
            {
                CliOut.Line("[拒绝] 未找到可清零的技能标志（存档记录与职业技能表不匹配）");
                return 1;
            }
            CliOut.Line("[计划] 从第一个未领悟标志起清零，共 " + n + " 格技能标志（隐藏技 " + hidN + " 段）");

            if (!doYes)
            {
                CliOut.Line("[干跑] 未加 -y，未改动任何文件。");
                return 0;
            }
            return Commit(s, path) == 0 ? 0 : 1;
        }

                // ================================================================== commit()

        /// <summary>
        /// 旧 <c>cli.c:277</c> 的 <c>commit()</c>：备份 → 写入 → 重读校验（锚点数 / 类型 id / 金钱）。
        /// 返回 0 成功、-1 失败；输出文案与旧实现逐字一致。
        /// <para>注意：校验范围**只有**这三项，不校验被改字段的值本身。</para>
        /// </summary>
        public static int Commit(ShSave s, string path)
        {
            string bak;
            try
            {
                bak = FileIo.MakeSaveBackup(path);
            }
            catch (Exception)
            {
                CliOut.Line("[中止] 备份失败 (rc=-1)，未写入任何内容。");
                return -1;
            }
            CliOut.Line("[备份] " + Formatters.DisplaySaveBackup(path, bak));

            // 旧行为：目标只读时 sh_write_file 的 CopyFileA 失败（rc=-5）→ 中止且原文件不变。
            if (CliFs.IsReadOnly(path))
            {
                CliOut.Line("[中止] 写入失败 (rc=-5)，原文件未被改动。");
                return -1;
            }

            try
            {
                FileIo.WriteAtomic(path, s.Data);
            }
            catch (Exception)
            {
                CliOut.Line("[中止] 写入失败 (rc=-1)，原文件未被改动。");
                return -1;
            }

            ShSave chk;
            if (ShSave.Load(path, out chk) != 0)
            {
                CliOut.Line("[警告] 写入成功但重新解析失败，请用备份恢复：" +
                            Formatters.DisplaySaveBackup(path, bak));
                return -1;
            }

            bool ok = true;
            if (chk.Count != s.Count)
            {
                CliOut.Line("[校验失败] 锚点数 " + s.Count + " → " + chk.Count);
                ok = false;
            }
            int n = Math.Min(s.Count, chk.Count);
            for (int i = 0; i < n; i++)
            {
                if (chk.Units[i].Id != s.Units[i].Id)
                {
                    CliOut.Line("[校验失败] 第 " + i + " 个锚点的类型 id " +
                                s.Units[i].Id + " → " + chk.Units[i].Id);
                    ok = false;
                    break;
                }
            }
            if (chk.Money != s.Money)
            {
                CliOut.Line("[校验失败] 金钱 " + s.Money + " → " + chk.Money);
                ok = false;
            }

            if (ok)
            {
                CliOut.Line("[校验] 通过：锚点 " + chk.Count + " 个、类型 id 全部一致、金钱 " + chk.Money);
            }
            return ok ? 0 : -1;
        }
    }
}
