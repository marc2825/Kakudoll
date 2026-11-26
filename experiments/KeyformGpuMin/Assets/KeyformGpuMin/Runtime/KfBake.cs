using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using VLat.Core.Evaluation;

namespace KeyformGpuMin
{
    public enum KfLayout { Dense, UvIndex, Reorder }
    public enum KfContent { S1, NoK, S2, Tbn }

    /// <summary>Build-time product: a GPU mesh (possibly reordered or with uv3 indices) and a delta texture.</summary>
    public sealed class KfBaked : IDisposable
    {
        public Mesh GpuMesh;          // mesh drawn by the GPU (== source mesh for Dense)
        public bool OwnsMesh;
        public int[] GpuToSource;     // GPU vertex index -> source vertex index
        public Texture2D Texture;
        public int TileWidth, Rows, Tiles, Compact;
        public long TextureBytesFormula;
        public TextureFormat Format;
        public KfLayout Layout;

        public void Apply(Material m, KfKeyform kf, Vector4[] frameRows, int method, int fetch, float constScale)
        {
            m.SetVector("_KdFrameRow0", frameRows[0]);
            m.SetVector("_KdFrameRow1", frameRows[1]);
            m.SetVector("_KdFrameRow2", frameRows[2]);
            var keys = new float[16];
            for (int i = 0; i < 16; ++i) keys[i] = i < kf.Yaws.Length ? (float)kf.Yaws[i] : 1e9f;
            m.SetVector("_KdKeys0", new Vector4(keys[0], keys[1], keys[2], keys[3]));
            m.SetVector("_KdKeys1", new Vector4(keys[4], keys[5], keys[6], keys[7]));
            m.SetVector("_KdKeys2", new Vector4(keys[8], keys[9], keys[10], keys[11]));
            m.SetVector("_KdKeys3", new Vector4(keys[12], keys[13], keys[14], keys[15]));
            m.SetVector("_KdSupport", new Vector4((float)kf.SupportStart, (float)kf.SupportEnd, kf.Yaws.Length, Compact));
            m.SetVector("_KdLayout", new Vector4(TileWidth, Rows, Texture.width, Texture.height));
            m.SetFloat("_KdMethod", method);
            m.SetFloat("_KdFetch", fetch);
            m.SetFloat("_KdIndexMode", Layout == KfLayout.Dense ? 0 : Layout == KfLayout.UvIndex ? 1 : 2);
            m.SetFloat("_KdConstScale", constScale);
            m.SetTexture("_KdDelta", Texture);
        }

        public void Dispose()
        {
            if (Texture != null) UnityEngine.Object.DestroyImmediate(Texture);
            if (OwnsMesh && GpuMesh != null) UnityEngine.Object.DestroyImmediate(GpuMesh);
        }
    }

    public static class KfBake
    {
        /// <summary>Rest calibration of the object frame to the canonical head frame (as in the S1 experiment).</summary>
        public static Vector4[] FrameRows(Matrix4x4 observedModelAtRest, Transform canonical)
        {
            Matrix4x4 k = canonical.worldToLocalMatrix * observedModelAtRest;
            return new[] { k.GetRow(0), k.GetRow(1), k.GetRow(2) };
        }

        /// <summary>Q = orthonormal part of L_M^-1 (B_head P_head) at the reference pose, and c = |det|^(1/3).</summary>
        public static DMat HeadQ(KfRig rig, Matrix4x4 observedModel, out double c)
        {
            DMat g = DMat.From(observedModel).AffineInverse() * DMat.From(rig.Head.localToWorldMatrix) * DMat.From(rig.Mesh.bindposes[0]);
            double det = g.Det3();
            c = Math.Pow(Math.Abs(det), 1.0 / 3.0);
            var q = DMat.Zero();
            for (int i = 0; i < 3; ++i) for (int j = 0; j < 3; ++j) q.M[i * 4 + j] = g.M[i * 4 + j] / c;
            q.M[15] = 1;
            return q;
        }

        /// <summary>Per-vertex, per-key texel content in source order.</summary>
        public static Vector4[][] Content(KfRig rig, KfKeyform kf, KfContent content, DMat q, DMat modelInverseRest)
        {
            Mesh mesh = rig.Mesh;
            Vector3[] n = mesh.normals; Vector4[] t = mesh.tangents;
            int keys = kf.Yaws.Length, count = n.Length;
            var result = new Vector4[keys][];
            KfReference restRef = null;
            if (content == KfContent.Tbn) { restRef = new KfReference(rig); restRef.Capture(); }
            for (int k = 0; k < keys; ++k)
            {
                result[k] = new Vector4[count];
                for (int i = 0; i < count; ++i)
                {
                    Float3 f = kf.KeyDeltas[k][i];
                    if (f.X == 0 && f.Y == 0 && f.Z == 0) continue;
                    var d = new D3(f.X, f.Y, f.Z);
                    D3 nn = D3.From(n[i]), tt = new D3(t[i].x, t[i].y, t[i].z);
                    switch (content)
                    {
                        case KfContent.S1: result[k][i] = V4((1.0 / nn.Length) * q.Vector(d)); break;
                        case KfContent.NoK: result[k][i] = V4((1.0 / nn.Length) * d); break;
                        case KfContent.S2:
                        {
                            D3 b = nn.Cross(tt);
                            Solve(tt, nn, b, d, out double alpha, out double gamma, out double beta);
                            result[k][i] = new Vector4((float)alpha, (float)gamma, (float)(beta * Math.Sqrt(b.Length)), 0);
                            break;
                        }
                        case KfContent.Tbn:
                        {
                            DMat g = modelInverseRest * restRef.Blend[i];
                            D3 nr = g.Vector(nn), tr = g.Vector(tt), dr = g.Vector(d);
                            D3 en = (1.0 / nr.Length) * nr;
                            D3 tp = tr - tr.Dot(en) * en;
                            D3 et = (1.0 / tp.Length) * tp;
                            D3 eb = en.Cross(et);
                            double s = 1.0 / nr.Length;
                            result[k][i] = new Vector4((float)(s * dr.Dot(et)), (float)(s * dr.Dot(en)), (float)(s * dr.Dot(eb)), 0);
                            break;
                        }
                    }
                }
            }
            return result;
        }

        private static Vector4 V4(D3 v) => new Vector4((float)v.X, (float)v.Y, (float)v.Z, 0);

        private static void Solve(D3 c0, D3 c1, D3 c2, D3 d, out double a, out double b, out double c)
        {
            // Cramer's rule for [c0 c1 c2] x = d
            double det = c0.Dot(c1.Cross(c2));
            a = d.Dot(c1.Cross(c2)) / det;
            b = c0.Dot(d.Cross(c2)) / det;
            c = c0.Dot(c1.Cross(d)) / det;
        }

        /// <summary>Pack per-key content into a texture with zero rows at both ends, in the chosen layout.</summary>
        public static KfBaked Pack(KfRig rig, KfKeyform kf, Vector4[][] content, KfLayout layout, TextureFormat format, int maxTileWidth = 4096)
        {
            Mesh src = rig.Mesh;
            int count = src.vertexCount, keys = kf.Yaws.Length;
            var baked = new KfBaked { Layout = layout, Format = format };
            var compactToSource = new List<int>();
            if (layout == KfLayout.Dense) for (int i = 0; i < count; ++i) compactToSource.Add(i);
            else for (int i = 0; i < count; ++i) if (kf.Affected[i]) compactToSource.Add(i);
            baked.Compact = compactToSource.Count;
            if (layout == KfLayout.Dense) { baked.GpuMesh = src; baked.GpuToSource = Identity(count); }
            else if (layout == KfLayout.UvIndex)
            {
                var m = UnityEngine.Object.Instantiate(src);
                m.name = src.name + "_UvIndex";
                var uv3 = new Vector4[count];
                for (int i = 0; i < count; ++i) uv3[i] = new Vector4(-1, 0, 0, 0);
                for (int c = 0; c < compactToSource.Count; ++c) uv3[compactToSource[c]] = new Vector4(c, 0, 0, 0);
                m.SetUVs(3, uv3);
                m.UploadMeshData(false);
                baked.GpuMesh = m; baked.OwnsMesh = true; baked.GpuToSource = Identity(count);
            }
            else
            {
                var order = new List<int>(compactToSource);
                for (int i = 0; i < count; ++i) if (!kf.Affected[i]) order.Add(i);
                baked.GpuMesh = Permute(src, order.ToArray()); baked.OwnsMesh = true; baked.GpuToSource = order.ToArray();
            }
            int compact = Math.Max(1, compactToSource.Count);
            baked.TileWidth = Math.Min(maxTileWidth, compact);
            baked.Tiles = (compact + baked.TileWidth - 1) / baked.TileWidth;
            baked.Rows = keys + 2;
            int w = baked.TileWidth, h = baked.Tiles * baked.Rows;
            int texelBytes = format == TextureFormat.RGBAFloat ? 16 : 8;
            baked.TextureBytesFormula = (long)w * h * texelBytes;
            var tex = new Texture2D(w, h, format, false, true) { name = "KfDelta", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, anisoLevel = 0 };
            if (format == TextureFormat.RGBAFloat)
            {
                var data = new float[w * h * 4];
                Fill(compactToSource, content, baked, (texel, v) => { data[texel * 4] = v.x; data[texel * 4 + 1] = v.y; data[texel * 4 + 2] = v.z; data[texel * 4 + 3] = v.w; });
                tex.SetPixelData(data, 0);
            }
            else
            {
                var data = new ushort[w * h * 4];
                Fill(compactToSource, content, baked, (texel, v) =>
                {
                    data[texel * 4] = Mathf.FloatToHalf(v.x); data[texel * 4 + 1] = Mathf.FloatToHalf(v.y);
                    data[texel * 4 + 2] = Mathf.FloatToHalf(v.z); data[texel * 4 + 3] = Mathf.FloatToHalf(v.w);
                });
                tex.SetPixelData(data, 0);
            }
            tex.Apply(false, true);
            baked.Texture = tex;
            return baked;
        }

        private static void Fill(List<int> compactToSource, Vector4[][] content, KfBaked b, Action<int, Vector4> write)
        {
            for (int c = 0; c < compactToSource.Count; ++c)
            {
                int tile = c / b.TileWidth, x = c - tile * b.TileWidth;
                for (int k = 0; k < content.Length; ++k)
                {
                    int row = tile * b.Rows + 1 + k;   // row 0 and row keys+1 of each tile stay zero
                    write(row * b.TileWidth + x, content[k][compactToSource[c]]);
                }
            }
        }

        private static int[] Identity(int n) { var a = new int[n]; for (int i = 0; i < n; ++i) a[i] = i; return a; }

        /// <summary>New mesh whose vertex i is source vertex order[i]; every attribute, weight and blendshape follows.</summary>
        public static Mesh Permute(Mesh src, int[] order)
        {
            int n = order.Length;
            var inv = new int[n];
            for (int i = 0; i < n; ++i) inv[order[i]] = i;
            var m = new Mesh { name = src.name + "_Reordered", indexFormat = src.indexFormat };
            Vector3[] v = src.vertices, nn = src.normals; Vector4[] t = src.tangents; Vector2[] uv = src.uv; BoneWeight[] bw = src.boneWeights;
            var v2 = new Vector3[n]; var n2 = new Vector3[n]; var t2 = new Vector4[n]; var uv2 = new Vector2[n]; var bw2 = new BoneWeight[n];
            for (int i = 0; i < n; ++i) { int s = order[i]; v2[i] = v[s]; n2[i] = nn[s]; t2[i] = t[s]; uv2[i] = uv[s]; bw2[i] = bw[s]; }
            m.vertices = v2; m.normals = n2; m.tangents = t2; m.uv = uv2;
            m.subMeshCount = src.subMeshCount;
            for (int s = 0; s < src.subMeshCount; ++s)
            {
                int[] idx = src.GetIndices(s);
                for (int i = 0; i < idx.Length; ++i) idx[i] = inv[idx[i]];
                m.SetIndices(idx, src.GetTopology(s), s);
            }
            m.boneWeights = bw2;
            m.bindposes = src.bindposes;
            var dp = new Vector3[n]; var dn = new Vector3[n]; var dt = new Vector3[n];
            for (int shape = 0; shape < src.blendShapeCount; ++shape)
                for (int f = 0; f < src.GetBlendShapeFrameCount(shape); ++f)
                {
                    src.GetBlendShapeFrameVertices(shape, f, dp, dn, dt);
                    var p2 = new Vector3[n]; var q2 = new Vector3[n]; var r2 = new Vector3[n];
                    for (int i = 0; i < n; ++i) { p2[i] = dp[order[i]]; q2[i] = dn[order[i]]; r2[i] = dt[order[i]]; }
                    m.AddBlendShapeFrame(src.GetBlendShapeName(shape), src.GetBlendShapeFrameWeight(shape, f), p2, q2, r2);
                }
            m.RecalculateBounds();
            m.UploadMeshData(false);
            return m;
        }

        /// <summary>
        /// S3 interval variants in one mesh: variant v (0..keys) holds position p + d_lo and tangent d_hi - d_lo,
        /// uv3.y = v. Blendshape tangent deltas are removed unless keepTangentMorph (negative control).
        /// </summary>
        public static Mesh S3Variants(KfRig rig, KfKeyform kf, bool keepTangentMorph, Vector3[] extraTangentMorph)
        {
            Mesh src = rig.Mesh;
            int n = src.vertexCount, keys = kf.Yaws.Length, variants = keys + 1, total = n * variants;
            Vector3[] p = src.vertices, nn = src.normals; Vector2[] uv = src.uv; BoneWeight[] bw = src.boneWeights; Vector4[] t = src.tangents;
            var v2 = new Vector3[total]; var n2 = new Vector3[total]; var t2 = new Vector4[total]; var uv2 = new Vector2[total];
            var uv3 = new Vector4[total]; var bw2 = new BoneWeight[total];
            for (int v = 0; v < variants; ++v)
                for (int i = 0; i < n; ++i)
                {
                    int j = v * n + i;
                    Float3 lo = v == 0 ? new Float3(0, 0, 0) : kf.KeyDeltas[v - 1][i];
                    Float3 hi = v == keys ? new Float3(0, 0, 0) : kf.KeyDeltas[v][i];
                    v2[j] = p[i] + new Vector3((float)lo.X, (float)lo.Y, (float)lo.Z);
                    t2[j] = new Vector4((float)(hi.X - lo.X), (float)(hi.Y - lo.Y), (float)(hi.Z - lo.Z), t[i].w);
                    n2[j] = nn[i]; uv2[j] = uv[i]; bw2[j] = bw[i]; uv3[j] = new Vector4(0, v, 0, 0);
                }
            var m = new Mesh { name = src.name + "_S3", indexFormat = IndexFormat.UInt32 };
            m.vertices = v2; m.normals = n2; m.tangents = t2; m.uv = uv2; m.SetUVs(3, uv3);
            int[] tri = src.triangles;
            var tri2 = new int[tri.Length * variants];
            for (int v = 0; v < variants; ++v) for (int i = 0; i < tri.Length; ++i) tri2[v * tri.Length + i] = tri[i] + v * n;
            m.triangles = tri2;
            m.boneWeights = bw2;
            m.bindposes = src.bindposes;
            var dp = new Vector3[n]; var dn = new Vector3[n]; var dt = new Vector3[n];
            for (int shape = 0; shape < src.blendShapeCount; ++shape)
            {
                src.GetBlendShapeFrameVertices(shape, 0, dp, dn, dt);
                var p3 = new Vector3[total]; var q3 = new Vector3[total]; var r3 = new Vector3[total];
                for (int v = 0; v < variants; ++v)
                    for (int i = 0; i < n; ++i)
                    {
                        p3[v * n + i] = dp[i]; q3[v * n + i] = dn[i];
                        r3[v * n + i] = keepTangentMorph ? dt[i] + (extraTangentMorph != null ? extraTangentMorph[i] : Vector3.zero) : Vector3.zero;
                    }
                m.AddBlendShapeFrame(src.GetBlendShapeName(shape), src.GetBlendShapeFrameWeight(shape, 0), p3, q3, r3);
            }
            m.RecalculateBounds();
            m.UploadMeshData(false);
            return m;
        }

        /// <summary>Clone with point topology (one point per vertex) for the vertex-id readback.</summary>
        public static Mesh PointClone(Mesh src)
        {
            Mesh m = UnityEngine.Object.Instantiate(src);
            m.name = src.name + "_Points";
            var idx = new int[m.vertexCount];
            for (int i = 0; i < idx.Length; ++i) idx[i] = i;
            m.indexFormat = idx.Length > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            m.subMeshCount = 1;
            m.SetIndices(idx, MeshTopology.Points, 0, false);
            m.UploadMeshData(false);
            return m;
        }
    }
}
