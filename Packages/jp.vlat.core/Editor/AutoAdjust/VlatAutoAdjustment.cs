using System;
using System.Collections.Generic;
using UnityEngine;

namespace VLat.Editor.Authoring
{
    // 編集開始時の投影に対して何度でも候補を作る。確定するまでは一時 Mesh だけを変更する。
    internal sealed class VlatAutoAdjustment : IDisposable
    {
        private readonly VlatPreviewController _preview;
        private readonly VlatKeyformDragGesture _gesture;
        private readonly Vector2[] _points;
        private Vector2[] _moved;
        private readonly int[] _triangles;
        private readonly Rect _bounds;
        internal VlatContour Source { get; }
        internal VlatContour Target { get; private set; }
        internal VlatContour Candidate { get; private set; }
        internal int Changed { get; private set; }
        internal float Strength { get; private set; }
        internal double Before { get; private set; }
        internal double After { get; private set; }
        internal bool CanApply => Candidate != null;
        internal IEnumerable<Vector2> MovedPoints
        {
            get
            {
                if (_moved == null) yield break;
                foreach (var i in _gesture.Affected)
                    if (!_points[i].Equals(_moved[i])) yield return _moved[i];
            }
        }

        internal VlatAutoAdjustment(VlatPreviewController preview, VlatKeyformDragGesture gesture)
        {
            _preview = preview;
            _gesture = gesture;
            _points = gesture.Project(out var width, out var height, out _bounds);
            _triangles = gesture.SourceMesh.triangles;
            Source = VlatContour.Render(width, height, _points, _triangles);
        }

        internal void Invalidate()
        {
            Candidate = null;
            _moved = null;
            Target = null;
            Changed = 0;
            Strength = 0;
            Before = After = 0;
        }

        internal void Propose(VlatAdjustmentIntent intent, float strength) =>
            Propose(point => intent.Offset(point, _bounds), null, strength);

        internal void Fit(VlatContour target, float strength)
        {
            Invalidate();
            Source.RequireUsable();
            target.RequireUsable();
            var start = Source.Overlap(target);
            if (start < .2) throw new ArgumentException("輪郭の重なりが少なすぎます。同じ構図のひな形を使ってください。");
            if (start == 1) throw new ArgumentException("すでに目標と同じ輪郭です。");
            Propose(point => Source.Match(target, point), target, strength);
        }

        private void Propose(Func<Vector2, Vector2> offset, VlatContour target, float strength)
        {
            Invalidate();
            _preview.RequireAutoAdjustment(_gesture);
            if (!(strength > 0 && strength <= 1)) throw new ArgumentException("強さは 0 より大きく 100% 以下にしてください。");
            var limit = Mathf.Min(Source.Width, Source.Height) * .08f;
            var moved = (Vector2[])_points.Clone();
            var before = target == null ? 0 : Source.Overlap(target);
            var best = before;
            var bestStrength = 0f;
            Vector2[] bestOffsets = null;
            VlatContour candidate = null;

            void TryField(Func<Vector2, Vector2> displacement)
            {
                var offsets = new Vector2[_points.Length];
                foreach (var i in _gesture.Affected)
                    offsets[i] = Vector2.ClampMagnitude(displacement(_points[i]), limit);
                var amount = strength;
                for (var attempt = 0; attempt < 6; attempt++, amount *= .5f)
                {
                    if (_gesture.ApplyOffsets(_points, offsets, moved, Source.Width, Source.Height, amount) == 0) break;
                    if (!_gesture.PreservesTriangles(_triangles)) continue;
                    var mask = VlatContour.Render(Source.Width, Source.Height, moved, _triangles);
                    var score = target == null ? 0 : mask.Overlap(target);
                    if (target != null && score <= best)
                    {
                        if (score > before) break;
                        continue;
                    }
                    candidate = mask;
                    bestOffsets = offsets;
                    bestStrength = amount;
                    best = score;
                    break;
                }
            }

            if (target != null)
            {
                TryField(point => Source.MatchMoments(target, point));
                if (best < 1)
                {
                    var profile = Source.FitWidthProfile(target);
                    if (profile != null) TryField(profile);
                }
            }
            if (best < 1) TryField(offset);
            if (candidate != null)
            {
                Changed = _gesture.ApplyOffsets(_points, bestOffsets, moved, Source.Width, Source.Height, bestStrength);
                _gesture.UploadCandidate();
                _moved = moved;
                Target = target;
                Candidate = candidate;
                Strength = bestStrength;
                Before = before;
                After = best;
                return;
            }
            throw new InvalidOperationException(target == null
                ? "安全に変更できる頂点がありません。選択を広げるか、なじませる範囲を変えてください。"
                : "輪郭が改善する候補が見つかりません。外周の頂点や、なじませる範囲を見直してください。");
        }

        internal void Render(RenderTexture destination)
        {
            if (!CanApply) throw new InvalidOperationException("先に候補を作ってください。");
            _preview.RenderAutoAdjustment(_gesture, destination);
        }

        internal void Apply()
        {
            if (!CanApply) throw new InvalidOperationException("先に候補を作ってください。");
            try { _preview.CommitAutoAdjustment(_gesture); }
            finally { Invalidate(); }
        }

        public void Dispose()
        {
            Invalidate();
            _gesture.Dispose();
        }
    }
}
