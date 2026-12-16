# CI の設定

CI は `.github/workflows/ci.yml` にあり、`main` への push、Pull Request、手動実行で動きます。
テストの内容と実行方法は [TESTING.md](TESTING.md) を見てください。

ライセンスファイルや認証情報は、リポジトリにコミットしないでください。

## 当面の運用

通常の開発では GitHub Actions が Unity 不要の検査と履歴監査を担当し、マージ候補の Unity 試験は
[手元での一括検証](TESTING.md#手元での-unity-一括検証)で行います。PR には手元で実行したこと、対象 SHA、結果と未実施項目を記載します。
ローカルの PASS で Actions の NOT RUN や公開判定を上書きしません。

## ジョブ

| ジョブ | 内容 |
|---|---|
| `license-free` | Unity 不要のテスト（常に実行） |
| `unity-license` | Unity のライセンスの Secret が設定されているかを確かめる。値は出力しない |
| `editmode` | EditMode の NUnit XML を検査し、`VLat.Core` の行カバレッジ 80% 以上を確認 |
| `playmode` | PlayMode の NUnit XML を検査し、評価時間の中央値 300 µs/frame 以下、GC.Alloc 0 回を確認 |
| `public-history-audit` | 全履歴を取得し、Gitleaks と `check_public_export.py --git-history` で秘密情報や公開しないファイルを探す（常に実行） |
| `release-readiness` | 上の結果を PASS / FAIL / NOT RUN で一覧にする（常に実行） |

Unity の Secret がないとき（fork からの Pull Request を含む）、`editmode` と `playmode` は skipped になります。
skipped は合格ではありません。`release-readiness` は NOT RUN と表示し、「公開準備: NOT READY」とします。

## Unity のテストを CI で動かす

`Settings > Secrets and variables > Actions` で、次のどちらかを Secret に登録します。

| ライセンス | 登録する Secret |
|---|---|
| Personal | `UNITY_EMAIL`、`UNITY_PASSWORD`、`UNITY_LICENSE`（`.ulf` の中身） |
| シリアル番号を使うライセンス | `UNITY_EMAIL`、`UNITY_PASSWORD`、`UNITY_SERIAL` |
| Floating license server | `UNITY_LICENSING_SERVER` |

Personal の場合、`UNITY_LICENSE` には手元で Unity 2022.3.62f3 をアクティベートしたときの `.ulf` ファイルの中身を、書き換えずに入れます
（Windows では `C:\ProgramData\Unity\Unity_lic.ulf` など）。

登録したら Actions → CI → Run workflow で実行し、`Unity license preflight` の Job Summary で選んだ方式に必要な項目が `true` になっていること、
`Unity EditMode` と `Unity PlayMode` が動くことを確かめます。手順の詳細は [GameCI のドキュメント](https://game.ci/docs/github/activation) にあります。

Secret の値は、ログや Issue、Pull Request に貼らないでください。

## 実行した試験の確認

[Unity の結果検査](../scripts/check_unity_results.py) は、GameCI の [Linux 用スクリプト](https://github.com/game-ci/unity-test-runner/blob/fa6ced25861c16ef56187828c43f76d00df43a23/dist/platforms/ubuntu/run_tests.sh#L185-L187) が作る
`<platform>-results.xml` を読みます。対象のテストアセンブリ、実行モード、実際に合格した件数を確認します。
結果の欠落、0 件、スキップ、判定不能、失敗はジョブの失敗になります。

PlayMode は `VlatRuntimePerformanceTests` の性能試験が実行され、CPU と GC の計測値が残っていることも確認します。
性能パッケージを更新するときは `##performancetestresult2` の出力形式を確認してください。
EditMode では対象パッケージの行データを持つ Cobertura レポートを 1 件だけ受け付けます。
成功時は件数・性能・カバレッジを各ジョブの Summary に記録します。

手元の XML でも同じ判定を実行できます。

```bash
python3 scripts/check_unity_results.py EditMode "$EDIT_XML"
python3 scripts/check_unity_results.py PlayMode "$PLAY_XML"
python3 scripts/check_coverage.py "$COVERAGE_DIR" --require-package --minimum 0.80
```

## リポジトリ変数

`Settings > Secrets and variables > Actions > Variables` で設定します。

| 変数 | 用途 | 未設定のとき |
|---|---|---|
| `VLAT_PUBLIC_AUTHOR_EMAILS` | [作者メールの許可](PUBLIC_DISTRIBUTION.md#作者メールの許可)で使う公開承認済みのアドレス（カンマ区切り） | 作成者欄のメール検査が NOT RUN になる。メッセージとファイルの検査は続ける |
| `VLAT_REQUIRE_UNITY_TESTS` | `true` にすると、Unity の Secret がないときに CI を失敗させる | 警告だけ出す |

リポジトリ変数の値はログに表示されます。メールアドレスをログにも出したくない場合は、同じ名前の Secret にして、`ci.yml` の `vars.` を `secrets.` に変えてください。

`VLAT_REQUIRE_UNITY_TESTS` を `true` にすると、fork からの Pull Request も失敗します。外部からの Pull Request を受け付けるあいだは設定しないでください。

## 公開前・リリース前の確認

Actions → CI → Run workflow で `release_check` にチェックを入れて `main` を実行します。
このときは PASS 以外が 1 つでもあると `release-readiness` が失敗します。この実行が通るまでは、公開やリリースの準備ができたとは扱いません。
[#1](https://github.com/marc2825/Kakudoll/issues/1) の確認には、対象 SHA、実行 URL、各モードの件数、カバレッジ、性能値、READY の判定を残します。

普段の push と Pull Request では、NOT READY は警告になるだけです。

## 固定しているバージョン

- Unity 2022.3.62f3、UniVRM v0.128.3（VRChat の実験で使った Unity 2022.3.22f1 とは別）
- `game-ci/unity-test-runner` v4.3.2（commit `fa6ced25861c16ef56187828c43f76d00df43a23`）
- `actions/checkout@v7`、`actions/setup-python@v7`、`actions/setup-dotnet@v6`、`actions/cache@v6`、`actions/upload-artifact@v7`
- Gitleaks 8.30.1（ダウンロードしたファイルを SHA-256 で照合してから使う。誤検知の除外は `.gitleaks.toml`）
- runner は `ubuntu-24.04`
- .NET SDK 10.0.x、Python 3.12、`jsonschema>=4.10,<5`

workflow の既定の権限は `contents: read` です。Unity のジョブだけが、テスト結果を表示するために `checks: write` を持ちます。
