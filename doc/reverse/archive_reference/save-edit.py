# -*- coding: utf-8 -*-
"""save-edit.py —— 水浒传存档编辑器（可写版，基于 v3.1 已定案结构）

已定案字段（全部有实测依据）：
  全局：关卡 u16 @21、金钱 u32 @27、单位槽位数 u16 @35（=100）
  记录流：起点 537，每条 275-290 B；名字在记录 +0x14；绰号紧随（间隔 <20）
  角色：X u16 = 记录 +0x06、Y u16 = 记录 +0x08
        （依据 v2.9 移动差分：武龙 Y 10→11、史进 X 13→12，两独立实验一致）

用法：
  python save-edit.py list   <存档>
  python save-edit.py money  <存档> <数值>
  python save-edit.py xy     <存档> <角色名> <X> <Y>
  python save-edit.py level  <存档> <关卡号>
"""
import os
import struct
import sys

REC_START = 537
NAME_REL = 0x14
X_REL = 0x06
Y_REL = 0x08


def u16(b, o):
    return struct.unpack_from('<H', b, o)[0]


def scan_records(b):
    """返回 [{'start','name','aliases'}]（绰号合并规则）"""
    raw = []
    i, n = REC_START, len(b)
    while i < n - 3:
        j = i
        while j < n - 1 and 0x81 <= b[j] <= 0xFE and 0x40 <= b[j + 1] <= 0xFE and j - i <= 16:
            j += 2
        if j > i and j < n and b[j] == 0 and (j - i) >= 4:
            try:
                nm = b[i:j].decode('cp950')
            except Exception:
                nm = None
            if nm and all('\u4e00' <= ch <= '\u9fff' for ch in nm):
                st = i - NAME_REL
                if st >= REC_START:
                    raw.append({'start': st, 'name': nm})
                i = j + 1
                continue
        i += 1
    out = []
    for r in raw:
        if out and r['start'] - out[-1]['start'] < 20:
            out[-1]['aliases'].append(r['name'])
            continue
        r['aliases'] = []
        out.append(r)
    return out


def load(path):
    return bytearray(open(path, 'rb').read())


def save(path, buf):
    if os.path.exists(path):
        import shutil
        shutil.copy2(path, path + '.bak')
    open(path, 'wb').write(bytes(buf))


def cmd_list(path):
    b = load(path)
    print("文件 %s  %d B" % (os.path.basename(path), len(b)))
    print("关卡=%d  金钱=%d  槽位=%d" % (u16(b, 21), struct.unpack_from('<I', b, 27)[0], u16(b, 35)))
    recs = scan_records(b)
    print("记录 %d 条：" % len(recs))
    for k, r in enumerate(recs):
        nm = r['name'] + ('(' + '/'.join(r['aliases']) + ')' if r['aliases'] else '')
        print("  [%02d] %-6d %-16s X=%-3d Y=%-3d" % (
            k, r['start'], nm, u16(b, r['start'] + X_REL), u16(b, r['start'] + Y_REL)))


def cmd_money(path, val):
    b = load(path)
    old = struct.unpack_from('<I', b, 27)[0]
    struct.pack_into('<I', b, 27, val & 0xFFFFFFFF)
    save(path, b)
    print("金钱 %d -> %d  (%s)" % (old, val, os.path.basename(path)))


def cmd_level(path, val):
    b = load(path)
    old = u16(b, 21)
    struct.pack_into('<H', b, 21, val & 0xFFFF)
    save(path, b)
    print("关卡 %d -> %d  (%s)" % (old, val, os.path.basename(path)))


def cmd_xy(path, name, x, y):
    b = load(path)
    hit = [r for r in scan_records(b) if r['name'] == name]
    if not hit:
        print("找不到角色 %s" % name)
        return 1
    r = hit[0]
    ox, oy = r['start'] + X_REL, r['start'] + Y_REL
    print("%s @%d  (%d,%d) -> (%d,%d)" % (name, r['start'], u16(b, ox), u16(b, oy), x, y))
    struct.pack_into('<H', b, ox, x & 0xFFFF)
    struct.pack_into('<H', b, oy, y & 0xFFFF)
    save(path, b)
    return 0


def main():
    if len(sys.argv) < 3:
        print(__doc__)
        return 1
    op, path = sys.argv[1], sys.argv[2]
    if op == 'list':
        cmd_list(path); return 0
    if op == 'money':
        cmd_money(path, int(sys.argv[3])); return 0
    if op == 'level':
        cmd_level(path, int(sys.argv[3])); return 0
    if op == 'xy':
        return cmd_xy(path, sys.argv[3], int(sys.argv[4]), int(sys.argv[5]))
    print(__doc__)
    return 1


if __name__ == '__main__':
    sys.exit(main())
