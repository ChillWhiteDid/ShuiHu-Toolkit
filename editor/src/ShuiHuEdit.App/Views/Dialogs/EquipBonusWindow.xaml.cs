using System;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using ShuiHuEdit.App.ViewModels;
using ShuiHuEdit.Core;

namespace ShuiHuEdit.App.Views.Dialogs
{
    /// <summary>
    /// 装备加成子窗（草图 §6）：显示 / 手动覆盖 7 个装备槽的攻防缓存，并与 GOODS 现值对照。
    ///
    /// <para>数据口径：槽内 <c>+2</c> = 攻击缓存（来自 GOODS <c>+76</c>）、<c>+6</c> = 防御缓存（<c>+84</c>）；
    /// 面板只累加前 3 槽（武器/衣服/帽子）。敏/必杀/移不在缓存里，按 7 件装备的 GOODS 现值合计展示 ——
    /// 这正是「当前 7 件装备折算出的攻/防/敏/必杀/移 加成」的口径。</para>
    ///
    /// <para>子窗内改动是草稿：点「应用到存档页」才写进主窗内存模型（置脏），取消全部丢弃。</para>
    /// </summary>
    public partial class EquipBonusWindow : Window
    {
        private readonly SavePageViewModel _vm;

        /// <summary>7 槽行（DataTemplate 绑定）。</summary>
        public ObservableCollection<EquipSlotRow> Rows { get; private set; }

        public EquipBonusWindow(SavePageViewModel vm)
        {
            InitializeComponent();
            _vm = vm;
            Rows = new ObservableCollection<EquipSlotRow>();
            DataContext = this;

            ShUnit u = _vm.SelectedUnit;
            if (u == null)
            {
                Close();
                return;
            }
            string who = _vm.SelectedRow == null ? "（未选中角色）" : _vm.SelectedRow.NameText;
            Title = "装备加成 — " + who;
            HeaderText.Text = "装备加成 — " + who + "（攻击 / 防御缓存）";

            BuildRows();
            UpdateSummary();
        }

        /// <summary>按当前内存值填 7 行（被「按 GOODS 重填」调用后会重新执行）。</summary>
        private void BuildRows()
        {
            Rows.Clear();
            ShGoods goods = _vm.Goods;
            for (int slot = 0; slot < SavePageViewModel.SlotCount; slot++)
            {
                int item = _vm.GetSlotItem(slot);
                int atkCache = _vm.GetSlotCache(slot, SaveLayout.CacheAtk);
                int defCache = _vm.GetSlotCache(slot, SaveLayout.CacheDef);

                string itemText;
                string goodsText;
                if (item == 0)
                {
                    itemText = "（空槽）";
                    goodsText = "—";
                }
                else
                {
                    string name = string.Empty;
                    if (goods != null)
                    {
                        try { name = goods.ItemName(item) ?? string.Empty; } catch (Exception) { }
                    }
                    itemText = "[" + item + "] " + (string.IsNullOrEmpty(name) ? "?" : name);
                    if (goods != null)
                    {
                        int ga = goods.Get(item, GoodsField.Atk);
                        int gd = goods.Get(item, GoodsField.Def);
                        goodsText = "攻 +" + ga + " / 防 +" + gd;
                    }
                    else
                    {
                        goodsText = "（无 GOODS.DAB）";
                    }
                }

                EquipSlotRow row = new EquipSlotRow
                {
                    SlotIndex = slot,
                    SlotName = SavePageViewModel.SlotName(slot),
                    ItemId = item,
                    ItemText = itemText,
                    GoodsText = goodsText
                };
                row.Update(slot, SavePageViewModel.SlotName(slot), item, itemText, goodsText,
                    item == 0 ? 0 : atkCache, item == 0 ? 0 : defCache);
                row.PropertyChanged += OnRowPropertyChanged;
                Rows.Add(row);
            }
        }

        private void OnRowPropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "AtkCacheText" || e.PropertyName == "DefCacheText") UpdateSummary();
        }

        /// <summary>汇总：攻/防按前 3 槽的「草稿」值；敏/必杀/移取 GOODS 现值合计。</summary>
        private void UpdateSummary()
        {
            int atk = 0, def = 0;
            for (int i = 0; i < Rows.Count && i < 3; i++)
            {
                // 空槽的缓存不参与面板计算（与旧 CLI -cache 的口径一致），也不把数据里的残留值当加成
                if (Rows[i].IsEmpty) continue;
                int v;
                if (int.TryParse((Rows[i].AtkCacheText ?? string.Empty).Trim(), out v)) atk += v;
                if (int.TryParse((Rows[i].DefCacheText ?? string.Empty).Trim(), out v)) def += v;
            }

            int gAtk, gDef, gAgi, gCrit, gMove;
            _vm.GetEquipBonus(out gAtk, out gDef, out gAgi, out gCrit, out gMove);

            SummaryText.Text = "面板攻击加成：+" + atk + "（上限 255） · 面板防御加成：+" + def + "（上限 255）" +
                               "\r\n7 件装备 GOODS 现值合计：敏 " + SignedText(gAgi) +
                               " · 必杀 " + SignedText(gCrit) + " · 移 " + SignedText(gMove) +
                               "\r\n（前 3 槽：武器 / 衣服 / 帽子；敏/必杀/移不在槽缓存里，按 GOODS 现值展示）";
        }

        private void ApplyButton_Click(object sender, RoutedEventArgs e)
        {
            for (int i = 0; i < Rows.Count; i++)
            {
                EquipSlotRow row = Rows[i];
                if (row.IsEmpty) continue;

                int atk, def;
                if (!int.TryParse((row.AtkCacheText ?? string.Empty).Trim(), out atk) || atk < 0 || atk > 65535)
                {
                    MessageBox.Show(row.SlotName + " 的攻击缓存必须是 0..65535 的整数。", "输入无效",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (!int.TryParse((row.DefCacheText ?? string.Empty).Trim(), out def) || def < 0 || def > 65535)
                {
                    MessageBox.Show(row.SlotName + " 的防御缓存必须是 0..65535 的整数。", "输入无效",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            for (int i = 0; i < Rows.Count; i++)
            {
                EquipSlotRow row = Rows[i];
                if (row.IsEmpty) continue;
                int atk = int.Parse((row.AtkCacheText ?? "0").Trim());
                int def = int.Parse((row.DefCacheText ?? "0").Trim());
                string error;
                if (!_vm.SetSlotCaches(row.SlotIndex, atk, def, out error))
                {
                    MessageBox.Show(error, "应用失败", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }
            }

            DialogResult = true;
        }

        private void RefillButton_Click(object sender, RoutedEventArgs e)
        {
            MessageBoxResult r = MessageBox.Show(
                "用当前 GOODS.DAB 的 +76/+82/+84/+90 重写全部非空槽的 4 个装备缓存？\r\n" +
                "（「按 GOODS 重填」只写内存，仍需回存档页点「写入存档」才落盘）",
                "按 GOODS 重填 — 确认", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;

            string message;
            string error;
            if (!_vm.RefillCachesFromGoods(out message, out error))
            {
                MessageBox.Show(error, "按 GOODS 重填失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            BuildRows();
            UpdateSummary();
            NoteText.Text = message;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        private static string SignedText(int v)
        {
            return (v >= 0 ? "+" : string.Empty) + v;
        }
    }
}