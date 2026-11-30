# P2 実機キャプチャ 1 枚目（VRChat Desktop、鏡、VRChat のスクリーンショット）

- 入力: 開発者が撮った 1920×1080 の PNG 1 枚（2026-11-30 受領）。ワールドの第三者素材が写っているため原本は配布しない
  （`private-images/` に保存、SHA256 は `robust-summary.json` の `input_png_sha256`）。ここには card の部分だけを置く。
- 状態: **UNASSESSED**。クライアントの版・ワールド・アバタースケール・撮影方法の申告（human attestation）が未記入。
- 読み取り: 既存の `decode_card*.py` は card が小さすぎて読めない（1 セル 1.7〜3.8 画素、灰色のセルを拒否）。
  `decode_card_robust.py`（四隅を動かして多数決、きれいな画像に描き直して既存の復号器で分解）で 6 枚中 4 枚を読んだ。
  card 10 と card 2 は読めない（id は位置からの推定）。

| card | 結果 | 多数決の当てはめ数 | 主な値 |
|---|---|---|---|
| 10（頭上・左に写る） | 読めない | — | — |
| 11（頭上・中央、Head 50% + Neck 50%） | VLP2 | 10 | ‖normalOS‖ = 1.0000007、S1 world 10.00001 mm |
| 12（頭上・右に写る、Renderer ×100） | VLP2 | 27 | ‖normalOS‖ = 100.00008、‖tangentOS‖ = 100.00008、tangent.w = 1、S1 world 10.00001 mm |
| 0（胸・左に写る） | VLC1 | 575 | model 行列は P2 card と同じ |
| 1（胸・右に写る、VRC Constraint Proxy） | VLC1 | 2264 | model 行列は card 0 と同じ（Constraint は Head に追従） |
| 2（左下） | 読めない | — | — |

全 card 共通: mirror mode 2、camera mode 3、face mode 0 → status 2（「mode が競合」）。Stereo なし（eye 2）。
model 行列の列の長さはすべて 1、原点 (6.579, 1.645, 0.526)。描画位置 = `_VRChatMirrorCameraPos` = (7.998, 1.706, −1.244)
（鏡の向こうの、反射した視点）。`_VRChatScreenCameraPos` = (6.677, 1.706, 0.393)（本人の目）。`_VRChatPhotoCameraPos` = 0。

## 分かったこと

1. 画像は鏡像（card の青と黄の縦帯が左右逆、4 枚とも反転の向きでだけ復号できた）。目から鏡まで約 1.05 m（目と反射した目の距離 2.10 m）。
2. 見出しが紫なのは status 2 のため。VRChat のスクリーンショット（camera mode 3）で鏡を撮ると、mirror mode と camera mode が同時に 0 でなくなり、
   既存 S2 の方針では「競合」として視点依存の効果を止める。描画の破綻ではない。製品の方針として、この組み合わせをどう扱うかを決める必要がある。
3. P2: Renderer ×100 の card 12 で ‖normalOS‖ = 100.0001（アバタースケール 1 と仮定すると比 1.0000008）。VRChat のこの描画経路でも、
   法線・接線は正規化されずに届いた。S1（σ = ‖normalOS‖）の world 差分は 10.000 mm で期待どおり。
4. P1: model 行列の列の長さは 1。Renderer の ×100 は model 行列に入らない。ただしスケール 1 では H1 と H2 を区別できない（スケールを変えた撮影が必要）。
5. 記録用の card の checksum は、各語の最上位ビット（符号）の読み違いを偶数個なら見逃す。少数の当てはめで通った組には符号の誤りがあった
   （card 11 の別の組で 4 か所）。多数決の組だけを採った。

## まだ確かめていないこと

card 10（P2-2・P2-4 の本体）、アバタースケール 2・0.5（P2-1・P2-2）、頭だけの回転（P2-5）、黄色い立方体（P2-8、status 0 のときだけ動く）、
通常の画面キャプチャでの鏡（camera mode 0、status 0 の想定）、手持ちカメラ、VR。
