# トラックの意味（v0.3 外観トラック）

2026-11-26。対象: `vlat.version = "0.3.0"` の `appearanceTracks`。形状（Keyform）は [KEYFORM_V0_2.md](KEYFORM_V0_2.md)。
実装: `Runtime/Core/Model/AppearanceModels.cs`、`Evaluation/AppearanceEvaluator.cs`、`Evaluation/YawKeyInterpolation.cs`、
`Validation/VlatTrackValidation.cs`、Schema `schema/vlat.tracks-v0.3.schema.json`。

## 1. 版と形式

| 文書の中身 | version | 備考 |
|---|---|---|
| Layer / AngleBand（旧形式） | 0.1.0 | 変更なし。`VlatApplier` で再生 |
| Keyform だけ | 0.2.0 | 変更なし。形状だけの利用者のファイルは今までと同じ |
| 外観トラック（Keyform は 0 か 1 グループ） | 0.3.0 | 新規 |

- 版は中身から決まる（Editor の command が自動で合わせる）。トラックを全部消すと 0.2.0 か 0.1.0 に戻る。既存ファイルを読んだだけでは版を変えない。
- 0.3.0 の文書に Layer・AngleBand・Texture は入れられない（v0.1 と v0.3 は混ぜない）。
- Recovery の manifest は v4（外観トラックを含む）。v1〜v3 は今までどおり読める。v4 を古い Kakudoll が読むと未知の版として隔離され、トラックが黙って消えることはない。

## 2. トラックの種類

| kind | 値 | 中立値（効いていないときの値） | 対象 |
|---|---|---|---|
| `visibility` | `[0]` か `[1]` | 1（表示） | Renderer 全体（`materialSlot: -1`）または Material slot |
| `opacity` | `[0..1]` | 1 | Material slot（主色の alpha に掛ける） |
| `color` | RGBA 4 成分 | blend による | Material の Color プロパティ |
| `float` | 1 成分 | blend による | Float / Range プロパティ |
| `vector` | 4 成分 | blend による | Vector プロパティ |

`color`・`float`・`vector` は `property`（Shader のプロパティ名）と `blend` が必須。それ以外は持てない。
色の値は Material の Inspector と同じ色空間（sRGB の数値）で書く。GPU の LUT はビルド時に Linear へ変換する（Material・MaterialPropertyBlock と同じ）。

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
