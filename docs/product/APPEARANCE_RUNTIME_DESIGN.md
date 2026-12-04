# 外観・形状 Runtime の設計（一般 Unity / VRChat 向けの切り分け）

2026-11-26（2026-12-01 に v0.4 を追記）。状態は「Unity で実装・試験済み」「未実装」「VRChat 未確認」で書く。VRChat での動作は確認していない。
データの意味: [TRACK_SEMANTICS.md](TRACK_SEMANTICS.md)。形状の GPU 方式: [GPU_RUNTIME_DESIGN.md](GPU_RUNTIME_DESIGN.md)。
検証: [APPEARANCE_GPU_VALIDATION.md](../experiments/APPEARANCE_GPU_VALIDATION.md)。

## 1. 流れ

```
Authoring（.vlat.json / .bin、v0.3・v0.4）  ← Editor（モジュール、Undo、Recovery v5）
  │  CPU 参照: AppearanceEvaluator（外観）、KeyformReferenceEvaluator / YawKeyformEvaluator（形状）
  ├─ CPU Runtime（一般 Unity、実行時 C#）: KakudollViewDependentPlayer
  │     形状 = BlendShape（DynamicBlendShapeBinder）、外観 = VlatAppearanceBinder
  │     Editor Preview も同じ VlatAppearanceBinder を 3 ビューで使う
  └─ Compiler（ビルド時、非破壊）: KakudollGpuCompiler
        delta texture（S1+S5）、Appearance LUT、Kakudoll Shader の Material 複製、番号つき Mesh 複製、ビルド報告
        → GPU Runtime（一般 Unity）: KakudollViewDependent.cginc + KakudollGpuRenderer（毎フレームの頭部行列と Q）
        → VRChat 向け: 未実装（§6）
```

Runtime の生成物（texture、Material、Mesh）は .vlat に保存せず、ビルドのたびに作る（K-043）。元のアセットは変えない。

## 2. CPU Runtime（`VlatAppearanceBinder`、`KakudollViewDependentPlayer`）

| 種類 | 書き込み先 | 再現度の判定 |
|---|---|---|
| visibility（Renderer 全体） | `Renderer.enabled` | そのまま |
| visibility（slot） | その slot を描画しない Material（`Hidden/Kakudoll/Hidden`、pass は 1 つで影・輪郭線・深度も出ない）へ差し替え | そのまま |
| opacity | 主色（`_Color`、なければ `_BaseColor`）の alpha に掛ける（MaterialPropertyBlock） | 半透明（Queue ≥ 3000、MToon10 は `_AlphaMode`）: そのまま / Cutout（2450〜2999）: 近似（閾値で消える）/ 不透明: 見た目が変わらない |
| color / float / vector | slot ごとの MaterialPropertyBlock | プロパティがあり型が合えばそのまま。なければ未対応（警告して他は続ける） |

- 元の値は Material（元の MaterialPropertyBlock にあればそれ）から読む。中立に戻ると元の値を書き、`ResetToBase` で元の Block・Material 配列・enabled に戻す。
- v0.1 の `MaterialOverrideBinder` と違い、不透明の Material を透明へ自動変換しない（中立でも描画順が変わるため）。v0.1 文書は従来どおり `VlatApplier`。
- 定常時の `Apply` は割り当て 0 byte。変わった値だけ書く。測定: 8 本 2.1 µs、32 本 5.3 µs、64 本 7.6 µs（中央値）。
- 視点: `SingleCamera`（評価 Camera 1 台、LateUpdate。全 Camera が同じ結果）と `PerCameraAppearance`（外観だけ `Camera.onPreCull`・
  `beginCameraRendering` で Camera ごと）。形状の BlendShape は 1 フレーム 1 回の Skinning なので per-camera にしない。
  per-camera の外観は Editor の `Camera.Render` 連続で確認済み、実フレームの複数 Camera（PlayMode）は未確認。
- 既知の制約: 他の仕組みが同じ Renderer・slot の MaterialPropertyBlock を毎フレーム書くと競合する。Renderer 全体の Block と slot の Block の併用は Unity の仕様に従う。

## 3. GPU Runtime（一般 Unity）

- Shader フック（`KakudollViewDependent.cginc`）:
  `KdYaw`（Camera ごと、VR はステレオの中点、CPU と同じ規則）→ `KdDeform`（区間・smoothstep・Load 2 回・
  `‖normalOS‖ × Q × D/‖n_bind‖`。表情が法線を変える頂点は接線長を使う）→ `KdLut`（bilinear、値）・`KdLutNearest`（可視性）。
- 参照 Shader `Kakudoll/View-Dependent Toon`: Forward・Outline・ShadowCaster の全 pass に形状と可視性を入れる。非表示は頂点を視錐台の外へ置く。
  不透明度は半透明 Material なら alpha、不透明 Material なら 4×4 ディザ（Compiler が選び、ビルド報告に書く）。
  LUT のフック: 可視性、不透明度、`_Color`、`_ShadeColor`、`_EmissionColor`、`_OutlineWidth`、`_OutlineColor`。他のプロパティは未対応として報告。
- `KakudollGpuRenderer`: 毎フレーム（LateUpdate）頭部の `worldToLocal` と Q（`TRS(rootBone,1)⁻¹ × Head × bindpose` の直交部）を
  Renderer の Block に渡す。視点の計算は Shader なので、同じフレームの複数 Camera でそれぞれの角度になる（確認済み）。
  rootBone を頭部に合わせる必要がない（rootBone = Hips で 0.0036 mm）。
- Compiler（`KakudollGpuCompiler`）: 頭部だけに weight を持つ頂点に限る（K-042）。番号は空いている UV4〜UV7 の最初（使われていれば報告して止める。
  並べ替えも選べるが、頂点 ID を使う他機能と併用できない）。非一様・負のスケールを警告。色は Linear の色空間なら Linear に変換して焼く。
- 精度（Unity 2022.3.62f3、D3D11）: 形状 0.0036 mm、LUT 256 標本で 5.7e-4、可視性の切り替え 0.40°（1024 標本で 0.10°）。
- 追加コスト: render+sync の時間ではフックの有無の差は測れなかった（±30 µs の揺れの中）。E1 の GPU タイムスタンプでは 7 万頂点で 1 描画 +4〜5 µs。

## 4. 色空間・値の規則

- トラックの色は Inspector と同じ数値（sRGB）。CPU は MaterialPropertyBlock に渡し Unity が変換、GPU はビルド時に Linear へ変換（同じ結果）。
- LUT の値は元の値に合成済みの最終値。Shader は LUT の値をそのまま使う（係数として掛けない）。
- LUT はビルド時の元の値で焼く。実行中に他の仕組みが同じプロパティを変えても LUT には反映されない（CPU Runtime は反映する）。

**2026-12-02 の変更**（K-066、[検証](../experiments/GPU_LUT.md)）: 上の 2 行目・3 行目は改めた。LUT は色・数値・ベクトルでは元の値 b への
アフィン作用 `M·b + N` を持ち、Shader は実行中の元の値に作用させる（Animator の変更に追従する）。色は元の値を sRGB に直して作用させ、
linear に戻す（HDR の色は変換しない）。Pitch は論理行ごとに Yaw だけ・解析・密を選び、LUT の先頭の header 行に配置を置く。

## 5. 対応表

v0.4 で表が大きくなったため、機能 × 環境（Editor・CPU・GPU・lilToon・VRChat・NDMF）の一覧は [CAPABILITY_MATRIX.md](CAPABILITY_MATRIX.md) に移した。
ここには v0.4 で増えた種類の Runtime での扱いだけを書く（意味は [TRACK_SEMANTICS.md](TRACK_SEMANTICS.md) §8）。

| 種類 | CPU Runtime | GPU Runtime（参照 Shader・lilToon の拡張版） |
|---|---|---|
| Pitch の格子 | 評価器が Yaw と Pitch の 2 軸の重みを作る（`Evaluate(yaw, pitch)`） | delta texture を格子に並べ、LUT を Yaw 256 × Pitch 91 標本にする |
| 法線差分 | BlendShape の法線差分。接線は新しい法線に直交化（`OrthogonalizeTangents`） | 法線差分の texture（σ は編集前の法線から）、接線は Gram-Schmidt |
| テクスチャ（switch・crossfade） | MaterialPropertyBlock に最も重い画像を書く（crossfade は切り替えで近似）。元が null なら Shader の既定 | 差し替え 3 枚まで + 元を、LUT の 1 行の 4 成分の重みで混ぜる（switch は最近傍、crossfade は bilinear）。参照 Shader は主・影・発光、lilToon の拡張版は主だけ |
| Render Queue | Queue だけを変えた Material の複製に差し替える（元の Material は変えない） | 未対応（Material の描画順は視点ごとに変えられない。報告する） |
| 深度オフセット | Kakudoll の Shader のプロパティ（`_KdDepthOffset`）を書く | 視点への線の上で positionWS を近づける（ShadowCaster・Meta では行わない） |
| 輪郭線・陰影の semantic | Shader プロファイルでプロパティ名に解決する（[KakudollShaderProfiles.cs](../../Packages/jp.vlat.core/Runtime/Runtime/KakudollShaderProfiles.cs)） | 参照 Shader・lilToon の拡張版のフック |

### 5.1 テクスチャの GPU 方式の比較（K-056）

| 方式 | 長所 | 短所 | 判断 |
|---|---|---|---|
| Texture2DArray | 枚数が多くても 1 つのサンプラー | 全画像の大きさ・形式をそろえる必要（アバターの画像はそろっていない）、lilToon の取得と別の経路 | 不採用 |
| Atlas（1 枚にまとめる） | サンプラー 1 つ | UV の書き換え・にじみ・解像度の低下、mipmap の境界 | 不採用 |
| Shader の分岐で選ぶ | 単純 | crossfade ができない | 不採用 |
| **差し替え 3 枚 + 元を重みで混ぜる** | 画像をそのまま使える。switch も crossfade も同じ経路。LUT の 1 行で重みが決まる | 差し替えは 3 枚まで（超えると報告）。サンプラーが増える | **採用** |

種類ごと: 主テクスチャ（参照 Shader・lilToon の拡張版）、影・発光（参照 Shader）、法線マップ（CPU の切り替えだけ。GPU で混ぜると法線の正規化が要るため未対応と報告）。

### 5.2 視点ごとの描画順序（K-057）

Render Queue は Material の値で、同じ Material を別の Camera から見ても 1 つしかない。GPU Runtime と VRChat では、次の代わりの方法を検討している（ROADMAP）。

| 方法 | 状態 |
|---|---|
| 深度オフセット（視点へ向かって近づける） | 実装済み（GPU・lilToon の拡張版）。前後の入れ替えに使える |
| ステンシル（目を前髪の上に描く層の可視性を視点で切り替える） | 未実装（検討） |
| 同じ Mesh を別の Queue の Material で 2 回描き、可視性で選ぶ | 未実装（描画コストが 2 倍） |

## 6. VRChat 向け（未実装、分けておくこと）

VRChat のアバターでは実行時 C# が使えない。必要になるもの: 頭部の行列と Q を C# なしで得る（S1 の静的校正と Head 子 Proxy、K-038〜K-039）、
Head Chop・Mirror・ステレオ・スケールでの確認（P2・V1〜V10、[手順書](../experiments/VRC_CLIENT_SESSION_GUIDE.md)）。いずれも未実施。

v0.4 で一般 Unity までできたこと: lilToon の公式カスタム Shader 機構の拡張版（[LILTOON_INTEGRATION.md](LILTOON_INTEGRATION.md)、効果なしで元の lilToon と同じ画素）、
NDMF の非破壊ビルド（[NDMF_INTEGRATION.md](NDMF_INTEGRATION.md)、VRChat の platform では Kakudoll を外す）、UV チャンネルの空きを探す処理。

## 7. デモ

`Kakudoll > Demo > 視点依存デモの場面を作る`（`Editor/Demo/KakudollDemoBuilder.cs`）。第三者素材なしの合成アバターで、1 つの文書に
横顔で鼻を低く・頬の輪郭を内へ（形状）、横顔で前髪が消える（可視性 2 本）、ななめで頬の影が濃い（影色 multiply）、
後ろで眉が薄い（不透明度）、横顔で輪郭線が太い（右は multiply、左は add）。影テクスチャの差し替えはテクスチャ モジュールが未対応のため含めない。
`KakudollDemoTests` が CPU Runtime の各モジュールの状態と、CPU と GPU の描画の一致（12 視点、平均 0.0008/255）を確かめる。
