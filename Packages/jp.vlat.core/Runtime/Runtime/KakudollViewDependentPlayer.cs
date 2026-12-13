using System;
using System.Collections.Generic;
using System.IO;
using UniVRM10;
using UnityEngine;
using UnityEngine.Rendering;
using VLat.Core.Evaluation;
using VLat.Core.Model;
using VLat.Core.Validation;
using VLat.Core.Serialization;

namespace VLat.Runtime
{
    /// <summary>視点の取り方。</summary>
    public enum KakudollViewMode
    {
        /// <summary>評価用Camera 1台の視点で、形状と外観をLateUpdateで決めます（全Cameraに同じ結果）。</summary>
        SingleCamera,

        /// <summary>
        /// 外観トラックをCameraごとに描画直前で決めます。形状（BlendShape）はSkinningが1フレーム1回のため、
        /// 評価用Cameraの視点のままです（per-cameraの形状はGPU Runtimeを使います）。
        /// </summary>
        PerCameraAppearance,
    }

    /// <summary>
    /// 一般Unity向けのCPU Runtimeです。v0.2/v0.3文書のKeyform（BlendShapeとして適用）と外観トラックを再生します。
    /// VRChatでは動きません（実行時C#が必要）。v0.1文書は<see cref="VlatApplier"/>を使います。
    /// </summary>
    /// <summary>NDMFのビルドで、このPlayerの文書をどのRuntimeで再生するか（一般Unity。VRChat向けのビルドではKakudollを含めません）。</summary>
    public enum KakudollBuildRuntime
    {
        /// <summary>このPlayer（CPU Runtime、BlendShapeとMaterialPropertyBlock）のまま。</summary>
        Cpu,

        /// <summary>GPU Runtime（Compilerの生成物とKakudollGpuRenderer）に置き換えます。</summary>
        Gpu,
    }

    [AddComponentMenu("Kakudoll/View-Dependent Player (CPU)")]
    [DisallowMultipleComponent]
    public sealed class KakudollViewDependentPlayer : MonoBehaviour
    {
        [SerializeField] private Vrm10Instance _vrmInstance;
        [SerializeField, Tooltip("VRMでないアバターのとき: meshBindingsの階層パスの基準")] private Transform _avatarRoot;
        [SerializeField, Tooltip("VRMでないアバターのとき: 視点の基準にする頭部")] private Transform _headOverride;
        [SerializeField] private Camera _evaluationCamera;
        [SerializeField, Tooltip(".vlat.json の絶対パスか StreamingAssets からの相対パス。Editor では Assets/、Packages/ も使用できます。")] private string _documentPath = string.Empty;
        [SerializeField] private bool _loadOnStart;
        [SerializeField] private KakudollViewMode _viewMode = KakudollViewMode.SingleCamera;
        [SerializeField] private bool _applicationEnabled = true;
        [SerializeField, Tooltip("slotを隠すShader。ビルドに含めるため参照しておきます。")] private Shader _hiddenShader;
        [SerializeField, Tooltip("文書のtexturesと同じ順のTexture（textureトラック、v0.4）。ビルドに含めるため、実行時にファイルを読む代わりに使います。")]
        private Texture[] _textures = Array.Empty<Texture>();
        [SerializeField, Tooltip("NDMFのビルド（一般Unity）で使うRuntime")] private KakudollBuildRuntime _buildRuntime = KakudollBuildRuntime.Cpu;
        [SerializeField] private float _currentYaw;
        [SerializeField] private float _currentPitch;

        private Transform _head;
        private VlatDocument _document;
        private KeyformBlendShapeDriver _keyform;
        private VlatAppearanceBinder _appearance;
        private VlatRuntimeDiagnostic[] _diagnostics = Array.Empty<VlatRuntimeDiagnostic>();
        private bool _initialized;
        private bool _cameraHooks;

        /// <summary>初期化済みかどうか。</summary>
        public bool IsInitialized => _initialized;

        /// <summary>直近の評価Yaw（度）。</summary>
        public float CurrentYaw => _currentYaw;

        /// <summary>NDMFのビルド（一般Unity）で使うRuntime。</summary>
        public KakudollBuildRuntime BuildRuntime
        {
            get => _buildRuntime;
            set => _buildRuntime = value;
        }

        /// <summary>文書のパス（絶対、StreamingAssetsからの相対、Editorでは Assets/・Packages/ から始まるプロジェクトのパスも使えます）。</summary>
        public string DocumentPath
        {
            get => _documentPath;
            set => _documentPath = value ?? string.Empty;
        }

        /// <summary>VRM 1.0のアバター（設定されていれば）。</summary>
        public Vrm10Instance VrmInstance => _vrmInstance;

        /// <summary>VRMでないアバターのときのmeshBindingsの基準（設定されていれば）。</summary>
        public Transform AvatarRootOverride => _avatarRoot;

        /// <summary>VRMでないアバターのときの頭部（設定されていれば）。</summary>
        public Transform HeadOverride => _headOverride;

        /// <summary>最後に評価したPitch（度、視点が上が正）。</summary>
        public float CurrentPitch => _currentPitch;

        /// <summary>文書のtexturesと同じ順のTexture。Initializeの前に設定します（v0.4のtextureトラック）。</summary>
        public Texture[] Textures
        {
            get => _textures;
            set => _textures = value ?? Array.Empty<Texture>();
        }

        /// <summary>初期化時の診断。</summary>
        public IReadOnlyList<VlatRuntimeDiagnostic> Diagnostics => _diagnostics;

        /// <summary>外観の適用器（再現度の確認やマスクに使います）。未初期化ならnull。</summary>
        public VlatAppearanceBinder Appearance => _appearance;

        /// <summary>VRMでないアバターを読み込み時に使う設定（デモ・自動試験用）。</summary>
        /// <param name="avatarRoot">meshBindingsの階層パスの基準。</param>
        /// <param name="head">視点の基準にする頭部。</param>
        /// <param name="evaluationCamera">評価用Camera。</param>
        /// <param name="documentPath">.vlat.jsonのパス（StreamingAssetsからの相対も可）。</param>
        public void ConfigureLoadOnStart(Transform avatarRoot, Transform head, Camera evaluationCamera, string documentPath)
        {
            _avatarRoot = avatarRoot;
            _headOverride = head;
            _evaluationCamera = evaluationCamera;
            _documentPath = documentPath;
            _loadOnStart = true;
        }

        /// <summary>視点の取り方。</summary>
        public KakudollViewMode ViewMode
        {
            get => _viewMode;
            set { _viewMode = value; UpdateCameraHooks(); }
        }

        /// <summary>falseにすると元の見た目へ戻します（生成物は保持）。</summary>
        public bool ApplicationEnabled
        {
            get => _applicationEnabled;
            set
            {
                _applicationEnabled = value;
                if (!value) ResetToBase();
            }
        }

        /// <summary>VRM 1.0インスタンスとファイルから初期化します。</summary>
        /// <param name="instance">読み込み済みのVRM 1.0。</param>
        /// <param name="evaluationCamera">評価用Camera。</param>
        /// <param name="jsonPath">.vlat.jsonのパス。</param>
        /// <returns>初期化できたかどうか（詳細は<see cref="Diagnostics"/>）。</returns>
        public bool InitializeFromFile(Vrm10Instance instance, Camera evaluationCamera, string jsonPath)
        {
            Release();
            var diagnostics = new List<VlatRuntimeDiagnostic>();
            var load = VlatSerializer.Load(jsonPath);
            foreach (var d in load.Diagnostics)
                diagnostics.Add(new VlatRuntimeDiagnostic(d.Severity == VLat.Core.Validation.VlatDiagnosticSeverity.Error
                    ? VlatRuntimeDiagnosticSeverity.Error : VlatRuntimeDiagnosticSeverity.Warning, d.Path, d.Message));
            if (!load.Success || instance == null || !UniVrmAdapter.TryGetHead(instance, out var head))
            {
                if (load.Success) diagnostics.Add(Error("$", "VRM 1.0のHumanoid Headが見つかりません。"));
                return Fail(diagnostics);
            }
            _vrmInstance = instance;
            return InitializeInternal(instance.transform, head, evaluationCamera, load.Document, load.Buffers, diagnostics);
        }

        /// <summary>任意のアバタールート・頭部・Cameraと検証済み文書から初期化します。</summary>
        /// <param name="avatarRoot">meshBindingsの階層パスの基準。</param>
        /// <param name="head">視点をローカル化する頭部Transform。</param>
        /// <param name="evaluationCamera">評価用Camera。</param>
        /// <param name="document">v0.2またはv0.3の文書。</param>
        /// <param name="buffers">document.buffersと同じ順序のバイナリ。</param>
        /// <returns>初期化できたかどうか（詳細は<see cref="Diagnostics"/>）。</returns>
        public bool Initialize(Transform avatarRoot, Transform head, Camera evaluationCamera, VlatDocument document,
            IReadOnlyList<byte[]> buffers)
        {
            Release();
            var diagnostics = new List<VlatRuntimeDiagnostic>();
            var validation = VLat.Core.Validation.VlatValidator.Validate(document, buffers);
            foreach (var d in validation)
                if (d.Severity == VLat.Core.Validation.VlatDiagnosticSeverity.Error) diagnostics.Add(Error(d.Path, d.Message));
            if (diagnostics.Count != 0) return Fail(diagnostics);
            return InitializeInternal(avatarRoot, head, evaluationCamera, document, buffers, diagnostics);
        }

        /// <summary>現在の評価用Cameraで1回評価して適用します。</summary>
        /// <returns>適用できたかどうか。</returns>
        public bool EvaluateNow()
        {
            if (!_initialized || !_applicationEnabled || !IsLive || _evaluationCamera == null) return false;
            if (!TryAngles(_evaluationCamera, out var yaw, out var pitch)) { ResetToBase(); return false; }
            _currentYaw = (float)yaw;
            _currentPitch = (float)pitch;
            _keyform?.Apply(yaw, pitch);
            _appearance?.Apply(yaw, pitch);
            return true;
        }

        /// <summary>指定Cameraの視点で外観だけを適用します（per-camera modeで描画直前に呼ばれます）。</summary>
        /// <param name="camera">描画するCamera。</param>
        /// <returns>適用できたかどうか。</returns>
        public bool ApplyAppearanceFor(Camera camera)
        {
            if (!_initialized || !_applicationEnabled || _appearance == null || camera == null) return false;
            if (!TryAngles(camera, out var yaw, out var pitch)) return false;
            _appearance.Apply(yaw, pitch);
            return true;
        }

        private bool InitializeInternal(Transform avatarRoot, Transform head, Camera camera, VlatDocument document,
            IReadOnlyList<byte[]> buffers, List<VlatRuntimeDiagnostic> diagnostics)
        {
            if (avatarRoot == null || head == null) { diagnostics.Add(Error("$", "アバタールートと頭部が必要です。")); return Fail(diagnostics); }
            if (document.Layers.Count != 0 || document.AngleBands.Count != 0)
            {
                diagnostics.Add(Error("$.layers", "v0.1文書はVlatApplierで再生します。"));
                return Fail(diagnostics);
            }
            _head = head;
            _evaluationCamera = camera;
            _document = document;
            var report = UniVrmAdapter.Resolve(avatarRoot, document);
            try
            {
                if (document.KeyformGroups.Count != 0)
                    _keyform = new KeyformBlendShapeDriver(document, buffers, report, diagnostics);
                if (document.AppearanceTracks.Count != 0)
                {
                    var renderers = new Renderer[report.Count];
                    for (var i = 0; i < renderers.Length; i++) renderers[i] = report[i].IsSuccess ? report[i].Renderer : null;
                    _appearance = new VlatAppearanceBinder();
                    _appearance.Initialize(document.AppearanceTracks, renderers, _hiddenShader, _textures, VlatValidator.SumsDiscreteByValue(document.Metadata?.Version));
                    diagnostics.AddRange(_appearance.Diagnostics);
                }
            }
            catch (ArgumentException exception)
            {
                diagnostics.Add(Error("$", exception.Message));
                return Fail(diagnostics);
            }
            _diagnostics = diagnostics.ToArray();
            _initialized = true;
            UpdateCameraHooks();
            EvaluateNow();
            return true;
        }

        // isActiveAndEnabledはEdit Mode（OnEnable前）でfalseになるため、明示的な初期化・評価の判定には使わない。
        private bool IsLive => enabled && gameObject.activeInHierarchy;

        private bool TryAngles(Camera camera, out double yaw, out double pitch)
        {
            yaw = 0;
            pitch = 0;
            if (_head == null) return false;
            var local = _head.InverseTransformPoint(camera.transform.position);
            if (!AngleEvaluator.TryCalculateAngles(new Float3(local.x, local.y, local.z), _document?.Metadata?.TargetAvatar?.ViewFrame, out var angles)) return false;
            yaw = angles.Yaw;
            pitch = angles.Pitch;
            return true;
        }

        // Editor の再生と NDMF のビルドで同じファイルを読む。プレイヤービルドでは従来どおり StreamingAssets 基準。
        internal static string ResolveDocumentPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            if (Path.IsPathRooted(path)) return path;
#if UNITY_EDITOR
            var relative = path.Replace('\\', '/');
            if (relative.StartsWith("Assets/", StringComparison.Ordinal) || relative.StartsWith("Packages/", StringComparison.Ordinal))
                return Path.Combine(Path.GetDirectoryName(Application.dataPath), relative);
#endif
            return Path.Combine(Application.streamingAssetsPath, path);
        }

        private void Start()
        {
            if (!_loadOnStart || _initialized) return;
            var path = ResolveDocumentPath(_documentPath);
            if (_vrmInstance == null && _avatarRoot != null && _headOverride != null)
            {
                var load = VlatSerializer.Load(path);
                if (load.Success) Initialize(_avatarRoot, _headOverride, _evaluationCamera, load.Document, load.Buffers);
                else _diagnostics = Array.ConvertAll(new List<VLat.Core.Validation.VlatDiagnostic>(load.Diagnostics).ToArray(),
                    d => new VlatRuntimeDiagnostic(VlatRuntimeDiagnosticSeverity.Error, d.Path, d.Message));
            }
            else InitializeFromFile(_vrmInstance, _evaluationCamera, path);
            foreach (var d in _diagnostics)
                if (d.Severity == VlatRuntimeDiagnosticSeverity.Error) Debug.LogError("Kakudoll " + d.Path + ": " + d.Message, this);
                else Debug.LogWarning("Kakudoll " + d.Path + ": " + d.Message, this);
        }

        private void LateUpdate() => EvaluateNow();

        private void OnEnable() => UpdateCameraHooks();

        private void OnDisable()
        {
            RemoveCameraHooks();
            ResetToBase();
        }

        private void OnDestroy() => Release();

        private void OnPreCullCamera(Camera camera) => ApplyAppearanceFor(camera);

        private void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera) => ApplyAppearanceFor(camera);

        private void UpdateCameraHooks()
        {
            var want = _initialized && IsLive && _viewMode == KakudollViewMode.PerCameraAppearance && _appearance != null;
            if (want == _cameraHooks) return;
            if (want)
            {
                Camera.onPreCull += OnPreCullCamera;
                RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
            }
            else RemoveCameraHooks();
            _cameraHooks = want;
        }

        private void RemoveCameraHooks()
        {
            if (!_cameraHooks) return;
            Camera.onPreCull -= OnPreCullCamera;
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            _cameraHooks = false;
        }

        private void ResetToBase()
        {
            _keyform?.Reset();
            _appearance?.ResetToBase();
        }

        private void Release()
        {
            RemoveCameraHooks();
            _keyform?.Dispose();
            _keyform = null;
            _appearance?.Dispose();
            _appearance = null;
            _document = null;
            _initialized = false;
        }

        private bool Fail(List<VlatRuntimeDiagnostic> diagnostics)
        {
            Release();
            _diagnostics = diagnostics.ToArray();
            return false;
        }

        private static VlatRuntimeDiagnostic Error(string path, string message) =>
            new VlatRuntimeDiagnostic(VlatRuntimeDiagnosticSeverity.Error, path, message);
    }

    // KeyformをBlendShape（一時Mesh複製）として適用する。Editor Preview（VlatKeyformPreview）と同じ補間・binder。
    internal sealed class KeyformBlendShapeDriver : IDisposable
    {
        private readonly DynamicBlendShapeBinder _binder = new DynamicBlendShapeBinder();
        private readonly SkinnedMeshRenderer _renderer;
        private readonly YawKeyformEvaluator _evaluator;
        private readonly int[] _shapes;
        private readonly double[] _weights;
        private readonly Bounds _originalBounds;
        private bool _disposed;

        internal KeyformBlendShapeDriver(VlatDocument document, IReadOnlyList<byte[]> buffers,
            MeshBindingResolutionReport report, List<VlatRuntimeDiagnostic> diagnostics)
        {
            var group = document.KeyformGroups[0];
            var resolved = report[group.MeshBinding];
            if (!resolved.IsSuccess || !(resolved.Renderer is SkinnedMeshRenderer skinned))
                throw new ArgumentException("Keyformの対象SkinnedMeshRendererを解決できません: " + resolved.Message);
            diagnostics.Add(new VlatRuntimeDiagnostic(VlatRuntimeDiagnosticSeverity.Information, "$.keyformGroups[0]",
                "CPU Runtime: 差分をBlendShapeとして適用します（法線差分があれば法線も変え、接線は新しい法線に直交させます。法線差分がなければ法線・接線は元のまま）。" +
                "Topology指紋はEditorとCompilerで確認し、実行時は階層パス・頂点数・位置指紋で照合します。"));
            _renderer = skinned;
            _binder.OrthogonalizeTangents = true;
            _evaluator = new YawKeyformEvaluator(group);
            _weights = new double[group.Keys.Count];
            _shapes = new int[group.Keys.Count];
            _originalBounds = skinned.localBounds;
            try
            {
                var padding = 0f;
                for (var k = 0; k < group.Keys.Count; k++)
                {
                    _shapes[k] = -1;
                    if (group.Keys[k].Delta == null) continue;
                    var result = _binder.Bind(skinned, document, buffers, "Kakudoll_Keyform_" + k, k, group.Keys[k].Delta);
                    if (!result.Success) throw new ArgumentException(result.Diagnostic.Message);
                    _shapes[k] = result.BlendShapeIndex;
                }
                var mesh = skinned.sharedMesh;
                var deltas = new Vector3[mesh.vertexCount];
                for (var k = 0; k < _shapes.Length; k++)
                {
                    if (_shapes[k] < 0) continue;
                    mesh.GetBlendShapeFrameVertices(_shapes[k], 0, deltas, null, null);
                    foreach (var d in deltas) padding = Mathf.Max(padding, d.magnitude);
                }
                var bounds = _originalBounds;
                bounds.Expand(padding * 2f);
                skinned.localBounds = bounds;
            }
            catch { _binder.Dispose(); throw; }
        }

        internal void Apply(double yaw, double pitch)
        {
            if (_disposed || _renderer == null) return;
            _evaluator.Evaluate(yaw, pitch, _weights);
            for (var k = 0; k < _weights.Length; k++)
                if (_shapes[k] >= 0) _renderer.SetBlendShapeWeight(_shapes[k], (float)(_weights[k] * 100d));
        }

        internal void Reset()
        {
            if (_disposed || _renderer == null) return;
            for (var k = 0; k < _shapes.Length; k++) if (_shapes[k] >= 0) _renderer.SetBlendShapeWeight(_shapes[k], 0f);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _binder.ClearWeights();
            _binder.Dispose();
            if (_renderer != null) _renderer.localBounds = _originalBounds;
        }
    }
}
