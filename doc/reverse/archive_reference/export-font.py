# -*- coding: utf-8 -*-
"""STDFONT 导出工具 —— 水浒传点阵字库（24F/16F）渲染为 PNG

格式（报告 §4.34.1）：
  24F: 1,006,056 B = 72 B × 13,973 字   24×24, 1 bit/像素
  16F:   447,136 B = 32 B × 13,973 字   16×16, 1 bit/像素
  13,973 = 89 × 157（Big5 码位空间：首字节 0xA1..0xF9，尾字节 0x40..0x7E + 0xA1..0xFE）
  idx = (lead-0xA1)*157 + (trail<=0x7E ? trail-0x40 : 63+trail-0xA1)
  行内 MSB 在左

用法:
  python export-font.py                          # 导出 16F/24F 全字库联络表
  python export-font.py --text "水浒传之梁山好汉"  # 只导出指定文字
  python export-font.py --char 水 林               # 只导出指定字
  python export-font.py --size 24 --out out.png

依赖: Pillow
"""
import os
import sys
import argparse

try:
    from PIL import Image
except ImportError:
    sys.exit("需要 Pillow: pip install pillow")

GLYPHS = 13973
LEADS = range(0xA1, 0xFA)          # 89 个
SIZE_BY_NAME = {"24F": 24, "16F": 16}

DEFAULT_DIRS = [
    os.path.join(os.path.dirname(os.path.abspath(__file__)),
                 "..", "ShuiHu", "Data"),
    os.path.join(os.path.expanduser('~'), r"Documents\Repository\REA\WorkingDir\ShuiHu\ShuiHu\Data"),
]


def find_data_dir(explicit=None):
    cands = [explicit] if explicit else DEFAULT_DIRS
    for d in cands:
        if d and os.path.isfile(os.path.join(d, "STDFONT.24F")):
            return os.path.abspath(d)
    sys.exit("找不到 STDFONT.24F；用 --data-dir 指定游戏 Data 目录")


class Font:
    def __init__(self, path, size):
        self.size = size
        self.bpp = size * size // 8          # 字节/字形
        self.data = open(path, "rb").read()
        n = len(self.data) // self.bpp
        if n < GLYPHS:
            sys.exit("%s 字节数不足：%d 字形 < %d" % (path, n, GLYPHS))

    @staticmethod
    def index_of(ch):
        try:
            raw = ch.encode("big5")          # 非 Big5 字符 → None
        except UnicodeEncodeError:
            return None
        if len(raw) != 2:
            return None
        lead, trail = raw[0], raw[1]
        if not (0xA1 <= lead <= 0xF9):
            return None
        if 0x40 <= trail <= 0x7E:
            ti = trail - 0x40
        elif 0xA1 <= trail <= 0xFE:
            ti = 63 + (trail - 0xA1)
        else:
            return None
        return (lead - 0xA1) * 157 + ti

    def glyph(self, idx):
        """返回 size×size 的 0/255 像素列表（行优先）"""
        off = idx * self.bpp
        raw = self.data[off:off + self.bpp]
        px = []
        rowbytes = (self.size + 7) // 8
        for y in range(self.size):
            for x in range(self.size):
                byte = raw[y * rowbytes + (x >> 3)]
                px.append(255 if (byte >> (7 - (x & 7))) & 1 else 0)
        return px

    def to_image(self, chars, cols=None, scale=1, on=0, off=255):
        """把一串字排成一张图。on=笔画色, off=背景色"""
        n = len(chars)
        cols = cols or n
        rows = (n + cols - 1) // cols
        s = self.size
        W, H = cols * s, rows * s
        img = Image.new("L", (W, H), off)
        pix = img.load()
        placed = []
        for k, ch in enumerate(chars):
            idx = self.index_of(ch)
            if idx is None:
                placed.append(None)
                continue
            gy, gx = divmod(k, cols)
            px = self.glyph(idx)
            for y in range(s):
                base = y * s
                for x in range(s):
                    if px[base + x]:
                        pix[gx * s + x, gy * s + y] = on
            placed.append(idx)
        if scale != 1:
            img = img.resize((W * scale, H * scale), Image.NEAREST)
        return img, placed


def big5_chars(limit=None):
    """按文件顺序生成 13,973 个码位对应的字符（非汉字码位跳过）"""
    out = []
    for lead in LEADS:
        for trail in list(range(0x40, 0x7F)) + list(range(0xA1, 0xFF)):
            try:
                ch = bytes([lead, trail]).decode("big5")
            except UnicodeDecodeError:
                continue
            out.append(ch)
            if limit and len(out) >= limit:
                return out
    return out


def main():
    ap = argparse.ArgumentParser(description="STDFONT 点阵字库导出")
    ap.add_argument("--data-dir", help="游戏 Data 目录")
    ap.add_argument("--size", default="24", choices=["16", "24"], help="字号（默认 24）")
    ap.add_argument("--out", default="font.png", help="输出 PNG")
    ap.add_argument("--text", help="要导出的文字（默认导出全部 Big5 汉字）")
    ap.add_argument("--char", nargs="*", help="要导出的单个字")
    ap.add_argument("--cols", type=int, default=0,
                    help="每行列数（0=单行排开；导出全字库时默认 64）")
    ap.add_argument("--scale", type=int, default=1, help="放大倍数")
    ap.add_argument("--limit", type=int, help="最多导出多少个字")
    ap.add_argument("--invert", action="store_true", help="白底黑字（默认白字黑底）")
    a = ap.parse_args()

    d = find_data_dir(a.data_dir)
    name = "STDFONT.%sF" % a.size
    f = Font(os.path.join(d, name), SIZE_BY_NAME[a.size + "F"])

    if a.char:
        chars = list(a.char)
    elif a.text:
        chars = list(a.text)
    else:
        chars = big5_chars(a.limit)
        print("字库 %s: %d 字形，本次导出前 %d 个" % (name, GLYPHS, len(chars)))

    on, off = (0, 255) if a.invert else (255, 0)
    cols = a.cols or (len(chars) if (a.char or a.text) else 64)
    img, placed = f.to_image(chars, cols=cols, scale=a.scale, on=on, off=off)
    img.save(a.out)
    miss = [c for c, p in zip(chars, placed) if p is None]
    print("已写出 %s  (%dx%d, %d 字)" % (a.out, img.width, img.height, len(chars)))
    if miss:
        print("跳过的非 Big5 字符 %d 个: %s" % (len(miss), "".join(miss[:20])))
    if a.char or a.text:
        for c, p in zip(chars, placed):
            print("  %s -> idx %s (%s)" % (c, p, hex(p) if p is not None else "-"))


if __name__ == "__main__":
    main()