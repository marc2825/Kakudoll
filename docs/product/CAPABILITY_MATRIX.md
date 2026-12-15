# Capability Matrix（機能 × 環境）

2026-12-13、`feature/vrchat-static-runtime`（`52c6eeb` に今回の修正を加えた状態）。VRChat の列はこのブランチの PC 向け静的経路（K-070・071）を示す。
`main`（`994db6f`）では VRChat 向けに Kakudoll を外すため、同列の効果は含まれない。[差分と要確認箇所](REVIEW_2026-12-13.md)

`feature/unity-auto-adjust`（2026-12-16）の [自動調整](AUTO_ADJUST.md) は Editor 専用の Experimental 機能です。手動編集もそのまま使えます。保存した位置差分の再生は下表の形状と同じです。UE5 / MMD の別ブランチの検証範囲は [ROADMAP](ROADMAP.md#4-他プラットフォームへの展開) を参照してください。

状態の意味（「実装した」と「確かめた」を分ける）

| 状態 | 意味 |
|---|---|
| **Supported** | 実装し、自動試験か記録した測定で確かめた |
| **Partial** | 実装し確かめたが、対象や効き方に制限がある（制限は備考） |
| **Experimental** | 実装したが、確かめた範囲が狭い。仕様が変わることがある |
| **Unsupported** | 実装していない、または原理的にできないと判断した（ビルド報告・Editor で「未対応」と出す） |
| **Not Verified** | 実装はあるが、その環境では試していない |

環境の列:

- **Editor**: Kakudoll Editor（編集・3 ビューの Preview・保存・Undo）。
- **CPU Runtime**: 一般 Unity の `KakudollViewDependentPlayer`（BlendShape・MaterialPropertyBlock・Material の差し替え）。
- **GPU Runtime**: 一般 Unity の Compiler の生成物と参照 Shader（`Kakudoll/View-Dependent Toon`）・`KakudollGpuRenderer`（C# が毎フレーム頭部の行列を渡す）。
- **lilToon**: lilToon の Material のアバター（CPU は元の lilToon のまま、GPU は lilToon の拡張版 `Kakudoll/lilToon`）。lilToon 2.3.4。
- **VRChat**: VRChat の PC のアバター（実行時の C# なし、静的経路。K-070、2026-12-04）。**VRChat クライアントでの製品の確認は一つもない**（P4 は診断用の Shader）。
- **NDMF**: NDMF 1.15.1 の Generic platform でのビルド。VRChat platform の PC 向け静的経路の試験範囲は下の補足を参照。

| 機能 | Editor | CPU Runtime | GPU Runtime | lilToon | VRChat | NDMF |
|---|---|---|---|---|---|---|
| 形状（Yaw の Keyform） | Supported | Supported | Partial（非剛体は近似・一部除外） | Partial（GPU は同じ制限） | Not Verified（静的経路で実装） | Supported（GPU・CPU） |
| 形状（Pitch の格子） | Supported | Supported | Partial（非剛体は近似・一部除外） | Partial（GPU は同じ制限） | Not Verified（静的経路で実装） | Supported |
| 法線差分（Keyform） | Supported（形に合わせる・球状・消去・表示） | Supported（接線を直交化） | Partial（形状と同じ頂点の分類） | Partial（GPU は同じ制限） | Not Verified（静的経路で実装） | Supported |
| v0.5 の視点の枠と形状の直線補間 | Partial（読込・プレビュー、専用 UI なし） | Supported | Supported（形状の制限は上記と同じ） | Partial（GPU は Yaw の直線補間を確認） | Not Verified（枠は回転のみ） | Supported（保存値を確認） |
| v0.5 の外観の直線補間 | Partial（専用 UI なし） | Supported | Supported（LUT の標本間は近似） | Partial（GPU は未検証） | Not Verified | Not Verified（GPU の専用試験なし） |
| 可視性（Renderer・slot） | Supported | Supported | Supported | Supported | Not Verified（静的経路で実装） | Supported |
| 透明度 | Supported | Partial（半透明で効く。Cutout は近似、不透明は変わらない） | Partial（半透明で効く。不透明はディザ） | Partial（半透明の lilToon だけ） | Not Verified（静的経路で実装） | Supported |
| 色・数値・ベクトル（プロパティ名） | Supported | Supported | Partial（決まったプロパティだけ） | Partial（CPU は全部、GPU は主色・影色・発光色・陰影・輪郭線） | Not Verified（静的経路で実装） | Supported |
| 輪郭線（表示・幅・色、semantic） | Supported | Supported（プロファイルのある Shader） | Supported（参照 Shader） | Supported | Not Verified（静的経路で実装） | Supported |
| 陰影（影色・境界・ぼかし・光の向き、semantic） | Supported | Supported（プロファイルのある Shader） | Supported（参照 Shader） | Supported | Not Verified（静的経路で実装） | Supported |
| テクスチャ（切り替え） | Supported | Supported | Supported（主・影・発光） | Partial（GPU は主テクスチャだけ） | Not Verified（静的経路で実装） | Supported |
| テクスチャ（crossfade） | Supported | Partial（切り替えで近似） | Supported（差し替え 3 枚まで） | Partial（GPU は主テクスチャだけ） | Not Verified（静的経路で実装） | Supported |
| Render Queue | Supported | Supported（per-camera mode では Camera ごと） | Unsupported（視点ごとに変えられない） | Partial（CPU だけ） | Unsupported | Partial（CPU の指定だけ） |
| 深度オフセット | Supported | Partial（Kakudoll の Shader だけ） | Supported | Supported（GPU の拡張版） | Not Verified（静的経路で実装） | Supported |
| 同じフレームの複数 Camera | — | Partial（外観だけ per-camera。形状は 1 フレーム 1 回） | Supported | Supported（GPU） | Not Verified | — |
| MToon（VRM）の semantic | — | Not Verified（プロパティ名は公開仕様から。試験なし） | — | — | — | — |
| v0.1 形式（Layer） | Supported（Layer 編集） | Supported（`VlatApplier`） | Unsupported | Not Verified | Unsupported | Unsupported |

## 補足

- 「VRChat」の列の Not Verified: VRChat（PC）向けの静的経路（rootBone を頭部の子の `Kakudoll Head Frame` にし、実行時の C# を使わない。[設計 §8](GPU_RUNTIME_DESIGN.md)）で、
  GPU Runtime と同じ Shader・生成物を焼く。一般 Unity の試験で確かめたが、製品のビルドを VRChat クライアントで確かめていない（[確認の手順](../experiments/VRCHAT_STATIC_ROUTE_CHECK.md)、未実施）。
  対象は Bone を持つ SkinnedMeshRenderer だけ（MeshRenderer は外観を変えず報告）。効き方の制限は GPU Runtime の列と同じ。Android・iOS 向けのビルドでは Kakudoll を外す（元の見た目）。
  VRChat での動作は [ROADMAP](ROADMAP.md) の「VRChat Runtime」。
- GPU の頭部剛体は頭部と静的な子だけに重みを持つ頂点。一般 Unity は頭部行列、静的経路は法線長または接線長（S1）で差分を運ぶ。
  非剛体は法線・接線の局所枠（S2）、頭部の枠による近似、除外の順で判定する（K-065）。[合成の髪・首の試験](../experiments/GPU_NONRIGID.md)を参照。
  PhysBone・Constraint の自動判定は静的経路だけ。Animator で動く Bone は自動判定できない。実際の PhysBone での精度は未確認。
- v0.5 の [仕様と制限](TRACK_SEMANTICS.md) は §9。[レビュー §1・2](REVIEW_2026-12-13.md)に、保存前後の版、GPU の `yaw-pitch-linear` の角度別の誤差、視点の枠の試験を記載。静的経路では原点を頭部に固定し、移動量があればビルド報告に記載する。
- lilToon の「Supported」は lilToon 2.3.4・Built-in RP・Unity 2022.3.62f3 で確かめた範囲（[LILTOON_INTEGRATION.md](LILTOON_INTEGRATION.md)）。
  合成の試験体では効果なしの描画が元の lilToon と完全一致。商用アバター 2 体では、重なった層（髪と顔など）の境で点状の差が残る（平均 0.06/255、最大 39/255。
  [REAL_AVATAR_V04.md](../experiments/REAL_AVATAR_V04.md)）。lilToon 1.x・他の 2.x・URP/HDRP・lilToon のシェーダー設定の最適化は Not Verified。
- 輪郭線・陰影の semantic は Shader プロファイル（Kakudoll Toon・lilToon 2.x・MToon 1.0・MToon 0.x・Standard）で解決する。プロパティ名に Outline を含むだけの Shader は
  対象にしない（プロファイルのない Shader は「未対応」と報告）。MToon は公開仕様のプロパティ名で実装したが試験していない（Not Verified）。
- NDMF の「Supported」は NDMF 1.15.1 の Generic platform（[NDMF_INTEGRATION.md](NDMF_INTEGRATION.md)）。Modular Avatar 1.19.3・Avatar Optimizer 1.9.25 との組み合わせは Generic と PC 向けの VRChat platform で合成メッシュの結合・削除後の位置を検証（[NDMF_OPTIMIZERS.md](../experiments/NDMF_OPTIMIZERS.md)）。PC 向けの VRChat platform は SDK 3.10.5 と合成アバターで静的経路と VRCHeadChop を確認。衣装の統合、モバイル向けの実ビルド、クライアントでの表示は未確認。
- 測定値: [VIEW_EDITING_V04_VALIDATION.md](../experiments/VIEW_EDITING_V04_VALIDATION.md)、[APPEARANCE_GPU_VALIDATION.md](../experiments/APPEARANCE_GPU_VALIDATION.md)。
