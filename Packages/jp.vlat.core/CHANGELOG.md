# 変更履歴

`jp.vlat.core`（Kakudoll）の変更履歴です。[Keep a Changelog](https://keepachangelog.com/ja/1.1.0/) の書き方と、[SemVer](https://semver.org/lang/ja/) のバージョンに従います。
0.x のあいだは、minor を上げるときに互換性のない変更が入ることがあります。その場合は「互換性」の項に書きます。

## [Unreleased]

最初のリリース（0.1.0）に向けた変更です。

### 追加

- 形式 v0.4.0（[TRACK_SEMANTICS.md](../../docs/product/TRACK_SEMANTICS.md) §8）: 上下の向き（Pitch）の格子、テクスチャの差し替え（switch・crossfade）、
  Render Queue、Shader に依存しない意味（輪郭線・陰影・深度オフセット・テクスチャの種類）、Keyform の法線差分。v0.4 の機能を使う文書だけが 0.4.0 で保存され、
  v0.1〜v0.3 の文書はそのまま読めます（自動では変換しません）。
- Kakudoll Editor のモジュール（テクスチャ・描画順・陰影・輪郭線・法線）と Pitch の段の操作。Recovery manifest v5（v1〜v4 も読めます）。
- 一般 Unity の Runtime: CPU の `KakudollViewDependentPlayer`、GPU の Compiler（`KakudollGpuCompiler`）と `KakudollGpuRenderer`。
- lilToon 2.x の拡張 Shader（lilToon 公式のカスタム Shader 機構。`Kakudoll > lilToon > 拡張Shaderを準備する`）。lilToon 2.3.4 で確認。
- NDMF の plugin（NDMF があるときだけコンパイル）。Generic platform では複製に適用し、VRChat platform では Kakudoll の部品を外します。NDMF 1.15.1 で確認。
- VRChat クライアントでの動作は確認していません（[Capability Matrix](../../docs/product/CAPABILITY_MATRIX.md)）。
- 外部ファイルを読める範囲（`VlatFileAccessPolicy`）と、読み込むサイズの上限（`VlatReadLimits`）。
  `VlatSerializer.Load` / `Save` と `VlatApplier.InitializeFromFile` に、これを渡せるようにしました。
- 画像をデコードする前に、ヘッダーで形式と大きさを確かめる処理（`VlatImageHeader`、`VlatTextureBudget`）。
- 保存が途中で止まったときの検出と復旧（`VlatSerializer.RecoverInterruptedSave`）。Kakudoll Editor は、開くときと保存するときに自動で復旧します。

- 形式 v0.5.0（[TRACK_SEMANTICS.md](../../docs/product/TRACK_SEMANTICS.md) §9）。すべて任意のフィールドで、v0.5 の追加を使う文書だけが 0.5.0 で保存されます。
  - 拡張の入れ物（`extensions`・`extensionsRequired`）。知らない拡張は中身を変えずに残し、知らない必須の拡張がある文書は読み込みません。
  - 視点の枠（`targetAvatar.viewFrame`）。Yaw・Pitch を頭部Bone ではなく指定した枠で測ります（CPU Runtime・Editor のプレビュー）。
  - 直線の補間（`yaw-linear`・`yaw-pitch-linear`）。キーとキーの間は直線、支持区間の両端は smoothstep。
  - 切り替え（texture の switch、renderQueue）は、値ごとに重みを合計して最大の値を選びます（0.4.0 までの文書は従来の規則）。
  - `vrmVersion` を省略できます。
  - GPU Runtime は視点の枠と形状の直線の補間を使わず、ビルド報告に未対応として出します（外観の直線の補間と切り替えの規則は効きます）。
- `VlatDocument.WithExtensions`、`AppearanceEvaluator.For(VlatDocument)`、`AngleEvaluator.TryCalculateAngles(Float3, ViewFrame, out ViewAngles)`・`ToViewFrame`、
  `YawKeyInterpolation`・`PitchKeyInterpolation`・`ViewKeyGrid` の直線の補間の引数、`VlatAppearanceBinder.Initialize` の省略可能な引数 `sumDiscreteByValue`。

### 変更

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

### 互換性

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

- 保存の途中で `File.Replace` が失敗したときに、元のファイルが失われることがあった問題。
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
