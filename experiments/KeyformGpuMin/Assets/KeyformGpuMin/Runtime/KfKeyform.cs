using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using UnityEngine;
using VLat.Core.Evaluation;
using VLat.Core.Model;
using VLat.Core.Serialization;

namespace KeyformGpuMin
{
    /// <summary>A Keyform group created through VLat.Core (Builder -> Save -> Load -> KeyformReferenceEvaluator).</summary>
    public sealed class KfKeyform
    {
        public readonly double[] Yaws;
        public readonly double SupportStart, SupportEnd;
        public readonly Float3[][] KeyDeltas;      // bind-mesh-local, source vertex order (what was authored)
        public readonly bool[] Affected;           // any key non-zero
        public readonly int AffectedCount;
        public readonly KeyformReferenceEvaluator Evaluator;
        public readonly string JsonPath;
        public readonly long BinBytes;
        private readonly Float3[] scratch;

        public KfKeyform(Mesh mesh, double[] yaws, double start, double end, Float3[][] deltas, string folder, string name)
        {
            Yaws = yaws; SupportStart = start; SupportEnd = end; KeyDeltas = deltas;
            int n = mesh.vertexCount;
            Affected = new bool[n];
            foreach (Float3[] d in deltas)
                for (int i = 0; i < n; ++i)
                    if ((float)d[i].X != 0 || (float)d[i].Y != 0 || (float)d[i].Z != 0) Affected[i] = true;
            foreach (bool a in Affected) if (a) ++AffectedCount;
            var binding = new MeshBinding("Face", mesh.name, n, "xxh64:" + Hex(Sha(PositionBytes(mesh))).Substring(0, 16),
                new[] { new VlatMaterialSlot(0, "KfSource", "Unlit/Color") });
            VlatLoadResult built = KeyformDocumentBuilder.Create(binding, TopologyHash(mesh), yaws, deltas, start, end, name + ".vlat.bin");
            ThrowOnError(built.Diagnostics, "build");
            Directory.CreateDirectory(folder);
            JsonPath = Path.Combine(folder, name + ".vlat.json");
            VlatSaveResult saved = VlatSerializer.Save(JsonPath, built.Document, built.Buffers);
            if (!saved.Success) ThrowOnError(saved.Diagnostics, "save");
            VlatLoadResult loaded = VlatSerializer.Load(JsonPath);
            ThrowOnError(loaded.Diagnostics, "load");
            BinBytes = new FileInfo(Path.Combine(folder, name + ".vlat.bin")).Length;
            Evaluator = new KeyformReferenceEvaluator(loaded.Document, loaded.Buffers);
            scratch = new Float3[n];
        }

        /// <summary>Performance-only group that does not go through VLat.Core (used where Core's 16 MiB bin limit is exceeded).</summary>
        public KfKeyform(int vertexCount, double[] yaws, double start, double end, Float3[][] deltas)
        {
            Yaws = yaws; SupportStart = start; SupportEnd = end; KeyDeltas = deltas;
            Affected = new bool[vertexCount];
            foreach (Float3[] d in deltas)
                for (int i = 0; i < vertexCount; ++i)
                    if ((float)d[i].X != 0 || (float)d[i].Y != 0 || (float)d[i].Z != 0) Affected[i] = true;
            foreach (bool a in Affected) if (a) ++AffectedCount;
            Evaluator = null; JsonPath = null; BinBytes = 0;
            scratch = null;
        }

        /// <summary>Reference delta (bind-mesh-local, double) for a head-local yaw.</summary>
        public Float3[] Evaluate(double yaw)
        {
            Evaluator.Evaluate(yaw, scratch);
            return scratch;
        }

        private static void ThrowOnError(IReadOnlyList<VLat.Core.Validation.VlatDiagnostic> diagnostics, string stage)
        {
            foreach (var d in diagnostics)
                if (d.Severity == VLat.Core.Validation.VlatDiagnosticSeverity.Error)
                    throw new InvalidOperationException("Keyform " + stage + " failed: " + d.Message);
        }

        /// <summary>Topology hash as specified in KEYFORM_V0_2.md section 3.</summary>
        public static string TopologyHash(Mesh mesh)
        {
            var bytes = new List<byte>();
            void Add(int v) { bytes.AddRange(BitConverter.GetBytes(v)); }
            Add(mesh.vertexCount); Add(mesh.subMeshCount);
            for (int s = 0; s < mesh.subMeshCount; ++s)
            {
                int[] idx = mesh.GetIndices(s, true);
                Add((int)mesh.GetTopology(s)); Add(idx.Length);
                foreach (int i in idx) Add(i);
            }
            return "sha256:" + Hex(Sha(bytes.ToArray()));
        }

        private static byte[] PositionBytes(Mesh mesh)
        {
            Vector3[] v = mesh.vertices;
            var b = new byte[v.Length * 12];
            for (int i = 0; i < v.Length; ++i)
            {
                Buffer.BlockCopy(BitConverter.GetBytes(v[i].x), 0, b, i * 12, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(v[i].y), 0, b, i * 12 + 4, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(v[i].z), 0, b, i * 12 + 8, 4);
            }
            return b;
        }

        public static byte[] Sha(byte[] data) { using (var s = SHA256.Create()) return s.ComputeHash(data); }

        public static string Hex(byte[] b)
        {
            var c = new char[b.Length * 2];
            const string h = "0123456789abcdef";
            for (int i = 0; i < b.Length; ++i) { c[2 * i] = h[b[i] >> 4]; c[2 * i + 1] = h[b[i] & 15]; }
            return new string(c);
        }

        // ------------------------------------------------------------------------------- delta authoring

        /// <summary>
        /// Deterministic deltas for `keys` keys on the vertices selected by `select` (source order).
        /// style "smooth": adjacent keys differ by at most about `amplitude`; "alternating": sign flips between keys
        /// (adjacent difference about 2 * amplitude). Amplitude is in world metres at bind, converted to mesh-local.
        /// </summary>
        public static Float3[][] MakeDeltas(KfRig rig, int keys, bool[] select, float amplitude, string style, int seed)
        {
            Mesh mesh = rig.Mesh;
            Vector3[] p = mesh.vertices;
            var rnd = new System.Random(seed);
            var dirs = new Vector3[keys];
            for (int k = 0; k < keys; ++k)
                dirs[k] = new Vector3((float)(rnd.NextDouble() * 2 - 1), (float)(rnd.NextDouble() * 2 - 1), (float)(rnd.NextDouble() * 2 - 1)).normalized;
            var result = new Float3[keys][];
            Transform face = rig.Face;
            for (int k = 0; k < keys; ++k)
            {
                result[k] = new Float3[p.Length];
                for (int i = 0; i < p.Length; ++i)
                {
                    if (!select[i]) continue;
                    Vector3 w = face.TransformPoint(p[i]) - rig.Root.transform.TransformPoint(KfRig.HeadPivot);
                    float f = 0.55f + 0.45f * Mathf.Sin(37f * w.x + 23f * w.y + k * 1.3f);
                    Vector3 d;
                    if (style == "alternating") d = ((k & 1) == 0 ? 1f : -1f) * amplitude * f * dirs[0];
                    else d = amplitude * f * Vector3.Slerp(dirs[0], dirs[k], 0.35f).normalized;
                    Vector3 local = face.InverseTransformVector(d);
                    result[k][i] = new Float3(local.x, local.y, local.z);
                }
            }
            return result;
        }
    }
}
