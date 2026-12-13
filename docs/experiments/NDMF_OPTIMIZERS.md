# NDMF のビルドの順序と永続 ID（Modular Avatar・Avatar Optimizer との組み合わせ）

2026-12-02。Unity 2022.3.62f3、NDMF 1.15.1、Modular Avatar 1.19.3、Avatar Optimizer 1.9.25、lilToon 2.3.4、Generic platform。
この日の検証は K-067 の Generic platform が対象。**2026-12-13 に VRChat platform（PC）の静的経路も Unity Editor で追加検証**した（§4）。VRChat クライアントは未実施。

## 1. 何を確かめたか

以前の NDMF の pass は `Transforming` で Modular Avatar（MA）の後に、元の Mesh に焼いていた。その後で MA・Avatar Optimizer（AAO）が Mesh を
結合・削除・並べ替えすると、焼いた頂点番号と最終の頂点がずれるおそれがあり、MA が先に Mesh を作り直すと文書と照合できない。
2 つの pass（Resolving で永続 ID を書き、Optimizing の最後に最終の Mesh へ焼く）にして、次を確かめた。

| ID | 内容 | 判定基準（測定の前に決めた値） |
|---|---|---|
| P-1 | 最適化の模擬（Meshの空間を回転30°・スケール1.5で変える、他の Mesh の結合、頂点の約10%の削除・並べ替え・約5%の複製、slot の並べ替え）の後に焼いた形状が CPU 参照に一致 | 残った頂点で **0.1 mm**（監査の受け入れ基準）。他の Mesh の頂点は 1e-6 m 以内で動かない |
| P-2 | P-1 の ID の解決率、消えた・複製された頂点の数、slot の対応 | 解決率 100%。数は模擬の側で数えた値と一致。外観のある slot は最終の slot に付き、他の Mesh の slot の Material は変わらない |
| P-3 | 負対照: 模擬の前に焼いた結果（以前の順）を同じように変えると不一致になる | 1 mm 以上（基準の 10 倍） |
| P-4 | UV4〜UV7 が空いていない Mesh は ID を書かず、同じ Renderer・同じ Mesh なら元の slot に焼く | 対応が元の番号のまま |
| N-2 | NDMF（MA・AAO の部品なし）の 2 回の処理が、1 回で元の Mesh に焼く処理と同じ生成物になる | 頂点番号の UV・delta texture・Material の値が完全に一致し、ID の印が残らない |
| O-1 | AAO Merge Skinned Mesh（顔と体を、回転・スケール 1.3 の別の Renderer に結合。顔は首との blend の頂点を含む） | 残った頂点で 0.1 mm。ID の解決率 100% |
| O-2 | AAO Remove Mesh In Box（差分のある頂点の一部を消す） | 0.1 mm。解決率 100%。消えた頂点の数が報告される |
| O-3 | AAO Trace and Optimize（既定の設定） | 0.1 mm。解決率 100% |
| O-4 | MA Mesh Cutter（軸）・Shape Changer の削除（体）・Mesh Settings | 0.1 mm。解決率 100%。消えた頂点の数が報告される |
| O-5 | 負対照: 以前の順（Transforming で MA の後に焼く） | 文書と照合できず、形状が焼けない |
| S-1 | 参照 Shader・lilToon の拡張版が読む `_Kd` の uniform が、すべて Shader の Properties にある | 欠けが 0 |
| MT4-a | 頂点の並べ替え（`ReorderVertices`）で UV1〜UV3 と色が残る | 欠けが 0 |

O-1〜O-4 は、ビルドの結果を GPU で読み戻し（点の描画で頂点ごとの world 位置）、最終の頂点を **静止位置で元の頂点に対応づけて**（製品の永続 ID に頼らない独立の対応）
CPU 参照（`Σ w (B P)(p + D)`、double）と比べる。読み戻しには、製品と同じく最終の Renderer に付いた `KakudollGpuRenderer` の頭部を使う
（部品がなければ頭部の行列なしで描く）。

## 2. 結果

| ID | 判定 | 測定値 |
|---|---|---|
| P-1 | **PASS** | 残った頂点で最大 0.00272 mm。他の Mesh の頂点 0 m |
| P-2 | **PASS** | ID の付いた頂点 449、解決 449（100%）、他の Mesh 8、消えた差分のある頂点 32、複製 14（模擬の側の数と一致）、位置の残差 2.7e-7 |
| P-3 | **PASS** | 1.326 mm（局所枠の頂点。空間のスケール 1.5 で法線を単位長のまま運ぶと、焼いた時の枠と大きさが合わない） |
| P-4 | **PASS** | |
| N-2 | **PASS** | |
| O-1 | **PASS** | 頭部剛体 0.00378 mm、局所枠 0.00190 mm。ID 475 / 475、他の Mesh（体）8 頂点、位置の残差 1.3e-7 |
| O-2 | **PASS** | 0.00375 mm。消えた差分のある頂点 13 |
| O-3 | **PASS** | 0.00379 mm（AAO が頭部の Bone を `Neck$Head$1` に統合した後も、`KakudollGpuRenderer` の頭部で一致） |
| O-4 | **PASS** | 0.00375 mm。Mesh Cutter で消えた差分のある頂点 47 |
| O-5 | **PASS**（検出） | 「GPU Runtimeを作れません: 出力配列の長さは元メッシュ頂点数と一致する必要があります」（MA が切った後の Mesh を文書の Mesh として扱えない） |
| S-1 | **PASS**（修正後） | 修正前は `_KdKeys0〜3`（両方）と `_KdIndexSource`（参照 Shader）が欠けていた |
| MT4-a | **PASS**（修正後） | 修正前は uv1・uv2・uv3 が失われていた（2026-12-02 の GPU_ROBUSTNESS.md で既知の不具合として記録） |

### 見つかった不具合

1. **NDMF のビルドで GPU の形状が効かなかった**（以前の 1 回の処理でも同じ）。Compiler が Material に書く Yaw の列 `_KdKeys0〜3` と、参照 Shader の
   `_KdIndexSource` が Shader の Properties になく、NDMF が Material をアセットとして保存すると値が失われていた。Yaw の列が 0 になり、差分が効かない
   （O-1〜O-4 の修正前の測定で、残った頂点の誤差が差分の大きさそのもの 5.195 mm）。以前の NDMF の試験（N1）は Shader の名前だけを見ていたので見逃した。
   Properties に宣言し、uniform と Properties の一致を S-1 で確かめる。
2. **頂点の並べ替えで UV1〜UV7 が失われていた**（MT4-a）。`Permute` が UV0 しか写していなかった。全チャンネルを次元を保って写す。

### 監査の予想と違ったこと

- 「以前の順（Transforming で焼く）は、AAO の結合・並べ替えの後に不一致になる」は、AAO 1.9.25 の Merge Skinned Mesh では**再現しなかった**。
  結合の前に焼いた結果を AAO で結合しても、頭部剛体 0.0038 mm・局所枠 0.0019 mm で一致した（試験の記録。合否には使わない）。
  理由: 頂点番号の UV は頂点と一緒に運ばれ、`KakudollGpuRenderer` の Renderer の参照は結合後の Renderer へ写された（O-1 の記録で確認）。
  行列の方式（K-064）は Mesh の空間の変更に依存しない。局所枠の頂点も一致したので、AAO は法線・接線を新しい bindpose と整合するように運んでいると
  考えられる（AAO の実装の中までは確かめていない）。
  以前の順が失敗するのは、MA が先に Mesh を作り直す場合（O-5）と、法線を単位長に直して空間のスケールを変える変換（P-3、模擬）である。
  最終の Mesh に焼けば、どちらも正しい。
- 監査の案の「Asset Description の Meaningless Components に Kakudoll の部品を入れる」は採らなかった。CPU Runtime の Player を AAO が
  意味のない部品として扱うと、その GameObject を消せるようになるため。代わりに AAO の ComponentInformation で依存（頭部・Renderer）を知らせる。
- 監査の案の「拡張 Shader の `ShaderInformation` で UV の使用（`RegisterOtherUVUsage`）を登録する」は、頂点 ID の使用だけにした。
  UV の使用を知らせる種類（`TextureAndUVUsage`）を名乗ると全 texture の列挙が要り、漏れると AAO が texture を消す。知らせなければ AAO は
  その Material の UV を動かさない（UV4〜UV7 の番号は守られる）。また、新しい順では Kakudoll の Material は AAO の後に作るので、
  AAO が Kakudoll の Material を見るのは、元のアバターがすでに参照 Shader を使っている場合だけである。lilToon の拡張版は生成される Shader なので登録しない。

### 全件の実行

- MA・AAO のない試験用プロジェクト（lilToon 2.3.4・NDMF 1.15.1）: EditMode 567 件すべて PASS（Ignore 0）、PlayMode 5 件 PASS。
  既存の B1〜B4・N1 を含む。
- MA 1.19.3・AAO 1.9.25 を入れた試験用プロジェクト: EditMode 571 件すべて PASS。その後、O-4 に「Shape Changer の削除が体の頂点を実際に消した」
  ことの確認を足し（最初の版は BlendShape の変位がしきい値 0.01 m と同じで、MA の「しきい値より大きい」に当たらず何も消えていなかった。
  試験体を 0.05 m に直した）、O-1〜O-5 の 4 件を再実行して PASS。

## 3. 試験の環境

- 試験用プロジェクト（Windows の一時フォルダ、リポジトリの外）に、MA 1.19.3（`nadena.dev.modular-avatar`、VPM の zip の SHA-256
  `eba2665a07ef5ac7d6e683382484a32336f11387c8b7137eb1b2566a4b08a549`）と AAO 1.9.25（`com.anatawa12.avatar-optimizer`、
  `6d7cd7052e885c97b86755f8246d3d19451eb509eda3cac8cae3b7346e0bc255`）を埋め込みの package として置いた。どちらも VPM の一覧の `zipSHA256` と一致。
  VRChat SDK は入れていない（AAO 1.9.25 は VRChat SDK なしでコンパイルでき、`RunsOnAllPlatforms`。MA も同じ）。
- MA を入れると NDMF が起動時に preview の scene を開き、batch mode の Unity Test Framework が試験の scene を作れなくなる
  （`Cannot create a new scene additively with an untitled scene unsaved`）。NDMF の preview を切っても開かれる。
  試験用プロジェクトだけに、batch mode の起動時に保存済みの空の scene を開く Editor script を置いた（Kakudoll には含めない）。
- MA・AAO のない試験用プロジェクト（lilToon 2.3.4・NDMF 1.15.1）でも全試験を実行し、既存の B1〜B4・N1 と N-2 を確かめた。

## 4. VRChat platform（PC）の追加検証

2026-12-13、Windows 11、D3D11、Unity 2022.3.22f1、VRChat SDK 3.10.5、NDMF 1.15.1、MA 1.19.3、AAO 1.9.25。参照 Shader を使用。
[統合試験](../../Packages/jp.vlat.core/Tests/EditMode/Integrations/NdmfOptimizers/KakudollOptimizerIntegrationTests.cs)で合成アバターに Animator と VRCAvatarDescriptor を付け、NDMF が選んだ VRChat platform で処理した。
Generic の O-1〜O-4 と同じ 3 視点で、最終 Mesh の頂点を静止位置で対応付けて CPU と比較した。変形の許容誤差は 0.1 mm、静止する頂点は 0.001 mm。
Kakudoll の実行時コンポーネントは 0 件。Head Frame を rootBone にした最終 Renderer の描画を GPU から読み戻した。

| 処理 | 解決した頂点 ID | 削除された差分付き頂点 | 変形の最大誤差 | 法線長 0 で静止した頂点 |
|---|---:|---:|---:|---:|
| AAO Merge Skinned Mesh | 475/475 | 0 | 0.00368 mm | 1 |
| AAO Remove Mesh In Box | 462/462 | 13 | 0.00368 mm | 2 |
| AAO Trace and Optimize | 475/475 | 0 | 0.00373 mm | 2 |
| MA Mesh Cutter・Shape Changer・Mesh Settings | 391/391 | 47 | 0.00368 mm | 2 |

初回は AAO がルートの Animator の不足を報告したため試験体に追加した。MA では静的経路で動かない法線長 0 の頂点に対しても CPU が変形を予測し、最大 5.95142 mm の差が出た。
静的経路の S1 は法線長からスケールを復元する。最終 Mesh の法線長を調べ、0 の頂点は静止位置と比較した。移動量は 0 で、該当数はビルド報告の `excludedDegenerateVertices` と一致した。
結合では体の 8 頂点も移動量 0。顔のうち、同じ位置に動き方の異なる頂点が重なる 25 頂点は従来と同じく位置だけで識別できず、変形の比較は 450 頂点で行った。
Trace and Optimize で頭部の名前が変わる場合は、Head Frame の親の位置と回転を元の頭部と照合した。

## 5. 未実施

- SDK の Build & Test と製品の VRChat クライアントでの確認（[手順](VRCHAT_STATIC_ROUTE_CHECK.md)）。
- lilToon のビルド時最適化と組み合わせた NDMF の VRChat platform のビルド（段階 3）。
- 実際のアバター（MA の衣装の統合・AAO の Trace and Optimize の多くの設定）での確認。試験体は球の顔・箱の体の合成アバター。
- AAO の Remove Mesh By Mask・By BlendShape・By UV Tile、MA の Mesh Cutter の他の filter（Mask・Shape・Bone・UV Tile）。
