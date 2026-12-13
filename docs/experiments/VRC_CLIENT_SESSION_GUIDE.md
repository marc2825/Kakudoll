# VRChat 実機検証の手順書（開発者本人が行う作業）

> 以下は P2 と初代の診断手順です。新しい診断は [P4 の撮影手順](../../experiments/VRCClientValidationP4/CAPTURE_PROCEDURE.md)、製品の確認は [静的経路の Build & Test](VRCHAT_STATIC_ROUTE_CHECK.md) を参照してください。

この手順は、VRChat クライアントで診断用アバターを表示し、画面を撮って数値を記録するためのものです。
技術的な背景を読まなくても、上から順に進めれば記録が取れるように書いています。
**ログイン、Build & Test、Upload、HMD の装着は人が行います。** 自動化はしていません。

- 所要時間の目安: セッション A（Desktop だけ）60〜90 分。セッション B（HMD）30〜60 分。
- 使うアバターは、自動で作る合成アバターだけです。商用アバターや手持ちのアバターは使いません・変更しません。
- Upload はしません（Build & Test は自分にしか見えません）。2 人で見る試験（V8）は、別途 Upload を判断してからにします。

## 0. 準備するもの

| もの | 確認方法 |
|---|---|
| Windows PC（これまでの実験と同じ RTX 3060 Ti の PC でよい） | — |
| Unity 2022.3.22f1 | `C:\Program Files\Unity 2022.3.22f1\Editor\Unity.exe` がある |
| Unity Hub | スタートメニューにある |
| VRChat SDK 3.10.5 が入った VCC のプロジェクト | VCC の「Projects」にある既存プロジェクト。**読むだけ**で、変更しない |
| Python 3 | PowerShell で `python --version` |
| VRChat（Steam 版） | Steam のライブラリにある |
| 画面を PNG で保存する手段 | Windows の Snipping Tool（`Win + Shift + S`）や Xbox Game Bar（`Win + Alt + PrtScn`）。**JPEG にしない** |
| このリポジトリ（ブランチ `spike/keyform-gpu-feasibility`） | `git branch` で確認 |

## 1. 診断用の隔離プロジェクトを作る（約 15 分、1 回だけ）

PowerShell をリポジトリのフォルダで開き、次を実行します。`<SDKのプロジェクト>` は VCC の既存プロジェクトのフォルダです
（例: `C:\Users\<あなた>\AppData\Local\VRChatCreatorCompanion\VRChatProjects\<名前>`）。出力先は**まだ存在しない**フォルダにします。

```powershell
python .\experiments\VRCClientValidationP2\prepare_client_p2_project.py `
  --sdk-project '<SDKのプロジェクト>' --output 'C:\Temp\VLat-Client-P2'

& 'C:\Program Files\Unity 2022.3.22f1\Editor\Unity.exe' -batchmode -force-d3d11 `
  -projectPath 'C:\Temp\VLat-Client-P2' `
  -executeMethod VLat.HeadFrameExperiment.ClientP2Setup.RunBatch `
  -logFile 'C:\Temp\VLat-Client-P2\p2-preflight.log'
```

- 2 つ目のコマンドは終わるまで 10 分ほどかかります。ウィンドウは出ません。
- 終わったら `C:\Temp\VLat-Client-P2\results-client-p2-preflight\` に `preflight-p2.json` と PNG ができていることを確認します。
  `FAILED.txt` があれば、その中身を保存して中止します。
- このプロジェクトには 2 体の診断アバターが入ります。
  - `ClientDiagnostic`: 既存の V1〜V10 用（胸に 3 枚、頭に色付きの突起）
  - `ClientDiagnosticP2`: 上に加えて、頭の上に P2 用の card 3 枚と黄色い立方体

## 2. Unity Hub でプロジェクトを開く

1. Unity Hub を起動し、左の「Projects」を選ぶ。
2. 右上の「Add」→「Add project from disk」で `C:\Temp\VLat-Client-P2` を選ぶ。
3. 一覧に出たプロジェクトの「Editor Version」が **2022.3.22f1** であることを確認してから開く（違う版で開かない）。
4. 開いたら、Project ウィンドウで `Assets/VLatClientGenerated/ClientValidationP2.unity` をダブルクリックしてシーンを開く。
5. Hierarchy に `VLatClientDiagnosticP2` があることを確認する。

既存の V1〜V10 用アバターも試す場合は、`Assets/VLatClientGenerated/ClientDiagnostic.prefab` を Hierarchy へドラッグして置き、
P2 のアバターと位置が重ならないように、Inspector で Position の X を 2 にします。

## 3. SDK パネルで Build & Test する

1. メニューの「VRChat SDK」→「Show Control Panel」を開く。
2. 「Authentication」タブで、**自分で**ログインする。
3. 「Builder」タブに切り替える。アバターの一覧から `VLatClientDiagnosticP2` を選ぶ。
4. 一覧の下に出る検証メッセージ（黄色・赤の項目）を**スクリーンショットで保存**する（ファイル名例: `sdk-validation.png`）。
5. 赤のエラーがなければ、「Offline Testing」の「Build & Test」を押す。Console に「Build succeeded」系の表示が出るまで待つ。
6. エラーで止まった場合は、そのメッセージを保存して中止する（このあとは進めない）。

同じ手順で `ClientDiagnostic`（既存アバター）も Build & Test できます。

## 4. VRChat で診断アバターを着る

1. Steam から VRChat を **Desktop モード**で起動する（セッション A）。
2. **鏡のあるワールド**へ行く（自分の Home に鏡があればそれでよい）。ワールド名を記録する。
3. メニューの「Avatars」→ ローカルのテスト用アバター（「SDK Test Avatars」「Other」などの見出し。版によって名前が違う）から
   `VLatClientDiagnosticP2` を選ぶ。
4. VRChat の版（設定画面の下部などに表示される build 番号）を記録する。
5. 安全設定で、自分のアバターの Shader が表示されていることを確認する（頭の上の card に白黒の縞模様が見えれば表示されている）。

## 5. 撮るもの（セッション A、Desktop）

すべて PNG で保存し、下のファイル名にします。card は**正面から、なるべく大きく**撮ってください（card 1 枚が 272×512 画素以上が目安）。
斜めになった場合は、あとで card の四隅の画素座標を指定して読めます。

| ID | 操作 | 保存するもの |
|---|---|---|
| A1 | 鏡の正面 1 m に立つ。アバターのスケールは初期値のまま | `P2-mirror-scale1.png`（頭上の card 3 枚と顔が入る） |
| A2 | 鏡の前で、頭だけを左右に 45° 向ける（Desktop ではマウスで視点を動かすと頭が回る） | `P2-mirror-headturn-left.png`、`...-right.png` |
| A3 | 手持ちカメラ（Quick Menu の Camera）を出し、アバターの右横 1 m から頭上の card を撮る | VRChat のカメラ写真（`Pictures\VRChat` に保存される）と、そのときの画面 `P2-camera-right-screen.png` |
| A4 | 同じく左横から撮る | `P2-camera-left...` |
| A5 | アバターのスケールを変える（VRChat の Avatar Scaling 機能を設定で有効にし、メニューから大きさを変える。版によって場所が違うので、行った操作をメモする）。おおよそ 2 倍と 0.5 倍の 2 回、鏡の前で撮る | `P2-mirror-scale2.png`、`P2-mirror-scale0.5.png`。そのとき表示されていた倍率（メニューの数値）をメモ |
| A6 | 頭上の黄色い立方体を、鏡に映る自分の**右側**から見たときと左側から見たときで比べる（右から見ると少し上がる） | `P2-marker-right.png`、`P2-marker-left.png` |
| A7 | `ClientDiagnostic` に着替え、既存手順の V1・V2・V5・V7・V10 を行う（[既存の手順](../../experiments/VRCClientValidation/README.md#v1v10の操作と必要な証拠)） | 既存 README の表のとおり |

操作の様子は画面録画（動画）でも残すと、あとで確認しやすくなります。録画だけでは数値を読めないので、PNG も必ず撮ります。

## 6. セッション B（HMD がある場合）

1. VRChat を VR モードで起動し、同じアバターを着る。
2. 鏡の前で A1・A5 を繰り返す。
3. SteamVR の画面ミラーなどで、**同じ瞬間の左眼と右眼の画像**を取れる場合は取る（`P2-vr-left.png`、`P2-vr-right.png`）。
   同じ瞬間の両眼が取れない場合は、片眼の画像だけを保存し、「両眼同時ではない」とメモする。
4. 使った HMD の名前を記録する。

## 7. 読み取りと記録

撮った PNG から card の数値を読みます（結果は「UNASSESSED」と出ます。合否は記録を見て判断します）。

```powershell
# card だけを切り抜いた画像の場合
python .\experiments\VRCClientValidationP2\decode_card_p2.py card10.png --source VRChatClient --avatar-scale 1 --output card10.json
# 切り抜かずに四隅を指定する場合（左上・右上・右下・左下の画素座標。ペイントで画像を開き、カーソル位置の数値を読む）
python .\experiments\VRCClientValidationP2\decode_card_p2.py P2-mirror-scale1.png --corners 100 200 240 200 240 460 100 460 `
  --source VRChatClient --avatar-scale 1 --output card10-scale1.json
# 既存アバターの card（V1〜V10）
python .\experiments\VRCClientValidation\decode_card.py card.png --source VRChatClient --output card-v1.json
```

- 鏡に映った card は左右反転していますが、復号器が自動で判定します。
- 「ambiguous cell」「colored payload cell」と出たら、もっと近くで、正面から撮り直します。
- 撮り直せない画面全体の PNG は、補助の `decode_card_robust.py` で読めることがあります（card 1 枚の幅 136 画素程度から。
  checksum は符号ビットの誤りを偶数個なら見逃すため、多数決で採った組だけを使う）。
  `python .\experiments\VRCClientValidationP2\decode_card_robust.py shot.png --source VRChatClient --avatar-scale 1 --output-dir <空のフォルダ>`
- **鏡は VRChat のスクリーンショット機能やカメラで撮らない**（camera mode 3 と mirror mode が同時に立ち、status 2 になる。
  2026-11-30 の 1 枚目で確認）。鏡は Windows の画面キャプチャ（`Win+Shift+S` の全画面、`Win+Alt+PrtScn`）で撮ります。
- P2 の記録は `experiments/VRCClientValidationP2/client-p2-results-template.json` を新しいフォルダへコピーして埋めます。
  既存アバターの記録は `experiments/VRCClientValidation/client-results-template.json` を使います。
- VRChat のログ（`%USERPROFILE%\AppData\LocalLow\VRChat\VRChat\output_log_*.txt`）も保存しますが、
  共有する前にアカウント名などの個人情報を消してください。

## 8. 結果の見方（P2）

| 見るところ | P2 が成り立つ場合 | 成り立たない場合の意味 |
|---|---|---|
| card 10 の `normal_length` | アバタースケールと同じ（1 倍なら 1、2 倍なら 2） | 常に 1 なら、VRChat では法線が正規化されている。S1 のスケールを法線から取れない |
| card 12 の `normal_length` | 100 × アバタースケール | 1 なら正規化。100 なら FBX の ×100 で Unity と同じ挙動 |
| card 10 の `reference.s1_world_length_ratio` | 1 に近い | 1 から離れるなら S1 の実装か前提が崩れている |
| `model_column_lengths` | どれも 1 | 1 でなければ model 行列にスケールが入っている（H2）。S1 は成り立つが値の解釈が変わる |
| 黄色い立方体 | 右側から見ると上がり、スケールを変えると上がり幅も比例する | 上がらない・逆側で上がる場合は Yaw の符号か視点の扱いが違う |

## 9. やらないこと

- Upload（Private を含む）。2 人で見る試験は、Upload するかを別に判断してから行う。
- 商用アバターや手持ちのアバターへの適用・変更。
- 他人のアカウントでの操作。
- Unity 内の模擬結果を「VRChat で確認済み」と書くこと。
