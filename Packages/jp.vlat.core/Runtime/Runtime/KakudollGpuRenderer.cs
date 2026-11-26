using UnityEngine;

namespace VLat.Runtime
{
    /// <summary>
    /// Kakudoll GPU Runtime（一般Unity）の毎フレームの値を渡します。視点ごとの評価はShaderが行うため、
    /// 同じフレームの複数Camera（ミラー・VRの左右を含む）でそれぞれの角度になります。
    /// </summary>
    /// <remarks>
    /// 渡すのは頭部の行列（world → Head local）と、形状用のQ（object ← 頭部bindの直交部）だけです。
    /// MaterialPropertyBlockはRenderer単位で再利用し、定常時に管理ヒープを割り当てません。
    /// SkinnedMeshRendererのobject空間は TRS(rootBone, 1) として扱います（E1のH1）。
    /// VRChatでは実行時C#がないため、この部品は使えません（静的な校正はdocs/product/GPU_RUNTIME_DESIGN.md）。
    /// </remarks>
    [AddComponentMenu("Kakudoll/GPU Renderer (generated)")]
    [DisallowMultipleComponent]
    public sealed class KakudollGpuRenderer : MonoBehaviour
    {
        private static readonly int HeadFromWorldId = Shader.PropertyToID("_KdHeadFromWorld");
        private static readonly int Q0Id = Shader.PropertyToID("_KdQ0");
        private static readonly int Q1Id = Shader.PropertyToID("_KdQ1");
        private static readonly int Q2Id = Shader.PropertyToID("_KdQ2");
        private static readonly int EnabledId = Shader.PropertyToID("_KdEnabled");

        [SerializeField] private Renderer _renderer;
        [SerializeField] private Transform _head;
        [SerializeField, Tooltip("形状を適用するときの、頭部Boneのbindpose（Meshのbindposes[頭部のindex]）。")] private Matrix4x4 _headBindpose = Matrix4x4.identity;
        [SerializeField] private bool _geometry;
        [SerializeField] private bool _applicationEnabled = true;

        private MaterialPropertyBlock _block;

        /// <summary>対象Renderer。</summary>
        public Renderer TargetRenderer => _renderer;

        /// <summary>falseにすると元の見た目（形状・外観とも中立）で描きます。</summary>
        public bool ApplicationEnabled
        {
            get => _applicationEnabled;
            set { _applicationEnabled = value; Push(); }
        }

        /// <summary>Compilerが生成時に設定します。</summary>
        /// <param name="renderer">対象Renderer。</param>
        /// <param name="head">視点の基準にする頭部Transform。</param>
        /// <param name="geometry">形状のdelta textureを使うかどうか。</param>
        /// <param name="headBindpose">頭部Boneのbindpose。</param>
        public void Configure(Renderer renderer, Transform head, bool geometry, Matrix4x4 headBindpose)
        {
            _renderer = renderer;
            _head = head;
            _geometry = geometry;
            _headBindpose = headBindpose;
            Push();
        }

        /// <summary>今のTransformから値を計算して渡します（LateUpdateでも呼ばれます）。</summary>
        public void Push()
        {
            if (_renderer == null || _head == null) return;
            if (_block == null) _block = new MaterialPropertyBlock();
            _renderer.GetPropertyBlock(_block);
            _block.SetMatrix(HeadFromWorldId, _head.worldToLocalMatrix);
            _block.SetFloat(EnabledId, _applicationEnabled && isActiveAndEnabled ? 1f : 0f);
            if (_geometry)
            {
                var model = ObjectToWorld(_renderer);
                var g = model.inverse * _head.localToWorldMatrix * _headBindpose;
                var c = Mathf.Pow(Mathf.Abs(g.determinant), 1f / 3f);
                var inv = c > 0 ? 1f / c : 0f;
                _block.SetVector(Q0Id, new Vector4(g.m00 * inv, g.m01 * inv, g.m02 * inv, 0));
                _block.SetVector(Q1Id, new Vector4(g.m10 * inv, g.m11 * inv, g.m12 * inv, 0));
                _block.SetVector(Q2Id, new Vector4(g.m20 * inv, g.m21 * inv, g.m22 * inv, 0));
            }
            _renderer.SetPropertyBlock(_block);
        }

        /// <summary>Shaderが使うobject空間（SkinnedMeshRendererはTRS(rootBone, 1)、それ以外はTransform）。</summary>
        /// <param name="renderer">対象Renderer。</param>
        /// <returns>object → worldの行列。</returns>
        public static Matrix4x4 ObjectToWorld(Renderer renderer)
        {
            if (renderer is SkinnedMeshRenderer skinned)
            {
                var root = skinned.rootBone != null ? skinned.rootBone : skinned.transform;
                return Matrix4x4.TRS(root.position, root.rotation, Vector3.one);
            }
            return renderer.transform.localToWorldMatrix;
        }

        private void LateUpdate() => Push();

        private void OnEnable() => Push();

        private void OnDisable()
        {
            if (_renderer == null || _block == null) return;
            _renderer.GetPropertyBlock(_block);
            _block.SetFloat(EnabledId, 0f);
            _renderer.SetPropertyBlock(_block);
        }
    }
}
