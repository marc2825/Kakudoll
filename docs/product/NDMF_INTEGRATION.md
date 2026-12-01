# NDMF 統合（非破壊のアバタービルド）

2026-12-01。状態: **一般 Unity（NDMF の Generic platform）で実装・検証**（NDMF 1.15.1、Unity 2022.3.62f3）。
VRChat の platform では Kakudoll のコンポーネントを外すだけ（視点依存の効果は含めない）。VRChat SDK を入れた環境での確認は NOT RUN。決定: K-060。

## 1. 構成

| 部分 | 場所 | NDMF がないとき |
|---|---|---|
| ビルドの処理（非破壊） | `Editor/Build/KakudollAvatarBuild.cs`（`VLat.Editor`） | 使える（試験 `KakudollAvatarBuildTests`） |
| NDMF の plugin | `Editor/NDMF/KakudollNdmfPlugin.cs`（`VLat.Editor.NDMF`、`nadena.dev.ndmf` 1.10.0 以上があるときだけコンパイル） | コンパイルされない。一般 Unity の機能（Editor・CPU Runtime・GPU Compiler）はそのまま使える |
| 試験 | `Tests/EditMode/Integrations/Ndmf/`（NDMF があるときだけ） | NOT RUN |

plugin は `jp.vlat.kakudoll`、`[RunsOnAllPlatforms]`、`BuildPhase.Transforming` で Modular Avatar（`nadena.dev.modular-avatar`）の後。

## 2. platform ごとの処理

### Generic（一般 Unity）

アバターの中の `KakudollViewDependentPlayer` ごとに:

1. 文書を読む（Player の文書のパス。絶対、`Assets/`・`Packages/` から始まるプロジェクトのパス、StreamingAssets からの相対）。読めなければエラーとして報告し、その Player は変えない。
2. 頭部を決める（Player の Head → VRM の Humanoid → Animator の Humanoid）。
3. textures の画像（Player の配列、なければ文書の `uri` から）を用意する。
4. Player の「ビルドで使う Runtime」に従う。
   - CPU: Player をそのまま残す（実行時に BlendShape・MaterialPropertyBlock で適用）。
   - GPU: Compiler でビルドの複製の Renderer に生成物（delta texture・LUT・Material の複製・番号を書いた Mesh）を割り当て、`KakudollGpuRenderer` を付け、
     生成物を NDMF の `AssetSaver` で保存し、Player を外す。
5. 報告を `Library/Kakudoll/BuildReports/<アバター>-<日時>.json` に書き、NDMF のエラー報告とConsoleに要点（エラー・警告・件数）を出す。

元のアバター・Prefab・Material・Mesh・画像は変えない（NDMF の clone だけを変える）。

### VRChat

VRChat のアバターは実行時の C# を使えないため、Kakudoll の実行時コンポーネント（`VLat.Runtime` の MonoBehaviour）をすべて外し、
「VRChat 向けの Kakudoll Runtime（C# なし）は未実装・実機未検証のため、このビルドには視点依存の効果を含めない」と警告する。
アップロードされるのは元のアバターの見た目。C# なしの方式（S1 の静的校正と Head 子 Proxy）は VRChat クライアントでの P1・P2・P3 の確認後に実装する（ROADMAP）。

## 3. 他のツールとの順序・互換性

| ツール | 調べたこと | 状態 |
|---|---|---|
| Modular Avatar | NDMF の資料では、Modular Avatar の処理の大部分は Transforming phase（[Execution model](https://ndmf.nadena.dev/execution-model.html)）。拡張の例は `nadena.dev.modular-avatar` を名前に使う（[Extending](https://modular-avatar.nadena.dev/docs/extending)） | 順序は「Modular Avatar の後」を宣言。Modular Avatar を入れた組み合わせは **未検証**（未導入） |
| Avatar Optimizer | 公式資料（[Trace and Optimize](https://vpm.anatawa12.com/avatar-optimizer/en/docs/reference/trace-and-optimize/)、[Merge Skinned Mesh](https://vpm.anatawa12.com/avatar-optimizer/en/docs/reference/merge-skinned-mesh/)）には phase・UV チャンネルの扱い・他のコンポーネントの扱いの記述がない | **未検証**（未導入）。懸念: Mesh の結合で `KakudollGpuRenderer` を持つ Renderer が消える、頂点番号の UV チャンネルが残るか不明。VRChat 向けでは Kakudoll を外すので影響しない |
| UV チャンネル | Compiler は空いている UV4〜UV7 の最初に番号を書き、全部使われていれば止めて報告する（固定の UV7 を上書きしない） | 実装済み |

NDMF 1.15.1 の `package.json` の依存は Unity の package だけ（`com.unity.collections`・`com.unity.mathematics`）。ただし Harmony と
`System.Collections.Immutable` が必要で、VRChat SDK のない試験用プロジェクトでは NDMF に同梱の `Dependencies~` を読み込ませた（試験環境だけの手順。Kakudoll には含めない）。

## 4. 判定と結果

| ID | 内容 | 判定 | 結果 |
|---|---|---|---|
| B1 | GPU の指定で、複製だけが Kakudoll の Material・Mesh・`KakudollGpuRenderer` になり、Player が外れ、元が変わらない | 全部 | **PASS** |
| B2 | CPU の指定で Player が残り、Material は元のまま | 全部 | **PASS** |
| B3 | 読めない文書はエラーとして報告し、他を変えない | 全部 | **PASS** |
| B4 | VRChat 向けで Kakudoll の実行時コンポーネントが 0 になり、警告が出る | 全部 | **PASS**（処理の関数を直接呼ぶ。VRChat SDK を入れた NDMF の VRChat platform では NOT RUN） |
| N1 | NDMF 1.15.1 の Generic platform の手動の焼き込み（`AvatarProcessor.ManualProcessAvatar`）で B1 と同じになり、生成物が保存され、報告が書かれる | 全部 | **PASS** |

B1〜B4 は lilToon・NDMF のない試験用プロジェクトでも PASS（EditMode 506 件）。N1 は NDMF 1.15.1 を入れた試験用プロジェクト（520 件、2026-12-01、Unity 2022.3.62f3）。
