# Kakudoll

<p align="center">
  <img src="docs/assets/brand/kakudoll-teaser.png" width="720" alt="どの角度から見ても、かわいく。ツインテールの女の子の顔を、正面 0°・ななめ 45°・横 90° から見た形で並べたイラスト">
</p>

見る角度によってアバターの形を変えられるようにする、Unity のエディタ拡張です。

アニメでは、正面と横顔で前髪の流れや輪郭をわざと描き変えることがあります。
Kakudoll は、この「角度ごとの描き分け」を VRM アバターで作るためのツールです。
元の VRM やメッシュ、マテリアルは書き換えません。

> 開発中（Pre-beta）です。一般の Unity で編集・再生できます。**製品の VRChat クライアントでの動作は未確認です。**
> PC 向けの静的経路と Head Chop 対策は `52c6eeb` に含まれます。統合前の `main`（`994db6f`）では VRChat 向けの効果は入りません。[ブランチ別の状況と残作業](docs/product/ROADMAP.md)

[English](#english)

## できること

一般の Unity で使えます。機能ごと・環境ごとの対応状況は [Capability Matrix](docs/product/CAPABILITY_MATRIX.md) にまとめています。

- 顔などのメッシュに、左右の向き（Yaw）ごと、上下の向き（Pitch）も含めた格子のキーを作る
- 選択した頂点の印を見ながらドラッグし、その角度での形を作る（ソフト選択あり）。法線（陰影の向き）を形に合わせる・球状にする
- [自動調整（任意）](docs/product/AUTO_ADJUST.md) で輪郭や日本語の指示から候補を作り、確認してから選択中のキーに加える
- 角度ごとに、見える・見えない、透明度、色、テクスチャの差し替え、輪郭線（表示・幅・色）、陰影（影色・境界・ぼかし・光の向き）、描画順（Render Queue・深度オフセット）を変える
- 3 つのビューで、角度による変化を見る。既存の BlendShape をキーの形として取り込む
- 元に戻す・やり直しと、Unity が落ちたときの復元
- ゲーム実行中の再生（CPU の `View-Dependent Player`、または GPU）。GPU は頭部に固定された頂点に加え、首の境界や髪の一部にも近似で変形を適用します
- 形式 v0.5 の文書に指定された視点の枠と、形状・外観の直線補間をプレビューし、一般 Unity の CPU・GPU で再生する
- lilToon 2.x のアバター（lilToon 2.3.4 で確認）。GPU では lilToon の公式の拡張機構で作った Shader を使い、lilToon 本体は変えません
- NDMF でのアバタービルド（ビルド用の複製にだけ適用）。[PC 向けの静的経路](docs/product/NDMF_INTEGRATION.md)は、VRChat SDK 3.10.5 を入れた Unity Editor で合成アバターを使って確認しました

## まだできないこと

- **VRChat での製品の動作確認**。Desktop で撮影したのは診断用のアバターです。開発ブランチの PC 向けビルドは実行時の C# を使わずに効果を組み込みます。Android・iOS 向けでは Kakudoll の部品を外します
- GPU での実際の PhysBone の揺れに対する精度の確認、視点ごとの描画順（Render Queue）。PC 向け静的経路の視点の枠は回転のみで、原点は頭部 Bone に固定されます
- Editor で視点の枠や直線補間を新たに指定する専用 UI
- lilToon の GPU での影・発光・法線マップのテクスチャの差し替え、lilToon 1.x・他の 2.x・URP/HDRP での動作（未確認）
- MToon の実動作確認、Poiyomi の専用プロファイル、Modular Avatar による衣装の統合。[Modular Avatar・Avatar Optimizer でのメッシュの結合・削除](docs/experiments/NDMF_OPTIMIZERS.md)は合成アバターで確認済みです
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
4. 「選ぶ」（キー 2）で頂点を選ぶ。手動なら「動かす」（キー 3）でドラッグする。自動なら右の「選んだ頂点を自動調整…」で候補を確認する
5. 下の角度レールを引いて、角度ごとの見え方を確かめる（← → でとなりのキーへ移れます）
6. 「保存」する

保存すると `.vlat.json` と `.vlat.bin` の 2 つのファイルができます。

ゲーム実行中に再生するには:

- アバターに `Kakudoll > View-Dependent Player (CPU)` を付け、保存した `.vlat.json` を指定して Play します。
  まず試すなら **Kakudoll > Demo > 視点依存デモの場面を作る** で、第三者の素材を使わないデモの場面ができます。
- lilToon のアバターを GPU で動かすときは、先に **Kakudoll > lilToon > 拡張Shaderを準備する** を実行します（`Assets/Kakudoll/lilToon/` に Shader ができます）。以前の拡張版から更新したときも、直線補間を使う前に再実行して焼き直してください。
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

Windows 版 Unity が使える PC では、[手元での Unity 一括検証](docs/TESTING.md#手元での-unity-一括検証)を必要なときに実行できます。
WSL では `python3 scripts/run_local_unity.py`、Windows の PowerShell では `py -3 scripts/run_local_unity.py` を使います。
対象は実行開始時のコミットです。未コミットの変更は含みません。

2026-12-15 に手元の Windows 11 / Unity 2022.3.62f3 / D3D11 で、`576503d` の標準構成の EditMode 620 件と PlayMode 6 件が合格しました。Core の行カバレッジは 91.65% です。
[`main` の CI（`994db6f`）](https://github.com/marc2825/Kakudoll/actions/runs/47324183996) では Unity の両ジョブがスキップされています。
テストの詳しい内容と結果は [docs/TESTING.md](docs/TESTING.md) にあります。

設計の資料:

- ファイル形式: [v0.1](docs/spec/02_FORMAT_SPEC.md)、[Keyform v0.2](docs/product/KEYFORM_V0_2.md)、[外観トラックと v0.3〜v0.5 の拡張](docs/product/TRACK_SEMANTICS.md)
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
but **the product has yet to be tested in the VRChat client**. The pre-merge `main` revision (`994db6f`) strips Kakudoll from VRChat builds.
Revision `52c6eeb` includes a PC build path that bakes effects without runtime C# and strips Kakudoll on Android and iOS.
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
