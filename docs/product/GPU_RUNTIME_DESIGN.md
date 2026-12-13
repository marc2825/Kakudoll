# GPU Runtime の設計（E0〜E2 の結果を受けた案）

2026-11-26。状態: **設計案**（VRChat 向け）。根拠は Unity 2022.3.22f1 での測定と NumPy の数理検証で、VRChat クライアントでは未確認。
一般 Unity 向けには同じ S1 + S5 を製品に実装した（C# が毎フレーム Q と頭部行列を渡す方式、K-050）。外観の LUT とあわせて
[APPEARANCE_RUNTIME_DESIGN.md](APPEARANCE_RUNTIME_DESIGN.md) と [検証](../experiments/APPEARANCE_GPU_VALIDATION.md) を参照。
**2026-12-02 の変更**: 一般 Unity の製品は、頭部の行列を Shader の配列で受け、差分を行列（`G = M⁻¹·H·B`）で運ぶ方式を既定にした（§7、K-063・K-064）。
**2026-12-04 の変更**: VRChat（PC）向けに静的経路を実装した（§8、K-070。§6 の条件の達成状況も同じ日に更新）。製品のビルドは VRChat クライアントでは未実施。
以下の §1〜§5 は 2026-11-26 時点の設計の記録として残す。
決定は [DECISIONS.md](DECISIONS.md) の K-038〜K-044。実験の記録は
[KEYFORM_GPU_MIN.md](../experiments/KEYFORM_GPU_MIN.md) と [SKINNING_METHOD_COMPARISON.md](../experiments/SKINNING_METHOD_COMPARISON.md)。

## 1. 全体の流れ

```
Authoring（.vlat.json / .vlat.bin、v0.2）
  └ 差分は bind-mesh-local。角度軸は Yaw。Editor の Preview と CPU 参照評価器は今のまま
Compiler / Baker（ビルド時。NDMF の pass を想定）
  ├ 頂点の分類: 頭部剛体 / 剛体でない / 対象外（ビルド報告に数を出す）
  ├ 校正: 正準 Head frame の行列（rest）、K の直交部 Q、bind 時のスケール c_bind
  ├ σ の取り方を頂点ごとに決める（法線長 / 接線長、表情が触る属性を避ける）
  ├ delta texture を作る（Q D / ‖n_bind‖、RGBAHalf、両端に中立行、タイル幅 4096）
  └ 最終 mesh を並べ替える、または UV に compact index を書く（永続 ID で元の頂点と対応づける）
Runtime データ（ビルド生成物。.vlat には保存しない）
  └ delta texture、Material のプロパティ（校正 3 行、キー角 4 本、支持区間、配置）
View-dependent Shader（頂点シェーダーのフック）
  └ 視点中心 → Head frame → Yaw → 区間と smoothstep → Load 2 回 → positionOS += σ × 差分
Unity Runtime / VRChat
  └ 毎フレームの C# は不要（定常 GC 0 byte を実測）
```

Authoring と Runtime の形式を分ける。理由: v0.2 の bin 上限 16 MiB は「頂点 × キー」で約 104.8 万要素で、20 万頂点 × 16 キーを
表せない。一方 Runtime の texture は影響頂点だけを持つので小さい。上限は Authoring のファイルの都合として残し、Runtime 側は
ビルドのたびに作り直す。

## 2. 変形方式の頂点ごとの切り替え

| 頂点の種類 | 方式 | 根拠 |
|---|---|---|
| 頭部剛体（Head と Head に静的な子 Bone だけに weight） | **S1**: `δ = σ̂ · Q D / ‖n_bind‖`、σ̂ = ‖normalOS‖ | E0 で 4.7e-15 m、Unity で 0.077 mm 以下 |
| 頭部剛体で、表情 BlendShape が法線の向きを変える | S1、ただし σ̂ = ‖tangentOS‖（その頂点の表情が接線を触らない場合） | 表情 50% で法線長が 1.5% 縮む（20° の回転）。接線長は変わらない |
| Head と Neck など、片方が root に剛体な 2 Bone | 既定は**対象外**（差分を作者に見せたうえで剛性マスクを掛ける）。研究候補として S2-A | マスクは作者の編集量自体を減らす。S2-A は E0 で厳密だが Unity・VRChat では未実装 |
| 揺れる髪など、表情のない 2 Bone 以上 | 既定は対象外。Tier 3 で S2 を検討 | S2 は TBN 補正より 5〜50% 小さいが 2 次の誤差が残り、精度は「相対回転が小さい」前提に依存する |
| 表情が法線・接線を回す、剛体でない頂点 | 対象外 | S2・TBN とも 1 次の誤差（20° で約 35%） |

切り替えは delta texture の A チャンネル（または別の小さな texture）に頂点ごとのフラグを入れて、同じ fetch で済ませる。
S3（区間変種）は製品の既定にしない。三角形と頂点処理が区間数倍になり、CPU skinning では BlendShape の扱いが GPU と違うため。

## 3. delta texture（S5）

| 項目 | 既定 | 根拠 |
|---|---|---|
| 形式 | RGBAHalf | 10 mm の差分で量子化 5 µm 程度。Unity で最大 0.0086 mm（Load 2 回） |
| 取得 | Load 2 回 + 明示的な lerp | bilinear は補間係数が 8 ビット（誤差 ‖Δd‖/461）。‖Δd‖ が大きい編集で 0.1 mm に近づく |
| 配置 | 影響頂点の compact index。並べ替えが使えるなら頂点 ID、使えない（頂点 ID を使う他機能がある）なら UV チャンネル | 3 配置で誤差は同じ。密な配置は texture が約 9 倍 |
| 寸法 | 幅 4096 のタイル、各タイル キー数 + 2 行（両端は中立） | 20 万頂点でも 16384 の上限内 |
| 容量の目安 | 7 万頂点の 10%・キー 9 で 0.69 MiB、20 万頂点の 100%・キー 16 で 27.6 MiB | 実測（`GetRuntimeMemorySizeLong`） |

Yaw の計算は影響頂点の判定より後に置かれている（今の実験コード）。影響判定を先にすれば、影響しない頂点のコストを減らせる見込み（未測定）。

## 4. 校正と σ（ビルド時に必ず行うこと）

- K を「直交部 Q」と「bind 時のスケール c_bind = |det K|^{1/3}」に分け、**Q D / ‖n_bind‖ を焼く**。c_bind を含んだ K を焼いて
  ‖normalOS‖ を掛けると、FBX の ×100 で差分が 100 倍になる（Unity で 443〜1980 mm を実測）。
- model 行列は `TRS(rootBone 位置, 回転, 1)` として扱い、rest でシェーダーから読み戻した行列で校正する（既存 S1 と同じ）。
  VRChat で違った場合（H2）でも、‖normalOS‖ で σ を取る限り S1 は成り立つ（E0 で確認）。
- 非一様・実行時の負スケールはビルド報告で警告し、その頂点を対象外にする（S1・S2 とも 8〜20 mm の誤差）。
- Head Chop などで σ → 0 になっても、S1 は乗算だけなので NaN にならない（Head スケール 0 まで確認）。S2 を使う場合は外積の長さに下限を置く。

## 5. 既存ツールとの統合

| 項目 | 方針 | 未確認のこと |
|---|---|---|
| lilToon | 公式のカスタムシェーダー機構（頂点フック `LIL_CUSTOM_VERTEX_OS`）に S1 を載せる。fork しない。**一般 Unity で実装済み**（2026-12-01、[LILTOON_INTEGRATION.md](LILTOON_INTEGRATION.md)。フックは全 pass に入ることを lilToon 2.3.4 のソースで確認） | VRChat クライアントで、lilToon が normalOS を正規化せずに使う箇所（輪郭線の幅など）が ×100 のリグでどうなっているか |
| NDMF | 非破壊の Compiler として置く。NDMF 1.15.1 の Resolving と Optimizing で処理。Generic と VRChat（PC、SDK 3.10.5）で合成アバターの最適化後の変形を確認（[NDMF_INTEGRATION.md](NDMF_INTEGRATION.md)） | 衣装を含む実アバターへの適用、クライアントでの表示 |
| Avatar Optimizer | 頂点の並べ替え・結合の後で焼く。元の頂点との対応は永続 ID（S7）で取る。頂点 ID を使う Shader であることを登録する | UV チャンネルの空き、ID の保持率 |
| 旧 Layer / Modifier（v0.1） | 削除しない。GPU 経路では、競合解決をビルド時に角度で標本化した LUT にする（S10）。ヒステリシスは再現できない | LUT の解像度 |
| マルチトラック編集 | 角度レールを共有し、Shape（頂点差分）・Scalar（不透明度・レイヤー強度）・Switch（可視性）をトラックにする | UI の設計は別 Issue |
| 表情・法線・可視性・透明度 | 表情は頂点差分と加法で可換（E0）。法線差分・可視性は A チャンネルか別 texture | 法線差分の作り方（変形勾配で回す案）は未検証 |

## 6. VRChat 向けの GPU Runtime へ進む条件（Desktop で達成、2026-12-04）

一般 Unity の lilToon 統合は 2026-12-01 に実装した（C# が毎フレーム頭部の行列を渡す方式）。
C# なしの VRChat 向けの方式は、次の実機結果がそろってから実装すると決めていた。2026-12-04 の P4 の診断（VRChat Desktop、診断用の card の Shader。
[記録](../../experiments/VRCClientValidationP4/results/2026-12-04-vrchat-desktop-trial-r2/README.md)）で、手持ち Camera を除いて達成した。
所有者の決定（K-070）で静的経路（§8）を実装した。製品のビルドを VRChat クライアントで確かめるまで「VRChat 対応」とは書かない。

| 条件 | P4 の結果（Desktop） | 古い記録の行（下位条件すべて） |
|---|---|---|
| P2-1〜P2-4: model 行列が単位スケール、‖normalOS‖ がアバタースケールと Renderer スケールに比例 | **達成**: H1（列の長さ 1.0）、P2（スケール 1.2045 で比 1.0、Renderer ×100 で 1.0002、一人称の通常 pass でも 1.0）、P1（頭と胸の差 9.10°） | — |
| V1（Desktop の通常描画） | **達成**（一人称、Head Chop 中の通常 pass） | INCONCLUSIVE |
| V2（Mirror） | **達成**（Desktop の鏡、mirror mode 2、描画位置 = 鏡の Camera） | INCONCLUSIVE |
| V5（撮影 Camera） | **事後の確認だけ**: P4 の規則では判定できず（写真が左右反転で保存される）、写真の後に凍結した P5 の規則で PASS。判定には新しい写真が 1 枚要る | INCONCLUSIVE |
| V7（Head Chop） | **達成**（頭を縮めた一人称で胸の card が効果を保つ） | INCONCLUSIVE |
| V10（スケールを変えても Head frame が保たれる） | **1 つのスケールで確認**（1.2045 で H1・P2、頭の回転は P1）。スケールの変更は未撮影（任意） | INCONCLUSIVE |
| VR（ステレオ・VR の鏡） | 未実施（後日） | V3・V4 は NOT RUN |

「P4 の結果」は、実装へ進むために決めていた条件での結果。右の列は、2026-10-17 の手順の行 V1〜V10 の下位条件（左右の符号、OFF の対照、Keep Head ON、
体の回転、スケールの変更、Proxy など）をすべて満たすかで判定した結果で、P4 はその一部しか測っていない。
Proxy の下位条件は、K-070 の静的経路（Proxy なし）では該当しない。対応表と記録は
[client-results.json](../../experiments/VRCClientValidationP4/results/2026-12-04-vrchat-desktop-trial-r2/client-results.json)
（[README](../../experiments/VRCClientValidationP4/results/2026-12-04-vrchat-desktop-trial-r2/README.md) の「古い記録の行（V1〜V10）との対応」）。

P2 が不成立（法線が正規化されている）なら、σ を別の経路で取る設計に切り替える予定だった。P2 は成立したので S1 を使う。

## 7. 頭部の行列を uniform で受ける経路（2026-12-02、一般 Unity で実装・検証済み、VRChat では未確認）

一般 Unity と VRChat で、同じ Shader・同じ試験を通すための経路。決定は K-063・K-064、検証は [GPU_ROBUSTNESS.md](../experiments/GPU_ROBUSTNESS.md)。

| 項目 | 内容 |
|---|---|
| 頭部の行列 | `float4x4 _VRChatContact_Transforms_KdHead[9]` の 9 番目（頭部の world 行列）。一般 Unity は `KakudollGpuRenderer`（`[DefaultExecutionOrder(32000)]` の LateUpdate）が MaterialPropertyBlock で書く。VRChat では Head の子の Contact Receiver の Material Contacts（Write to Shaders、SDK 3.10.6 以上）が同じ名前の配列を書く想定。未設定（0）なら効果なし |
| 頭部の bindpose | Compiler が Material に焼く（`_KdHeadBind0〜2`、Mesh の `bindposes[頭部]` の線形部の行） |
| 視点の枠 | 形式 0.5 の `viewFrame` を `_KdViewRotation`（四元数、0 は単位）と `_KdViewOrigin`（頭部局所）に焼く。指定がなければ頭部 Bone の軸と原点。静的経路では回転のみを使い、原点に移動量があれば報告する |
| 補間 | 形状の `_KdGeometryLinear` が 1 なら Yaw・Pitch の実キー間は直線。外観 LUT の解析行はヘッダーの段数の絶対値が段数、負なら段間は直線。両端の中立への遷移は常に smoothstep。従来の正の段数と形状の既定値 0 は全区間 smoothstep |
| 視点の角度 | 頭部局所の視点 `L⁻¹(c − o)` の向きを余因子（列の外積）で求める。割り算がなく、CPU の `InverseTransformPoint` と同じ向き（非一様スケールでも一致） |
| 視点の選び方 | 描いている画像の投影中心、ステレオなら左右の中点。VR の鏡（mirror 1・camera 0）だけ `_VRChatMirrorCameraPos`（K-063） |
| 差分の運び方（delta texture の A） | 0 = 行列 `G = M⁻¹·H·B`（既定。M は Unity が渡す `unity_WorldToObject`）、1 = S1・法線長、2 = S1・接線長（頭部の行列がスケールを持たない環境のため。`KakudollGpuCompileOptions.GeometryMethod`）、3 = 局所枠（S2）、4 = 2 Bone かつ直交等長の局所枠（S2、K-072、[検証](../experiments/GPU_NONRIGID.md)） |
| Bounds | 差分の最大長を頭部の bind 変換で world へ、rootBone のスケールで局所へ直して広げる（以前は固定の 0.2） |

行列の方式では、σ（法線長）の推定・表情が法線を変える頂点の接線への切り替え・法線長 0 の頂点の除外・非一様スケールの非対応が、すべて不要になる。
頭部のスケールが非一様 (1, 1.5, 0.7) の試験で、S1 は 2.91 mm、行列の方式は 0.0032 mm（判定 0.1 mm）。

## 8. 静的経路（VRChat 向け、2026-12-04、一般 Unity で実装・検証済み、VRChat クライアントでは製品のビルドは未実施）

C# を使わずに頭部の枠を得る経路。決定は K-070、検証は [GPU_ROBUSTNESS.md](../experiments/GPU_ROBUSTNESS.md) §8。
Shader と生成物は §7 と同じで、頭部の行列の取り方と差分の運び方だけが違う。

| 項目 | 内容 |
|---|---|
| 頭部の行列 | `_KdHeadSource = 1` のとき `unity_ObjectToWorld`。ビルドで対象の SkinnedMeshRenderer の rootBone を頭部にするので、TRS(頭部の位置, 頭部の回転, 1) になる（Editor 280/280、VRChat Desktop P4 の H1） |
| rootBone（K-071） | 頭部そのものではなく、頭部の子の `Kakudoll Head Frame`（局所の位置 0、回転なし、スケール 1）。`VRCHeadChop`（`scaleFactor` 1、`AlwaysApply`）で一人称の Head Chop から外し、この Transform を揺らす PhysBone の ignoreTransforms に加える。頭部を rootBone にすると、一人称で頭部が縮むと bounds も縮み、描画されないおそれがあるため（Modular Avatar の `FixupHeadChopRootBone` と同じ対策）。Object 行列は頭部と同じ。一般 Unity の模型で確認（[GPU_ROBUSTNESS.md](../experiments/GPU_ROBUSTNESS.md) §9）。[SDK での設定も確認](NDMF_INTEGRATION.md)。VRChat クライアントでは未実施 |
| 差分の運び方 | 頭部剛体は常に S1（法線長、表情が法線を変える頂点は接線長）。`G = B`（Shader は bindpose をそのまま返す）。スケールは skinning 後の法線の長さ（σ）が運ぶ。頭部剛体でない頂点は局所枠（S2） |
| 実行時の C# | なし。`_KdEnabled = 1` を Material に焼く。Kakudoll の実行時コンポーネントはビルドで外す |
| 対象の Renderer | Bone を持つ SkinnedMeshRenderer だけ。MeshRenderer・Bone のない SkinnedMeshRenderer は対象外（外観は元のまま、報告） |
| bounds | 頭部の原点を中心とする立方体。半径は頂点ごとの「骨格の経路の長さ（頭部 → Bone）＋ Bone から頂点まで ＋ BlendShape の変位の和」の最大の 1.1 倍と、形状の差分の最大。頭部が体に対してどう回っても頂点が入る（試験 SB: 200 姿勢、スケール 0.5〜2 倍）。体の Mesh では大きくなる（報告に前後の大きさ）。updateWhenOffscreen の Renderer は Unity が毎フレーム計算する |
| 頭部に対して動く Bone | PhysBone・VRC Constraint・Unity の Constraint が動かす Transform を型の名前で判定して局所枠へ回す（`KakudollDynamicBones`）。Animator が動かす Bone は判定できない |
| NDMF | VRChat platform の PC: Resolving で永続 ID、Optimizing で焼いて `Kakudoll Head Frame` を作り `ApplyStatic`、Kakudoll の部品をすべて外す。Android・iOS: 外す（独自の Shader を使えない） |
| 既知の違い | rootBone を替えた体の Mesh の Light Probe の補間の位置（Anchor Override がなければ bounds の中心）が頭部の原点になる。元の Shader が object 空間の座標を使う機能があれば、体の Mesh では頭部基準の座標を見る。`_KdViewOrigin` はスケールなしで読まれる（今は 0 だけ） |
| 未実施 | VRChat クライアントでの製品のビルド（Build & Test、[確認の手順](../experiments/VRCHAT_STATIC_ROUTE_CHECK.md)）、VR、Material Contacts との併用 |
