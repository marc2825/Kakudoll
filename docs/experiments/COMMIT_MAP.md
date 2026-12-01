# 統合前のコミット SHA と main の SHA

2026-12-01 に PR #17 を GitHub の rebase merge で main に入れたため、ブランチ上のコミットは main では別の SHA になった（内容は同じ。
PR の先頭 `b1e3a94` と main `b3fe0b2` のファイルの差は 0）。
実験の記録（`inputs.json` などの `repository_commit`・`sourceCommit`、SHA256SUMS で凍結）と一部の文書は、統合前の SHA を書いている。
統合前のコミットは GitHub の PR の参照に残っている:

```bash
git fetch origin pull/17/head:refs/pull/17/head
git log refs/pull/17/head
```

| 統合前（ブランチ） | main | 件名 |
|---|---|---|
| `afd346d` | `482e84a` | Preregister E0 hypotheses and thresholds for the skinning math check |
| `c016f8b` | `a7de675` | Add E0: independent NumPy check of S1, S2, S3 and comparators |
| `ba15a3e` | `ceab7b5` | Preregister the Unity GPU Keyform and skinned-attribute experiments |
| `1c89ff7` | `151d415` | Add the Unity GPU Keyform experiment harness (E1, E2, C3) |
| `ffdc929` | `2ffa3a1` | Record E1/E2/C3 results from Unity 2022.3.22f1 (Editor and Windows Player) |
| `ade93e0` | `cf8d6a4` | Let the Windows Player run the E1 accuracy sweep (ROADMAP stage 2 asks for a Windows build) |
| `0b4d036` | `557e1f8` | Document E1/E2/C3, the GPU runtime design and decisions K-038 to K-044 |
| `ef377cb` | `2f6f8b6` | Add Unity result figures, the hybrid trade-off section and regression results |
| `2cae14e` | `8940542` | Add the P2 client diagnostic overlay (VLP2 cards) for the VRChat sessions |
| `2f2b72b` | `fcb720d` | Fix the VLP2 card checksum for exactly-zero words and draw cards as one triangle |
| `65914bb` | `7836dda` | Record the P2 Unity preflight and add its checker |
| `7f89421` | `b66edea` | Note the accuracy coverage and the Player E1 run in the GPU report |
| `63a832e` | `b1148af` | Add the v0.3 appearance track model, validator, schema and CPU reference evaluator |
| `0f956f9` | `a4496e5` | Add the module editor, appearance track authoring and the general Unity CPU runtime |
| `37f422a` | `5296d59` | Preregister the GPU appearance and geometry validation criteria |
| `6b5185b` | `f982766` | Add the general Unity GPU runtime (geometry S1+S5 and appearance LUT) and its validation |
| `f8482f2` | `6c0fd57` | Add the v0.1 migration outlook, the view-dependent demo, and fix two GPU appearance bugs |
| `187a003` | `0846a97` | Document the module editor, track semantics, appearance runtime and GPU validation results |
| `4f17ddf` | `4828f3c` | Record the first VRChat client P2 capture and add a robust card decoder |
| `570f957` | `972d649` | Add format v0.4 to Core: Pitch grid, texture/renderQueue/semantic tracks, Keyform normals |
| `9f02116` | `1ef949d` | Add v0.4 runtime, GPU and editor support (Pitch, textures, render queue, semantics, normals) |
| `501ee17` | `f07adb9` | Add lilToon extension shader and NDMF build integration, with validation |
| `87c8727` | `26cfa16` | Add v0.4 roadmap, capability notes, real-avatar summary and a PlayMode test for the CPU player |
| `ad95dba` | `146f416` | Record v0.4 test results and changelog entries |
| `fdca15a` | `a19a3f5` | Bring editor module, compatibility and GPU design docs up to v0.4 |
| `b1e3a94` | `b3fe0b2` | Allow SHA-256 digests in frozen KeyformGpuMin inputs in Gitleaks |
