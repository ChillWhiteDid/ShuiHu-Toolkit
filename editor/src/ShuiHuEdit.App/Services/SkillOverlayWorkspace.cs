using System;
using System.IO;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.Services
{
    /// <summary>
    /// 拓展修改页的数据工作区：持有当前游戏目录的 <c>logic-skills.txt</c> 文档、
    /// 基线快照（用于还原/脏标记）、MAN/EFFECT 资源清单和 <c>bin\effects-ext</c> 拓展特效包。
    ///
    /// <para>文档由拓展页直接修改（仅内存），保存时一次性写整个文件；资源追加仍通过
    /// <see cref="SkillResourceWriter"/>（MAN）或 <see cref="EffectExtensionPack"/>（特效包）
    /// 的备份 + 原子替换流程。所有文件读写都在本类内收口，
    /// 界面层不直接拼路径。</para>
    /// </summary>
    public sealed class SkillOverlayWorkspace
    {
        private readonly PageContext _ctx;
        private SkillOverlayDocument _document;
        private SkillOverlayDocument _baseline;
        private SkillResourceInventory _inventory;
        private EffectExtensionPack _extensionPack;

        public SkillOverlayWorkspace(PageContext ctx)
        {
            if (ctx == null) throw new ArgumentNullException("ctx");
            _ctx = ctx;
            _document = SkillOverlayDocument.Parse(string.Empty);
            _baseline = _document.Clone();
            ReloadAll();
        }

        // ---------------------------------------------------------------- 路径 / 状态

        public string DataDirectory { get; private set; }
        public string ManPath { get; private set; }
        public string EffectPath { get; private set; }
        public string LogicDirectory { get; private set; }
        public string LogicSkillsPath { get; private set; }
        public string ShimIniPath { get; private set; }
        public string HookDllPath { get; private set; }
        public string ExtensionPackDirectory { get; private set; }
        public string ExtensionPackManifestPath { get; private set; }
        public ShimLogicSettings Shim { get; private set; }

        /// <summary>当前保存目标之外的文档读写错误（为空表示没有）。</summary>
        public string DocumentError { get; private set; }

        /// <summary>资源清单读取错误（为空表示成功；Inventory 可能为 null）。</summary>
        public string InventoryError { get; private set; }

        public SkillOverlayDocument Document { get { return _document; } }
        public SkillOverlayDocument Baseline { get { return _baseline; } }
        public SkillResourceInventory Inventory { get { return _inventory; } }
        public EffectExtensionPack ExtensionPack { get { return _extensionPack; } }
        public string ExtensionPackError { get; private set; }
        /// <summary>原版 EFFECT.LIB 的表B 项数（拓展编号从它 + 1 开始）；未读到时为 0。</summary>
        public int OriginalEffectCount { get; private set; }

        public bool HasLogicDirectory { get { return !string.IsNullOrEmpty(LogicDirectory); } }
        public bool HasManLibrary { get { return !string.IsNullOrEmpty(ManPath) && File.Exists(ManPath); } }
        public bool HasEffectLibrary { get { return !string.IsNullOrEmpty(EffectPath) && File.Exists(EffectPath); } }
        public bool HasHookDll { get { return !string.IsNullOrEmpty(HookDllPath) && File.Exists(HookDllPath); } }
        public bool HasInventory { get { return _inventory != null; } }
        public bool HasExtensionPackFile
        {
            get
            {
                return !string.IsNullOrEmpty(ExtensionPackManifestPath) &&
                       File.Exists(ExtensionPackManifestPath);
            }
        }
        public bool IsGameRunning { get { return _ctx.GameWatcher != null && _ctx.GameWatcher.IsRunning; } }

        // ---------------------------------------------------------------- 载入 / 刷新

        /// <summary>重新解析游戏目录、shim.ini、logic-skills.txt 与资源清单（丢弃内存修改）。</summary>
        public void ReloadAll()
        {
            if (_ctx.Dir == null || !_ctx.Dir.IsValid)
            {
                DataDirectory = string.Empty;
                ManPath = null;
                EffectPath = null;
                LogicDirectory = null;
                LogicSkillsPath = null;
                ShimIniPath = null;
                HookDllPath = null;
                ExtensionPackDirectory = null;
                ExtensionPackManifestPath = null;
                Shim = new ShimLogicSettings();
            }
            else
            {
                DataDirectory = _ctx.Dir.DataDirectory;
                ManPath = string.IsNullOrEmpty(DataDirectory) ? null : Path.Combine(DataDirectory, "MAN.LIB");
                EffectPath = string.IsNullOrEmpty(DataDirectory) ? null : Path.Combine(DataDirectory, "EFFECT.LIB");
                LogicDirectory = _ctx.Dir.LogicDirectory;
                LogicSkillsPath = _ctx.Dir.LogicSkillsPath;
                ShimIniPath = _ctx.Dir.ShimIniPath;
                HookDllPath = string.IsNullOrEmpty(LogicDirectory)
                    ? null : Path.Combine(LogicDirectory, "shuihu-hook.dll");
                ExtensionPackDirectory = EffectExtensionPack.DirectoryForLogic(LogicDirectory);
                ExtensionPackManifestPath = string.IsNullOrEmpty(ExtensionPackDirectory)
                    ? null : Path.Combine(ExtensionPackDirectory, EffectExtensionPack.ManifestFileName);
                Shim = ShimConfig.ReadLogicSettings(ShimIniPath);
            }
            ReloadDocument();
            ReloadResources();
        }

        /// <summary>只重新读取 logic-skills.txt（保留当前资源清单）。</summary>
        public void ReloadDocument()
        {
            DocumentError = null;
            if (string.IsNullOrEmpty(LogicSkillsPath))
            {
                _document = SkillOverlayDocument.Parse(string.Empty);
                DocumentError = HasLogicDirectory
                    ? "找不到逻辑层文件路径"
                    : "未找到逻辑层 bin 目录（需包含 shim.ini 或 shuihu-hook.dll），无法读取 logic-skills.txt";
            }
            else
            {
                try
                {
                    _document = SkillOverlayDocument.Load(LogicSkillsPath);
                }
                catch (Exception ex)
                {
                    _document = SkillOverlayDocument.Parse(string.Empty);
                    DocumentError = "读取 logic-skills.txt 失败：" + ex.Message;
                }
            }
            _baseline = _document.Clone();
        }

        /// <summary>重新读取 MAN/EFFECT 资源清单和拓展特效包；失败时保留错误并把对应对象置空。</summary>
        public void ReloadResources()
        {
            _inventory = null;
            _extensionPack = null;
            InventoryError = null;
            ExtensionPackError = null;
            OriginalEffectCount = 0;
            if (!HasManLibrary || !HasEffectLibrary)
            {
                var missing = new System.Collections.Generic.List<string>();
                if (!HasManLibrary) missing.Add("Data\\MAN.LIB");
                if (!HasEffectLibrary) missing.Add("Data\\EFFECT.LIB");
                InventoryError = "缺少资源文件：" + string.Join("、", missing.ToArray());
                return;
            }

            ShMan man = null;
            ShEffect effect = null;
            try
            {
                int rc = ShMan.Open(ManPath, out man);
                if (rc != 0 || man == null)
                {
                    InventoryError = "打不开 MAN.LIB（Core 返回 " + rc + "）";
                    return;
                }
                rc = ShEffect.Open(EffectPath, out effect);
                if (rc != 0 || effect == null)
                {
                    InventoryError = "打不开 EFFECT.LIB（Core 返回 " + rc + "）";
                    return;
                }
                OriginalEffectCount = effect.Nb;

                EffectExtensionPack pack = null;
                if (!string.IsNullOrEmpty(ExtensionPackManifestPath) &&
                    File.Exists(ExtensionPackManifestPath))
                {
                    try
                    {
                        pack = EffectExtensionPack.Load(ExtensionPackDirectory);
                        string packError = pack.ValidateAgainstEffectCount(effect.Nb);
                        if (packError != null)
                        {
                            ExtensionPackError = "拓展特效包与原版 EFFECT 编号不匹配：" + packError;
                            pack = null;
                        }
                    }
                    catch (Exception ex)
                    {
                        ExtensionPackError = "读取拓展特效包失败：" + ex.Message;
                        pack = null;
                    }
                }
                _extensionPack = pack;
                _inventory = SkillResourceInventory.Read(man, effect, pack);
            }
            catch (Exception ex)
            {
                InventoryError = "读取 MAN/EFFECT 资源清单失败：" + ex.Message;
                _inventory = null;
            }
            finally
            {
                if (effect != null) effect.Close();
                if (man != null) man.Close();
            }
        }

        // ---------------------------------------------------------------- 脏标记 / 保存 / 还原

        /// <summary>文档中是否有与已保存基线不同的覆盖（空定义不计）。</summary>
        public bool IsDirty
        {
            get { return !DocumentsDataEqual(_document, _baseline); }
        }

        public bool IsCurrentDirty(int classIndex, int skillIndex)
        {
            SkillOverlayDefinition current = _document.Find(classIndex, skillIndex);
            SkillOverlayDefinition baseline = _baseline.Find(classIndex, skillIndex);
            if (current == null) return baseline != null && baseline.HasOverrides;
            if (baseline == null) return current.HasOverrides;
            return !current.DataEquals(baseline);
        }

        /// <summary>保存整个 logic-skills.txt；返回备份路径（新建文件时为 null）。</summary>
        public bool SaveOverlay(out string backupPath, out string error)
        {
            backupPath = null;
            error = null;
            if (string.IsNullOrEmpty(LogicSkillsPath))
            {
                error = "未找到逻辑层目录，无法确定 logic-skills.txt 的保存路径";
                return false;
            }
            try
            {
                backupPath = _document.Save(LogicSkillsPath);
                _baseline = _document.Clone();
                DocumentError = null;
                return true;
            }
            catch (Exception ex)
            {
                error = "保存 logic-skills.txt 失败：" + ex.Message;
                return false;
            }
        }

        /// <summary>只把当前技能恢复成已保存基线的样子（不影响其它技能）。</summary>
        public void RestoreCurrentFromBaseline(int classIndex, int skillIndex)
        {
            _document.ReplaceDefinitionFrom(_baseline, classIndex, skillIndex);
        }

        // ---------------------------------------------------------------- 资源追加 / 拓展特效

        /// <summary>向 MAN.LIB 追加一个动作组（备份/原子替换/重读校验由 Core 完成）。</summary>
        public ManActionAppendResult CreateActionGroup(int classIndex, int sourceGroupIndex)
        {
            if (!HasManLibrary)
                throw new InvalidOperationException("找不到 Data\\MAN.LIB，无法追加动作组");
            ManActionAppendResult result =
                SkillResourceWriter.AppendManActionGroup(ManPath, classIndex, 0, sourceGroupIndex);
            ReloadResources();
            return result;
        }

        /// <summary>
        /// 从导出的特效修改素材目录导入一个拓展特效，只写
        /// <c>bin\effects-ext</c>；原版 EFFECT.LIB 保持只读。导入后重新读取资源清单。
        /// </summary>
        public ExtensionEffectImportResult ImportEffectFromPackage(string sourceDirectory)
        {
            if (string.IsNullOrEmpty(ExtensionPackDirectory))
                throw new InvalidOperationException("未找到逻辑层 bin 目录，无法写拓展特效包");
            if (!HasEffectLibrary)
                throw new InvalidOperationException("找不到 Data\\EFFECT.LIB，无法读取原版特效数量");
            string palettePath = string.IsNullOrEmpty(DataDirectory)
                ? null : Path.Combine(DataDirectory, "DEFAULT.PAL");
            if (string.IsNullOrEmpty(palettePath) || !File.Exists(palettePath))
                throw new InvalidOperationException("找不到 Data\\DEFAULT.PAL，无法把 PNG 颜色映射到游戏调色板");

            ShEffect effect = null;
            ExtensionEffectImportResult result;
            try
            {
                int rc = ShEffect.Open(EffectPath, out effect);
                if (rc != 0 || effect == null)
                    throw new InvalidOperationException("打不开 EFFECT.LIB（Core 返回 " + rc + "）");
                result = EffectExtensionPack.ImportFromExportFolder(
                    ExtensionPackDirectory, sourceDirectory, effect.Nb, palettePath);
            }
            finally
            {
                if (effect != null) effect.Close();
            }
            ReloadResources();
            return result;
        }

        /// <summary>
        /// 预检导出素材包：targetEffectId = 0 表示追加，大于 0 表示替换。
        /// 只读取/校验，不写文件。
        /// </summary>
        public ExtensionEffectSourcePreview PreviewImportEffect(string sourceDirectory,
                                                               int targetEffectId = 0)
        {
            string palettePath = RequireEffectPalettePath();
            return EffectExtensionPack.InspectExportFolder(
                ExtensionPackDirectory, sourceDirectory, OriginalEffectCount, palettePath,
                targetEffectId);
        }

        public ExtensionEffectSourcePreview PreviewPngSequenceImport(string pngDirectory, int hit,
                                                                   string name,
                                                                   EffectExtensionPngAnchorMode anchorMode)
        {
            string palettePath = RequireEffectPalettePath();
            return EffectExtensionPack.InspectPngSequence(
                ExtensionPackDirectory, pngDirectory, OriginalEffectCount, palettePath,
                hit, name, anchorMode);
        }

        public ExtensionEffectImportResult RenameExtensionEffect(int effectId, string newName)
        {
            RequireEffectPackDirectory();
            ExtensionEffectImportResult result = EffectExtensionPack.RenameEffect(
                ExtensionPackDirectory, effectId, newName, OriginalEffectCount);
            ReloadResources();
            return result;
        }

        public ExtensionEffectImportResult ReplaceExtensionEffect(int effectId, string sourceDirectory)
        {
            string palettePath = RequireEffectPalettePath();
            ExtensionEffectImportResult result = EffectExtensionPack.ReplaceFromExportFolder(
                ExtensionPackDirectory, effectId, sourceDirectory, OriginalEffectCount, palettePath);
            ReloadResources();
            return result;
        }

        public ExtensionEffectImportResult ImportPngSequence(string pngDirectory, int hit, string name,
                                                            EffectExtensionPngAnchorMode anchorMode)
        {
            string palettePath = RequireEffectPalettePath();
            ExtensionEffectImportResult result = EffectExtensionPack.ImportFromPngSequence(
                ExtensionPackDirectory, pngDirectory, OriginalEffectCount, palettePath,
                hit, name, anchorMode);
            ReloadResources();
            return result;
        }

        /// <summary>
        /// 删除一个拓展特效，后续编号整体前移。若 logic-skills 引用了受影响编号，会先在副本上
        /// 重映射并保存；保存失败则用包备份恢复，避免包与脚本编号不一致。
        /// </summary>
        public ExtensionEffectRenumberResult DeleteExtensionEffect(int effectId,
            out int referencesChanged, out int referencesCleared, out bool logicSkillsSaved)
        {
            RequireEffectPackDirectory();
            ExtensionEffectRenumberResult result = EffectExtensionPack.DeleteEffect(
                ExtensionPackDirectory, effectId, OriginalEffectCount);
            ApplyRenumberReferences(result, out referencesChanged, out referencesCleared,
                out logicSkillsSaved);
            return result;
        }

        /// <summary>移动拓展特效到新的列表位置（0 基），并同步重映射/保存 logic-skills 引用。</summary>
        public ExtensionEffectRenumberResult MoveExtensionEffect(int effectId, int newIndex,
            out int referencesChanged, out int referencesCleared, out bool logicSkillsSaved)
        {
            RequireEffectPackDirectory();
            ExtensionEffectRenumberResult result = EffectExtensionPack.MoveEffect(
                ExtensionPackDirectory, effectId, newIndex, OriginalEffectCount);
            ApplyRenumberReferences(result, out referencesChanged, out referencesCleared,
                out logicSkillsSaved);
            return result;
        }

        private string RequireEffectPalettePath()
        {
            RequireEffectPackDirectory();
            if (!HasEffectLibrary)
                throw new InvalidOperationException("找不到 Data\\EFFECT.LIB，无法读取原版特效数量");
            if (OriginalEffectCount <= 0)
                throw new InvalidOperationException("尚未读取原版 EFFECT.LIB 的特效数量");
            string palettePath = string.IsNullOrEmpty(DataDirectory)
                ? null : Path.Combine(DataDirectory, "DEFAULT.PAL");
            if (string.IsNullOrEmpty(palettePath) || !File.Exists(palettePath))
                throw new InvalidOperationException("找不到 Data\\DEFAULT.PAL，无法把 PNG 颜色映射到游戏调色板");
            return palettePath;
        }

        private void RequireEffectPackDirectory()
        {
            if (string.IsNullOrEmpty(ExtensionPackDirectory))
                throw new InvalidOperationException("未找到逻辑层 bin 目录，无法写拓展特效包");
            if (OriginalEffectCount <= 0)
                throw new InvalidOperationException("尚未读取原版 EFFECT.LIB 的特效数量");
        }

        private void ApplyRenumberReferences(ExtensionEffectRenumberResult result,
            out int referencesChanged, out int referencesCleared, out bool logicSkillsSaved)
        {
            referencesChanged = 0;
            referencesCleared = 0;
            logicSkillsSaved = false;

            SkillOverlayDocument trial = _document.Clone();
            int cleared;
            int changed = trial.RemapEffectReferences(delegate(int oldId)
            {
                int newId;
                return result.IdMap.TryGetValue(oldId, out newId) ? newId : oldId;
            }, out cleared);
            referencesCleared = cleared;

            if (changed > 0)
            {
                if (string.IsNullOrEmpty(LogicSkillsPath))
                    RestorePackAfterScriptFailure(result,
                        "找不到 logic-skills.txt 的保存路径，无法同步特效引用");
                try
                {
                    trial.Save(LogicSkillsPath);
                }
                catch (Exception ex)
                {
                    RestorePackAfterScriptFailure(result,
                        "保存 logic-skills.txt 失败：" + ex.Message);
                }
                _document = trial;
                _baseline = trial.Clone();
                DocumentError = null;
                referencesChanged = changed;
                logicSkillsSaved = true;
            }
            ReloadResources();
        }

        private void RestorePackAfterScriptFailure(ExtensionEffectRenumberResult result,
                                                   string message)
        {
            string restoreError = null;
            bool restored = false;
            if (!string.IsNullOrEmpty(result.BackupDirectory))
            {
                restored = EffectExtensionPack.RestorePackDirectory(
                    ExtensionPackDirectory, result.BackupDirectory, out restoreError);
            }
            ReloadResources();
            string tail = restored
                ? "已用备份目录恢复拓展特效包。"
                : (string.IsNullOrEmpty(result.BackupDirectory)
                    ? "没有可用的拓展包备份目录，请手动检查拓展包。"
                    : "恢复拓展特效包失败：" + restoreError);
            throw new InvalidOperationException(message + "。" + tail);
        }

        // ---------------------------------------------------------------- 比较

        private static bool DocumentsDataEqual(SkillOverlayDocument a, SkillOverlayDocument b)
        {
            if (a.PreservedLines.Count != b.PreservedLines.Count) return false;
            for (int i = 0; i < a.PreservedLines.Count; i++)
                if (!string.Equals(a.PreservedLines[i], b.PreservedLines[i], StringComparison.Ordinal))
                    return false;

            int ai = 0, bi = 0;
            while (true)
            {
                while (ai < a.Definitions.Count && !a.Definitions[ai].HasOverrides) ai++;
                while (bi < b.Definitions.Count && !b.Definitions[bi].HasOverrides) bi++;
                if (ai >= a.Definitions.Count || bi >= b.Definitions.Count)
                    return ai >= a.Definitions.Count && bi >= b.Definitions.Count;
                SkillOverlayDefinition da = a.Definitions[ai];
                SkillOverlayDefinition db = b.Definitions[bi];
                if (da.ClassIndex != db.ClassIndex || da.SkillIndex != db.SkillIndex ||
                    !da.DataEquals(db)) return false;
                ai++;
                bi++;
            }
        }
    }
}
