# GPU Runtime の形状の頑健性（一般 Unity）

状態: **測定済み**（2026-12-02）。VRChat クライアントでの結果ではない。
環境: Unity 2022.3.62f3、Windows、D3D11、Editor の batch mode。lilToon 2.3.4・NDMF 1.15.1 を入れた試験用プロジェクト（Windows の TEMP）。
試験: `Packages/jp.vlat.core/Tests/EditMode/Experiments/KakudollGpuRobustnessTests.cs`、読み戻しの Shader は同じフォルダの `KakudollGpuIndexProbe.shader`。
lilToon の拡張版の被覆の試験は `Tests/EditMode/Integrations/LilToon/KakudollLilToonTests.cs` の `GeometryHook_CoverageMatchesCpuRuntime`。

## 0. なぜ足したか

v0.3・v0.4 の GPU の試験は、スケール 1・Bone の rest 回転なし・Q（object ← 頭部 bind の回転）がほぼ単位行列の試験体だけで行っていた。
そのため、形状の中心の式（σ = ‖normalOS‖ でスケールを補い、Q で向きを直す）が誤っていても、既存の 520 件は通る条件だった
（例: Shader の σ を 1 にしても、Q を転置しても、全件 PASS する）。この試験は、そうした誤りが実際に落ちるかを確かめる。

## 1. 方法

- **読み戻し**: 頂点 ID ごとに world 位置を RGBAFloat の 1 画素へ書く点描画（既存の `GpuProbe` と同じ方法）。
  新しい `GpuIndexProbe` は、製品の参照 Shader と同じ頂点入力と、同じ頂点番号のキーワード（UV4〜UV7・頂点 ID）を持ち、
  製品の `KdView`・`KdVisibleView`・`KdDeformView` を製品の頂点関数と同じ順で呼ぶ。製品の Material の値とキーワードをそのまま写す。
  読み戻しの Renderer は専用の Layer に置き、同時にある他の Renderer が写り込まないようにする。
- **参照**: double で Σ w (B P)(p + D)。D は `KeyformReferenceEvaluator`（Core）の値、視点の角度は `AngleEvaluator`（Core）で、どちらも HLSL と独立。
  形状を適用する頂点（ビルドが頂点番号を書いた頂点）は D あり、それ以外は D なしの参照と比べる（＝動いてはいけない）。
- **製品の pass**: 参照 Shader（Kakudoll Toon）と lilToon の拡張版の実際の描画の被覆（背景と違う画素）を、CPU Runtime（同じ Shader / 元の lilToon と BlendShape）の被覆と比べる。

## 2. 判定の基準（事前登録）

閾値は試験コードの定数として、最初の測定の前に書いた。測定の後で変えていない。

| ID | 問い | 判定 |
|---|---|---|
| P | 性質試験: 200 個の固定 seed で、ルートの位置・回転・一様スケール（0.25〜4 の対数一様）、Armature のスケール {1, 100}、Renderer のスケール {0.01, 1, 100}、Bone の rest 回転（〜45°）、rootBone ∈ {Hips, Head, Head の子の Proxy}、体と頭の姿勢（〜40°・60°）、頭部を向かない Camera（0.1〜10 m）、Yaw 1〜16 列 × Pitch 0〜4 段（計 16 キー以下）、±180° をまたぐ支持区間 | 頭部剛体の頂点の誤差 ≤ max(**0.1 mm**, **2e-3**·\|δ\|)、対象外の頂点が動かない、NaN なし、形状を適用する頂点の集合が「頭部剛体・法線長 > 0・差分あり」と一致 |
| NC1 | Push の後で Q を転置する | 頭部の回転 0 では見逃す（≤ 0.1 mm）、回転があれば検出（> 1 mm） |
| NC2 | アバタースケール 2・0.5 で、GPU 用 Mesh の法線を 1/s にする（σ を使わない実装の模擬） | 検出（> 1 mm）。製品の経路は同じ条件で P の判定を満たす |
| NC3 | 頭部の行列の x 行の符号を反転する | ±60° で検出（> 1 mm） |
| NC4 | LUT の行の対応を 1 つずらす | MT8 の比較で、少なくとも 1 つの適用先で 2e-3 を超える |
| NC5 | delta texture のキーの行を 1 つずらす | 検出（> 1 mm） |
| NC6 | lilToon の拡張版で形状のフックを止める（`_KdGeometry` = 0） | 被覆の XOR が **5 画素**を超える |
| NC7 | delta texture に NaN の texel を入れる | NaN として検出 |
| MT1 | アバターと Camera に同じ剛体変換（平行移動 (3, −1, 7)、回転 (20, 130, −40)°） | 頭部局所の結果の差 ≤ **1e-5 m** |
| MT2 | アバターと Camera の距離を s 倍（s = 3、0.25） | 変位が s 倍（相対 **1e-4** + 1e-6·s m） |
| MT3 | Camera をその場で回す・FOV 10°・120°・頭部への線上で 0.3 m・6 m | 結果の差 ≤ **1e-6 m** |
| MT4 | 頂点番号を UV4・UV5・UV6・UV7・頂点 ID（並べ替え）に置く、タイル幅 64 | 位置の差 ≤ **1e-6 m** |
| MT4-a | 並べ替えた Mesh が元の頂点属性（UV0〜UV3）を保つ | 失われた属性なし |
| MT5 | キーと Camera を左右反転 | 結果が左右反転（≤ **1e-5 m**） |
| MT7 | CPU Runtime（BlendShape + `BakeMesh`）・GPU・double の参照 | 頭部剛体の頂点で互いに ≤ **0.1 mm** |
| MT8 | LUT の最終値（GPU の読み戻し）と、`VlatAppearanceBinder` が MaterialPropertyBlock に書く値（Compiler と独立した経路） | 差 ≤ **2e-3**（主色・影色・陰影の境界・輪郭線の幅、Linear の色空間では sRGB → linear に直して比べる） |
| C-Toon | 参照 Shader の描画の被覆が CPU Runtime の被覆と一致 | XOR ≤ **5 画素**（192²）、形状のフックを止めると > 5 画素 |
| C-lil | lilToon の拡張版の被覆が、元の lilToon + CPU Runtime の被覆と一致 | XOR ≤ **5 画素**、NC6 |
| D | 頭部のスケール 0・1e-4 | NaN なし、P の判定 |
| L | 約 20 万頂点 × Yaw 4 列 × Pitch 4 段（16 キー、複数タイル） | P の判定 |
| E | 表情 BlendShape 50%: 法線だけを変える表情 / 法線と接線を変える表情 | 前者は接線長を σ にして P の判定、後者は対象外として報告され動かない（今の製品の規則） |
| U | 頭部のスケールが非一様 (1, 1.5, 0.7)（bind の後で伸ばす） | P の判定（今の製品は満たさない見込み。E0 で 8〜20 mm） |

## 3. 結果

保存した結果: [`experiments/GpuRobustness/results/2026-12-02-unity2022.3.62f3/`](../../experiments/GpuRobustness/results/2026-12-02-unity2022.3.62f3/verdicts.txt)。
判定の再計算: `scripts/check_gpu_robustness_results.py`（license-free checks）。製品コードは main `3390829` のまま（試験だけを足した回）。

| ID | 判定 | 値 | 閾値 |
|---|---|---|---|
| P | **PASS** | 200/200 seed。最大誤差 0.0178 mm（許容の 0.18 倍）、NaN 0、形状を適用する頂点の集合の不一致 0。rootBone は Hips 69・Proxy 67・Head 64、Armature ×1・×100 が各 100、Renderer ×0.01・×1・×100 が 66〜67、Pitch の段 0〜4 が 37〜42、±180° をまたぐ支持区間 107、ルートのスケール 0.25〜3.97、Yaw の列は最大 16 | max(0.1 mm, 2e-3·\|δ\|) |
| NC1 | **PASS** | 回転 0 で 0.0018 mm（見逃す）、回転 (10, 30, −15)° で 6.95 mm（検出） | ≤ 0.1 mm / > 1 mm |
| NC2 | **PASS** | s = 2: 製品 0.0033 mm、σ なし 5.61 mm。s = 0.5: 製品 0.0008 mm、σ なし 2.81 mm | > 1 mm |
| NC3 | **PASS** | +60° 13.10 mm、−60° 13.10 mm | > 1 mm |
| NC4 | **PASS** | 隣の行との差 1.07 | > 2e-3 |
| NC5 | **PASS** | 4.34 mm | > 1 mm |
| NC6 | **PASS** | 形状のフックを止めると被覆の XOR 50 画素 | > 5 画素 |
| NC7 | **PASS** | NaN を 1 頂点で検出 | — |
| MT1 | **PASS** | 1.39e-6 m | 1e-5 m |
| MT2 | **PASS** | s = 3: 許容の 0.119 倍、s = 0.25: 0.010 倍 | 1 |
| MT3 | **PASS** | 回転 1.5e-8 m、FOV 10°・120° 0、0.3 m 1.6e-8 m、6 m 1.5e-8 m | 1e-6 m |
| MT4 | **PASS** | UV5・UV6・UV7・頂点 ID・タイル幅 64 のすべてで差 0 | 1e-6 m |
| MT4-a | **FAIL（製品の不具合）** | 並べ替えた Mesh で UV1・UV2・UV3 が失われる（`KakudollGpuCompiler.Permute` が UV0 しか写さない） | 失われた属性なし |
| MT5 | **PASS** | 最大 1.2e-7 m | 1e-5 m |
| MT7 | **PASS** | CPU − 参照 0.00034 mm、GPU − 参照 0.00114 mm、CPU − GPU 0.00113 mm | 0.1 mm |
| MT8 | **PASS** | 最大 1.85e-4（24 点） | 2e-3 |
| C-Toon | **PASS** | 効果 300 画素、CPU − GPU 0 画素、フックなし 300 画素 | ≤ 5 / > 5 |
| C-lil | **PASS** | 効果 50 画素、CPU − GPU 0 画素、フックなし 50 画素 | ≤ 5 / > 5 |
| D | **PASS** | スケール 0: 0.00008 mm、1e-4: 0.00016 mm、NaN 0 | P の判定 |
| L | **PASS** | 197,505 頂点、影響 33,032 頂点、delta texture 4096 × 216（9 タイル）、最大 0.0041 mm、ビルド 1.1 s | P の判定 |
| E | **PASS** | 法線だけ: 接線長の σ 122 頂点、最大 0.0019 mm。法線と接線: 対象外 122 頂点（報告あり）、動かない | P の判定 |
| U | **FAIL（予測どおり）** | 最大 2.91 mm（許容の 29.1 倍） | P の判定 |

MT4-a と U は、試験に `[Ignore]` と測定値を付けて残した（試験は消さず、閾値も変えない）。直す作業でこの属性を外す。
U は W4（頭部の行列）で、MT4-a は W10（`Permute` が UV0〜UV7 と色を次元を保って写す）で直し、どちらも `[Ignore]` を外して PASS
（[NDMF_OPTIMIZERS.md](NDMF_OPTIMIZERS.md)）。
同じ枝で EditMode を全件実行し、542 件中 540 件 PASS、FAIL 0、Ignore 2（上の 2 件）。既存の 520 件はすべて PASS。

## 4. 測定の途中で直したこと（閾値は変えていない）

| 回 | 起きたこと | 原因 | 対応 |
|---|---|---|---|
| 1 | 11 件が FAIL。誤差が 1.6〜1.7 m（頭の高さ） | **試験の不備**: 負荷の試験体の作成が形式の上限で例外になり、作りかけの試験体（描画が有効な顔）が残った。以後の試験の読み戻しに、その顔が重なって描かれた | 試験体の作成が途中で失敗したら、作った Object を破棄する。顔は完成してから描画を有効にする |
| 1 | 負荷の試験体を作れない（「スパース差分が16 MiBを超えます」） | **事前登録の条件が形式の上限を超えていた**: 20 万頂点すべてに 16 キーの差分を持つ文書は、疎な差分の上限（16 MiB）のため作れない | 頂点数は約 20 万のまま、差分のある頂点を前面の約 3 割（約 3.3 万）にした |
| 2 | MT5 が FAIL（1.70 m） | **試験の不備**: 同じ位置に 2 体の試験体があり、片方の顔がもう片方の読み戻しに写り込んだ | 読み戻しの Renderer を専用の Layer に置き、読み戻しの描画はその Layer だけを描く |

## 5. 分かったこと

- **一様スケールでは、形状の中心の式は正しい。** ルートのスケール 0.25〜4、Armature ×100、Renderer ×0.01・×100、Bone の rest 回転、rootBone の 3 通り、
  ±180° をまたぐ支持区間を含む 200 条件で、頭部剛体の誤差は最大 0.018 mm。これまで製品コードの試験で確かめられていなかった σ と Q を、初めて確かめた。
- **既存の試験が見逃していた誤りを、この試験は落とす。** Q の転置は頭部の回転がなければ見逃す（0.0018 mm）が、回転があれば 6.95 mm。σ なしはスケール 2 で 5.6 mm。
- **非一様スケールの頭部では、今の方式は満たさない**（2.91 mm）。σ と Q が一様スケールを前提にするため。頭部の行列をそのまま渡す方式で直す。
- **並べ替えの経路は UV1〜UV3 を失う**（新しく見つけた不具合）。頂点番号を頂点 ID で渡す選択肢（`ReorderVertices`）を使うと、ライトマップ UV などを使う Shader が壊れる。
- 形式の上限（疎な差分 16 MiB）のため、「20 万頂点すべてに 16 キー」の文書は作れない。負荷の試験は差分のある頂点を約 3.3 万にした。

## 6. 実行していないもの

- ステレオ（`USING_STEREO_MATRICES` と左右の中点）、反射 Camera（斜めの投影・`GL.invertCulling`）、ShadowCaster・深度 texture の輪郭、Windows Player（GPU skinning あり・なし）。NOT RUN。
- VRChat クライアント。NOT RUN。

## 7. 頭部の行列を uniform で受ける経路に替えた後（2026-12-02、同じ日の 2 回目の測定）

製品の変更: 頭部の world 行列を Shader の配列で受け、差分を行列 `G = M⁻¹·H·B` で運ぶ方式を既定にした（[DECISIONS.md](../product/DECISIONS.md) K-063・K-064）。
試験の変更: Q がなくなったので NC1 は「頭部の行列の回転の転置」、NC3 は「頭部の行列の x 軸の反転」に置き換えた。NC2 は S1（法線長）の方式でだけ意味があるので、
その方式でコンパイルして確かめる。表情の試験は両方の方式で行う。次の 2 件を足した（閾値は §2 と同じ考え方で、測定の前に書いた）。

| ID | 問い | 判定 |
|---|---|---|
| NC8 | Material に焼いた頭部の bindpose を転置する | 頭部 Bone の rest 回転があれば検出（> 1 mm） |
| V | 視点の選び方（VRChat の Shader の global を `Shader.SetGlobal*` で模擬）: global なし / Desktop の鏡 / Desktop の鏡 + スクリーンショット / VR の鏡 / VR の鏡 + 手持ち Camera | 選ぶべき点で評価した参照と P の判定で一致し、もう一方の点の参照とは 1 mm を超えて違う |

結果（EditMode 545 件中 544 件 PASS、FAIL 0、Ignore 1 = MT4-a。PlayMode 5 件 PASS）:

| ID | 判定 | 値 |
|---|---|---|
| U（非一様スケールの頭部） | **PASS** | 0.0032 mm（S1 では 2.91 mm） |
| E（表情 50%、行列の方式） | **PASS** | 法線だけ・法線と接線とも、対象外 0、法線長 0 による対象外 0、最大 0.0019 mm |
| E（表情 50%、S1） | **PASS** | 法線だけ: 接線長の σ 122 頂点。法線と接線: 対象外 122（報告あり）、動かない |
| P | **PASS** | 200/200 seed |
| NC1 | **PASS** | 回転 0 で 0.0018 mm、回転ありで 6.89 mm |
| NC3 | **PASS** | ±60° で 8.37 mm |
| NC8 | **PASS** | 製品 0.0017 mm、転置 2.44 mm |
| V | **PASS** | 選ぶべき点で 0.0018〜0.0038 mm、もう一方の点では 13.7 mm。鏡と撮影の flag が同時でも効果は続く |
| 既存の G1・G1-P・N1・A1 | 変化なし | G1 0.00363 mm、G1-P 0.00401 mm、N1 0.0074°、A1 5.7e-4（main と同じ値） |

VR の鏡・ステレオ・Material Contacts が実際にこの配列を書くか（MC-1〜MC-4）は、VRChat クライアントで NOT RUN。

## 8. 静的経路（VRChat 向け、実行時の C# なし。2026-12-04、事前登録）

製品の変更: 所有者の決定（2026-12-04、[DECISIONS.md](../product/DECISIONS.md) K-070）で、VRChat 向けの経路は静的経路にした。
ビルドで対象の SkinnedMeshRenderer の rootBone を頭部にし、描画の Object 行列（`unity_ObjectToWorld`）を頭部の枠として使う（Material の `_KdHeadSource = 1`）。
この行列は TRS(頭部の位置, 頭部の回転, 1) でスケールを持たない（Editor 280/280、VRChat Desktop P4 の H1・P1）ので、形状は S1（法線長）で運び、`G = B` とする。
試験: `Tests/EditMode/Experiments/KakudollGpuStaticRouteTests.cs`（読み戻しは §1 と同じ `GpuIndexProbe`。KakudollGpuRenderer を外して描く）と、
`Tests/EditMode/EditorShell/KakudollStaticRouteBuildTests.cs`・`KakudollAvatarBuildTests.cs`（描画なし）。
閾値は §2 と同じ（頭部剛体の誤差 ≤ max(0.1 mm, 2e-3·|δ|)、負対照は 1 mm を超えて検出）。次の条件は測定の前に書いた。

| ID | 問い | 判定 |
|---|---|---|
| SR1 | 一様スケール 1・1.2・2・0.5 で、頭部を向く Camera 4 つ（Yaw −70〜100°、Pitch −25〜35°）と、体と頭の姿勢 3 つ × 頭部を向かない Camera 2 つ | 頭部剛体の誤差が閾値以内、NaN なし |
| SR2 | §2 の P と同じ生成の 60 seed（スケールはすべて一様、rootBone の指定は ApplyStatic が頭部に替える） | 60/60 seed が閾値以内、NaN なし |
| NC-S1 | 静的経路の Material のまま、rootBone を Hips に戻す。頭部を体に対して回す | 1 mm を超えて検出 |
| NC-S2 | 静的経路で行列の方式（`G = B`、σ なし）を使う | スケール 1 では閾値以内（同じ値）、スケール 2 では 1 mm を超えて検出 |
| SR3 | ApplyStatic の bounds。ビルドの後にアバターのスケールを 1.5 倍にし、体と頭の姿勢を 5 つ変える | 差分を足した全頂点の world 位置が `Renderer.bounds` に入る |
| SB | 体の Mesh（脚・腕・BlendShape）の bounds。関節を最大 90° ずつ回し、アバターのスケールを 0.5〜2 倍にする 200 姿勢 | 全頂点が入る。負対照（rest の頂点だけを囲む頭部局所の箱）ははみ出す |

結果（2026-12-04、Unity 2022.3.62f3、Windows、D3D11。lilToon 2.3.4・NDMF 1.15.1 の試験用プロジェクトで EditMode 606 件すべて合格、Modular Avatar・Avatar Optimizer ありで 610 件すべて合格、PlayMode 5 件合格）:

| ID | 判定 | 値 |
|---|---|---|
| SR1 | **PASS** | スケール 1: 0.0038 mm、1.2: 0.0046 mm、2: 0.0076 mm、0.5: 0.0019 mm（許容に対する比 0.019〜0.076）、NaN 0 |
| SR2 | **PASS** | 60/60 seed、最大の比 0.106 |
| NC-S1 | **PASS** | rootBone が Hips のままだと 8.57 mm（検出） |
| NC-S2 | **PASS** | 行列の方式はスケール 1 で 0.0017 mm（見逃し）、スケール 2 で 5.61 mm（検出） |
| SR3 | **PASS** | bounds の外の頂点 0（ビルドの後にスケール 1.5 倍、5 姿勢 × 3 視点）。Unity が localBounds を rootBone のスケールを含めて変換することもここで確かめた |
| SB | **PASS** | 半径 2.25 m（体の高さ 1.6 m 程度の試験体）、200 姿勢で外の頂点 0。負対照は 6419 頂点がはみ出す |

測定の途中で直したこと（閾値・条件は変えていない）: SR3 の試験体は `updateWhenOffscreen` が有効で、Unity が localBounds を使わずに毎フレーム計算する設定だった（最初の実行で 5113 頂点が外）。
試験の中で無効にして localBounds を確かめるようにし、製品はこの設定の Renderer を報告に書くようにした。Revert の試験の bounds の比較は、Unity の中の表現の違いによる float の丸め（1e-6）を許すようにした。
VRChat クライアントでの製品のビルドは NOT RUN（[確認の手順](VRCHAT_STATIC_ROUTE_CHECK.md)）。

## 9. 静的経路の一人称（Head Chop）の対策（2026-12-06、事前登録）

問題: VRChat は一人称で頭部の Bone をほぼ 0 に縮める（Head Chop）。Unity の SkinnedMeshRenderer の bounds は rootBone の局所空間でスケールを含む（§8 の SR3 で確かめた）ので、
§8 の静的経路のように rootBone を頭部にし、`updateWhenOffscreen` が無効の Renderer は、一人称で bounds がほぼ 0 になって描画されないおそれがある。
Modular Avatar 1.19.3 の `FixupHeadChopRootBone` のコメントにも同じ挙動が書かれている（rootBone が頭部かその子だと、一人称で bounds が縮んで描画されない）。
§8 までの試験は頭部のスケールを変えていなかった。P4 の一人称の card 26 は胸の card で、rootBone を頭部にした Renderer ではない。

製品の変更（K-071）: rootBone を頭部そのものではなく、頭部の子の `Kakudoll Head Frame`（局所の位置 0、回転なし、スケール 1）にする。
VRChat SDK の `VRCHeadChop`（型の名前と reflection で付ける。SDK 3.10.5 の DLL で `targetBones`・`HeadChopBone.transform`・`scaleFactor`・`applyCondition`・`globalScaleFactor`、
部品の数の上限 16 を確かめた）で、この Transform の一人称のスケールを元の大きさ（`scaleFactor` 1、`AlwaysApply`）にする。
この Transform を動かす PhysBone（rootTransform がこの Transform の祖先）があれば、その `ignoreTransforms` に加える。
Object 行列は TRS(頭部の位置, 頭部の回転, 1) のまま（局所の変換が単位なので、§8 の H1 の前提は変わらない）。

一般 Unity では VRChat の Head Chop を模擬する: 頭部の `localScale` を 1e-4 にし、VRCHeadChop の `scaleFactor` 1 の効果として `Kakudoll Head Frame` の `localScale` を 1e4 にする。
これは VRChat の挙動の**模型**で、VRChat クライアントでの確認（[手順](VRCHAT_STATIC_ROUTE_CHECK.md) の S-5）の代わりにはならない。
試験: `KakudollStaticRouteBuildTests.cs`・`KakudollAvatarBuildTests.cs`（描画なし、VRChat SDK の代わりに試験専用の偽の `VRCHeadChop`・`VRCPhysBone`）。次の条件は測定の前に書いた。

| ID | 問い | 判定 |
|---|---|---|
| HC1 | VRChat 向けのビルドの後の構造 | 対象の Renderer の rootBone が頭部の子の `Kakudoll Head Frame`（局所の位置 0・回転なし・スケール 1、world の位置と回転が頭部と一致）。`VRCHeadChop` が 1 つ増え、その `targetBones` が この Transform 1 つ（`scaleFactor` 1、`AlwaysApply`、`globalScaleFactor` 1）。rootTransform が頭部の PhysBone の `ignoreTransforms` に加わり、ほかの PhysBone は変わらない。元のアバターは変わらない。§8 の静的経路の試験（SR1〜SB）はすべて合格のまま |
| HC2 | §8 の SB の体の Mesh を `Kakudoll Head Frame` に付け、Head Chop を模擬し、関節を最大 90° ずつ回す 200 姿勢 | 全頂点の world 位置が `Renderer.bounds` に入る（外の頂点 0）。負対照: 同じ bounds で rootBone を頭部そのものにすると、頂点がはみ出す（> 0） |
| HC3 | アバターに `VRCHeadChop` がすでに上限（16）ある | 17 個目を付けず、警告を出す（ビルドは止めない） |
| HC4 | §8 の SR1 と同じ描画の比較（スケール 1.2、同じ Camera と姿勢）で、rootBone を `Kakudoll Head Frame` にする（Head Chop の模擬なし） | 頭部剛体の誤差が閾値以内、NaN なし（rootBone を頭部の子に替えても Object 行列が変わらない） |

結果（2026-12-06、`d03f729`、Unity 2022.3.62f3、Windows、D3D11。lilToon 2.3.4・NDMF 1.15.1 の試験用プロジェクトで EditMode 610 件すべて合格、
Modular Avatar 1.19.3・Avatar Optimizer 1.9.25 ありで 614 件すべて合格、PlayMode 5 件合格）:

| ID | 判定 | 値 |
|---|---|---|
| HC1 | **PASS** | Head Frame の位置・回転が頭部と一致、`VRCHeadChop`（偽物）が 1 つ増えて `targetBones` が Head Frame 1 つ（`scaleFactor` 1、`AlwaysApply`、`globalScaleFactor` 1）。頭部の PhysBone の除外に追加 1 件、髪の PhysBone と頭部を除外済みの PhysBone は変わらない。VRChat 向けのビルドで rootBone が Head Frame になり、元のアバターは変わらない。MeshRenderer だけのときは作らない。§8 の SR1〜SB は同じ値で合格 |
| HC2 | **PASS** | Head Chop の模擬で 200 姿勢、Head Frame の bounds の外の頂点 0。負対照（rootBone が頭部そのもの）は 13596 頂点がはみ出す（bounds の一辺が 1 mm 未満に縮む） |
| HC3 | **PASS** | 上限 16 のとき 17 個目を付けず、警告 1 件。Head Frame は作る |
| HC4 | **PASS** | 0.0046 mm（許容に対する比 0.046）、NaN 0。同じ seed の SR1（スケール 1.2）と同じ値 |

測定の途中で直したこと: なし。試験用プロジェクトの `Library/PackageCache` が Windows の一時フォルダの掃除で空になっていたので、`Library`（キャッシュ）を消して作り直した。
VRChat クライアントでの確認（Head Chop が実際に `Kakudoll Head Frame` を縮めないこと、一人称で体が消えないこと）は NOT RUN（[確認の手順](VRCHAT_STATIC_ROUTE_CHECK.md) の S-5）。
