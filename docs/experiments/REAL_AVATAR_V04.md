# 実在のアバターでの v0.4 の確認（lilToon・GPU Runtime・NDMF）— 公開用の集計

2026-12-01。利用者が正規に入手した商用アバター 2 体（しなの / ゆめか）の unitypackage を、**新しい一時プロジェクト**
（Windows の TEMP、Unity 2022.3.62f3、lilToon 2.3.4、NDMF 1.15.1、VRChat SDK なし）に取り込んで確かめた。
この文書は公開用の集計です。モデル本体・画像・Mesh / BlendShape / weight の構造・モデル別の生データは載せない
（[`THIRD_PARTY_NOTICES.md`](../../THIRD_PARTY_NOTICES.md)）。確かめたコードは一時プロジェクトだけに置き、リポジトリには入れていない。

**一般 Unity の Editor 上での確認です。VRChat クライアントでの確認ではありません。**

## 方法

1. Prefab を置き、Humanoid の Head を頭部にする。顔は「頭部の Bone だけに weight を持つ頂点が最も多い SkinnedMeshRenderer」。
2. 試験用の v0.4 の文書を作る: 顔の Keyform（Yaw 3 キー、頭部の前側の頂点を最大 2 mm）、顔の主色の multiply、影色（semantic）、髪の Renderer 全体の可視性。
3. GPU Runtime（lilToon の拡張版）に焼き、元の描画（Kakudoll なし）・CPU Runtime（元の lilToon のまま）と画素で比べる（384×384、正面・斜め 60°・後ろ 170°）。
4. NDMF の Generic platform で手動の焼き込み（`AvatarProcessor.ManualProcessAvatar`）をする。
5. 元の Prefab・Material・FBX の SHA-256 を前後で比べる。

## 結果（2 体とも同じ傾向。値は 2 体の最大）

| 確認 | 結果 |
|---|---|
| lilToon の Material | 全部が lilToon（Outline・Transparent・TransparentOutline・CutoutOutline の系統）。**全部に拡張版があり、未対応 0** |
| UV チャンネルの取り合い | 全 SkinnedMeshRenderer で UV4〜UV7 が空き。Compiler は UV4 に番号を書いた（既存の UV を上書きしない） |
| GPU の形状の対象 | 文書で動かした頂点（すべて頭部剛体）の **全部**。剛体でない・表情・法線 0 による除外は 0 |
| 効果を止めた状態と元の描画（L1） | **完全一致ではない**: 平均 0.06/255、99 パーセンタイル 1/255、最大 39/255。差は髪と顔など**重なった層の境の点状の画素**だけ。何も変えずに描き直した差は最大 2/255 |
| 支持区間の外（L2） | 平均 0.25/255、99 パーセンタイル 3/255、最大 23/255（L1 の差と LUT の half の丸め） |
| GPU（拡張版）と CPU Runtime（L3） | 正面: 平均 0.06/255、99 パーセンタイル 1/255。斜め 60°: 平均 0.01/255、99 パーセンタイル 1/255。I5 の基準（平均 2、p99 32）内 |
| 効果が出ているか | 正面で元の描画との差は平均 0.6〜8.0/255（主色の multiply が肌の領域に出ている） |
| NDMF（Generic） | 2 体とも成功。複製に `KakudollGpuRenderer` 2 個、Player 0 個。**Kakudoll 以外のコンポーネント数は前後で同じ**（既存の設定を保つ）。元のアバターの Player は残る |
| 元のアセット | Prefab・Material・FBX（2 体で 19 ファイル）の SHA-256 が前後で一致 |

### L1 が完全一致にならない理由

合成の試験体（[記録](VIEW_EDITING_V04_VALIDATION.md)）では 0 だった。実在のアバターでは、髪・まつ毛・顔などの層がほぼ同じ深さで重なる。
拡張版の頂点 Shader は lilToon と違うコード（Kakudoll のフックを含む）からコンパイルされるため、同じ入力でも clip 空間の位置の最後の桁が変わることがあり、
重なった層の深度テストの勝ち負けが画素ごとに入れ替わる。Material だけ・Mesh だけを元に戻した切り分けでも、拡張版で描く Renderer が残る限り同じ大きさの差が出た。
見た目の差はほぼ見えない大きさだが、「効果なしで元の lilToon とビット単位で同じ」とは言えないため、[LILTOON_INTEGRATION.md](../product/LILTOON_INTEGRATION.md) に既知の制約として書く。

## 実施しなかったもの

- 狛乃: パッケージに lilToon 1.5.0 が同梱されている（lilToon 2.x への移行を含む確認になるため、今回は行っていない）。
- VRChat SDK を入れた環境・VRChat クライアント・Modular Avatar・Avatar Optimizer との組み合わせ。
- 表情（BlendShape）を動かした状態、PhysBone で髪が揺れた状態。
