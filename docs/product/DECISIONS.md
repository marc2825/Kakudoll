# 実装判断と未決定事項

2026-10-20。今回のユーザー指示でPRD/ロードマップを基本方針とし、
Keyform v0.2の定義・段階実装を開始することが明示された。
旧文書の「GPU本格採用を進めない」は維持し、Authoring/Coreの限定スライスを進める。
旧 `docs/spec` のv0.1意味論、asmdef方向、Unity baselineは変更しない。

| ID | 判断 | 理由・実装範囲 |
|---|---|---|
| K-001 | v0.1を残し、v0.2の単独Keyformプロファイルを併設 | 既存reader/I/O/Validatorを再利用。旧ファイルの自動書換なし |
| K-002 | 最初は1 group、Yaw、位置のみ | 小さな完結した試験単位にする。複数Layerとの合成を推測しない |
| K-003 | 展開済みYaw支持区間＋smoothstep凸補間 | キー厳密再現、wrap、非負重み、中立fadeを単純に定義できる |
| K-004 | null deltaを中立キーとして明記 | 旧bufferViewの正のbyteLength制約を破らず、ゼロ形状を保存できる |
| K-005 | 同一Mesh内のsingle-frame100%を位置取込 | Shape Keyとの一致が説明可能。外部転写・Pose・frame補間の推測を避ける |
| K-006 | 名前/count/positionHashにTopology hashを併用 | 同頂点数でも頂点順・triangle変更を見逃さない |
| K-007 | 未対応backendは明示的に拒否 | 新しい文書を旧Editorへ渡して保存するとキーを失うため |
| K-008 | UIやGPU採用判定をCore試験と分離 | 自動テスト完了だけで制作E2E/実機対応を宣言しない |

以下は未決定または未実装で、今回の形式に暗黙で組み込まない。

1. Keyformと旧Layer/Expressionの合成順序、複数group同一頂点の競合。
2. Authoring ScriptableObjectでのkey identity、revision、Undo、recoveryの拡張。
3. Preview cloneのneutral meshとskin-spaceからbind-mesh-localへの変換。
   単純な逆Transformだけでは任意の混合Skinning差分を保存できない。
4. 直接編集でどの既存keyを編集するか、既存差分に対するoverwrite/addの操作仕様。
5. 支持区間・補間方式を増やす際のmigrationと法線/接線の方針。
6. GPU data packing、Head Frame、Stereo fallback、Bounds、全Shader pass。
7. NDMF/Avatar Optimizerの版・ビルド順序・生成Asset所有権。
8. v0.2 targetAvatarのVRM以外のmetadata。
   今回は既存TargetAvatar構造を保持するため、汎用VRChat Avatar入力全般を対応済みとしない。

実装が既存仕様と衝突する段階では `DECISIONS_NEEDED.md` に論点を記録し、
該当する実装を止める。今回の単独groupは既存Layerと併用できない制約によって
未決定の合成意味論に踏み込まない。

## 2026-10-21 — 1A Editor接続の決定

- K-009: 既存Authoring Documentへgroup/keyを直列化して保持する。位置は既存typed delta、
  Saveは既存canonical plan、Undoは既存Record/Finish、Recoveryは既存snapshotを再利用する。
- K-010: group/keyのEditor-only identityを導入し、Yaw変更時の明示的なソートで選択を維持する。
  v0.2 on-diskのキーにID等は追加しない。
- K-011: 空Documentから中立0°キーを持つ未binding draftを作れる。対象設定までSave不可。
  入力不正は変更前に拒否。最後のキーはgroupごと削除し、空Documentの版を0.1.0へ戻す。
- K-012: 位置差分のあるgroupは異なるMeshへrebindしない。path/name/count/position/topologyを
  取込時に厳密照合する。任意Pose変換・自動転写は未対応。
- K-013: 基本Undo/Recoveryは小さな既存経路拡張で1Aに含める。操作網羅は1B、
  Keyform Previewと直接編集は後続段階。Editor接続のみでGate 1全体の完了とはしない。

上の未決定事項2のidentity/revision/基本Undo/Recoveryは1Aで具体化した。
合成順序・Skinning変換・GPU等の未決定事項は引き続き未決定。

## 2026-10-21 — 1B保存点・Recovery境界

- K-014: Unity Undoだけを履歴の所有者とし、command完了時にdiffをflushする。
- K-015: 保存先と保存基準はcontrollerが所有。Undo後はDocumentのsourcePathを同期する。
  canonical内容の指紋でDirtyを比較し、同値編集/再取込・選択は履歴を作らない。
- K-016: Recovery manifestのみv2へ拡張。旧v1は読めるが、source指紋がなければ
  保存元への上書きを保留し、Open/別名保存を促す。vlat v0.2形式は変更しない。
- K-017: 保存元JSON/binの変更を復元/Save境界で検出。未知/破損snapshotは隔離して診断する。
- K-018: WindowのOnDisableとbeforeAssemblyReloadでcheckpoint/解放し、復元する。
  Unity Undo stackはDocument破棄境界で終了し、独自履歴の永続化は行わない。
- K-019: 実Domain Reload、Window再生成、別プロセス再起動、controller checkpoint再生成を別集計する。
  実行証拠がない人手dialog/異常終了はNOT RUNを維持する。

## 2026-11-19 — 監査・大規模応答性・CI・UI

- K-020: Editorの処理区間は `VlatEditorProfiling`（Unity `ProfilerMarker` "VLat.Editor.*"）で計測する。
  試験専用observerは既定null、値型scopeで割当なし。性能値の最終runではobserverを無効にする。
- K-021: Recovery snapshotはbytes列・hash・manifest v2・WriteThrough/Flush(true)・atomic publishを維持し、
  encode回数と同期I/O回数だけを減らす。Recovery表現の変更はD-011の判断後に行う。
- K-022: 編集中のin-memory pack結果は「同じDocument instanceかつ同じRevision」に限って再利用する。
  RevisionはFinishとUndo/Redoの復元で必ず変わるため、内容と1対1。commit直前の照合と編集検証は常に新規pack、保存は対象外。
  in-memory snapshotのbuffer URIは編集検証と同じ既定値に統一した（fileは作らない）。
- K-023: Openの2回目のRecovery書込は同一状態の重複なので削除（diagnostics/LastMessageはRecovery対象外）。
- K-024: CIはライセンス不要の検証を常時実行し、Unityジョブはpreflightで実行可否を判定する。
  Secretなしはskipped＋NOT RUN annotationで、PASSとは扱わない。`VLAT_REQUIRE_UNITY_TESTS=true` で失敗に切替可能。
- K-025: Editor UIは要素name・型・既存の操作経路を契約として維持し、レイアウト・文言・配色だけを整理する。
  v0.1 Layer編集は削除せず折りたたみへ移す。色はUnity Editorテーマ変数を使う。
- K-026: 凍結済み実験のprepare scriptはSHA256SUMSの対象なので変更しない。SDK 3.10.6の互換試験は別の新規入口で行う。

## 2026-11-20 — D-010〜D-012の決定（ユーザー承認: 全て推奨案）

- K-027（D-010）: 旧spec 01/00は本文を変更せず、冒頭注記で「VRChat関連の範囲・優先順位はPRDとGate判定が優先、
  v0.1意味論・asmdef方向・baselineは旧specが正」と明記する。
- K-028（D-011）: Authoring keyformの位置差分は `ISerializationCallbackReceiver` で
  `VlatAuthoringDeltaPacking`（format 1、little-endian、index int32＋position float32×3、法線は非ゼロ時のみ）の
  base64へ直列化する。値はbinary32のbit列をそのまま保持する。旧 `_deltas` は読込専用で、直列化時は常に空。
  Recovery manifestはv3。v1/v2 snapshot（要素ごとの旧表現）は読込可能で、次の書込からv3になる。
  旧実装がv3を読むと未知versionとして隔離される（黙った差分消失なし）。pack済み差分の破損・旧新表現の混在は
  `SerializationError` として保存検証Error・Recovery隔離にする。v0.1 vertexDelta Modifierの表現は今回変更しない。
- K-029（D-012）: Coreの診断（`$.vlat.version` のnewer-minor警告）は変更しない。Editor Windowは表示用項目へ変換し、
  Keyform v0.2文書では情報1件「Keyform v0.2文書です…」として表示、同一内容は1件に統合する。
  項目は元の診断indexを保持し、クリック時の選択対象はずれない。警告数バッジは表示と同じ集計にする。

## 2026-11-20 — 大規模応答性の追加改善（計測に基づく）

- K-030: 編集検証のvertexDelta要素ごとの診断pathは、診断を出す時だけ組み立てる。範囲内indexの重複検出は、
  頂点数が既知（4 Mi以下）なら配列、未知ならHashSet。診断のpath・message・順序は不変。
  canonical planは差分が既に昇順（重複なし）なら並べ替えを省く（重複はstructure検証で先に拒否される）。
- K-031: `VlatKeyformBindingUtility.Capture` のImporter probeは、同じ呼出で同じMeshから計算済みの位置/Topology指紋の
  再計算だけを省く（`ImportPositions` のinternal overload、publicの挙動は不変）。有限値・名前・頂点数・document検証は維持。
  Topology指紋は入力byte列を変えずに、index配列をまとめてSHA-256へ流す。
- K-032: `scripts/run_editor_1e.py` はstageの `Packages/` `schema/` をsourceと完全一致させ（残存fileを削除し `.stage.json` に記録）、
  `--source` で同日のmain基準を同じ手順で測れるようにした。2026-11-20の残存file混在によるcompile errorの再発防止。
- K-033: gesture開始のbind→world写像の逆行列は `[A 0; 0 1]` 専用の3x3逆行列（double余因子展開）で計算する。
  非有限値・条件数1e6・積の単位行列差1e-3の判定、閾値、messageは汎用4x4版と同じ。汎用版はCamera/Root/Head等に引き続き使う。
  pass 1〜3の列は影響頂点だけ設定し、全頂点の有限性検査は維持。`Camera.nearClipPlane` はloop外で1回読む。
- K-034: keyformのcanonical planはAuthoring deltaを複製せず参照する。planは1回のPack呼出内（同期処理）だけで使い、
  pack結果はimmutable documentとbyte配列で、Authoringへの参照を残さない（試験で独立性を確認）。v0.1 Modifierの経路は不変。

## 2026-11-21 — 試験証拠の保存方針（Issue #3）

- K-035: 2026-11-19以降の証拠ディレクトリは要約・最終test XML・報告に使った結果・FAIL/NOT RUN記録・`inputs.json`・`SHA256SUMS`
  だけを作業treeに置く。反復的な生出力は `ARCHIVED.sha256` に記録してgit履歴（commit指定）から取得可能にし、外部公開は行わない。
  2026-10のGate 1A〜1E証拠は凍結。上限60 files / 2 MiBと合格XML 2件以下をCIのlicense-free jobで検査する。

## 2026-11-22 — 公開名 Kakudoll（所有者の決定）

- K-036: 公開するツールの名前を **Kakudoll** にする（公開リポジトリ `marc2825/Kakudoll`）。README、メニュー（Kakudoll > Editor）、
  ウィンドウ名、パッケージの表示名、画面のメッセージ・Undo名、生成するオブジェクト名、LICENSEの著作権者名を変更した。
- ファイル形式の名前は **VLat** のまま（`.vlat.json` / `.vlat.bin`、`vlat.version`、Schema、Core の診断メッセージ）。
  変えると v0.1 / v0.2 の既存ファイルとの互換性と仕様が変わるため。
- パッケージID `jp.vlat.core`、名前空間 `VLat.*`、asmdef名、クラス名 `Vlat*`、フォルダ `VLatProject`、Recovery の保存先
  `Library/VLat`、Profiler marker、CI変数も維持する。asmdef名は 03_ARCHITECTURE で定めており、変更は利用者のプロジェクト参照・
  保存済みのRecoveryにも影響するため、必要になったら別の判断として扱う。凍結済みの実験ファイルは変更しない。

## 2026-11-24 — Editor UI の作り直し（所有者の承認: 案A＋案Cの入口）

- K-037: Kakudoll Editor の画面を「角度レールを骨組みにし、新しいファイルでは『はじめる画面』から入る」構成にする
  （[見直しの記録](EDITOR_UI_REVIEW.md)）。K-025 の「要素name・型・操作経路を契約として維持」を次のように改める。
  - 操作が残る要素は name と型を引き継ぐ（保存・開く・元に戻す、頂点選択の各設定、プレビュー画像、キーの角度欄、BlendShape取込など）。
    `geometry-selection-toggle` は「選ぶ」、`keyform-drag-toggle` は「動かす」のツールとして、3つのうち1つだけが選ばれる。
  - なくした要素（キー一覧・グループ一覧・作業手順の行・ドキュメント設定ボタン）を使う試験は、新しい操作経路
    （`VlatEditorWindow.SelectKey`＝レールのひし形と同じ処理）に書き換えた。`preview-yaw` は Slider から FloatField に変えた。
  - グループは1つだけなので、ファイル全体を選んでいるときもPreviewはそのグループの補正を表示する（Open後に選び直さなくてよい）。
  - 直すパーツはプレビュー用VRMの複製から指定できる。Previewは表示用の一時Meshへ差し替えるため、Captureには差し替え前の
    `VlatVertexSelectionTarget.SourceMesh` を渡す。シーンのアバターで指定する経路は「詳細」に残す。
  - 「編集をはじめる」はグループ作成・パーツ指定・キー作成を `Undo.CollapseUndoOperations` で1回の元に戻すにまとめる。
  - 旧形式（v0.1）の Layer 編集は削除せず、旧形式のファイルのときだけ出す。新しく作る入口は「はじめる画面」の「ほかの始め方」に残す
    （ゲーム実行中の再生は今は v0.1 だけのため）。
  - 足す色はキーと効く範囲のオレンジ1色。背景・枠・文字はUnityのテーマ変数とし、文字は11px以上、不透明度で薄くしない。
  - 操作の結果は `LastMessage`/`DragStatus` の通し番号（`MessageSequence`/`DragStatusSequence`）で新しさを判定し、ステータス行の1か所に出す。
    ドラッグ中止の理由は、実際にドラッグを止めたときだけ出す。

## 2026-11-26 — GPU Runtime の成立性検証（E0〜E2）を受けた方針（実験ブランチ `spike/keyform-gpu-feasibility`、main への統合は未判断）

根拠は [SKINNING_METHOD_COMPARISON.md](../experiments/SKINNING_METHOD_COMPARISON.md)（NumPy）と
[KEYFORM_GPU_MIN.md](../experiments/KEYFORM_GPU_MIN.md)（Unity 2022.3.22f1 の Editor と Windows Player）。**VRChat クライアントでは未確認**。
設計の全体は [GPU_RUNTIME_DESIGN.md](GPU_RUNTIME_DESIGN.md)。

- K-038: GPU Runtime の中核を S1（Head-frame 差分）＋ S5（delta texture）とする設計案を採る。製品の実装と lilToon 統合は、
  実機で P2（Skinning 後の法線長がスケールに比例して届く）を確認するまで始めない（[手順書](../experiments/VRC_CLIENT_SESSION_GUIDE.md)）。
- K-039: ビルド時は K を直交部 Q と bind スケール c_bind に分け、`Q D / ‖n_bind‖` を焼く。実行時は `‖normalOS‖` を掛ける。
  外部報告の式どおり（c_bind を含む K と ‖normalOS‖ の積）は、FBX の ×100 で差分が 100 倍になるため採らない。
- K-040: delta texture の既定は RGBAHalf・Load 2 回・影響頂点の compact index（並べ替え、使えなければ UV）。bilinear 1 回は補間係数が
  8 ビットのため既定にしない。
- K-041: 表情 BlendShape が法線の向きを変える頂点では、σ を接線長から取るなど、その頂点の表情が触らない属性をビルド時に選ぶ。
- K-042: 剛体でない頂点（首の境界、揺れる髪）は当面の対象外とし、ビルド報告で数を示す。S2 は TBN 補正より誤差が小さいが 2 次の誤差が残り、
  表情のある頂点では使えないため既定にしない。S2-A（片方が剛体な 2 Bone の閉形式）と S3（区間変種）は研究候補として残し、製品には入れない。
- K-043: Authoring の形式（v0.2、bin 16 MiB 上限）と Runtime の生成物（texture・Material の値）を分ける。Runtime の生成物は .vlat に保存せず、
  ビルドのたびに作る。
- K-044: CPU skinning では「接線だけを持つ BlendShape」が接線に反映されない（Unity 2022.3.22f1 の Editor と Player で実測）。
  接線を情報の運び手に使う方式（S3 など）を製品に入れる場合は、skinning の経路ごとに確認する。
- K-045: 外観は「トラック」（visibility・opacity・color・float・vector）として形式 v0.3.0 に足す。補間は Keyform と同じ yaw-smoothstep、
  支持区間の外は中立。形状だけの文書は 0.2.0、v0.1 は変更しない。版は中身から決め、v0.1 と v0.3 を 1 つの文書に混ぜない
  （[TRACK_SEMANTICS.md](TRACK_SEMANTICS.md)）。
- K-046: 同じ対象の合成は「override 1 本 → multiply の積 → add の和」、visibility は AND（0.5 以上で表示）、opacity は積。
  override の 2 本目と、同じプロパティの別種類は保存時にエラーにする（黙って優先度で決めない）。
- K-047: 「モジュールの表示」「トラックの有効」「比較で外す」「削除」を別の操作にする。表示と比較は保存せず Undo にも入れない。
  有効は保存して Undo できる。削除は確認し Undo できる（[EDITOR_MODULES.md](EDITOR_MODULES.md)）。
- K-048: Recovery manifest を v4 にする。旧実装が外観トラックを黙って落とさず、未知の版として隔離するため。v1〜v3 は読める。
- K-049: CPU の外観適用（`VlatAppearanceBinder`）は不透明 Material を透明へ自動変換しない。透明度は Material ごとに
  「そのまま / 近似 / 見た目が変わらない」を報告する。slot の非表示は描画しない Material への差し替え（影・輪郭線・深度も消える）。
  v0.1 の `MaterialOverrideBinder` はそのまま残す。
- K-050: 一般 Unity の GPU Runtime は、頭部行列と Q を C#（`KakudollGpuRenderer`）が毎フレーム渡す。rootBone を頭部に合わせなくてよい
  （rootBone = Hips で 0.0036 mm）。VRChat 向けは C# がないため K-038〜K-039 の静的校正のまま、別に実装する。
- K-051: GPU の外観は Appearance LUT（Yaw 256 標本、RGBAHalf、元の値に合成済みの最終値、色は Linear の色空間なら Linear）を既定にする。
  値は bilinear（誤差 6e-4 以下）、可視性は最近傍（切り替え角度の誤差は標本間隔の半分）。LUT はビルド時の元の値で焼くため、
  実行中に他の仕組みが同じプロパティを変えると反映しない。
- K-052: v0.1 から v0.3 へは自動変換しない。`VlatMigrationReport` が項目ごとの再現度（同じ / 近い / 違う / 表せない）を示すだけにする。
  smootherstep と smoothstep の重みの差は最大 0.054、Pitch・ヒステリシス・textureIndex・renderQueue は表せないか結果が違う。

## 2026-12-01 — v0.4（編集機能の拡充・Shader統合・NDMF）

根拠と検証: [TRACK_SEMANTICS.md](TRACK_SEMANTICS.md) §8、[LILTOON_INTEGRATION.md](LILTOON_INTEGRATION.md)、[NDMF_INTEGRATION.md](NDMF_INTEGRATION.md)、
[VIEW_EDITING_V04_VALIDATION.md](../experiments/VIEW_EDITING_V04_VALIDATION.md)。VRChat クライアントでは未確認。

- K-053: 形式 v0.4.0 を足す。Pitch、texture・renderQueue トラック、semantic、Keyform の法線差分、textures は 0.4.0 の文書でだけ使える。
  版は中身から決め、表せる最も古い版にする（Yaw だけの文書は今までどおり 0.2.0・0.3.0）。古い実装は 0.4.0 を strict JSON で拒否する。
- K-054: Pitch は「段（Pitch）× 列（Yaw）」の格子にする。重みは軸ごとの smoothstep の積で、Yaw だけの配置は従来とビット単位で同じ重み。
  Pitch の支持区間は ±90° の内側なので、格子のトラックは極で必ず中立になる。別トラックの積・散布補間・球面パラメータ化は採らない（§8.1 の比較）。
- K-055: Shader に依存しない「意味（semantic）」をトラックに持たせ、実際のプロパティは Runtime の Shader プロファイル（Kakudoll Toon・lilToon 2.x・
  MToon 1.0/0.x・Standard）で決める。プロファイルのない Shader は未対応と報告し、名前に Outline を含むだけのプロパティを対応とみなさない。
  v0.3 の Experimental の輪郭線（生のプロパティ名）は「色・マテリアル」モジュールで編集できるまま残す（データは変えない）。
- K-056: texture トラックは switch と crossfade。CPU Runtime は MaterialPropertyBlock で切り替え（crossfade は切り替えで近似と報告）、
  GPU Runtime は「元 + 差し替え 3 枚」の重みを LUT に焼き、Shader で混ぜる（重みは LUT の 4 成分。Texture2DArray・Atlas は採らない）。
- K-057: renderQueue トラックは CPU Runtime だけ（Render Queue だけを変えた Material の複製に差し替える。per-camera mode では Camera ごと）。
  GPU Runtime・VRChat では視点ごとに Render Queue を変えられないので未対応と報告し、代わりに深度オフセット（`render.depthOffset`、視点へ向かう線の上で
  World 位置を近づける）を GPU の Shader に入れる。Render Queue・深度テスト・描画順序は別の仕組みとして文書と UI で区別する。
- K-058: Keyform の法線差分は bind-mesh-local の加算量。CPU は BlendShape の法線差分と、接線を新しい法線に直交させる接線差分（tangent.w は保つ）、
  GPU は同じ delta texture の配置の別 texture で `n += σ Q Δn/‖n_bind‖`、σ は編集前の法線（または接線）から取る。v0.1 の `VlatApplier` は接線を変えない（従来どおり）。
- K-059: lilToon は公式のカスタム Shader 機構（`.lilcontainer`、公式テンプレート）で拡張し、lilToon 本体を変えない。プロパティは custom_insert.hlsl で
  マクロとして包み直し、LUT の行がなければ元の値を返す。ソースはパッケージの `lilToon~`（Unity が読まない）に置き、Editor の操作で
  `Assets/Kakudoll/lilToon/` へ写す（lilToon の取り込み処理がファイルとして読むため、`file:`・Git の導入でも動く）。
- K-060: NDMF は別 asmdef（NDMF があるときだけコンパイル）にし、処理の中身は NDMF なしで試せる `KakudollAvatarBuild` に置く。
  Generic platform では Player の指定で CPU のまま／GPU へ焼き込み、VRChat platform では Kakudoll の実行時コンポーネントをすべて外して
  「効果を含めない」と報告する（C# なしの VRChat 向け Runtime は実機検証まで正式な方式にしない）。Transforming phase で Modular Avatar の後に動く。
- K-061: Recovery manifest を v5 にする（v0.4 のフィールドを旧実装が黙って落とさない）。v1〜v4 は読める。
- K-062: `.gitignore` の `[Bb]uild/` が `Packages/jp.vlat.core/Editor/Build/` を無視し、6b5185b（main では f982766）に Compiler が入っていなかった。この folder だけを例外にする。

## 2026-12-02 — 独立監査を受けた修正（所有者の決定）

2026-12-02 の独立技術監査の指摘と、所有者が決めた 4 点（視点の選び方、非剛体の頂点、離散値の切り替え、外観 LUT の色の空間）を受けた変更。
検証: [GPU_ROBUSTNESS.md](../experiments/GPU_ROBUSTNESS.md)。**VRChat クライアントでは未確認**。

- K-063（所有者の決定）: 評価に使う視点は「いま描いている画像の投影中心。ステレオの片方なら左右の中点」とする。
  VR の鏡（`_VRChatMirrorMode` = 1 かつ `_VRChatCameraMode` = 0）だけ `_VRChatMirrorCameraPos`（VRChat が渡す左右の中点）を使う。
  **鏡と撮影の flag が同時に立っても効果を止めない**（撮影 Camera・スクリーンショットは mono の画像なので、その pass の投影中心が正しい）。
  2026-11-30 の撮影（Desktop の鏡をスクリーンショットで写した pass）では `_WorldSpaceCameraPos` と `_VRChatMirrorCameraPos` が 1e-6 m 以内で一致しており、
  止める理由は情報の不足ではなかった。実験の Shader（`experiments/VRCViewContext`）の「競合なら status 2」は診断としてそのまま残し、製品には使わない。
- K-064: 頭部の行列を Shader の配列 `_VRChatContact_Transforms_KdHead[9]` の 9 番目で受ける（VRChat の Material Contacts の名前の形）。
  一般 Unity では `KakudollGpuRenderer` が頭部の world 行列を書き、Q と `_KdHeadFromWorld` は渡さない（K-050 を改める）。
  頭部の bindpose の線形部は Compiler が Material に焼く（`_KdHeadBind0〜2`）。形状の差分は delta texture の A の番号で運び方を選ぶ:
  0 = 行列（`G = M⁻¹·H·B`、一般 Unity の既定。非一様スケール・表情が法線を変える頂点・法線長 0 の頂点も厳密）、1・2 = S1（法線長・接線長。K-039・K-041 の方式。
  頭部の行列がスケールを持たない環境のために残す）。法線差分（K-058）も同じ方式で運ぶ。視点の角度は頭部の行列の余因子で求め、
  CPU の `Transform.InverseTransformPoint` と同じ向きにする（非一様スケールの頭部でも一致）。VRChat で Material Contacts がこの配列を
  実際に書くか、スケールを含むかは実機で確かめる（MC-1〜MC-4）。それまで NDMF の VRChat platform は今のとおり Kakudoll を外す（K-060）。
- K-065（所有者の決定）: 頭部剛体でない頂点にも形状を適用する（K-042 を改める）。頂点ごとに、行列（頭部と静的な子孫の Bone だけ）→
  局所枠（S2、表情がその頂点の法線・接線を変えない）→ 頭部の枠での近似（Bone が頭部の部分木の中）→ 対象外、の順に選ぶ。
  局所枠は静止姿勢で厳密、2 Bone・30° で差分の約 3.5%（[GPU_NONRIGID.md](../experiments/GPU_NONRIGID.md) で 0.33 mm / 10 mm）。
  頭部に対して動く Bone の指定（`IsDynamicBone`）は既定で「なし」。以前の規則は `NonRigid = Exclude` で選べる。
  S2-A・S3 は入れない（K-042 のまま）。CTT は数理実験の段階で、製品には入れていない。
- K-066（所有者の決定を含む）: GPU の外観の LUT を、色・数値・ベクトルでは元の値へのアフィン作用（`M·b + N`）にする（K-051 を改める）。
  実行中に Animator などが元の値を変えても追従する。色は **sRGB の数値で作用させ、linear に戻す**（所有者の決定。キーの値は Inspector と同じ sRGB の数値）。
  HDR の色は Unity が linear に変換しないので変換しない。Pitch は論理行ごとに、Yaw だけ／解析（Pitch を使うトラックが適用先に 1 本）／密（91 標本）を選び、
  LUT の先頭の header 行に配置を置く。監査の案（段が同じなら解析）は、multiply の積が Pitch の重みについて 1 次でないため採らない。
  検証: [GPU_LUT.md](../experiments/GPU_LUT.md)。
- K-067: NDMF の一般 Unity のビルドを 2 つの pass に分ける（K-060 の「Transforming で Modular Avatar の後」を改める）。
  Resolving（NDMF の EditorOnly の除去と Modular Avatar の解決の後）で文書を読み、完全一致のハッシュで Mesh を照合し、Mesh の複製の空いている UV4〜UV7 に
  頂点の永続 ID（元の頂点番号、meshBinding + 1、印、Player の番号）を書く。Optimizing（Modular Avatar・Avatar Optimizer の後）で最終の Mesh から ID を読み、
  頂点（形状）と slot（外観。最終の三角形が元のどの slot から来たかの多数決）の対応を作って焼き、ID のチャンネルを compact index で上書きする。
  差分は `L = B_final⁻¹·B_original`（同じ頭部 Bone の bindpose）で最終の Mesh の空間へ運ぶ。複製された頂点は同じ差分、消えた頂点は数を報告する。
  理由: Modular Avatar の Mesh Cutter・Shape Changer の削除は Transforming で顔の Mesh を変えるので、以前の順では文書と照合できない（試験で再現）。
  Avatar Optimizer の Merge Skinned Mesh の後は、以前の順（結合の前に焼く）でも一致した（監査の予想は再現せず。番号の UV は頂点と一緒に運ばれ、
  AAO が `KakudollGpuRenderer` の参照を結合後の Renderer へ写す）が、最終の Mesh に焼けば、結合で他の Mesh の面が同じ slot に入る場合や
  頂点 ID の方式、法線を単位長に直す変換でも正しい。VRChat platform は変えない（Kakudoll を外す。K-060）。
  Avatar Optimizer があるときだけコンパイルされる部品（`VLat.Editor.AvatarOptimizer`）で、Kakudoll の部品の依存と参照 Shader の頂点 ID の使用を知らせる。
  texture と UV の使用は知らせない（知らせると全 texture の列挙が要る。知らせなければ AAO はその Material の UV を動かさない）。
  監査の案の Asset Description の Meaningless Components は使わない（CPU Runtime の Player の GameObject を AAO が消せるようになるため）。
  検証: [NDMF_OPTIMIZERS.md](../experiments/NDMF_OPTIMIZERS.md)。
## 2026-12-02 — 形式 0.5（所有者の決定を含む）

監査の W7 の後半。番号は、別の枝（監査の修正 W4〜W6・W10）の K-063〜K-067 に続ける。

- K-068（所有者の決定）: 離散の切り替え（texture の switch、renderQueue）は、新しい形式の版（0.5.0）では値ごとに重みを合計して最大の値を選ぶ
  （同じ合計なら中立、次に先に現れた値）。0.4.0 までの文書は従来の規則のまま（読み方を変えない）。
- K-069: 形式 0.5 の追加はすべて任意のフィールドにする: ルートの `extensions`・`extensionsRequired`（必須の拡張を知らなければ読まない）、
  `targetAvatar.viewFrame`（頭部Bone に対する回転と原点。GPU の Shader の `_KdViewRotation`・`_KdViewOrigin` と同じ向き）、
  `yaw-linear`・`yaw-pitch-linear`（キーの間は直線、両端は smoothstep）、`vrmVersion` の省略。0.4.0 以下の文書にあれば拒否する。
  版は中身から決める（0.5 の追加を使う文書だけが 0.5.0）。この枝の GPU Runtime は視点の枠と形状の直線の補間を使わず、ビルド報告に未対応として出す
  （頭部の行列の経路（K-064）と合わせて対応するのは、枝をまとめるとき）。仕様: [TRACK_SEMANTICS.md](TRACK_SEMANTICS.md) §9。

## 2026-12-04 — VRChat の静的経路（所有者の決定）

VRChat Desktop の P4 の診断（[記録](../../experiments/VRCClientValidationP4/results/2026-12-04-vrchat-desktop-trial-r2/README.md)、診断用の card の Shader）を受けた決定。
検証は一般 Unity まで（[GPU_ROBUSTNESS.md](../experiments/GPU_ROBUSTNESS.md) §8）。**製品のビルドは VRChat クライアントでは未実施**。

- K-070（所有者の決定）: VRChat（PC）向けの C# を使わない GPU Runtime は**静的経路**にする。ビルドで、Kakudoll が Material を替える SkinnedMeshRenderer の
  rootBone を頭部にし、描画の Object 行列（`unity_ObjectToWorld`）を頭部の枠として使う（Material の `_KdHeadSource = 1`、`_KdEnabled = 1` を焼く）。
  P4 で、VRChat Desktop の Object 行列は TRS(rootBone の位置, 回転, 1)（H1。card 20・21 の列の長さ 1.0）、その回転は rootBone の頭に付く（P1。頭と胸の Pitch の変化の差 9.10°）、
  skinning 後の ‖normalOS‖ は world スケールに比例する（P2。スケール 1.2045 で比 1.0、Renderer ×100 で 1.0002、一人称の通常 pass でも 1.0）ことを確かめた。
  Object 行列はスケールを持たないので、頭部剛体の頂点は常に S1（法線長）で運び、`G = B`（頭部の bindpose）とする（行列の方式はアバターのスケールを落とす。
  負対照 NC-S2 でスケール 2 のとき 5.6 mm）。Material Contacts（K-064、SDK 3.10.6 以上）を待たない。Material Contacts は後で足せる（一般 Unity の経路は K-064 のまま）。
  - NDMF の VRChat platform（PC）: 一般 Unity と同じく Resolving で永続 ID を書き、Optimizing（Modular Avatar・Avatar Optimizer の後）で焼いて rootBone を替え、
    Kakudoll の実行時コンポーネントをすべて外す（K-060・K-067 の VRChat の部分を改める）。PlayerがCPUの指定でも、VRChat ではCPU Runtimeを使えないので静的経路で焼く。
    Android・iOS のビルド先は独自の Shader を使えないため、今までどおり外す。
  - bounds: rootBone を頭部にすると、体の Mesh の bounds が頭部に付いて回る。頭部の原点を中心とする立方体にし、半径は頂点ごとの
    「骨格の経路の長さ（頭部 → Bone）＋ Bone から頂点まで ＋ BlendShape の変位の和」の最大の 1.1 倍（関節の回転では頭部からの距離がこれを超えない）。
    体の Mesh では bounds が大きくなり（体の高さ程度の半径）、VRChat のパフォーマンスランクの Bounds が変わることがあるので、ビルド報告に前後の大きさと警告を出す。
    Bone の平行移動・伸縮（Constraint で動かす部品、PhysBone の Stretch）はこの前提の外。
  - 頭部に対して動く Bone: VRChat のビルドでは PhysBone（rootTransform 以下、ignoreTransforms を除く）・VRC Constraint・Unity の Constraint が動かす Transform を、
    型の名前と reflection で判定し（SDK に依存しない）、それらに weight を持つ頂点を頭部剛体にせず局所枠（K-065）で運ぶ。Animator が動かす Bone は判定できない。
  - MeshRenderer と Bone のない SkinnedMeshRenderer は、Object 行列が頭部の枠にならないので対象外にし、報告する（外観は元のまま）。
  - 既知の違い: rootBone を替えた体の Mesh は、Light Probe の補間の位置（Anchor Override がなければ bounds の中心）が頭部の原点になる。
    `_KdViewOrigin`（頭部局所）はスケールなしで読まれる（今の Compiler は 0 だけを書く）。
- K-071: 静的経路（K-070）の rootBone は、頭部そのものではなく、頭部の子の `Kakudoll Head Frame`（局所の位置 0、回転なし、スケール 1）にする（K-070 の rootBone の部分を改める）。
  VRChat SDK の `VRCHeadChop`（`scaleFactor` 1、`AlwaysApply`、`globalScaleFactor` 1）をアバターのルートの子の `Kakudoll Head Chop` に付けて、
  この Transform を一人称の Head Chop で縮めない。この Transform を揺らす PhysBone（rootTransform が祖先で、ignoreTransforms で除かれていないもの）があれば、
  その ignoreTransforms に加える。
  - 理由: VRChat は一人称で頭部の Bone をほぼ 0 に縮める。SkinnedMeshRenderer の bounds は rootBone の局所空間でスケールを含む（GPU_ROBUSTNESS §8 の SR3）ので、
    rootBone を頭部にした `updateWhenOffscreen` が無効の Renderer は、一人称で bounds がほぼ 0 になり、描画されないおそれがある（顔と体が同じ Mesh だと、見下ろした体が消える）。
    Modular Avatar 1.19.3 の `FixupHeadChopRootBone` が同じ理由で同じ対策（頭部の下の代わりの Bone と VRCHeadChop）をとっている。K-070 の実装はこれを見落としていた。
  - Object 行列は TRS(頭部の位置, 頭部の回転, 1) のまま（局所の変換が単位）なので、K-070 の H1・S1・`G = B` は変わらない。
  - `VRCHeadChop` は型の名前と reflection で付ける（SDK に依存しない）。形は SDK 3.10.5 の DLL のメタデータで確かめた（`targetBones`、`HeadChopBone` の
    `transform`・`scaleFactor`・`applyCondition`、`globalScaleFactor`、部品の数の上限 `MaxComponentCount` = 16）。上限に達していたら付けずに警告する。
  - 一般 Unity では、頭部のスケールを 1e-4 にして `Kakudoll Head Frame` のスケールを戻す模型で確かめた（GPU_ROBUSTNESS §9）。VRChat クライアントでの確認は未実施
    （[確認の手順](../experiments/VRCHAT_STATIC_ROUTE_CHECK.md) の S-5）。

## 2026-12-13 — 2 本のボーンが影響する頂点の近似

- K-072　K-065 で局所枠を選んだ頂点のうち、重みがあるボーンが 2 本で、法線・接線がほぼ直交かつ等長のものは、
  外積方向の変位を [2 本のボーンに合わせて計算する（§7）](../experiments/GPU_NONRIGID.md)。
  回転軸による最大誤差を抑えることを優先した。一部の姿勢では従来より誤差が増える。
  既存の生成物は方式 3 のまま読み、新規ビルドでは対象頂点に方式 4 を記録する。編集データ、ユーザーの重み、テクスチャの枚数は変えない。
