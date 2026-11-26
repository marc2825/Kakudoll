# E1・E2・C3 事前登録 — Unity GPU Keyform 最小実験と Skinning 後の法線・接線の実測

記録日: 2026-11-26（Unity での測定前にコミット。測定後に閾値・仮説を変更しない）。
E0（NumPy）の結果は [docs/experiments/SKINNING_METHOD_COMPARISON.md](../../docs/experiments/SKINNING_METHOD_COMPARISON.md)。

## 環境（予定）

Unity 2022.3.22f1（既存 VRChat 実験と同じ）、Built-in RP、Windows 11、D3D11、NVIDIA GeForce RTX 3060 Ti。
新規 TEMP プロジェクト（リポジトリと既存プロジェクトは開かない）。VLat.Core のソースを無変更で複製し、
`KeyformDocumentBuilder` → `VlatSerializer.Save/Load` → `KeyformReferenceEvaluator` で期待差分を作る。
PlayerSettings.gpuSkinning の on / off。Editor（batch）に加え、E2 と性能は Windows Player でも測る。
2022.3.62f3 は使わない（使った場合は別の結果として記録する）。

## 参照解

`x_ref = Σ_i w_i (B_i(t) P_i)(p + e·w_e + D)` を C# の double で計算する（D は Core の参照評価器、B_i は Transform の
localToWorldMatrix、P_i は Mesh.bindposes、e は BlendShape の位置差分）。視点の Yaw は、正準 Head frame（Head の子 Proxy）の
`InverseTransformPoint(camera)` から CPU で独立に求める。GPU の値は頂点 ID ごとに float RenderTexture で読み戻す
（既存 `RealAvatarVertexProbe` と同じ方式）。

## E1（S1 + S5）の仮説と合格基準

| ID | 仮説 | 合格基準 |
|---|---|---|
| G1-1 | 頭部剛体頂点で、S1 + delta texture の GPU world 位置が参照解に一致する。条件: Head 軸 2 種（正準 / 軸ずれ）、姿勢（rest、Head 回転、Neck+Head、Body 回転、表情 100%、アバタースケール 0.5・2・1e-4）、Yaw（キー上、中間、支持区間外、境界）、GPU skinning on / off、RGBAFloat / RGBAHalf、Load 2 回 / bilinear 1 回、配置（頂点 ID 直接・UV の compact index・並べ替え） | 全条件で最大誤差 ≤ 0.1 mm |
| G1-2 | キー上の Yaw でキー差分を再現する | ≤ 0.1 mm |
| G1-3 | 支持区間の境界とキー境界で連続（境界 ±0.001° の GPU 位置差） | ≤ 0.1 mm |
| G1-4 | 支持区間外では差分 0（OFF Material の GPU 位置と一致） | ≤ 1e-5 m |
| G1-5 | ±180° をまたぐ支持区間（[120, 240]、キー 150・180・210）で参照解に一致 | ≤ 0.1 mm |
| G1-6 | 元の Mesh・Material を変更しない（全頂点属性・BlendShape・bindpose・Material の指紋） | 前後で一致 |
| G1-n1 | 負対照: σ を掛けない（bind 時の定数スケール）。スケール 0.5・2 で失敗する | > 0.1 mm |
| G1-n2 | 負対照: K を掛けない差分（軸ずれ Head）で失敗する | > 0.1 mm |
| G1-7 | Bilinear 版と Load 2 回版の差。報告書の主張「10 mm の差分で 0.02 mm 以下」を仮説として検証する。本検証の予測は「差は隣接キー差分の大きさ ‖Δd‖ に比例し、GPU の補間係数の量子化幅で決まる」 | 主張の検証: ‖Δd‖ ≤ 10 mm で差 ≤ 0.02 mm。予測の検証: 1 次元の texture で補間係数の量子化幅を直接測り、差がそれと ‖Δd‖ の積以下 |
| G1-8 | 同じフレームで 2 台以上の Camera が描くと、各 Camera の出力がその Camera の参照解に一致する（共有 Mesh・BlendShape weight の書き換えはしない） | 各 Camera ≤ 0.1 mm。かつ Camera 間で参照解が 1 mm 以上違う条件で、GPU 出力も同じだけ違う |

## 性能・メモリ（記録。G1-9 だけ合否あり）

- 頂点 1 万・7 万・13 万・20 万 × キー 3・5・9・16 × 影響頂点率 5・10・25・100%。GPU 時間は描画区間の GPU Recorder
  （使えなければ同期した wall clock）で、Keyform あり / なし（同じ Mesh、同じ頂点 Shader から差分処理を除いたもの）の差を測る。
- メモリは texture の実確保量（`Profiler.GetRuntimeMemorySizeLong`）と、両端の中立行・padding・追加 index を含む計算式。
- Core v0.2 の bin 上限（16 MiB）を超える条件は Core を通さず、性能だけを測る（精度の合否に使わない）。
- G1-9: Runtime 側の C# は毎フレーム何もしない設計なので、Windows Player の定常状態で Keyform のための managed 割り当ては 0 byte。
  CPU 時間は「描画スレッドの frame 時間の Keyform あり / なし差」を記録する（ROADMAP の目安 0.3 ms と比べるが合否にしない。
  GPU 処理は CPU 時間ではない）。

## E2（P2 の実測）の仮説と合格基準

| ID | 仮説 | 合格基準 |
|---|---|---|
| G2-P1 | SkinnedMeshRenderer の model 行列は `TRS(rootBone.position, rootBone.rotation, 1)`（H1）。FBX 風の Armature スケール 100 でも同じ | 全成分差 ≤ 1e-5（H2 なら H2 として記録） |
| G2-P2 | 頂点シェーダーが受け取る normalOS・tangentOS.xyz は、位置と同じ線形変換 `G (n + w_e Δn)` で、正規化も逆転置もない。tangent.w は保存される | 全頂点で `‖n_gpu − G n‖ ≤ 1e-5 · max(1, ‖G n‖)`、t も同じ、w は完全一致 |
| G2-σ | 単一 Bone の剛体頂点、正の一様スケールで `‖n_gpu‖ / (c ‖n‖) = 1 ± 1e-4` | 全頂点 |
| G2-blend | 複数 Bone の頂点でも G2-P2 が成り立つ（法線長は c に一致しなくてよい） | G2-P2 と同じ |
| G2-zero | Head スケール 1e-4・0 で normalOS・positionOS に NaN / Inf が出ない | 0 件 |
| G2-path | gpuSkinning 設定と実際の経路: `SkinnedMeshRenderer.GetVertexBuffer()` が得られるかを記録し、on / off で属性が一致するか | 記録（不一致は所見） |
| G2-player | Windows Player でも G2-P1・G2-P2 が同じ | 同上 |

G2-P2 が不成立なら、正規化・逆転置・その組合せのどれに一致するかを分類して記録し、C3 の S2・S3 を「前提不成立」とする。

## C3（S2・S3 の Unity PoC。G2-P2 が成立した場合のみ）

2 Bone の円柱（髪束）。Head と Hair の weight 0・0.25・0.5・1、相対回転 10・30・60°。
GPU から得た頂点ごとの誤差を、同じ Mesh・姿勢のデータを書き出して E0（NumPy）で計算した予測誤差と比べる。

| ID | 仮説 | 合格基準 |
|---|---|---|
| C3-1 | S1（Head-frame 近似）・S2・TBN（+スケール）の GPU 誤差が E0 の予測と頂点ごとに一致 | `|e_gpu − e_pred| ≤ 1e-5 m` |
| C3-2 | S3 は Unity 上でも厳密（接線に入れた区間差分が保存・変換される） | 最大誤差 ≤ 0.01 mm |
| C3-3 | S3 の変種で表情の接線差分を残すと失敗する（負対照） | > 0.1 mm |

## 判定の扱い

PASS / FAIL / NOT RUN / INCONCLUSIVE を区別する。ハーネス自体の失敗（例外・読み戻し欠損）は INCONCLUSIVE として
原因と最初の記録を残し、修正後の再実行と区別する。Unity での結果を VRChat での結果と書かない。
