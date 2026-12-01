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
    /// <summary>
    /// CPU外観適用器のv0.4（textureの切り替え、renderQueue、意味で指定するトラック・輪郭線だけの表示、Pitch）を検証します。
    /// 参照Shader（Kakudoll/View-Dependent Toon）はプロファイルのあるShader、Unlit/Colorはプロファイルのない（未対応の）Shaderとして使います。
    /// </summary>
    public sealed class VlatAppearanceBinderV04Tests
    {
        private GameObject _object;
        private MeshRenderer _renderer;
        private Mesh _mesh;
        private Material _toon;
        private Material _unlit;
        private Texture2D _base, _red, _blue;

        [SetUp]
        public void SetUp()
        {
            _object = new GameObject("Face");
            _mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward }, subMeshCount = 2 };
            _mesh.SetTriangles(new[] { 0, 1, 2 }, 0);
            _mesh.SetTriangles(new[] { 0, 2, 3 }, 1);
            _object.AddComponent<MeshFilter>().sharedMesh = _mesh;
            _renderer = _object.AddComponent<MeshRenderer>();
            _toon = new Material(Shader.Find("Kakudoll/View-Dependent Toon")) { name = "Toon" };
            _toon.SetFloat("_OutlineWidth", 0.004f);
            _base = Solid(Color.white);
            _red = Solid(Color.red);
            _blue = Solid(Color.blue);
            _toon.SetTexture("_MainTex", _base);
            _unlit = new Material(Shader.Find("Unlit/Color")) { name = "Unlit", color = Color.white, renderQueue = (int)RenderQueue.Transparent };
            _renderer.sharedMaterials = new[] { _toon, _unlit };
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_object);
            Object.DestroyImmediate(_mesh);
            Object.DestroyImmediate(_toon);
            Object.DestroyImmediate(_unlit);
            Object.DestroyImmediate(_base);
            Object.DestroyImmediate(_red);
            Object.DestroyImmediate(_blue);
        }

        /// <summary>textureの切り替えはMaterialPropertyBlockで画像を差し替え、中立と元に戻すで元の画像になることを検証します。</summary>
        [Test]
        public void TextureSwitch_WritesTexturesAndRestores()
        {
            using var binder = Bind(new[] { _red, _blue }, Texture("t", AppearanceBlendModes.Switch, null, AppearanceSemantics.MainTexture, (60, 0), (120, 1)));
            Assert.That(binder.Support.Single().Level, Is.EqualTo(AppearanceSupportLevel.Exact), binder.Support.Single().Message);
            binder.Apply(60);
            Assert.That(Block(0).GetTexture("_MainTex"), Is.SameAs(_red));
            binder.Apply(120);
            Assert.That(Block(0).GetTexture("_MainTex"), Is.SameAs(_blue));
            binder.Apply(-90);
            Assert.That(Block(0).GetTexture("_MainTex"), Is.SameAs(_base), "支持区間外は元の画像");
            binder.ResetToBase();
            Assert.That(Block(0).isEmpty, Is.True);
            Assert.That(_toon.GetTexture("_MainTex"), Is.SameAs(_base), "Materialは変えない");
        }

        /// <summary>crossfadeはCPUでは切り替えで近似（Approximate）と報告し、割り当てのない番号は警告して元の画像のままにすることを検証します。</summary>
        [Test]
        public void TextureCrossfadeAndMissingTextures_AreReported()
        {
            using var binder = Bind(new Texture[] { _red }, Texture("t", AppearanceBlendModes.Crossfade, "_MainTex", null, (60, 0), (120, 1)));
            Assert.That(binder.Support.Single().Level, Is.EqualTo(AppearanceSupportLevel.Approximate));
            Assert.That(binder.Diagnostics.Any(d => d.Message.Contains("割り当てられていません")), Is.True);
            binder.Apply(120);
            Assert.That(Block(0).GetTexture("_MainTex"), Is.SameAs(_base), "画像のない番号は元の画像");
        }

        /// <summary>renderQueueはRender Queueだけを変えた複製に差し替え、0や元に戻すで元のMaterialに戻ることを検証します。</summary>
        [Test]
        public void RenderQueue_SwapsQueueOnlyClones()
        {
            using var binder = Bind(null, Queue("q", 1, (90, 10)));
            binder.Apply(90);
            var swapped = _renderer.sharedMaterials[1];
            Assert.That(swapped, Is.Not.SameAs(_unlit));
            Assert.That(swapped.renderQueue, Is.EqualTo(_unlit.renderQueue + 10));
            Assert.That(swapped.color, Is.EqualTo(_unlit.color), "Render Queue以外は同じ");
            binder.Apply(-90);
            Assert.That(_renderer.sharedMaterials[1], Is.SameAs(_unlit));
            binder.Apply(90);
            Assert.That(_renderer.sharedMaterials[1], Is.SameAs(swapped), "複製は使い回す");
            binder.ResetToBase();
            Assert.That(_renderer.sharedMaterials[1], Is.SameAs(_unlit));
            Assert.That(_unlit.renderQueue, Is.EqualTo((int)RenderQueue.Transparent), "元のMaterialは変えない");
        }

        /// <summary>輪郭線だけの表示（semantic outline）はプロファイルの幅のプロパティに0か1を掛け、輪郭線の幅のトラックと合成されることを検証します。</summary>
        [Test]
        public void OutlineSemantics_GateTheWidthOfProfiledShaders()
        {
            using var binder = Bind(null,
                Semantic("hide", AppearanceTrackKinds.Visibility, AppearanceSemantics.Outline, null, (180, 0d)),
                Semantic("width", AppearanceTrackKinds.Float, AppearanceSemantics.OutlineWidth, AppearanceBlendModes.Multiply, (90, 2d)));
            Assert.That(binder.Support.All(s => s.Level == AppearanceSupportLevel.Exact), Is.True, string.Join("\n", binder.Support.Select(s => s.Message)));
            binder.Apply(90);
            Assert.That(Block(0).GetFloat("_OutlineWidth"), Is.EqualTo(0.008f).Within(1e-7), "幅の2倍");
            binder.Apply(180);
            Assert.That(Block(0).GetFloat("_OutlineWidth"), Is.Zero, "輪郭線を隠す");
            binder.Apply(0);
            Assert.That(Block(0).GetFloat("_OutlineWidth"), Is.EqualTo(0.004f).Within(1e-7));
            Assert.That(_renderer.sharedMaterials[0], Is.SameAs(_toon), "輪郭線だけの非表示ではslotを差し替えない");
        }

        /// <summary>プロファイルのないShaderの意味（輪郭線・陰影）は、名前が似ていても未対応として報告することを検証します。</summary>
        [Test]
        public void SemanticsOnUnprofiledShaders_AreUnsupported()
        {
            using var binder = Bind(null,
                Semantic("w", AppearanceTrackKinds.Float, AppearanceSemantics.OutlineWidth, AppearanceBlendModes.Multiply, (90, 2d), slot: 1),
                Semantic("s", AppearanceTrackKinds.Color, AppearanceSemantics.ShadowColor, AppearanceBlendModes.Multiply, (90, 0.5d), slot: 1));
            Assert.That(binder.Support.All(s => s.Level == AppearanceSupportLevel.Unsupported), Is.True);
            Assert.That(binder.Diagnostics.Count, Is.EqualTo(2));
            binder.Apply(90);
            Assert.That(Block(1).isEmpty, Is.True);
        }

        /// <summary>陰影の意味は参照Shaderのプロパティ（_ShadeColor・_ShadeShift）へ書かれることを検証します。</summary>
        [Test]
        public void ShadingSemantics_WriteProfileProperties()
        {
            using var binder = Bind(null,
                Semantic("s", AppearanceTrackKinds.Color, AppearanceSemantics.ShadowColor, AppearanceBlendModes.Override, (90, 0.2d)),
                Semantic("t", AppearanceTrackKinds.Float, AppearanceSemantics.ShadingThreshold, AppearanceBlendModes.Add, (90, 0.3d)));
            binder.Apply(90);
            Assert.That(Block(0).GetColor("_ShadeColor").r, Is.EqualTo(0.2f).Within(1e-6));
            Assert.That(Block(0).GetFloat("_ShadeShift"), Is.EqualTo(_toon.GetFloat("_ShadeShift") + 0.3f).Within(1e-6));
        }

        /// <summary>Pitchの格子のトラックはApply(yaw, pitch)の高さで値が変わることを検証します。</summary>
        [Test]
        public void PitchGrid_UsesPitch()
        {
            var keys = new[] { new AppearanceKey(90, new[] { 1d, 0, 0, 1 }, -30), new AppearanceKey(90, new[] { 0d, 0, 1, 1 }, 30) };
            var track = new AppearanceTrack("g", null, AppearanceTrackKinds.Color, true, new AppearanceTarget(0, 0), "_Color", AppearanceBlendModes.Override,
                ViewInterpolations.YawPitch, 0, 180, keys, null, -80, 80);
            using var binder = Bind(null, track);
            binder.Apply(90, -30);
            Assert.That(Block(0).GetColor("_Color").r, Is.EqualTo(1f).Within(1e-6));
            binder.Apply(90, 30);
            Assert.That(Block(0).GetColor("_Color").b, Is.EqualTo(1f).Within(1e-6));
            binder.Apply(90, 85);
            Assert.That(Block(0).GetColor("_Color"), Is.EqualTo(_toon.GetColor("_Color")), "Pitchの支持区間の外は元の値");
        }

        private static Texture2D Solid(Color color)
        {
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = "Solid " + color };
            t.SetPixels(Enumerable.Repeat(color, 4).ToArray());
            t.Apply();
            return t;
        }

        private VlatAppearanceBinder Bind(Texture[] textures, params AppearanceTrack[] tracks)
        {
            var binder = new VlatAppearanceBinder();
            binder.Initialize(tracks, new Renderer[] { _renderer }, null, textures);
            return binder;
        }

        private MaterialPropertyBlock Block(int slot)
        {
            var block = new MaterialPropertyBlock();
            _renderer.GetPropertyBlock(block, slot);
            return block;
        }

        private static AppearanceTrack Texture(string id, string blend, string property, string semantic, params (double yaw, double value)[] keys) =>
            new AppearanceTrack(id, null, AppearanceTrackKinds.Texture, true, new AppearanceTarget(0, 0), property, blend, ViewInterpolations.Yaw,
                0, 180, keys.Select(k => new AppearanceKey(k.yaw, new[] { k.value })), semantic);

        private static AppearanceTrack Queue(string id, int slot, params (double yaw, double value)[] keys) =>
            new AppearanceTrack(id, null, AppearanceTrackKinds.RenderQueue, true, new AppearanceTarget(0, slot), null, null, ViewInterpolations.Yaw,
                0, 180, keys.Select(k => new AppearanceKey(k.yaw, new[] { k.value })));

        private static AppearanceTrack Semantic(string id, string kind, string semantic, string blend, (double yaw, double value) key, int slot = 0)
        {
            var components = AppearanceTrackKinds.Components(kind);
            var value = Enumerable.Repeat(key.value, components).ToArray();
            if (components == 4) value[3] = 1;
            return new AppearanceTrack(id, null, kind, true, new AppearanceTarget(0, slot), null, blend, ViewInterpolations.Yaw,
                key.yaw - 90, key.yaw + 90, new[] { new AppearanceKey(key.yaw, value) }, semantic);
        }
    }
}
