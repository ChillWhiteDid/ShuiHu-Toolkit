using System;
using System.Collections.Generic;
using System.Windows;
using ShuiHuEdit.App.Views.Human;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.Views.Dialogs
{
    /// <summary>
    /// 独立的大预览窗口：复用 <see cref="SkillPlayPreviewControl"/>，可从技能面板页内预览的
    /// 「放大窗口」打开。页内预览与这里共用同一个控件实现，参数、目标选择和逐段 fx 行为完全一致。
    /// </summary>
    public partial class SkillPlayPreviewWindow : Window
    {
        private readonly SkillPlayPreviewControl _control;

        /// <summary>供 XAML 设计器使用。</summary>
        public SkillPlayPreviewWindow()
        {
            InitializeComponent();
            Closed += OnWindowClosed;
        }

        public SkillPlayPreviewWindow(ShPal pal, ShMan man, ShEffect eff, int cls, int action,
                                      int groupK, int effect, int reach, int minReach, int aoe, int cat,
                                      string title, string info,
                                      int[] segmentEffectIds = null,
                                      IList<SkillOverlayShapeCell> shapeCells = null,
                                      int stage1EffectId = 0,
                                      int stage2EffectId = 0,
                                      int[] effectHits = null)
            : this()
        {
            _control = new SkillPlayPreviewControl(pal, man, eff, cls, action, groupK, effect,
                reach, minReach, aoe, cat, title, info, segmentEffectIds, shapeCells,
                stage1EffectId, stage2EffectId, effectHits);
            PreviewHost.Content = _control;
            Title = title ?? "技能释放预览";
        }

        public int CasterFrameCount { get { return _control != null ? _control.CasterFrameCount : 0; } }
        public int EffectFrameCount { get { return _control != null ? _control.EffectFrameCount : 0; } }
        public int FootprintCount { get { return _control != null ? _control.FootprintCount : 0; } }
        public int PatternKind { get { return _control != null ? _control.PatternKind : 0; } }
        public int CandidateCount { get { return _control != null ? _control.CandidateCount : 0; } }
        public int TargetCellX { get { return _control != null ? _control.TargetCellX : 0; } }
        public int TargetCellY { get { return _control != null ? _control.TargetCellY : 0; } }
        public int TargetDistance { get { return _control != null ? _control.TargetDistance : 0; } }
        public int Facing { get { return _control != null ? _control.Facing : 0; } }
        public int SegmentCount { get { return _control != null ? _control.SegmentCount : 0; } }
        public int CurrentSegment { get { return _control != null ? _control.CurrentSegment : 0; } }
        public int CurrentEffectId { get { return _control != null ? _control.CurrentEffectId : 0; } }
        public bool HasCustomShape { get { return _control != null && _control.HasCustomShape; } }
        public int Stage1EffectId { get { return _control != null ? _control.Stage1EffectId : 0; } }
        public int Stage1FrameCount { get { return _control != null ? _control.Stage1FrameCount : 0; } }
        public int Stage2EffectId { get { return _control != null ? _control.Stage2EffectId : 0; } }
        public int Stage2FrameCount { get { return _control != null ? _control.Stage2FrameCount : 0; } }
        public bool StageTargetAssumed { get { return _control != null && _control.StageTargetAssumed; } }
        public int StageChainStepCount { get { return _control != null ? _control.StageChainStepCount : 0; } }
        public int StageChainEndFrame { get { return _control != null ? _control.StageChainEndFrame : 0; } }
        public int StageSettlementFrame { get { return _control != null ? _control.StageSettlementFrame : -1; } }
        public int StageSettlementStage { get { return _control != null ? _control.StageSettlementStage : -1; } }
        public string StageChainSummary { get { return _control != null ? _control.StageChainSummary : string.Empty; } }

        public void SetTargetCell(int gx, int gy)
        {
            if (_control != null) _control.SetTargetCell(gx, gy);
        }

        public void SelectPreviewSegment(int index)
        {
            if (_control != null) _control.SelectPreviewSegment(index);
        }

        public void SetStageTargetAssumed(bool assumed)
        {
            if (_control != null) _control.SetStageTargetAssumed(assumed);
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void OnWindowClosed(object sender, EventArgs e)
        {
            if (_control != null) _control.StopTimer();
        }
    }
}
