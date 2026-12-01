# Kakudoll の lilToon 拡張 Shader（ソース）

lilToon 本体を変えない、lilToon 公式のカスタム Shader 機構（`.lilcontainer`）による拡張です。
このフォルダは名前が `~` で終わるため、Unity は読み込みません。lilToon の取り込み処理（`lilShaderContainerImporter`）は
`.lilcontainer` と同じフォルダの `.lilblock` をファイルとして読むので、Kakudoll の Editor が
`Kakudoll > lilToon > 拡張Shaderを準備する` で `Assets/Kakudoll/lilToon/` へ写します（元のファイルと lilToon は変えません）。

- `Shaders/*.lilcontainer`、`Shaders/lilCustomShaderInsert.lilblock`: lilToon 公式テンプレートのまま（[LICENSE-lilToon-template.txt](LICENSE-lilToon-template.txt)、MIT）。
- `Shaders/custom.hlsl`・`Shaders/custom_insert.hlsl`: Kakudoll のフック（形状・法線差分・可視性・深度オフセット・LUT で包み直したプロパティ・主テクスチャの差し替え）。
- `Shaders/lilCustomShaderDatas.lilblock`: Shader 名 `Kakudoll/lilToon`。Inspector は lilToon のもの。
- `Shaders/lilCustomShaderProperties.lilblock`: Compiler が設定する隠しプロパティ。

説明と検証: `docs/product/LILTOON_INTEGRATION.md`。
