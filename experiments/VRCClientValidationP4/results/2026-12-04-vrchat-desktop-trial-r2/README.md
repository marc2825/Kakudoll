# 2026-12-04 VRChat クライアントでの P4 の撮り直し（Desktop、4 枚）

1 回目の試し撮り（[../2026-12-04-vrchat-desktop-trial/README.md](../2026-12-04-vrchat-desktop-trial/README.md)）の後、撮影 2・3 の目安を直した手順で撮り直した。
P4 の基準（[CRITERIA.md](../../CRITERIA.md)）で判定し、基準は変えていない。
操作者の証明（[attestation.json](attestation.json)）は、ファイルと VRChat のログから機械で読める部分だけを
[fill_attestation_p4.py](../../fill_attestation_p4.py) で埋めたもの（日時・SHA-256・画像の大きさ・クライアントの版・Desktop・Build & Test のアバター）と、
操作者の申告（スケール 1.2、識別子 owner、手順からのずれ）。**目視の項目と「撮影 2 で鏡の中の頭が傾いて見えたか」は空のまま**で、目視の項目は UNASSESSED。

- アバター: Build & Test のみ（アップロードしていない）。card 24 が Material Contacts の variant（status の bit 6）なので P4 の build。
- クライアント: VRChat 2026.4.2p1-1954-15415d008d-Release（Unity 6000.0.67f1-DWR、Steam、standalonewindows、Direct3D 11.0）、Desktop
  （ログの XR Device が None、起動の引数 `--no-vr`）。Windows の画面キャプチャ（PNG、1920 × 1041）4 枚。アバタースケール 1.2（操作者の申告。Shader の実測は 1.2045）。
- アバターはログで `local:sdk_VLatClientDiagnosticP4`（Build & Test。18:29:52 に読み込み）。
- world は第三者のもの。画像はリポジトリに入れない。記録するのは復号の結果（`trial*.decoded.json`）と画像の SHA-256（各 JSON の `sha256`）。
  この SHA-256 は操作者の手元の元ファイルのものと一致する（元ファイルから計算し直して確かめた）。
- 番号は撮った順（ファイル名の時刻 18:31:55・18:32:06・18:32:16・18:32:24）。同じ場所（鏡の Camera と画面の Camera の距離 1.882〜1.899 m）。
- 撮影 1 = trial1（水平）、撮影 2 = trial2（少し見下ろす）、撮影 3 = trial4（ほぼ真下）。trial3（その間、card 25 だけ）は判定に使わない。

## 復号できた card

| 画像 | 状況 | 復号できた card | 1 セルの px |
|---|---|---|---|
| trial1 | 鏡を水平に見る | 鏡の中の 20〜25 | 6.2〜6.4 |
| trial2 | 少し見下ろす | 鏡の中の 20・21・23・24・25 | 6.0〜6.7 |
| trial3 | さらに見下ろす | 鏡の中の 25 | 6.8 |
| trial4 | ほぼ真下（一人称） | **直接の 26** | 7.9 |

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
| 手持ち Camera・VR | UNASSESSED | 撮っていない（VR は後日） |
| 目視の項目 | UNASSESSED | 証明の目視の項目が空 |

`attestation_complete` は false（ヘッダーは埋まっているが、目視の項目に答えがない）。

記録だけの値（判定には使わない）:

- card 23（Head 50 % + Neck 50 %）の world スケールは trial2 で 1.2012（比 0.997）。R = 9.10° から予想する cos(R / 2) = 0.997 と合う。
- card 26 から見た目の位置（胸の frame）: Yaw −0.18°、Pitch 46.0°。目が頭の骨だけを中心に回るなら 53〜60° になるはずで、見下ろすときは首も曲がり、
  目が前に出ていると考えられる（Editor の一人称の再現は頭の骨だけを中心に回している）。
- 画像から読める見え方（操作者の証明ではない）: 見出しの S1 のタイルはシアン、負対照のタイルはマゼンタ、proof の市松模様あり（鏡の card・card 26 とも）。
  長い腕のマゼンタの球は白い輪の中に見える。
