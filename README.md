# Kakudoll

<p align="center">
  <img src="docs/assets/brand/kakudoll-teaser.png" width="720" alt="どの角度から見ても、かわいく。ツインテールの女の子の顔を、正面 0°・ななめ 45°・横 90° から見た形で並べたイラスト">
</p>

見る角度によってアバターの形を変えられるようにする、Unity のエディタ拡張です。

アニメでは、正面と横顔で前髪の流れや輪郭をわざと描き変えることがあります。
Kakudoll は、この「角度ごとの描き分け」を VRM アバターで作るためのツールです。
元の VRM やメッシュ、マテリアルは書き換えません。

> 開発中（Pre-beta）です。一般の Unity（エディタとゲーム実行中）では動きますが、**VRChat ではまだ確かめていません**（VRChat の PC 向けのビルドに組み込む経路は実装しましたが、VRChat クライアントで確かめた機能はありません）。

[English](#english)

## できること

一般の Unity で使えます。機能ごと・環境ごとの対応状況は [Capability Matrix](docs/product/CAPABILITY_MATRIX.md) にまとめています。

- 顔などのメッシュに、左右の向き（Yaw）ごと、上下の向き（Pitch）も含めた格子のキーを作る
- 頂点を選んでドラッグし、その角度での形を作る（ソフト選択あり）。法線（陰影の向き）を形に合わせる・球状にする
- 角度ごとに、見える・見えない、透明度、色、テクスチャの差し替え、輪郭線（表示・幅・色）、陰影（影色・境界・ぼかし・光の向き）、描画順（Render Queue・深度オフセット）を変える
- 3 つのビューで、角度による変化を見る。既存の BlendShape をキーの形として取り込む
- 元に戻す・やり直しと、Unity が落ちたときの復元
- ゲーム実行中の再生（CPU の `View-Dependent Player`、または GPU。GPU は頭部だけに付く頂点が対象）
- lilToon 2.x のアバター（lilToon 2.3.4 で確認）。GPU では lilToon の公式の拡張機構で作った Shader を使い、lilToon 本体は変えません
- NDMF でのアバタービルド（元のアバターを変えずに、ビルド用の複製にだけ適用します）

## まだできないこと

- **VRChat での動作の確認**。PC 向けのビルドでは、実行時の C# を使わない方式（静的経路）で視点依存の効果を組み込みますが、VRChat クライアントでは確かめていません。Android・iOS 向けのビルドでは Kakudoll の部品を外し、元の見た目のままにします
- GPU での、首の境界や揺れる髪（PhysBone）の頂点の変形、視点ごとの描画順（Render Queue）
- lilToon の GPU での影・発光・法線マップのテクスチャの差し替え、lilToon 1.x・他の 2.x・URP/HDRP での動作（未確認）
- MToon・Poiyomi などのプロファイルの確認、Modular Avatar・Avatar Optimizer との組み合わせ（未確認）
- 複数メッシュの同時編集

13 万頂点ほどの大きなメッシュでは、確定や元に戻すのに 0.2〜0.3 秒かかります。
今後の予定は [ROADMAP](docs/product/ROADMAP.md) にまとめています。

## 必要なもの

- Unity 2022.3.62f3（Built-in Render Pipeline）
- UniVRM v0.128.3（VRM 1.0 に対応。VRM 0.x は読み込みのみ）
- Git

動作を確認しているのは Windows 11 だけです。ほかのバージョンの Unity や、macOS・Linux では試していません。

## 導入

プロジェクトのバックアップを取ってから、`Packages/manifest.json` の `dependencies` に次の 3 行を足します。

```json
"com.vrmc.gltf": "https://github.com/vrm-c/UniVRM.git?path=/Assets/UniGLTF#v0.128.3",
"com.vrmc.vrm": "https://github.com/vrm-c/UniVRM.git?path=/Assets/VRM10#v0.128.3",
"jp.vlat.core": "https://github.com/marc2825/Kakudoll.git?path=/Packages/jp.vlat.core#main"
```

Unity に戻ると読み込みが始まり、メニューに **Kakudoll** が追加されます。
`#main` は開発中の最新版です。リリース後は `#v0.1.0` のようにバージョンを指定できます。

Unity Hub の 3D テンプレート以外で作ったプロジェクトでは、`"com.unity.test-framework": "1.1.33"` も足してください（UniVRM が使います）。

clone したリポジトリを使う場合は、3 行目を `"jp.vlat.core": "file:C:/path/to/Kakudoll/Packages/jp.vlat.core"` にします。
リポジトリの `VLatProject` を Unity Hub で開けば、設定済みのプロジェクトとしてすぐに試せます。

更新するときは、先に [CHANGELOG](Packages/jp.vlat.core/CHANGELOG.md) を読み、作ったファイルのバックアップを取ってください。

削除するときは、`manifest.json` から `jp.vlat.core` の行を消し、プロジェクトの `Library/VLat/` フォルダ（未保存の編集の復元用データ）を消します。
保存したファイルはそのまま残ります。

## 使い方

1. メニューの **Kakudoll > Editor** を開く
2. 「VRM を開く…」でアバターを読み込む（編集するのはプレビュー用の複製です）
3. 直すパーツ（前髪や顔のメッシュ）と、形を変えたい角度を選んで「編集をはじめる」を押す
4. 「選ぶ」（キー 2）で頂点を選び、「動かす」（キー 3）で編集ビューの中をドラッグする
5. 下の角度レールを引いて、角度ごとの見え方を確かめる（← → でとなりのキーへ移れます）
6. 「保存」する

保存すると `.vlat.json` と `.vlat.bin` の 2 つのファイルができます。

ゲーム実行中に再生するには:

- アバターに `Kakudoll > View-Dependent Player (CPU)` を付け、保存した `.vlat.json` を指定して Play します。
  まず試すなら **Kakudoll > Demo > 視点依存デモの場面を作る** で、第三者の素材を使わないデモの場面ができます。
- lilToon のアバターを GPU で動かすときは、先に **Kakudoll > lilToon > 拡張Shaderを準備する** を実行します（`Assets/Kakudoll/lilToon/` に Shader ができます）。
- NDMF を入れていれば、Player の「ビルドで使う Runtime」を GPU にすると、NDMF のビルドで複製に GPU の生成物が付きます（[NDMF 統合](docs/product/NDMF_INTEGRATION.md)）。

## ファイルの扱い

- 保存は上書きで、前の状態には戻せません。大事なファイルはバックアップを取るか、Git で管理してください。
- 保存中に Unity が落ちても、次に開いたときに保存前か保存後のどちらかの状態に戻ります（[保存の仕組み](docs/product/SAVE_AND_RECOVERY.md)）。
- 人からもらった `.vlat.json` が読むのは、同じフォルダ（とその下のフォルダ）にあるファイルだけです。

## 困ったとき

- **UniGLTF で `UnityEditor.TestTools` や `NUnit` が見つからないというエラーが出る**
  `manifest.json` に `"com.unity.test-framework": "1.1.33"` を足してください。
- **UniVRM を取得できない**
  Git がインストールされているか、ネットにつながっているかを確認してください。
- **「許可されたフォルダの外を指しています」と出る**
  `.vlat.bin` や画像を、`.vlat.json` と同じフォルダに置いてください。
- **「前回の保存が途中で中断され…」と出る**
  Kakudoll Editor でそのファイルを開くと、保存前の状態に戻ります。

不具合は [Issue](https://github.com/marc2825/Kakudoll/issues/new/choose) へ、質問は [Discussions](https://github.com/marc2825/Kakudoll/discussions) へどうぞ。
脆弱性は公開の場に書かず、[SECURITY.md](SECURITY.md) の方法で知らせてください。

## 開発に参加する

[CONTRIBUTING.md](CONTRIBUTING.md) を読んでください。Unity がなくても動くテストは、次のコマンドで実行できます。

```bash
python3 -m pip install "jsonschema>=4.10,<5" numpy
python3 scripts/run_license_free_checks.py
```

2026-12-01 時点で、Unity のテスト（EditMode 506 件、lilToon 2.3.4・NDMF 1.15.1 を入れた環境では 520 件）は Windows 11 / Unity 2022.3.62f3 の手元環境で通っています。
GitHub Actions では Unity のライセンスを設定していないため、まだ実行していません。
テストの詳しい内容と結果は [docs/TESTING.md](docs/TESTING.md) にあります。

設計の資料:

- ファイル形式: [docs/spec/02_FORMAT_SPEC.md](docs/spec/02_FORMAT_SPEC.md)、[docs/product/KEYFORM_V0_2.md](docs/product/KEYFORM_V0_2.md)
- 全体の構成: [docs/spec/03_ARCHITECTURE.md](docs/spec/03_ARCHITECTURE.md)、[docs/product/DECISIONS.md](docs/product/DECISIONS.md)
- VRChat に向けた実験: [docs/experiments/](docs/experiments/)

## 名前

Kakudoll は「角度（kakudo）」と「doll」を合わせた名前です。
開発の初めは「VLat」という名前で、ファイル形式（`.vlat.json`）やパッケージ名（`jp.vlat.core`）に残っています。互換性のため、このまま使います。

ロゴ、アイコン、紹介画像は [docs/assets/brand/](docs/assets/brand/) にあります。

## ライセンス

開発中は [PolyForm Strict License 1.0.0](LICENSE) で公開しています。
非商用の目的なら使えますが、改変したものや複製を配布することと、商用で使うことはできません。Pull Request を送るための変更はかまいません。
完成したら MIT License などに切り替える予定です。

以前 MIT License で公開していた版は、その版については MIT License のままです。
第三者の素材については [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) を見てください。

---

## English

Kakudoll is a Unity editor extension that lets a VRM avatar change shape with the viewing angle, the way anime artists
redraw bangs or a jawline between front and side views. It never modifies the original VRM, meshes or materials.

It is in pre-beta. It works in regular Unity (the Editor and Play mode, with a CPU or GPU runtime, lilToon 2.x and NDMF builds),
but **not verified in VRChat yet**: PC VRChat builds bake the effects with a static route that needs no C# at runtime, but nothing has been checked
in the VRChat client; Android and iOS builds strip Kakudoll and keep the original look.
Keys can use yaw and pitch, and can change shape, normals, visibility, opacity, colors, textures, outlines, shading and draw order.
See the [capability matrix](docs/product/CAPABILITY_MATRIX.md) for what works where.

**Requirements:** Unity 2022.3.62f3 (Built-in Render Pipeline), UniVRM v0.128.3 and Git. Tested on Windows 11 only.

**Install:** back up your project and add these lines to `dependencies` in `Packages/manifest.json`:

```json
"com.vrmc.gltf": "https://github.com/vrm-c/UniVRM.git?path=/Assets/UniGLTF#v0.128.3",
"com.vrmc.vrm": "https://github.com/vrm-c/UniVRM.git?path=/Assets/VRM10#v0.128.3",
"jp.vlat.core": "https://github.com/marc2825/Kakudoll.git?path=/Packages/jp.vlat.core#main"
```

If the project was not made from Unity Hub's 3D template, also add `"com.unity.test-framework": "1.1.33"`.
To uninstall, remove the `jp.vlat.core` line and delete the project's `Library/VLat/` folder.

**Use:** open **Kakudoll > Editor**, load a VRM 1.0 avatar, pick the mesh to fix and the angles (such as 0°, 45° and 90°),
select vertices with Select (2), drag them with Move (3), check each angle on the angle rail, and save. Saving overwrites the file, so keep backups.

**License:** [PolyForm Strict 1.0.0](LICENSE) while in development. You may use it for noncommercial purposes, but you may
not distribute it or modified versions, or use it commercially. Changes made to send a pull request are fine.
The plan is to switch to MIT or a similar license once it is complete.
