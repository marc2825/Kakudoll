using System;
using UnityEngine;

namespace VLat.Editor.Authoring
{
    internal sealed partial class VlatKeyformDragGesture
    {
        internal void RequireSelection(VlatVertexSelectionSession selection)
        {
            RequireCurrent();
            if (selection.VertexCount != _weights.Length || selection.TargetIndex < 0 ||
                selection.Targets[selection.TargetIndex].Renderer != _renderer ||
                selection.Targets[selection.TargetIndex].SourceMesh != _source)
                throw new InvalidOperationException("直すパーツが変わりました。自動調整を開き直してください。");
            for (var i = 0; i < _weights.Length; i++)
                if (selection.IsSelected(i) != _selected[i] || selection.Weights[i] != _weights[i])
                    throw new InvalidOperationException("頂点の選択か、なじませる範囲が変わりました。自動調整を開き直してください。");
        }

        internal Vector2[] Project(out int width, out int height, out Rect bounds)
        {
            var scale = Mathf.Min(1, 512f / Mathf.Max(_width, _height));
            width = Mathf.Max(1, Mathf.RoundToInt(_width * scale));
            height = Mathf.Max(1, Mathf.RoundToInt(_height * scale));
            var points = new Vector2[_world.Length];
            var min = Vector2.positiveInfinity;
            var max = Vector2.negativeInfinity;
            var vp = _projection * _view;
            var near = _camera.nearClipPlane;
            for (var i = 0; i < points.Length; i++)
            {
                var p = _world[i];
                var clip = vp * new Vector4(p.x, p.y, p.z, 1);
                if (-_view.MultiplyPoint3x4(p).z <= near || Mathf.Abs(clip.w) < 1e-6f)
                {
                    points[i] = new Vector2(float.NaN, float.NaN);
                    continue;
                }
                points[i] = new Vector2((clip.x / clip.w + 1) * width * .5f, (clip.y / clip.w + 1) * height * .5f);
                RequireFinite(points[i].x); RequireFinite(points[i].y);
                if (!_selected[i]) continue;
                min = Vector2.Min(min, points[i]);
                max = Vector2.Max(max, points[i]);
            }
            if (max.x < 0 || max.y < 0 || min.x >= width || min.y >= height)
                throw new ArgumentException("選んだ範囲が見えるように視点を調整してください。");
            bounds = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            var center = bounds.center;
            bounds.size = Vector2.Max(bounds.size, Vector2.one * Mathf.Min(width, height) * .1f);
            bounds.center = center;
            return points;
        }

        internal int[] Affected => _affectedVertices;

        internal int ApplyOffsets(Vector2[] points, Vector2[] offsets, Vector2[] result,
            int width, int height, float strength)
        {
            var changed = 0;
            for (var j = 0; j < _affectedVertices.Length; j++)
            {
                var i = _affectedVertices[j];
                var offset = offsets[i] * strength;
                var step = _inverseColumnX * (offset.x * 2f / width) + _inverseColumnY * (offset.y * 2f / height);
                SetOffset(j, i, step, offset.sqrMagnitude < 1e-8f);
                result[i] = points[i];
                if (_deltas[i].Equals(_initialDeltas[i])) continue;
                result[i] += offset * _weights[i];
                changed++;
            }
            return changed;
        }

        // 元の三角形の法線に投影した面積が 5% 以下なら、反転または潰れと見なす。
        internal bool PreservesTriangles(int[] triangles)
        {
            Vector3 Initial(int i) => _sourcePositions[i] + _initialDeltas[i];
            for (var i = 0; i < triangles.Length; i += 3)
            {
                int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
                if (_weights[a] == 0 && _weights[b] == 0 && _weights[c] == 0) continue;
                var normal = Vector3.Cross(Initial(b) - Initial(a), Initial(c) - Initial(a));
                if (normal.sqrMagnitude == 0) continue;
                var next = Vector3.Cross(_positions[b] - _positions[a], _positions[c] - _positions[a]);
                if (!(Vector3.Dot(normal, next) > normal.sqrMagnitude * .05f)) return false;
            }
            return true;
        }

        internal void UploadCandidate()
        {
            TemporaryMesh.vertices = _positions;
            TemporaryMesh.RecalculateBounds();
        }
    }
}
