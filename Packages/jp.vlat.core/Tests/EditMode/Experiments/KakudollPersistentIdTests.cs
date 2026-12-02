using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using VLat.Editor.Authoring;
using Object = UnityEngine.Object;
using static VLat.Tests.Edit.KakudollGpuRobustnessTests;

namespace VLat.Tests.Edit
{
    /// <summary>
    /// 永続ID（W10）の試験。NDMFを使わずに、Avatar OptimizerのMerge Skinned Mesh・Remove Mesh と同じ種類の変更（Meshの空間の変更、
    /// 他のMeshの結合、頂点の削除・並べ替え・複製、slotの並べ替え）を模擬し、最終のMeshに焼いた結果が CPU 参照に一致することを確かめます。
    /// 負対照: 変更の前に焼いた結果（以前のTransformingで焼く順）を同じように変更すると、不一致が検出されることを確かめます。
    /// </summary>
    [Category("Experiment")]
    public sealed class KakudollPersistentIdTests
    {
        // 判定基準（測定の前に決めた値）
        internal const double MatchThreshold = 1e-4;            // 監査の受け入れ基準: 残った頂点で CPU 参照と 0.1 mm
        internal const double ForeignThreshold = 1e-6;          // 結合された他のMeshの頂点は動かない（float の丸めだけ）
        internal const double ResidualThreshold = 1e-5;         // 対応の残差（元の位置を L で運んだ位置と最終の位置）
        internal const double NegativeControlMinimum = 1e-3;    // 負対照: 1 mm 以上ずれる（基準の10倍）
        private const int Player = 3;

        private readonly List<Object> _owned = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _owned) if (o != null) Object.DestroyImmediate(o);
            _owned.Clear();
        }

        /// <summary>結合・削除・並べ替え・複製・Meshの空間の変更の後でも、最終のMeshに焼いた形状が CPU 参照に一致し、IDが100%解決する。</summary>
        [Test]
        public void SimulatedOptimizer_FinalMeshMatchesCpuReference()
        {
            var spec = RigSpec.Fixed();
            spec.Tracks = true;
            using var rig = new Rig(spec);
            var state = Prepare(rig);
            var simulation = Simulate(rig, state.Mesh, Carry(), 11);
            rig.Face.sharedMesh = simulation.Mesh;
            var foreignMaterial = Own(new Material(Shader.Find("Unlit/Color")) { name = "OtherMeshMat" });
            rig.Face.sharedMaterials = new[] { foreignMaterial, rig.Materials[1], rig.Materials[0] };

            var placement = KakudollPersistentIds.Place(rig.Root, new Dictionary<int, KakudollPersistentIds.Binding> { { 0, state } }, Player, 0);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers,
                new KakudollGpuCompileOptions { ReleaseTextureCpuCopy = false }, null, placement);
            var report = build.Report;
            var map = simulation.OriginalOf;
            var n = map.Length;
            var expectedEligible = Enumerable.Range(0, rig.Mesh.vertexCount).Select(o => rig.HasDelta[o] && (rig.HeadRigid[o] || rig.FrameUsable[o])).ToArray();
            Debug.Log($"[KakudollPersistentId] tagged {report.idTaggedVertices} resolved {report.idResolvedVertices} foreign {report.foreignVertices} " +
                      $"removed {report.removedKeyformVertices} duplicated {report.duplicatedKeyformVertices} residual {report.placementResidual:E3} channel {report.indexChannel}");
            Assert.That(report.placement, Is.EqualTo("persistent-id"));
            Assert.That(report.unsupported, Is.Empty, string.Join("\n", report.unsupported));
            Assert.That(report.idTaggedVertices, Is.EqualTo(map.Count(o => o >= 0)), "IDの付いた頂点の数");
            Assert.That(report.idResolvedVertices, Is.EqualTo(report.idTaggedVertices), "IDの解決率 100%");
            Assert.That(report.foreignVertices, Is.EqualTo(map.Count(o => o < 0)));
            Assert.That(report.removedKeyformVertices, Is.EqualTo(simulation.Removed.Count(o => rig.HasDelta[o])), "消えた頂点（差分あり）");
            Assert.That(report.duplicatedKeyformVertices, Is.EqualTo(simulation.Duplicated.Distinct().Count(o => rig.HasDelta[o])), "複製された頂点（差分あり）");
            Assert.That(report.removedKeyformVertices, Is.GreaterThan(0), "試験体が削除を含む");
            Assert.That(report.duplicatedKeyformVertices, Is.GreaterThan(0), "試験体が複製を含む");
            Assert.That(report.placementResidual, Is.LessThanOrEqualTo(ResidualThreshold), "対応の残差");
            Assert.That(report.indexChannel, Is.EqualTo("uv" + state.Channel), "IDのチャンネルをcompact indexで上書きする");

            // 頂点番号: 最終の頂点は、元の頂点が対象なら番号を持ち、他のMeshの頂点は持たない。
            var eligible = Eligible(build, n);
            var mismatch = Enumerable.Range(0, n).Count(f => eligible[f] != (map[f] >= 0 && expectedEligible[map[f]]));
            Assert.That(mismatch, Is.Zero, "対象の頂点の対応");

            // slot: 文書のslot 0（前面、外観のトラックあり）は最終のslot 2、slot 1は最終のslot 1。他のMeshのslot 0は元のMaterialのまま。
            var materials = build.Materials[rig.Face];
            Assert.That(materials[0], Is.SameAs(foreignMaterial), "他のMeshのslotは変えない");
            Assert.That(materials[2].GetVector("_KdRowsA").z, Is.GreaterThanOrEqualTo(0), "slot 0 の色の行が最終のslot 2 に付く");
            Assert.That(materials[1].GetVector("_KdRowsA").z, Is.LessThan(0), "slot 1 には色の行がない");
            Assert.That(materials[1].shader.name, Is.EqualTo(KakudollGpuCompiler.ShaderName));

            using var probe = new IndexProbe(rig.Face, rig.Head, build.GeometryMesh, materials[2]);
            probe.Geometry = false;
            var rest = probe.Read(rig.CameraAtHeadLocal(0, 0, 0.8), 0);
            probe.Geometry = true;
            double worst = 0, foreignWorst = 0;
            var nan = 0;
            foreach (var (yaw0, pitch0) in new[] { (35.0, 10.0), (-70.0, -15.0), (150.0, 30.0) })
            {
                var camera = rig.CameraAtHeadLocal(yaw0, pitch0, 0.8);
                rig.HeadAngles(camera, out var yaw, out var pitch);
                var reference = rig.Reference(yaw, pitch, expectedEligible);
                var gpu = probe.Read(camera, 0);
                for (var f = 0; f < n; f++)
                {
                    var e = map[f] >= 0 ? (gpu[f] - reference[map[f]]).Magnitude : (gpu[f] - rest[f]).Magnitude;
                    if (double.IsNaN(e)) { nan++; continue; }
                    if (map[f] >= 0) worst = Math.Max(worst, e);
                    else foreignWorst = Math.Max(foreignWorst, e);
                }
            }
            Debug.Log($"[KakudollPersistentId] final vs CPU reference {worst * 1000:F5} mm, foreign {foreignWorst:E3} m");
            Assert.That(nan, Is.Zero, "NaN");
            Assert.That(worst, Is.LessThanOrEqualTo(MatchThreshold), "残った頂点で CPU 参照と 0.1 mm");
            Assert.That(foreignWorst, Is.LessThanOrEqualTo(ForeignThreshold), "他のMeshの頂点は動かない");

            // 残ったIDを消す: 形状のMeshはcompact indexで上書き済みで、印は残らない。
            KakudollPersistentIds.Clear(rig.Root, new Dictionary<int, KakudollPersistentIds.Binding> { { 0, state } }, Player);
            var ids = new List<Vector4>();
            build.GeometryMesh.GetUVs(state.Channel, ids);
            Assert.That(ids.Count(v => v.z == KakudollPersistentIds.Tag), Is.Zero, "最終のMeshにIDの印が残らない");
        }

        /// <summary>負対照: 変更の前に焼いた結果（以前の順: Transformingで焼き、その後で最適化）を同じように変更すると、不一致が検出される。</summary>
        [Test]
        public void NegativeControl_BakeBeforeOptimizer_IsDetected()
        {
            using var rig = new Rig(RigSpec.Fixed());
            using var early = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers, new KakudollGpuCompileOptions { ReleaseTextureCpuCopy = false });
            var expectedEligible = Enumerable.Range(0, rig.Mesh.vertexCount).Select(o => rig.HasDelta[o] && (rig.HeadRigid[o] || rig.FrameUsable[o])).ToArray();
            // 焼いた後のMesh（頂点番号のUVを持つ）に、同じ最適化を掛ける（番号のUVは頂点と一緒に運ばれる）。
            var simulation = Simulate(rig, early.GeometryMesh, Carry(), 11);
            rig.Face.sharedMesh = simulation.Mesh;
            using var probe = new IndexProbe(rig.Face, rig.Head, simulation.Mesh, early.Materials[rig.Face][0]);
            var camera = rig.CameraAtHeadLocal(35, 10, 0.8);
            rig.HeadAngles(camera, out var yaw, out var pitch);
            var reference = rig.Reference(yaw, pitch, expectedEligible);
            var gpu = probe.Read(camera, 0);
            double worst = 0;
            for (var f = 0; f < gpu.Length; f++)
            {
                var o = simulation.OriginalOf[f];
                if (o < 0 || !expectedEligible[o]) continue;
                var e = (gpu[f] - reference[o]).Magnitude;
                if (!double.IsNaN(e)) worst = Math.Max(worst, e);
                else worst = double.PositiveInfinity;
            }
            Debug.Log($"[KakudollPersistentId] negative control (bake before optimizer) {worst * 1000:F3} mm");
            Assert.That(worst, Is.GreaterThan(NegativeControlMinimum), "変更の前に焼いた結果は一致しない（検出できる）");
        }

        /// <summary>空いているUVがないMeshはIDを書かず、Rendererが同じMeshのままなら元のslotに焼く（以前と同じ結果）。</summary>
        [Test]
        public void NoFreeChannel_FallsBackToOriginalRenderer()
        {
            var spec = RigSpec.Fixed();
            spec.OccupiedUvChannels = 4;
            using var rig = new Rig(spec);
            var state = Prepare(rig);
            Assert.That(state.Channel, Is.EqualTo(-1), "UV4〜UV7がすべて使われている");
            Assert.That(rig.Face.sharedMesh, Is.SameAs(rig.Mesh), "IDを書けないときはMeshを置き換えない");
            var placement = KakudollPersistentIds.Place(rig.Root, new Dictionary<int, KakudollPersistentIds.Binding> { { 0, state } }, Player, 0);
            Assert.That(placement.GeometryRenderer, Is.SameAs(rig.Face));
            Assert.That(placement.GeometryOriginal, Is.Null, "同じ番号（元のMeshのまま）");
            Assert.That(placement.Slots[(0, 1)][0], Is.EqualTo(((Renderer)rig.Face, 1)));
        }

        /// <summary>
        /// 参照Shaderが読むMaterialの値（_Kdのuniform）は、すべてShaderのPropertiesにある（ないとNDMFがMaterialをアセットとして保存したときに失われる。
        /// W10 で、_KdKeys0〜3 が失われて形状が効かないことを NDMF の試験で発見した）。
        /// </summary>
        [Test]
        public void ToonShaderUniforms_AreDeclaredProperties()
        {
            var shader = Shader.Find(KakudollGpuCompiler.ShaderName);
            Assert.That(shader, Is.Not.Null);
            var missing = IncludeUniforms().Where(name => shader.FindPropertyIndex(name) < 0).ToArray();
            Assert.That(missing, Is.Empty, "Propertiesにないuniform: " + string.Join(", ", missing));
        }

        // KakudollViewDependent.cginc のファイルの先頭の段（関数の外）で宣言された _Kd のuniform。
        internal static IReadOnlyList<string> IncludeUniforms()
        {
            var text = System.IO.File.ReadAllText(System.IO.Path.GetFullPath("Packages/jp.vlat.core/Runtime/Shaders/KakudollViewDependent.cginc"));
            var names = new List<string>();
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text,
                         @"^(?:Texture2D<float4>|float4|float)\s+([^;(]+);", System.Text.RegularExpressions.RegexOptions.Multiline))
                names.AddRange(m.Groups[1].Value.Split(',').Select(s => s.Trim()).Where(s => s.StartsWith("_Kd", StringComparison.Ordinal)));
            Assert.That(names, Has.Member("_KdKeys0").And.Member("_KdDelta"), "uniformの読み取り");
            return names;
        }

        // ビルドの最初（Resolving）と同じ: IDを書いた複製をRendererに割り当て、状態を残す。
        private KakudollPersistentIds.Binding Prepare(Rig rig)
        {
            var state = new KakudollPersistentIds.Binding { Index = 0, Renderer = rig.Face, Mesh = rig.Mesh };
            KakudollPersistentIds.IndexSlots(rig.Mesh, state);
            state.Positions = rig.Mesh.vertices;
            state.HeadBindpose = KakudollGpuCompiler.HeadBindpose(rig.Face, rig.Head);
            var copy = KakudollPersistentIds.Write(rig.Mesh, 0, Player, out state.Channel);
            if (copy == null) return state;
            Own(copy);
            rig.Face.sharedMesh = copy;
            state.Mesh = copy;
            return state;
        }

        // Meshの空間の変更（回転30°・平行移動・一様スケール1.5）。結合先のRendererの空間が元と違う場合の模擬。
        private static Matrix4x4 Carry() => Matrix4x4.TRS(new Vector3(0.05f, -0.3f, 0.02f), Quaternion.Euler(10, 30, -20), Vector3.one * 1.5f);

        internal sealed class Simulation
        {
            internal Mesh Mesh;
            internal int[] OriginalOf;           // 最終の頂点 → 元の頂点（−1: 他のMeshの頂点）
            internal List<int> Removed = new List<int>();
            internal List<int> Duplicated = new List<int>();
        }

        // Avatar OptimizerのMerge Skinned Mesh・Remove Mesh と同じ種類の変更の模擬:
        // Meshの空間を T で変える（bindposeは B·T⁻¹ なので world の位置は同じ）、他のMesh（UV4〜7を持たない箱、8頂点）を先頭に結合、
        // 元の頂点の約10%を消す（それを使う三角形も消す）、残りを並べ替える、約5%を複製する、slotの順を [箱, 元のslot 1, 元のslot 0] にする。
        internal Simulation Simulate(Rig rig, Mesh source, Matrix4x4 t, int seed)
        {
            var random = new System.Random(seed);
            var n = source.vertexCount;
            var result = new Simulation();
            var removed = new bool[n];
            for (var i = 0; i < n; i++)
            {
                removed[i] = random.NextDouble() < 0.1;
                if (removed[i]) result.Removed.Add(i);
            }
            var kept = Enumerable.Range(0, n).Where(i => !removed[i]).OrderBy(_ => random.Next()).ToList();
            var duplicates = kept.Where(_ => random.NextDouble() < 0.05).ToList();
            result.Duplicated.AddRange(duplicates);
            const int box = 8;
            var order = Enumerable.Repeat(-1, box).Concat(kept).Concat(duplicates).ToArray();
            result.OriginalOf = order;
            var newIndex = Enumerable.Repeat(-1, n).ToArray();
            for (var p = box; p < box + kept.Count; p++) newIndex[order[p]] = p;
            var duplicateIndex = new Dictionary<int, int>();
            for (var p = box + kept.Count; p < order.Length; p++) duplicateIndex[order[p]] = p;

            var vertices = source.vertices; var normals = source.normals; var tangents = source.tangents; var weights = source.boneWeights;
            var uv0 = new List<Vector2>(); source.GetUVs(0, uv0);
            var hips = rig.Face.transform.InverseTransformPoint(rig.Hips.position);
            var m = Own(new Mesh { name = source.name, indexFormat = IndexFormat.UInt32 });
            var finalVertices = new Vector3[order.Length]; var finalNormals = new Vector3[order.Length]; var finalTangents = new Vector4[order.Length];
            var finalUv0 = new Vector2[order.Length]; var finalWeights = new BoneWeight[order.Length];
            for (var f = 0; f < order.Length; f++)
            {
                var o = order[f];
                if (o < 0)
                {
                    var corner = new Vector3((f & 1) == 0 ? -0.05f : 0.05f, (f & 2) == 0 ? -0.05f : 0.05f, (f & 4) == 0 ? -0.05f : 0.05f);
                    finalVertices[f] = t.MultiplyPoint3x4(hips + corner);
                    finalNormals[f] = t.MultiplyVector(corner).normalized;
                    finalTangents[f] = new Vector4(1, 0, 0, 1);
                    finalWeights[f] = new BoneWeight { boneIndex0 = 0, weight0 = 1 };
                    continue;
                }
                finalVertices[f] = t.MultiplyPoint3x4(vertices[o]);
                finalNormals[f] = t.MultiplyVector(normals[o]).normalized * normals[o].magnitude;
                var tangent = (Vector3)tangents[o];
                var turned = t.MultiplyVector(tangent).normalized * tangent.magnitude;
                finalTangents[f] = new Vector4(turned.x, turned.y, turned.z, tangents[o].w);
                finalUv0[f] = uv0[o];
                finalWeights[f] = weights[o];
            }
            m.vertices = finalVertices; m.normals = finalNormals; m.tangents = finalTangents; m.uv = finalUv0; m.boneWeights = finalWeights;
            for (var c = 4; c <= 7; c++)
            {
                if (!source.HasVertexAttribute((VertexAttribute)((int)VertexAttribute.TexCoord0 + c))) continue;
                var values = new List<Vector4>(); source.GetUVs(c, values);
                m.SetUVs(c, order.Select(o => o < 0 ? Vector4.zero : values[o]).ToArray());
            }
            m.bindposes = source.bindposes.Select(b => b * t.inverse).ToArray();
            m.subMeshCount = 3;
            m.SetTriangles(new[] { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 }, 0);
            var used = new HashSet<int>();
            List<int> Remap(int[] indices)
            {
                var list = new List<int>();
                for (var i = 0; i + 2 < indices.Length; i += 3)
                {
                    if (removed[indices[i]] || removed[indices[i + 1]] || removed[indices[i + 2]]) continue;
                    for (var k = 0; k < 3; k++)
                    {
                        var o = indices[i + k];
                        // 複製された頂点は、それを使う最初の三角形で複製の方を使う（同じ元の頂点が2つの最終の頂点になる）。
                        list.Add(duplicateIndex.TryGetValue(o, out var d) && used.Add(o) ? d : newIndex[o]);
                    }
                }
                return list;
            }
            m.SetTriangles(Remap(source.GetTriangles(1)), 1);
            m.SetTriangles(Remap(source.GetTriangles(0)), 2);
            m.RecalculateBounds();
            result.Mesh = m;
            return result;
        }

        private T Own<T>(T o) where T : Object
        {
            _owned.Add(o);
            return o;
        }
    }
}
