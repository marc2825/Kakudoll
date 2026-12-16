using System.IO.Hashing;
using System.Numerics;
using System.Security.Cryptography;
using VLat.Core.Evaluation;
using VLat.Core.Model;
using VLat.Core.Serialization;

namespace Kakudoll.Transfer.Testing;

// 2 枚の三角形、空のキー、符号の異なる差分からなる独立の合成モデル。
internal sealed class ShapeFixture : IDisposable
{
    internal readonly string DirectoryName = Directory.CreateTempSubdirectory("KdTest-").FullName;
    internal string Mesh => Path.Combine(DirectoryName, "source.kdmesh");
    internal string Json => Path.Combine(DirectoryName, "shape.vlat.json");
    internal static readonly Vector3[] Points =
    {
        new(-.5f, -.5f, 0), new(.5f, -.5f, .25f), new(-.5f, .5f, 0), new(.5f, .5f, .25f)
    };

    internal ShapeFixture(bool grid = true, bool linear = true, bool normals = false, bool frame = true,
        Vector3[] points = null)
    {
        points ??= Points;
        if (points.Length != 4) throw new ArgumentException("Expected four fixture vertices.", nameof(points));
        var positions = new MemoryStream();
        using var writer = new BinaryWriter(positions);
        foreach (var point in points) { writer.Write(point.X); writer.Write(point.Y); writer.Write(point.Z); }
        var body = positions.ToArray();
        positions.SetLength(0);
        foreach (var value in new[] { 4, 1, 0, 6, 0, 2, 1, 1, 2, 3 }) writer.Write(value);
        var indices = positions.ToArray();
        using (var output = new BinaryWriter(File.Create(Mesh)))
        {
            output.Write("KDMESH01"u8);
            output.Write(4);
            output.Write(body);
            output.Write(indices);
        }

        var binding = new MeshBinding("Face", "Shape", 4, $"xxh64:{XxHash64.HashToUInt64(body):x16}", null);
        var topology = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(indices));
        double[] yaw = grid ? [-90, 0, 90, -90, 0, 90] : [-90, 0, 90];
        double?[] pitch = grid ? [-30, -30, -30, 30, 30, 30] : [null, null, null];
        var shapes = new Float3[yaw.Length][];
        var normalDeltas = new Float3[yaw.Length][];
        for (var i = 0; i < yaw.Length; i++)
        {
            shapes[i] = new Float3[4];
            if (i == 1) continue;
            shapes[i][0] = new Float3((i + 1) * .01, .02, -.03);
            shapes[i][3] = new Float3(-.02, .04, 0);
            if (normals) normalDeltas[i] = [new Float3(.05, 0, 0), default, default, default];
        }
        var load = KeyformDocumentBuilder.CreateView(binding, topology, yaw, pitch, shapes, normalDeltas,
            -150, 150, grid ? -60 : null, grid ? 60 : null, "shape.vlat.bin");
        if (!load.Success) throw new InvalidOperationException(load.Diagnostics[0].Message);
        var doc = load.Document;
        if (linear || frame)
        {
            var group = doc.KeyformGroups[0];
            var interpolation = linear ? (grid ? "yaw-pitch-linear" : "yaw-linear") : group.Interpolation;
            var view = frame ? new ViewFrame([0, Math.Sin(Math.PI / 12), 0, Math.Cos(Math.PI / 12)], [.01, .02, .03]) : null;
            var target = new TargetAvatar("Fixture", null, [binding], view);
            var track = new KeyformGroup(group.Id, 0, topology, group.CoordinateSpace, interpolation,
                -150, 150, group.Keys, group.PitchSupportStart, group.PitchSupportEnd);
            doc = new VlatDocument(new VlatMetadata("0.5.0", "Kakudoll", target),
                doc.Buffers, doc.BufferViews, null, null, null, [track]);
        }
        var saved = VlatSerializer.Save(Json, doc, load.Buffers);
        if (!saved.Success) throw new InvalidOperationException(saved.Diagnostics[0].Message);
    }

    public void Dispose() => Directory.Delete(DirectoryName, true);
}
