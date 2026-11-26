# AppearanceGpu — 外観・形状 GPU Runtime の検証（一般 Unity）

事前登録と結果は [docs/experiments/APPEARANCE_GPU_VALIDATION.md](../../docs/experiments/APPEARANCE_GPU_VALIDATION.md)。
試験コードは製品パッケージの `Packages/jp.vlat.core/Tests/EditMode/Experiments/`（`[Category("Experiment")]`）にあり、
製品の Shader・Runtime・Compiler をそのまま使う。実行例（Windows の隔離コピーで、製品プロジェクトは開かない）:

```
export KAKUDOLL_EXPERIMENT_OUT='C:\...\results\appearance-gpu-final'; export WSLENV="$WSLENV:KAKUDOLL_EXPERIMENT_OUT"
python3 scripts/run_editor_1e.py --stage <TEMPの隔離コピー> --label appearance-gpu-final --mode EditMode \
  --filter "VLat.Tests.Edit.KakudollGpuValidationTests"
python3 scripts/check_appearance_gpu_results.py experiments/AppearanceGpu/results/<dir>
```

`results/` は上書きしない。VRChat クライアントでの結果ではない。
