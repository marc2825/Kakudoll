using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using VLat.Editor.Authoring;
using Object = UnityEngine.Object;

namespace VLat.Tests.Edit
{
    /// <summary>手動編集の合成リグで自動調整の表示・破棄・確定と輪郭画像を確認します。</summary>
    public sealed class VlatAutoAdjustmentTests
    {
        private static readonly VlatAdjustmentIntent Narrow = new VlatAdjustmentIntent(-8, 0, 0, 0, 0);

        private static VlatContour RectMask(int x, int y, int w, int h) =>
            VlatContour.Render(128, 128, new[] { new Vector2(x, y), new Vector2(x + w, y),
                new Vector2(x + w, y + h), new Vector2(x, y + h) }, new[] { 0, 1, 2, 0, 2, 3 });

        /// <summary>三角形を両面で重ねても面積を二重に数えず、画面外はクリップします。</summary>
        [Test]
        public void Contour_ClipsAndMeasuresBothAxes()
        {
            var start = RectMask(10, 20, 60, 48);
            var target = RectMask(14, 16, 54, 56);
            Assert.That(RectMask(-10, -20, 140, 60).Area, Is.EqualTo(128 * 40));
            Assert.That(start.Area, Is.EqualTo(60 * 48));
            Assert.That(start.Overlap(target), Is.EqualTo(54d * 48 / (60 * 48 + 54 * 8)).Within(1e-6));
            Assert.That(start.Match(target, new Vector2(10, 20)), Is.EqualTo(new Vector2(4, -4)));
            Assert.That(start.Match(target, new Vector2(70, 68)), Is.EqualTo(new Vector2(-2, 4)));
            Assert.That(start.Match(target, new Vector2(40, 44)), Is.EqualTo(new Vector2(1, 0)));
        }

        /// <summary>非対称部分を除いた中心を推定し、基準にした側を維持します。</summary>
        [Test]
        public void Mirror_UsesMedianAxisAndRejectsClippedParts()
        {
            var pixels = new bool[128 * 128];
            for (var y = 32; y < 96; y++)
            for (var x = 24; x < (y < 48 ? 87 : 96); x++) pixels[y * 128 + x] = true;
            var source = new VlatContour(128, 128, pixels);
            Assert.That(source.Mirror(true).Overlap(RectMask(24, 32, 72, 64)), Is.EqualTo(1));
            Assert.That(source.Mirror(false).Area, Is.EqualTo(source.Area - 16 * 9));
            Assert.Throws<ArgumentException>(() => RectMask(0, 30, 60, 60).Mirror(true));
        }

        /// <summary>重心と分散の候補は、平行移動と拡縮を画素の境界まで復元します。</summary>
        [Test]
        public void MatchMoments_RecoversShiftAndScale()
        {
            var start = RectMask(20, 20, 80, 60);
            var target = RectMask(15, 25, 75, 62);
            Assert.That(Vector2.Distance(start.MatchMoments(target, new Vector2(20, 20)), new Vector2(-5, 5)), Is.LessThan(.0001f));
            Assert.That(Vector2.Distance(start.MatchMoments(target, new Vector2(100, 80)), new Vector2(-10, 7)), Is.LessThan(.0001f));
        }

        /// <summary>下端を絞ったマスクから、上部の幅を保った滑らかな変位を復元します。</summary>
        [Test]
        public void WidthProfile_FitsTaperFromPixels()
        {
            var pixels = new bool[128 * 128];
            for (var y = 16; y < 112; y++)
            {
                var inset = Mathf.RoundToInt(8 * Mathf.SmoothStep(1, 0, (y - 16) / 95f));
                for (var x = 16 + inset; x < 112 - inset; x++) pixels[y * 128 + x] = true;
            }
            var profile = RectMask(16, 16, 96, 96).FitWidthProfile(new VlatContour(128, 128, pixels));
            Assert.That(profile(new Vector2(16, 16)).x, Is.EqualTo(8).Within(.25f));
            Assert.That(profile(new Vector2(112, 64)).x, Is.EqualTo(-4).Within(.25f));
            Assert.That(profile(new Vector2(16, 112)).magnitude, Is.LessThan(.25f));
        }

        /// <summary>極端な反転は元の三角形の向きで検出します。元の位置に戻すと通ります。</summary>
        [Test]
        public void ReversedTrianglesAreRejected()
        {
            using var f = new VlatKeyformPreviewFixture(true);
            var camera = f.Preview.GetCamera(VlatPreviewView.Main);
            camera.orthographic = true;
            camera.orthographicSize = 1.3f;
            VlatKeyformDragTests.Prepare(f, true);
            using var gesture = new VlatKeyformDragGesture(f.Session.Document, 0, 0, f.Clone.transform, f.Head,
                f.Renderer, f.Mesh, camera, f.Preview.VertexSelection, Vector2.zero);
            var points = gesture.Project(out var width, out var height, out _);
            var offsets = points.Select(p => new Vector2(width - 2 * p.x, 0)).ToArray();
            var moved = new Vector2[points.Length];
            gesture.ApplyOffsets(points, offsets, moved, width, height, 1);
            Assert.That(gesture.PreservesTriangles(f.Mesh.triangles), Is.False);
            gesture.ApplyOffsets(points, offsets, moved, width, height, .25f);
            Assert.That(gesture.PreservesTriangles(f.Mesh.triangles), Is.True);
        }

        /// <summary>白黒と透過 PNG を上下反転せずに読み、元のファイルを上書きしません。</summary>
        [Test]
        public void Png_AlphaLuminanceAndSizeLimits()
        {
            var contour = RectMask(22, 17, 56, 42);
            var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".png");
            var texture = VlatContourPng.Texture(contour);
            try
            {
                VlatContourPng.Save(contour, path);
                Assert.Throws<IOException>(() => VlatContourPng.Save(contour, path));
                Assert.That(contour.Overlap(VlatContourPng.Load(path, 128, 128)), Is.EqualTo(1));
                Assert.Throws<ArgumentException>(() => VlatContourPng.Load(path, 128, 100));
                var colors = texture.GetPixels32();
                for (var i = 0; i < colors.Length; i++) colors[i] = new Color32(0, 0, 0, colors[i].r);
                texture.SetPixels32(colors);
                texture.Apply();
                var bytes = texture.EncodeToPNG();
                Assert.That(contour.Overlap(VlatContourPng.Decode(bytes, 128, 128)), Is.EqualTo(1));
                bytes[16] = 1;
                Assert.Throws<ArgumentException>(() => VlatContourPng.Decode(bytes, 128, 128));
                Assert.Throws<ArgumentException>(() => VlatContourPng.Decode(new byte[64], 128, 128));
                Assert.Throws<ArgumentException>(() => RectMask(0, 0, 128, 128).RequireUsable());
            }
            finally { Object.DestroyImmediate(texture); if (File.Exists(path)) File.Delete(path); }
        }

        /// <summary>外周とつながった色だけを取り除き、縮小時にも 1 px の線で囲った内側を残します。</summary>
        [TestCase(true)]
        [TestCase(false)]
        public void Png_FlatBackgroundAndClosedLine(bool lineOnly)
        {
            var image = new Texture2D(256, 256, TextureFormat.RGBA32, false);
            try
            {
                var background = new Color32(245, 238, 249, 255);
                var colors = Enumerable.Repeat(background, 256 * 256).ToArray();
                for (var y = 34; y < 118; y++)
                for (var x = 44; x < 156; x++)
                    if (!lineOnly || x == 44 || x == 155 || y == 34 || y == 117)
                        colors[y * 256 + x] = x < 100 ? new Color32(18, 86, 172, 255) : new Color32(250, 179, 141, 255);
                image.SetPixels32(colors);
                image.Apply();
                var target = VlatContourPng.Decode(image.EncodeToPNG(), 128, 128, true);
                Assert.That(RectMask(22, 17, 56, 42).Overlap(target), Is.EqualTo(1));

                colors[5] = new Color32(0, 0, 0, 255);
                image.SetPixels32(colors);
                image.Apply();
                var touchesEdge = image.EncodeToPNG();
                Assert.Throws<ArgumentException>(() => VlatContourPng.Decode(touchesEdge, 128, 128, true));
                colors[5] = new Color32(0, 0, 0, 0);
                image.SetPixels32(colors);
                image.Apply();
                var transparent = image.EncodeToPNG();
                Assert.Throws<ArgumentException>(() => VlatContourPng.Decode(transparent, 128, 128, true));
            }
            finally { Object.DestroyImmediate(image); }
        }

        /// <summary>選択キーを実際に変形して表示するまで原本・文書・比較カメラの状態を維持します。</summary>
        [TestCase(true)]
        [TestCase(false)]
        public void Fit_PreviewAndCommitOnce(bool ortho)
        {
            using var f = new VlatKeyformPreviewFixture();
            var p = f.Preview;
            var camera = p.GetCamera(VlatPreviewView.Main);
            camera.orthographic = ortho;
            camera.orthographicSize = 1.3f;
            VlatKeyformDragTests.Prepare(f, true);
            var path = Path.Combine(f.DirectoryPath, "auto.vlat.json");
            Assert.That(f.Session.SaveAs(path), Is.True);
            var source = f.Mesh.vertices;
            var original = f.Session.ContentFingerprint;
            var other = f.Session.Document.KeyformGroups[0].Keys[1].Deltas.Select(d => d.PositionDelta).ToArray();
            var originalTexture = camera.targetTexture;
            var originalMesh = f.Renderer.sharedMesh;
            Undo.ClearAll();
            using var edit = p.BeginAutoAdjustment();
            edit.Propose(Narrow, 1);
            var target = edit.Candidate;
            Assert.That(target.Area, Is.LessThan(edit.Source.Area));
            var png = Path.Combine(f.DirectoryPath, "goal.png");
            VlatContourPng.Save(target, png);
            edit.Fit(VlatContourPng.Load(png, target.Width, target.Height), 1);
            Assert.That(edit.After, Is.GreaterThan(edit.Before));
            Assert.That(edit.After, Is.GreaterThan(.97));
            Assert.That(edit.Changed, Is.EqualTo(8));
            Assert.That(edit.MovedPoints.Count(), Is.EqualTo(edit.Changed));
            var markers = VlatContourPng.Markers(edit);
            try
            {
                var colors = markers.GetPixels32();
                Assert.That(colors.Count(c => c.a > 0), Is.InRange(1, edit.Changed * 9));
                foreach (var point in edit.MovedPoints)
                    Assert.That(colors[(int)point.y * markers.width + (int)point.x].a, Is.GreaterThan(0));
            }
            finally { Object.DestroyImmediate(markers); }
            var rt = new RenderTexture(camera.pixelWidth, camera.pixelHeight, 24);
            try { edit.Render(rt); Assert.That(rt.IsCreated(), Is.True); }
            finally { Object.DestroyImmediate(rt); }
            Assert.That(camera.targetTexture, Is.SameAs(originalTexture));
            Assert.That(f.Renderer.sharedMesh, Is.SameAs(originalMesh));
            Assert.That(f.Session.ContentFingerprint, Is.EqualTo(original));
            edit.Apply();
            Assert.That(edit.MovedPoints, Is.Empty);
            Assert.Throws<InvalidOperationException>(edit.Apply);
            var changed = f.Session.ContentFingerprint;
            Assert.That(changed, Is.Not.EqualTo(original));
            Assert.That(f.Mesh.vertices, Is.EqualTo(source));
            Assert.That(f.Session.Document.KeyformGroups[0].Keys[1].Deltas.Select(d => d.PositionDelta), Is.EqualTo(other));
            Undo.PerformUndo(); f.Session.RefreshAfterUndoRedo();
            Assert.That(f.Session.ContentFingerprint, Is.EqualTo(original));
            Assert.That(f.Session.IsDirty, Is.False);
            Undo.PerformRedo(); f.Session.RefreshAfterUndoRedo();
            Assert.That(f.Session.ContentFingerprint, Is.EqualTo(changed));
            Assert.That(f.Session.SaveAs(path), Is.True);
            Assert.That(f.Session.Open(path, VlatCloseDecision.Discard), Is.True);
            Assert.That(f.Session.ContentFingerprint, Is.EqualTo(changed));
        }

        /// <summary>手動で作った位置に加算し、選択外の差分を変えません。</summary>
        [Test]
        public void Preset_RespectsManualEditAndSelection()
        {
            using var f = new VlatKeyformPreviewFixture();
            var p = f.Preview;
            VlatKeyformDragTests.Prepare(f);
            VlatKeyformDragTests.Drag(p, new Vector2(3, 1));
            var before = f.Session.Document.KeyformGroups[0].Keys[0].Deltas.Select(d => d.PositionDelta).ToArray();
            var selected = Enumerable.Range(0, 8).Single(i => p.VertexSelection.IsSelected(i));
            using var edit = p.BeginAutoAdjustment();
            edit.Propose(new VlatAdjustmentIntent(0, 0, 0, 6, -4), .5f);
            Assert.That(edit.Changed, Is.EqualTo(1));
            edit.Apply();
            var after = f.Session.Document.KeyformGroups[0].Keys[0].Deltas;
            for (var i = 0; i < 8; i++)
                Assert.That(!after[i].PositionDelta.Equals(before[i]), Is.EqualTo(i == selected));
            p.RenderIfNeeded();
            VlatKeyformDragTests.Drag(p, Vector2.one);
        }

        /// <summary>不一致、選択の変更、カメラ移動、同じ輪郭では確定できません。</summary>
        [TestCase("camera")]
        [TestCase("selection")]
        [TestCase("document")]
        [TestCase("pose")]
        [TestCase("same")]
        [TestCase("disjoint")]
        public void InvalidOrStale_LeavesDocumentUnchanged(string change)
        {
            using var f = new VlatKeyformPreviewFixture(true);
            var p = f.Preview;
            VlatKeyformDragTests.Prepare(f, true);
            using var edit = p.BeginAutoAdjustment();
            edit.Propose(Narrow, 1);
            switch (change)
            {
                case "camera": p.SetAngles(VlatPreviewView.Main, 25, 10); p.RenderIfNeeded(); break;
                case "selection": p.ClearVertexSelection(); break;
                case "document": f.Session.SelectKeyform(0, 1); break;
                case "pose": f.Head.localPosition += Vector3.right; break;
                case "same": Assert.Throws<ArgumentException>(() => edit.Fit(edit.Source, 1)); break;
                case "disjoint":
                    var pixels = new bool[edit.Source.Width * edit.Source.Height];
                    for (var y = 0; y < 10; y++) for (var x = 0; x < 10; x++) pixels[y * edit.Source.Width + x] = true;
                    Assert.Throws<ArgumentException>(() => edit.Fit(new VlatContour(edit.Source.Width, edit.Source.Height, pixels), 1));
                    break;
            }
            var revision = f.Session.Document.Revision;
            Assert.Throws<InvalidOperationException>(edit.Apply);
            Assert.That(edit.CanApply, Is.False);
            Assert.That(f.Session.Document.Revision, Is.EqualTo(revision));
        }

        /// <summary>破棄してから通常のドラッグに戻れます。</summary>
        [Test]
        public void Cancel_ReleasesMeshAndAllowsManualEditing()
        {
            using var f = new VlatKeyformPreviewFixture(true);
            VlatKeyformDragTests.Prepare(f, true);
            var before = f.Session.ContentFingerprint;
            var meshes = Resources.FindObjectsOfTypeAll<Mesh>().Count(x => x.name == "Kakudoll Drag Temporary");
            using (var edit = f.Preview.BeginAutoAdjustment()) edit.Propose(Narrow, 1);
            Assert.That(Resources.FindObjectsOfTypeAll<Mesh>().Count(x => x.name == "Kakudoll Drag Temporary"), Is.EqualTo(meshes));
            Assert.That(f.Session.ContentFingerprint, Is.EqualTo(before));
            VlatKeyformDragTests.Drag(f.Preview, Vector2.one);
            Assert.That(f.Session.ContentFingerprint, Is.Not.EqualTo(before));
        }
    }
}
