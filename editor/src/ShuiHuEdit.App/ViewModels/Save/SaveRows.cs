using ShuiHuEdit.App.Infrastructure;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.ViewModels
{
    /// <summary>
    /// 角色列表一行（中列 DataGrid 的数据项）。只做显示包装，不持有编辑逻辑：
    /// 编辑一律走 <see cref="SavePageViewModel"/>，改完调 <see cref="Refresh"/> 让界面重读。
    /// </summary>
    public sealed class SaveUnitRow : ObservableObject
    {
        /// <summary>在 <see cref="ShSave.Units"/> 里的下标（编辑 API 要它）。</summary>
        public int UnitIndex;

        /// <summary>表格里的「序号」（1 基，= 锚点扫描顺序）。</summary>
        public int Index;

        /// <summary>被包装的单位（重新载入后由 ViewModel 替换并 Refresh）。</summary>
        public ShUnit Unit;

        public int Id { get { return Unit == null ? 0 : Unit.Id; } }

        public int Level { get { return Unit == null ? 0 : Unit.Level; } }

        public int Team { get { return Unit == null ? 0 : Unit.Team; } }

        /// <summary>类型 id ≤ 17 = 可编辑角色（旧 <c>sh_is_playable</c>）。</summary>
        public bool IsPlayable { get { return Unit != null && Unit.Id <= 17; } }

        /// <summary>队别标签：0 我方 / 1 中立 / 2 敌方 / 4 特殊对象（其余 ?）。</summary>
        public string TeamLabel
        {
            get
            {
                switch (Team)
                {
                    case 0: return "我";
                    case 1: return "中";
                    case 2: return "敌";
                    case 4: return "特";
                    default: return "?";
                }
            }
        }

        /// <summary>名字列：id ≤ 17 显示角色名；18..39 显示「#id 名字」；其余「#id 未知单位」。</summary>
        public string NameText
        {
            get
            {
                int id = Id;
                string name = NamesData.CharName(id);
                if (id <= 17) return name;
                if (name != null && name != "?") return "#" + id + " " + name;
                return "#" + id + " 未知单位";
            }
        }

        /// <summary>名字 + 类型 id（提示/状态栏用）。</summary>
        public string NameAndId { get { return NameText + "(id " + Id + ")"; } }

        public string LevelText { get { return Level.ToString(); } }

        public string HpText { get { return F(ShField.Hp) + "/" + F(ShField.HpMax); } }

        public string MpText { get { return F(ShField.Mp) + "/" + F(ShField.MpMax); } }

        public string AtkText { get { return F(ShField.Atk).ToString(); } }

        public string DefText { get { return F(ShField.Def).ToString(); } }

        public string HitText { get { return F(ShField.Hit).ToString(); } }

        public string AgiText { get { return F(ShField.Agi).ToString(); } }

        public string CritText { get { return F(ShField.Crit).ToString(); } }

        public string ExpText { get { return F(ShField.Exp) + "/" + F(ShField.ExpNext); } }

        public string MoveText { get { return F(ShField.Move).ToString(); } }

        /// <summary>当前生命 &lt; 上限：表格里把当前值染成橙色（草图 §2.3）。</summary>
        public bool HpLow
        {
            get { return Unit != null && Unit[ShField.Hp] < Unit[ShField.HpMax]; }
        }

        /// <summary>当前气力 &lt; 上限。</summary>
        public bool MpLow
        {
            get { return Unit != null && Unit[ShField.Mp] < Unit[ShField.MpMax]; }
        }

        /// <summary>锚点提示（排障用：hover 显示记录位置）。</summary>
        public string AnchorText
        {
            get { return Unit == null ? string.Empty : "锚点 0x" + Unit.Anchor.ToString("X"); }
        }

        private int F(ShField f)
        {
            return Unit == null ? 0 : Unit[f];
        }

        /// <summary>数据被改/单位被替换后刷新所有绑定。</summary>
        public void Refresh()
        {
            RaisePropertyChanged(string.Empty);   // 空串 = 通知所有属性（WPF 约定）
        }
    }

    /// <summary>右列「7 个装备槽」的一格（DataTemplate 绑定用）。</summary>
    public sealed class SaveSlotRow : ObservableObject
    {
        private int _slotIndex;
        private string _slotName = string.Empty;
        private int _itemId;
        private string _mainText = "（空）";
        private string _subText = string.Empty;
        private string _toolTipText = string.Empty;
        private bool _isEmpty = true;

        /// <summary>槽号 0..6。</summary>
        public int SlotIndex
        {
            get { return _slotIndex; }
            set { SetField(ref _slotIndex, value); }
        }

        /// <summary>槽名：武器槽 / 衣服槽 / 帽子槽 / 物品1..4。</summary>
        public string SlotName
        {
            get { return _slotName; }
            set { SetField(ref _slotName, value); }
        }

        public int ItemId
        {
            get { return _itemId; }
            set { SetField(ref _itemId, value); }
        }

        /// <summary>主行：<c>[113] 一字巾</c> / <c>（空）</c>。</summary>
        public string MainText
        {
            get { return _mainText; }
            set { SetField(ref _mainText, value); }
        }

        /// <summary>小字行：<c>攻+0 防+8</c>（槽内装备缓存 +2/+6）。</summary>
        public string SubText
        {
            get { return _subText; }
            set { SetField(ref _subText, value); }
        }

        public string ToolTipText
        {
            get { return _toolTipText; }
            set { SetField(ref _toolTipText, value); }
        }

        public bool IsEmpty
        {
            get { return _isEmpty; }
            set { SetField(ref _isEmpty, value); }
        }

        /// <summary>一次性更新整格（ViewModel 刷新时调用）。</summary>
        public void Update(int slotIndex, string slotName, int itemId, string mainText, string subText, string toolTip)
        {
            SlotIndex = slotIndex;
            SlotName = slotName ?? string.Empty;
            ItemId = itemId;
            MainText = mainText ?? string.Empty;
            SubText = subText ?? string.Empty;
            ToolTipText = toolTip ?? string.Empty;
            IsEmpty = itemId == 0;
        }
    }

    /// <summary>装备加成子窗的一行（7 槽 × 攻/防缓存）。文本框绑定 <see cref="AtkCacheText"/>/<see cref="DefCacheText"/>。</summary>
    public sealed class EquipSlotRow : ObservableObject
    {
        private int _slotIndex;
        private string _slotName = string.Empty;
        private int _itemId;
        private string _itemText = "（空）";
        private string _goodsText = "—";
        private string _atkCacheText = "0";
        private string _defCacheText = "0";

        public int SlotIndex
        {
            get { return _slotIndex; }
            set { SetField(ref _slotIndex, value); }
        }

        public string SlotName
        {
            get { return _slotName; }
            set { SetField(ref _slotName, value); }
        }

        public int ItemId
        {
            get { return _itemId; }
            set { SetField(ref _itemId, value); }
        }

        /// <summary>当前道具：<c>[113] 一字巾</c> 或 <c>（空）</c>。</summary>
        public string ItemText
        {
            get { return _itemText; }
            set { SetField(ref _itemText, value); }
        }

        /// <summary>GOODS 现值对照：<c>攻+0 / 防+8</c>（缓存过期时一眼看出）。</summary>
        public string GoodsText
        {
            get { return _goodsText; }
            set { SetField(ref _goodsText, value); }
        }

        /// <summary>攻击缓存（槽内 +2，来自 GOODS +76）。</summary>
        public string AtkCacheText
        {
            get { return _atkCacheText; }
            set { SetField(ref _atkCacheText, value); }
        }

        /// <summary>防御缓存（槽内 +6，来自 GOODS +84）。</summary>
        public string DefCacheText
        {
            get { return _defCacheText; }
            set { SetField(ref _defCacheText, value); }
        }

        /// <summary>空槽不许编辑缓存（草图 §6.8）。</summary>
        public bool CacheEnabled { get { return ItemId != 0; } }

        /// <summary>空槽（整行灰显 / 应用时跳过）。</summary>
        public bool IsEmpty { get { return ItemId == 0; } }

        /// <summary>整行刷新（空槽时禁用两个输入框）。</summary>
        public void Update(int slotIndex, string slotName, int itemId, string itemText,
                           string goodsText, int atkCache, int defCache)
        {
            SlotIndex = slotIndex;
            SlotName = slotName ?? string.Empty;
            ItemId = itemId;
            ItemText = itemText ?? "（空）";
            GoodsText = goodsText ?? "—";
            AtkCacheText = atkCache.ToString();
            DefCacheText = defCache.ToString();
            RaisePropertyChanged("CacheEnabled");
            RaisePropertyChanged("IsEmpty");
        }
    }

    /// <summary>道具选择器的一行（GOODS 200 件）。</summary>
    public sealed class GoodsPickRow
    {
        public int Id { get; set; }
        public string NameText { get; set; }
        public string KindText { get; set; }
        public string AtkText { get; set; }
        public string DefText { get; set; }
        public string AgiText { get; set; }
        public string CritText { get; set; }
        public string MoveText { get; set; }

        /// <summary>搜索匹配（名字子串 / 纯 id）。</summary>
        public bool Matches(string query)
        {
            if (string.IsNullOrEmpty(query)) return true;
            if (NameText != null && NameText.IndexOf(query, System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
            int id;
            return int.TryParse(query, out id) && id == Id;
        }
    }
}