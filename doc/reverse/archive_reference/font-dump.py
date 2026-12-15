#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""font-dump.py -- ShuiHu (水滸傳之梁山好漢 / ShuiHu.org) 位图字体 STDFONT 解析与渲染

纯标准库（只用 os/sys/struct/zlib/hashlib/json），不依赖 PIL。

字体文件:
  Data/STDFONT.16F  447136 B = 13973 x 32 B   (16x16, 1bpp, 2 B/行)
  Data/STDFONT.24F 1006056 B = 13973 x 72 B   (24x24, 1bpp, 3 B/行)

字符映射（REA/Ghidra 反编译 FUN_0041ddf0 得到）:
  Big5(cp950) 双字节码 c = (lead<<8)|trail
  glyph_index = (lead - 0xA1) * 157 + trail_idx
    trail_idx = trail - 0x40                    (0x40 <= trail <= 0x7E)
              = (trail - 0xA1) + 63 = trail - 0x62 (0xA1 <= trail <= 0xFE)
  即整个 Big5 码空间按「lead 0xA1..0xF9 x trail 157 个」稠密排列, 89*157 = 13973。

位图布局:
  每行 ceil(size/8) 字节, 高位在前 (MSB = 最左像素), 行优先, 无行填充。
  16x16 -> 2 B/行 x 16 行; 24x24 -> 3 B/行 x 24 行。
  1 = 前景, 0 = 背景(透明)。

注意:
  * ASCII(<0x80) 不在 STDFONT 里 —— 原版走 GDI CreateFontA("Arial") + GetGlyphOutlineA
    (FUN_0041ddf0 的 ch<0x80 分支)。本脚本对 ASCII 默认画方框占位(--ascii box)或跳过。
  * 双字节里未被分配的码位, 16F 大多有「方框/占位」字形, 24F 多为空白(见 --info)。

命令:
  info                         打印文件结构/校验/覆盖率
  render "字符串"               渲染字符串为 PNG/BMP
  sheet                        打印码位区间点阵大图
  glyph                        单个字形(可给 Big5 码)
  lookup "字符串"               打印每个字符的 Big5 码/字形下标/像素数

示例:
  python font-dump.py info
  python font-dump.py render "等級經驗生命氣力金錢" --size 24 --scale 2 -o demo.png
  python font-dump.py render "武龍 攻擊68 防禦41" --size 16 --fg 255,200,80 --bg 30,20,16 -o p.png
  python font-dump.py sheet --size 16 --start 0 --count 240 --scale 2 -o sheet.png
  python font-dump.py lookup "水滸傳"
"""

import argparse
import hashlib
import os
import struct
import sys
import zlib

# ---------------------------------------------------------------- 常量

GLYPH_COUNT = 13973          # 89 lead * 157 trail
LEAD_MIN, LEAD_MAX = 0xA1, 0xF9
TRAIL_COUNT = 157

FONT_SPECS = {
    16: dict(file="STDFONT.16F", size=16, bytes_per_glyph=32, bytes_per_row=2),
    24: dict(file="STDFONT.24F", size=24, bytes_per_glyph=72, bytes_per_row=3),
}

HERE = os.path.dirname(os.path.abspath(__file__))
DEFAULT_DATA_DIR = os.path.normpath(os.path.join(HERE, "..", "..", "ShuiHu", "Data"))


# ---------------------------------------------------------------- 字形索引

def big5_code(ch):
    """Unicode 单字 -> Big5 码 (int)。无法编码时返回 None。"""
    for enc in ("cp950", "big5"):
        try:
            b = ch.encode(enc)
        except UnicodeEncodeError:
            continue
        if len(b) == 2:
            return (b[0] << 8) | b[1]
        if len(b) == 1:            # ASCII —— STDFONT 里没有
            return b[0]
    return None


def trail_index(trail):
    if 0x40 <= trail <= 0x7E:
        return trail - 0x40
    if 0xA1 <= trail <= 0xFE:
        return trail - 0x62
    return None


def code_to_glyph(code):
    """Big5 码 -> 字形下标；非法/ASCII 返回 None。"""
    if code is None or code < 0x100:
        return None
    lead, trail = code >> 8, code & 0xFF
    if not (LEAD_MIN <= lead <= LEAD_MAX):
        return None
    ti = trail_index(trail)
    if ti is None:
        return None
    return (lead - LEAD_MIN) * TRAIL_COUNT + ti


def glyph_to_code(gi):
    """字形下标 -> Big5 码（逆运算）。"""
    lead = LEAD_MIN + gi // TRAIL_COUNT
    ti = gi % TRAIL_COUNT
    # ti 0..62  -> trail 0x40..0x7E ; ti 63..156 -> trail 0xA1..0xFE
    trail = 0x40 + ti if ti < 63 else 0xA1 + (ti - 63)
    return (lead << 8) | trail


def code_to_char(code):
    try:
        return bytes([code >> 8, code & 0xFF]).decode("cp950")
    except UnicodeDecodeError:
        return None


# ---------------------------------------------------------------- 字体对象

class Font:
    def __init__(self, data_dir, size):
        spec = FONT_SPECS[size]
        self.size = size
        self.bytes_per_glyph = spec["bytes_per_glyph"]
        self.bytes_per_row = spec["bytes_per_row"]
        self.path = os.path.join(data_dir, spec["file"])
        with open(self.path, "rb") as f:
            self.data = f.read()
        expect = GLYPH_COUNT * self.bytes_per_glyph
        if len(self.data) != expect:
            raise SystemExit("字体大小不符: %s 期望 %d, 实际 %d"
                             % (self.path, expect, len(self.data)))
        self.sha256 = hashlib.sha256(self.data).hexdigest()

    def glyph_bytes(self, gi):
        if not (0 <= gi < GLYPH_COUNT):
            return b""
        off = gi * self.bytes_per_glyph
        return self.data[off:off + self.bytes_per_glyph]

    def glyph_blank(self, gi):
        return not any(self.glyph_bytes(gi))

    def glyph_bits(self, gi):
        """返回 size x size 的 0/1 二维列表。"""
        g = self.glyph_bytes(gi)
        rows = []
        for y in range(self.size):
            line = g[y * self.bytes_per_row:(y + 1) * self.bytes_per_row]
            bits = []
            for x in range(self.size):
                bits.append((line[x >> 3] >> (7 - (x & 7))) & 1)
            rows.append(bits)
        return rows

    def glyph_bit_count(self, gi):
        return sum(bin(b).count("1") for b in self.glyph_bytes(gi))


# ---------------------------------------------------------------- 图像

def make_canvas(w, h, bg):
    return [[bg] * w for _ in range(h)]


def draw_glyph(canvas, bits, x0, y0, scale, fg):
    h = len(bits)
    w = len(bits[0]) if h else 0
    for y in range(h):
        row = bits[y]
        for x in range(w):
            if row[x]:
                for sy in range(scale):
                    py = y0 + y * scale + sy
                    if not (0 <= py < len(canvas)):
                        continue
                    for sx in range(scale):
                        px = x0 + x * scale + sx
                        if 0 <= px < len(canvas[py]):
                            canvas[py][px] = fg


def write_png(path, canvas):
    """24bit RGB PNG 写出（灰度也行，这里统一 RGB）。"""
    h = len(canvas)
    w = len(canvas[0]) if h else 0
    raw = bytearray()
    for row in canvas:
        raw.append(0)
        for px in row:
            raw += bytes((px, px, px))

    def chunk(tag, payload):
        return struct.pack(">I", len(payload)) + tag + payload + \
            struct.pack(">I", zlib.crc32(tag + payload) & 0xFFFFFFFF)

    ihdr = struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0)   # 8bit, truecolor
    with open(path, "wb") as f:
        f.write(b"\x89PNG\r\n\x1a\n")
        f.write(chunk(b"IHDR", ihdr))
        f.write(chunk(b"IDAT", zlib.compress(bytes(raw), 9)))
        f.write(chunk(b"IEND", b""))


def write_bmp(path, canvas):
    h = len(canvas)
    w = len(canvas[0]) if h else 0
    rowsize = (w * 3 + 3) & ~3
    body = bytearray()
    for y in range(h - 1, -1, -1):
        line = bytearray()
        for px in canvas[y]:
            line += bytes((px, px, px))
        line += b"\x00" * (rowsize - len(line))
        body += line
    filesize = 54 + len(body)
    hdr = struct.pack("<2sIHHI", b"BM", filesize, 0, 0, 54)
    dib = struct.pack("<IiiHHIIiiII", 40, w, h, 1, 24, 0, len(body), 2835, 2835, 0, 0)
    with open(path, "wb") as f:
        f.write(hdr + dib + bytes(body))


def write_image(path, canvas):
    ext = os.path.splitext(path)[1].lower()
    if ext == ".bmp":
        write_bmp(path, canvas)
    else:
        write_png(path, canvas)


# ---------------------------------------------------------------- 渲染

def iter_text_codes(text):
    """把字符串拆成 (字符, Big5 码) 序列；每个 CJK 字符一个元素。"""
    for ch in text:
        yield ch, big5_code(ch)


def render_text(font, text, scale=1, fg=0, bg=255, pad=2,
                line_height=None, ascii_mode="box"):
    """把字符串渲染成 canvas。返回 (canvas, 统计 dict)。

    ascii_mode: box=画空心方框占位, skip=直接跳过（原版由 GDI Arial 绘制）
    """
    line_height = line_height or font.size
    chars = []
    for ch in text:
        code = big5_code(ch)
        gi = code_to_glyph(code)
        if ch == "\n":
            chars.append(("nl", None, None, 0))
            continue
        if gi is None:
            if ord(ch) < 0x80 and ascii_mode == "box":
                chars.append((ch, code, None, font.size))       # 占位宽度=全角
            else:
                chars.append((ch, code, None, 0))
            continue
        chars.append((ch, code, gi, font.size))

    # 换行拆分
    lines, cur = [], []
    for item in chars:
        if item[0] == "nl":
            lines.append(cur)
            cur = []
        else:
            cur.append(item)
    lines.append(cur)

    maxw = max((sum(it[3] for it in line) for line in lines), default=0)
    W = maxw * scale + pad * 2
    H = len(lines) * line_height * scale + pad * 2
    canvas = make_canvas(W, H, bg)

    stats = {"glyphs": 0, "blank": 0, "ascii": 0, "missing": 0, "lines": len(lines)}
    for li, line in enumerate(lines):
        x = pad
        y0 = pad + li * line_height * scale
        for ch, code, gi, adv in line:
            if gi is None and ord(ch) < 0x80:
                stats["ascii"] += 1
                if ascii_mode == "box" and adv:
                    draw_placeholder(canvas, x, y0, font.size, scale, fg)
            elif gi is None:
                stats["missing"] += 1
            else:
                bits = font.glyph_bits(gi)
                if not any(any(r) for r in bits):
                    stats["blank"] += 1
                else:
                    stats["glyphs"] += 1
                draw_glyph(canvas, bits, x, y0, scale, fg)
            x += adv * scale
    return canvas, stats


def draw_placeholder(canvas, x0, y0, size, scale, fg):
    """ASCII 占位：一个 size x size 的方框（示意“此处由 GDI 绘制”）。"""
    for i in range(size):
        for (x, y) in ((i, 0), (i, size - 1), (0, i), (size - 1, i)):
            for sy in range(scale):
                for sx in range(scale):
                    py, px = y0 + y * scale + sy, x0 + x * scale + sx
                    if 0 <= py < len(canvas) and 0 <= px < len(canvas[py]):
                        canvas[py][px] = fg


# ---------------------------------------------------------------- info

def cmd_info(args):
    data_dir = args.data_dir
    print("data dir : %s" % data_dir)
    for size in (16, 24):
        f = Font(data_dir, size)
        n = len(f.data) // f.bytes_per_glyph
        blank = [gi for gi in range(n) if f.glyph_blank(gi)]
        # 按 lead 统计非空覆盖
        leads = {}
        for gi in range(n):
            if gi in set(blank):
                continue
            lead = glyph_to_code(gi) >> 8
            leads[lead] = leads.get(lead, 0) + 1
        decodable = 0
        for gi in range(n):
            if f.glyph_blank(gi):
                continue
            if code_to_char(glyph_to_code(gi)) is not None:
                decodable += 1
        print()
        print("== STDFONT.%dF ==" % size)
        print("  path        : %s" % f.path)
        print("  size        : %d B  sha256 %s" % (len(f.data), f.sha256))
        print("  字形         : %d 个 x %d B (每行 %d B, %dx%d 1bpp)"
              % (n, f.bytes_per_glyph, f.bytes_per_row, f.size, f.size))
        print("  非空字形     : %d    空白字形: %d" % (n - len(blank), len(blank)))
        print("  可按 cp950 解出的字形: %d" % decodable)
        print("  覆盖 lead    : 0x%02X..0x%02X (%d 个)" % (min(leads), max(leads), len(leads)))
        # 每 lead 非空数（前 8 个 + 稀少的）
        parts = []
        for lead in range(LEAD_MIN, LEAD_MAX + 1):
            parts.append("%02X:%d" % (lead, leads.get(lead, 0)))
        print("  每 lead 非空: " + " ".join(parts[:12]) + " ... " + " ".join(parts[-6:]))
        # 空码位样例
        blanks = [glyph_to_code(gi) for gi in blank[:12]]
        print("  空白码位样例 : %s" % " ".join("%04X" % c for c in blanks))
    return 0


# ---------------------------------------------------------------- render

def cmd_render(args):
    font = Font(args.data_dir, args.size)
    if args.text_file:
        with open(args.text_file, "r", encoding="utf-8") as fh:
            text = fh.read().rstrip("\n")
    else:
        text = args.text
    if not text:
        raise SystemExit("没有文本")
    fg = parse_color(args.fg, 0)
    bg = parse_color(args.bg, 255)
    canvas, stats = render_text(font, text, scale=args.scale, fg=fg, bg=bg,
                                pad=args.pad, ascii_mode=args.ascii_mode)
    out = args.out or "font-render-%d.png" % args.size
    write_image(out, canvas)
    print("wrote %s  (%dx%d, scale=%d)" % (out, len(canvas[0]), len(canvas),
                                          args.scale))
    print("  字形 %d, 空白 %d, ASCII(GDI) %d, 缺字 %d"
          % (stats["glyphs"], stats["blank"], stats["ascii"], stats["missing"]))
    return 0


def parse_color(spec, default):
    if spec is None:
        return default
    if "," in spec:
        r, g, b = (int(v) for v in spec.split(","))
        return (r * 299 + g * 587 + b * 114) // 1000     # 转灰度
    return int(spec, 0)


# ---------------------------------------------------------------- sheet

def cmd_sheet(args):
    font = Font(args.data_dir, args.size)
    cols, rows = args.cols, args.rows
    scale, gap = args.scale, args.gap
    cell = font.size * scale
    W = cols * cell + (cols - 1) * gap + 2 * args.pad
    H = rows * cell + (rows - 1) * gap + 2 * args.pad
    canvas = make_canvas(W, H, 255)
    drawn = 0
    for i in range(cols * rows):
        gi = args.start + i
        if gi >= GLYPH_COUNT:
            break
        cx = args.pad + (i % cols) * (cell + gap)
        cy = args.pad + (i // cols) * (cell + gap)
        draw_glyph(canvas, font.glyph_bits(gi), cx, cy, scale, 0)
        drawn += 1
    out = args.out or "font-sheet-%d.png" % args.size
    write_image(out, canvas)
    print("wrote %s  (%dx%d) 覆盖字形 %d..%d (%d 个)"
          % (out, W, H, args.start, args.start + drawn - 1, drawn))
    return 0


# ---------------------------------------------------------------- glyph

def cmd_glyph(args):
    font = Font(args.data_dir, args.size)
    if args.code is not None:
        code = int(args.code, 0)
    elif args.char:
        code = big5_code(args.char)
    else:
        raise SystemExit("需要 --char 或 --code")
    gi = code_to_glyph(code)
    if gi is None:
        raise SystemExit("码 %s 不是合法 Big5 双字节码" % hex(code) if code else "空")
    bits = font.glyph_bits(gi)
    scale = args.scale
    canvas = make_canvas(font.size * scale, font.size * scale, 255)
    draw_glyph(canvas, bits, 0, 0, scale, 0)
    out = args.out or "glyph-%04X-%d.png" % (code, font.size)
    write_image(out, canvas)
    print("字形 U+%04X Big5 %04X -> index %d, 像素 %d, %dx%d -> %s"
          % (ord(code_to_char(code) or "?"), code, gi,
             font.glyph_bit_count(gi), font.size, font.size, out))
    return 0


# ---------------------------------------------------------------- lookup

def cmd_lookup(args):
    text = args.text
    if args.text_file:
        with open(args.text_file, "r", encoding="utf-8") as fh:
            text = fh.read().rstrip("\n")
    f16 = Font(args.data_dir, 16)
    f24 = Font(args.data_dir, 24)
    print("%-4s %-7s %-6s %-6s %-8s %-8s" %
          ("char", "Big5", "index", "16Fbits", "24Fbits", "note"))
    for ch in text:
        code = big5_code(ch)
        gi = code_to_glyph(code)
        if code is None:
            print("%-4s %-7s %-6s %-8s %-8s gdi/ascii-not-in-stdfont"
                  % (ch, "-", "-", "-", "-"))
            continue
        if gi is None:
            print("%-4s %-7s %-6s %-8s %-8s invalid-big5"
                  % (ch, "%04X" % code, "-", "-", "-"))
            continue
        b16, b24 = f16.glyph_bit_count(gi), f24.glyph_bit_count(gi)
        note = ""
        if b16 == 0:
            note += "16F空白 "
        if b24 == 0:
            note += "24F缺失 "
        print("%-4s 0x%04X  %-6d %-8d %-8d %s" % (ch, code, gi, b16, b24, note))
    return 0


# ---------------------------------------------------------------- main

def main(argv=None):
    ap = argparse.ArgumentParser(
        description="ShuiHu STDFONT.16F/24F 位图字体解析与渲染（纯标准库）",
        formatter_class=argparse.RawDescriptionHelpFormatter,
        epilog=__doc__)
    ap.add_argument("--data-dir", default=DEFAULT_DATA_DIR,
                    help="Data 目录（默认 %s）" % DEFAULT_DATA_DIR)
    sub = ap.add_subparsers(dest="cmd")

    p = sub.add_parser("info", help="打印文件结构/覆盖率")
    p.set_defaults(func=cmd_info)

    p = sub.add_parser("render", help="渲染字符串")
    p.add_argument("text", nargs="?", default="", help="要渲染的文字")
    p.add_argument("--text-file", help="从 UTF-8 文件读取文字")
    p.add_argument("--size", type=int, default=16, choices=(16, 24))
    p.add_argument("--scale", type=int, default=1)
    p.add_argument("--pad", type=int, default=2)
    p.add_argument("--fg", default=None, help="前景色灰度或 R,G,B")
    p.add_argument("--bg", default=None, help="背景色灰度或 R,G,B")
    p.add_argument("--ascii-mode", default="box", choices=("box", "skip"))
    p.add_argument("-o", "--out", default=None)
    p.set_defaults(func=cmd_render)

    p = sub.add_parser("sheet", help="打印点阵大图")
    p.add_argument("--size", type=int, default=16, choices=(16, 24))
    p.add_argument("--start", type=int, default=0)
    p.add_argument("--cols", type=int, default=24)
    p.add_argument("--rows", type=int, default=10)
    p.add_argument("--scale", type=int, default=2)
    p.add_argument("--gap", type=int, default=1)
    p.add_argument("--pad", type=int, default=2)
    p.add_argument("-o", "--out", default=None)
    p.set_defaults(func=cmd_sheet)

    p = sub.add_parser("glyph", help="单个字形")
    p.add_argument("--size", type=int, default=16, choices=(16, 24))
    p.add_argument("--char", default=None)
    p.add_argument("--code", default=None, help="Big5 码，如 0xB5A5")
    p.add_argument("--scale", type=int, default=8)
    p.add_argument("-o", "--out", default=None)
    p.set_defaults(func=cmd_glyph)

    p = sub.add_parser("lookup", help="字符 -> Big5/字形下标/像素数")
    p.add_argument("text", nargs="?", default="")
    p.add_argument("--text-file", default=None)
    p.set_defaults(func=cmd_lookup)

    args = ap.parse_args(argv)
    if not getattr(args, "func", None):
        ap.print_help()
        return 1
    return args.func(args)


if __name__ == "__main__":
    sys.exit(main())
