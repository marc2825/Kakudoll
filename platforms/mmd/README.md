# Kakudoll から MMD へ

.NET SDK 10 のコマンドラインツールです。Unity の Keyform を **既存の PMX の複製に頂点モーフとして追加**し、カメラと頭の関係から **VMD のモーフキー**を作ります。元の PMX、既存の表情やボーン、入力 VMD は書き換えません。

**MikuMikuDance 9.32 x64 用に PMX 2.0・UTF-16LE で出力します。** この本体は PMX 2.1 と UTF-8 を読み込めません。対応する 2.1 の入力も、元ファイルはそのまま、複製の各文字列を変換して出力します。VMD は 0002 です。

## まず合成データで試す

リポジトリのルートで実行します。例のフォルダーは未作成の場所を指定してください。

```sh
dotnet run --project platforms/mmd/Example -- artifacts/mmd-example
dotnet run --project platforms/mmd -- --document artifacts/mmd-example/shape.vlat.json --mesh artifacts/mmd-example/source.kdmesh --model artifacts/mmd-example/demo.pmx --poses artifacts/mmd-example/views.csv --axes x,y,-z --scale 10 --offset 0,10,0 --output result
```

`artifacts/mmd-example/result.pmx` と `result.vmd` ができます。PMX は四隅を動かすための小さな合成モデルです。元の表情が 1 つ、追加モーフが 5 つあります。空のキーは補間にだけ参加します。MMD で出力 PMX を開き、そのモデルを選んで VMD を読み込みます。0～120 フレームで、補正範囲の外で元の形に戻ることを確認します。例ではカメラそのものは動かさず、視点を変えた場合のモーフの変化を確認できます。

### カメラ VMD から自動で計算する

上の Example で作成した `tracking.pmx` には「センター」と「頭」があります。モデルのモーションとカメラから毎フレームの視点を計算できます。

```sh
dotnet run --project platforms/mmd -- --document artifacts/mmd-example/shape.vlat.json --mesh artifacts/mmd-example/source.kdmesh --model artifacts/mmd-example/tracking.pmx --camera artifacts/mmd-example/camera.vmd --motion artifacts/mmd-example/motion.vmd --axes x,y,-z --scale 10 --offset 0,10,0 --output tracking-new
```

1. MMD で `tracking-new.pmx` を開き、モデルを選んで **0 フレーム** で `tracking-new.vmd` を読み込みます。元の表情とボーンのキーもこのファイルに入っています。
2. カメラ・照明・アクセサリに切り替えて **もう一度 0 フレーム** に合わせ、入力に使った `camera.vmd` を読み込みます。途中のフレームで読み込むと、その位置から動きが始まります。
3. 0～120 フレームを再生します。60 フレームでは元の表情が 0.8800、カメラの距離が 30.00 になります。物理演算も試す場合は入力を `physics.pmx` に変更し、`--allow-extra-vertices --output physics-new` を指定します。右側の三角形だけに剛体が付いています。

撮り直すときは生成済み PMX を使えます。次の例ではカメラの回転をなくし、モデル用の `retake-new.vmd` だけを作ります。新しいシーンに同じ `tracking-new.pmx` を開き、`retake-new.vmd` と `camera-front.vmd` を上の順序で読み込んでください。

```sh
dotnet run --project platforms/mmd -- --document artifacts/mmd-example/shape.vlat.json --mesh artifacts/mmd-example/source.kdmesh --model artifacts/mmd-example/tracking-new.pmx --camera artifacts/mmd-example/camera-front.vmd --motion artifacts/mmd-example/motion.vmd --axes x,y,-z --scale 10 --offset 0,10,0 --vmd-only --output retake-new
```

前回の補正を読み込んでからボーンや表情を編集した場合は、モデル用 VMD を保存し直します。上の `--motion` の値を保存したファイルに変え、`--replace-corrections` を付けます。変換済み PMX と位置差分が一致するときに限り、今回生成する名前のキーだけを新しい VMD 内で置き換えます。**該当する補正の手直しも、指定区間外を含めて置き換わります。** 元のファイルと他の表情はそのまま残ります。

### 手直しを残して一部分だけ撮り直す

30～50 フレームだけ直す場合は、次のように前回のモデル用 VMD を渡して `--replace-range` を指定します。この例は短い区間の結果を比較するために、正面を向く別のカメラを使います。実際の編集では変更した区間を含むカメラ VMD を渡してください。

```sh
dotnet run --project platforms/mmd -- --document artifacts/mmd-example/shape.vlat.json --mesh artifacts/mmd-example/source.kdmesh --model artifacts/mmd-example/tracking-new.pmx --camera artifacts/mmd-example/camera-front.vmd --motion artifacts/mmd-example/tracking-new.vmd --axes x,y,-z --scale 10 --offset 0,10,0 --vmd-only --replace-range --first-frame 30 --last-frame 50 --output retake-partial
```

補正の重みだけを、元のキーの位置で置き換えます。区間外の補間も保つため、前後 1 フレームを含む 29～51 フレームに各補正が 1 件ずつ必要です。0 から始める場合は手前のキーは不要です。末尾のキーまで作り直す場合や省略したキーがある場合は、元の VMD を保管し、全区間の撮り直し手順を使ってください。`--poses` では視点 CSV の先頭と末尾で区間を指定します。

## 自分のモデルで使う

1. [Unity から基準メッシュを書き出す](../shared/README.md)手順で `.kdmesh`、`.vlat.json`、対応する `.vlat.bin` を用意します。変換を許可された同じモデルの PMX も必要です。
2. 座標と頂点対応を指定し、最初は `--dry-run` で検査します。同じ範囲のモデルなら `--fit` で倍率と原点も推定できます。手動の場合、単位倍率・軸の向きは変換に使用したツールの設定で変わります。例の値は合成データ専用です。
3. 視点入力を `--camera` と `--poses` から 1 つ選びます。既存の表情やボーンの動きには `--motion 元のモーション.vmd` を付けます。
4. `--dry-run` を外し、`--output` に未使用の名前を指定します。テクスチャの相対パスを保つため元 PMX と同じ場所に出力します。既存の PMX、VMD、素材は上書きしません。
5. カメラや頭の動きだけを変えた場合は `--model` に **変換済み** PMX を指定し、`--vmd-only` を追加します。既存モーションを併用するときは、元の VMD を使うか、上の撮り直し手順に沿って補正入りの VMD を使います。

| 引数 | 指定方法 |
|---|---|
| `--document` / `--mesh` | 保存した文書と補正前の基準メッシュ |
| `--part` | 1～99 のパーツ番号。省略すると従来の `KD_View_00` などの名前を使う。番号 1 の先頭は `KD_View_01_00` |
| `--model` | PMX。2.0 と 2.1、UTF-16LE と UTF-8、1・2・4 バイトの番号に対応 |
| `--keep-pmx-format` | ほかのソフト用に PMX バージョンと文字コードを維持する。2.1 や UTF-8 のまま出力したファイルで `--vmd-only` を使う場合も指定する |
| `--qdef-as-bdef4` | QDEF の頂点を BDEF4 で近似して MMD 用の複製を作る。既定では変換しない。ボーン番号とウェイトは維持するが、関節やねじりで形状が変わる可能性がある |
| `--poses` | 下記の視点 CSV へのパス |
| `--camera` | MMD で保存したカメラ VMD 0002。モデルの VMD とは別ファイル |
| `--head-bone` | 自動で姿勢を求める PMX のボーン名。既定は `頭`。日本語名を指定する |
| `--head-position` | 頭を固定するときの MMD ワールド座標 `x,y,z`。回転は恒等。ボーンの動きは計算に使わない |
| `--head-poses` | 物理や IK の計算後の頭部姿勢を記録した CSV |
| `--first-frame` / `--last-frame` | カメラ入力時にベイクする区間。両端を含む。既定は 0 からカメラと頭部（親を含むボーンのキーまたは実測 CSV）の最終フレームのうち遅い方まで |
| `--axes` | PMX の X,Y,Z の順に Unity の元の軸を符号付きで指定。例の `x,y,-z` は Z だけ反転。`auto` では頂点位置から判定 |
| `--fit` | 軸・倍率・原点を頂点位置から推定。`--axes` の指定は任意。`--scale` と `--offset` は省略する |
| `--anchors` | `--fit` の推定に使う対応点の CSV。見出しは `source,target`。両方とも 0 起点。`--allow-extra-vertices` と `--fit` を使い、材質を指定しない場合に必要。`--map` とは併用不可 |
| `--list-materials` | `--model` だけを添えて、日本語の材質名と三角形数を表示する。ファイルは作らない |
| `--material` | PMX の材質名（日本語欄）で対象を絞る。複数ある場合は `--material 顔 --material まつげ` のように繰り返す |
| `--scale` | メッシュの座標と差分に掛ける正の倍率 |
| `--offset` | 軸と倍率を反映した位置に足す PMX 座標。既定は `0,0,0`。差分には足さない |
| `--tolerance` | 照合する PMX 座標の許容差。各軸で既定 0.0001。大きくすると誤対応の可能性がある |
| `--map` | 任意の頂点対応 CSV。見出しは `source,target`。両方とも 0 起点の番号 |
| `--allow-extra-vertices` | 対象パーツの全頂点を照合し、同じ位置の分割先も自動で補正。PMX 側だけにある位置の頂点を動かさない。`--map` とは併用不可 |
| `--motion` | 同じモデル名の VMD 0002。既存のボーン・モーフ・カメラ・照明・影・表示／IK のバイト列を保持 |
| `--allow-model-name-mismatch` | 改名したモデルで以前の `--motion` を使う場合に指定。別名の場合は VMD のボーン、表情、IK の名前がすべて PMX の日本語名に一致することを確認してから、出力のモデル名を PMX に合わせる。体格やボーンの配置に合わせた調整は行わない |
| `--vmd-only` | 変換済み PMX の形状と補正を照合し、新しい VMD のみを作る |
| `--replace-corrections` | `--vmd-only` と `--motion` の併用時、前の補正キーを再計算する。既定は同名キーがあると中止 |
| `--replace-range` | `--vmd-only` と `--motion` の併用時、指定区間の既存の補正値だけを変更。`--replace-corrections` とは併用不可 |
| `--geometry-only` | 文書に外観や法線差分が含まれるとき、位置だけを扱うことを明示 |
| `--dry-run` | ファイルを作らず変換を検査。基準・対象・実際に動く頂点の数を表示。`--output` は省略可 |
| `--output` | 拡張子とフォルダーを含まない新しい名前 |

QDEF、頂点カラー・点・線描画、フリップ・インパルスモーフ、拡張ジョイント、ソフトボディがあるときは、2.0 で表現できない項目を報告して中止します。`--qdef-as-bdef4` が許可するのは QDEF の近似だけです。元の機能を保つ必要がある場合は 2.1 対応のソフトと `--keep-pmx-format` を組み合わせてください。

モーフの合計が 128 個または 32,768 個を超えるときは、その番号幅を 1 バイトから 2 バイト、または 2 バイトから 4 バイトに広げます。グループ・フリップモーフの参照と表示枠も合わせて更新し、元の番号は保ちます。

### 軸と頂点の対応を確認する

**倍率や原点が分からないとき**　入力と PMX で同じ範囲の形状を使う場合は、`--axes`、`--scale`、`--offset` をまとめて `--fit` に置き換えます。対称な形状で複数の向きが残る場合は `--fit --axes x,y,-z` のように向きだけ指定できます。推定値を表示した後に、通常の頂点照合を行います。

**材質単位でパーツを分けるとき**　顔と髪が同じ座標に重なる場合などは、まず材質名を調べます。次の例では 2 枚のプレートのうち右だけを対象にします。

```sh
dotnet run --project platforms/mmd -- --model artifacts/mmd-example/panels.pmx --list-materials
dotnet run --project platforms/mmd -- --document artifacts/mmd-example/shape.vlat.json --mesh artifacts/mmd-example/source.kdmesh --model artifacts/mmd-example/panels.pmx --material 右 --fit --axes x,y,-z --poses artifacts/mmd-example/views.csv --part 2 --output panel-right
```

この例では右の 4 頂点から `--scale 10 --offset 12,10,0` を求めます。指定した材質の面が参照する頂点だけが対象です。選択範囲と基準メッシュの範囲を合わせてください。対応表を渡すときは、`--anchors` と `--map` のどちらでも元の PMX 全体の頂点番号を使います。`--map` の出力先が選択外にある場合や、同名の材質が複数ある場合は中止します。

同じ位置の別頂点は材質で分離できます。動かす頂点そのものを対象外の材質と共有している場合は、頂点番号を表示して中止します。一緒に動かすならその材質も追加し、独立させるなら元モデルの複製で頂点を分割してください。材質を指定した結果を `--vmd-only` で撮り直すときも同じ対象を指定します。

**材質でパーツを分けられないとき**　パーツ内で互いに離れた数点の対応を `--anchors` で渡します。次の例では `anchors.csv` の 3 組で倍率などを決め、表にない 4 点目も照合し、剛体付きの三角形は補正から除きます。

```sh
dotnet run --project platforms/mmd -- --document artifacts/mmd-example/shape.vlat.json --mesh artifacts/mmd-example/source.kdmesh --model artifacts/mmd-example/physics.pmx --motion artifacts/mmd-example/motion.vmd --camera artifacts/mmd-example/camera.vmd --fit --anchors artifacts/mmd-example/anchors.csv --allow-extra-vertices --output calibrated --dry-run
```

この場合は `--axes x,y,-z --scale 10 --offset 0,10,0` が表示されます。座標の推定には各軸の最小値と最大値を使い、原点が同じ場合は丸めた境界がすべて一致する倍率を優先します。`--map` と `--fit` を併用した場合は、表の全組を推定と変換の両方に使います。`--anchors` は推定専用です。同位置の別パーツを分ける必要がある場合は `--map` を使ってください。撮り直すときは前回と同じ指定を使います。

軸の向きが分からない場合は、`--axes auto --dry-run` を使えます。倍率と原点は指定したまま、符号と軸の順序を組み合わせた 48 通りを調べます。基準メッシュの全頂点（`--map` があれば指定した組）が一致する向きが 1 つに決まると、次回使える `--axes` の値を表示します。表裏を区別できない平面や左右対称のモデルでは決められないことがあります。例のプレートも上下が対称なので、上のコマンド通りに軸を指定してください。判定後も通常の頂点照合を実施します。

頂点数が等しく、差分が一意に決まる場合は、入力と PMX の並びが違っても近接する座標を照合します。顔と体を結合したモデルや UV 分割には `--allow-extra-vertices` を使えます。位置が重なる別パーツも動くため、同じ位置の頂点を区別するときは `--material` または `--map` を使ってください。1 つの元頂点を複数行に指定すると分割先すべてに差分を配ります。複数の元頂点を 1 つの出力に割り当てたり、補正対象を省略したりすることはできません。表の各組の座標も照合します。縮尺の不一致や、符号付きの軸入れ替えで表せない回転はモデル側で解決してください。

近い位置に異なる補正があるときは、別の補正の候補が最近点の 4 倍より遠い場合だけ区別します。距離は XYZ の差の絶対値の最大値です。既定では変換後のパーツの最長辺が許容差の 8 倍を超える場合にこの判定を使い、入力と PMX の頂点を一対一で照合します。`--allow-extra-vertices` を指定した場合は、これまでどおり分割先にも適用します。同位置や距離差が小さい場合は、エラーに出る PMX と基準側の頂点番号を確認し、`--material` や `--map` で対象を指定します。

### 同じモデルに複数のパーツを追加する

顔と髪などを個別の文書で調整した場合は、各文書に別の `--part` を割り当てます。2 回目からは **前回の出力 PMX と VMD の両方**を `--model` と `--motion` に渡します。同じ頂点への補正は加算されるので、重なる部分を動かしたくない場合は `--map` で対象を分けてください。

次の例は上の Example で作った 2 枚のプレートで、左に視点 CSV、右に固定した頭とカメラ VMD を使います。3 回目は右だけを左と同じ視点 CSV で撮り直します。リポジトリのルートから実行します。

```sh
dotnet run --project platforms/mmd -- --document artifacts/mmd-example/shape.vlat.json --mesh artifacts/mmd-example/source.kdmesh --axes x,y,-z --scale 10 --allow-extra-vertices --offset 0,10,0 --part 1 --model artifacts/mmd-example/parts.pmx --poses artifacts/mmd-example/views.csv --output left
dotnet run --project platforms/mmd -- --document artifacts/mmd-example/shape.vlat.json --mesh artifacts/mmd-example/source.kdmesh --axes x,y,-z --scale 10 --allow-extra-vertices --offset 12,10,0 --part 2 --model artifacts/mmd-example/left.pmx --motion artifacts/mmd-example/left.vmd --camera artifacts/mmd-example/camera.vmd --head-position 0,10,0 --output both
dotnet run --project platforms/mmd -- --document artifacts/mmd-example/shape.vlat.json --mesh artifacts/mmd-example/source.kdmesh --axes x,y,-z --scale 10 --allow-extra-vertices --offset 12,10,0 --part 2 --model artifacts/mmd-example/both.pmx --motion artifacts/mmd-example/both.vmd --poses artifacts/mmd-example/views.csv --vmd-only --replace-corrections --output both-retake
```

MMD では `both.pmx` を開き、0 フレームでモデル用の `both.vmd` または `both-retake.vmd` を読み込みます。元のボーンや表情がある場合は最初の変換で `--motion` に指定してください。カメラを変えて全パーツを撮り直すときは、毎回直前の VMD を引き継いでパーツごとに再計算します。

## カメラと頭の位置

`--camera` ではカメラの注視点 XYZ、回転、距離を到着キーの Bézier 曲線ごとに補間します。回転は複数回転を保持し、平行投影では視線の向きを使います。モデルは頭と祖先ボーンの移動・回転から順運動学でワールド姿勢を求めます。モーションがない場合は初期姿勢です。MMD の頭部の正面を −Z、上を +Y として、視点を `--scale` で割って Unity のメートルに戻し、文書の `viewFrame` を適用します。`--axes` と `--offset` はメッシュ変換専用です。

頭または親に IK リンク・付与・固定軸・外部親・物理後変形・動的剛体がある場合や、使用中のボーンモーフが頭部に影響し得る場合は推定を中止します。グループ表情は有効なグループから参照をたどります。頭部を動かすモーフに届かなければ、通常の順運動学と併用できます。

`--head-poses` に `frame,headX,headY,headZ,qx,qy,qz,qw` の見出しと、MMD ワールド座標の頭部原点・ローカルからワールドへの単位クォータニオンを指定できます。指定区間の全フレームが必要です。姿勢の実測値を使う場合や `--head-position` で固定する場合も、モデルの `--motion` は出力に保持します。頭部の指定方法は 1 つだけ選んでください。カメラの外部親やモデルの配置変更がある場合は、下記の最終角度を指定する方法が確実です。

### Blender で評価した頭部姿勢を使う

通常の親子関係なら `--camera` と `--motion` だけで処理できます。頭部が IK などで動き、Blender 上の姿勢を基準にする場合は、[頭部 CSV の書き出し](export_head_poses.py)を使えます。MMD 本体への接続は不要です。

1. Blender で MMD Tools を使い、PMX とモデル用 VMD を**同じ倍率**で取り込みます。元のボーンの初期向きとワールド座標を保ちます。頭ボーンと親の動きを確認し、物理やドライバーが必要ならあらかじめベイクして保存します。モデルとカメラで MMD のフレーム番号をそろえます。
2. Blender のアーマチュア**オブジェクト**名と頭ボーン名を確認します。例ではリポジトリのルートに `scene.blend` を置き、オブジェクトを `Rig`、頭ボーンを `頭` としています。VMD の 0 フレームが Blender の 1 フレームなら `--frame-zero 1` にします。

```sh
blender --background --disable-autoexec scene.blend --python-exit-code 1 --python platforms/mmd/export_head_poses.py -- --armature Rig --bone 頭 --import-scale 0.08 --frame-zero 0 --first-frame 0 --last-frame 120 --output head.csv
```

3. 変換時に `--camera` と `--motion` に加えて `--head-poses head.csv` を指定します。区間を絞る場合は両方のコマンドで同じ `--first-frame` と `--last-frame` を指定します。元の表情やボーンのキーはモデル用 VMD から引き継ぎます。

合成例では、Example が作る `fixed.pmx` と `motion.vmd` を手順 1 で取り込み、書き出した `head.csv` を次のように指定します。

```sh
dotnet run --project platforms/mmd -- --document artifacts/mmd-example/shape.vlat.json --mesh artifacts/mmd-example/source.kdmesh --model artifacts/mmd-example/fixed.pmx --camera artifacts/mmd-example/camera.vmd --motion artifacts/mmd-example/motion.vmd --head-poses head.csv --axes x,y,-z --scale 10 --offset 0,10,0 --output fixed-new
```

`--import-scale` は Blender 上の 1 MMD 単位の長さです。変換ツールの `--scale` は Unity のメートルから MMD への換算に使います。出力は新規 CSV 限定です。ポーズ位置が無効な場合、または頭のワールド変換に拡大縮小・反転・せん断がある場合は停止します。作成した CSV も元のモデル・モーションに合わせて管理してください。

**精度の目安**　Blender 5.3.1 と MMD Tools 4.5.10 で合成例の `tracking.pmx` と `motion.vmd` を取り込み、121 フレーム、補正 605 件を VMD の直接読み込みと比較しました。回転の補間差により重みの最大絶対差は 0.000292 未満でした。取り込み前に元の回転を毎フレームのキーにした別試験では 0.00000012 未満でした。両方で既存の表情キー 3 件は一致しました。

合成例の頭ボーンに Y 軸の固定を加え、同じ軸に沿って回す試験では、CSV を指定すると変換できました。固定軸の有無で出力 VMD がバイト単位で一致し、Windows x64 の変換ツールでも同じ結果でした。出力 PMX、モデル用 VMD とカメラ用 VMD を MMD Tools で開き直すと、121 フレームの補正 605 件と既存の表情 3 件が出力した値と一致しました。

Blender と MMD 本体で IK や物理の結果が違う場合、この CSV には Blender 側の姿勢が入ります。

Blender のみで座標変換と IK などを試験できます。ファイルを開かず、初期シーンにテスト用のアーマチュアを作成します。

```sh
blender --background --factory-startup --python-exit-code 1 --python platforms/mmd/Tests/check_blender_head_poses.py
```

## 視点 CSV

先頭に次の見出しのいずれかを置きます。UTF-8、カンマ区切り、小数点はピリオド、フレームは 0 以上の連番です。開始直前が存在すれば 0 の重みを 1 回入れ、最終フレームでは指定した重みを保ちます。必要なら最後に補正範囲外のフレームを追加してください。

| 見出し | 意味 |
|---|---|
| `frame,yaw,pitch` | 視点の枠を反映した最終角度（度）。右が正の Yaw、上が正の Pitch |
| `frame,x,y,z` | 頭部ローカルのカメラ位置。Unity の軸・メートルで指定 |
| `frame,cameraX,cameraY,cameraZ,headX,headY,headZ,qx,qy,qz,qw` | 共通ワールドのカメラ位置、頭の原点、頭部ローカルからワールドへの単位クォータニオン。Unity の軸・メートルで指定 |

位置を使う場合は文書の `viewFrame` も適用します。メッシュの `--axes` や `--scale` は `--poses` には適用しません。VMD のモーフ補間は直線なので、毎フレーム、ゼロを含めて VLat.Core で求めた値を書きます。

## 制限と検証

PMX は 512 MiB、入力 VMD は 256 MiB、各 CSV は 128 MiB、視点は 50 万フレームまでです。追加モーフ名には 15 バイト以内の ASCII 名を使います。既定では既存名との衝突、位置を特定できない頂点、異なるモデル名の既存 VMD、読み取れないセクションで中止します。モデル名には CP932 で表せる文字を使います。長い名前は VMD の 20 バイトに収まる文字までを記録します。

```sh
dotnet test platforms/shared/Tests
dotnet test platforms/mmd/Tests
```

2026-12-16、MikuMikuDance 9.32 x64 で合成モデルの PMX 2.0・UTF-16LE と PMX 2.1・UTF-8 を入力にした両方の変換結果を検証しました。0～120 フレームの 5 モーフ、各 605 件が VMD と一致しました（表示は小数 4 桁、最大絶対差 0.000050 未満）。0・30・60・90・120 フレームで本体から出力した画像も、入力形式の違う 2 組で一致しました。実モデル全般の互換性は未確認です。

同じ本体でカメラ・頭と親の動き・既存表情を合わせ、次の結果を確認しました。

| 試験 | 結果 |
|---|---|
| カメラの補間 | 121 フレームで本体の表示と比較。位置と距離の差は 0.005 MMD 単位以内、角度は 0.064° 以内。0・15・30・60・90・120 フレームの 640×360 画像で、別計算の投影位置とプレート四隅の画素の距離は 2.27 px 以内 |
| 既存表情と別パーツの物理演算 | 右側の三角形が落下することを確認。剛体の有無で補正と元の表情の表示値が全 726 件一致。頭部自体に物理がかかる場合は実測値が必要 |
| PMM 保存と再読込 | 別プロセスでカメラ 121 フレーム、表情と補正 726 件、カメラ画像 6 枚が一致 |
| `--vmd-only` の撮り直し | 同じ PMX を使ってカメラの回転を変更。補正 605 件中 435 件の表示値が変わり、元の表情は全 121 フレームで同じ値を保持。前の補正入り VMD を `--replace-corrections` で再計算した結果もこの出力とバイト単位で一致 |
| 既存 128 モーフと QDEF | Example の `many21.pmx` を `--qdef-as-bdef4` で変換し、番号幅を自動拡張。128～132 番の補正と元の表情は全 726 件一致。QDEF と BDEF4 の変形の等価性は保証しない |
| 2 パーツの補正 | 視点 CSV とカメラ VMD で駆動した 10 モーフの計 1,210 件が小数 4 桁の表示精度で一致。別の読み込みライブラリで左右の頂点番号と差分、片方だけを撮り直した後の全キーも照合 |

ファイル単位の検査で、`--replace-range` の例の 105 件が全区間を撮り直した場合と一致し、対象外の 503 件とボーンなどのデータが元のバイト列のまま残ることも確認しました。

さらに、Windows x64 用に発行した変換ツールから出力した 3 組を MMD 本体で開き、次の表示値を照合しました。各試験は 0～120 フレームで、元の表情も含みます。すべて小数 4 桁の表示精度で一致しました。

| 入力 | 表示値の数 | 確認したこと |
|---|---:|---|
| カメラとモデルの VMD | 726 | 頭と親の動き、元の表情と 5 個の補正 |
| 材質ごとに分けた 2 パーツ | 1,331 | 材質を指定して転送した重みと、対応点を使った同じ動きの重みが一致 |
| 区間を限定した撮り直し | 726 | 30～50 フレームのうち 63 件だけが変わり、区間内は全区間の撮り直し、区間外は元の表示と一致 |

別途、ローカルの市販 3 モデルから抽出した頂点と三角形で数値試験用 PMX を組み立て、頂点の順序を反転して別パーツを追加しました。独立した読み込みライブラリで合計 27,241 件の位置差分と各 121 フレームの重みを確認しています。`--axes auto` と 6 組の対応点を使った `--fit` は、どちらも 3 例すべてで手動指定と PMX・VMD の全バイトが一致しました。製品に付属する PMX での試験や、実リグの物理再現は含みません。素材は同梱しません。

さらに、同じ 3 モデルのサブメッシュを個別の材質として記録し、別材質の三角形を同じ位置に重ねました。`--material`、`--fit`、`--allow-extra-vertices` の併用で、追加した三角形を動かさず全 27,241 件の位置差分を再現しました。対応点の指定は不要でした。

顔のボーン階層と位置、頂点ごとの上位 4 ウェイト、既存の表情 1 個も使った試験用 PMX を 3 体分作りました。頂点順を反転して原点をずらすと、修正前は 2 体で近い頂点を区別できませんでした。現在は `--fit` だけで 3 体とも一対一で対応し、計 27,449 頂点のウェイトと、ボーン、元の表情の維持を確認しました。手動で変換を指定した場合との位置差分の最大誤差は 0.000000008 MMD 単位未満です。Windows と Linux の推定結果は PMX・VMD ともにバイト単位で一致しました。

この 3 体も MMD 本体に読み込み、同じカメラと頭部モーションで、補正と既存表情の表示を計 726 件照合しました。いずれも小数 4 桁の表示精度で一致しました。試験用にボーン名を統一し、頭部位置をカメラの注視点に合わせています。全身の衣装、元のアバターの物理設定や IK の再現は含みません。

### 全身の中の顔だけを補正する試験

同じ 3 体の Prefab から表示中のスキンメッシュを集め、体、髪、衣装などを含めた試験用 PMX も作りました。各サブメッシュを別材質にし、顔の材質だけを `--material` で指定して `--fit` を使いました。頂点順を反転し、顔が頂点配列の末尾に来るようにしています。

| 入力 | メッシュ | 材質 | ボーン | 全頂点 | 顔の頂点 | 補正が入った頂点 | 顔以外の補正 |
|---|---:|---:|---:|---:|---:|---:|---:|
| 1 | 13 | 14 | 277 | 82,982 | 10,352 | 10,352 | 0 |
| 2 | 13 | 19 | 141 | 70,766 | 9,146 | 9,146 | 0 |
| 3 | 18 | 21 | 289 | 48,933 | 7,951 | 7,743 | 0 |

別の読み込みライブラリで、元の頂点とウェイト、三角形、ボーン、材質、既存表情が出力で保たれていることを確認しました。追加した補正 27,241 件を元の差分から計算した値と比べ、最大誤差は 0.000000006 MMD 単位未満でした。VMD は顔だけの場合と同一で、MMD 本体の各 121 フレームの表示 726 件も一致しました。ここで検査したのは材質の分離と表情の重みです。配布元の全身 PMX、衣装の貫通、IK や物理の再現は未検証です。

リポジトリの `MaterialAtEndOfVertexBuffer` は合成データで 256、65,536、65,537 頂点の場合を試します。PMX の頂点番号が 1、2、4 バイトでも、同じ位置にある別材質に補正が入らないことを再読込まで検査できます。

### 合成データを別のライブラリで確認する

追加の独立検証には Node.js 24 と別の一時フォルダーを使えます。例で作った PMX と VMD の頂点差分と全 605 キーを読み直します。カメラを使う例の `tracking.pmx` を `many21.pmx` に替えて `--qdef-as-bdef4 --output many-new` で生成した場合、下のコマンドの末尾に `artifacts/mmd-example/many-new` を追加すると、既存 128 モーフ、番号幅、4 ボーンの番号とウェイトも検査します。

```sh
npm install --prefix artifacts/mmd-reader --ignore-scripts --no-audit --no-fund babylon-mmd@1.3.0 @babylonjs/core
node platforms/mmd/Tests/verify_example.mjs artifacts/mmd-reader/node_modules artifacts/mmd-example/result artifacts/mmd-example/tracking-new
```

2 パーツの例を 3 回目まで実行した場合は、末尾に `artifacts/mmd-example/both` を加えると撮り直しも含めて検査します。

形式は [PMX のフィールド構成](https://gist.github.com/felixjones/f8a06bd48f9da9a4539f)、[VMD のフィールド構成](https://github.com/dskjal/OpenMMD/blob/main/docs/specification/vmd-specification.md)を参照しました。独立検証に使用する [babylon-mmd](https://github.com/noname0310/babylon-mmd) は変換ツールには同梱していません。
