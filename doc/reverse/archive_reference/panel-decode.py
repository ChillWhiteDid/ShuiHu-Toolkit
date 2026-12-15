#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""panel-decode.py -- ShuiHu PANEL.LIB / HEAD.LIB 像素压缩格式 (format 0/1/2) 参考解码器

纯标准库（Python 3.x），无 PIL 依赖。输出 24bpp BMP（默认）或 24bpp PNG。

用法:
  python panel-decode.py <LIB文件> <entryNo> <out.bmp|out.png> [可选参数]
  python panel-decode.py --list <LIB文件>
  python panel-decode.py --verify <LIB文件>

可选参数:
  --pal <PAL文件>    调色板文件（默认自动找 LIB 同目录的 DEFAULT.PAL）
  --bg RRGGBB        把"透明"像素(值 0)合成到该背景色上（默认按调色板 [0] 原样输出）
  --raw0             把值 0 按调色板 [0] 输出（默认行为，等价于不给 --bg）
  --dump-tokens N    打印第 N 行的 token 流（调试）
  --ppm              额外输出 PPM（可选，纯标准库同一编码路径）

设计说明:
  * 容器: "LIB\\0" (15B 头) 与 "PIC\\0" (11B 头) 两种，尾随 19B 原始条目表。
  * 19B 原始条目: +0 u32 数据偏移, +4 u16 (实测恒==w), +6 w, +8 h, +0xA u16,
    +0xC u16, +0xE u8 格式, +0xF u32 csz。
  * 格式 1/2 的数据是"逐行游程编码"，行与行首尾相连、无行长度前缀；
    行边界由"解满 w 个像素"决定（跳过函数 FUN_00420a70 / FUN_0041f940 同义）。
  * 值 0 = 透明（原版绘制函数遇到 0 不写目标像素）。
"""

import os
import struct
import sys
import zlib

# ---------------------------------------------------------------------------
# 容器解析
# ---------------------------------------------------------------------------

ENTRY_FMT = "<IHHHHHBI"      # 19 B
ENTRY_SIZE = 19


class Entry(object):
    __slots__ = ("no", "off", "field4", "w", "h", "fieldA", "fieldC", "fmt", "csz")

    def __init__(self, no, off, field4, w, h, fieldA, fieldC, fmt, csz):
        self.no = no
        self.off = off
        self.field4 = field4
        self.w = w
        self.h = h
        self.fieldA = fieldA
        self.fieldC = fieldC
        self.fmt = fmt
        self.csz = csz

    def __repr__(self):
        return ("Entry(#%d off=%d +4=%d w=%d h=%d +A=%d +C=%d fmt=%d csz=%d)"
                % (self.no, self.off, self.field4, self.w, self.h,
                   self.fieldA, self.fieldC, self.fmt, self.csz))


class Lib(object):
    """PANEL.LIB (LIB\\0) / HEAD.LIB (PIC\\0) 容器。"""

    def __init__(self, path):
        self.path = path
        with open(path, "rb") as fp:
            self.data = fp.read()
        d = self.data
        if len(d) < 15:
            raise ValueError("文件太小: %d 字节" % len(d))
        self.magic = d[:4]
        self.ver = d[4]
        if self.magic == b"LIB\0":
            self.kind = "LIB"
            (self.count, self.tabB_count, self.tabA_count) = struct.unpack_from("<HHH", d, 5)
            self.tabA_off = struct.unpack_from("<I", d, 0xB)[0]
            self.tabB_off = self.tabA_off + self.tabA_count * 8
            self.tabE_off = self.tabB_off + self.tabB_count * 8
        elif self.magic == b"PIC\0":
            self.kind = "PIC"
            self.count = struct.unpack_from("<H", d, 5)[0]
            self.tabB_count = self.tabA_count = 0
            self.tabA_off = self.tabB_off = None
            self.tabE_off = struct.unpack_from("<I", d, 7)[0]
        else:
            raise ValueError("未知容器魔数: %r" % (self.magic,))
        end = self.tabE_off + self.count * ENTRY_SIZE
        if end > len(d):
            raise ValueError("条目表越界: %d > %d" % (end, len(d)))
        self.entries = []
        for i in range(self.count):
            vals = struct.unpack_from(ENTRY_FMT, d, self.tabE_off + i * ENTRY_SIZE)
            self.entries.append(Entry(i, *vals))

    # ---- 表A/表B（LIB 才有）：取图 API FUN_0041c0e0 的索引链 ----
    def raw_entry(self, no):
        return self.entries[no]

    def entry_index_for_group(self, group, offset=0):
        """复刻 FUN_0041c0e0 的索引链：sprite = 表B[表A[group].s0].s0 + offset。

        表A 项 8B (34 条，覆盖表B 下标 [0,73)):  u16 s0 / u16 s1 / u16 count / u16 flags
        表B 项 8B (73 条，覆盖条目号 [0,112)):     u16 s0 / u16 s1 / u16 count / u16 action
        两者都是"闭区间+条数"的区间表，不是简单的组索引。
        """
        d = self.data
        a = struct.unpack_from("<HH", d, self.tabA_off + group * 8)
        b = struct.unpack_from("<HH", d, self.tabB_off + a[0] * 8)
        return (b[0] + offset) & 0xFFFF

    def group_range(self, group):
        """返回 (起始表B下标, 帧数)。"""
        d = self.data
        a = struct.unpack_from("<HH", d, self.tabA_off + group * 8)
        b = struct.unpack_from("<HH", d, self.tabB_off + a[0] * 8)
        return a[0], b[2]

    def describe(self):
        return ("%s %s ver=%d count=%d tabA=%d tabB=%d tabE=%d size=%d"
                % (os.path.basename(self.path), self.kind, self.ver, self.count,
                   self.tabA_count, self.tabB_count, self.tabE_off, len(self.data)))

    # ---- 像素数据 ----
    def entry_bytes(self, ent):
        return self.data[ent.off:ent.off + ent.csz]


# ---------------------------------------------------------------------------
# 游程解码（format 1 / format 2）
#
# 所有函数返回 (pixels, newptr)；pixels 是"值 0 = 透明"的调色板索引序列。
# ---------------------------------------------------------------------------

def decode_row_fmt1(data, p, w):
    """format 1 单行解码（对应 FUN_00424b66 主循环）。

    token:
      0x00..0xBF  字面：1 个像素（0 = 透明）
      0xC0..0xFF  游程：len = b & 0x3F（0..63），后随 1 字节值（0 = 透明游程）
    """
    out = []
    n = 0
    while n < w:
        b = data[p]
        if (b & 0xC0) == 0xC0:
            run = b & 0x3F
            val = data[p + 1]
            p += 2
            if run == 0:            # 实测数据中不出现，按绘制函数语义 = 空操作
                continue
            if n + run > w:
                run = w - n
            if val:
                out.extend([val] * run)
            else:
                out.extend([0] * run)
            n += run
        else:
            p += 1
            out.append(b)
            n += 1
    return out, p


def decode_row_fmt2(data, p, w):
    """format 2 单行解码（对应 FUN_00424c2b 主循环）。

    token:
      0x00..0x7F  字面游程：len = b + 1 字节（1..128 个像素，0 = 透明像素）
      0x80       空操作（消费 1 字节不产生像素；实测数据中 0 次出现）
      0x81..0xFF  单色游程：len = 0x101 - b（128..2），后随 1 字节值
    """
    out = []
    n = 0
    while n < w:
        b = data[p]
        if b < 0x80:
            cnt = b + 1
            p += 1
            if n + cnt > w:
                cnt = w - n
            out.extend(data[p:p + cnt])
            p += cnt
            n += cnt
        elif b == 0x80:
            p += 1                  # 绘制函数不产出像素（见报告 §5.2 注）
        else:
            run = 0x101 - b
            val = data[p + 1]
            p += 2
            if n + run > w:
                run = w - n
            out.extend([val] * run)
            n += run
    return out, p


DECODERS = {1: decode_row_fmt1, 2: decode_row_fmt2}

# 行跳过/扫描函数（原版 FUN_00420a70 / FUN_0041f940）：只求"下一行起点"，
# 与解码函数逐像素等价，用于验证"行边界闭合"。0x80 例外见报告。
def skip_row_fmt1(data, p, w):
    n = 0
    while n < w:
        b = data[p]
        if (b & 0xC0) == 0xC0:
            n += b & 0x3F
            p += 2
        else:
            n += 1
            p += 1
    return p


def skip_row_fmt2(data, p, w):
    n = 0
    while n < w:
        b = data[p]
        if b < 0x81:
            if b < 0x80:
                n += b + 1
                p += b + 2
            else:                    # 0x80: 扫描函数计 1 像素（与绘制函数不一致）
                n += 1
                p += 1
        else:
            n += 0x101 - b
            p += 2
    return p


SKIPPERS = {1: skip_row_fmt1, 2: skip_row_fmt2}


# ---------------------------------------------------------------------------
# 整图解码
# ---------------------------------------------------------------------------

class DecodeError(Exception):
    pass


def decode_image(lib, no, strict=True):
    """解码第 no 号条目，返回 (w, h, fmt, pixels_raw, consumed_bytes)

    pixels_raw: h 行 × w 列的调色板索引，值为 0 的像素 = 透明键。

    行编码宽度取条目 +4（实测在所有条目中 == w）。原版 FUN_00420AA0 / FUN_0041FA20
    在 +4 != w 时按 +4 解码整行、只取前 w 个像素；本函数同样按 +4 解码后再截取。
    """
    ent = lib.entries[no]
    data = lib.entry_bytes(ent)
    w, h, fmt = ent.w, ent.h, ent.fmt
    row_w = ent.field4 if ent.field4 else w
    if fmt == 0:
        need = row_w * h
        if len(data) < need:
            raise DecodeError("entry #%d: fmt0 数据不足 %d < %d" % (no, len(data), need))
        rows = []
        for y in range(h):
            row = list(data[y * row_w:(y + 1) * row_w])
            rows.append((row + [0] * w)[:w])
        return w, h, fmt, rows, need

    if fmt not in DECODERS:
        raise DecodeError("entry #%d: 未知格式 %d" % (no, fmt))

    dec = DECODERS[fmt]
    rows = []
    p = 0
    for y in range(h):
        row, p = dec(data, p, row_w)
        rows.append((row + [0] * w)[:w])
    if strict and p != len(data):
        raise DecodeError("entry #%d: 解码消费 %d 字节 != csz %d"
                          % (no, p, len(data)))
    return w, h, fmt, rows, p


def verify_entry(lib, ent):
    """只用"扫描函数"验证条目：h 行 × 行编码宽度(+4) 必须恰好消费 csz 字节。"""
    row_w = ent.field4 if ent.field4 else ent.w
    if ent.fmt == 0:
        return row_w * ent.h == ent.csz, row_w * ent.h
    skip = SKIPPERS.get(ent.fmt)
    if skip is None:
        return False, -1
    data = lib.entry_bytes(ent)
    p = 0
    try:
        for _ in range(ent.h):
            p = skip(data, p, row_w)
    except IndexError:
        return False, -1
    return p == ent.csz, p


# ---------------------------------------------------------------------------
# 调色板
# ---------------------------------------------------------------------------

def load_palette(path):
    with open(path, "rb") as fp:
        d = fp.read()
    if len(d) < 768:
        raise ValueError("调色板文件不足 768 字节: %d" % len(d))
    return [tuple(d[i * 3:i * 3 + 3]) for i in range(256)]


def find_palette(lib_path):
    d = os.path.dirname(os.path.abspath(lib_path))
    for name in ("DEFAULT.PAL", "default.pal"):
        p = os.path.join(d, name)
        if os.path.exists(p):
            return p
    return None


# ---------------------------------------------------------------------------
# 图像合成 + 输出
# ---------------------------------------------------------------------------

def compose_rgb(rows, palette, bg=None):
    """把索引图变成 top-down 的 RGB 行列表。

    bg=None → 透明像素按调色板 [0] 输出（"原样"）。
    bg=(r,g,b) → 透明像素合成到该背景色（便于目视检查透明区域）。
    """
    rgb = []
    for row in rows:
        line = bytearray(len(row) * 3)
        o = 0
        for v in row:
            if v == 0 and bg is not None:
                r, g, b = bg
            else:
                r, g, b = palette[v & 0xFF]
            line[o] = r
            line[o + 1] = g
            line[o + 2] = b
            o += 3
        rgb.append(bytes(line))
    return rgb


def write_bmp24(path, w, h, rgb_rows):
    """24bpp BI_RGB BMP（自底向上，行按 4 字节对齐）。"""
    row_size = (w * 3 + 3) & ~3
    pad = b"\0" * (row_size - w * 3)
    pixel_bytes = bytearray()
    for y in range(h - 1, -1, -1):
        pixel_bytes += rgb_rows[y]
        pixel_bytes += pad
    info_size = 40
    off_bits = 14 + info_size
    file_size = off_bits + len(pixel_bytes)
    hdr = struct.pack("<2sIHHI", b"BM", file_size, 0, 0, off_bits)
    info = struct.pack("<IiiHHIIiiII", info_size, w, h, 1, 24, 0,
                       len(pixel_bytes), 2835, 2835, 0, 0)
    with open(path, "wb") as fp:
        fp.write(hdr)
        fp.write(info)
        fp.write(bytes(pixel_bytes))


def write_ppm(path, w, h, rgb_rows):
    with open(path, "wb") as fp:
        fp.write(b"P6\n%d %d\n255\n" % (w, h))
        for line in rgb_rows:
            fp.write(line)


def write_png24(path, w, h, rgb_rows):
    """纯标准库写 24bpp PNG（filter 0）。"""
    raw = bytearray()
    for line in rgb_rows:
        raw.append(0)
        raw += line

    def chunk(tag, payload):
        c = struct.pack(">I", len(payload)) + tag + payload
        c += struct.pack(">I", zlib.crc32(tag + payload) & 0xFFFFFFFF)
        return c

    ihdr = struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0)
    with open(path, "wb") as fp:
        fp.write(b"\x89PNG\r\n\x1a\n")
        fp.write(chunk(b"IHDR", ihdr))
        fp.write(chunk(b"IDAT", zlib.compress(bytes(raw), 9)))
        fp.write(chunk(b"IEND", b""))


WRITERS = {".bmp": write_bmp24, ".png": write_png24, ".ppm": write_ppm}


def save_image(out_path, w, h, rgb_rows):
    ext = os.path.splitext(out_path)[1].lower()
    writer = WRITERS.get(ext)
    if writer is None:
        raise ValueError("不支持的输出扩展名 %r（支持 .bmp/.png/.ppm）" % ext)
    writer(out_path, w, h, rgb_rows)


# ---------------------------------------------------------------------------
# 统计（目视合理性辅助）
# ---------------------------------------------------------------------------

def image_stats(rows, w, h):
    """返回像素统计 dict：唯一值数、最常见值占比、水平/垂直相邻相同率、透明占比。"""
    flat = [v for row in rows for v in row]
    total = len(flat)
    hist = {}
    for v in flat:
        hist[v] = hist.get(v, 0) + 1
    top = sorted(hist.items(), key=lambda kv: -kv[1])[:5]
    h_eq = h_tot = 0
    for row in rows:
        for x in range(1, w):
            h_tot += 1
            if row[x] == row[x - 1]:
                h_eq += 1
    v_eq = v_tot = 0
    for y in range(1, h):
        for x in range(w):
            v_tot += 1
            if rows[y][x] == rows[y - 1][x]:
                v_eq += 1
    zero = hist.get(0, 0)
    return {
        "pixels": total,
        "unique": len(hist),
        "top": top,
        "top_share": (top[0][1] / total) if top else 0.0,
        "h_same": (h_eq / h_tot) if h_tot else 0.0,
        "v_same": (v_eq / v_tot) if v_tot else 0.0,
        "zero_share": zero / total if total else 0.0,
    }


# ---------------------------------------------------------------------------
# token 流调试
# ---------------------------------------------------------------------------

def dump_row_tokens(lib, no, y):
    ent = lib.entries[no]
    data = lib.entry_bytes(ent)
    if ent.fmt == 0:
        print("fmt0 无 token, 行 %d = %d 原始字节" % (y, ent.w))
        return
    p = 0
    for r in range(y):
        p = SKIPPERS[ent.fmt](data, p, ent.w)
    toks = []
    if ent.fmt == 1:
        n = 0
        while n < ent.w:
            b = data[p]
            if (b & 0xC0) == 0xC0:
                toks.append(("run", b & 0x3F, data[p + 1]))
                n += b & 0x3F
                p += 2
            else:
                toks.append(("lit", b))
                n += 1
                p += 1
    else:
        n = 0
        while n < ent.w:
            b = data[p]
            if b < 0x80:
                toks.append(("lits", b + 1, list(data[p + 1:p + 1 + b + 1])))
                n += b + 1
                p += b + 2
            elif b == 0x80:
                toks.append(("noop",))
                p += 1
            else:
                toks.append(("run", 0x101 - b, data[p + 1]))
                n += 0x101 - b
                p += 2
    print("entry #%d fmt=%d row %d tokens (%d):" % (no, ent.fmt, y, len(toks)))
    print(toks)


# ---------------------------------------------------------------------------
# CLI
# ---------------------------------------------------------------------------

def usage(msg=None):
    if msg:
        sys.stderr.write("错误: %s\n\n" % msg)
    sys.stderr.write(__doc__)
    return 2


def cmd_list(lib_path):
    lib = Lib(lib_path)
    print(lib.describe())
    print("%-5s %-10s %-5s %-5s %-5s %-5s %-5s %-6s %s"
          % ("#", "off", "+4", "w", "h", "+A", "+C", "fmt", "csz"))
    for e in lib.entries:
        print("%-5d %-10d %-5d %-5d %-5d %-5d %-5d %-6d %d"
              % (e.no, e.off, e.field4, e.w, e.h, e.fieldA, e.fieldC,
                 e.fmt, e.csz))
    return 0


def cmd_verify(lib_path):
    lib = Lib(lib_path)
    print(lib.describe())
    bad = []
    for e in lib.entries:
        ok, used = verify_entry(lib, e)
        if not ok:
            bad.append((e, used))
    print("条目 %d 个；行扫描闭合(csz 完全用尽) %d 个；不闭合 %d 个"
          % (lib.count, lib.count - len(bad), len(bad)))
    for e, used in bad[:20]:
        print("  FAIL %r used=%d" % (e, used))
    return 0 if not bad else 1


def cmd_groups(lib_path):
    """打印 组号(表A下标) → 表B下标 → sprite 编号范围 的映射（复刻 FUN_0041c0e0）。"""
    lib = Lib(lib_path)
    if lib.kind != "LIB":
        print("%s: %s 容器没有 表A/表B，组映射不适用" % (lib.describe(), lib.kind))
        return 0
    d = lib.data
    print(lib.describe())
    print("表A 项 8B: u16 s0 / u16 s1 / u16 count / u16 flags（覆盖表B 下标 [0,%d)）"
          % lib.tabB_count)
    print("表B 项 8B: u16 s0 / u16 s1 / u16 count / u16 action（覆盖条目号 [0,%d)）"
          % lib.count)
    print("%-6s %-12s %-16s %-4s %-6s %-5s %-5s"
          % ("group", "表B下标", "sprite 范围", "n", "action", "flags", "取图"))
    for g in range(lib.tabA_count):
        s0, s1, cnt, flags = struct.unpack_from("<HHHH", d, lib.tabA_off + g * 8)
        b0, b1, bc, baction = struct.unpack_from("<HHHH", d, lib.tabB_off + s0 * 8)
        sample = lib.entry_index_for_group(g, 0)
        ent = lib.entries[sample]
        print("0x%02X   [%d..%d]      sprite[%d..%d]      %-4d %-6d %-5d #%d %dx%d fmt%d"
              % (g, s0, s1, b0, b1, bc, baction, flags, sample,
                 ent.w, ent.h, ent.fmt))
    return 0


def main(argv):
    if len(argv) < 2:
        return usage()
    if argv[1] in ("-h", "--help"):
        sys.stdout.write(__doc__)
        return 0
    if argv[1] == "--list":
        if len(argv) < 3:
            return usage("--list 需要 LIB 路径")
        return cmd_list(argv[2])
    if argv[1] == "--verify":
        if len(argv) < 3:
            return usage("--verify 需要 LIB 路径")
        return cmd_verify(argv[2])
    if argv[1] == "--groups":
        if len(argv) < 3:
            return usage("--groups 需要 LIB 路径")
        return cmd_groups(argv[2])

    if len(argv) < 4:
        return usage("需要 <LIB文件> <entryNo> <out>")
    lib_path = argv[1]
    try:
        no = int(argv[2], 0)
    except ValueError:
        return usage("entryNo 必须是整数，收到 %r" % argv[2])
    out_path = argv[3]

    pal_path = None
    bg = None
    dump_tokens = None
    i = 4
    while i < len(argv):
        a = argv[i]
        if a == "--pal":
            i += 1
            pal_path = argv[i]
        elif a == "--bg":
            i += 1
            bg = tuple(int(argv[i][j:j + 2], 16) for j in (0, 2, 4))
        elif a == "--dump-tokens":
            i += 1
            dump_tokens = int(argv[i])
        else:
            return usage("未知参数 %r" % a)
        i += 1

    lib = Lib(lib_path)
    if not (0 <= no < lib.count):
        return usage("entryNo 越界 0..%d" % (lib.count - 1))
    if pal_path is None:
        pal_path = find_palette(lib_path)
    palette = load_palette(pal_path) if pal_path else [(i, i, i) for i in range(256)]

    if dump_tokens is not None:
        dump_row_tokens(lib, no, dump_tokens)

    w, h, fmt, rows, used = decode_image(lib, no)
    rgb = compose_rgb(rows, palette, bg)
    save_image(out_path, w, h, rgb)
    st = image_stats(rows, w, h)
    print("%s -> %s" % (lib.describe(), out_path))
    print("entry #%d: %dx%d fmt=%d csz=%d 解码消费=%d"
          % (no, w, h, fmt, lib.entries[no].csz, used))
    print("唯一值=%d 最常见值占比=%.1f%% 水平相邻相同=%.1f%% 垂直相邻相同=%.1f%% "
          "透明占比=%.1f%% top5=%r"
          % (st["unique"], st["top_share"] * 100, st["h_same"] * 100,
             st["v_same"] * 100, st["zero_share"] * 100, st["top"]))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
