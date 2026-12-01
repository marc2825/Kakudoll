# 外観・形状 GPU Runtime の検証（一般 Unity）

状態: **測定済み**（事前登録は 2026-11-26 の測定前にコミット: 37f422a（main では 5296d59。[対応表](COMMIT_MAP.md)）。結果は §5）。VRChat クライアントでの結果ではない。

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

2 回の記録がある。どちらも上書きしない。

- 1 回目 [`results/2026-11-26-unity2022.3.62f3/`](../../experiments/AppearanceGpu/results/2026-11-26-unity2022.3.62f3/verdicts.txt)（commit 6b5185b のコード）
- 2 回目 [`results/2026-11-26-unity2022.3.62f3-r2/`](../../experiments/AppearanceGpu/results/2026-11-26-unity2022.3.62f3-r2/verdicts.txt)
  （commit f8482f2 のコード。デモの CPU/GPU 比較で見つかった 2 つの不具合を直したあと。デモの比較 I5 を含む）

`scripts/check_appearance_gpu_results.py` が CSV から判定を再計算し、`verdicts.txt` と一致するかを license-free checks で確かめる。

| ID | 判定 | 値（2 回目） | 閾値 |
|---|---|---|---|
| G1 | **PASS** | 最大 0.00363 mm（4 姿勢 × 41 Yaw、rootBone = Hips、毎フレームの Q） | 0.1 mm |
| G1-n | **PASS** | 支持区間の外で 6.3e-13 m | 1e-6 m |
| G1-x | **PASS** | 剛体でない 480 頂点は動かない。ビルド報告も 480 | 0 頂点 |
| A1 | **PASS** | 256 標本で 5.7e-4（1 回目 5.4e-4） | 2e-3 |
| A1-1024 | 予測どおり | 4.5e-4（half の丸めが残る） | 予測 ≤ 5e-4 |
| A2 | **PASS** | 256 標本 0.40°、1024 標本 0.10° | 0.71°、0.19° |
| A3 | **PASS** | 同じフレームの 3 台: 外観 3.0e-4、形状 0.0036 mm | A1・G1 と同じ |
| A4 | **PASS** | per-camera mode: 0° は白、90° は赤（各 Camera が自分の角度） | 2/255 |
| A5 | 予測どおり | single camera mode: 両方の Camera が評価 Camera（0°）の白 | 記録 |
| P1 | 記録 | render + 同期の中央値: フックあり 538 µs、なし 526 µs（5 回の範囲が重なる） | 記録 |
| P2 | 記録 / **PASS** | Apply 1 回: 8 本 2.1 µs、32 本 5.2 µs、64 本 7.6 µs。定常 GC 0 byte | GC 0 |
| I5 | **PASS** | デモを CPU と GPU で描いた差: 12 視点で平均 0.0008/255 以下、99 パーセンタイル 0、最大 1 画素 32/255 | 平均 2、p99 32 |

P1 は測り方の分解能が足りず、フックの GPU コストは分からなかった（INCONCLUSIVE として扱う）。E1 の GPU タイムスタンプの値（7 万頂点で +4〜5 µs）が今の目安。

### 測定の途中で直したこと（判定の閾値は変えていない）

| 回 | 起きたこと | 原因 | 対応 |
|---|---|---|---|
| try1 | コンパイルエラー | 試験コードの using 漏れ | 修正 |
| try2 | 3 試験が例外 | **製品の不具合**: Compiler が 1 成分のチャンネルに 4 成分の作業配列を渡し、`AppearanceEvaluator.Resolve` が元の値の配列の外を読んだ | Compiler を直し、`Resolve` は成分数を超えて書かないようにした |
| try2 | A4 が失敗 | 試験の不備: Quad の表が Camera の反対を向き、後ろの顔が写った | 試験の配置を直した |
| try3 | G1-x の数が違う | 試験の不備: 差分 0 の頂点も数えていた | 報告と同じ定義（0 でない差分）にした |
| try4 | 姿勢 1〜3 で 72 mm | 試験の不備: Edit Mode では Bone を動かしても `Camera.Render` の間で再 skin されない（姿勢 0 は 0.0036 mm） | 読み戻し用 Renderer に `forceMatrixRecalculationPerRender` |
| デモ 1 | p99 38/255 | **製品の不具合 2 件**: LUT の色を Linear に変換していなかった（GPU の影色が明るい）、輪郭線の pass が LUT の最終値に Material の幅をもう一度掛けていた | Compiler と Shader を直し、全試験を 2 回目として記録 |
| デモ 2 | CPU の形が 1 視点遅れる | 試験の不備: BlendShape の重みを変えても Edit Mode の `Camera.Render` の間で再 skin されない（実フレームでは LateUpdate の後に skin される） | 比較の描画だけ `forceMatrixRecalculationPerRender` |

### 分かったこと

- C# で毎フレーム Q を渡せる一般 Unity では、rootBone を頭部に合わせなくても S1 の形状が成り立つ（rootBone = Hips で 0.0036 mm）。
  VRChat では C# がないので、この方法は使えない（静的校正と Head 子 Proxy が必要、未確認）。
- LUT 256 標本で外観の値の誤差は 6e-4 以下、可視性の切り替えは 0.4° 以内。1024 標本にしても値の誤差は half の丸めで頭打ち。
- 視点の計算を Shader に置けば、同じフレームの複数 Camera でそれぞれの角度になる。CPU Runtime の外観は onPreCull で Camera ごとにできるが、
  形状（BlendShape）はできない設計にした。
