# テスト

## テストの種類

| 種類 | 内容 | 合格の条件 |
|---|---|---|
| Unity 不要のテスト | JSON Schema、Core の単体テスト（.NET）、.NET Standard 2.1 でのビルド、保存中にプロセスを強制終了する試験、公開前の監査ツールのテスト、保存済みの実験結果の再検査（E0 の単体テストと結果、E1/E2 の判定の再計算を含む） | すべて合格 |
| Unity EditMode | エディタの機能を含む全体のテスト | すべて合格し、`VLat.Core` の行カバレッジが 80% 以上 |
| Unity PlayMode | 実行時の再生（v0.1） | すべて合格し、7 万頂点・20 Layer の評価が 1 フレームあたり中央値 0.3 ms 以下、GC 割り当て 0 |

スクリプトや CI が「NOT RUN」と出したものは、実行していないという意味です。合格には数えません。
配布していないファイル（商用アバターの測定データなど）が必要な検査は、公開版では NOT RUN になります。

## 実行のしかた

### 手元での Unity 一括検証

マージ前など、必要なときに PC を起動して実行します。常駐プロセスや GitHub への Unity 認証情報の登録は不要です。
Windows で Unity Hub にサインインし、Unity 2022.3.62f3 が使える状態にします。Git と Python 3.10 以上を用意し、
対象のブランチに切り替えて変更をコミットしてから、リポジトリのルートで実行します。

```bash
python3 scripts/run_local_unity.py
```

上は WSL の例です。Windows 上のクローンで PowerShell を使う場合は `py -3 scripts/run_local_unity.py` を実行します。
Unity を別の場所に入れた場合は `--unity` に実行環境から見た Unity.exe のパスを渡します。
初回の依存パッケージ取得には Windows 側の Git とインターネット接続が必要です。

- `HEAD` を開始時に固定し、標準プロジェクト、パッケージ、スキーマと判定スクリプトを Windows の一時フォルダに展開します。
  未コミットの編集、手元にだけあるアバター、追加の SDK は含みません。信頼できるコードのコミットで実行してください。
- EditMode、Core 行カバレッジ、PlayMode と CPU・GC の性能試験を [CI と同じ基準](CI_SETUP.md)で確認します。
  すべて合格したときだけ終了コード 0 になります。Unity の実行時間の上限は各モード 30 分です。
- `artifacts/unity-local/<UTC日時>-<コミット先頭10文字>/` に `report.md` と `report.json` を保存します。
  対象コミットの全文と各項目の PASS、FAIL、NOT RUN を確認します。失敗の詳細は `private/` のログと XML に残ります。
  これらの生データにはローカルのパスなどが含まれるため、公開しないでください。
- 一時プロジェクトは通常終了時に削除します。起動エラーなどで残った場合はコンソールに場所を表示します。
  実行後は PC を停止できます。結果は手元の検証記録で、GitHub Actions や VRChat 実機の判定は別に扱います。

### 個別の検査

Unity 不要のテスト（Python 3.10 以降と .NET SDK 10 が必要）:

```bash
python3 -m pip install "jsonschema>=4.10,<5" numpy
python3 scripts/run_license_free_checks.py
```

NumPy がない環境では、E0（Skinning 合成の数理検証）の単体テストが NOT RUN になります。保存済み結果の再検査は NumPy なしで動きます。
.NET SDK がない環境では `--skip-dotnet` を付けます。その場合、.NET のテストは NOT RUN として記録されます。

Unity のテストは、Test Runner（Window > General > Test Runner）か、コマンドラインで実行します。

```bash
Unity -batchmode -projectPath VLatProject -runTests -testPlatform EditMode \
  -testResults artifacts/editmode-results.xml -enableCodeCoverage -debugCodeOptimization \
  -coverageResultsPath artifacts/coverage \
  -coverageOptions "generateAdditionalReports;generateAdditionalMetrics;assemblyFilters:+VLat.Core"
python3 scripts/check_coverage.py artifacts/coverage --assembly VLat.Core --minimum 0.80
```

PlayMode は `-testPlatform PlayMode` にします。

WSL から Windows の Unity を使う場合は、リポジトリとは別の場所にプロジェクトを複製して実行するスクリプトがあります。
`STAGE` は Windows 側の専用の複製先を指す WSL のパスです。あらかじめ `VLatProject/` を置きます。
実行ごとに複製先直下の `Packages/` と `schema/` はソースと同期され、余分なファイルは削除されます。作業中のプロジェクトを指定しないでください。
`--coverage` は EditMode 専用です。再実行するときは別の `--label` を使います。

```bash
python3 scripts/run_editor_1e.py --stage "$STAGE" --label edit --mode EditMode --coverage
python3 scripts/check_coverage.py "$STAGE/results/edit-coverage" --assembly VLat.Core --minimum 0.80
python3 scripts/run_editor_1e.py --stage "$STAGE" --label play --mode PlayMode
```

外観・形状の GPU 検証とデモ（`[Category("Experiment")]`、EditMode に含まれる）は、環境変数 `KAKUDOLL_EXPERIMENT_OUT` を
付けると CSV・画像を書き出します。記録の取り方と判定は [APPEARANCE_GPU_VALIDATION.md](experiments/APPEARANCE_GPU_VALIDATION.md)。

保存中の強制終了の試験は、回数を指定して単独でも実行できます（100 回で 20 秒ほど）。

```bash
dotnet run -c Release --project tests/CoreHarness/SaveCrash/SaveCrash.csproj -- 100
```

## 最新の結果

### 手元での一括実行

2026-12-15、WSL から Windows 11 の Unity 2022.3.62f3（D3D11）を起動し、`b928186` から標準プロジェクトを新規展開した。
EditMode 620/620、Core 行カバレッジ 91.65%、PlayMode 6/6、評価時間の中央値 12.13 µs/frame、GC.Alloc 0 回。
Markdown と JSON の出力、検証用プロジェクトの自動削除を確認した。

### lilToon の同梱文書と Unity の CI 判定

2026-12-15、Windows 11、Unity 2022.3.62f3、D3D11。手元の隔離プロジェクトで実行し、`576503d` の Packages と schema の全ファイルが試験時の SHA-256 と一致することを確認した。

| 構成 | EditMode | PlayMode |
|---|---:|---:|
| 標準 | 620/620 | 6/6 |
| NDMF、lilToon 2.3.4、MA、AAO | 650/650 | 今回は未実施 |

同梱文書の更新、欠落時の復元、配布元にライセンス表示がないときの中断を検証した。
既存の lilToon 検証プロジェクトでも README と MIT の表示が配布元とバイト単位で一致した。
[CI 用の検査](CI_SETUP.md)に上記の XML を渡して全件合格。標準構成で Core 行カバレッジ 91.65%、CPU 中央値 12.11 µs/frame、GC.Alloc 0 回。
GitHub Actions 上の Unity 試験は未確認。

### ローカルのアバターを使った追加試験

2026-12-13、`109a6e2` に文書パスの修正、2 ボーンの局所枠の改善、ビルド報告・試験の追加を適用した作業ツリー。
開発者の [実アバターの確認方法と結果](experiments/LOCAL_AVATAR_STATIC_CHECK.md) は通常の Unity テストと分けて記録する。
3 体 × 4 条件の全件で NDMF の PC 向け処理が完了し、ボーンを回転させたときの位置誤差も含め 12/12 件が合格した。
制作元のデータやビルド報告は配布しない。VRChat クライアントでの [S-1〜S-7](experiments/VRCHAT_STATIC_ROUTE_CHECK.md) は未実施。

| Unity | 追加パッケージ | EditMode 合格 | PlayMode 合格 |
|---|---|---:|---:|
| 2022.3.62f3 | 追加なし（リポジトリの標準構成） | 617/617 | 6/6 |
| 2022.3.62f3 | NDMF、lilToon、MA、AAO | 647/647 | 6/6 |
| 2022.3.22f1 | NDMF、SDK、MA、AAO | 642/642 | 6/6 |

全構成で失敗・スキップ・判定不能は 0 件。標準構成での VLat.Core の行カバレッジは 91.65%。
修正前の PlayMode では `Start_LoadsProjectRelativeDocumentAndBuffer` が `StreamingAssets/Assets/…` の読み込みで失敗。
修正後は全構成で、プロジェクト相対の JSON と隣の bin を読み込み、カメラ角度に対応する BlendShape が適用された。
Unity 不要の検査は 31 件合格、非配布の入力を必要とする 5 件は未実施。Core の 198 件と保存中の強制終了 50 回を含む。
公開用検査では既存の非配布ファイルへのリンクに関する警告が 1 件ある。

### 5 構成での試験

2026-12-13、`feature/vrchat-static-runtime` の `52c6eeb` に[今回の修正](product/REVIEW_2026-12-13.md)を加えた状態で実行。
Windows 11、D3D11、RTX 3060 Ti、Built-in RP、UniVRM v0.128.3。各行は別の一時プロジェクトで、重複する試験がある。
NDMF は 1.15.1、lilToon は 2.3.4、MA は Modular Avatar 1.19.3、AAO は Avatar Optimizer 1.9.25、SDK は VRChat SDK 3.10.5。
MA 入りの検証環境では[保存済みの空の scene を開く](experiments/NDMF_OPTIMIZERS.md)初期化処理を使用した。

| Unity | 追加パッケージ | EditMode 合格 | PlayMode 合格 | VLat.Core 行カバレッジ |
|---|---|---:|---:|---:|
| 2022.3.62f3 | 追加なし（リポジトリの標準構成） | 613/613 | 5/5 | 91.65% |
| 2022.3.62f3 | NDMF、lilToon | 639/639 | 5/5 | 91.65% |
| 2022.3.62f3 | NDMF、lilToon、MA、AAO | 643/643 | 5/5 | 未計測 |
| 2022.3.22f1 | NDMF、SDK | 624/624 | 5/5 | 未計測 |
| 2022.3.22f1 | NDMF、SDK、MA、AAO | 632/632 | 5/5 | 未計測 |

全構成とも失敗・スキップ・判定不能は 0 件。実行時のソースの SHA-256 を照合し、製品のコードが同じであることを確認した。
最適化ツール専用の EditMode 試験と変更履歴は検証の途中で更新し、MA・AAO 入りの両構成で更新後の EditMode 全件を再実行した。
SDK の試験は合成アバターを使った [Editor 内での NDMF の処理](product/NDMF_INTEGRATION.md)。[最適化後の形状の試験](experiments/NDMF_OPTIMIZERS.md)では PC 向けの変形の最大誤差は 0.00373 mm。SDK の Build & Test と製品のクライアントでの動作は未実施。
[Unity 不要の検査と修正前の結果](product/REVIEW_2026-12-13.md#検証の範囲)も参照。

### 「動かす」の性能

NDMF・lilToon を入れた 2022.3.62f3 で合成メッシュを使用した。Renderer は 6 個、各 131,072 頂点、キー 9 個、選択 72,736 頂点、重み付き 84,213 頂点、描画は 256×256。
変形計算と Mesh 更新 64 回で同じ Mesh を再利用した。計測値は CPU 側の経過時間。描画には Camera.Render の呼び出しと待ち時間を含む。GPU 単体の実行時間は未計測。

| 区間 | 回数 | 中央値 | 95 パーセンタイル | メインスレッドの GC.Alloc 回数（中央値） |
|---|---:|---:|---:|---:|
| 変形計算と Mesh 更新 | 64 | 17.95 ms | 19.53 ms | 0（最大も 0） |
| UI のポインタ移動から描画まで | 8 | 25.32 ms | 28.48 ms | 27 |

```bash
python3 scripts/run_editor_1e.py --stage "$STAGE" --label move-large --mode benchmark --profile large --trials 8 --cycles 10
```

## 過去の実行記録

表のコミットはブランチ上の SHA。2026-12-01 の統合（PR #17、rebase merge）で main では別の SHA になった。対応は [COMMIT_MAP.md](experiments/COMMIT_MAP.md)。

| テスト | 実行した場所 | 結果 | 日付・コミット・環境 |
|---|---|---|---|
| Unity 不要のテスト | 手元 | 合格 31 件。配布していないファイルが必要な 5 件は NOT RUN | 2026-12-06、`d03f729`（ブランチ `feature/static-route-head-chop`、静的経路の Head Chop の対策 K-071）と同じ木、WSL2、.NET SDK 10、Python 3.12 |
| Core .NET（NUnit） | 手元 | 195 件すべて合格 | 同上 |
| Unity EditMode（lilToon 2.3.4・NDMF 1.15.1 あり） | 手元 | 610 件すべて合格（Head Chop の対策の 4 件 HC1〜HC4 を含む。[GPU_ROBUSTNESS.md](experiments/GPU_ROBUSTNESS.md) §9） | 2026-12-06、`d03f729`、Windows、Unity 2022.3.62f3、D3D11 |
| Unity EditMode（lilToon・NDMF・Modular Avatar 1.19.3・Avatar Optimizer 1.9.25 あり） | 手元 | 614 件すべて合格 | 同上 |
| Unity PlayMode（lilToon・NDMF あり） | 手元 | 5 件すべて合格 | 同上 |
| VRChat クライアントでの Head Chop の対策（一人称で体が消えないこと） | — | NOT RUN（[確認の手順](experiments/VRCHAT_STATIC_ROUTE_CHECK.md) の S-5） | — |
| Unity 不要のテスト | 手元 | 合格 30 件。配布していないファイルが必要な 5 件は NOT RUN | 2026-12-04、`d61b6f5`（ブランチ `feature/vrchat-static-runtime`、VRChat の静的経路）と同じ木、WSL2、.NET SDK 10、Python 3.12 |
| Core .NET（NUnit） | 手元 | 195 件すべて合格 | 同上 |
| Unity EditMode（lilToon 2.3.4・NDMF 1.15.1 あり） | 手元 | 606 件すべて合格（静的経路の 17 件を含む。SR1・SR2・NC-S1・NC-S2・SR3・SB、ビルドの試験。[GPU_ROBUSTNESS.md](experiments/GPU_ROBUSTNESS.md) §8） | 2026-12-04、`d61b6f5` と同じ木（試験の後に CHANGELOG と文書だけを変えた）、Windows、Unity 2022.3.62f3、D3D11 |
| Unity EditMode（lilToon・NDMF・Modular Avatar 1.19.3・Avatar Optimizer 1.9.25 あり） | 手元 | 610 件すべて合格 | 同上 |
| Unity PlayMode（lilToon・NDMF あり） | 手元 | 5 件すべて合格 | 同上 |
| VRChat クライアントでの静的経路の製品のビルド・NDMF の VRChat platform | — | NOT RUN（[確認の手順](experiments/VRCHAT_STATIC_ROUTE_CHECK.md)） | — |
| Unity 不要のテスト | 手元 | 合格 30 件（P3・P4 の実機診断の試験、GPU の頑健性、形式 0.5 の Schema を含む）。配布していないファイルが必要な 5 件は NOT RUN | 2026-12-04、`af6e584`（ブランチ `integrate/audit-2026-12`、監査の修正 W1〜W10 の統合）、WSL2、.NET SDK 10、Python 3.12 |
| Core .NET（NUnit） | 手元 | 195 件すべて合格 | 同上 |
| Unity EditMode（lilToon 2.3.4・NDMF 1.15.1 あり） | 手元 | 589 件すべて合格。統合の前の W10 の 567 件・W7 の 535 件の試験がすべて含まれることを名前で確かめた | 2026-12-04、`af6e584` と同じ木、Windows、Unity 2022.3.62f3、D3D11 |
| Unity EditMode（lilToon・NDMF・Modular Avatar 1.19.3・Avatar Optimizer 1.9.25 あり） | 手元 | 593 件すべて合格 | 同上 |
| Unity PlayMode（lilToon・NDMF あり） | 手元 | 5 件すべて合格 | 同上 |
| Unity 不要のテスト | 手元 | 合格 24 件（v0.4 Schema と、v0.4・lilToon の検証結果の再判定を含む）。配布していないファイルが必要な 5 件は NOT RUN | 2026-12-01、`87c8727`（ブランチ `feature/v0.4-editing-and-integrations`）、WSL2、.NET SDK 10、Python 3.12 |
| Core .NET（NUnit） | 手元 | 185 件すべて合格（v0.4 の形式・Pitch の格子・移行の見通しを含む） | 同上 |
| Unity EditMode | 手元 | 506 件すべて合格（lilToon・NDMF のない環境。lilToon・NDMF の試験はコンパイルされない） | 2026-12-01、`87c8727`、Windows、Unity 2022.3.62f3、D3D11 |
| Unity EditMode（lilToon 2.3.4・NDMF 1.15.1 あり） | 手元 | 520 件すべて合格（lilToon の L0〜L5 13 件、NDMF の Generic platform 1 件を含む） | 同上 |
| Unity PlayMode | 手元 | 5 件すべて合格（v0.1 Runtime 4 件と、`KakudollViewDependentPlayer` を実フレームで Pitch の格子・Pitch の texture トラックで動かす 1 件）。lilToon・NDMF ありの環境でも 5 件合格 | 同上 |
| Unity EditMode・PlayMode | GitHub Actions | NOT RUN（Unity のライセンスを設定していない） | — |
| VRChat クライアント・Modular Avatar・Avatar Optimizer・lilToon 1.x・URP | — | NOT RUN | [ROADMAP](product/ROADMAP.md)、[Capability Matrix](product/CAPABILITY_MATRIX.md) |
| Unity 不要のテスト | 手元 | 合格 22 件（v0.3 Schema、外観 GPU 検証 2 回分の再判定を含む）。配布していないファイルが必要な 5 件は NOT RUN | 2026-11-26、`feature/view-dependent-runtime-and-tracks`、WSL2、.NET SDK 10、Python 3.12 |
| Core .NET（NUnit） | 手元 | 164 件すべて合格（外観トラック 15 件、移行の見通し 2 件を含む） | 同上 |
| Unity EditMode | 手元 | 461 件すべて合格（外観トラック・モジュール画面・CPU 適用器・GPU 検証・デモを含む）。この回はカバレッジを測っていない | 2026-11-26、`f8482f2`、Windows、Unity 2022.3.62f3、D3D11 |
| Unity PlayMode | 手元 | 4 件すべて合格（v0.1 Runtime の回帰）。新しい `KakudollViewDependentPlayer` の実フレームの試験はない（NOT RUN） | 同上 |
| Unity 不要のテスト | 手元 | 合格（配布していないファイルが必要な 5 件は NOT RUN） | 2026-11-22、`20a9449`、WSL2 Ubuntu 24.04、.NET SDK 10.0.115、Python 3.12 |
| Unity 不要のテスト | GitHub Actions | 合格 | push と Pull Request のたびに実行 |
| Unity EditMode | 手元 | 413 件すべて合格。`VLat.Core` の行カバレッジ 90.82% | 2026-11-22、`20a9449`、Windows 11 Pro、Unity 2022.3.62f3、D3D11 |
| Unity PlayMode | 手元 | 4 件すべて合格。評価は中央値 11.71 µs/フレーム、GC 割り当て 0 | 同上 |
| Unity EditMode・PlayMode | GitHub Actions | NOT RUN（Unity のライセンスを設定していない） | — |
| 履歴の監査（Gitleaks など） | GitHub Actions | 合格 | push と Pull Request のたびに実行 |
| 新しいプロジェクトへの導入と削除 | 手元 | 合格（GitHub の URL、ローカルの Git リポジトリ、ローカルパスの 3 通り） | 2026-11-22、`d8c1daa`・`20a9449`、Windows 11、Unity 2022.3.62f3、UniVRM v0.128.3 |
| Unity 不要のテスト | 手元 | 合格（配布していないファイルが必要な 5 件は NOT RUN） | 2026-11-26、`0b4d036`（ブランチ `spike/keyform-gpu-feasibility`）、WSL2 Ubuntu 24.04、.NET SDK 10.0.115、Python 3.12.3、NumPy 1.26.4 |
| Unity EditMode・PlayMode（製品コードは未変更での回帰確認） | 手元 | EditMode 415 件、PlayMode 4 件すべて合格。評価は中央値 16.58 µs/フレーム、GC 割り当て 0 | 2026-11-26、`0b4d036`、Windows 11、Unity 2022.3.62f3、D3D11 |
| E0 Skinning 合成の数理検証（NumPy） | 手元 | 事前登録の 17 判定を記録（PASS 10、FAIL 1、予測どおり 3 など。[記録](experiments/SKINNING_METHOD_COMPARISON.md)） | 2026-11-26、WSL2 Ubuntu 24.04、Python 3.12.3、NumPy 1.26.4 |
| E1・E2・C3 Unity GPU 最小実験 | 手元 | PASS 29、FAIL 5、NOT RUN 2 など（[記録](experiments/KEYFORM_GPU_MIN.md)） | 2026-11-26、Windows 11、Unity 2022.3.22f1、D3D11、RTX 3060 Ti、Editor と Windows Player |
| VRChat クライアント・HMD | — | NOT RUN | [ROADMAP](product/ROADMAP.md) の段階 5、[手順書](experiments/VRC_CLIENT_SESSION_GUIDE.md) |

GitHub Actions の結果は、各 run の Job Summary にある「Release readiness」の表で確かめられます。

結果を書き足すときは、日付・コミット・OS・Unity のバージョン・実行した場所を書いてください。
手元で合格したテストを、CI で合格したように書かないでください。
