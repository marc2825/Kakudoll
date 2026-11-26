using System;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using VLat.Core.Model;
using VLat.Runtime;
using Object = UnityEngine.Object;

namespace VLat.Tests.Edit
{
    /// <summary>CPU外観適用器（一般Unity Runtime・Editor Previewで共用）の書き込み・復元・再現度・GCを検証します。</summary>
    public sealed class VlatAppearanceBinderTests
    {
        private GameObject _object;
        private MeshRenderer _renderer;
        private Mesh _mesh;
        private Material _opaque;
        private Material _transparent;

        /// <summary>2 slotのRendererと、不透明・半透明のMaterialを作ります。</summary>
        [SetUp]
        public void SetUp()
        {
            _object = new GameObject("Hair");
            _mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward }, subMeshCount = 2 };
            _mesh.SetTriangles(new[] { 0, 1, 2 }, 0);
            _mesh.SetTriangles(new[] { 0, 2, 3 }, 1);
            _object.AddComponent<MeshFilter>().sharedMesh = _mesh;
            _renderer = _object.AddComponent<MeshRenderer>();
            _opaque = new Material(Shader.Find("Unlit/Color")) { color = new Color(0.5f, 0.6f, 0.7f, 1) };
            _transparent = new Material(Shader.Find("Unlit/Color")) { color = Color.white, renderQueue = (int)RenderQueue.Transparent };
            _renderer.sharedMaterials = new[] { _opaque, _transparent };
        }

        /// <summary>生成物を破棄します。</summary>
        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_object);
            Object.DestroyImmediate(_mesh);
            Object.DestroyImmediate(_opaque);
            Object.DestroyImmediate(_transparent);
        }

        /// <summary>Colorのmultiplyは中立で元の値、キーで積になり、Materialは変えずに戻せることを検証します。</summary>
        [Test]
        public void Color_IsWrittenThroughPropertyBlockAndRestored()
        {
            using var binder = Bind(Track("c", AppearanceTrackKinds.Color, 0, "_Color", "multiply", (0, new[] { 0.5d, 0.5, 0.5, 1 })));
            Assert.That(binder.Support.Single().Level, Is.EqualTo(AppearanceSupportLevel.Exact));
            binder.Apply(0);
            AssertColor(Block(0).GetColor("_Color"), new Color(0.25f, 0.3f, 0.35f, 1));
            binder.Apply(150);
            AssertColor(Block(0).GetColor("_Color"), _opaque.color, "支持区間外は元の値");
            binder.ResetToBase();
            Assert.That(Block(0).isEmpty, Is.True);
            Assert.That(_opaque.color, Is.EqualTo(new Color(0.5f, 0.6f, 0.7f, 1)));
        }

        /// <summary>slotのvisibilityは描画しないMaterialへの差し替え、Renderer全体はenabledで、元に戻ることを検証します。</summary>
        [Test]
        public void Visibility_SwapsSlotMaterialAndRendererEnabled()
        {
            using var binder = Bind(
                Visibility("slot", 1, (90, 0d)),
                Visibility("whole", -1, (-90, 0d)));
            binder.Apply(90);
            Assert.That(_renderer.sharedMaterials[0], Is.SameAs(_opaque));
            Assert.That(_renderer.sharedMaterials[1].shader.name, Is.EqualTo(VlatAppearanceBinder.HiddenShaderName));
            Assert.That(_renderer.enabled, Is.True);
            binder.Apply(-90);
            Assert.That(_renderer.sharedMaterials[1], Is.SameAs(_transparent));
            Assert.That(_renderer.enabled, Is.False);
            binder.Apply(90);
            binder.ResetToBase();
            Assert.That(_renderer.sharedMaterials, Is.EqualTo(new[] { _opaque, _transparent }));
            Assert.That(_renderer.enabled, Is.True);
        }

        /// <summary>opacityは主色alphaに掛け、不透明Materialでは「見た目が変わらない」と報告することを検証します。</summary>
        [Test]
        public void Opacity_MultipliesAlphaAndReportsMaterialSupport()
        {
            using var binder = Bind(
                Track("o0", AppearanceTrackKinds.Opacity, 0, null, null, (0, new[] { 0.5d })),
                Track("o1", AppearanceTrackKinds.Opacity, 1, null, null, (0, new[] { 0.5d })),
                Track("c1", AppearanceTrackKinds.Color, 1, "_Color", "override", (0, new[] { 1d, 0, 0, 0.8 })));
            Assert.That(binder.Support.Select(s => s.Level), Is.EqualTo(new[]
            {
                AppearanceSupportLevel.Different, AppearanceSupportLevel.Exact, AppearanceSupportLevel.Exact,
            }));
            binder.Apply(0);
            Assert.That(Block(1).GetColor("_Color").a, Is.EqualTo(0.4f).Within(1e-6), "主色のColorトラックの後にopacityを掛ける");
            Assert.That(Block(1).GetColor("_Color").r, Is.EqualTo(1f));
            Assert.That(Block(0).GetColor("_Color").a, Is.EqualTo(0.5f));
        }

        /// <summary>Materialにないプロパティは未対応として報告し、他のトラックは適用を続けることを検証します。</summary>
        [Test]
        public void MissingProperty_IsReportedAndOthersStillApply()
        {
            using var binder = Bind(
                Track("w", AppearanceTrackKinds.Float, 0, "_OutlineWidth", "multiply", (0, new[] { 2d })),
                Track("c", AppearanceTrackKinds.Color, 0, "_Color", "add", (0, new[] { 0.1d, 0, 0, 0 })));
            Assert.That(binder.Support[0].Level, Is.EqualTo(AppearanceSupportLevel.Unsupported));
            StringAssert.Contains("_OutlineWidth", binder.Support[0].Message);
            binder.Apply(0);
            Assert.That(Block(0).GetColor("_Color").r, Is.EqualTo(0.6f).Within(1e-6));
        }

        /// <summary>同じ値の再適用は書き込みを省き、反復評価で管理ヒープを割り当てないことを検証します。</summary>
        [Test]
        public void Apply_SkipsUnchangedWritesAndAllocatesNothing()
        {
            using var binder = Bind(
                Track("c", AppearanceTrackKinds.Color, 0, "_Color", "multiply", (0, new[] { 0.5d, 0.5, 0.5, 1 })),
                Track("o", AppearanceTrackKinds.Opacity, 1, null, null, (0, new[] { 0.5d })),
                Visibility("v", 1, (90, 0d)));
            Assert.That(binder.Apply(0), Is.GreaterThan(0));
            Assert.That(binder.Apply(0), Is.Zero);
            for (var i = 0; i < 2000; i++) binder.Apply(i % 360 - 180);
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 20000; i++) binder.Apply(i % 360 - 180);
            Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.Zero);
        }

        /// <summary>enabled=falseのトラックとマスクで外したトラックは書き込まないことを検証します。</summary>
        [Test]
        public void DisabledAndMaskedTracks_LeaveBase()
        {
            using var binder = Bind(
                Track("c", AppearanceTrackKinds.Color, 0, "_Color", "multiply", false, (0, new[] { 0.5d, 0.5, 0.5, 1 })),
                Visibility("v", 1, (0, 0d)));
            binder.SetMask(new[] { true, false });
            binder.Apply(0);
            AssertColor(Block(0).GetColor("_Color"), _opaque.color);
            Assert.That(_renderer.sharedMaterials[1], Is.SameAs(_transparent));
        }

        // MaterialPropertyBlockの色は色空間の変換を往復するため、float1ulp程度の差を許す。
        private static void AssertColor(Color actual, Color expected, string message = null)
        {
            for (var i = 0; i < 4; i++) Assert.That(actual[i], Is.EqualTo(expected[i]).Within(1e-6), message);
        }

        private VlatAppearanceBinder Bind(params AppearanceTrack[] tracks)
        {
            var binder = new VlatAppearanceBinder();
            binder.Initialize(tracks, new Renderer[] { _renderer });
            return binder;
        }

        private MaterialPropertyBlock Block(int slot)
        {
            var block = new MaterialPropertyBlock();
            _renderer.GetPropertyBlock(block, slot);
            return block;
        }

        private static AppearanceTrack Visibility(string id, int slot, params (double yaw, double value)[] keys) =>
            new AppearanceTrack(id, null, AppearanceTrackKinds.Visibility, true, new AppearanceTarget(0, slot), null, null,
                "yaw-smoothstep", keys[0].yaw - 30, keys[0].yaw + 30, keys.Select(k => new AppearanceKey(k.yaw, new[] { k.value })));

        private static AppearanceTrack Track(string id, string kind, int slot, string property, string blend,
            params (double yaw, double[] value)[] keys) => Track(id, kind, slot, property, blend, true, keys);

        private static AppearanceTrack Track(string id, string kind, int slot, string property, string blend, bool enabled,
            params (double yaw, double[] value)[] keys) =>
            new AppearanceTrack(id, null, kind, enabled, new AppearanceTarget(0, slot), property, blend,
                "yaw-smoothstep", keys[0].yaw - 90, keys[0].yaw + 90, keys.Select(k => new AppearanceKey(k.yaw, k.value)));
    }
}
