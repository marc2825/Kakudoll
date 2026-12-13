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

#if KAKUDOLL_AVATARS_SDK
        /// <summary>実 SDK の PC 向け NDMF ビルドで、複製に静的経路と VRCHeadChop が残ることを確認します。クライアントは起動しません。</summary>
        [Test]
        public void VRChatPlatform_BakesStaticWithSdkHeadChop()
        {
            if (KakudollAvatarBuild.BuildsForMobile()) Assert.Ignore("PC 向けのビルドで確認します。");
            Object.DestroyImmediate(_avatar.GetComponent<NDMFAvatarRoot>());
            var descriptor = _avatar.AddComponent(Type.GetType("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor, VRCSDK3A", true));
            var platform = PlatformRegistry.GetPrimaryPlatformForAvatar(_avatar);
            Assert.That(platform?.QualifiedName, Is.EqualTo(WellKnownPlatforms.VRChatAvatar30));
            var processed = AvatarProcessor.ManualProcessAvatar(_avatar, platform);
            try
            {
                Assert.That(processed, Is.Not.Null);
                var renderer = processed.GetComponentInChildren<SkinnedMeshRenderer>();
                Assert.That(renderer.sharedMaterial, Is.Not.SameAs(_material));
                Assert.That(renderer.sharedMaterial.GetFloat("_KdHeadSource"), Is.EqualTo(1f));
                Assert.That(renderer.sharedMaterial.GetFloat("_KdGeometry"), Is.EqualTo(1f));
                Assert.That(renderer.sharedMaterial.GetTexture("_KdDelta"), Is.Not.Null);
                Assert.That(renderer.rootBone.parent, Is.SameAs(processed.transform.Find("Head")));
                Assert.That(renderer.rootBone.name, Is.EqualTo(KakudollStaticHeadFrame.ObjectName));
                var type = descriptor.GetType().Assembly.GetType(KakudollStaticHeadFrame.HeadChopTypeName, true);
                var chop = processed.GetComponentsInChildren(type, true).Single();
                var bones = (Array)type.GetField("targetBones").GetValue(chop);
                Assert.That(bones.Length, Is.EqualTo(1));
                var bone = bones.GetValue(0);
                Assert.That(bone.GetType().GetField("transform").GetValue(bone), Is.SameAs(renderer.rootBone));
                Assert.That(bone.GetType().GetField("scaleFactor").GetValue(bone), Is.EqualTo(1f));
                Assert.That(bone.GetType().GetField("applyCondition").GetValue(bone).ToString(), Is.EqualTo("AlwaysApply"));
                Assert.That(processed.GetComponentsInChildren<MonoBehaviour>(true).Where(c => c != null &&
                    c.GetType().Assembly == typeof(KakudollViewDependentPlayer).Assembly), Is.Empty);
                Assert.That(_avatar.GetComponentsInChildren(type, true), Is.Empty);
                Assert.That(_avatar.GetComponentInChildren<SkinnedMeshRenderer>().sharedMesh, Is.SameAs(_mesh));
            }
            finally { Object.DestroyImmediate(processed); }
        }
#endif

        /// <summary>v0.5 の視点の枠と形状の直線補間が、NDMF の保存する Material に残ることを確認します。</summary>
        [Test]
        public void GenericPlatform_PreservesViewFrameAndLinearMode()
        {
            var path = _avatar.GetComponent<KakudollViewDependentPlayer>().DocumentPath;
            var loaded = VlatSerializer.Load(path);
            Assert.That(loaded.Success, Is.True);
            var d = loaded.Document;
            var avatar = d.Metadata.TargetAvatar;
            var frame = new ViewFrame(new[] { 0d, 1, 0, 0 }, new[] { 0, 0.08, 0.02 });
            var metadata = new VlatMetadata("0.5.0", "NDMF", new TargetAvatar(avatar.Name, avatar.VrmVersion, avatar.MeshBindings, frame));
            var group = d.KeyformGroups[0];
            var linear = new KeyformGroup(group.Id, group.MeshBinding, group.TopologyHash, group.CoordinateSpace,
                ViewInterpolations.YawLinear, group.SupportStart, group.SupportEnd, group.Keys);
            var document = new VlatDocument(metadata, d.Buffers, d.BufferViews, d.Textures, d.AngleBands, d.Layers, new[] { linear }, d.AppearanceTracks);
            Assert.That(VlatSerializer.Save(path, document, loaded.Buffers).Success, Is.True);
            var processed = AvatarProcessor.ManualProcessAvatar(_avatar, GenericPlatform.Instance);
            try
            {
                var material = processed.GetComponentInChildren<SkinnedMeshRenderer>().sharedMaterial;
                Assert.That(AssetDatabase.Contains(material), Is.True);
                Assert.That(material.GetFloat("_KdGeometryLinear"), Is.EqualTo(1f));
                Assert.That(material.GetVector("_KdViewRotation"), Is.EqualTo(new Vector4(0, 1, 0, 0)));
                Assert.That(material.GetVector("_KdViewOrigin"), Is.EqualTo(new Vector4(0, 0.08f, 0.02f, 0)));
            }
            finally { Object.DestroyImmediate(processed); }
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

        /// <summary>
        /// Modular Avatar・Avatar OptimizerのないNDMFのビルド（Resolvingで永続IDを書き、Optimizingで焼く2回の処理）が、
        /// 1回で元のMeshに焼く処理（以前の結果）と同じ生成物（頂点番号・delta texture・Materialの値）になり、IDの印を残さないことを検証します。
        /// </summary>
        [Test]
        public void GenericPlatform_TwoPassEqualsSinglePass()
        {
            var processed = AvatarProcessor.ManualProcessAvatar(_avatar, GenericPlatform.Instance);
            var single = Object.Instantiate(_avatar);
            try
            {
                var report = KakudollAvatarBuild.BuildGeneric(single, _ => { });
                Assert.That(report.errors, Is.Empty, string.Join("\n", report.errors));
                Assert.That(report.buildOrder, Is.EqualTo("single"));
                var a = processed.GetComponentInChildren<SkinnedMeshRenderer>();
                var b = single.GetComponentInChildren<SkinnedMeshRenderer>();
                Assert.That(a.sharedMesh.vertexCount, Is.EqualTo(b.sharedMesh.vertexCount));
                for (var c = 4; c <= 7; c++)
                {
                    var attribute = (UnityEngine.Rendering.VertexAttribute)((int)UnityEngine.Rendering.VertexAttribute.TexCoord0 + c);
                    Assert.That(a.sharedMesh.HasVertexAttribute(attribute), Is.EqualTo(b.sharedMesh.HasVertexAttribute(attribute)), "uv" + c + " の有無");
                    if (!a.sharedMesh.HasVertexAttribute(attribute)) continue;
                    var ua = new System.Collections.Generic.List<Vector4>(); var ub = new System.Collections.Generic.List<Vector4>();
                    a.sharedMesh.GetUVs(c, ua); b.sharedMesh.GetUVs(c, ub);
                    Assert.That(ua, Is.EqualTo(ub), "uv" + c + " の値（頂点番号）");
                    Assert.That(ua.Count(v => v.z == KakudollPersistentIds.Tag), Is.Zero, "IDの印が残らない");
                }
                var ma = a.sharedMaterial; var mb = b.sharedMaterial;
                foreach (var name in new[] { "_KdHeadBind0", "_KdHeadBind1", "_KdHeadBind2", "_KdSupport", "_KdLayout", "_KdKeys0", "_KdPitch", "_KdRowsA", "_KdLutSize" })
                    Assert.That(ma.GetVector(name), Is.EqualTo(mb.GetVector(name)), name);
                Assert.That(ma.GetFloat("_KdIndexSource"), Is.EqualTo(mb.GetFloat("_KdIndexSource")));
                Assert.That(ma.shaderKeywords, Is.EquivalentTo(mb.shaderKeywords));
                var ta = (Texture2D)ma.GetTexture("_KdDelta"); var tb = (Texture2D)mb.GetTexture("_KdDelta");
                Assert.That(ta.GetPixelData<ushort>(0).ToArray(), Is.EqualTo(tb.GetPixelData<ushort>(0).ToArray()), "delta texture");
            }
            finally
            {
                Object.DestroyImmediate(processed);
                Object.DestroyImmediate(single);
            }
        }
    }
}
