using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using VLat.Core.Evaluation;
using VLat.Core.Model;
using VLat.Core.Serialization;
using VLat.Editor.Authoring;
using VLat.Runtime;
using Object = UnityEngine.Object;

namespace VLat.Tests.LilToon
{
    /// <summary>
    /// lilToonの拡張Shader（lilToon公式のカスタムShader機構、Kakudoll/lilToon）の統合試験。lilToonがあるプロジェクトでだけコンパイルされます。
    /// 事前登録の判定（docs/product/LILTOON_INTEGRATION.md §4）:
    /// L1 効果なし（行なし・適用停止）は元のlilToonと画素が完全に一致、L2 支持区間の外（LUTのhalfの丸め）は各画素1/255以内、
    /// L3〜L5 GPU（拡張Shader）とCPU（元のlilToon + MaterialPropertyBlock・BlendShape）の描画の差は平均2/255以下・99パーセンタイル32/255以下（I5と同じ）。
    /// </summary>
    [Category("Experiment")]
    public sealed class KakudollLilToonTests
    {
        private const int Layer = 29;
        private const int Size = 192;
        private static readonly string Out = Environment.GetEnvironmentVariable("KAKUDOLL_EXPERIMENT_OUT");

        [OneTimeSetUp]
        public void Install()
        {
            Assert.That(KakudollLilToonVariants.LilToonAvailable, Is.True, "lilToonがありません");
            Assert.That(KakudollLilToonVariants.Install(out var message), Is.True, message);
            Debug.Log("[KakudollLilToon] " + message + " lilToon " + KakudollLilToonVariants.LilToonVersion());
        }

        /// <summary>よく使うlilToonのShaderに、対応する拡張Shaderがあり、この環境でコンパイルできることを検証します。</summary>
        [TestCase("lilToon")]
        [TestCase("Hidden/lilToonOutline")]
        [TestCase("Hidden/lilToonCutout")]
        [TestCase("Hidden/lilToonCutoutOutline")]
        [TestCase("Hidden/lilToonTransparent")]
        [TestCase("Hidden/lilToonTransparentOutline")]
        [TestCase("Hidden/lilToonLite")]
        public void VariantExistsForCommonShaders(string name)
        {
            var original = Shader.Find(name);
            Assert.That(original, Is.Not.Null, name);
            Assert.That(KakudollLilToonVariants.CompileProblem(), Is.Null, "拡張Shaderのコンパイルエラー");
            var variant = KakudollLilToonVariants.Find(original, out var reason);
            Assert.That(variant, Is.Not.Null, reason);
            Assert.That(variant.isSupported, Is.True);
            Assert.That(KakudollLilToonVariants.IsVariant(variant), Is.True, variant.name);
            Assert.That(KakudollShaderProfiles.FamilyOf(variant), Is.EqualTo(KakudollShaderFamily.LilToon));
        }

        /// <summary>L1: 行のない文書（形状だけ・支持区間の外）と、適用を止めた状態は、元のlilToonと画素が完全に一致することを検証します。</summary>
        [Test]
        public void Neutral_MatchesOriginalLilToonExactly()
        {
            using var rig = new LilRig("Hidden/lilToonOutline", tracks: false);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers);
            Assert.That(build.Report.materials.All(m => m.Contains("Kakudoll/lilToon")), Is.True, string.Join("\n", build.Report.materials));
            var camera = rig.Camera(170);   // 形状の支持区間（−120〜120）の外
            var front = rig.Camera(0);      // キーの角度
            var original = rig.Render(camera);
            var originalFront = rig.Render(front);
            KakudollGpuCompiler.Apply(build, rig.Head);
            try
            {
                var neutral = rig.Render(camera);
                Dump("liltoon-neutral-original", original);
                Dump("liltoon-neutral-variant", neutral);
                Debug.Log("[KakudollLilToon] materials " + string.Join(" | ", rig.Face.sharedMaterials.Select(m => m.name + ":" + m.shader.name + ":" + m.renderQueue + ":" + string.Join(",", m.shaderKeywords))));
                Debug.Log("[KakudollLilToon] original " + string.Join(" | ", rig.Materials.Select(m => m.name + ":" + m.shader.name + ":" + m.renderQueue + ":" + string.Join(",", m.shaderKeywords))));
                var diff = Compare(original, neutral);
                foreach (var driver in rig.Root.GetComponentsInChildren<KakudollGpuRenderer>()) driver.ApplicationEnabled = false;
                var disabled = Compare(originalFront, rig.Render(front));
                Record("liltoon-neutral.csv", "case,mean,p99,max\nout-of-support," + diff + "\ndisabled-at-0," + disabled);
                Assert.That(diff.Max, Is.Zero, "L1: 支持区間の外の形状だけの文書");
                Assert.That(disabled.Max, Is.Zero, "L1: 適用を止めた状態（キーの角度でも元のまま）");
            }
            finally { KakudollGpuCompiler.Revert(build); }
        }

        /// <summary>L2: 外観トラックがあっても支持区間の外では、LUTのhalfの丸めの差（各画素1/255以内）だけになることを検証します。</summary>
        [Test]
        public void OutOfSupportTracks_DifferOnlyByHalfRounding()
        {
            using var rig = new LilRig("Hidden/lilToonOutline", tracks: true);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers);
            var camera = rig.Camera(170);
            var original = rig.Render(camera);
            KakudollGpuCompiler.Apply(build, rig.Head);
            try
            {
                var diff = Compare(original, rig.Render(camera));
                Record("liltoon-out-of-support.csv", "case,mean,p99,max\nout-of-support," + diff);
                Assert.That(diff.Max, Is.LessThanOrEqualTo(1), "L2: " + diff);
            }
            finally { KakudollGpuCompiler.Revert(build); }
        }

        /// <summary>L3〜L5: キーの角度で、拡張Shader（GPU）と元のlilToon + CPU Runtimeの描画が一致することを検証します（形状・色・輪郭線・可視性）。</summary>
        [TestCase(0.0)]
        [TestCase(45.0)]
        [TestCase(90.0)]
        [TestCase(-60.0)]
        public void GpuVariantMatchesCpuRuntime(double yaw)
        {
            Color32[] cpu, plain;
            using (var cpuRig = new LilRig("Hidden/lilToonOutline", tracks: true))
            {
                var cpuCamera = cpuRig.Camera(yaw);
                plain = cpuRig.Render(cpuCamera);
                var player = cpuRig.Root.AddComponent<KakudollViewDependentPlayer>();
                Assert.That(player.Initialize(cpuRig.Root.transform, cpuRig.Head, cpuCamera, cpuRig.Document, cpuRig.Buffers), Is.True,
                    string.Join("\n", player.Diagnostics.Select(d => d.Message)));
                cpuRig.Face.forceMatrixRecalculationPerRender = true;
                Assert.That(player.EvaluateNow(), Is.True);
                cpu = cpuRig.Render(cpuCamera);
                player.ApplicationEnabled = false;
            }
            using var rig = new LilRig("Hidden/lilToonOutline", tracks: true);
            var camera = rig.Camera(yaw);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers);
            Assert.That(build.Report.unsupported, Is.Empty, string.Join("\n", build.Report.unsupported));
            KakudollGpuCompiler.Apply(build, rig.Head);
            try
            {
                var gpu = rig.Render(camera);
                var diff = Compare(cpu, gpu);
                // 両方とも何もしていない、を除く: キーの角度では効果のない描画と目に見えて違う。
                var effect = Compare(plain, gpu);
                Assert.That(effect.Mean, Is.GreaterThan(2), "効果が描画に出ていない: " + effect);
                Record("liltoon-gpu-cpu-" + yaw + ".csv", "yaw,mean,p99,max,effect_mean,effect_p99,effect_max\n" + yaw + "," + diff + "," + effect);
                Assert.That(diff.Mean, Is.LessThanOrEqualTo(2), "L3〜L5 mean: " + diff);
                Assert.That(diff.P99, Is.LessThanOrEqualTo(32), "L3〜L5 p99: " + diff);
            }
            finally { KakudollGpuCompiler.Revert(build); }
        }

        /// <summary>NC6: 拡張版の形状のフックが描画に効いていることを、被覆（背景と違う画素）で検証します。
        /// GPU（拡張版）とCPU（元のlilToon + BlendShape）の被覆のXORが5画素以内で、形状のフックを止める（_KdGeometry = 0）と5画素を超えます。
        /// 平均・99パーセンタイルの画像の基準（L3〜L5）は輪郭の少数の画素の変化を通すため、形状だけを見る指標を別に置きます（事前登録の閾値 5 画素）。</summary>
        [Test]
        public void GeometryHook_CoverageMatchesCpuRuntime()
        {
            const double yaw = 30;
            const int threshold = 5;
            Color32[] cpu, plain, gpu, off;
            using (var cpuRig = new LilRig("Hidden/lilToonOutline", tracks: false))
            {
                var cpuCamera = cpuRig.Camera(yaw);
                plain = cpuRig.Render(cpuCamera);
                var player = cpuRig.Root.AddComponent<KakudollViewDependentPlayer>();
                Assert.That(player.Initialize(cpuRig.Root.transform, cpuRig.Head, cpuCamera, cpuRig.Document, cpuRig.Buffers), Is.True,
                    string.Join("\n", player.Diagnostics.Select(d => d.Message)));
                cpuRig.Face.forceMatrixRecalculationPerRender = true;
                Assert.That(player.EvaluateNow(), Is.True);
                cpu = cpuRig.Render(cpuCamera);
                player.ApplicationEnabled = false;
            }
            using var rig = new LilRig("Hidden/lilToonOutline", tracks: false);
            var camera = rig.Camera(yaw);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers);
            KakudollGpuCompiler.Apply(build, rig.Head);
            try
            {
                gpu = rig.Render(camera);
                foreach (var m in rig.Face.sharedMaterials) m.SetFloat("_KdGeometry", 0);
                off = rig.Render(camera);
            }
            finally { KakudollGpuCompiler.Revert(build); }
            var background = plain[0];
            bool Covered(Color32 c) => Math.Max(Math.Max(Math.Abs(c.r - background.r), Math.Abs(c.g - background.g)), Math.Abs(c.b - background.b)) > 2;
            int Xor(Color32[] a, Color32[] b) => a.Where((c, i) => Covered(c) != Covered(b[i])).Count();
            var effect = Xor(plain, cpu);
            var agree = Xor(cpu, gpu);
            var broken = Xor(cpu, off);
            Record("liltoon-coverage.csv", "yaw,effect_px,cpu_gpu_px,hook_off_px\n" + yaw + "," + effect + "," + agree + "," + broken);
            Debug.Log($"[KakudollLilToon] coverage: effect {effect} px, cpu-gpu {agree} px, hook off {broken} px");
            Assert.That(effect, Is.GreaterThan(threshold * 4), "効果が被覆に出ている（試験体の前提）");
            Assert.That(agree, Is.LessThanOrEqualTo(threshold), "拡張版とCPUの被覆");
            Assert.That(broken, Is.GreaterThan(threshold), "NC6: 形状のフックなしを検出する");
        }

        private readonly struct Diff
        {
            internal Diff(double mean, double p99, int max) { Mean = mean; P99 = p99; Max = max; }
            internal double Mean { get; }
            internal double P99 { get; }
            internal int Max { get; }
            public override string ToString() => Mean.ToString("R") + "," + P99.ToString("R") + "," + Max;
        }

        private static void Dump(string name, Color32[] pixels)
        {
            if (string.IsNullOrEmpty(Out)) return;
            var texture = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
            texture.SetPixels32(pixels);
            texture.Apply();
            Directory.CreateDirectory(Out);
            File.WriteAllBytes(Path.Combine(Out, name + ".png"), texture.EncodeToPNG());
            Object.DestroyImmediate(texture);
        }

        private static Diff Compare(Color32[] a, Color32[] b)
        {
            var values = new int[a.Length];
            long sum = 0;
            for (var i = 0; i < a.Length; i++)
            {
                var d = Math.Max(Math.Max(Math.Abs(a[i].r - b[i].r), Math.Abs(a[i].g - b[i].g)), Math.Max(Math.Abs(a[i].b - b[i].b), Math.Abs(a[i].a - b[i].a)));
                values[i] = d;
                sum += d;
            }
            Array.Sort(values);
            return new Diff((double)sum / a.Length, values[(int)(values.Length * 0.99)], values[values.Length - 1]);
        }

        private static void Record(string name, string content)
        {
            if (string.IsNullOrEmpty(Out)) return;
            Directory.CreateDirectory(Out);
            File.WriteAllText(Path.Combine(Out, name), content + "\n");
        }

        // 頭部の球（前面: 顔のMaterial、後ろ: 前髪のMaterial）。lilToonの輪郭線あり。Keyformは3キー、外観は色・輪郭線の幅・前髪の可視性。
        private sealed class LilRig : IDisposable
        {
            internal readonly GameObject Root;
            internal readonly Transform Head;
            internal readonly SkinnedMeshRenderer Face;
            internal readonly Mesh Mesh;
            internal readonly Material[] Materials;
            internal readonly VlatDocument Document;
            internal readonly IReadOnlyList<byte[]> Buffers;
            private readonly List<Object> _owned = new List<Object>();
            private readonly GameObject _light;

            internal LilRig(string shaderName, bool tracks)
            {
                Root = new GameObject("LilRig");
                var hips = Bone("Hips", Root.transform, new Vector3(0, 1, 0));
                Head = Bone("Head", hips, new Vector3(0, 0.55f, 0));
                var face = new GameObject("Face") { layer = Layer };
                face.transform.SetParent(Root.transform, false);
                Face = face.AddComponent<SkinnedMeshRenderer>();
                const int segments = 40;
                var rings = 30;
                var vertices = new List<Vector3>();
                var center = Head.position + new Vector3(0, 0.08f, 0);
                for (var r = 0; r <= rings; r++)
                    for (var s = 0; s <= segments; s++)
                    {
                        var theta = Math.PI * r / rings; var phi = 2 * Math.PI * s / segments;
                        vertices.Add(center + new Vector3((float)(Math.Sin(theta) * Math.Sin(phi)) * 0.09f, (float)Math.Cos(theta) * 0.11f, (float)(Math.Sin(theta) * Math.Cos(phi)) * 0.1f));
                    }
                var front = new List<int>(); var back = new List<int>();
                for (var r = 0; r < rings; r++)
                    for (var s = 0; s < segments; s++)
                    {
                        int a = r * (segments + 1) + s, b = a + segments + 1;
                        (vertices[a].z - center.z < -0.03f ? back : front).AddRange(new[] { a, b, a + 1, a + 1, b, b + 1 });
                    }
                Mesh = new Mesh { name = "LilFace", indexFormat = IndexFormat.UInt32 };
                Mesh.SetVertices(vertices);
                Mesh.subMeshCount = 2;
                Mesh.SetTriangles(front, 0); Mesh.SetTriangles(back, 1);
                Mesh.boneWeights = Enumerable.Repeat(new BoneWeight { boneIndex0 = 1, weight0 = 1 }, vertices.Count).ToArray();
                Mesh.RecalculateNormals(); Mesh.RecalculateTangents(); Mesh.RecalculateBounds();
                var bones = new[] { hips, Head };
                Mesh.bindposes = bones.Select(b => b.worldToLocalMatrix * face.transform.localToWorldMatrix).ToArray();
                Face.sharedMesh = Mesh; Face.bones = bones; Face.rootBone = hips; Face.updateWhenOffscreen = true;
                var shader = Shader.Find(shaderName);
                Assert.That(shader, Is.Not.Null, shaderName);
                Materials = new[] { new Material(shader) { name = "LilFace" }, new Material(shader) { name = "LilBangs" } };
                Materials[0].SetColor("_Color", new Color(0.95f, 0.85f, 0.75f, 1));
                Materials[1].SetColor("_Color", new Color(0.35f, 0.25f, 0.2f, 1));
                foreach (var m in Materials) if (m.HasProperty("_OutlineWidth")) m.SetFloat("_OutlineWidth", 0.08f);
                Face.sharedMaterials = Materials;
                _owned.Add(Mesh); _owned.AddRange(Materials);
                _light = new GameObject("LilLight");
                var light = _light.AddComponent<Light>();
                light.type = LightType.Directional;
                light.transform.rotation = Quaternion.Euler(30, 20, 0);
                light.cullingMask = 1 << Layer;

                var n = vertices.Count;
                var keys = new Float3[3][];
                for (var k = 0; k < 3; k++) keys[k] = new Float3[n];
                for (var i = 0; i < n; i++)
                {
                    var local = vertices[i] - center;
                    if (local.z < 0) continue;
                    var amount = 0.01 * local.z / 0.1;
                    keys[0][i] = new Float3(-amount, 0, 0);
                    keys[1][i] = new Float3(0, amount * 0.5, amount);
                    keys[2][i] = new Float3(amount, 0, 0);
                }
                var binding = new MeshBinding("Face", Mesh.name, n, PositionHashUtility.Calculate(Mesh),
                    new[] { new VlatMaterialSlot(0, "LilFace", shaderName), new VlatMaterialSlot(1, "LilBangs", shaderName) });
                var built = KeyformDocumentBuilder.Create(binding, VlatBlendShapeKeyformImporter.CalculateTopologyHash(Mesh), new[] { -60.0, 0, 60 }, keys, -120, 120);
                Assert.That(built.Success, Is.True, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
                var d = built.Document;
                var list = new List<AppearanceTrack>();
                if (tracks)
                {
                    list.Add(new AppearanceTrack("color", null, AppearanceTrackKinds.Color, true, new AppearanceTarget(0, 0), "_Color", AppearanceBlendModes.Multiply,
                        ViewInterpolations.Yaw, -90, 135, new[] { new AppearanceKey(0, new[] { 0.6, 0.8, 1, 1 }), new AppearanceKey(90, new[] { 1, 0.5, 0.5, 1 }) }));
                    list.Add(new AppearanceTrack("outline", null, AppearanceTrackKinds.Float, true, new AppearanceTarget(0, 0), null, AppearanceBlendModes.Multiply,
                        ViewInterpolations.Yaw, 0, 135, new[] { new AppearanceKey(45, new[] { 2.0 }) }, AppearanceSemantics.OutlineWidth));
                    list.Add(new AppearanceTrack("bangs", null, AppearanceTrackKinds.Visibility, true, new AppearanceTarget(0, 1), null, null,
                        ViewInterpolations.Yaw, -120, 0, new[] { new AppearanceKey(-60, new[] { 0d }) }));
                }
                Document = new VlatDocument(new VlatMetadata(tracks ? "0.4.0" : "0.2.0", "KakudollLilToonTests", d.Metadata.TargetAvatar),
                    d.Buffers, d.BufferViews, d.Textures, d.AngleBands, d.Layers, d.KeyformGroups, list);
                Buffers = built.Buffers;
                var errors = VLat.Core.Validation.VlatValidator.Validate(Document, Buffers).Where(x => x.Severity == VLat.Core.Validation.VlatDiagnosticSeverity.Error).ToArray();
                Assert.That(errors, Is.Empty, string.Join("\n", errors.Select(x => x.Path + " " + x.Message)));
            }

            private static Transform Bone(string name, Transform parent, Vector3 local)
            {
                var t = new GameObject(name).transform;
                t.SetParent(parent, false);
                t.localPosition = local;
                return t;
            }

            internal Camera Camera(double yaw)
            {
                var go = new GameObject("LilCamera " + yaw);
                _owned.Add(go);
                var camera = go.AddComponent<Camera>();
                camera.enabled = false;
                camera.cullingMask = 1 << Layer;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.2f, 0.3f, 0.4f, 1);
                camera.fieldOfView = 30;
                var direction = Head.rotation * (Quaternion.Euler(-5, (float)yaw, 0) * Vector3.forward);
                camera.transform.position = Head.position + new Vector3(0, 0.08f, 0) + direction * 0.7f;
                camera.transform.LookAt(Head.position + new Vector3(0, 0.08f, 0), Vector3.up);
                return camera;
            }

            internal Color32[] Render(Camera camera)
            {
                var target = new RenderTexture(Size, Size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                var previous = RenderTexture.active;
                var texture = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
                try
                {
                    camera.targetTexture = target;
                    camera.Render();
                    RenderTexture.active = target;
                    texture.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
                    texture.Apply();
                    return texture.GetPixels32();
                }
                finally
                {
                    camera.targetTexture = null;
                    RenderTexture.active = previous;
                    target.Release();
                    Object.DestroyImmediate(target);
                    Object.DestroyImmediate(texture);
                }
            }

            public void Dispose()
            {
                Object.DestroyImmediate(Root);
                Object.DestroyImmediate(_light);
                foreach (var o in _owned) if (o != null) Object.DestroyImmediate(o);
            }
        }
    }
}
