using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.Tests
{
    /// <summary>
    /// 三个示例技能包（公孫勝/史進/楊志）的离线自动化覆盖：
    /// 素材包导入、技能快照字段、原版命中值、阶段链（假定有/无合法目标）。
    /// 游戏内按职业施放仍需要对应职业角色；本套件验证不写 Human/Logic 文件。
    /// </summary>
    public sealed class SampleSkillPackageTests : ITestSuite
    {
        public string Name { get { return "sampleskills"; } }

        private sealed class SampleSpec
        {
            public string PackageFolder;
            public int ClassIndex;
            public int SkillIndex;
            public int Sid;
            public int Action;
            public int Effect;
            public int Stage1;
            public int Stage2;
            public string[] EffectDirs;
            public int[] SourceEffectIds;
        }

        public void Run(TestRunner t)
        {
            string exportRoot = Path.Combine(TestPaths.RepoRoot, "out", "skill-export");
            string humanPath = Path.Combine(TestPaths.GameDataDir, "HUMAN.HUM");
            string effectPath = Path.Combine(TestPaths.GameDataDir, "EFFECT.LIB");
            string palPath = Path.Combine(TestPaths.GameDataDir, "DEFAULT.PAL");
            if (!Directory.Exists(exportRoot) || !File.Exists(humanPath) ||
                !File.Exists(effectPath) || !File.Exists(palPath))
            {
                TestRunner.Info("SKIP sampleskills：缺 out\\skill-export 或游戏数据文件");
                return;
            }

            SampleSpec[] specs =
            {
                new SampleSpec
                {
                    PackageFolder = "gongsunsheng-cangfeng-pojun-zhengfa-example",
                    ClassIndex = 2, SkillIndex = 4, Sid = 23, Action = 4,
                    Effect = 45, Stage1 = 0, Stage2 = 39,
                    EffectDirs = new[] { "effects/primary-fx45", "effects/layer3-fx39" },
                    SourceEffectIds = new[] { 45, 39 }
                },
                new SampleSpec
                {
                    PackageFolder = "shijin-kuanglongchuhai-example",
                    ClassIndex = 3, SkillIndex = 12, Sid = 44, Action = 2,
                    Effect = 14, Stage1 = 39, Stage2 = 40,
                    EffectDirs = new[] { "effects/primary-fx14", "effects/layer2-fx39",
                                         "effects/layer3-fx40" },
                    SourceEffectIds = new[] { 14, 39, 40 }
                },
                new SampleSpec
                {
                    PackageFolder = "yangzhi-yidaoliangduan-example",
                    ClassIndex = 14, SkillIndex = 3, Sid = 127, Action = 1,
                    Effect = 25, Stage1 = 9, Stage2 = 43,
                    EffectDirs = new[] { "effects/primary-fx25", "effects/layer2-fx9",
                                         "effects/layer3-fx43" },
                    SourceEffectIds = new[] { 25, 9, 43 }
                }
            };

            ShHuman human;
            if (ShHuman.Load(humanPath, out human) != 0 || human == null)
            {
                t.Fail("sampleskills：HUMAN.HUM 无法读取");
                return;
            }

            int originalNb;
            ShEffect original = null;
            try
            {
                if (ShEffect.Open(effectPath, out original) != 0 || original == null)
                {
                    t.Fail("sampleskills：EFFECT.LIB 无法读取");
                    return;
                }
                originalNb = original.Nb;
            }
            finally
            {
                if (original != null) original.Close();
            }

            int[] originalHits = null;
            string exe = Path.Combine(TestPaths.GameDir, "ShuiHu.exe");
            if (File.Exists(exe))
            {
                try { originalHits = EffectHitTable.LoadOriginal(exe); }
                catch (Exception) { originalHits = null; }
            }

            string work = TestPaths.FreshWorkDir("sampleskills");
            int ran = 0;
            for (int si = 0; si < specs.Length; si++)
            {
                SampleSpec spec = specs[si];
                string packageDir = Path.Combine(exportRoot, spec.PackageFolder);
                if (!Directory.Exists(packageDir))
                {
                    TestRunner.Info("SKIP sampleskills：" + spec.PackageFolder + " 不存在");
                    continue;
                }
                ran++;

                t.EqInt(spec.Sid, human.SkillSid(spec.ClassIndex, spec.SkillIndex),
                    "sampleskills：技能 SID " + spec.PackageFolder);
                t.EqInt(spec.Action, human.SkillAction(spec.ClassIndex, spec.SkillIndex),
                    "sampleskills：动作块 " + spec.PackageFolder);
                t.EqInt(spec.Effect, human.SkillAoe(spec.ClassIndex, spec.SkillIndex),
                    "sampleskills：主特效 " + spec.PackageFolder);
                t.EqInt(spec.Stage1, human.SkillStage1Effect(spec.ClassIndex, spec.SkillIndex),
                    "sampleskills：阶段 1 " + spec.PackageFolder);
                t.EqInt(spec.Stage2, human.SkillStage2Effect(spec.ClassIndex, spec.SkillIndex),
                    "sampleskills：阶段 2 " + spec.PackageFolder);

                string packDir = Path.Combine(work, "pack-" + si.ToString(CultureInfo.InvariantCulture));
                var sourceToNew = new Dictionary<int, int>();
                for (int ei = 0; ei < spec.EffectDirs.Length; ei++)
                {
                    int sourceId = spec.SourceEffectIds[ei];
                    string effectDir = Path.Combine(packageDir,
                        spec.EffectDirs[ei].Replace('/', Path.DirectorySeparatorChar));
                    if (!Directory.Exists(effectDir))
                    {
                        t.Fail("sampleskills：缺素材目录 " + effectDir);
                        continue;
                    }

                    ExtensionEffectSourcePreview preview = EffectExtensionPack.InspectExportFolder(
                        packDir, effectDir, originalNb, palPath);
                    t.EqInt(sourceId, preview.SourceEffectId,
                        "sampleskills：素材来源 " + spec.PackageFolder + " / " + spec.EffectDirs[ei]);
                    if (originalHits != null)
                        t.EqInt(originalHits[sourceId], preview.Hit,
                            "sampleskills：命中帧与原版一致 " + spec.PackageFolder + " / " +
                            spec.EffectDirs[ei]);

                    ExtensionEffectImportResult imported =
                        EffectExtensionPack.ImportFromExportFolder(packDir, effectDir, originalNb,
                            palPath);
                    t.EqInt(preview.EffectId, imported.NewEffectId,
                        "sampleskills：导入编号与预检一致 " + spec.PackageFolder);
                    t.EqInt(preview.FrameCount, imported.FrameCount,
                        "sampleskills：导入帧数与预检一致 " + spec.PackageFolder);
                    t.EqInt(preview.Hit, imported.Hit,
                        "sampleskills：导入 hit 与预检一致 " + spec.PackageFolder);
                    sourceToNew[sourceId] = imported.NewEffectId;
                }

                EffectExtensionPack pack = EffectExtensionPack.Load(packDir);
                t.Check(string.IsNullOrEmpty(pack.ValidateAgainstEffectCount(originalNb)),
                    "sampleskills：导入后的编号连续性 " + spec.PackageFolder);
                t.Check(sourceToNew.ContainsKey(spec.Effect) &&
                        (spec.Stage1 == 0 || sourceToNew.ContainsKey(spec.Stage1)) &&
                        (spec.Stage2 == 0 || sourceToNew.ContainsKey(spec.Stage2)),
                    "sampleskills：技能快照所需特效都在素材包中 " + spec.PackageFolder);

                EffectStageInfo stage0 = StageInfo(pack, sourceToNew, spec.Effect);
                EffectStageInfo stage1 = StageInfo(pack, sourceToNew, spec.Stage1);
                EffectStageInfo stage2 = StageInfo(pack, sourceToNew, spec.Stage2);
                EffectStageChainPlan plan = EffectStageChainPlanner.Build(stage0, stage1, stage2, true);
                var expectedStages = new List<int>();
                if (stage0 != null) expectedStages.Add(0);
                if (stage1 != null) expectedStages.Add(1);
                if (stage2 != null) expectedStages.Add(2);
                t.EqInt(expectedStages.Count, plan.Steps.Count,
                    "sampleskills：阶段链步数 " + spec.PackageFolder);
                for (int s = 0; s < expectedStages.Count && s < plan.Steps.Count; s++)
                    t.EqInt(expectedStages[s], plan.Steps[s].Stage,
                        "sampleskills：阶段链顺序 " + spec.PackageFolder + " 第 " + s + " 步");
                if (expectedStages.Count > 0)
                {
                    int last = expectedStages[expectedStages.Count - 1];
                    t.EqInt(last, plan.SettlementStage,
                        "sampleskills：最终结算阶段 " + spec.PackageFolder);
                    int settlement = 0;
                    for (int s = 0; s < expectedStages.Count; s++)
                    {
                        EffectStageInfo info = StageAt(expectedStages[s], stage0, stage1, stage2);
                        settlement += info.Hit;
                    }
                    t.EqInt(settlement, plan.SettlementFrame,
                        "sampleskills：最终结算帧 " + spec.PackageFolder);
                    EffectStageInfo lastInfo = StageAt(last, stage0, stage1, stage2);
                    int endFrame = settlement - lastInfo.Hit + lastInfo.FrameCount;
                    t.EqInt(endFrame, plan.EndFrame,
                        "sampleskills：链总长度 " + spec.PackageFolder);
                }

                if (spec.Stage2 != 0)
                {
                    EffectStageChainPlan noTarget =
                        EffectStageChainPlanner.Build(stage0, stage1, stage2, false);
                    var expectedNoTarget = new List<int>();
                    if (stage0 != null) expectedNoTarget.Add(0);
                    if (stage1 != null) expectedNoTarget.Add(1);
                    t.EqInt(expectedNoTarget.Count, noTarget.Steps.Count,
                        "sampleskills：无目标时不生成阶段 2 " + spec.PackageFolder);
                    if (expectedNoTarget.Count > 0)
                    {
                        t.EqInt(expectedNoTarget[expectedNoTarget.Count - 1],
                            noTarget.SettlementStage,
                            "sampleskills：无目标时结算阶段 " + spec.PackageFolder);
                        t.Check(noTarget.SettlementFrame > 0,
                            "sampleskills：无目标时仍能在前一阶段结算 " + spec.PackageFolder);
                    }
                }
            }
            if (ran == 0)
                TestRunner.Info("SKIP sampleskills：三个示例包目录都不存在");
        }

        private static EffectStageInfo StageInfo(EffectExtensionPack pack,
                                                 Dictionary<int, int> sourceToNew, int sourceId)
        {
            if (sourceId <= 0) return null;
            int newId;
            if (!sourceToNew.TryGetValue(sourceId, out newId)) return null;
            for (int i = 0; i < pack.Effects.Count; i++)
            {
                ExtensionEffect e = pack.Effects[i];
                if (e.EffectId == newId)
                    return new EffectStageInfo(newId, e.Frames.Count, e.Hit);
            }
            return null;
        }

        private static EffectStageInfo StageAt(int stage, EffectStageInfo stage0,
                                               EffectStageInfo stage1, EffectStageInfo stage2)
        {
            if (stage == 0) return stage0;
            if (stage == 1) return stage1;
            return stage2;
        }
    }
}
