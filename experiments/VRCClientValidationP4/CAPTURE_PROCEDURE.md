# P4 実機診断の手順（撮影 5 回・6 枚、約 1 時間）

この手順は人が行う（VRChat へのログイン、Build & Test、撮影）。アップロードはしない（Build & Test だけ）。
判定の基準は撮影の前に凍結してある（[CRITERIA.md](CRITERIA.md)）。先に [attestation-template.json](attestation-template.json) を写して、
名前・日付・クライアントの版を書いておく。

| 段階 | 時間の目安 |
|---|---|
| 1. 隔離プロジェクトと診断アバターを作る | 約 15 分（ほとんど待ち時間） |
| 2. Build & Test | 約 10 分 |
| 3. 撮影（Desktop で 1・2・3、Camera で 4、VR で 5a・5b） | 約 20 分 |
| 4. 復号と判定 | 約 5 分 |

コマンドは、リポジトリのある WSL の端末で、リポジトリのいちばん上のフォルダで実行する。注意は 2 つ:

- 出力先は **Windows 側（`/mnt/c/...`）** に置く。Unity（Windows のアプリ）が開くフォルダなので、WSL の中（`/home/...`）に置かない。
- Unity に渡すパスだけ Windows 形式（`C:\...`）にする（`wslpath -w` で変換する）。Python には WSL のパスのまま渡す。

## 1. 隔離プロジェクトと診断アバター

`<SDKのプロジェクト>` は、VRChat SDK 3.10.5 が入っている Unity 2022.3.22f1 のプロジェクトのフォルダ（WSL のパス）。
そこから SDK のパッケージ（`Packages/com.vrchat.base`・`com.vrchat.avatars`）だけを写し、元の Assets・設定・アバターは読まない・変えない。
P3 の隔離プロジェクト（例: `/mnt/c/Temp/VLat-Client-P3`）も使える。出力先はまだ存在しないフォルダにする。

```bash
python3 experiments/VRCClientValidationP4/prepare_client_p4_project.py \
  --sdk-project '<SDKのプロジェクト>' --output /mnt/c/Temp/VLat-Client-P4

W=$(wslpath -w /mnt/c/Temp/VLat-Client-P4)
"/mnt/c/Program Files/Unity 2022.3.22f1/Editor/Unity.exe" -batchmode -force-d3d11 \
  -projectPath "$W" \
  -executeMethod VLat.HeadFrameExperiment.ClientP4Setup.RunBatch \
  -logFile "$W\\p4-preflight.log"

python3 experiments/VRCClientValidationP4/collect_preflight_p4.py \
  /mnt/c/Temp/VLat-Client-P4/results-client-p4-preflight /mnt/c/Temp/VLat-Client-P4/preflight-check
```

- 2 つ目のコマンドは 10 分ほどかかる。ウィンドウは出ない。
- 最後のコマンドが `PASS 36/36` で終わることを確かめる（card 28 枚、一人称の再現 4 枚、長い腕の marker・照準の輪 4 枚）。`FAILED.txt` があるか FAIL なら中止する。
- Unity Hub で `C:\Temp\VLat-Client-P4` を開く（Editor Version が **2022.3.22f1** であることを確かめる）。
  シーン `Assets/VLatClientGenerated/ClientValidationP4.unity` に診断アバター `VLatClientDiagnosticP4` がある。

## 2. Build & Test

1. VRChat SDK の Control Panel でログインする。
2. `VLatClientDiagnosticP4` を選び、**Build & Test** を押す（**Upload は押さない**）。
3. SDK の検査で警告が出ても、ブロック（赤）でなければ続ける。

## 3. 撮影（すべて PNG。JPEG にしない）

鏡のある world に入り、Build & Test のアバター（`ClientDiagnosticP4`）に変える。
Desktop の撮影（1・2・3）は、`Win + Shift + S`（Snipping Tool）で**画面全体**を PNG で保存する（VRChat のスクリーンショット機能は使わない）。
**1・2・3 は続けて、同じ場所で撮る**（1 と 2 の間に歩かない。スケールも変えない）。

### 撮影 1（Desktop、鏡を水平に見る）

1. VRChat のアバタースケーリングで、スケールを **1 から離す**（例: 1.2〜1.3。値を証明に書く）。スケール 1 では P2・H1 / H2 が判定できない。
2. 鏡の正面、約 **0.6〜0.9 m** に立つ（遠いと card が小さくなる。2026-12-04 の試し撮りは、スケール 1.2・約 0.9 m で 1 セル 6〜7 px、
   遠くからは 2.5〜3 px で、復号の限界（2.5 px）に近かった）。
3. **鏡をまっすぐ（水平に）見る**。目安は、鏡の中の頭（灰色の箱）が画面の縦の真ん中あたりに来ること。板の 6 枚の card がすべて画面に入っていることを確かめて保存する。

### 撮影 2（Desktop、同じ場所で少しだけ見下ろす）

1. その場から動かずに、**少しだけ見下ろす（目安 10°）**。鏡の中の頭（灰色の箱）が、画面の縦の真ん中と上の端の**中間**あたりに来るくらい。
2. 鏡の中で、頭の箱の青い「鼻」が少し下を向いている（頭が傾いている）ことを目で確かめる。見えたら、証明の `capture2.head_tilt_visible_in_mirror` を `true` にする。
3. **板の 6 枚の card がどれも欠けずに見えている**ことを確かめて保存する。頭の card（上の段）は頭と一緒に下・奥に動く。上の段の card の下側が
   他の card の奥に入って欠けていたら、見下ろしすぎ（2026-12-04 の試し撮りでは、約 20° で上の段の 3 枚が読めなかった）。

### 撮影 3（Desktop、一人称で card 26 を見る）

1. その場から動かずに、**ほぼ真下（約 70〜80°）まで見下ろして**、胸の前の小さい card 26（スケール 1 で約 13 × 12 cm、ほぼ水平で上を向いている。
   数字の見出しが画面の上の側）を**画面の中央**に入れる。card 26 は目のほぼ真下にあるので、鏡の板が画面の上に抜けてもまだ見えない。
   約 40° では画面に入らない（2026-12-04 の試し撮り）。鏡は写らなくてよい。画面の右下などに斜めに見える card は card 25 の裏で、card 26 ではない。
2. 一人称では頭が縮む（Head Chop）ので、頭に付いた板の card は見えない。灰色の胸の箱が card 26 の手前に重なったら、少しだけ上を向く。
3. card 26 が全部見えていることを確かめて保存する。

### 目視の項目（撮影 1〜3 の間に）

証明に、距離・スケールと、目視の項目（長い腕の marker が輪の中心にあるか、照準の輪が同心円か、負対照のタイルの色、点滅、proof の市松模様）を書く。

### 撮影 4（手持ち Camera）

1. VRChat の Camera を出し、鏡が画面に入るように構えて写真を撮る（PNG で保存される設定にする）。

### 撮影 5a・5b（VR、SteamVR の両眼ミラー表示）

1. VR で同じ world に入り、鏡の前に立つ。SteamVR の「ミラー表示」（両眼）を開く。
2. **5a**: 見下ろして、胸の前の card 26 が両眼に写った状態で、そのウィンドウを `Win + Shift + S` で PNG に保存する。
3. **5b**: 鏡を見て、鏡の中の板が写った状態で、同じように保存する。

（任意）2 つ目のクライアントで他人のアバターとして撮る（MC-4）。

## 4. 復号と判定

画像はリポジトリの外に置く（第三者の world の絵が写るため。リポジトリには入れない）。Windows に保存した画像も WSL から `/mnt/c/...` で読める。
復号器は P3 のもの（VLP3。P4 で変えていない）を使う。

```bash
D=/mnt/c/Users/<あなた>/Pictures/p4      # 撮影した PNG（capture1.png〜capture5b.png）と attestation.json を置いたフォルダ
for n in 1 2 3 4 5a 5b; do
  python3 experiments/VRCClientValidationP3/decode_card_p3.py "$D/capture$n.png" --out "$D/capture$n.decoded.json"
done
python3 experiments/VRCClientValidationP4/judge_captures_p4.py \
  --capture1 "$D/capture1.decoded.json" --capture2 "$D/capture2.decoded.json" --capture3 "$D/capture3.decoded.json" \
  --capture4 "$D/capture4.decoded.json" --capture5a "$D/capture5a.decoded.json" --capture5b "$D/capture5b.decoded.json" \
  --attestation "$D/attestation.json" --out "$D/verdicts.json"
```

撮っていない撮影は、その `--capture…` を省く（その撮影が要る項目は UNASSESSED になる）。
記録するのは、`*.decoded.json`、`verdicts.json`、`attestation.json`、各画像の SHA-256（decoded.json に入っている）。

## Material Contacts（MC-1〜MC-4、別の日でよい）

**未実施・未確認の手順**。VRChat SDK 3.10.6 以上の分離プロジェクトで、上の 1 の後に、頭部に Contact Receiver を足し、
Material Contacts（Write to Shaders）の対象 Renderer に `P4Card24` を、名前に `KdHead` を指定する（Shader の配列は
`_VRChatContact_Transforms_KdHead[9]`）。SDK 3.10.6 の画面の項目名は、手元の SDK（3.10.5）では確かめられないため、実際の画面で合わせること。
receiver がないと card 24 は「行列なし」になり、MC-1 は FAIL ではなく UNASSESSED として扱う。receiver を付けたら、証明の
`capture1.material_contacts_receiver` を `true` にする。
