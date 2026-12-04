# 2026-12-04 VRChat クライアントでの P4 の撮り直し（Desktop、画面 4 枚と手持ち Camera の写真 3 枚）

1 回目の試し撮り（[../2026-12-04-vrchat-desktop-trial/README.md](../2026-12-04-vrchat-desktop-trial/README.md)）の後、撮影 2・3 の目安を直した手順で撮り直した。
P4 の基準（[CRITERIA.md](../../CRITERIA.md)）で判定し、基準は変えていない。同じ VRChat のセッションで、手持ち Camera の写真（撮影 4）も撮った。
操作者の証明（[attestation.json](attestation.json)）:

- ファイルと VRChat のログから [fill_attestation_p4.py](../../fill_attestation_p4.py) で埋めた部分: 日時・SHA-256・画像の大きさ・クライアントの版・Desktop・Build & Test のアバター。
- 操作者の申告: スケール 1.2、識別子 owner、手順からのずれ。
- 操作者の答え（**撮影 1〜3 の約 30 分後に記憶で**。手順は撮影の直後）: 撮影 2 で鏡の中の頭が傾いて見えた、長い腕の球が輪の中心にあった、
  照準の輪が同心円だった、点滅が見えた、市松模様が見えた。
- タイルの色（S1・負対照）: 操作者は覚えていなかったので、画像から測った値を、操作者の了承を得て使った。
  [measure_tiles_p4.py](../../measure_tiles_p4.py) が、撮影 1〜4 で復号できた 18 枚の card のすべてで、見出しの S1 のタイル（25 点）をシアン、
  負対照のタイル（25 点）をマゼンタと読んだ（[tiles.json](tiles.json)）。

- アバター: Build & Test のみ（アップロードしていない）。card 24 が Material Contacts の variant（status の bit 6）なので P4 の build。
- クライアント: VRChat 2026.4.2p1-1954-15415d008d-Release（Unity 6000.0.67f1-DWR、Steam、standalonewindows、Direct3D 11.0）、Desktop
  （ログの XR Device が None、起動の引数 `--no-vr`）。Windows の画面キャプチャ（PNG、1920 × 1041）4 枚。アバタースケール 1.2（操作者の申告。Shader の実測は 1.2045）。
- アバターはログで `local:sdk_VLatClientDiagnosticP4`（Build & Test。18:29:52 に読み込み）。
- world は第三者のもの。画像はリポジトリに入れない。記録するのは復号の結果（`trial*.decoded.json`）と画像の SHA-256（各 JSON の `sha256`）。
  この SHA-256 は操作者の手元の元ファイルのものと一致する（元ファイルから計算し直して確かめた）。
- 番号は撮った順（ファイル名の時刻 18:31:55・18:32:06・18:32:16・18:32:24）。同じ場所（鏡の Camera と画面の Camera の距離 1.882〜1.899 m）。
- 撮影 1 = trial1（水平）、撮影 2 = trial2（少し見下ろす）、撮影 3 = trial4（ほぼ真下）。trial3（その間、card 25 だけ）は判定に使わない。
- VRChat の手持ち Camera の写真（PNG、1920 × 1080）3 枚: photo1（18:55:44）・photo2（18:56:19）は鏡を撮ったもの（前の手順）、
  **photo3（18:57:33）がアバターを直接撮った撮影 4**。ログは同じセッション（Desktop）。

## 復号できた card

| 画像 | 状況 | 復号できた card | 1 セルの px |
|---|---|---|---|
| trial1 | 鏡を水平に見る | 鏡の中の 20〜25 | 6.2〜6.4 |
| trial2 | 少し見下ろす | 鏡の中の 20・21・23・24・25 | 6.0〜6.7 |
| trial3 | さらに見下ろす | 鏡の中の 25 | 6.8 |
| trial4 | ほぼ真下（一人称） | **直接の 26** | 7.9 |
| photo1 | 手持ち Camera で鏡を撮る | 鏡の中の 20〜22 | 10.7〜10.8 |
| photo2 | 同上 | 鏡の中の 20〜25 | 9.7〜10.6 |
| photo3 | 手持ち Camera でアバターを直接撮る（撮影 4） | 直接の 20〜25（**画像は鏡像として読まれた**、下） | 8.8〜9.4 |

## P4 の基準での判定（[verdicts-p4.json](verdicts-p4.json)）

| 項目 | 判定 | 値 |
|---|---|---|
| scale | PASS | card 20 の world スケール 1.2045 |
| P2（鏡の pass） | PASS | ‖n‖ / world スケール = 1.000（card 20）、1.0002（card 22、‖n‖ = 120.47） |
| H1 / H2 | PASS（**H1**） | card 20・21 の列の長さ 1.000・1.000 |
| P1 | **PASS** | R = (10.00 − 0.68) − (11.14 − 10.92) = **9.10°**（≥ 5°）。同じスケール、鏡の Camera までの距離の差 0.9 % |
| 視点（Desktop の鏡） | PASS | mirror mode 2、camera mode 0、効果あり、描画位置と鏡の Camera の差 0 mm |
| 視点（通常の pass・Head Chop） | **PASS** | card 26（直接、鏡像でない）: mirror mode 0、camera mode 0、効果あり、描画位置と画面の Camera の差 0 mm。status 42（行列あり・効果あり・画面の Camera の位置あり、鏡の Camera の位置なし）。直接読めた頭の card 0 枚 |
| P2（一人称） | **PASS** | card 26: ‖n‖ / world スケール = 1.000（1.204 / 1.2045） |
| MC-1・MC-2 | UNASSESSED | card 24: Material Contacts の variant、行列なし（receiver を付けていない。設計どおり） |
| 視点（手持ち Camera、P4 の基準） | UNASSESSED | photo3 の 6 枚とも、復号器が鏡像と読んだので「直接写った card」が 0 枚（下） |
| 視点（手持ち Camera、P5 の基準） | **事後の確認のみ**（判定にしない） | card 20〜23・25: mirror mode 0、camera mode 2、効果あり、描画位置と写真の Camera の差 0 mm。規則は photo3 を見た後に書いた |
| VR | UNASSESSED | 撮っていない（後日） |
| S1（長い腕）・照準の輪・proof の模様 | PASS | 操作者の答え（記憶による） |
| 負対照のタイル | PASS | マゼンタ（画像から測った値。操作者が了承） |

`attestation_complete` は true（目視の項目は記憶による答えと画像から測った値。手順からのずれとして証明に書いた）。

`verdicts-p4.json` の `view_handheld_camera_p5` は PASS と出るが、上のとおり事後の確認で、判定ではない。

## 古い記録の行（V1〜V10）との対応（[client-results.json](client-results.json)、2026-12-04）

所有者の依頼で、P4 の結果を 2026-10-17 の手順の行 V1〜V10（[README](../../../VRCClientValidation/README.md) の「V1〜V10 の操作と必要な証拠」）に結びつけた。
様式は `client-results-template.json`。2026-10-17 の記録（すべて NOT RUN）は変えていない。
P4 の判定は撮影の前に凍結したものだが、**V の下位条件への割り当ては撮影の後に書いた**。また P4 は診断用の card の Shader で、製品の Shader ではない。

古い手順では、下位条件がすべて実測されたときだけ PASS、一部だけなら INCONCLUSIVE（部分結果は notes に書く）。この規則で、結びつけた 5 行はすべて INCONCLUSIVE になる。
全体は NO-GO（[check_client_evidence.py](../../../VRCClientValidation/check_client_evidence.py) で整合性 PASS: INCONCLUSIVE 5、NOT RUN 5）。

| 行 | 状態 | 実測できた下位条件 | 実測していない下位条件 | 証拠 |
|---|---|---|---|---|
| V1（Desktop の通常描画） | INCONCLUSIVE | —（部分結果: card 26 の通常 pass で効果あり、描画位置 = 画面の Camera、‖n‖ / world スケール = 1.000） | 左右の符号、頭の回転、Proxy（K-070 で該当なし）、OFF | trial4 |
| V2（Desktop の鏡） | INCONCLUSIVE | 鏡の位置（mirror mode 2、描画位置と鏡の Camera の差 1.6 µm）、通常との違い（画面の Camera から 1.88〜1.90 m） | 非対称の印の左右 | trial1・trial2 |
| V5（撮影 Camera） | INCONCLUSIVE | —（P5 の規則で PASS だが、規則は photo3 を見た後に書いたので数えない） | Desktop の手持ち Camera、VR の手持ち Camera、スクリーンショット、通常との独立 | photo3 |
| V7（Head Chop） | INCONCLUSIVE | 一人称（card 26）、鏡の対照（同じ場所の鏡で頭の card を復号）、Keep Head OFF（通常の Head Chop の状態） | Keep Head ON（P4 に切り替えがない）、Proxy（該当なし）、OFF | trial4・trial1・trial2 |
| V10（頭・体の回転とスケール） | INCONCLUSIVE | 頭の回転（P1: 頭の card の frame が胸より 9.10° 多く回った） | 体の回転、スケールの変更（1.2045 の 1 つだけ）、Proxy（該当なし） | trial1・trial2 |
| V3・V4・V6・V8・V9 | NOT RUN | — | VR、Face Mirror、2 人の観測、配列のない経路は撮っていない | — |

どの行も、証拠に `verdicts-p4.json` と `attestation.json` を含む（SHA-256 付き）。
Proxy の下位条件は、K-070（rootBone を頭部にする静的経路、Proxy なし）では該当しない。この行を PASS にするには、手順を改める必要がある。

## 撮影 4（手持ち Camera）で分かったこと

1. **VRChat が保存した写真は左右が反転していた。** photo3 の card は、Shader の報告では写真の Camera が直接描いたもの（mirror mode 0、camera mode 2、
   描画位置と `_VRChatPhotoCameraPos` の差 0 mm）なのに、画像では 6 枚とも鏡像に読めた。背景の world の文字も反転している。
   P4 の判定は「鏡に写った card を除く」を画像の左右で行っていたので、1 枚も使えず UNASSESSED になった。
2. **card 24 は写真でも効果なし**（Material Contacts の receiver がないため。設計どおり）。P4 の「全 card が効果あり」は、1 を直しても card 24 で FAIL になっていた。
3. 1 と 2 を直した規則を P5 として凍結した（[CRITERIA.md](../../CRITERIA.md) の P5 の注）。P5 の判定には、凍結の後に撮る写真がもう 1 枚要る。
4. 鏡を撮った写真（photo1・photo2）では、鏡の中の card が mirror mode 2、camera mode 2、描画位置と鏡の Camera の差 0 mm、写真の Camera との差 1.31 m・1.46 m。
   写真のための鏡の pass は、鏡の Camera の位置で描かれる。撮影の前に直した点（鏡の中の card は写真の Camera の位置と一致しない）のとおりだった。

記録だけの値（判定には使わない）:

- card 23（Head 50 % + Neck 50 %）の world スケールは trial2 で 1.2012（比 0.997）。R = 9.10° から予想する cos(R / 2) = 0.997 と合う。
- card 26 から見た目の位置（胸の frame）: Yaw −0.18°、Pitch 46.0°。目が頭の骨だけを中心に回るなら 53〜60° になるはずで、見下ろすときは首も曲がり、
  目が前に出ていると考えられる（Editor の一人称の再現は頭の骨だけを中心に回している）。
- 画像から読める見え方（操作者の証明ではない）: 見出しの S1 のタイルはシアン、負対照のタイルはマゼンタ、proof の市松模様あり（鏡の card・card 26 とも）。
  長い腕のマゼンタの球は白い輪の中に見える。
