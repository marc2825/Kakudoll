# P4 実機診断（P3 の作り直し: 一人称の card 26 と、変化で測る P1）

状態（2026-12-04）: VRChat Desktop で撮り直した 4 枚で、**Desktop の項目（鏡と一人称）と目視の項目がすべて PASS**。目視は操作者の記憶による答えと、
画像から測ったタイルの色（負対照はマゼンタ。操作者が了承）（[記録](results/2026-12-04-vrchat-desktop-trial-r2/README.md)）。
**手持ち Camera** は P4 の基準で UNASSESSED: VRChat の写真が左右反転していて、P4 の判定（画像の左右で鏡を除く）が直接の card を 1 枚も使えなかった。
直した規則を P5 として凍結し（[CRITERIA.md](CRITERIA.md)）、その写真では事後の確認（効果あり、写真の Camera の位置）だけ。P5 の判定には写真がもう 1 枚要る。
**Material Contacts は未実施。VR（撮影 5a・5b）は後日**。
以下は作成時（同日）の状態:作ったのは、診断アバター（Unity Editor の preflight まで）、
判定基準（[CRITERIA.md](CRITERIA.md)、凍結）、撮影の手順（[CAPTURE_PROCEDURE.md](CAPTURE_PROCEDURE.md)、撮影 5 回・6 枚・約 1 時間）、判定のスクリプトと試験。
Material Contacts の card（MC-1〜MC-4）は、VRChat SDK 3.10.6 以上の分離プロジェクトが要るため **未実施**（card 24 の Material だけ作った。receiver は付けていない）。

card の符号（VLP3）・復号器・Shader は P3（[../VRCClientValidationP3/README.md](../VRCClientValidationP3/README.md)）のものを**変えずに**使う。
凍結済みの土台（[../VRCClientValidation](../VRCClientValidation/README.md)）も変えない。P4 は同じ土台に別の Prefab `ClientDiagnosticP4.prefab` を作る。

## P3 から変えたこと（理由）

2026-12-04 に P3 のアバターで試し撮りをした（Desktop、4 枚、[記録](../VRCClientValidationP3/results/2026-12-04-vrchat-desktop-trial/README.md)）。
鏡の pass では P2（‖n‖ = world スケール）・H1・鏡の視点が P3 の基準で PASS だったが、P3 の組み方の弱点が 3 つ見つかった。

| P3 の弱点（試し撮りで分かったこと） | P4 |
|---|---|
| P1 を 1 枚の中の、頭の card と胸の card の Pitch の差で見ていた。2 つの frame は高さが違う（頭 1.67 m・胸 1.40 m）ので、頭を傾けなくても胸からは鏡の Camera が約 9° 高く見える。試し撮りの差 1.8° は、計算すると「頭が約 7° 傾いていた」ことになり、P3 の規則（傾けたのに差 ≤ 2° なら FAIL）は誤った FAIL を出しうる | 同じ場所で撮った 2 枚（撮影 1: 水平、撮影 2: 見下ろす）の **Pitch の変化の差** R を見る。決まった幾何の差は消え、目が動く分の誤差は 1° 未満。R ≥ 5° で PASS |
| 胸の card 25 は鏡の方を向いているので、一人称では裏をほぼ真横（面から約 76°）から見ることになり、読めなかった（通常の pass・Head Chop が UNASSESSED のまま） | 胸に、目の方を向いた **card 26** を足した（下の表）。一人称の画面で 1 セル 6〜10 px |
| 判定のスクリプトが card 24 を読むと止まった（`verdict()` の引数名と card 24 の値の名前 `status` が重なった） | P3・P4 とも直し、その場合の試験を足した（数値の基準は変えていない） |

### card 26 の置き場所

- 胸（Chest 100 %、rootBone も胸）に付け、ほぼ水平に上を向ける。向きは、まっすぐ立った目の位置 (0, 1.73, 0.15) と、約 75° 見下ろしたときの目
  （頭の骨を中心に回ると約 (0, 1.54, 0.10)）の間の点 (0, 1.65, 0.12) に向ける。大きさは P3 の card の 0.35 倍（セル 3.5 mm、約 13 × 12 cm）。
- 中心は (0, 1.20, 0.155)。胸の箱（前の面が z 0.08）と、土台のアバターの診断用の card 2 枚（z 0.23、高さ 0.93〜1.45 m の「壁」）の間の 15 cm に入れた。
  **1 回目の preflight では z 0.25 に置いていて、この壁に半分隠れて読めなかった**（下の結果）。壁の手前にあるので鏡からは見えず、板の card を隠さない。
- 見下ろす角度が 70〜80° のとき、目が頭の骨を中心に回る場合も回らない場合も、card 26 が画面に全部入る（縦 60° と 75° の視野で確かめた。
  [test_client_p4.py](test_client_p4.py) が Setup のコードから位置を読んで確かめる）。85° まで見下ろすと、目が胸の箱の上の端に届き、箱に隠れうる。

### card の一覧

| id | 付き方 | 何を読むか |
|---|---|---|
| 20 | Head 100% | P2、鏡の pass の視点、P1（撮影 1 と 2 の Pitch の変化） |
| 21 | Head 100%、rootBone が静的な ×2 の親の下 | H1（列の長さ 1）か H2（2 × スケール）か |
| 22 | Head 100%、Renderer の Scale 100 | P2（‖n‖ = 100 × world スケール） |
| 23 | Head 50% + Neck 50% | blend の頂点（記録） |
| 24 | Head 100%、Material Contacts の行列（`KD_P3_MC`） | MC-1・MC-2（receiver を付けたときだけ） |
| 25 | 胸 100%、rootBone が胸、鏡の方を向く | P1 の基準（撮影 1 と 2 の Pitch の変化） |
| 26 | 胸 100%、rootBone が胸、目の方を向く（0.35 倍） | 一人称の通常の pass（Head Chop 中）、P2（一人称） |

## ファイル

| ファイル | 内容 |
|---|---|
| `Overlay/Editor/ClientP4Setup.cs` | P4 Prefab の生成と Editor の preflight（card の画像、golden vector、一人称の再現、Player 用の AssetBundle）。P3 の `ClientP3Setup.cs` に card 26 と一人称の再現を足したもの |
| `prepare_client_p4_project.py` | 凍結済みの土台を準備した後、P3 の Shader（変更なし）と P4 の Editor コードを足す |
| `collect_preflight_p4.py` | preflight の画像を復号して期待値と比べ、summary.json と SHA256SUMS を書く（P3 の確認に、鏡像でないこと・一人称の再現を足した） |
| `judge_captures_p4.py` | 撮影（1・2・3・4・5a・5b）の復号結果と操作者の証明から、[CRITERIA.md](CRITERIA.md) の判定を出す |
| `test_client_p4.py` | card 26 の配置（Setup のコードから数値を読む）、判定、preflight の確認の試験 |
| `attestation-template.json` | 操作者の証明の雛形 |
| `fill_attestation_p4.py` | 証明の機械で読める部分（日時・SHA-256・クライアントの版・Desktop か VR か・Build & Test のアバター）を、ファイル名と VRChat のログから埋める。表示名・ID・world の名前・PNG の文字情報は読まない |
| `measure_tiles_p4.py` | 見出しの S1 のタイルと負対照のタイルの色を、画像の画素から測る（復号した card ごとに 25 点ずつ） |
| `use_sdk_for_material_contacts.py` | 別の隔離プロジェクトの SDK パッケージだけを 3.10.6 以上に置き換える（Material Contacts 用。未実施） |

撮影した PNG の復号には P3 の [decode_card_p3.py](../VRCClientValidationP3/decode_card_p3.py) を使う。

### 一人称の再現（preflight）

Editor では VRChat の Head Chop を再現できないので、頭の骨を 1e-4 倍に縮め（VRChat は一人称の画面で頭を縮める）、アバターの全 Renderer を出したまま、
目の位置を頭の骨を中心に 70°・75°・80° 見下ろした位置に置いて、1920 × 1080・縦 60° で描く（スケール 2 でも 75° を 1 枚）。
card 26 がちょうど 1 回、鏡像でなく読め、値（列の長さ・‖n‖・world スケール・胸の frame から見た Yaw・Pitch）が期待どおりで、頭の card（20〜24）が
読めないことを確かめる。VRChat の一人称の画面そのものではない（目の動き方・Head Chop の縮め方は VRChat の実装で決まる）。

## 結果

| 試験 | 判定 | 値 | 基準（測定の前に固定） |
|---|---|---|---|
| 単体試験（`test_client_p4.py`） | **PASS** | 19 件（タイルの色の測定、P5 の手持ち Camera の規則、証明の自動入力が名前・ID を写さないこと、撮影 4 で鏡に写った card を使わないこと、SDK の差し替えを含む） | |
| Unity Editor の preflight 1 回目（2022.3.22f1、SDK 3.10.5） | **FAIL** | 32 / 36。card 28 枚・marker 4 枚は PASS。一人称の再現 4 枚で card 26 が読めない: z 0.25 に置いた card 26 が、土台のアバターの診断用の card（z 0.23 の壁）に半分隠れた。card 26 を壁の手前に移し、壁と交わらないことを単体試験に足した | [collect_preflight_p4.py](collect_preflight_p4.py) の許容 |
| 2 回目 | **FAIL** | 35 / 36。一人称の再現はスケール 1 の 3 枚が PASS（1 セル 8.3〜9.2 px、鏡像でない）。スケール 2 の 1 枚で ‖n‖・world スケールが 1.0（期待 2.0）: preflight 全体が Editor の 1 フレームの中で動き、Unity は Renderer を有効にし直したときだけ skinning をやり直すため、スケール 1 の skinning のまま描かれた（Editor の preflight だけの問題）。描く前に Renderer を有効にし直すようにした | 同上 |
| 3 回目 | 自動の確認は **PASS**、全体の画像に不具合 | 36 / 36（一人称の再現 4 枚とも card 26 が鏡像でなく読め、1 セル 8.3〜9.2 px、値も期待どおり）。ただし確認していない全体の画像（`p4-avatar-preview.png`）が、最後の一人称の再現（スケール 2、頭を縮めた状態）の skinning のまま描かれていた（体が大きく、頭の箱がない）。描く前に、有効な skinned Renderer をすべて有効にし直すようにした（画像を描くたびに） | 同上 |
| 4 回目 | **PASS** | 36 / 36。card 28 枚（card 26 を含め、すべて鏡像でない。golden vector は Python の仕様とビット単位で一致。スケール 1・2 で列の長さ 1（H1）、‖n‖ = スケール（card 22 は 100 倍）、world スケール、S1 の比 1、Yaw・Pitch 0.2° 以内）。一人称の再現 4 枚: card 26 だけが鏡像でなく読め（1 セル 8.3・8.7・9.2 px（70°・75°・80°）、スケール 2 でも 8.7 px）、値も胸の frame から見た期待どおり、頭の card は読めない。marker 4 枚（長い腕の球は輪の中心から 0.0 px、照準の輪は 0.23・0.83 px）。全体の画像も P3 と同じ見え方（card 26 は板と土台の card の陰で見えない） | 同上 |
| Player 用の Shader のコンパイル（AssetBundle） | **PASS** | | |
| VRChat クライアント（2026-12-04 の試し撮り、Desktop 4 枚、証明なし） | 一部 | scale・P2・H1（H1）・鏡の視点が PASS。P1 は撮影 2 を trial2 とすると PASS（R = 8.57°）、手順どおりの trial3 では card 20 が読めず UNASSESSED（同じ頭の frame の card 23 では R = 21.45°）。一人称（card 26）は撮れていない（約 40° しか見下ろしていない）。card 24 は MC の variant で「行列なし」（receiver なし、設計どおり）。[記録](results/2026-12-04-vrchat-desktop-trial/README.md) | [CRITERIA.md](CRITERIA.md) |
| VRChat クライアント（2026-12-04 の撮り直し、Desktop 4 枚、証明なし） | Desktop の項目はすべて PASS | scale・P2・H1（H1）・**P1（R = 9.10°）**・鏡の視点・**通常の pass・Head Chop（card 26、1 セル 7.9 px）**・P2（一人称）が PASS。MC は receiver なしで UNASSESSED（設計どおり）。[記録](results/2026-12-04-vrchat-desktop-trial-r2/README.md) | [CRITERIA.md](CRITERIA.md) |
| VRChat クライアント（同じセッションの手持ち Camera の写真、目視の答え） | 一部 | 手持ち Camera: P4 の基準で UNASSESSED（写真が左右反転し、直接の card が 0 枚と数えられた）。P5 の基準は事後の確認のみ（card 20〜23・25 が camera mode 2、効果あり、写真の Camera との差 0 mm）。目視: S1・照準の輪・proof が PASS（記憶による）、負対照が PASS（画像から測ったマゼンタ）。[記録](results/2026-12-04-vrchat-desktop-trial-r2/README.md) | [CRITERIA.md](CRITERIA.md) |
| 古い記録の行 V1〜V10 への対応（2026-12-04、撮影の後に割り当て） | 全体は NO-GO | V1・V2・V5・V7・V10 は INCONCLUSIVE（古い手順の下位条件の一部だけを測った。V5 は事後の確認のみで数えない）、V3・V4・V6・V8・V9 は NOT RUN。[client-results.json](results/2026-12-04-vrchat-desktop-trial-r2/client-results.json)、対応表は[記録](results/2026-12-04-vrchat-desktop-trial-r2/README.md) | [../VRCClientValidation/README.md](../VRCClientValidation/README.md) |
| VRChat クライアント（手持ち Camera、P5 の基準で新しい写真） | **未実施** | | [CRITERIA.md](CRITERIA.md) の P5 |
| VRChat クライアント（VR、撮影 5a・5b） | **未実施**（後日） | | [CRITERIA.md](CRITERIA.md) |
| Material Contacts（SDK 3.10.6 以上） | **未実施** | | |

結果のフォルダ: [results/](results/)（preflight は画像・summary.json・SHA256SUMS）。
