# Kakudoll から Unreal Engine 5 へ

Unity で作った角度ごとの形状を、同じモデルの Skeletal Mesh に移すための試作です。**元アセットの複製の各 LOD** に [Morph Target](https://dev.epicgames.com/documentation/unreal-engine/morph-target-previewer?lang=en-US) を作り、Actor ごとに 1 台のカメラを基準に再生します。すでに同じ頂点差分の Morph Target がある場合は、再生だけでも使えます。

## 導入と変換

1. Windows の UE 5.8 用 C++ プロジェクトを用意し、エディターを閉じます。リポジトリ内の `platforms/ue5/Kakudoll` フォルダーをプロジェクトの `Plugins` へコピーします。`Plugins/Kakudoll/Kakudoll.uplugin` があることを確認し、プロジェクトファイルを再生成して Development Editor をビルドします。プラグインを有効にします。
2. [Unity からの基準メッシュの出力](../shared/README.md)に沿って `.kdmesh`、`.vlat.json` と対応する `.vlat.bin` を用意します。対象パーツの元と同じ形状の Skeletal Mesh も UE に用意します。
3. .NET SDK 10 でリポジトリのルートから実行します。出力ファイル名は未使用のものにします。

```sh
dotnet run --project platforms/ue5/Compiler -- face.vlat.json source.kdmesh face.kdu
```

4. Content Browser の Import から `face.kdu` を読み込みます。Kakudoll Profile ができます。**プロファイルと元の Skeletal Mesh の 2 つ**を選択して、レベルエディターの **Tools > Kakudoll - Create Morph Mesh** を実行します。
5. プロファイルと同じ場所にできる `_Kakudoll` 付きの複製を開きます。Morph Target のプレビューで `KD_View_00` などの形状、左右と大きさ、以前からある表情を確認します。確認後にプロファイルと複製を保存します。再構築に失敗した場合はその複製を保存せず、インポート設定や差分の大きさを見直します。

**素材の管理**　`.kdu` とエディター用のプロファイルには元の頂点位置と変形データが含まれます。変換を許可された素材だけを使用し、複製を含めて元データと同じ範囲で管理してください。実行時モジュールは元ファイルと .NET を使いません。プロファイルの入力バイト列は `WITH_EDITORONLY_DATA` に限定しています。

### メッシュの軸・単位

既定は `--axes z,x,y --scale 100 --offset 0,0,0` です。Unity のバインド時の座標 (x, y, z) を UE の (100z, 100x, 100y) cm に変換します。インポート時の変換に合わせ、各軸を符号付きで 1 回ずつ指定できます。正の倍率を掛けた後の位置だけに `--offset` を足します。法線差分や外観を含む文書は、位置だけを使う `--geometry-only` の指定が必要です。

- 位置の照合は各軸 0.001 cm 以内です。頂点の並べ替え、分割、差分が等しい同位置の頂点を扱えます。既定では両側の全頂点の対応を検査します。
- 顔のデータを体と結合したメッシュに移すときは、複製を作る前にプロファイルの **Allow Extra Vertices** をオンにします。基準データの全頂点に対応が必要です。UE 側だけにある位置の頂点は動かしません。同じ位置の別パーツも補正されるため、意図せず重なる部分があれば事前に分割してください。
- 近い位置に異なる補正の候補がある場合は、他の候補との距離が最近点までの距離の 4 倍を超える場合に限り最近点を採用します。距離には XYZ の差の絶対値の最大値を使います。同じ位置に異なる補正がある場合、座標が合わない場合、同名のモーフがある場合は複製を作る前に止めます。すでに処理した複製を再入力しないでください。
- 上限は基準 20 万頂点、UE 側 100 万頂点、16 キー、Pitch 4 段、入力 24 MiB です。極端に頂点が密集する場合や、ごく小さい差分がメッシュの再構築で落ちる場合があります。縮尺とビルド設定を確認してください。

### LOD 切り替え

独立して読み込んだ LOD はそれぞれ頂点位置を照合します。UE が上位の LOD から生成する場合は、複製側の **Remap Morph Targets** を有効にして UE の簡略化処理に引き継ぎます。Skeletal Mesh Simplifier を無効にしている場合や、手作りした LOD で対象パーツの位置が変わる場合は元の構成を確認してください。どこかの LOD で補正が欠落したときは、その LOD を表示して中止します。

補正前と各キーの頂点が入るように複製の境界を拡張します。元アセットや既存の余白は維持します。モーションや併用する表情でこれを超える変形がある場合は、実際のポーズでも境界を確認してください。

## 再生

1. Actor の Skeletal Mesh に複製を設定して、**Kakudoll Component** を追加します。`Profile` にプロファイル、`Target Mesh` に対象を指定します。未指定時は同じ Actor で最初に見つかった Skeletal Mesh Component を使います。
2. `Head Socket` に頭部のボーンまたはソケットを設定します。UE ローカルの +X を正面、+Y を右、+Z を上とします。ボーンの軸が違うときは、元の頭部と同じ基準になるようソケットを用意します。頭部の座標に文書の `viewFrame` を適用します。視点の軸と原点にはメッシュ変換の引数を流用しません。
3. `Follow Camera` が有効だと、`View Camera` に指定した Camera Component の位置を使います。空欄ならローカルプレイヤー 0 のカメラマネージャーを使います。再生中にカメラを正面、側面、補正範囲外へ移し、元の形に戻ることを確認します。
4. 手動で更新する場合は `Follow Camera` をオフにし、Blueprint から `Apply Camera Position`（ワールド位置）または `Apply Angles`（視点の枠を反映済みの Yaw / Pitch、度）を呼びます。`Release Morphs` で解除します。

自動更新は `PostUpdateWork` で実行します。`SetMorphTarget` に加え、変わった重みをそのフレームの描画にも反映します。範囲外・無効化・対象の変更・参照切れでは、自分が書いた値が残っているモーフだけ以前の値に戻します。並列アニメーション評価中に手動更新した場合は UE の通常の評価に任せます。ほかのシステムで同じ名前を同時に動かすことは避けてください。

**UE 5.8.4 / D3D11 での推奨設定**　Project Settings の **Support Compute Skin Cache** を有効にし、対象の LOD で Skin Cache Usage を許可してください。必要に応じて再起動とシェーダー再コンパイルを行います。無効だと、初めて補正を有効にした次のフレームで重みを変えたときに直前の形状が 1 フレーム残る現象を確認しました。プラグインはプロジェクト設定を変更しません。Blueprint の `Is Skin Cache Allowed` で設定を確認できます。開発用のゲームでは無効時にログに一度案内します。実行時の GPU メモリ確保までは保証しません。

### 既存のモーフを使う場合

Miscellaneous > Data Asset で Kakudoll Profile を選び、`Grid` の支持区間とその内側の `Yaws` を昇順で入力します。縦方向も使う場合は `Pitches` とその区間を設定します。`Morph Names` は Pitch の低い段から各段の Yaw 順に並べ、空のキーには `None` を指定します。同じモーフ名を複数のキーで使うことはできません。`Linear` を有効にするとキーの間だけ直線補間になります。支持区間の端ではどちらの方式でも滑らかに 0 に戻ります。

## 検証

UE を使わない変換試験はリポジトリのルートで実行できます。

```sh
dotnet test platforms/shared/Tests
dotnet test platforms/ue5/Tests
```

Windows で UE 5.8、C++ のビルド環境、.NET SDK 10、Python 3 を使う場合は、次のコマンドで隔離したプロジェクトを作成し、Win64 Development Editor と Game をビルドして [UE の自動テスト](https://dev.epicgames.com/documentation/en-us/unreal-engine/run-automation-tests-in-unreal-engine) を実行します。

```sh
python platforms/ue5/test_ue5.py --game
```

UE の場所は `--engine` で Engine フォルダーを指定できます。WSL からは `python3 platforms/ue5/test_ue5.py --game --temp /mnt/c/Temp` のように、Windows ドライブにある書き込み可能な既存フォルダーを指定します。`--keep` を付けると成功後もプロジェクトと Report を残します。失敗時は先頭に表示した場所のログを確認してください。

既定では NullRHI で実行します。`--skin` を追加すると Direct3D 11 を有効にして、CPU スキニング後の全頂点の位置まで比較します。`--package` は Game のビルドも含みます。初回はシェーダーのコンパイルに時間がかかります。

```sh
python platforms/ue5/test_ue5.py --skin --package
```

UE 5.8.4 で 5 件のテストを実行します。合成した 4 プロファイルの計 572 視点で VLat.Core の重み・位置差分と比較します。エンジン付属のテスト用メッシュをメモリ上で複製し、モーフの再構築、カメラ移動後の重み、補正の解除も検査します。`--skin` では 3 段階の LOD で正面・斜め・背面の移動量がそれぞれ 0.5 cm・0.25 cm・0 cm になることを確認しました。

テストではプロファイルとメッシュを一時保存し、別のエディタープロセスで開き直して同じ検査を繰り返します。ローカライズされたログと英語の固定文を比較する UE の起動テストで 19 件のエラーが出たため、テストプロセスだけ `-language=en` を指定します。テストを無効化せず、起動中の自動テストエラーも失敗として検出します。

`--package` は保存済みの 2 アセットを Cook し、Win64 Development の実行ファイルを起動します。視点入力とは別の固定カメラから 1024×1024 の深度を取得します。3 段階の LOD を切り替えながら 21 フレームで変位を照合し、誤差は最大 0.31 px 未満でした。被写体が画面端で切れた場合も試験を失敗とします。

ローカルの市販モデル 3 体でも Unity から書き出した顔の位置差分を同じモデルの FBX から読み込んだ全身のメッシュに追加しました。3 体すべてで元の Morph Target 名と各モーフの差分件数を保持しました。この検証では `--axes -x,-y,z --scale 100` と **Allow Extra Vertices** を使用しました。モデルとインポート設定により軸は変わります。素材は同梱しません。実アバターのパッケージ版での長時間描画、鏡や両眼のように複数の視点を同時に使う場面は今後の検証対象です。
