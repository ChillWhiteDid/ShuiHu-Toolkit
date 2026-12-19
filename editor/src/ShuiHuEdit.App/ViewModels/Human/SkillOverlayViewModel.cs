using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using ShuiHuEdit.App.Infrastructure;
using ShuiHuEdit.App.Services;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.ViewModels.Human
{
    /// <summary>
    /// 「拓展修改」页签的真实 ViewModel：读写 <see cref="SkillOverlayWorkspace"/> 的
    /// logic-skills.txt 文档（仅内存，保存由页脚按钮触发），并管理新动作/新特效资源清单。
    ///
    /// <para>只在本页展示原版记录表达不了或基础页不提供入口的东西：新动作组、整招新特效、
    /// 阶段 1/2 特效覆盖、逐段 fx、命中形状。旧文件里的其它基础字段覆盖由 Core 文档模型保留；
    /// 本对象只提示它们，不静默丢弃。</para>
    /// </summary>
    public sealed class SkillOverlayViewModel : ObservableObject
    {
        /// <summary>界面形状网格覆盖的偏移范围（-7..7，共 15×15）。</summary>
        public const int ShapeDisplayHalf = 7;

        private readonly ShHuman _human;
        private readonly int _cls;
        private readonly int _skillIndex;
        private readonly SkillOverlayWorkspace _workspace;
        private readonly bool _hasSelection;

        private bool _updatingChoices;
        private FieldChoice _selectedActionChoice;
        private FieldChoice _selectedEffectChoice;
        private FieldChoice _selectedStage1EffectChoice;
        private FieldChoice _selectedStage2EffectChoice;
        private FieldChoice _selectedSourceAction;

        public SkillOverlayViewModel(ShHuman human, int classIndex, int skillIndex,
                                     SkillOverlayWorkspace workspace)
        {
            if (human == null) throw new ArgumentNullException("human");
            if (classIndex < 0 || classIndex >= human.Count)
                throw new ArgumentOutOfRangeException("classIndex");
            if (skillIndex < -1) throw new ArgumentOutOfRangeException("skillIndex");
            _human = human;
            _cls = classIndex;
            _skillIndex = skillIndex;
            _workspace = workspace;
            _hasSelection = skillIndex >= 0;
            if (_hasSelection && skillIndex >= human.SkillCount(classIndex))
                throw new ArgumentOutOfRangeException("skillIndex");

            ActionChoices = new ObservableCollection<FieldChoice>();
            EffectChoices = new ObservableCollection<FieldChoice>();
            Stage1EffectChoices = new ObservableCollection<FieldChoice>();
            Stage2EffectChoices = new ObservableCollection<FieldChoice>();
            SourceActionChoices = new ObservableCollection<FieldChoice>();
            Segments = new ObservableCollection<SkillOverlaySegmentRow>();
            for (int i = 0; i < SkillOverlayDefinition.SegmentCount; i++)
                Segments.Add(new SkillOverlaySegmentRow(this, i));

            RefreshChoices();
            RefreshRows();
        }

        /// <summary>任一文档内容/状态变化时触发（供宿主刷新基础页提示）。</summary>
        public event Action StateChanged;

        // ---------------------------------------------------------------- 上下文

        public SkillOverlayWorkspace Workspace { get { return _workspace; } }
        public int ClassIndex { get { return _cls; } }
        public int SkillIndex { get { return _skillIndex; } }
        public bool HasSelection { get { return _hasSelection; } }

        public ObservableCollection<FieldChoice> ActionChoices { get; private set; }
        public ObservableCollection<FieldChoice> EffectChoices { get; private set; }
        public ObservableCollection<FieldChoice> Stage1EffectChoices { get; private set; }
        public ObservableCollection<FieldChoice> Stage2EffectChoices { get; private set; }
        public ObservableCollection<FieldChoice> SourceActionChoices { get; private set; }
        public ObservableCollection<SkillOverlaySegmentRow> Segments { get; private set; }

        public FieldChoice SelectedActionChoice
        {
            get { return _selectedActionChoice; }
            set
            {
                if (_updatingChoices || value == null) return;
                if (ReferenceEquals(_selectedActionChoice, value)) return;
                int current = CurrentActionOverride;
                if (value.Value == current)
                {
                    _selectedActionChoice = value;
                    RaisePropertyChanged("SelectedActionChoice");
                    return;
                }
                if (!ApplyActionOverride(value.Value))
                {
                    RaisePropertyChanged("SelectedActionChoice");
                    return;
                }
                RefreshActionChoices();
                RefreshRows();
                RefreshState();
                RaiseStateChanged();
            }
        }

        public FieldChoice SelectedEffectChoice
        {
            get { return _selectedEffectChoice; }
            set
            {
                if (_updatingChoices || value == null) return;
                if (ReferenceEquals(_selectedEffectChoice, value)) return;
                int current = CurrentEffectOverride;
                if (value.Value == current)
                {
                    _selectedEffectChoice = value;
                    RaisePropertyChanged("SelectedEffectChoice");
                    return;
                }
                if (!ApplyEffectOverride(value.Value))
                {
                    RaisePropertyChanged("SelectedEffectChoice");
                    return;
                }
                RefreshEffectChoices();
                RefreshRows();
                RefreshState();
                RaiseStateChanged();
            }
        }

        public FieldChoice SelectedStage1EffectChoice
        {
            get { return _selectedStage1EffectChoice; }
            set
            {
                if (_updatingChoices || value == null) return;
                if (ReferenceEquals(_selectedStage1EffectChoice, value)) return;
                int current = CurrentStage1EffectOverride;
                if (value.Value == current)
                {
                    _selectedStage1EffectChoice = value;
                    RaisePropertyChanged("SelectedStage1EffectChoice");
                    return;
                }
                if (!ApplyStage1EffectOverride(value.Value))
                {
                    RaisePropertyChanged("SelectedStage1EffectChoice");
                    return;
                }
                RefreshStageEffectChoices();
                RefreshRows();
                RefreshState();
                RaiseStateChanged();
            }
        }

        public FieldChoice SelectedStage2EffectChoice
        {
            get { return _selectedStage2EffectChoice; }
            set
            {
                if (_updatingChoices || value == null) return;
                if (ReferenceEquals(_selectedStage2EffectChoice, value)) return;
                int current = CurrentStage2EffectOverride;
                if (value.Value == current)
                {
                    _selectedStage2EffectChoice = value;
                    RaisePropertyChanged("SelectedStage2EffectChoice");
                    return;
                }
                if (!ApplyStage2EffectOverride(value.Value))
                {
                    RaisePropertyChanged("SelectedStage2EffectChoice");
                    return;
                }
                RefreshStageEffectChoices();
                RefreshRows();
                RefreshState();
                RaiseStateChanged();
            }
        }

        public FieldChoice SelectedSourceAction
        {
            get { return _selectedSourceAction; }
            set
            {
                if (_updatingChoices || value == null) return;
                if (ReferenceEquals(_selectedSourceAction, value)) return;
                _selectedSourceAction = value;
                RaisePropertyChanged("SelectedSourceAction");
                RefreshState();
            }
        }

        // ---------------------------------------------------------------- 可编辑 / 编辑状态

        private SkillOverlayDefinition Definition
        {
            get
            {
                if (_workspace == null || !_hasSelection) return null;
                return _workspace.Document.Find(_cls, _skillIndex);
            }
        }

        private int BaseActionValue
        {
            get { return _hasSelection ? _human.SkillAction(_cls, _skillIndex) : 0; }
        }

        private int BaseEffectValue
        {
            get { return _hasSelection ? _human.SkillAoe(_cls, _skillIndex) : 0; }
        }

        private int BaseStage1EffectValue
        {
            get { return _hasSelection ? _human.SkillStage1Effect(_cls, _skillIndex) : 0; }
        }

        private int BaseStage2EffectValue
        {
            get { return _hasSelection ? _human.SkillStage2Effect(_cls, _skillIndex) : 0; }
        }

        private int CurrentActionOverride
        {
            get
            {
                SkillOverlayDefinition d = Definition;
                return d != null && d.Action.HasValue ? d.Action.Value : -1;
            }
        }

        private int CurrentEffectOverride
        {
            get
            {
                SkillOverlayDefinition d = Definition;
                return d != null && d.Effect.HasValue ? d.Effect.Value : -1;
            }
        }

        private int CurrentStage1EffectOverride
        {
            get
            {
                SkillOverlayDefinition d = Definition;
                return d != null && d.Stage1Effect.HasValue ? d.Stage1Effect.Value : -1;
            }
        }

        private int CurrentStage2EffectOverride
        {
            get
            {
                SkillOverlayDefinition d = Definition;
                return d != null && d.Stage2Effect.HasValue ? d.Stage2Effect.Value : -1;
            }
        }

        /// <summary>当前技能有效特效（段未单独指定 fx 时继承它）。</summary>
        internal int InheritedEffectForSegments
        {
            get
            {
                SkillOverlayDefinition d = Definition;
                return d != null && d.Effect.HasValue ? d.Effect.Value : BaseEffectValue;
            }
        }

        /// <summary>当前技能是否允许编辑（8 个定义上限、读取错误、逻辑层目录缺失等都会禁止）。</summary>
        public bool CanEdit
        {
            get
            {
                if (_workspace == null || !_hasSelection) return false;
                if (!_workspace.HasLogicDirectory) return false;
                if (!string.IsNullOrEmpty(_workspace.DocumentError)) return false;
                if (Definition != null) return true;
                return _workspace.Document.NonEmptyDefinitionCount < SkillOverlayDocument.MaxDefinitions;
            }
        }

        public bool CanSave
        {
            get
            {
                if (_workspace == null || !_workspace.HasLogicDirectory) return false;
                if (!string.IsNullOrEmpty(_workspace.DocumentError)) return false;
                if (!_workspace.IsDirty) return false;
                return _workspace.Document.NonEmptyDefinitionCount <= SkillOverlayDocument.MaxDefinitions;
            }
        }

        public bool CanRevert
        {
            get
            {
                return _workspace != null && _hasSelection &&
                       _workspace.HasLogicDirectory &&
                       string.IsNullOrEmpty(_workspace.DocumentError) &&
                       _workspace.IsCurrentDirty(_cls, _skillIndex);
            }
        }

        public bool CanPreview
        {
            get { return _workspace != null && _hasSelection && _workspace.HasManLibrary; }
        }

        public bool CanCreateActionGroup
        {
            get
            {
                return _workspace != null && _hasSelection &&
                       _workspace.HasManLibrary && _workspace.Inventory != null &&
                       _selectedSourceAction != null;
            }
        }

        public bool CanImportEffect
        {
            get
            {
                return _workspace != null && _hasSelection &&
                       _workspace.HasLogicDirectory &&
                       _workspace.HasEffectLibrary && _workspace.Inventory != null;
            }
        }

        /// <summary>能否打开拓展特效包管理（不要求当前有技能选中）。</summary>
        public bool CanManageEffectPack
        {
            get
            {
                return _workspace != null &&
                       _workspace.HasLogicDirectory &&
                       _workspace.HasEffectLibrary && _workspace.Inventory != null;
            }
        }

        private SkillOverlayDefinition EnsureDefinition()
        {
            if (!CanEdit) return null;
            SkillOverlayDefinition def = Definition;
            if (def != null) return def;
            try { return _workspace.Document.GetOrCreate(_cls, _skillIndex); }
            catch (InvalidOperationException) { return null; }
        }

        private bool ApplyActionOverride(int value)
        {
            if (!CanEdit) return false;
            if (value == -1)
            {
                SkillOverlayDefinition d = Definition;
                if (d != null) d.Action = null;
                return true;
            }
            SkillOverlayDefinition def = EnsureDefinition();
            if (def == null) return false;
            def.Action = value;
            return true;
        }

        private bool ApplyEffectOverride(int value)
        {
            if (!CanEdit) return false;
            if (value == -1)
            {
                SkillOverlayDefinition d = Definition;
                if (d != null) d.Effect = null;
                return true;
            }
            SkillOverlayDefinition def = EnsureDefinition();
            if (def == null) return false;
            def.Effect = value;
            return true;
        }

        private bool ApplyStage1EffectOverride(int value)
        {
            if (!CanEdit) return false;
            if (value == -1)
            {
                SkillOverlayDefinition d = Definition;
                if (d != null) d.Stage1Effect = null;
                return true;
            }
            SkillOverlayDefinition def = EnsureDefinition();
            if (def == null) return false;
            def.Stage1Effect = value;
            return true;
        }

        private bool ApplyStage2EffectOverride(int value)
        {
            if (!CanEdit) return false;
            if (value == -1)
            {
                SkillOverlayDefinition d = Definition;
                if (d != null) d.Stage2Effect = null;
                return true;
            }
            SkillOverlayDefinition def = EnsureDefinition();
            if (def == null) return false;
            def.Stage2Effect = value;
            return true;
        }

        // ---------------------------------------------------------------- 候选刷新

        private void RefreshChoices()
        {
            RefreshActionChoices();
            RefreshEffectChoices();
            RefreshStageEffectChoices();
            RefreshSourceActionChoices();
        }

        private void RefreshActionChoices()
        {
            _updatingChoices = true;
            try
            {
                ActionChoices.Clear();
                ActionChoices.Add(new FieldChoice
                {
                    Value = -1,
                    Display = "继承基础动作组（" + BaseActionValue.ToString(CultureInfo.InvariantCulture) + "）"
                });
                int current = CurrentActionOverride;
                bool found = current == -1;
                SkillResourceInventory inv = _workspace != null ? _workspace.Inventory : null;
                if (inv != null)
                {
                    for (int i = 0; i < inv.ActionGroups.Count; i++)
                    {
                        ManActionGroupInfo g = inv.ActionGroups[i];
                        if (g.ClassIndex != _cls || g.ActionCode != 0 || g.IsOriginal) continue;
                        ActionChoices.Add(new FieldChoice
                        {
                            Value = g.GroupIndex,
                            Display = "新增动作组 " + g.GroupIndex.ToString(CultureInfo.InvariantCulture)
                        });
                        if (g.GroupIndex == current) found = true;
                    }
                }
                if (!found)
                {
                    ActionChoices.Add(new FieldChoice
                    {
                        Value = current,
                        Display = "旧文件动作块 " + current.ToString(CultureInfo.InvariantCulture) + "（保留）"
                    });
                }
                _selectedActionChoice = FindChoice(ActionChoices, current);
            }
            finally { _updatingChoices = false; }
            RaisePropertyChanged("SelectedActionChoice");
        }

        private void RefreshEffectChoices()
        {
            _updatingChoices = true;
            try
            {
                EffectChoices.Clear();
                EffectChoices.Add(new FieldChoice
                {
                    Value = -1,
                    Display = "继承基础特效（" + BaseEffectValue.ToString(CultureInfo.InvariantCulture) + "）"
                });
                int current = CurrentEffectOverride;
                bool found = current == -1;
                SkillResourceInventory inv = _workspace != null ? _workspace.Inventory : null;
                if (inv != null)
                {
                    for (int i = 0; i < inv.Effects.Count; i++)
                    {
                        EffectResourceInfo e = inv.Effects[i];
                        if (e.IsOriginal) continue;
                        string label = string.IsNullOrEmpty(e.Name)
                            ? "新增特效 " + e.EffectId.ToString(CultureInfo.InvariantCulture)
                            : "拓展特效 " + e.EffectId.ToString(CultureInfo.InvariantCulture) +
                              " · " + e.Name;
                        EffectChoices.Add(new FieldChoice
                        {
                            Value = e.EffectId,
                            Display = label + "（" + e.FrameCount.ToString(CultureInfo.InvariantCulture) + " 帧）"
                        });
                        if (e.EffectId == current) found = true;
                    }
                }
                if (!found)
                {
                    EffectChoices.Add(new FieldChoice
                    {
                        Value = current,
                        Display = "旧文件特效 " + current.ToString(CultureInfo.InvariantCulture) + "（保留）"
                    });
                }
                _selectedEffectChoice = FindChoice(EffectChoices, current);
            }
            finally { _updatingChoices = false; }
            RaisePropertyChanged("SelectedEffectChoice");
        }

        private void RefreshStageEffectChoices()
        {
            _updatingChoices = true;
            try
            {
                FillStageEffectChoices(Stage1EffectChoices, BaseStage1EffectValue, CurrentStage1EffectOverride);
                FillStageEffectChoices(Stage2EffectChoices, BaseStage2EffectValue, CurrentStage2EffectOverride);
                _selectedStage1EffectChoice = FindChoice(Stage1EffectChoices, CurrentStage1EffectOverride);
                _selectedStage2EffectChoice = FindChoice(Stage2EffectChoices, CurrentStage2EffectOverride);
            }
            finally { _updatingChoices = false; }
            RaisePropertyChanged("SelectedStage1EffectChoice");
            RaisePropertyChanged("SelectedStage2EffectChoice");
        }

        private void FillStageEffectChoices(ObservableCollection<FieldChoice> choices,
                                            int baseValue, int current)
        {
            choices.Clear();
            choices.Add(new FieldChoice
            {
                Value = -1,
                Display = "继承基础特效（" + baseValue.ToString(CultureInfo.InvariantCulture) + "）"
            });
            choices.Add(new FieldChoice
            {
                Value = 0,
                Display = "无特效（0：关闭该阶段）"
            });
            bool found = current == -1 || current == 0;
            SkillResourceInventory inv = _workspace != null ? _workspace.Inventory : null;
            if (inv != null)
            {
                for (int i = 0; i < inv.Effects.Count; i++)
                {
                    EffectResourceInfo e = inv.Effects[i];
                    if (e.EffectId <= 0) continue;
                    string label = e.IsOriginal
                        ? "原版特效 " + e.EffectId.ToString(CultureInfo.InvariantCulture)
                        : (string.IsNullOrEmpty(e.Name)
                            ? "拓展特效 " + e.EffectId.ToString(CultureInfo.InvariantCulture)
                            : "拓展特效 " + e.EffectId.ToString(CultureInfo.InvariantCulture) + " · " + e.Name);
                    label += "（" + e.FrameCount.ToString(CultureInfo.InvariantCulture) + " 帧）";
                    choices.Add(new FieldChoice { Value = e.EffectId, Display = label });
                    if (e.EffectId == current) found = true;
                }
            }
            if (!found)
            {
                choices.Add(new FieldChoice
                {
                    Value = current,
                    Display = "旧文件特效 " + current.ToString(CultureInfo.InvariantCulture) + "（保留）"
                });
            }
        }

        private void RefreshSourceActionChoices()
        {
            int previous = _selectedSourceAction != null ? _selectedSourceAction.Value : -1;
            _updatingChoices = true;
            try
            {
                SourceActionChoices.Clear();
                SkillResourceInventory inv = _workspace != null ? _workspace.Inventory : null;
                if (inv != null)
                {
                    for (int i = 0; i < inv.OriginalActionGroups.Count; i++)
                    {
                        ManActionGroupInfo g = inv.OriginalActionGroups[i];
                        if (g.ClassIndex != _cls || g.ActionCode != 0) continue;
                        SourceActionChoices.Add(new FieldChoice
                        {
                            Value = g.GroupIndex,
                            Display = "原版动作组 " + g.GroupIndex.ToString(CultureInfo.InvariantCulture)
                        });
                    }
                }
                _selectedSourceAction = FindChoice(SourceActionChoices, previous);
                if (_selectedSourceAction == null && SourceActionChoices.Count > 0)
                    _selectedSourceAction = SourceActionChoices[SourceActionChoices.Count - 1];
            }
            finally { _updatingChoices = false; }
            RaisePropertyChanged("SelectedSourceAction");
            RaisePropertyChanged("CanCreateActionGroup");
        }

        private static FieldChoice FindChoice(ObservableCollection<FieldChoice> choices, int value)
        {
            for (int i = 0; i < choices.Count; i++)
                if (choices[i].Value == value) return choices[i];
            return null;
        }

        // ---------------------------------------------------------------- 刷新入口

        /// <summary>基础页可能改过本技能记录：重新取基础动作/特效，更新继承提示。</summary>
        public void RefreshFromBase()
        {
            RefreshChoices();
            RefreshRows();
            RefreshState();
        }

        /// <summary>MAN/EFFECT 资源清单改变（新建资源）后刷新候选与状态。</summary>
        public void RefreshResources()
        {
            RefreshChoices();
            RefreshRows();
            RefreshState();
            RaiseStateChanged();
        }

        /// <summary>刷新逐段行显示、按钮可用性和状态文本。</summary>
        public void RefreshState()
        {
            RaisePropertyChanged("CanEdit");
            RaisePropertyChanged("CanSave");
            RaisePropertyChanged("CanRevert");
            RaisePropertyChanged("CanPreview");
            RaisePropertyChanged("CanCreateActionGroup");
            RaisePropertyChanged("CanImportEffect");
            RaisePropertyChanged("CanManageEffectPack");
            RaisePropertyChanged("DefinitionCountText");
            RaisePropertyChanged("ShapeCountText");
            RaisePropertyChanged("ShapeOutsideText");
            RaisePropertyChanged("LogicStatusText");
            RaisePropertyChanged("ResourceStatusText");
            RaisePropertyChanged("LoadWarningsText");
            RaisePropertyChanged("LegacyWarningText");
            RaisePropertyChanged("StatusText");
        }

        private void RefreshRows()
        {
            for (int i = 0; i < Segments.Count; i++) Segments[i].Refresh();
        }

        private void OnEdited()
        {
            RefreshRows();
            RefreshState();
            RaiseStateChanged();
        }

        private void RaiseStateChanged()
        {
            Action h = StateChanged;
            if (h != null) h();
        }

        // ---------------------------------------------------------------- 逐段 fx

        internal SkillOverlaySegment GetSegmentModel(int segment)
        {
            SkillOverlayDefinition d = Definition;
            return d != null ? d.Segments[segment] : null;
        }

        internal bool SetSegmentOverride(int segment, bool overridden)
        {
            if (!CanEdit) return false;
            SkillOverlayDefinition def = Definition;
            if (overridden)
            {
                def = EnsureDefinition();
                if (def == null) return false;
                if (!def.Segments[segment].Fx.HasValue)
                    def.Segments[segment].Fx = InheritedEffectForSegments;
            }
            else if (def != null)
            {
                def.Segments[segment].Fx = null;
            }
            return true;
        }

        internal bool SetSegmentFxValue(int segment, int value)
        {
            if (!CanEdit) return false;
            SkillOverlayDefinition def = EnsureDefinition();
            if (def == null) return false;
            def.Segments[segment].Fx = value;
            return true;
        }

        internal void NotifyEditedByRow()
        {
            OnEdited();
        }

        // ---------------------------------------------------------------- 命中形状

        public int ShapeCellCount
        {
            get
            {
                SkillOverlayDefinition d = Definition;
                return d != null ? d.ShapeCells.Count : 0;
            }
        }

        public int OutsideGridShapeCellCount
        {
            get
            {
                SkillOverlayDefinition d = Definition;
                if (d == null) return 0;
                int n = 0;
                for (int i = 0; i < d.ShapeCells.Count; i++)
                {
                    SkillOverlayShapeCell c = d.ShapeCells[i];
                    if (Math.Abs(c.Dx) > ShapeDisplayHalf || Math.Abs(c.Dy) > ShapeDisplayHalf) n++;
                }
                return n;
            }
        }

        public string ShapeCountText
        {
            get
            {
                return ShapeCellCount.ToString(CultureInfo.InvariantCulture) + " / " +
                       SkillOverlayDocument.MaxShapeCells.ToString(CultureInfo.InvariantCulture);
            }
        }

        public string ShapeOutsideText
        {
            get
            {
                int n = OutsideGridShapeCellCount;
                return n > 0
                    ? "网格外还有 " + n.ToString(CultureInfo.InvariantCulture) + " 格（保留；应用预设或清空会清掉全部形状）"
                    : string.Empty;
            }
        }

        public bool IsShapeCellSelected(int dx, int dy)
        {
            SkillOverlayDefinition d = Definition;
            return d != null && d.ContainsShape(dx, dy);
        }

        public bool TrySetShapeCell(int dx, int dy, bool selected)
        {
            if (!CanEdit) return false;
            SkillOverlayDefinition def = Definition;
            if (selected)
            {
                def = EnsureDefinition();
                if (def == null) return false;
                if (!def.AddShape(dx, dy)) return false;
            }
            else
            {
                if (def == null) return true;
                def.RemoveShape(dx, dy);
            }
            OnEdited();
            return true;
        }

        /// <summary>用一组偏移覆盖当前形状（用于「十字/横线/九宫格/清空」预设）。</summary>
        public bool ApplyShapePreset(IList<SkillOverlayShapeCell> cells)
        {
            if (!CanEdit) return false;
            if (cells == null) cells = new SkillOverlayShapeCell[0];
            if (cells.Count > SkillOverlayDocument.MaxShapeCells) return false;

            bool any = false;
            for (int i = 0; i < cells.Count; i++)
            {
                SkillOverlayShapeCell c = cells[i];
                if (c.Dx < -127 || c.Dx > 127 || c.Dy < -127 || c.Dy > 127) return false;
                for (int j = 0; j < i; j++)
                    if (cells[j].Equals(c)) return false;
                any = true;
            }

            SkillOverlayDefinition def = Definition;
            if (def == null && !any) return true;
            def = EnsureDefinition();
            if (def == null) return false;
            def.ClearShape();
            for (int i = 0; i < cells.Count; i++) def.AddShape(cells[i].Dx, cells[i].Dy);
            OnEdited();
            return true;
        }

        // ---------------------------------------------------------------- 新资源后自动选中

        public bool SelectNewActionGroup(int groupIndex, out string error)
        {
            error = null;
            if (_workspace == null || _workspace.Inventory == null)
            {
                error = "资源清单不可用";
                return false;
            }
            bool exists = false;
            IReadOnlyList<ManActionGroupInfo> groups = _workspace.Inventory.ActionGroups;
            for (int i = 0; i < groups.Count; i++)
            {
                ManActionGroupInfo g = groups[i];
                if (g.ClassIndex == _cls && g.ActionCode == 0 &&
                    g.GroupIndex == groupIndex && !g.IsOriginal)
                {
                    exists = true;
                    break;
                }
            }
            if (!exists)
            {
                error = "资源清单里找不到该新增动作组";
                return false;
            }
            if (!ApplyActionOverride(groupIndex))
            {
                error = "无法写入当前技能定义（未找到逻辑层目录、文件读取错误，或已有 8 个技能定义）";
                return false;
            }
            RefreshActionChoices();
            RefreshRows();
            RefreshState();
            RaiseStateChanged();
            return true;
        }

        public bool SelectNewEffect(int effectId, out string error)
        {
            error = null;
            if (_workspace == null || _workspace.Inventory == null)
            {
                error = "资源清单不可用";
                return false;
            }
            bool exists = false;
            IReadOnlyList<EffectResourceInfo> effects = _workspace.Inventory.Effects;
            for (int i = 0; i < effects.Count; i++)
            {
                EffectResourceInfo e = effects[i];
                if (e.EffectId == effectId && !e.IsOriginal)
                {
                    exists = true;
                    break;
                }
            }
            if (!exists)
            {
                error = "资源清单里找不到该新增特效";
                return false;
            }
            if (!ApplyEffectOverride(effectId))
            {
                error = "无法写入当前技能定义（未找到逻辑层目录、文件读取错误，或已有 8 个技能定义）";
                return false;
            }
            RefreshEffectChoices();
            RefreshRows();
            RefreshState();
            RaiseStateChanged();
            return true;
        }

        // ---------------------------------------------------------------- 状态文本

        public string DefinitionCountText
        {
            get
            {
                if (_workspace == null) return "定义 — / " + SkillOverlayDocument.MaxDefinitions;
                int count = _workspace.Document.NonEmptyDefinitionCount;
                string current = _hasSelection && Definition != null && Definition.HasOverrides
                    ? " · 当前技能已定义" : " · 当前技能无覆盖";
                return "定义 " + count.ToString(CultureInfo.InvariantCulture) + " / " +
                       SkillOverlayDocument.MaxDefinitions.ToString(CultureInfo.InvariantCulture) + current;
            }
        }

        public string LogicStatusText
        {
            get
            {
                if (_workspace == null)
                    return "未选择游戏目录，无法读写 logic-skills.txt。";
                if (!_workspace.HasLogicDirectory)
                    return "未找到逻辑层 bin 目录（需包含 shim.ini 或 shuihu-hook.dll）；无法读写 logic-skills.txt。";

                var sb = new StringBuilder();
                bool exists = !string.IsNullOrEmpty(_workspace.LogicSkillsPath) &&
                              File.Exists(_workspace.LogicSkillsPath);
                sb.Append("文件 ").Append(_workspace.LogicSkillsPath)
                  .Append(exists ? "（已存在）" : "（尚不存在，保存时创建）");
                if (!string.IsNullOrEmpty(_workspace.DocumentError))
                    sb.Append("\n").Append(_workspace.DocumentError);

                ShimLogicSettings shim = _workspace.Shim;
                if (shim == null || !shim.FileExists)
                {
                    sb.Append("\nshim.ini：未找到（游戏不会加载本文件）");
                }
                else
                {
                    sb.Append("\nshim.ini：logic=").Append(shim.LogicValue ?? "未设置")
                      .Append("、logic_skills=").Append(shim.LogicSkillsValue ?? "未设置");
                    sb.Append(shim.LogicEnabled && shim.LogicSkillsEnabled
                        ? "（已启用；启动时读取一次，修改后需重启游戏）"
                        : "（未完全启用；需同时设为 1 并重启游戏）");
                }
                if (!_workspace.HasHookDll)
                    sb.Append("\nhook DLL：未找到 shuihu-hook.dll（即使开关为 1 也无法加载）");
                return sb.ToString();
            }
        }

        public string ResourceStatusText
        {
            get
            {
                if (_workspace == null) return "未选择游戏目录：MAN/EFFECT 资源不可用。";
                SkillResourceInventory inv = _workspace.Inventory;
                if (inv == null)
                    return string.IsNullOrEmpty(_workspace.InventoryError)
                        ? "MAN/EFFECT 资源清单不可用。" : _workspace.InventoryError;

                int actionAll = 0, actionNew = 0;
                for (int i = 0; i < inv.ActionGroups.Count; i++)
                {
                    ManActionGroupInfo g = inv.ActionGroups[i];
                    if (g.ClassIndex != _cls || g.ActionCode != 0) continue;
                    actionAll++;
                    if (!g.IsOriginal) actionNew++;
                }
                int effectNew = 0;
                for (int i = 0; i < inv.Effects.Count; i++)
                    if (!inv.Effects[i].IsOriginal) effectNew++;
                var sb = new StringBuilder();
                sb.Append("MAN/EFFECT 可用：当前职业动作组 ")
                  .Append(actionAll.ToString(CultureInfo.InvariantCulture)).Append("（新增 ")
                  .Append(actionNew.ToString(CultureInfo.InvariantCulture)).Append("）· 特效 ")
                  .Append(inv.Effects.Count.ToString(CultureInfo.InvariantCulture)).Append("（新增 ")
                  .Append(effectNew.ToString(CultureInfo.InvariantCulture)).Append("）");
                sb.Append("\n拓展特效包：");
                if (!_workspace.HasLogicDirectory)
                    sb.Append("未找到逻辑层 bin 目录");
                else if (!string.IsNullOrEmpty(_workspace.ExtensionPackError))
                    sb.Append(_workspace.ExtensionPackError);
                else if (_workspace.ExtensionPack != null && _workspace.ExtensionPack.Effects.Count > 0)
                {
                    int extFrames = 0;
                    for (int i = 0; i < _workspace.ExtensionPack.Effects.Count; i++)
                        extFrames += _workspace.ExtensionPack.Effects[i].Frames.Count;
                    sb.Append("bin\\effects-ext\\pack.txt（")
                      .Append(_workspace.ExtensionPack.Effects.Count.ToString(CultureInfo.InvariantCulture))
                      .Append(" 个特效 / ")
                      .Append(extFrames.ToString(CultureInfo.InvariantCulture))
                      .Append(" 帧）");
                }
                else if (_workspace.HasExtensionPackFile)
                    sb.Append("bin\\effects-ext\\pack.txt 存在但没有特效");
                else
                    sb.Append("尚未导入（导入后只写 bin\\effects-ext，不改原版 EFFECT.LIB）");
                return sb.ToString();
            }
        }

        public string LoadWarningsText
        {
            get
            {
                var sb = new StringBuilder();
                if (_workspace != null)
                {
                    IReadOnlyList<string> warnings = _workspace.Document.Warnings;
                    int shown = 0;
                    for (int i = 0; i < warnings.Count && shown < 6; i++, shown++)
                    {
                        if (sb.Length == 0) sb.Append("logic-skills.txt 解析提示：");
                        sb.Append("\n· ").Append(warnings[i]);
                    }
                    if (warnings.Count > shown)
                    {
                        if (sb.Length == 0) sb.Append("logic-skills.txt 解析提示：");
                        sb.Append("\n· 另有 ").Append((warnings.Count - shown).ToString(CultureInfo.InvariantCulture))
                          .Append(" 条警告");
                    }

                    int count = _workspace.Document.NonEmptyDefinitionCount;
                    if (count > SkillOverlayDocument.MaxDefinitions)
                    {
                        if (sb.Length > 0) sb.Append("\n");
                        sb.Append("定义数 ").Append(count.ToString(CultureInfo.InvariantCulture))
                          .Append(" 超过 hook 上限 ").Append(SkillOverlayDocument.MaxDefinitions)
                          .Append("，保存前需减少。");
                    }
                    else if (_hasSelection && Definition == null && count >= SkillOverlayDocument.MaxDefinitions)
                    {
                        if (sb.Length > 0) sb.Append("\n");
                        sb.Append("当前技能尚无定义，且文件已有 ")
                          .Append(count.ToString(CultureInfo.InvariantCulture))
                          .Append(" 个定义（hook 上限 ").Append(SkillOverlayDocument.MaxDefinitions)
                          .Append("），不能再新建。");
                    }
                }
                return sb.ToString();
            }
        }

        public string LegacyWarningText
        {
            get
            {
                SkillOverlayDefinition def = Definition;
                if (def == null) return string.Empty;
                List<string> names = def.GetBaseFieldNames();
                if (names.Count == 0) return string.Empty;

                bool actionNew = IsNewActionValue(def.Action);
                bool effectNew = IsNewEffectValue(def.Effect);
                var remaining = new List<string>();
                for (int i = 0; i < names.Count; i++)
                {
                    if (names[i] == "action" && actionNew) continue;
                    if (names[i] == "effect" && effectNew) continue;
                    remaining.Add(SkillOverlayFieldLabels.Describe(names[i]));
                }
                if (remaining.Count == 0) return string.Empty;

                return "当前技能在 logic-skills.txt 中保留了基础字段覆盖（已原样保存，本页不编辑）：" +
                       string.Join("、", remaining.ToArray()) +
                       "。这些覆盖会让游戏运行时的有效值与基础页显示的 HUMAN.HUM 值不同。";
            }
        }

        public string StatusText
        {
            get
            {
                if (_workspace == null) return "未选择游戏目录。";
                if (!_workspace.HasLogicDirectory) return "未找到逻辑层目录，无法保存。";
                if (!_hasSelection) return "请选择技能。";
                if (!string.IsNullOrEmpty(_workspace.DocumentError)) return _workspace.DocumentError;
                if (_workspace.Document.NonEmptyDefinitionCount > SkillOverlayDocument.MaxDefinitions)
                    return "定义数超过 hook 上限 8，保存被禁用。";
                if (_workspace.IsDirty) return "● 拓展修改有未保存更改；保存后需重启游戏。";
                if (!File.Exists(_workspace.LogicSkillsPath)) return "尚无 logic-skills.txt；编辑并保存会创建。";
                return "✓ 已保存，没有未保存的拓展修改。";
            }
        }

        private bool IsNewActionValue(int? value)
        {
            if (!value.HasValue || _workspace == null || _workspace.Inventory == null) return false;
            IReadOnlyList<ManActionGroupInfo> groups = _workspace.Inventory.ActionGroups;
            for (int i = 0; i < groups.Count; i++)
            {
                ManActionGroupInfo g = groups[i];
                if (g.ClassIndex == _cls && g.ActionCode == 0 &&
                    g.GroupIndex == value.Value && !g.IsOriginal) return true;
            }
            return false;
        }

        private bool IsNewEffectValue(int? value)
        {
            if (!value.HasValue || _workspace == null || _workspace.Inventory == null) return false;
            IReadOnlyList<EffectResourceInfo> effects = _workspace.Inventory.Effects;
            for (int i = 0; i < effects.Count; i++)
                if (effects[i].EffectId == value.Value && !effects[i].IsOriginal) return true;
            return false;
        }
    }
}
