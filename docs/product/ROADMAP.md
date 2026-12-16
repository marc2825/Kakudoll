# ROADMAP

2026-12-16 更新。パッケージは 0.1.0（Pre-beta、未リリース）、ファイル形式は v0.5 まで。一般 Unity の Editor・CPU・GPU での試験記録があります。
**VRChat Desktop で確認したのは診断用 Shader です。製品ビルドの動作は未確認です。**
[環境別の対応表](CAPABILITY_MATRIX.md) · [実装レビューと再現条件](REVIEW_2026-12-13.md) · [試験記録](../TESTING.md) · [UE5・MMD の試作と今後](#4-他プラットフォームへの展開)

## 次に進める順序（提案）

今回の修正前、`feature/vrchat-static-runtime`（`52c6eeb`）は `main`（`994db6f`）の 5 コミット先で、PC 向け静的経路と Head Chop 対策を含んでいました。
ローカルの `feature/static-route-head-chop` も修正前の `52c6eeb` を指しており、別途取り込む変更はありません。まず `feature/vrchat-static-runtime` をレビューし、`ef1da90` から分けた [Unity 自動調整](https://github.com/marc2825/Kakudoll/blob/feature/unity-auto-adjust/docs/product/AUTO_ADJUST.md)、UE5、MMD は個別に統合を判断します。
[今回の修正](REVIEW_2026-12-13.md)は [Unity 5 構成の EditMode・PlayMode](../TESTING.md#最新の結果)で全件合格しました。製品の VRChat クライアントでの試験はこれからです。

その後、[実アバター 3 体の比較シーン](../experiments/LOCAL_AVATAR_STATIC_CHECK.md)で、PC 向けの NDMF 処理と Unity 上の描画を確認しました。
2 本のボーンが影響する頂点の計算を改め、同じ編集量で 12 条件すべてが合格しました。次は実機で揺れたときの境界と一人称の表示を確かめます。

| 優先する場面 | 作業 | 完了の判断 |
|---|---|---|
| `main` への統合前 | [差分](https://github.com/marc2825/Kakudoll/compare/main...feature/vrchat-static-runtime)をレビューし、PR に試験結果と未実施項目を添える | v0.4 と v0.5 の保存互換性、GPU の補間、複製外の保護、Head Frame の変更を確認し、PR の CI 結果とスキップ項目を確認する |
| 編集操作の確認 | 試験用 VRM で選択、移動、取消、Undo・Redo、保存、再読込を通す。以前の lilToon 拡張版を使う場合は[再生成する](LILTOON_INTEGRATION.md#2-導入) | 印が変形に追従し、再読込後の形状と外観が保存前と一致する。元の VRM に変更がない |
| 製品の動作確認 | [Desktop の Build & Test](../experiments/VRCHAT_STATIC_ROUTE_CHECK.md) を行う | S-1〜S-7 を個別に記録する。特に S-5（一人称で体が消えない）と S-6（画面端での欠け）を確認する |
| 診断の続き | [P4 の手順](../../experiments/VRCClientValidationP4/CAPTURE_PROCEDURE.md) で撮影 4 を撮り直し、撮影 5a・5b を行う | [P5 の規則](../../experiments/VRCClientValidationP4/CRITERIA.md)を新しい写真に適用。VR は両眼間距離と鏡の描画位置を記録する |
| 次の実装 | PC 向け静的経路での `viewFrame.origin` とスケールの扱いを検討する。衣装統合と PhysBone を含む実アバターでも試す | 原点と倍率を変えたときの角度を CPU と比較し、対応できる範囲を[機能表](CAPABILITY_MATRIX.md)に記載する |
| 公開前に並行して進める | [#1](https://github.com/marc2825/Kakudoll/issues/1) は [Unity CI の設定](../CI_SETUP.md)と公開候補での実行が残る。[#19](https://github.com/marc2825/Kakudoll/issues/19) は `576503d` で表記統一と更新処理を実装 | [公開手順](RELEASING.md)に沿って対象コミットで READY を確認し、[lilToon の帰属表記](../../THIRD_PARTY_NOTICES.md)を所有者が確認する |

## 1. 実装済みの項目と検証範囲

| 項目 | 状態 | 記録 |
|---|---|---|
| Yaw ごとの Keyform の編集・Preview・保存（v0.2） | 完了 | [KEYFORM_V0_2.md](KEYFORM_V0_2.md) |
| キー単位の自動調整 | Editor で試作。手動を既定にし、候補の採用は明示操作 | [操作と検証](AUTO_ADJUST.md) |
| 外観トラック（可視性・透明度・色・数値・ベクトル、v0.3） | 完了 | [TRACK_SEMANTICS.md](TRACK_SEMANTICS.md) |
| CPU Runtime（`KakudollViewDependentPlayer`） | 完了（一般 Unity） | [APPEARANCE_RUNTIME_DESIGN.md](APPEARANCE_RUNTIME_DESIGN.md) |
| GPU Runtime（一般 Unity、C# が毎フレーム頭部の行列を渡す） | 完了 | [APPEARANCE_GPU_VALIDATION.md](../experiments/APPEARANCE_GPU_VALIDATION.md) |
| **Pitch（上下）の格子**（v0.4） | 完了（Editor・CPU・GPU・lilToon・NDMF） | [TRACK_SEMANTICS.md](TRACK_SEMANTICS.md) §8.1、[検証](../experiments/VIEW_EDITING_V04_VALIDATION.md) |
| **法線差分**（Keyform、v0.4） | 完了（形に合わせる・球状・消去・表示、CPU・GPU） | 同上 |
| **テクスチャ**（switch・crossfade、v0.4） | 完了（GPU は主・影・発光。lilToon の GPU は主だけ） | 同上 |
| **Render Queue**（CPU）と**深度オフセット**（GPU）（v0.4） | 完了 | 同上 |
| **輪郭線・陰影の semantic と Shader プロファイル**（v0.4） | 完了（Kakudoll Toon・lilToon 2.x。MToon は Not Verified） | [CAPABILITY_MATRIX.md](CAPABILITY_MATRIX.md) |
| **lilToon 統合**（一般 Unity、lilToon 2.3.4） | 完了 | [LILTOON_INTEGRATION.md](LILTOON_INTEGRATION.md) |
| 形式 v0.5 | 編集後も版と切り替え規則を維持。一般 Unity の GPU にも視点の枠と形状・外観の直線補間を実装 | [形式仕様 §9](TRACK_SEMANTICS.md) |
| GPU の頂点変形と外観 | 一般 Unity では頭部行列が既定。非剛体の頂点は条件付きで局所枠（S2）を使用。色・数値・ベクトルは実行中の元の値に追従 | [非剛体](../experiments/GPU_NONRIGID.md)・[外観 LUT](../experiments/GPU_LUT.md) |
| NDMF 統合 | Generic は NDMF 1.15.1、Modular Avatar 1.19.3・Avatar Optimizer 1.9.25 の一部の組み合わせで確認。VRChat（PC）は SDK 3.10.5 の Editor で静的経路・VRCHeadChop と最適化後の変形を確認 | [ビルドの順序](NDMF_INTEGRATION.md)・[実測 §8・9](../experiments/GPU_ROBUSTNESS.md) |

## 2. 段階（VRChat に向けた順番）

数値の基準は測る前に決める。診断の [P4 Desktop 記録](../../experiments/VRCClientValidationP4/results/2026-12-04-vrchat-desktop-trial-r2/README.md) を旧手順 V1〜V10 に対応付けると、5 件が INCONCLUSIVE、5 件が NOT RUN で、全体は NO-GO。
静的経路にない Proxy などの条件は次の測定前に整理し、古い判定は残す。製品の S-1〜S-7 は別に記録する。

| 段階 | 内容 | 状態 |
|---|---|---|
| 1 | Preview と参照計算を突き合わせる | 完了（2026-10） |
| 2 | ゲーム実行中に GPU で変形する（一般 Unity） | 完了（0.0036 mm、Pitch の格子 0.004 mm） |
| 3 | 複数の Camera と、同時に見ている複数の人 | 一般 Unity の複数 Camera は完了（GPU）。VRChat の複数観測者は未確認 |
| 4 | VRChat の制約と製品ビルド | P4 の Desktop で鏡と一人称の視点、頭部の回転、行列と法線のスケールを確認。一部の目視項目は撮影後の記憶に基づく。手持ち Camera は新しい写真が必要。製品ビルドは未実施 |
| 5 | VRChat とヘッドセット | 未実施。[P4 の撮影 5a・5b](../../experiments/VRCClientValidationP4/CAPTURE_PROCEDURE.md) でステレオと鏡を診断する。製品で左右の形状が一致するかも別途確かめる |

## 3. 残っている項目

### 形式 v0.5 の残作業

| 項目 | 優先度 | 完了条件 |
|---|---|---|
| 静的経路の `viewFrame.origin` | 中 | 頭部のスケールを含まない行列でも、原点の移動量とアバターのスケールを変えたときに CPU と角度が一致する。現在は回転だけを使い、原点の制約を報告する |
| Editor の設定 UI | 中 | 視点の枠と補間方法を指定し、プレビュー・Undo・保存・再読込で値が一致する |

### 3.1 VRChat Runtime

| 項目 | 現状 | 優先度 | 残作業 | 障壁 | 依存 | 完了条件 | 検証方法 |
|---|---|---|---|---|---|---|---|
| C# を使わない VRChat 向け GPU Runtime | 作業ブランチで実装（[K-070・071](GPU_RUNTIME_DESIGN.md)）。[SDK と最適化ツールを含む Editor 試験](../experiments/NDMF_OPTIMIZERS.md)まで完了 | 高 | 製品の組み込みと描画を試す。定量比較の測定方法を決める | 体の bounds 拡大、Animator が動かす Bone の判定 | VRChat SDK・NDMF・Desktop | 合成アバターで Desktop・鏡・撮影 Camera の形状が CPU 参照と 0.1 mm 以内 | [S-1〜S-7](../experiments/VRCHAT_STATIC_ROUTE_CHECK.md) は目視。0.1 mm の判定には別途測定が必要 |
| アバタースケール変更への正式対応 | P4 で 1.2045 倍、一般 Unity の静的経路で 0.5〜2 倍を試験 | 中 | 製品でのスケール変更、任意で別の倍率で P4 撮影 | 頭部の行列はスケールを含まない | Desktop | スケールに比例して変形する | S-3 と P4 の法線長の診断 |
| VRChat 固有の視点の選び方 | K-063。Desktop の鏡・一人称は診断済み | 高 | 手持ち Camera で鏡を入れずにアバターを直接撮る | 最初の写真で P5 の規則を作ったため新しい写真が必要 | P4 の撮影 4 | 新規写真で `view_handheld_camera_p5` が PASS | [P5 の基準](../../experiments/VRCClientValidationP4/CRITERIA.md)。製品は別途 S-4 |
| 鏡と撮影 Camera の競合の扱い | K-063 で投影中心を使用。鏡越しの写真は P5 の対象外 | 中 | 同時に両方の flag が立つときの製品の描画を確かめる | 直接撮影とは視点が異なる | Desktop | 鏡の pass で効果が止まらず鏡の投影中心に合う | P4 の photo1・2 を参考に手順を決めて撮影 |
| Stereo 描画 | Unity 内で中点を模擬。両眼間距離がない場合の判定は修正済み | 中 | HMD で直接像と鏡を撮影 | 左右の目の記録 | HMD | 両眼間距離 45〜80 mm、鏡の距離がその半分 ±5 mm。製品の左右差は別途測定 | P4 撮影 5a・5b |
| Face Mirror・Head Chop | K-071 の模型と実 SDK での設定を確認。製品の一人称・Face Mirror は未確認 | 高 | 顔と体が同じ Mesh のアバターで下を向く。Face Mirror は別に試す | Head Chop が無効な場合や設定上限の影響 | PC 静的経路 | 一人称で体が欠けず、画面端でも早く消えない | S-5・S-6。Face Mirror は旧 V6 の条件を確認 |
| 複数観測者 | GPU 方式は Camera ごとに計算するので原理上は成り立つ | 中 | 他人から見た描画の確認 | 2 アカウント・2 台が必要 | 実機 | 各観測者の視点で正しい | 2 人での撮影 |
| Desktop / HMD での実機検証 | 旧 V1〜V10 は全体 NO-GO | 高 | 静的経路に合わせて Proxy・OFF などの検証条件を見直す | 診断用と製品の差 | 実機 | 変更理由と各項目の証拠を残す | [旧項目との対応](../../experiments/VRCClientValidationP4/results/2026-12-04-vrchat-desktop-trial-r2/README.md) |
| VRChat 向け NDMF ビルドの最終検証 | PC は SDK 3.10.5 で合成アバターと実アバター 3 体の NDMF 処理を確認。Android・iOS は部品除去の関数を試験 | 高 | PC 向け Build & Test で製品の表示を確認。モバイルは任意 | SDK の最終処理とクライアントでの表示が未確認 | SDK・NDMF | 対象に効果が入り、複製外が変わらず、Kakudoll の実行時コンポーネントが 0 | [Build & Test](../experiments/VRCHAT_STATIC_ROUTE_CHECK.md) とビルド報告 |

### 3.2 Geometry

| 項目 | 現状 | 優先度 | 残作業 | 障壁 | 依存 | 完了条件 | 検証方法 |
|---|---|---|---|---|---|---|---|
| PhysBone で揺れる部位の視点依存の変形 | 実モデルのボーンを 4 軸で ±20° 回し、最大誤差は C で 0.098470 mm、D で 0.068423 mm | 中 | 実際の揺れで C と D の境界を比較する | 表情の法線・接線、Animator は自動判定外 | SDK・動く部位 | 除外・近似の内訳が報告と一致し、揺れで裂けない | [非剛体の試験](../experiments/GPU_NONRIGID.md) と S-7 |
| S2-A・S3・CTT | S2 は製品に実装。S2-A・S3 は不採用（K-065）、CTT は研究段階 | 低 | S2 の精度で不足が出たときに再検討 | 表情との非可換、接線の扱い | S2 の実測 | 事前に定めた精度を満たす | E0・E1 と同じ方法 |
| 複数 Bone の影響を受ける頂点 | S2 は静止時に首の段差を解消。頭部 40° 回転で 0.82 mm の誤差 | 中 | 可動範囲で誤差を測り、近似と除外の境界を確認 | 回転差が大きい姿勢で誤差が増える | 実アバター | 首の境界で段差が出ない | [N-4](../experiments/GPU_NONRIGID.md) と画像比較 |
| 非一様・負のスケール | 一般 Unity の行列方式では頭部の非一様スケールを試験済み。静的経路の S1 には制約 | 低 | 負のスケールと静的経路の対応範囲を明示 | S1 の前提が崩れる | — | 検証済み範囲と警告が一致 | [設計 §7・8](GPU_RUNTIME_DESIGN.md) |
| 表情 BlendShape との共存 | 頭部剛体は一般 Unity の行列方式で対応。静的経路の S1 は法線が変わるとき接線長を使い、両方変わると対象外 | 中 | 表情と法線差分を同時に効かせたときの検証 | 表情が法線を回す | — | 誤差が基準内 | 実在のアバター |
| 複数メッシュ・複数グループの同時編集 | 1 グループだけ | 中 | 形式と Editor の拡張 | 合成の順序 | — | 前髪と顔を同時に編集できる | Editor の試験 |
| 大きなメッシュでの速さ | 13 万頂点で確定・元に戻すに 0.2〜0.3 秒 | 低 | 差分の保存形式の最適化 | — | — | 0.1 秒以下 | 既存の性能試験 |
| 真上・真下での Yaw だけのトラック | 極で Yaw が定まらず切り替わることがある（格子のトラックは極で中立） | 低 | 極の近くで Yaw だけのトラックを弱める選択肢 | 既存データの見た目を変えない必要 | — | 極で連続 | 単体試験 |
| 球面上の視点のパラメータ化 | 不採用（格子を採用、§8.1） | 低 | 必要になったら再検討 | UI と GPU の複雑さ | — | — | — |

### 3.3 Appearance

| 項目 | 現状 | 優先度 | 残作業 | 障壁 | 依存 | 完了条件 | 検証方法 |
|---|---|---|---|---|---|---|---|
| テクスチャ（残り） | GPU は主・影・発光の差し替え 3 枚まで、lilToon の GPU は主だけ。法線マップは CPU の切り替えだけ | 中 | lilToon の影・発光・法線マップ、差し替え 4 枚以上、Pitch での crossfade の重みの厳密化（今は標本の間を線形補間） | lilToon の内部のテクスチャの取得に安全なフックがない | — | GPU と CPU の描画が一致 | 画像比較 |
| VRChat での視点依存の描画順序 | GPU では Render Queue を視点ごとに変えられない（深度オフセットで代替） | 中 | ステンシル・複数 pass（目を前髪の上に描く層の可視性を視点で切り替える）の検討 | 描画順は Material 単位で固定 | VRChat Runtime | 目と前髪の前後を視点で入れ替えられる | 画像比較 |
| 高度な法線・接線の編集 | 形に合わせる・球状・消去。接線そのものの編集はない | 低 | 法線の筆（塗る道具）、接線の編集、法線マップとの整合 | Normal Map の空間との整合 | — | 道具ごとの試験 | Editor の試験 |
| 高度な陰影の編集 | 影色・境界・ぼかし・光の向き（プロファイルのある Shader） | 低 | 影のテクスチャ・2 段目の影など Shader ごとの拡張 | Shader ごとの仕様 | プロファイル | 再現度の報告どおり | 画像比較 |
| ヒステリシス | なし（v0.1 にはある） | 低 | 切り替えの行き帰りで角度を変える | GPU では状態を持てない | — | CPU で実装 | 単体試験 |
| 複数 Layer / Track の競合の解決 | override 1 本 + 積 + 和（K-046）、texture・renderQueue は 1 本 | 低 | 優先度・重みの指定 | 形式の拡張 | — | — | — |
| MToon のプロファイルの検証 | 公開仕様のプロパティ名で実装、試験なし（Not Verified） | 中 | MToon の Material での試験 | — | — | CPU の書き込みが期待どおり | EditMode 試験 |
| lilToon の拡張版の「効果なし」での完全一致 | 合成では完全一致、実在のアバターでは重なった層で最大 39/255 の点状の差 | 低 | 頂点の位置の計算を lilToon と同じ順にする工夫 | コンパイラの最適化 | — | 実在のアバターで差 0 | 画像比較 |

### 3.4 Ecosystem

| 項目 | 現状 | 優先度 | 残作業 | 障壁 | 依存 | 完了条件 | 検証方法 |
|---|---|---|---|---|---|---|---|
| Avatar Optimizer との互換性 | 1.9.25 の Merge Skinned Mesh・Remove Mesh In Box・Trace and Optimize を Generic と VRChat（PC）で検証 | 中 | 実アバターでマスクによる削除と複数の設定の併用を確認 | 結合で Renderer が消える | 静的経路 | 最終 Mesh の変形が参照と一致 | [NDMF の試験](../experiments/NDMF_OPTIMIZERS.md)を拡張 |
| Modular Avatar との互換性 | 1.19.3 の Mesh Cutter・Shape Changer の削除・Mesh Settings を Generic と VRChat（PC）で検証 | 中 | 衣装の統合（Merge Armature）後の変形を確認 | — | — | 可否を記録 | 同上 |
| Poiyomi など他の Shader | 未対応（プロファイルなし。CPU のプロパティ名の操作はできる） | 低 | プロファイルと GPU の拡張 | Shader ごとの拡張の仕組み・ライセンス | — | プロファイルの試験 | 画像比較 |
| lilToon の他の版 | 2.3.4 だけ検証。2.3.2 は Shader の一覧が同じ | 中 | 2.3.2・最新の 2.x・1.x での試験、lilToon のシェーダー設定の最適化との組み合わせ | 書式の変更 | — | 版ごとの L0〜L5 | `KakudollLilToonTests` |
| URP・HDRP | 未検証（Built-in だけ） | 低 | lilToon の URP の pass、SRP Batcher | uniform の置き場所 | — | 画像比較 | — |
| 対応プラットフォームの拡大 | Windows・D3D11 だけ | 低 | macOS・Linux・Android（Quest） | Quest の Shader の制限 | — | 各環境の試験 | CI |

### 3.5 品質・配布

| 項目 | 現状 | 優先度 | 残作業 | 障壁 | 依存 | 完了条件 | 検証方法 |
|---|---|---|---|---|---|---|---|
| パフォーマンス | GPU フックの追加は 7 万頂点で +4〜5 µs/描画（E1）。Pitch の LUT は配置によって異なる | 中 | lilToon の拡張版の GPU 時間、Pitch の標本数の調整 | 測り方の分解能 | — | 記録 | GPU タイムスタンプ |
| 大規模アバターでの検証 | 一般 Unity で 2 体、VRChat PC 向けの Editor 試験で 3 体を確認 | 中 | 衣装の統合、装飾の多いアバター、全身の Keyform | — | — | 記録 | [実アバターの試験](../experiments/LOCAL_AVATAR_STATIC_CHECK.md) |
| メモリ消費の削減 | [単一の Pitch トラックを含む試験](../experiments/GPU_LUT.md) で旧配置の 0.077 倍。密な配置では 1.34 倍 | 低 | 複数トラックの密な行を削減する | 乗算の精度 | — | 対象の行で半分以下 | 同じ入力で誤差とバイト数を比較 |
| ユーザビリティ評価 | [#11](https://github.com/marc2825/Kakudoll/issues/11) の移動中の選択表示を修正 | 中 | 文言、操作範囲、両テーマでの試用 | 実際の VRM での操作感は未確認 | Unity | 選択から変形・保存まで操作できる | 実操作と画像比較 |
| ドキュメント・チュートリアル | 文書は機能ごと。チュートリアルなし | 中 | 画像つきの手順 | — | — | — | — |
| パッケージ配布・リリース準備 | Git URL で導入。VPM・タグ・リリースなし | 中 | VPM リポジトリ、ライセンスの見直し | ライセンス方針 | — | タグとリリース | [RELEASING.md](RELEASING.md) |
| CI の Unity 試験 | 当面は [PC での一括検証](../TESTING.md#手元での-unity-一括検証)をマージ前に実行。Actions 上は未実施 | 高 | CI で利用できるライセンスの確認、公開候補での再実行 | 所有者の設定 | [#1](https://github.com/marc2825/Kakudoll/issues/1) | EditMode・カバレッジ・PlayMode・性能が PASS | GitHub Actions の `release_check` |

### 3.6 画像・文章を使った編集支援

`feature/unity-auto-adjust` では手動を既定にして、選択中のキーでプリセット、左右の輪郭合わせ、目標 PNG（単色背景と閉じた線画を含む）、定型的な日本語、任意のローカル LLM を試せる。定型文と LLM の提案が違えば選択を求める。変更点を見てから適用でき、1 回の Undo で戻せる。[操作と検証結果](AUTO_ADJUST.md)

| 優先 | 次に試すこと | 完了の目安 |
|---|---|---|
| 高 | 目標を人が描いたケースと誤補正を記録する | 回転・髪の遮蔽・意図的な左右差を含め、採用率、手直し量、別視点での悪化、手動と比べた時間を測る |
| 高 | 複数ビューの整合、境界と奥行きの保護 | 正面・横・上下の目標を同じ形に反映し、別視点の輪郭、自己交差、表情やボーンの変形を確認する。改善しない場合は提案を保留する |
| 高 | 文章の対象・方向・数値の取り違えを減らす | 開発用の 25 文と別に、否定、複合指示、曖昧な表現を含む例文を用意する。全体と下側の幅の混同など、比較や保留をせずに誤った候補を出した割合も測る |
| 中 | ローカルでの写真・イラストからの部位抽出 | 利用条件を確認したデータで目・口・輪郭を区別し、髪や手などで隠れた部位と信頼度が低い点は保留する。入力の修正もできる |
| 中 | 隣接キーと Pitch の格子への展開 | 手動で作ったキーをロックし、補正前後の移り変わりを比較する。採用したキーだけ一括で戻せる |
| 中 | モデル配布条件と実行環境の調査 | モデルなしで使える経路を保ち、必要容量、処理時間、外部送信の有無、学習素材の利用条件を明記する |

## 4. 他プラットフォームへの展開

Unity の編集手順を保ち、同じモデルの角度ごとの形状をほかの環境で使えるようにする。UE5 と MMD は別ブランチで試作した。どちらも対象は位置差分で、Unity 版の外観や法線の調整は移さない。VRChat の実機検証は §3.1 を参照。

### 4.1 共通の入力

- [Unity から基準メッシュを書き出す](../../platforms/shared/README.md)手順に沿って、[文書と外部バッファ](../spec/02_FORMAT_SPEC.md) に、同じモデルの補正前の形状 `.kdmesh` を組み合わせる。形状とトポロジーの両方を照合する。基準メッシュ、変換結果、検証時の一時データは素材と同様に管理する。
- Unity の自動調整、UE5、MMD の 3 ブランチで基準メッシュの出力と読み込みを共通化した。Unity は手動でも自動でも、確定して保存した文書から変換できる。顔と髪など別の文書を同じモデルに追加する場合、変換時に文書ごとに異なる `--part` を指定する。
- 顔と髪などが同じ座標に重なる場合、UE5 は **Imported Material Slots**、MMD は `--material` で対象を選べる。選択範囲の頂点から倍率と原点を推定する機能は任意。動く頂点を選択外の面と共有する場合は、対象を明示して停止する。
- [VLat.Core](../../Packages/jp.vlat.core/Runtime/Core/Evaluation/) の補間を基準にする。視点の枠とメッシュの座標変換を分け、頂点が特定できない場合は停止する。`python3 scripts/run_license_free_checks.py` で各ブランチに含まれる変換ツールも検査する。

### 4.2 試作の到達点と次の確認

**[UE5 の導入と試験](https://github.com/marc2825/Kakudoll/tree/feature/ue5-foundation/platforms/ue5)**　`feature/ue5-foundation` で `.kdu` の変換・インポート、複製の各 LOD への Morph Target 追加、Blueprint とカメラによる再生を実装した。軸の自動判定と、全身の一部への適用を選べる。

- UE 5.8.4 で 4 プロファイル・572 視点を比較し、保存と再読込を確認した。Win64 Development の合成モデルで本体と撮影用の 2 視点を使い、3 段階の LOD と補正の解除・再開を 100 周繰り返した。Vulkan / SM6、D3D12 / SM6、D3D11 / SM5 の各 4,200 回の変位が 0.001 px の記録精度で一致し、期待値からの最大誤差は 0.301 px だった。
- 市販モデル 3 体の FBX に、Unity で自動調整した顔の補正を追加した。既存 1,651 モーフを照合し、表情を併用した 205,113 頂点の検査で最大誤差は 0.000016 cm 未満。3 体とも一時プロジェクトでスケルトンを含む保存・再読込とパッケージ化を通し、4 方向の深度で補正・保持・解除を確認した。
- FBX の法線を維持した同じ 3 体で、補正・保持・解除を確認した。Vulkan、D3D12、D3D11 で変化した画素数が一致し、解除後に差が残った画素は 0 だった。`--pose-bone Head` で正面・左右 30 度の姿勢を比較し、補正前と解除後の複製は UE への取り込み後の元メッシュと位置・法線・接線が一致した。
- D3D11 で Compute Skin Cache が無効だと各 LOD の最初の変形が 1 フレーム残る。GPU モーフ設定を確認し、対象だけにキャッシュを許可する任意の Blueprint ノードを追加した。プロジェクト全体で無効な場合は設定を維持して中止する。
- 同じ 3 体を補正前の状態で Unity と比較した。FBX の法線を使うと、重複位置などを除いた顔の 19,782 頂点で正面の法線の角度差の中央値が 20.01 度から 0.25 度に減った。位置を照合した 19,886 頂点では、頭部を左右 30 度回したときの最大差がスキンウェイトの 16 ビット化で約 0.149 mm から 0.028 mm に減った。いずれも検査時に選択できる。
- 次は実際のアニメーションと衣装を併用し、全身のボーン数制限と陰影、長時間の描画負荷、GPU メモリ不足時の挙動を測る。ほかの GPU と UE の別バージョンでも確認する。

**[MMD の変換手順](https://github.com/marc2825/Kakudoll/tree/feature/mmd-foundation/platforms/mmd)**　`feature/mmd-foundation` で PMX の複製に頂点モーフを追加し、視点 CSV またはカメラ VMD と頭部の動きから VMD 0002 を作成する。軸・倍率・原点の推定、元のモーションの引き継ぎ、補正のパーツ別・区間別の撮り直しに対応した。

- MikuMikuDance 9.32 x64 で開けるよう、標準出力は PMX 2.0・UTF-16LE とした。合成モデルでカメラ補間、既存表情、別パーツの物理、PMM 再読込、2 パーツの同時補正を確認した。8 条件でモーフの表示 6,413 件が小数 4 桁の精度で一致した。
- 市販 3 体の頂点と三角形を使った数値試験用 PMX で、並び替え、別パーツ、6 組の対応点からの座標の推定を確認した。合計 27,241 件の位置差分と各 121 フレームの補正を照合した。
- 同じ 3 体の試験用 PMX に別材質の三角形を重ね、元の材質を指定すると、対応点を与えずに全 27,241 件を再現できた。追加した三角形に補正は入らなかった。
- Windows 版でカメラ連動・材質ごとの 2 パーツ・区間の撮り直しを出力し、MMD 本体の表示 2,783 件を追加で照合した。事前の `--dry-run` では出力名を省略でき、対象と動く頂点の数を確認できる。
- 3 体の顔のボーン階層、ウェイト、既存表情を使った試験用 PMX では、近い頂点のため 2 体で変換が止まっていた。頂点数を変えずに十分な距離差がある候補を区別し、3 体とも一対一で転送できた。MMD 本体の表示 726 件が一致した。
- IK や付与で動く頭部について、Blender が評価した姿勢を CSV に書き出せるようにした。合成モデルの 121 フレーム、605 件の重みを VMD からの直接計算と比較し、最大差は 0.000292 未満だった。頭部に固定軸がある例でも出力を確認した。
- 次は配布元が用意した全身リグ付き PMX で、IK・付与・物理に対する Blender と MMD 本体の頭部姿勢の差を測る。PMX 2.1 固有のデータは互換性を確認し、QDEF の近似は明示指定時に限る。

**Blender**　Keyform をシェイプキーに変換して Python で再生する構想。共通の合成モデルで正面・斜め・横・上下を Unity と比較し、軸の反転や倍率のずれを検出する。

### 4.3 その先の検討候補

- **MMD のリアルタイム表示**　MME などでカメラと頭部の位置・向き、頂点の対応を取得できるかを調べ、既存エフェクトとの併用を試す。
- **UE の両眼・鏡**　現状の撮影用メッシュの複製では扱えない、同じメッシュへの視点別の補正を検討する。[World Position Offset](https://dev.epicgames.com/documentation/unreal-engine/world-position-offset-material-functions-in-unreal-engine) などを試し、影と境界も確認する。
- **Godot・Web**　Godot の Blend Shape やブラウザ上の Three.js で、共通の試験データを使って再生を試す。必要に応じて WebGPU での変形も検討する。
- **データ交換と編集環境**　複数の環境で必要になった情報を整理し、VRM・glTF の拡張案や Unity から独立した編集アプリの必要性を検討する。
