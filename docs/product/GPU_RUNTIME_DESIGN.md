# GPU Runtime の設計（E0〜E2 の結果を受けた案）

2026-11-26。状態: **設計案**（VRChat 向け）。根拠は Unity 2022.3.22f1 での測定と NumPy の数理検証で、VRChat クライアントでは未確認。
一般 Unity 向けには同じ S1 + S5 を製品に実装した（C# が毎フレーム Q と頭部行列を渡す方式、K-050）。外観の LUT とあわせて
[APPEARANCE_RUNTIME_DESIGN.md](APPEARANCE_RUNTIME_DESIGN.md) と [検証](../experiments/APPEARANCE_GPU_VALIDATION.md) を参照。
**2026-12-02 の変更**: 一般 Unity の製品は、頭部の行列を Shader の配列で受け、差分を行列（`G = M⁻¹·H·B`）で運ぶ方式を既定にした（§7、K-063・K-064）。
以下の §1〜§6 は 2026-11-26 時点の設計の記録として残す。
決定は [DECISIONS.md](DECISIONS.md) の K-038〜K-044。実験の記録は
[KEYFORM_GPU_MIN.md](../experiments/KEYFORM_GPU_MIN.md) と [SKINNING_METHOD_COMPARISON.md](../experiments/SKINNING_METHOD_COMPARISON.md)。

## 1. 全体の流れ

```
Authoring（.vlat.json / .vlat.bin、v0.2）
  └ 差分は bind-mesh-local。角度軸は Yaw。Editor の Preview と CPU 参照評価器は今のまま
Compiler / Baker（ビルド時。NDMF の pass を想定）
  ├ 頂点の分類: 頭部剛体 / 剛体でない / 対象外（ビルド報告に数を出す）
  ├ 校正: 正準 Head frame の行列（rest）、K の直交部 Q、bind 時のスケール c_bind
  ├ σ の取り方を頂点ごとに決める（法線長 / 接線長、表情が触る属性を避ける）
  ├ delta texture を作る（Q D / ‖n_bind‖、RGBAHalf、両端に中立行、タイル幅 4096）
  └ 最終 mesh を並べ替える、または UV に compact index を書く（永続 ID で元の頂点と対応づける）
Runtime データ（ビルド生成物。.vlat には保存しない）
  └ delta texture、Material のプロパティ（校正 3 行、キー角 4 本、支持区間、配置）
View-dependent Shader（頂点シェーダーのフック）
  └ 視点中心 → Head frame → Yaw → 区間と smoothstep → Load 2 回 → positionOS += σ × 差分
Unity Runtime / VRChat
  └ 毎フレームの C# は不要（定常 GC 0 byte を実測）
```

Authoring と Runtime の形式を分ける。理由: v0.2 の bin 上限 16 MiB は「頂点 × キー」で約 104.8 万要素で、20 万頂点 × 16 キーを
表せない。一方 Runtime の texture は影響頂点だけを持つので小さい。上限は Authoring のファイルの都合として残し、Runtime 側は
ビルドのたびに作り直す。

## 2. 変形方式の頂点ごとの切り替え

| 頂点の種類 | 方式 | 根拠 |
|---|---|---|
| 頭部剛体（Head と Head に静的な子 Bone だけに weight） | **S1**: `δ = σ̂ · Q D / ‖n_bind‖`、σ̂ = ‖normalOS‖ | E0 で 4.7e-15 m、Unity で 0.077 mm 以下 |
| 頭部剛体で、表情 BlendShape が法線の向きを変える | S1、ただし σ̂ = ‖tangentOS‖（その頂点の表情が接線を触らない場合） | 表情 50% で法線長が 1.5% 縮む（20° の回転）。接線長は変わらない |
| Head と Neck など、片方が root に剛体な 2 Bone | 既定は**対象外**（差分を作者に見せたうえで剛性マスクを掛ける）。研究候補として S2-A | マスクは作者の編集量自体を減らす。S2-A は E0 で厳密だが Unity・VRChat では未実装 |
| 揺れる髪など、表情のない 2 Bone 以上 | 既定は対象外。Tier 3 で S2 を検討 | S2 は TBN 補正より 5〜50% 小さいが 2 次の誤差が残り、精度は「相対回転が小さい」前提に依存する |
| 表情が法線・接線を回す、剛体でない頂点 | 対象外 | S2・TBN とも 1 次の誤差（20° で約 35%） |

切り替えは delta texture の A チャンネル（または別の小さな texture）に頂点ごとのフラグを入れて、同じ fetch で済ませる。
S3（区間変種）は製品の既定にしない。三角形と頂点処理が区間数倍になり、CPU skinning では BlendShape の扱いが GPU と違うため。

## 3. delta texture（S5）

| 項目 | 既定 | 根拠 |
|---|---|---|
| 形式 | RGBAHalf | 10 mm の差分で量子化 5 µm 程度。Unity で最大 0.0086 mm（Load 2 回） |
| 取得 | Load 2 回 + 明示的な lerp | bilinear は補間係数が 8 ビット（誤差 ‖Δd‖/461）。‖Δd‖ が大きい編集で 0.1 mm に近づく |
| 配置 | 影響頂点の compact index。並べ替えが使えるなら頂点 ID、使えない（頂点 ID を使う他機能がある）なら UV チャンネル | 3 配置で誤差は同じ。密な配置は texture が約 9 倍 |
| 寸法 | 幅 4096 のタイル、各タイル キー数 + 2 行（両端は中立） | 20 万頂点でも 16384 の上限内 |
| 容量の目安 | 7 万頂点の 10%・キー 9 で 0.69 MiB、20 万頂点の 100%・キー 16 で 27.6 MiB | 実測（`GetRuntimeMemorySizeLong`） |

Yaw の計算は影響頂点の判定より後に置かれている（今の実験コード）。影響判定を先にすれば、影響しない頂点のコストを減らせる見込み（未測定）。

## 4. 校正と σ（ビルド時に必ず行うこと）

- K を「直交部 Q」と「bind 時のスケール c_bind = |det K|^{1/3}」に分け、**Q D / ‖n_bind‖ を焼く**。c_bind を含んだ K を焼いて
  ‖normalOS‖ を掛けると、FBX の ×100 で差分が 100 倍になる（Unity で 443〜1980 mm を実測）。
- model 行列は `TRS(rootBone 位置, 回転, 1)` として扱い、rest でシェーダーから読み戻した行列で校正する（既存 S1 と同じ）。
  VRChat で違った場合（H2）でも、‖normalOS‖ で σ を取る限り S1 は成り立つ（E0 で確認）。
- 非一様・実行時の負スケールはビルド報告で警告し、その頂点を対象外にする（S1・S2 とも 8〜20 mm の誤差）。
- Head Chop などで σ → 0 になっても、S1 は乗算だけなので NaN にならない（Head スケール 0 まで確認）。S2 を使う場合は外積の長さに下限を置く。

## 5. 既存ツールとの統合

| 項目 | 方針 | 未確認のこと |
|---|---|---|
| lilToon | 公式のカスタムシェーダー機構（頂点フック `LIL_CUSTOM_VERTEX_OS`）に S1 を載せる。fork しない。**一般 Unity で実装済み**（2026-12-01、[LILTOON_INTEGRATION.md](LILTOON_INTEGRATION.md)。フックは全 pass に入ることを lilToon 2.3.4 のソースで確認） | VRChat クライアントで、lilToon が normalOS を正規化せずに使う箇所（輪郭線の幅など）が ×100 のリグでどうなっているか |
| NDMF | 非破壊の Compiler として置く。**一般 Unity（Generic platform）で実装済み**（NDMF 1.15.1、Transforming の Modular Avatar の後、[NDMF_INTEGRATION.md](NDMF_INTEGRATION.md)） | 最適化ツールとの順序（Avatar Optimizer は未導入・未検証）、VRChat platform 用の C# なしの生成物 |
| Avatar Optimizer | 頂点の並べ替え・結合の後で焼く。元の頂点との対応は永続 ID（S7）で取る。頂点 ID を使う Shader であることを登録する | UV チャンネルの空き、ID の保持率 |
| 旧 Layer / Modifier（v0.1） | 削除しない。GPU 経路では、競合解決をビルド時に角度で標本化した LUT にする（S10）。ヒステリシスは再現できない | LUT の解像度 |
| マルチトラック編集 | 角度レールを共有し、Shape（頂点差分）・Scalar（不透明度・レイヤー強度）・Switch（可視性）をトラックにする | UI の設計は別 Issue |
| 表情・法線・可視性・透明度 | 表情は頂点差分と加法で可換（E0）。法線差分・可視性は A チャンネルか別 texture | 法線差分の作り方（変形勾配で回す案）は未検証 |

## 6. VRChat 向けの lilToon・GPU Runtime へ進む条件（未達）

一般 Unity の lilToon 統合は 2026-12-01 に実装した（C# が毎フレーム頭部の行列を渡す方式）。
次の実機結果がそろうまで、C# なしの VRChat 向けの方式の実装と「VRChat 対応」の表示は行わない。

1. P2-1〜P2-4（[手順書](../experiments/VRC_CLIENT_SESSION_GUIDE.md)）: VRChat クライアントで model 行列が単位スケール、
   ‖normalOS‖ がアバタースケールと Renderer スケールに比例する。
2. 既存 V1・V2・V5（Desktop 通常描画、Mirror、撮影 Camera）で View Context が期待どおり。
3. V7（Head Chop）で破綻しない。V10 でスケールを変えても Head frame が保たれる。

P2 が不成立（法線が正規化されている）なら、σ を別の経路（rest 位置との比は表情に弱いので、別の頂点属性にスケール基準を持たせる案など）
で取る設計に切り替える。その場合 S2・S3 は不採用になる。

## 7. 頭部の行列を uniform で受ける経路（2026-12-02、一般 Unity で実装・検証済み、VRChat では未確認）

一般 Unity と VRChat で、同じ Shader・同じ試験を通すための経路。決定は K-063・K-064、検証は [GPU_ROBUSTNESS.md](../experiments/GPU_ROBUSTNESS.md)。

| 項目 | 内容 |
|---|---|
| 頭部の行列 | `float4x4 _VRChatContact_Transforms_KdHead[9]` の 9 番目（頭部の world 行列）。一般 Unity は `KakudollGpuRenderer`（`[DefaultExecutionOrder(32000)]` の LateUpdate）が MaterialPropertyBlock で書く。VRChat では Head の子の Contact Receiver の Material Contacts（Write to Shaders、SDK 3.10.6 以上）が同じ名前の配列を書く想定。未設定（0）なら効果なし |
| 頭部の bindpose | Compiler が Material に焼く（`_KdHeadBind0〜2`、Mesh の `bindposes[頭部]` の線形部の行） |
| 視点の枠 | `_KdViewRotation`（四元数、0 は単位）と `_KdViewOrigin`（頭部局所）。当面は頭部 Bone の軸と原点（形式 0.5 で文書から渡す予定） |
| 視点の角度 | 頭部局所の視点 `L⁻¹(c − o)` の向きを余因子（列の外積）で求める。割り算がなく、CPU の `InverseTransformPoint` と同じ向き（非一様スケールでも一致） |
| 視点の選び方 | 描いている画像の投影中心、ステレオなら左右の中点。VR の鏡（mirror 1・camera 0）だけ `_VRChatMirrorCameraPos`（K-063） |
| 差分の運び方（delta texture の A） | 0 = 行列 `G = M⁻¹·H·B`（既定。M は Unity が渡す `unity_WorldToObject`）、1 = S1・法線長、2 = S1・接線長（頭部の行列がスケールを持たない環境のため。`KakudollGpuCompileOptions.GeometryMethod`）、3 = 局所枠（S2、頭部剛体でない頂点。K-065、[検証](../experiments/GPU_NONRIGID.md)） |
| Bounds | 差分の最大長を頭部の bind 変換で world へ、rootBone のスケールで局所へ直して広げる（以前は固定の 0.2） |

行列の方式では、σ（法線長）の推定・表情が法線を変える頂点の接線への切り替え・法線長 0 の頂点の除外・非一様スケールの非対応が、すべて不要になる。
頭部のスケールが非一様 (1, 1.5, 0.7) の試験で、S1 は 2.91 mm、行列の方式は 0.0032 mm（判定 0.1 mm）。

