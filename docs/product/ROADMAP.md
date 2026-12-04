# ROADMAP

2026-12-01 更新（v0.4: 編集機能の拡充・lilToon・NDMF）。対応状況の一覧は [CAPABILITY_MATRIX.md](CAPABILITY_MATRIX.md)。
今は Pre-beta で、一般 Unity（Editor・CPU Runtime・GPU Runtime）で動きます。**VRChat クライアントで確かめた機能はまだありません。**
VRChat で確かめるまでは「VRChat 対応」とは書きません。数値の基準は測る前に決め、結果を見てから変えません。

## 1. 完了した項目

| 項目 | 状態 | 記録 |
|---|---|---|
| Yaw ごとの Keyform の編集・Preview・保存（v0.2） | 完了 | [KEYFORM_V0_2.md](KEYFORM_V0_2.md) |
| 外観トラック（可視性・透明度・色・数値・ベクトル、v0.3） | 完了 | [TRACK_SEMANTICS.md](TRACK_SEMANTICS.md) |
| CPU Runtime（`KakudollViewDependentPlayer`） | 完了（一般 Unity） | [APPEARANCE_RUNTIME_DESIGN.md](APPEARANCE_RUNTIME_DESIGN.md) |
| GPU Runtime（一般 Unity、C# が毎フレーム頭部の行列を渡す） | 完了 | [APPEARANCE_GPU_VALIDATION.md](../experiments/APPEARANCE_GPU_VALIDATION.md) |
| **Pitch（上下）の格子**（v0.4） | 完了（Editor・CPU・GPU・lilToon・NDMF） | [TRACK_SEMANTICS.md](TRACK_SEMANTICS.md) §8.1、[検証](../experiments/VIEW_EDITING_V04_VALIDATION.md) |
| **法線差分**（Keyform、v0.4） | 完了（形に合わせる・球状・消去・表示、CPU・GPU） | 同上 |
| **テクスチャ**（switch・crossfade、v0.4） | 完了（GPU は主・影・発光。lilToon の GPU は主だけ） | 同上 |
| **Render Queue**（CPU）と**深度オフセット**（GPU）（v0.4） | 完了 | 同上 |
| **輪郭線・陰影の semantic と Shader プロファイル**（v0.4） | 完了（Kakudoll Toon・lilToon 2.x。MToon は Not Verified） | [CAPABILITY_MATRIX.md](CAPABILITY_MATRIX.md) |
| **lilToon 統合**（一般 Unity、lilToon 2.3.4） | 完了 | [LILTOON_INTEGRATION.md](LILTOON_INTEGRATION.md) |
| **NDMF 統合**（Generic platform。VRChat の PC は静的経路、Android・iOS では外す） | Generic は完了（NDMF 1.15.1）。VRChat の静的経路は実装（2026-12-04、関数の試験まで。VRChat SDK を入れた環境と VRChat クライアントでは未実施） | [NDMF_INTEGRATION.md](NDMF_INTEGRATION.md) |

以前の「段階 6（その先）」にあった「Pitch での切り替え」「法線・接線の差分」は上の表へ移した（完了したため。消したのではない）。

## 2. 段階（VRChat に向けた順番）

前の段階の条件を満たしてから次へ進む。うまくいかない条件に当たったら、その段階で止めて理由を残す。

| 段階 | 内容 | 状態 |
|---|---|---|
| 1 | Preview と参照計算を突き合わせる | 完了（2026-10） |
| 2 | ゲーム実行中に GPU で変形する（一般 Unity） | 完了（0.0036 mm、Pitch の格子 0.004 mm） |
| 3 | 複数の Camera と、同時に見ている複数の人 | 一般 Unity の複数 Camera は完了（GPU）。VRChat の複数観測者は未確認 |
| 4 | VRChat の制約を調べる（全 pass、Head Chop、PhysBone、GPU skinning、lilToon・NDMF・Avatar Optimizer） | 一部（P2 の 1 枚目の撮影。lilToon・NDMF は一般 Unity まで）。2026-12-04 に P4 の診断（[手順](../../experiments/VRCClientValidationP4/CAPTURE_PROCEDURE.md)）で VRChat Desktop を撮影し、鏡と一人称（Head Chop 中）で P1・P2・H1・視点を確認（目視の項目は操作者の記憶による答え）。手持ち Camera は効果が止まらないことを事後に確認したが、判定には新しい写真が要る（P5）。Material Contacts は未確認。VR は後日（行 5） |
| 5 | VRChat とヘッドセットで確かめる（[手順](../experiments/VRC_CLIENT_SESSION_GUIDE.md)） | 未実施。P4 の VR の撮影（[撮影 5a・5b](../../experiments/VRCClientValidationP4/CAPTURE_PROCEDURE.md)）は後日に行う |

## 3. 残っている項目

各項目: 現状 / 優先度（高・中・低）/ 残作業 / 技術的な障壁 / 依存 / 完了条件 / 検証方法。

### 3.1 VRChat Runtime

| 項目 | 現状 | 優先度 | 残作業 | 障壁 | 依存 | 完了条件 | 検証方法 |
|---|---|---|---|---|---|---|---|
| C# を使わない VRChat 向け GPU Runtime | 静的経路を実装（2026-12-04、K-070、[設計 §8](GPU_RUNTIME_DESIGN.md)）。一般 Unity の試験で検証（[GPU_ROBUSTNESS.md](../experiments/GPU_ROBUSTNESS.md) §8）。製品のビルドは VRChat クライアントでは未実施 | 高 | VRChat Desktop の Build & Test で製品のビルドを確かめる（[手順](../experiments/VRCHAT_STATIC_ROUTE_CHECK.md)、未実施）。手持ち Camera の写真（P5）。VR（段階 5） | 体の Mesh の bounds が大きくなる（パフォーマンスランク）。Animator が動かす Bone は頭部剛体と判定される | P4（Desktop で達成。§6 の条件は手持ち Camera を除き達成） | 合成アバターで、VRChat Desktop・Mirror・撮影 Camera の形状が CPU 参照と 0.1 mm 以内 | [手順書](../experiments/VRC_CLIENT_SESSION_GUIDE.md) の card と撮影 |
| アバタースケール変更への正式対応 | P4（2026-12-04、スケール 1.2045）で H1（model 行列のスケール 1）と P2（‖normalOS‖ = world スケール、Renderer ×100 にも比例）を確認。静的経路は S1 でスケールを運ぶ（一般 Unity でスケール 0.5〜2 を試験）。2 つ目のスケールの撮影は任意で未実施 | 中 | 2 つ目のスケールの撮影（任意）、製品のビルドでのスケール変更の確認 | — | 撮影 | σ が両スケールで期待どおり | P2 card の読み取り（`decode_card_robust.py`） |
| VRChat 固有の視点の選び方 | 決定（K-063）。Desktop の鏡・一人称は P4 で確認。手持ち Camera は事後の確認だけ（P5 の新しい写真が要る）。VR は未確認 | 高 | 手持ち Camera の写真（P5）、VR の鏡 | VRChat のスクリーンショットで鏡を撮ると mirror mode と camera mode が同時に立つ（status 2、2026-11-30） | 撮影 | 組み合わせごとの方針を決めて文書化 | 手順書 A1〜A6 |
| 鏡と撮影 Camera の競合の扱い | 決定（K-063: 止めない。撮影の pass の投影中心を使う）。実機では未判定（P5） | 中 | P5 の写真で確かめる | 公式資料に mirror mode = 2 の記述がない | 上 | 決定を DECISIONS に記録 | 撮影 |
| Stereo 描画 | Unity 内の模擬（中点）だけ | 中 | VR の左右の目で同じ形になるかの確認 | HMD での撮影 | 実機 | 左右の差が基準内 | 手順書 §6 |
| Face Mirror・Head Chop | Desktop の一人称（Head Chop 中）で胸の card が効果を保つことを P4 で確認（診断の Shader）。製品の Shader では未確認 | 中 | 頭を縮める描画で頭部の基準が崩れないかの確認 | VRChat の内部の挙動 | 実機 | 破綻しない | 手順書 V7 |
| 複数観測者 | GPU 方式は Camera ごとに計算するので原理上は成り立つ | 中 | 他人から見た描画の確認 | 2 アカウント・2 台が必要 | 実機 | 各観測者の視点で正しい | 2 人での撮影 |
| Desktop / HMD での実機検証 | Desktop: P3・P4 の診断（2026-12-04）。HMD は未実施 | 高 | 手順書の全項目 | 人の操作が必要 | — | 手順書の全項目の記録 | 手順書 |
| VRChat 向け NDMF ビルドの最終検証 | 静的経路の pass を実装（PC: Resolving で永続 ID、Optimizing で焼いて rootBone を頭部に、Kakudoll の部品をすべて外す。Android・iOS は外す）。関数の試験だけ（試験環境に VRChat SDK がないため、NDMF の VRChat platform そのものは未実施） | 中 | VRChat SDK を入れた環境での NDMF の VRChat platform、アップロード前の検査 | VRChat SDK とアカウント | VRChat Runtime | 任意の C# が残らず、ビルドが通る | Build & Test（人が行う） |

### 3.2 Geometry

| 項目 | 現状 | 優先度 | 残作業 | 障壁 | 依存 | 完了条件 | 検証方法 |
|---|---|---|---|---|---|---|---|
| PhysBone で揺れる部位の視点依存の変形 | 対象外（GPU は頭部剛体だけ、CPU は BlendShape で全頂点） | 中 | 揺れる Bone の空間での差分（S2 など）の製品化 | 2 Bone 以上の頂点では S2 に 2 次の誤差（K-042） | S2・S2-A の検証 | 揺れても誤差が基準内 | E0 の拡張と Unity の測定 |
| S2 / S2-A / S3 の製品への組み込み | 研究候補（E0 の数理検証だけ） | 低 | Shader と Compiler への実装、基準の事前登録 | 表情との非可換、CPU skinning での接線の扱い（K-044） | 上 | 基準を満たす | E0・E1 と同じ方法 |
| 複数 Bone の影響を受ける頂点 | 剛体マスク（対象外にして数を報告） | 中 | 境界の頂点を滑らかに扱う方法 | 同上 | 上 | 首の境界で段差が出ない | 画像比較 |
| 非一様・負のスケール | 警告して検証対象外 | 低 | 可否の調査 | S1 の前提が崩れる（8〜20 mm の誤差） | — | 方針を決める | E0 |
| 表情 BlendShape との共存 | 法線を変える表情の頂点は接線長で σ、両方変える頂点は対象外。法線差分と表情の同時は未検証 | 中 | 表情と法線差分を同時に効かせたときの検証 | 表情が法線を回す | — | 誤差が基準内 | 実在のアバター |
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
| Avatar Optimizer との互換性 | 一般 Unity（NDMF の Generic platform）で検証（1.9.25。Merge Skinned Mesh・Remove Mesh In Box・Trace and Optimize。[NDMF_OPTIMIZERS.md](../experiments/NDMF_OPTIMIZERS.md)）。VRChat platform は未実施 | 中 | 導入して、Mesh の結合・頂点削除と Kakudoll の GPU（UV の番号・`KakudollGpuRenderer`）の組み合わせを試す | 結合で Renderer が消える | — | 組み合わせの可否を記録 | NDMF の試験に追加 |
| Modular Avatar との互換性 | 一般 Unity で検証（1.19.3。Mesh Cutter・Shape Changer の削除・Mesh Settings）。衣装の統合（Merge Armature）と VRChat platform は未実施 | 中 | 導入して、衣装の結合の後に Kakudoll が正しく動くか | — | — | 可否を記録 | 同上 |
| Poiyomi など他の Shader | 未対応（プロファイルなし。CPU のプロパティ名の操作はできる） | 低 | プロファイルと GPU の拡張 | Shader ごとの拡張の仕組み・ライセンス | — | プロファイルの試験 | 画像比較 |
| lilToon の他の版 | 2.3.4 だけ検証。2.3.2 は Shader の一覧が同じ | 中 | 2.3.2・最新の 2.x・1.x での試験、lilToon のシェーダー設定の最適化との組み合わせ | 書式の変更 | — | 版ごとの L0〜L5 | `KakudollLilToonTests` |
| URP・HDRP | 未検証（Built-in だけ） | 低 | lilToon の URP の pass、SRP Batcher | uniform の置き場所 | — | 画像比較 | — |
| 対応プラットフォームの拡大 | Windows・D3D11 だけ | 低 | macOS・Linux・Android（Quest） | Quest の Shader の制限 | — | 各環境の試験 | CI |

### 3.5 品質・配布

| 項目 | 現状 | 優先度 | 残作業 | 障壁 | 依存 | 完了条件 | 検証方法 |
|---|---|---|---|---|---|---|---|
| パフォーマンス | GPU のフックの追加は 7 万頂点で +4〜5 µs/描画（E1）。Pitch の LUT は行あたり約 180 KiB | 中 | lilToon の拡張版の GPU 時間、Pitch の標本数の調整 | 測り方の分解能 | — | 記録 | GPU タイムスタンプ |
| 大規模アバターでの検証 | 商用 2 体（顔の頭部剛体 4〜6 千頂点）で確認 | 中 | 衣装・小物の多いアバター、全身の Keyform | — | — | 記録 | 実在のアバター |
| メモリ消費の削減 | LUT は RGBAHalf、Pitch を使うと 91 倍 | 低 | Pitch の範囲だけを標本にする、行ごとの標本数 | — | — | 半分以下 | 測定 |
| ユーザビリティ評価 | 未実施 | 中 | 利用者による試用 | — | — | 指摘を Issue に | — |
| ドキュメント・チュートリアル | 文書は機能ごと。チュートリアルなし | 中 | 画像つきの手順 | — | — | — | — |
| パッケージ配布・リリース準備 | Git URL で導入。VPM・タグ・リリースなし | 中 | VPM リポジトリ、ライセンスの見直し | ライセンス方針 | — | タグとリリース | [RELEASING.md](RELEASING.md) |
| CI の Unity 試験 | ライセンス未設定のため NOT RUN | 中 | Unity のライセンスを CI に設定 | ライセンス | — | CI で EditMode が PASS | GitHub Actions |
