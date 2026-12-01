# v0.4 の検証（一般 Unity）: Pitch・法線差分・テクスチャ・深度オフセット・lilToon

状態: **測定済み**（2026-12-01）。VRChat クライアントでの結果ではない。
環境: Unity 2022.3.62f3、Windows、D3D11、Editor の batch mode。lilToon 2.3.4・NDMF 1.15.1 を入れた試験用プロジェクト（Windows の TEMP）。
保存した結果: [`experiments/ViewEditingV04/results/2026-12-01-unity2022.3.62f3/`](../../experiments/ViewEditingV04/results/2026-12-01-unity2022.3.62f3/verdicts.txt)、
判定の再計算: `scripts/check_view_editing_v04_results.py`（license-free checks）。

## 1. 判定の基準

閾値は試験コード（`KakudollGpuV04ValidationTests`・`KakudollLilToonTests`）の定数として、最初の測定の前に書いた（commit 9f02116 に含まれる。main では 1ef949d、[対応表](COMMIT_MAP.md)）。
測定のあとで閾値は変えていない。§3 に、測定の途中で直したこと（試験の不備と製品の不具合）を残す。

| ID | 問い | 判定 | 根拠 |
|---|---|---|---|
| G1-P | Pitch の格子の形状（Yaw 3 列 × Pitch 2 段、毎フレームの Q、rootBone = Hips）が CPU 参照（double の LBS）に一致するか | 頭部剛体の頂点で最大 **0.1 mm** | G1 と同じ |
| N1 | 法線差分を適用した法線の向きが CPU 参照（`normalize(R (n + Δn))`）に一致するか | 最大 **0.5°** | Δn の half の丸め（相対 1e-3 → 約 0.06°）の約 8 倍 |
| N2 | 法線差分が効いている頂点で、接線は新しい法線に直交し、長さを保つか | 内積 **2e-3** 以下、長さの相対変化 **2e-3** 以下 | 正規化と half の丸め |
| A1-P | Pitch を使う LUT（Yaw 256 × Pitch 91 標本、bilinear）の値が CPU 参照に一致するか（色・数値・テクスチャの crossfade の重み・深度オフセット） | 最大絶対誤差 **5e-3** | Pitch の補間誤差 0.75Δ(h/L)²（h = 2°、L ≥ 40°、Δ ≤ 1）≈ 1.9e-3 + Yaw の 1.7e-3 + half 1e-3 |
| A2-P | 最近傍で読む行（可視性・輪郭線の表示・テクスチャの switch）が、最も近い標本の角度での CPU 参照と一致するか | 差 **1e-3** 以下（0/1・one-hot は half で厳密） | 最近傍の定義どおり |
| R1 | renderQueue トラックを GPU の Compiler が未対応として報告するか | 報告がある | K-057 |
| L0〜L5 | lilToon の拡張版（[LILTOON_INTEGRATION.md](../product/LILTOON_INTEGRATION.md) §4） | 同書のとおり | |

試験体はすべて合成（頭部の球。第三者の素材を使わない）。視点は Yaw 8 × Pitch 8（形状）、Yaw 29 × Pitch 11（LUT）。

## 2. 結果

| ID | 判定 | 値 | 閾値 |
|---|---|---|---|
| G1-P | **PASS** | 最大 0.00401 mm | 0.1 mm |
| N1 | **PASS** | 最大 0.0074° | 0.5° |
| N2 | **PASS** | 内積 9.4e-8、長さ 2.1e-7 | 2e-3 |
| A1-P | **PASS** | 最大 9.5e-4 | 5e-3 |
| A2-P | **PASS** | 不一致 0 | 1e-3 |
| R1 | **PASS** | 「GPU Runtime では Render Queue を視点ごとに変えられません」と報告 | — |
| L0 | **PASS** | lilToon の 7 種の Shader に拡張版があり、コンパイルエラーなし | — |
| L1 | **PASS** | 支持区間の外の形状だけの文書・適用を止めた状態で、元の lilToon と画素の差 0 | 0 |
| L2 | **PASS** | 外観トラックのある文書を支持区間の外から見て、差 0 | 1/255 |
| L3〜L5 | **PASS** | 0°・45°・90°・−60° で、拡張版（GPU）と元の lilToon + CPU Runtime の差は平均 0〜0.0008/255、最大 1/255。効果のない描画との差は平均 7.7〜22.0/255（効果が出ていることの確認） | 平均 2、p99 32 |

同じ回に、既存の試験（G1 0.00363 mm、A1 5.7e-4、A2 0.40°、I5 のデモの CPU・GPU 比較など）も全件 PASS（EditMode 520 件）。
lilToon・NDMF のない試験用プロジェクトでも EditMode 506 件がすべて PASS（lilToon・NDMF の試験はコンパイルされない）。

## 3. 測定の途中で直したこと（閾値は変えていない）

| 回 | 起きたこと | 原因 | 対応 |
|---|---|---|---|
| 1 | G1-P・N1 が NaN のまま「PASS」と記録された | **試験の不備**: NUnit の比較は NaN を全ての数より小さいとみなすため、`NaN <= 閾値` が通った | NaN を先に拒否する assert を足した |
| 2 | G1-P・N1 が NaN | **製品の不具合**: 球の極の頂点は法線の長さが 0（面積 0 の三角形だけに接する）で、Compiler が `1/‖n_bind‖` = ∞ を掛けて NaN を焼いた | 法線（または接線）の長さが 0 の頂点を GPU の対象外にし、ビルド報告に数を出す（`excludedDegenerateVertices`） |
| 2 | N2 の内積が 1.0 | **試験の不備**: 試験体の Mesh に UV がなく、`RecalculateTangents` の接線が退化していた | 試験体に UV を足し、N2 は bind 時の接線の枠が正しく、法線差分が効いている頂点で見る |
| 3 | lilToon の拡張版がマゼンタで描かれ、L1〜L5 が FAIL | **製品の不具合**: `appdata` は lilToon の pass の include で定義されるため、`custom_insert.hlsl` の関数の引数に使えない。`Shader.isSupported` は pass のコンパイルエラーを見ないので L0 が見逃した | 頂点のフックに各成分を渡す形にした。拡張版を探すときにコンパイルエラーを確かめ（`ShaderUtil.GetShaderMessages`）、あれば参照 Shader で描いて警告する。L0 もエラーを確かめる |

## 4. 分かったこと

- Pitch の格子は、Yaw だけの文書と同じ精度（0.004 mm）で GPU に載る。Yaw だけの文書の delta texture・LUT の配置は v0.3 と同じ（Pitch 標本 1）。
- 法線差分は GPU で 0.01° 未満の向きの差で、接線の直交化も正しい。表情 BlendShape が法線を変える頂点と同時に効く場合は未検証（ビルド報告で警告）。
- lilToon の拡張版は、効果のない状態で元の lilToon と画素単位で一致し、効果のある状態で CPU Runtime（元の lilToon + MaterialPropertyBlock・BlendShape）と一致する。
- 実在のアバター（商用）での確認: [REAL_AVATAR_V04.md](REAL_AVATAR_V04.md)。
