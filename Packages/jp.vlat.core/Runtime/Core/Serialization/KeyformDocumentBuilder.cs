using System;
using System.Collections.Generic;
using System.IO;
using VLat.Core.Evaluation;
using VLat.Core.Model;
using VLat.Core.Validation;

namespace VLat.Core.Serialization
{
    /// <summary>基準メッシュに対する位置差分から、決定的なv0.2 JSON/bin入力を構築します。</summary>
    public static class KeyformDocumentBuilder
    {
        /// <summary>単独グループを生成します。全キーの配列は共通の元頂点順で指定してください。</summary>
        /// <param name="binding">位置ハッシュを含む基準メッシュの参照。</param>
        /// <param name="topologyHash">基準メッシュの三角形配列ハッシュ。</param>
        /// <param name="yaws">支持区間内の展開済みYaw。昇順で指定します。</param>
        /// <param name="deltas">各Yawでの頂点位置差分。法線・接線はこのスライスの対象外です。</param>
        /// <param name="supportStart">中立に戻る支持区間の開始角度。</param>
        /// <param name="supportEnd">中立に戻る支持区間の終了角度。</param>
        /// <param name="binaryUri">保存先JSONからの相対bin URI。</param>
        /// <returns>検証済みドキュメント、バイナリ、および診断。</returns>
        public static VlatLoadResult Create(MeshBinding binding, string topologyHash,
            IReadOnlyList<double> yaws, IReadOnlyList<Float3[]> deltas,
            double supportStart, double supportEnd, string binaryUri = "keyforms.vlat.bin")
        {
            if (yaws == null) throw new ArgumentException("同じ数のYawと差分を1〜16キー指定してください。");
            var pitches = new double?[yaws.Count];
            return CreateView(binding, topologyHash, yaws, pitches, deltas, null, supportStart, supportEnd, null, null, binaryUri);
        }

        /// <summary>
        /// 単独グループを生成します（v0.4: Pitchの格子、法線差分）。Pitchも法線も使わなければ従来と同じv0.2の文書です。
        /// </summary>
        /// <param name="binding">位置ハッシュを含む基準メッシュの参照。</param>
        /// <param name="topologyHash">基準メッシュの三角形配列ハッシュ。</param>
        /// <param name="yaws">各キーのYaw。格子では段ごとに同じYawの列を昇順に並べます。</param>
        /// <param name="pitches">各キーのPitch（格子でなければ全てnull）。</param>
        /// <param name="deltas">各キーの頂点位置差分。</param>
        /// <param name="normals">各キーの法線差分（nullまたは要素nullなら法線差分なし）。</param>
        /// <param name="supportStart">Yawの支持区間の開始。</param>
        /// <param name="supportEnd">Yawの支持区間の終了。</param>
        /// <param name="pitchStart">Pitchの支持区間の開始（格子のときだけ）。</param>
        /// <param name="pitchEnd">Pitchの支持区間の終了（格子のときだけ）。</param>
        /// <param name="binaryUri">保存先JSONからの相対bin URI。</param>
        public static VlatLoadResult CreateView(MeshBinding binding, string topologyHash,
            IReadOnlyList<double> yaws, IReadOnlyList<double?> pitches, IReadOnlyList<Float3[]> deltas, IReadOnlyList<Float3[]> normals,
            double supportStart, double supportEnd, double? pitchStart, double? pitchEnd, string binaryUri = "keyforms.vlat.bin")
        {
            if (binding == null || binding.VertexCount < 1 || binding.VertexCount > VlatValidator.MaximumKeyformVertices)
                throw new ArgumentException("基準メッシュの頂点数は1〜200000です。", nameof(binding));
            if (yaws == null || deltas == null || pitches == null || yaws.Count != deltas.Count || pitches.Count != yaws.Count ||
                yaws.Count < 1 || yaws.Count > VlatValidator.MaximumKeyformKeys || (normals != null && normals.Count != yaws.Count))
                throw new ArgumentException("同じ数のYawと差分を1〜16キー指定してください。");
            var grid = pitchStart.HasValue || pitchEnd.HasValue;
            var definitions = new YawKeyform[yaws.Count];
            for (var k = 0; k < yaws.Count; k++) definitions[k] = new YawKeyform(yaws[k], null, pitches[k]);
            var definition = Group(topologyHash, supportStart, supportEnd, definitions, grid, pitchStart, pitchEnd);
            var definitionDiagnostics = VlatValidator.ValidateKeyformDefinition(definition);
            if (VlatLoadResult.ContainsError(definitionDiagnostics))
                return new VlatLoadResult(null, null, definitionDiagnostics);

            var counts = new int[yaws.Count];
            var hasNormals = new bool[yaws.Count];
            var anyNormals = false;
            long bytes = 0;
            // 全入力を検証してからバイナリを確保します。
            for (var k = 0; k < yaws.Count; k++)
            {
                if (deltas[k] == null || deltas[k].Length != binding.VertexCount)
                    throw new ArgumentException("全キーの頂点数と元頂点順を基準メッシュに一致させてください。", nameof(deltas));
                var n = normals?[k];
                if (n != null && n.Length != binding.VertexCount)
                    throw new ArgumentException("法線差分の頂点数を基準メッシュに一致させてください。", nameof(normals));
                for (var v = 0; v < binding.VertexCount; v++)
                {
                    var d = deltas[k][v];
                    RequireFloat(d.X); RequireFloat(d.Y); RequireFloat(d.Z);
                    if (n != null) { RequireFloat(n[v].X); RequireFloat(n[v].Y); RequireFloat(n[v].Z); }
                    if (!IsZero(d) || (n != null && !IsZero(n[v]))) counts[k]++;
                    if (n != null && !IsZero(n[v])) hasNormals[k] = true;
                }
                anyNormals |= hasNormals[k];
                bytes += counts[k] * (hasNormals[k] ? 28L : 16L);
            }
            if (bytes > VlatValidator.MaximumKeyformBufferBytes)
                throw new ArgumentException("スパース差分が16 MiBを超えます。", nameof(deltas));
            var views = new List<VlatBufferView>();
            byte[] binary;
            using (var stream = new MemoryStream((int)bytes))
            using (var writer = new BinaryWriter(stream))
            {
                for (var k = 0; k < yaws.Count; k++)
                {
                    if (counts[k] == 0) continue; // 中立キーはnull。長さ0のbufferViewは生成しません。
                    var n = hasNormals[k] ? normals[k] : null;
                    bool Used(int v) => !IsZero(deltas[k][v]) || (n != null && !IsZero(n[v]));
                    var indexView = views.Count;
                    views.Add(new VlatBufferView(0, stream.Position, counts[k] * 4L));
                    for (var v = 0; v < binding.VertexCount; v++)
                        if (Used(v)) writer.Write((uint)v);
                    views.Add(new VlatBufferView(0, stream.Position, counts[k] * 12L));
                    for (var v = 0; v < binding.VertexCount; v++)
                    {
                        if (!Used(v)) continue;
                        var d = deltas[k][v];
                        writer.Write((float)d.X); writer.Write((float)d.Y); writer.Write((float)d.Z);
                    }
                    VlatAccessor normalAccessor = null;
                    if (n != null)
                    {
                        normalAccessor = new VlatAccessor(views.Count, "FLOAT32");
                        views.Add(new VlatBufferView(0, stream.Position, counts[k] * 12L));
                        for (var v = 0; v < binding.VertexCount; v++)
                        {
                            if (!Used(v)) continue;
                            writer.Write((float)n[v].X); writer.Write((float)n[v].Y); writer.Write((float)n[v].Z);
                        }
                    }
                    definitions[k] = new YawKeyform(yaws[k], new VertexDeltaModifier(0,
                        new VlatAccessor(indexView, "UINT32"), new VlatAccessor(indexView + 1, "FLOAT32"), normalAccessor), pitches[k]);
                }
                binary = stream.ToArray();
            }
            var version = grid || anyNormals ? VlatValidator.ViewEditingVersion : VlatValidator.KeyformVersion;
            var document = new VlatDocument(
                new VlatMetadata(version, "VLat Keyform Builder",
                    new TargetAvatar("Keyform Avatar", "1.0", new[] { binding })),
                binary.Length == 0 ? Array.Empty<VlatBuffer>() : new[] { new VlatBuffer(binaryUri, binary.Length) },
                views, null, Array.Empty<AngleBand>(), Array.Empty<VlatLayer>(),
                new[] { Group(topologyHash, supportStart, supportEnd, definitions, grid, pitchStart, pitchEnd) });
            var buffers = binary.Length == 0 ? Array.Empty<byte[]>() : new[] { binary };
            return new VlatLoadResult(document, buffers, VlatValidator.Validate(document, buffers));
        }

        private static KeyformGroup Group(string hash, double start, double end, YawKeyform[] keys, bool grid, double? pitchStart, double? pitchEnd) =>
            new KeyformGroup("shape-keys", 0, hash, "bind-mesh-local", grid ? ViewInterpolations.YawPitch : ViewInterpolations.Yaw,
                start, end, keys, pitchStart, pitchEnd);

        private static bool IsZero(Float3 value) =>
            (float)value.X == 0 && (float)value.Y == 0 && (float)value.Z == 0;

        private static void RequireFloat(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value > float.MaxValue || value < -float.MaxValue)
                throw new ArgumentException("差分は有限なFLOAT32で表せる必要があります。");
        }
    }
}
