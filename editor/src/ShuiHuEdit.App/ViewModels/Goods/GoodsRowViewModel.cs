using System.Globalization;
using ShuiHuEdit.App.Infrastructure;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.ViewModels.Goods
{
    /// <summary>
    /// 道具表中一行（草图 §3.3 的 10 列 + 右列详情所需字段）。
    ///
    /// <para>显示值全部是**载入/改动后从 <see cref="ShGoods"/> 读回的快照**：DataGrid 本身只读，
    /// 真正的编辑走右列字段面板，所以这里只需在 <see cref="Refresh"/> 后重发属性通知。
    /// 分类列按旧 CLI 口径显示「归一化类别·子类型」（如 <c>武器·5</c>）。</para>
    /// </summary>
    public sealed class GoodsRowViewModel : ObservableObject
    {
        private readonly ShGoods _goods;

        /// <param name="goods">已载入的道具表。</param>
        /// <param name="id">1 基道具 id。</param>
        public GoodsRowViewModel(ShGoods goods, int id)
        {
            _goods = goods;
            Id = id;
            Refresh();
        }

        /// <summary>1 基道具 id（= 记录号 + 1）。</summary>
        public int Id { get; private set; }

        /// <summary>名字（记录 +6 Big5）。</summary>
        public string Name { get; private set; }

        /// <summary>分类显示文本：<c>武器·5</c> / <c>衣服·13</c> / <c>帽子·14</c> / <c>物品·15</c>。</summary>
        public string Category { get; private set; }

        /// <summary>归一化类别（<see cref="GoodsKinds"/>）。</summary>
        public int Kind { get; private set; }

        /// <summary>子类型 / 装备类型（记录 +0）。</summary>
        public int EqType { get; private set; }

        /// <summary>大类（记录 +1，实测只有 0/1/2/4/5）。</summary>
        public int Major { get; private set; }

        /// <summary>说明文本（记录 +26 Big5，Core 按 40 B 窗口解码）。</summary>
        public string Description { get; private set; }

        /// <summary>该记录在文件里的起始偏移（右列信息卡展示，如 <c>0x00CB</c>）。</summary>
        public string OffsetText { get; private set; }

        public int Atk { get; private set; }
        public int Def { get; private set; }
        public int Agi { get; private set; }
        public int Crit { get; private set; }
        public int Move { get; private set; }
        public int HpMax { get; private set; }
        public int MpMax { get; private set; }

        /// <summary>从 Core 重读本行所有显示字段并重发通知。</summary>
        public void Refresh()
        {
            Name = _goods.ItemName(Id);
            EqType = _goods.EqType(Id);
            Major = _goods.Major(Id);
            Kind = ShGoods.Kind(Id);
            Category = ShGoods.KindLabel(Kind) + "·" + EqType.ToString(CultureInfo.InvariantCulture);
            Description = _goods.ItemDesc(Id);
            OffsetText = "0x" + (ShGoods.Head + (Id - 1) * ShGoods.Rec).ToString("X4", CultureInfo.InvariantCulture);

            Atk = _goods.Get(Id, GoodsField.Atk);
            Def = _goods.Get(Id, GoodsField.Def);
            Agi = _goods.Get(Id, GoodsField.Agi);
            Crit = _goods.Get(Id, GoodsField.Crit);
            Move = _goods.Get(Id, GoodsField.Move);
            HpMax = _goods.Get(Id, GoodsField.HpMax);
            MpMax = _goods.Get(Id, GoodsField.MpMax);

            RaisePropertyChanged("Name");
            RaisePropertyChanged("Category");
            RaisePropertyChanged("Kind");
            RaisePropertyChanged("EqType");
            RaisePropertyChanged("Major");
            RaisePropertyChanged("Description");
            RaisePropertyChanged("OffsetText");
            RaisePropertyChanged("Atk");
            RaisePropertyChanged("Def");
            RaisePropertyChanged("Agi");
            RaisePropertyChanged("Crit");
            RaisePropertyChanged("Move");
            RaisePropertyChanged("HpMax");
            RaisePropertyChanged("MpMax");
        }
    }
}