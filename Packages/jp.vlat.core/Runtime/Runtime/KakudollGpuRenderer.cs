using UnityEngine;

namespace VLat.Runtime
{
    /// <summary>
    /// Kakudoll GPU Runtime（一般Unity）の毎フレームの値を渡します。視点ごとの評価はShaderが行うため、
    /// 同じフレームの複数Camera（ミラー・VRの左右を含む）でそれぞれの角度になります。
    /// </summary>
    /// <remarks>
    /// 渡すのは頭部のworld行列だけです（Shaderの <c>_VRChatContact_Transforms_KdHead[8]</c>）。形状の差分は
    /// Shaderが G = M⁻¹·H·B（M: object → world、H: 頭部、B: Materialに焼いた頭部のbindpose）で運ぶため、
    /// SkinnedMeshRendererのobject空間の取り方やスケールの扱い（一様・非一様）に依存しません。
    /// VRChatでは実行時C#がないため、この部品は使えません。同じ配列をContact ReceiverのMaterial Contacts（Write to Shaders）が書く想定です
    /// （VRChatクライアントでは未確認。docs/product/GPU_RUNTIME_DESIGN.md）。
    /// MaterialPropertyBlockはRenderer単位で再利用し、定常時に管理ヒープを割り当てません。
    /// 実行順は最後（LateUpdateの中で最も後）にし、IKなどが同じフレームのLateUpdateで頭を動かしても最終の姿勢を渡します。
    /// </remarks>
    [AddComponentMenu("Kakudoll/GPU Renderer (generated)")]
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(32000)]
    public sealed class KakudollGpuRenderer : MonoBehaviour
    {
        /// <summary>頭部の行列を受けるShaderの配列の名前（VRChatのMaterial Contactsの名前の形 <c>_VRChatContact_Transforms_{名前}</c>）。</summary>
        public const string HeadMatrixArrayName = "_VRChatContact_Transforms_KdHead";

        /// <summary>配列の長さ（VRChatのMaterial Contactsと同じ9。最後の要素が頭部の行列）。</summary>
        public const int HeadMatrixArrayLength = 9;

        private static readonly int HeadMatrixArrayId = Shader.PropertyToID(HeadMatrixArrayName);
        private static readonly int EnabledId = Shader.PropertyToID("_KdEnabled");

        [SerializeField] private Renderer _renderer;
        [SerializeField] private Transform _head;
        [SerializeField, Tooltip("頭部Boneのbindpose（参考の値。Shaderが使うbindposeはCompilerがMaterialに焼きます）。")] private Matrix4x4 _headBindpose = Matrix4x4.identity;
        [SerializeField] private bool _geometry;
        [SerializeField] private bool _applicationEnabled = true;

        private MaterialPropertyBlock _block;
        private readonly Matrix4x4[] _matrices = new Matrix4x4[HeadMatrixArrayLength];

        /// <summary>対象Renderer。</summary>
        public Renderer TargetRenderer => _renderer;

        /// <summary>視点と形状の基準にする頭部Transform。</summary>
        public Transform Head => _head;

        /// <summary>形状を適用するRendererかどうか。</summary>
        public bool Geometry => _geometry;

        /// <summary>頭部Boneのbindpose（Configureで渡された値）。</summary>
        public Matrix4x4 HeadBindpose => _headBindpose;

        /// <summary>falseにすると元の見た目（形状・外観とも中立）で描きます。</summary>
        public bool ApplicationEnabled
        {
            get => _applicationEnabled;
            set { _applicationEnabled = value; Push(); }
        }

        /// <summary>Compilerが生成時に設定します。</summary>
        /// <param name="renderer">対象Renderer。</param>
        /// <param name="head">視点と形状の基準にする頭部Transform。</param>
        /// <param name="geometry">形状のdelta textureを使うかどうか。</param>
        /// <param name="headBindpose">頭部Boneのbindpose（参考の値として保持します）。</param>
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
            _matrices[HeadMatrixArrayLength - 1] = _head.localToWorldMatrix;
            _block.SetMatrixArray(HeadMatrixArrayId, _matrices);
            _block.SetFloat(EnabledId, _applicationEnabled && isActiveAndEnabled ? 1f : 0f);
            _renderer.SetPropertyBlock(_block);
        }

        /// <summary>MaterialPropertyBlockに頭部の行列を書きます（Rendererを持たない試験・道具用）。配列は呼び出しごとに確保します。</summary>
        /// <param name="block">書き込み先。</param>
        /// <param name="headLocalToWorld">頭部のworld行列。</param>
        public static void WriteHeadMatrix(MaterialPropertyBlock block, Matrix4x4 headLocalToWorld)
        {
            var matrices = new Matrix4x4[HeadMatrixArrayLength];
            matrices[HeadMatrixArrayLength - 1] = headLocalToWorld;
            block.SetMatrixArray(HeadMatrixArrayId, matrices);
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
