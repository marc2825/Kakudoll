# トラックの意味（v0.3〜v0.5）

§2〜7 は v0.3 の外観トラック、§8 は v0.4 の視点依存編集、§9 は v0.5 の拡張と切り替え規則を扱う。
形状（Keyform）の基本は [KEYFORM_V0_2.md](KEYFORM_V0_2.md)。
実装: `Runtime/Core/Model/AppearanceModels.cs`、`Evaluation/AppearanceEvaluator.cs`、`Evaluation/ViewKeyGrid.cs`、
`Evaluation/YawKeyInterpolation.cs`、`Validation/VlatTrackValidation.cs`、
Schema [v0.3](../../schema/vlat.tracks-v0.3.schema.json)・[v0.4](../../schema/vlat.tracks-v0.4.schema.json)・[v0.5](../../schema/vlat.tracks-v0.5.schema.json)。

## 1. 版と形式

| 文書の中身 | version | 備考 |
|---|---|---|
| Layer / AngleBand（旧形式） | 0.1.0 | 変更なし。`VlatApplier` で再生 |
| Keyform だけ | 0.2.0 | 変更なし。形状だけの利用者のファイルは今までと同じ |
| 外観トラック（Keyform は 0 か 1 グループ） | 0.3.0 | v0.3 |
| v0.4 の機能（Pitch の格子、texture・renderQueue トラック、semantic、Keyform の法線差分、textures） | 0.4.0 | §8 |
| 拡張、視点の枠、直線補間、vrmVersion の省略、値ごとの切り替え規則 | 0.5.0 | §9 |

- 新規文書では内容を表せる最も古い版を選ぶ。0.5.0 の文書は切り替え規則を維持するため、編集後も 0.5.0 を保つ（§9）。
- 0.3.0〜0.5.0 の文書に Layer・AngleBand は入れられない。外観トラック用の textures は 0.4.0 と 0.5.0 で使える。
- 古い Kakudoll が 0.4.0 の文書を読むと、未知のフィールド（strict JSON）か版の規則で読み込みエラーになる。黙ってトラックを落とさない。
- Recovery の manifest は v5（v0.4 の Pitch・semantic・textures を含む）。v1〜v4 は今までどおり読める。v5 を古い Kakudoll が読むと
  未知の版として隔離され、データが黙って消えることはない。

## 2. トラックの種類

| kind | 値 | 中立値（効いていないときの値） | 対象 |
|---|---|---|---|
| `visibility` | `[0]` か `[1]` | 1（表示） | Renderer 全体（`materialSlot: -1`）または Material slot |
| `opacity` | `[0..1]` | 1 | Material slot（主色の alpha に掛ける） |
| `color` | RGBA 4 成分 | blend による | Material の Color プロパティ |
| `float` | 1 成分 | blend による | Float / Range プロパティ |
| `vector` | 4 成分 | blend による | Vector プロパティ |

`color`・`float`・`vector` は `property`（Shader のプロパティ名）と `blend` が必須。それ以外は持てない。
色の値は Material の Inspector と同じ色空間（sRGB の数値）で書く。現行の [GPU の LUT](../experiments/GPU_LUT.md) は実行中の元の値に作用する。
Linear 環境では通常の色を sRGB に戻して計算し、結果を linear に変換する。HDR の色は変換しない。

| blend | 中立値 | 1 本の値 | 意味 |
|---|---|---|---|
| `override` | 元の値 | 残余 × 元の値 + Σ 重み × キー値 | 置き換える。1 つの対象に 1 本まで |
| `multiply` | 1 | 残余 × 1 + Σ 重み × キー値 | 掛ける |
| `add` | 0 | Σ 重み × キー値 | 足す |

## 3. 補間（Keyform と同じ規則）

- `interpolation` は `yaw-smoothstep` だけ。支持区間 `[supportStart, supportEnd]`（幅 0〜360° 未満、開始は −180〜180°）、キーは区間の内側に昇順、1〜16 個。
- Yaw は支持区間の開始から正方向に展開する（±180° をまたげる）。区間の両端には中立の仮想キーがあり、隣り合う 2 キーの間を smoothstep `3t² − 2t³` で補間する。
- 重みは常に 2 つ以下が 0 でなく、残余（中立の重み）との和は 1。区間外は残余 1（完全に元の見た目）。
- 視点の Yaw は頭部ローカルの視点位置 `(x, z)` から `atan2(x, z)`（CPU の `AngleEvaluator` と同じ）。Pitch は使わない。

## 4. 同じ対象の合成

対象（適用先）は「種類・meshBinding・materialSlot・property」の組。

1. `visibility`: 全トラックの AND。各トラックの値（残余 + Σ 重み × 値）が 0.5 以上なら表示。Renderer 全体と slot は別の対象で、描画は両方の AND。
2. `opacity`: 全トラックの値の積。主色の alpha に掛ける（主色の `color` トラックがあれば、その結果の alpha に掛ける）。
3. `color`・`float`・`vector`: `override`（1 本まで）→ `multiply` の積 → `add` の和 の順。
4. 同じプロパティを別の種類（例: `_Color` を `color` と `vector`）で操作するのはエラー。

## 5. 有効・比較・削除（4 つを混ぜない）

| 操作 | 保存 | Undo | Runtime | 説明 |
|---|---|---|---|---|
| モジュールの表示・非表示 | しない | 入らない | 影響しない | Editor の画面の状態だけ。隠したモジュールのトラックも適用される |
| トラックの有効・無効（`enabled`） | する | 入る | 無効なら寄与しない | データは残る |
| 比較で外す（Preview bypass） | しない | 入らない | 影響しない | Preview だけ。`AppearanceEvaluator.SetMask` |
| トラックの削除 | する | 入る | — | データを消す。確認してから行い、元に戻すで戻せる |

## 6. 検証（拒否するもの）

厳密 JSON（未知のフィールド、型違い、大文字小文字違い、null、空配列）、版の不一致、64 本を超える数、id の重複、
存在しない meshBinding・Material slot、`-1` を visibility 以外に使う、property 名の空白・制御文字、
override の 2 本目、同じ property の別種類、値の成分数違い、非有限値、|値| > 1e6、visibility の 0/1 以外、opacity の 0〜1 外、
支持区間とキーの規則違反。Schema は 25 の負の例で、C# は `AppearanceTrackTests` で確かめる。

## 7. v0.1 からの移行（変換しない）

`VlatMigrationReport.Analyze` が v0.1 の Layer・Modifier ごとに「同じ / 近い / 違う / 表せない」を返す。Editor は v0.1 ファイルの「詳細」に表示する。
自動変換はしない。

| v0.1 | v0.3 | 再現度 |
|---|---|---|
| 帯の feather（smootherstep） | smoothstep のフェード | 近い（重みの差は最大 0.054） |
| 帯の Pitch 範囲・ヒステリシス | なし | 違う |
| 全周の帯 | 支持区間 < 360° | 違う |
| vertexDelta（法線なし） | Keyform | 近い |
| vertexDelta の法線差分 | なし | 表せない |
| visibility・opacity・Material の値（補間あり） | 各トラック | 近い |
| Material の値（補間なしの切り替え） | 補間になる | 違う |
| textureIndex・renderQueue | 未対応モジュール | 表せない（v0.1 のまま使う） |
| 同じ対象の複数 Layer の priority | override 1 本 + 積 + 和 | 違う |

## 8. v0.4（2026-12-01）

v0.4 の追加は 0.4.0・0.5.0 の文書で使える。0.3.0 の文書では検証と strict JSON の両方で拒否する。

### 8.1 Pitch（`interpolation: "yaw-pitch-smoothstep"`）

- Keyform のグループと外観トラックの両方で使える。Yaw だけのトラック（`yaw-smoothstep`）は今までどおり Pitch を使わない（どの高さから見ても同じ）。
- Pitch は頭部ローカルの視点方向 `d` から `asin(d.y)`（度）。**視点が上（見下ろす）が正**、下（見上げる）が負。v0.1 の AngleBand と同じ向き。
- キーは「Pitch の段 × Yaw の列」の格子。全ての段が同じ Yaw の列を持ち、配列は Pitch 昇順の段ごとに Yaw 昇順で並べる（`keys[段 × 列数 + 列]`）。
  段は 1〜4、キーの総数は 1〜16。各キーは `pitch` を持つ。トラックは `pitchSupportStart < pitchSupportEnd`（−90〜90°）を持つ。
- 重みは軸ごとの重みの積 `w(i,j) = wYaw(i) × wPitch(j)`。各軸は支持区間の両端に中立の仮想キーを持つ smoothstep（Yaw は今までと同じ、Pitch は周期なし）。
  0 でない重みは 4 つまで。残余（元の見た目の重み）は `1 − (1 − 残余Yaw)(1 − 残余Pitch)`。
- **極（真上・真下）**: Pitch の支持区間は ±90° の内側なので、格子のトラックは極で必ず中立になり、Yaw が定まらない向きで不連続にならない。
  Yaw だけのトラックは今までどおり極でも Yaw（`atan2`、真上・真下は 0°）で決まり、極をまたぐと切り替わることがある（既知の制約、ROADMAP）。
- Pitch の段を 1 つだけ持つ格子は「この高さの範囲だけで効く」トラックになる（v0.1 の帯のピッチ範囲の近似に使う）。

比較した案と採用の理由:

| 案 | 編集の手間 | 補間の質 | データ量 | GPU | 既存 Yaw との互換 | 判断 |
|---|---|---|---|---|---|---|
| Yaw と Pitch を別のトラックにして掛ける | 少ない | 方向ごとに違う形を作れない（積しか表せない） | 小 | 易 | 高 | 不採用（「斜め上だけ」の形が作れない） |
| **格子（段 × 列、軸ごとの smoothstep の積）** | 段を足すだけ。Yaw だけの編集は今までと同じ | 連続、キーで厳密、重みは 4 つまで | 段 × 列 | Load 4 回、LUT は 2 次元 | Yaw だけの文書・評価はビット単位で同じ | **採用** |
| 疎な 2 次元の標本 + 散布補間（RBF・三角形分割） | 自由 | 形が配置に依存し、キーの外での振る舞いが読みにくい | 小 | 難（近傍探索） | 低 | 不採用 |
| 球面上のパラメータ化（方向ベクトルと球面補間） | 自由 | 極が自然 | 小 | 中（三角形の検索） | 低（Yaw のレールと合わない） | 研究課題（ROADMAP） |

### 8.2 texture トラック（`kind: "texture"`）

- `property`（テクスチャのプロパティ名）か `semantic`（`texture.main` など、§8.4）のどちらか一方と、`blend` を持つ。
- `blend`: `switch`（重みの最も大きいものに切り替える）か `crossfade`（重みで色を混ぜる）。
- キーの値は `[番号]`。`textures` 配列の番号（0 以上の整数）、`-1` は元のテクスチャ。中立は元のテクスチャ。
- 切り替えの規則: 中立（残余）とキーの重みのうち最も大きいものを選ぶ。同じ重みなら中立、次に先のキー。つまり隣り合うキーの中点で切り替わる。
- 同じ適用先（Renderer・slot・プロパティ）に texture トラックは 1 本まで。
- `textures` の各要素は v0.1 と同じ（JSON からの相対 `uri` か `bufferView`）。Unity では Player・Compiler に画像のアセットを割り当てる（§8.6）。
- 再現度: CPU Runtime は `switch` をそのまま、`crossfade` を切り替えで近似（MaterialPropertyBlock では色を混ぜられないため）。
  GPU Runtime（Kakudoll の Shader）は両方（[APPEARANCE_RUNTIME_DESIGN.md](APPEARANCE_RUNTIME_DESIGN.md)）。

### 8.3 renderQueue トラック（`kind: "renderQueue"`）

- Material slot ごとに 1 本まで。`property`・`semantic`・`blend` は持たない。キーの値は `[オフセット]`（整数、絶対値 5000 以下）。中立は 0。
- 補間せず、texture と同じ規則で切り替える。最終値は `clamp(元のRender Queue + オフセット, 0, 5000)`。
- **Render Queue は描画の順番だけを変える**。不透明（ZWrite あり）の Material では、深度テストが前後を決めるので見た目はほとんど変わらない。
  半透明の重なり順や、ZTest・ステンシルを使う Material（目を前髪の上に描くなど）で効く。深度テストの結果を変えたいときは §8.4 の `render.depthOffset`。
- CPU Runtime だけが対応する（Material の複製を切り替える。per-camera mode では Camera ごと）。GPU Runtime・VRChat では視点ごとに変えられない。

### 8.4 semantic（Shader に依存しない意味）

トラックは `property` の代わりに `semantic` を持てる（同時には持てない）。実際のプロパティと効き方は Runtime の Shader プロファイルが決め、
プロファイルのない Shader では「未対応」として報告する（名前に Outline を含むだけでは対応とみなさない）。

| semantic | kind | 意味 |
|---|---|---|
| `outline` | visibility | 輪郭線だけを表示・非表示（slot の表示とは別の適用先。描画は両方の AND） |
| `outline.width` | float | 輪郭線の幅（override・multiply は 0 以上） |
| `outline.color` | color | 輪郭線の色 |
| `shading.shadowColor` | color | 影の色 |
| `shading.threshold` | float | 明暗の境界の位置 |
| `shading.softness` | float | 明暗の境界のぼかし |
| `shading.lightDirection` | vector | 陰影に使う光の向きの上書き |
| `render.depthOffset` | float | 深度オフセット（m、視点へ近づける向きが正、絶対値 1 以下）。描画順序ではなく深度テストの結果を変える |
| `texture.main`・`texture.shadow`・`texture.emission`・`texture.normal` | texture | 主・影・発光・法線マップのテクスチャ |

### 8.5 Keyform の法線差分

- 0.4.0 の Keyform のキーは `delta.normals`（v0.1 の vertexDelta と同じ accessor、`indices` と同じ数の FLOAT32 × 3）を持てる。
  bind-mesh-local の法線への加算量で、位置と同じ重みで補間する。適用後の法線は正規化する。接線は法線に直交するように直す（`tangent.w` は保つ）。
- 「形状を視点で変えるために法線・接線を使うこと」（GPU の S1 で σ = ‖normalOS‖）と「法線そのものを編集すること」は別。GPU では σ を編集前の法線から取る
  （[GPU_RUNTIME_DESIGN.md](GPU_RUNTIME_DESIGN.md)）。

### 8.6 外部アセットの扱い

- 文書の `textures[].uri` は v0.1 と同じ規則（JSON のフォルダの中だけ、相対 URI）。Editor はテクスチャを選ぶと、JSON のフォルダの中にあればその相対パスを、
  外にあれば `textures/` へのコピーを提案する（元のファイルは変えない）。
- Unity の Player（`KakudollViewDependentPlayer`）と Compiler は、`textures` と同じ順の Texture アセットの配列を持つ。ビルドに含めるため、
  実行時にファイルを読む代わりにこの配列を使う。割り当てがない番号は元のテクスチャのまま（未対応として報告）。

### 8.7 v0.1 からの移行（変換しない）

v0.4 では、v0.3 で「表せない」だった項目の多くが表せる（自動変換はしない。`VlatMigrationReport` の表示だけ）。

| v0.1 | v0.4 | 再現度 |
|---|---|---|
| 帯のピッチ範囲 | Pitch の段 2 つ（範囲の両端、同じ値）の格子 | 近い |
| vertexDelta の法線差分 | Keyform の法線差分 | 近い |
| textureIndex | texture トラック（switch） | 近い |
| renderQueue | renderQueue トラック（CPU Runtime だけ） | 近い |
| ヒステリシス・全周の帯・priority の競合 | なし | 違う（v0.3 と同じ） |

## 9. 形式 0.5（2026-12-02、追記）

0.5 の追加はすべて任意のフィールドで、0.4.0 までの文書の読み方は変えない（0.4.0 以下の文書にこれらのフィールドがあれば検証と strict JSON の両方で拒否する）。
同じ格子でも文書の版で切り替え結果が変わる。追加のフィールドがない場合や、トラックを削除した場合も、0.5.0 で開いた文書は 0.5.0 で保存する。[JSON Schema](../../schema/vlat.tracks-v0.5.schema.json)

| 追加 | 場所 | 意味 |
|---|---|---|
| 拡張の入れ物 | ルートの `extensions`（object）・`extensionsRequired`（文字列の配列） | `extensions` は名前 → 内容。Kakudoll は中身を解釈せず、保存のときにそのまま残す。`extensionsRequired` の名前は `extensions` にも必要で、この実装が知らない名前があれば文書を読み込まない（いま知っている拡張はない）。0.5 以降の追加は、旧実装が無視してよいもの（`extensions` だけ）と読めないもの（`extensionsRequired`）を区別できる |
| 視点の枠 | `vlat.targetAvatar.viewFrame` = `{ "rotation": [x, y, z, w], "origin": [x, y, z] }` | 頭部Bone の局所座標（bind 時）。Yaw・Pitch は、頭部局所の視点の位置から `origin` を引き、`rotation` で `v_frame = q·v·q*` に写した向きで測る（GPU の Shader の `_KdViewRotation`・`_KdViewOrigin` と同じ）。回転は単位長（誤差 1e-3 まで）、原点は 1 m 以内。なければ頭部Bone の軸と原点（0.4 までと同じ） |
| 直線の補間 | `interpolation` = `yaw-linear`・`yaw-pitch-linear` | キーとキーの間（Yaw・Pitch とも）は直線。支持区間の両端（中立との間）は smoothstep のまま。重みの和と中立の残余の和は 1 |
| 切り替えの規則 | 離散の種類（texture の switch、renderQueue） | 0.5.0 の文書では、値ごとに重みを合計し（中立の値には残余と、同じ値のキーの重みを足す）、合計の最大の値を選ぶ。同じ合計なら中立、次に先に現れた値。0.4.0 までの文書は従来の規則（中立とキーのうち重みの最大、同じなら中立、次に先のキー）（所有者の決定、K-068） |
| `vrmVersion` の省略 | `vlat.targetAvatar.vrmVersion` | 0.5.0 では省略できる（VRM 以外のアバター）。0.4.0 までは従来どおり必須 |

Core と CPU Runtime は上記の規則に対応。Editor は読み込み・プレビュー・保存に対応し、枠や直線補間を指定する専用 UI はない。
一般 Unity の GPU は視点の枠と形状・外観の直線補間を使う。静的経路では頭部行列にスケールがないため、回転を使い、原点は頭部 Bone に固定する。移動量の指定はビルド報告に記録する。
GPU の texture の switch は焼いた標本の最近傍を選ぶため、切り替え境界の位置は標本間隔に依存する。Render Queue は CPU 専用。[保存・GPU の試験](REVIEW_2026-12-13.md)
