# E0 — Skinning 合成の数理検証（NumPy）

Keyform の差分を Skinning の**後**に加えるとき、Skinning の**前**に加えた結果（参照解）をどこまで再現できるかを、
Unity を使わずに float64 で調べる独立実験。外部の調査報告（非公開の参考資料）の提案 S1・S2・S3 と、比較対象
（そのまま加算、剛性マスク、正規直交 TBN 補正、rest 姿勢で焼いた post-skinning 補正、類似変換近似、本実験で
追加した S2-A）を同じ参照解と比べる。

- 事前登録（仮説と閾値）: [PREREGISTRATION.md](PREREGISTRATION.md)。測定前にコミットした。
- 結果: [results/2026-11-26-numpy1.26.4/](results/2026-11-26-numpy1.26.4/summary.md)（CSV、SVG、summary.json、SHA256SUMS）
- 解釈・導出・反例: [docs/experiments/SKINNING_METHOD_COMPARISON.md](../../docs/experiments/SKINNING_METHOD_COMPARISON.md)

## ファイル

| ファイル | 内容 |
|---|---|
| `skinning_math.py` | 参照実装。Unity の bindpose 規約、Transform.rotation の合成、model 行列の 2 仮説（H1/H2）、Skinning 後の法線・接線の 4 仮説（P2）、各方式、SVD による最悪値、S2 の 2 Bone 解析式 |
| `scenes.py` | 合成リグ（軸ずれ Head、子 Proxy、Head に静的な子 Bone、髪 Bone、FBX 風のスケール 100）とメッシュ（頭部楕円体 4,096 頂点） |
| `e0_run.py` | 全 suite を実行し、結果フォルダを新規に作る（既存フォルダは上書きを拒否） |
| `svgplot.py` | 依存なしの SVG 図（静的な研究用図。数値は隣の CSV） |
| `test_skinning_math.py` | 単体テスト（正対照・負対照・ループによる独立 LBS・上界） |

## 再現

```bash
python3 -m pip install numpy            # 1.26.4 で記録
python3 -m unittest discover -s experiments/SkinningMath -p 'test_*.py'
python3 experiments/SkinningMath/e0_run.py --output experiments/SkinningMath/results/<新しいフォルダ>
python3 scripts/check_skinning_math_results.py experiments/SkinningMath/results/<新しいフォルダ>
```

seed は既定で 20261126（`--seed` で変更可）。同じ seed・同じ NumPy なら CSV と SVG はバイト単位で同じになる
（2 回の実行で確認。summary.json は経過時間が変わる）。保存済みの結果は `scripts/run_license_free_checks.py` が SHA256SUMS で照合し、
`check_skinning_math_results.py` が CSV から判定を再計算して summary.json と一致するかを見る。

## 境界

- Unity の実際の挙動（model 行列、Skinning 後の法線・接線）はここでは仮説として並べるだけ。実測は
  [docs/experiments/KEYFORM_GPU_MIN.md](../../docs/experiments/KEYFORM_GPU_MIN.md)（E2）。
- float32 はシェーダーの演算だけを模擬している（Skinning 自体は float64）。GPU の丸めは Unity 実験で測る。
- 実アバターのデータは使っていない。
