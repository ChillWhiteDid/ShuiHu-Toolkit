# -*- coding: utf-8 -*-
"""save-parse.py —— 水浒传存档解析器（结构依据 REA 反编译实证，v1.97）

结构（§4.57.1）：
  ① 14 B 全局头                      FUN_004011F0  write(this, 0x0E)
  ② 单位区                           FUN_00401770
       u16 计数 + 5 B×计数 索引表 [+0 对象引用, +4 1 B 标志] + 逐单位 vtable+0x64
  ③ 单位表                           FUN_0040CCF0
       A 26 B 头 (FUN_00409810)
       B u16 + 链表项(2 B + 自序列化) (FUN_0040CA00)
       C u16 + 数组项(2 B + 自序列化) (FUN_0040CB20)
  ④ 脚本管理器                       FUN_00410F40

本工具确定性地解析 ① ②，并用 §4.27/§4.34 标定的「体力锚点」定位单位记录，
交叉验证「单位区计数 == 锚点数量」，从而复核结构。

用法: python save-parse.py [--dir 目录] [--all]
"""
import glob
import os
import struct
import sys

SAVEDIR = os.path.join(os.path.expanduser('~'), r"Documents\Repository\REA\WorkingDir\ShuiHu\ShuiHu\Save")

# 单位记录中相对锚点的字段（§4.28/§4.29/§4.30 标定值）
REL = {
    '类型id': -28, '等级': -4,
    '体力': 0, '体力上限': 2, '气力': 4, '气力上限': 6,
    '攻击': 8, '防御': 10, '命中': 12, '敏捷': 14, '必杀': 16,
    '移动力上限': 74, '剩余移动力': 76,
}


def u16(b, o):
    return struct.unpack_from('<H', b, o)[0]


def u32(b, o):
    return struct.unpack_from('<I', b, o)[0]


def find_anchors(b):
    """扫「体力,体力,气力,气力」四连：h0==h1、h2==h3，值域 1..999。"""
    out = []
    for o in range(0, len(b) - 8, 2):
        h0, h1, h2, h3 = struct.unpack_from('<HHHH', b, o)
        if h0 == h1 and h2 == h3 and 1 <= h0 <= 999 and 0 <= h2 <= 999:
            out.append(o)
    return out


def parse(path):
    b = open(path, 'rb').read()
    r = {'file': os.path.basename(path), 'size': len(b)}
    # 文件头 21 B（FUN_004023B0）→ ① 14 B 全局头（FUN_004011F0）
    r['hdr21'] = b[0:21]
    r['hdr14'] = b[21:35]
    r['hdr_u16'] = list(struct.unpack_from('<7H', b, 21))
    # ② 单位区
    o = 35
    n = u16(b, o)
    r['unit_count'] = n
    r['table_off'] = o + 2
    entries = []
    ok = True
    for i in range(n):
        p = o + 2 + i * 5
        if p + 5 > len(b):
            ok = False
            break
        ref = u32(b, p)
        flag = b[p + 4]
        entries.append((ref, flag))
    r['table_ok'] = ok
    r['table_first'] = entries[:4]
    r['flag_values'] = sorted(set(f for _, f in entries)) if entries else []
    # 交叉验证：锚点
    an = find_anchors(b)
    r['anchor_count'] = len(an)
    r['anchors'] = an[:6]
    r['first_units'] = []
    for a in an[:4]:
        if a - 32 < 0:
            continue
        f = {}
        for k, rel in REL.items():
            p = a + rel
            if 0 <= p <= len(b) - 2:
                f[k] = struct.unpack_from('<h', b, p)[0]
        if '体力' in f:
            r['first_units'].append(f)
    return r


def main():
    d = SAVEDIR
    if '--dir' in sys.argv:
        d = sys.argv[sys.argv.index('--dir') + 1]
    files = sorted(glob.glob(os.path.join(d, '*.sav')))
    files = [f for f in files if os.path.basename(f).startswith('save') and 'bk' not in f]
    print("存档目录: %s  找到 %d 个" % (d, len(files)))
    print("=" * 78)
    total_ok = 0
    for f in files:
        r = parse(f)
        match = '✔' if r['unit_count'] == r['anchor_count'] else '✘'
        if match == '✔':
            total_ok += 1
        print("%-10s %6d B | 计数=%-3d 锚点=%-3d %s | 标志值=%s"
              % (r['file'], r['size'], r['unit_count'], r['anchor_count'], match, r['flag_values']))
        print("           21B头: %s" % ' '.join('%02X' % c for c in r['hdr21']))
        print("           14B头: %s" % ' '.join('%02X' % c for c in r['hdr14']))
        print("           索引表前 4 项: %s" % (r['table_first'],))
        if r['first_units']:
            u = r['first_units'][0]
            print("           单位[0]: 类型id=%s 等级=%s 体力=%s/%s 气力=%s/%s 攻=%s 防=%s 命=%s 敏=%s 必杀=%s 移动=%s/%s"
                  % (u.get('类型id'), u.get('等级'), u.get('体力'), u.get('体力上限'),
                     u.get('气力'), u.get('气力上限'), u.get('攻击'), u.get('防御'),
                     u.get('命中'), u.get('敏捷'), u.get('必杀'),
                     u.get('剩余移动力'), u.get('移动力上限')))
    print("=" * 78)
    print("单位区计数 == 锚点数量 : %d / %d 文件通过" % (total_ok, len(files)))
    print("\n说明：锚点由「体力,体力,气力,气力」四连扫描得到（§4.27 标定），")
    print("      与序列化层写出的 u16 计数比对，即为 §4.57.1 结构的数据侧复核。")


if __name__ == '__main__':
    main()
