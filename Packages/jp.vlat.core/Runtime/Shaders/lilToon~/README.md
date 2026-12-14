# Kakudoll の lilToon 拡張 Shader（ソース）

lilToon 本体を変えない、lilToon 公式のカスタム Shader 機構（`.lilcontainer`）による拡張です。
このフォルダは名前が `~` で終わるため、Unity は読み込みません。lilToon の取り込み処理（`lilShaderContainerImporter`）は
`.lilcontainer` と同じフォルダの `.lilblock` をファイルとして読むので、Kakudoll の Editor が
`Kakudoll > lilToon > 拡張Shaderを準備する` で `Assets/Kakudoll/lilToon/` へ写します（元のファイルと lilToon は変えません）。

準備済みのプロジェクトでも同じメニューで文書を更新できます。文書だけの更新では Shader を書き直しません。

## 同梱ファイルのライセンス

- `Shaders/*.lilcontainer` と `Shaders/lilCustomShaderInsert.lilblock` は公式テンプレートのままです。
  この 2 種類と、`Shaders/custom.hlsl` のうち lilToon 由来の部分（`OVERRIDE_MAIN` の既定の処理を含む）には
  [lilToon の MIT License](LICENSE-lilToon-template.txt) が適用されます。
- `Shaders/custom.hlsl` と `Shaders/custom_insert.hlsl` の Kakudoll 独自の処理、
  `Shaders/lilCustomShaderDatas.lilblock` の Shader 名と Inspector の設定、
  `Shaders/lilCustomShaderProperties.lilblock` の非表示プロパティは Kakudoll の PolyForm Strict 1.0.0 の対象です。
  パッケージの `jp.vlat.core/LICENSE.md` を参照してください。

説明と検証はリポジトリの `docs/product/LILTOON_INTEGRATION.md` にあります。
