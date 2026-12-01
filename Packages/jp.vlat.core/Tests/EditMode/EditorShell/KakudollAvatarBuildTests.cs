using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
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
    /// VRChat向けにKakudollのコンポーネントを外す、元のアバターを変えない、報告を書く。
    /// </summary>
    public sealed class KakudollAvatarBuildTests
    {
        private string _directory;
        private GameObject _source;
        private Transform _head;
        private SkinnedMeshRenderer _renderer;
        private Mesh _mesh;
        private Material _material;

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

        /// <summary>VRChat向けでは、Kakudollの実行時コンポーネントをすべて外し、効果を含めないことを警告することを検証します。</summary>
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
