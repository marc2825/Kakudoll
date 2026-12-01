using System;
using System.IO;
using System.Linq;
using nadena.dev.ndmf;
using nadena.dev.ndmf.platform;
using nadena.dev.ndmf.runtime.components;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using VLat.Core.Evaluation;
using VLat.Core.Model;
using VLat.Core.Serialization;
using VLat.Editor.Authoring;
using VLat.Runtime;
using Object = UnityEngine.Object;

namespace VLat.Tests.Ndmf
{
    /// <summary>
    /// NDMFのpluginの統合試験（NDMFがあるプロジェクトでだけコンパイルされます）。NDMFのGeneric platformで手動の焼き込みをし、
    /// 複製だけにGPU Runtimeが組み込まれ、元のアバターとアセットが変わらず、報告が書かれることを確かめます。
    /// </summary>
    [Category("Experiment")]
    public sealed class KakudollNdmfTests
    {
        private const string Generated = "Assets/ZZZ_GeneratedAssets";
        private string _directory;
        private GameObject _avatar;
        private Mesh _mesh;
        private Material _material;
        private bool _generatedExisted;

        [SetUp]
        public void SetUp()
        {
            _generatedExisted = AssetDatabase.IsValidFolder(Generated);
            _directory = Path.Combine(Path.GetTempPath(), "KakudollNdmf-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            _avatar = new GameObject("NdmfAvatar");
            _avatar.AddComponent<NDMFAvatarRoot>();
            var head = new GameObject("Head").transform;
            head.SetParent(_avatar.transform, false);
            head.localPosition = Vector3.up * 1.5f;
            var face = new GameObject("Face");
            face.transform.SetParent(head, false);
            var renderer = face.AddComponent<SkinnedMeshRenderer>();
            _mesh = new Mesh { name = "NdmfCube" };
            var vertices = new Vector3[8];
            for (var i = 0; i < 8; i++) vertices[i] = new Vector3((i & 1) == 0 ? -.2f : .2f, (i & 2) == 0 ? -.2f : .2f, (i & 4) == 0 ? -.2f : .2f);
            _mesh.vertices = vertices;
            _mesh.triangles = new[] { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 };
            _mesh.boneWeights = Enumerable.Repeat(new BoneWeight { boneIndex0 = 0, weight0 = 1 }, 8).ToArray();
            _mesh.bindposes = new[] { head.worldToLocalMatrix * face.transform.localToWorldMatrix };
            _mesh.RecalculateNormals(); _mesh.RecalculateTangents(); _mesh.RecalculateBounds();
            renderer.sharedMesh = _mesh; renderer.bones = new[] { head }; renderer.rootBone = head;
            _material = new Material(Shader.Find("Kakudoll/View-Dependent Toon")) { name = "NdmfFace" };
            renderer.sharedMaterial = _material;
            var binding = new MeshBinding("Head/Face", _mesh.name, 8, PositionHashUtility.Calculate(_mesh),
                new[] { new VlatMaterialSlot(0, _material.name, _material.shader.name) });
            var deltas = new[] { new Float3[8], new Float3[8] };
            deltas[0][4] = new Float3(0, 0, 0.02);
            deltas[1][5] = new Float3(0.02, 0, 0);
            var built = KeyformDocumentBuilder.Create(binding, VlatBlendShapeKeyformImporter.CalculateTopologyHash(_mesh), new[] { -45d, 45 }, deltas, -90, 90, "ndmf.vlat.bin");
            Assert.That(built.Success, Is.True);
            var path = Path.Combine(_directory, "ndmf.vlat.json");
            Assert.That(VlatSerializer.Save(path, built.Document, built.Buffers).Success, Is.True);
            var player = _avatar.AddComponent<KakudollViewDependentPlayer>();
            player.ConfigureLoadOnStart(_avatar.transform, head, null, path);
            player.BuildRuntime = KakudollBuildRuntime.Gpu;
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_avatar);
            Object.DestroyImmediate(_mesh);
            Object.DestroyImmediate(_material);
            if (!_generatedExisted && AssetDatabase.IsValidFolder(Generated)) AssetDatabase.DeleteAsset(Generated);
            if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
        }

        /// <summary>Generic platformの手動の焼き込みで、複製だけがGPU Runtimeになり、元は変わらず、報告が書かれることを検証します。</summary>
        [Test]
        public void GenericPlatform_BakesGpuRuntimeIntoCloneOnly()
        {
            var before = Directory.Exists(KakudollAvatarBuild.ReportFolder) ? Directory.GetFiles(KakudollAvatarBuild.ReportFolder).Length : 0;
            var processed = AvatarProcessor.ManualProcessAvatar(_avatar, GenericPlatform.Instance);
            try
            {
                Assert.That(processed, Is.Not.Null);
                var renderer = processed.GetComponentInChildren<SkinnedMeshRenderer>();
                Assert.That(renderer.sharedMaterial.shader.name, Is.EqualTo("Kakudoll/View-Dependent Toon"));
                Assert.That(renderer.sharedMaterial, Is.Not.SameAs(_material));
                Assert.That(renderer.GetComponent<KakudollGpuRenderer>(), Is.Not.Null, "一般UnityではC#のドライバーを使う");
                Assert.That(processed.GetComponent<KakudollViewDependentPlayer>(), Is.Null);
                Assert.That(AssetDatabase.Contains(renderer.sharedMaterial) || AssetDatabase.Contains(renderer.sharedMesh), Is.True, "生成物はNDMFの保存先に保存");
                var source = _avatar.GetComponentInChildren<SkinnedMeshRenderer>();
                Assert.That(source.sharedMaterial, Is.SameAs(_material), "元のアバターは変えない");
                Assert.That(source.sharedMesh, Is.SameAs(_mesh));
                Assert.That(_avatar.GetComponent<KakudollViewDependentPlayer>(), Is.Not.Null);
                var after = Directory.GetFiles(KakudollAvatarBuild.ReportFolder);
                Assert.That(after.Length, Is.GreaterThan(before), "報告を書く");
            }
            finally { Object.DestroyImmediate(processed); }
        }
    }
}
