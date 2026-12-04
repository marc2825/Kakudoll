# 2026-12-04 VRChat クライアントでの P4 の試し撮り（Desktop、4 枚）

**操作者の証明（attestation）がまだない**ので、完全な撮影ではない。撮影 3（card 26）は撮れていない（下）。
P4 の基準（[CRITERIA.md](../../CRITERIA.md)）で判定した結果を、基準を変えずにそのまま記録する。

- アバター: Build & Test のみ（アップロードしていない）。card 24 が Material Contacts の variant で描かれている（status の bit 6）ので、
  card 24 の不具合を直した後の build（P4 の Setup）であることが確かめられる。
- クライアント: VRChat Desktop。Windows の画面キャプチャ（PNG）4 枚。アバタースケール 1.2（操作者の申告。Shader の実測は 1.2012）。
- 画像はリポジトリに入れない。記録するのは復号の結果（`trial*.decoded.json`）と画像の SHA-256（各 JSON の `sha256`）。
  この SHA-256 は操作者の手元の元ファイルのものと一致する（元ファイルから計算し直して確かめた）。
- 番号は撮った順（ファイル名の時刻 18:20:30・18:20:58・18:21:05・18:21:24）。4 枚とも同じ場所（鏡の Camera と画面の Camera の距離 1.848〜1.873 m）。

## 復号できた card（すべて鏡の中。1 セル 6.2〜6.9 px）

| 画像 | 状況（画像から） | 復号できた card | card 20（頭の frame）の Pitch | card 25（胸）の Pitch |
|---|---|---|---|---|
| trial1 | 鏡を水平に見る | 20〜25 | 0.81° | 10.48° |
| trial2 | 少し見下ろす | 20〜25 | 9.08° | 10.18° |
| trial3 | 鏡の中の頭が画面の上の端に来るまで見下ろす | 23・25 だけ | （card 23: 20.81°） | 9.03° |
| trial4 | さらに見下ろす | 25 だけ | — | 7.45° |

## P4 の基準での判定

trial1 を撮影 1、trial4 を撮影 3 とした。撮影 2 は、手順どおりなら trial3 だが、card 20 が読めないので P1 は UNASSESSED になる
（[verdicts-p4-capture2-is-trial3.json](verdicts-p4-capture2-is-trial3.json)）。同じ場所・同じスケールで、その間に撮った trial2 を撮影 2 とすると
P1 は PASS（[verdicts-p4-capture2-is-trial2.json](verdicts-p4-capture2-is-trial2.json)）。どちらの組も記録する。

| 項目 | 判定 | 値 |
|---|---|---|
| scale | PASS | card 20 の world スケール 1.2012 |
| P2 | PASS | ‖n‖ / world スケール = 1.000（card 20）、0.998（card 22、‖n‖ = 119.83） |
| H1 / H2 | PASS（**H1**） | card 20・21 の列の長さ 1.000・1.000 |
| 視点（Desktop の鏡） | PASS | mirror mode 2、camera mode 0、効果あり、描画位置と鏡の Camera の差 0 mm |
| P1（撮影 2 = trial2） | **PASS** | R = (9.08 − 0.81) − (10.18 − 10.48) = **8.57°**（≥ 5°）。鏡の Camera までの距離の差 0.9 % |
| P1（撮影 2 = trial3） | UNASSESSED | card 20 が読めない。記録だけ: card 23 は rootBone が同じ頭の Proxy なので、frame は card 20 と同じ（trial1・2 で Yaw・Pitch が card 20 と一致）。card 23 では R = (20.81 − 0.81) − (9.03 − 10.48) = 21.45° |
| 視点（通常の pass・Head Chop） | UNASSESSED | trial4 に card 26 がない（下） |
| MC-1・MC-2 | UNASSESSED | card 24 は status 116 = Material Contacts の variant（bit 6）、行列なし（bit 1 なし、列の長さ 0）、効果なし。receiver を付けていないので、設計どおりの「行列なし」 |
| その他（Camera・VR・目視） | UNASSESSED | 撮っていない・証明がない |

記録だけの値（判定には使わない）: card 23（Head 50 % + Neck 50 %）の world スケールは、頭が傾くほど小さくなった
（trial1 1.2012、trial2 1.1948、trial3 1.1788。比 1.000・0.995・0.981）。2 つの回転を半分ずつ混ぜる skinning では、混ぜた三角形が
cos(角度の差 / 2) に縮む。R から予想すると 0.997・0.983 で、Shader の行列（P1）と頂点（skinning）の 2 つの独立な量が同じ傾きを示す。

## 分かったこと

1. **頭は見下ろした角度とほぼ同じだけ傾く。** trial3 の R ≈ 21° に対して、目の位置の移動（胸の card の Pitch と、鏡の Camera までの距離の
   変化 −2.5 cm）は、目が頭の骨を中心に約 21° 回ったときの値（予想 −2.8 cm）と合う。
2. **撮影 2 で見下ろしすぎると、頭の card が読めなくなる。** 約 20° 傾けると、頭の card（20〜22）の下側が後ろに約 15 cm 動き、土台のアバターの
   診断用の card（z 0.23 の壁）の奥に入る。計算では約 15° までは壁の手前にある。撮影 2 の目安を「約 30°」から「約 10°（板の 6 枚がすべて読める範囲）」に
   変えた（閾値と判定の規則は変えていない。[CRITERIA.md](../../CRITERIA.md) の変更の注）。
3. **trial4 は撮影 3 になっていない。** 胸の card の Pitch の変化（目が下がった量）から、見下ろした角度は約 40°。card 26 は目のほぼ真下にあり、
   約 70〜80° まで見下ろさないと画面に入らない。画面の右下に一部だけ見える card は、card 25 を裏から見たもの（鏡像の並び）。
