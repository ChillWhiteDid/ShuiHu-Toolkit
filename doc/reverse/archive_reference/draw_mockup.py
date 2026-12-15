# -*- coding: utf-8 -*-
"""生成《水浒传之梁山好汉》存档编辑器界面示意图（非最终 UI，仅示意布局与信息量）。"""
import os
from PIL import Image, ImageDraw, ImageFont

W, H = 980, 660
BG = (236, 233, 216)        # 经典 Win32 面板色
PANEL = (255, 255, 255)
LINE = (128, 128, 128)
DARK = (60, 60, 60)
BLUE = (10, 60, 130)
ACCENT = (0, 90, 160)
GREEN = (0, 120, 60)
GREY = (110, 110, 110)

def font(size, bold=False):
    cands = [
        r"C:\Windows\Fonts\msyhbd.ttc" if bold else r"C:\Windows\Fonts\msyh.ttc",
        r"C:\Windows\Fonts\msyh.ttc",
        r"C:\Windows\Fonts\simsun.ttc",
        r"C:\Windows\Fonts\simhei.ttf",
    ]
    for p in cands:
        if os.path.exists(p):
            try:
                return ImageFont.truetype(p, size)
            except Exception:
                pass
    return ImageFont.load_default()

F_TITLE = font(17, True)
F_HEAD  = font(14, True)
F_TEXT  = font(13)
F_SMALL = font(11)
F_MONO  = font(12)

img = Image.new("RGB", (W, H), (90, 120, 150))
d = ImageDraw.Draw(img)

# ---- 窗口外框 + 标题栏 ----
win = (10, 10, W - 10, H - 10)
d.rectangle(win, fill=BG, outline=(70, 90, 110), width=2)
d.rectangle((12, 12, W - 12, 44), fill=(40, 80, 140))
d.text((26, 20), "水浒传之梁山好汉 — 存档编辑器  v0.1", font=F_TITLE, fill=(255, 255, 255))
for i, lab in enumerate(["_", "□", "×"]):
    x = W - 110 + i * 32
    d.rectangle((x, 18, x + 24, 38), fill=(70, 110, 170), outline=(30, 60, 110))
    d.text((x + 7, 19), lab, font=F_TEXT, fill=(255, 255, 255))

# ---- 第一行：存档路径 ----
d.text((26, 58), "存档：", font=F_TEXT, fill=DARK)
d.rectangle((80, 54, 640, 80), fill=PANEL, outline=LINE)
d.text((88, 59), r"C:\ShuiHu\Save\save9.sav", font=F_MONO, fill=DARK)
for i, lab in enumerate(["打开…", "重新载入"]):
    x = 652 + i * 96
    d.rectangle((x, 54, x + 88, 80), fill=(225, 222, 205), outline=LINE)
    d.text((x + 14, 59), lab, font=F_TEXT, fill=DARK)

# ---- 左：角色列表 ----
d.rectangle((26, 92, 300, 470), fill=PANEL, outline=LINE)
d.rectangle((26, 92, 300, 116), fill=(210, 214, 224), outline=LINE)
d.text((34, 97), "角色（可编辑 16）", font=F_HEAD, fill=DARK)

chars = [(0, "武龍", "關西之虎", True), (3, "史進", "九紋龍", False), (5, "朱武", "神機軍師", False),
         (13, "陳達", "跳澗虎", False), (15, "楊春", "白花蛇", False), (11, "林沖", "豹子頭", False),
         (16, "魯智深", "花和尚", False), (14, "楊志", "青面獸", False), (2, "公孫勝", "入雲龍", False),
         (17, "劉唐", "赤髮鬼", False), (7, "阮小二", "立地太歲", False), (8, "阮小五", "短命二郎", False),
         (9, "阮小七", "活閻羅", False), (10, "吳用", "智多星", False), (4, "白勝", "白日鼠", False),
         (12, "晁蓋", "托塔天王", False)]
y = 120
for cid, name, nick, sel in chars:
    if sel:
        d.rectangle((28, y - 1, 298, y + 23), fill=(49, 106, 197))
        col = (255, 255, 255)
    else:
        col = DARK
    d.text((36, y + 3), f"{cid:>2}", font=F_MONO, fill=col)
    d.text((64, y + 2), f"{name}　{nick}", font=F_TEXT, fill=col)
    y += 21

# ---- 右：属性 ----
d.rectangle((312, 92, W - 26, 470), fill=PANEL, outline=LINE)
d.rectangle((312, 92, W - 26, 116), fill=(210, 214, 224), outline=LINE)
d.text((320, 97), "属性（锚点 0x7D3・类型 id 0）", font=F_HEAD, fill=DARK)

stats = [
    ("等级", "30", "上限 30"), ("経験", "86 / 100", ""),
    ("生命", "437 / 437", "上限 510"), ("気力", "432 / 432", ""),
    ("攻撃", "255", "上限 255"), ("防御", "255", ""),
    ("命中", "255", ""), ("敏捷", "255", ""),
    ("必殺", "64", ""), ("移動", "7", ""),
]
col_x = [(322, 470), (620, 760)]
for i, (lab, val, note) in enumerate(stats):
    cx, _ = col_x[0 if i < 5 else 1]
    yy = 126 + (i % 5) * 40
    d.text((cx, yy + 6), lab, font=F_TEXT, fill=GREY)
    d.rectangle((cx + 62, yy, cx + 200, yy + 28), fill=(252, 252, 245), outline=LINE)
    d.text((cx + 70, yy + 6), val, font=F_MONO, fill=BLUE)
    if note:
        d.text((cx + 206, yy + 7), note, font=F_SMALL, fill=GREY)

# ---- 中部：装备与物品 ----
d.rectangle((312, 330, W - 26, 470), outline=LINE)
d.text((322, 336), "装备 · 物品（7 槽 · 槽内 +0 = 1 基道具 id）", font=F_HEAD, fill=DARK)
slots = [("武器", "—", "0"), ("衣服", "布衣", "84"), ("头巾", "一字巾", "113"),
         ("物品1", "狗皮膏藥", "156"), ("物品2", "古武術祕笈", "150"), ("物品3", "—", "0"), ("物品4", "—", "0")]
sx = 322
for i, (lab, nm, iid) in enumerate(slots):
    w = 88
    d.rectangle((sx, 362, sx + w, 452), fill=(250, 250, 244), outline=LINE)
    d.text((sx + 6, 366), lab, font=F_SMALL, fill=GREY)
    d.text((sx + 6, 388), nm, font=F_TEXT, fill=BLUE)
    d.text((sx + 6, 430), "id " + iid, font=F_SMALL, fill=GREY)
    sx += w + 4

# ---- 底部按钮 ----
btns = [("写入存档", ACCENT), ("恢复备份", DARK), ("解锁隐藏技", GREEN), ("关于", DARK), ("退出", DARK)]
bx = 26
for lab, colr in btns:
    w = 118 if lab != "关于" else 84
    d.rectangle((bx, 486, bx + w, 520), fill=(225, 222, 205), outline=LINE)
    d.text((bx + 16, 494), lab, font=F_TEXT, fill=colr)
    bx += w + 10

# ---- 状态栏 ----
d.rectangle((26, 530, W - 26, 560), fill=(240, 238, 228), outline=LINE)
d.text((34, 536), "扫描：48 个锚点　可编辑角色 16　金钱 119,333（u32@0x1B）　校验：重解析通过　数据：内嵌 GOODS.DAB", font=F_SMALL, fill=GREEN)

# ---- 说明区 ----
d.rectangle((26, 570, W - 26, H - 26), fill=(246, 245, 238), outline=LINE)
notes = [
    "说明：本图仅示意布局与信息量，不是最终视觉样式。控件全部使用 user32/gdi32 原生控件，",
    "　　　不用 comctl32 ListView，以确保 Win98（基础版 comctl32 版本低）与 Win11 都能显示。",
    "数据来源：存档解析（锚点扫描）+ 内嵌 GOODS.DAB（道具名，繁体 Big5）+ 内嵌角色名表（由 ShuiHu.org 提取）。",
]
yy = 578
for t in notes:
    d.text((34, yy), t, font=F_SMALL, fill=DARK)
    yy += 18

out = os.path.join(os.path.dirname(os.path.abspath(__file__)), "mockup.png")
img.save(out)
print("saved:", out, img.size)