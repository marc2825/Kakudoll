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
    /// CPU Runtime（KakudollViewDependentPlayer）のv0.4: Pitchの格子のKeyformの重み、法線差分のBlendShapeと接線の直交化を検証します。
    /// </summary>
    public sealed class KeyformPlayerV04Tests
    {
        private GameObject _root;
        private Transform _head;
        private SkinnedMeshRenderer _renderer;
        private Mesh _mesh;
        private Camera _camera;
        private Material _material;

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
            _mesh.triangles = new[] { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 };
            _mesh.boneWeights = Enumerable.Repeat(new BoneWeight { boneIndex0 = 0, weight0 = 1 }, 8).ToArray();
            _mesh.bindposes = new[] { Matrix4x4.identity };
            _mesh.RecalculateNormals(); _mesh.RecalculateTangents(); _mesh.RecalculateBounds();
            _renderer.sharedMesh = _mesh; _renderer.bones = new[] { _head }; _renderer.rootBone = _head;
            _material = new Material(Shader.Find("Unlit/Color"));
            _renderer.sharedMaterial = _material;
            _camera = new GameObject("Camera").AddComponent<Camera>();
            _camera.enabled = false;
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_camera.gameObject);
            Object.DestroyImmediate(_mesh);
            Object.DestroyImmediate(_material);
        }

        /// <summary>格子のKeyformは視点の高さでBlendShapeの重みが変わり、法線差分のBlendShapeは接線を新しい法線に直交させることを検証します。</summary>
        [Test]
        public void PitchGridAndNormals_AreAppliedAsBlendShapes()
        {
            var binding = new MeshBinding("Head/Face", _mesh.name, 8, PositionHashUtility.Calculate(_mesh), null);
            var deltas = new[] { new Float3[8], new Float3[8] };
            deltas[0][0] = new Float3(0.05, 0, 0);
            deltas[1][7] = new Float3(0, 0.05, 0);
            var normals = new[] { new Float3[8], new Float3[8] };
            normals[1][7] = new Float3(0.5, 0, 0);
            var built = KeyformDocumentBuilder.CreateView(binding, VlatBlendShapeKeyformImporter.CalculateTopologyHash(_mesh),
                new[] { 0d, 0 }, new double?[] { -30, 30 }, deltas, normals, -90, 90, -80, 80);
            Assert.That(built.Success, Is.True, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
            var player = _root.AddComponent<KakudollViewDependentPlayer>();
            Place(0, 30);
            Assert.That(player.Initialize(_root.transform, _head, _camera, built.Document, built.Buffers), Is.True,
                string.Join("\n", player.Diagnostics.Select(d => d.Message)));
            Assert.That(player.EvaluateNow(), Is.True);
            Assert.That(player.CurrentPitch, Is.EqualTo(30).Within(0.01));
            var mesh = _renderer.sharedMesh;
            var low = mesh.GetBlendShapeIndex(mesh.GetBlendShapeName(mesh.blendShapeCount - 2));
            var high = mesh.GetBlendShapeIndex(mesh.GetBlendShapeName(mesh.blendShapeCount - 1));
            Assert.That(_renderer.GetBlendShapeWeight(high), Is.EqualTo(100).Within(1e-3), "見下ろす段");
            Assert.That(_renderer.GetBlendShapeWeight(low), Is.EqualTo(0).Within(1e-3));
            Place(0, -30);
            player.EvaluateNow();
            Assert.That(_renderer.GetBlendShapeWeight(low), Is.EqualTo(100).Within(1e-3), "見上げる段");
            Place(0, 85);
            player.EvaluateNow();
            Assert.That(_renderer.GetBlendShapeWeight(high), Is.EqualTo(0).Within(1e-3), "Pitchの支持区間の外は中立");
            var dp = new Vector3[8]; var dn = new Vector3[8]; var dt = new Vector3[8];
            mesh.GetBlendShapeFrameVertices(high, 0, dp, dn, dt);
            Assert.That(dn[7], Is.EqualTo(new Vector3(0.5f, 0, 0)));
            var n = (_mesh.normals[7] + dn[7]).normalized;
            var t = new Vector3(_mesh.tangents[7].x, _mesh.tangents[7].y, _mesh.tangents[7].z) + dt[7];
            Assert.That(Mathf.Abs(Vector3.Dot(n, t.normalized)), Is.LessThan(1e-4f), "接線は新しい法線に直交");
            Assert.That(t.magnitude, Is.EqualTo(new Vector3(_mesh.tangents[7].x, _mesh.tangents[7].y, _mesh.tangents[7].z).magnitude).Within(1e-4f), "長さは保つ");
            // 適用を止めると重みは0（元の形）。Edit ModeのDestroyImmediateではOnDestroyが呼ばれないため、ここでは止めて確かめる。
            player.ApplicationEnabled = false;
            Assert.That(_renderer.GetBlendShapeWeight(high), Is.Zero);
            Assert.That(_renderer.GetBlendShapeWeight(low), Is.Zero);
        }

        private void Place(double yaw, double pitch)
        {
            var direction = Quaternion.Euler(-(float)pitch, (float)yaw, 0) * Vector3.forward;
            _camera.transform.position = _head.position + direction * 2f;
            _camera.transform.LookAt(_head.position);
        }
    }
}
