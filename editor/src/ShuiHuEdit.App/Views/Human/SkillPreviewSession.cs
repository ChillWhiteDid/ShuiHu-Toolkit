using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using ShuiHuEdit.App.Services;
using ShuiHuEdit.App.Views.Dialogs;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.Views.Human
{
    /// <summary>
    /// 一次技能释放预览的输入快照和资源句柄：读取基础技能 + 可选的 logic-skills 定义，
    /// 打开 DEFAULT.PAL / MAN.LIB / EFFECT.LIB（有拓展特效包时改用内存合并库，不写临时文件），供页内预览和
    /// 「放大窗口」共用。页面数据、覆盖定义、逐段 fx 和形状都只在这里合成一次，预览控件不自己读文件。
    /// </summary>
    public sealed class SkillPreviewSession : IDisposable
    {
        private bool _disposed;

        public ShPal Pal { get; private set; }
        public ShMan Man { get; private set; }
        public ShEffect Effect { get; private set; }

        public int ClassIndex { get; private set; }
        public int ActionCode { get; private set; }
        public int ActionGroup { get; private set; }
        /// <summary>有效整招特效号（1 基；0 = 无特效）。</summary>
        public int EffectId { get; private set; }
        /// <summary>EFFECT.LIB 下标（= EffectId - 1；-1 = 无特效）。</summary>
        public int EffectIndex { get; private set; }
        public int Reach { get; private set; }
        public int MinReach { get; private set; }
        public int Aoe { get; private set; }
        public int Category { get; private set; }
        public int[] SegmentEffectIds { get; private set; }
        /// <summary>有效阶段 1 特效号（1 基；0 = 该阶段不追加）。</summary>
        public int Stage1EffectId { get; private set; }
        /// <summary>有效阶段 2 特效号（1 基；0 = 该阶段不追加）。</summary>
        public int Stage2EffectId { get; private set; }
        /// <summary>按 1 基特效号索引的命中帧表（原版 + 当前拓展包）；未知/不可达为 -1。</summary>
        public int[] EffectHits { get; private set; }
        public List<SkillOverlayShapeCell> ShapeCells { get; private set; }
        public string Title { get; private set; }
        public string Info { get; private set; }

        private SkillPreviewSession()
        {
        }

        /// <summary>
        /// 从当前人物记录与工作区文档构建一次预览。失败时 <paramref name="error"/> 给出可展示的原因；
        /// 失败路径会自行关闭已经打开的资源，成功路径的资源由调用方通过 <see cref="Dispose"/> 关闭。
        /// </summary>
        public static bool TryCreate(ShHuman human, int classIndex, int skillIndex,
                                     SkillOverlayWorkspace workspace,
                                     out SkillPreviewSession session, out string error)
        {
            session = null;
            error = null;
            if (human == null)
            {
                error = "没有可预览的人物数据。";
                return false;
            }
            if (classIndex < 0 || classIndex >= human.Count)
            {
                error = "职业编号超出范围：" + classIndex;
                return false;
            }
            if (skillIndex < 0 || skillIndex >= human.SkillCount(classIndex))
            {
                error = "技能序号超出范围：" + skillIndex;
                return false;
            }
            if (workspace == null)
            {
                error = "未找到游戏目录/资源工作区，无法确定 DEFAULT.PAL 与 MAN.LIB / EFFECT.LIB 的位置。";
                return false;
            }

            string dataDir = workspace.DataDirectory;
            if (string.IsNullOrEmpty(dataDir))
            {
                error = "请先在工具条选择游戏目录（预览需要 Data\\MAN.LIB / EFFECT.LIB 与 DEFAULT.PAL）。";
                return false;
            }

            string palPath = Path.Combine(dataDir, "DEFAULT.PAL");
            ShPal pal;
            if (ShPal.Load(palPath, out pal) != 0)
            {
                error = "找不到或读不了 " + palPath + "。";
                return false;
            }

            string manPath = Path.Combine(dataDir, "MAN.LIB");
            ShMan man;
            int manRc = ShMan.Open(manPath, out man);
            if (manRc != 0)
            {
                error = "打不开 " + manPath + "（Core 返回 " + manRc + "）。";
                return false;
            }

            ShEffect eff = null;
            bool keepResources = false;
            bool usedExtensionPack = false;
            try
            {
                SkillOverlayDefinition def = workspace.Document.Find(classIndex, skillIndex);
                int sid = human.SkillSid(classIndex, skillIndex);
                string skillName = NamesData.SkillName(sid);
                int baseAction = human.SkillAction(classIndex, skillIndex);
                int baseEffect = human.SkillAoe(classIndex, skillIndex);          // +0x06 特效号/SE
                int baseAoe = human.SkillRange(classIndex, skillIndex);            // +0x10 范围半径
                int baseReach = human.SkillReach(classIndex, skillIndex);          // +0x0D 射程
                int baseMinReach = human.SkillMinReach(classIndex, skillIndex);    // +0x0C 最小射程
                int baseCat = human.SkillCat(classIndex, skillIndex);              // +0x02 类别
                int baseStage1 = human.SkillStage1Effect(classIndex, skillIndex);  // +0x18 阶段 1
                int baseStage2 = human.SkillStage2Effect(classIndex, skillIndex);  // +0x1A 阶段 2

                int action = def != null && def.Action.HasValue ? def.Action.Value : baseAction;
                int effect = def != null && def.Effect.HasValue ? def.Effect.Value : baseEffect;
                int aoe = def != null && def.Width.HasValue ? def.Width.Value : baseAoe;
                int reach = def != null && def.Range.HasValue ? def.Range.Value : baseReach;
                int cat = def != null && def.Category.HasValue ? def.Category.Value : baseCat;
                int stage1 = def != null && def.Stage1Effect.HasValue ? def.Stage1Effect.Value : baseStage1;
                int stage2 = def != null && def.Stage2Effect.HasValue ? def.Stage2Effect.Value : baseStage2;

                bool hasSegmentFx = false;
                if (def != null)
                {
                    for (int i = 0; i < def.Segments.Length; i++)
                        if (def.Segments[i].Fx.HasValue) { hasSegmentFx = true; break; }
                }
                int[] segmentEffectIds = null;
                if (hasSegmentFx)
                {
                    segmentEffectIds = new int[def.Segments.Length];
                    for (int i = 0; i < def.Segments.Length; i++)
                        segmentEffectIds[i] = def.Segments[i].Fx ?? effect;
                }
                List<SkillOverlayShapeCell> shapeCells = null;
                if (def != null && def.ShapeCells.Count > 0)
                    shapeCells = new List<SkillOverlayShapeCell>(def.ShapeCells);

                bool needEffect = false;
                if (segmentEffectIds != null)
                {
                    for (int i = 0; i < segmentEffectIds.Length; i++)
                        if (segmentEffectIds[i] > 0) { needEffect = true; break; }
                }
                else
                {
                    needEffect = effect > 0;
                }

                if (needEffect)
                {
                    string effPath = Path.Combine(dataDir, "EFFECT.LIB");
                    EffectExtensionPack extPack = workspace.ExtensionPack;
                    if (extPack != null && extPack.Effects.Count > 0 && File.Exists(effPath))
                    {
                        byte[] merged = extPack.BuildMergedEffectLibrary(File.ReadAllBytes(effPath));
                        usedExtensionPack = true;
                        if (ShEffect.OpenMemory(merged, out eff) != 0) eff = null;
                    }
                    else if (ShEffect.Open(effPath, out eff) != 0) eff = null; // 特效库缺失：仍可预览人物动作
                }

                int[] effectHits = EffectHitTable.CreateEmpty();
                string hitNote = null;
                string gameRoot = null;
                try
                {
                    gameRoot = Path.GetDirectoryName(Path.GetFullPath(
                        dataDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
                }
                catch (ArgumentException) { }
                catch (NotSupportedException) { }
                string gameExe = string.IsNullOrEmpty(gameRoot)
                    ? null : Path.Combine(gameRoot, "ShuiHu.exe");
                if (!string.IsNullOrEmpty(gameExe) && File.Exists(gameExe))
                {
                    try { effectHits = EffectHitTable.LoadOriginal(gameExe); }
                    catch (Exception ex) { hitNote = "原版命中表读取失败：" + ex.Message; }
                }
                else
                {
                    hitNote = "找不到 ShuiHu.exe，无法读取原版特效命中表。";
                }
                EffectHitTable.ApplyExtensionPack(effectHits, workspace.ExtensionPack);

                string title = "技能释放预览 — " + skillName +
                               (def != null && def.HasOverrides ? "（含拓展有效值）" : string.Empty);

                var sb = new StringBuilder();
                sb.Append(NamesData.CharName(classIndex)).Append("（职业 ").Append(classIndex)
                  .Append("）· SID ").Append(sid)
                  .Append(" · 学习等级 ").Append(human.SkillLevel(classIndex, skillIndex))
                  .Append("\r\n");
                sb.Append("有效值：动作组 ").Append(action)
                  .Append(SkillResourceBaseline.IsOriginalAction0Group(classIndex, action) ? "" : "（非原版/新增）")
                  .Append(" · 整招特效 ").Append(effect)
                  .Append(SkillResourceBaseline.IsOriginalEffect(effect) || effect == 0 ? "" : "（新增）")
                  .Append(" · 类别 ").Append(cat)
                  .Append(" · 范围半径 ").Append(aoe)
                  .Append(" · 射程 ").Append(reach)
                  .Append(" · 最小射程 ").Append(baseMinReach);
                bool visualChanged = action != baseAction || effect != baseEffect ||
                                     cat != baseCat || aoe != baseAoe || reach != baseReach;
                if (visualChanged)
                {
                    sb.Append("\r\n基础页当前值：动作组 ").Append(baseAction)
                      .Append(" · 整招特效 ").Append(baseEffect)
                      .Append(" · 类别 ").Append(baseCat)
                      .Append(" · 范围半径 ").Append(baseAoe)
                      .Append(" · 射程 ").Append(baseReach);
                }
                sb.Append("\r\n阶段特效：阶段 1=").Append(stage1)
                  .Append(FormatHitNote(stage1, effectHits))
                  .Append(" · 阶段 2=").Append(stage2)
                  .Append(FormatHitNote(stage2, effectHits));
                if (stage1 != baseStage1 || stage2 != baseStage2)
                {
                    sb.Append("（基础值 ").Append(baseStage1).Append('/').Append(baseStage2)
                      .Append("）");
                }
                sb.Append("；预览按各特效自身命中帧模拟阶段 0→1→2 链，阶段 2 需要当前格有合法目标（预览控件中可假定有/无）；能生成阶段 2 时最终结算只在阶段 2，否则在前一阶段命中处收尾；真实伤害与音效仍未模拟。");
                if (hitNote != null)
                    sb.Append("\r\n命中表：" + hitNote);
                if (hasSegmentFx)
                {
                    sb.Append("\r\n逐段 fx：");
                    for (int i = 0; i < segmentEffectIds.Length; i++)
                    {
                        if (i > 0) sb.Append(" / ");
                        sb.Append("段").Append(i + 1).Append("=").Append(segmentEffectIds[i]);
                    }
                    sb.Append("（可在预览底部切换段）");
                }
                if (shapeCells != null)
                {
                    sb.Append("\r\n自定义命中形状 ").Append(shapeCells.Count)
                      .Append(" 格（相对目标；不改变目标选择、射程与高亮）");
                }
                sb.Append("\r\n逻辑覆盖：")
                  .Append(def != null && def.HasOverrides
                      ? "已应用 logic-skills.txt（含未保存编辑）"
                      : "无（使用基础值）");
                if (usedExtensionPack)
                    sb.Append("\r\n特效预览：内存合并 bin\\effects-ext（仅预览，不写原版 EFFECT.LIB）");
                if (def != null && def.HasBaseOverrides)
                    sb.Append("\r\n提示：该定义还保留了基础字段覆盖，游戏运行以覆盖后的有效值为准。");
                sb.Append("\r\n背景为代码绘制的临时等距格子（与游戏 46×23 投影一致），不代表真实关卡。");

                session = new SkillPreviewSession
                {
                    Pal = pal,
                    Man = man,
                    Effect = eff,
                    ClassIndex = classIndex,
                    ActionCode = 0,
                    ActionGroup = action,
                    EffectId = effect,
                    EffectIndex = effect > 0 ? effect - 1 : -1,
                    Reach = reach,
                    MinReach = baseMinReach,
                    Aoe = aoe,
                    Category = cat,
                    SegmentEffectIds = segmentEffectIds,
                    Stage1EffectId = stage1,
                    Stage2EffectId = stage2,
                    EffectHits = effectHits,
                    ShapeCells = shapeCells,
                    Title = title,
                    Info = sb.ToString()
                };
                keepResources = true;
                return true;
            }
            catch (Exception ex)
            {
                error = "准备预览失败：" + ex.Message;
                return false;
            }
            finally
            {
                if (!keepResources)
                {
                    if (eff != null) { try { eff.Close(); } catch (Exception) { } }
                    try { man.Close(); } catch (Exception) { }
                }
            }
        }

        /// <summary>创建可嵌入标签页的预览控件；<paramref name="showHeader"/> = false 时隐藏标题/详细说明。</summary>
        public SkillPlayPreviewControl CreateControl(bool showHeader)
        {
            var control = new SkillPlayPreviewControl(Pal, Man, Effect, ClassIndex, ActionCode,
                ActionGroup, EffectIndex, Reach, MinReach, Aoe, Category, Title, Info,
                SegmentEffectIds, ShapeCells, Stage1EffectId, Stage2EffectId, EffectHits);
            control.ShowHeader = showHeader;
            return control;
        }

        /// <summary>创建「放大窗口」的独立窗口，仍使用同一批已打开的资源。</summary>
        public SkillPlayPreviewWindow CreateWindow()
        {
            return new SkillPlayPreviewWindow(Pal, Man, Effect, ClassIndex, ActionCode,
                ActionGroup, EffectIndex, Reach, MinReach, Aoe, Category, Title, Info,
                SegmentEffectIds, ShapeCells, Stage1EffectId, Stage2EffectId, EffectHits);
        }

        private static string FormatHitNote(int effectId, int[] hits)
        {
            if (effectId <= 0 || hits == null || effectId >= hits.Length) return string.Empty;
            int hit = hits[effectId];
            if (hit == EffectHitTable.Unknown) return "（hit 未知）";
            return "（hit " + hit.ToString(CultureInfo.InvariantCulture) + "）";
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (Effect != null)
            {
                try { Effect.Close(); } catch (Exception) { }
                Effect = null;
            }
            if (Man != null)
            {
                try { Man.Close(); } catch (Exception) { }
                Man = null;
            }
            Pal = null;
        }
    }
}
