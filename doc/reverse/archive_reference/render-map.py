import struct, os, sys
import numpy as np
from PIL import Image

GAME = os.path.join(os.path.expanduser('~'), r"Documents\Repository\REA\WorkingDir\ShuiHu\ShuiHu")
DATA = os.path.join(GAME, "Data")

def load_grp(name):
    b = open(os.path.join(DATA, name), "rb").read()
    assert b[:3] == b"GRP", name
    count = struct.unpack_from("<H", b, 5)[0]
    table = struct.unpack_from("<I", b, 7)[0]
    ents = []
    for i in range(count):
        o = table + i * 20
        off = struct.unpack_from("<I", b, o + 0)[0]
        w   = struct.unpack_from("<H", b, o + 6)[0]
        h   = struct.unpack_from("<H", b, o + 8)[0]
        ax  = struct.unpack_from("<h", b, o + 10)[0]
        ay  = struct.unpack_from("<h", b, o + 12)[0]
        fl  = b[o + 14]
        ln  = struct.unpack_from("<I", b, o + 16)[0]
        ents.append((off, w, h, ax, ay, fl, ln))
    return b, ents

def decode(b, e):
    off, w, h, ax, ay, flag, ln = e
    if w == 0 or h == 0: return None
    px = np.zeros((h, w), np.uint8)
    if flag == 0:
        if ln != w * h: return None
        px[:] = np.frombuffer(b[off:off + w * h], np.uint8).reshape(h, w)
        return px
    p = off
    for y in range(h):
        x = 0
        row = px[y]
        while x < w:
            tag = b[p]
            if flag == 1:
                if (tag & 0xC0) == 0xC0:
                    n = tag & 0x3F; v = b[p + 1]; p += 2
                else:
                    n = 1; v = tag; p += 1
                row[x:x + min(n, w - x)] = v
                x += n
            else:
                if tag < 0x80:
                    n = tag + 1
                    vals = np.frombuffer(b[p + 1:p + 1 + n], np.uint8)
                    row[x:x + min(n, w - x)] = vals[:min(n, w - x)]
                    p += n + 1; x += n
                elif tag == 0x80:
                    row[x] = 0x80; x += 1; p += 1
                else:
                    n = 0x101 - tag; v = b[p + 1]
                    row[x:x + min(n, w - x)] = v
                    x += n; p += 2
    return px

def load_map(path):
    b = open(path, "rb").read()
    assert b[:3] == b"MAP"
    w, h = struct.unpack_from("<HH", b, 5)
    off = 9; cells = []; layers = []
    for i in range(w * h):
        rec = b[off:off + 5]; off += 5
        cells.append(struct.unpack_from("<H", rec, 0)[0])
        while rec[2] & 2:
            rec = b[off:off + 5]; off += 5
            layers.append((i, struct.unpack_from("<H", rec, 0)[0]))
    return w, h, cells, layers

pal = np.zeros((256, 3), np.uint8)
pb = open(os.path.join(DATA, "DEFAULT.PAL"), "rb").read()
pal[:] = np.frombuffer(pb[:768], np.uint8).reshape(256, 3)

gb, gent = load_grp("GROUND.GRP")
ub, uent = load_grp("UPPER.GRP")
print("GROUND.GRP count=%d  UPPER.GRP count=%d" % (len(gent), len(uent)))

# 解码缓存
cache = {}
def get_tile(ents, b, idx, tag):
    key = (tag, idx)
    if key in cache: return cache[key]
    if idx < 0 or idx >= len(ents):
        cache[key] = None; return None
    px = decode(b, ents[idx])
    cache[key] = px
    return px

w, h, cells, layers = load_map(os.path.join(GAME, "Map", "N03.MAP"))
print("MAP", w, "x", h, "cells", len(cells), "layers", len(layers))

TILE_W, TILE_H = 90, 46
HX, HY = TILE_W // 2, TILE_H // 2
W = (w + h) * HX
H = (w + h) * HY + TILE_H
print("canvas", W, "x", H)

def draw(canvas, px, sx, sy):
    th, tw = px.shape
    x0 = sx + HX - tw // 2
    y0 = sy + HY - th // 2
    if x0 < 0 or y0 < 0 or x0 + tw > canvas.shape[1] or y0 + th > canvas.shape[0]:
        return
    mask = px != 0
    if not mask.any(): return
    rgb = pal[px]
    reg = canvas[y0:y0 + th, x0:x0 + tw]
    reg[mask] = rgb[mask]

canvas = np.zeros((H, W, 3), np.uint8)
laymap = {}
for cell, t in layers:
    laymap.setdefault(cell, []).append(t)

base = int(sys.argv[1]) if len(sys.argv) > 1 else 1
for y in range(h):
    for x in range(w):
        i = y * w + x
        sx = (x - y) * HX + (h - 1) * HX
        sy = (x + y) * HY
        t = cells[i]
        if t != 0:
            px = get_tile(gent, gb, t - base if base == 1 else t, "g")
            if px is not None: draw(canvas, px, sx, sy)
        for lt in laymap.get(i, []):
            if lt != 0:
                px = get_tile(uent, ub, lt - base if base == 1 else lt, "u")
                if px is not None: draw(canvas, px, sx, sy)

out = os.path.join(os.path.expanduser('~'), r"Documents\Repository\REA\WorkingDir\ShuiHu\ShuiHu-Re\out\render-N03-base%d.png") % base
Image.fromarray(canvas).save(out)
print("saved", out)
# 统计透明/黑像素比例
nz = np.count_nonzero(canvas.any(axis=2))
print("nonzero pixel ratio: %.3f" % (nz / (W * H)))
