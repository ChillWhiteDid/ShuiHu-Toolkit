# -*- coding: utf-8 -*-
"""HUMAN.HUM 字段映射的数据侧验证（配合 REA 反编译 FUN_00408540）。

公式（来自 0x408540 伪代码）：
    unit+0x42 最大体力 = ftol(rec+5  * (rec+3 /100)^lv) + Σ装备 GOODS+0x6E
    unit+0x46 最大气力 = ftol(rec+7  * (rec+4 /100)^lv) + Σ装备 GOODS+0x70
    unit+0x48 攻击     = ftol(rec+0xA* (rec+0xC/100)^lv) + unit+0x5A + Σ槽缓存atk + ΣGOODS+0x5C
    unit+0x4A 防御     = ftol(rec+0xD* (rec+0xF/100)^lv) + unit+0x5C + Σ槽缓存def + ΣGOODS+0x60
    unit+0x4C 命中     = ftol(rec+0x10*(rec+0x12/100)^lv) + unit+0x5E + ΣGOODS+0x64
    unit+0x4E 敏捷     = ftol(rec+0x13*(rec+0x15/100)^lv) + unit+0x60 + ΣGOODS+0x68??? 见下
    unit+0x50 必殺     = ftol(rec+0x16*(rec+0x18/100)^lv) + unit+0x62 + ΣGOODS+0x64
    unit+0x8A 移动     = rec+9 + unit+0x64 + ΣGOODS+0x68
"""

import struct
import sys

ROOT = os.path.join(os.path.expanduser('~'), r"Documents\Repository\REA\WorkingDir\ShuiHu\ShuiHu")
HUMAN = ROOT + r"\Data\HUMAN.HUM"
GOODS = ROOT + r"\Data\GOODS.DAB"
SAVES = [
    os.path.join(os.path.expanduser('~'), r"Documents\Repository\REA\WorkingDir\ShuiHu\ShuiHu-Re\out\probe_stats.sav"),
    os.path.join(os.path.expanduser('~'), r"Documents\Repository\REA\WorkingDir\ShuiHu\ShuiHu\Save\save0.sav"),
    os.path.join(os.path.expanduser('~'), r"Documents\Repository\REA\WorkingDir\ShuiHu\ShuiHu\Save\save3.sav"),
    os.path.join(os.path.expanduser('~'), r"Documents\Repository\REA\WorkingDir\ShuiHu\ShuiHu\Save\save6.sav"),
]


def u16(b, o):
    return struct.unpack_from("<H", b, o)[0]


def s16(b, o):
    return struct.unpack_from("<h", b, o)[0]


def load_human():
    b = open(HUMAN, "rb").read()
    assert b[:3] == b"HUM", b[:3]
    count = u16(b, 5)
    reclen = u16(b, 7)
    off = 13
    recs = []
    for _ in range(count):
        rec = b[off:off + reclen]
        n = u16(rec, 45)
        recs.append(rec)
        off += reclen + n * 58
    assert off == len(b), (off, len(b))
    return recs


def load_goods():
    b = open(GOODS, "rb").read()
    recs = {}
    for i in range(200):
        o = 11 + i * 198
        recs[i + 1] = b[o:o + 198]
    return recs


STATS = [
    # name,      base_off, growth_off, unit_off
    ("最大体力", 0x05, 0x03, 0x42),
    ("最大气力", 0x07, 0x04, 0x46),
    ("攻击", 0x0A, 0x0C, 0x48),
    ("防御", 0x0D, 0x0F, 0x4A),
    ("命中", 0x10, 0x12, 0x4C),
    ("敏捷", 0x13, 0x15, 0x4E),
    ("必殺", 0x16, 0x18, 0x50),
]

# 装备对 5 项 combat 的加成（GOODS 偏移）
EQ_COMBAT = {0x4C: 0x5C, 0x4E: 0x60, 0x50: 0x64}
EQ_HP, EQ_MP = 0x6E, 0x70


def calc(rec, level, base_off, growth_off):
    v = float(u16(rec, base_off))
    g = rec[growth_off] / 100.0
    for _ in range(level):
        v *= g
    if v > 510.0:
        v = 510.0
    return int(v)  # __ftol 向零截断


def find_units(path):
    b = open(path, "rb").read()
    out = []
    for a in range(0, len(b) - 0x180):
        if a % 2 == 0:
            pass
        hp_max, mp_max = u16(b, a + 2), u16(b, a + 6)
        if not (30 < hp_max < 600 and 30 < mp_max < 600):
            continue
        cur_hp, cur_mp = u16(b, a), u16(b, a + 4)
        if not (0 < cur_hp <= hp_max and 0 < cur_mp <= mp_max):
            continue
        if hp_max == mp_max:
            continue
        cid = u16(b, a - 28)
        lv = u16(b, a - 4)
        if not (cid <= 71 and 1 <= lv <= 30):
            continue
        stats = [u16(b, a + 8 + 2 * i) for i in range(5)]
        if any(s > 255 for s in stats):
            continue
        out.append((a, cid, lv))
    return b, out


def main():
    recs = load_human()
    goods = load_goods()
    print("HUMAN records:", len(recs))

    for path in SAVES:
        try:
            b, units = find_units(path)
        except FileNotFoundError:
            print("\n[skip]", path)
            continue
        print("\n=== %s  锚点 %d 个 ===" % (path.split("\\")[-1], len(units)))
        shown = 0
        n_ok = n_bad = n_units = 0
        for a, cid, lv in units:
            rec = recs[cid]
            slots = []
            for k in range(7):
                s = a + 102 + 10 * k
                sid = u16(b, s)
                if sid:
                    slots.append((sid, u16(b, s + 2), u16(b, s + 6)))
            # 装备加成
            eq = {}
            for sid, _ca, _cd in slots[:3]:
                g = goods.get(sid)
                if not g:
                    continue
                for off in list(EQ_COMBAT.values()) + [EQ_HP, EQ_MP]:
                    eq[off] = eq.get(off, 0) + s16(g, off)
            bonus = [u16(b, a - 0x40 + 0x5A + 2 * i) for i in range(5)]

            cells = []
            ok_all = True
            for i, (name, bo, go, uo) in enumerate(STATS):
                got = u16(b, a + (uo - 0x40))
                base = calc(rec, lv, bo, go)
                if uo in (0x42, 0x46):
                    add = eq.get(EQ_HP if uo == 0x42 else EQ_MP, 0)
                    exp = min(base + add, 510)
                else:
                    add = bonus[i - 2] + (eq.get(EQ_COMBAT[uo], 0) if uo in EQ_COMBAT else 0)
                    if uo == 0x48:
                        add += sum(c[1] for c in slots[:3])
                    if uo == 0x4A:
                        add += sum(c[2] for c in slots[:3])
                    exp = min(base + add, 255)
                mark = "OK" if exp == got else "!!"
                if exp != got:
                    ok_all = False
                cells.append("%s %d/%d%s" % (name, got, exp, mark))
            n_units += 1
            n_ok += sum(1 for c in cells if c.endswith("OK"))
            n_bad += sum(1 for c in cells if c.endswith("!!"))
            if not ok_all:
                print("  a=0x%04X 职业%2d lv%2d  %s" % (a, cid, lv, "  ".join(cells)))
            shown += 1
        print("  小计: 单位 %d，数值 %d 项，吻合 %d，不符 %d" % (n_units, n_ok + n_bad, n_ok, n_bad))


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()