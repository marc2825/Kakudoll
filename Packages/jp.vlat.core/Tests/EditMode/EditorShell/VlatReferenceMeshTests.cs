using System;
using System.IO;
using System.Text;
using NUnit.Framework;
using VLat.Editor.Authoring;
using VLat.Runtime;

namespace VLat.Tests.Edit
{
    /// <summary>変換時の照合用に、補正前の位置と元インデックスを書き出します。</summary>
    public sealed class VlatReferenceMeshTests
    {
        /// <summary>ハッシュの一致、原本の保持、上書きの拒否を検査します。</summary>
        [Test]
        public void ExportPreservesReferenceGeometry()
        {
            using var fixture = new VlatKeyformPreviewFixture();
            var mesh = fixture.Mesh;
            var position = PositionHashUtility.Calculate(mesh);
            var topology = VlatBlendShapeKeyformImporter.CalculateTopologyHash(mesh);
            var path = Path.Combine(fixture.DirectoryPath, "check.kdmesh");
            VlatEditorWindow.SaveReferenceMesh(mesh, path);
            Assert.Throws<IOException>(() => VlatEditorWindow.SaveReferenceMesh(mesh, path));
            Assert.Throws<ArgumentException>(() => VlatEditorWindow.SaveReferenceMesh(mesh, path + ".txt"));
            using var file = File.OpenRead(path);
            using var reader = new BinaryReader(file);
            Assert.That(Encoding.ASCII.GetString(reader.ReadBytes(8)), Is.EqualTo("KDMESH01"));
            Assert.That(reader.ReadInt32(), Is.EqualTo(mesh.vertexCount));
            foreach (var vertex in mesh.vertices)
            {
                Assert.That(reader.ReadSingle(), Is.EqualTo(vertex.x));
                Assert.That(reader.ReadSingle(), Is.EqualTo(vertex.y));
                Assert.That(reader.ReadSingle(), Is.EqualTo(vertex.z));
            }
            using var sha = System.Security.Cryptography.SHA256.Create();
            var digest = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant();
            Assert.That("sha256:" + digest, Is.EqualTo(topology));
            Assert.That(PositionHashUtility.Calculate(mesh), Is.EqualTo(position));
        }
    }
}
