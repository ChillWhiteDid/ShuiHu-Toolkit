# ShuiHu 位图字体格式（STDFONT.16F / STDFONT.24F）

> 目标：`ShuiHu/ShuiHu/ShuiHu.org` + `ShuiHu/ShuiHu/Data/STDFONT.{16F,24F}`
> 产出日期：2026-11-16　方法：REA（Ghidra 12.1.4）静态反编译 + 纯标准库 Python 解码渲染
> 结论分级：`[观察]` = 二进制/反编译直接可见；`[推断]` = 由多条观察合推；`[未知]` = 缺什么才能定

## 0. 前情与本文定位

- 主报告 `ShuiHu-分析报告.md` §4.34.1（v1.73）**已给出**本字库的基本格式（定长 1bpp、13,973 = 89×157 = Big5 码位空间、索引公式），当时的实证是「水/林两字点阵比对」。
- 本文在此基础上补三块**新证据**：① 运行期**代码路径**（字形下标怎么算、位图怎么展开、怎么画到 8bpp 画面、字号怎么选 16F/24F）；② **端到端渲染实证**（整串中文、真实游戏旁白，纯标准库）；③ **字符集统计**（覆盖率、24F 残缺字库、16F 的西里尔扩展字形、ASCII 不在字库里）。
- 既有工具 `ShuiHu-Re/export-font.py` 依赖 Pillow（本机无 PIL，跑不起来）；本次交付的 `tools/font-dump.py` 是**纯标准库**实现，可直接跑，作为重实现侧的取字参考实现。

**一句话结论**：字体就是 `Data\STDFONT.16F`（16×16）与 `Data\STDFONT.24F`（24×24），无文件头、无索引表的定长 1bpp 点阵数组，按 **Big5 码位稠密排列**（`(lead-0xA1)*157 + trail'`）取字；已用该公式渲染出可辨认的中文并渲染出游戏真实旁白。

---

## 1. 速览表

| 项 | STDFONT.16F | STDFONT.24F | 证据 |
|---|---|---|---|
| 路径 | `Data\STDFONT.16F` | `Data\STDFONT.24F` | [观察] 目录 + 字符串表 `0x4460B0` / `0x44609C` |
| 大小 | 447,136 B | 1,006,056 B | [观察] |
| SHA-256 | `8d395791f14395b1…2fc19c40` | `234d0bed3c6d6d8d…a1238fb3` | [观察] |
| 字形数 | 13,973 | 13,973 | [观察] 整除 |
| 单字字节 | 32 B | 72 B | [观察] |
| 字形框 | 16×16 | 24×24 | [观察] 反编译常量 |
| 位深 | 1 bpp | 1 bpp | [观察] |
| 每行字节 | 2 B | 3 B | [观察] |
| 行内位序 | MSB = 最左像素 | 同左 | [观察] 掩码表 `0x445F9C`(16×u16) / `0x445FBC`(24×u32) |
| 索引 | `idx = (lead-0xA1)*157 + trail'` | 同左 | [观察] `FUN_0041ddf0` |
| 编码 | Big5（cp950）双字节；**ASCII 不在库内** | 同左 | [观察] |
| 有效字形 | 13,908（65 空） | 7,108（6,865 空，**残缺**） | [观察] 本文统计 |
| 运行期选择 | 请求字号 < 0x18(24) | 请求字号 ≥ 0x18(24) | [观察] `FUN_0041dc30` |
| 渲染实证 | ✅「等級經驗生命氣力金錢」清晰 | ✅ 同上 + 真实旁白整段 | [观察] `tools/font-out/` |

---

## 2. 定位链（字体在哪、谁加载它）

### 2.1 `Data\` 目录里的字库文件 [观察]

`WorkingDir\ShuiHu\ShuiHu\Data\` 下与字体相关的只有两个文件：`STDFONT.16F`（447,136 B）与 `STDFONT.24F`（1,006,056 B），没有 `.FNT`/`.TTF`。二者大小分别恰好整除 32 / 72：

```
447136 / 32 = 13973        1006056 / 72 = 13973
```

### 2.2 路径字符串与加载调用链 [观察]

| 事实 | 证据 |
|---|---|
| 路径串 `"data\stdfont.16f"` @ VA `0x4460B0`、`"data\stdfont.24f"` @ VA `0x44609C` | `read_bytes(0x446040, 448)` |
| 唯二引用：`0x41DC3B` → 16F，`0x41DC5F` → 24F | 静态指针扫描 |
| 引用点位于 `FUN_0041dc30`（84 B @ `0x41DC30`） | `analyze_function` |
| 再上层 `FUN_0041dc90`（242 B）用 `CreateFontA("新細明體 ")` / `CreateFontA("Arial")` + 调 `FUN_0041dc30` | 反编译 |
| 最上层 `FUN_004126a0`（209 B @ `0x4126A0`，**注意 Ghidra 名是小写 a**）创建全局字体对象 `DAT_00448858`，size = **0x14 (20)** | 反编译 + 字节 |
| `FUN_0041d990`（342 B）打开文件 → 取文件长度 → `malloc(长度)` → `*font = buf` → 一次读入整份文件 | 反编译 |

加载链：

```
FUN_004126a0                                  ；关卡/资源加载总入口（11 条资源）
 └─ FUN_0041dc90(&DAT_00448858, 0x14,
                 "新細明體 ", "Arial")        ；字体对象构造（全局，size=20）
     ├─ if (GetSystemDefaultLangID()==0x0404) CreateFontA(size,"新細明體 ")   ；中文 Windows 路径
     │    成功 → 跳过点阵字库（font+4 保持 0）
     │    失败/非中文系统 → FUN_0041dc30
     ├─ FUN_0041dc30(font)                    ；按字号选字库
     │   ├─ font+0x15 < 0x18 → FUN_0041d990("data\stdfont.16f")；size 全字段=16
     │   └─ 否则            → FUN_0041d990("data\stdfont.24f")；size 全字段=24
     │        └─ 打开/取长/malloc/整读 → *(void**)font = 文件原始字节
     ├─ CreateFontA(size,"Arial")             ；ASCII 用的 GDI 字体
     └─ malloc(font+0x0b = size²*4)、malloc(font+0x0f = size*4) 等缓冲
```

**[观察] 关键结论：字库文件整体原样读进内存**（`*param_2 = malloc(size)` 后 `FUN_0041d6b0(file,buf,size)`），所以文件里**没有文件头、没有索引表**——一切靠下标计算。

### 2.3 与「Arial」的关系（重要）[观察]

`FUN_004126a0` 里 `"Arial"` / `"新細明體 "` 都不是文件路径，而是 **GDI `CreateFontA` 的字体名**：

- CJK 字形：中文 Windows（`GetSystemDefaultLangID()==0x0404`）走 GDI「新細明體」；**非中文系统**才用 STDFONT 点阵（`font+4=1`）。
- ASCII 字形（<0x80）：**两条路径都走 GDI Arial**，点阵字库里没有 ASCII。

→ 这解释了为什么原版截图的字形与 STDFONT 接近但不逐像素相同：两者同源（都是 新細明體 血统），但截图那台是中文 Windows，实际走的是 GDI 路径。重实现应固定用 STDFONT 以获得确定性。

---

## 3. 文件格式：定长 1bpp 点阵数组

### 3.1 布局 [观察]

无头无索引，`文件[glyph_index * bytes_per_glyph]` 起就是该字字形：

| 字库 | 字形框 | 每行字节 | 行数 | 单字字节 |
|---|---|---|---|---|
| 16F | 16×16 | 2 | 16 | 32 |
| 24F | 24×24 | 3 | 24 | 72 |

- 行优先、行间无填充、行内 **MSB 在前**（每行第 1 字节的 bit7 = 最左像素）。
- 1 = 笔画（前景），0 = 背景（透明）。
- 位序证据：反编译器把这段展开成「掩码表 & 行字节」的循环，掩码表就在 `0x445F9C`。

```
0x445F9C: u16[16] = 8000 4000 2000 1000 0800 0400 0200 0100
                    0080 0040 0020 0010 0008 0004 0002 0001   ；16F 每行 16 位
0x445FBC: u32[24] = 00800000 00400000 … 00000001                 ；24F 每行取低 24 位
0x44601C: u32[32] = 80000000 40000000 … 00000001                 ；ASCII 的 GDI 1bpp 位图展开用
```

### 3.2 空码位 [观察]

16F 只有 **65 个全零字形**：`0xA140`（全角空格）+ `0xA3BC` + `0xA3C0..0xA3FE`（Big5 未分配区）。其余 13,908 个码位**都有字形**（未分配区也画了占位/扩展字形，见 §4.3）。
24F 有 6,865 个全零字形（残缺，见 §4.4）。

---

## 4. 字符 → 字形下标（Big5）

### 4.1 索引公式 [观察]

`FUN_0041ddf0(font, code)`（反编译，取其中 Big5 分支的核心几行）：

```c
lead  = (code >> 8) & 0xFF;
trail = code & 0xFF;
if (lead < 0xA1 || lead > 0xF9 || trail < 0x40) return 0;      // 非法 → 不画
if (trail < 0xA1) trail_idx = trail - 0x40;                    // 0x40..0x7E → 0..62
else              trail_idx = trail - 0x62;                    // 0xA1..0xFE → 63..156
glyph_ptr = font->data + ((lead - 0xA1) * 0x9D + trail_idx) * font->[0x05];
```

其中 `0x9D = 157`（每个首字节的尾字节数），`font->[0x05]` = 每字字节数（32 / 72）。即：

```
glyph_index = (lead - 0xA1) * 157 + trail_idx
trail_idx   = trail - 0x40                    (0x40 <= trail <= 0x7E)
            = trail - 0xA1 + 63 = trail - 0x62 (0xA1 <= trail <= 0xFE)
```

逆映射：`lead = 0xA1 + idx/157`，`ti = idx%157`，`trail = ti<63 ? 0x40+ti : 0xA1+(ti-63)`。

校验：**89 × 157 = 13,973** 恰好等于两文件字形数（首字节 `0xA1..0xF9` 共 89 个；尾字节 `0x40..0x7E` 63 个 + `0xA1..0xFE` 94 个 = 157 个）。

### 4.2 边界条件 [观察]

| 字节范围 | 行为 |
|---|---|
| `0x00..0x7F` | **不走字库**，走 GDI（Arial）`GetGlyphOutlineA` |
| `0x80..0x9F` 单字节 | 无效（点阵模式下返回 0，不画） |
| `0xA1..0xF9` + 合法尾字节 | Big5 双字节，查点阵字库 |
| 尾字节 `0x40..0x7E` / `0xA1..0xFE` 之外 | 无效 |

> 原版文本流是「Big5 混合单字节控制/ASCII」：单字节 `<0xA1` 一律按 1 字节消费，`≥0xA1` 按 2 字节消费（`FUN_004232b0` / `FUN_00422e60` 同样的状态机）。

### 4.3 16F 的西里尔扩展字形 [观察]

Big5 的 `0xC6A1..0xC8FE` 是「使用者/扩充区」。**cp950 把其中 `0xC6A1..0xC7FC` 映射成日文假名与带圈数字**（例：`0xC740`=エ、`0xC7FB`=⑼），只有 `0xC7FD..0xC8FE` 连 cp950 也没有映射。

16F 在这 159 个「连 cp950 都无映射」的码位上放了**西里尔字母**（Й К Л М Н О П Р С Т У Ф …，见 `font-out/font-16f-unassigned.png`），即有效码位序列上的连续 159 个（`0xC7FD`、`0xC7FE`、`0xC840..0xC8FE`）。这符合 Big5 字体常见的「倚天扩充区」惯例。
`[未知]` 这批码位对应的 Unicode 没有现成映射表可查，只能靠视觉识别；本文不提供映射。
24F 里该区为空白（24F 不收任何 kana/扩展符号）。

### 4.4 24F 是「残缺字库」[观察]

| 区域 | 16F 非空 | 24F 非空 |
|---|---|---|
| `0xA1..0xC6`（符号区 + 常用字 5,401 + 全角 ASCII + `0xC6A1..` 假名/带圈数字） | 5,901 | **5,807** |
| `0xC7` + `0xC8`（`0xC740..0xC7FC` 假名/带圈数字 + `0xC7FD..0xC8FE` 西里尔） | 314（157+157） | 0 |
| `0xC9..0xF9`（Big5 罕用字区） | 7,693（满） | **仅 1,301**（每 lead 16..54 个，只有零星字） |
| 合计非空 | **13,908** | **7,108** |
| ↳ 其中可按 cp950 解码 | 13,749 | 7,108 |
| ↳ cp950 无映射（西里尔 159） | 159 | 0 |

细节：
- 24F 在 `0xC6` 只收到尾字节 `0x40..0x7E`（63 个，Big5 常用字块的最后一段），**不含** `0xC6A1` 之后的假名/带圈数字，也不含 `0xC7`/`0xC8` 整段。`[观察]`
- 24F 罕用区收的字都是真汉字（如 `0xC945` 万、`0xC94C` 彳、`0xC968` 仡…），即它是「汉字大字库」，不收 kana/符号扩展。`[观察]`
- **[推断]** 24F 不是「全字库」而是「只为大字号文本准备的字集」：符号区与常用区基本完整，罕用区只收了游戏实际用到的字（每 lead 十几个）。后果：**用 24F 渲染任意文本会缺字**（见 §5.2 的「俅」）。

---

## 5. 字符集与覆盖率（实证统计）

### 5.1 常用/真实语料覆盖率 [观察]

用 `ShuiHu.org` 的 19 段真实旁白（`PTR_DAT_004439D8`，Big5，共 1,027 字符）与 145 个常用 UI/人名用字做覆盖检查：

| 字库 | 旁白 1,027 字 | 常用 145 字 |
|---|---|---|
| 16F | 缺 1 个字符：ASCII `,`（0x2C，由 GDI 负责，不是缺字） | 0 缺 |
| 24F | 缺 `俅`（Big5 `0xCDDE`）；ASCII 同样不在库内 | 0 缺 |

### 5.2 24F 缺字示例 [观察]

旁白第 7 段「高俅膝下無子…」的「俅」在 24F 里是空白字形（16F 有）。重实现若用 24F 画正文，必须准备 fallback（回退 16F 放大 / 系统字体）。

---

## 6. 运行期取用链（谁取字、怎么画）

### 6.1 两个对象 [观察]

**字体对象（0x56 = 86 B，`FUN_00422c50` 每次 new 一个）**

| 偏移 | 类型 | 语义 |
|---|---|---|
| `+0x00` | `void*` | 字库文件原始字节（整份） |
| `+0x04` | `u8` | 点阵字体标志：1 = 用 STDFONT，0 = 纯 GDI |
| `+0x05` | `u16` | 每字字节数 = size²/8（32 / 72） |
| `+0x07` | `u16` | size×4（GDI 位图缓冲大小） |
| `+0x09` | `u16` | size²（像素数） |
| `+0x0b` | `void*` | 单字 8bpp 颜色缓冲（malloc size²×4，实际按 1 B/像素用） |
| `+0x0f` | `void*` | GDI `GetGlyphOutline` 位图缓冲（size×4 B） |
| `+0x13` | `u16` | **CJK 上移量 = 0x10**（见 6.4） |
| `+0x15` / `+0x17` / `+0x19` | `u16` | 字高 / 字宽（步进）/ 行高，都 = size |
| `+0x1b` | `u16` | size/2（空格步进） |
| `+0x1d` | `HDC` | 内存 DC（`CreateCompatibleDC`） |
| `+0x21` 起 | `GLYPHMETRICS` | gmBlackBoxX `+0x21`、gmBlackBoxY `+0x25`、origin.x `+0x29`、origin.y `+0x2d` |
| `+0x31` | `u16` | 当前字步进宽度（取字后填） |
| `+0x45` / `+0x4d` | `CFont*` | GDI 中文字体（新細明體）/ ASCII 字体（Arial） |
| `+0x55` | `u8` | 当前文字颜色 = **8bpp 调色板索引** |

**文本对象**（`FUN_004218a0` 构造，与 0x54 B 的 surface 同族）：`+0x0c` stride、`+0x10` 像素基址、`+0x18/+0x1a/+0x1c/+0x1e` 裁剪 left/right/top/bottom、`+0x20` 颜色、`+0x21` 自带字体标志、`+0x22` 字体对象指针（默认全局 `DAT_00448858`）。

### 6.2 取用函数表 [观察]

| 函数 | 作用 | 关键点 |
|---|---|---|
| `FUN_00422c50(textobj, size)` | **设置字号**：销毁旧字体、`new(0x56)`、`FUN_0041dc90(size,"新細明體 ","Arial")` | `size<0x18` → 16F，`≥0x18` → 24F |
| `FUN_00421c90(textobj, color)` | 设置颜色 | 存 `textobj+0x20`，绘制时传给字体对象 `+0x55` |
| `FUN_004232b0(textobj, str)` | **量文字宽**（居中/换行用） | 逐字节状态机；`0x0D` 不计数、`0x0A` 归零、`0x20` 加 size/2、其他加 `font+0x31` |
| `FUN_00422e60(textobj, x, y, str)` | **画字符串** | 见 6.3 逐字节状态机 |
| `FUN_0041ddf0(font, code)` | **取单个字形**并展开到 `font+0x0b` | Big5 → 点阵解码；ASCII → GDI `GetGlyphOutlineA`（1bpp）后掩码展开 |
| `FUN_00422d50(textobj, x, y)` | 把当前字形贴到 surface | 裁剪 + `FUN_00424b28` 透明拷贝 |
| `FUN_00424b28` | 透明 blit | **源 0 = 跳过（透明）**，其余原样写调色板索引 |

### 6.3 画字符串的状态机（`FUN_00422e60`）[观察]

```
for each byte ch in str:
  if ch < 0xA1:                       # 单字节
    ch = ch; advance 1
    case 0x0D: 什么都不做（跳过不占宽）
    case 0x0A: y += font+0x19 (行高=size); x 复位到起点
    case 0x20: x += font+0x1b (size/2)
    default:   取字形（GDI Arial）→ 若成功贴到 (x, y)；x += font+0x31
  else:                               # Big5 双字节
    取 (ch<<8)|next → 取字形（STDFONT）→ 若成功贴到 (x, y-0x10)；x += font+0x31
```

要点：**CJK 字形贴图位置 = `(x, y - 0x10)`**（固定上移 16 px，16F/24F 都是 16）；ASCII 贴在 `(x, y)`。CJK 步进 = 字宽 = size（全角）。

### 6.4 CJK 位图展开（`FUN_0041ddf0`，点阵分支）[观察]

```
font->[0x31] = font->[0x17]          # 步进 = size
font->[0x21] = font->[0x17]          # 字宽 = size
font->[0x25] = font->[0x15] - 1      # 高-1
font->[0x29] = 0; font->[0x2d] = 0   # 左/上 bearing 清零
src = font->data + idx * font->[0x05]
buf = font->[0x0b]                   # 先整块清零
if font->[0x15] == 0x10:             # 16F
    for row in 0..15:
        w16 = (src[0]<<8)|src[1]; src += 2
        for col in 0..15: if w16 & mask16[col]: buf[col] = font->[0x55]
        buf += 16
else:                                # 24F
    for row in 0..23:
        w24 = (src[0]<<16)|(src[1]<<8)|src[2]; src += 3
        for col in 0..23: if w24 & mask24[col]: buf[col] = font->[0x55]
        buf += 24
```

`mask16`/`mask24` 即 §3.1 的表。可见：**展开后是「颜色索引 + 0=透明」的 8bpp 缓冲**，不是 RGB。

### 6.5 实际调用点 [观察]

| 调用点 | 字号 | 实际字库 | 说明 |
|---|---|---|---|
| `FUN_004126a0` 建全局 `DAT_00448858` | `0x14` = 20 | 16F | 默认文本对象都用它 |
| `FUN_004163f0`（头像框/状态条绘制体） | `0x20` = 32 | **24F** | 画单位名 `unit+0x28`，见下 |
| 其他 `FUN_00422c50` 调用点（12 处） | 采样到 `0x10`(16) 与 `0x20`(32) | 16F / 24F | 小字用 16F、大字用 24F |

`FUN_004163f0` 画名字的两句（反编译）：

```c
FUN_00422c50(param_1, 0x20);                       // 字号 32 → 24F
sVar4 = FUN_004232b0(param_1, unit+0x28);          // 量宽
cVar1 = *(char*)(unit+0x3B);                       // 队别 0/1/2
uVar16 = cVar1==0 ? 0x0F : (cVar1==1 ? 8 : 0x0C);  // 调色板索引 15/8/12
FUN_00421c90(param_1, uVar16);
FUN_00422e60(param_1, (headW - sVar4)/2, h-4, unit+0x28);
```

→ **单位名的颜色不是 RGB，而是调色板索引 15 / 8 / 12**（对应 `DEFAULT.PAL`）；文字透明是因为 blit 跳过索引 0。

---

## 7. 复现与工具（`tools/font-dump.py`，纯标准库）

### 7.1 用法

```
python tools/font-dump.py info
python tools/font-dump.py lookup "等級經驗生命氣力金錢"
python tools/font-dump.py render "等級經驗生命氣力金錢" --size 24 --scale 2 -o x.png
python tools/font-dump.py render "武龍 攻擊68 防禦41" --size 16 --fg 255,200,80 --bg 30,20,16 -o y.png
python tools/font-dump.py sheet --size 16 --start 0 --cols 24 --rows 10 --scale 2 -o sheet.png
python tools/font-dump.py glyph --char 等 --size 24 --scale 8 -o g.png
```

- 默认数据目录 = `<脚本>/../../ShuiHu/Data`，可用 `--data-dir` 覆盖。
- 输出 PNG（`--out` 后缀 `.bmp` 则写 BMP）。
- ASCII 默认画空心方框占位（表示「原版此处由 GDI Arial 绘制」），`--ascii-mode skip` 可跳过。
- 换行符 `\n` 支持；`--text-file` 读 UTF-8 文本。

### 7.2 本次实证命令与结果 [观察]

| 命令 | 输出 | 结果 |
|---|---|---|
| `render "等級經驗生命氣力金錢" --size 24 --scale 2` | `font-out/font-24f-demo.png` | **清晰可辨**「等級經驗生命氣力金錢」 |
| `render "等級經驗生命氣力金錢" --size 16 --scale 4` | `font-out/font-16f-demo.png` | 同上（16F） |
| `render "王進林沖宋江武龍關西之虎" --size 24` | `font-out/font-24f-names.png` | 6 个人名全部正确 |
| `render --text-file narration0.txt --size 24`（真实旁白第 0 段，55 字） | `font-out/font-narration-24f-2line.png` | 整段可读：「前方有個史家莊，莊主史太公是個樂善好施的人…人稱「九紋龍」史進。」（样例文件为便于阅读在第 28 字后插入了一个换行，原串无换行） |
| `sheet --size 16 --start 0 …` | `font-16f-sheet-000.png` | 前 240 个码位（Big5 符号区）排列与 Big5 顺序一致 |
| `sheet --size 16 --start 471 …` | `font-16f-sheet-han.png` | 汉字区起始（「一乙丁七…」）正确 |
| 16F 未分配码位字形 | `font-16f-unassigned.png` | 159 个西里尔字母（§4.3） |

### 7.3 与原版截图对比 [观察 + 推断]

`水浒传之梁山好汉修改器\必杀技\save0——学习前.png`（1,177×927，游戏窗口被放大约 1.8× 的截图）里状态面板文字：

```
武龍 / 渾名 關西之虎 / 等級 1 / 經驗 0/100 / 生命 108/108 / 氣力 109/109 / 狀態 正常
攻擊 68 / 防禦 41 / 命中 84 / 敏捷 50 / 必殺 15 / 移動 5 / 金錢 50
```

对比图：`font-out/font-compare-screenshot.png`（上=截图裁剪，下=本工具 24F 渲染）。

- **字形结构一致**：等級/經驗/生命/氣力/狀態 的笔画骨架与 24F 渲染一致（同为新細明體血统）。`[观察]`
- 无法逐像素相等：① 截图是 ~1.8× 重采样的窗口截图，本身有插值模糊；② 原版那台机器可能是中文 Windows，CJK 走 GDI 而非 STDFONT（§2.3）。`[推断]`
- 需要澄清的一点：截图里的面板**标签**（等級/經驗/渾名/攻擊/防禦/命中/敏捷/必殺/移動/裝備物品/行動）在 exe 与 Data 全部文件的 Big5 字节里都搜不到（只有「生命/氣力/金錢/攻擊/防禦/移動/狀態/回合」作为消息串存在），`[推断]` 它们是 **PANEL.LIB 里的预渲染图**，不是运行期文字；`[未知]` 需解 PANEL.LIB 确认（本任务未做）。
- 面板里**数字**（1、108、68…）是 ASCII，原版由 GDI Arial 绘制，STDFONT 里没有。`[观察]`

---

## 8. 对 Win11 重实现的结论（D5「STDFONT 2× 点阵放大」）

1. **可行性确认**：16F/24F 都能按公式 1:1 取出并渲染，2× 最近邻放大就是 `draw_glyph(..., scale=2)`，无需重采样。`[观察]`
2. **ASCII 要另配**：STDFONT 只含 Big5 双字节字形。原版 ASCII 走 `CreateFontA("Arial")` + `GetGlyphOutlineA(1bpp)`。重实现建议：① 用 GDI 的 `Arial`/`細明體` 以同像素高度渲染 ASCII（与原版一致）；或 ② 内置一套 16×16/24×24 点阵 ASCII，避免系统字体依赖。注意还有一套 **Big5 全角 ASCII**（`0xA2AF..` ０-９、`0xA2CF..` Ａ-Ｚ 等）在字库里，可直接用。
3. **字号映射**：原版 `size<24 → 16F(强制 16px)`、`size≥24 → 24F(强制 24px)`；不要以为请求 32 就画 32 px。
4. **布局参数**（原版硬编码，建议照抄）：CJK 贴图 `(x, y-16)`；CJK 步进 = 字高（全角）；ASCII 贴 `(x, y)`；空格步进 = size/2；换行 `y += size`、x 复位；`\r` 跳过不占宽。
5. **颜色 = 调色板索引**（0 = 透明）。单位名 15/8/12（队别 0/1/2）。
6. **24F 残缺**：7108 字，罕用区每 lead 只有 16..54 字；渲染游戏正文/旁白建议用 16F（覆盖率接近 100%），只有确实需要大字且字在 24F 里时才用 24F，并做 fallback。
7. **UI 标签不是字库画的**：等级/經驗等固定标签应是 PANEL.LIB 预渲染图（待确认），不要把字库当标签来源。

---

## 9. 未解 / 未知

| 编号 | 项 | 缺什么才能定 |
|---|---|---|
| F1 | 24F 为何只收 7,108 字（生成工具/设计意图） | 需要 24F 的生成脚本或原始字体工具链（不可得），只能统计定性 |
| F2 | `0xC7FD..0xC8FE` 159 个西里尔字形的 Unicode 映射 | 需要该 Big5 扩充区 mapping 表（倚天/ETen 扩展表）或游戏内使用点 |
| F3 | 面板固定标签（等級/經驗/渾名/…) 的来源 | 解 PANEL.LIB 结构并定位对应 sprite；本文只在所有 Big5 数据里确认「不是文本」 |
| F4 | 原版截图那次运行到底走 GDI 还是 STDFONT | 需要那台机器的 Windows 语言设置（`GetSystemDefaultLangID()` 返回值）或调试器断点 |
| F5 | `+0x13`（CJK 上移 16）在 GDI 模式下的取值 | 需确认 `FUN_0041dbe0`（基类构造）是否把它初始化为 0x10；本任务的点阵路径里由 `FUN_0041dc30` 明确写 0x10 |
| F6 | 文字颜色索引 15/8/12 分别对应的 RGB | 需 `DEFAULT.PAL` 查表 + 实机取样；本任务未展开 |

---

## 10. 证据清单（REA 操作，地址均为 VA）

| 证据 | 操作 | 内容 |
|---|---|---|
| 路径串 | `read_bytes 0x446040 len 448` | `data\stdfont.24f`、`data\stdfont.16f`；`新細明體 `（`B7 73 B2 D3 A9 FA C5 E9 20`）、`Arial` |
| 掩码表 | `read_bytes 0x445F9C len 128` | `u16[16]`=8000..0001、`u32[24]`=00800000.. |
| 字体构造 | `analyze_function FUN_0041dc30` + `procedure_pseudo_code FUN_0041dc90` | 选 16F/24F、GDI 双路径、对象字段与 malloc 大小 |
| 文件读入 | `procedure_pseudo_code FUN_0041d990` | 打开→取长→malloc→`*font=buf`→整读 |
| 取字/解码 | `procedure_pseudo_code FUN_0041ddf0` | Big5 索引公式、159/步进、逐行掩码展开 |
| 量/画 | `procedure_pseudo_code FUN_004232b0 / FUN_00422e60 / FUN_00422d50` | 状态机、CJK 上移 0x10、透明 blit |
| 字体对象/换字号 | `procedure_pseudo_code FUN_00422c50 / FUN_00421c90 / FUN_004218a0` | 0x56 B 对象、颜色字段、默认全局字体 |
| 透明拷贝 | `procedure_pseudo_code FUN_00424b28` | 源 0 跳过 |
| 资源加载入口 | `resolve_containing_procedure 0x4126A1` → `FUN_004126a0`；`read_bytes 0x412680` | 11 条资源 + 字体对象的构造参数（size 0x14） |
| 调用点 | `procedure_callers FUN_00422c50` + `E8` 扫描 | 12 处；采样 size 0x10/0x20 |
| 旁白语料 | 静态读 `PTR_DAT_004439D8`（19 条 char*）+ cp950 解码 | 1,027 字覆盖检查 |

---

## 11. 产物

| 文件 | 说明 |
|---|---|
| `ShuiHu-Re/ShuiHu-字体格式.md` | 本文件 |
| `ShuiHu-Re/tools/font-dump.py` | 纯标准库解码/渲染工具（info/render/sheet/glyph/lookup） |
| `ShuiHu-Re/tools/font-out/font-24f-demo.png` | 「等級經驗生命氣力金錢」24F 渲染 |
| `ShuiHu-Re/tools/font-out/font-16f-demo.png` | 同上 16F |
| `ShuiHu-Re/tools/font-out/font-24f-names.png` | 「王進林沖宋江武龍關西之虎」 |
| `ShuiHu-Re/tools/font-out/font-narration-24f-2line.png` | 真实游戏旁白第 0 段整段（输入样例 `font-out/narration0.txt`） |
| `ShuiHu-Re/tools/font-out/font-glyph-deng-24.png` | 单字「等」24F 8× 放大（字形细节） |
| `ShuiHu-Re/tools/font-out/font-color-demo.png` | 「武龍 攻擊68」16F，演示前景/背景色参数与 ASCII 占位框 |
| `ShuiHu-Re/tools/font-out/font-compare-screenshot.png` | 原版截图 vs 24F 渲染对比 |
| `ShuiHu-Re/tools/font-out/crop-name-big.png` / `crop-level-tight.png` / `crop-atk-big.png` | 原版截图裁剪（对比用素材） |
| `ShuiHu-Re/tools/font-out/font-16f-sheet-000.png` / `font-16f-sheet-han.png` / `font-24f-sheet-000.png` | 码位区间点阵大图 |
| `ShuiHu-Re/tools/font-out/font-16f-unassigned.png` | 16F 扩充区 159 个西里尔字形 |

---

## 12. 变更记录

| 日期 | 版本 | 变更 |
|---|---|---|
| 2026-11-16 | v1.0 | 首版：定位字体文件与加载链；从 `FUN_0041ddf0` 确认 Big5→字形公式与 1bpp 展开；给出字体/文本对象字段与完整取用链；统计字符集（16F 13,908 / 24F 7,108 / 西里尔扩展 159）；纯标准库工具 `font-dump.py` 渲染「等級經驗生命氣力金錢」「王進林沖宋江武龍關西之虎」与真实旁白；与实机截图做字形对比 |
