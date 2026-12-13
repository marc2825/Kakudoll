using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VLat.Core.Evaluation;
using VLat.Core.Model;
using VLat.Core.Serialization;
using VLat.Runtime;
using Object = UnityEngine.Object;

namespace VLat.Tests.Play
{
    /// <summary>
    /// CPU Runtime（KakudollViewDependentPlayer）を実際のフレーム（LateUpdate）で動かし、v0.4のPitchの格子のKeyformと
    /// Pitchで切り替えるtextureトラックが視点の高さに従い、Destroy（OnDestroy）で元に戻ることを検証します。
    /// </summary>
    public sealed class KakudollViewDependentPlayerPlayModeTests
    {
        // 試験だけで使う形式上正しい指紋。CPU Runtimeは実行時にTopologyの指紋を照合しない（照合はEditorの読み込みで行う）。
        private const string TopologyHash = "sha256:0000000000000000000000000000000000000000000000000000000000000000";

        private GameObject _root;
        private Transform _head;
        private SkinnedMeshRenderer _renderer;
        private Mesh _mesh;
        private Camera _camera;
        private Material _material;
        private Texture2D _base, _low, _high;

        [SetUp]
        public void SetUp()
        {
            _root = new GameObject("Avatar");
            _head = new GameObject("Head").transform;
            _head.SetParent(_root.transform, false);
            _head.localPosition = Vector3.up * 1.5f;
            var face = new GameObject("Face");
            face.transform.SetParent(_head, false);
            _renderer = face.AddComponent<SkinnedMeshRenderer>();
            _mesh = new Mesh { name = "Cube" };
            var vertices = new Vector3[8];
            for (var i = 0; i < 8; i++) vertices[i] = new Vector3((i & 1) == 0 ? -.3f : .3f, (i & 2) == 0 ? -.3f : .3f, (i & 4) == 0 ? -.3f : .3f);
            _mesh.vertices = vertices;
            _mesh.uv = vertices.Select(v => new Vector2(v.x + .5f, v.y + .5f)).ToArray();
            _mesh.triangles = new[] { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 };
            _mesh.boneWeights = Enumerable.Repeat(new BoneWeight { boneIndex0 = 0, weight0 = 1 }, 8).ToArray();
            _mesh.bindposes = new[] { Matrix4x4.identity };
            _mesh.RecalculateNormals(); _mesh.RecalculateTangents(); _mesh.RecalculateBounds();
            _renderer.sharedMesh = _mesh; _renderer.bones = new[] { _head }; _renderer.rootBone = _head;
            _base = Solid(Color.white); _low = Solid(Color.red); _high = Solid(Color.blue);
            _material = new Material(Shader.Find("Kakudoll/View-Dependent Toon"));
            _material.SetTexture("_MainTex", _base);
            _renderer.sharedMaterial = _material;
            _camera = new GameObject("Camera").AddComponent<Camera>();
            _camera.enabled = false;
        }

        [TearDown]
        public void TearDown()
        {
            Object.Destroy(_root);
            Object.Destroy(_camera.gameObject);
            Object.Destroy(_mesh);
            Object.Destroy(_material);
            Object.Destroy(_base);
            Object.Destroy(_low);
            Object.Destroy(_high);
        }

#if UNITY_EDITOR
        /// <summary>NDMF と同じ Assets/ 相対の文書とその隣の bin を、Editor 再生時に読み込んで評価します。</summary>
        [UnityTest]
        public IEnumerator Start_LoadsProjectRelativeDocumentAndBuffer()
        {
            var folder = "KakudollPlay-" + System.Guid.NewGuid().ToString("N") + "~";
            var directory = Directory.CreateDirectory(Path.Combine(Application.dataPath, folder));
            try
            {
                var binding = new MeshBinding("Head/Face", _mesh.name, 8, PositionHashUtility.Calculate(_mesh), null);
                var delta = new Float3[8];
                delta[0] = new Float3(.012, 0, 0);
                var built = KeyformDocumentBuilder.Create(binding, TopologyHash, new[] { 60d }, new[] { delta }, 0, 120);
                Assert.That(built.Success, Is.True);
                var file = Path.Combine(directory.FullName, "view.vlat.json");
                Assert.That(VlatSerializer.Save(file, built.Document, built.Buffers).Success, Is.True);
                var player = _root.AddComponent<KakudollViewDependentPlayer>();
                player.ConfigureLoadOnStart(_root.transform, _head, _camera, "Assets/" + folder + "/view.vlat.json");
                Place(60, 0);
                yield return null;
                yield return null;
                Assert.That(player.IsInitialized, Is.True, string.Join("\n", player.Diagnostics.Select(d => d.Message)));
                Assert.That(_renderer.sharedMesh, Is.Not.SameAs(_mesh));
                Assert.That(_renderer.GetBlendShapeWeight(0), Is.EqualTo(100).Within(.001));
            }
            finally { directory.Delete(true); }
        }
#endif

        /// <summary>LateUpdateで視点の高さ（Pitch）に応じてBlendShapeの重みとtextureが変わり、Destroyで元のMesh・画像に戻ることを検証します。</summary>
        [UnityTest]
        public IEnumerator PitchGridKeyformAndTexture_FollowCameraEveryFrame()
        {
            var binding = new MeshBinding("Head/Face", _mesh.name, 8, PositionHashUtility.Calculate(_mesh), null);
            var deltas = new[] { new Float3[8], new Float3[8] };
            deltas[0][0] = new Float3(0.05, 0, 0);
            deltas[1][7] = new Float3(0, 0.05, 0);
            var built = KeyformDocumentBuilder.CreateView(binding, TopologyHash,
                new[] { 0d, 0 }, new double?[] { -30, 30 }, deltas, null, -90, 90, -80, 80);
            Assert.That(built.Success, Is.True, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
            var source = built.Document;
            var texture = new AppearanceTrack("tex", null, AppearanceTrackKinds.Texture, true, new AppearanceTarget(0, 0), null,
                AppearanceBlendModes.Switch, ViewInterpolations.YawPitch, -90, 90,
                new[] { new AppearanceKey(0, new[] { 0d }, -30), new AppearanceKey(0, new[] { 1d }, 30) },
                AppearanceSemantics.MainTexture, -80, 80);
            var document = new VlatDocument(source.Metadata, source.Buffers, source.BufferViews,
                new[] { new VlatTexture("low", "low.png", null, "image/png"), new VlatTexture("high", "high.png", null, "image/png") },
                source.AngleBands, source.Layers, source.KeyformGroups, new[] { texture });

            var player = _root.AddComponent<KakudollViewDependentPlayer>();
            player.Textures = new Texture[] { _low, _high };
            Place(0, 30);
            Assert.That(player.Initialize(_root.transform, _head, _camera, document, built.Buffers), Is.True,
                string.Join("\n", player.Diagnostics.Select(d => d.Message)));
            var mesh = _renderer.sharedMesh;
            Assert.That(mesh, Is.Not.SameAs(_mesh), "BlendShapeは一時的な複製のMeshに足す");
            var low = mesh.blendShapeCount - 2;
            var high = mesh.blendShapeCount - 1;

            yield return null;
            yield return null;
            Assert.That(player.CurrentPitch, Is.EqualTo(30).Within(0.01), "LateUpdateで評価");
            Assert.That(_renderer.GetBlendShapeWeight(high), Is.EqualTo(100).Within(1e-3), "見下ろす段");
            Assert.That(_renderer.GetBlendShapeWeight(low), Is.EqualTo(0).Within(1e-3));
            Assert.That(MainTexture(), Is.SameAs(_high));

            Place(0, -30);
            yield return null;
            Assert.That(player.CurrentPitch, Is.EqualTo(-30).Within(0.01));
            Assert.That(_renderer.GetBlendShapeWeight(low), Is.EqualTo(100).Within(1e-3), "見上げる段");
            Assert.That(MainTexture(), Is.SameAs(_low));

            Place(0, 85);
            yield return null;
            Assert.That(_renderer.GetBlendShapeWeight(low), Is.EqualTo(0).Within(1e-3), "Pitchの支持区間の外は中立");
            Assert.That(_renderer.GetBlendShapeWeight(high), Is.EqualTo(0).Within(1e-3));
            Assert.That(MainTexture(), Is.SameAs(_base), "中立では元の画像");

            Place(0, 30);
            yield return null;
            Assert.That(MainTexture(), Is.SameAs(_high));
            Object.Destroy(player);
            yield return null;
            Assert.That(_renderer.sharedMesh, Is.SameAs(_mesh), "Destroyで元のMeshに戻る");
            var block = new MaterialPropertyBlock();
            _renderer.GetPropertyBlock(block, 0);
            Assert.That(block.isEmpty, Is.True, "Destroyで元のMaterialPropertyBlockに戻る");
            Assert.That(_material.GetTexture("_MainTex"), Is.SameAs(_base), "Materialは変えない");
        }

        private Texture MainTexture()
        {
            var block = new MaterialPropertyBlock();
            _renderer.GetPropertyBlock(block, 0);
            return block.isEmpty ? _material.GetTexture("_MainTex") : block.GetTexture("_MainTex");
        }

        private void Place(double yaw, double pitch)
        {
            var direction = Quaternion.Euler(-(float)pitch, (float)yaw, 0) * Vector3.forward;
            _camera.transform.position = _head.position + direction * 2f;
            _camera.transform.LookAt(_head.position);
        }

        private static Texture2D Solid(Color color)
        {
            var texture = new Texture2D(2, 2);
            texture.SetPixels(Enumerable.Repeat(color, 4).ToArray());
            texture.Apply();
            return texture;
        }
    }
}
