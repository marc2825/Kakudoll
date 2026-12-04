# GPU Runtime の形状の頑健性（一般 Unity）

判定の基準と結果: [docs/experiments/GPU_ROBUSTNESS.md](../../docs/experiments/GPU_ROBUSTNESS.md)。
試験コード: `Packages/jp.vlat.core/Tests/EditMode/Experiments/KakudollGpuRobustnessTests.cs`、
`Packages/jp.vlat.core/Tests/EditMode/Integrations/LilToon/KakudollLilToonTests.cs` の `GeometryHook_CoverageMatchesCpuRuntime`（lilToon があるプロジェクトだけ）。

| folder | 内容 |
|---|---|
| `results/2026-12-02-unity2022.3.62f3/` | Unity 2022.3.62f3、Windows、D3D11、lilToon 2.3.4・NDMF 1.15.1 を入れた試験用プロジェクトで、`KakudollGpuRobustnessTests` と `KakudollLilToonTests` を実行したときの CSV と、試験が記録した値（`measurements.txt`）。試験体はすべて合成で、第三者の素材を含まない |

`python3 scripts/check_gpu_robustness_results.py experiments/GpuRobustness/results/2026-12-02-unity2022.3.62f3` が CSV から判定し直し、
保存した `verdicts.txt` と一致するかを確かめる（license-free checks に含む）。
