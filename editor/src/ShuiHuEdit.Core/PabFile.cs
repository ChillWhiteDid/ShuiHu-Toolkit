using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ShuiHuEdit.Core
{
    /// <summary>
    /// PAB 中的一条主流/副流记录。
    ///
    /// <para>主流头 6 B：<c>{u16 payloadLen, u16 type, u16 arg}</c>，payload 紧随其后；
    /// 副流头 4 B：<c>{u16 payloadLen, u16 type}</c>。这里的 <see cref="Length"/> 是 payload 长度，
    /// 与文件头的长度字段一致（不含 6/4 B 头）。</para>
    /// </summary>
    public sealed class ShPabRecord
    {
        /// <summary>true = 主流 N1；false = 副流 N2。</summary>
        public bool IsMain { get; internal set; }

        /// <summary>所属段下标（0 起）。</summary>
        public int SegmentIndex { get; internal set; }

        /// <summary>段内同类记录下标（0 起）。</summary>
        public int Index { get; internal set; }

        /// <summary>记录类型（主流 0x0C..0x15；副流 0x1B..0x23）。</summary>
        public int Type { get; internal set; }

        /// <summary>主流记录的 arg（副流无此字段，恒 0）。</summary>
        public int Arg { get; internal set; }

        /// <summary>payload 字节（不含头）。</summary>
        public byte[] Payload { get; internal set; }

        /// <summary>payload 长度。</summary>
        public int Length { get { return Payload == null ? 0 : Payload.Length; } }

        /// <summary>给界面看的类型名。</summary>
        public string TypeName { get { return ShPab.TypeName(Type, IsMain); } }

        /// <summary>是否是可编辑的 Big5 文本记录。</summary>
        public bool IsText { get { return ShPab.IsTextType(Type, IsMain); } }

        /// <summary>Big5 文本（仅文本记录有意义；无 NUL 时也按到末尾解码）。</summary>
        public string Text
        {
            get
            {
                if (!IsText || Payload == null || Payload.Length == 0) return string.Empty;
                return TextCodec.DecodeBig5Z(Payload, 0, Payload.Length);
            }
        }
    }

    /// <summary>
    /// PAB 的一个段。
    /// <code>
    /// [16 B 段头][变长条件字节码][N1 条 6 B 头主流记录][N2 条 4 B 头副流记录]
    /// </code>
    /// 段长（段头 +0）必须等于整个段占用的字节数；原版 63/63 文件、300/300 段精确铺满。
    /// </summary>
    public sealed class ShPabSegment
    {
        /// <summary>段下标（0 起）。</summary>
        public int Index { get; internal set; }

        /// <summary>段在 PAB 数据区（文件头 15 B 之后）的偏移。</summary>
        public int Offset { get; internal set; }

        /// <summary>段总长（= 段头 +0 的 u16）。</summary>
        public int Length { get; internal set; }

        /// <summary>16 B 段头的 8 个 u16；[0]=段长，[2]=N1，[3]=N2。</summary>
        public int[] Header { get; internal set; }

        /// <summary>条件字节码原始字节（从段头后到第一条记录前）。</summary>
        public byte[] Condition { get; internal set; }

        /// <summary>条件字节码长度。</summary>
        public int ConditionLength { get { return Condition == null ? 0 : Condition.Length; } }

        /// <summary>主流记录。</summary>
        public List<ShPabRecord> Main { get; internal set; }

        /// <summary>副流记录。</summary>
        public List<ShPabRecord> Sub { get; internal set; }

        /// <summary>合法文件应为空；非空表示段尾有 gap/未解析残字节，Build 会原样保留。</summary>
        public byte[] Tail { get; internal set; }

        /// <summary>N1（段头 +4）。</summary>
        public int N1 { get { return Header[2]; } }

        /// <summary>N2（段头 +6）。</summary>
        public int N2 { get { return Header[3]; } }

        /// <summary>条件字节码的十六进制（界面只读展示）。</summary>
        public string ConditionHex
        {
            get
            {
                if (Condition == null || Condition.Length == 0) return string.Empty;
                var sb = new StringBuilder(Condition.Length * 3);
                for (int i = 0; i < Condition.Length; i++)
                {
                    if (i > 0) sb.Append(' ');
                    sb.Append(Condition[i].ToString("X2"));
                }
                return sb.ToString();
            }
        }

        /// <summary>给界面的单行摘要。</summary>
        public string Summary
        {
            get
            {
                return "seg " + Index + "  off=0x" + Offset.ToString("X4") +
                       "  len=" + Length + "  N1=" + N1 + "  N2=" + N2 +
                       "  cond=" + ConditionLength + "B";
            }
        }
    }

    /// <summary>
    /// <c>Map\*.PAB</c> 关卡脚本文件的读写。
    ///
    /// <para><b>格式</b>（依据 <c>doc\reverse\topics\ShuiHu-PAB脚本格式.md</c>）：
    /// 15 B 头 <c>"PAS" + u32 数据区长度 + u16 段数 + u16 A + u16 B + u16 C</c>；
    /// 数据区是 <see cref="ShPabSegment"/> 的串联，每段精确铺满到段长。</para>
    ///
    /// <para><b>安全边界</b>：这里只做“原字节 → 结构 → 重建”的保真编辑：
    /// 未修改时 <see cref="Build"/> 必须与文件逐字节相等（测试全库验证）；
    /// 只允许改 A/B/C、段内记录 payload；段头未解字段、条件字节码、尾字节原样保留。
    /// 文本按 Big5 编码；换行/长度变化会重建段长与文件长度。</para>
    /// </summary>
    public sealed class ShPab
    {
        /// <summary>文件头长度（15 B）。</summary>
        public const int HeaderSize = 15;

        /// <summary>段头长度（16 B）。</summary>
        public const int SegmentHeaderSize = 16;

        /// <summary>主流记录头长度（6 B）。</summary>
        public const int MainHeaderSize = 6;

        /// <summary>副流记录头长度（4 B）。</summary>
        public const int SubHeaderSize = 4;

        private byte[] _data;
        private List<ShPabSegment> _segments;

        /// <summary>文件路径（Adopt 且未给路径时为空串）。</summary>
        public string Path { get; private set; }

        /// <summary>文件头 A（+0x09）：剧情/旁白编号，也是旁路对话触发键。</summary>
        public int A { get; private set; }

        /// <summary>文件头 B（+0x0B）：下一关槽号，76=通关。</summary>
        public int B { get; private set; }

        /// <summary>文件头 C（+0x0D）：剧情关标志。</summary>
        public int C { get; private set; }

        /// <summary>文件头声明的数据区长度（u32@+3）；应等于文件长-15。</summary>
        public int DeclaredDataLength { get; private set; }

        /// <summary>文件头声明的段数（u16@+7）。</summary>
        public int DeclaredSegmentCount { get; private set; }

        /// <summary>当前文件长度（字节）。</summary>
        public int FileSize { get { return _data == null ? 0 : _data.Length; } }

        /// <summary>已载入且结构有效。</summary>
        public bool IsLoaded { get { return _data != null; } }

        /// <summary>所有段是否从文件头开始、到文件尾精确铺满。</summary>
        public bool Tiled { get; private set; }

        /// <summary>非阻断结构告警（段尾 gap、重建后不闭合等）。</summary>
        public string Warning { get; private set; }

        /// <summary>段列表（只读视图）。</summary>
        public IReadOnlyList<ShPabSegment> Segments
        {
            get { return _segments == null ? (IReadOnlyList<ShPabSegment>)new ShPabSegment[0] : _segments; }
        }

        /// <summary>空实例（未载入）。</summary>
        public ShPab()
        {
            Warning = string.Empty;
        }

        // ------------------------------------------------------------------ 载入

        /// <summary>从文件读取并解析。返回 0 成功；-1 打不开/太短；-3 文件头非法；-4 段结构非法。</summary>
        public static int Load(string path, out ShPab pab)
        {
            pab = null;
            if (string.IsNullOrEmpty(path)) return -1;
            byte[] data;
            try { data = File.ReadAllBytes(path); }
            catch (IOException) { return -1; }
            catch (UnauthorizedAccessException) { return -1; }
            catch (ArgumentException) { return -1; }
            int rc = Parse(data, path, out pab);
            return rc;
        }

        /// <summary>从内存字节解析（用于测试/撤销）。会拷贝输入。</summary>
        public static int Adopt(byte[] data, string path, out ShPab pab)
        {
            pab = null;
            if (data == null) return -1;
            var copy = new byte[data.Length];
            Buffer.BlockCopy(data, 0, copy, 0, data.Length);
            return Parse(copy, path, out pab);
        }

        private static int Parse(byte[] data, string path, out ShPab pab)
        {
            pab = null;
            if (data == null || data.Length < HeaderSize) return -1;
            if (data[0] != (byte)'P' || data[1] != (byte)'A' || data[2] != (byte)'S') return -3;

            int declaredData = (int)ByteUtil.U32(data, 3);
            int declaredSegs = ByteUtil.U16(data, 7);
            if (declaredData != data.Length - HeaderSize) return -3;
            if (declaredSegs <= 0 || declaredSegs > 4096) return -3;

            var result = new ShPab
            {
                Path = path ?? string.Empty,
                _data = data,
                DeclaredDataLength = declaredData,
                DeclaredSegmentCount = declaredSegs,
                A = ByteUtil.U16(data, 9),
                B = ByteUtil.U16(data, 11),
                C = ByteUtil.U16(data, 13),
                Warning = string.Empty,
                _segments = new List<ShPabSegment>(declaredSegs)
            };

            int dataStart = HeaderSize;
            int dataEnd = data.Length;
            int off = dataStart;
            for (int i = 0; i < declaredSegs; i++)
            {
                if (off + SegmentHeaderSize > dataEnd) return -4;
                int segLen = ByteUtil.U16(data, off);
                if (segLen < SegmentHeaderSize || off + segLen > dataEnd) return -4;
                int segEnd = off + segLen;

                var hdr = new int[8];
                for (int k = 0; k < 8; k++) hdr[k] = ByteUtil.U16(data, off + k * 2);
                int n1 = hdr[2];
                int n2 = hdr[3];
                var seg = new ShPabSegment
                {
                    Index = i,
                    Offset = off - dataStart,
                    Length = segLen,
                    Header = hdr,
                    Main = new List<ShPabRecord>(n1),
                    Sub = new List<ShPabRecord>(n2)
                };

                int condStart = off + SegmentHeaderSize;
                int condEnd = ParseCond(data, condStart, segEnd, 0);
                if (condEnd < condStart || condEnd > segEnd) return -4;
                seg.Condition = ByteUtil.Slice(data, condStart, condEnd - condStart);

                int p = condEnd;
                for (int k = 0; k < n1; k++)
                {
                    if (p + MainHeaderSize > segEnd) return -4;
                    int ln = ByteUtil.U16(data, p);
                    int ty = ByteUtil.U16(data, p + 2);
                    int arg = ByteUtil.U16(data, p + 4);
                    if (ln < 0 || p + MainHeaderSize + ln > segEnd) return -4;
                    var rec = new ShPabRecord
                    {
                        IsMain = true,
                        SegmentIndex = i,
                        Index = k,
                        Type = ty,
                        Arg = arg,
                        Payload = ByteUtil.Slice(data, p + MainHeaderSize, ln)
                    };
                    seg.Main.Add(rec);
                    p += MainHeaderSize + ln;
                }
                for (int k = 0; k < n2; k++)
                {
                    if (p + SubHeaderSize > segEnd) return -4;
                    int ln = ByteUtil.U16(data, p);
                    int ty = ByteUtil.U16(data, p + 2);
                    if (ln < 0 || p + SubHeaderSize + ln > segEnd) return -4;
                    var rec = new ShPabRecord
                    {
                        IsMain = false,
                        SegmentIndex = i,
                        Index = k,
                        Type = ty,
                        Arg = 0,
                        Payload = ByteUtil.Slice(data, p + SubHeaderSize, ln)
                    };
                    seg.Sub.Add(rec);
                    p += SubHeaderSize + ln;
                }
                seg.Tail = ByteUtil.Slice(data, p, segEnd - p);
                if (seg.Tail.Length > 0)
                    result.Warning = AppendWarning(result.Warning, "seg " + i + " 段尾有 " + seg.Tail.Length + " B gap");
                result._segments.Add(seg);
                off = segEnd;
            }

            result.Tiled = (off == dataEnd);
            if (!result.Tiled)
                result.Warning = AppendWarning(result.Warning, "段未精确铺满数据区（解析到 0x" + off.ToString("X") + " / 0x" + dataEnd.ToString("X") + "）");
            pab = result;
            return result.Tiled ? 0 : -4;
        }

        /// <summary>镜像 FUN_00411410 的递归条件遍历；返回条件字节码结束偏移。</summary>
        private static int ParseCond(byte[] b, int pos, int end, int depth)
        {
            if (depth > 12 || pos + 8 > end) return pos;
            int typ = ByteUtil.U16(b, pos);
            int op1 = ByteUtil.U16(b, pos + 2);
            int op2 = ByteUtil.U16(b, pos + 4);
            if (typ == 2)
            {
                if (pos + 10 > end) return pos;
                pos += 10;
            }
            else if (typ == 4)
            {
                if (pos + 12 > end) return pos;
                pos += 12;
            }
            else
            {
                pos += 8;
            }

            if (op1 == 0xFF)
            {
                if (op2 == 0xFF)
                {
                    pos = ParseCond(b, pos, end, depth + 1);
                    pos = ParseCond(b, pos, end, depth + 1);
                }
            }
            else if (op2 == 0xFF)
            {
                pos = ParseCond(b, pos, end, depth + 1);
            }
            return pos;
        }

        // ------------------------------------------------------------------ 编辑

        /// <summary>改文件头 A/B/C（不重建，直到 <see cref="Build"/>）。</summary>
        public void SetHeader(int a, int b, int c)
        {
            A = a & 0xFFFF;
            B = b & 0xFFFF;
            C = c & 0xFFFF;
        }

        /// <summary>替换一条记录的 payload（长度可变化；类型/arg 不变）。</summary>
        public void SetPayload(ShPabRecord rec, byte[] payload)
        {
            if (rec == null) throw new ArgumentNullException(nameof(rec));
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            if (payload.Length > 0xFFFF) throw new ArgumentOutOfRangeException(nameof(payload), "payload 不能超过 65535 B");
            rec.Payload = payload;
        }

        /// <summary>按 Big5 写文本记录（自动补 NUL；文本不允许内嵌 NUL）。</summary>
        public void SetText(ShPabRecord rec, string text)
        {
            if (rec == null) throw new ArgumentNullException(nameof(rec));
            if (!rec.IsText) throw new InvalidOperationException("该记录不是文本记录");
            if (text == null) text = string.Empty;
            if (text.IndexOf('\0') >= 0) throw new ArgumentException("文本不能包含 NUL", nameof(text));
            byte[] raw = TextCodec.Big5.GetBytes(text);
            string roundTrip = TextCodec.Big5.GetString(raw);
            if (!string.Equals(text, roundTrip, StringComparison.Ordinal))
                throw new ArgumentException("文本含 Big5(cp950) 无法表示的字符，游戏会显示成 '?'；请改用繁体字/全角符号", nameof(text));
            var payload = new byte[raw.Length + 1];
            Buffer.BlockCopy(raw, 0, payload, 0, raw.Length);
            payload[raw.Length] = 0;
            SetPayload(rec, payload);
        }

        /// <summary>按当前结构重建整个 PAB 字节数组（不写盘）。</summary>
        public byte[] Build()
        {
            if (!IsLoaded) throw new InvalidOperationException("PAB 未载入");

            var body = new MemoryStream();
            for (int i = 0; i < _segments.Count; i++)
            {
                ShPabSegment seg = _segments[i];
                var segBytes = new MemoryStream();
                byte[] head = new byte[SegmentHeaderSize];
                for (int k = 0; k < 8; k++) ByteUtil.SetU16(head, k * 2, seg.Header[k]);

                long len = SegmentHeaderSize + seg.ConditionLength;
                for (int k = 0; k < seg.Main.Count; k++) len += MainHeaderSize + seg.Main[k].Length;
                for (int k = 0; k < seg.Sub.Count; k++) len += SubHeaderSize + seg.Sub[k].Length;
                len += seg.Tail == null ? 0 : seg.Tail.Length;
                if (len > 0xFFFF) throw new InvalidOperationException("段 " + i + " 重建后超过 65535 B");
                ByteUtil.SetU16(head, 0, (int)len);
                segBytes.Write(head, 0, head.Length);

                if (seg.Condition != null && seg.Condition.Length > 0)
                    segBytes.Write(seg.Condition, 0, seg.Condition.Length);

                for (int k = 0; k < seg.Main.Count; k++)
                {
                    ShPabRecord rec = seg.Main[k];
                    byte[] h = new byte[MainHeaderSize];
                    ByteUtil.SetU16(h, 0, rec.Length);
                    ByteUtil.SetU16(h, 2, rec.Type);
                    ByteUtil.SetU16(h, 4, rec.Arg);
                    segBytes.Write(h, 0, h.Length);
                    if (rec.Length > 0) segBytes.Write(rec.Payload, 0, rec.Length);
                }
                for (int k = 0; k < seg.Sub.Count; k++)
                {
                    ShPabRecord rec = seg.Sub[k];
                    byte[] h = new byte[SubHeaderSize];
                    ByteUtil.SetU16(h, 0, rec.Length);
                    ByteUtil.SetU16(h, 2, rec.Type);
                    segBytes.Write(h, 0, h.Length);
                    if (rec.Length > 0) segBytes.Write(rec.Payload, 0, rec.Length);
                }
                if (seg.Tail != null && seg.Tail.Length > 0)
                    segBytes.Write(seg.Tail, 0, seg.Tail.Length);

                byte[] sb = segBytes.ToArray();
                body.Write(sb, 0, sb.Length);
            }

            byte[] data = body.ToArray();
            var result = new byte[HeaderSize + data.Length];
            result[0] = (byte)'P';
            result[1] = (byte)'A';
            result[2] = (byte)'S';
            ByteUtil.SetU32(result, 3, (uint)data.Length);
            ByteUtil.SetU16(result, 7, _segments.Count);
            ByteUtil.SetU16(result, 9, A);
            ByteUtil.SetU16(result, 11, B);
            ByteUtil.SetU16(result, 13, C);
            Buffer.BlockCopy(data, 0, result, HeaderSize, data.Length);
            return result;
        }

        /// <summary>备份 → 原子写 → 重读校验。返回 0 成功；-1 未载入/读写失败；-5 写后校验失败。</summary>
        public int Write(out string backupPath)
        {
            backupPath = null;
            if (!IsLoaded || string.IsNullOrEmpty(Path)) return -1;
            byte[] built;
            try { built = Build(); }
            catch (Exception) { return -1; }

            try
            {
                backupPath = FileIo.MakeSiblingBackup(Path);
                FileIo.WriteAtomic(Path, built);
                ShPab check;
                int rc = Load(Path, out check);
                if (rc != 0 || check == null) return -5;
                byte[] reread = check.Build();
                if (reread.Length != built.Length) return -5;
                for (int i = 0; i < built.Length; i++)
                    if (reread[i] != built[i]) return -5;
                return 0;
            }
            catch (IOException) { return -1; }
            catch (UnauthorizedAccessException) { return -1; }
            catch (ArgumentException) { return -1; }
        }

        // ------------------------------------------------------------------ 展示辅助

        /// <summary>记录类型名（界面/日志共用）。</summary>
        public static string TypeName(int type, bool isMain)
        {
            if (isMain)
            {
                switch (type)
                {
                    case 0x0C: return "设焦点/显形";
                    case 0x0D: return "对白";
                    case 0x0E: return "参数 E(X)";
                    case 0x0F: return "参数 F(Y)";
                    case 0x10: return "动作状态码";
                    case 0x11: return "动作位掩码";
                    case 0x12: return "BGM 模式";
                    case 0x13: return "播放 BGM";
                    case 0x14: return "SE 分组";
                    case 0x15: return "具名 SE";
                    default: return "主流 0x" + type.ToString("X2");
                }
            }
            switch (type)
            {
                case 0x1B: return "标志";
                case 0x1C: return "副流结束";
                case 0x1D: return "胜利结局文本";
                case 0x1E: return "失败结局文本";
                case 0x1F: return "限制回合文本";
                case 0x20: return "胜利条件文本";
                case 0x21: return "失败条件文本";
                case 0x23: return "回合上限";
                default: return "副流 0x" + type.ToString("X2");
            }
        }

        /// <summary>是否是编辑器支持直接改 Big5 文本的记录类型。</summary>
        public static bool IsTextType(int type, bool isMain)
        {
            if (isMain) return type == 0x0D || type == 0x15;
            return type == 0x1D || type == 0x1E || type == 0x1F || type == 0x20 || type == 0x21;
        }

        private static string AppendWarning(string old, string add)
        {
            if (string.IsNullOrEmpty(old)) return add;
            return old + "；" + add;
        }
    }
}
