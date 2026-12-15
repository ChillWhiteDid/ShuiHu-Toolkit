# archive_reference —— 历史参考实现（迁自 `ShuiHu-Re`）

本目录是 2026-11-28 从 `WorkingDir\ShuiHu\ShuiHu-Re\` **P0 增补迁移**过来的历史参考脚本/解码器/草图，
用于让 `doc\reverse\` 里的报告与专题（以及 `doccheck` 之类的文档工具）在旧目录归档后仍有可查的参考实现。

## 规则

1. **只读参考，不进构建链**：`build\*.bat` / `editor\*.sln` / 测试均不依赖本目录；不要把它当产品代码（新编辑器的数据层已是 C# 重写）。
2. **不改结论/逻辑**：发现结论有更新时，写在 `doc\editor\` 并注明出处，不要回改这里的脚本或 `doc\reverse\` 原文。仅允许为目录布局调整而改**路径常量**（2026-12-01 commit `e163d71` 改了 6 个脚本，见下表注）。
3. **历史工具可能有旧口径**：例如 `render-map.py` 用旧投影系数 45（后续定案是 46），不能拿它的输出当像素基准；`export-font.py` 依赖 Pillow（本机未装）。脚本里的数据目录仍是历史路径（`WorkingDir\ShuiHu\ShuiHu`、`ShuiHu-Re\`、`shuihu-edit\`）：`ShuiHu` 已更名 `ShuiHu_ORI`、`ShuiHu-Re`/`shuihu-edit` 已归档为 `_archive\*.zip`，直接运行需先把路径改到现行位置或解压归档。
4. **产物不在这里**：`out\` 的 CSV/PNG 与 `tools\panel-out|font-out` 证据图（P1）按 2026-11-28 决定未迁，留在归档包内（原 `ShuiHu-Re` 目录已于 2026-11-28 归档）。

## 文件清单（`SHA-256` 为当前文件核对值；2026-12-01 路径修复后已同步）

> 2026-12-01 commit `e163d71` 因 WorkingDir 目录布局只改了 6 个脚本的路径常量（`export-font.py`、`human-map-check.py`、`pab-parse.py`、`render-map.py`、`save-parse.py`、`save-records.py`），本表已按修改后的内容重新核对；迁移时（`dfcff5b`）的旧 SHA-256 可在 git 历史中查。

| 文件 | 字节 | SHA-256 | 迁自 |
|---|---:|---|---|
| `demo-patch-goods.ps1` | 1840 | `9F956E30BE3A1476F362647AC4C667579246320885DA3BF21AA6914FAC6792D6` | `ShuiHu-Re/demo-patch-goods.ps1` |
| `demo-patch-map.ps1` | 2045 | `A73CA54B1F7F31D9E8F5786684660F3EB499CA5F89643B98F390F626346127B4` | `ShuiHu-Re/demo-patch-map.ps1` |
| `doccheck.ps1` | 7186 | `87416F7723781DE12F7993BB1A1548777D6BD2AA6F5A769901BA1321CDE6FEFE` | `ShuiHu-Re/doccheck.ps1` |
| `draw_mockup.py` | 6399 | `2BCDF681D3E67C7984B3AAFCF3533B7B187662CEDFEBB69F91AEBA5309A4CA2A` | `ShuiHu-Re/design/draw_mockup.py` |
| `export-font.py` | 6155 | `1E5EF05EB763ECC4D34D9D1E08BEB592C61B18AC0310B593BE759FC695DE4C43` | `ShuiHu-Re/export-font.py` |
| `export-images.ps1` | 2842 | `154FA99AF67225378272003AED72EB3C0000DF006CE9458BD47088647145AA63` | `ShuiHu-Re/export-images.ps1` |
| `font-dump.py` | 19096 | `6DBAC614A8C8E250590385598FCEE90CB278EBCB3C46F9FFB5EA047CEF8955A8` | `ShuiHu-Re/tools/font-dump.py` |
| `human-map-check.py` | 6046 | `D0F91606FB19FED3F2694A718402688D504A537BF5CE3BD1B4CD8A064A998F68` | `ShuiHu-Re/human-map-check.py` |
| `image-fmt.ps1` | 4775 | `A35773880C4B5FD3182969EF440E37985049DD2C6C7DF6F3C9BDEFDE8DA735CE` | `ShuiHu-Re/image-fmt.ps1` |
| `map-fmt.ps1` | 8845 | `AE6B6FDA9DDD7FC718440F52EA2DCB5F6AE92C1501B048C98812F9F0C5A3A53C` | `ShuiHu-Re/map-fmt.ps1` |
| `pab-parse.py` | 13760 | `5E951EC811DBB46AB066EA81D5048A93AE412F914B53152E68A778DAABEDCBBA` | `ShuiHu-Re/pab-parse.py` |
| `panel-decode.py` | 20902 | `A268DE28EAD420B0F014E7B4A31FB25E1969B2AF88DD17F2BB9D231E2F737B8A` | `ShuiHu-Re/tools/panel-decode.py` |
| `parse-map.ps1` | 8393 | `0A3458B73443AF176E9E1EF48B7E6907FFA4F178ADB65ACA0562F22B348A7928` | `ShuiHu-Re/parse-map.ps1` |
| `parse-shuihu.ps1` | 3976 | `B975AA8027D17F6F561205FB661BFBCBA9C876386116A939A1F2500A0F36D99E` | `ShuiHu-Re/parse-shuihu.ps1` |
| `render-map.py` | 4624 | `51CBF5B25C9153242A5754061BECF108DB69EB032A31A004D5C4FF0337256CE7` | `ShuiHu-Re/render-map.py` |
| `save-edit.py` | 3973 | `BB2059B70C71705F2DDEB6F80699720574B88C0A13D34548511273D397F2FE72` | `ShuiHu-Re/save-edit.py` |
| `save-parse.py` | 4858 | `42AF3C3AB2184BFEF7FD2374B6820AE92D1485309AD6AD68E9534A112EDD513E` | `ShuiHu-Re/save-parse.py` |
| `save-records.py` | 4209 | `3BFF4F742DA5670579B615C5029EB55F3806BD10C9A5F8E7BA322445CED6E3B6` | `ShuiHu-Re/save-records.py` |
| `shuihu-fmt.ps1` | 9129 | `582021889A7F011B6AF264387A47ECEA29AD88C150CBF61E740FF2902077DFF2` | `ShuiHu-Re/shuihu-fmt.ps1` |
| `skill-balance.py` | 8760 | `42D9F16D38E751C9F77058D74089B015AB5982DB28D5A03DFB60ED34A1AB55BC` | `ShuiHu-Re/skill-balance.py` |
| `程序示意草图.png` | 111686 | `6728A1D26D644EF4A689F20F732C27E17CBA67E3C4490C8764FF5A76161CCF90` | `ShuiHu-Re/design/程序示意草图.png` |

## 来源与归档状态

- 来源：`%USERPROFILE%\Documents\Repository\REA\WorkingDir\ShuiHu\ShuiHu-Re\`（迁移前 211 文件 / 33.00 MiB）。
- 2026-11-28：三项目压缩归档已执行；原 `ShuiHu-Re` 目录已打包并删除。
- 原 `ShuiHu-Re` 目录已于 2026-11-28 归档并删除；**本目录是脚本/参考物的工作副本**，不需要再回旧目录找这些文件。

## 未迁项（2026-11-28 决定）

- P1（`out\` 产物 18 个 + `tools\panel-out|font-out` 证据图 29 张，约 6.56 MiB）：**不做**，需要时从归档包取。
- `归档\` 60 份历史快照、`报告审读清单.md`、`技能平衡表.md/.csv`、`目录盘点与清理建议.md`：不迁。
