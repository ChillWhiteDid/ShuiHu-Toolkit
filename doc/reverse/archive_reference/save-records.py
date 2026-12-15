# -*- coding: utf-8 -*-
"""save-records.py —— 存档记录切分（名字定位法，依据 v2.9 §4.79）

方法：
  单位区 = u16 计数 + 5B×计数 索引表（偏移 37 起）+ 记录流（偏移 537 起）
  每条记录内含 Big5 名字串，名字固定在记录 +0x14 处 → 记录起点 = 名字偏移 − 0x14
  无名记录（首条等）用相邻边界反推

用法：
  python save-records.py [--dir 目录] [--all]
"""
import glob
import os
import struct
import sys

DEFAULT_DIRS = [
    os.path.join(os.path.expanduser('~'), r"Documents\Repository\REA\WorkingDir\ShuiHu\ShuiHu\Save"),
    os.path.join(os.path.expanduser('~'), r"Documents\Repository\REA\WorkingDir\ShuiHu\shuihu-edit\bin\test\vm"),
]
REC_START = 537
NAME_REL = 0x14
BASE_REL = 537


def u16(b, o):
    return struct.unpack_from('<H', b, o)[0]


def scan_names(b):
    """扫 Big5 名字串（2-8 个双字节 + 0x00），返回 [(名字偏移, 解码名)]"""
    out = []
    i = REC_START
    n = len(b)
    while i < n - 3:
        ok = True
        j = i
        while j < n - 1 and 0x81 <= b[j] <= 0xFE and 0x40 <= b[j + 1] <= 0xFE:
            j += 2
            if j - i > 16:
                ok = False
                break
        if ok and j > i and j < n and b[j] == 0 and (j - i) >= 4:
            try:
                nm = b[i:j].decode('cp950')
            except Exception:
                i += 1
                continue
            if all('\u4e00' <= ch <= '\u9fff' for ch in nm) and len(nm) >= 2:
                out.append((i, nm))
                i = j + 1
                continue
        i += 1
    return out


def parse(path):
    b = open(path, 'rb').read()
    r = {'file': os.path.basename(path), 'size': len(b)}
    if len(b) < 40:
        return None
    r['level'] = u16(b, 21)
    r['money'] = struct.unpack_from('<I', b, 27)[0]
    r['count'] = u16(b, 35)
    r['used'] = sum(1 for i in range(r['count']) if b[37 + i * 5 + 4] == 0) if 37 + r['count'] * 5 <= len(b) else -1
    recs = []
    for off, nm in scan_names(b):
        start = off - NAME_REL
        if start < REC_START:
            continue
        base = u16(b, start) if start + 2 <= len(b) else -1
        recs.append({'start': start, 'name': nm, 'name_off': off, 'base0': base})
    # 合并同一起点（不同名字可能共用记录，取第一个）
    seen = {}
    for rec in recs:
        seen.setdefault(rec['start'], rec)
    starts = sorted(seen)
    # 关键规则（v3.1）：间隔 < 20 的是「绰号」，并入上一条而非新记录
    merged = []
    for s in starts:
        rec = dict(seen[s])
        if merged and (s - merged[-1]['start']) < 20:
            merged[-1].setdefault('aliases', []).append(rec['name'])
            continue
        rec.setdefault('aliases', [])
        merged.append(rec)
    ms = [x['start'] for x in merged]
    r['records'] = merged
    lens = []
    for k in range(len(ms) - 1):
        lens.append(ms[k + 1] - ms[k])
    r['lengths'] = lens
    r['first_len'] = ms[0] - REC_START if ms else None
    return r


def main():
    dirs = DEFAULT_DIRS
    if '--dir' in sys.argv:
        dirs = [sys.argv[sys.argv.index('--dir') + 1]]
    files = []
    for d in dirs:
        files += sorted(f for f in glob.glob(os.path.join(d, 'save?.sav')))
    print("扫描 %d 个存档\n" % len(files))
    print("%-11s %7s %5s %5s %5s %-28s %s" % ('文件', '大小', '关卡', '槽位', '有效', '首条/记录长度', '名字'))
    ok = 0
    for f in files:
        r = parse(f)
        if not r:
            continue
        names = [(x['name'] + ('(' + '/'.join(x['aliases']) + ')' if x['aliases'] else ''))
                 for x in r['records']]
        lens = r['lengths']
        lens_s = ','.join(str(x) for x in lens[:6]) + ('…' if len(lens) > 6 else '')
        print("%-11s %7d %5d %5d %5d %-28s %s" % (
            r['file'], r['size'], r['level'], r['count'], r['used'],
            '首%d/ %s' % (r['first_len'] or 0, lens_s), '/'.join(names[:5])))
        if lens and all(20 <= x <= 600 for x in lens):
            ok += 1
    print("\n记录长度全部落在 20..600 的存档: %d / %d" % (ok, len(files)))


if __name__ == '__main__':
    main()
