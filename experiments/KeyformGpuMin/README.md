# E1・E2・C3 — Keyform GPU 最小実験と Skinning 後の法線・接線の実測（Unity）

Keyform v0.2 の位置差分を、Skinning の**後**に頂点シェーダーで加え（S1 Head-frame 差分 + S5 delta texture）、
Skinning の**前**に加えた参照解と頂点 ID ごとに比べる隔離実験。あわせて、頂点シェーダーが受け取る
positionOS・normalOS・tangentOS と model 行列を読み戻し（E2）、S2・S3 を髪束で試す（C3）。

**これは Unity Editor と Windows Player での測定です。VRChat クライアントでの結果ではありません。**
製品コード（`Packages/jp.vlat.core`、`VLatProject`）は変更しない。VLat.Core のソースは無変更で TEMP へ複製して使う。

- 事前登録: [PREREGISTRATION.md](PREREGISTRATION.md)（Unity での測定前にコミット）
- 結果と判断: [docs/experiments/KEYFORM_GPU_MIN.md](../../docs/experiments/KEYFORM_GPU_MIN.md)
- 数理検証（E0）: [experiments/SkinningMath](../SkinningMath/README.md)

## 構成

| パス | 内容 |
|---|---|
| `Assets/KeyformGpuMin/Shaders/KeyformCore.cginc` | 視点中心 → 校正行列 → Yaw → Core と同じ支持区間・smoothstep → delta texture → S1 / S2 / TBN / S3 |
| `Assets/KeyformGpuMin/Shaders/KeyformProbe.shader` | 点トポロジーで頂点 ID ごとに 1 texel を書く読み戻し（既存 `RealAvatarVertexProbe` と同じ方式） |
| `Assets/KeyformGpuMin/Shaders/KeyformDraw.shader` | 三角形描画（時間測定用）。`KD_OFF` で Keyform の処理をコンパイルから外す（基準） |
| `Assets/KeyformGpuMin/Shaders/BilinearWeightProbe.shader` | 2 texel の間を 4,096 点で bilinear 標本化し、GPU が使う補間係数を直接測る |
| `Runtime/KfRig.cs` | 手続き生成のリグ（軸ずれ Head、子 Proxy、Head に静的な子 Bone、FBX 風の ×100、首の blend、表情 BlendShape 4 種、2 Bone の髪束） |
| `Runtime/KfKeyform.cs` | `KeyformDocumentBuilder` → `VlatSerializer.Save/Load` → `KeyformReferenceEvaluator` |
| `Runtime/KfReference.cs` | 独立 CPU LBS（double）。Transform・bindpose・BlendShape weight だけを読む |
| `Runtime/KfBake.cs` | 校正行列、K の直交部 Q、delta texture（RGBAFloat / RGBAHalf、頂点 ID / UV の compact index / 並べ替え、タイル）、S2・TBN 係数、S3 区間変種 |
| `Runtime/KfAttributes.cs`、`KfE1.cs`、`KfC3.cs`、`KfBilinear.cs`、`KfPerf.cs` | E2、E1、C3、補間係数、性能 |
| `Runtime/KfPlayerRunner.cs` | Windows Player の入口（E2・補間係数・性能） |
| `Editor/KfBatch.cs` | batch の入口と Player のビルド |
| `prepare_project.py` | 新規 TEMP に隔離プロジェクトを作る（ProjectSettings は凍結済み `VRCHeadFrame` から複製） |
| `run_all.py` | 準備 → Editor → Player 2 種 → E0 照合 → 選別・伏字・SHA256SUMS を通しで行う |
| `crosscheck_e0.py` | C3 の書き出しデータを E0（NumPy）の式で予測し、GPU の誤差と頂点ごとに比べる |

## 再現（WSL から Windows の Unity 2022.3.22f1）

```bash
python3 experiments/KeyformGpuMin/run_all.py --name <新しい結果フォルダ名>
python3 scripts/check_keyform_gpu_results.py experiments/KeyformGpuMin/results/<新しい結果フォルダ名>
```

Windows だけで行う場合:

```powershell
python .\experiments\KeyformGpuMin\prepare_project.py --output C:\Temp\KfGpuMin-new
& 'C:\Program Files\Unity 2022.3.22f1\Editor\Unity.exe' -batchmode -force-d3d11 -projectPath C:\Temp\KfGpuMin-new `
  -executeMethod KeyformGpuMin.EditorTools.KfBatch.RunBatch -kfOutput C:\Temp\KfGpuMin-new\out-editor -kfStage all
& 'C:\Program Files\Unity 2022.3.22f1\Editor\Unity.exe' -batchmode -force-d3d11 -projectPath C:\Temp\KfGpuMin-new `
  -executeMethod KeyformGpuMin.EditorTools.KfBatch.BuildPlayers -kfOutput C:\Temp\KfGpuMin-new\players
C:\Temp\KfGpuMin-new\players\player-gpuskin\KfPlayer.exe -batchmode -kfOutput C:\Temp\KfGpuMin-new\out-player-gpuskin -kfLabel player_gpuSkinning=on
```

`-quit` と `-nographics` は付けない（Editor の update で実験を進め、GPU の読み戻しが要る）。結果フォルダが空でなければ上書きを拒否する。
Keyform の `.vlat.json/.vlat.bin` と C3 の `c3_dump.bin`（数 MB）はリポジトリに入れず、TEMP に残す。大きさと SHA-256 は `run_info.json` に記録する。

## 境界

- 合成リグだけ。私有アバター・SDK・lilToon・NDMF は使わない。
- 視点は単一カメラ（同一フレーム 2 台を含む）。Stereo・Mirror・VRChat globals は扱わない（`experiments/VRCClientValidationP2`）。
- GPU 時間は batch-mode の Player で「同じ描画を 64 回まとめて発行し GPU 同期までの時間」を測る。GPU Recorder と
  FrameTimingManager は batch-mode の Player では 0 を返したため使っていない。
