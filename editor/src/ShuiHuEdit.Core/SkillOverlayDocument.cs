using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ShuiHuEdit.Core
{
    /// <summary>技能命中形状的一个相对格（相对目标格）。</summary>
    public struct SkillOverlayShapeCell : IEquatable<SkillOverlayShapeCell>
    {
        private readonly int _dx;
        private readonly int _dy;

        public SkillOverlayShapeCell(int dx, int dy)
        {
            _dx = dx;
            _dy = dy;
        }

        public int Dx { get { return _dx; } }
        public int Dy { get { return _dy; } }

        public bool Equals(SkillOverlayShapeCell other)
        {
            return _dx == other._dx && _dy == other._dy;
        }

        public override bool Equals(object obj)
        {
            return obj is SkillOverlayShapeCell && Equals((SkillOverlayShapeCell)obj);
        }

        public override int GetHashCode()
        {
            unchecked { return (_dx * 397) ^ _dy; }
        }

        public override string ToString()
        {
            return "(" + _dx.ToString(CultureInfo.InvariantCulture) + "," +
                   _dy.ToString(CultureInfo.InvariantCulture) + ")";
        }
    }

    /// <summary>一条技能覆盖里的单个段。字段为空表示继承基础记录。</summary>
    public sealed class SkillOverlaySegment
    {
        public int? Frame { get; set; }
        public int? Mult { get; set; }
        public int? Dir { get; set; }
        public int? Fx { get; set; }

        public bool HasOverrides
        {
            get { return Frame.HasValue || Mult.HasValue || Dir.HasValue || Fx.HasValue; }
        }

        public bool HasBaseOverrides
        {
            get { return Frame.HasValue || Mult.HasValue || Dir.HasValue; }
        }

        public SkillOverlaySegment Clone()
        {
            return new SkillOverlaySegment
            {
                Frame = Frame,
                Mult = Mult,
                Dir = Dir,
                Fx = Fx
            };
        }
    }

    /// <summary>
    /// 一个技能（class + 技能下标）的覆盖定义，对应 logic-skills.txt 中合并后的
    /// skill / seg / shape 三类行。
    ///
    /// <para>字段刻意覆盖了运行期 hook 支持的全部技能行字段（含阶段 1/2 特效），
    /// 以便读取旧文件后原样保留；<see cref="HasBaseOverrides"/> 用于提示旧文件里存在
    /// 拓展页不编辑的基础记录字段。阶段 1/2 特效由拓展页的「阶段特效」编辑。</para>
    /// </summary>
    public sealed class SkillOverlayDefinition
    {
        public const int SegmentCount = 5;

        public SkillOverlayDefinition(int classIndex, int skillIndex)
        {
            ClassIndex = classIndex;
            SkillIndex = skillIndex;
            Segments = new SkillOverlaySegment[SegmentCount];
            for (int i = 0; i < SegmentCount; i++) Segments[i] = new SkillOverlaySegment();
            ShapeCells = new List<SkillOverlayShapeCell>();
        }

        public int ClassIndex { get; private set; }
        public int SkillIndex { get; private set; }

        public int? Action { get; set; }
        public int? Effect { get; set; }
        public int? Stage1Effect { get; set; }
        public int? Stage2Effect { get; set; }
        public int? Width { get; set; }
        public int? Category { get; set; }
        public int? Mp { get; set; }
        public int? Power { get; set; }
        public int? Hit { get; set; }
        public int? Crit { get; set; }
        public int? Range { get; set; }

        public SkillOverlaySegment[] Segments { get; private set; }
        public List<SkillOverlayShapeCell> ShapeCells { get; private set; }

        /// <summary>是否存在任意覆盖（技能行字段、任一段字段或形状）。</summary>
        public bool HasOverrides
        {
            get
            {
                if (Action.HasValue || Effect.HasValue || Stage1Effect.HasValue ||
                    Stage2Effect.HasValue || Width.HasValue || Category.HasValue ||
                    Mp.HasValue || Power.HasValue || Hit.HasValue || Crit.HasValue || Range.HasValue)
                    return true;
                for (int i = 0; i < Segments.Length; i++)
                    if (Segments[i].HasOverrides) return true;
                return ShapeCells.Count > 0;
            }
        }

        /// <summary>是否存在来自旧文件/手写文件的基础字段覆盖（编辑器的拓展页不负责编辑这些基础字段）。</summary>
        public bool HasBaseOverrides
        {
            get
            {
                if (Action.HasValue || Effect.HasValue || Width.HasValue || Category.HasValue ||
                    Mp.HasValue || Power.HasValue || Hit.HasValue || Crit.HasValue || Range.HasValue)
                    return true;
                for (int i = 0; i < Segments.Length; i++)
                    if (Segments[i].HasBaseOverrides) return true;
                return false;
            }
        }

        /// <summary>返回已覆盖的基础字段名（规范键名，不含 seg 字段）；用于旧文件提示。</summary>
        public List<string> GetBaseFieldNames()
        {
            var names = new List<string>();
            if (Action.HasValue) names.Add("action");
            if (Effect.HasValue) names.Add("effect");
            if (Width.HasValue) names.Add("width");
            if (Category.HasValue) names.Add("category");
            if (Mp.HasValue) names.Add("mp");
            if (Power.HasValue) names.Add("power");
            if (Hit.HasValue) names.Add("hit");
            if (Crit.HasValue) names.Add("crit");
            if (Range.HasValue) names.Add("range");
            for (int i = 0; i < Segments.Length; i++)
            {
                if (Segments[i].Frame.HasValue) names.Add("seg" + i + ".frame");
                if (Segments[i].Mult.HasValue) names.Add("seg" + i + ".mult");
                if (Segments[i].Dir.HasValue) names.Add("seg" + i + ".dir");
            }
            return names;
        }

        public bool ContainsShape(int dx, int dy)
        {
            return ShapeCells.Contains(new SkillOverlayShapeCell(dx, dy));
        }

        /// <summary>加入形状格；重复格或超过 hook 上限时返回 false。</summary>
        public bool AddShape(int dx, int dy)
        {
            if (dx < -127 || dx > 127 || dy < -127 || dy > 127) return false;
            var cell = new SkillOverlayShapeCell(dx, dy);
            if (ShapeCells.Contains(cell)) return true;
            if (ShapeCells.Count >= SkillOverlayDocument.MaxShapeCells) return false;
            ShapeCells.Add(cell);
            return true;
        }

        public bool RemoveShape(int dx, int dy)
        {
            return ShapeCells.Remove(new SkillOverlayShapeCell(dx, dy));
        }

        public void ClearShape()
        {
            ShapeCells.Clear();
        }

        /// <summary>深拷贝，供基线/还原使用。</summary>
        public SkillOverlayDefinition Clone()
        {
            var copy = new SkillOverlayDefinition(ClassIndex, SkillIndex)
            {
                Action = Action,
                Effect = Effect,
                Stage1Effect = Stage1Effect,
                Stage2Effect = Stage2Effect,
                Width = Width,
                Category = Category,
                Mp = Mp,
                Power = Power,
                Hit = Hit,
                Crit = Crit,
                Range = Range
            };
            for (int i = 0; i < Segments.Length; i++) copy.Segments[i] = Segments[i].Clone();
            for (int i = 0; i < ShapeCells.Count; i++) copy.ShapeCells.Add(ShapeCells[i]);
            return copy;
        }

        /// <summary>比较所有覆盖字段（不含注释/顺序之外的内容），用于脏标记与还原判断。</summary>
        public bool DataEquals(SkillOverlayDefinition other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (other == null) return false;
            if (ClassIndex != other.ClassIndex || SkillIndex != other.SkillIndex) return false;
            if (Action != other.Action || Effect != other.Effect ||
                Stage1Effect != other.Stage1Effect || Stage2Effect != other.Stage2Effect ||
                Width != other.Width ||
                Category != other.Category || Mp != other.Mp || Power != other.Power ||
                Hit != other.Hit || Crit != other.Crit || Range != other.Range) return false;
            for (int i = 0; i < Segments.Length; i++)
            {
                SkillOverlaySegment a = Segments[i];
                SkillOverlaySegment b = other.Segments[i];
                if (a.Frame != b.Frame || a.Mult != b.Mult || a.Dir != b.Dir || a.Fx != b.Fx)
                    return false;
            }
            if (ShapeCells.Count != other.ShapeCells.Count) return false;
            for (int i = 0; i < ShapeCells.Count; i++)
                if (!ShapeCells[i].Equals(other.ShapeCells[i])) return false;
            return true;
        }
    }

    /// <summary>
    /// <c>bin\logic-skills.txt</c> v1 的结构化模型与文件读写。
    ///
    /// <para>解析合并同一 (class,index) 的 skill/seg/shape 行，支持行首注释与
    /// skill/seg 字段后以 <c>#</c>/<c>;</c> 开头的行尾注释（与 hook 的解析方式一致）。
    /// 编辑器当前未展示的旧基础字段、段 frame/mult/dir 都会保存在模型中并原样写出；
    /// 未知命令、无效行和独立注释保存在 <see cref="PreservedLines"/>，保存时保留。</para>
    ///
    /// <para>写文件时加固定版本注释、规范字段名，使用 UTF-8 无 BOM、CRLF；写前若目标
    /// 已存在则做同目录时间戳备份，再原子替换。hook 只读取 8 个定义、每段最多一个 fx、
    /// 每定义最多 64 个形状格，超出时编辑器的写出会拒绝或解析会提示。</para>
    /// </summary>
    public sealed class SkillOverlayDocument
    {
        public const int MaxDefinitions = 8;
        public const int MaxSegments = 5;
        public const int MaxShapeCells = 64;
        public const string GeneratedHeader = "# logic-skills.txt v1 (ShuiHuEdit)";

        private readonly List<SkillOverlayDefinition> _definitions;
        private readonly List<string> _preservedLines;
        private readonly List<string> _warnings;

        private SkillOverlayDocument()
        {
            _definitions = new List<SkillOverlayDefinition>();
            _preservedLines = new List<string>();
            _warnings = new List<string>();
        }

        /// <summary>按读取到的首次出现顺序保存的技能定义。</summary>
        public IReadOnlyList<SkillOverlayDefinition> Definitions { get { return _definitions; } }

        /// <summary>原文件中无法识别或未参与结构化的行（含注释），保存时原样保留。</summary>
        public IReadOnlyList<string> PreservedLines { get { return _preservedLines; } }

        /// <summary>解析时的错误/警告（不影响读取到模型的意义；编辑器 UI 应显示）。</summary>
        public IReadOnlyList<string> Warnings { get { return _warnings; } }

        /// <summary>有实际覆盖的定义数量（空定义不计；hook 上限 8）。</summary>
        public int NonEmptyDefinitionCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < _definitions.Count; i++)
                    if (_definitions[i].HasOverrides) ++n;
                return n;
            }
        }

        /// <summary>读取文件；文件不存在返回空文档，不抛异常。</summary>
        public static SkillOverlayDocument Load(string path)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentNullException("path");
            if (!File.Exists(path)) return new SkillOverlayDocument();
            return Parse(File.ReadAllText(path, Encoding.UTF8));
        }

        /// <summary>解析 v1 文本；未知行/坏行保留并记警告，不打断整份文件。</summary>
        public static SkillOverlayDocument Parse(string text)
        {
            var doc = new SkillOverlayDocument();
            if (text == null) return doc;
            if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);

            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string raw = lines[i];
                string line = raw.TrimEnd();
                string trimmed = line.Trim();
                if (trimmed.Length == 0) continue;
                if (trimmed == GeneratedHeader) continue;

                if (trimmed[0] == '#' || trimmed[0] == ';')
                {
                    doc._preservedLines.Add(line);
                    continue;
                }

                string[] tokens = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length == 0) continue;

                string cmd = tokens[0].ToLowerInvariant();
                if (cmd == "skill") doc.ParseSkillLine(tokens, i + 1, line);
                else if (cmd == "seg") doc.ParseSegmentLine(tokens, i + 1, line);
                else if (cmd == "shape") doc.ParseShapeLine(tokens, i + 1, line);
                else
                {
                    doc._preservedLines.Add(line);
                    doc._warnings.Add("第 " + (i + 1) + " 行：未知命令（原样保留）");
                }
            }

            if (doc.NonEmptyDefinitionCount > MaxDefinitions)
            {
                doc._warnings.Add("技能定义数 " + doc.NonEmptyDefinitionCount +
                                  " 超过 hook 上限 " + MaxDefinitions + "；保存前需减少");
            }
            return doc;
        }

        /// <summary>查找已存在的定义；不存在返回 null。</summary>
        public SkillOverlayDefinition Find(int classIndex, int skillIndex)
        {
            for (int i = 0; i < _definitions.Count; i++)
            {
                if (_definitions[i].ClassIndex == classIndex &&
                    _definitions[i].SkillIndex == skillIndex)
                    return _definitions[i];
            }
            return null;
        }

        /// <summary>
        /// 查找或创建当前技能定义。已有定义时直接返回；不存在且已达到 hook 的 8 个非空定义上限时
        /// 抛出 <see cref="InvalidOperationException"/>。
        /// </summary>
        public SkillOverlayDefinition GetOrCreate(int classIndex, int skillIndex)
        {
            if (classIndex < 0 || classIndex > 71)
                throw new ArgumentOutOfRangeException("classIndex");
            if (skillIndex < 0 || skillIndex > 255)
                throw new ArgumentOutOfRangeException("skillIndex");

            SkillOverlayDefinition def = Find(classIndex, skillIndex);
            if (def != null) return def;
            if (NonEmptyDefinitionCount >= MaxDefinitions)
                throw new InvalidOperationException("logic-skills 已有 " + MaxDefinitions + " 个技能定义（hook 上限）");

            def = new SkillOverlayDefinition(classIndex, skillIndex);
            _definitions.Add(def);
            return def;
        }

        /// <summary>按 (class,index) 删除定义；返回是否删除了已存在的定义。</summary>
        public bool RemoveDefinition(int classIndex, int skillIndex)
        {
            for (int i = 0; i < _definitions.Count; i++)
            {
                if (_definitions[i].ClassIndex == classIndex &&
                    _definitions[i].SkillIndex == skillIndex)
                {
                    _definitions.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 按旧编号→新编号映射重写所有拓展特效引用（整招 effect、阶段 1/2、逐段 fx）。
        /// 映射返回 0 表示目标特效已删除：该覆盖字段改为 null（回退为继承基础值）。
        /// 返回被修改的字段数；<paramref name="cleared"/> 是其中被清空的数量。
        /// 映射未包含的旧编号保持不变，显式写 0 的“无特效”字段也不参与映射。
        /// </summary>
        public int RemapEffectReferences(Func<int, int> map, out int cleared)
        {
            if (map == null) throw new ArgumentNullException("map");
            int changed = 0;
            cleared = 0;
            for (int i = 0; i < _definitions.Count; i++)
            {
                SkillOverlayDefinition d = _definitions[i];
                int? v = d.Effect;
                RemapOneEffectField(ref v, map, ref changed, ref cleared);
                d.Effect = v;
                v = d.Stage1Effect;
                RemapOneEffectField(ref v, map, ref changed, ref cleared);
                d.Stage1Effect = v;
                v = d.Stage2Effect;
                RemapOneEffectField(ref v, map, ref changed, ref cleared);
                d.Stage2Effect = v;
                for (int s = 0; s < d.Segments.Length; s++)
                {
                    v = d.Segments[s].Fx;
                    RemapOneEffectField(ref v, map, ref changed, ref cleared);
                    d.Segments[s].Fx = v;
                }
            }
            return changed;
        }

        private static void RemapOneEffectField(ref int? field, Func<int, int> map,
                                                ref int changed, ref int cleared)
        {
            if (!field.HasValue || field.Value <= 0) return;
            int oldValue = field.Value;
            int newValue = map(oldValue);
            if (newValue < 0)
                throw new InvalidOperationException("特效编号映射不能为负数");
            if (newValue == 0)
            {
                field = null;
                cleared++;
                changed++;
                return;
            }
            if (newValue != oldValue)
            {
                field = newValue;
                changed++;
            }
        }

        /// <summary>
        /// 把另一个文档（通常是基线快照）中某个技能的整条定义替换到当前文档。
        /// 源文档无该定义时，当前文档中的同技能定义会被删除。
        /// </summary>
        public void ReplaceDefinitionFrom(SkillOverlayDocument source, int classIndex, int skillIndex)
        {
            if (source == null) throw new ArgumentNullException("source");
            int currentIndex = -1;
            for (int i = 0; i < _definitions.Count; i++)
            {
                if (_definitions[i].ClassIndex == classIndex &&
                    _definitions[i].SkillIndex == skillIndex)
                {
                    currentIndex = i;
                    break;
                }
            }

            SkillOverlayDefinition baseline = source.Find(classIndex, skillIndex);
            if (baseline == null)
            {
                if (currentIndex >= 0) _definitions.RemoveAt(currentIndex);
                return;
            }
            if (currentIndex >= 0) _definitions[currentIndex] = baseline.Clone();
            else _definitions.Add(baseline.Clone());
        }

        /// <summary>深拷贝整个文档（定义、保留行、解析警告）。</summary>
        public SkillOverlayDocument Clone()
        {
            var copy = new SkillOverlayDocument();
            for (int i = 0; i < _preservedLines.Count; i++) copy._preservedLines.Add(_preservedLines[i]);
            for (int i = 0; i < _warnings.Count; i++) copy._warnings.Add(_warnings[i]);
            for (int i = 0; i < _definitions.Count; i++) copy._definitions.Add(_definitions[i].Clone());
            return copy;
        }

        /// <summary>把当前文档规范化为文本；超过 hook 定义上限时抛出。</summary>
        public string ToText()
        {
            if (NonEmptyDefinitionCount > MaxDefinitions)
                throw new InvalidOperationException("技能定义数超过 hook 上限 " + MaxDefinitions);

            var sb = new StringBuilder();
            sb.Append(GeneratedHeader).Append("\r\n");
            for (int i = 0; i < _preservedLines.Count; i++)
                sb.Append(_preservedLines[i]).Append("\r\n");

            for (int i = 0; i < _definitions.Count; i++)
            {
                SkillOverlayDefinition d = _definitions[i];
                if (!d.HasOverrides) continue;

                if (d.Action.HasValue || d.Effect.HasValue || d.Stage1Effect.HasValue ||
                    d.Stage2Effect.HasValue || d.Width.HasValue || d.Category.HasValue ||
                    d.Mp.HasValue || d.Power.HasValue || d.Hit.HasValue || d.Crit.HasValue || d.Range.HasValue)
                {
                    sb.Append("skill ").Append(d.ClassIndex.ToString(CultureInfo.InvariantCulture))
                      .Append(' ').Append(d.SkillIndex.ToString(CultureInfo.InvariantCulture));
                    AppendField(sb, "action", d.Action);
                    AppendField(sb, "effect", d.Effect);
                    AppendField(sb, "fx2", d.Stage1Effect);
                    AppendField(sb, "fx3", d.Stage2Effect);
                    AppendField(sb, "width", d.Width);
                    AppendField(sb, "category", d.Category);
                    AppendField(sb, "mp", d.Mp);
                    AppendField(sb, "power", d.Power);
                    AppendField(sb, "hit", d.Hit);
                    AppendField(sb, "crit", d.Crit);
                    AppendField(sb, "range", d.Range);
                    sb.Append("\r\n");
                }

                for (int seg = 0; seg < d.Segments.Length; seg++)
                {
                    SkillOverlaySegment s = d.Segments[seg];
                    if (!s.HasOverrides) continue;
                    sb.Append("seg ").Append(d.ClassIndex.ToString(CultureInfo.InvariantCulture))
                      .Append(' ').Append(d.SkillIndex.ToString(CultureInfo.InvariantCulture))
                      .Append(' ').Append(seg.ToString(CultureInfo.InvariantCulture));
                    AppendField(sb, "frame", s.Frame);
                    AppendField(sb, "mult", s.Mult);
                    AppendField(sb, "dir", s.Dir);
                    AppendField(sb, "fx", s.Fx);
                    sb.Append("\r\n");
                }

                for (int s = 0; s < d.ShapeCells.Count; s++)
                {
                    SkillOverlayShapeCell c = d.ShapeCells[s];
                    sb.Append("shape ").Append(d.ClassIndex.ToString(CultureInfo.InvariantCulture))
                      .Append(' ').Append(d.SkillIndex.ToString(CultureInfo.InvariantCulture))
                      .Append(' ').Append(c.Dx.ToString(CultureInfo.InvariantCulture))
                      .Append(' ').Append(c.Dy.ToString(CultureInfo.InvariantCulture))
                      .Append("\r\n");
                }
            }
            return sb.ToString();
        }

        /// <summary>
        /// 写回 logic-skills.txt。目标存在时先做同目录时间戳备份再原子替换，返回备份路径；
        /// 目标不存在时返回 null。文本编码为 UTF-8 无 BOM。
        /// </summary>
        public string Save(string path)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentNullException("path");
            string full = Path.GetFullPath(path);
            string text = ToText();
            string backup = null;
            if (File.Exists(full)) backup = FileIo.MakeSiblingBackup(full);
            FileIo.WriteAtomic(full, new UTF8Encoding(false).GetBytes(text));
            return backup;
        }

        // ---------------------------------------------------------------- 解析辅助

        private void ParseSkillLine(string[] tokens, int lineNo, string rawLine)
        {
            if (tokens.Length < 3)
            {
                _preservedLines.Add(rawLine);
                _warnings.Add("第 " + lineNo + " 行：skill 参数不足（原样保留）");
                return;
            }
            int cls, index;
            if (!TryParseRange(tokens[1], 0, 71, out cls) || !TryParseRange(tokens[2], 0, 255, out index))
            {
                _preservedLines.Add(rawLine);
                _warnings.Add("第 " + lineNo + " 行：skill 的 class/index 非法（原样保留）");
                return;
            }

            SkillOverlayDefinition def = FindOrCreateForParse(cls, index);
            string inlineComment = ExtractInlineComment(trimmedLine: rawLine, tokens: tokens);
            if (inlineComment != null) _preservedLines.Add(inlineComment);
            for (int i = 3; i < tokens.Length; i++)
            {
                if (tokens[i][0] == '#' || tokens[i][0] == ';') break;
                string key;
                long value;
                if (!TrySplitKeyValue(tokens[i], out key, out value))
                {
                    _warnings.Add("第 " + lineNo + " 行：无法解析字段 " + tokens[i]);
                    continue;
                }
                if (!ApplySkillField(def, key, value))
                    _warnings.Add("第 " + lineNo + " 行：技能字段非法 " + tokens[i]);
            }
        }

        private void ParseSegmentLine(string[] tokens, int lineNo, string rawLine)
        {
            if (tokens.Length < 4)
            {
                _preservedLines.Add(rawLine);
                _warnings.Add("第 " + lineNo + " 行：seg 参数不足（原样保留）");
                return;
            }
            int cls, index, seg;
            if (!TryParseRange(tokens[1], 0, 71, out cls) ||
                !TryParseRange(tokens[2], 0, 255, out index) ||
                !TryParseRange(tokens[3], 0, MaxSegments - 1, out seg))
            {
                _preservedLines.Add(rawLine);
                _warnings.Add("第 " + lineNo + " 行：seg 的 class/index/segment 非法（原样保留）");
                return;
            }

            SkillOverlaySegment s = FindOrCreateForParse(cls, index).Segments[seg];
            string inlineComment = ExtractInlineComment(trimmedLine: rawLine, tokens: tokens);
            if (inlineComment != null) _preservedLines.Add(inlineComment);
            for (int i = 4; i < tokens.Length; i++)
            {
                if (tokens[i][0] == '#' || tokens[i][0] == ';') break;
                string key;
                long value;
                if (!TrySplitKeyValue(tokens[i], out key, out value))
                {
                    _warnings.Add("第 " + lineNo + " 行：无法解析字段 " + tokens[i]);
                    continue;
                }
                if (!ApplySegmentField(s, key, value))
                    _warnings.Add("第 " + lineNo + " 行：段字段非法 " + tokens[i]);
            }
        }

        private void ParseShapeLine(string[] tokens, int lineNo, string rawLine)
        {
            if (tokens.Length < 5)
            {
                _preservedLines.Add(rawLine);
                _warnings.Add("第 " + lineNo + " 行：shape 参数不足（原样保留）");
                return;
            }
            int cls, index, dx, dy;
            if (!TryParseRange(tokens[1], 0, 71, out cls) ||
                !TryParseRange(tokens[2], 0, 255, out index) ||
                !TryParseRange(tokens[3], -127, 127, out dx) ||
                !TryParseRange(tokens[4], -127, 127, out dy))
            {
                _preservedLines.Add(rawLine);
                _warnings.Add("第 " + lineNo + " 行：shape 参数非法（原样保留）");
                return;
            }
            SkillOverlayDefinition def = FindOrCreateForParse(cls, index);
            string inlineComment = ExtractInlineComment(trimmedLine: rawLine, tokens: tokens);
            if (inlineComment != null) _preservedLines.Add(inlineComment);
            if (def.ContainsShape(dx, dy)) return; // hook：重复格忽略
            if (def.ShapeCells.Count >= MaxShapeCells)
            {
                _warnings.Add("第 " + lineNo + " 行：形状格超过 " + MaxShapeCells + " 个（忽略）");
                return;
            }
            def.ShapeCells.Add(new SkillOverlayShapeCell(dx, dy));
        }

        private SkillOverlayDefinition FindOrCreateForParse(int classIndex, int skillIndex)
        {
            SkillOverlayDefinition def = Find(classIndex, skillIndex);
            if (def != null) return def;
            def = new SkillOverlayDefinition(classIndex, skillIndex);
            _definitions.Add(def);
            return def;
        }

        private static bool ApplySkillField(SkillOverlayDefinition d, string key, long value)
        {
            switch (key)
            {
                case "action":
                    if (value < 0 || value > 31) return false;
                    d.Action = (int)value; return true;
                case "effect":
                case "fx":
                    if (value < 0 || value > 255) return false;
                    d.Effect = (int)value; return true;
                case "fx2":
                case "effect2":
                    if (value < 0 || value > 255) return false;
                    d.Stage1Effect = (int)value; return true;
                case "fx3":
                case "effect3":
                    if (value < 0 || value > 255) return false;
                    d.Stage2Effect = (int)value; return true;
                case "width":
                    if (value < 0 || value > 127) return false;
                    d.Width = (int)value; return true;
                case "category":
                case "cat":
                    if (value < 0 || value > 11) return false;
                    d.Category = (int)value; return true;
                case "mp":
                    if (value < 0 || value > 65535) return false;
                    d.Mp = (int)value; return true;
                case "power":
                    if (value < -1000 || value > 1000) return false;
                    d.Power = (int)value; return true;
                case "hit":
                    if (value < -100 || value > 100) return false;
                    d.Hit = (int)value; return true;
                case "crit":
                    if (value < 0 || value > 100) return false;
                    d.Crit = (int)value; return true;
                case "range":
                case "reach":
                    if (value < 0 || value > 127) return false;
                    d.Range = (int)value; return true;
                default:
                    return false;
            }
        }

        private static bool ApplySegmentField(SkillOverlaySegment s, string key, long value)
        {
            switch (key)
            {
                case "frame":
                    if (value < 0 || value > 1023) return false;
                    s.Frame = (int)value; return true;
                case "mult":
                case "multiplier":
                    if (value < 0 || value > 1000) return false;
                    s.Mult = (int)value; return true;
                case "dir":
                case "direction":
                    if (value < 0 || value > 3) return false;
                    s.Dir = (int)value; return true;
                case "fx":
                case "effect":
                    if (value < 0 || value > 255) return false;
                    s.Fx = (int)value; return true;
                default:
                    return false;
            }
        }

        private static bool TryParseRange(string text, int min, int max, out int value)
        {
            value = 0;
            long parsed;
            if (!TryParseHookNumber(text, out parsed)) return false;
            if (parsed < min || parsed > max) return false;
            value = (int)parsed;
            return true;
        }

        /// <summary>
        /// 从已识别语法行里提取行尾注释文本（# / ; 开头）。它会被存成独立的保留行，
        /// 并在写回时置于文件前部，因此不会被规范字段重写静默丢掉；运行时语义等价于注释。
        /// </summary>
        private static string ExtractInlineComment(string trimmedLine, string[] tokens)
        {
            if (trimmedLine == null || tokens == null) return null;
            int pos = 0;
            for (int i = 0; i < tokens.Length; i++)
            {
                while (pos < trimmedLine.Length &&
                       (trimmedLine[pos] == ' ' || trimmedLine[pos] == '\t')) pos++;
                if (pos >= trimmedLine.Length) break;
                string token = tokens[i];
                if (token.Length == 0 ||
                    pos + token.Length > trimmedLine.Length ||
                    string.CompareOrdinal(trimmedLine, pos, token, 0, token.Length) != 0)
                {
                    // 标点/非常规空白导致位置对不上时退回按整行找第一个独立注释标记。
                    int hash = trimmedLine.IndexOf('#');
                    int semi = trimmedLine.IndexOf(';');
                    int cut = hash < 0 ? semi : (semi < 0 ? hash : Math.Min(hash, semi));
                    return cut >= 0 ? trimmedLine.Substring(cut).TrimEnd() : null;
                }
                if (token[0] == '#' || token[0] == ';')
                    return trimmedLine.Substring(pos).TrimEnd();
                pos += token.Length;
            }
            return null;
        }

        private static bool TrySplitKeyValue(string token, out string key, out long value)
        {
            key = null;
            value = 0;
            int eq = token.IndexOf('=');
            if (eq <= 0 || eq == token.Length - 1) return false;
            key = token.Substring(0, eq).Trim().ToLowerInvariant();
            if (key.Length == 0) return false;
            return TryParseHookNumber(token.Substring(eq + 1), out value);
        }

        /// <summary>对应 hook 的 strtol(base=0)：十进制、0x 十六进制、前导 0 的八进制。</summary>
        private static bool TryParseHookNumber(string text, out long value)
        {
            value = 0;
            if (text == null) return false;
            string s = text.Trim();
            if (s.Length == 0) return false;
            int pos = 0;
            bool negative = false;
            if (s[pos] == '+' || s[pos] == '-')
            {
                negative = s[pos] == '-';
                pos++;
            }
            if (pos >= s.Length) return false;

            int radix = 10;
            if (s[pos] == '0' && pos + 1 < s.Length)
            {
                if (s[pos + 1] == 'x' || s[pos + 1] == 'X')
                {
                    radix = 16;
                    pos += 2;
                }
                else
                {
                    radix = 8;
                    pos++;
                }
            }
            if (pos >= s.Length) return false;

            long acc = 0;
            bool any = false;
            for (; pos < s.Length; pos++)
            {
                char c = s[pos];
                int digit;
                if (c >= '0' && c <= '9') digit = c - '0';
                else if (c >= 'a' && c <= 'f') digit = c - 'a' + 10;
                else if (c >= 'A' && c <= 'F') digit = c - 'A' + 10;
                else return false;
                if (digit >= radix) return false;
                if (acc > (long.MaxValue - digit) / radix) return false;
                acc = acc * radix + digit;
                any = true;
            }
            if (!any) return false;
            value = negative ? -acc : acc;
            return true;
        }

        private static void AppendField(StringBuilder sb, string key, int? value)
        {
            if (!value.HasValue) return;
            sb.Append(' ').Append(key).Append('=')
              .Append(value.Value.ToString(CultureInfo.InvariantCulture));
        }
    }
}
