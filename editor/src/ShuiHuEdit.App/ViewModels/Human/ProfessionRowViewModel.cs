using System.Globalization;
using ShuiHuEdit.App.Infrastructure;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.ViewModels.Human
{
    /// <summary>
    /// 职业列表一行（旧界面左侧「00 武龍 攻 65 防 30 移 5」的信息结构，草图 §13.4）。
    /// 数值是载入/改动后从 <see cref="ShHuman"/> 读回的快照，<see cref="Refresh"/> 后重发通知。
    /// </summary>
    public sealed class ProfessionRowViewModel : ObservableObject
    {
        private readonly ShHuman _human;

        /// <param name="human">已载入的职业表。</param>
        /// <param name="id">职业 id（0..71，= HUMAN.HUM 记录号）。</param>
        public ProfessionRowViewModel(ShHuman human, int id)
        {
            _human = human;
            Id = id;
            Refresh();
        }

        /// <summary>职业 id（0..71）。</summary>
        public int Id { get; private set; }

        /// <summary>职业名（EXE 角色名表；≥18 为 NPC/杂兵）。</summary>
        public string Name { get; private set; }

        /// <summary>职业号显示文本（两位数，如 <c>00</c>）。</summary>
        public string IdText { get { return Id.ToString("00", CultureInfo.InvariantCulture); } }

        /// <summary>基础攻击（记录 +0x0A）。</summary>
        public int Atk { get; private set; }

        /// <summary>基础防御（记录 +0x0D）。</summary>
        public int Def { get; private set; }

        /// <summary>基础移动（记录 +0x09）。</summary>
        public int Move { get; private set; }

        /// <summary>技能子项条数（记录 +0x2D）。</summary>
        public int SkillCount { get; private set; }

        /// <summary>从 Core 重读本行显示字段并重发通知。</summary>
        public void Refresh()
        {
            Name = NamesData.CharName(Id);
            Atk = _human.Base(Id, HumanField.Atk);
            Def = _human.Base(Id, HumanField.Def);
            Move = _human.Move(Id);
            SkillCount = _human.SkillCount(Id);

            RaisePropertyChanged("Name");
            RaisePropertyChanged("IdText");
            RaisePropertyChanged("Atk");
            RaisePropertyChanged("Def");
            RaisePropertyChanged("Move");
            RaisePropertyChanged("SkillCount");
        }
    }
}