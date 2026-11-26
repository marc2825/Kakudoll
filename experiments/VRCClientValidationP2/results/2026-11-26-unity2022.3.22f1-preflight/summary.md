# P2 preflight (Unity Editor only, NOT VRChat client evidence)

- Unity 2022.3.22f1, NVIDIA GeForce RTX 3060 Ti, Direct3D11; AssetBundle (Player shader compile) built: True
- Component types on the P2 avatar: UnityEngine.Transform, UnityEngine.Animator, VRC.SDK3.Avatars.Components.VRCAvatarDescriptor, VRC.Core.PipelineManager, VRC.SDK3.Avatars.Components.VRCHeadChop, VRC.SDK3.Dynamics.Constraint.Components.VRCParentConstraint, UnityEngine.SkinnedMeshRenderer
- SDK Build & Test: NOT RUN (human only); client items: NOT RUN

| card | avatar scale | normalOS length | tangentOS length | S1 world delta (mm) | model column lengths | ratio vs expectation |
|---|---|---|---|---|---|---|
| 10 | 1 | 1 | 1 | 10.00000 | 1, 1, 1 | normal 1, S1 1 |
| 10 | 2 | 2 | 2 | 20.00000 | 1, 1, 1 | normal 1, S1 1 |
| 11 | 1 | 1 | 1 | 10.00000 | 1, 1, 1 | blend card: recorded only |
| 11 | 2 | 2 | 2 | 20.00000 | 1, 1, 1 | blend card: recorded only |
| 12 | 1 | 100 | 100 | 10.00000 | 1, 1, 1 | normal 1, S1 1 |
| 12 | 2 | 200 | 200 | 20.00000 | 1, 1, 1 | normal 1, S1 1 |
