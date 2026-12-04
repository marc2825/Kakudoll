# P3 実機診断（VLP3 card）

**P4（[../VRCClientValidationP4/README.md](../VRCClientValidationP4/README.md)）で作り直した。次の撮影は P4 で行う。**
2026-12-04 に、このアバターで VRChat Desktop の試し撮りをした（手順どおりの撮影ではない。[記録](results/2026-12-04-vrchat-desktop-trial/README.md)）。
鏡の pass で P2・H1・鏡の視点が PASS、P1・一人称は UNASSESSED。P1 の測り方と、一人称で card 25 が読めないことが P3 の弱点と分かった。

状態（2026-12-02）: **VRChat クライアントでの項目はすべて未実施**。作ったのは、診断アバター（Unity Editor の preflight まで）、
card の符号化と復号器、合成画像での復号器の受け入れ試験、判定基準（[CRITERIA.md](CRITERIA.md)、凍結）、撮影の手順（[CAPTURE_PROCEDURE.md](CAPTURE_PROCEDURE.md)、撮影 3 回・4 枚（撮影 1 は 30° と 50° の 2 枚）・約 1 時間）。
Material Contacts の card（MC-1〜MC-4）は、VRChat SDK 3.10.6 以上の分離プロジェクトが要るため **未実施**（card 24 の Material だけ作った。receiver は付けていない）。

凍結済みの [VRCClientValidation](../VRCClientValidation/README.md)（土台の診断アバター）と [VRCClientValidationP2](../VRCClientValidationP2/README.md)（VLP2 card）は
**変えない**。P3 は同じ土台に別の Prefab `ClientDiagnosticP3.prefab` を作る（P2 の card は入れない）。

## P2 から変えたこと（理由）

| P2 の弱点（2026-11-30 の撮影） | P3 |
|---|---|
| 1 セル 1.7〜3.8 px で、凍結済みの復号器（約 8 px 必要）では読めなかった | 10 mm のセル（0.38 × 0.28 m の格子）。復号器は 2.5 px / セル以上で 99 % 以上（下の結果） |
| 語ごとの FNV checksum は、符号ビットの偶数個の誤りを必ず見逃す（Hamming 距離 2） | **CRC-32**（ランダムな誤りの見逃し 2⁻³²）。3 重化（1 つはビット順を反転、1 つは白黒を反転）を軟判定の多数決で合わせてから確かめる |
| 生の IEEE-754 で 1,792 ビット | 必要な値を量子化して 240 ビット（列の長さ・‖n‖・world スケールなどは対数で 0.27 % 刻み、角度は 0.088°） |
| アバタースケールが操作者の申告 | **world スケールを Shader で測る**（skinning 後の辺の長さ / 静止時の長さ。geometry stage で三角形ごとに 1 回） |
| 「S1 の world 差分」は計算値で、変位の実測ではない | **長い腕の marker**: 1 m の差分を S1 で動かした球が、Mesh であらかじめ 1 m ずらした輪の中心に来るか（目で読める） |
| H1 と H2 を区別できない（スケール 1、×100 が bindpose にある） | **H1 / H2 の card**（rootBone を静的な ×2 の親の下に置く） |
| 視点の選び方の確認がない | **照準の輪**（頭部 → 選んだ視点の線上に 3 つ。その視点から見ると同心円） |
| 合否の表示がない | 鏡・Camera の mode の大きな数字、S1 の合否タイル、**必ずマゼンタになる負対照のタイル**、1 Hz の点滅、この Shader でしか出ない proof の模様 |

## card（VLP3）

- 格子 38 × 28（データ 34 × 24 = 816 セル = 272 ビット × 3）。四隅の 2 × 2 が赤・緑・青・黄（向き・鏡像・色の基準）、外周は黒、その内側がタイミングの輪。
  上に 6 行の見出し（数字とタイル。復号には使わない。四隅の色を使わない）。
- 240 ビットの内容と量子化は [card_p3.py](card_p3.py) の `FIELDS`（Shader の [ClientP3Card.cginc](Overlay/ClientP3Card.cginc) が同じ規則で書く）。
- card の一覧（すべて頭部の Proxy が rootBone。25 だけ胸）:

| id | 付き方 | 何を読むか |
|---|---|---|
| 20 | Head 100% | P2（‖n‖ = world スケール）、鏡の pass の視点、P1（25 との Pitch の差） |
| 21 | Head 100%、rootBone が静的な ×2 の親の下 | H1（列の長さ 1）か H2（2 × スケール）か |
| 22 | Head 100%、Renderer の Scale 100 | P2（‖n‖ = 100 × world スケール） |
| 23 | Head 50% + Neck 50% | blend の頂点（記録） |
| 24 | Head 100%、Material Contacts の行列（`KD_P3_MC`） | MC-1・MC-2（receiver を付けたときだけ） |
| 25 | 胸 100%、rootBone が胸 | 一人称の通常の pass（Head Chop 中）、P1 の基準 |

## ファイル

| ファイル | 内容 |
|---|---|
| `card_p3.py` | 仕様（`FIELDS`・量子化・CRC・配置）、合成画像、復号器（射影変換の当てはめ → タイミングの輪での位置合わせ → セルの標本化 → 3×3 の等化 → 多数決 → CRC）。NumPy だけ |
| `sweep_decoder.py` | 復号器の受け入れ試験（合成画像 2,100 枚と、10⁵ 回のビット単位の試行。CRC を外した負対照） |
| `test_card_p3.py` | 単体試験（golden vector を含む） |
| `prepare_client_p3_project.py` | 凍結済みの土台を準備した後、P3 の Shader と Editor コードを足す |
| `Overlay/ClientP3Card.shader`、`.cginc` | VLP3 card、長い腕の marker、照準の輪 |
| `Overlay/Editor/ClientP3Setup.cs` | P3 Prefab の生成と Editor の preflight（card の画像、golden vector、Player 用の AssetBundle） |
| `collect_preflight_p3.py` | preflight の画像を復号して期待値と比べ、summary.json と SHA256SUMS を書く |
| `decode_card_p3.py` | 撮影した PNG の全 card を復号する（CRC が通ったものだけ） |
| `judge_captures_p3.py` | 撮影（1・1b・2・3）の復号結果と操作者の証明から、[CRITERIA.md](CRITERIA.md) の判定を出す |
| `attestation-template.json` | 操作者の証明の雛形（撮影の前に書き始める） |

## 結果

| 試験 | 判定 | 値 | 基準（測定の前に固定） |
|---|---|---|---|
| 復号器（合成、1 回目） | **FAIL** | 2.5 px / セルで 200 / 300（ぼかし σ = 1.0 px の条件がすべて失敗。正しい位置を与えても失敗し、原因は隣のセルとの混ざり） | ≥ 99 % |
| 復号器（合成、2 回目: 3×3 の等化を追加） | **PASS** | 2.5〜8 px / セルですべて 300 / 300（2.0 px で 298、1.5 px で 185）。誤った値の受理 0 | ≥ 99 %、誤受理 0 |
| 誤受理（10⁵ 回、重いランダムな誤り） | **PASS** | CRC あり: 受理 0。CRC なし（負対照）: 100,000 回すべて誤った値を受理 | 0 / 負対照で検出 |
| Unity Editor の preflight 1 回目（2022.3.22f1、SDK 3.10.5） | card は **PASS**、目視で不具合 | card 24 / 24 枚 PASS。golden vector が Python の仕様とビット単位で一致。スケール 1・2 で列の長さ 1（H1）、‖n‖ = スケール（card 22 は 100 倍）、world スケール、S1 の比 1、Yaw・Pitch 0.05° 以内。全体の画像で、長い腕の marker の白い輪がない（geometry stage が輪にも照準の輪の配置を当てていた）。直して、marker の自動の確認を足した | [collect_preflight_p3.py](collect_preflight_p3.py) の許容 |
| 2 回目 | **FAIL** | card 24 / 24 PASS、marker 0 / 4（球と照準の輪が描かれない。Unity が skinning 後の、Shader で動かす前の頂点で Renderer をカリングしていた。VRChat でも同じことが起きうる） | 同上 |
| 3 回目（Renderer の bounds を固定） | **PASS** | 28 / 28（card 24、marker 4: 長い腕の球は輪の中心から 0.0 px（スケール 1・2）、照準の輪は頭部の投影から 0.23・0.83 px） | 同上（球は輪の半径の 10 % 以内、照準の輪は 2 px 以内） |
| Player 用の Shader のコンパイル（AssetBundle） | **PASS** | | |
| VRChat クライアント（2026-12-04 の試し撮り、Desktop、証明なし） | 一部 | scale・P2・H1 / H2（H1）・鏡の視点が PASS。P1・通常の pass・MC・Camera・VR・目視は UNASSESSED（[記録](results/2026-12-04-vrchat-desktop-trial/README.md)） | [CRITERIA.md](CRITERIA.md) |
| VRChat クライアント（手順どおりの撮影） | **未実施**（P4 で行う） | | [CRITERIA.md](CRITERIA.md) |
| Material Contacts（SDK 3.10.6 以上） | **未実施** | | |

結果のフォルダ: [results/](results/)（合成の試験は JSON、preflight は画像・summary.json・SHA256SUMS）。
