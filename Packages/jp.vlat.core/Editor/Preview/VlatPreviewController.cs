using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using UniGLTF;
using UniVRM10;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VLat.Core.Validation;
using VLat.Core.Evaluation;
using VLat.Core.Model;
using VLat.Core.Serialization;
using VLat.Runtime;
using Object = UnityEngine.Object;

namespace VLat.Editor.Authoring
{
    internal enum VlatPreviewState
    {
        NoAvatar,
        AvatarOnly,
        AvatarWithVLat,
        VLatUnavailable,
        AvatarLoadError,
    }

    internal sealed partial class VlatPreviewController : IDisposable
    {
        private const int ViewCount = 3;
        private const int MinimumTextureSize = 16;
        private const int MaximumTextureSize = 4096;

        private static readonly MethodInfo ClearSceneDirtinessMethod =
            typeof(EditorSceneManager).GetMethod(
                "ClearSceneDirtiness",
                BindingFlags.Static | BindingFlags.NonPublic);

        private readonly Scene _previewScene;
        private readonly Camera[] _cameras = new Camera[ViewCount];
        private readonly RenderTexture[] _targets = new RenderTexture[ViewCount];
        private readonly int[] _targetWidths = new int[ViewCount];
        private readonly int[] _targetHeights = new int[ViewCount];
        private readonly VlatPreviewViewState[] _views =
        {
            new VlatPreviewViewState(0f),
            new VlatPreviewViewState(45f),
            new VlatPreviewViewState(90f),
        };
        private readonly List<string> _diagnostics = new List<string>();
        private readonly List<VlatRuntimeDiagnostic> _vlatDiagnostics =
            new List<VlatRuntimeDiagnostic>();
        private readonly VlatVertexSelectionSession _vertexSelection =
            new VlatVertexSelectionSession();

        private CancellationTokenSource _loadCancellation;
        private Vrm10Instance _avatar;
        private VlatEditorExpressionPreview _expressionPreview;
        private VlatApplier _applier;
        private VlatKeyformPreview _keyformPreview;
        // 外観トラック（v0.3）のPreview。Runtimeと同じ適用器を、Preview Scene内の複製アバターにだけ使う。
        private VlatAppearanceBinder _appearancePreview;
        private bool[] _appearanceBypass;
        private Transform _head;
        private int _selectedKeyformGroup = 0;
        private readonly double[] _evaluatedYaws = new double[ViewCount];
        private readonly double[] _evaluatedPitches = new double[ViewCount];
        private Texture[] _documentTextures = Array.Empty<Texture>();
        private readonly double[,] _keyformWeights = new double[ViewCount, VlatValidator.MaximumKeyformKeys];
        private Matrix4x4 _observedRootMatrix;
        private Matrix4x4 _observedHeadMatrix;
        private Texture[] _vlatTextures = Array.Empty<Texture>();
        private VlatAuthoringDocument _document;
        private long _documentRevision = long.MinValue;
        private Vector3 _frameCenter;
        private bool _evaluationDirty;
        private bool _renderDirty;
        private bool _applicationEnabled = true;
        private bool _applicationEnabledBeforeGeometry = true;
        private bool _geometrySelectionEnabled;
        private float[] _expressionWeightsBeforeGeometry;
        private bool _disposed;
        private long _loadGeneration;
        private double _averageRenderMilliseconds;
        private double _lastRenderMilliseconds;
        private double _lastEvaluationMilliseconds;
        private double _lastRenderOnlyMilliseconds;
        private double _lastRebuildMilliseconds;
        private int _renderCount;
        private int _rendererCount;
        private int _resourceRecreationCount;
        private int _documentInvalidationCount;

        internal VlatPreviewController()
        {
            _previewScene = EditorSceneManager.NewPreviewScene();
            CreateEnvironment();
            _renderDirty = true;
        }

        internal bool HasAvatar => _avatar != null;
        /// <summary>プレビュー用に読み込んだアバター（複製）のルート。読み込んでいなければnull。</summary>
        internal GameObject AvatarRoot => _avatar == null ? null : _avatar.gameObject;
        internal bool IsLoading { get; private set; }
        internal string AvatarPath { get; private set; } = string.Empty;
        internal bool ApplicationEnabled => _applicationEnabled;
        internal VlatPreviewState State { get; private set; } = VlatPreviewState.NoAvatar;
        internal MeshBindingResolutionReport BindingReport { get; private set; }
        internal IReadOnlyList<VlatRuntimeDiagnostic> VlatDiagnostics => _vlatDiagnostics;
        internal IReadOnlyList<string> ExpressionNames => _expressionPreview == null
            ? Array.Empty<string>()
            : _expressionPreview.Names;
        internal IReadOnlyList<VlatVertexSelectionTarget> VertexTargets =>
            _vertexSelection.Targets;
        internal int VertexTargetIndex => _vertexSelection.TargetIndex;
        internal bool GeometrySelectionEnabled => _geometrySelectionEnabled;
        internal VlatVertexSelectionTool VertexSelectionTool => _vertexSelection.Tool;
        internal VlatVertexVisibilityMode VertexVisibilityMode => _vertexSelection.VisibilityMode;
        internal float VertexBrushRadius => _vertexSelection.BrushRadius;
        internal float VertexSoftRadius => _vertexSelection.SoftRadius;
        internal VlatSoftSelectionFalloff VertexFalloff => _vertexSelection.Falloff;
        internal string VertexSelectionStatus => _vertexSelection.StatusSummary;
        internal string VertexSelectionDiagnostic => _vertexSelection.Diagnostic;
        internal string VertexSelectionPerformance => _vertexSelection.PerformanceSummary;
        internal string DiagnosticSummary
        {
            get
            {
                var state = GetStateSummary();
                var main = _views[(int)VlatPreviewView.Main];
                state += " / main yaw " + main.Yaw.ToString("F1") +
                    " pitch " + main.Pitch.ToString("F1");
                return _diagnostics.Count == 0
                    ? state
                    : state + " | " + string.Join(" | ", _diagnostics);
            }
        }
        internal string PerformanceSummary =>
            "Refresh: " + _lastRenderMilliseconds.ToString("F2") + " ms" +
            " / avg " + _averageRenderMilliseconds.ToString("F2") + " ms" +
            " / Kakudoll eval " + _lastEvaluationMilliseconds.ToString("F2") + " ms" +
            " / cameras " + _lastRenderOnlyMilliseconds.ToString("F2") + " ms" +
            " / rebuild " + _lastRebuildMilliseconds.ToString("F2") + " ms";
        internal string ResourceSummary =>
            "Preview resources: scene 1 / avatar " + (HasAvatar ? 1 : 0) +
            " / renderers " + _rendererCount +
            " / expressions " + (_expressionPreview == null ? 0 : _expressionPreview.Count) +
            " / cameras " + _cameras.Length +
            " / render textures " + CountRenderTextures() +
            " / RT recreations " + _resourceRecreationCount +
            " / refreshes " + _renderCount;
        internal Scene PreviewScene => _previewScene;
        internal int DocumentInvalidationCount => _documentInvalidationCount;

        internal VlatPreviewViewState GetViewState(VlatPreviewView view)
        {
            return _views[(int)view];
        }

        internal Texture GetTexture(VlatPreviewView view)
        {
            return _targets[(int)view];
        }

        internal Texture GetVertexSelectionOverlay()
        {
            if (KeyformDragEnabled && (!_vertexSelection.HasMoveMarkers || _keyformPreview == null || !_keyformPreview.IsAvailable)) return null;
            return _vertexSelection.Overlay;
        }

        internal static VlatAuthoringPackResult CreateEvaluationSnapshot(
            VlatAuthoringDocument document)
        {
            return VlatAuthoringPersistence.PackForEditing(document);
        }

        internal void SetKeyformGroupSelection(int index)
        {
            if (_selectedKeyformGroup == index) return;
            CancelKeyformDrag("KeyformGroupが切り替わりました。");
            _selectedKeyformGroup = index;
            _evaluationDirty = true;
            _renderDirty = true;
        }

        internal double GetEvaluatedYaw(VlatPreviewView view) => _evaluatedYaws[(int)view];

        /// <summary>頂点の選択で選んでいる元の頂点番号（v0.4の法線の道具が使う）。</summary>
        internal List<int> SelectedVertexIndices()
        {
            var list = new List<int>();
            for (var i = 0; i < _vertexSelection.VertexCount; i++) if (_vertexSelection.IsSelected(i)) list.Add(i);
            return list;
        }

        // ---- 法線の表示（v0.4） ----
        private GameObject _normalOverlay;
        private Mesh _normalOverlayMesh;
        private Mesh _normalOverlayBaked;
        private Material _normalOverlayMaterial;
        private SkinnedMeshRenderer _normalOverlayRenderer;
        private int[] _normalOverlayVertices = Array.Empty<int>();
        private float _normalOverlayLength = 0.01f;

        /// <summary>
        /// 指定した頂点の、今の形での法線を線で表示します（Preview Sceneの中だけ。保存・Runtimeには影響しません）。
        /// verticesが空かrendererがnullなら表示を消します。
        /// </summary>
        internal void SetNormalOverlay(Renderer renderer, IReadOnlyList<int> vertices, float length)
        {
            _normalOverlayRenderer = renderer as SkinnedMeshRenderer;
            _normalOverlayVertices = vertices == null ? Array.Empty<int>() : new List<int>(vertices).ToArray();
            _normalOverlayLength = Mathf.Max(1e-4f, length);
            _renderDirty = true;
        }

        internal bool NormalOverlayVisible => _normalOverlay != null && _normalOverlay.activeSelf;

        private void UpdateNormalOverlay()
        {
            if (_normalOverlayRenderer == null || _normalOverlayVertices.Length == 0)
            {
                if (_normalOverlay != null) _normalOverlay.SetActive(false);
                return;
            }
            if (_normalOverlay == null)
            {
                _normalOverlay = new GameObject("Kakudoll Normal Overlay") { hideFlags = HideFlags.HideAndDontSave };
                SceneManager.MoveGameObjectToScene(_normalOverlay, _previewScene);
                _normalOverlayMesh = new Mesh { name = "Kakudoll Normal Overlay", hideFlags = HideFlags.HideAndDontSave };
                _normalOverlayBaked = new Mesh { name = "Kakudoll Normal Overlay Baked", hideFlags = HideFlags.HideAndDontSave };
                _normalOverlayMaterial = new Material(Shader.Find("Hidden/Internal-Colored")) { hideFlags = HideFlags.HideAndDontSave, color = new Color(1f, 0.85f, 0.1f, 1f) };
                _normalOverlayMaterial.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
                _normalOverlay.AddComponent<MeshFilter>().sharedMesh = _normalOverlayMesh;
                _normalOverlay.AddComponent<MeshRenderer>().sharedMaterial = _normalOverlayMaterial;
            }
            _normalOverlay.SetActive(true);
            _normalOverlayRenderer.BakeMesh(_normalOverlayBaked, true);
            var positions = _normalOverlayBaked.vertices;
            var normals = _normalOverlayBaked.normals;
            var lines = new List<Vector3>(_normalOverlayVertices.Length * 2);
            foreach (var v in _normalOverlayVertices)
            {
                if (v < 0 || v >= positions.Length || v >= normals.Length) continue;
                lines.Add(positions[v]);
                lines.Add(positions[v] + normals[v].normalized * _normalOverlayLength);
            }
            var indices = new int[lines.Count];
            for (var i = 0; i < indices.Length; i++) indices[i] = i;
            _normalOverlayMesh.Clear();
            _normalOverlayMesh.indexFormat = lines.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            _normalOverlayMesh.SetVertices(lines);
            _normalOverlayMesh.SetIndices(indices, MeshTopology.Lines, 0);
            var t = _normalOverlayRenderer.transform;
            _normalOverlay.transform.SetPositionAndRotation(t.position, t.rotation);
            _normalOverlay.transform.localScale = Vector3.one;
        }

        private void ReleaseNormalOverlay()
        {
            if (_normalOverlay != null) UnityEngine.Object.DestroyImmediate(_normalOverlay);
            if (_normalOverlayMesh != null) UnityEngine.Object.DestroyImmediate(_normalOverlayMesh);
            if (_normalOverlayBaked != null) UnityEngine.Object.DestroyImmediate(_normalOverlayBaked);
            if (_normalOverlayMaterial != null) UnityEngine.Object.DestroyImmediate(_normalOverlayMaterial);
            _normalOverlay = null;
        }

        /// <summary>直前に評価したPitch（度、視点が上が正）。</summary>
        internal double GetEvaluatedPitch(VlatPreviewView view) => _evaluatedPitches[(int)view];

        /// <summary>
        /// 文書のtexturesと同じ順のTexture（textureトラックのPreview用、v0.4）。変えると外観Previewを作り直します。
        /// </summary>
        internal void SetDocumentTextures(IReadOnlyList<Texture> textures)
        {
            var next = textures == null ? Array.Empty<Texture>() : new List<Texture>(textures).ToArray();
            var same = next.Length == _documentTextures.Length;
            for (var i = 0; same && i < next.Length; i++) same = next[i] == _documentTextures[i];
            if (same) return;
            _documentTextures = next;
            _renderDirty = true;
            _documentTexturesChanged = true;
        }

        private bool _documentTexturesChanged;
        internal bool DocumentTexturesChanged
        {
            get { var changed = _documentTexturesChanged; _documentTexturesChanged = false; return changed; }
        }
        internal double GetKeyformWeight(VlatPreviewView view, int key) => _keyformWeights[(int)view, key];
        internal Camera GetCamera(VlatPreviewView view) => _cameras[(int)view];

        internal bool MoveCameraToKeyform(VlatPreviewView view, int keyIndex)
        {
            if (_document == null || _selectedKeyformGroup < 0 ||
                _selectedKeyformGroup >= _document.KeyformGroups.Count) return false;
            var keys = _document.KeyformGroups[_selectedKeyformGroup].Keys;
            if (keyIndex < 0 || keyIndex >= keys.Count) return false;
            // panを残すと観測Yawがキーからずれる。distanceだけを維持する。
            _views[(int)view].ClearPan();
            SetAngles(view, (float)keys[keyIndex].Yaw, (float)(keys[keyIndex].Pitch ?? 0));
            return true;
        }

        internal void SetDocument(VlatAuthoringDocument document)
        {
            RequireNotDisposed();
            var revision = document == null ? long.MinValue : document.Revision;
            if (ReferenceEquals(_document, document) && _documentRevision == revision)
            {
                return;
            }

            _document = document;
            _documentRevision = revision;
            ReleaseEvaluation();
            _diagnostics.Clear();
            if (_avatar != null)
            {
                State = VlatPreviewState.AvatarOnly;
            }

            _evaluationDirty = true;
            _renderDirty = true;
            _documentInvalidationCount++;
            _vertexSelection.InvalidateGeometry();
        }

        internal async Task<bool> LoadAvatarAsync(string path)
        {
            RequireNotDisposed();
            if (string.IsNullOrWhiteSpace(path))
            {
                SetAvatarLoadError("VRM path is empty.");
                return false;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path);
            }
            catch (Exception exception)
            {
                SetAvatarLoadError("VRM path is invalid: " + exception.Message);
                return false;
            }

            if (!File.Exists(fullPath))
            {
                SetAvatarLoadError("VRM file was not found: " + fullPath);
                return false;
            }

            CancelPendingLoad();
            var cancellation = new CancellationTokenSource();
            _loadCancellation = cancellation;
            var generation = ++_loadGeneration;
            IsLoading = true;
            SetStatusDiagnostic("Loading VRM 1.0...");

            Vrm10Instance candidate = null;
            var activeScene = SceneManager.GetActiveScene();
            var activeSceneWasDirty = activeScene.isDirty;
            try
            {
                candidate = await Vrm10.LoadPathAsync(
                    fullPath,
                    canLoadVrm0X: false,
                    controlRigGenerationOption: ControlRigGenerationOption.None,
                    showMeshes: true,
                    awaitCaller: new ImmediateCaller(),
                    ct: cancellation.Token,
                    springboneRuntime: new Vrm10NopSpringboneRuntime());

                if (_disposed || cancellation.IsCancellationRequested || generation != _loadGeneration)
                {
                    DestroyObject(candidate == null ? null : candidate.gameObject);
                    return false;
                }

                if (candidate == null || candidate.Vrm == null ||
                    !UniVrmAdapter.TryGetHead(candidate, out _))
                {
                    DestroyObject(candidate == null ? null : candidate.gameObject);
                    SetAvatarLoadError("VRM 1.0 avatar or Humanoid head could not be resolved.");
                    return false;
                }

                AdoptAvatar(candidate, fullPath);
                candidate = null;
                return true;
            }
            catch (OperationCanceledException)
            {
                DestroyObject(candidate == null ? null : candidate.gameObject);
                if (!_disposed && generation == _loadGeneration)
                {
                    SetStatusDiagnostic("VRM loading was cancelled.");
                }

                return false;
            }
            catch (Exception exception)
            {
                DestroyObject(candidate == null ? null : candidate.gameObject);
                if (!_disposed && generation == _loadGeneration)
                {
                    SetAvatarLoadError("VRM 1.0 could not be loaded: " + exception.Message);
                }

                return false;
            }
            finally
            {
                RestoreCleanSceneState(activeScene, activeSceneWasDirty);
                if (!_disposed && generation == _loadGeneration)
                {
                    IsLoading = false;
                    if (ReferenceEquals(_loadCancellation, cancellation))
                    {
                        _loadCancellation = null;
                    }
                }

                cancellation.Dispose();
            }
        }

        internal void ClearAvatar()
        {
            RequireNotDisposed();
            CancelPendingLoad();
            ReleaseAvatar();
            AvatarPath = string.Empty;
            _diagnostics.Clear();
            State = VlatPreviewState.NoAvatar;
            _renderDirty = true;
        }

        internal void ResizeView(VlatPreviewView view, float width, float height, float pixelsPerPoint)
        {
            RequireNotDisposed();
            var textureWidth = Mathf.Clamp(
                Mathf.RoundToInt(width * pixelsPerPoint),
                MinimumTextureSize,
                MaximumTextureSize);
            var textureHeight = Mathf.Clamp(
                Mathf.RoundToInt(height * pixelsPerPoint),
                MinimumTextureSize,
                MaximumTextureSize);
            var index = (int)view;
            _targetWidths[index] = textureWidth;
            _targetHeights[index] = textureHeight;
            EnsureTarget(index);
        }

        private void EnsureTarget(int index)
        {
            var textureWidth = _targetWidths[index];
            var textureHeight = _targetHeights[index];
            if (textureWidth < MinimumTextureSize || textureHeight < MinimumTextureSize)
            {
                return;
            }

            var current = _targets[index];
            if (current != null && current.width == textureWidth && current.height == textureHeight)
            {
                return;
            }

            CancelKeyformDrag("Previewのサイズが変わりました。");
            ReleaseTarget(index);
            var target = new RenderTexture(textureWidth, textureHeight, 24, RenderTextureFormat.ARGB32)
            {
                name = "Kakudoll Preview " + (VlatPreviewView)index,
                antiAliasing = 1,
                hideFlags = HideFlags.HideAndDontSave,
            };
            target.Create();
            _targets[index] = target;
            _cameras[index].targetTexture = target;
            _cameras[index].aspect = textureWidth / (float)textureHeight;
            _resourceRecreationCount++;
            _renderDirty = true;
            if (index == (int)VlatPreviewView.Main)
            {
                _vertexSelection.InvalidateProjection();
            }
        }

        internal void SetAngles(VlatPreviewView view, float yaw, float pitch)
        {
            CancelKeyformDrag();
            GetViewState(view).SetAngles(yaw, pitch);
            _renderDirty = true;
            InvalidateSelectionForCamera(view);
        }

        internal void Orbit(VlatPreviewView view, Vector2 delta)
        {
            CancelKeyformDrag();
            GetViewState(view).Orbit(delta);
            _renderDirty = true;
            InvalidateSelectionForCamera(view);
        }

        internal void Pan(VlatPreviewView view, Vector2 delta)
        {
            CancelKeyformDrag();
            GetViewState(view).PanBy(delta);
            _renderDirty = true;
            InvalidateSelectionForCamera(view);
        }

        internal void Zoom(VlatPreviewView view, float wheelDelta)
        {
            CancelKeyformDrag();
            GetViewState(view).Zoom(wheelDelta);
            _renderDirty = true;
            InvalidateSelectionForCamera(view);
        }

        internal void ResetView(VlatPreviewView view)
        {
            CancelKeyformDrag();
            GetViewState(view).Reset();
            _renderDirty = true;
            InvalidateSelectionForCamera(view);
        }

        internal float GetExpressionWeight(int index)
        {
            if (_expressionPreview == null)
            {
                return 0f;
            }

            return _expressionPreview.GetWeight(index);
        }

        internal void SetExpressionWeight(int index, float weight)
        {
            if (_expressionPreview == null || _geometrySelectionEnabled)
            {
                return;
            }

            _expressionPreview.SetWeight(index, weight);
            _evaluationDirty = true;
            _renderDirty = true;
        }

        internal void ResetExpressions()
        {
            if (_expressionPreview == null || _geometrySelectionEnabled)
            {
                return;
            }

            _expressionPreview.ResetWeights();
            _evaluationDirty = true;
            _renderDirty = true;
        }

        internal void SetApplicationEnabled(bool enabled)
        {
            if (_geometrySelectionEnabled)
            {
                _applicationEnabledBeforeGeometry = enabled;
                return;
            }

            _applicationEnabled = enabled;
            if (_applier != null)
            {
                _applier.ApplicationEnabled = enabled;
            }

            _renderDirty = true;
        }

        internal void SetGeometrySelectionEnabled(bool enabled)
        {
            RequireNotDisposed();
            if (_geometrySelectionEnabled == enabled)
            {
                return;
            }

            CancelKeyformDrag();
            KeyformDragEnabled = false;
            _geometrySelectionEnabled = enabled;
            if (enabled)
            {
                _applicationEnabledBeforeGeometry = _applicationEnabled;
                _applicationEnabled = false;
                if (_applier != null)
                {
                    _applier.ApplicationEnabled = false;
                }

                if (_expressionPreview != null)
                {
                    _expressionWeightsBeforeGeometry = _expressionPreview.CaptureWeights();
                    _expressionPreview.ResetWeights();
                }
            }
            else
            {
                _applicationEnabled = _applicationEnabledBeforeGeometry;
                if (_applier != null)
                {
                    _applier.ApplicationEnabled = _applicationEnabled;
                }

                if (_expressionPreview != null && _expressionWeightsBeforeGeometry != null)
                {
                    _expressionPreview.RestoreWeights(_expressionWeightsBeforeGeometry);
                }

                _expressionWeightsBeforeGeometry = null;
            }

            _vertexSelection.SetEnabled(enabled);
            _vertexSelection.InvalidateGeometry();
            _evaluationDirty = true;
            _renderDirty = true;
        }

        internal void SetVertexSelectionTarget(int index)
        {
            CancelKeyformDrag("選択Rendererが切り替わりました。");
            _vertexSelection.SetTarget(index);
            RefreshVertexSelection();
        }

        internal void SetVertexSelectionTool(VlatVertexSelectionTool tool)
        {
            _vertexSelection.SetTool(tool);
        }

        internal void SetVertexVisibilityMode(VlatVertexVisibilityMode mode)
        {
            _vertexSelection.SetVisibilityMode(mode);
        }

        internal void SetVertexBrushRadius(float radius)
        {
            _vertexSelection.SetBrushRadius(radius);
        }

        internal void SetVertexSoftRadius(float radius)
        {
            _vertexSelection.SetSoftRadius(radius);
        }

        internal void SetVertexFalloff(VlatSoftSelectionFalloff falloff)
        {
            _vertexSelection.SetFalloff(falloff);
        }

        internal void BeginVertexSelection(
            Vector2 screenPosition,
            VlatVertexSelectionOperation operation)
        {
            _vertexSelection.BeginGesture(screenPosition, operation);
        }

        internal void UpdateVertexSelection(Vector2 screenPosition)
        {
            _vertexSelection.UpdateGesture(screenPosition);
        }

        internal void EndVertexSelection(Vector2 screenPosition)
        {
            _vertexSelection.EndGesture(screenPosition);
        }

        internal void CancelVertexSelection()
        {
            _vertexSelection.CancelGesture();
        }

        internal void ClearVertexSelection()
        {
            _vertexSelection.ClearSelection();
        }

        internal bool RenderIfNeeded()
        {
            RequireNotDisposed();
            ObserveFrameChanges();
            if (!_renderDirty || _avatar == null)
            {
                return false;
            }

            if (_drag != null) return RenderDrag();

            var renderStarted = Stopwatch.GetTimestamp();
            var rebuildStarted = renderStarted;
            var evaluationTicks = 0L;
            var renderTicks = 0L;
            var completed = false;
            try
            {
                using var lighting = new VlatPreviewLightingScope(_previewScene);
                EnsureEvaluation();
                // 拒否済みrigを基準形状として描くこともnative errorになるため、描画前に中止する。
                if (State == VlatPreviewState.VLatUnavailable)
                    foreach (var target in _vertexSelection.Targets)
                        if (target.Renderer is SkinnedMeshRenderer skinned && skinned != null && skinned.enabled && !VlatKeyformPreview.HasMatchingBones(skinned))
                            throw new InvalidOperationException("Bone参照とbindposeが不整合です。Avatarを再読込してください。");
                _lastRebuildMilliseconds = TicksToMilliseconds(Stopwatch.GetTimestamp() - rebuildStarted);
                for (var index = 0; index < ViewCount; index++)
                {
                    var target = _targets[index];
                    if (target == null)
                    {
                        continue;
                    }

                    ConfigureCamera(index);
                    var evaluationStart = Stopwatch.GetTimestamp();
                    ApplyVlatAngle(index);
                    if (index == (int)VlatPreviewView.Main && KeyformDragEnabled && _keyformPreview != null && _keyformPreview.IsAvailable)
                        _vertexSelection.PrepareMoveOverlay(_cameras[index]);
                    UpdateNormalOverlay();
                    evaluationTicks += Stopwatch.GetTimestamp() - evaluationStart;
                    var renderStart = Stopwatch.GetTimestamp();
                    _cameras[index].Render();
                    renderTicks += Stopwatch.GetTimestamp() - renderStart;
                }

                RefreshVertexSelection();
                _renderDirty = false;
                completed = true;
            }
            catch (Exception exception)
            {
                ReleaseEvaluation();
                State = VlatPreviewState.VLatUnavailable;
                SetInfrastructureError("Preview rendering failed: " + exception.Message);
                // 失敗後は基準形状に戻し、次の明示操作/document更新で再描画する。
                _renderDirty = false;
                ClearTargets();
            }
            finally
            {
                var restoreStart = Stopwatch.GetTimestamp();
                try
                {
                    ConfigureCamera((int)VlatPreviewView.Main);
                    ApplyVlatAngle((int)VlatPreviewView.Main);
                }
                catch (Exception exception)
                {
                    ReleaseEvaluation();
                    State = VlatPreviewState.VLatUnavailable;
                    SetInfrastructureError("Preview state restore failed: " + exception.Message);
                    ClearTargets();
                    completed = false;
                }
                evaluationTicks += Stopwatch.GetTimestamp() - restoreStart;
                _lastEvaluationMilliseconds = TicksToMilliseconds(evaluationTicks);
                _lastRenderOnlyMilliseconds = TicksToMilliseconds(renderTicks);
                _lastRenderMilliseconds = TicksToMilliseconds(Stopwatch.GetTimestamp() - renderStarted);
                _renderCount++;
                _averageRenderMilliseconds +=
                    (_lastRenderMilliseconds - _averageRenderMilliseconds) / _renderCount;
            }
            return completed;
        }

        private void ClearTargets()
        {
            var previous = RenderTexture.active;
            try
            {
                for (var i = 0; i < ViewCount; i++)
                {
                    if (_targets[i] == null) continue;
                    RenderTexture.active = _targets[i];
                    GL.Clear(true, true, _cameras[i].backgroundColor);
                }
            }
            finally { RenderTexture.active = previous; }
        }

        /// <summary>Preview Sceneと所有するAvatar・Mesh・Camera・RTを解放します。</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CancelPendingLoad();
            ReleaseNormalOverlay();
            ReleaseAvatar();
            _vertexSelection.Dispose();
            for (var index = 0; index < ViewCount; index++)
            {
                ReleaseTarget(index);
            }

            if (_previewScene.IsValid())
            {
                EditorSceneManager.ClosePreviewScene(_previewScene);
            }
        }

        private void CreateEnvironment()
        {
            for (var index = 0; index < ViewCount; index++)
            {
                var cameraObject = new GameObject("Kakudoll Preview Camera " + index)
                {
                    hideFlags = HideFlags.HideAndDontSave,
                };
                var camera = cameraObject.AddComponent<Camera>();
                camera.cameraType = CameraType.Preview;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.12f, 0.12f, 0.12f, 1f);
                camera.fieldOfView = 30f;
                camera.nearClipPlane = 0.01f;
                camera.farClipPlane = 1000f;
                camera.enabled = false;
                camera.scene = _previewScene;
                camera.renderingPath = RenderingPath.Forward;
                camera.cullingMask = ~0;
                _cameras[index] = camera;
                SceneManager.MoveGameObjectToScene(cameraObject, _previewScene);
                camera.overrideSceneCullingMask =
                    EditorSceneManager.GetSceneCullingMask(_previewScene);
            }

            var lightObject = new GameObject("Kakudoll Preview Key Light")
            {
                hideFlags = HideFlags.HideAndDontSave,
            };
            var light = lightObject.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.1f;
            light.transform.rotation = Quaternion.Euler(35f, 135f, 0f);
            SceneManager.MoveGameObjectToScene(lightObject, _previewScene);

            var fillObject = new GameObject("Kakudoll Preview Fill Light")
            {
                hideFlags = HideFlags.HideAndDontSave,
            };
            var fill = fillObject.AddComponent<Light>();
            fill.type = LightType.Directional;
            fill.intensity = 0.55f;
            fill.transform.rotation = Quaternion.Euler(20f, -45f, 0f);
            SceneManager.MoveGameObjectToScene(fillObject, _previewScene);
        }

        internal void AdoptAvatar(Vrm10Instance candidate, string path)
        {
            if (candidate == null)
            {
                throw new ArgumentNullException(nameof(candidate));
            }

            ReleaseAvatar();
            _avatar = candidate;
            _avatar.gameObject.hideFlags = HideFlags.HideAndDontSave;
            _avatar.UpdateType = Vrm10Instance.UpdateTypes.None;
            if (_avatar.gameObject.scene != _previewScene)
            {
                SceneManager.MoveGameObjectToScene(_avatar.gameObject, _previewScene);
            }

            AvatarPath = path;
            _expressionPreview = new VlatEditorExpressionPreview(_avatar);
            _vertexSelection.SetAvatar(_avatar.transform);
            _vertexSelection.SetEnabled(_geometrySelectionEnabled);
            if (_geometrySelectionEnabled)
            {
                _expressionWeightsBeforeGeometry = _expressionPreview.CaptureWeights();
                _expressionPreview.ResetWeights();
            }
            State = VlatPreviewState.AvatarOnly;
            FrameAvatar();
            for (var index = 0; index < ViewCount; index++)
            {
                EnsureTarget(index);
            }

            _evaluationDirty = true;
            _renderDirty = true;
            _diagnostics.Clear();
            RenderIfNeeded();
        }

        private void FrameAvatar()
        {
            var renderers = _avatar.GetComponentsInChildren<Renderer>(true);
            _rendererCount = renderers.Length;
            var hasBounds = false;
            var bounds = new Bounds(_avatar.transform.position, Vector3.one);
            for (var index = 0; index < renderers.Length; index++)
            {
                if (!renderers[index].enabled)
                {
                    continue;
                }

                if (!hasBounds)
                {
                    bounds = renderers[index].bounds;
                    hasBounds = true;
                }
                else
                {
                    bounds.Encapsulate(renderers[index].bounds);
                }
            }

            _frameCenter = hasBounds ? bounds.center : _avatar.transform.position + Vector3.up;
            var radius = hasBounds ? Mathf.Max(bounds.extents.magnitude, 0.1f) : 1f;
            var distance = radius / Mathf.Tan(15f * Mathf.Deg2Rad) * 1.05f;
            for (var index = 0; index < ViewCount; index++)
            {
                _views[index].SetFramingDistance(distance);
            }
        }

        private void ConfigureCamera(int index)
        {
            var view = _views[index];
            var keyformFrame = _document != null && _document.KeyformGroups.Count != 0 && _head != null;
            var rotation = keyformFrame ? _head.rotation : Quaternion.identity;
            var target = (keyformFrame ? _head.position : _frameCenter) +
                rotation * new Vector3(view.Pan.x, view.Pan.y, 0f);
            var orbit = Quaternion.Euler(-view.Pitch, view.Yaw, 0f);
            var cameraTransform = _cameras[index].transform;
            cameraTransform.position = target + rotation * (orbit * new Vector3(0f, 0f, view.Distance));
            cameraTransform.rotation = Quaternion.LookRotation(target - cameraTransform.position, rotation * Vector3.up);
        }

        private void EnsureEvaluation()
        {
            if (!_evaluationDirty)
            {
                return;
            }

            using var phase = VlatEditorProfiling.Measure(VlatEditorPhase.PreviewEvaluate);
            ReleaseEvaluation();
            _evaluationDirty = false;
            _diagnostics.Clear();
            if (_expressionPreview != null)
            {
                _expressionPreview.Apply();
            }

            if (_avatar == null)
            {
                State = VlatPreviewState.NoAvatar;
                return;
            }

            if (_document == null)
            {
                State = VlatPreviewState.AvatarOnly;
                return;
            }

            var pack = CreateEvaluationSnapshot(_document);
            if (!pack.Success)
            {
                State = VlatPreviewState.VLatUnavailable;
                AddPackDiagnostics(pack.Diagnostics);
                return;
            }

            try
            {
                using (VlatEditorProfiling.Measure(VlatEditorPhase.PreviewResolve))
                    BindingReport = UniVrmAdapter.Resolve(_avatar.transform, pack.Document);
                _vertexSelection.SetBindingReport(BindingReport);
            }
            catch (Exception exception)
            {
                BindingReport = null;
                _vertexSelection.SetBindingReport(null);
                _diagnostics.Add("Kakudoll selection binding unavailable: " + exception.Message);
            }

            UniVrmAdapter.TryGetHead(_avatar, out _head);
            if (pack.Document.KeyformGroups.Count != 0)
            {
                if (_selectedKeyformGroup < 0)
                {
                    State = VlatPreviewState.AvatarOnly;
                    _diagnostics.Add("KeyformGroupを選択すると補正をプレビューします。");
                    return;
                }
                try
                {
                    if (_head == null) throw new ArgumentException("Humanoid Headが見つかりません。");
                    if (_selectedKeyformGroup >= pack.Document.KeyformGroups.Count || BindingReport == null)
                        throw new ArgumentException("KeyformGroupまたはMeshBindingが見つかりません。");
                    var group = _document.KeyformGroups[_selectedKeyformGroup];
                    using (VlatEditorProfiling.Measure(VlatEditorPhase.PreviewKeyformBuild))
                    _keyformPreview = new VlatKeyformPreview(pack, _avatar.transform, group,
                        _document.Metadata.MeshBindings[group.MeshBinding], BindingReport);
                    State = VlatPreviewState.AvatarWithVLat;
                    _diagnostics.Add("Editor CPU Keyform Preview / bind-mesh-local / position only / GPUとの等価性は未検証。");
                }
                catch (Exception exception)
                {
                    State = VlatPreviewState.VLatUnavailable;
                    _diagnostics.Add("Keyform Preview Binding不正: " + exception.Message);
                }
                if (State == VlatPreviewState.AvatarWithVLat) BuildAppearancePreview(pack);
                return;
            }

            if (pack.Document.AppearanceTracks.Count != 0)
            {
                if (_head == null)
                {
                    State = VlatPreviewState.VLatUnavailable;
                    _diagnostics.Add("Humanoid Headが見つからないため、外観トラックをプレビューできません。");
                    return;
                }
                State = VlatPreviewState.AvatarWithVLat;
                BuildAppearancePreview(pack);
                return;
            }

            if (pack.Document.Layers.Count == 0)
            {
                State = VlatPreviewState.AvatarOnly;
                _diagnostics.Add(
                    "Kakudoll not applicable: document has no layers; baseline avatar preview continues.");
                return;
            }

            if (!UniVrmAdapter.TryGetHead(_avatar, out var head))
            {
                State = VlatPreviewState.AvatarLoadError;
                SetInfrastructureError("VRM 1.0 Humanoid head could not be resolved during preview evaluation.");
                return;
            }

            _vlatTextures = LoadTextures(_document);
            _applier = _avatar.gameObject.AddComponent<VlatApplier>();
            _applier.hideFlags = HideFlags.HideAndDontSave;
            _applier.DebugAngleOverrideEnabled = true;
            var result = _applier.Initialize(
                _avatar.transform,
                head,
                _cameras[(int)VlatPreviewView.Main],
                pack.Document,
                pack.Buffers,
                _vlatTextures);
            _applier.ApplicationEnabled = _applicationEnabled;
            BindingReport = result.BindingReport;
            _vertexSelection.SetBindingReport(BindingReport);
            for (var index = 0; index < result.Diagnostics.Count; index++)
            {
                var diagnostic = result.Diagnostics[index];
                _vlatDiagnostics.Add(diagnostic);
                _diagnostics.Add(
                    (result.Success ? "Kakudoll diagnostic " : "Kakudoll not applicable ") +
                    diagnostic.Path + ": " + diagnostic.Message);
            }

            if (!result.Success)
            {
                State = VlatPreviewState.VLatUnavailable;
                DestroyObject(_applier);
                _applier = null;
                return;
            }

            State = VlatPreviewState.AvatarWithVLat;
        }

        private Texture[] LoadTextures(VlatAuthoringDocument document)
        {
            var textures = new Texture[document.Textures.Count];
            // Runtimeと同じ安全モードのアクセス範囲と上限で読み、デコード前に寸法を確認する。
            var policy = VlatFileAccessPolicy.Default;
            var budget = new VlatTextureBudget(policy.Limits);
            for (var index = 0; index < document.Textures.Count; index++)
            {
                var definition = document.Textures[index];
                try
                {
                    byte[] bytes;
                    string error;
                    if (definition.IsEmbedded)
                    {
                        bytes = definition.EmbeddedBytes;
                    }
                    else
                    {
                        if (string.IsNullOrWhiteSpace(document.SourcePath))
                        {
                            throw new InvalidDataException("External texture requires a saved document path.");
                        }

                        string texturePath;
                        if (!VlatExternalFiles.TryResolve(document.SourcePath, definition.Uri, policy, out texturePath, out error) ||
                            !VlatExternalFiles.TryReadAllBytes(texturePath, policy.Limits.MaxTextureEncodedBytes, out bytes, out error))
                        {
                            throw new InvalidDataException(error);
                        }
                    }

                    if (bytes == null || bytes.Length == 0)
                    {
                        throw new InvalidDataException("Texture bytes are empty.");
                    }

                    if (!budget.TryReserve(bytes, out error))
                    {
                        throw new InvalidDataException(error);
                    }

                    var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false)
                    {
                        name = string.IsNullOrWhiteSpace(definition.Name)
                            ? "Kakudoll Preview Texture " + index
                            : definition.Name,
                        hideFlags = HideFlags.HideAndDontSave,
                    };
                    if (!ImageConversion.LoadImage(texture, bytes, true))
                    {
                        DestroyObject(texture);
                        throw new InvalidDataException("Texture image format is unsupported.");
                    }

                    textures[index] = texture;
                }
                catch (Exception exception)
                {
                    _diagnostics.Add("Kakudoll preview texture[" + index + "]: " + exception.Message);
                }
            }

            return textures;
        }

        private void ObserveFrameChanges()
        {
            if (_avatar == null) return;
            if (_head == null) UniVrmAdapter.TryGetHead(_avatar, out _head);
            var rootMatrix = _avatar.transform.localToWorldMatrix;
            var headMatrix = _head == null ? Matrix4x4.identity : _head.localToWorldMatrix;
            if (rootMatrix != _observedRootMatrix || headMatrix != _observedHeadMatrix ||
                (_keyformPreview != null && !_keyformPreview.IsAvailable))
            {
                _observedRootMatrix = rootMatrix;
                _observedHeadMatrix = headMatrix;
                _renderDirty = true;
                _vertexSelection.InvalidateProjection();
            }
        }

        private void BuildAppearancePreview(VlatAuthoringPackResult pack)
        {
            if (pack.Document.AppearanceTracks.Count == 0 || BindingReport == null) return;
            var renderers = new Renderer[BindingReport.Count];
            for (var i = 0; i < renderers.Length; i++) renderers[i] = BindingReport[i].IsSuccess ? BindingReport[i].Renderer : null;
            _appearancePreview = new VlatAppearanceBinder();
            try
            {
                using (VlatEditorProfiling.Measure(VlatEditorPhase.PreviewKeyformBuild))
                    _appearancePreview.Initialize(pack.Document.AppearanceTracks, renderers, null, _documentTextures, VlatValidator.SumsDiscreteByValue(pack.Document.Metadata?.Version));
            }
            catch (ArgumentException exception)
            {
                _appearancePreview = null;
                State = VlatPreviewState.VLatUnavailable;
                _diagnostics.Add("外観トラックのPreviewを作れません: " + exception.Message);
                return;
            }
            _appearancePreview.SetMask(_appearanceBypass);
            foreach (var diagnostic in _appearancePreview.Diagnostics)
            {
                _vlatDiagnostics.Add(diagnostic);
                _diagnostics.Add("外観トラック " + diagnostic.Path + ": " + diagnostic.Message);
            }
            _diagnostics.Add("Editor CPU 外観Preview / Runtimeと同じ適用器（MaterialPropertyBlock・Material差し替え・Renderer.enabled）。");
        }

        /// <summary>外観トラックの再現度（適用先ごと）。Previewがなければ空。</summary>
        internal IReadOnlyList<AppearanceChannelSupport> AppearanceSupport =>
            _appearancePreview != null ? _appearancePreview.Support : (IReadOnlyList<AppearanceChannelSupport>)Array.Empty<AppearanceChannelSupport>();

        /// <summary>外観Previewの評価器（Window表示用）。なければnull。</summary>
        internal VLat.Core.Evaluation.AppearanceEvaluator AppearanceEvaluator => _appearancePreview?.Evaluator;

        /// <summary>
        /// 比較用に一部のトラックを一時的に外します（include[i]=falseで外す）。保存データ・Undo・dirtyは変えません。nullで解除。
        /// </summary>
        internal void SetAppearanceBypass(IReadOnlyList<bool> include)
        {
            if (SameMask(_appearanceBypass, include)) return;
            _appearanceBypass = include == null ? null : new List<bool>(include).ToArray();
            _appearancePreview?.SetMask(_appearanceBypass);
            _renderDirty = true;
        }

        private static bool SameMask(bool[] current, IReadOnlyList<bool> next)
        {
            if (current == null || next == null) return current == null && next == null;
            if (current.Length != next.Count) return false;
            for (var i = 0; i < current.Length; i++) if (current[i] != next[i]) return false;
            return true;
        }

        private void ApplyVlatAngle(int index)
        {
            if (_appearancePreview != null && _keyformPreview == null)
            {
                if (_head == null) throw new InvalidOperationException("Humanoid Headが失われました。");
                var local = _head.InverseTransformPoint(_cameras[index].transform.position);
                if (!AngleEvaluator.TryCalculateAngles(new Float3(local.x, local.y, local.z), _document?.Metadata?.ToViewFrame(), out var angles))
                    throw new InvalidOperationException("カメラのHead-local方向を評価できません。");
                _evaluatedYaws[index] = angles.Yaw;
                _evaluatedPitches[index] = angles.Pitch;
            }
            if (_keyformPreview != null)
            {
                if (_head == null) throw new InvalidOperationException("Humanoid Headが失われました。");
                var local = _head.InverseTransformPoint(_cameras[index].transform.position);
                if (!AngleEvaluator.TryCalculateAngles(new Float3(local.x, local.y, local.z), _document?.Metadata?.ToViewFrame(), out var angles))
                    throw new InvalidOperationException("カメラのHead-local方向を評価できません。");
                _evaluatedYaws[index] = angles.Yaw;
                _evaluatedPitches[index] = angles.Pitch;
                if (KeyformDragEnabled && _geometrySelectionEnabled && index == 0 && _editingKey >= 0)
                    _keyformPreview.ApplyKey(_editingKey);
                else _keyformPreview.Apply(angles.Yaw, angles.Pitch, _applicationEnabled || KeyformDragEnabled);
                for (var key = 0; key < _keyformPreview.KeyCount; key++)
                    _keyformWeights[index, key] = _keyformPreview.GetWeight(key);
            }
            if (_appearancePreview != null)
            {
                if (_applicationEnabled) _appearancePreview.Apply(_evaluatedYaws[index], _evaluatedPitches[index]);
                else _appearancePreview.ResetToBase();
            }
            if (_applier == null || !_applier.IsInitialized) return;
            _applier.DebugYaw = _views[index].Yaw;
            _applier.DebugPitch = _views[index].Pitch;
            _applier.EvaluateNow();
        }

        private void AddPackDiagnostics(IReadOnlyList<VlatDiagnostic> diagnostics)
        {
            for (var index = 0; index < diagnostics.Count; index++)
            {
                var diagnostic = diagnostics[index];
                _diagnostics.Add(
                    "Kakudoll not applicable " + diagnostic.Path + ": " + diagnostic.Message);
            }
        }

        private void ReleaseAvatar()
        {
            ReleaseEvaluation();
            if (_expressionPreview != null)
            {
                _expressionPreview.Dispose();
                _expressionPreview = null;
            }

            _expressionWeightsBeforeGeometry = null;
            _vertexSelection.SetAvatar(null);

            _rendererCount = 0;
            _head = null;
            if (_avatar != null)
            {
                DestroyObject(_avatar.gameObject);
                _avatar = null;
            }

            State = VlatPreviewState.NoAvatar;

            for (var index = 0; index < ViewCount; index++)
            {
                ReleaseTarget(index);
            }
        }

        private void ReleaseEvaluation()
        {
            CancelKeyformDrag();
            _keyformPreview?.Dispose();
            _keyformPreview = null;
            _appearancePreview?.Dispose();
            _appearancePreview = null;
            Array.Clear(_keyformWeights, 0, _keyformWeights.Length);
            Array.Clear(_evaluatedYaws, 0, _evaluatedYaws.Length);
            Array.Clear(_evaluatedPitches, 0, _evaluatedPitches.Length);
            if (_applier != null)
            {
                DestroyObject(_applier);
                _applier = null;
            }

            for (var index = 0; index < _vlatTextures.Length; index++)
            {
                DestroyObject(_vlatTextures[index]);
            }

            _vlatTextures = Array.Empty<Texture>();
            BindingReport = null;
            _vertexSelection.SetBindingReport(null);
            _vertexSelection.InvalidateGeometry();
            _vlatDiagnostics.Clear();
        }

        private void RefreshVertexSelection()
        {
            if (!_geometrySelectionEnabled || KeyformDragEnabled || _avatar == null)
            {
                return;
            }

            var index = (int)VlatPreviewView.Main;
            if (_targetWidths[index] <= 0 || _targetHeights[index] <= 0)
            {
                return;
            }

            ConfigureCamera(index);
            _vertexSelection.Refresh(
                _cameras[index],
                _targetWidths[index],
                _targetHeights[index]);
        }

        private void InvalidateSelectionForCamera(VlatPreviewView view)
        {
            if (view == VlatPreviewView.Main)
            {
                _vertexSelection.InvalidateProjection();
            }
        }

        private void ReleaseTarget(int index)
        {
            var target = _targets[index];
            if (target == null)
            {
                return;
            }

            if (_cameras[index] != null)
            {
                _cameras[index].targetTexture = null;
            }

            target.Release();
            DestroyObject(target);
            _targets[index] = null;
        }

        private int CountRenderTextures()
        {
            var count = 0;
            for (var index = 0; index < _targets.Length; index++)
            {
                if (_targets[index] != null)
                {
                    count++;
                }
            }

            return count;
        }

        private string GetStateSummary()
        {
            switch (State)
            {
                case VlatPreviewState.AvatarOnly:
                    return "Avatar loaded / Kakudoll not applied";
                case VlatPreviewState.AvatarWithVLat:
                    if (KeyformDragEnabled && _keyformPreview != null)
                        return "Keyform 2D編集 / Mainは選択キー固定 / Sub A・Bは確定済みYaw補間 / 表情は中立";
                    if (!_applicationEnabled)
                    {
                        return "Avatar loaded / Kakudoll applied / Before (application disabled)";
                    }

                    if (_keyformPreview == null && _appearancePreview != null)
                        return "外観トラック / yaw-smoothstep / Main " + _evaluatedYaws[0].ToString("F1") + "° / Sub A " +
                            _evaluatedYaws[1].ToString("F1") + "° / Sub B " + _evaluatedYaws[2].ToString("F1") + "°";
                    if (_keyformPreview != null)
                        return "Keyform 補間 / yaw-smoothstep / " + GetKeyformBlendSummary(0) +
                            " / " + GetKeyformBlendSummary(1) + " / " + GetKeyformBlendSummary(2);
                    return _applier != null && _applier.IsInitialized
                        ? "Avatar loaded / Kakudoll applied / active bands " + _applier.ActiveBandCount +
                            " / applied modifiers " + _applier.AppliedModifierCount
                        : "Avatar loaded / Kakudoll applied";
                case VlatPreviewState.VLatUnavailable:
                    return "Avatar loaded / Kakudoll not applicable / rebind required";
                case VlatPreviewState.AvatarLoadError:
                    return "Avatar load error";
                default:
                    return "No avatar loaded";
            }
        }

        // UIのevent-driven refresh時だけ文字列化し、補間/Camera render中は数値bufferだけを更新する。
        private string GetKeyformBlendSummary(int view)
        {
            var summary = ((VlatPreviewView)view) + " Head yaw " + _evaluatedYaws[view].ToString("F1") + "°";
            var sum = 0d;
            for (var key = 0; key < _keyformPreview.KeyCount; key++)
            {
                var weight = _keyformWeights[view, key];
                sum += weight;
                if (weight > 0d) summary += " k" + key + "=" + weight.ToString("F3");
            }
            return summary + " base=" + Math.Max(0d, 1d - sum).ToString("F3");
        }

        private void SetStatusDiagnostic(string message)
        {
            _diagnostics.Clear();
            _diagnostics.Add(message);
            _renderDirty = true;
        }

        private void SetAvatarLoadError(string message)
        {
            State = VlatPreviewState.AvatarLoadError;
            SetInfrastructureError(message);
        }

        private void SetInfrastructureError(string message)
        {
            _diagnostics.Clear();
            _diagnostics.Add("ERROR: " + message);
            _renderDirty = true;
        }

        private void CancelPendingLoad()
        {
            _loadGeneration++;
            if (_loadCancellation != null)
            {
                _loadCancellation.Cancel();
                _loadCancellation = null;
            }

            IsLoading = false;
        }

        private void RequireNotDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(VlatPreviewController));
            }
        }

        private static void DestroyObject(Object target)
        {
            if (target == null)
            {
                return;
            }

            if (Application.isPlaying)
            {
                Object.Destroy(target);
            }
            else
            {
                Object.DestroyImmediate(target);
            }
        }

        private static void RestoreCleanSceneState(Scene scene, bool wasDirty)
        {
            if (wasDirty || !scene.IsValid() || !scene.isDirty || ClearSceneDirtinessMethod == null)
            {
                return;
            }

            ClearSceneDirtinessMethod.Invoke(null, new object[] { scene });
        }

        private static double TicksToMilliseconds(long ticks)
        {
            return ticks * 1000.0 / Stopwatch.Frequency;
        }
    }
}
