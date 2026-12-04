# P3 実機診断の判定基準（凍結）

**凍結: 2026-12-02、撮影の前。** 撮影した後にこの表と [judge_captures_p3.py](judge_captures_p3.py) の数値を変えない。変える必要が出たら、
新しい版（P4）として作り直し、この版の結果はこの版の基準で報告する。

**変更（2026-12-04、手順どおりの撮影はまだない）**: 撮影 1 に「1b」を足した。既定の視野（縦 60°）では、約 30° 見下ろすと胸の card 25 が画面の下の外に出て
（目の位置から約 55° 下・横に 0.42 m）、約 50° 見下ろすと鏡の中の頭の card が画面の上の外に出るため、1 枚では両方を撮れない。
数値の基準は変えていない。「視点（通常の pass・Head Chop）」の card 25 を読む撮影を 1 から 1b に移しただけ。

**変更（2026-12-04、試し撮りの後）**: judge_captures_p3.py が、card 24 を読んだときに止まる不具合（引数名の重なり）を直した。数値と判定の規則は変えていない。
試し撮りで P1 の測り方の弱点が分かったので、P1 を変えた版は P4（[../VRCClientValidationP4/CRITERIA.md](../VRCClientValidationP4/CRITERIA.md)）として作り直した。

判定は 3 種類: **PASS**（基準を満たす証拠がある）、**FAIL**（反対の証拠がある）、**UNASSESSED**（証拠がない・足りない）。
証拠のない項目を PASS にしない。CRC が通らない card は使わない（復号器は CRC の通った card だけを返す）。

## 撮影と、そこから読む card

| 撮影 | 撮り方（[CAPTURE_PROCEDURE.md](CAPTURE_PROCEDURE.md)） | 使う card |
|---|---|---|
| 1 | Desktop、**Windows の画面キャプチャ**、鏡から約 0.6 m、約 30° 見下ろす、**アバタースケール ≠ 1**、効果あり | 鏡の中の 20〜25 |
| 1b | 1 と同じ場所・スケールのまま、約 50° 見下ろす（胸の card 25 が直接見える） | 直接見える 25 |
| 2 | VRChat の手持ち Camera の写真、鏡を画面に入れる | 写っているすべて |
| 3 | SteamVR の両眼ミラー表示を、鏡の前で | 直接見える card と鏡の中の card |

## 項目

| ID | 問い | 判定（数値は judge_captures_p3.py と同じ） |
|---|---|---|
| scale | 撮影 1 がスケール ≠ 1 で撮られたか | card 20 の world スケール（Shader の実測）が 1 から 5 % 以上離れていれば PASS。そうでなければ、スケールが要る項目（P2・H1/H2・MC-2）は UNASSESSED |
| P2 | skinning 後の法線・接線が正規化されずに届くか | card 20 の ‖n‖ / world スケール と card 22 の ‖n‖ / (100 × world スケール) がともに 1 ± 1 % → PASS。‖n‖ が 1 と 100（± 1 %）のまま → FAIL |
| H1 / H2 | model 行列は TRS(rootBone, 1) か、lossy スケールを含むか | card 20・21 の列の長さがともに 1 ± 1 % → H1。card 20 が world スケール、card 21 が 2 × world スケール（± 1 %）→ H2。どちらでもなければ UNASSESSED |
| P1 | model 行列の回転は頭（rootBone）に付くか | 操作者が約 30° 見下ろしたことを証明し、card 20（頭）と card 25（胸）の Pitch の差が 10° 以上 → PASS。2° 以下（見下ろしが 20° 以上なのに）→ FAIL |
| 視点（Desktop の鏡） | 鏡の pass で効果が止まらず、描画位置 = 鏡の Camera の位置か | card 20（鏡の中）: mirror mode 2、camera mode 0、効果あり（view_valid）、描画位置と `_VRChatMirrorCameraPos` の差 ≤ 1 mm |
| 視点（通常の pass・Head Chop） | 一人称（頭部が縮む）で破綻しないか | 撮影 1b の card 25（直接。1b になければ撮影 1 の直接の card 25）: mirror 0、camera 0、効果あり、描画位置と `_VRChatScreenCameraPos` の差 ≤ 1 mm |
| 視点（手持ち Camera） | 撮影で効果が止まらないか | 撮影 2 の全 card: camera mode 1 か 2、効果あり、描画位置と `_VRChatPhotoCameraPos` の差 ≤ 1 mm |
| VR のステレオ | ステレオの配列が届くか | 撮影 3 の直接の card: stereo = 1、両眼の距離 45〜80 mm |
| 視点（VR の鏡） | VR の鏡で中点を使えるか | 撮影 3 の鏡の中の card: mirror mode 1、camera mode 0、描画位置（片眼）と `_VRChatMirrorCameraPos` の差 = 両眼の距離の半分 ± 5 mm |
| MC-1 | Material Contacts の行列が Shader に届くか | 操作者が receiver を付けたと証明し、card 24 が CRC を通り、行列あり（status bit 1）と Material Contacts（bit 6）→ PASS。行列なし → FAIL。receiver の証明がない・card 24 が読めない → UNASSESSED |
| MC-2 | その行列はアバタースケールを含むか | card 24 の列の長さ = world スケール ± 1 % → 含む。1 ± 1 % → 含まない |
| MC-3 | 更新は同じフレームの姿勢に遅れないか | 静止画では決めない（UNASSESSED）。任意の動画で、頭を速く振りながら card 24 と card 20 の Yaw の差を読む |
| MC-4 | 他人のアバターでも更新されるか | 2 つ目のクライアントが要る（任意、UNASSESSED） |
| S1（目で読む） | S1 の変位が実際に描かれるか | 操作者の証明: マゼンタの球が白い輪の中心にある（輪の内側の半径 2.2 cm。スケールの 1 % の誤りで 10 mm ずれる） |
| 照準の輪（目で読む） | 選んだ視点が実際の Camera か | 操作者の証明: 3 つの輪が同心円に見える |
| 負対照のタイル | Shader の不具合や fallback が「偽の合格」を出していないか | 操作者の証明: 負対照のタイルがマゼンタ（シアンなら、その撮影の目視の項目はすべて無効） |
| proof の模様 | この Shader で描かれているか（fallback の Shader ではないか） | 操作者の証明: シアンとマゼンタの市松模様が見える |

## 操作者の証明

[attestation-template.json](attestation-template.json) を、撮影の**前に**写して書き始め、撮影の直後に完成させる。
名前（または識別子）、日付、VRChat のクライアントの版、Desktop / VR、アバタースケールの設定、鏡からの距離、見下ろした角度、撮り方（1・1b・2・3 のそれぞれ）、
目視の項目を書く。証明がない撮影の目視の項目は UNASSESSED にする（2026-11-30 の UNASSESSED を繰り返さないため）。

## 記録の方針

撮影した画像は第三者の world の絵を含みうるので、リポジトリには入れない（git 管理外）。復号の結果（JSON）、画像の SHA-256、判定だけを記録する。
VRChat クライアントで確かめるまで、製品の資料に「VRChat 対応」と書かない。
