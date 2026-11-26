# E0 results (generated)

- seed 20261126, 4096 vertices, Python 3.12.3, NumPy 1.26.4, Linux-6.6.87.2-microsoft-standard-WSL2-x86_64-with-glibc2.39, 77.9 s

| ID | status | detail |
|---|---|---|
| H-A1 | PASS | S1 max error over 2304 rigid evaluations = 4.705e-15 m |
| H-A1-n1 | FAIL | no-sigma control: smallest per-condition max error with s != 1 = 1.276e-15 m |
| H-A1-n1-posthoc | RECORDED (post-hoc split) | no-sigma control by model hypothesis: H1 smallest max error (s != 1) = 5.000e-03 m; H2 largest max error = 4.705e-15 m (under H2 the avatar scale is in the model matrix, so no runtime sigma is needed) |
| H-A1-n2 | PASS | no-K control (axis-misaligned rest): smallest per-condition max error (s >= 0.5) = 9.618e-03 m |
| H-A1-F | AS PREDICTED | literal sketch: exact when c_bind = 1 (max 3.353e-15 m); with c_bind != 1 smallest max error 4.950e-03 m (10 mm delta) |
| H-A1-b | PASS | Head-frame error / (c*w*2sin(phi/2)*|D|) max = 1.000000000; SVD vs bound rel diff 8.08e-15 |
| H-A1-b-fable | AS PREDICTED | measured S1 error / literal bound w*2sin(phi/2)*10mm reaches 2.000 (> 1 means the literal bound omits the avatar scale) |
| H-A1-m | AS PREDICTED | masked S1 vs masked reference / r(1-r)2sin(phi/2)|D| max = 0.999990280; errors against the authored reference are in two_bone_masked.csv |
| H-A2-1 | PASS | single-bone (w = 1) S2 / TBN-scaled max error = 2.107e-15 m |
| H-A2-2 | PASS | S2 error components along t' and n' (relative to c|D|) max = 3.801e-13 |
| H-A2-4 | PASS | per-vertex SVD worst case of the S2 error operator vs analytic c|b| f(chi, rho) |beta row|: max relative diff = 1.549e-08. (First implementation compared per-vertex errors instead: max relative diff 1.188e-05, max absolute diff 3.258e-15 m; relative noise is dominated by vertices with tiny |beta|.) |
| H-A2-5 | RECORDED | S2 max error <= TBN-scaled max error in 414/420 blended configs; S2/TBN-scaled ratio median 0.901, range 0.869-1.161 |
| H-A3-1a | PASS | S3 max error over the 2-bone sweep = 3.608e-15 m |
| H-D1-anchored | RECORDED | S2-A (anchored 2-bone inversion) max error over the 2-bone sweep = 1.176e-12 m |
| H-A2-3 | PASS | log-log slope over 1-5 deg: S2 2.001, TBN-scaled 2.000, similarity 2.000, Head-frame 1.000 |
| H-A3-1 | PASS | S3 on 8-bone random LBS (random rotations, non-uniform and negative bone scales): max 2.637e-15 m |
| H-A3-2 | PASS | S3 failure modes: normalised tangent min-of-max 9.887e-01 m; tangent morph kept min-of-max 2.634e-01 m |

Interpretation and derivations: docs/experiments/SKINNING_METHOD_COMPARISON.md.
