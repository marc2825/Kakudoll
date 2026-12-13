using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Anatawa12.AvatarOptimizer;
using nadena.dev.modular_avatar.core;
using nadena.dev.modular_avatar.core.vertex_filters;
using nadena.dev.ndmf;
using nadena.dev.ndmf.platform;
using nadena.dev.ndmf.runtime.components;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using VLat.Core.Serialization;
using VLat.Editor.Authoring;
using VLat.Runtime;
using VLat.Tests.Edit;
using Object = UnityEngine.Object;
using static VLat.Tests.Edit.KakudollGpuRobustnessTests;

namespace VLat.Tests.NdmfOptimizers
{
    /// <summary>
    /// Modular Avatar（1.19系）・Avatar Optimizer（1.9系）と組み合わせたNDMFのビルド（Generic と SDK 導入時の VRChat PC）の統合試験。
    /// それらがあるプロジェクトだけでコンパイルされます。ビルドの結果をGPUで読み戻し、最終のMeshの頂点を元の頂点に位置で対応づけ
    /// （製品の永続IDに頼らない独立の対応）、CPU 参照と比べます。
    /// </summary>
    [Category("Experiment")]
    public sealed class KakudollOptimizerIntegrationTests
    {
        // 判定基準（測定の前に決めた値）
        private const double MatchThreshold = KakudollPersistentIdTests.MatchThreshold;            // 残った頂点で CPU 参照と 0.1 mm
        private const double ForeignThreshold = KakudollPersistentIdTests.ForeignThreshold;        // 他のMeshの頂点は動かない
        private const double NegativeControlMinimum = KakudollPersistentIdTests.NegativeControlMinimum;  // 負対照は 1 mm 以上ずれる
        private const double PositionMatch = 1e-5;   // 静止位置の対応（float の丸めの数十倍、球の隣の頂点の間隔の100分の1以下）
        private static IEnumerable<TestCaseData> Platforms()
        {
            yield return new TestCaseData(false).SetName("{m}(Generic)");
#if KAKUDOLL_AVATARS_SDK
            yield return new TestCaseData(true).SetName("{m}(VRChatPC)");
#endif
        }

        private const string Generated = "Assets/ZZZ_GeneratedAssets";

        private readonly List<Object> _owned = new List<Object>();
        private readonly List<Rig> _rigs = new List<Rig>();
        private readonly List<string> _directories = new List<string>();
        private bool _generatedExisted;

        [SetUp]
        public void SetUp() => _generatedExisted = AssetDatabase.IsValidFolder(Generated);

        [TearDown]
        public void TearDown()
        {
            // NDMFは、複製が参照するメモリ上のアセット（試験で作った体のMesh・Material）も生成物の保存先に入れる。先に保存先を消してから、残りを壊す。
            // 試験体（Rig）のMesh・Materialも同じ。Rigは保存先を消した後で片づける。
            foreach (var o in _owned) if (o is GameObject && o != null) Object.DestroyImmediate(o);
            if (!_generatedExisted && AssetDatabase.IsValidFolder(Generated)) AssetDatabase.DeleteAsset(Generated);
            foreach (var rig in _rigs) rig.Dispose();
            _rigs.Clear();
            foreach (var o in _owned) if (o != null && !EditorUtility.IsPersistent(o)) Object.DestroyImmediate(o);
            _owned.Clear();
            foreach (var d in _directories) if (Directory.Exists(d)) Directory.Delete(d, true);
            _directories.Clear();
        }

        /// <summary>
        /// AAO Merge Skinned Mesh（顔と体を、空間の違う（回転・スケール1.3の）Rendererに結合）の後の最終のMeshに焼き、CPU 参照に一致する。
        /// 顔は首とのblendの頂点（局所枠）を含む。
        /// 以前の順（結合の前に焼く）の結果も記録する: 監査は「結合の後に不一致になる」と予想したが、AAO 1.9.25 では再現しなかった
        /// （頂点番号のUVは頂点と一緒に運ばれ、法線は新しいbindposeと整合し、AAOがKakudollGpuRendererの参照を結合後のRendererへ写す）。
        /// 以前の順が失敗する負対照は、MAが顔を切った後に焼く試験と、Meshの空間のスケールで法線を単位長に直す模擬（KakudollPersistentIdTests）にある。
        /// </summary>
        [TestCaseSource(nameof(Platforms))]
        public void AaoMergeSkinnedMesh_MatchesCpuReference(bool vrchat)
        {
            var rig = NewRig(out var body, allHead: false);
            var merged = new GameObject("Merged") { layer = rig.Face.gameObject.layer };
            merged.transform.SetParent(rig.Root.transform, false);
            merged.transform.localPosition = new Vector3(0.1f, 0.3f, -0.05f);
            merged.transform.localRotation = Quaternion.Euler(0, 40, 15);
            merged.transform.localScale = Vector3.one * 1.3f;
            merged.AddComponent<SkinnedMeshRenderer>();
            var merge = merged.AddComponent<MergeSkinnedMesh>();
            merge.Initialize(2);
            merge.SourceSkinnedMeshRenderers.Add(rig.Face);
            merge.SourceSkinnedMeshRenderers.Add(body);

            var result = Process(rig.Root, vrchat);
            var check = Verify(rig, result, "merge");
            Assert.That(check.FinalRenderer.name, Is.EqualTo("Merged"), "結合したRendererに焼く");
            Assert.That(check.Foreign, Is.GreaterThan(0), "体の頂点が同じRendererにある");
            Assert.That(check.FinalRenderer.sharedMaterials.Any(m => m != null && m.shader == body.sharedMaterial.shader),
                Is.True, "結合した体の slot に元の Shader が残る");
            var gpu = result.Report.players.Single().gpu;
            Assert.That(gpu.placement, Is.EqualTo("persistent-id"));
            Assert.That(gpu.idResolvedVertices, Is.EqualTo(gpu.idTaggedVertices).And.GreaterThan(0), "IDの解決率 100%");
            Assert.That(gpu.removedKeyformVertices, Is.Zero, "結合では頂点は消えない");
            Assert.That(gpu.placementResidual, Is.LessThanOrEqualTo(KakudollPersistentIdTests.ResidualThreshold));

            if (vrchat) return; // 以下は Generic の旧順序の記録。

            // 以前の順（結合の前に焼く）の記録。焼いたアバターをそのまま同じ設定でビルドする（Kakudollの部品はもう外れている）。合否には使わない。
            var early = Own(Object.Instantiate(rig.Root));
            var earlyReport = KakudollAvatarBuild.BuildGeneric(early, _ => { });
            Assert.That(earlyReport.errors, Is.Empty, string.Join("\n", earlyReport.errors));
            var earlyResult = Process(early);
            var before = Verify(rig, earlyResult, "merge bake-before-merge (observation)", expectMatch: false);
            Debug.Log($"[KakudollOptimizer] bake-before-merge observation: worst {before.Worst * 1000:F5} mm (head-rigid {before.WorstRigid * 1000:F5}, " +
                      $"local-frame {before.WorstFrame * 1000:F5}), NaN {before.NaN}; negative-control threshold {NegativeControlMinimum * 1000:F1} mm");
        }

        /// <summary>AAO Remove Mesh In Box（差分のある頂点の一部を消す）の後に焼き、残った頂点が一致し、消えた頂点の数が報告される。</summary>
        [TestCaseSource(nameof(Platforms))]
        public void AaoRemoveMeshInBox_RemainingVerticesMatch_RemovedAreReported(bool vrchat)
        {
            var rig = NewRig(out _);
            var bounds = rig.Mesh.bounds;
            var remove = rig.Face.gameObject.AddComponent<RemoveMeshInBox>();
            remove.Initialize(1);
            var center = bounds.center + Vector3.Scale(bounds.extents, new Vector3(0.6f, 0.4f, 0.6f));
            var box = new RemoveMeshInBox.BoundingBox { Center = center, Size = bounds.extents, Rotation = Quaternion.identity };
            remove.Boxes = new[] { box };
            var result = Process(rig.Root, vrchat);
            var check = Verify(rig, result, "remove-in-box");
            var gpu = result.Report.players.Single().gpu;
            Assert.That(gpu.idResolvedVertices, Is.EqualTo(gpu.idTaggedVertices), "IDの解決率 100%");
            Assert.That(gpu.removedKeyformVertices, Is.GreaterThan(0), "箱の中の差分のある頂点が消える");
            Assert.That(check.Matched, Is.EqualTo(gpu.idTaggedVertices), "位置で対応づけた頂点の数とIDの付いた頂点の数");
        }

        /// <summary>AAO Trace and Optimize（既定の設定）の後に焼き、一致する。</summary>
        [TestCaseSource(nameof(Platforms))]
        public void AaoTraceAndOptimize_MatchesCpuReference(bool vrchat)
        {
            var rig = NewRig(out _);
            rig.Root.AddComponent<TraceAndOptimize>();
            var result = Process(rig.Root, vrchat);
            var check = Verify(rig, result, "trace-and-optimize");
            var gpu = result.Report.players.Single().gpu;
            Assert.That(gpu.idResolvedVertices, Is.EqualTo(gpu.idTaggedVertices), "IDの解決率 100%");
            Debug.Log($"[KakudollOptimizer] trace-and-optimize: final renderer {check.FinalRenderer.name}, foreign {check.Foreign}, removed {gpu.removedKeyformVertices}");
        }

        /// <summary>MA Mesh Cutter（軸で切る）・Shape Changer の削除・Mesh Settings の後に焼き、残った頂点が一致する。</summary>
        [TestCaseSource(nameof(Platforms))]
        public void MaMeshCutterShapeChangerAndMeshSettings_RemainingVerticesMatch(bool vrchat)
        {
            var rig = NewRig(out var body);
            // Shape Changer の削除: 体のMeshにBlendShapeを足し、それが動かす頂点を消す（体はKakudollの対象外のMesh）。
            var bodyMesh = body.sharedMesh;
            var dp = new Vector3[bodyMesh.vertexCount];
            for (var i = 0; i < 4; i++) dp[i] = Vector3.up * 0.05f;   // MA は「しきい値（既定 0.01 m）より大きい」で選ぶ
            bodyMesh.AddBlendShapeFrame("Hide", 100, dp, null, null);
            var changer = new GameObject("HideBodyPart");
            changer.transform.SetParent(rig.Root.transform, false);
            changer.AddComponent<ModularAvatarShapeChanger>().Shapes = new List<ChangedShape>
            {
                new ChangedShape { Object = new AvatarObjectReference(body.gameObject), ShapeName = "Hide", ChangeType = ShapeChangeType.Delete },
            };
            // Mesh Cutter: 顔の右側（差分のある頂点を含む）を軸で切る。
            var cutter = new GameObject("CutFace");
            cutter.transform.SetParent(rig.Root.transform, false);
            cutter.AddComponent<ModularAvatarMeshCutter>().Object = new AvatarObjectReference(rig.Face.gameObject);
            var axis = cutter.AddComponent<VertexFilterByAxisComponent>();
            axis.Center = rig.Mesh.bounds.center + Vector3.right * rig.Mesh.bounds.extents.x * 0.5f;
            axis.Axis = Vector3.right;
            // Mesh Settings: bounds とアンカーの上書き（頂点は変えない）。
            var settings = rig.Root.AddComponent<ModularAvatarMeshSettings>();
            settings.InheritBounds = ModularAvatarMeshSettings.InheritMode.Set;
            settings.RootBone = new AvatarObjectReference(rig.Hips.gameObject);
            settings.Bounds = new Bounds(Vector3.zero, Vector3.one * 3);
            var result = Process(rig.Root, vrchat);
            var check = Verify(rig, result, "ma-cutter-shape-settings");
            var gpu = result.Report.players.Single().gpu;
            Assert.That(gpu.idResolvedVertices, Is.EqualTo(gpu.idTaggedVertices), "IDの解決率 100%");
            Assert.That(gpu.removedKeyformVertices, Is.GreaterThan(0), "Mesh Cutterで差分のある頂点が消える");
            Assert.That(check.Matched, Is.EqualTo(gpu.idTaggedVertices));
            var finalBody = result.Avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true).Single(r => r.name == "Body");
            Assert.That(finalBody.sharedMesh.vertexCount, Is.LessThan(bodyMesh.vertexCount), "Shape Changer の削除が体の頂点を消した（試験体が削除を含む）");

            if (vrchat) return; // 以下は CPU Player を残せる Generic だけで行う。

            // 負対照: 以前の順（Transforming で Modular Avatar の後に焼く）。KakudollをCPUのままにしてMAだけを処理し、その結果を1回で焼く。
            // MAが顔のMeshを切った後なので、文書のMesh（頂点数・位置のハッシュ）と照合できず、形状が焼けない。
            var late = Own(Object.Instantiate(rig.Root));
            late.GetComponent<KakudollViewDependentPlayer>().BuildRuntime = KakudollBuildRuntime.Cpu;
            var lateResult = Process(late);
            var player = lateResult.Avatar.GetComponent<KakudollViewDependentPlayer>();
            Assert.That(player, Is.Not.Null, "CPU RuntimeのPlayerは残る");
            player.BuildRuntime = KakudollBuildRuntime.Gpu;
            var lateReport = KakudollAvatarBuild.BuildGeneric(lateResult.Avatar, _ => { });
            var lateGpu = lateReport.players.Single().gpu;
            var unresolved = lateGpu == null || lateGpu.affectedVertices == 0;
            Debug.Log("[KakudollOptimizer] ma negative control (bake after MA): " + (lateGpu == null ? "no GPU build" :
                "affected " + lateGpu.affectedVertices + ", " + string.Join(" / ", lateGpu.unsupported)) + " " + string.Join(" / ", lateReport.errors));
            Assert.That(unresolved, Is.True, "MAが顔を切った後に焼く以前の順では、文書のMeshを照合できない（検出できる）");
        }

        // ---- 試験体 ----

        // 頭部剛体だけの顔（行列の方式で厳密）と、Kakudollの対象外の体（UV4〜7なし、別のMaterial）。NDMFのアバターのルートとPlayerを付ける。
        private Rig NewRig(out SkinnedMeshRenderer body, bool allHead = true)
        {
            var spec = RigSpec.Fixed();
            spec.AllHead = allHead;
            var rig = new Rig(spec);
            _rigs.Add(rig);
            try
            {
                rig.Root.AddComponent<NDMFAvatarRoot>();
                var bodyObject = new GameObject("Body") { layer = rig.Face.gameObject.layer };
                bodyObject.transform.SetParent(rig.Root.transform, false);
                body = bodyObject.AddComponent<SkinnedMeshRenderer>();
                var mesh = Own(new Mesh { name = "OptimizerBody" });
                var vertices = new Vector3[8];
                var center = bodyObject.transform.InverseTransformPoint(rig.Spine.position);
                for (var i = 0; i < 8; i++) vertices[i] = center + new Vector3((i & 1) == 0 ? -.12f : .12f, (i & 2) == 0 ? -.15f : .15f, (i & 4) == 0 ? -.08f : .08f);
                mesh.vertices = vertices;
                mesh.triangles = new[] { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 };
                mesh.boneWeights = Enumerable.Repeat(new BoneWeight { boneIndex0 = 0, weight0 = 1 }, 8).ToArray();
                mesh.bindposes = new[] { rig.Spine.worldToLocalMatrix * bodyObject.transform.localToWorldMatrix };
                mesh.RecalculateNormals(); mesh.RecalculateTangents(); mesh.RecalculateBounds();
                body.sharedMesh = mesh; body.bones = new[] { rig.Spine }; body.rootBone = rig.Spine;
                body.sharedMaterial = Own(new Material(Shader.Find("Unlit/Color")) { name = "OptimizerBodyMat" });
                var directory = Path.Combine(Path.GetTempPath(), "KakudollOptimizer-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(directory);
                _directories.Add(directory);
                var path = Path.Combine(directory, "optimizer.vlat.json");
                Assert.That(VlatSerializer.Save(path, rig.Document, rig.Buffers).Success, Is.True);
                var player = rig.Root.AddComponent<KakudollViewDependentPlayer>();
                player.ConfigureLoadOnStart(rig.Root.transform, rig.Head, null, path);
                player.BuildRuntime = KakudollBuildRuntime.Gpu;
                return rig;
            }
            catch
            {
                _rigs.Remove(rig);
                rig.Dispose();
                throw;
            }
        }

        private sealed class Processed
        {
            internal GameObject Avatar;
            internal KakudollAvatarBuildReport Report;
        }

        // NDMFは複製を前へ2 m動かすので、元の位置へ戻す（CPU 参照と同じworldにする）。
        private Processed Process(GameObject avatar, bool vrchat = false)
        {
            if (vrchat)
            {
                if (KakudollAvatarBuild.BuildsForMobile()) Assert.Ignore("PC 向けのビルドで確認します。");
                Object.DestroyImmediate(avatar.GetComponent<NDMFAvatarRoot>());
                avatar.AddComponent<Animator>();
                avatar.AddComponent(Type.GetType("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor, VRCSDK3A", true));
            }
            var platform = vrchat ? PlatformRegistry.GetPrimaryPlatformForAvatar(avatar) : GenericPlatform.Instance;
            if (vrchat) Assert.That(platform?.QualifiedName, Is.EqualTo(WellKnownPlatforms.VRChatAvatar30));
            var before = Directory.Exists(KakudollAvatarBuild.ReportFolder) ? new HashSet<string>(Directory.GetFiles(KakudollAvatarBuild.ReportFolder)) : new HashSet<string>();
            GameObject processed = null;
            var errors = ErrorReport.CaptureErrors(() => processed = AvatarProcessor.ManualProcessAvatar(avatar, platform));
            if (processed != null) Own(processed);
            var fatal = errors.Where(e => e.TheError.Severity >= ErrorSeverity.Error).Select(e => e.Plugin?.DisplayName + ": " + e.TheError.ToMessage()).ToArray();
            Assert.That(fatal, Is.Empty, "NDMFのエラー:\n" + string.Join("\n", fatal));
            foreach (var e in errors.Where(e => e.TheError.Severity < ErrorSeverity.Error))
                Debug.Log("[KakudollOptimizer] NDMF " + e.TheError.Severity + " " + e.Plugin?.DisplayName + ": " + e.TheError.ToMessage());
            Assert.That(processed, Is.Not.Null);
            processed.transform.SetPositionAndRotation(avatar.transform.position, avatar.transform.rotation);
            var created = Directory.Exists(KakudollAvatarBuild.ReportFolder)
                ? Directory.GetFiles(KakudollAvatarBuild.ReportFolder).Where(f => !before.Contains(f)).OrderBy(File.GetLastWriteTimeUtc).LastOrDefault() : null;
            var report = created != null ? JsonUtility.FromJson<KakudollAvatarBuildReport>(File.ReadAllText(created)) : null;
            if (vrchat)
            {
                Assert.That(report, Is.Not.Null);
                Assert.That(report.errors, Is.Empty, string.Join("\n", report.errors));
                Assert.That(report.route, Is.EqualTo("vrchat-static"));
                Assert.That(report.players.Single().runtime, Is.EqualTo("gpu-static"));
                Assert.That(processed.GetComponentsInChildren<MonoBehaviour>(true).Where(c => c != null &&
                    c.GetType().Assembly == typeof(KakudollViewDependentPlayer).Assembly), Is.Empty);
            }
            if (report != null)
                foreach (var w in report.warnings) Debug.Log("[KakudollOptimizer] Kakudoll warning: " + w);
            return new Processed { Avatar = processed, Report = report ?? new KakudollAvatarBuildReport() };
        }

        private sealed class CheckResult
        {
            internal SkinnedMeshRenderer FinalRenderer;
            internal double Worst;
            internal int Matched;
            internal int Foreign;
            internal int NaN;
            internal int Ambiguous;
            internal double WorstRigid, WorstFrame;
        }

        // 最終のアバターの形状のRendererを読み戻し、静止位置で元の頂点に対応づけて CPU 参照と比べる。
        private CheckResult Verify(Rig rig, Processed processed, string label, bool expectMatch = true)
        {
            var avatar = processed.Avatar;
            var vrchat = processed.Report.route == "vrchat-static";
            if (vrchat) label += " VRChat PC";
            var renderer = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .FirstOrDefault(r => r.sharedMaterials.Any(m => m != null && m.HasProperty("_KdGeometry") && m.GetFloat("_KdGeometry") > 0.5f));
            Assert.That(renderer, Is.Not.Null, label + ": 形状を焼いたRendererがありません");
            var material = renderer.sharedMaterials.First(m => m != null && m.HasProperty("_KdGeometry") && m.GetFloat("_KdGeometry") > 0.5f);
            // 製品と同じ条件で読む: 形状のRendererに頭部の行列を渡す部品（KakudollGpuRenderer）がなければ、行列なしで描く。
            // 頭部は部品が読むTransform（最適化で名前・階層が変わっても同じ）。
            var drivers = avatar.GetComponentsInChildren<KakudollGpuRenderer>(true);
            var driver = drivers.FirstOrDefault(d => d.TargetRenderer == renderer);
            var anyHead = (driver != null ? driver : drivers.FirstOrDefault(d => d.Head != null))?.Head;
            // Trace and Optimize で Bone 名が変わるので、静的経路では Head Frame の親の姿勢を元と比較する。
            var head = vrchat ? renderer.rootBone.parent :
                anyHead != null ? anyHead : avatar.GetComponentsInChildren<Transform>(true).First(t => t.name == "Head");
            Debug.Log($"[KakudollOptimizer] {label}: driver on final renderer {driver != null}, head {head.name} under {(head.parent != null ? head.parent.name : "-")}");
            if (vrchat)
            {
                Assert.That(material.GetFloat("_KdHeadSource"), Is.EqualTo(1f));
                Assert.That(renderer.rootBone.name, Is.EqualTo(KakudollStaticHeadFrame.ObjectName));
                HeadChopAssertions.Check(avatar.transform, renderer.rootBone);
                Assert.That(Vector3.Distance(head.position, rig.Head.position), Is.LessThan(PositionMatch));
                Assert.That(Quaternion.Angle(head.rotation, rig.Head.rotation), Is.LessThan(0.1f));
            }
            else if (expectMatch) Assert.That(driver, Is.Not.Null, label + ": 形状のRendererに頭部の行列を渡す部品がない");
            using var probe = new IndexProbe(renderer, head, renderer.sharedMesh, material);
            if (driver == null) probe.RemoveDriver();
            probe.Geometry = false;
            var rest = probe.Read(rig.CameraAtHeadLocal(0, 0, 0.8), 0);
            probe.Geometry = true;
            var original = rig.Reference(0, 0, new bool[rig.Mesh.vertexCount]);
            // 製品の既定で形状が効く頂点: 差分があり、頭部剛体か局所枠を作れる頂点。
            var eligible = Enumerable.Range(0, rig.Mesh.vertexCount).Select(o => rig.HasDelta[o] && (rig.HeadRigid[o] || rig.FrameUsable[o])).ToArray();
            var map = MatchByPosition(rest, original, eligible, rig.HeadRigid);
            var result = new CheckResult { FinalRenderer = renderer, Matched = map.Count(o => o >= 0), Foreign = map.Count(o => o == -1), Ambiguous = map.Count(o => o == -2) };
            // S1 は長さ 0 の法線でスケールを復元できない。最終の Mesh の法線から独立に判定し、該当する頂点の静止も検査する。
            var normals = renderer.sharedMesh.normals;
            if (vrchat) Assert.That(normals.Length, Is.EqualTo(map.Length));
            var stationary = map.Select((o, f) => vrchat && o >= 0 && rig.HeadRigid[o] && rig.HasDelta[o] &&
                normals[f].magnitude <= 1e-6f).ToArray();
            double stationaryWorst = 0;
            double foreignWorst = 0;
            var nan = 0;
            foreach (var (yaw0, pitch0) in new[] { (35.0, 10.0), (-70.0, -15.0), (150.0, 30.0) })
            {
                var camera = rig.CameraAtHeadLocal(yaw0, pitch0, 0.8);
                rig.HeadAngles(camera, out var yaw, out var pitch);
                var reference = rig.Reference(yaw, pitch, eligible);
                var gpu = probe.Read(camera, 0);
                for (var f = 0; f < gpu.Length; f++)
                {
                    if (map[f] == -2) continue;   // 同じ位置に、効き方の違う元の頂点がある（球の極など）。数だけ記録する
                    var e = map[f] >= 0 && !stationary[f] ? (gpu[f] - reference[map[f]]).Magnitude : (gpu[f] - rest[f]).Magnitude;
                    if (double.IsNaN(e)) { nan++; if (map[f] >= 0) result.NaN++; continue; }
                    if (map[f] < 0) { foreignWorst = Math.Max(foreignWorst, e); continue; }
                    if (stationary[f]) { stationaryWorst = Math.Max(stationaryWorst, e); continue; }
                    result.Worst = Math.Max(result.Worst, e);
                    if (rig.HeadRigid[map[f]]) result.WorstRigid = Math.Max(result.WorstRigid, e);
                    else result.WorstFrame = Math.Max(result.WorstFrame, e);
                }
            }
            Debug.Log($"[KakudollOptimizer] {label}: renderer {renderer.name}, matched {result.Matched}, foreign {result.Foreign}, ambiguous {result.Ambiguous}, " +
                      $"worst {result.Worst * 1000:F5} mm (head-rigid {result.WorstRigid * 1000:F5}, local-frame {result.WorstFrame * 1000:F5}), foreign {foreignWorst:E3} m, NaN {nan}");
            if (!expectMatch) return result;
            if (vrchat)
            {
                var count = stationary.Count(v => v);
                Debug.Log($"[KakudollOptimizer] {label}: zero normal {count}, worst movement {stationaryWorst:E3} m");
                Assert.That(count, Is.EqualTo(processed.Report.players.Single().gpu.excludedDegenerateVertices).And.GreaterThan(0));
                Assert.That(stationaryWorst, Is.LessThanOrEqualTo(ForeignThreshold), label + ": S1 の対象外の頂点は動かない");
                Assert.That(map.Count(o => o >= 0 && eligible[o]), Is.GreaterThan(count));
            }
            Assert.That(nan, Is.Zero, label + ": NaN");
            Assert.That(result.Matched, Is.GreaterThan(0), label + ": 元の頂点に対応づけられない");
            // 位置で決まらない頂点は、元のMeshで同じ位置に効き方の違う頂点を持つ頂点（球の極の輪）だけのはず（比較が空にならないことの確認）。
            var originalAmbiguous = MatchByPosition(original, original, eligible, rig.HeadRigid).Count(o => o == -2);
            Assert.That(result.Ambiguous, Is.LessThanOrEqualTo(originalAmbiguous), label + ": 位置で決まらない頂点が元のMeshより多い");
            Assert.That(result.Worst, Is.LessThanOrEqualTo(MatchThreshold), label + ": 残った頂点で CPU 参照と 0.1 mm");
            Assert.That(foreignWorst, Is.LessThanOrEqualTo(ForeignThreshold), label + ": 他のMeshの頂点は動かない");
            return result;
        }

        // 最終の頂点 → 静止位置が同じ元の頂点（−1: 他のMesh、−2: 同じ位置に効き方の違う元の頂点がある）。
        // 同じ位置の元の頂点（球の継ぎ目・極）は差分も同じなので、効き方（対象か・頭部剛体か）が同じならどれでもよい。
        private static int[] MatchByPosition(Vector3d[] final, Vector3d[] original, bool[] eligible, bool[] rigid)
        {
            const double cell = 1e-3;
            (long, long, long) Key(Vector3d p) => ((long)Math.Floor(p.X / cell), (long)Math.Floor(p.Y / cell), (long)Math.Floor(p.Z / cell));
            var grid = new Dictionary<(long, long, long), List<int>>();
            for (var o = 0; o < original.Length; o++)
            {
                var k = Key(original[o]);
                if (!grid.TryGetValue(k, out var list)) grid[k] = list = new List<int>();
                list.Add(o);
            }
            var map = new int[final.Length];
            for (var f = 0; f < final.Length; f++)
            {
                map[f] = -1;
                var (x, y, z) = Key(final[f]);
                var best = PositionMatch;
                for (var dx = -1; dx <= 1; dx++)
                for (var dy = -1; dy <= 1; dy++)
                for (var dz = -1; dz <= 1; dz++)
                {
                    if (!grid.TryGetValue((x + dx, y + dy, z + dz), out var list)) continue;
                    foreach (var o in list)
                    {
                        var d = (final[f] - original[o]).Magnitude;
                        if (d > PositionMatch) continue;
                        if (map[f] >= 0 && (eligible[map[f]] != eligible[o] || rigid[map[f]] != rigid[o])) { map[f] = -2; break; }
                        if (map[f] != -2 && d <= best) { best = d; map[f] = o; }
                    }
                    if (map[f] == -2) break;
                }
                if (map[f] == -2) continue;
            }
            return map;
        }

        private T Own<T>(T o) where T : Object
        {
            _owned.Add(o);
            return o;
        }
    }
}
