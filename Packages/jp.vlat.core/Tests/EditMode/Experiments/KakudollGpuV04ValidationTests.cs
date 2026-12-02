using System;
using System.Collections.Generic;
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
using Object = UnityEngine.Object;

namespace VLat.Tests.Edit
{
    /// <summary>
    /// v0.4のGPU Runtime（一般Unity）の検証。事前登録の判定基準は docs/experiments/VIEW_EDITING_V04_VALIDATION.md §1。
    /// Pitchの格子の形状（G1-P）、法線差分（N1・N2）、Pitchを使うLUT（A1-P）、最近傍の行（可視性・輪郭線の表示・切り替え、A2-P）、
    /// テクスチャのcrossfadeの重み（T1）、深度オフセットの行（D1）、Render Queueの未対応報告（R1）。
    /// </summary>
    [Category("Experiment")]
    public sealed class KakudollGpuV04ValidationTests
    {
        private const int Layer = 30;
        private static readonly string Out = Environment.GetEnvironmentVariable("KAKUDOLL_EXPERIMENT_OUT");

        // 事前登録の閾値（測定前に固定）。
        private const double GeometryThreshold = 1e-4;          // G1-P: 0.1 mm（G1と同じ）
        private const double NormalAngleThresholdDegrees = 0.5;  // N1: half の丸め（Δnの相対1e-3 → 0.06°）の約8倍
        private const double TangentDotThreshold = 2e-3;         // N2: 法線と接線の内積（正規化後）
        private const double TangentLengthThreshold = 2e-3;      // N2: 接線の長さの相対変化
        private const double PitchLutThreshold = 5e-3;           // A1-P・T1・D1: 0.75Δ(h/L)²（h=2°、L≥40°、Δ≤1）+ Yaw 1.7e-3 + half 1e-3

        [Test]
        public void PitchGridGeometryAndNormals_MatchCpuReference()
        {
            using var rig = new GridRig();
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers, null, rig.Textures);
            Assert.That(build.GeometryMesh, Is.Not.Null, string.Join("\n", build.Report.unsupported));
            Assert.That(build.Report.pitchLevels, Is.EqualTo(2));
            Assert.That(build.NormalDeltaTexture, Is.Not.Null);
            Assert.That(build.Report.normalDeltaVertices, Is.GreaterThan(0));
            var csv = new StringBuilder("yaw,pitch,max_error_mm,normal_max_deg,tangent_dot_max,tangent_length_max\n");
            double worst = 0, normalWorst = 0, dotWorst = 0, lengthWorst = 0;
            using var probe = new GridProbe(rig, build);
            foreach (var pitch in new[] { -75.0, -40, -20, 0, 15, 30, 50, 69 })
                foreach (var yaw in new[] { -150.0, -60, -30, 0, 33.3, 60, 89, 150 })
                {
                    var camera = rig.Camera(yaw, pitch);
                    rig.HeadAngles(camera, out var headYaw, out var headPitch);
                    var gpu = probe.Read(camera, 0);
                    var reference = rig.ReferencePositions(headYaw, headPitch);
                    var normals = probe.Read(camera, 3);
                    var tangents = probe.Read(camera, 4);
                    var referenceNormals = rig.ReferenceNormals(headYaw, headPitch);
                    var bindTangents = rig.SkinnedTangentLengths();
                    double max = 0, nmax = 0, dmax = 0, lmax = 0;
                    var bindNormals = rig.Mesh.normals;
                    var bindTangentVectors = rig.Mesh.tangents;
                    for (var i = 0; i < rig.Mesh.vertexCount; i++)
                    {
                        // 法線の長さが0の頂点（球の極）はCompilerが対象外にし、法線の向きも定まらないので比べない（ビルド報告の数で確かめる）。
                        if (!rig.Rigid[i] || bindNormals[i].sqrMagnitude < 1e-12f) continue;
                        max = Math.Max(max, (gpu[i] - reference[i]).magnitude);
                        var n = normals[i];
                        var cos = Dot(Normalize(n), referenceNormals[i]);
                        nmax = Math.Max(nmax, Math.Acos(Math.Min(1, Math.Max(-1, cos))) * 180 / Math.PI);
                        // N2は、bind時に正しい接線の枠（法線と直交、長さあり）を持ち、この視点で法線差分が効いている頂点で見る。
                        var t0 = new Vector3(bindTangentVectors[i].x, bindTangentVectors[i].y, bindTangentVectors[i].z);
                        var validFrame = t0.sqrMagnitude > 1e-8f && Mathf.Abs(Vector3.Dot(bindNormals[i].normalized, t0.normalized)) < 1e-3f;
                        if (!validFrame || !rig.NormalChanged(i, headYaw, headPitch)) continue;
                        dmax = Math.Max(dmax, Math.Abs(Dot(Normalize(n), Normalize(tangents[i]))));
                        lmax = Math.Max(lmax, Math.Abs(tangents[i].magnitude / bindTangents[i] - 1));
                    }
                    worst = Math.Max(worst, max); normalWorst = Math.Max(normalWorst, nmax);
                    dotWorst = Math.Max(dotWorst, dmax); lengthWorst = Math.Max(lengthWorst, lmax);
                    csv.AppendLine(string.Join(",", F(headYaw), F(headPitch), F(max * 1000), F(nmax), F(dmax), F(lmax)));
                }
            Write("v04-geometry.csv", csv.ToString());
            Write("v04-build-report.json", JsonUtility.ToJson(build.Report, true));
            Debug.Log($"[KakudollGpuV04] G1-P {worst * 1000:F5} mm, N1 {normalWorst:F4} deg, N2 dot {dotWorst:E2} length {lengthWorst:E2}");
            // NUnitの比較はNaNを全ての数より小さいとみなすため、NaNを先に拒否する（1回目の測定でNaNが閾値を通った）。
            Assert.That(double.IsNaN(worst) || double.IsNaN(normalWorst) || double.IsNaN(dotWorst) || double.IsNaN(lengthWorst), Is.False,
                $"NaN: G1-P {worst} N1 {normalWorst} N2 {dotWorst}/{lengthWorst}");
            Assert.That(worst, Is.LessThanOrEqualTo(GeometryThreshold), "G1-P");
            Assert.That(normalWorst, Is.LessThanOrEqualTo(NormalAngleThresholdDegrees), "N1");
            Assert.That(dotWorst, Is.LessThanOrEqualTo(TangentDotThreshold), "N2: 法線と接線の直交");
            Assert.That(lengthWorst, Is.LessThanOrEqualTo(TangentLengthThreshold), "N2: 接線の長さ");
        }

        [Test]
        public void PitchLutTextureAndDepthRows_MatchCpuReference()
        {
            using var rig = new GridRig();
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers, null, rig.Textures);
            Assert.That(build.Lut, Is.Not.Null);
            Assert.That(build.Report.lutPitchSamples, Is.EqualTo(91));
            Assert.That(build.Report.unsupported.Any(u => u.Contains("Render Queue")), Is.True, "R1: renderQueueはGPUで未対応と報告");
            var rows = build.RowReferences2D.Count;
            var csv = new StringBuilder("yaw,pitch,row,kind,max_abs_error\n");
            double valueWorst = 0;
            var nearestMismatch = 0;
            using var probe = new GridProbe(rig, build);
            var expected = new double[4];
            foreach (var pitch in new[] { -85.0, -61, -40, -20, -5, 0, 12, 30, 47, 69.5, 80 })
                for (var yaw = -175.0; yaw <= 175; yaw += 12.5)
                {
                    var camera = rig.Camera(yaw, pitch);
                    rig.HeadAngles(camera, out var headYaw, out var headPitch);
                    var bilinear = probe.ReadLut(camera, 1);
                    var nearest = probe.ReadLut(camera, 5);
                    for (var r = 0; r < rows; r++)
                    {
                        if (build.RowIsVisibility[r])
                        {
                            // 最近傍の行は、最も近い標本の角度でのCPU参照と一致する（halfで0/1・one-hotは厳密）。
                            var i = (int)Math.Floor(Frac((headYaw + 180) / 360) * build.Report.lutSamples);
                            var j = (int)Math.Round((headPitch + 90) / 180 * (build.Report.lutPitchSamples - 1));
                            build.RowReferences2D[r](KakudollGpuCompiler.LutYaw(i, build.Report.lutSamples), KakudollGpuCompiler.LutPitch(j, build.Report.lutPitchSamples), expected);
                            var v = nearest[r];
                            var diff = Math.Max(Math.Max(Math.Abs(v.x - expected[0]), Math.Abs(v.y - expected[1])), Math.Max(Math.Abs(v.z - expected[2]), Math.Abs(v.w - expected[3])));
                            if (diff > 1e-3) nearestMismatch++;
                            csv.AppendLine(string.Join(",", F(headYaw), F(headPitch), r, "nearest", F(diff)));
                        }
                        else
                        {
                            build.RowReferences2D[r](headYaw, headPitch, expected);
                            var v = bilinear[r];
                            var diff = Math.Max(Math.Max(Math.Abs(v.x - expected[0]), Math.Abs(v.y - expected[1])), Math.Max(Math.Abs(v.z - expected[2]), Math.Abs(v.w - expected[3])));
                            valueWorst = Math.Max(valueWorst, diff);
                            csv.AppendLine(string.Join(",", F(headYaw), F(headPitch), r, "value", F(diff)));
                        }
                    }
                }
            Write("v04-lut.csv", csv.ToString());
            Write("v04-lut-report.json", JsonUtility.ToJson(build.Report, true));
            Debug.Log($"[KakudollGpuV04] A1-P/T1/D1 max {valueWorst:E3}, A2-P nearest mismatches {nearestMismatch}");
            Assert.That(double.IsNaN(valueWorst), Is.False, "NaN");
            Assert.That(valueWorst, Is.LessThanOrEqualTo(PitchLutThreshold), "A1-P・T1・D1");
            Assert.That(nearestMismatch, Is.Zero, "A2-P");
        }

        [Test]
        public void YawOnlyDocument_KeepsLegacyLayoutAndLut()
        {
            // 既存のYawだけの文書: Pitchの段0、LUTのPitch標本1、delta textureの行は（キー数+2）。v0.3と同じ配置。
            using var rig = new GridRig(pitch: false);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers, null, rig.Textures);
            Assert.That(build.Report.pitchLevels, Is.Zero);
            Assert.That(build.Report.lutPitchSamples, Is.EqualTo(1));
            Assert.That(build.Report.deltaTextureHeight % (3 + 2), Is.Zero);
            var material = build.Materials[rig.Face][0];
            Assert.That(material.GetVector("_KdPitch").z, Is.Zero);
        }

        private static double Frac(double x) => x - Math.Floor(x);
        private static double Dot(Vector3d a, Vector3d b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        private static Vector3d Normalize(Vector3d a)
        {
            var m = a.magnitude;
            return m > 0 ? new Vector3d { X = a.X / m, Y = a.Y / m, Z = a.Z / m } : a;
        }

        private static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);

        private static void Write(string name, string content)
        {
            if (string.IsNullOrEmpty(Out)) return;
            Directory.CreateDirectory(Out);
            File.WriteAllText(Path.Combine(Out, name), content);
        }

        internal struct Vector3d
        {
            internal double X, Y, Z;
            public static Vector3d operator -(Vector3d a, Vector3d b) => new Vector3d { X = a.X - b.X, Y = a.Y - b.Y, Z = a.Z - b.Z };
            internal double magnitude => Math.Sqrt(X * X + Y * Y + Z * Z);
        }

        // 頭部の球（前面は頭部100%、下部はHeadとNeckのblend）。Keyformは Yaw 3列 × Pitch 2段、キー(60°, 30°)に法線差分。
        private sealed class GridRig : IDisposable
        {
            internal readonly GameObject Root;
            internal readonly Transform Hips, Spine, Neck, Head;
            internal readonly SkinnedMeshRenderer Face;
            internal readonly Mesh Mesh;
            internal readonly Material[] Materials;
            internal readonly Texture2D[] Textures;
            internal readonly bool[] Rigid;
            internal readonly VlatDocument Document;
            internal readonly IReadOnlyList<byte[]> Buffers;
            private readonly KeyformReferenceEvaluator _reference;
            private readonly List<GameObject> _cameras = new List<GameObject>();

            internal GridRig(bool pitch = true)
            {
                Root = new GameObject("GridRig");
                Hips = Bone("Hips", Root.transform, new Vector3(0, 1.0f, 0));
                Spine = Bone("Spine", Hips, new Vector3(0, 0.2f, 0));
                Neck = Bone("Neck", Spine, new Vector3(0, 0.25f, 0));
                Head = Bone("Head", Neck, new Vector3(0, 0.1f, 0.01f));
                var faceObject = new GameObject("Face") { layer = Layer };
                faceObject.transform.SetParent(Root.transform, false);
                Face = faceObject.AddComponent<SkinnedMeshRenderer>();
                const int segments = 48;
                var rings = segments * 3 / 4;
                var vertices = new List<Vector3>(); var weights = new List<BoneWeight>(); var uvs = new List<Vector2>();
                var center = Head.position + new Vector3(0, 0.08f, 0.02f);
                for (var r = 0; r <= rings; r++)
                    for (var s = 0; s <= segments; s++)
                    {
                        var theta = Math.PI * r / rings; var phi = 2 * Math.PI * s / segments;
                        var v = new Vector3((float)(Math.Sin(theta) * Math.Sin(phi)), (float)Math.Cos(theta), (float)(Math.Sin(theta) * Math.Cos(phi)));
                        vertices.Add(center + new Vector3(v.x * 0.09f, v.y * 0.11f, v.z * 0.1f));
                        uvs.Add(new Vector2((float)s / segments, (float)r / rings));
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
                Mesh = new Mesh { name = "GridFace", indexFormat = IndexFormat.UInt32 };
                Mesh.SetVertices(vertices);
                Mesh.SetUVs(0, uvs);
                Mesh.subMeshCount = 2;
                Mesh.SetTriangles(front, 0); Mesh.SetTriangles(back, 1);
                Mesh.boneWeights = weights.ToArray();
                Mesh.RecalculateNormals(); Mesh.RecalculateTangents(); Mesh.RecalculateBounds();
                var bones = new[] { Hips, Spine, Neck, Head };
                Mesh.bindposes = bones.Select(b => b.worldToLocalMatrix * faceObject.transform.localToWorldMatrix).ToArray();
                Face.sharedMesh = Mesh; Face.bones = bones; Face.rootBone = Hips; Face.updateWhenOffscreen = true;
                var shader = Shader.Find(KakudollGpuCompiler.ShaderName);
                Materials = new[] { new Material(shader) { name = "FaceMat" }, new Material(shader) { name = "BangsMat", renderQueue = 3000 } };
                Materials[0].SetColor("_Color", new Color(0.9f, 0.8f, 0.7f, 1));
                Materials[0].SetFloat("_ShadeShift", 0.1f);
                Face.sharedMaterials = Materials;
                Textures = new[] { Solid(Color.red), Solid(Color.blue) };

                var n = Mesh.vertexCount;
                Rigid = new bool[n];
                var yaws = new[] { -60.0, 0, 60 };
                var levels = pitch ? new[] { -20.0, 30 } : new[] { 0.0 };
                var keyYaws = new List<double>(); var keyPitches = new List<double?>();
                var deltas = new List<Float3[]>(); var normalDeltas = new List<Float3[]>();
                var baseNormals = Mesh.normals;
                for (var j = 0; j < levels.Length; j++)
                    for (var c = 0; c < yaws.Length; c++)
                    {
                        keyYaws.Add(yaws[c]); keyPitches.Add(pitch ? levels[j] : (double?)null);
                        var d = new Float3[n]; var dn = new Float3[n];
                        for (var i = 0; i < n; i++)
                        {
                            var local = vertices[i] - center;
                            if (local.z < -0.02f) continue;
                            var amount = 0.008 * Math.Max(0, local.z / 0.1);
                            d[i] = new Float3(amount * (c - 1) * 0.5, amount * (j + 1) * 0.3, amount * (0.5 + 0.25 * c));
                            if (pitch && j == 1 && c == 2) dn[i] = new Float3(0.3 * Math.Max(0, local.z / 0.1), 0.1, 0);
                        }
                        deltas.Add(d); normalDeltas.Add(dn);
                    }
                for (var i = 0; i < n; i++) Rigid[i] = weights[i].weight0 == 1f;
                var binding = new MeshBinding("Face", Mesh.name, n, PositionHashUtility.Calculate(Mesh),
                    new[] { new VlatMaterialSlot(0, "FaceMat", shader.name), new VlatMaterialSlot(1, "BangsMat", shader.name) });
                var built = KeyformDocumentBuilder.CreateView(binding, VlatBlendShapeKeyformImporter.CalculateTopologyHash(Mesh), keyYaws, keyPitches,
                    deltas, pitch ? normalDeltas : null, -120, 120, pitch ? -60 : (double?)null, pitch ? 70 : (double?)null);
                Assert.That(built.Success, Is.True, string.Join("\n", built.Diagnostics.Select(x => x.Message)));
                _reference = new KeyformReferenceEvaluator(built.Document, built.Buffers);
                var tracks = new List<AppearanceTrack>
                {
                    Grid("shade", AppearanceTrackKinds.Float, 0, "_ShadeShift", "add", pitch, new[] { -45.0, 45 }, new[] { 0.3, -0.2, -0.4, 0.5 }, 1),
                    Grid("color", AppearanceTrackKinds.Color, 0, "_Color", "multiply", pitch, new[] { -45.0, 45 }, new[] { 0.5, 1, 0.8, 0.6 }, 4),
                    Grid("visible", AppearanceTrackKinds.Visibility, 1, null, null, pitch, new[] { 90.0 }, new[] { 0.0, 1 }, 1),
                    new AppearanceTrack("texture", null, AppearanceTrackKinds.Texture, true, new AppearanceTarget(0, 0), null, AppearanceBlendModes.Crossfade,
                        ViewInterpolations.Yaw, 0, 240, new[] { new AppearanceKey(90, new[] { 0d }), new AppearanceKey(180, new[] { 1d }) }, AppearanceSemantics.MainTexture),
                    new AppearanceTrack("shadow-switch", null, AppearanceTrackKinds.Texture, true, new AppearanceTarget(0, 0), null, AppearanceBlendModes.Switch,
                        ViewInterpolations.Yaw, -180, 0, new[] { new AppearanceKey(-90, new[] { 1d }) }, AppearanceSemantics.ShadowTexture),
                    new AppearanceTrack("depth", null, AppearanceTrackKinds.Float, true, new AppearanceTarget(0, 0), null, AppearanceBlendModes.Add,
                        ViewInterpolations.Yaw, -150, -30, new[] { new AppearanceKey(-90, new[] { 0.004 }) }, AppearanceSemantics.DepthOffset),
                    new AppearanceTrack("outline", null, AppearanceTrackKinds.Visibility, true, new AppearanceTarget(0, 0), null, null,
                        ViewInterpolations.Yaw, 120, 240, new[] { new AppearanceKey(180, new[] { 0d }) }, AppearanceSemantics.Outline),
                    new AppearanceTrack("queue", null, AppearanceTrackKinds.RenderQueue, true, new AppearanceTarget(0, 1), null, null,
                        ViewInterpolations.Yaw, 30, 150, new[] { new AppearanceKey(90, new[] { 10d }) }),
                };
                var doc = built.Document;
                Document = new VlatDocument(new VlatMetadata("0.4.0", "KakudollGpuV04Validation", doc.Metadata.TargetAvatar),
                    doc.Buffers, doc.BufferViews, new[] { new VlatTexture("Red", "textures/red.png", null, null), new VlatTexture("Blue", "textures/blue.png", null, null) },
                    doc.AngleBands, doc.Layers, doc.KeyformGroups, tracks);
                Buffers = built.Buffers;
                var errors = VlatValidator.Validate(Document, Buffers).Where(x => x.Severity == VlatDiagnosticSeverity.Error).ToArray();
                Assert.That(errors, Is.Empty, string.Join("\n", errors.Select(x => x.Path + " " + x.Message)));
            }

            private static Texture2D Solid(Color color)
            {
                var t = new Texture2D(4, 4, TextureFormat.RGBA32, false) { name = "Solid " + color, hideFlags = HideFlags.DontSave };
                t.SetPixels(Enumerable.Repeat(color, 16).ToArray());
                t.Apply();
                return t;
            }

            // 格子（pitchなら2段−20°・30°、Pitchの支持区間[−60, 70]）のトラック。valuesは段ごとに列の値（成分数componentsは同じ値を並べる）。
            private static AppearanceTrack Grid(string id, string kind, int slot, string property, string blend, bool pitch, double[] yaws, double[] values, int components)
            {
                var keys = new List<AppearanceKey>();
                var levels = pitch ? new[] { -20.0, 30 } : new[] { 0.0 };
                var v = 0;
                for (var j = 0; j < levels.Length; j++)
                    for (var c = 0; c < yaws.Length; c++, v++)
                    {
                        var value = values[Math.Min(v, values.Length - 1)];
                        var arr = Enumerable.Repeat(value, components).ToArray();
                        if (components == 4) arr[3] = 1;
                        keys.Add(new AppearanceKey(yaws[c], arr, pitch ? levels[j] : (double?)null));
                    }
                return new AppearanceTrack(id, null, kind, true, new AppearanceTarget(0, slot), property, blend,
                    pitch ? ViewInterpolations.YawPitch : ViewInterpolations.Yaw, -120, 160, keys, null, pitch ? -60 : (double?)null, pitch ? 70 : (double?)null);
            }

            private static Transform Bone(string name, Transform parent, Vector3 local)
            {
                var t = new GameObject(name).transform;
                t.SetParent(parent, false);
                t.localPosition = local;
                return t;
            }

            internal Camera Camera(double yaw, double pitch)
            {
                var go = new GameObject("Camera " + yaw + " " + pitch);
                _cameras.Add(go);
                var camera = go.AddComponent<Camera>();
                camera.enabled = false;
                camera.cullingMask = 1 << Layer;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.clear;
                var direction = Head.rotation * (Quaternion.Euler(-(float)pitch, (float)yaw, 0) * Vector3.forward);
                camera.transform.position = Head.position + direction * 0.8f;
                camera.transform.LookAt(Head.position, Head.up);
                return camera;
            }

            internal void HeadAngles(Camera camera, out double yaw, out double pitch)
            {
                var local = Head.InverseTransformPoint(camera.transform.position);
                Assert.That(AngleEvaluator.TryCalculateAngles(new Float3(local.x, local.y, local.z), out var angles), Is.True);
                yaw = angles.Yaw;
                pitch = angles.Pitch;
            }

            private Matrix4x4[] SkinMatrices()
            {
                var bones = Face.bones;
                var bind = Mesh.bindposes;
                var matrices = new Matrix4x4[bones.Length];
                for (var b = 0; b < bones.Length; b++) matrices[b] = bones[b].localToWorldMatrix * bind[b];
                return matrices;
            }

            // Σ w_i (B_i P_i)(p + D)（double）。Dは頭部剛体の頂点だけに足す（GPUの対象と同じ）。
            internal Vector3d[] ReferencePositions(double yaw, double pitch)
            {
                var delta = new Float3[Mesh.vertexCount];
                _reference.Evaluate(yaw, pitch, delta);
                var matrices = SkinMatrices();
                var vertices = Mesh.vertices; var bw = Mesh.boneWeights;
                var result = new Vector3d[vertices.Length];
                for (var i = 0; i < vertices.Length; i++)
                {
                    double x = vertices[i].x, y = vertices[i].y, z = vertices[i].z;
                    if (Rigid[i]) { x += delta[i].X; y += delta[i].Y; z += delta[i].Z; }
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

            // 頭部剛体の頂点の参照法線: normalize(R_head (n + Δn))。
            internal Vector3d[] ReferenceNormals(double yaw, double pitch)
            {
                var dn = new Float3[Mesh.vertexCount];
                if (_reference.HasNormals) _reference.EvaluateNormals(yaw, pitch, dn);
                var head = SkinMatrices()[3];
                var normals = Mesh.normals;
                var result = new Vector3d[normals.Length];
                for (var i = 0; i < normals.Length; i++)
                {
                    double x = normals[i].x + dn[i].X, y = normals[i].y + dn[i].Y, z = normals[i].z + dn[i].Z;
                    var v = new Vector3d { X = head.m00 * x + head.m01 * y + head.m02 * z, Y = head.m10 * x + head.m11 * y + head.m12 * z, Z = head.m20 * x + head.m21 * y + head.m22 * z };
                    result[i] = Normalize(v);
                }
                return result;
            }

            // この視点で法線差分が0でない頂点か。
            internal bool NormalChanged(int i, double yaw, double pitch)
            {
                if (!_reference.HasNormals) return false;
                if (_normalCache == null || _normalCacheYaw != yaw || _normalCachePitch != pitch)
                {
                    _normalCache = new Float3[Mesh.vertexCount];
                    _reference.EvaluateNormals(yaw, pitch, _normalCache);
                    _normalCacheYaw = yaw; _normalCachePitch = pitch;
                }
                var d = _normalCache[i];
                return d.X * d.X + d.Y * d.Y + d.Z * d.Z > 1e-10;
            }

            private Float3[] _normalCache;
            private double _normalCacheYaw = double.NaN, _normalCachePitch = double.NaN;

            // 頭部剛体の頂点の、skinning後の接線の長さ（接線を直交させても保つべき長さ）。
            internal double[] SkinnedTangentLengths()
            {
                var head = SkinMatrices()[3];
                var tangents = Mesh.tangents;
                var result = new double[tangents.Length];
                for (var i = 0; i < tangents.Length; i++)
                {
                    var t = head.MultiplyVector(new Vector3(tangents[i].x, tangents[i].y, tangents[i].z));
                    result[i] = t.magnitude;
                }
                return result;
            }

            public void Dispose()
            {
                foreach (var c in _cameras) Object.DestroyImmediate(c);
                Object.DestroyImmediate(Root);
                Object.DestroyImmediate(Mesh);
                foreach (var m in Materials) Object.DestroyImmediate(m);
                foreach (var t in Textures) Object.DestroyImmediate(t);
            }
        }

        // 点トポロジーの読み戻し（KakudollGpuValidationTestsと同じ方法。v0.4の行・Pitch・法線差分のuniformも写す）。
        private sealed class GridProbe : IDisposable
        {
            private readonly GridRig _rig;
            private readonly KakudollGpuBuild _build;
            private readonly Material _material;
            private readonly Mesh _points;
            private readonly SkinnedMeshRenderer _renderer;
            private readonly KakudollGpuRenderer _driver;
            private readonly Mesh _lutPoints;
            private readonly MeshRenderer _lutRenderer;
            private readonly int _side;
            private readonly List<Object> _owned = new List<Object>();

            internal GridProbe(GridRig rig, KakudollGpuBuild build)
            {
                _rig = rig;
                _build = build;
                _material = new Material(Shader.Find("Hidden/Kakudoll/Tests/GpuProbe"));
                _owned.Add(_material);
                var source = build.Materials[rig.Face][0];
                foreach (var name in new[] { "_KdKeys0", "_KdKeys1", "_KdKeys2", "_KdKeys3", "_KdSupport", "_KdLayout", "_KdLutSize", "_KdRowsA", "_KdRowsB",
                    "_KdRowsC", "_KdRowsD", "_KdTexBlend", "_KdPitch", "_KdPitchKeys", "_KdHeadBind0", "_KdHeadBind1", "_KdHeadBind2", "_KdViewRotation", "_KdViewOrigin" })
                    _material.SetVector(name, source.GetVector(name));
                if (build.DeltaTexture != null) _material.SetTexture("_KdDelta", build.DeltaTexture);
                if (build.NormalDeltaTexture != null) _material.SetTexture("_KdNormalDelta", build.NormalDeltaTexture);
                if (build.Lut != null) _material.SetTexture("_KdLut", build.Lut);
                _material.SetFloat("_KdGeometry", build.DeltaTexture != null ? 1 : 0);
                _points = Object.Instantiate(build.GeometryMesh ?? rig.Mesh);
                _owned.Add(_points);
                _points.subMeshCount = 1;
                _points.SetIndices(Enumerable.Range(0, _points.vertexCount).ToArray(), MeshTopology.Points, 0, false);
                _side = (int)Math.Ceiling(Math.Sqrt(_points.vertexCount));
                var go = new GameObject("GridProbe") { layer = Layer };
                go.transform.SetParent(rig.Root.transform, false);
                _renderer = go.AddComponent<SkinnedMeshRenderer>();
                _renderer.sharedMesh = _points; _renderer.bones = rig.Face.bones; _renderer.rootBone = rig.Face.rootBone;
                _renderer.updateWhenOffscreen = true;
                _renderer.forceMatrixRecalculationPerRender = true;
                _renderer.sharedMaterial = _material;
                _driver = go.AddComponent<KakudollGpuRenderer>();
                _driver.Configure(_renderer, rig.Head, true, KakudollGpuCompiler.HeadBindpose(rig.Face, rig.Head));
                var lutGo = new GameObject("GridLutProbe") { layer = Layer };
                lutGo.transform.SetParent(rig.Root.transform, false);
                _lutPoints = new Mesh { vertices = new Vector3[Math.Max(1, build.RowReferences2D.Count)], bounds = new Bounds(Vector3.zero, Vector3.one * 1000) };
                _lutPoints.SetIndices(Enumerable.Range(0, _lutPoints.vertexCount).ToArray(), MeshTopology.Points, 0, false);
                _owned.Add(_lutPoints);
                lutGo.AddComponent<MeshFilter>().sharedMesh = _lutPoints;
                _lutRenderer = lutGo.AddComponent<MeshRenderer>();
                _lutRenderer.sharedMaterial = _material;
                rig.Face.enabled = false;
            }

            // mode 0: world位置、3: world法線、4: world接線。
            internal Vector3d[] Read(Camera camera, int mode)
            {
                _renderer.enabled = true; _lutRenderer.enabled = false;
                _material.SetFloat("_ProbeMode", mode);
                _material.SetFloat("_ProbeSide", _side);
                _driver.Push();
                var target = Target(_side, _side);
                camera.targetTexture = target;
                camera.Render();
                var pixels = ReadPixels(target);
                camera.targetTexture = null;
                target.Release(); Object.DestroyImmediate(target);
                var values = new Vector3d[_points.vertexCount];
                var seen = 0;
                foreach (var p in pixels)
                {
                    if (p.a < 0.5f) continue;
                    var id = (int)Math.Round(p.a) - 1;
                    if (id < 0 || id >= values.Length) continue;
                    values[id] = new Vector3d { X = p.r, Y = p.g, Z = p.b };
                    seen++;
                }
                Assert.That(seen, Is.EqualTo(values.Length), "INCONCLUSIVE: 読み戻せない頂点があります");
                return values;
            }

            // mode 1: LUT（bilinear、従来のAPI）、5: LUT（最近傍、4成分）。
            internal Vector4[] ReadLut(Camera camera, int mode)
            {
                _renderer.enabled = false; _lutRenderer.enabled = true;
                var rows = _build.RowReferences2D.Count;
                _material.SetFloat("_ProbeMode", mode);
                _material.SetFloat("_ProbeSide", rows);
                var block = new MaterialPropertyBlock();
                KakudollGpuRenderer.WriteHeadMatrix(block, _rig.Head.localToWorldMatrix);
                block.SetFloat("_KdEnabled", 1);
                _lutRenderer.SetPropertyBlock(block);
                var target = Target(rows, rows);
                camera.targetTexture = target;
                camera.Render();
                var pixels = ReadPixels(target);
                camera.targetTexture = null;
                target.Release(); Object.DestroyImmediate(target);
                var row0 = pixels.Take(rows).ToArray();
                var rowLast = pixels.Skip((rows - 1) * rows).Take(rows).ToArray();
                var chosen = row0.Any(p => p != Color.clear) ? row0 : rowLast;
                var result = chosen.Select(p => new Vector4(p.r, p.g, p.b, p.a)).ToArray();
                Assert.That(result.Any(v => v.x != -7), Is.True, "INCONCLUSIVE: LUTを読み戻せません");
                return result;
            }

            private static RenderTexture Target(int w, int h)
            {
                var t = new RenderTexture(w, h, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { filterMode = FilterMode.Point };
                t.Create();
                return t;
            }

            private static Color[] ReadPixels(RenderTexture target)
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
