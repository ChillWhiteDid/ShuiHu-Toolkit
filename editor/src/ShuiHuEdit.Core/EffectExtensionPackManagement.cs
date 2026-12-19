using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;

namespace ShuiHuEdit.Core
{
    /// <summary>PNG 序列没有逐帧锚点元数据时使用的统一锚点规则。</summary>
    public enum EffectExtensionPngAnchorMode
    {
        TopLeft = 0,
        Center = 1,
        BottomCenter = 2
    }

    /// <summary>导入前预览：将要写入的编号、名称、帧数、hit、音效，以及同名/路径冲突提示。</summary>
    public sealed class ExtensionEffectSourcePreview
    {
        public ExtensionEffectSourcePreview()
        {
            Warnings = new List<string>();
            SameNameEffectIds = new List<int>();
        }

        public string Format { get; internal set; }
        public string SourceDirectory { get; internal set; }
        public string SourceName { get; internal set; }
        public int SourceEffectId { get; internal set; }
        public bool IsReplacement { get; internal set; }
        public int EffectId { get; internal set; }
        public string SuggestedName { get; internal set; }
        public int Hit { get; internal set; }
        public int FrameCount { get; internal set; }
        public bool HasSound { get; internal set; }
        public int PreviousFrameCount { get; internal set; }
        public int PreviousHit { get; internal set; }
        public string PreviousName { get; internal set; }
        public List<int> SameNameEffectIds { get; private set; }
        public List<string> Warnings { get; private set; }
    }

    /// <summary>删除/移动后的新旧编号映射。被删除的旧编号映射到 0。</summary>
    public sealed class ExtensionEffectRenumberResult
    {
        public ExtensionEffectRenumberResult()
        {
            IdMap = new Dictionary<int, int>();
        }

        public int OriginalEffectId { get; internal set; }
        public int ResultEffectId { get; internal set; }
        public string Name { get; internal set; }
        public string PackDirectory { get; internal set; }
        public string BackupDirectory { get; internal set; }
        public Dictionary<int, int> IdMap { get; private set; }
    }

    public sealed partial class EffectExtensionPack
    {
        private sealed class EffectSourceData
        {
            public List<ExtensionEffectFrame> Frames;
            public List<byte[]> RawFrames;
            public int Hit;
            public string SkillName;
            public int SourceEffectId;
            public string SoundSourcePath;
            public string Format;
            public string SourceDirectory;
        }

        private sealed class StageItem
        {
            public ExtensionEffect Existing;
            public ExtensionEffect Target;
            public EffectSourceData NewData;
        }

        private static readonly string[] PngAnchorNames =
        {
            "左上角", "中心", "底部中心"
        };

        // ---------------------------------------------------------------- 预览

        /// <summary>
        /// 预检一个导出素材目录：读取并校验收到的帧、命中和音效，不写任何文件。
        /// <paramref name="targetEffectId"/> = 0 表示追加（预览下一个编号）；大于 0 表示替换已有特效。
        /// </summary>
        public static ExtensionEffectSourcePreview InspectExportFolder(
            string packDirectory, string sourceDirectory, int originalEffectCount,
            string palettePath, int targetEffectId = 0)
        {
            EffectExtensionPack pack = LoadValidPack(packDirectory, originalEffectCount);
            EffectSourceData source = ReadExportSource(sourceDirectory, palettePath);
            ExtensionEffect replacing = null;
            if (targetEffectId > 0)
            {
                replacing = Find(pack, targetEffectId);
                if (replacing == null)
                    throw new InvalidOperationException("拓展包中没有 effect " + targetEffectId.ToString(CultureInfo.InvariantCulture));
            }

            int resultId = targetEffectId > 0
                ? targetEffectId
                : NextEffectId(pack, originalEffectCount);
            if (resultId <= 0)
                throw new InvalidOperationException("无法计算新的拓展特效编号");

            CheckEffectCapacity(pack, replacing != null, originalEffectCount);
            EnsureFrameBudget(pack, replacing, source.Frames.Count);
            string suggestedName = replacing != null
                ? replacing.Name
                : BuildExportImportName(source, resultId);

            var preview = new ExtensionEffectSourcePreview
            {
                Format = source.Format,
                SourceDirectory = Path.GetFullPath(sourceDirectory),
                SourceName = source.SkillName,
                SourceEffectId = source.SourceEffectId,
                IsReplacement = replacing != null,
                EffectId = resultId,
                SuggestedName = suggestedName,
                Hit = source.Hit,
                FrameCount = source.Frames.Count,
                HasSound = !string.IsNullOrEmpty(source.SoundSourcePath),
                PreviousFrameCount = replacing != null ? replacing.Frames.Count : 0,
                PreviousHit = replacing != null ? replacing.Hit : 0,
                PreviousName = replacing != null ? replacing.Name : null
            };
            FillImportWarnings(preview, pack, replacing, source, resultId);
            return preview;
        }

        /// <summary>
        /// 预检一个 PNG 序列目录：按文件名自然排序，锚点使用统一规则；不写任何文件。
        /// </summary>
        public static ExtensionEffectSourcePreview InspectPngSequence(
            string packDirectory, string pngDirectory, int originalEffectCount,
            string palettePath, int hit, string name, EffectExtensionPngAnchorMode anchorMode)
        {
            EffectExtensionPack pack = LoadValidPack(packDirectory, originalEffectCount);
            EffectSourceData source = ReadPngSequenceSource(pngDirectory, palettePath, hit,
                anchorMode);
            int resultId = NextEffectId(pack, originalEffectCount);
            CheckEffectCapacity(pack, false, originalEffectCount);
            EnsureFrameBudget(pack, null, source.Frames.Count);

            var preview = new ExtensionEffectSourcePreview
            {
                Format = source.Format,
                SourceDirectory = Path.GetFullPath(pngDirectory),
                SourceName = source.SkillName,
                SourceEffectId = 0,
                IsReplacement = false,
                EffectId = resultId,
                SuggestedName = BuildPngImportName(name, resultId),
                Hit = source.Hit,
                FrameCount = source.Frames.Count,
                HasSound = false
            };
            FillImportWarnings(preview, pack, null, source, resultId);
            preview.Warnings.Add("PNG 序列锚点按统一规则计算（" + AnchorLabel(anchorMode) +
                                 "）；需要逐帧精确锚点时请使用带 manifest.json 的导出素材包。");
            return preview;
        }

        private static void FillImportWarnings(ExtensionEffectSourcePreview preview,
                                               EffectExtensionPack pack, ExtensionEffect replacing,
                                               EffectSourceData source, int resultId)
        {
            preview.SameNameEffectIds.AddRange(FindNameConflicts(pack, preview.SuggestedName,
                replacing != null ? replacing.EffectId : 0));
            if (preview.SameNameEffectIds.Count > 0)
            {
                var names = new List<string>();
                for (int i = 0; i < preview.SameNameEffectIds.Count; i++)
                    names.Add(preview.SameNameEffectIds[i].ToString(CultureInfo.InvariantCulture));
                preview.Warnings.Add("拓展包中已有同名特效 " + string.Join(" / ", names.ToArray()) +
                                     "；名称重复不阻止操作，可用重命名区分。");
            }

            if (replacing == null)
            {
                // 追加导入使用现有入口时按新编号创建固定目录；已有同名路径可能会导致追加失败。
                string frameDir = Path.Combine(pack.DirectoryPath ?? string.Empty, "frames",
                    resultId.ToString(CultureInfo.InvariantCulture));
                if (!string.IsNullOrEmpty(pack.DirectoryPath) && Directory.Exists(frameDir))
                    preview.Warnings.Add("目标帧目录 frames/" + resultId +
                                         " 已存在；追加导入可能失败，请先清理旧目录或改用替换。");
                if (!string.IsNullOrEmpty(source.SoundSourcePath))
                {
                    string ext = SafeSoundExtension(source.SoundSourcePath);
                    string soundPath = Path.Combine(pack.DirectoryPath ?? string.Empty, "sound",
                        resultId.ToString(CultureInfo.InvariantCulture) + ext);
                    if (!string.IsNullOrEmpty(pack.DirectoryPath) && File.Exists(soundPath))
                        preview.Warnings.Add("目标音效 sound/" + resultId + ext +
                                             " 已存在；追加导入可能失败，请先清理旧文件或改用替换。");
                }
            }
        }

        private static void EnsureFrameBudget(EffectExtensionPack pack, ExtensionEffect replacing,
                                              int newFrameCount)
        {
            int total = newFrameCount;
            for (int i = 0; i < pack.Effects.Count; i++)
            {
                if (replacing != null && pack.Effects[i].EffectId == replacing.EffectId) continue;
                total += pack.Effects[i].Frames.Count;
            }
            if (total > MaxFramesTotal)
                throw new InvalidOperationException("拓展特效帧总数将超过上限 " + MaxFramesTotal);
        }

        private static void CheckEffectCapacity(EffectExtensionPack pack, bool replacing,
                                                int originalEffectCount)
        {
            int count = pack.Effects.Count + (replacing ? 0 : 1);
            if (count > MaxEffects)
                throw new InvalidOperationException("拓展特效数量将超过上限 " + MaxEffects);
            if (originalEffectCount + count > 255)
                throw new InvalidOperationException("拓展特效编号将超过 255");
        }

        private static int NextEffectId(EffectExtensionPack pack, int originalEffectCount)
        {
            int id = originalEffectCount + pack.Effects.Count + 1;
            if (pack.Effects.Count > 0 && pack.Effects[pack.Effects.Count - 1].EffectId + 1 != id)
                throw new InvalidOperationException("拓展特效编号不是从原版数量 + 1 连续递增");
            if (pack.Effects.Count >= MaxEffects)
                throw new InvalidOperationException("拓展特效数量已达到上限 " + MaxEffects);
            if (id > 255) throw new InvalidOperationException("拓展特效编号超过 255");
            return id;
        }

        // ---------------------------------------------------------------- 管理操作

        /// <summary>修改已有特效的显示名；不改编号、帧、命中或音效。</summary>
        public static ExtensionEffectImportResult RenameEffect(
            string packDirectory, int effectId, string newName, int originalEffectCount)
        {
            EffectExtensionPack pack = LoadValidPack(packDirectory, originalEffectCount);
            ExtensionEffect effect = Find(pack, effectId);
            if (effect == null)
                throw new InvalidOperationException("拓展包中没有 effect " + effectId.ToString(CultureInfo.InvariantCulture));
            string previous = effect.Name;
            string sanitized = SanitizeRenameName(newName);
            string packPath = Path.Combine(pack.DirectoryPath, ManifestFileName);
            string backup = null;
            if (!string.Equals(previous, sanitized, StringComparison.Ordinal))
            {
                if (File.Exists(packPath)) backup = FileIo.MakeSiblingBackup(packPath);
                effect.Name = sanitized;
                pack.Save(packDirectory);
            }
            return new ExtensionEffectImportResult
            {
                NewEffectId = effectId,
                Name = sanitized,
                FrameCount = effect.Frames.Count,
                Hit = effect.Hit,
                PackFilePath = packPath,
                BackupPath = backup,
                ReplacedExisting = true,
                ResultHasSound = !string.IsNullOrEmpty(effect.SoundRelativePath),
                PreviousName = previous,
                PreviousFrameCount = effect.Frames.Count,
                PreviousHit = effect.Hit
            };
        }

        /// <summary>
        /// 用导出素材目录替换已有特效的帧、hit 与音效；编号与显示名保持不变。
        /// 先在临时目录完成整包重建与校验，再一次性切换（旧包保留为备份目录）。
        /// </summary>
        public static ExtensionEffectImportResult ReplaceFromExportFolder(
            string packDirectory, int effectId, string sourceDirectory,
            int originalEffectCount, string palettePath)
        {
            EffectExtensionPack pack = LoadValidPack(packDirectory, originalEffectCount);
            ExtensionEffect old = Find(pack, effectId);
            if (old == null)
                throw new InvalidOperationException("拓展包中没有 effect " + effectId.ToString(CultureInfo.InvariantCulture));
            EffectSourceData source = ReadExportSource(sourceDirectory, palettePath);
            EnsureFrameBudget(pack, old, source.Frames.Count);

            var items = new List<StageItem>();
            for (int i = 0; i < pack.Effects.Count; i++)
            {
                ExtensionEffect existing = pack.Effects[i];
                if (existing.EffectId == effectId)
                {
                    items.Add(new StageItem
                    {
                        Existing = existing,
                        Target = MakeTargetFromSource(source, effectId, existing.Name),
                        NewData = source
                    });
                }
                else
                {
                    items.Add(new StageItem
                    {
                        Existing = existing,
                        Target = MakeTargetFromExisting(existing, existing.EffectId)
                    });
                }
            }

            string backupDirectory = BuildStageAndSwap(packDirectory, items, originalEffectCount);
            return new ExtensionEffectImportResult
            {
                NewEffectId = effectId,
                Name = old.Name,
                FrameCount = source.Frames.Count,
                Hit = source.Hit,
                SoundCopied = !string.IsNullOrEmpty(source.SoundSourcePath),
                PackFilePath = Path.Combine(Path.GetFullPath(packDirectory), ManifestFileName),
                BackupDirectory = backupDirectory,
                SourceDirectory = Path.GetFullPath(sourceDirectory),
                ReplacedExisting = true,
                ResultHasSound = !string.IsNullOrEmpty(source.SoundSourcePath),
                PreviousFrameCount = old.Frames.Count,
                PreviousHit = old.Hit,
                PreviousName = old.Name
            };
        }

        /// <summary>
        /// 把一个 PNG 序列目录追加为新拓展特效。帧按文件名自然排序；锚点用统一规则；
        /// 不改已有特效。需要逐帧/精确锚点时走导出素材包。
        /// </summary>
        public static ExtensionEffectImportResult ImportFromPngSequence(
            string packDirectory, string pngDirectory, int originalEffectCount,
            string palettePath, int hit, string name, EffectExtensionPngAnchorMode anchorMode)
        {
            EffectExtensionPack pack = LoadValidPack(packDirectory, originalEffectCount);
            int newId = NextEffectId(pack, originalEffectCount);
            EffectSourceData source = ReadPngSequenceSource(pngDirectory, palettePath, hit,
                anchorMode);
            EnsureFrameBudget(pack, null, source.Frames.Count);

            var items = new List<StageItem>();
            for (int i = 0; i < pack.Effects.Count; i++)
            {
                ExtensionEffect existing = pack.Effects[i];
                items.Add(new StageItem
                {
                    Existing = existing,
                    Target = MakeTargetFromExisting(existing, existing.EffectId)
                });
            }
            string targetName = BuildPngImportName(name, newId);
            items.Add(new StageItem
            {
                Target = MakeTargetFromSource(source, newId, targetName),
                NewData = source
            });

            string backupDirectory = BuildStageAndSwap(packDirectory, items, originalEffectCount);
            return new ExtensionEffectImportResult
            {
                NewEffectId = newId,
                Name = targetName,
                FrameCount = source.Frames.Count,
                Hit = source.Hit,
                SoundCopied = false,
                PackFilePath = Path.Combine(Path.GetFullPath(packDirectory), ManifestFileName),
                BackupDirectory = backupDirectory,
                SourceDirectory = Path.GetFullPath(pngDirectory),
                ReplacedExisting = false,
                ResultHasSound = false
            };
        }

        /// <summary>删除一个拓展特效；后续编号整体前移 1。返回旧编号到新编号的完整映射。</summary>
        public static ExtensionEffectRenumberResult DeleteEffect(
            string packDirectory, int effectId, int originalEffectCount)
        {
            EffectExtensionPack pack = LoadValidPack(packDirectory, originalEffectCount);
            ExtensionEffect removed = Find(pack, effectId);
            if (removed == null)
                throw new InvalidOperationException("拓展包中没有 effect " + effectId.ToString(CultureInfo.InvariantCulture));

            var items = new List<StageItem>();
            var result = new ExtensionEffectRenumberResult
            {
                OriginalEffectId = effectId,
                ResultEffectId = 0,
                Name = removed.Name,
                PackDirectory = Path.GetFullPath(packDirectory)
            };
            int nextId = originalEffectCount + 1;
            for (int i = 0; i < pack.Effects.Count; i++)
            {
                ExtensionEffect existing = pack.Effects[i];
                if (existing.EffectId == effectId)
                {
                    result.IdMap[effectId] = 0;
                    continue;
                }
                items.Add(new StageItem
                {
                    Existing = existing,
                    Target = MakeTargetFromExisting(existing, nextId)
                });
                result.IdMap[existing.EffectId] = nextId;
                nextId++;
            }
            result.BackupDirectory = BuildStageAndSwap(packDirectory, items, originalEffectCount);
            return result;
        }

        /// <summary>
        /// 把特效移动到新的列表位置（0 基），中间编号依次让位；保持编号连续。
        /// 返回旧编号到新编号的完整映射。
        /// </summary>
        public static ExtensionEffectRenumberResult MoveEffect(
            string packDirectory, int effectId, int newIndex, int originalEffectCount)
        {
            EffectExtensionPack pack = LoadValidPack(packDirectory, originalEffectCount);
            ExtensionEffect moving = Find(pack, effectId);
            if (moving == null)
                throw new InvalidOperationException("拓展包中没有 effect " + effectId.ToString(CultureInfo.InvariantCulture));
            int oldIndex = pack.Effects.IndexOf(moving);
            if (newIndex < 0 || newIndex >= pack.Effects.Count)
                throw new ArgumentOutOfRangeException("newIndex");

            var order = new List<ExtensionEffect>(pack.Effects);
            order.RemoveAt(oldIndex);
            order.Insert(newIndex, moving);
            var result = new ExtensionEffectRenumberResult
            {
                OriginalEffectId = effectId,
                Name = moving.Name,
                PackDirectory = Path.GetFullPath(packDirectory)
            };

            var items = new List<StageItem>();
            int nextId = originalEffectCount + 1;
            for (int i = 0; i < order.Count; i++)
            {
                ExtensionEffect existing = order[i];
                items.Add(new StageItem
                {
                    Existing = existing,
                    Target = MakeTargetFromExisting(existing, nextId)
                });
                result.IdMap[existing.EffectId] = nextId;
                nextId++;
            }
            result.ResultEffectId = result.IdMap[effectId];
            if (result.ResultEffectId != effectId)
                result.BackupDirectory = BuildStageAndSwap(packDirectory, items, originalEffectCount);
            return result;
        }

        /// <summary>
        /// 在 logic-skills 保存失败等后续步骤失败时，用备份目录恢复整个拓展包目录。
        /// 成功会消耗（移回）备份目录；失败时保留备份并返回错误。
        /// </summary>
        public static bool RestorePackDirectory(string packDirectory, string backupDirectory,
                                                out string error)
        {
            error = null;
            try
            {
                if (string.IsNullOrEmpty(packDirectory) || string.IsNullOrEmpty(backupDirectory))
                    throw new ArgumentNullException("packDirectory/backupDirectory");
                string full = Path.GetFullPath(packDirectory).TrimEnd(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string backup = Path.GetFullPath(backupDirectory).TrimEnd(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!Directory.Exists(backup))
                    throw new DirectoryNotFoundException("备份目录不存在: " + backup);
                string parent = Path.GetDirectoryName(full);
                string leaf = Path.GetFileName(full);
                if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(leaf))
                    throw new InvalidOperationException("拓展包目录路径非法");
                string failed = Path.Combine(parent, leaf + ".failed-" +
                    DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" +
                    Guid.NewGuid().ToString("N").Substring(0, 6));
                bool movedFailed = false;
                if (Directory.Exists(full))
                {
                    if (Directory.Exists(failed) || File.Exists(failed))
                        throw new InvalidOperationException("临时失败目录已存在");
                    Directory.Move(full, failed);
                    movedFailed = true;
                }
                try
                {
                    Directory.Move(backup, full);
                }
                catch
                {
                    if (movedFailed && !Directory.Exists(full))
                    {
                        try { Directory.Move(failed, full); } catch { }
                    }
                    throw;
                }
                if (movedFailed) TryDeleteDirectory(failed);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        // ---------------------------------------------------------------- 源数据读取

        private static EffectSourceData ReadExportSource(string sourceDirectory, string palettePath)
        {
            if (string.IsNullOrEmpty(sourceDirectory)) throw new ArgumentNullException("sourceDirectory");
            if (!Directory.Exists(sourceDirectory))
                throw new DirectoryNotFoundException("素材目录不存在: " + sourceDirectory);
            string manifestPath = Path.Combine(sourceDirectory, "manifest.json");
            if (!File.Exists(manifestPath))
                throw new FileNotFoundException("素材目录缺少 manifest.json", manifestPath);
            if (string.IsNullOrEmpty(palettePath) || !File.Exists(palettePath))
                throw new FileNotFoundException("找不到 DEFAULT.PAL", palettePath);

            MiniJsonValue root = MiniJsonParser.Parse(File.ReadAllText(manifestPath, Encoding.UTF8));
            MiniJsonValue framesNode = root.Get("frames");
            if (framesNode == null || framesNode.Type != MiniJsonValue.Kind.Array ||
                framesNode.Items.Count == 0)
                throw new FormatException("manifest.json 没有 frames");
            if (framesNode.Items.Count > MaxFramesPerEffect)
                throw new InvalidOperationException("帧数超过上限 " + MaxFramesPerEffect);

            MiniJsonValue hitNode = root.Get("hitTiming");
            int hit = hitNode != null ? hitNode.GetInt("rawValue", 1) : 1;
            if (hit < -32768 || hit > 32767)
                throw new FormatException("hitTiming.rawValue 超出 i16");

            string skillName = root.Get("target") != null
                ? root.Get("target").GetString("skillName", null) : null;
            int sourceEffectId = root.Get("source") != null
                ? root.Get("source").GetInt("effectId", 0) : 0;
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
                    RelativePath = null
                });
            }

            string soundSource = null;
            if (!string.IsNullOrEmpty(soundRelative))
            {
                if (!IsSafeRelative(soundRelative))
                    throw new FormatException("sound.packagedFile 必须是相对路径");
                soundSource = Path.Combine(sourceDirectory,
                    soundRelative.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(soundSource))
                    throw new FileNotFoundException("manifest.json 声明的音效不存在", soundSource);
            }

            return new EffectSourceData
            {
                Frames = frames,
                RawFrames = rawFrames,
                Hit = hit,
                SkillName = skillName,
                SourceEffectId = sourceEffectId,
                SoundSourcePath = soundSource,
                Format = "导出素材包（manifest.json）",
                SourceDirectory = Path.GetFullPath(sourceDirectory)
            };
        }

        private static EffectSourceData ReadPngSequenceSource(string pngDirectory, string palettePath,
                                                             int hit,
                                                             EffectExtensionPngAnchorMode anchorMode)
        {
            if (string.IsNullOrEmpty(pngDirectory)) throw new ArgumentNullException("pngDirectory");
            if (!Directory.Exists(pngDirectory))
                throw new DirectoryNotFoundException("PNG 序列目录不存在: " + pngDirectory);
            if (string.IsNullOrEmpty(palettePath) || !File.Exists(palettePath))
                throw new FileNotFoundException("找不到 DEFAULT.PAL", palettePath);
            if (hit < -32768 || hit > 32767) throw new ArgumentOutOfRangeException("hit");
            if (anchorMode != EffectExtensionPngAnchorMode.TopLeft &&
                anchorMode != EffectExtensionPngAnchorMode.Center &&
                anchorMode != EffectExtensionPngAnchorMode.BottomCenter)
                throw new ArgumentOutOfRangeException("anchorMode");

            var files = new List<string>();
            string[] all = Directory.GetFiles(pngDirectory);
            for (int i = 0; i < all.Length; i++)
            {
                if (string.Equals(Path.GetExtension(all[i]), ".png", StringComparison.OrdinalIgnoreCase))
                    files.Add(all[i]);
            }
            if (files.Count == 0)
                throw new InvalidOperationException("目录下没有 PNG 帧: " + pngDirectory);
            if (files.Count > MaxFramesPerEffect)
                throw new InvalidOperationException("帧数超过上限 " + MaxFramesPerEffect);
            files.Sort(NaturalFileNameComparer.Instance);

            var frames = new List<ExtensionEffectFrame>();
            var rawFrames = new List<byte[]>();
            for (int i = 0; i < files.Count; i++)
            {
                int w, h;
                using (var bmp = new Bitmap(files[i]))
                {
                    w = bmp.Width;
                    h = bmp.Height;
                }
                if (w < 1 || w > MaxDimension || h < 1 || h > MaxDimension)
                    throw new FormatException("PNG 序列第 " + i + " 帧尺寸非法");
                int ax, ay;
                if (anchorMode == EffectExtensionPngAnchorMode.TopLeft)
                {
                    ax = 0;
                    ay = 0;
                }
                else if (anchorMode == EffectExtensionPngAnchorMode.Center)
                {
                    ax = w / 2;
                    ay = h / 2;
                }
                else
                {
                    ax = w / 2;
                    ay = h - 1;
                }
                rawFrames.Add(ReadRgbaFrame(files[i], palettePath, w, h));
                frames.Add(new ExtensionEffectFrame
                {
                    Index = i,
                    Width = w,
                    Height = h,
                    AnchorX = ax,
                    AnchorY = ay,
                    RelativePath = null
                });
            }

            return new EffectSourceData
            {
                Frames = frames,
                RawFrames = rawFrames,
                Hit = hit,
                SkillName = Path.GetFileName(pngDirectory.TrimEnd(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
                SourceEffectId = 0,
                SoundSourcePath = null,
                Format = "PNG 序列",
                SourceDirectory = Path.GetFullPath(pngDirectory)
            };
        }

        // ---------------------------------------------------------------- 阶段目录

        private static string FramePath(int effectId, int frameIndex)
        {
            return "frames/" + effectId.ToString(CultureInfo.InvariantCulture) +
                   "/frame_" + frameIndex.ToString("D2", CultureInfo.InvariantCulture) + ".idx";
        }

        private static ExtensionEffect MakeTargetFromExisting(ExtensionEffect existing, int newId)
        {
            var target = new ExtensionEffect
            {
                EffectId = newId,
                Hit = existing.Hit,
                Name = existing.Name
            };
            for (int i = 0; i < existing.Frames.Count; i++)
            {
                ExtensionEffectFrame src = existing.Frames[i];
                target.Frames.Add(new ExtensionEffectFrame
                {
                    Index = i,
                    Width = src.Width,
                    Height = src.Height,
                    AnchorX = src.AnchorX,
                    AnchorY = src.AnchorY,
                    RelativePath = FramePath(newId, i)
                });
            }
            return target;
        }

        private static ExtensionEffect MakeTargetFromSource(EffectSourceData source, int newId,
                                                            string name)
        {
            var target = new ExtensionEffect { EffectId = newId, Hit = source.Hit, Name = name };
            for (int i = 0; i < source.Frames.Count; i++)
            {
                ExtensionEffectFrame src = source.Frames[i];
                target.Frames.Add(new ExtensionEffectFrame
                {
                    Index = i,
                    Width = src.Width,
                    Height = src.Height,
                    AnchorX = src.AnchorX,
                    AnchorY = src.AnchorY,
                    RelativePath = FramePath(newId, i)
                });
            }
            return target;
        }

        private static string BuildStageAndSwap(string packDirectory, List<StageItem> items,
                                                int originalEffectCount)
        {
            string full = Path.GetFullPath(packDirectory).TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string parent = Path.GetDirectoryName(full);
            string leaf = Path.GetFileName(full);
            if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(leaf))
                throw new InvalidOperationException("拓展包目录路径非法");
            Directory.CreateDirectory(parent);
            string token = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) +
                           "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            string stage = Path.Combine(parent, leaf + ".stage-" + token);
            string backup = Path.Combine(parent, leaf + ".bak-" + token);
            bool stageCreated = false;
            bool backupMoved = false;
            try
            {
                if (Directory.Exists(stage) || File.Exists(stage))
                    throw new InvalidOperationException("临时阶段目录已存在");
                Directory.CreateDirectory(stage);
                stageCreated = true;

                var targetPack = new EffectExtensionPack();
                for (int i = 0; i < items.Count; i++)
                {
                    StageItem item = items[i];
                    ExtensionEffect target = item.Target;
                    for (int fi = 0; fi < target.Frames.Count; fi++)
                    {
                        string dest = Path.Combine(stage,
                            target.Frames[fi].RelativePath.Replace('/', Path.DirectorySeparatorChar));
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        if (item.NewData != null)
                        {
                            File.WriteAllBytes(dest, item.NewData.RawFrames[fi]);
                        }
                        else
                        {
                            string src = Path.Combine(full,
                                item.Existing.Frames[fi].RelativePath.Replace('/', Path.DirectorySeparatorChar));
                            if (!File.Exists(src))
                                throw new FileNotFoundException("找不到已有帧文件", src);
                            File.Copy(src, dest);
                        }
                    }

                    string soundTarget = null;
                    string soundSource = null;
                    if (item.NewData != null)
                    {
                        if (!string.IsNullOrEmpty(item.NewData.SoundSourcePath))
                        {
                            soundSource = item.NewData.SoundSourcePath;
                            soundTarget = "sound/" + target.EffectId.ToString(CultureInfo.InvariantCulture) +
                                          SafeSoundExtension(soundSource);
                        }
                    }
                    else if (!string.IsNullOrEmpty(item.Existing.SoundRelativePath))
                    {
                        soundSource = Path.Combine(full,
                            item.Existing.SoundRelativePath.Replace('/', Path.DirectorySeparatorChar));
                        if (!File.Exists(soundSource))
                            throw new FileNotFoundException("找不到已有音效文件", soundSource);
                        soundTarget = "sound/" + target.EffectId.ToString(CultureInfo.InvariantCulture) +
                                      SafeSoundExtension(item.Existing.SoundRelativePath);
                    }

                    if (soundTarget != null)
                    {
                        target.SoundRelativePath = soundTarget;
                        string dest = Path.Combine(stage,
                            soundTarget.Replace('/', Path.DirectorySeparatorChar));
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        File.Copy(soundSource, dest);
                    }
                    else
                    {
                        target.SoundRelativePath = null;
                    }
                    targetPack.Effects.Add(target);
                }

                targetPack.Save(stage);
                EffectExtensionPack check = Load(stage);
                string fit = check.ValidateAgainstEffectCount(originalEffectCount);
                if (fit != null) throw new InvalidOperationException(fit);
                for (int ei = 0; ei < check.Effects.Count; ei++)
                {
                    ExtensionEffect e = check.Effects[ei];
                    for (int fi = 0; fi < e.Frames.Count; fi++)
                    {
                        ExtensionEffectFrame fr = e.Frames[fi];
                        string path = Path.Combine(stage,
                            fr.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                        if (!File.Exists(path))
                            throw new InvalidOperationException("阶段包缺少帧文件: " + fr.RelativePath);
                        if (new FileInfo(path).Length != (long)fr.Width * fr.Height)
                            throw new InvalidOperationException("阶段包帧文件长度不符: " + fr.RelativePath);
                    }
                    if (!string.IsNullOrEmpty(e.SoundRelativePath))
                    {
                        string path = Path.Combine(stage,
                            e.SoundRelativePath.Replace('/', Path.DirectorySeparatorChar));
                        if (!File.Exists(path))
                            throw new InvalidOperationException("阶段包缺少音效: " + e.SoundRelativePath);
                    }
                }

                if (Directory.Exists(full))
                {
                    if (Directory.Exists(backup) || File.Exists(backup))
                        throw new InvalidOperationException("备份目录已存在");
                    Directory.Move(full, backup);
                    backupMoved = true;
                    try
                    {
                        Directory.Move(stage, full);
                        stageCreated = false;
                    }
                    catch
                    {
                        if (!Directory.Exists(full) && Directory.Exists(backup))
                        {
                            try { Directory.Move(backup, full); backupMoved = false; } catch { }
                        }
                        throw;
                    }
                }
                else
                {
                    Directory.Move(stage, full);
                    stageCreated = false;
                }
                return backupMoved ? backup : null;
            }
            catch
            {
                if (stageCreated && Directory.Exists(stage)) TryDeleteDirectory(stage);
                if (backupMoved && !Directory.Exists(full) && Directory.Exists(backup))
                {
                    try { Directory.Move(backup, full); backupMoved = false; } catch { }
                }
                throw;
            }
        }

        private static void TryDeleteDirectory(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
        }

        // ---------------------------------------------------------------- 名称与辅助

        private static string BuildExportImportName(EffectSourceData source, int newId)
        {
            string name = !string.IsNullOrEmpty(source.SkillName)
                ? source.SkillName + "_fx" +
                  (source.SourceEffectId > 0
                      ? source.SourceEffectId.ToString(CultureInfo.InvariantCulture)
                      : newId.ToString(CultureInfo.InvariantCulture))
                : "fx_" + newId.ToString(CultureInfo.InvariantCulture);
            name = SanitizeToken(name) + "_" + newId.ToString(CultureInfo.InvariantCulture);
            if (name.Length > 95) name = name.Substring(0, 95);
            return name;
        }

        private static string BuildPngImportName(string requested, int newId)
        {
            if (string.IsNullOrEmpty(requested) || requested.Trim().Length == 0)
                return "fx_" + newId.ToString(CultureInfo.InvariantCulture);
            string name = SanitizeToken(requested);
            if (string.IsNullOrEmpty(name))
                name = "fx_" + newId.ToString(CultureInfo.InvariantCulture);
            if (name.Length > 95) name = name.Substring(0, 95);
            return name;
        }

        private static string SanitizeRenameName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Trim().Length == 0) return string.Empty;
            string sanitized = SanitizeToken(name);
            if (sanitized.Length > 95) sanitized = sanitized.Substring(0, 95);
            return sanitized;
        }

        private static List<int> FindNameConflicts(EffectExtensionPack pack, string name,
                                                   int excludeEffectId)
        {
            var ids = new List<int>();
            if (string.IsNullOrEmpty(name)) return ids;
            for (int i = 0; i < pack.Effects.Count; i++)
            {
                ExtensionEffect e = pack.Effects[i];
                if (e.EffectId == excludeEffectId) continue;
                if (string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))
                    ids.Add(e.EffectId);
            }
            return ids;
        }

        private static EffectExtensionPack LoadValidPack(string packDirectory, int originalEffectCount)
        {
            if (string.IsNullOrEmpty(packDirectory)) throw new ArgumentNullException("packDirectory");
            EffectExtensionPack pack = Load(packDirectory);
            string error = pack.ValidateAgainstEffectCount(originalEffectCount);
            if (error != null) throw new InvalidOperationException(error);
            return pack;
        }

        private static string SafeSoundExtension(string path)
        {
            string ext = Path.GetExtension(path);
            if (string.IsNullOrEmpty(ext)) return ".wav";
            for (int i = 0; i < ext.Length; i++)
            {
                char c = ext[i];
                if (char.IsWhiteSpace(c) || c == '#' || c == ';' || c == '=' || c == ':' ||
                    c == '/' || c == '\\')
                    return ".wav";
            }
            return ext;
        }

        private static string AnchorLabel(EffectExtensionPngAnchorMode mode)
        {
            int i = (int)mode;
            if (i >= 0 && i < PngAnchorNames.Length) return PngAnchorNames[i];
            return mode.ToString();
        }

        private sealed class NaturalFileNameComparer : IComparer<string>
        {
            public static readonly NaturalFileNameComparer Instance = new NaturalFileNameComparer();

            public int Compare(string x, string y)
            {
                if (ReferenceEquals(x, y)) return 0;
                if (x == null) return -1;
                if (y == null) return 1;
                string a = Path.GetFileName(x);
                string b = Path.GetFileName(y);
                int i = 0, j = 0;
                while (i < a.Length && j < b.Length)
                {
                    char ca = a[i], cb = b[j];
                    if (char.IsDigit(ca) && char.IsDigit(cb))
                    {
                        int ai = i, bi = j;
                        while (i < a.Length && char.IsDigit(a[i])) i++;
                        while (j < b.Length && char.IsDigit(b[j])) j++;
                        int za = ai;
                        int zb = bi;
                        while (za < i - 1 && a[za] == '0') za++;
                        while (zb < j - 1 && b[zb] == '0') zb++;
                        int la = i - za, lb = j - zb;
                        if (la != lb) return la < lb ? -1 : 1;
                        for (int k = 0; k < la; k++)
                        {
                            if (a[za + k] != b[zb + k])
                                return a[za + k] < b[zb + k] ? -1 : 1;
                        }
                        continue;
                    }
                    if (ca != cb)
                    {
                        char ua = char.ToUpperInvariant(ca);
                        char ub = char.ToUpperInvariant(cb);
                        if (ua != ub) return ua < ub ? -1 : 1;
                        return ca < cb ? -1 : 1;
                    }
                    i++;
                    j++;
                }
                if (a.Length - i != b.Length - j)
                    return a.Length - i < b.Length - j ? -1 : 1;
                return string.CompareOrdinal(a, b);
            }
        }
    }
}
