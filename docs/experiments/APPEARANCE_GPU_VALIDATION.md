# 外観・形状 GPU Runtime の検証（一般 Unity）

状態: **事前登録**（2026-11-26、測定前にコミット）。結果は §5 に追記する。VRChat クライアントでの結果ではない。

- 対象コード: `Packages/jp.vlat.core/Runtime/Shaders/KakudollViewDependent.cginc`（形状 S1 + S5、外観 LUT）、
  `KakudollViewDependentToon.shader`、`Runtime/KakudollGpuRenderer.cs`（毎フレームの頭部行列と Q）、
  `Editor/Build/KakudollGpuCompiler.cs`（delta texture・LUT・Material/Mesh 複製）。比較対象は CPU 参照（`AppearanceEvaluator`、
  `KeyformReferenceEvaluator`）と CPU Runtime（`VlatAppearanceBinder`、`KakudollViewDependentPlayer`）。
- 試験コード: `Packages/jp.vlat.core/Tests/EditMode/Experiments/KakudollGpuValidationTests.cs`（`[Category("Experiment")]`）。
  環境変数 `KAKUDOLL_EXPERIMENT_OUT` があれば CSV と JSON をそこへ書く。結果は `experiments/AppearanceGpu/results/<日付>-<Unity>/` に保存し、
  `scripts/check_appearance_gpu_results.py` が CSV から判定を再計算する。
- 環境: Unity 2022.3.62f3（製品の試験環境）、Windows、D3D11、RTX 3060 Ti、Editor の batch mode。

## 1. 問いと判定基準（測定前に固定）

| ID | 問い | 判定（PASS の条件） | 根拠 |
|---|---|---|---|
| G1 | 製品 Shader の形状（毎フレームの Q、rootBone ≠ Head）が CPU 参照（double の LBS）に一致するか | 頭部剛体頂点の最大誤差 ≤ **0.1 mm**（全 Yaw・全姿勢） | E1 と同じ閾値。E1 は Q を焼いた静的校正、今回は C# が Q を渡す |
| G1-n | 支持区間の外で、形状なしの描画と同じか | 差 ≤ **1e-6 m** | 中立は位置を変えない |
| G1-x | 頭部以外の Bone に weight を持つ頂点は GPU で動かさず、ビルド報告に数が出るか | 動いた頂点 0、報告の数 = 生成時の数 | K-042 |
| A1 | LUT（256 標本、RGBAHalf、bilinear）の値が CPU 参照に一致するか（色・数値・不透明度） | 最大絶対誤差 ≤ **2e-3**（値域 0〜2 の試験トラック、0.1° 刻み 3600 点） | 標本間隔 1.41°、キー間隔 ≥ 30° の smoothstep の線形補間誤差 ≈ h²/8·max|f''| ≤ 1.7e-3 と、half の丸め 1e-3 未満から |
| A1-1024 | 1024 標本ではどうなるか | 記録（予測: ≤ 5e-4） | 補間誤差は標本数の 2 乗で減る |
| A2 | 可視性の切り替え角度 | CPU の切り替え角度から **±(180/N + 0.01)°** 以内（N=256 で ±0.71°） | 最近傍の標本で読むため、誤差は標本間隔の半分まで |
| A3 | 同じフレームで 3 台の Camera（Yaw 0°・45°・90°）が、それぞれの角度の外観と形状になるか（GPU） | 各 Camera の値が自分の CPU 参照に対し A1・G1 の閾値内 | C# を Camera の間に挟まない |
| A4 | CPU Runtime の per-camera mode（`Camera.onPreCull` で外観を適用）が Camera ごとの外観になるか | 各 Camera の中心画素が自分の期待色から 2/255 以内 | Editor の `Camera.Render` 連続呼び出しでの確認。実フレームの複数 Camera は NOT RUN として別に記録 |
| A5 | CPU Runtime の single camera mode | 記録（予測: 全 Camera が評価 Camera の外観になる） | 設計どおりの制約を数値で残す |
| P1 | GPU の追加コスト | 記録（中央値・分散・P95 を 5 回 × 200 描画で。ウォームアップ 20 描画） | 閾値を置かない。E1 の測り方を製品 Shader で繰り返す |
| P2 | CPU Runtime の C# コスト | 記録（`VlatAppearanceBinder.Apply` の 1 回あたり µs、トラック 8・32・64 本、GC byte） | 定常 GC 0 byte は PASS/FAIL で判定する |

INCONCLUSIVE とする条件: 読み戻しが失敗した（全 texel が 0）、または Camera の描画で Unity がエラーを出した。

## 2. 試験体（合成、第三者素材なし）

Root → Hips → Spine → Neck → Head。顔の Mesh（球、約 3,000 頂点、2 submesh）。前面は Head 100%、下部は Head と Neck の blend（剛体でない）。
Renderer の rootBone は Hips（object 空間が頭部と一緒に動かない条件で、毎フレームの Q を試す）。姿勢は Head の回転 4 種（0°、
Yaw 35°、Pitch −20°、Roll 25° + Yaw −50°）。Keyform はキー 3（−60°、0°、60°）、支持区間 [−120, 120]、最大 8 mm。
外観トラック: 可視性（slot 1、[40, 140] で 90° に非表示）、不透明度（slot 1、[−150, −30]、−90° で 0.25）、
主色 multiply（slot 0、[−90, 90]、±45° で (0.8, 0.7, 0.75, 1)）、影色 override（slot 0、[0, 180]、90° で (0.2, 0.1, 0.3, 1)）、
輪郭線幅 multiply（slot 0、[−180, 0]、−90° で 2.0）。

## 3. 読み戻し

形状: GPU Mesh を点トポロジーで複製した SkinnedMeshRenderer（同じ Bone）を、試験用 Shader（製品の `KdDeform` を include）で
頂点 ID の texel に描き、world 位置を RGBAFloat で読む。CPU 参照は `Σ w_i (B_i P_i)(p + D)` を double で計算する。
外観: 同じ点 Mesh で、頂点 ID ごとに LUT の行を割り当てて `KdLut` の値を書く。視点は読み戻し用 Camera の位置で決まる。

## 4. 既知の制約（判定の対象外）

- VRChat、lilToon、VR の左右での確認は対象外（NOT RUN）。
- 実フレームの複数 Camera での CPU per-camera mode（A4 の PlayMode 版）は NOT RUN。
- GPU の時間は Editor batch mode の値で、Player の値ではない。

## 5. 結果

（測定後に追記する）
