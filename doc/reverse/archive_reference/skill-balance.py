# -*- coding: utf-8 -*-
"""技能平衡表 / 伤害计算器 —— 水浒传之梁山好汉

依据《ShuiHu-分析报告.md》v1.77：
  §4.33.1 伤害公式   §4.33.3 四段攻击表   §4.22 58B 武功表
  §4.35.3 队别

用法:
  python skill-balance.py                     # 生成 技能平衡表.md / .csv
  python skill-balance.py --calc --atk 200 --def 150 --skill 21
  python skill-balance.py --skills-dir ...     # 指定游戏 Data 目录

伤害公式（普通攻击，[观察] v1.57）：
  命中 = 攻方命中 − 守方敏捷/2 + 技能[+0x14]
  暴击率% = (攻方必殺 + 技能[+0x16]) / 2
  伤害(普通) = max(1, 攻方攻击 − 守方防御 + 技能[+0x08])
  伤害(暴击) = max(1, (攻方攻击 + 技能[+0x08]) * 2 − 守方防御)
  若伤害 < 1 → rand()%50 + 10
  每段再乘「该段倍率% / 100」；防御姿态再 ×70%

本脚本只读数据、只做算术，不改游戏。
"""
import os
import struct
import sys
import argparse
import csv

HUMAN_REL = os.path.join("ShuiHu", "Data", "HUMAN.HUM")
NAMES_C_REL = os.path.join("shuihu-edit", "src", "names_data.c")

CLASS_FIELDS = ["武力", "智力", "统率", "政治", "魅力", "运气", "生命"]
SEG_BASE = 0x1C
SEG_STRIDE = 6


def find_file(rel, hint):
    here = os.path.dirname(os.path.abspath(__file__))
    for up in range(4):
        p = os.path.join(here, *([".."] * up)) if up else here
        cand = os.path.join(p, rel)
        if os.path.isfile(cand):
            return os.path.abspath(cand)
    return None


def load_names(path):
    """从 names_data.c 里读技能名 / 人物名（生成文件，缺失则返回空表）"""
    skills, chars = [], []
    if not path or not os.path.isfile(path):
        return skills, chars
    text = open(path, encoding="utf-8", errors="ignore").read()
    import re
    m = re.search(r"SH_SKILL_NAMES\[\]\s*=\s*\{(.*?)\};", text, re.S)
    if m:
        skills = re.findall(r'"((?:[^"\\]|\\.)*)"', m.group(1))
    m = re.search(r"SH_CHAR_NAMES\[\]\s*=\s*\{(.*?)\};", text, re.S)
    if m:
        chars = re.findall(r'"((?:[^"\\]|\\.)*)"', m.group(1))
    return skills, chars


def parse_human(path):
    """返回 [(class_id, [(skill_idx, bytes58), ...]), ...]"""
    b = open(path, "rb").read()
    out = []
    off = 13
    cls = 0
    while off + 51 <= len(b) and cls < 72:
        n = struct.unpack_from("<H", b, off + 0x2D)[0]
        subs = []
        p = off + 51
        for k in range(n):
            if p + 58 > len(b):
                break
            subs.append((k, b[p:p + 58]))
            p += 58
        out.append((cls, subs))
        off = p
        cls += 1
    return out


def u16(s, o):
    return struct.unpack_from("<H", s, o)[0]


def s16(s, o):
    return struct.unpack_from("<h", s, o)[0]


def skill_info(s):
    segs = []
    for k in range(4):
        base = SEG_BASE + k * SEG_STRIDE
        frame, mult, direc = u16(s, base), u16(s, base + 2), u16(s, base + 4)
        segs.append((frame, mult, direc))
    return {
        "sid": u16(s, 0x00),
        "cat": s[0x02],
        "hidden": s[0x05],
        "se": u16(s, 0x06),
        "power": u16(s, 0x08),        # +0x08 基础威力
        "st1": s[0x0A],               # +0x0A 状态1概率%
        "st2": s[0x0B],               # +0x0B 状态2概率%
        "reach": s[0x0D],
        "ring": s[0x10],
        "level": s[0x11],
        "cost": u16(s, 0x12),
        "hit": s16(s, 0x14),          # 有符号
        "crit": u16(s, 0x16),
        "segs": segs,
        "nseg": sum(1 for _, m, _ in segs if m),
        "total_mult": sum(m for _, m, _ in segs),
    }


def expected_damage(info, atk, dfn, crit_stat, def_guard=False):
    """返回 (普通伤害期望, 最大段伤害, 暴击率%)，已按段数累加"""
    p = max(1, atk - dfn + info["power"])
    c = max(1, (atk + info["power"]) * 2 - dfn)
    rate = min(100.0, (crit_stat + info["crit"]) / 2.0)
    total = 0.0
    for _, mult, _ in info["segs"]:
        if not mult:
            continue
        per = p * (1 - rate / 100.0) + c * (rate / 100.0)
        dmg = per * mult / 100.0
        if def_guard:
            dmg *= 0.7
        total += dmg
    return total, rate


def main():
    ap = argparse.ArgumentParser(description="技能平衡表 / 伤害计算器")
    ap.add_argument("--human", help="HUMAN.HUM 路径（默认自动查找）")
    ap.add_argument("--names", help="names_data.c 路径（默认自动查找）")
    ap.add_argument("--out", default="技能平衡表", help="输出文件名（不带扩展名）")
    ap.add_argument("--calc", action="store_true", help="伤害计算模式")
    ap.add_argument("--atk", type=int, default=200, help="攻方攻击")
    ap.add_argument("--def", dest="dfn", type=int, default=150, help="守方防御")
    ap.add_argument("--crit", type=int, default=60, help="攻方必殺")
    ap.add_argument("--skill", type=int, help="只看某个技能字符串 id")
    a = ap.parse_args()

    human = a.human or find_file(HUMAN_REL, "HUMAN.HUM")
    names_c = a.names or find_file(NAMES_C_REL, "names_data.c")
    if not human:
        sys.exit("找不到 HUMAN.HUM，用 --human 指定")
    skills, chars = load_names(names_c)
    def sname(sid):
        return skills[sid] if 0 <= sid < len(skills) else "技能%d" % sid
    def cname(c):
        return chars[c] if 0 <= c < len(chars) else "职业%02d" % c

    data = parse_human(human)
    rows = []
    for cls, subs in data:
        for k, s in subs:
            info = skill_info(s)
            info.update(cls=cls, idx=k)
            rows.append(info)

    if a.calc:
        sid = a.skill if a.skill is not None else None
        sel = [r for r in rows if sid is None or r["sid"] == sid]
        if not sel:
            sys.exit("没有匹配的技能（id %s）" % sid)
        print("攻 %d / 守 %d / 必殺 %d\n" % (a.atk, a.dfn, a.crit))
        print("%-4s %-22s %-6s %-4s %-5s %-6s %s" % (
            "id", "技能", "职业", "段数", "总倍率", "暴击%", "伤害期望"))
        for r in sel[:40]:
            d, rate = expected_damage(r, a.atk, a.dfn, a.crit)
            print("%-4d %-22s %-6s %-4d %-5d %-6.1f %.1f" % (
                r["sid"], sname(r["sid"])[:20], cname(r["cls"])[:6],
                r["nseg"], r["total_mult"], rate, d))
        return

    out_rows = []
    for r in rows:
        dmg, rate = expected_damage(r, a.atk, a.dfn, a.crit)
        out_rows.append([
            cname(r["cls"]), r["idx"] + 1, r["sid"], sname(r["sid"]),
            r["cat"], r["hidden"], r["ring"], r["reach"], r["cost"],
            r["nseg"], r["total_mult"], r["hit"], r["crit"],
            r["st1"], r["st2"], r["se"],
            "%.1f" % dmg, "%.1f" % rate,
        ])
    out_rows.sort(key=lambda x: -float(x[16]))

    hdr = ["职业", "#", "技能id", "技能名", "类别", "隐藏", "环数", "射程", "气力",
           "段数", "总倍率%", "命中修正", "暴击修正", "状态1%", "状态2%", "SE",
           "伤害期望(%d攻/%d防)" % (a.atk, a.dfn), "暴击率%"]

    with open(a.out + ".csv", "w", encoding="utf-8-sig", newline="") as f:
        w = csv.writer(f)
        w.writerow(hdr)
        w.writerows(out_rows)

    with open(a.out + ".md", "w", encoding="utf-8", newline="\n") as f:
        f.write("# 技能平衡表\n\n")
        f.write("> 由 `skill-balance.py` 自动生成，数据源 `HUMAN.HUM`（72 职业 %d 条技能）。\n" % len(rows))
        f.write("> 伤害期望按「攻 %d / 守 %d / 必殺 %d」估算，仅用于横向比较，不是实战数值。\n" % (a.atk, a.dfn, a.crit))
        f.write("> 公式见分析报告 §4.33.1；段数/总倍率见 §4.33.3。\n\n")
        f.write("| " + " | ".join(hdr) + " |\n")
        f.write("|" + "---|" * len(hdr) + "\n")
        for row in out_rows:
            f.write("| " + " | ".join(str(x) for x in row) + " |\n")

        f.write("\n## 单段倍率最高 / 段数最多\n\n")
        top_multi = sorted(rows, key=lambda r: -r["nseg"])[:10]
        f.write("| 职业 | # | 技能 | 段数 | 各段（帧/倍率/方向）|\n|---|---|---|---|---|\n")
        for r in top_multi:
            segs = "；".join("%d/%d%%/%d" % s for s in r["segs"] if s[1])
            f.write("| %s | %d | %s | %d | %s |\n" % (
                cname(r["cls"]), r["idx"] + 1, sname(r["sid"]), r["nseg"], segs))

    print("已生成 %s.md / %s.csv（%d 条技能）" % (a.out, a.out, len(rows)))
    print("伤害期望 Top10（攻 %d / 守 %d / 必殺 %d）：" % (a.atk, a.dfn, a.crit))
    for row in out_rows[:10]:
        print("  %-8s #%-2d %-20s 段%d 总倍率%4d  期望 %s  暴击%s%%" % (
            row[0], row[1], row[3][:18], row[9], row[10], row[16], row[17]))


if __name__ == "__main__":
    main()
