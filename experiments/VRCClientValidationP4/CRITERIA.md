# P4 実機診断の判定基準（凍結）

**凍結: 2026-12-04、P4 の撮影の前。** 撮影した後にこの表と [judge_captures_p4.py](judge_captures_p4.py) の数値を変えない。変える必要が出たら、
新しい版（P5）として作り直し、この版の結果はこの版の基準で報告する。

P4 は P3（[../VRCClientValidationP3/CRITERIA.md](../VRCClientValidationP3/CRITERIA.md)）の作り直し。card の符号（VLP3）・復号器・Shader は変えていない。
変えたのは、一人称の card（26）と、P1 の測り方と、撮影の組み方。理由は 2026-12-04 の試し撮り
（[../VRCClientValidationP3/results/2026-12-04-vrchat-desktop-trial/README.md](../VRCClientValidationP3/results/2026-12-04-vrchat-desktop-trial/README.md)）:

1. P3 の P1 は 1 枚の中の、頭の card と胸の card の Pitch の差を見ていた。頭の frame（高さ 1.67 m）と胸の frame（1.40 m）は高さが違うので、
   頭を傾けていなくても、胸からは鏡の Camera が約 9° 高く見える。試し撮りでは差 1.8° で、P3 の規則では「傾けたのに差がない」（FAIL）に見えるが、
   幾何から計算すると頭は約 7° 下に傾いていた。P4 は、同じ場所で撮った 2 枚（撮影 1: 水平に見る、撮影 2: 見下ろす）の間の
   **Pitch の変化の差** を見る。決まった幾何の差は引き算で消え、2 枚の間に目が数 cm 動くことによる誤差は 1° 未満
   （鏡の Camera までの約 2 m に対して数 cm）。
2. P3 の胸の card 25 は鏡の方を向いているので、一人称では裏側をほぼ真横（面から約 76°）から見ることになり、読めなかった。
   P4 は胸の前に、目の方を向いた小さい card 26 を足した。

**変更（2026-12-04、P4 の試し撮りの後。閾値と判定の規則は変えていない）**: 撮影 2 の見下ろし方の目安を「約 30°」から「約 10°（板の 6 枚がすべて読める範囲）」に
変えた。約 20° 傾けると、頭の card（20〜22）の下側が土台のアバターの診断用の card（z 0.23）の奥に入って読めなくなり、P1 が UNASSESSED になった
（[results/2026-12-04-vrchat-desktop-trial/README.md](results/2026-12-04-vrchat-desktop-trial/README.md)）。計算では約 15° までは手前にある。
撮影 3 の目安（約 70〜80° 見下ろす）も書き足した。

**変更（2026-12-04、撮影 4 の前。閾値は変えていない）**: 撮影 4 は「鏡を画面に入れる」から「Camera をアバターの正面に向け、card を直接撮る」に変え、
判定には直接写った card だけを使うようにした。写真の中の鏡に写った card は、鏡の向こうにある鏡用の Camera で描かれるので、
描画位置と `_VRChatPhotoCameraPos` の差が 0 にならず（約 2 m）、「差 ≤ 1 mm」の基準で必ず FAIL になる。設計の誤りで、撮る前に気づいた。

**P5（手持ち Camera の項目だけ。2026-12-04、最初の撮影 4 の後に凍結）**: 撮影 4（18:57 の写真）で、P4 の判定の誤りが 2 つ見つかった。
この版の判定 `view_handheld_camera` は変えずに残し、その写真の結果は P4 の基準のまま（UNASSESSED）報告する。

1. 「直接写った card」を、復号器の「鏡像か」（画像の左右）で選んでいた。VRChat が保存した写真は左右が反転していて（背景の文字も反転）、
   写真の Camera が直接描いた card（Shader の mirror mode 0、描画位置と写真の Camera の差 0 mm）も鏡像として読まれ、1 枚も使われなかった。
2. 「全 card が効果あり」としていたが、card 24 は Material Contacts の receiver がないと設計どおり効果なし（MC-1 と同じ理由）になる。
   1 を直しても、card 24 のために FAIL になっていた。

P5 の判定 `view_handheld_camera_p5`: 撮影 4 の card のうち、**Shader が鏡の pass でないと報告した card（mirror mode 0）**から card 24 を除いたものが、
すべて camera mode 1 か 2、効果あり、描画位置と `_VRChatPhotoCameraPos` の差 ≤ 1 mm → PASS。1 枚でも満たさなければ FAIL。該当する card がなければ UNASSESSED。
閾値は P4 と同じ。この規則は 18:57 の写真を見た後に書いたので、その写真に当てはめた結果は**事後の確認**で、判定にはしない。
P5 の判定には、この規則の凍結の後に撮る写真が要る（手順は撮影 4 と同じ）。

判定は 3 種類: **PASS**（基準を満たす証拠がある）、**FAIL**（反対の証拠がある）、**UNASSESSED**（証拠がない・足りない）。
証拠のない項目を PASS にしない。CRC が通らない card は使わない（復号器は CRC の通った card だけを返す）。

## 撮影と、そこから読む card

| 撮影 | 撮り方（[CAPTURE_PROCEDURE.md](CAPTURE_PROCEDURE.md)） | 使う card |
|---|---|---|
| 1 | Desktop、**Windows の画面キャプチャ**、鏡から約 0.6〜0.9 m、**鏡を水平に見る**、**アバタースケール ≠ 1**、効果あり | 鏡の中の 20〜25 |
| 2 | 1 の直後、同じ場所・スケールのまま、鏡の中で頭（灰色の箱）が傾くのが見えるまで少し（約 10°）見下ろす。板の 6 枚がすべて読めること | 鏡の中の 20 と 25 |
| 3 | 2 の直後、同じ場所のまま、ほぼ真下（約 70〜80°）まで見下ろして胸の前の card 26 を画面の中央に入れる（鏡は写らなくてよい） | 直接見える 26 |
| 4 | VRChat の手持ち Camera の写真。Camera をアバターの正面に向け、板の card を直接撮る（鏡は入れない） | 直接写った card |
| 5a・5b | VR で、SteamVR の両眼ミラー表示。5a は見下ろして card 26、5b は鏡（2 枚をまとめて判定する） | 直接見える card と鏡の中の card |

## 項目

| ID | 問い | 判定（数値は judge_captures_p4.py と同じ） |
|---|---|---|
| scale | 撮影 1 がスケール ≠ 1 で撮られたか | card 20 の world スケール（Shader の実測）が 1 から 5 % 以上離れていれば PASS。そうでなければ、スケールが要る項目（P2・H1/H2・MC-2）は UNASSESSED |
| P2 | skinning 後の法線・接線が正規化されずに届くか（鏡の pass） | 撮影 1 の card 20 の ‖n‖ / world スケール と card 22 の ‖n‖ / (100 × world スケール) がともに 1 ± 1 % → PASS。‖n‖ が 1 と 100（± 1 %）のまま → FAIL |
| P2（一人称） | 同じことが通常の pass でも成り立つか | 撮影 3 の card 26 の ‖n‖ / world スケール が 1 ± 1 % → PASS。world スケール ≠ 1 なのに ‖n‖ が 1 ± 1 % → FAIL。world スケールが 1 から 5 % 未満 → UNASSESSED |
| H1 / H2 | model 行列は TRS(rootBone, 1) か、lossy スケールを含むか | 撮影 1 の card 20・21 の列の長さがともに 1 ± 1 % → H1。card 20 が world スケール、card 21 が 2 × world スケール（± 1 %）→ H2。どちらでもなければ UNASSESSED |
| P1 | model 行列の回転は頭（rootBone）に付くか | 撮影 1 と 2 の鏡の中の card 20（頭）と card 25（胸）から R = (card 20 の Pitch の変化) − (card 25 の Pitch の変化)。R ≥ 5° → PASS。R ≤ −5° → FAIL。\|R\| ≤ 2° で、操作者が撮影 2 で鏡の中の頭が傾いたのを見たと証明 → FAIL。それ以外は UNASSESSED。前提: 2 枚の world スケールが ± 1 % で同じ、鏡の Camera と画面の Camera の距離が ± 25 % で同じ（歩いていない）。満たさなければ UNASSESSED |
| 視点（Desktop の鏡） | 鏡の pass で効果が止まらず、描画位置 = 鏡の Camera の位置か | 撮影 1 の card 20（鏡の中）: mirror mode 2、camera mode 0、効果あり（view_valid）、描画位置と `_VRChatMirrorCameraPos` の差 ≤ 1 mm |
| 視点（通常の pass・Head Chop） | 一人称（頭部が縮む）で破綻しないか | 撮影 3 の card 26（直接）: mirror 0、camera 0、効果あり、描画位置と `_VRChatScreenCameraPos` の差 ≤ 1 mm |
| 視点（手持ち Camera） | 撮影で効果が止まらないか | 撮影 4 の直接写った全 card: camera mode 1 か 2、効果あり、描画位置と `_VRChatPhotoCameraPos` の差 ≤ 1 mm（鏡に写った card は使わない） |
| 視点（手持ち Camera、P5） | 同じ | 撮影 4 の、Shader が mirror mode 0 と報告した card（card 24 を除く）: camera mode 1 か 2、効果あり、描画位置と `_VRChatPhotoCameraPos` の差 ≤ 1 mm（上の P5 の注。2026-12-04 18:57 の写真には事後の確認としてだけ当てはめる） |
| VR のステレオ | ステレオの配列が届くか | 撮影 5a・5b の直接の card: stereo = 1、両眼の距離 45〜80 mm |
| 視点（VR の鏡） | VR の鏡で中点を使えるか | 撮影 5a・5b の鏡の中の card: mirror mode 1、camera mode 0、描画位置（片眼）と `_VRChatMirrorCameraPos` の差 = 両眼の距離の半分 ± 5 mm |
| MC-1 | Material Contacts の行列が Shader に届くか | 操作者が receiver を付けたと証明し、撮影 1 の card 24 が CRC を通り、行列あり（status bit 1）と Material Contacts（bit 6）→ PASS。行列なし → FAIL。receiver の証明がない・card 24 が読めない → UNASSESSED |
| MC-2 | その行列はアバタースケールを含むか | card 24 の列の長さ = world スケール ± 1 % → 含む。1 ± 1 % → 含まない |
| MC-3 | 更新は同じフレームの姿勢に遅れないか | 静止画では決めない（UNASSESSED） |
| MC-4 | 他人のアバターでも更新されるか | 2 つ目のクライアントが要る（任意、UNASSESSED） |
| S1（目で読む） | S1 の変位が実際に描かれるか | 操作者の証明: マゼンタの球が白い輪の中心にある |
| 照準の輪（目で読む） | 選んだ視点が実際の Camera か | 操作者の証明: 3 つの輪が同心円に見える |
| 負対照のタイル | Shader の不具合や fallback が「偽の合格」を出していないか | 操作者の証明: 負対照のタイルがマゼンタ（シアンなら、その撮影の目視の項目はすべて無効） |
| proof の模様 | この Shader で描かれているか | 操作者の証明: シアンとマゼンタの市松模様が見える |

P1 の閾値の根拠: 下を向くと頭の frame は前に倒れ、鏡の Camera はその frame の中で上に動く（Pitch が増える）。胸の frame は倒れない。
2 枚の間に目が動く分（数 cm、鏡の Camera まで約 2 m）は両方の frame にほぼ同じだけ効き、R への影響は 1° 未満。
試し撮りの姿勢の揺れ（idle）を含めても 2° を超えないと見て、PASS を 5°、FAIL を 2° にした。

## 操作者の証明

[attestation-template.json](attestation-template.json) を、撮影の**前に**写して書き始め、撮影の直後に完成させる。
名前（または識別子）、日付、VRChat のクライアントの版、アバタースケールの設定、鏡からの距離、撮影 2 で鏡の中の頭が傾いて見えたか、
撮り方（各撮影）、目視の項目を書く。証明がない撮影の目視の項目は UNASSESSED にする。

## 記録の方針

撮影した画像は第三者の world の絵を含みうるので、リポジトリには入れない（git 管理外）。復号の結果（JSON）、画像の SHA-256、判定だけを記録する。
VRChat クライアントで確かめるまで、製品の資料に「VRChat 対応」と書かない。
