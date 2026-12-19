using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.Tests
{
    /// <summary>
    /// logic-skills.txt v1 数据层测试：解析、字段范围、旧基础字段保留、
    /// 注释/未知行保留、形状去重与 64 上限、定义数上限、保存备份/重读。
    /// </summary>
    public sealed class SkillOverlayDocumentTests : ITestSuite
    {
        public string Name { get { return "skilloverlay"; } }

        public void Run(TestRunner t)
        {
            ParseAndRoundTrip(t);
            StageEffects(t);
            RemapEffectReferences(t);
            FieldValidation(t);
            Limits(t);
            SnapshotAndReplace(t);
            ShimSettings(t);
            SaveWithBackup(t);
        }

        private static void ParseAndRoundTrip(TestRunner t)
        {
            t.Section("parse");
            string[] lines =
            {
                SkillOverlayDocument.GeneratedHeader,
                "# old comment",
                "; semicolon comment",
                "skill 1 1 action=4 effect=61 width=2 category=0x2 mp=0x10 power=-20 hit=+5 crit=100 range=3 # inline",
                "seg 1 1 0 frame=5 mult=10 dir=0 fx=12",
                "seg 1 1 1 frame=6 effect=61 ; alias + inline",
                "seg 1 1 2 mult=20 fx=39",
                "shape 1 1 0 0",
                "shape 1 1 1 0",
                "shape 1 1 1 0",
                "shape 1 1 2 0",
                "skill 2 3 action=1",
                "skill 2 3 effect=5",
                "seg 0 0 4 fx=7",
                "futurecmd 1 2 3"
            };
            string text = string.Join("\r\n", lines) + "\r\n";
            SkillOverlayDocument doc = SkillOverlayDocument.Parse(text);

            t.EqInt(3, doc.NonEmptyDefinitionCount, "解析：3 个非空技能定义");
            t.EqInt(5, doc.PreservedLines.Count, "解析：独立注释、行尾注释和未知行都被保留");
            t.Check(doc.PreservedLines[0].IndexOf("old comment", StringComparison.Ordinal) >= 0,
                "解析：行首 # 注释保留");
            t.Check(doc.PreservedLines[2].IndexOf("# inline", StringComparison.Ordinal) >= 0 &&
                    doc.PreservedLines[3].IndexOf("; alias + inline", StringComparison.Ordinal) >= 0,
                "解析：已知语法行的行尾注释被保存为保留行");
            t.Check(doc.Warnings.Count >= 1 && doc.Warnings[0].IndexOf("未知命令", StringComparison.Ordinal) >= 0,
                "解析：未知命令有警告且不抛异常");

            SkillOverlayDefinition d = doc.Find(1, 1);
            t.Check(d != null, "解析：合并得到 class 1 / skill 1 定义");
            if (d == null) return;
            t.EqInt(4, V(d.Action), "解析：action=4");
            t.EqInt(61, V(d.Effect), "解析：effect=61");
            t.EqInt(2, V(d.Width), "解析：width=2");
            t.EqInt(2, V(d.Category), "解析：category 十六进制 0x2");
            t.EqInt(16, V(d.Mp), "解析：mp 十六进制 0x10");
            t.EqInt(-20, V(d.Power), "解析：power=-20");
            t.EqInt(5, V(d.Hit), "解析：hit=+5");
            t.EqInt(100, V(d.Crit), "解析：crit=100");
            t.EqInt(3, V(d.Range), "解析：range=3");
            t.EqInt(5, V(d.Segments[0].Frame), "解析：seg0 frame=5");
            t.EqInt(10, V(d.Segments[0].Mult), "解析：seg0 mult=10");
            t.EqInt(0, V(d.Segments[0].Dir), "解析：seg0 dir=0");
            t.EqInt(12, V(d.Segments[0].Fx), "解析：seg0 fx=12");
            t.EqInt(61, V(d.Segments[1].Fx), "解析：seg1 effect 别名映射到 fx");
            t.EqInt(20, V(d.Segments[2].Mult), "解析：seg2 mult");
            t.EqInt(39, V(d.Segments[2].Fx), "解析：seg2 fx");
            t.EqInt(3, d.ShapeCells.Count, "解析：形状重复格被去重");
            t.Check(d.ContainsShape(0, 0) && d.ContainsShape(1, 0) && d.ContainsShape(2, 0),
                "解析：形状顺序/内容正确");

            SkillOverlayDefinition d23 = doc.Find(2, 3);
            t.Check(d23 != null, "解析：重复出现的 skill 行合并到同一定义");
            if (d23 != null)
            {
                t.EqInt(1, V(d23.Action), "解析：skill 2/3 action=1");
                t.EqInt(5, V(d23.Effect), "解析：skill 2/3 effect=5");
            }

            SkillOverlayDefinition d00 = doc.Find(0, 0);
            t.Check(d00 != null && d00.Segments[4].Fx == 7,
                "解析：只有 seg 行也能建立定义");
            t.Check(d.HasBaseOverrides && d.GetBaseFieldNames().Contains("seg0.frame"),
                "解析：旧基础字段和段 frame/mult/dir 被标记/保留");
            t.Check(!doc.Find(0, 0).HasBaseOverrides,
                "解析：仅 fx 的段不误报为基础字段覆盖");

            string normalized = doc.ToText();
            t.Check(normalized.StartsWith(SkillOverlayDocument.GeneratedHeader + "\r\n", StringComparison.Ordinal),
                "写出：首行为固定版本注释");
            t.Check(normalized.IndexOf("# old comment", StringComparison.Ordinal) >= 0 &&
                    normalized.IndexOf("; semicolon comment", StringComparison.Ordinal) >= 0 &&
                    normalized.IndexOf("futurecmd 1 2 3", StringComparison.Ordinal) >= 0,
                "写出：注释与未知行原样保留");
            t.Check(normalized.IndexOf("action=4", StringComparison.Ordinal) >= 0 &&
                    normalized.IndexOf("range=3", StringComparison.Ordinal) >= 0 &&
                    normalized.IndexOf("frame=5", StringComparison.Ordinal) >= 0 &&
                    normalized.IndexOf("dir=0", StringComparison.Ordinal) >= 0 &&
                    normalized.IndexOf("fx=61", StringComparison.Ordinal) >= 0,
                "写出：完整保留基础字段与段覆盖");
            t.Check(normalized.IndexOf("shape 1 1 0 0", StringComparison.Ordinal) >= 0 &&
                    normalized.IndexOf("shape 1 1 2 0", StringComparison.Ordinal) >= 0,
                "写出：形状行保留");

            SkillOverlayDocument again = SkillOverlayDocument.Parse(normalized);
            SkillOverlayDefinition a = again.Find(1, 1);
            t.Check(a != null, "重读：定义仍可解析");
            if (a != null)
            {
                t.EqInt(4, V(a.Action), "重读：action 保持");
                t.EqInt(61, V(a.Effect), "重读：effect 保持");
                t.EqInt(-20, V(a.Power), "重读：power 保持");
                t.EqInt(5, V(a.Segments[0].Frame), "重读：seg frame 保持");
                t.EqInt(0, V(a.Segments[0].Dir), "重读：seg dir 保持");
                t.EqInt(61, V(a.Segments[1].Fx), "重读：seg fx 保持");
                t.EqInt(3, a.ShapeCells.Count, "重读：形状数保持");
            }
            t.EqInt(3, again.NonEmptyDefinitionCount, "重读：定义数保持");
            t.EqInt(5, again.PreservedLines.Count, "重读：保留行数保持");

            string twice = again.ToText();
            int firstHeader = twice.IndexOf(SkillOverlayDocument.GeneratedHeader, StringComparison.Ordinal);
            t.Check(firstHeader == 0 && firstHeader == twice.LastIndexOf(SkillOverlayDocument.GeneratedHeader, StringComparison.Ordinal),
                "写读循环：版本注释不会重复累积");
        }

        private static void RemapEffectReferences(TestRunner t)
        {
            t.Section("remap");
            SkillOverlayDocument doc = SkillOverlayDocument.Parse(
                "skill 1 1 effect=61 fx2=61 fx3=62\r\n" +
                "seg 1 1 0 frame=5 fx=62\r\n" +
                "seg 1 1 1 fx=0\r\n" +
                "skill 2 3 effect=63\r\n" +
                "seg 0 0 4 fx=7\r\n");
            var map = new Dictionary<int, int> { { 61, 0 }, { 62, 61 }, { 63, 62 } };
            int cleared;
            int changed = doc.RemapEffectReferences(delegate(int oldId)
            {
                int newId;
                return map.TryGetValue(oldId, out newId) ? newId : oldId;
            }, out cleared);

            t.EqInt(5, changed, "特效引用映射：5 个字段变化");
            t.EqInt(2, cleared, "特效引用映射：2 个指向已删除特效的字段被清除");
            SkillOverlayDefinition d1 = doc.Find(1, 1);
            SkillOverlayDefinition d2 = doc.Find(2, 3);
            t.Check(d1 != null && d1.Effect == null, "特效引用映射：整招 effect=61 清除为继承");
            t.Check(d1 != null && d1.Stage1Effect == null, "特效引用映射：阶段 1 fx2=61 清除为继承");
            t.Check(d1 != null && d1.Stage2Effect == 61, "特效引用映射：阶段 2 fx3=62 改成 61");
            t.Check(d1 != null && d1.Segments[0].Fx == 61, "特效引用映射：段 0 fx=62 改成 61");
            t.Check(d1 != null && d1.Segments[1].Fx == 0, "特效引用映射：显式 fx=0 保持不变");
            t.Check(d2 != null && d2.Effect == 62, "特效引用映射：整招 effect=63 改成 62");
            SkillOverlayDefinition d0 = doc.Find(0, 0);
            t.Check(d0 != null && d0.Segments[4].Fx == 7, "特效引用映射：未在映射里的原版特效号保持不变");
        }

        private static void FieldValidation(TestRunner t)
        {
            t.Section("bounds");
            SkillOverlayDocument doc = SkillOverlayDocument.Parse(
                "skill 1 1 action=32 width=2 category=12 mp=65536 power=1001 hit=-101 crit=101 range=128\r\n" +
                "seg 1 1 0 frame=1024 mult=1001 dir=4 fx=256\r\n" +
                "shape 1 1 128 0\r\n");
            SkillOverlayDefinition d = doc.Find(1, 1);
            t.Check(d != null, "边界：越界字段不会阻止定义读取");
            if (d != null)
            {
                t.Check(!d.Action.HasValue, "边界：action=32 被拒绝");
                t.EqInt(2, V(d.Width), "边界：合法 width 仍生效");
                t.Check(!d.Category.HasValue && !d.Mp.HasValue && !d.Power.HasValue &&
                        !d.Hit.HasValue && !d.Crit.HasValue && !d.Range.HasValue,
                    "边界：越界基础字段逐个拒绝");
                t.Check(!d.Segments[0].Frame.HasValue && !d.Segments[0].Mult.HasValue &&
                        !d.Segments[0].Dir.HasValue && !d.Segments[0].Fx.HasValue,
                    "边界：越界段字段全部拒绝");
                t.EqInt(0, d.ShapeCells.Count, "边界：越界形状坐标被拒绝");
            }
            t.Check(doc.Warnings.Count >= 2, "边界：越界字段产生警告");
            t.Check(doc.PreservedLines.Count == 1 &&
                    doc.PreservedLines[0].StartsWith("shape ", StringComparison.Ordinal),
                "边界：坐标非法的 shape 行原样保留");
        }

        private static void StageEffects(TestRunner t)
        {
            t.Section("stage");
            SkillOverlayDocument doc = SkillOverlayDocument.Parse(
                "skill 1 1 effect2=61 effect3=39\r\n" +
                "skill 2 2 fx2=0 fx3=255\r\n");
            SkillOverlayDefinition d = doc.Find(1, 1);
            t.Check(d != null, "阶段：定义可解析");
            if (d != null)
            {
                t.EqInt(61, V(d.Stage1Effect), "阶段：effect2 别名映射到阶段 1");
                t.EqInt(39, V(d.Stage2Effect), "阶段：effect3 别名映射到阶段 2");
                t.Check(d.HasOverrides, "阶段：阶段字段算有效覆盖");
                t.Check(!d.HasBaseOverrides, "阶段：阶段字段不算旧文件基础字段");
                t.Check(!d.GetBaseFieldNames().Contains("fx2") && !d.GetBaseFieldNames().Contains("fx3"),
                    "阶段：阶段字段不进入旧基础字段提示");
            }
            SkillOverlayDefinition d2 = doc.Find(2, 2);
            t.Check(d2 != null && d2.Stage1Effect == 0 && d2.Stage2Effect == 255,
                "阶段：0 与 255 边界可解析");
            t.EqInt(2, doc.NonEmptyDefinitionCount, "阶段：两个阶段定义计入非空定义");

            string text = doc.ToText();
            t.Check(text.IndexOf("fx2=61", StringComparison.Ordinal) >= 0 &&
                    text.IndexOf("fx3=39", StringComparison.Ordinal) >= 0,
                "阶段：写出使用规范键名 fx2/fx3");
            SkillOverlayDocument again = SkillOverlayDocument.Parse(text);
            SkillOverlayDefinition a = again.Find(1, 1);
            t.Check(a != null && a.Stage1Effect == 61 && a.Stage2Effect == 39,
                "阶段：写读后阶段字段保持");

            SkillOverlayDocument baseline = doc.Clone();
            if (d != null)
            {
                d.Stage1Effect = 5;
                t.Check(!d.DataEquals(baseline.Find(1, 1)), "阶段：DataEquals 识别阶段字段差异");
                d.Stage1Effect = 61;
                t.Check(d.DataEquals(baseline.Find(1, 1)), "阶段：恢复后 DataEquals 一致");
            }
            SkillOverlayDefinition copy = baseline.Find(1, 1).Clone();
            copy.Stage2Effect = 0;
            t.Check(baseline.Find(1, 1).Stage2Effect == 39, "阶段：Clone 保留阶段字段且为深拷贝");

            SkillOverlayDocument invalid = SkillOverlayDocument.Parse(
                "skill 1 1 fx2=256 fx3=-1\r\n");
            SkillOverlayDefinition bad = invalid.Find(1, 1);
            t.Check(bad != null && !bad.Stage1Effect.HasValue && !bad.Stage2Effect.HasValue,
                "阶段：越界阶段特效被拒绝");
            t.Check(invalid.Warnings.Count >= 2, "阶段：越界阶段特效产生警告");
        }

        private static void Limits(TestRunner t)
        {
            t.Section("limits");
            SkillOverlayDocument doc = SkillOverlayDocument.Parse("skill 0 0\r\n");
            SkillOverlayDefinition d = doc.GetOrCreate(0, 0);
            for (int i = 0; i < SkillOverlayDocument.MaxShapeCells; i++)
                d.AddShape(i % 16, i / 16);
            t.EqInt(SkillOverlayDocument.MaxShapeCells, d.ShapeCells.Count, "上限：可加入 64 个形状格");
            t.Check(!d.AddShape(120, 120), "上限：第 65 个形状格被拒绝");
            t.Check(d.AddShape(0, 0), "上限：重复格返回成功（幂等）");
            t.EqInt(SkillOverlayDocument.MaxShapeCells, d.ShapeCells.Count, "上限：重复格不增加数量");
            t.Check(!d.AddShape(200, 0), "上限：坐标越界被拒绝");

            SkillOverlayDocument defs = SkillOverlayDocument.Parse(string.Empty);
            bool threw = false;
            try
            {
                for (int i = 0; i < SkillOverlayDocument.MaxDefinitions; i++)
                    defs.GetOrCreate(0, i).Action = 1;
                defs.GetOrCreate(0, 99);
            }
            catch (InvalidOperationException)
            {
                threw = true;
            }
            t.Check(threw, "上限：第 9 个非空定义被拒绝");
            t.EqInt(SkillOverlayDocument.MaxDefinitions, defs.NonEmptyDefinitionCount,
                "上限：8 个定义仍保留");

            SkillOverlayDocument tooMany = SkillOverlayDocument.Parse(ManyDefinitions(9));
            bool saveThrew = false;
            try { tooMany.ToText(); }
            catch (InvalidOperationException) { saveThrew = true; }
            t.Check(saveThrew, "上限：解析到 9 个定义时写出被拒绝");
            t.Check(tooMany.Warnings.Count > 0, "上限：解析到 9 个定义时给出警告");
        }

        private static string ManyDefinitions(int n)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < n; i++) sb.Append("skill 0 ").Append(i).Append(" action=1\r\n");
            return sb.ToString();
        }

        private static int V(int? value)
        {
            return value ?? int.MinValue;
        }

        private static void SnapshotAndReplace(TestRunner t)
        {
            t.Section("snapshot");
            SkillOverlayDocument doc = SkillOverlayDocument.Parse(
                "skill 1 1 action=4\r\nshape 1 1 0 0\r\nskill 2 2 effect=61\r\n");
            SkillOverlayDocument baseline = doc.Clone();
            SkillOverlayDefinition d = doc.Find(1, 1);
            d.Action = 5;
            d.ShapeCells.Clear();
            t.Check(!d.DataEquals(baseline.Find(1, 1)), "快照：修改后 DataEquals 识别差异");

            doc.GetOrCreate(3, 3).Action = 1;
            t.EqInt(3, doc.NonEmptyDefinitionCount, "快照：临时新增定义后计数增加");

            doc.ReplaceDefinitionFrom(baseline, 1, 1);
            t.Check(doc.Find(1, 1).DataEquals(baseline.Find(1, 1)),
                "快照：ReplaceDefinitionFrom 恢复已有技能的原字段与形状");
            doc.ReplaceDefinitionFrom(baseline, 3, 3);
            t.Check(doc.Find(3, 3) == null, "快照：ReplaceDefinitionFrom 删除基线不存在的定义");

            SkillOverlayDefinition clone = baseline.Find(1, 1).Clone();
            clone.Action = 9;
            t.Check(baseline.Find(1, 1).Action != 9, "快照：Clone 为深拷贝，修改克隆不影响原定义");
            t.Check(doc.Find(2, 2) != null && doc.Find(2, 2).Effect == 61,
                "快照：替换单个技能不影响其它定义");
        }

        private static void ShimSettings(TestRunner t)
        {
            t.Section("shim");
            string work = TestPaths.FreshWorkDir("skilloverlay-shim");
            string path = Path.Combine(work, "shim.ini");
            File.WriteAllText(path,
                "[other]\r\nlogic=0\r\nlogic_skills=0\r\n\r\n[shim]\r\n" +
                "; comment\r\nlogic=1\r\nlogic_skills=on\r\n",
                new UTF8Encoding(true));
            ShimLogicSettings on = ShimConfig.ReadLogicSettings(path);
            t.Check(on.FileExists && on.LogicEnabled && on.LogicSkillsEnabled,
                "shim：logic=1 / logic_skills=on 判为启用");
            t.EqStr("1", on.LogicValue, "shim：保留 logic 原始值");
            t.EqStr("on", on.LogicSkillsValue, "shim：保留 logic_skills 原始值");

            File.WriteAllText(path, "[shim]\r\nlogic=0\r\nlogic_skills=off\r\n");
            ShimLogicSettings off = ShimConfig.ReadLogicSettings(path);
            t.Check(off.FileExists && !off.LogicEnabled && !off.LogicSkillsEnabled,
                "shim：logic=0 / logic_skills=off 判为关闭");

            File.WriteAllText(path, "[shim]\r\nlogic=on\r\nlogic_skills=false\r\n");
            ShimLogicSettings odd = ShimConfig.ReadLogicSettings(path);
            t.Check(!odd.LogicEnabled && !odd.LogicSkillsEnabled,
                "shim：logic=on 不是 shim 认的 1（logic 需首字符 1）；logic_skills=false 关闭");

            ShimLogicSettings missing = ShimConfig.ReadLogicSettings(Path.Combine(work, "missing.ini"));
            t.Check(!missing.FileExists && !missing.LogicEnabled && !missing.LogicSkillsEnabled,
                "shim：文件不存在时全部关闭");
        }

        private static void SaveWithBackup(TestRunner t)
        {
            t.Section("save");
            string work = TestPaths.FreshWorkDir("skilloverlay");
            string path = Path.Combine(work, "logic-skills.txt");
            string original = "# user comment\r\nskill 1 1 action=2 width=3\r\n";
            byte[] before = new UTF8Encoding(false).GetBytes(original);
            File.WriteAllBytes(path, before);

            SkillOverlayDocument doc = SkillOverlayDocument.Load(path);
            string backup = doc.Save(path);
            t.Check(!string.IsNullOrEmpty(backup) && File.Exists(backup), "保存：已有文件时生成备份");
            t.EqBytes(before, File.ReadAllBytes(backup), "保存：备份逐字节等于旧文件");
            byte[] after = File.ReadAllBytes(path);
            t.Check(after.Length > 0 && after[0] == (byte)'#', "保存：写出的文件无 BOM 且以版本注释开头");

            SkillOverlayDocument reloaded = SkillOverlayDocument.Load(path);
            SkillOverlayDefinition d = reloaded.Find(1, 1);
            t.Check(d != null && d.Action == 2 && d.Width == 3,
                "保存：重新载入后字段保持");
            t.Check(reloaded.PreservedLines.Count == 1 &&
                    reloaded.PreservedLines[0].IndexOf("user comment", StringComparison.Ordinal) >= 0,
                "保存：原有注释保留");

            string newPath = Path.Combine(work, "new-logic-skills.txt");
            string missingBackup = doc.Save(newPath);
            t.Check(missingBackup == null, "保存：新建文件不产生备份");
            t.Check(File.Exists(newPath), "保存：新文件成功创建");
            t.EqStr(SkillOverlayDocument.GeneratedHeader,
                File.ReadAllLines(newPath)[0], "保存：新文件首行为版本注释");
        }
    }
}
