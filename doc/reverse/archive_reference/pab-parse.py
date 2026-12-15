# -*- coding: utf-8 -*-
"""pab-parse.py —— 水浒传 PAB 剧情脚本解析器（v1.91，REA 反编译实证）

格式（代码依据见分析报告 §4.48）：
  文件头 15 B : magic "PAS" + u32 数据区长度 + u16 段数 + u16 A + u16 B + u16 flag
  段         : [16 B 段头][条件字节码][N1 条主流记录][N2 条副流记录]  —— 恰好铺满段长
  段头 u16   : +0x00 段长 +0x02 ? +0x04 N1 +0x06 N2 +0x08 ? +0x0A ? +0x0C ? +0x0E ?
  条件字节码 : 由 FUN_00411410 递归解析，每块 [u16 type][u16 op1][u16 op2][u16 op3]
               [u16 p1]([u16 p2])；type==2 带 p1，type==4 带 p1+p2，其它只占 8 B；
               op1==0xFF 且 op2==0xFF → 后随两个子表达式；op1!=0xFF 且 op2==0xFF → 一个子表达式
  主流记录   : [u16 len][u16 type][u16 arg][payload len]      步进 6+len
               type 0x0C 设说话人/焦点(id<1000 角色, >=1001 杂兵 index=id-1000, 负数清空)
                    0x0D 对白  0x0E~0x15 参数与演出
  副流记录   : [u16 len][u16 type][payload len]               步进 4+len
               type 0x1B 标志 0x1C 结束 0x1D~0x21 文本 0x23 编号文本
用法: python pab-parse.py [--csv DIR] [--json] [--dump NAME.PAB]
"""
import glob
import json
import os
import struct
import sys
import collections

MAPDIR = os.path.join(os.path.expanduser('~'), r"Documents\Repository\REA\WorkingDir\ShuiHu\ShuiHu\Map")
EXE = os.path.join(os.path.expanduser('~'), r"Documents\Repository\REA\WorkingDir\ShuiHu\ShuiHu\ShuiHu.org")
NAME_TABLE_VA = 0x443A5C

MAIN_TYPES = {0x0C: '设说话人/焦点', 0x0D: '对白', 0x0E: '参数E', 0x0F: '参数F',
              0x10: '参数10', 0x11: '参数11', 0x12: '参数12', 0x13: '调用13',
              0x14: '参数14', 0x15: '文本+演出'}
SUB_TYPES = {0x1B: '标志', 0x1C: '结束', 0x1D: '文本1D', 0x1E: '文本1E',
             0x1F: '文本1F', 0x20: '文本20', 0x21: '文本21', 0x23: '编号文本23'}


def decode_text(b):
    if not b:
        return ''
    if b.endswith(b'\x00'):
        b = b[:-1]
    for enc in ('cp950', 'big5', 'gbk'):
        try:
            return b.decode(enc)
        except UnicodeDecodeError:
            continue
    return b.decode('cp950', 'replace')


def load_name_table():
    """从 PE 里读 VA 0x443A5C 的指针数组 + Big5 字符串（id → 名字）。"""
    raw = open(EXE, 'rb').read()
    pe = struct.unpack_from('<I', raw, 0x3C)[0]
    nsec = struct.unpack_from('<H', raw, pe + 6)[0]
    opt = struct.unpack_from('<H', raw, pe + 20)[0]
    base = pe + 24 + opt
    secs = []
    for i in range(nsec):
        o = base + i * 40
        vsize, va, rsize, rptr = struct.unpack_from('<IIII', raw, o + 8)
        secs.append((va, vsize, rptr, rsize))

    def va2off(va):
        rva = va - 0x400000            # PE 段表中的 VirtualAddress 是 RVA
        for sva, vsize, rptr, rsize in secs:
            if sva <= rva < sva + max(vsize, rsize):
                return rptr + (rva - sva)
        return None

    off = va2off(NAME_TABLE_VA)
    names = {}
    if off is None:
        return names
    for i in range(200):
        p = struct.unpack_from('<I', raw, off + i * 4)[0]
        o2 = va2off(p)
        if o2 is None:
            break
        end = raw.index(b'\x00', o2)
        s = raw[o2:end]
        if not s or len(s) > 60:
            break
        try:
            names[i] = s.decode('cp950')
        except UnicodeDecodeError:
            names[i] = repr(s)
    return names


def parse_cond(buf, pos, end, depth=0):
    """镜像 FUN_00411410 的递归遍历；返回条件树结束后的偏移。"""
    if depth > 12 or pos + 8 > end:
        return pos
    typ, op1, op2, op3 = struct.unpack_from('<HHHH', buf, pos)
    p1 = p2 = None
    if typ == 2:
        if pos + 10 > end:
            return pos
        p1 = struct.unpack_from('<H', buf, pos + 8)[0]
        pos += 10
    elif typ == 4:
        if pos + 12 > end:
            return pos
        p1, p2 = struct.unpack_from('<HH', buf, pos + 8)
        pos += 12
    else:
        pos += 8
    if op1 == 0xFF:
        if op2 == 0xFF:
            pos = parse_cond(buf, pos, end, depth + 1)
            pos = parse_cond(buf, pos, end, depth + 1)
    else:
        if op2 == 0xFF:
            pos = parse_cond(buf, pos, end, depth + 1)
    return pos


def speaker_label(sid, names):
    if sid is None:
        return ''
    if sid < 0:
        return '（清空焦点）'
    if sid >= 1000:
        return '杂兵%d' % (sid - 1000)
    return names.get(sid, '角色%d' % sid)


def parse_file(path, names):
    raw = open(path, 'rb').read()
    magic = raw[0:3]
    datalen, nseg, A, B, flag = struct.unpack_from('<IHHHH', raw, 3)
    data = raw[15:15 + datalen]
    out = {'file': os.path.basename(path), 'magic': magic.decode('ascii', 'replace'),
           'filesize': len(raw), 'datalen': datalen, 'seg_declared': nseg,
           'A': A, 'B': B, 'flag': flag, 'segments': [], 'problems': []}
    if datalen != len(raw) - 15:
        out['problems'].append('datalen != filesize-15')
    off = 0
    while off + 2 <= len(data):
        seglen = struct.unpack_from('<H', data, off)[0]
        if seglen == 0 or off + seglen > len(data):
            out['problems'].append('seg walk stop @%d' % off)
            break
        end = off + seglen
        seg = data[off:end]
        h = struct.unpack_from('<8H', seg, 0)
        n1, n2 = h[2], h[3]
        cond_end = parse_cond(seg, 16, len(seg))
        rec = {'index': len(out['segments']), 'offset': off, 'len': seglen, 'hdr': list(h),
               'cond_bytes': cond_end - 16, 'N1': n1, 'N2': n2, 'main': [], 'sub': [],
               'problems': []}
        p = cond_end
        for k in range(n1):
            if p + 6 > end - off:
                rec['problems'].append('main hdr overrun k=%d' % k)
                break
            ln, ty, arg = struct.unpack_from('<HHH', seg, p)
            if p + 6 + ln > end - off:
                rec['problems'].append('main rec overrun k=%d ln=%d @%d' % (k, ln, p))
                break
            rec['main'].append({'off': p, 'len': ln, 'type': ty, 'arg': arg,
                                'payload': seg[p + 6:p + 6 + ln]})
            p += 6 + ln
        for k in range(n2):
            if p + 4 > end - off:
                rec['problems'].append('sub hdr overrun k=%d' % k)
                break
            ln, ty = struct.unpack_from('<HH', seg, p)
            if p + 4 + ln > end - off:
                rec['problems'].append('sub rec overrun k=%d ln=%d @%d' % (k, ln, p))
                break
            rec['sub'].append({'off': p, 'len': ln, 'type': ty,
                               'payload': seg[p + 4:p + 4 + ln]})
            p += 4 + ln
        rec['gap'] = (end - off) - p
        if rec['gap']:
            rec['problems'].append('tile gap %d' % rec['gap'])
        rec['ok'] = not rec['problems']
        out['segments'].append(rec)
        off = end
    out['tiled'] = (off == len(data))
    return out


def main():
    names = load_name_table()
    files = sorted(glob.glob(os.path.join(MAPDIR, '*.pab')))
    csv_dir = None
    want_json = False
    dump = None
    args = sys.argv[1:]
    i = 0
    while i < len(args):
        if args[i] == '--csv':
            csv_dir = args[i + 1]; i += 2
        elif args[i] == '--json':
            want_json = True; i += 1
        elif args[i] == '--dump':
            dump = args[i + 1]; i += 2
        else:
            sys.exit('unknown arg ' + args[i])

    type_cnt = collections.Counter()
    arg_by_type = collections.defaultdict(collections.Counter)
    val_by_type = collections.defaultdict(collections.Counter)
    sub_cnt = collections.Counter()
    cond_ops = collections.Counter()
    cond_blocks = collections.Counter()
    speakers = collections.Counter()
    dialogues = []
    rows = []
    n_ok = n_tiled = 0
    seg_total = main_total = sub_total = 0
    bad = []
    allf = []

    for f in files:
        info = parse_file(f, names)
        allf.append(info)
        n_tiled += 1 if info['tiled'] else 0
        if all(s['ok'] for s in info['segments']):
            n_ok += 1
        else:
            bad.append(info['file'])
        for seg in info['segments']:
            seg_total += 1
            cond_blocks[seg['cond_bytes']] += 1
            spk = None
            for r in seg['main']:
                main_total += 1
                type_cnt[r['type']] += 1
                arg_by_type[r['type']][r['arg']] += 1
                pl = r['payload']
                if len(pl) == 4:
                    val_by_type[r['type']][struct.unpack_from('<I', pl, 0)[0]] += 1
                elif len(pl) == 2:
                    val_by_type[r['type']][struct.unpack_from('<H', pl, 0)[0]] += 1
                if r['type'] == 0x0C:
                    v = struct.unpack_from('<i', (pl + b'\x00' * 4)[:4], 0)[0]
                    spk = v
                    speakers[v] += 1
                elif r['type'] == 0x0D:
                    txt = decode_text(pl)
                    nm = speaker_label(spk, names)
                    dialogues.append({'file': info['file'], 'seg': seg['index'], 'off': r['off'],
                                      'speaker_id': spk, 'speaker': nm, 'text': txt})
                rows.append([info['file'], seg['index'], 'main', r['off'], hex(r['type']),
                             MAIN_TYPES.get(r['type'], '?'), r['arg'], r['len'],
                             ('%d' % struct.unpack_from('<I', (pl + b'\x00' * 4)[:4], 0)[0]) if len(pl) == 4 else '',
                             decode_text(pl) if r['type'] in (0x0D, 0x15) else ''])
            for r in seg['sub']:
                sub_total += 1
                sub_cnt[r['type']] += 1
                rows.append([info['file'], seg['index'], 'sub', r['off'], hex(r['type']),
                             SUB_TYPES.get(r['type'], '?'), '', r['len'], '',
                             decode_text(r['payload']) if r['type'] != 0x1C else ''])

    print('=' * 74)
    print('文件 %d | 段 %d | 主流记录 %d | 副流记录 %d' % (len(files), seg_total, main_total, sub_total))
    print('段精确铺满 %d/%d | 文件全段无错 %d/%d' % (n_tiled, len(files), n_ok, len(files)))
    if bad:
        print('异常文件:', bad)
    print('\n== 主流类型 ==')
    for t, c in type_cnt.most_common():
        a = ','.join('%d×%d' % (k, n) for k, n in arg_by_type[t].most_common(3))
        print('  0x%02X %-14s x%-5d arg:%s' % (t, MAIN_TYPES.get(t, '?'), c, a))
    print('\n== 副流类型 ==')
    for t, c in sub_cnt.most_common():
        print('  0x%02X %-10s x%d' % (t, SUB_TYPES.get(t, '?'), c))
    print('\n== 参数负载取值 ==')
    for t in (0x0E, 0x0F, 0x10, 0x11, 0x12, 0x14):
        c = val_by_type[t]
        print('  0x%02X %d 种 | %s' % (t, len(c), ', '.join('%d×%d' % kv for kv in c.most_common(6))))
    print('\n== 条件字节码长度分布 ==')
    for k, c in sorted(cond_blocks.items()):
        print('  %3d B : %d 段' % (k, c))
    print('\n== 说话人 top 12 ==')
    for sid, c in speakers.most_common(12):
        print('  id %-6s %-10s x%d' % (sid, speaker_label(sid, names) if sid is not None else '?', c))
    print('\n== 对白 %d 条，前 8 条 ==' % len(dialogues))
    for d in dialogues[:8]:
        print('  %-13s seg%-2d %-6s %s' % (d['file'], d['seg'], d['speaker'], d['text'][:42]))

    if dump:
        for f in allf:
            if f['file'].lower() == dump.lower():
                print('\n== dump %s ==' % f['file'])
                for seg in f['segments']:
                    print('  seg%-2d off=%-5d len=%-4d cond=%-2dB N1=%-3d N2=%d ok=%s'
                          % (seg['index'], seg['offset'], seg['len'], seg['cond_bytes'],
                             seg['N1'], seg['N2'], seg['ok']))
                    for r in seg['main']:
                        print('    main @%-4d t=0x%02X arg=%d len=%-3d %s'
                              % (r['off'], r['type'], r['arg'], r['len'], decode_text(r['payload'])[:46]))
                    for r in seg['sub']:
                        print('    sub  @%-4d t=0x%02X      len=%-3d %s'
                              % (r['off'], r['type'], r['len'], decode_text(r['payload'])[:46]))

    if csv_dir:
        os.makedirs(csv_dir, exist_ok=True)
        with open(os.path.join(csv_dir, 'pab-records.csv'), 'w', encoding='utf-8-sig', newline='') as fp:
            fp.write('file,seg,stream,offset,type,type_name,arg,len,value,text\n')
            for r in rows:
                fp.write(','.join('"%s"' % str(x).replace('"', '""') for x in r) + '\n')
        with open(os.path.join(csv_dir, 'pab-dialogues.csv'), 'w', encoding='utf-8-sig', newline='') as fp:
            fp.write('file,seg,offset,speaker_id,speaker,text\n')
            for d in dialogues:
                fp.write('"%s",%d,%d,%s,"%s","%s"\n' % (d['file'], d['seg'], d['off'],
                         '' if d['speaker_id'] is None else d['speaker_id'],
                         d['speaker'], d['text'].replace('"', '""')))
        print('\nCSV 已写入', csv_dir)
    if want_json:
        out = [{'file': f['file'], 'seg_declared': f['seg_declared'], 'A': f['A'], 'B': f['B'],
                'flag': f['flag'], 'tiled': f['tiled'],
                'segments': [{'i': s['index'], 'hdr': s['hdr'], 'cond_bytes': s['cond_bytes'],
                              'N1': s['N1'], 'N2': s['N2'], 'ok': s['ok']} for s in f['segments']]}
               for f in allf]
        with open(os.path.join(csv_dir or '.', 'pab-summary.json'), 'w', encoding='utf-8') as fp:
            json.dump(out, fp, ensure_ascii=False, indent=1)
        print('JSON 已写入 pab-summary.json')


if __name__ == '__main__':
    main()
