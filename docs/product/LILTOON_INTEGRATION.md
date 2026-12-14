# lilToon 統合（一般 Unity）

2026-12-01。状態: **一般 Unity で実装・検証**（lilToon 2.3.4、Unity 2022.3.62f3、Built-in RP、D3D11）。VRChat では未確認。
決定: [DECISIONS.md](DECISIONS.md) の K-059。結果: §5。

## 1. 方式

| 経路 | lilToon の Material での動き | 備考 |
|---|---|---|
| CPU Runtime（`KakudollViewDependentPlayer`） | 元の lilToon の Material のまま、BlendShape（形状）と MaterialPropertyBlock・Material の差し替え（外観）で適用 | Shader を変えない。lilToon の全機能がそのまま |
| GPU Runtime（Compiler） | lilToon の Material を複製し、Shader だけを Kakudoll の拡張版（`Kakudoll/lilToon/*`）にする。プロパティ・キーワード・Render Queue は元のまま | lilToon 本体は変えない |

拡張版は lilToon 公式のカスタム Shader 機構（[公式資料](https://lilxyzw.github.io/lilToon/ja_JP/dev/custom_shader.html)、
[公式テンプレート](https://github.com/lilxyzw/lilToon/raw/Document/files/Template.zip)）で作る。`.lilcontainer` は lilToon の取り込み処理が
その版の lilToon の pass を組み込んで Shader にするので、lilToon の更新に追従しやすい。

### フックの位置（lilToon 2.3.4 のソースで確認）

| フック | 入るところ | Kakudoll の処理 |
|---|---|---|
| `LIL_CUSTOM_VERTEX_OS` | 全 pass 共通の `vert`（Forward・Outline・ShadowCaster・Depth・Meta）。輪郭線の押し出しより前、`input` は inout | 視点の計算（その頂点で 1 回）、形状（delta texture、Pitch の格子）、法線差分と接線の直交化、非表示（全頂点を 1 点に集め、輪郭線の幅を 0 にする。法線は変えない＝NaN を作らない。fur だけは幾何 Shader が殻を法線の向きに押し出すので法線も 0） |
| `LIL_CUSTOM_VERTEX_WS` | clip 空間の位置を計算する前（lilToon はこの後 positionWS から計算し直す） | 深度オフセット（視点へ向かう線の上で近づける。ShadowCaster・Meta では行わない） |
| `BEFORE_UNPACK_V2F` | 各 pass の fragment の最初 | 視点の計算（その fragment で 1 回）。包み直したプロパティはこの値を読む（以前はプロパティを使う箇所ごとに計算し直していた） |
| `custom_insert.hlsl`（`lil_common.hlsl` の後、pass の include の前） | プロパティの宣言の後、使う箇所の前 | `_Color`（主色と不透明度）・`_ShadowColor`・`_EmissionColor`・`_OutlineWidth`・`_OutlineColor`・`_ShadowBorder`・`_ShadowBlur`・`_LightDirectionOverride` をマクロで包み直し、LUT の値を返す。lilToon のビルド時最適化でプロパティが `#define 名前 定数` になっているときは、元の定数を関数に写してから定義し直す。一覧と LUT の行は Compiler の表（`LilToonHooks`・`HookRows`）と一致することを試験で確かめる |
| `OVERRIDE_MAIN` | 主テクスチャの取得 | 差し替え画像を重みで混ぜる（元の取得・トーン補正・`_Color` は lilToon の既定と同じ） |

LUT の行がない（-1）とき、Kakudoll の関数は引数の元の値をそのまま返す。適用を止めた（`_KdEnabled = 0`）ときも元の値。

### 対応表

| 属性 | CPU Runtime（元の lilToon） | GPU Runtime（拡張版） |
|---|---|---|
| 形状（Yaw・Pitch） | ○ BlendShape | ○ |
| 法線差分 | ○ BlendShape | ○ |
| 可視性（slot・Renderer） | ○ | ○（slot は頂点を集める。影・輪郭線も消える） |
| 透明度 | ○ 半透明の lilToon で効く、不透明では変わらない | ○ 同じ（不透明はディザなし。報告する） |
| 主色・影色・発光色 | ○ | ○ |
| 陰影の境界・ぼかし・光の向き | ○（`_ShadowBorder`・`_ShadowBlur`・`_LightDirectionOverride`） | ○ |
| 輪郭線の表示・幅・色 | ○（表示は幅に 0・1 を掛ける） | ○（表示は輪郭線の pass だけ頂点を集める） |
| テクスチャ（主） | ○ 切り替え（crossfade は近似） | ○ 切り替え・crossfade（差し替え 3 枚まで） |
| テクスチャ（影・発光・法線マップ） | ○ 切り替え | × 未対応（報告する。lilToon の内部でテクスチャを選ぶ箇所に安全なフックがない） |
| 深度オフセット | × 元の lilToon にプロパティがない | ○ |
| Render Queue | ○ | × 視点ごとに変えられない（報告する） |
| その他の lilToon のプロパティ | ○ 名前を指定（色・マテリアル モジュール） | × 未対応（報告する） |

## 2. 導入

1. lilToon 2.x をプロジェクトに入れる（VCC など）。
2. `Kakudoll > lilToon > 拡張Shaderを準備する` を実行する。パッケージの `Runtime/Shaders/lilToon~/`（Unity が読み込まない folder）を
   `Assets/Kakudoll/lilToon/` へ写す。lilToon 本体・元の Material・アバターは変えない。ソースの指紋（`kakudoll-liltoon.stamp`）が違えば写し直す。
   README とライセンス表示は準備のたびに内容を比較し、変更や欠落があれば文書を更新する。旧版からの更新時もこのメニューを実行する。
3. Compiler・NDMF のビルドは lilToon の Material を見つけると拡張版を使う。拡張版がない、またはコンパイルできないときは参照 Shader で描き、警告する。

写す理由: lilToon の取り込み処理（`lilShaderContainerImporter`）は `.lilcontainer` と同じ folder の `.lilblock` を `File.Exists`・`StreamReader` で読む。
Kakudoll を `file:`・Git URL で入れると `Packages/jp.vlat.core/...` は実際の folder ではないため、パッケージの中では読めない。
lilToon がない環境では `.lilcontainer` は未知の拡張子として扱われ、エラーにならない（`~` の folder は Unity が読み込まない）。

## 3. 版と互換性

| lilToon | 状態 | 根拠 |
|---|---|---|
| 2.3.4 | **検証済み**（§5） | ローカルの VCC キャッシュの公式 zip |
| 2.3.2 | 未検証 | Shader のファイル名の一覧は 2.3.4 と同じ（拡張版の対応づけは同じ）。描画は試していない |
| 1.x・それ以外の 2.x | 未検証 | `.lilcontainer` の書式とマクロ名が同じなら動く見込み。ROADMAP |

- 対応づけは元の Shader のファイル名（`lts_o.shader` → `lts_o.lilcontainer`）。公式テンプレートの 61 個の `.lilcontainer` を全部入れる（2.3.4 の利用者向け Shader をすべて覆う）。
- lilToon のビルド時最適化（VRChat のアバタービルドで、アバター内で値が一定のプロパティを `#define 名前 定数` にする）: 2026-12-02 に、
  lilToon 2.3.4 自身の最適化の出力を拡張版に読み込ませて**コンパイルエラーになることを再現**し（`_Color` のマクロの再定義と、宣言のない `_ShadowBlur` など）、
  包み直しを直してコンパイルできることを確かめた（§5 の L6）。VRChat のビルドでの確認は NOT RUN。
- lilToon の FakeShadow は独自の頂点関数で描くので、Kakudoll の形状と外観は効かない（元の見た目のまま）。Compiler がビルド報告に出す。
- Built-in RP だけを確かめた。URP・HDRP は未検証（Kakudoll の uniform は `$Globals` にあり、SRP Batcher には対応していない）。

## 4. 判定の基準（測定前に固定。`KakudollLilToonTests`）

| ID | 内容 | 判定 |
|---|---|---|
| L0 | よく使う lilToon の Shader 7 種（lilToon、Outline、Cutout、CutoutOutline、Transparent、TransparentOutline、Lite）に拡張版があり、コンパイルできる | 全部 |
| L1 | 効果なし（形状だけの文書を支持区間の外から見る、適用を止める）は元の lilToon と画素が完全に一致 | 最大差 0 |
| L2 | 外観トラックがあっても支持区間の外では、LUT の half の丸めの差だけ | 各画素 1/255 以内 |
| L3〜L5 | キーの角度（0°・45°・90°・−60°）で、拡張版（GPU）と元の lilToon + CPU Runtime の描画が一致（形状・色・輪郭線の幅・可視性） | 平均 2/255 以下、99 パーセンタイル 32/255 以下（I5 と同じ） |

| L6 | lilToon のビルド時最適化（lilToon 2.3.4 の `lilOptimizer.GetOptimizedText` の出力を、importer と同じ位置で読み込ませる）の後もコンパイルできる。陽性対照（同じ経路の `#error`）が検出され、最適化なしの対照がコンパイルできること | エラー・マクロの再定義の警告なし（opaque・cutout・transparent の pass） |
| L7 | 拡張版の全ての Shader（61 個）の全 pass を同期でコンパイルする（Unity は変種を使うまでコンパイルしないので、取り込みの成否では見えない） | エラー・マクロの再定義の警告なし |
| L8 | 可視性の行で隠した slot が、forward・輪郭線・影のどの pass でも描かれない。基準は描かない Shader に差し替えた描画、陽性対照は行を外して見える slot | 基準との差 8/255 超の画素が 5 以下、陽性対照は 50 超 |
| L9 | 包み直しの一覧と LUT の行（custom_insert.hlsl）が Compiler の表と一致 | 一致 |
| L10 | lilToon の既定の `OVERRIDE_MAIN`（custom.hlsl が写している）が変わっていない | 一致 |
| NC6 | 被覆（背景と違う画素）で、拡張版の形状のフックが効いていること。拡張版と CPU の被覆の XOR、フックを止めた負対照 | XOR 5 画素以下、負対照は 5 画素超 |

試験体は合成（頭部の球、lilToon の輪郭線あり、Keyform 3 キー、色・輪郭線の幅・前髪の可視性）。第三者のアバターは使わない（実在のアバターでの確認は §6）。

## 5. 結果

2026-12-01、Unity 2022.3.62f3、Windows、D3D11、lilToon 2.3.4（[記録](../experiments/VIEW_EDITING_V04_VALIDATION.md)）。

| ID | 判定 | 値 |
|---|---|---|
| L0 | **PASS** | 7 種の Shader に拡張版があり、コンパイルエラーなし |
| L1 | **PASS** | 元の lilToon との画素の差 0（形状だけの文書を支持区間の外から見る、適用を止めてキーの角度から見る） |
| L2 | **PASS** | 差 0（閾値 1/255） |
| L3〜L5 | **PASS** | 平均 0〜0.0008/255、最大 1/255（0°・45°・90°・−60°）。効果のない描画との差は平均 7.7〜22.0/255 |

最初の測定では拡張版がマゼンタで描かれた（`appdata` を custom_insert.hlsl で使っていた。`Shader.isSupported` では検出できない）。
直した内容と、コンパイルエラーの確認を足したことは記録の §3。

2026-12-02（独立監査を受けた修正、同じ環境）:

| ID | 判定 | 値 |
|---|---|---|
| L6（修正前） | **FAIL（再現）** | 3 種の pass とも「`_Color`: macro redefinition」と「undeclared identifier `_ShadowBlur`」「`KdLilFloat`: no matching 2 parameter function」。最適化なしの対照はコンパイルでき、陽性対照は検出された |
| L6（修正後） | **PASS** | 3 種ともエラー・再定義の警告なし |
| L7 | **PASS** | 61 個、問題 0 |
| L8 | **PASS** | 隠した slot と基準の差 0 画素、陽性対照 1447 画素 |
| L9・L10 | **PASS** | 一致 |
| NC6 | **PASS** | 効果 50 画素、拡張版と CPU 0 画素、フックを止めると 50 画素 |
| L0〜L5 | **PASS** | 修正の前後で同じ判定。L1（効果なしで元の lilToon と画素が完全に一致）も保たれた |

2026-12-13、同じバージョンの Unity と lilToon で v0.5 の形状の直線補間を追加検証した。
Yaw 15° で CPU と GPU の被覆の差は 0 画素、形状のフックを止めると 45 画素。判定基準は 5 画素。
以前の版で作った拡張 Shader は §2 の手順 2 を再実行してから焼き直す。古い Shader に `_KdGeometryLinear` がなければビルド報告にも表示される。

## 6. 実在のアバター

商用アバター 2 体（lilToon の Material）で確かめた（[集計](../experiments/REAL_AVATAR_V04.md)）。全 Material に拡張版があり、GPU と CPU の差は平均 0.06/255。
**既知の制約**: 効果を止めた状態でも、髪と顔など重なった層の境で点状に画素が変わる（平均 0.06/255、最大 39/255）。拡張版の頂点 Shader のコードが
lilToon と違い、clip 空間の位置の最後の桁が変わって深度テストの勝ち負けが入れ替わるため。合成の試験体（重なった層がない）では 0。

## 7. ライセンス

lilToon は MIT（Copyright (c) 2020-present lilxyzw）。Kakudoll は lilToon 本体を同梱しない。公式テンプレートの `.lilcontainer` と
`lilCustomShaderInsert.lilblock` を変えずに含める。`custom.hlsl` 内の lilToon 由来の部分（`OVERRIDE_MAIN` の既定の処理を含む）にも
[MIT の表示](../../Packages/jp.vlat.core/Runtime/Shaders/lilToon~/LICENSE-lilToon-template.txt)を残す。
`custom.hlsl`・`custom_insert.hlsl` の Kakudoll 独自の処理と、`lilCustomShaderDatas.lilblock`・`lilCustomShaderProperties.lilblock` の設定は
PolyForm Strict 1.0.0 の対象（[THIRD_PARTY_NOTICES.md](../../THIRD_PARTY_NOTICES.md)）。
