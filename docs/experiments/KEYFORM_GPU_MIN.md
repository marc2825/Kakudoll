# Keyform GPU 最小実験（E1・E2・C3）

2026-11-26。ブランチ `spike/keyform-gpu-feasibility`。**Unity 2022.3.22f1 の Editor と Windows Player での測定**で、
VRChat クライアントでの結果ではない。VRChat での確認は [実機検証の手順](VRC_CLIENT_SESSION_GUIDE.md) に分けた。

- 事前登録: [`experiments/KeyformGpuMin/PREREGISTRATION.md`](../../experiments/KeyformGpuMin/PREREGISTRATION.md)（測定前にコミット）
- コード: [`experiments/KeyformGpuMin/`](../../experiments/KeyformGpuMin/README.md)
- 結果: [`results/2026-11-26-unity2022.3.22f1/`](../../experiments/KeyformGpuMin/results/2026-11-26-unity2022.3.22f1/checker_output.txt)
  （`scripts/check_keyform_gpu_results.py` が CSV から判定を再計算し、記録時の判定と一字一句一致するかを license-free checks で確かめる）
- 数理検証（E0）: [SKINNING_METHOD_COMPARISON.md](SKINNING_METHOD_COMPARISON.md)

## 1. 結論

| 問い | 答え（Unity 2022.3.22f1、D3D11、RTX 3060 Ti） |
|---|---|
| S1 + delta texture で Skinning 前の参照解を再現できるか | **できる。** 事前登録した全条件（軸ずれ Head、FBX 風 ×100、姿勢 10 種、アバタースケール 0.5・2・1e-4、表情 100%、±180° をまたぐ支持区間、7 万頂点、GPU skinning on / off、3 配置 × 2 形式 × 2 取得法）で最大 **0.077 mm**（閾値 0.1 mm） |
| 同じフレームの複数カメラで、それぞれの視点の形になるか | なる。2 台の誤差は 0.0005 mm 以下、カメラ間の差 7.6 mm は参照解の差と 0.0003 mm 以内で一致 |
| Skinning 後の法線・接線はどう届くか（P2） | **位置と同じ線形変換 G がかかり、正規化も逆転置もない**（相対 1e-6 以内）。model 行列は `TRS(rootBone 位置, 回転, 1)`（H1、成分差 0）。Editor と Player、GPU / CPU skinning で同じ |
| 報告書の σ = ‖n'‖ と K の扱いは正しいか | **FBX 風 ×100 のリグで normalOS の長さは 100 になる。** 報告書の式どおり（K に bind スケールを含める）だと差分が 100 倍になり、10 mm の差分で 0.44〜1.98 m の誤差を実測した。K の直交部と bind スケールを分けて焼けば正しい |
| S3 は Unity 上で厳密な差分搬送として成り立つか | **GPU skinning では成り立つ**（誤差 0.0005 mm 以下）。ただし CPU skinning では「接線だけを持つ BlendShape」が接線に反映されないなど、経路で挙動が違う |
| S2 は一般的な TBN 補正より良いか | 髪束で最大誤差が TBN の 50〜70%（10° で 0.018 mm 対 0.036 mm、φ = 30° で 0.23 mm 対 0.33 mm、60° で 0.87 対 1.30 mm）。GPU の値は E0 の予測と頂点ごとに 3e-7 m 以内で一致 |
| bilinear 1 回で 2 キーを補間してよいか | 補間係数は 8 ビット（256 段、最大誤差 1/512）と直接測った。誤差は隣接キー差分 ‖Δd‖ に比例し、RGBAFloat で最大 ‖Δd‖/529、RGBAHalf で ‖Δd‖/461。報告書の「10 mm で 0.02 mm 以下」は RGBAFloat で成立（0.0186 mm）、RGBAHalf でわずかに不成立（0.0206 mm） |
| 実行時コスト | C# の毎フレーム処理なし、定常の managed 割り当て 0 byte。GPU は 7 万頂点で 1 描画あたり約 +4〜5 µs（基準約 20〜24 µs）、20 万頂点で約 +9〜12 µs。pass 数（Forward、ForwardAdd、ShadowCaster、Outline など）ぶん掛かる |

判定の内訳（`checker_output.txt`）: PASS 29、FAIL 5、予測どおり 1、予測と異なる 2、NOT RUN 2、記録のみ 36。FAIL は §6 にまとめた。

## 2. 実験の構成

- **隔離**: `prepare_project.py` が Windows の TEMP に新しいプロジェクトを作る。ProjectSettings は凍結済み `VRCHeadFrame` から複製、
  VLat.Core のソース 58 ファイルを無変更で複製（SHA-256 を `kf-experiment-inputs.json` に記録）。製品コードと既存プロジェクトは開かない。
- **リグ**（手続き生成）: Root → Armature（×1 または ×100）→ Hips → Spine → Neck → Head（正準または Euler(90,0,90) の軸ずれ）→
  HeadAcc（Head に静的な子 Bone）・HeadProxy（正準の子、rootBone）・Hair1 → Hair2。Renderer は Root 直下（×1 または ×100）。
- **メッシュ**: 頭部楕円体（約 1 万・7 万頂点）。前面は Head 0.7 + HeadAcc 0.3、側後面は Head 1.0、下部は Head と Neck の blend（剛体でない）。
  表情 BlendShape 4 種（位置のみ、位置 + 法線 + 接線（フレームを 20° 回転）、法線のみ、接線のみ）。C3 は 2 Bone の髪束（864 頂点）。
- **Keyform**: `KeyformDocumentBuilder` → `VlatSerializer.Save` → `Load` → `KeyformReferenceEvaluator`。キー 5（−120, −60, 0, 45, 100°）、
  支持区間 [−150, 150]、剛体頂点の 72%（7,140 頂点）に最大 10 mm。±180° は支持区間 [120, 240]、キー 150・180・210。7 万頂点はキー 9。
- **参照解**: C# の double で `Σ w_i (B_i P_i)(p + e + D)`。B_i は Transform の行列、P_i は bindpose、e は BlendShape の位置差分。
  視点 Yaw は正準 Proxy の `InverseTransformPoint(camera)` から CPU で独立に求める。
- **読み戻し**: Mesh を点トポロジーで複製した SkinnedMeshRenderer を同じ Bone で skin させ、頂点 ID の位置に float texel を書く。
- **シェーダー**（`KeyformCore.cginc`）: 視点中心 → `unity_WorldToObject` → rest 校正行列 → Yaw → Core と同じ支持区間の展開と
  smoothstep → 区間 k、係数 s → texture 行 k と k+1 → `positionOS += ‖normalOS‖ × lerp(...)`。texture は Q D / ‖n_bind‖ を焼く。

## 3. E1 の結果（S1 + S5）

最大誤差（mm、全姿勢・全 Yaw、GPU skinning on / off の大きい方）:

| 条件 | RGBAFloat・Load 2 回 | RGBAHalf・Load 2 回 | RGBAFloat・bilinear | RGBAHalf・bilinear |
|---|---|---|---|---|
| 軸ずれ Head、1 万頂点（3 配置とも同値） | 0.0010 | 0.0085 | 0.0331 | 0.0395 |
| 正準 Head | 0.0008 | — | — | 0.0394（並べ替え） |
| FBX 風 ×100（c_bind = 100） | 0.0010 | — | — | 0.0454（並べ替え） |
| ±180° をまたぐ支持区間 | 0.0009 | — | — | 0.0319（並べ替え） |
| 隣接キー差 約 20 mm（交互符号） | 0.0010 | 0.0082 | 0.0678 | 0.0772 |
| 7 万頂点・キー 9 | — | 0.0086（並べ替え） | 0.0254（UV index） | — |

- **Windows Player**（Development build、GPU / CPU skinning の 2 種）でも、軸ずれ Head・1 万頂点の全 12 変種・全姿勢で最大 0.0395 mm、
  境界の跳び 0.00024 mm、同一フレーム 2 カメラ 0.0005 mm だった（[`results/2026-11-26-unity2022.3.22f1-player-e1/`](../../experiments/KeyformGpuMin/results/2026-11-26-unity2022.3.22f1-player-e1/checker_output.txt)）。
  ROADMAP 段階 2 の「Windows のビルドで読み戻す」に当たる測定はこちら。
- キー上の Yaw 0.0102 mm 以下、支持区間外は Keyform なしの描画とビット単位で一致（差 0）、境界 ±0.001° での GPU 位置の跳び 0.00024 mm 以下（1,488 組）。
- 元の Mesh・Material の指紋（全頂点属性、BlendShape、bindpose、index、Material）は 11 回とも不変。
- 配置 3 種（頂点 ID 直接、UV3 の compact index、影響頂点を先頭へ並べ替え）は同じ誤差だった。並べ替えは BlendShape・weight・index を一緒に置換している。
- 負対照: σ を掛けない（bind 時の定数）とスケール 0.5・2 で 4.5 mm 以上、K を掛けないと 5.7 mm 以上（スケール 1e-4 を除く）、
  報告書の式どおりだと ×100 リグで 443〜1980 mm。
- 事前登録外の追加条件「表情 50%（法線フレーム 20° 回転）」は 0.153 mm で閾値を超えた。表情の途中 weight で法線が短くなるため（E0 §2.6 の予測どおり）。

### bilinear の量子化（G1-7）

2 texel の間を 4,096 点で標本化して、GPU が使う補間係数を直接測った。Editor・Player とも RGBAFloat・RGBAHalf、横・縦方向で
**257 値（1/256 刻み）、最大誤差 1/512**。最初の試行では中間 Yaw を区間の中点にしていたため smoothstep の値が {0, 0.5, 1} になり、
この量子化を測れていなかった。中点以外の Yaw（`mid_generic`）を加えて本番の記録を取った。

| 形式 | 差 / ‖Δd‖ の最大 | ‖Δd‖ ≤ 10 mm での最大差 | 報告書の主張（0.02 mm） | 本検証の予測（差 ≤ 1/512 × ‖Δd‖） |
|---|---|---|---|---|
| RGBAFloat | 0.00189（≈ 1/529） | 0.0186 mm | 成立 | 予測どおり |
| RGBAHalf | 0.00217（≈ 1/461） | 0.0206 mm | **不成立**（わずかに超過） | **予測と異なる**（half 格納の丸めが加わる） |

0.1 mm を超えないためには ‖Δd‖ ≲ 46 mm（RGBAHalf）。キー間で大きく形が変わる編集では Load 2 回を使う。

### 複数カメラ（G1-8）

同じフレームで 2 台（Yaw 30° と −100°）が同じ Renderer・Material を描いた。Mesh も BlendShape weight も書き換えていない。
両方とも参照解に 0.0005 mm 以内で一致し、2 台の出力の差（7.6 mm、スケール 2 で 15.2 mm）は参照解どうしの差と 0.0003 mm 以内で一致した。
Stereo の左右眼と Mirror は Unity の模擬もしていない（既存 S2 と実機手順の対象）。

## 4. E2 の結果（Skinning 後に届く情報）

| 項目 | 結果 |
|---|---|
| model 行列（P1） | 全 fixture（×100 を含む）・全姿勢で `TRS(rootBone 位置, 回転, 1)` と成分差 0。rootBone の localToWorld 全体（H2）とは ×100 で 99 違う |
| normalOS | `G (n + w Δn)` と相対 1.1e-6 以内。正規化した場合との差 0.03〜99、逆転置との差 0.05〜200 で、どちらの仮説も棄却 |
| tangentOS | xyz は G t と相対 1e-6 以内、w は全頂点で保存。ただし CPU skinning で接線だけの BlendShape は反映されない（§6） |
| ‖normalOS‖ / (c ‖n‖) | 単一 Bone の剛体頂点で 0.9999995〜1.0000009（G2-σ PASS） |
| FBX 風 ×100 | 剛体頂点の ‖normalOS‖ の平均 100.0001。Renderer だけ ×100 でも同じ |
| Head スケール 1e-4・0 | 非有限値 0 件 |
| 経路 | `GetVertexBuffer()` は GPU / CPU skinning とも stride 40（位置・法線・接線）の buffer を返し、その法線はシェーダーの入力とビット単位で一致。on / off で丸め誤差が違うので、計算経路は別 |
| Player | Windows Player（Development build、D3D11）でも Editor と同じ結果 |

lilToon など既存シェーダーが normalOS を正規化せずに使う箇所（輪郭線の押し出し幅など）は、×100 のリグで 100 倍の長さを受け取ることになる。
lilToon がどう扱うかはこの実験では測っていない（lilToon を入れていない）。統合時の確認項目にする。

## 5. C3 の結果（髪束、GPU skinning on、10 mm の差分）

| 相対回転 | S1（Head-frame 近似） | TBN（+スケール） | S2 | S3 |
|---|---|---|---|---|
| 10° | 1.61 mm | 0.036 mm | 0.018 mm | 0.0002 mm |
| 30° | 4.95 mm | 0.33 mm | 0.23 mm | 0.0003 mm |
| 60° | 9.56 mm | 1.30 mm | 0.87 mm | 0.0003 mm |

- GPU の頂点ごとの誤差を、書き出したデータから E0 の式で予測した誤差と比べた。GPU が読んだ n'・t' を入力にすると差 2.8e-7 m、
  float64 の理想値を入力にしても 6.4e-7 m（C3-1 PASS）。E0 の数理予測がそのまま Unity の挙動を説明する。
- 今回の姿勢は Hair1 だけを回したので、Hair1–Hair2 の blend 帯は相対回転がなく（実質剛体）、S2 の誤差は Head–Hair1 の帯からだけ出ている。
  両方が動く blend は E0 の k Bone 条件で扱った。
- S3 の区間変種で、表情の接線差分（接線だけの BlendShape）を残すと GPU skinning で 84〜322 mm の誤差（負対照 PASS）。

## 6. FAIL と所見

| ID | 内容 | 扱い |
|---|---|---|
| G1-n2 | K なし負対照が、アバタースケール 1e-4 の姿勢では差分そのものが 0.001 mm しかなく失敗しない | 事前登録どおり FAIL。スケール 1e-4 を除くと最小 5.7 mm（事後の分割） |
| G1-F | 報告書の式どおりの負対照も、スケール 1e-4 では 0.089 mm で「予測と異なる」 | 同上。除くと 443〜1980 mm |
| G1-7 RGBAHalf | bilinear と Load 2 回の差が ‖Δd‖ ≤ 10 mm で 0.0206 mm、量子化 1/512 の予測も超える | half 格納の丸めが加わる。数値は §3 |
| G2-P2 CPU skinning（Editor・Player） | **接線だけを持つ BlendShape（位置・法線の差分が 0）は、CPU skinning では接線に反映されない**（誤差 0.34 = 差分そのもの）。法線だけの BlendShape、位置・法線・接線を全部持つ BlendShape は反映される。GPU skinning ではすべて反映 | Unity の実装の性質として記録。同じフレームの weight 変更だけでなく 2 フレーム後でも同じ |
| C3-3 CPU skinning | 上の性質のため、S3 の負対照（接線だけの morph を残す）が CPU skinning では失敗を起こさない | 負対照そのものが成立しなかった条件として記録 |

NOT RUN: Player の GPU Recorder と FrameTimingManager は batch-mode では 0 を返した（swap chain がない）。GPU 時間は「同じ描画を 64 回
まとめて発行し、GPU 同期までの時間 ÷ 64」で測った。CPU skinning の Player ではこの方法が CPU 律速になり差が負になるため、
CPU skinning の GPU 時間は INCONCLUSIVE とする。

## 7. 性能とメモリ（Windows Player、GPU skinning、RGBAHalf・Load 2 回・並べ替え）

| 頂点数 | キー | 影響率 | 基準（µs/描画） | Keyform あり | 差 | texture（MiB、両端の中立行と padding を含む） |
|---|---|---|---|---|---|---|
| 1 万 | 5 | 10% | 8.6 | 8.4 | 誤差内 | 0.05 |
| 7 万 | 9 | 10% | 20.8 | 25.2 | +4.5 | 0.69 |
| 7 万 | 16 | 100% | 29.9 | 35.9 | +6.0 | 10.1 |
| 13 万 | 5 | 10% | 32.6 | 41.1 | +8.4 | 0.88 |
| 20 万 | 5 | 10% | 52.4 | 61.4 | +9.0 | 1.09 |
| 20 万 | 16 | 100% | 52.5 | 62.7 | +10.2 | 27.6 |

- 図: [`figures/fig_perf_added_gpu_time.svg`](../../experiments/KeyformGpuMin/figures/fig_perf_added_gpu_time.svg)、
  [`figures/fig_c3_strand_max_error.svg`](../../experiments/KeyformGpuMin/figures/fig_c3_strand_max_error.svg)（`make_figures.py` で保存済み CSV から再生成できる）。
  各条件は 1 回の測定で、13 万頂点・キー 16・100% の +32 µs は同じ頂点数の他条件（+8〜10 µs）から外れた値。繰り返し測定はしていない。
- 追加コストはキー数・影響率にほとんど依存しない。影響しない頂点も Yaw の計算までは通るため。影響判定を Yaw の前に置けば減らせる（未測定）。
- 7 万・キー 9・10% で形式と配置を比べると、追加コストは 3.8〜8.0 µs。密な配置（頂点 ID 直接）は texture が 9 倍（6.2〜12.4 MiB）で、やや遅い。
- 描画区間の CPU 時間（Recorder）は Keyform ありで 1 描画あたり数 µs 増えるが、ばらつきの範囲と区別できない。0.3 ms の目安より 2 桁小さい。
- 定常 90 フレーム × 75 条件で managed 割り当て 0 byte（GPU / CPU skinning とも）。
- 精度（参照解との比較）は 1 万・7 万頂点で測った。13 万・20 万頂点は性能とメモリだけで、精度は NOT RUN。
- Core v0.2 の bin 上限 16 MiB は「頂点 × キー」で約 104.8 万要素に当たり、20 万頂点 × 100% × 16 キーは現行形式で表せない。性能だけは Core を通さずに測った。

## 8. 判断

- **S1 + S5 は Unity 上で製品 Runtime の中核にできる。** 条件: 正の一様スケール、頭部剛体頂点、rootBone が Head か正準の子 Proxy、
  K を直交部 Q と bind スケールに分けて Q D / ‖n_bind‖ を焼くこと。VRChat での P1・P2・P3 は未確認。
- 既定は RGBAHalf・Load 2 回・影響頂点の並べ替え（または UV index）。bilinear は ‖Δd‖ が小さい場合の最適化で、既定にしない。
- 表情 BlendShape が法線の向きを変える頂点では、途中 weight で σ がずれる（20° の回転で 1.5%）。表情が法線を触らない属性（接線）の長さを使う選択をビルド時に頂点ごとに行う。
- S3 は「GPU skinning、接線を本来の用途に使わない、全 BlendShape の接線差分を 0 にした変種」という条件付きで成り立つ。CPU skinning では BlendShape の扱いが違うので、製品で使うなら経路ごとの確認が要る。
