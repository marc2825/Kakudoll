using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace VLat.Editor.Authoring
{
    /// <summary>
    /// 永続ID。NDMFのビルドの最初（Resolving）に、文書が照合したMesh（完全一致のハッシュ）の複製の空いているUVチャンネル（UV4〜UV7）へ
    /// 頂点ごとに (元の頂点の番号, meshBindingの番号 + 1, 印, Playerの番号) を書きます。最後（Optimizing、Avatar Optimizerの後）に
    /// 最終のMeshからこの値を読み、元 → 最終の対応（<see cref="KakudollGpuPlacement"/>）を作ります。
    /// Modular Avatar・Avatar Optimizerが頂点を結合・削除・並べ替えしても、UVの値は頂点と一緒に運ばれるため、対応を失いません。
    /// </summary>
    internal static class KakudollPersistentIds
    {
        /// <summary>IDの印（zの値）。IDのない頂点（他のMeshから結合された頂点）は0になるので区別できる。floatで正確に表せる値。</summary>
        internal const float Tag = 7919.5f;

        /// <summary>meshBindingひとつの、ビルドの最初の状態。</summary>
        internal sealed class Binding
        {
            internal int Index;
            internal Renderer Renderer;      // 最初のRenderer（IDを書けなかったときの対応に使う）
            internal Mesh Mesh;              // IDを書いた複製（書けなかったときは元のMesh）
            internal int Channel = -1;       // IDを書いたUVチャンネル（−1: 書けなかった）
            internal int SlotCount;
            internal int VertexCount;
            internal Dictionary<(int, int, int), int> TriangleSlots;  // 元の三角形（番号を昇順に並べた3つ）→ 元のslot
            internal int[] VertexSlots;      // 元の頂点 → それを含む最初のslot（三角形で引けないときの予備）
            internal Vector3[] Positions;    // 元の頂点の位置（形状のmeshBindingだけ。対応の残差の診断）
            internal Matrix4x4 HeadBindpose = Matrix4x4.identity;  // 元のMeshの頭部Boneのbindpose（形状のmeshBindingだけ）
        }

        /// <summary>Meshの空いているUVチャンネル（4〜7の最初）。なければ−1。</summary>
        internal static int FreeChannel(Mesh mesh)
        {
            for (var c = 4; c <= 7; c++)
                if (!mesh.HasVertexAttribute(Attribute(c))) return c;
            return -1;
        }

        /// <summary>Meshを複製し、空いているUVチャンネルにIDを書きます。空きがなければnull（元のMeshは変えない）。</summary>
        /// <param name="source">元のMesh。</param>
        /// <param name="binding">文書のmeshBindingの番号。</param>
        /// <param name="player">アバターの中のPlayerの番号。</param>
        /// <param name="channel">書いたUVチャンネル（書けなければ−1）。</param>
        internal static Mesh Write(Mesh source, int binding, int player, out int channel)
        {
            channel = FreeChannel(source);
            if (channel < 0) return null;
            var mesh = Object.Instantiate(source);
            mesh.name = source.name;
            var ids = new Vector4[source.vertexCount];
            for (var i = 0; i < ids.Length; i++) ids[i] = new Vector4(i, binding + 1, Tag, player);
            mesh.SetUVs(channel, ids);
            return mesh;
        }

        /// <summary>元のMeshのslotの対応表（三角形 → slot、頂点 → 最初のslot）を作ります。</summary>
        internal static void IndexSlots(Mesh mesh, Binding binding)
        {
            binding.SlotCount = mesh.subMeshCount;
            binding.VertexCount = mesh.vertexCount;
            binding.TriangleSlots = new Dictionary<(int, int, int), int>();
            binding.VertexSlots = Enumerable.Repeat(-1, mesh.vertexCount).ToArray();
            for (var s = 0; s < mesh.subMeshCount; s++)
            {
                var indices = mesh.GetIndices(s);
                foreach (var v in indices)
                    if (v >= 0 && v < binding.VertexSlots.Length && binding.VertexSlots[v] < 0) binding.VertexSlots[v] = s;
                if (mesh.GetTopology(s) != MeshTopology.Triangles) continue;
                for (var t = 0; t + 2 < indices.Length; t += 3)
                {
                    var key = Sorted(indices[t], indices[t + 1], indices[t + 2]);
                    if (!binding.TriangleSlots.ContainsKey(key)) binding.TriangleSlots[key] = s;
                }
            }
        }

        /// <summary>最終のアバターから、ひとつのPlayerの対応を作ります。</summary>
        /// <param name="avatarRoot">最終のアバター（NDMFのOptimizingの時点）。</param>
        /// <param name="bindings">ビルドの最初の状態（meshBindingの番号 → 状態）。</param>
        /// <param name="player">Playerの番号。</param>
        /// <param name="geometryBinding">形状のmeshBindingの番号（なければ−1）。</param>
        internal static KakudollGpuPlacement Place(GameObject avatarRoot, IReadOnlyDictionary<int, Binding> bindings, int player, int geometryBinding)
        {
            var placement = new KakudollGpuPlacement();
            var channels = new HashSet<int>(bindings.Values.Where(b => b.Channel >= 0).Select(b => b.Channel));
            var geometryCounts = new Dictionary<Renderer, int>();
            var geometryMaps = new Dictionary<Renderer, int[]>();
            var exclusive = new Dictionary<Renderer, bool>();
            var found = new HashSet<int>();
            foreach (var renderer in avatarRoot.GetComponentsInChildren<Renderer>(true))
            {
                var mesh = MeshOf(renderer);
                if (mesh == null) continue;
                var n = mesh.vertexCount;
                var binding = new int[n];
                var original = new int[n];
                for (var i = 0; i < n; i++) binding[i] = original[i] = -1;
                var tagged = 0;
                // チャンネルごとに、この文書のID以外の値（他のMeshのUV、別のPlayerのID）があるか。あればcompact indexで上書きできない。
                var shared = new HashSet<int>();
                foreach (var c in channels)
                {
                    if (!mesh.HasVertexAttribute(Attribute(c))) continue;
                    var ids = new List<Vector4>();
                    mesh.GetUVs(c, ids);
                    if (ids.Count != n) continue;
                    for (var i = 0; i < n; i++)
                    {
                        var v = ids[i];
                        if (v.z != Tag || (int)v.w != player)
                        {
                            if (v != Vector4.zero) shared.Add(c);
                            continue;
                        }
                        var b = (int)v.y - 1;
                        if (!bindings.TryGetValue(b, out var state) || state.Channel != c) continue;
                        binding[i] = b;
                        original[i] = (int)v.x;
                        tagged++;
                    }
                }
                if (tagged == 0) continue;
                // 形状: この文書の形状のmeshBindingの頂点を持つRenderer。
                if (geometryBinding >= 0 && renderer is SkinnedMeshRenderer)
                {
                    var count = 0;
                    var map = new int[n];
                    for (var i = 0; i < n; i++)
                    {
                        map[i] = binding[i] == geometryBinding ? original[i] : -1;
                        if (map[i] >= 0) count++;
                    }
                    if (count > 0)
                    {
                        geometryCounts[renderer] = count;
                        geometryMaps[renderer] = map;
                        exclusive[renderer] = bindings.TryGetValue(geometryBinding, out var g) && g.Channel >= 0 && !shared.Contains(g.Channel);
                    }
                }
                // 外観: 最終のslotごとに、三角形が元のどのslotから来たかを数える。
                for (var s = 0; s < mesh.subMeshCount; s++)
                {
                    var votes = new Dictionary<(int, int), int>();
                    var foreign = 0;
                    var indices = mesh.GetIndices(s);
                    var step = mesh.GetTopology(s) == MeshTopology.Triangles ? 3 : 1;
                    for (var t = 0; t + step - 1 < indices.Length; t += step)
                    {
                        var a = indices[t];
                        var b = binding[a];
                        if (b < 0 || !bindings.TryGetValue(b, out var state)) { foreign++; continue; }
                        var slot = -1;
                        if (step == 3 && binding[indices[t + 1]] == b && binding[indices[t + 2]] == b &&
                            state.TriangleSlots.TryGetValue(Sorted(original[a], original[indices[t + 1]], original[indices[t + 2]]), out var ts)) slot = ts;
                        else if (original[a] >= 0 && original[a] < state.VertexSlots.Length) slot = state.VertexSlots[original[a]];
                        if (slot < 0) { foreign++; continue; }
                        votes.TryGetValue((b, slot), out var v);
                        votes[(b, slot)] = v + 1;
                    }
                    if (votes.Count == 0) continue;
                    foreach (var key in votes.Keys)
                    {
                        if (!placement.Slots.TryGetValue(key, out var list)) placement.Slots[key] = list = new List<(Renderer, int)>();
                        list.Add((renderer, s));
                        found.Add(key.Item1);
                    }
                    if (foreign > 0)
                        placement.Warnings.Add(renderer.name + " slot " + s + ": 他のMeshの面 " + foreign + " 個が、ビルドの最適化で文書のslotと同じslotにまとめられました。このslotの外観の変化はそれらの面にも効きます。");
                }
            }
            // IDを書けなかったmeshBinding: 最初のRendererが同じMeshのまま残っていれば、同じ番号のslotに焼く。
            foreach (var state in bindings.Values)
            {
                if (state.Channel >= 0) continue;
                if (state.Renderer != null && state.Renderer.transform.IsChildOf(avatarRoot.transform) &&
                    state.Mesh != null && MeshOf(state.Renderer) == state.Mesh)
                {
                    for (var s = 0; s < state.SlotCount; s++) placement.Slots[(state.Index, s)] = new List<(Renderer, int)> { (state.Renderer, s) };
                    found.Add(state.Index);
                    if (state.Index == geometryBinding && state.Renderer is SkinnedMeshRenderer skinned)
                    {
                        geometryCounts[skinned] = state.VertexCount;
                        geometryMaps[skinned] = null;
                        exclusive[skinned] = false;
                    }
                }
                else placement.Failures[state.Index] = "UV4〜UV7が空いていないため永続IDを書けず、ビルドの途中でMeshかRendererが置き換えられました";
            }
            foreach (var state in bindings.Values)
            {
                if (!found.Contains(state.Index))
                {
                    if (!placement.Failures.ContainsKey(state.Index)) placement.Failures[state.Index] = "最終のアバターにこのMeshの頂点が残っていません";
                    continue;
                }
                placement.SlotCounts[state.Index] = state.SlotCount;
            }
            if (geometryCounts.Count != 0)
            {
                var best = geometryCounts.OrderByDescending(p => p.Value).First().Key;
                placement.GeometryRenderer = (SkinnedMeshRenderer)best;
                placement.GeometryOriginal = geometryMaps[best];
                if (bindings.TryGetValue(geometryBinding, out var state))
                {
                    placement.OriginalHeadBindpose = state.HeadBindpose;
                    placement.OriginalPositions = state.Positions;
                    if (exclusive[best] && state.Channel >= 0) placement.IndexChannel = state.Channel;
                }
                foreach (var other in geometryCounts.Where(p => p.Key != best))
                    placement.Warnings.Add("形状のMeshの頂点 " + other.Value + " 個が別のRenderer（" + other.Key.name + "）に分かれました。" +
                        best.name + " だけに形状を焼きます。");
            }
            return placement;
        }

        /// <summary>
        /// 最終のアバターに残ったIDを消します（形状のMeshでCompilerがcompact indexで上書きしたチャンネルには、印がもう残っていない）。
        /// IDを書いたチャンネルは元は空きなので、このPlayerの印のある頂点の値を0（チャンネルがない頂点の値）に戻します。
        /// 他のMeshから結合された頂点の値は変えません。アセットとして保存済みのMeshは変えません。
        /// </summary>
        /// <returns>値を戻したMeshのチャンネルの数。</returns>
        internal static int Clear(GameObject avatarRoot, IReadOnlyDictionary<int, Binding> bindings, int player)
        {
            var cleared = 0;
            var channels = new HashSet<int>(bindings.Values.Where(b => b.Channel >= 0).Select(b => b.Channel));
            foreach (var renderer in avatarRoot.GetComponentsInChildren<Renderer>(true))
            {
                var mesh = MeshOf(renderer);
                if (mesh == null || EditorPersistent(mesh)) continue;
                foreach (var c in channels)
                {
                    if (!mesh.HasVertexAttribute(Attribute(c))) continue;
                    var ids = new List<Vector4>();
                    mesh.GetUVs(c, ids);
                    var changed = false;
                    for (var i = 0; i < ids.Count; i++)
                        if (ids[i].z == Tag && (int)ids[i].w == player) { ids[i] = Vector4.zero; changed = true; }
                    if (!changed) continue;
                    mesh.SetUVs(c, ids);
                    cleared++;
                }
            }
            return cleared;
        }

        internal static Mesh MeshOf(Renderer renderer)
        {
            if (renderer is SkinnedMeshRenderer skinned) return skinned.sharedMesh;
            var filter = renderer != null ? renderer.GetComponent<MeshFilter>() : null;
            return filter != null ? filter.sharedMesh : null;
        }

        internal static void SetMesh(Renderer renderer, Mesh mesh)
        {
            if (renderer is SkinnedMeshRenderer skinned) skinned.sharedMesh = mesh;
            else if (renderer != null && renderer.TryGetComponent<MeshFilter>(out var filter)) filter.sharedMesh = mesh;
        }

        private static bool EditorPersistent(Object o) => UnityEditor.EditorUtility.IsPersistent(o);

        private static VertexAttribute Attribute(int channel) => (VertexAttribute)((int)VertexAttribute.TexCoord0 + channel);

        private static (int, int, int) Sorted(int a, int b, int c)
        {
            if (a > b) (a, b) = (b, a);
            if (b > c) (b, c) = (c, b);
            if (a > b) (a, b) = (b, a);
            return (a, b, c);
        }
    }
}
