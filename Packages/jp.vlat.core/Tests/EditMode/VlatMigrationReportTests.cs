using System.IO;
using System.Linq;
using NUnit.Framework;
using VLat.Core.Serialization;
using VLat.Core.Validation;

namespace VLat.Tests.Edit
{
    /// <summary>v0.1文書の移行の見通し（変換しない）が、各Modifierの再現度を正しく分類することを検証します。</summary>
    public sealed class VlatMigrationReportTests
    {
        /// <summary>全Modifierのfixtureで、表せないもの・違うもの・近いものを分け、元の文書を変えないことを検証します。</summary>
        [Test]
        public void AllModifierFixture_IsClassifiedWithoutConversion()
        {
            var directory = new DirectoryInfo(Directory.GetCurrentDirectory());
            const string relative = "Packages/jp.vlat.core/Tests/EditMode/Fixtures/Valid/valid-all-modifiers.vlat.json";
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, relative))) directory = directory.Parent;
            Assert.That(directory, Is.Not.Null);
            var path = Path.Combine(directory.FullName, relative);
            var before = File.ReadAllBytes(path);
            // 見通しはJSONの内容だけを使う（外部bufferは読まない）。
            var loaded = VlatSerializer.Deserialize(File.ReadAllText(path));
            Assert.That(loaded.Success, Is.True, string.Join("\n", loaded.Diagnostics.Select(d => d.Path + " " + d.Message)));
            var json = VlatSerializer.Serialize(loaded.Document);
            var items = VlatMigrationReport.Analyze(loaded.Document);
            string Level(string suffix) => string.Join(",", items.Where(i => i.Path.EndsWith(suffix)).Select(i => i.Level));
            // v0.4では textureIndex・renderQueue・法線差分も表せる（v0.3では「表せない」だった）。
            // ただしband_profile_leftはヒステリシスを持つため、どれも「違う」になる。帯の影響のない分類はVlatV04Testsで確かめる。
            var all = string.Join("\n", items.Select(i => i.Path + " " + i.Level + " " + i.Message));
            Assert.That(Level("layers[1].modifiers[5]"), Is.EqualTo("Different"), "textureIndex\n" + all);
            Assert.That(Level("layers[1].modifiers[6]"), Is.EqualTo("Different"), "renderQueue\n" + all);
            Assert.That(Level("layers[1].modifiers[0]"), Is.EqualTo("Different"), all);
            Assert.That(Level("layers[0].modifiers[0]"), Is.EqualTo("Different"), "このfixtureの頂点差分は法線差分を持つ（v0.4のKeyformで表せる）\n" + all);
            Assert.That(items.Any(i => i.Level == VlatMigrationLevel.Impossible), Is.False, all);
            Assert.That(items.All(i => !string.IsNullOrWhiteSpace(i.Message)), Is.True);
            Assert.That(VlatMigrationReport.Count(items).Sum(), Is.EqualTo(items.Count));
            Assert.That(VlatSerializer.Serialize(loaded.Document), Is.EqualTo(json), "見通しは文書を変えない");
            CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
        }

        /// <summary>featherの形の違い（smootherstepとsmoothstep）の最大重み差が既知の値であることを検証します。</summary>
        [Test]
        public void FeatherShapeDifference_IsKnown()
        {
            Assert.That(VlatMigrationReport.FeatherShapeDifference, Is.EqualTo(0.0538).Within(5e-4));
        }
    }
}
