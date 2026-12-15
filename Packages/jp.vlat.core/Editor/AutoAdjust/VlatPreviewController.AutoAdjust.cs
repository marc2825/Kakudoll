using System;
using UnityEngine;

namespace VLat.Editor.Authoring
{
    internal sealed partial class VlatPreviewController
    {
        internal VlatAutoAdjustment BeginAutoAdjustment(RenderTexture initial = null)
        {
            if (IsDragging || !_geometrySelectionEnabled || _dragSession == null || _document != _dragSession.Document ||
                _editingKey < 0 || _selectedKeyformGroup < 0 || _keyformPreview == null ||
                !_keyformPreview.IsAvailable || _head == null || _vertexSelection.SelectedCount == 0)
                throw new InvalidOperationException("キーを選び、「選ぶ」で直したい頂点を選んでください。");
            var target = _vertexSelection.Targets[_vertexSelection.TargetIndex];
            if (!(target.Renderer is SkinnedMeshRenderer renderer) ||
                target.BindingIndex != _document.KeyformGroups[_selectedKeyformGroup].MeshBinding)
                throw new InvalidOperationException("選んだパーツがキーの直すパーツと一致しません。");

            var gesture = new VlatKeyformDragGesture(_document, _selectedKeyformGroup, _editingKey, _avatar.transform,
                _head, renderer, target.SourceMesh, _cameras[0], _vertexSelection, Vector2.zero);
            try
            {
                if (initial != null) RenderAutoAdjustment(gesture, initial);
                return new VlatAutoAdjustment(this, gesture);
            }
            catch { gesture.Dispose(); throw; }
        }

        internal void RequireAutoAdjustment(VlatKeyformDragGesture gesture)
        {
            if (IsDragging || !_geometrySelectionEnabled || _dragSession == null || _document != gesture.Document ||
                _dragSession.Document != gesture.Document || _editingKey != gesture.KeyIndex ||
                _selectedKeyformGroup != gesture.GroupIndex || _dragSession.Selection.Identity != gesture.KeyIdentity ||
                _dragSession.Selection.ParentIdentity != gesture.GroupIdentity || _keyformPreview == null ||
                !_keyformPreview.IsAvailable || _renderDirty)
                throw new InvalidOperationException("編集状態が変わりました。自動調整を開き直してください。");
            gesture.RequireSelection(_vertexSelection);
        }

        internal void RenderAutoAdjustment(VlatKeyformDragGesture gesture, RenderTexture destination)
        {
            RequireAutoAdjustment(gesture);
            var camera = _cameras[0];
            var original = camera.targetTexture;
            if (destination == null || destination.width != camera.pixelWidth || destination.height != camera.pixelHeight)
                throw new ArgumentException("候補の表示サイズが違います。");
            try
            {
                using var lighting = new VlatPreviewLightingScope(_previewScene);
                camera.targetTexture = destination;
                gesture.Render(camera);
            }
            finally { camera.targetTexture = original; }
        }

        internal void CommitAutoAdjustment(VlatKeyformDragGesture gesture)
        {
            RequireAutoAdjustment(gesture);
            var positions = gesture.CreateCommit();
            if (!_dragSession.CommitKeyformDrag(gesture.Document, gesture.Revision, gesture.GroupIndex, gesture.KeyIndex,
                gesture.GroupIdentity, gesture.KeyIdentity, positions, autoAdjust: true))
                throw new InvalidOperationException(_dragSession.LastMessage);
            SetDocument(_dragSession.Document);
        }
    }
}
