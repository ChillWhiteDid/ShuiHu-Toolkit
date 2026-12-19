using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ShuiHuEdit.Core
{
    /// <summary>扩展特效包里的一帧。文件是宽×高的 8bpp 调色板索引字节。</summary>
    public sealed class ExtensionEffectFrame
    {
        public int Index { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public int AnchorX { get; set; }
        public int AnchorY { get; set; }
        public string RelativePath { get; set; }
    }

    /// <summary>扩展特效包里的一个自定义特效。</summary>
    public sealed class ExtensionEffect
    {
        public ExtensionEffect()
        {
            Frames = new List<ExtensionEffectFrame>();
        }

        public int EffectId { get; set; }
        public int Hit { get; set; }
        public string Name { get; set; }
        public string SoundRelativePath { get; set; }
        public List<ExtensionEffectFrame> Frames { get; private set; }
    }

    /// <summary>从外部素材包导入一个扩展特效的结果。</summary>
    public sealed class ExtensionEffectImportResult
    {
        public int NewEffectId { get; internal set; }
        public string Name { get; internal set; }
        public int FrameCount { get; internal set; }
        public int Hit { get; internal set; }
        public bool SoundCopied { get; internal set; }
        public string PackFilePath { get; internal set; }
        public string BackupPath { get; internal set; }
        public string SourceDirectory { get; internal set; }
    }

    /// <summary>
    /// 拓展特效独立包（A 方案）：<c>&lt;逻辑层 bin&gt;\effects-ext\pack.txt</c> 加
    /// <c>frames\</c>/<c>sound\</c>。原版 EFFECT.LIB / MAN.LIB 不参与写入。
    ///
    /// <para>文件格式（与 shuihu-hook 的运行期解析器一致）：</para>
    /// <code>
    /// version 1
    /// effect 61 hit=9 name=... sound=sound/61.wav
    /// frame 61 0 21 30 -34 44 frames/61/frame_00.idx
    /// </code>
    /// <para>帧文件是 width*height 字节的 8bpp 索引，0 = 透明。特效编号必须从原版
    /// EFFECT.LIB 表B 条数 + 1 开始连续递增；hook 会用这个顺序追加表B。</para>
    /// </summary>
    public sealed class EffectExtensionPack
    {
        public const string DirectoryName = "effects-ext";
        public const string ManifestFileName = "pack.txt";
        public const int MaxEffects = 64;
        public const int MaxFramesPerEffect = 512;
        public const int MaxFramesTotal = 4096;
        public const int MaxDimension = 512;

        public string DirectoryPath { get; private set; }
        public List<ExtensionEffect> Effects { get; private set; }

        public EffectExtensionPack()
        {
            Effects = new List<ExtensionEffect>();
        }

        public static string DirectoryForLogic(string logicDirectory)
        {
            if (string.IsNullOrEmpty(logicDirectory)) return null;
            return Path.Combine(logicDirectory, DirectoryName);
        }

        public static EffectExtensionPack Load(string packDirectory)
        {
            if (string.IsNullOrEmpty(packDirectory))
                throw new ArgumentNullException("packDirectory");
            var pack = new EffectExtensionPack { DirectoryPath = Path.GetFullPath(packDirectory) };
            string path = Path.Combine(pack.DirectoryPath, ManifestFileName);
            if (!File.Exists(path)) return pack;

            string[] lines = File.ReadAllLines(path, Encoding.UTF8);
            int framesTotal = 0;
            for (int li = 0; li < lines.Length; li++)
            {
                string raw = lines[li];
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                string[] tok = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (tok.Length == 0) continue;
                string cmd = tok[0];
                if (string.Equals(cmd, "version", StringComparison.OrdinalIgnoreCase))
                {
                    int version;
                    if (tok.Length != 2 || !int.TryParse(tok[1], NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out version) || version != 1)
                        throw new FormatException("pack.txt 第 " + (li + 1) + " 行: 版本必须为 1");
                    continue;
                }
                if (string.Equals(cmd, "effect", StringComparison.OrdinalIgnoreCase))
                {
                    if (tok.Length < 2) throw Error(li, "effect 行缺少编号");
                    int id;
                    if (!int.TryParse(tok[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out id) ||
                        id < 1 || id > 255)
                        throw Error(li, "effect 编号必须是 1..255");
                    if (pack.Effects.Count >= MaxEffects)
                        throw Error(li, "拓展特效数量超过上限 " + MaxEffects);
                    if (pack.Effects.Count > 0 &&
                        id != pack.Effects[pack.Effects.Count - 1].EffectId + 1)
                        throw Error(li, "effect 编号必须连续递增");
                    var effect = new ExtensionEffect { EffectId = id, Hit = 1 };
                    for (int i = 2; i < tok.Length; i++)
                    {
                        string t = tok[i];
                        if (t.Length > 0 && (t[0] == '#' || t[0] == ';')) break;
                        int eq = t.IndexOf('=');
                        if (eq <= 0) throw Error(li, "effect 附加项必须为 key=value");
                        string key = t.Substring(0, eq);
                        string value = t.Substring(eq + 1);
                        if (string.Equals(key, "hit", StringComparison.OrdinalIgnoreCase))
                        {
                            int hit;
                            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out hit) ||
                                hit < -32768 || hit > 32767)
                                throw Error(li, "hit 超出 i16 范围");
                            effect.Hit = hit;
                        }
                        else if (string.Equals(key, "name", StringComparison.OrdinalIgnoreCase))
                        {
                            effect.Name = value;
                        }
                        else if (string.Equals(key, "sound", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!IsSafeRelative(value)) throw Error(li, "sound 路径必须相对路径");
                            effect.SoundRelativePath = value;
                        }
                        else
                        {
                            throw Error(li, "未知的 effect 字段: " + key);
                        }
                    }
                    pack.Effects.Add(effect);
                    continue;
                }
                if (string.Equals(cmd, "frame", StringComparison.OrdinalIgnoreCase))
                {
                    if (tok.Length != 8) throw Error(li, "frame 行必须为 7 个参数");
                    int id, index, w, h, ax, ay;
                    if (!Parse(tok[1], out id) || !Parse(tok[2], out index) ||
                        !Parse(tok[3], out w) || !Parse(tok[4], out h) ||
                        !Parse(tok[5], out ax) || !Parse(tok[6], out ay))
                        throw Error(li, "frame 参数不是整数");
                    ExtensionEffect effect = Find(pack, id);
                    if (effect == null) throw Error(li, "frame 引用了未定义的 effect");
                    if (index < 0 || index != effect.Frames.Count)
                        throw Error(li, "帧序号必须从 0 连续递增");
                    if (w < 1 || w > MaxDimension || h < 1 || h > MaxDimension)
                        throw Error(li, "帧尺寸超出 1.." + MaxDimension);
                    if (ax < -32768 || ax > 32767 || ay < -32768 || ay > 32767)
                        throw Error(li, "锚点超出 i16 范围");
                    if (effect.Frames.Count >= MaxFramesPerEffect ||
                        framesTotal >= MaxFramesTotal)
                        throw Error(li, "帧数超过上限");
                    if (!IsSafeRelative(tok[7]))
                        throw Error(li, "帧文件必须为包内相对路径");
                    effect.Frames.Add(new ExtensionEffectFrame
                    {
                        Index = index,
                        Width = w,
                        Height = h,
                        AnchorX = ax,
                        AnchorY = ay,
                        RelativePath = tok[7]
                    });
                    framesTotal++;
                    continue;
                }
                throw Error(li, "未知命令: " + cmd);
            }
            foreach (ExtensionEffect effect in pack.Effects)
            {
                if (effect.Frames.Count == 0)
                    throw new FormatException("pack.txt: effect " + effect.EffectId + " 没有帧");
            }
            return pack;
        }

        public void Save(string packDirectory)
        {
            if (string.IsNullOrEmpty(packDirectory))
                throw new ArgumentNullException("packDirectory");
            string full = Path.GetFullPath(packDirectory);
            Directory.CreateDirectory(full);
            var sb = new StringBuilder();
            sb.AppendLine("version 1");
            int framesTotal = 0;
            for (int i = 0; i < Effects.Count; i++)
            {
                ExtensionEffect effect = Effects[i];
                ValidateEffect(effect);
                sb.Append("effect ").Append(effect.EffectId.ToString(CultureInfo.InvariantCulture))
                  .Append(" hit=").Append(effect.Hit.ToString(CultureInfo.InvariantCulture));
                if (!string.IsNullOrEmpty(effect.Name))
                    sb.Append(" name=").Append(effect.Name);
                if (!string.IsNullOrEmpty(effect.SoundRelativePath))
                    sb.Append(" sound=").Append(effect.SoundRelativePath);
                sb.AppendLine();
                for (int fi = 0; fi < effect.Frames.Count; fi++)
                {
                    ExtensionEffectFrame fr = effect.Frames[fi];
                    sb.Append("frame ").Append(effect.EffectId.ToString(CultureInfo.InvariantCulture))
                      .Append(' ').Append(fr.Index.ToString(CultureInfo.InvariantCulture))
                      .Append(' ').Append(fr.Width.ToString(CultureInfo.InvariantCulture))
                      .Append(' ').Append(fr.Height.ToString(CultureInfo.InvariantCulture))
                      .Append(' ').Append(fr.AnchorX.ToString(CultureInfo.InvariantCulture))
                      .Append(' ').Append(fr.AnchorY.ToString(CultureInfo.InvariantCulture))
                      .Append(' ').AppendLine(fr.RelativePath);
                    framesTotal++;
                    if (framesTotal > MaxFramesTotal) throw new InvalidOperationException("帧数超过上限");
                }
            }
            string path = Path.Combine(full, ManifestFileName);
            FileIo.WriteAtomic(path, new UTF8Encoding(false).GetBytes(sb.ToString()));
            DirectoryPath = full;
        }

        /// <summary>返回 null 表示通过；否则返回可展示的错误文本。</summary>
        public string ValidateAgainstEffectCount(int originalEffectCount)
        {
            if (originalEffectCount < 0) return "原版特效数量非法";
            if (Effects.Count > MaxEffects) return "拓展特效超过 " + MaxEffects + " 个";
            for (int i = 0; i < Effects.Count; i++)
            {
                int expected = originalEffectCount + 1 + i;
                if (Effects[i].EffectId != expected)
                    return "拓展特效编号必须从 " + (originalEffectCount + 1) +
                           " 开始连续递增；当前第 " + (i + 1) + " 个是 " + Effects[i].EffectId;
                if (expected > 255)
                    return "拓展特效编号超过技能字段上限 255";
            }
            return null;
        }

        /// <summary>
        /// 把拓展包合并进原版 EFFECT.LIB 的字节（与 shuihu-hook 启动时的合并布局一致），
        /// 仅供编辑器预览等只读场景使用；不写磁盘。帧会重新做 RLE-A 编码。
        /// </summary>
        public byte[] BuildMergedEffectLibrary(byte[] original)
        {
            if (original == null) throw new ArgumentNullException("original");
            if (original.Length < 15) throw new InvalidOperationException("EFFECT.LIB 头部不完整");
            if (string.IsNullOrEmpty(DirectoryPath))
                throw new InvalidOperationException("拓展特效包目录未加载");
            int originalCount = ReadU16(original, 5);
            int originalNb = ReadU16(original, 7);
            int originalNa = ReadU16(original, 9);
            long originalTblA = ReadU32(original, 11);
            if (originalCount <= 0 || originalNb <= 0 || originalTblA < 15 ||
                originalTblA > original.Length)
                throw new InvalidOperationException("EFFECT.LIB 头部字段非法");
            long originalTblB = originalTblA + (long)originalNa * 8;
            long originalEntryOff = originalTblB + (long)originalNb * 8;
            if (originalEntryOff + (long)originalCount * 19 != original.Length)
                throw new InvalidOperationException("EFFECT.LIB 布局不闭合");
            if (Effects.Count == 0) return (byte[])original.Clone();
            string fit = ValidateAgainstEffectCount(originalNb);
            if (fit != null) throw new InvalidOperationException(fit);

            int totalFrames = 0;
            for (int i = 0; i < Effects.Count; i++)
                totalFrames += Effects[i].Frames.Count;
            if (totalFrames <= 0 || totalFrames > MaxFramesTotal)
                throw new InvalidOperationException("拓展帧总数非法");
            int newCount = originalCount + totalFrames;
            int newNb = originalNb + Effects.Count;
            if (newCount > 65535 || newNb > 65535)
                throw new InvalidOperationException("合并后的条目数超过 u16");

            var payload = new MemoryStream();
            var newTableB = new MemoryStream();
            var newEntries = new MemoryStream();
            int frameOrdinal = 0;
            for (int ei = 0; ei < Effects.Count; ei++)
            {
                ExtensionEffect effect = Effects[ei];
                int first = originalCount + frameOrdinal;
                WriteU16Stream(newTableB, (ushort)first);
                WriteU16Stream(newTableB, (ushort)(first + effect.Frames.Count - 1));
                WriteU16Stream(newTableB, (ushort)effect.Frames.Count);
                WriteU16Stream(newTableB, 4);
                for (int fi = 0; fi < effect.Frames.Count; fi++)
                {
                    ExtensionEffectFrame fr = effect.Frames[fi];
                    long entryOffset = originalTblA + payload.Length;
                    if (entryOffset > uint.MaxValue)
                        throw new InvalidOperationException("帧数据偏移超过 u32");
                    byte[] raw = File.ReadAllBytes(Path.Combine(DirectoryPath,
                        fr.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
                    if (raw.Length != fr.Width * fr.Height)
                        throw new InvalidOperationException("拓展帧文件长度不符: " + fr.RelativePath);
                    byte[] encoded = EncodeRleA(raw, fr.Width, fr.Height);
                    payload.Write(encoded, 0, encoded.Length);
                    byte[] ent = new byte[19];
                    WriteU32(ent, 0, (uint)entryOffset);
                    WriteU16(ent, 4, (ushort)fr.Width);
                    WriteU16(ent, 6, (ushort)fr.Width);
                    WriteU16(ent, 8, (ushort)fr.Height);
                    WriteU16(ent, 10, unchecked((ushort)fr.AnchorX));
                    WriteU16(ent, 12, unchecked((ushort)fr.AnchorY));
                    ent[14] = 1;
                    WriteU32(ent, 15, (uint)encoded.Length);
                    newEntries.Write(ent, 0, ent.Length);
                    frameOrdinal++;
                }
            }
            if (frameOrdinal != totalFrames) throw new InvalidOperationException("帧序号异常");
            long payloadLen = payload.Length;
            long newTblA = originalTblA + payloadLen;
            if (newTblA > uint.MaxValue) throw new InvalidOperationException("表A 偏移超过 u32");
            long total = originalTblA - 15 + payloadLen + (long)originalNa * 8 +
                         (long)newNb * 8 + (long)newCount * 19 + 15;
            if (total > int.MaxValue) throw new InvalidOperationException("合并结果过大");

            byte[] outBytes = new byte[(int)total];
            Array.Copy(original, 0, outBytes, 0, 15);
            WriteU16(outBytes, 5, (ushort)newCount);
            WriteU16(outBytes, 7, (ushort)newNb);
            WriteU16(outBytes, 9, (ushort)originalNa);
            WriteU32(outBytes, 11, (uint)newTblA);
            int pos = 15;
            Array.Copy(original, 15, outBytes, pos, (int)originalTblA - 15);
            pos += (int)originalTblA - 15;
            Array.Copy(payload.ToArray(), 0, outBytes, pos, (int)payloadLen);
            pos += (int)payloadLen;
            if (originalNa > 0)
            {
                Array.Copy(original, (int)originalTblA, outBytes, pos, originalNa * 8);
                pos += originalNa * 8;
            }
            Array.Copy(original, (int)originalTblB, outBytes, pos, originalNb * 8);
            pos += originalNb * 8;
            byte[] tb = newTableB.ToArray();
            Array.Copy(tb, 0, outBytes, pos, tb.Length);
            pos += tb.Length;
            Array.Copy(original, (int)originalEntryOff, outBytes, pos, originalCount * 19);
            pos += originalCount * 19;
            byte[] ents = newEntries.ToArray();
            Array.Copy(ents, 0, outBytes, pos, ents.Length);
            pos += ents.Length;
            if (pos != outBytes.Length) throw new InvalidOperationException("合并结果长度不闭合");
            return outBytes;
        }

        private static int ReadU16(byte[] data, int offset)
        {
            return data[offset] | (data[offset + 1] << 8);
        }

        private static uint ReadU32(byte[] data, int offset)
        {
            return (uint)(data[offset] | (data[offset + 1] << 8) |
                          (data[offset + 2] << 16) | (data[offset + 3] << 24));
        }

        private static void WriteU16(byte[] data, int offset, ushort value)
        {
            data[offset] = (byte)(value & 0xFF);
            data[offset + 1] = (byte)(value >> 8);
        }

        private static void WriteU32(byte[] data, int offset, uint value)
        {
            data[offset] = (byte)(value & 0xFF);
            data[offset + 1] = (byte)((value >> 8) & 0xFF);
            data[offset + 2] = (byte)((value >> 16) & 0xFF);
            data[offset + 3] = (byte)((value >> 24) & 0xFF);
        }

        private static void WriteU16Stream(MemoryStream ms, ushort value)
        {
            ms.WriteByte((byte)(value & 0xFF));
            ms.WriteByte((byte)(value >> 8));
        }

        private static byte[] EncodeRleA(byte[] src, int width, int height)
        {
            var output = new MemoryStream(width * height + 16);
            byte[] row = new byte[width];
            for (int y = 0; y < height; y++)
            {
                Buffer.BlockCopy(src, y * width, row, 0, width);
                int x = 0;
                while (x < width)
                {
                    byte v = row[x];
                    int run = 1;
                    while (x + run < width && run < 63 && row[x + run] == v) run++;
                    if (run == 1 && v < 0xC0)
                    {
                        output.WriteByte(v);
                    }
                    else
                    {
                        output.WriteByte((byte)(0xC0 | run));
                        output.WriteByte(v);
                    }
                    x += run;
                }
            }
            return output.ToArray();
        }

        /// <summary>
        /// 从“导出特效修改素材”文件夹导入一个特效。读取 manifest.json 与
        /// frames_rgba PNG，做精确调色板映射后写入扩展包。<paramref name="sourceDirectory"/>
        /// 不被修改；<paramref name="packDirectory"/> 里已有内容也只在末尾追加。
        /// </summary>
        public static ExtensionEffectImportResult ImportFromExportFolder(
            string packDirectory, string sourceDirectory, int originalEffectCount,
            string palettePath)
        {
            if (string.IsNullOrEmpty(packDirectory)) throw new ArgumentNullException("packDirectory");
            if (string.IsNullOrEmpty(sourceDirectory)) throw new ArgumentNullException("sourceDirectory");
            if (!Directory.Exists(sourceDirectory))
                throw new DirectoryNotFoundException("素材目录不存在: " + sourceDirectory);
            string manifestPath = Path.Combine(sourceDirectory, "manifest.json");
            if (!File.Exists(manifestPath))
                throw new FileNotFoundException("素材目录缺少 manifest.json", manifestPath);
            if (string.IsNullOrEmpty(palettePath) || !File.Exists(palettePath))
                throw new FileNotFoundException("找不到 DEFAULT.PAL", palettePath);

            EffectExtensionPack pack = Load(packDirectory);
            string baseError = pack.ValidateAgainstEffectCount(originalEffectCount);
            if (baseError != null) throw new InvalidOperationException(baseError);
            if (pack.Effects.Count >= MaxEffects)
                throw new InvalidOperationException("拓展特效数量已达到上限 " + MaxEffects);
            int newId = originalEffectCount + 1 + pack.Effects.Count;
            if (newId > 255) throw new InvalidOperationException("拓展特效编号超过 255");

            MiniJsonValue root = MiniJsonParser.Parse(File.ReadAllText(manifestPath, Encoding.UTF8));
            MiniJsonValue framesNode = root.Get("frames");
            if (framesNode == null || framesNode.Type != MiniJsonValue.Kind.Array ||
                framesNode.Items.Count == 0)
                throw new FormatException("manifest.json 没有 frames");
            if (framesNode.Items.Count > MaxFramesPerEffect)
                throw new InvalidOperationException("帧数超过上限 " + MaxFramesPerEffect);

            MiniJsonValue hitNode = root.Get("hitTiming");
            int hit = hitNode != null ? hitNode.GetInt("rawValue", 1) : 1;
            if (hit < -32768 || hit > 32767) throw new FormatException("hitTiming.rawValue 超出 i16");

            string skillName = root.Get("target") != null
                ? root.Get("target").GetString("skillName", null) : null;
            int sourceEffectId = root.Get("source") != null ? root.Get("source").GetInt("effectId", 0) : 0;
            string soundRelative = root.Get("sound") != null
                ? root.Get("sound").GetString("packagedFile", null) : null;

            var frames = new List<ExtensionEffectFrame>();
            var rawFrames = new List<byte[]>();
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < framesNode.Items.Count; i++)
            {
                MiniJsonValue fn = framesNode.Items[i];
                int index = fn.GetInt("index", i);
                int w = fn.GetInt("width", 0);
                int h = fn.GetInt("height", 0);
                int ax = fn.GetInt("anchorX", 0);
                int ay = fn.GetInt("anchorY", 0);
                string file = fn.GetString("fileRgba", null);
                if (index != i) throw new FormatException("manifest.json 的帧 index 必须从 0 连续递增");
                if (w < 1 || w > MaxDimension || h < 1 || h > MaxDimension)
                    throw new FormatException("第 " + i + " 帧尺寸非法");
                if (ax < -32768 || ax > 32767 || ay < -32768 || ay > 32767)
                    throw new FormatException("第 " + i + " 帧锚点超出 i16");
                if (!IsSafeRelative(file)) throw new FormatException("第 " + i + " 帧 fileRgba 非法");
                string fullFrame = Path.Combine(sourceDirectory, file.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(fullFrame)) throw new FileNotFoundException("找不到帧图", fullFrame);
                string baseName = Path.GetFileName(fullFrame);
                if (!usedNames.Add(baseName))
                    throw new FormatException("帧文件名重复");
                rawFrames.Add(ReadRgbaFrame(fullFrame, palettePath, w, h));
                frames.Add(new ExtensionEffectFrame
                {
                    Index = index,
                    Width = w,
                    Height = h,
                    AnchorX = ax,
                    AnchorY = ay,
                    RelativePath = "frames/" + newId.ToString(CultureInfo.InvariantCulture) +
                                   "/frame_" + i.ToString("D2", CultureInfo.InvariantCulture) + ".idx"
                });
            }

            string name = !string.IsNullOrEmpty(skillName)
                ? skillName + "_fx" + (sourceEffectId > 0 ? sourceEffectId.ToString(CultureInfo.InvariantCulture) : newId.ToString(CultureInfo.InvariantCulture))
                : "fx_" + newId.ToString(CultureInfo.InvariantCulture);
            name = SanitizeToken(name) + "_" + newId.ToString(CultureInfo.InvariantCulture);
            if (name.Length > 95) name = name.Substring(0, 95);

            var effect = new ExtensionEffect
            {
                EffectId = newId,
                Hit = hit,
                Name = name
            };
            for (int i = 0; i < frames.Count; i++)
            {
                frames[i].RelativePath = "frames/" + newId.ToString(CultureInfo.InvariantCulture) +
                                         "/frame_" + i.ToString("D2", CultureInfo.InvariantCulture) + ".idx";
                effect.Frames.Add(frames[i]);
            }

            string packPath = Path.Combine(Path.GetFullPath(packDirectory), ManifestFileName);
            string backupPath = File.Exists(packPath) ? FileIo.MakeSiblingBackup(packPath) : null;
            string frameDir = Path.Combine(Path.GetFullPath(packDirectory), "frames",
                                           newId.ToString(CultureInfo.InvariantCulture));
            string soundCopiedRelative = null;
            string soundDest = null;
            bool frameDirCreated = false;
            bool soundCopied = false;
            try
            {
                if (Directory.Exists(frameDir))
                    throw new InvalidOperationException("目标帧目录已存在: " + frameDir);
                Directory.CreateDirectory(frameDir);
                frameDirCreated = true;
                for (int i = 0; i < frames.Count; i++)
                {
                    string dest = Path.Combine(packDirectory,
                        frames[i].RelativePath.Replace('/', Path.DirectorySeparatorChar));
                    File.WriteAllBytes(dest, rawFrames[i]);
                }
                if (!string.IsNullOrEmpty(soundRelative))
                {
                    if (!IsSafeRelative(soundRelative))
                        throw new FormatException("sound.packagedFile 必须是相对路径");
                    string soundSource = Path.Combine(sourceDirectory,
                        soundRelative.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(soundSource))
                        throw new FileNotFoundException("manifest.json 声明的音效不存在", soundSource);
                    string ext = Path.GetExtension(soundSource);
                    if (string.IsNullOrEmpty(ext)) ext = ".wav";
                    string soundDir = Path.Combine(Path.GetFullPath(packDirectory), "sound");
                    Directory.CreateDirectory(soundDir);
                    soundDest = Path.Combine(soundDir, newId.ToString(CultureInfo.InvariantCulture) + ext);
                    if (File.Exists(soundDest))
                        throw new InvalidOperationException("目标音效文件已存在: " + soundDest);
                    File.Copy(soundSource, soundDest);
                    soundCopied = true;
                    soundCopiedRelative = "sound/" + newId.ToString(CultureInfo.InvariantCulture) + ext;
                    effect.SoundRelativePath = soundCopiedRelative;
                }
                pack.Effects.Add(effect);
                pack.Save(packDirectory);
            }
            catch
            {
                try { if (soundCopied && soundDest != null) File.Delete(soundDest); } catch { }
                try { if (frameDirCreated && Directory.Exists(frameDir)) Directory.Delete(frameDir, true); } catch { }
                try
                {
                    string temp = packPath + ".tmp";
                    if (File.Exists(temp)) File.Delete(temp);
                }
                catch { }
                throw;
            }

            return new ExtensionEffectImportResult
            {
                NewEffectId = newId,
                Name = name,
                FrameCount = frames.Count,
                Hit = hit,
                SoundCopied = soundCopiedRelative != null,
                PackFilePath = packPath,
                BackupPath = backupPath,
                SourceDirectory = Path.GetFullPath(sourceDirectory)
            };
        }

        private static ExtensionEffect Find(EffectExtensionPack pack, int id)
        {
            for (int i = 0; i < pack.Effects.Count; i++)
                if (pack.Effects[i].EffectId == id) return pack.Effects[i];
            return null;
        }

        private static FormatException Error(int lineIndex, string message)
        {
            return new FormatException("pack.txt 第 " + (lineIndex + 1) + " 行: " + message);
        }

        private static bool Parse(string text, out int value)
        {
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        private static bool IsSafeRelative(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            if (path[0] == '/' || path[0] == '\\') return false;
            if (path.IndexOf(':') >= 0) return false;
            if (path.IndexOf("..", StringComparison.Ordinal) >= 0) return false;
            if (path.IndexOfAny(new[] { ' ', '\t', '\r', '\n', '#', ';' }) >= 0) return false;
            return path.Length < 240;
        }

        private static void ValidateEffect(ExtensionEffect effect)
        {
            if (effect == null) throw new ArgumentNullException("effect");
            if (effect.EffectId < 1 || effect.EffectId > 255)
                throw new InvalidOperationException("effect 编号越界");
            if (effect.Hit < -32768 || effect.Hit > 32767)
                throw new InvalidOperationException("hit 越界");
            if (effect.Frames.Count == 0 || effect.Frames.Count > MaxFramesPerEffect)
                throw new InvalidOperationException("帧数越界");
            for (int i = 0; i < effect.Frames.Count; i++)
            {
                ExtensionEffectFrame fr = effect.Frames[i];
                if (fr.Index != i) throw new InvalidOperationException("帧序号不连续");
                if (fr.Width < 1 || fr.Width > MaxDimension ||
                    fr.Height < 1 || fr.Height > MaxDimension)
                    throw new InvalidOperationException("帧尺寸越界");
                if (fr.AnchorX < -32768 || fr.AnchorX > 32767 ||
                    fr.AnchorY < -32768 || fr.AnchorY > 32767)
                    throw new InvalidOperationException("帧锚点越界");
                if (!IsSafeRelative(fr.RelativePath))
                    throw new InvalidOperationException("帧路径非法: " + fr.RelativePath);
            }
            if (!string.IsNullOrEmpty(effect.SoundRelativePath) && !IsSafeRelative(effect.SoundRelativePath))
                throw new InvalidOperationException("音效路径非法");
            if (ContainsWhitespace(effect.Name))
                throw new InvalidOperationException("特效名称不能含空白");
            if (!string.IsNullOrEmpty(effect.Name) &&
                effect.Name.IndexOfAny(new[] { '=', '#', ';' }) >= 0)
                throw new InvalidOperationException("特效名称不能含 = / # / ;");
        }

        private static bool ContainsWhitespace(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
                if (char.IsWhiteSpace(s[i])) return true;
            return false;
        }

        private static string SanitizeToken(string s)
        {
            if (string.IsNullOrEmpty(s)) return "fx";
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsWhiteSpace(c) || c == '#' || c == ';' || c == '=' || c == '\\' || c == '/')
                    sb.Append('_');
                else if (!char.IsControl(c))
                    sb.Append(c);
            }
            return sb.Length == 0 ? "fx" : sb.ToString();
        }

        private static byte[] ReadRgbaFrame(string pngPath, string palettePath, int width, int height)
        {
            ShPal pal;
            if (ShPal.Load(palettePath, out pal) != 0 || pal == null || pal.Rgb == null ||
                pal.Rgb.Length < 768)
                throw new InvalidOperationException("无法读取调色板: " + palettePath);
            var colorToIndex = new Dictionary<int, byte>();
            for (int idx = 1; idx < 256; idx++)
            {
                int c = idx * 3;
                int rgb = (pal.Rgb[c] << 16) | (pal.Rgb[c + 1] << 8) | pal.Rgb[c + 2];
                if (!colorToIndex.ContainsKey(rgb)) colorToIndex[rgb] = (byte)idx;
            }

            byte[] result = new byte[width * height];
            using (var file = new Bitmap(pngPath))
            {
                if (file.Width != width || file.Height != height)
                    throw new InvalidOperationException(
                        "帧图尺寸不符: " + pngPath + " 实际 " + file.Width + "×" + file.Height +
                        "，manifest 为 " + width + "×" + height);
                Bitmap argb = null;
                Bitmap src = file;
                try
                {
                    if (file.PixelFormat != PixelFormat.Format32bppArgb)
                    {
                        argb = file.Clone(new Rectangle(0, 0, width, height), PixelFormat.Format32bppArgb);
                        src = argb;
                    }
                    var rect = new Rectangle(0, 0, width, height);
                    BitmapData data = src.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    try
                    {
                        int stride = data.Stride;
                        byte[] row = new byte[stride];
                        for (int y = 0; y < height; y++)
                        {
                            Marshal.Copy(new IntPtr(data.Scan0.ToInt64() + (long)y * stride), row, 0, stride);
                            for (int x = 0; x < width; x++)
                            {
                                int o = x * 4;
                                int b = row[o], g = row[o + 1], r = row[o + 2], a = row[o + 3];
                                if (a == 0) { result[y * width + x] = 0; continue; }
                                if (a != 255)
                                    throw new InvalidOperationException(
                                        "帧图含半透明像素: " + pngPath + " @(" + x + "," + y + ") alpha=" + a);
                                int rgb = (r << 16) | (g << 8) | b;
                                byte index;
                                if (!colorToIndex.TryGetValue(rgb, out index))
                                    throw new InvalidOperationException(
                                        "帧图颜色不在 DEFAULT.PAL 中: " + pngPath + " @(" + x + "," + y +
                                        ") #" + rgb.ToString("X6", CultureInfo.InvariantCulture));
                                result[y * width + x] = index;
                            }
                        }
                    }
                    finally
                    {
                        src.UnlockBits(data);
                    }
                }
                finally
                {
                    if (argb != null) argb.Dispose();
                }
            }
            return result;
        }
    }
}
