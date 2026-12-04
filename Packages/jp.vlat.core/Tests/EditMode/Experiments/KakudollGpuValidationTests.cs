using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using VLat.Core.Evaluation;
using VLat.Core.Model;
using VLat.Core.Serialization;
using VLat.Core.Validation;
using VLat.Editor.Authoring;
using VLat.Runtime;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace VLat.Tests.Edit
{
    /// <summary>
    /// docs/experiments/APPEARANCE_GPU_VALIDATION.md の事前登録どおりに、製品GPU Runtimeを CPU 参照と比べます。
    /// 環境変数 KAKUDOLL_EXPERIMENT_OUT があれば、CSVとJSONをそこへ書きます。
    /// </summary>
    [Category("Experiment")]
    public sealed class KakudollGpuValidationTests
    {
        private const int Layer = 29;
        private static readonly string Out = Environment.GetEnvironmentVariable("KAKUDOLL_EXPERIMENT_OUT");

        /// <summary>G1・G1-n・G1-x・A3（形状）: 頭部の4姿勢 × Yaw、同フレーム3 Cameraを読み戻して比べます。</summary>
        [Test]
        public void Geometry_MatchesDoubleReference()
        {
            using var rig = new Rig();
            // 事前登録（v0.3）の G1-x は「非剛体の頂点を対象外にして動かさない」規則（K-042）を確かめる。2026-12-02 から既定は局所枠（K-065）なので、
            // この試験は以前の規則を明示して、記録した判定をそのまま再現する。
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers,
                new KakudollGpuCompileOptions { NonRigid = KakudollNonRigidPolicy.Exclude });
            Assert.That(build.GeometryMesh, Is.Not.Null, string.Join("\n", build.Report.unsupported));
            Assert.That(build.Report.excludedNonRigidVertices, Is.EqualTo(rig.NonRigidWithDelta), "G1-x: 報告の数");
            var csv = new StringBuilder("pose,yaw,camera,max_error_mm,mean_error_mm,neutral_max_m,nonrigid_moved\n");
            var probe = new Probe(rig, build);
            double worst = 0, neutralWorst = 0; var movedWorst = 0;
            var poses = new[] { Quaternion.identity, Quaternion.Euler(0, 35, 0), Quaternion.Euler(-20, 0, 0), Quaternion.Euler(0, -50, 25) };
            var yaws = new List<double>();
            for (var y = -170.0; y <= 170; y += 10) yaws.Add(y);
            yaws.AddRange(new[] { -60.0, 0, 60, -30.5, 33.3, 119.9, -119.9 });
            try
            {
                for (var p = 0; p < poses.Length; p++)
                {
                    rig.Head.localRotation = poses[p];
                    foreach (var yaw in yaws)
                    {
                        var single = rig.Single(yaw);
                        var gpu = probe.ReadPositions(single, true);
                        var neutral = probe.ReadPositions(single, false);
                        var cpuYaw = rig.HeadYaw(single);
                        var reference = rig.Reference(cpuYaw);
                        double max = 0, sum = 0, nmax = 0; var moved = 0; var count = 0;
                        for (var i = 0; i < rig.Mesh.vertexCount; i++)
                        {
                            if (rig.Rigid[i])
                            {
                                var e = (gpu[i] - reference[i]).magnitude;
                                max = Math.Max(max, e); sum += e; count++;
                            }
                            else if ((gpu[i] - neutral[i]).sqrMagnitude > 0) moved++;
                            if (!rig.InSupport(cpuYaw)) nmax = Math.Max(nmax, (gpu[i] - neutral[i]).magnitude);
                        }
                        worst = Math.Max(worst, max); neutralWorst = Math.Max(neutralWorst, nmax); movedWorst = Math.Max(movedWorst, moved);
                        csv.AppendLine(string.Join(",", p, F(yaw), "single", F(max * 1000), F(sum / count * 1000), F(nmax), moved));
                    }
                    // A3: 同じフレームで3台。Cameraの間にC#を挟まない（Pushは1回だけ）。
                    var cameras = new[] { 0.0, 45, 90 }.Select(rig.CameraAt).ToArray();
                    var reads = probe.ReadPositionsSameFrame(cameras);
                    for (var c = 0; c < cameras.Length; c++)
                    {
                        var reference = rig.Reference(rig.HeadYaw(cameras[c]));
                        double max = 0;
                        for (var i = 0; i < rig.Mesh.vertexCount; i++) if (rig.Rigid[i]) max = Math.Max(max, (reads[c][i] - reference[i]).magnitude);
                        worst = Math.Max(worst, max);
                        csv.AppendLine(string.Join(",", p, F(rig.HeadYaw(cameras[c])), "same-frame-" + c, F(max * 1000), "", "", ""));
                    }
                }
            }
            finally { probe.Dispose(); }
            Write("geometry.csv", csv.ToString());
            Write("build-report.json", JsonUtility.ToJson(build.Report, true));
            Debug.Log($"[KakudollGpu] G1 max {worst * 1000:F5} mm, neutral {neutralWorst:E2} m, non-rigid moved {movedWorst}");
            // NUnitの比較はNaNを全ての数より小さいとみなすため、NaNを先に拒否する（Math.MaxはNaNを伝える）。
            Assert.That(double.IsNaN(worst) || double.IsNaN(neutralWorst), Is.False, $"NaN: G1 {worst} G1-n {neutralWorst}");
            Assert.That(worst, Is.LessThanOrEqualTo(1e-4), "G1: 0.1 mm");
            Assert.That(neutralWorst, Is.LessThanOrEqualTo(1e-6), "G1-n");
            Assert.That(movedWorst, Is.Zero, "G1-x");
        }

        /// <summary>A1・A1-1024・A2・A3（外観）: LUTを0.1°刻みで読み戻し、CPU参照と比べます。</summary>
        [Test]
        public void AppearanceLut_MatchesCpuReference()
        {
            using var rig = new Rig();
            var csv = new StringBuilder("samples,row,kind,max_abs_error,worst_yaw,switch_error_deg\n");
            var summary = new Dictionary<int, (double value, double visibility)>();
            foreach (var samples in new[] { 256, 1024 })
            {
                using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers,
                    new KakudollGpuCompileOptions { LutSamples = samples });
                Assert.That(build.Lut, Is.Not.Null);
                var rows = build.RowReferences.Count;
                var probe = new Probe(rig, build);
                try
                {
                    var maxError = new double[rows]; var worstYaw = new double[rows]; var switchError = new double[rows];
                    var nanValues = 0;   // 「e > maxError」はNaNを黙って飛ばすので、別に数える。
                    var previous = new double[rows]; var previousYaw = double.NaN;
                    var expected = new double[4];
                    var cpuPrevious = new double[rows];
                    var gpuSwitches = new List<double>[rows]; var cpuSwitches = new List<double>[rows];
                    for (var r = 0; r < rows; r++) { gpuSwitches[r] = new List<double>(); cpuSwitches[r] = new List<double>(); }
                    for (var step = 0; step < 3600; step++)
                    {
                        var target = -180 + step * 0.1;
                        var camera = rig.Single(target);
                        var yaw = rig.HeadYaw(camera);
                        var bilinear = probe.ReadLut(camera, 1);
                        var nearest = probe.ReadLut(camera, 2);
                        for (var r = 0; r < rows; r++)
                        {
                            build.RowReferences[r](yaw, expected);
                            if (build.RowIsVisibility[r])
                            {
                                var g = nearest[r].x; var c = expected[0];
                                if (step > 0 && g != previous[r]) gpuSwitches[r].Add(yaw);
                                if (step > 0 && c != cpuPrevious[r]) cpuSwitches[r].Add(yaw);
                                previous[r] = g; cpuPrevious[r] = c;
                                continue;
                            }
                            for (var k = 0; k < 4; k++)
                            {
                                var e = Math.Abs(bilinear[r][k] - expected[k]);
                                if (double.IsNaN(e)) nanValues++;
                                if (e > maxError[r]) { maxError[r] = e; worstYaw[r] = yaw; }
                            }
                        }
                        previousYaw = yaw;
                    }
                    double valueWorst = 0, switchWorst = 0;
                    for (var r = 0; r < rows; r++)
                    {
                        if (build.RowIsVisibility[r])
                        {
                            Assert.That(gpuSwitches[r].Count, Is.EqualTo(cpuSwitches[r].Count), "A2: 切り替えの回数 row " + r);
                            for (var i = 0; i < gpuSwitches[r].Count; i++)
                                switchError[r] = Math.Max(switchError[r], Math.Abs(gpuSwitches[r][i] - cpuSwitches[r][i]));
                            switchWorst = Math.Max(switchWorst, switchError[r]);
                        }
                        else valueWorst = Math.Max(valueWorst, maxError[r]);
                        csv.AppendLine(string.Join(",", samples, r, build.RowIsVisibility[r] ? "visibility" : "value",
                            F(maxError[r]), F(worstYaw[r]), F(switchError[r])));
                    }
                    Assert.That(nanValues, Is.Zero, "NaN: A1 " + samples + " のLUTの値");
                    summary[samples] = (valueWorst, switchWorst);

                    // A3: 同じフレームで3台。
                    var cameras = new[] { 0.0, 45, 90 }.Select(rig.CameraAt).ToArray();
                    var reads = probe.ReadLutSameFrame(cameras, 1);
                    for (var c = 0; c < cameras.Length; c++)
                    {
                        var yaw = rig.HeadYaw(cameras[c]);
                        double max = 0;
                        for (var r = 0; r < rows; r++)
                        {
                            if (build.RowIsVisibility[r]) continue;
                            build.RowReferences[r](yaw, expected);
                            for (var k = 0; k < 4; k++) max = Math.Max(max, Math.Abs(reads[c][r][k] - expected[k]));
                        }
                        csv.AppendLine(string.Join(",", samples, "all", "same-frame-" + c, F(max), F(yaw), ""));
                        Assert.That(double.IsNaN(max), Is.False, "NaN: A3 camera " + c);
                        if (samples == 256) Assert.That(max, Is.LessThanOrEqualTo(2e-3), "A3 camera " + c);
                    }
                }
                finally { probe.Dispose(); }
            }
            Write("appearance-lut.csv", csv.ToString());
            Debug.Log($"[KakudollGpu] A1 256: {summary[256].value:E3}, 1024: {summary[1024].value:E3}; A2 256: {summary[256].visibility:F3}°, 1024: {summary[1024].visibility:F3}°");
            Assert.That(double.IsNaN(summary[256].value) || double.IsNaN(summary[256].visibility) || double.IsNaN(summary[1024].visibility), Is.False, "NaN: A1・A2");
            Assert.That(summary[256].value, Is.LessThanOrEqualTo(2e-3), "A1");
            Assert.That(summary[256].visibility, Is.LessThanOrEqualTo(180.0 / 256 + 0.01), "A2 256");
            Assert.That(summary[1024].visibility, Is.LessThanOrEqualTo(180.0 / 1024 + 0.01), "A2 1024");
        }

        /// <summary>A4・A5: CPU Runtimeのper-camera mode（onPreCull）とsingle camera modeを、Camera.Renderの連続で比べます。</summary>
        [Test]
        public void CpuRuntime_PerCameraAppearanceAndSingleCameraLimit()
        {
            using var rig = new Rig();
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            var material = new Material(Shader.Find("Unlit/Color")) { color = Color.white };
            var texture = new RenderTexture(32, 32, 24, RenderTextureFormat.ARGB32);
            var read = new Texture2D(32, 32, TextureFormat.RGBA32, false);
            var cameraObject = new GameObject("CpuCamera");
            var player = rig.Root.AddComponent<KakudollViewDependentPlayer>();
            try
            {
                quad.layer = Layer - 1;
                quad.transform.SetParent(rig.Root.transform, false);
                quad.name = "Card";
                quad.GetComponent<MeshRenderer>().sharedMaterial = material;
                var doc = CardDocument(quad);
                var camera = cameraObject.AddComponent<Camera>();
                camera.enabled = false; camera.targetTexture = texture; camera.cullingMask = 1 << (Layer - 1);
                camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = Color.black;
                Assert.That(player.Initialize(rig.Root.transform, rig.Head, camera, doc, Array.Empty<byte[]>()), Is.True,
                    string.Join("\n", player.Diagnostics.Select(d => d.Message)));
                var csv = new StringBuilder("mode,camera_yaw,expected_red,observed_r,observed_g,observed_b\n");
                var cameras = new[] { 0.0, 90 };
                foreach (var mode in new[] { KakudollViewMode.PerCameraAppearance, KakudollViewMode.SingleCamera })
                {
                    player.ViewMode = mode;
                    PlaceCardCamera(rig, camera, quad, 0);
                    player.EvaluateNow();   // single mode: 評価Cameraは0°
                    for (var c = 0; c < cameras.Length; c++)
                    {
                        PlaceCardCamera(rig, camera, quad, cameras[c]);
                        camera.Render();
                        RenderTexture.active = texture;
                        read.ReadPixels(new Rect(0, 0, 32, 32), 0, 0);
                        read.Apply();
                        RenderTexture.active = null;
                        var pixel = (Color32)read.GetPixel(16, 16);
                        var expectedRed = mode == KakudollViewMode.PerCameraAppearance ? cameras[c] > 45 : false;
                        csv.AppendLine(string.Join(",", mode, F(cameras[c]), expectedRed, pixel.r, pixel.g, pixel.b));
                        if (mode == KakudollViewMode.PerCameraAppearance)
                        {
                            Assert.That(pixel.r, Is.GreaterThanOrEqualTo(253), "A4 camera " + cameras[c]);
                            Assert.That(pixel.g, expectedRed ? Is.LessThanOrEqualTo(2) : Is.GreaterThanOrEqualTo(253), "A4 camera " + cameras[c]);
                        }
                    }
                }
                Write("cpu-per-camera.csv", csv.ToString());
            }
            finally
            {
                Object.DestroyImmediate(player);
                Object.DestroyImmediate(quad); Object.DestroyImmediate(material); Object.DestroyImmediate(cameraObject);
                texture.Release(); Object.DestroyImmediate(texture); Object.DestroyImmediate(read);
            }
        }

        /// <summary>P1・P2: GPUの追加コストとCPU Runtimeの適用コストを、ウォームアップの後に5回ずつ測ります（記録）。</summary>
        [Test]
        public void Performance_IsRecorded()
        {
            var csv = new StringBuilder("measure,config,repeat,median,p95,mean,variance,unit\n");
            using (var rig = new Rig(segments: 192))
            using (var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers))
            {
                KakudollGpuCompiler.Apply(build, rig.Head);
                var texture = new RenderTexture(512, 512, 24, RenderTextureFormat.ARGB32);
                var sync = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                var camera = rig.CameraAt(25);
                camera.targetTexture = texture;
                var hooksOff = build.Materials[rig.Face].Select(m => { var c = new Material(m); c.SetFloat("_KdGeometry", 0); c.SetVector("_KdRowsA", -Vector4.one); c.SetVector("_KdRowsB", -Vector4.one); return c; }).ToArray();
                var hooksOn = rig.Face.sharedMaterials;
                try
                {
                    foreach (var (name, materials) in new[] { ("kakudoll-hooks-on", hooksOn), ("kakudoll-hooks-off", hooksOff) })
                    {
                        rig.Face.sharedMaterials = materials;
                        for (var repeat = 0; repeat < 5; repeat++)
                        {
                            var times = new List<double>();
                            for (var i = 0; i < 220; i++)
                            {
                                var t = Stopwatch.GetTimestamp();
                                camera.Render();
                                RenderTexture.active = texture;
                                sync.ReadPixels(new Rect(0, 0, 1, 1), 0, 0);
                                RenderTexture.active = null;
                                if (i >= 20) times.Add((Stopwatch.GetTimestamp() - t) * 1e6 / Stopwatch.Frequency);
                            }
                            csv.AppendLine(Stats("render+sync", name + " vertices " + rig.Mesh.vertexCount, repeat, times, "us"));
                        }
                    }
                }
                finally
                {
                    rig.Face.sharedMaterials = hooksOn;
                    foreach (var m in hooksOff) Object.DestroyImmediate(m);
                    texture.Release(); Object.DestroyImmediate(texture); Object.DestroyImmediate(sync);
                    KakudollGpuCompiler.Revert(build);
                }
            }
            foreach (var trackCount in new[] { 8, 32, 64 })
            {
                var objects = new List<Object>();
                var renderers = new Renderer[8];
                for (var r = 0; r < renderers.Length; r++)
                {
                    var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    var m = new Material(Shader.Find("Unlit/Color")) { renderQueue = 3000 };
                    go.GetComponent<MeshRenderer>().sharedMaterial = m;
                    renderers[r] = go.GetComponent<MeshRenderer>();
                    objects.Add(go); objects.Add(m);
                }
                var tracks = new List<AppearanceTrack>();
                for (var t = 0; t < trackCount; t++)
                {
                    var kind = (t % 3) == 0 ? AppearanceTrackKinds.Color : (t % 3) == 1 ? AppearanceTrackKinds.Opacity : AppearanceTrackKinds.Visibility;
                    var value = kind == AppearanceTrackKinds.Color ? new[] { 0.5, 0.5, 0.5, 1 } : kind == AppearanceTrackKinds.Opacity ? new[] { 0.5 } : new[] { 0.0 };
                    tracks.Add(new AppearanceTrack("t" + t, null, kind, true, new AppearanceTarget(t % 8, 0),
                        kind == AppearanceTrackKinds.Color ? "_Color" : null, kind == AppearanceTrackKinds.Color ? "multiply" : null,
                        "yaw-smoothstep", -150 + (t % 10) * 10, 100 + (t % 7) * 10, new[] { new AppearanceKey(-20 + (t % 5) * 5, value) }));
                }
                using var binder = new VlatAppearanceBinder();
                binder.Initialize(tracks, renderers);
                for (var i = 0; i < 2000; i++) binder.Apply(i % 360 - 180);
                for (var repeat = 0; repeat < 5; repeat++)
                {
                    var times = new List<double>(2000);
                    var before = GC.GetAllocatedBytesForCurrentThread();
                    for (var i = 0; i < 2000; i++)
                    {
                        var t = Stopwatch.GetTimestamp();
                        binder.Apply((i * 0.37) % 360 - 180);
                        times.Add((Stopwatch.GetTimestamp() - t) * 1e6 / Stopwatch.Frequency);
                    }
                    var gc = GC.GetAllocatedBytesForCurrentThread() - before;
                    csv.AppendLine(Stats("cpu-binder-apply", "tracks " + trackCount + " gc " + gc, repeat, times, "us"));
                    Assert.That(gc, Is.Zero, "P2: 定常GC 0 byte");
                }
                foreach (var o in objects) Object.DestroyImmediate(o);
            }
            Write("performance.csv", csv.ToString());
        }

        private static VlatDocument CardDocument(GameObject quad)
        {
            var mesh = quad.GetComponent<MeshFilter>().sharedMesh;
            var binding = new MeshBinding("Card", mesh.name, mesh.vertexCount, PositionHashUtility.Calculate(mesh),
                new[] { new VlatMaterialSlot(0, "Card", "Unlit/Color") });
            var track = new AppearanceTrack("red", null, AppearanceTrackKinds.Color, true, new AppearanceTarget(0, 0), "_Color", "override",
                "yaw-smoothstep", 45, 135, new[] { new AppearanceKey(90, new[] { 1.0, 0, 0, 1 }) });
            var doc = new VlatDocument(new VlatMetadata("0.3.0", "test", new TargetAvatar("Rig", "1.0", new[] { binding })),
                null, null, null, Array.Empty<AngleBand>(), Array.Empty<VlatLayer>(), null, new[] { track });
            Assert.That(VlatValidator.Validate(doc).Where(d => d.Severity == VlatDiagnosticSeverity.Error), Is.Empty);
            return doc;
        }

        private static void PlaceCardCamera(Rig rig, Camera camera, GameObject quad, double yaw)
        {
            var head = rig.Head;
            var direction = head.rotation * (Quaternion.Euler(0, (float)yaw, 0) * Vector3.forward);
            camera.transform.position = head.position + direction * 0.6f;
            quad.transform.position = head.position + direction * 0.3f;
            // 組み込みQuadの表は局所-Z側。表をCameraへ向ける。
            quad.transform.rotation = Quaternion.LookRotation(-direction, head.up);
            camera.transform.LookAt(quad.transform.position, head.up);
        }

        private static string Stats(string measure, string config, int repeat, List<double> values, string unit)
        {
            values.Sort();
            var mean = values.Average();
            var variance = values.Sum(v => (v - mean) * (v - mean)) / Math.Max(1, values.Count - 1);
            return string.Join(",", measure, config, repeat, F(values[values.Count / 2]), F(values[(int)(values.Count * 0.95)]), F(mean), F(variance), unit);
        }

        private static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);

        private static void Write(string name, string content)
        {
            if (string.IsNullOrEmpty(Out)) return;
            Directory.CreateDirectory(Out);
            File.WriteAllText(Path.Combine(Out, name), content);
        }

        // 合成リグ（§2）。
        private sealed class Rig : IDisposable
        {
            internal readonly GameObject Root;
            internal readonly Transform Hips, Spine, Neck, Head;
            internal readonly SkinnedMeshRenderer Face;
            internal readonly Mesh Mesh;
            internal readonly Material[] Materials;
            internal readonly bool[] Rigid;
            internal readonly int NonRigidWithDelta;
            internal readonly VlatDocument Document;
            internal readonly IReadOnlyList<byte[]> Buffers;
            private readonly Float3[][] _keys;
            private readonly YawKeyformEvaluator _evaluator;
            private readonly List<GameObject> _cameras = new List<GameObject>();

            internal Rig(int segments = 64)
            {
                Root = new GameObject("Rig");
                Hips = Bone("Hips", Root.transform, new Vector3(0, 1.0f, 0));
                Spine = Bone("Spine", Hips, new Vector3(0, 0.2f, 0));
                Neck = Bone("Neck", Spine, new Vector3(0, 0.25f, 0));
                Head = Bone("Head", Neck, new Vector3(0, 0.1f, 0.01f));
                var faceObject = new GameObject("Face");
                faceObject.transform.SetParent(Root.transform, false);
                faceObject.layer = Layer;
                Face = faceObject.AddComponent<SkinnedMeshRenderer>();
                var rings = segments * 3 / 4;
                var vertices = new List<Vector3>(); var weights = new List<BoneWeight>();
                var center = Head.position + new Vector3(0, 0.08f, 0.02f);
                for (var r = 0; r <= rings; r++)
                    for (var s = 0; s <= segments; s++)
                    {
                        var theta = Math.PI * r / rings; var phi = 2 * Math.PI * s / segments;
                        var v = new Vector3((float)(Math.Sin(theta) * Math.Sin(phi)), (float)Math.Cos(theta), (float)(Math.Sin(theta) * Math.Cos(phi)));
                        vertices.Add(center + new Vector3(v.x * 0.09f, v.y * 0.11f, v.z * 0.1f));
                        weights.Add(v.y < -0.55f
                            ? new BoneWeight { boneIndex0 = 3, weight0 = 0.6f, boneIndex1 = 2, weight1 = 0.4f }
                            : new BoneWeight { boneIndex0 = 3, weight0 = 1f });
                    }
                var front = new List<int>(); var back = new List<int>();
                for (var r = 0; r < rings; r++)
                    for (var s = 0; s < segments; s++)
                    {
                        int a = r * (segments + 1) + s, b = a + segments + 1;
                        var list = vertices[a].z - center.z < -0.03f ? back : front;
                        list.AddRange(new[] { a, b, a + 1, a + 1, b, b + 1 });
                    }
                Mesh = new Mesh { name = "FaceSphere", indexFormat = IndexFormat.UInt32 };
                Mesh.SetVertices(vertices);
                Mesh.subMeshCount = 2;
                Mesh.SetTriangles(front, 0); Mesh.SetTriangles(back, 1);
                Mesh.boneWeights = weights.ToArray();
                Mesh.RecalculateNormals(); Mesh.RecalculateTangents(); Mesh.RecalculateBounds();
                var bones = new[] { Hips, Spine, Neck, Head };
                Mesh.bindposes = bones.Select(b => b.worldToLocalMatrix * faceObject.transform.localToWorldMatrix).ToArray();
                Face.sharedMesh = Mesh; Face.bones = bones; Face.rootBone = Hips; Face.updateWhenOffscreen = true;
                var shader = Shader.Find(KakudollGpuCompiler.ShaderName);
                Materials = new[]
                {
                    new Material(shader) { name = "FaceMat" },
                    new Material(shader) { name = "BangsMat", renderQueue = 3000 },
                };
                Materials[0].SetColor("_Color", new Color(0.9f, 0.8f, 0.7f, 1));
                Materials[0].SetColor("_ShadeColor", new Color(0.6f, 0.5f, 0.55f, 1));
                Materials[0].SetFloat("_OutlineWidth", 0.004f);
                Materials[1].SetColor("_Color", new Color(0.3f, 0.2f, 0.15f, 1));
                Face.sharedMaterials = Materials;

                var n = Mesh.vertexCount;
                Rigid = new bool[n];
                var yaws = new[] { -60.0, 0, 60 };
                _keys = new Float3[3][];
                for (var k = 0; k < 3; k++) _keys[k] = new Float3[n];
                var normals = Mesh.normals;
                for (var i = 0; i < n; i++)
                {
                    Rigid[i] = weights[i].weight0 == 1f;
                    var local = vertices[i] - center;
                    if (local.z < -0.02f) continue;
                    var amount = 0.008 * Math.Max(0, local.z / 0.1);
                    _keys[0][i] = new Float3(-amount * 0.5, 0, amount * 0.3);
                    _keys[1][i] = new Float3(0, amount * 0.2, amount);
                    _keys[2][i] = new Float3(amount * normals[i].x, 0.3 * amount, -0.4 * amount);
                    // 報告と同じ定義: 0でない差分を持つ、頭部剛体でない頂点。
                    if (!Rigid[i] && amount > 0) NonRigidWithDelta++;
                }
                var binding = new MeshBinding("Face", Mesh.name, n, PositionHashUtility.Calculate(Mesh),
                    new[] { new VlatMaterialSlot(0, "FaceMat", shader.name), new VlatMaterialSlot(1, "BangsMat", shader.name) });
                var built = KeyformDocumentBuilder.Create(binding, VlatBlendShapeKeyformImporter.CalculateTopologyHash(Mesh), yaws, _keys, -120, 120);
                Assert.That(built.Success, Is.True, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
                _evaluator = new YawKeyformEvaluator(built.Document.KeyformGroups[0]);
                var tracks = new[]
                {
                    T("vis", AppearanceTrackKinds.Visibility, 1, null, null, 40, 140, (90, new[] { 0.0 })),
                    T("opa", AppearanceTrackKinds.Opacity, 1, null, null, -150, -30, (-90, new[] { 0.25 })),
                    T("col", AppearanceTrackKinds.Color, 0, "_Color", "multiply", -90, 90, (-45, new[] { 0.8, 0.7, 0.75, 1 }), (45, new[] { 0.8, 0.7, 0.75, 1 })),
                    T("shade", AppearanceTrackKinds.Color, 0, "_ShadeColor", "override", 0, 180, (90, new[] { 0.2, 0.1, 0.3, 1 })),
                    T("outline", AppearanceTrackKinds.Float, 0, "_OutlineWidth", "multiply", -180, 0, (-90, new[] { 2.0 })),
                };
                var d = built.Document;
                Document = new VlatDocument(new VlatMetadata("0.3.0", "KakudollGpuValidation", d.Metadata.TargetAvatar),
                    d.Buffers, d.BufferViews, d.Textures, d.AngleBands, d.Layers, d.KeyformGroups, tracks);
                Buffers = built.Buffers;
                var errors = VlatValidator.Validate(Document, Buffers).Where(x => x.Severity == VlatDiagnosticSeverity.Error).ToArray();
                Assert.That(errors, Is.Empty, string.Join("\n", errors.Select(x => x.Path + " " + x.Message)));
            }

            private static AppearanceTrack T(string id, string kind, int slot, string property, string blend, double start, double end,
                params (double yaw, double[] value)[] keys) =>
                new AppearanceTrack(id, null, kind, true, new AppearanceTarget(0, slot), property, blend, "yaw-smoothstep", start, end,
                    keys.Select(k => new AppearanceKey(k.yaw, k.value)));

            private static Transform Bone(string name, Transform parent, Vector3 local)
            {
                var t = new GameObject(name).transform;
                t.SetParent(parent, false);
                t.localPosition = local;
                return t;
            }

            private Camera _single;

            // 1台だけ使う読み戻しでは同じCameraを動かして使う（Cameraを大量に作らない）。
            internal Camera Single(double yaw)
            {
                if (_single == null) _single = CameraAt(yaw);
                else Place(_single, yaw);
                return _single;
            }

            internal Camera CameraAt(double yaw)
            {
                var go = new GameObject("Camera " + yaw.ToString(CultureInfo.InvariantCulture));
                _cameras.Add(go);
                var camera = go.AddComponent<Camera>();
                camera.enabled = false;
                camera.cullingMask = 1 << Layer;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.clear;
                Place(camera, yaw);
                return camera;
            }

            private void Place(Camera camera, double yaw)
            {
                var direction = Head.rotation * (Quaternion.Euler(-5, (float)yaw, 0) * Vector3.forward);
                camera.transform.position = Head.position + direction * 0.8f;
                camera.transform.LookAt(Head.position, Head.up);
            }

            internal double HeadYaw(Camera camera)
            {
                var local = Head.InverseTransformPoint(camera.transform.position);
                Assert.That(AngleEvaluator.TryCalculateAngles(new Float3(local.x, local.y, local.z), out var angles), Is.True);
                return angles.Yaw;
            }

            internal bool InSupport(double yaw)
            {
                var w = new double[3];
                return _evaluator.Evaluate(yaw, w) < 1;
            }

            // Σ w_i (B_i P_i)(p + D)（double）。D は頭部剛体の頂点だけに足す（GPUの対象と同じ）。
            internal Vector3d[] Reference(double yaw)
            {
                var weights = new double[3];
                _evaluator.Evaluate(yaw, weights);
                var bones = Face.bones;
                var bind = Mesh.bindposes;
                var matrices = new Matrix4x4[bones.Length];
                for (var b = 0; b < bones.Length; b++) matrices[b] = bones[b].localToWorldMatrix * bind[b];
                var vertices = Mesh.vertices; var bw = Mesh.boneWeights;
                var result = new Vector3d[vertices.Length];
                for (var i = 0; i < vertices.Length; i++)
                {
                    double x = vertices[i].x, y = vertices[i].y, z = vertices[i].z;
                    if (Rigid[i])
                        for (var k = 0; k < 3; k++) { x += weights[k] * _keys[k][i].X; y += weights[k] * _keys[k][i].Y; z += weights[k] * _keys[k][i].Z; }
                    var p = new Vector3d();
                    void Add(int bone, float w)
                    {
                        if (w == 0) return;
                        var m = matrices[bone];
                        p.X += w * (m.m00 * x + m.m01 * y + m.m02 * z + m.m03);
                        p.Y += w * (m.m10 * x + m.m11 * y + m.m12 * z + m.m13);
                        p.Z += w * (m.m20 * x + m.m21 * y + m.m22 * z + m.m23);
                    }
                    Add(bw[i].boneIndex0, bw[i].weight0); Add(bw[i].boneIndex1, bw[i].weight1);
                    result[i] = p;
                }
                return result;
            }

            public void Dispose()
            {
                foreach (var c in _cameras) Object.DestroyImmediate(c);
                Object.DestroyImmediate(Root);
                Object.DestroyImmediate(Mesh);
                foreach (var m in Materials) Object.DestroyImmediate(m);
            }
        }

        internal struct Vector3d
        {
            internal double X, Y, Z;
            public static Vector3d operator -(Vector3d a, Vector3d b) => new Vector3d { X = a.X - b.X, Y = a.Y - b.Y, Z = a.Z - b.Z };
            internal double magnitude => Math.Sqrt(X * X + Y * Y + Z * Z);
            internal double sqrMagnitude => X * X + Y * Y + Z * Z;
        }

        // 点トポロジーの読み戻し（§3）。
        private sealed class Probe : IDisposable
        {
            private readonly Rig _rig;
            private readonly KakudollGpuBuild _build;
            private readonly Material _material;
            private readonly Mesh _points;
            private readonly SkinnedMeshRenderer _renderer;
            private readonly KakudollGpuRenderer _driver;
            private readonly Mesh _lutPoints;
            private readonly MeshRenderer _lutRenderer;
            private readonly int _side;
            private readonly List<Object> _owned = new List<Object>();

            internal Probe(Rig rig, KakudollGpuBuild build)
            {
                _rig = rig;
                _build = build;
                _material = new Material(Shader.Find("Hidden/Kakudoll/Tests/GpuProbe"));
                _owned.Add(_material);
                var source = build.Materials[rig.Face][0];
                foreach (var name in new[] { "_KdKeys0", "_KdKeys1", "_KdKeys2", "_KdKeys3", "_KdSupport", "_KdLayout", "_KdLutSize", "_KdRowsA", "_KdRowsB",
                    "_KdHeadBind0", "_KdHeadBind1", "_KdHeadBind2", "_KdViewRotation", "_KdViewOrigin" })
                    _material.SetVector(name, source.GetVector(name));
                if (build.DeltaTexture != null) _material.SetTexture("_KdDelta", build.DeltaTexture);
                if (build.Lut != null) _material.SetTexture("_KdLut", build.Lut);
                _material.SetFloat("_KdGeometry", build.DeltaTexture != null ? 1 : 0);
                var mesh = build.GeometryMesh ?? rig.Mesh;
                _points = Object.Instantiate(mesh);
                _owned.Add(_points);
                var indices = Enumerable.Range(0, _points.vertexCount).ToArray();
                _points.subMeshCount = 1;
                _points.SetIndices(indices, MeshTopology.Points, 0, false);
                _side = (int)Math.Ceiling(Math.Sqrt(_points.vertexCount));
                var go = new GameObject("Probe") { layer = Layer };
                go.transform.SetParent(rig.Root.transform, false);
                _renderer = go.AddComponent<SkinnedMeshRenderer>();
                _renderer.sharedMesh = _points; _renderer.bones = rig.Face.bones; _renderer.rootBone = rig.Face.rootBone;
                _renderer.updateWhenOffscreen = true;
                // Edit ModeではBoneを動かしてもCamera.Renderの間で再skinされない（1回目の測定で姿勢1〜3が72 mmずれた）。
                _renderer.forceMatrixRecalculationPerRender = true;
                _renderer.sharedMaterial = _material;
                _driver = go.AddComponent<KakudollGpuRenderer>();
                _driver.Configure(_renderer, rig.Head, true, KakudollGpuCompiler.HeadBindpose(rig.Face, rig.Head));
                var lutGo = new GameObject("LutProbe") { layer = Layer };
                lutGo.transform.SetParent(rig.Root.transform, false);
                _lutPoints = new Mesh { vertices = new Vector3[Math.Max(1, build.RowReferences.Count)], bounds = new Bounds(Vector3.zero, Vector3.one * 1000) };
                _lutPoints.SetIndices(Enumerable.Range(0, _lutPoints.vertexCount).ToArray(), MeshTopology.Points, 0, false);
                _owned.Add(_lutPoints);
                lutGo.AddComponent<MeshFilter>().sharedMesh = _lutPoints;
                _lutRenderer = lutGo.AddComponent<MeshRenderer>();
                _lutRenderer.sharedMaterial = _material;
                rig.Face.enabled = false;
            }

            internal Vector3d[] ReadPositions(Camera camera, bool geometry) => ReadPositionsSameFrame(new[] { camera }, geometry)[0];

            internal Vector3d[][] ReadPositionsSameFrame(Camera[] cameras, bool geometry = true)
            {
                _renderer.enabled = true; _lutRenderer.enabled = false;
                _material.SetFloat("_ProbeMode", 0);
                _material.SetFloat("_ProbeSide", _side);
                _material.SetFloat("_KdGeometry", geometry && _build.DeltaTexture != null ? 1 : 0);
                _driver.Push();
                var targets = cameras.Select(_ => Target(_side, _side)).ToArray();
                for (var c = 0; c < cameras.Length; c++) { cameras[c].targetTexture = targets[c]; cameras[c].Render(); }
                var result = new Vector3d[cameras.Length][];
                for (var c = 0; c < cameras.Length; c++)
                {
                    var pixels = Read(targets[c]);
                    var positions = new Vector3d[_points.vertexCount];
                    var seen = 0;
                    foreach (var p in pixels)
                    {
                        if (p.a < 0.5f) continue;
                        var id = (int)Math.Round(p.a) - 1;
                        if (id < 0 || id >= positions.Length) continue;
                        positions[id] = new Vector3d { X = p.r, Y = p.g, Z = p.b };
                        seen++;
                    }
                    Assert.That(seen, Is.EqualTo(positions.Length), "INCONCLUSIVE: 読み戻せない頂点があります");
                    result[c] = positions;
                    cameras[c].targetTexture = null;
                    targets[c].Release(); Object.DestroyImmediate(targets[c]);
                }
                return result;
            }

            internal Vector4[] ReadLut(Camera camera, int mode) => ReadLutSameFrame(new[] { camera }, mode)[0];

            internal Vector4[][] ReadLutSameFrame(Camera[] cameras, int mode)
            {
                _renderer.enabled = false; _lutRenderer.enabled = true;
                var rows = _build.RowReferences.Count;
                _material.SetFloat("_ProbeMode", mode);
                _material.SetFloat("_ProbeSide", rows);
                var block = new MaterialPropertyBlock();
                KakudollGpuRenderer.WriteHeadMatrix(block, _rig.Head.localToWorldMatrix);
                block.SetFloat("_KdEnabled", 1);
                _lutRenderer.SetPropertyBlock(block);
                var targets = cameras.Select(_ => Target(rows, rows)).ToArray();
                for (var c = 0; c < cameras.Length; c++) { cameras[c].targetTexture = targets[c]; cameras[c].Render(); }
                var result = new Vector4[cameras.Length][];
                for (var c = 0; c < cameras.Length; c++)
                {
                    var pixels = Read(targets[c]);
                    // 頂点iはtexel (i % side, i / side)。rows×rowsのtextureで、行0の左からrows個を使う。y方向の向きはAPIで違うので両端を見る。
                    var row0 = pixels.Take(rows).ToArray();
                    var rowLast = pixels.Skip((rows - 1) * rows).Take(rows).ToArray();
                    var chosen = row0.Any(p => p != Color.clear) ? row0 : rowLast;
                    result[c] = chosen.Select(p => new Vector4(p.r, p.g, p.b, p.a)).ToArray();
                    Assert.That(result[c].Any(v => v.x != -7), Is.True, "INCONCLUSIVE: LUTを読み戻せません");
                    cameras[c].targetTexture = null;
                    targets[c].Release(); Object.DestroyImmediate(targets[c]);
                }
                return result;
            }

            private static RenderTexture Target(int w, int h)
            {
                var t = new RenderTexture(w, h, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { filterMode = FilterMode.Point };
                t.Create();
                return t;
            }

            private static Color[] Read(RenderTexture target)
            {
                var previous = RenderTexture.active;
                var texture = new Texture2D(target.width, target.height, TextureFormat.RGBAFloat, false, true);
                try
                {
                    RenderTexture.active = target;
                    texture.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                    texture.Apply();
                    return texture.GetPixels();
                }
                finally { RenderTexture.active = previous; Object.DestroyImmediate(texture); }
            }

            public void Dispose()
            {
                _rig.Face.enabled = true;
                Object.DestroyImmediate(_renderer.gameObject);
                Object.DestroyImmediate(_lutRenderer.gameObject);
                foreach (var o in _owned) Object.DestroyImmediate(o);
            }
        }
    }
}
