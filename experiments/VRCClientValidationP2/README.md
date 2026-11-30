# P2 実機診断オーバーレイ（VLP2 card）

現状: **VRChat クライアントでの P2 項目はすべて NOT RUN**。Unity Editor での事前確認（preflight）だけを行った
（[結果](results/2026-11-26-unity2022.3.22f1-preflight/summary.md)。card 10 の ‖normalOS‖ はスケール 1・2 で 1・2、card 12 は 100・200、
S1 の world 差分は 10・20 mm。AssetBundle で Player 用シェーダーのコンパイルも確認）。
操作手順は [VRC_CLIENT_SESSION_GUIDE.md](../../docs/experiments/VRC_CLIENT_SESSION_GUIDE.md)。

凍結済みの [VRCClientValidation](../VRCClientValidation/README.md)（V1〜V10 用の診断アバター）を**無変更で**土台にし、
同じ隔離プロジェクトに別の Prefab `ClientDiagnosticP2.prefab` を追加する。元の `ClientDiagnostic.prefab` はそのまま残る。

## 何を測るか

Unity（[E2](../../docs/experiments/KEYFORM_GPU_MIN.md)）では、Skinning 後の法線・接線が位置と同じ線形変換で、正規化されずに
頂点シェーダーへ届いた（P2）。S1 はこれを使って実行時のスケールを `‖normalOS‖` から取る。VRChat クライアントでも同じかを、
頭上に並ぶ 3 枚の card で確かめる。

| card | 付き方 | 期待値（P2 が成り立つ場合） |
|---|---|---|
| 10 | Head に 100% | `‖normalOS‖` = アバタースケール。S1 の world 差分 = 10 mm × アバタースケール |
| 11 | Head 50% + Neck 50% | 頭だけを回すと `‖normalOS‖` が少し小さくなる（記録のみ） |
| 12 | Head に 100%、Renderer の Scale が 100 | `‖normalOS‖` = 100 × アバタースケール（FBX の ×100 と同じ状況） |
| 13（マーカー） | 頭頂の黄色い立方体 | 右側（正の Yaw）から見ると最大 20 mm × アバタースケール上がる（S1 の見た目の確認） |

`‖normalOS‖` が常に 1 なら、VRChat では法線が正規化されている（P2 不成立）。その場合 S1 は別の経路でスケールを取る必要がある。

## card の語（VLP2、56 語、配置は v1 と同じ 34×64 セル）

| 語 | 内容 |
|---|---|
| 0–1 | magic `VLP2`、version 1 |
| 2–4 | card id、Stereo 配列の有無、眼 index（2 = Stereo でない） |
| 5–7 | VRChat の Mirror / Camera / Face Mirror mode |
| 8–12 | status、context、weight、yaw、pitch（既存 S2 の View Context。校正は単位行列） |
| 13–15 | 選ばれた評価位置（world） |
| 16–18 | S2 差分（world）。四隅で同じ値になる語だけを入れる（三角形ごとに provoking vertex が違い得るため、頂点ごとの値は入れない） |
| 19–22 | normalOS xyz、‖normalOS‖ |
| 23–27 | tangentOS xyz、tangent.w、‖tangentOS.xyz‖ |
| 28–33 | S1 差分（object、world） |
| 34–36 | S2 差分（object） |
| 37–48 | model 行列の原点・X・Y・Z 列 |
| 49–54 | 左眼・右眼の位置 |
| 55 | checksum（v1 と同じ FNV） |

card は 1 枚の大きな三角形の一部として描く（はみ出した部分はシェーダーで捨てる）ので、全画素が同じ頂点の値を使う。
また、全 float 語の ±0 を整数演算で 0 にそろえる。Unity の事前確認で、カメラが真正面にあるとき card 11 の yaw と評価位置 x が
ちょうど 0 になり、表示側とチェックサム側で +0 と −0 に分かれて復号できなかったため（最初は三角形ごとの provoking vertex の違いを
疑って 1 枚の三角形にしたが、それでは直らず、原因は符号付きゼロだった）。凍結済みの v1 card にはこの正規化がないので、
実機で値がちょうど 0 になる条件では復号できない可能性がある。

見出し行は `Y` yaw、`P` pitch、`W` **‖normalOS‖**（v1 の W は weight なので注意）、`S` status、右端が card id。

## ファイル

| ファイル | 内容 |
|---|---|
| `prepare_client_p2_project.py` | 凍結済み `prepare_client_project.py` を呼んだ後、P2 のシェーダーと Editor コードを足す |
| `Overlay/ClientP2Card.cginc`、`.shader` | VLP2 card とマーカー。凍結済みの `ViewContextCore/Live.cginc` を include する |
| `Overlay/Editor/ClientP2Setup.cs` | 土台アバターの生成 → P2 Prefab の保存 → card 画像（スケール 1・2）→ AssetBundle で Player 用シェーダーのコンパイル確認 |
| `collect_preflight.py` | 事前確認の出力を選別し、復号・要約・SHA256SUMS を書く（`scripts/check_client_p2_preflight.py` が再検査） |
| `decode_card_p2.py` | PNG の復号。画像処理は凍結済み `decode_card.py` を再利用。`--avatar-scale` で期待値との比を付ける（判定は UNASSESSED） |
| `client-p2-results-template.json` | 実機結果の記録用（全項目 NOT RUN） |
| `test_p2_tools.py` | 復号器の正対照・負対照 |
| `decode_card_robust.py` | 小さく写った card（1 セル 1.7 画素〜）用の補助。画面全体の PNG から card を探し、四隅・閾値を動かして checksum の通る読み方の多数決を採り、きれいな画像に描き直して既存の復号器で分解する。凍結済みの復号器は変えない |
| `test_robust_decoder.py` | 補助ツールの正対照（事前確認の card を縮小・反転）・負対照と、checksum が符号ビットの誤りを偶数個なら見逃すことの記録 |

```powershell
python .\experiments\VRCClientValidationP2\prepare_client_p2_project.py --sdk-project <SDK 3.10.5 の VCC プロジェクト> --output C:\Temp\VLat-P2-new
& 'C:\Program Files\Unity 2022.3.22f1\Editor\Unity.exe' -batchmode -force-d3d11 -projectPath C:\Temp\VLat-P2-new `
  -executeMethod VLat.HeadFrameExperiment.ClientP2Setup.RunBatch -logFile C:\Temp\VLat-P2-new\p2-preflight.log
python .\experiments\VRCClientValidationP2\decode_card_p2.py C:\Temp\VLat-P2-new\results-client-p2-preflight\p2card10-scale2.png `
  --source UnityEditorPreflight --avatar-scale 2 --output card10-scale2.json
```

SDK 取得元は `Packages` の `com.vrchat.base` と `com.vrchat.avatars`（3.10.5）と manifest だけを読む。元の Assets・設定・アカウント情報はコピーしない。
アカウント操作、Build & Test、Upload は人が行う（自動化していない）。
