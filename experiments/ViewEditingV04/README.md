# v0.4 の検証（一般 Unity、Pitch・法線差分・テクスチャ・深度オフセット・lilToon）

判定の基準と結果: [docs/experiments/VIEW_EDITING_V04_VALIDATION.md](../../docs/experiments/VIEW_EDITING_V04_VALIDATION.md)。
試験コード: `Packages/jp.vlat.core/Tests/EditMode/Experiments/KakudollGpuV04ValidationTests.cs`、
`Packages/jp.vlat.core/Tests/EditMode/Integrations/LilToon/KakudollLilToonTests.cs`（lilToon があるプロジェクトだけ）。

| folder | 内容 |
|---|---|
| `results/2026-12-01-unity2022.3.62f3/` | Unity 2022.3.62f3、Windows、D3D11、lilToon 2.3.4・NDMF 1.15.1 を入れた試験用プロジェクトで、EditMode を全件（520 件）実行したときの CSV と JSON。試験体はすべて合成で、第三者の素材を含まない |

`python3 scripts/check_view_editing_v04_results.py experiments/ViewEditingV04/results/2026-12-01-unity2022.3.62f3` が CSV から判定し直し、
保存した `verdicts.txt` と一致するかを確かめる（license-free checks に含む）。
