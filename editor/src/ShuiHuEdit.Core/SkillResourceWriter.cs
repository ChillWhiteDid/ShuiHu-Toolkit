using System;
using System.Collections.Generic;
using System.IO;

namespace ShuiHuEdit.Core
{
    /// <summary>
    /// 追加 MAN 动作组 / EFFECT 特效到现有 LIB 文件（I-04 资源写入数据层）。
    ///
    /// <para>这是 <c>tools\man-effect-pack.ps1</c> 的 C# 移植，并增加编辑器统一的
    /// “备份 → 原子替换 → 重读校验”流程。首期只做追加：MAN 复制现有动作组帧，
    /// EFFECT 生成测试图形帧；不修改原条目、不重排编号、不做美术资源导入。</para>
    ///
    /// <para>新动作组索引 = 追加前该 class 中同动作码组数；新特效号 = 追加前表B项数 + 1。
    /// MAN 新组的四个朝向帧来自源组；EFFECT 新帧尺寸取当前条目 0，编码为 RLE-A。</para>
    /// </summary>
    public static class SkillResourceWriter
    {
        private const int HeaderSize = 15;
        private const int EntrySize = 19;
        private const int TableItemSize = 8;

        /// <summary>
        /// 追加一个 MAN 动作组（写回 <paramref name="path"/>）。先备份同目录
        /// <c>MAN.LIB_时间戳.bak</c>，再原子替换，最后重读校验。
        /// </summary>
        /// <param name="path">MAN.LIB 路径。</param>
        /// <param name="classIndex">目标形象类（MAN 表A 下标）。</param>
        /// <param name="actionCode">新组动作码（技能用 0）。</param>
        /// <param name="sourceGroupIndex">复制源的“同动作码组序号”（从 0 起；-1 = 最后一个匹配组）。</param>
        public static ManActionAppendResult AppendManActionGroup(string path, int classIndex,
                                                                 int actionCode, int sourceGroupIndex)
        {
            string full = Path.GetFullPath(path);
            byte[] source = File.ReadAllBytes(full);

            ManActionAppendResult info;
            byte[] output = BuildManActionGroup(source, classIndex, actionCode, sourceGroupIndex, out info);

            string backup = FileIo.MakeSiblingBackup(full);
            try
            {
                FileIo.WriteAtomic(full, output);
                ValidateManAppend(full, classIndex, actionCode, info.NewActionGroupIndex + 1);
            }
            catch (Exception ex)
            {
                TryRestore(full, backup);
                throw new IOException("追加 MAN 动作组失败或写入后校验失败，已尝试从备份恢复：" + ex.Message, ex);
            }

            info.FilePath = full;
            info.BackupPath = backup;
            return info;
        }

        /// <summary>
        /// 追加一个 EFFECT 特效（写回 <paramref name="path"/>）。先备份同目录
        /// <c>EFFECT.LIB_时间戳.bak</c>，再原子替换，最后重读校验。
        /// </summary>
        /// <param name="path">EFFECT.LIB 路径。</param>
        /// <param name="frames">新特效帧数（1..255；测试图形）。</param>
        public static EffectAppendResult AppendEffect(string path, int frames)
        {
            string full = Path.GetFullPath(path);
            byte[] source = File.ReadAllBytes(full);

            EffectAppendResult info;
            byte[] output = BuildEffect(source, frames, out info);

            string backup = FileIo.MakeSiblingBackup(full);
            try
            {
                FileIo.WriteAtomic(full, output);
                ValidateEffectAppend(full, info.NewEffectId, frames);
            }
            catch (Exception ex)
            {
                TryRestore(full, backup);
                throw new IOException("追加 EFFECT 特效失败或写入后校验失败，已尝试从备份恢复：" + ex.Message, ex);
            }

            info.FilePath = full;
            info.BackupPath = backup;
            return info;
        }

        /// <summary>
        /// 纯计算：把 MAN 中的新动作组追加到字节数组。不写盘、不备份。
        /// <paramref name="info"/> 中的 FilePath/BackupPath 为空。
        /// </summary>
        public static byte[] BuildManActionGroup(byte[] source, int classIndex, int actionCode,
                                                 int sourceGroupIndex, out ManActionAppendResult info)
        {
            info = new ManActionAppendResult
            {
                ClassIndex = classIndex,
                ActionCode = actionCode,
                SourceGroupIndex = sourceGroupIndex
            };

            LibLayout src = LibLayout.Parse(source);
            if (src.Na < 1) throw new InvalidOperationException("MAN.LIB 没有表A（职业表）");
            if (classIndex < 0 || classIndex >= src.Na)
                throw new ArgumentOutOfRangeException("classIndex", "职业越界: " + classIndex);
            if (actionCode < 0 || actionCode > 65535)
                throw new ArgumentOutOfRangeException("actionCode", "动作码越界: " + actionCode);

            int classOff = src.TableAOffset + classIndex * TableItemSize;
            int firstSeg = ByteUtil.U16(source, classOff);
            int lastSeg = ByteUtil.U16(source, classOff + 2);
            int segCount = ByteUtil.U16(source, classOff + 4);
            if (segCount != lastSeg - firstSeg + 1)
                throw new InvalidOperationException("MAN 表A 的组区间与数量不一致：class " + classIndex);
            if (segCount <= 0 || lastSeg >= src.Nb || (segCount % 4) != 0)
                throw new InvalidOperationException("MAN 表A 的段区间非法：class " + classIndex);

            var actionCodes = new List<int>();
            for (int g = firstSeg; g <= lastSeg; g += 4)
            {
                int a0 = ByteUtil.U16(source, src.TableBOff + g * TableItemSize + 6);
                for (int f = 1; f < 4; f++)
                {
                    if (ByteUtil.U16(source, src.TableBOff + (g + f) * TableItemSize + 6) != a0)
                        throw new InvalidOperationException("动作组四个朝向的动作码不一致：segment " + g);
                }
                actionCodes.Add(a0);
            }

            var matching = new List<int>();
            for (int i = 0; i < actionCodes.Count; i++)
            {
                if (actionCodes[i] == actionCode) matching.Add(i);
            }
            if (matching.Count == 0)
                throw new InvalidOperationException("该职业没有动作码 " + actionCode + " 的现有动作组");
            if (sourceGroupIndex < 0) sourceGroupIndex = matching.Count - 1;
            if (sourceGroupIndex >= matching.Count)
                throw new ArgumentOutOfRangeException("sourceGroupIndex",
                    "源动作组越界（该动作码共 " + matching.Count + " 组）");

            int sourceGroup = matching[sourceGroupIndex];
            int sourceSeg = firstSeg + sourceGroup * 4;
            info.SourceGroupIndex = sourceGroupIndex;
            info.SourceSegment = sourceSeg;
            info.NewActionGroupIndex = matching.Count;

            var newPayload = new List<byte>();
            var newEntryBytes = new List<byte>();
            var newGroupSeg = new byte[4 * TableItemSize];

            for (int d = 0; d < 4; d++)
            {
                int seg = sourceSeg + d;
                int bo = src.TableBOff + seg * TableItemSize;
                int srcFirst = ByteUtil.U16(source, bo);
                int srcLast = ByteUtil.U16(source, bo + 2);
                int srcCount = ByteUtil.U16(source, bo + 4);
                if (srcCount <= 0 || srcCount != srcLast - srcFirst + 1)
                    throw new InvalidOperationException("源动作组的段计数不一致：segment " + seg);
                if (srcFirst < 0 || srcLast >= src.Count)
                    throw new InvalidOperationException("源动作组的条目越界：segment " + seg);

                int newFirst = src.Count + newEntryBytes.Count / EntrySize;
                for (int e = srcFirst; e <= srcLast; e++)
                {
                    int eo = src.EntryOff + e * EntrySize;
                    long srcOff = ByteUtil.U32(source, eo);
                    long srcLen = ByteUtil.U32(source, eo + 15);
                    if (srcOff < HeaderSize || srcLen <= 0 || srcOff + srcLen > src.TableAOffset)
                        throw new InvalidOperationException("源 MAN 条目的载荷区间非法：entry " + e);

                    int newOff = src.TableAOffset + newPayload.Count;
                    var desc = new byte[EntrySize];
                    Buffer.BlockCopy(source, eo, desc, 0, EntrySize);
                    ByteUtil.SetU32(desc, 0, (uint)newOff);
                    newEntryBytes.AddRange(desc);

                    var payload = new byte[(int)srcLen];
                    Buffer.BlockCopy(source, (int)srcOff, payload, 0, (int)srcLen);
                    newPayload.AddRange(payload);
                }

                int newLast = src.Count + newEntryBytes.Count / EntrySize - 1;
                ByteUtil.SetU16(newGroupSeg, d * TableItemSize + 0, newFirst);
                ByteUtil.SetU16(newGroupSeg, d * TableItemSize + 2, newLast);
                ByteUtil.SetU16(newGroupSeg, d * TableItemSize + 4, srcCount);
                ByteUtil.SetU16(newGroupSeg, d * TableItemSize + 6, actionCode);
            }

            int newTblAOffset = src.TableAOffset + newPayload.Count;
            var newTableA = new byte[src.Na * TableItemSize];
            Buffer.BlockCopy(source, src.TableAOffset, newTableA, 0, newTableA.Length);
            for (int i = 0; i < src.Na; i++)
            {
                int ao = i * TableItemSize;
                if (i == classIndex)
                {
                    ByteUtil.SetU16(newTableA, ao + 2, lastSeg + 4);
                    ByteUtil.SetU16(newTableA, ao + 4, segCount + 4);
                }
                else if (i > classIndex)
                {
                    ByteUtil.SetU16(newTableA, ao,
                        ByteUtil.U16(newTableA, ao) + 4);
                    ByteUtil.SetU16(newTableA, ao + 2,
                        ByteUtil.U16(newTableA, ao + 2) + 4);
                }
            }

            int insertIndex = lastSeg + 1;
            var newTableB = new byte[(src.Nb + 4) * TableItemSize];
            Buffer.BlockCopy(source, src.TableBOff, newTableB, 0, insertIndex * TableItemSize);
            Buffer.BlockCopy(newGroupSeg, 0, newTableB, insertIndex * TableItemSize, newGroupSeg.Length);
            Buffer.BlockCopy(source, src.TableBOff + insertIndex * TableItemSize,
                             newTableB, (insertIndex + 4) * TableItemSize,
                             (src.Nb - insertIndex) * TableItemSize);

            var newEntries = new byte[src.Count * EntrySize + newEntryBytes.Count];
            Buffer.BlockCopy(source, src.EntryOff, newEntries, 0, src.Count * EntrySize);
            Buffer.BlockCopy(newEntryBytes.ToArray(), 0, newEntries, src.Count * EntrySize, newEntryBytes.Count);

            int newCount = src.Count + newEntryBytes.Count / EntrySize;
            int newNb = src.Nb + 4;
            if (newCount > 65535 || newNb > 65535)
                throw new InvalidOperationException("追加后条目数或表B 条数超过 u16 上限");

            long total = (long)HeaderSize + src.PayloadLen + newPayload.Count +
                         (long)(src.Na + newNb) * TableItemSize + newEntries.Length;
            if (total > int.MaxValue)
                throw new InvalidOperationException("追加后 LIB 文件过大");

            var outBytes = new byte[(int)total];
            Buffer.BlockCopy(source, 0, outBytes, 0, HeaderSize);
            ByteUtil.SetU16(outBytes, 5, newCount);
            ByteUtil.SetU16(outBytes, 7, newNb);
            ByteUtil.SetU16(outBytes, 9, src.Na);
            ByteUtil.SetU32(outBytes, 11, (uint)newTblAOffset);

            int p = HeaderSize;
            Buffer.BlockCopy(source, HeaderSize, outBytes, p, src.PayloadLen);
            p += src.PayloadLen;
            Buffer.BlockCopy(newPayload.ToArray(), 0, outBytes, p, newPayload.Count);
            p += newPayload.Count;
            Buffer.BlockCopy(newTableA, 0, outBytes, p, newTableA.Length);
            p += newTableA.Length;
            Buffer.BlockCopy(newTableB, 0, outBytes, p, newTableB.Length);
            p += newTableB.Length;
            Buffer.BlockCopy(newEntries, 0, outBytes, p, newEntries.Length);
            p += newEntries.Length;
            if (p != outBytes.Length) throw new InvalidOperationException("MAN 输出长度不自洽");

            info.EntryCountBefore = src.Count;
            info.EntryCountAfter = newCount;
            info.TableBItemCountBefore = src.Nb;
            info.TableBItemCountAfter = newNb;
            info.SourceGroupIndex = sourceGroupIndex;
            info.FileSizeBefore = source.Length;
            info.FileSizeAfter = outBytes.Length;
            return outBytes;
        }

        /// <summary>
        /// 纯计算：把 EFFECT 的测试特效帧追加到字节数组。不写盘、不备份。
        /// <paramref name="info"/> 中的 FilePath/BackupPath 为空。
        /// </summary>
        public static byte[] BuildEffect(byte[] source, int frames, out EffectAppendResult info)
        {
            info = new EffectAppendResult { Frames = frames };
            if (frames < 1 || frames > 255)
                throw new ArgumentOutOfRangeException("frames", "帧数必须在 1..255 之间");

            LibLayout src = LibLayout.Parse(source);
            if (src.Count < 1) throw new InvalidOperationException("EFFECT.LIB 没有参考条目");

            int refOff = src.EntryOff;
            int refW = ByteUtil.U16(source, refOff + 4);
            int refH = ByteUtil.U16(source, refOff + 8);
            if (refW <= 0 || refH <= 0 || refW > 512 || refH > 512)
                throw new InvalidOperationException("EFFECT 参考条目尺寸非法: " + refW + "x" + refH);

            var refDesc = new byte[EntrySize];
            Buffer.BlockCopy(source, refOff, refDesc, 0, EntrySize);
            var newPayload = new List<byte>();
            var newEntryBytes = new List<byte>();

            for (int f = 0; f < frames; f++)
            {
                byte[] pixels = MakeEffectPixels(refW, refH, f, frames);
                byte[] payload = EncodeRleA(pixels, refW, refH);
                var desc = new byte[EntrySize];
                Buffer.BlockCopy(refDesc, 0, desc, 0, EntrySize);
                ByteUtil.SetU32(desc, 0, (uint)(src.TableAOffset + newPayload.Count));
                desc[14] = 1;
                ByteUtil.SetU32(desc, 15, (uint)payload.Length);
                newEntryBytes.AddRange(desc);
                newPayload.AddRange(payload);
            }

            int newTblAOffset = src.TableAOffset + newPayload.Count;
            var newTableA = new byte[src.Na * TableItemSize];
            if (src.Na > 0)
                Buffer.BlockCopy(source, src.TableAOffset, newTableA, 0, newTableA.Length);

            var newTableB = new byte[(src.Nb + 1) * TableItemSize];
            Buffer.BlockCopy(source, src.TableBOff, newTableB, 0, src.Nb * TableItemSize);
            int newB = src.Nb * TableItemSize;
            ByteUtil.SetU16(newTableB, newB + 0, src.Count);
            ByteUtil.SetU16(newTableB, newB + 2, src.Count + frames - 1);
            ByteUtil.SetU16(newTableB, newB + 4, frames);
            ByteUtil.SetU16(newTableB, newB + 6, 4);

            var newEntries = new byte[src.Count * EntrySize + newEntryBytes.Count];
            Buffer.BlockCopy(source, src.EntryOff, newEntries, 0, src.Count * EntrySize);
            Buffer.BlockCopy(newEntryBytes.ToArray(), 0, newEntries, src.Count * EntrySize, newEntryBytes.Count);

            int newCount = src.Count + frames;
            int newNb = src.Nb + 1;
            if (newCount > 65535 || newNb > 65535)
                throw new InvalidOperationException("追加后条目数或表B 条数超过 u16 上限");

            long total = (long)HeaderSize + src.PayloadLen + newPayload.Count +
                         (long)(src.Na + newNb) * TableItemSize + newEntries.Length;
            if (total > int.MaxValue)
                throw new InvalidOperationException("追加后 LIB 文件过大");

            var outBytes = new byte[(int)total];
            Buffer.BlockCopy(source, 0, outBytes, 0, HeaderSize);
            ByteUtil.SetU16(outBytes, 5, newCount);
            ByteUtil.SetU16(outBytes, 7, newNb);
            ByteUtil.SetU16(outBytes, 9, src.Na);
            ByteUtil.SetU32(outBytes, 11, (uint)newTblAOffset);

            int p = HeaderSize;
            Buffer.BlockCopy(source, HeaderSize, outBytes, p, src.PayloadLen);
            p += src.PayloadLen;
            Buffer.BlockCopy(newPayload.ToArray(), 0, outBytes, p, newPayload.Count);
            p += newPayload.Count;
            Buffer.BlockCopy(newTableA, 0, outBytes, p, newTableA.Length);
            p += newTableA.Length;
            Buffer.BlockCopy(newTableB, 0, outBytes, p, newTableB.Length);
            p += newTableB.Length;
            Buffer.BlockCopy(newEntries, 0, outBytes, p, newEntries.Length);
            p += newEntries.Length;
            if (p != outBytes.Length) throw new InvalidOperationException("EFFECT 输出长度不自洽");

            info.NewEffectId = src.Nb + 1;
            info.FrameWidth = refW;
            info.FrameHeight = refH;
            info.EntryCountBefore = src.Count;
            info.EntryCountAfter = newCount;
            info.TableBItemCountBefore = src.Nb;
            info.TableBItemCountAfter = newNb;
            info.FileSizeBefore = source.Length;
            info.FileSizeAfter = outBytes.Length;
            return outBytes;
        }

        // ---------------------------------------------------------------- 写后校验 / 回滚

        private static void ValidateManAppend(string path, int classIndex, int actionCode,
                                              int expectedActionGroupCount)
        {
            ShMan check;
            int rc = ShMan.Open(path, out check);
            if (rc != 0 || check == null)
                throw new InvalidOperationException("写入后的 MAN.LIB 无法打开（Core 返回 " + rc + "）");
            try
            {
                int count = check.ActionGroupCount(classIndex, actionCode);
                if (count != expectedActionGroupCount)
                    throw new InvalidOperationException(
                        "写入后的动作组计数不符：期望 " + expectedActionGroupCount + "，实际 " + count);
            }
            finally
            {
                check.Close();
            }
        }

        private static void ValidateEffectAppend(string path, int newEffectId, int frames)
        {
            ShEffect check;
            int rc = ShEffect.Open(path, out check);
            if (rc != 0 || check == null)
                throw new InvalidOperationException("写入后的 EFFECT.LIB 无法打开（Core 返回 " + rc + "）");
            try
            {
                if (check.Nb != newEffectId)
                    throw new InvalidOperationException(
                        "写入后的特效总数不符：期望 " + newEffectId + "，实际 " + check.Nb);
                if (check.FrameCount(newEffectId - 1) != frames)
                    throw new InvalidOperationException(
                        "写入后的新特效帧数不符：期望 " + frames + "，实际 " +
                        check.FrameCount(newEffectId - 1));
            }
            finally
            {
                check.Close();
            }
        }

        private static void TryRestore(string targetPath, string backupPath)
        {
            try
            {
                if (!string.IsNullOrEmpty(backupPath) && File.Exists(backupPath))
                    FileIo.WriteAtomic(targetPath, File.ReadAllBytes(backupPath));
            }
            catch (Exception)
            {
                // 保留原始异常；备份路径没有写入异常文本，失败的调用方仍可从同目录 .bak 恢复。
            }
        }

        // ---------------------------------------------------------------- 测试图形 / RLE-A

        private static byte[] MakeEffectPixels(int width, int height, int frame, int frameCount)
        {
            var px = new byte[width * height];
            double cx = (width - 1) / 2.0;
            double cy = (height - 1) / 2.0;
            double maxR = Math.Min(width, height) / 2.0 - 1.0;
            double r = 2.0 + (maxR - 2.0) * ((frame + 1.0) / frameCount);
            if (r < 1.5) r = 1.5;

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    double d = Math.Abs(x - cx) + Math.Abs(y - cy);
                    if (d <= r)
                        px[y * width + x] = (byte)(d >= r - 1.2 ? 38 : 15);
                }
            }
            return px;
        }

        private static byte[] EncodeRleA(byte[] pixels, int width, int height)
        {
            var output = new List<byte>(pixels.Length / 2 + 16);
            for (int y = 0; y < height; y++)
            {
                int x = 0;
                while (x < width)
                {
                    byte v = pixels[y * width + x];
                    int run = 1;
                    while (x + run < width && run < 63 &&
                           pixels[y * width + x + run] == v) run++;
                    if (run >= 2)
                    {
                        output.Add((byte)(0xC0 | run));
                        output.Add(v);
                    }
                    else
                    {
                        output.Add(v);
                    }
                    x += run;
                }
            }
            return output.ToArray();
        }

        // ---------------------------------------------------------------- LIB 头部解析

        private sealed class LibLayout
        {
            public int Count;
            public int Nb;
            public int Na;
            public int TableAOffset;
            public int TableBOff;
            public int EntryOff;
            public int PayloadLen;

            public static LibLayout Parse(byte[] src)
            {
                if (src == null) throw new ArgumentNullException("source");
                if (src.Length < HeaderSize) throw new InvalidOperationException("LIB 文件过短");
                if (src[0] != (byte)'L' || src[1] != (byte)'I' || src[2] != (byte)'B' || src[3] != 0)
                    throw new InvalidOperationException("不是 LIB 文件（缺少 LIB\\0）");

                int count = ByteUtil.U16(src, 5);
                int nb = ByteUtil.U16(src, 7);
                int na = ByteUtil.U16(src, 9);
                uint tblA = ByteUtil.U32(src, 11);
                if (count <= 0 || nb <= 0 || tblA < HeaderSize)
                    throw new InvalidOperationException("LIB 头部非法");
                if (tblA > int.MaxValue)
                    throw new InvalidOperationException("LIB 表A 偏移过大");

                long expected = (long)tblA + (long)na * TableItemSize +
                                (long)nb * TableItemSize + (long)count * EntrySize;
                if (expected != src.Length)
                    throw new InvalidOperationException("LIB 结构与文件长度不一致");

                var layout = new LibLayout
                {
                    Count = count,
                    Nb = nb,
                    Na = na,
                    TableAOffset = (int)tblA,
                    PayloadLen = (int)tblA - HeaderSize,
                    TableBOff = (int)tblA + na * TableItemSize,
                    EntryOff = (int)tblA + na * TableItemSize + nb * TableItemSize
                };
                if (layout.EntryOff + count * EntrySize != src.Length)
                    throw new InvalidOperationException("LIB 条目表偏移不一致");
                return layout;
            }
        }
    }

    /// <summary>追加 MAN 动作组的结果（路径/备份路径由写盘方法填充）。</summary>
    public sealed class ManActionAppendResult
    {
        public string FilePath { get; internal set; }
        public string BackupPath { get; internal set; }
        public int ClassIndex { get; internal set; }
        public int ActionCode { get; internal set; }
        /// <summary>追加前该职业同动作码的动作组数量，也是新组的组序号。</summary>
        public int NewActionGroupIndex { get; internal set; }
        public int SourceGroupIndex { get; internal set; }
        public int SourceSegment { get; internal set; }
        public int EntryCountBefore { get; internal set; }
        public int EntryCountAfter { get; internal set; }
        public int TableBItemCountBefore { get; internal set; }
        public int TableBItemCountAfter { get; internal set; }
        public int FileSizeBefore { get; internal set; }
        public int FileSizeAfter { get; internal set; }
    }

    /// <summary>追加 EFFECT 特效的结果（路径/备份路径由写盘方法填充）。</summary>
    public sealed class EffectAppendResult
    {
        public string FilePath { get; internal set; }
        public string BackupPath { get; internal set; }
        public int NewEffectId { get; internal set; }
        public int Frames { get; internal set; }
        public int FrameWidth { get; internal set; }
        public int FrameHeight { get; internal set; }
        public int EntryCountBefore { get; internal set; }
        public int EntryCountAfter { get; internal set; }
        public int TableBItemCountBefore { get; internal set; }
        public int TableBItemCountAfter { get; internal set; }
        public int FileSizeBefore { get; internal set; }
        public int FileSizeAfter { get; internal set; }
    }
}
