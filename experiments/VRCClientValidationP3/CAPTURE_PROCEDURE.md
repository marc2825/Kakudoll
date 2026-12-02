# P3 実機診断の手順（撮影 3 枚、約 1 時間）

この手順は人が行う（VRChat へのログイン、Build & Test、撮影）。アップロードはしない（Build & Test だけ）。
判定の基準は撮影の前に凍結してある（[CRITERIA.md](CRITERIA.md)）。先に [attestation-template.json](attestation-template.json) を写して、
名前・日付・クライアントの版を書いておく。

| 段階 | 時間の目安 |
|---|---|
| 1. 隔離プロジェクトと診断アバターを作る | 約 25 分（ほとんど待ち時間） |
| 2. Build & Test | 約 10 分 |
| 3. 撮影 3 枚 | 約 15 分 |
| 4. 復号と判定 | 約 5 分 |

## 1. 隔離プロジェクトと診断アバター

PowerShell をリポジトリのフォルダで開く。`<SDKのプロジェクト>` は VCC の既存プロジェクト（VRChat SDK 3.10.5、Unity 2022.3.22f1）。
出力先はまだ存在しないフォルダにする。

```powershell
python .\experiments\VRCClientValidationP3\prepare_client_p3_project.py `
  --sdk-project '<SDKのプロジェクト>' --output 'C:\Temp\VLat-Client-P3'

& 'C:\Program Files\Unity 2022.3.22f1\Editor\Unity.exe' -batchmode -force-d3d11 `
  -projectPath 'C:\Temp\VLat-Client-P3' `
  -executeMethod VLat.HeadFrameExperiment.ClientP3Setup.RunBatch `
  -logFile 'C:\Temp\VLat-Client-P3\p3-preflight.log'

python .\experiments\VRCClientValidationP3\collect_preflight_p3.py `
  'C:\Temp\VLat-Client-P3\results-client-p3-preflight' 'C:\Temp\VLat-Client-P3\preflight-check'
```

- 最後のコマンドが `PASS 28/28` で終わることを確かめる（card 24 枚と、長い腕の marker・照準の輪の画像 4 枚）。`FAILED.txt` があるか FAIL なら中止する。
- Unity Hub で `C:\Temp\VLat-Client-P3` を開く（Editor Version が **2022.3.22f1** であることを確かめる）。
  シーン `Assets/.../ClientValidationP3.unity` に診断アバター `VLatClientDiagnosticP3` がある（胸の前に card の板、頭の横に白い輪、頭の前に照準の輪）。

## 2. Build & Test

1. VRChat SDK の Control Panel でログインする。
2. `VLatClientDiagnosticP3` を選び、**Build & Test** を押す（**Upload は押さない**）。
3. SDK の検査で警告が出ても、ブロック（赤）でなければ続ける。

## 3. 撮影（すべて PNG。JPEG にしない）

鏡のある world に入り、Build & Test のアバターに変える。

### 撮影 1（Desktop、Windows の画面キャプチャ）

1. VRChat のアバタースケーリングで、スケールを **1 から離す**（例: 1.3。値を証明に書く）。
2. 鏡の正面、約 **0.6 m** に立つ。
3. 約 **30° 見下ろす**（胸の前の card 25 が直接見え、鏡の中に card 20〜24 が見える向き）。
4. `Win + Shift + S`（Snipping Tool）で**画面全体**を PNG で保存する（VRChat のスクリーンショット機能は使わない）。
5. 証明に、距離・見下ろした角度・スケールを書く。目視の項目（長い腕の marker が輪の中心にあるか、照準の輪が同心円か、
   負対照のタイルの色、点滅、proof の市松模様）もこの時に書く。

### 撮影 2（手持ち Camera）

1. VRChat の Camera を出し、鏡が画面に入るように構えて写真を撮る（PNG で保存される設定にする）。

### 撮影 3（VR、SteamVR の両眼ミラー表示）

1. VR で同じ world に入り、鏡の前に立つ。
2. SteamVR の「ミラー表示」（両眼）を開き、鏡と胸の card が写る状態で、そのウィンドウを `Win + Shift + S` で PNG に保存する。

（任意）スケール 1 で撮影 1 を繰り返す。2 つ目のクライアントで他人のアバターとして撮る（MC-4）。

## 4. 復号と判定

画像はリポジトリの外に置く（第三者の world の絵が写るため。リポジトリには入れない）。

```powershell
python .\experiments\VRCClientValidationP3\decode_card_p3.py capture1.png --out capture1.decoded.json
python .\experiments\VRCClientValidationP3\decode_card_p3.py capture2.png --out capture2.decoded.json
python .\experiments\VRCClientValidationP3\decode_card_p3.py capture3.png --out capture3.decoded.json
python .\experiments\VRCClientValidationP3\judge_captures_p3.py --capture1 capture1.decoded.json `
  --capture2 capture2.decoded.json --capture3 capture3.decoded.json --attestation attestation.json --out verdicts.json
```

記録するのは、`*.decoded.json`、`verdicts.json`、`attestation.json`、各画像の SHA-256（decoded.json に入っている）。

## Material Contacts（MC-1〜MC-4、別の日でよい）

**未実施・未確認の手順**。VRChat SDK 3.10.6 以上の分離プロジェクトで、上の 1 の後に、頭部に Contact Receiver を足し、
Material Contacts（Write to Shaders）の対象 Renderer に `P3Card24` を、名前に `KdHead` を指定する（Shader の配列は
`_VRChatContact_Transforms_KdHead[9]`）。SDK 3.10.6 の画面の項目名は、手元の SDK（3.10.5）では確かめられないため、実際の画面で合わせること。
receiver がないと card 24 は「行列なし」になり、MC-1 は FAIL ではなく UNASSESSED として扱う（受け取る仕組みがないため）。
