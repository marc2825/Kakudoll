using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using VLat.Core.Evaluation;
using VLat.Core.Model;
using VLat.Core.Serialization;
using VLat.Editor.Authoring;
using VLat.Runtime;
using Object = UnityEngine.Object;

namespace VLat.Tests.Edit
{
    /// <summary>
    /// アバターのビルド処理（NDMFのpassの中身。NDMFがなくても動く部分）を検証します: GPU Runtimeへの焼き込み、CPU Runtimeのまま残す、
    /// VRChat（PC）向けの静的経路、VRChatのAndroid・iOS向けにKakudollのコンポーネントを外す、元のアバターを変えない、報告を書く。
    /// </summary>
    public sealed class KakudollAvatarBuildTests
    {
        private string _directory;
        private GameObject _source;
        private Transform _head;
        private SkinnedMeshRenderer _renderer;
        private Mesh _mesh;
        private Material _material;

        [Test]
        public void PlayerPaths_ResolveProjectPathsAndKeepStreamingAssetsDefault()
        {
            string Resolve(string path) => Path.GetFullPath(KakudollViewDependentPlayer.ResolveDocumentPath(path));
            Assert.That(KakudollViewDependentPlayer.ResolveDocumentPath(" "), Is.Null);
            var absolute = Path.Combine(_directory, "view.vlat.json");
            Assert.That(KakudollViewDependentPlayer.ResolveDocumentPath(absolute), Is.EqualTo(absolute));
            Assert.That(Resolve("Assets/Local/view.vlat.json"), Is.EqualTo(Path.GetFullPath("Assets/Local/view.vlat.json")));
            Assert.That(Resolve(@"Packages\Local\view.vlat.json"), Is.EqualTo(Path.GetFullPath("Packages/Local/view.vlat.json")));
            Assert.That(Resolve("Local/view.vlat.json"), Is.EqualTo(Path.GetFullPath(Path.Combine(Application.streamingAssetsPath, "Local/view.vlat.json"))));
        }

        [SetUp]
        public void SetUp()
        {
            _directory = Path.Combine(Path.GetTempPath(), "KakudollAvatarBuild-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            _source = new GameObject("BuildAvatar");
            _head = new GameObject("Head").transform;
            _head.SetParent(_source.transform, false);
            _head.localPosition = Vector3.up * 1.5f;
            var face = new GameObject("Face");
            face.transform.SetParent(_head, false);
            _renderer = face.AddComponent<SkinnedMeshRenderer>();
            _mesh = new Mesh { name = "BuildCube" };
            var vertices = new Vector3[8];
            for (var i = 0; i < 8; i++) vertices[i] = new Vector3((i & 1) == 0 ? -.2f : .2f, (i & 2) == 0 ? -.2f : .2f, (i & 4) == 0 ? -.2f : .2f);
            _mesh.vertices = vertices;
            _mesh.triangles = new[] { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 };
            _mesh.boneWeights = Enumerable.Repeat(new BoneWeight { boneIndex0 = 0, weight0 = 1 }, 8).ToArray();
            _mesh.bindposes = new[] { _head.worldToLocalMatrix * face.transform.localToWorldMatrix };
            _mesh.RecalculateNormals(); _mesh.RecalculateTangents(); _mesh.RecalculateBounds();
            _renderer.sharedMesh = _mesh; _renderer.bones = new[] { _head }; _renderer.rootBone = _head;
            _material = new Material(Shader.Find("Kakudoll/View-Dependent Toon")) { name = "BuildFace" };
            _renderer.sharedMaterial = _material;
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_source);
            Object.DestroyImmediate(_mesh);
            Object.DestroyImmediate(_material);
            if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
        }

        /// <summary>GPUの指定では、複製のRendererだけがKakudollのMaterial・Mesh・KakudollGpuRendererに置き換わり、Playerが外れ、元は変わらないことを検証します。</summary>
        [Test]
        public void GenericGpuBuild_ReplacesCloneOnly()
        {
            var path = SaveDocument();
            AddPlayer(_source, path, KakudollBuildRuntime.Gpu);
            var clone = Object.Instantiate(_source);
            clone.name = "BuildAvatar (Clone)";
            var saved = 0;
            try
            {
                var report = KakudollAvatarBuild.BuildGeneric(clone, _ => saved++);
                Assert.That(report.errors, Is.Empty, string.Join("\n", report.errors));
                Assert.That(report.players.Single().runtime, Is.EqualTo("gpu"));
                Assert.That(report.players.Single().formatVersion, Is.EqualTo("0.4.0"));
                Assert.That(report.formatSupported, Is.EqualTo("0.1.0〜0.5.0"));
                var renderer = clone.GetComponentInChildren<SkinnedMeshRenderer>();
                Assert.That(renderer.sharedMaterial.shader.name, Is.EqualTo("Kakudoll/View-Dependent Toon"));
                Assert.That(renderer.sharedMaterial, Is.Not.SameAs(_material));
                Assert.That(renderer.sharedMesh, Is.Not.SameAs(_mesh), "番号を書いたMeshの複製");
                Assert.That(renderer.GetComponent<KakudollGpuRenderer>(), Is.Not.Null);
                Assert.That(clone.GetComponentInChildren<KakudollViewDependentPlayer>(), Is.Null, "GPUに置き換えたPlayerは外す");
                Assert.That(saved, Is.GreaterThanOrEqualTo(3), "Texture・Mesh・Materialを保存する");
                Assert.That(_renderer.sharedMaterial, Is.SameAs(_material), "元のアバターは変えない");
                Assert.That(_renderer.sharedMesh, Is.SameAs(_mesh));
                Assert.That(_source.GetComponent<KakudollViewDependentPlayer>(), Is.Not.Null);
                var reportPath = KakudollAvatarBuild.WriteReport(report);
                Assert.That(File.Exists(reportPath), Is.True);
                StringAssert.Contains("\"runtime\": \"gpu\"", File.ReadAllText(reportPath));
                File.Delete(reportPath);
            }
            finally { Object.DestroyImmediate(clone); }
        }

        /// <summary>CPUの指定ではPlayerを残し、文書のtexturesに合わせて画像の配列を用意することを検証します。</summary>
        [Test]
        public void GenericCpuBuild_KeepsPlayer()
        {
            var path = SaveDocument();
            var clone = Object.Instantiate(_source);
            try
            {
                AddPlayer(clone, path, KakudollBuildRuntime.Cpu);
                var report = KakudollAvatarBuild.BuildGeneric(clone, null);
                Assert.That(report.errors, Is.Empty, string.Join("\n", report.errors));
                Assert.That(report.players.Single().runtime, Is.EqualTo("cpu"));
                Assert.That(clone.GetComponent<KakudollViewDependentPlayer>(), Is.Not.Null);
                Assert.That(clone.GetComponentInChildren<SkinnedMeshRenderer>().sharedMaterial, Is.SameAs(_material));
            }
            finally { Object.DestroyImmediate(clone); }
        }

        /// <summary>外部のルートや頭部は、永続 ID の書き込みや Head Frame の生成より前に拒否します。</summary>
        [TestCase(false, false, KakudollBuildRuntime.Gpu)]
        [TestCase(false, true, KakudollBuildRuntime.Gpu)]
        [TestCase(false, false, KakudollBuildRuntime.Cpu)]
        [TestCase(false, true, KakudollBuildRuntime.Cpu)]
        [TestCase(true, false, KakudollBuildRuntime.Gpu)]
        [TestCase(true, true, KakudollBuildRuntime.Gpu)]
        public void ExternalTarget_IsRejectedBeforeWrites(bool vrchat, bool externalHead, KakudollBuildRuntime runtime)
        {
            var clone = Object.Instantiate(_source);
            try
            {
                var player = clone.AddComponent<KakudollViewDependentPlayer>();
                player.ConfigureLoadOnStart(externalHead ? clone.transform : _source.transform,
                    externalHead ? _head : clone.transform.Find("Head"), null, SaveDocument());
                player.BuildRuntime = runtime;
                var writes = 0;
                var state = vrchat ? KakudollAvatarBuild.PrepareVRChat(clone, "vrchat", (a, b) => writes++)
                    : KakudollAvatarBuild.PrepareGeneric(clone, "generic", true, (a, b) => writes++);
                Assert.That(state.Plans, Is.Empty);
                Assert.That(player.enabled, Is.False);
                var report = vrchat ? KakudollAvatarBuild.FinishVRChat(state, clone, _ => writes++)
                    : KakudollAvatarBuild.FinishGeneric(state, clone, _ => writes++);
                StringAssert.Contains(externalHead ? "頭部" : "ルート", report.errors.Single());
                Assert.That(report.players.Single().runtime, Is.EqualTo("none"));
                Assert.That(writes, Is.Zero);
                Assert.That(report.headFrames, Is.Empty);
                Assert.That(_head.childCount, Is.EqualTo(1));
                Assert.That(_renderer.sharedMesh, Is.SameAs(_mesh));
                Assert.That(_renderer.sharedMaterial, Is.SameAs(_material));
                Assert.That(clone.GetComponentInChildren<SkinnedMeshRenderer>().sharedMesh, Is.SameAs(_mesh));
            }
            finally { Object.DestroyImmediate(clone); }
        }

        /// <summary>階層を動かさずに CPU Player の参照だけが外部に差し替わった場合も自動実行を止めます。</summary>
        [TestCase(false)]
        [TestCase(true)]
        public void CpuBuild_RechecksPlayerOverridesAfterOptimization(bool externalHead)
        {
            var clone = Object.Instantiate(_source);
            try
            {
                var path = SaveDocument();
                AddPlayer(clone, path, KakudollBuildRuntime.Cpu);
                var state = KakudollAvatarBuild.PrepareGeneric(clone, "generic", true);
                var player = clone.GetComponent<KakudollViewDependentPlayer>();
                player.ConfigureLoadOnStart(externalHead ? clone.transform : _source.transform,
                    externalHead ? _head : clone.transform.Find("Head"), null, path);
                var report = KakudollAvatarBuild.FinishGeneric(state, clone, _ => Assert.Fail("生成物は不要"));
                StringAssert.Contains(externalHead ? "頭部" : "ルート", report.errors.Single());
                Assert.That(report.players.Single().runtime, Is.EqualTo("none"));
                Assert.That(player.enabled, Is.False);
            }
            finally { Object.DestroyImmediate(clone); }
        }

        /// <summary>最適化の途中で頭部が複製の外へ移動したときも、頭部やその下に変更を加えません。</summary>
        [Test]
        public void StaticBuild_RechecksHeadAfterOptimization()
        {
            var clone = Object.Instantiate(_source);
            Mesh copy = null;
            try
            {
                AddPlayer(clone, SaveDocument(), KakudollBuildRuntime.Gpu);
                var state = KakudollAvatarBuild.PrepareVRChat(clone, "vrchat", (a, b) => copy = (Mesh)b);
                Assert.That(copy, Is.Not.Null);
                var head = clone.transform.Find("Head");
                head.SetParent(_source.transform, false);
                var report = KakudollAvatarBuild.FinishVRChat(state, clone, _ => Assert.Fail("生成物を外部に作らない"));
                StringAssert.Contains("頭部", report.errors.Single());
                Assert.That(report.players.Single().runtime, Is.EqualTo("none"));
                Assert.That(head.childCount, Is.EqualTo(1));
                var face = head.GetComponentInChildren<SkinnedMeshRenderer>();
                Assert.That(face.sharedMesh, Is.SameAs(copy));
                Assert.That(face.sharedMaterial, Is.SameAs(_material));
                Assert.That(face.rootBone, Is.SameAs(head));
            }
            finally { Object.DestroyImmediate(clone); Object.DestroyImmediate(copy); }
        }

        /// <summary>UV に空きがない場合の対応付けでも、外に移動した Renderer は利用しません。</summary>
        [Test]
        public void NoIdFallback_RejectsDetachedRenderer()
        {
            var clone = Object.Instantiate(_source);
            try
            {
                for (var c = 4; c <= 7; c++) _mesh.SetUVs(c, new Vector4[_mesh.vertexCount]);
                AddPlayer(clone, SaveDocument(), KakudollBuildRuntime.Gpu);
                var plan = KakudollAvatarBuild.PrepareGeneric(clone, "generic", true).Plans.Single();
                Assert.That(plan.Bindings[0].Channel, Is.EqualTo(-1));
                var renderer = clone.GetComponentInChildren<SkinnedMeshRenderer>();
                var before = KakudollPersistentIds.Place(clone, plan.Bindings, plan.Index, 0);
                Assert.That(before.Slots, Is.Not.Empty);
                renderer.transform.SetParent(_source.transform, false);
                var after = KakudollPersistentIds.Place(clone, plan.Bindings, plan.Index, 0);
                Assert.That(after.Slots, Is.Empty);
                Assert.That(after.Failures.ContainsKey(0), Is.True);
            }
            finally { Object.DestroyImmediate(clone); }
        }

        /// <summary>読めない文書はエラーとして報告し、他を壊さないことを検証します。</summary>
        [Test]
        public void MissingDocument_IsReported()
        {
            var clone = Object.Instantiate(_source);
            try
            {
                AddPlayer(clone, Path.Combine(_directory, "missing.vlat.json"), KakudollBuildRuntime.Gpu);
                var report = KakudollAvatarBuild.BuildGeneric(clone, null);
                Assert.That(report.errors.Count, Is.EqualTo(1));
                Assert.That(report.players.Single().runtime, Is.EqualTo("none"));
                Assert.That(clone.GetComponentInChildren<SkinnedMeshRenderer>().sharedMaterial, Is.SameAs(_material));
            }
            finally { Object.DestroyImmediate(clone); }
        }

        /// <summary>VRChatのAndroid・iOS向けでは、Kakudollの実行時コンポーネントをすべて外し、効果を含めないことを警告することを検証します。</summary>
        [Test]
        public void VRChatBuild_RemovesAllKakudollComponents()
        {
            var clone = Object.Instantiate(_source);
            try
            {
                AddPlayer(clone, "Assets/x.vlat.json", KakudollBuildRuntime.Gpu);
                clone.GetComponentInChildren<SkinnedMeshRenderer>().gameObject.AddComponent<KakudollGpuRenderer>();
                var report = KakudollAvatarBuild.StripForVRChat(clone);
                Assert.That(report.removedComponents.Count, Is.EqualTo(2), string.Join("\n", report.removedComponents));
                Assert.That(clone.GetComponentsInChildren<MonoBehaviour>(true).Any(c => c.GetType().Assembly == typeof(KakudollViewDependentPlayer).Assembly), Is.False);
                Assert.That(report.warnings.Single(), Does.Contain("視点依存"));
            }
            finally { Object.DestroyImmediate(clone); }
        }

        /// <summary>
        /// VRChat向けの静的経路: 複製のRendererがKakudollのMaterial（_KdHeadSource = 1、_KdEnabled = 1）とMeshになり、rootBoneが頭部の子の
        /// Kakudoll Head Frame（VRCHeadChopでHead Chopから外す）になり、Kakudollの実行時コンポーネント（C#）が1つも残らず、形状はS1、
        /// 元のアバターは変わらないことを検証します。
        /// </summary>
        [Test]
        public void VRChatStaticBuild_BakesWithoutRuntimeComponents()
        {
            var path = SaveDocument();
            AddPlayer(_source, path, KakudollBuildRuntime.Gpu);
            var clone = Object.Instantiate(_source);
            var saved = 0;
            try
            {
                var renderer = clone.GetComponentInChildren<SkinnedMeshRenderer>();
                renderer.rootBone = clone.transform;   // 頭部でないrootBone（変わることを確かめる）
                renderer.gameObject.AddComponent<KakudollGpuRenderer>();
                var report = KakudollAvatarBuild.BuildVRChat(clone, _ => saved++);
                Assert.That(report.errors, Is.Empty, string.Join("\n", report.errors));
                Assert.That(report.route, Is.EqualTo("vrchat-static"));
                var entry = report.players.Single();
                Assert.That(entry.runtime, Is.EqualTo("gpu-static"));
                Assert.That(entry.gpu.headSource, Is.EqualTo("object-matrix"));
                Assert.That(entry.gpu.geometryMethod, Is.EqualTo("normal-length"));
                Assert.That(entry.gpu.staticRenderers.Count, Is.EqualTo(1), string.Join("\n", entry.gpu.staticRenderers));
                var frame = clone.transform.Find("Head/" + KakudollStaticHeadFrame.ObjectName);
                Assert.That(frame, Is.Not.Null);
                Assert.That(renderer.rootBone, Is.SameAs(frame));
                Assert.That(report.headFrames.Single(), Does.Contain("Head/" + KakudollStaticHeadFrame.ObjectName));
                HeadChopAssertions.Check(clone.transform, frame);
                Assert.That(entry.gpu.staticRenderers.Single(), Does.Contain("Head/" + KakudollStaticHeadFrame.ObjectName));
                Assert.That(renderer.sharedMesh, Is.Not.SameAs(_mesh));
                var material = renderer.sharedMaterial;
                Assert.That(material, Is.Not.SameAs(_material));
                Assert.That(material.GetFloat("_KdHeadSource"), Is.EqualTo(1f));
                Assert.That(material.GetFloat("_KdEnabled"), Is.EqualTo(1f));
                Assert.That(material.GetFloat("_KdGeometry"), Is.EqualTo(1f));
                Assert.That(clone.GetComponentsInChildren<MonoBehaviour>(true).Any(c => c.GetType().Assembly == typeof(KakudollViewDependentPlayer).Assembly),
                    Is.False, "実行時のC#を残さない: " + string.Join(", ", report.removedComponents));
                Assert.That(saved, Is.GreaterThanOrEqualTo(3), "Texture・Mesh・Materialを保存する");
                Assert.That(_renderer.rootBone, Is.SameAs(_head), "元のアバターは変えない");
                Assert.That(_head.Find(KakudollStaticHeadFrame.ObjectName), Is.Null);
                Assert.That(_source.GetComponentsInChildren(HeadChopAssertions.ComponentType, true), Is.Empty);
                Assert.That(_renderer.sharedMaterial, Is.SameAs(_material));
                Assert.That(_renderer.sharedMesh, Is.SameAs(_mesh));
                Assert.That(_source.GetComponent<KakudollViewDependentPlayer>(), Is.Not.Null);
            }
            finally { Object.DestroyImmediate(clone); }
        }

        /// <summary>VRChatではCPU Runtimeを使えないため、CPUの指定のPlayerも静的経路で焼き、診断に書くことを検証します。</summary>
        [Test]
        public void VRChatStaticBuild_CpuPlayerIsBakedStatic()
        {
            var path = SaveDocument();
            var clone = Object.Instantiate(_source);
            try
            {
                AddPlayer(clone, path, KakudollBuildRuntime.Cpu);
                var report = KakudollAvatarBuild.BuildVRChat(clone, null);
                Assert.That(report.errors, Is.Empty, string.Join("\n", report.errors));
                var entry = report.players.Single();
                Assert.That(entry.runtime, Is.EqualTo("gpu-static"));
                Assert.That(entry.diagnostics, Has.Some.Contains("CPU Runtime"));
                Assert.That(clone.GetComponent<KakudollViewDependentPlayer>(), Is.Null);
            }
            finally { Object.DestroyImmediate(clone); }
        }

        /// <summary>
        /// NDMFのVRChatのビルドと同じ2回の処理（PrepareVRChatで永続IDを書き、FinishVRChatで焼く）が、1回で元のMeshに焼く処理と同じ生成物
        /// （頂点番号・delta texture・Materialの値・rootBone・bounds）になることを検証します。
        /// </summary>
        [Test]
        public void VRChatStaticBuild_TwoPassEqualsSinglePass()
        {
            var path = SaveDocument();
            AddPlayer(_source, path, KakudollBuildRuntime.Gpu);
            var twoPass = Object.Instantiate(_source);
            var single = Object.Instantiate(_source);
            try
            {
                var state = KakudollAvatarBuild.PrepareVRChat(twoPass, "vrchat");
                var reportA = KakudollAvatarBuild.FinishVRChat(state, twoPass, _ => { });
                var reportB = KakudollAvatarBuild.BuildVRChat(single, _ => { });
                Assert.That(reportA.errors.Concat(reportB.errors), Is.Empty);
                Assert.That(reportA.buildOrder, Is.EqualTo("resolving-optimizing"));
                var a = twoPass.GetComponentInChildren<SkinnedMeshRenderer>();
                var b = single.GetComponentInChildren<SkinnedMeshRenderer>();
                Assert.That(a.rootBone.name, Is.EqualTo(b.rootBone.name));
                Assert.That(a.localBounds, Is.EqualTo(b.localBounds));
                for (var c = 4; c <= 7; c++)
                {
                    var ua = new System.Collections.Generic.List<Vector4>(); var ub = new System.Collections.Generic.List<Vector4>();
                    a.sharedMesh.GetUVs(c, ua); b.sharedMesh.GetUVs(c, ub);
                    Assert.That(ua, Is.EqualTo(ub), "uv" + c);
                    Assert.That(ua.Count(v => v.z == KakudollPersistentIds.Tag), Is.Zero, "IDの印が残らない");
                }
                var ma = a.sharedMaterial; var mb = b.sharedMaterial;
                foreach (var name in new[] { "_KdHeadBind0", "_KdHeadBind1", "_KdHeadBind2", "_KdSupport", "_KdLayout", "_KdKeys0", "_KdPitch", "_KdRowsA", "_KdLutSize" })
                    Assert.That(ma.GetVector(name), Is.EqualTo(mb.GetVector(name)), name);
                foreach (var name in new[] { "_KdHeadSource", "_KdEnabled", "_KdIndexSource", "_KdGeometry" })
                    Assert.That(ma.GetFloat(name), Is.EqualTo(mb.GetFloat(name)), name);
                var ta = (Texture2D)ma.GetTexture("_KdDelta"); var tb = (Texture2D)mb.GetTexture("_KdDelta");
                Assert.That(ta.GetPixelData<ushort>(0).ToArray(), Is.EqualTo(tb.GetPixelData<ushort>(0).ToArray()), "delta texture");
            }
            finally
            {
                Object.DestroyImmediate(twoPass);
                Object.DestroyImmediate(single);
            }
        }

        /// <summary>静的経路はMeshRendererに使えないため、MeshRendererの外観は元のままにし、対象外として報告することを検証します。</summary>
        [Test]
        public void VRChatStaticBuild_MeshRendererIsReportedAndUnchanged()
        {
            var path = SaveDocument();
            var avatar = new GameObject("PropAvatar");
            try
            {
                var head = new GameObject("Head").transform;
                head.SetParent(avatar.transform, false);
                head.localPosition = Vector3.up * 1.5f;
                var face = new GameObject("Face");
                face.transform.SetParent(head, false);
                face.AddComponent<MeshFilter>().sharedMesh = _mesh;
                var renderer = face.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = _material;
                AddPlayer(avatar, path, KakudollBuildRuntime.Gpu);
                var report = KakudollAvatarBuild.BuildVRChat(avatar, null);
                Assert.That(renderer.sharedMaterial, Is.SameAs(_material), "MeshRendererは元のまま");
                Assert.That(head.Find(KakudollStaticHeadFrame.ObjectName), Is.Null, "rootBoneを替えるRendererがなければHead Frameを作らない");
                Assert.That(report.headFrames, Is.Empty);
                Assert.That(report.warnings, Has.Some.Contains("SkinnedMeshRendererだけ"), string.Join("\n", report.warnings));
                Assert.That(avatar.GetComponentsInChildren<MonoBehaviour>(true).Any(c => c.GetType().Assembly == typeof(KakudollViewDependentPlayer).Assembly), Is.False);
            }
            finally { Object.DestroyImmediate(avatar); }
        }

        /// <summary>Android・iOSは独自のShaderを使えないビルド先として扱い、Windowsは静的経路の対象であることを検証します。</summary>
        [Test]
        public void MobileTargets_AreAndroidAndIos()
        {
            Assert.That(KakudollAvatarBuild.IsMobileTarget(BuildTarget.Android), Is.True);
            Assert.That(KakudollAvatarBuild.IsMobileTarget(BuildTarget.iOS), Is.True);
            Assert.That(KakudollAvatarBuild.IsMobileTarget(BuildTarget.StandaloneWindows64), Is.False);
        }

        private void AddPlayer(GameObject avatar, string path, KakudollBuildRuntime runtime)
        {
            var player = avatar.AddComponent<KakudollViewDependentPlayer>();
            player.ConfigureLoadOnStart(avatar.transform, avatar.transform.Find("Head"), null, path);
            player.BuildRuntime = runtime;
        }

        // 形状（Pitchの格子）と色のトラックを持つ0.4.0の文書を保存する。
        private string SaveDocument()
        {
            var binding = new MeshBinding("Head/Face", _mesh.name, 8, PositionHashUtility.Calculate(_mesh),
                new[] { new VlatMaterialSlot(0, _material.name, _material.shader.name) });
            var deltas = new[] { new Float3[8], new Float3[8] };
            deltas[0][4] = new Float3(0, 0, 0.02);
            deltas[1][5] = new Float3(0, 0.02, 0);
            var built = KeyformDocumentBuilder.CreateView(binding, VlatBlendShapeKeyformImporter.CalculateTopologyHash(_mesh),
                new[] { 0d, 0 }, new double?[] { -30, 30 }, deltas, null, -90, 90, -80, 80, "build.vlat.bin");
            Assert.That(built.Success, Is.True, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
            var track = new AppearanceTrack("color", null, AppearanceTrackKinds.Color, true, new AppearanceTarget(0, 0), "_Color", AppearanceBlendModes.Multiply,
                ViewInterpolations.Yaw, -90, 90, new[] { new AppearanceKey(0, new[] { 0.5, 0.5, 0.5, 1 }) });
            var d = built.Document;
            var document = new VlatDocument(d.Metadata, d.Buffers, d.BufferViews, d.Textures, d.AngleBands, d.Layers, d.KeyformGroups, new[] { track });
            var path = Path.Combine(_directory, "build.vlat.json");
            var save = VlatSerializer.Save(path, document, built.Buffers);
            Assert.That(save.Success, Is.True, string.Join("\n", save.Diagnostics.Select(x => x.Message)));
            return path;
        }
    }
}
