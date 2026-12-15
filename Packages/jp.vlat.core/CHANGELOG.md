# 変更履歴

`jp.vlat.core`（Kakudoll）の変更履歴です。[Keep a Changelog](https://keepachangelog.com/ja/1.1.0/) の書き方と、[SemVer](https://semver.org/lang/ja/) のバージョンに従います。
0.x のあいだは、minor を上げるときに互換性のない変更が入ることがあります。その場合は「互換性」の項に書きます。

## [Unreleased]

最初のリリース（0.1.0）に向けた変更です。

### 他環境への変換

- 元の位置と三角形を照合する[基準メッシュの出力](../../platforms/shared/README.md)を追加しました。文書の形式は変更しません。

### 追加

- Editor のキーに[自動調整](../../docs/product/AUTO_ADJUST.md)を追加しました。頂点を選び、プリセット・輪郭の左右合わせ・目標 PNG・日本語の指示・任意のローカル Ollama から候補を作れます。手動編集と併用でき、適用は 1 回の Undo で戻せます。
- GPU のビルド報告に、局所枠（S2）のうち複数のボーンに重みを持つ頂点数 `localFrameBlendedVertices` を追加しました。揺れたときに境界を確認する目安です。
- 開発用のテストに、指定したローカル Prefab の比較シーン作成、VRChat PC 向け NDMF 処理、GPU の数値・描画検査を追加しました。[実行手順と測定結果](../../docs/experiments/LOCAL_AVATAR_STATIC_CHECK.md)
- 形式 v0.4.0（[TRACK_SEMANTICS.md](../../docs/product/TRACK_SEMANTICS.md) §8）: 上下の向き（Pitch）の格子、テクスチャの差し替え（switch・crossfade）、
  Render Queue、Shader に依存しない意味（輪郭線・陰影・深度オフセット・テクスチャの種類）、Keyform の法線差分。v0.4 の機能を使う文書だけが 0.4.0 で保存され、
  v0.1〜v0.3 の文書はそのまま読めます（自動では変換しません）。
- Kakudoll Editor のモジュール（テクスチャ・描画順・陰影・輪郭線・法線）と Pitch の段の操作。Recovery manifest v5（v1〜v4 も読めます）。
- 一般 Unity の Runtime: CPU の `KakudollViewDependentPlayer`、GPU の Compiler（`KakudollGpuCompiler`）と `KakudollGpuRenderer`。
- lilToon 2.x の拡張 Shader（lilToon 公式のカスタム Shader 機構。`Kakudoll > lilToon > 拡張Shaderを準備する`）。lilToon 2.3.4 で確認。
- NDMF の plugin（NDMF があるときだけコンパイル）。Generic platform では複製に適用します。VRChat platform では PC 向けは静的経路で焼き、Android・iOS 向けは Kakudoll の部品を外します。NDMF 1.15.1 で Generic と VRChat（PC）の処理を試験しました。
- VRChat クライアントでの動作は確認していません（[Capability Matrix](../../docs/product/CAPABILITY_MATRIX.md)）。
- VRChat（PC）向けの静的経路（[DECISIONS.md](../../docs/product/DECISIONS.md) K-070、[設計 §8](../../docs/product/GPU_RUNTIME_DESIGN.md)）。実行時の C# を使わずに GPU Runtime を動かします。
  ビルドで、Kakudoll が Material を替える SkinnedMeshRenderer の rootBone を頭部にし、描画の Object 行列を頭部の枠として使います（Shader の `_KdHeadSource`）。
  形状は S1（法線長）でアバターのスケールに追従します。`KakudollGpuCompileOptions.HeadSource`（`KakudollHeadSource.ObjectMatrix`）と
  `KakudollGpuCompiler.ApplyStatic`（rootBone の付け替えと、頭部が体に対して回っても頂点が入る bounds）、
  PhysBone・Constraint が動かす Bone の判定（`KakudollDynamicBones`、VRChat SDK に依存しない）を足しました。
  一般 Unity の試験（[GPU_ROBUSTNESS.md](../../docs/experiments/GPU_ROBUSTNESS.md) §8）で確かめましたが、**VRChat クライアントでは確認していません**（[確認の手順](../../docs/experiments/VRCHAT_STATIC_ROUTE_CHECK.md)）。
  MeshRenderer は対象外です（外観は元のまま、ビルド報告に出します）。体の Mesh では bounds が大きくなります（報告に前後の大きさを出します）。
- 静的経路の試験（`KakudollGpuStaticRouteTests`、`KakudollStaticRouteBuildTests`、`KakudollAvatarBuildTests` の VRChat の 5 件）と、
  試験のときだけコンパイルされる偽物の部品のアセンブリ（`VLat.Tests.Fakes`）。
- 外部ファイルを読める範囲（`VlatFileAccessPolicy`）と、読み込むサイズの上限（`VlatReadLimits`）。
  `VlatSerializer.Load` / `Save` と `VlatApplier.InitializeFromFile` に、これを渡せるようにしました。
- 画像をデコードする前に、ヘッダーで形式と大きさを確かめる処理（`VlatImageHeader`、`VlatTextureBudget`）。
- 保存が途中で止まったときの検出と復旧（`VlatSerializer.RecoverInterruptedSave`）。Kakudoll Editor は、開くときと保存するときに自動で復旧します。
- GPU Runtime の形状の頑健性の試験（`KakudollGpuRobustnessTests`、[GPU_ROBUSTNESS.md](../../docs/experiments/GPU_ROBUSTNESS.md)）。
  スケール・Bone の rest 回転・rootBone・頂点番号の置き方を変えた 200 条件の性質試験、わざと壊した実装が検出されることの確認（負対照）、
  座標変換の前後で結果が保たれることの確認（metamorphic）、製品の参照 Shader と lilToon の拡張版の pass を通る被覆の比較。
  v0.3 の GPU 検証の判定に NaN の拒否を足しました。

- 形式 v0.5.0（[TRACK_SEMANTICS.md](../../docs/product/TRACK_SEMANTICS.md) §9）。追加のフィールドはすべて任意です。
  - 拡張の入れ物（`extensions`・`extensionsRequired`）。知らない拡張は中身を変えずに残し、知らない必須の拡張がある文書は読み込みません。
  - 視点の枠（`targetAvatar.viewFrame`）。指定した原点と回転で Yaw・Pitch を測ります（CPU・一般 Unity の GPU・Editor のプレビュー）。
  - 直線の補間（`yaw-linear`・`yaw-pitch-linear`）。キーとキーの間は直線、支持区間の両端は smoothstep。
  - 切り替え（texture の switch、renderQueue）は、値ごとに重みを合計して最大の値を選びます（0.4.0 までの文書は従来の規則）。
  - `vrmVersion` を省略できます。
  - GPU でも形状と外観に直線補間を使えます。静的経路ではスケールを取得できないため、枠の回転だけを使います。原点に移動量がある場合はビルド報告に記録します。
- `VlatDocument.WithExtensions`、`AppearanceEvaluator.For(VlatDocument)`、`AngleEvaluator.TryCalculateAngles(Float3, ViewFrame, out ViewAngles)`・`ToViewFrame`、
  `YawKeyInterpolation`・`PitchKeyInterpolation`・`ViewKeyGrid` の直線の補間の引数、`VlatAppearanceBinder.Initialize` の省略可能な引数 `sumDiscreteByValue`。

- VRChat SDK があるときは、合成アバターで NDMF の PC 向けビルドを実行し、実際の `VRCHeadChop` の設定と、複製に Kakudoll の実行時コンポーネントが残らないことを検査します（[結果](../../docs/product/NDMF_INTEGRATION.md)）。Modular Avatar と Avatar Optimizer がある場合は、結合・削除後の頂点の位置も CPU と比較します。
- Windows 版 Unity のテスト用スクリプトに、EditMode で Core の行カバレッジを取得する `--coverage` を追加しました。

### 変更

- 2 本のボーンが影響し、変形前の法線と接線がほぼ直交・等長の頂点で、揺れによる変位の最大誤差を抑えました。
  編集量やファイル形式は保たれます。新しい計算を適用するには GPU 用のデータを再ビルドしてください。
- [ロードマップ](../../docs/product/ROADMAP.md)と[対応表](../../docs/product/CAPABILITY_MATRIX.md)に、ブランチごとの実装・検証範囲と残作業を整理しました。診断用の撮影と製品の確認手順を分けて案内しています。
- VRChat（PC）向けの静的経路の rootBone を、頭部の子に作る `Kakudoll Head Frame`（頭部と同じ位置・回転、スケール 1）にしました（[DECISIONS.md](../../docs/product/DECISIONS.md) K-071）。
  VRChat SDK の `VRCHeadChop` で一人称の Head Chop から外し、頭部に付いた PhysBone の除外の一覧にも加えます（`KakudollStaticHeadFrame`、VRChat SDK に依存しない）。
  rootBone を頭部そのものにすると、一人称で頭部が縮むと bounds も縮み、体が描画されないおそれがありました。ビルド報告に `headFrames` を足しました。
  一般 Unity の模型で確かめました（[GPU_ROBUSTNESS.md](../../docs/experiments/GPU_ROBUSTNESS.md) §9）が、**VRChat クライアントでは確認していません**。
- NDMF の VRChat platform（PC）は、Kakudoll の部品を外すだけでなく、静的経路で視点依存の形状・外観を焼くようにしました（Resolving で永続 ID、
  Optimizing で焼いて rootBone を頭部にし、Kakudoll の実行時コンポーネントをすべて外します）。Player が CPU の指定でも静的経路で焼きます。
  Android・iOS のビルド先では、今までどおり Kakudoll の部品を外します。ビルド報告に `route`（`generic`・`vrchat-static`・`vrchat-strip`）を足し、
  静的経路の Player の `runtime` は `gpu-static` です。
- Kakudoll Editor の画面を作り直しました（[見直しの記録](../../docs/product/EDITOR_UI_REVIEW.md)）。
  - 新しいファイルでは「はじめる画面」が出ます。アバター、直すパーツ、角度を選んで「編集をはじめる」を押すと、
    グループの作成・パーツの指定・キーの作成を 1 回の「元に戻す」で戻せる操作として行います。
    直すパーツはプレビュー用の VRM から選べるので、同じアバターをシーンに置く必要がなくなりました。
  - 編集ビューを大きくし、その下に角度レールを置きました。キー（ひし形）、補正の効く範囲（帯）、編集ビューと比較ビューの角度を
    1 本の軸で見られます。ひし形を押すとそのキーと角度へ移り、横に引くとキーの角度が変わります。キーは今見ている角度に足せます。
  - 左ドラッグの意味を「見る・選ぶ・動かす」の 3 つのツールにしました。キーボードでも操作できます
    （1・2・3 でツール、← → でとなりのキー、Space を押すあいだは補正前、[ ] でブラシの太さ）。
  - 操作の結果はステータス行の 1 か所に出し、次にすることを左に 1 文で出します。検証結果やファイルの情報、
    効く範囲は「詳細」にまとめ、問題があるときは上のバーの印から開けます。
  - 旧形式（v0.1）の Layer 編集は、旧形式のファイルを開いたときと「旧形式（v0.1）で始める」を選んだときだけ出します。
  - 画面のメッセージを、直し方が分かる言葉にしました。
- `VlatEditorDocumentController.BindKeyformTarget` と `ImportKeyformPositions` に、基準にする元のメッシュを渡せる省略可能な引数を足しました
  （プレビューは表示用の一時メッシュに差し替えるため）。

- GPU Runtime の形状の差分を、頭部の行列で運ぶ方式（`G = M⁻¹·H·B`）を既定にしました。頭部の world 行列は Shader の配列
  `_VRChatContact_Transforms_KdHead` の 9 番目で受けます（一般 Unity では `KakudollGpuRenderer` が書きます）。
  頭部のスケールが非一様でも差分がずれず、表情 BlendShape が法線と接線を変える頂点や、法線の長さが 0 の頂点も対象になります。
  以前の方式（S1、法線長でスケールを補う）は `KakudollGpuCompileOptions.GeometryMethod` で選べます。
  `KakudollGpuRenderer` は `_KdHeadFromWorld` と `_KdQ0〜2` を渡さなくなり、実行順を最後（`DefaultExecutionOrder(32000)`）にしました。
- 視点の選び方: VRChat の鏡と撮影の flag が同時に立っても効果を止めず、その画像の投影中心で評価します。VR の鏡だけ、VRChat が渡す左右の中点を使います
  （VRChat クライアントでは未確認）。
- 形状を適用する Renderer の Bounds を、固定の 0.2 ではなく差分の最大の長さから広げるようにしました（rootBone のスケールが 1 でない階層で、はみ出た部分が消えないように）。
- GPU Runtime で、頭部剛体でない頂点（髪・首の境界・耳など）にも形状を適用するようにしました。表情がその頂点の法線・接線を変えなければ、
  skinning 後の法線・接線の枠（S2）で差分を運びます（静止姿勢で厳密、Bone が頭部に対して 30° 回ると差分の約 3.5%）。
  以前の規則（対象外にする）は `KakudollGpuCompileOptions.NonRigid` で選べます。頭部に対して動く Bone は `IsDynamicBone` で指定します。
- GPU Runtime の外観の LUT は、色・数値・ベクトルを元の値へのアフィン作用（係数と切片）として持つようにしました。
  実行中に Animator などが Material の値を変えても、GPU の結果が追従します。色は sRGB の数値で作用させ、linear に戻します（HDR の色は変換しません）。
  Pitch を使うトラックが適用先に 1 本なら、段と両端の行だけを持ちます（大きさは 2026-12-01 の配置の約 1/13）。
  生成した texture の CPU 側の写しは既定で捨てます（NDMF のビルドでは保存のため残します）。
- lilToon の拡張版は、視点を頂点と fragment でそれぞれ 1 回だけ計算するようにしました（以前は包み直したプロパティを使う箇所ごとに計算していました）。
  lilToon の FakeShadow には Kakudoll の効果が効かないことを、ビルド報告に出します。
- NDMF の一般 Unity のビルドを 2 回に分けました。最初（Resolving）に文書の Mesh を照合し、Mesh の複製の空いている UV4〜UV7 に頂点の永続 ID を書きます。
  最後（Optimizing、Modular Avatar と Avatar Optimizer の後）に最終の Mesh から ID を読み、結合・削除・並べ替えの後の頂点と slot に焼きます。
  Modular Avatar の Mesh Cutter・Shape Changer の削除で顔の Mesh が変わっても焼けます（以前は文書と照合できませんでした）。
  ビルド報告に、焼いた先（`placement`）、ID の解決数、消えた・複製された頂点の数、結合された他の Mesh の頂点の数を出します。
  Modular Avatar 1.19.3・Avatar Optimizer 1.9.25 で確認（[NDMF_OPTIMIZERS.md](../../docs/experiments/NDMF_OPTIMIZERS.md)。Generic platform での試験です）。
- Avatar Optimizer があるときだけコンパイルされる部品（`VLat.Editor.AvatarOptimizer`）で、Kakudoll の部品が使う Transform・Renderer と、
  参照 Shader の頂点 ID の使用を Avatar Optimizer に知らせます。
- `KakudollGpuCompiler.Compile` に、最終の Renderer と頂点の対応（`KakudollGpuPlacement`）を渡せる省略可能な引数を足しました。
  形状のない slot（他の Mesh から結合された slot）の Material は変えません。
- `KakudollGpuRenderer.Head`（頭部の Transform）を公開しました。

### 互換性

- 以前の lilToon 拡張 Shader を導入済みの場合、形状の直線補間を使う前に「Kakudoll > lilToon > 拡張Shaderを準備する」を再実行し、焼き直してください。
- `TargetAvatar.VrmVersion` は JSON で必須の指定（`Required.Always`）をやめ、版ごとの検証で確かめます（0.4.0 までは今までどおり必須）。
- 既定では、`.vlat.json` と同じフォルダの外にある buffer や画像を読まなくなりました。`../` で外を指すファイルは読み込みエラーになります。
  信頼できるファイルは、`new VlatFileAccessPolicy(共通の親フォルダ)` か `VlatFileAccessPolicy.TrustedLegacy` を渡せば読めます。
- uri に `\`、`:`、制御文字、Windows の予約名（`CON`、`NUL` など）を使えなくなりました（既定の設定のとき）。
- buffer の `byteLength` が実際のファイルの長さと違うときは、ファイルを読まずにエラーにします。
- Editor が書く bin のファイル名に `%` があるときは、uri で `%25` と書くようにしました。

### ライセンス

- MIT License から [PolyForm Strict License 1.0.0](LICENSE.md) に変えました。開発中のあいだの措置で、完成したら MIT License などに戻す予定です。
  非商用の利用だけを認め、改変したものや複製の配布と、商用の利用は認めません。Pull Request を送るための変更は認めます。
  以前 MIT License で公開した版は、その版については MIT License のままです。

### 修正

- lilToon の公式テンプレート・既定の処理と Kakudoll 独自の実装のライセンス表記を整理しました。
  既存プロジェクトでは「拡張Shaderを準備する」を再実行すると、古い文書や欠けた文書も更新できます。

- Unity Editor の再生開始時に `Assets/`・`Packages/` から始まる文書のパスに `StreamingAssets` が重複して付く問題を修正しました。ビルド処理と同じ基準で読み込みます。
- 追加フィールドのない v0.5 文書を Editor が旧版と判定し、保存できない、または編集で離散値の選択規則が変わる問題を修正しました。
- GPU の外観で `yaw-pitch-linear` の上下角が失われる問題を修正しました。単独の連続値では格子の段ごとの値を使い、実キー間の補間を Shader で計算します。
- ビルドの前後でアバター内の参照を確認します。外部のルートや頭部はエラーとして報告し、その文書を処理しません。ビルド報告に表示する入力形式の上限を 0.5.0 に更新しました。
- 「動かす」で選択した頂点の印が消える問題を修正しました。印は編集中のキーの形とドラッグに追従します。
- 保存の途中で `File.Replace` が失敗したときに、元のファイルが失われることがあった問題。
- 形状を上下（Pitch）でも変えるグループがあると、Recovery が復元を拒否し、未保存の編集が隔離フォルダへ移っていた問題。
  Recovery は Keyform の形式を Core の検証で確かめるようにしました。
- 形をドラッグで変える・BlendShape から取り込むと、そのキーの法線差分が消えていた問題。位置だけを置き換え、法線差分を保ちます。
- キーを消すなどの Keyform の操作のあとで、版（0.2.0・0.4.0）が中身に合わせて直らず、保存できなくなることがあった問題。
- 外観トラックを上下（Pitch）の格子にしているとき、キーや段を変えるたびにトラックの選択と「比較で外す」が外れていた問題。
- 上下（Pitch）の格子にしたグループで、効く範囲（Yaw）とグループの名前を変えられなかった問題。
- lilToon の拡張版が、lilToon のビルド時最適化（VRChat のアバタービルドで、値が一定のプロパティを定数にする）の後にコンパイルできなかった問題
  （lilToon 2.3.4 の最適化の出力で再現。VRChat のビルドでは未確認）。
- lilToon の拡張版で、隠した slot の頂点の法線を 0 にしていたため NaN が出ていた問題（描画の結果は GPU に依存していた）。法線は変えず、輪郭線の幅を 0 にします。
- NDMF のビルドで GPU Runtime の形状が効かなかった問題。Compiler が Material に書く Yaw の列（`_KdKeys0〜3`）と、参照 Shader の `_KdIndexSource` が
  Shader の Properties になく、NDMF が Material をアセットとして保存すると値が失われていました（参照 Shader と lilToon の拡張版の両方）。
- 頂点を並べ替える設定（`ReorderVertices`）で、UV1〜UV7 が失われていた問題（UV0 だけを写していました）。次元（2〜4）も保ちます。
- v0.4 の textures の画像の読み込みが、外部ファイルの安全規則（JSON のフォルダの外・リンク・予約名の拒否）と画像の大きさの上限を通っていなかった問題。
  `uri: "../x.png"` のような文書で、フォルダの外の画像を読んでいました。法線マップの意味（texture.normal）の画像は linear で読みます。
- Kakudoll Editor が文書の画像を読み直すたびに、前の一時的な Texture を破棄していなかった問題。NDMF のビルドで、差し替え画像が
  一時的な Texture のとき、保存した Material から画像の参照が失われていた問題。
- 保存の前後で内容が変わらない bin があると、何も置き換わる前に中断した保存を「JSON と bin の組み合わせが一致しない」とエラーにしていた問題。
  保存ジャーナルに保存前の内容のハッシュを記録し、変わらないファイルを判定から外します。
- 意味で指定したトラックとプロパティ名で指定したトラックが同じプロパティを操作すると、書く順で結果が変わっていた問題。
  CPU と GPU の両方で、後のトラックを未対応として報告します。

## 0.1.0 より前

公開前の開発の記録は、非公開のリポジトリに残しています。
