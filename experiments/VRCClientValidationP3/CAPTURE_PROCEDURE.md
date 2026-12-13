# P3 実機診断の手順（撮影 3 回・4 枚、約 1 時間）

> **このページは P3 の記録用です。** 次の診断には [P4 の撮影手順](../VRCClientValidationP4/CAPTURE_PROCEDURE.md)を使います。手持ち Camera は撮影 4 の新しい写真を [P5 の規則](../VRCClientValidationP4/CRITERIA.md)で判定します。復号器は引き続き P3 のものを使います。
> 製品ビルドの確認には [PC 向け静的経路の手順 S-1〜S-7](../../docs/experiments/VRCHAT_STATIC_ROUTE_CHECK.md)を使います。

この手順は人が行う（VRChat へのログイン、Build & Test、撮影）。アップロードはしない（Build & Test だけ）。
判定の基準は撮影の前に凍結してある（[CRITERIA.md](CRITERIA.md)）。先に [attestation-template.json](attestation-template.json) を写して、
名前・日付・クライアントの版を書いておく。

| 段階 | 時間の目安 |
|---|---|
| 1. 隔離プロジェクトと診断アバターを作る | 約 25 分（ほとんど待ち時間） |
| 2. Build & Test | 約 10 分 |
| 3. 撮影（1・1b・2・3） | 約 15 分 |
| 4. 復号と判定 | 約 5 分 |

コマンドは、リポジトリのある WSL の端末で実行する（リポジトリのブランチは `audit/w9-client-diagnostics-p3` またはこのフォルダを含むブランチ）。
注意は 2 つ:

- 出力先は **Windows 側（`/mnt/c/...`）** に置く。Unity（Windows のアプリ）が開くフォルダなので、WSL の中（`/home/...`）に置かない。
- Unity に渡すパスだけ Windows 形式（`C:\...`）にする（`wslpath -w` で変換する）。Python には WSL のパスのまま渡す。

## 1. 隔離プロジェクトと診断アバター

`<SDKのプロジェクト>` は VCC の既存プロジェクト（VRChat SDK 3.10.5、Unity 2022.3.22f1）のフォルダを WSL のパスで書いたもの
（例: `/mnt/c/Users/<あなた>/AppData/Local/VRChatCreatorCompanion/VRChatProjects/<名前>`）。そこから SDK のパッケージだけを写し、
元のプロジェクトの Assets・設定・アバターは読まない・変えない。出力先はまだ存在しないフォルダにする。

```bash
python3 experiments/VRCClientValidationP3/prepare_client_p3_project.py \
  --sdk-project '<SDKのプロジェクト>' --output /mnt/c/Temp/VLat-Client-P3

W=$(wslpath -w /mnt/c/Temp/VLat-Client-P3)
"/mnt/c/Program Files/Unity 2022.3.22f1/Editor/Unity.exe" -batchmode -force-d3d11 \
  -projectPath "$W" \
  -executeMethod VLat.HeadFrameExperiment.ClientP3Setup.RunBatch \
  -logFile "$W\\p3-preflight.log"

python3 experiments/VRCClientValidationP3/collect_preflight_p3.py \
  /mnt/c/Temp/VLat-Client-P3/results-client-p3-preflight /mnt/c/Temp/VLat-Client-P3/preflight-check
```

- 2 つ目のコマンドは 10 分ほどかかる。ウィンドウは出ない。
- 最後のコマンドが `PASS 28/28` で終わることを確かめる（card 24 枚と、長い腕の marker・照準の輪の画像 4 枚）。`FAILED.txt` があるか FAIL なら中止する。
- Unity Hub で `C:\Temp\VLat-Client-P3` を開く（Editor Version が **2022.3.22f1** であることを確かめる）。
  シーン `Assets/.../ClientValidationP3.unity` に診断アバター `VLatClientDiagnosticP3` がある（胸の前に card の板、頭の横に白い輪、頭の前に照準の輪）。

PowerShell で行う場合は、同じコマンドを `python` と Windows のパス（`C:\...`）で実行する。

## 2. Build & Test

1. VRChat SDK の Control Panel でログインする。
2. `VLatClientDiagnosticP3` を選び、**Build & Test** を押す（**Upload は押さない**）。
3. SDK の検査で警告が出ても、ブロック（赤）でなければ続ける。

## 3. 撮影（すべて PNG。JPEG にしない）

鏡のある world に入り、Build & Test のアバターに変える。

### 撮影 1 と 1b（Desktop、Windows の画面キャプチャ、続けて 2 枚）

1. VRChat のアバタースケーリングで、スケールを **1 から離す**（例: 1.3。値を証明に書く）。スケール 1 では H1 / H2・P2 が判定できない。
2. 鏡の正面、約 **0.6 m** に立つ（遠いと card が小さくなり、復号の限界（1 セル 2.5 px）に近づく。2026-12-04 の試し撮りは 2.6〜2.8 px だった）。
3. **撮影 1**: 約 **30° 見下ろす**。目安は、目の高さの水平線（遠くの壁と床の境目など）が画面のいちばん上の端に来るくらい
   （既定の視野・縦 60° の場合）。鏡の中に card の板（6 枚）と頭の横の白い輪が入っていることを確かめ、`Win + Shift + S`（Snipping Tool）で
   **画面全体**を PNG で保存する（VRChat のスクリーンショット機能は使わない）。
4. **撮影 1b**: その場から動かず、スケールも変えずに、さらに **約 50° まで見下ろす**。胸の前の card 25（板の下の段のいちばん外側）が
   **鏡ではなく直接**、画面の下の方に全部入るまで下を向き、同じように画面全体を PNG で保存する（一人称の通常の pass・Head Chop を読む）。
   この姿勢では鏡の中の頭の card は画面の外に出てよい。
5. 証明に、距離・見下ろした角度（1 と 1b のそれぞれ。目分量でよい）・スケールを書く。目視の項目（長い腕の marker が輪の中心にあるか、
   照準の輪が同心円か、負対照のタイルの色、点滅、proof の市松模様）もこの時に書く。

約 30° で 1 枚にしない理由: 既定の視野では、30° 見下ろすと胸の card 25 が画面の下の外に出て（目の位置から約 55° 下）、50° まで見下ろすと
鏡の中の頭の card が画面の上の外に出る。

### 撮影 2（手持ち Camera）

1. VRChat の Camera を出し、鏡が画面に入るように構えて写真を撮る（PNG で保存される設定にする）。

### 撮影 3（VR、SteamVR の両眼ミラー表示）

1. VR で同じ world に入り、鏡の前に立つ。
2. SteamVR の「ミラー表示」（両眼）を開き、鏡と胸の card が写る状態で、そのウィンドウを `Win + Shift + S` で PNG に保存する。

（任意）スケール 1 で撮影 1 を繰り返す。2 つ目のクライアントで他人のアバターとして撮る（MC-4）。

## 4. 復号と判定

画像はリポジトリの外に置く（第三者の world の絵が写るため。リポジトリには入れない）。Windows に保存した画像も WSL から `/mnt/c/...` で読める。

```bash
D=/mnt/c/Users/<あなた>/Pictures/p3      # 撮影した PNG と attestation.json を置いたフォルダ
for n in 1 1b 2 3; do
  python3 experiments/VRCClientValidationP3/decode_card_p3.py "$D/capture$n.png" --out "$D/capture$n.decoded.json"
done
python3 experiments/VRCClientValidationP3/judge_captures_p3.py \
  --capture1 "$D/capture1.decoded.json" --capture1b "$D/capture1b.decoded.json" \
  --capture2 "$D/capture2.decoded.json" --capture3 "$D/capture3.decoded.json" \
  --attestation "$D/attestation.json" --out "$D/verdicts.json"
```

記録するのは、`*.decoded.json`、`verdicts.json`、`attestation.json`、各画像の SHA-256（decoded.json に入っている）。

## Material Contacts（MC-1〜MC-4、別の日でよい）

**未実施・未確認の手順**。VRChat SDK 3.10.6 以上の分離プロジェクトで、上の 1 の後に、頭部に Contact Receiver を足し、
Material Contacts（Write to Shaders）の対象 Renderer に `P3Card24` を、名前に `KdHead` を指定する（Shader の配列は
`_VRChatContact_Transforms_KdHead[9]`）。SDK 3.10.6 の画面の項目名は、手元の SDK（3.10.5）では確かめられないため、実際の画面で合わせること。
receiver がないと card 24 は「行列なし」になり、MC-1 は FAIL ではなく UNASSESSED として扱う（受け取る仕組みがないため）。
receiver を付けたら、証明の `capture1.material_contacts_receiver` を `true` にする。
