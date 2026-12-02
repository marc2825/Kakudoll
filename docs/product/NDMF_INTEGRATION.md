# NDMF 統合（非破壊のアバタービルド）

2026-12-01（2026-12-02 にビルドの順序を変更）。状態: **一般 Unity（NDMF の Generic platform）で実装・検証**（NDMF 1.15.1、Unity 2022.3.62f3）。
Modular Avatar 1.19.3・Avatar Optimizer 1.9.25 との組み合わせも Generic platform で検証した（[NDMF_OPTIMIZERS.md](../experiments/NDMF_OPTIMIZERS.md)）。
VRChat の platform では Kakudoll のコンポーネントを外すだけ（視点依存の効果は含めない）。VRChat SDK を入れた環境での確認は NOT RUN。決定: K-060、K-067。

## 1. 構成

| 部分 | 場所 | NDMF がないとき |
|---|---|---|
| ビルドの処理（非破壊） | `Editor/Build/KakudollAvatarBuild.cs`（`VLat.Editor`） | 使える（試験 `KakudollAvatarBuildTests`） |
| NDMF の plugin | `Editor/NDMF/KakudollNdmfPlugin.cs`（`VLat.Editor.NDMF`、`nadena.dev.ndmf` 1.10.0 以上があるときだけコンパイル） | コンパイルされない。一般 Unity の機能（Editor・CPU Runtime・GPU Compiler）はそのまま使える |
| 永続 ID と最終の Mesh への対応 | `Editor/Build/KakudollPersistentIds.cs`（`VLat.Editor`） | 使える（試験 `KakudollPersistentIdTests`。最適化を模擬する） |
| Avatar Optimizer への情報 | `Editor/AvatarOptimizer/`（`VLat.Editor.AvatarOptimizer`、`com.anatawa12.avatar-optimizer` 1.8.0 以上があるときだけ） | コンパイルされない |
| 試験 | `Tests/EditMode/Integrations/Ndmf/`（NDMF があるときだけ）、`Tests/EditMode/Integrations/NdmfOptimizers/`（NDMF・Modular Avatar 1.19 以上・Avatar Optimizer 1.9 以上があるときだけ） | NOT RUN |

plugin は `jp.vlat.kakudoll`、`[RunsOnAllPlatforms]`。一般 Unity では 2 つの pass に分ける（K-067）:

| pass | phase と順序 | 処理 |
|---|---|---|
| 照合と永続 ID | `Resolving`、NDMF の EditorOnly の除去（`nadena.dev.ndmf.InternalPasses`）と Modular Avatar の後 | 文書を読み、Mesh を照合し、Mesh の複製に永続 ID を書く |
| 焼き込み | `Optimizing`、Modular Avatar と Avatar Optimizer（`com.anatawa12.avatar-optimizer`）の後 | 最終の Mesh の ID から対応を作り、焼いて割り当てる |

VRChat platform の処理（Kakudoll を外す）は今までどおり `Transforming` で Modular Avatar の後。

## 2. platform ごとの処理

### Generic（一般 Unity）

アバターの中の `KakudollViewDependentPlayer` ごとに:

1. 文書を読む（Player の文書のパス。絶対、`Assets/`・`Packages/` から始まるプロジェクトのパス、StreamingAssets からの相対）。読めなければエラーとして報告し、その Player は変えない。
2. 頭部を決める（Player の Head → VRM の Humanoid → Animator の Humanoid）。
3. textures の画像（Player の配列、なければ文書の `uri` から）を用意する。
4. Player の「ビルドで使う Runtime」に従う。
   - CPU: Player をそのまま残す（実行時に BlendShape・MaterialPropertyBlock で適用）。最後の pass で、最終のアバターで文書の Mesh を照合し直し、
     照合できない Mesh（Modular Avatar・Avatar Optimizer が結合・削除した Mesh は実行時に見つからない）があれば警告する。
   - GPU（最初の pass）: 文書の Mesh を完全一致のハッシュで照合し、その Mesh を複製して、空いている UV4〜UV7 の最初に頂点ごとの永続 ID
     `(元の頂点番号, meshBinding + 1, 7919.5, Player の番号)` を書き、Renderer に割り当てる（NDMF の `ObjectRegistry` に元と複製の対応を登録）。
     UV4〜UV7 が空いていない Mesh は ID を書かず、最後まで同じ Renderer・同じ Mesh のときだけ焼ける。
   - GPU（最後の pass）: 最終のアバターの全 Renderer から ID を読み、形状の Renderer（形状の meshBinding の頂点が最も多い SkinnedMeshRenderer）と、
     最終の頂点 → 元の頂点、最終の slot → 元の slot（三角形の多数決）の対応を作る。Compiler で生成物（delta texture・LUT・Material の複製・番号を書いた Mesh）を
     作って割り当て、`KakudollGpuRenderer` を付け、生成物を NDMF の `AssetSaver` で保存し、Player を外し、残った ID を消す。
     他の Mesh から結合された slot の Material は変えない。
5. 報告を `Library/Kakudoll/BuildReports/<アバター>-<日時>.json` に書き、NDMF のエラー報告とConsoleに要点（エラー・警告・件数）を出す。
   GPU の報告には、焼いた先（`placement`: `persistent-id`）、ID の付いた頂点と解決した頂点の数、消えた・複製された差分のある頂点の数、
   結合された他の Mesh の頂点の数、位置の対応の残差を出す。

元のアバター・Prefab・Material・Mesh・画像は変えない（NDMF の clone だけを変える）。

### VRChat

VRChat のアバターは実行時の C# を使えないため、Kakudoll の実行時コンポーネント（`VLat.Runtime` の MonoBehaviour）をすべて外し、
「VRChat 向けの Kakudoll Runtime（C# なし）は未実装・実機未検証のため、このビルドには視点依存の効果を含めない」と警告する。
アップロードされるのは元のアバターの見た目。C# なしの方式（S1 の静的校正と Head 子 Proxy）は VRChat クライアントでの P1・P2・P3 の確認後に実装する（ROADMAP）。

## 3. 他のツールとの順序・互換性

| ツール | 調べたこと | 状態 |
|---|---|---|
| Modular Avatar 1.19.3 | Mesh Cutter・Shape Changer の削除は Transforming で Mesh を作り直す（`RemoveVerticesFromMesh`、頂点の属性はすべて写す）。Mesh Settings は Renderer の設定だけ | **Generic platform で検証**: Mesh Cutter（軸）・Shape Changer の削除・Mesh Settings の後で CPU 参照と 0.0038 mm。以前の順（Transforming で MA の後に焼く）は文書と照合できず失敗する |
| Avatar Optimizer 1.9.25 | 処理は Optimizing（`com.anatawa12.avatar-optimizer`）。Merge Skinned Mesh は UV の全チャンネルを保つ。参照を結合後の Renderer へ写す | **Generic platform で検証**: Merge Skinned Mesh（空間の違う Renderer への結合）・Remove Mesh In Box・Trace and Optimize（既定）の後で CPU 参照と 0.0038 mm 以下 |
| UV チャンネル | 永続 ID も頂点番号も、空いている UV4〜UV7 の最初に書く。全部使われていれば止めて報告する（固定の UV7 を上書きしない） | 実装済み |
| NDMF の preview | Modular Avatar を入れると、NDMF が起動時に preview の scene を開く | Kakudoll には影響しない。試験用プロジェクトの batch mode の試験では、Unity Test Framework が scene を作れなくなるため、起動時に保存済みの空の scene を開く Editor script を試験用プロジェクトだけに置いた |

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
