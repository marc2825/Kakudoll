using System;
using System.IO;
using NUnit.Framework;
using VLat.Editor.Authoring;

namespace VLat.Tests.Edit
{
    /// <summary>lilToon 本体やプロジェクトの Assets を変更せず、同梱文書の更新を検証します。</summary>
    public sealed class KakudollLilToonInstallationTests
    {
        private string _root;
        private string _source;
        private string _target;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "Kakudoll-" + Guid.NewGuid().ToString("N"));
            _source = Path.Combine(_root, "source");
            _target = Path.Combine(_root, "target");
            Directory.CreateDirectory(Path.Combine(_source, "Shaders"));
            File.WriteAllText(Path.Combine(_source, "Shaders", "custom.hlsl"), "source");
            File.WriteAllText(Path.Combine(_source, "README.md"), "old");
            File.WriteAllText(Path.Combine(_source, "LICENSE-lilToon-template.txt"), "old");
        }

        [TearDown]
        public void TearDown() => Directory.Delete(_root, true);

        [TestCase("README.md")]
        [TestCase("LICENSE-lilToon-template.txt")]
        public void Notices_UpdateAndRecoverWithoutRewritingShaders(string name)
        {
            bool Sync() => KakudollLilToonVariants.SyncFiles(_source, _target);
            Assert.That(Sync(), Is.True);
            Assert.That(Sync(), Is.False);
            var shader = Path.Combine(_target, "Shaders", "custom.hlsl");
            var copy = Path.Combine(_target, name);
            File.WriteAllText(shader, "local");
            File.WriteAllText(Path.Combine(_source, name), "new");
            Assert.That(Sync(), Is.True);
            Assert.That(File.ReadAllText(copy), Is.EqualTo("new"));
            File.Delete(copy);
            Assert.That(Sync(), Is.True);
            Assert.That(File.ReadAllText(copy), Is.EqualTo("new"));
            Assert.That(File.ReadAllText(shader), Is.EqualTo("local"));
            Assert.That(Sync(), Is.False);
            File.WriteAllText(Path.Combine(_source, "Shaders", "custom.hlsl"), "updated");
            Assert.That(Sync(), Is.True);
            Assert.That(File.ReadAllText(shader), Is.EqualTo("updated"));
        }

        [Test]
        public void IncompletePackage_DoesNotInstallShaders()
        {
            File.Delete(Path.Combine(_source, "LICENSE-lilToon-template.txt"));
            Assert.Throws<FileNotFoundException>(() => KakudollLilToonVariants.SyncFiles(_source, _target));
            Assert.That(Directory.Exists(_target), Is.False);
        }
    }
}
