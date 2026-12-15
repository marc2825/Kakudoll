# Kakudoll から Unreal Engine 5 へ

Unity で作った角度ごとの形状を、同じモデルの Skeletal Mesh に移すための試作です。**元アセットの複製の LOD 0** に [Morph Target](https://dev.epicgames.com/documentation/unreal-engine/morph-target-previewer?lang=en-US) を作り、Actor ごとに 1 台のカメラを基準に再生します。すでに同じ頂点差分の Morph Target がある場合は、再生だけでも使えます。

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

- 位置の照合は各軸 0.001 cm 以内です。頂点の並べ替え、分割、差分が等しい同位置の頂点を扱えます。両側の全頂点の対応を検査します。対象外のパーツが結合されたメッシュには分割などの事前作業が必要です。
- 同じ位置の頂点で補正が異なる場合、座標が合わない場合、同名のモーフがある場合は複製を作る前に止めます。すでに処理した複製を再入力しないでください。
- 上限は基準 20 万頂点、UE 側 100 万頂点、16 キー、Pitch 4 段、入力 24 MiB です。極端に頂点が密集する場合や、ごく小さい差分がメッシュの再構築で落ちる場合があります。縮尺とビルド設定を確認してください。

## 再生

1. Actor の Skeletal Mesh に複製を設定して、**Kakudoll Component** を追加します。`Profile` にプロファイル、`Target Mesh` に対象を指定します。未指定時は同じ Actor で最初に見つかった Skeletal Mesh Component を使います。
2. `Head Socket` に頭部のボーンまたはソケットを設定します。UE ローカルの +X を正面、+Y を右、+Z を上とします。ボーンの軸が違うときは、元の頭部と同じ基準になるようソケットを用意します。頭部の座標に文書の `viewFrame` を適用します。視点の軸と原点にはメッシュ変換の引数を流用しません。
3. `Follow Camera` が有効だと、`View Camera` に指定した Camera Component の位置を使います。空欄ならローカルプレイヤー 0 のカメラマネージャーを使います。再生中にカメラを正面、側面、補正範囲外へ移し、元の形に戻ることを確認します。
4. 手動で更新する場合は `Follow Camera` をオフにし、Blueprint から `Apply Camera Position`（ワールド位置）または `Apply Angles`（視点の枠を反映済みの Yaw / Pitch、度）を呼びます。`Release Morphs` で解除します。

モーフは `SetMorphTarget` を使い、次のメッシュ評価に反映されます。自動更新は `PostUpdateWork` で行うため、タイミングによっては 1 フレーム遅れます。範囲外・無効化・対象の変更・参照切れでは、自分が書いた値が残っているモーフだけ以前の値に戻します。ほかのシステムで同じ名前を同時に動かすことは避けてください。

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

既定では NullRHI で実行します。`--skin` を追加すると Direct3D 11 を有効にして、CPU スキニング後の全頂点の位置まで比較します。初回はシェーダーのコンパイルに時間がかかります。

UE 5.8.4 で両構成とも 4 件のテストを実行しました。合成した 4 プロファイルの計 572 視点で VLat.Core の重み・位置差分と比較します。エンジン付属のテスト用メッシュをメモリ上で複製し、モーフの再構築、カメラ移動後の重み、補正の解除も検査します。`--skin` では正面・斜め・背面で移動量がそれぞれ 0.5 cm・0.25 cm・0 cm になることを確認しました。

この検証環境では開始前に `LogAutomationTest: Error: Condition failed` が 19 件出ます。プラグインを無効にして起動した場合も同じ件数でした。4 件それぞれの `Report/index.json` の結果と終了コードを確認しています。パッケージ化したゲーム、実アバターの描画、複数 LOD、鏡や両眼など同時に複数の視点を使う場面は未検証です。
