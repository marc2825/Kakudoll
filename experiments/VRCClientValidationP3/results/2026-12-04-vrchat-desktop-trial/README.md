# 2026-12-04 VRChat クライアントでの試し撮り（Desktop、P3 アバター）

**手順どおりの撮影ではない**（操作者の証明 attestation がない。撮影 2・3 はない）。撮影の手順を詰めるための試し撮りで、
P3 の基準（[CRITERIA.md](../../CRITERIA.md)）で判定した結果を、基準を変えずにそのまま記録する。

- アバター: `ClientDiagnosticP3`（Build & Test のみ。アップロードしていない）。リポジトリの commit 8c835e1 から作った
  （card 24 の Material Contacts の variant が外れる不具合を直した 00c2b1d より前）。
- クライアント: VRChat Desktop。Windows の画面キャプチャ（PNG）4 枚。
- 画像はリポジトリに入れない。記録するのは復号の結果（`trial*.decoded.json`）と画像の SHA-256（各 JSON の `sha256`）。
  この SHA-256 は作業のセッションに貼られた画像の写しのもので、操作者の手元の元ファイルとは異なりうる。
- 復号器: `card_p3.py`（00c2b1d 以降の `decode_all`）。CRC の通った card だけを数えている。

## 復号できた card

| 画像 | 状況（画像から） | world スケール | 復号できた card（すべて鏡の中） | 1 セルの px |
|---|---|---|---|---|
| trial1 | 鏡から遠い、スケール 1 | 1.000 | 20・21・22・23・24・25 | 2.6〜2.8 |
| trial2 | 同上 | 1.000 | 20・21・22・23・24・25 | 2.5〜3.1 |
| trial3 | 鏡に近づき、スケール約 1.2 | 1.2012 | 20・21・22・23・24・25 | 6.3〜7.0 |
| trial4 | trial3 からさらに見下ろす | 1.2012 | 25 | 7.1 |

## P3 の基準での判定（trial3 を撮影 1、trial4 を撮影 1b として）

[verdicts-p3-criteria.json](verdicts-p3-criteria.json)（`judge_captures_p3.py`、attestation なし）。

| 項目 | 判定 | 値 |
|---|---|---|
| scale | PASS | card 20 の world スケール 1.2012 |
| P2 | PASS | ‖n‖ / world スケール = 1.000（card 20）、‖n‖ / (100 × world スケール) = 1.0002（card 22。‖n‖ = 120.15） |
| H1 / H2 | PASS（**H1**） | card 20・21 の列の長さ 1.000・1.000（card 21 は rootBone が ×2 の親の下） |
| 視点（Desktop の鏡） | PASS | mirror mode 2、camera mode 0、効果あり、描画位置と鏡の Camera の差 0 mm |
| P1 | UNASSESSED | 証明（見下ろした角度）がない。下の注を参照 |
| 視点（通常の pass・Head Chop） | UNASSESSED | 胸の card 25 を直接読めなかった（trial4 では鏡の中だけ） |
| MC-1・MC-2 | UNASSESSED | card 24 は読めたが status 58（bit 6 の Material Contacts なし）。この build は不具合の修正前で、receiver もない |
| その他（手持ち Camera・VR・目視の項目） | UNASSESSED | 撮っていない・証明がない |

記録だけの値: card 23（Head 50 % + Neck 50 %）の world スケールは 1.198 で、他の card（1.2012）より 0.27 %（量子化の 1 段）小さい。判定には使わない。

## 分かった問題（P4 で直した）

1. **P3 の P1 は 1 枚の中の差を見るため、幾何の差が混ざる。** trial3 で card 20（頭）の Pitch は 9.3°、card 25（胸）は 11.1° で、差は 1.8°。
   P3 の規則では、操作者が 30° 見下ろしたと証明していれば FAIL になる値だが、頭を傾けていなくても、胸の frame（高さ 1.40 m）からは
   頭の frame（1.67 m）より鏡の Camera が高く見える。この撮影の幾何（スケール 1.2012、鏡の Camera と画面の Camera の距離 1.815 m、
   目の位置 (0, 1.73, 0.15)）では、傾けていないときの値は頭 2.1°・胸 11.2° になる。胸の実測 11.1° はこれと合い、頭の 9.3° は
   **頭が約 7° 下に傾いていた**ことを示す。P4 は、同じ場所で撮った 2 枚（水平に見る・見下ろす）の **Pitch の変化の差** を使う。
2. **胸の card 25 は一人称で読めない。** card 25 は鏡の方を向いているので、目の位置から見ると裏側をほぼ真横（面から約 76°）から見ることになる。
   P4 は胸に、目の方を向いた card 26 を足した（[../../../VRCClientValidationP4/README.md](../../../VRCClientValidationP4/README.md)）。
3. **判定のスクリプトが card 24 を読むと止まった**（`verdict()` の引数名 `status` が card 24 の status の値と重なった）。引数名を変え、
   その場合の試験を足した（`test_card_p3.py` の `test_judge_with_card_24_decoded`）。数値の基準は変えていない。
