# VRChat の静的経路の確認の手順（開発者本人が行う作業）

状態: **未実施**。製品のビルド（静的経路、K-070）を VRChat Desktop で確かめるための手順。判定の基準は確認の前に書いた（この文書の §3）。
これまでの P3・P4 は診断用の card の Shader での確認で、製品の Shader と製品のビルドはまだ VRChat クライアントで動かしていない。
**ログイン、Build & Test、VRChat での操作は人が行います。Upload はしません**（Build & Test は自分にしか見えません）。

## 記録の取り方

[実機チェック表](VRCHAT_CHECKLIST.html) を手元に保存してブラウザで開きます。初回は「初回 Desktop」の 8 件を確認し、
髪・耳・小物を補正した場合は「髪・表情・衣装」の S-7 も確認します。§3 の S-1〜S-7 が製品の基本判定です。
HMD、別の観測者、P4 の診断など、条件が整っていない項目は未実施のまま残します。

条件ごとに JSON を保存し、再開時は「記録を開く」を使います。自動保存や外部への送信はありません。
報告用テキストにもメモが含まれます。モデル名や個人情報を入力せず、出力したファイルは手元に保管してください。

## 0. 準備するもの

| もの | 確認方法 |
|---|---|
| Unity 2022.3.22f1 と、VRChat SDK（Avatars）3.10.5 以上が入った**確認用の複製**のプロジェクト | 元のプロジェクトは変えない。Material Contacts は使わないので 3.10.6 以上でなくてよい |
| NDMF（1.10.0 以上。一般 Unity では 1.15.1 で試験） | VCC の Manage Project に出る |
| lilToon 2.3.4（アバターが lilToon なら） | 同上 |
| このリポジトリの `Packages/jp.vlat.core`（ブランチ `feature/vrchat-static-runtime` 以降） | 確認用のプロジェクトの Packages に置く |
| 自分の試験用アバター | ローカルの Build & Test だけで使う。アバターの名前・ID・画像は記録しない |
| VRChat（PC、Desktop） | — |

## 1. 試験用の文書を作る

[ローカルの比較シーンを生成した場合](LOCAL_AVATAR_STATIC_CHECK.md)は、同じ番号の A と B を一つずつ開き、§2 から進めます。
揺れる部位には C と D も使います。A は補正なしで、Kakudoll のビルド報告は出ません。

1. 確認用のプロジェクトで、アバターに `Kakudoll View-Dependent Player` を付け、Kakudoll Editor で文書を作る。
2. 確かめやすいように、**形状と外観の両方**を入れる。例: Yaw 60° で前髪か顎の頂点を 1〜2 cm 動かす（形状）、Yaw −60° で主色を変える（外観）。
   PhysBone の付いた髪を編集した場合は §3 の S-7 も確かめる。
3. Player の Build Runtime は GPU でも CPU でもよい（VRChat では常に静的経路で焼く）。

## 2. ビルドする（PC）

1. Build Settings のビルド先が PC（Windows）であることを確かめる。
2. VRChat SDK の Control Panel で、アバターの検査にエラーがないことを確かめる。
3. **Build & Test** を押す。ビルドの後、Console に `Kakudoll（NDMF ...）: ... 件の文書、外したコンポーネント ... 件（VRChatの静的経路。VRChatクライアントでの確認は未実施）` が出る。
4. `Library/Kakudoll/BuildReports/` の最新の報告（JSON）で次を見る（報告はリポジトリに入れない）:
   - `route` が `vrchat-static`、Player の `runtime` が `gpu-static`、`errors` が空
   - `gpu.headSource` が `object-matrix`、`gpu.geometryMethod` が `normal-length`
   - `gpu.localFrameVertices` のうち `gpu.localFrameBlendedVertices` が 1 以上なら、S-7 で複数のボーンの境界に注目する
   - `gpu.staticRenderers`: rootBone を `Head/Kakudoll Head Frame` にした Renderer と bounds の前後の大きさ（体の Mesh だと大きくなる）
   - `headFrames`: `…/Head/Kakudoll Head Frame: VRCHeadChop（scaleFactor 1、AlwaysApply）、PhysBoneの除外に追加 … 件`（K-071。`VRCHeadChop なし` なら一人称で体が消えることがある）
   - `warnings`（bounds が大きくなる警告、対象外の Renderer など）

## 3. VRChat Desktop で確かめる（事前に決めた判定）

Build & Test のアバターに切り替え、鏡のあるワールドで行う。各項目を PASS・FAIL・未実施で記録する。

| ID | 確かめること | PASS の条件 |
|---|---|---|
| S-1 | アバターの表示 | ピンク（Shader のエラー）や欠けがなく、元の見た目で表示される |
| S-2 | 鏡の前で、自分（アバター）を正面から横へ回して見る | 作った角度の近くで形状と外観の変化が見え、角度に沿って滑らかに変わり、支持区間の外では元に戻る |
| S-3 | アバターのスケールを変える（ワールドや設定で変えられる場合） | 形状の変化がアバターと一緒に大きさを変える（変化だけが取り残されない・縮まない） |
| S-4 | 手持ち Camera で、変化が出る横の角度から写真を撮る | 写真の中の変化が、自分の目ではなく Camera の位置から見た角度に合っている |
| S-5 | 一人称で体を見下ろす（Head Chop 中）。体と顔が同じ Mesh のアバターだと確かめやすい | 体が消えない（K-071 の Head Frame が効いている）。体が崩れない。視点の近くに余計な形が出ない |
| S-6 | 鏡の中で体が画面の端に来るように動く | 体が早く消えない（bounds によるカリングの確認） |
| S-7 | PhysBone の付いた髪・耳・小物を編集した場合、頭を左右に振り、止めた直後も見る | 編集した頂点が揺れに追従し、ボーンの境界が裂けない。静止後にずれが残らない |

写真と画面は**リポジトリに入れない**（ワールドや他人の情報が写るため）。記録するのは各項目の判定と、気づいたこと（数値があれば数値）だけ。

## 4. Android・iOS（任意）

ビルド先を Android にしてビルドだけ行う（Upload しない）。Console に「VRChatのAndroid・iOS向けのアバターは独自のShaderを使えないため、Kakudollのコンポーネントを外しました」と出て、
報告の `route` が `vrchat-strip` になることを確かめる。

## 5. 結果

未実施（2026-12-04 時点）。実施したら、日付・VRChat のビルド番号・SDK の版と、§3 の表の判定をここに書く。
