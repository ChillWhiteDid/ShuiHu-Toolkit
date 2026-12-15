using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ShuiHuEdit.App.ViewModels;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.Views.Save
{
    /// <summary>
    /// 存档页专用的「道具选择器」子窗：列出 GOODS.DAB 的 200 件道具，可按名字 / ID 搜索，
    /// 选中后由存档页写进对应槽位（0 = 清空）。GOODS.DAB 缺失时退化为手输 ID。
    ///
    /// <para>槽位期望类别（0 武器 / 1 衣服 / 2 帽子 / 3..6 物品）来自
    /// <see cref="ShGoods.SlotKind"/>，与旧 CLI <c>-slot</c> 的提示口径一致；
    /// 类别不符只提示、不阻止（旧版行为：可以写，但游戏内未必生效）。</para>
    /// </summary>
    public partial class ItemPickerWindow : Window
    {
        private readonly ShGoods _goods;
        private readonly List<GoodsPickRow> _all = new List<GoodsPickRow>();
        private readonly ObservableCollection<GoodsPickRow> _items = new ObservableCollection<GoodsPickRow>();

        /// <summary>用户选择结果：0 = 清空该槽；1..200 = 道具 id。</summary>
        public int SelectedItemId { get; private set; }

        public ItemPickerWindow(ShGoods goods, int slotIndex, int currentItemId)
        {
            InitializeComponent();
            _goods = goods;
            SelectedItemId = currentItemId;

            string slotName = SavePageViewModel.SlotName(slotIndex);
            string expectKind = ShGoods.KindLabel(ShGoods.SlotKind(slotIndex));
            Title = "选择道具 — " + slotName;
            HeaderText.Text = slotName + " · 期望类别：" + expectKind +
                              "（类别不符只提示，不阻止；0 = 清空）";

            if (_goods == null)
            {
                HintText.Text = "找不到 GOODS.DAB（或解析失败）：无法按名字选择，请在下方直接输入道具 id。";
                ManualPanel.Visibility = Visibility.Visible;
                ManualIdBox.Text = currentItemId.ToString(CultureInfo.InvariantCulture);
                ItemGrid.ItemsSource = _items;
                CountText.Text = string.Empty;
                return;
            }

            BuildItems();
            ItemGrid.ItemsSource = _items;
            ApplyFilter(string.Empty);

            // 默认选中当前槽的道具
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].Id == currentItemId) { ItemGrid.SelectedItem = _items[i]; break; }
            }
            if (ItemGrid.SelectedItem == null && _items.Count > 0) ItemGrid.SelectedItem = _items[0];
            if (ItemGrid.SelectedItem != null) ItemGrid.ScrollIntoView(ItemGrid.SelectedItem);
        }

        private void BuildItems()
        {
            _all.Clear();
            int n = _goods.Count;
            for (int id = 1; id <= n; id++)
            {
                string name = string.Empty;
                try { name = _goods.ItemName(id) ?? string.Empty; } catch (Exception) { }
                if (string.IsNullOrEmpty(name)) continue;   // 空槽记录不列

                _all.Add(new GoodsPickRow
                {
                    Id = id,
                    NameText = name,
                    KindText = ShGoods.KindLabel(ShGoods.Kind(id)),
                    AtkText = _goods.Get(id, GoodsField.Atk).ToString(),
                    DefText = _goods.Get(id, GoodsField.Def).ToString(),
                    AgiText = SignedText(Signed16(_goods.Get(id, GoodsField.Agi))),
                    CritText = SignedText(Signed16(_goods.Get(id, GoodsField.Crit))),
                    MoveText = SignedText(_goods.Get(id, GoodsField.Move))
                });
            }
            HintText.Text = "共 " + _all.Count + " 件可用道具（GOODS.DAB 记录 " + n + " 条）；双击或回车确定。";
        }

        private void ApplyFilter(string query)
        {
            _items.Clear();
            for (int i = 0; i < _all.Count; i++)
            {
                if (_all[i].Matches(query ?? string.Empty)) _items.Add(_all[i]);
            }
            CountText.Text = "显示 " + _items.Count + " / " + _all.Count;
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyFilter(SearchBox.Text);
        }

        private void ItemGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (ItemGrid.SelectedItem is GoodsPickRow) Accept();
        }

        private void OkButton_Click(object sender, RoutedEventArgs e)
        {
            Accept();
        }

        private void Accept()
        {
            if (_goods == null)
            {
                int id;
                if (!int.TryParse((ManualIdBox.Text ?? string.Empty).Trim(), out id) || id < 0 || id > ShGoods.Max)
                {
                    MessageBox.Show("道具 id 应为 0.." + ShGoods.Max + "（0 = 清空该槽）。", "道具 id 无效",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                SelectedItemId = id;
                DialogResult = true;
                return;
            }

            GoodsPickRow row = ItemGrid.SelectedItem as GoodsPickRow;
            if (row == null)
            {
                MessageBox.Show("请先在列表里选择一件道具。", "未选择道具",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            SelectedItemId = row.Id;
            DialogResult = true;
        }

        private void ClearButton_Click(object sender, RoutedEventArgs e)
        {
            SelectedItemId = 0;
            DialogResult = true;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        private static int Signed16(int u16)
        {
            return (u16 & 0x8000) != 0 ? u16 - 0x10000 : u16;
        }

        private static string SignedText(int v)
        {
            return (v >= 0 ? "+" : string.Empty) + v;
        }
    }
}