using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using VLat.Core.Evaluation;
using VLat.Core.Model;
using VLat.Runtime;
using Object = UnityEngine.Object;

namespace VLat.Editor.Authoring
{
    /// <summary>Compilerの設定。</summary>
    internal sealed class KakudollGpuCompileOptions
    {
        /// <summary>LUTのYaw標本数（360°あたり）。</summary>
        internal int LutSamples = 256;

        /// <summary>Pitchを使う文書でのLUTのPitch標本数（-90〜90°、両端を含む。91で2°ごと）。Yawだけの文書では1。</summary>
        internal int PitchSamples = 91;

        /// <summary>delta textureのタイル幅。</summary>
        internal int TileWidth = 4096;

        /// <summary>trueなら影響頂点を先頭へ並べ替えた Mesh を作り、頂点IDで引く。falseなら空いているUVチャンネル（4〜7）に番号を書く。</summary>
        internal bool ReorderVertices;

        /// <summary>不透明Materialの不透明度トラックをディザで表すか（falseなら効かないと報告）。参照Shaderだけ。</summary>
        internal bool DitherOpaqueOpacity = true;

        /// <summary>lilToonのMaterialを、lilToonの拡張Shader（Kakudoll/lilToon）で描くか。見つからなければ参照Shaderで描く。</summary>
        internal bool PreferLilToonVariant = true;

        /// <summary>頭部剛体の頂点の差分の運び方。一般Unityの既定は行列（頭部のworld行列を毎フレーム受ける）。静的経路では常にS1（法線長）。</summary>
        internal KakudollGeometryMethod GeometryMethod = KakudollGeometryMethod.Matrix;

        /// <summary>
        /// 頭部の行列の取り方。Componentは実行時のC#（KakudollGpuRenderer）が毎フレーム書く（一般Unity）。ObjectMatrixは静的経路
        /// （VRChat向け、実行時のC#なし）で、<see cref="KakudollGpuCompiler.ApplyStatic"/>が対象のRendererのrootBoneを頭部にする。
        /// </summary>
        internal KakudollHeadSource HeadSource = KakudollHeadSource.Component;

        /// <summary>頭部剛体でない頂点（髪・首の境界など）の扱い。既定は局所枠（S2）。Excludeは以前の規則（K-042、対象外にして数を報告）。</summary>
        internal KakudollNonRigidPolicy NonRigid = KakudollNonRigidPolicy.LocalFrame;

        /// <summary>
        /// 頭部に対して動く（PhysBone・Constraint・Animatorが動かす）Boneか。nullなら頭部の子孫はすべて静的とみなす。
        /// 静的なBoneだけにweightを持つ頂点は頭部剛体として扱う（行列で厳密）。NDMFのVRChat環境では部品から判定する実装を差す予定。
        /// </summary>
        internal Func<Transform, bool> IsDynamicBone;

        /// <summary>診断用（試験の負対照）: 表情が法線・接線を変える頂点も局所枠にする。製品では使わない。</summary>
        internal bool ForceLocalFrameForExpressionVertices;

        /// <summary>診断用（試験の比較）: 外観のLUTのPitchを、解析で持てる行も密な標本で持つ。</summary>
        internal bool ForceDenseLut;

        /// <summary>
        /// 生成したtexture（delta texture・LUT）のCPU側の写しを、GPUへ送った後に捨てるか（メモリが半分になる）。
        /// アセットとして保存するビルド（NDMF）と、textureを読む試験ではfalseにする（写しがないと保存・読み出しができない）。
        /// </summary>
        internal bool ReleaseTextureCpuCopy = true;
    }

    /// <summary>頭部剛体でない頂点の扱い。</summary>
    internal enum KakudollNonRigidPolicy
    {
        /// <summary>対象外にして数を報告する（K-042、2026-12-01 までの規則）。</summary>
        Exclude = 0,

        /// <summary>skinning後の法線・接線の枠（S2）で運ぶ。静止姿勢で厳密、Boneの相対回転で2次の誤差。表情が枠を変える頂点は頭部の枠で近似か対象外。</summary>
        LocalFrame = 1,
    }

    /// <summary>頭部の行列の取り方（MaterialのShaderの _KdHeadSource）。</summary>
    internal enum KakudollHeadSource
    {
        /// <summary>0: 実行時のC#（KakudollGpuRenderer）が頭部のworld行列を _VRChatContact_Transforms_KdHead に毎フレーム書く。</summary>
        Component = 0,

        /// <summary>
        /// 1: 静的経路。ビルドで対象のSkinnedMeshRendererのrootBoneを頭部にし、描画のObject行列を頭部の枠として使う。実行時のC#を使わない。
        /// Object行列はスケールを持たない（TRS(頭部, 1)）ので、頭部剛体の頂点はS1（法線長）で運ぶ。MeshRendererと、Boneを持たないRendererには使えない。
        /// </summary>
        ObjectMatrix = 1,
    }

    /// <summary>形状の差分を object 空間へ運ぶ方式（delta textureのAに焼く番号）。</summary>
    internal enum KakudollGeometryMethod
    {
        /// <summary>0: 行列 G = M⁻¹·H·B。スケール（非一様を含む）と表情の法線の変化に依存しない。頭部の行列にスケールが入っていることが前提。</summary>
        Matrix = 0,

        /// <summary>1・2: S1（σ = 法線長、表情が法線を変える頂点は接線長）。頭部の行列がスケールを持たない環境のための方式。一様スケールが前提。</summary>
        NormalLength = 1,
    }

    /// <summary>ビルド報告。数と警告を利用者とテストに示す。</summary>
    [Serializable]
    internal sealed class KakudollGpuBuildReport
    {
        public int keyformVertices;
        public int affectedVertices;
        public int excludedNonRigidVertices;
        public int tangentSigmaVertices;
        public int excludedExpressionVertices;
        public int normalDeltaVertices;
        public int excludedDegenerateVertices;
        public string geometryMethod = string.Empty;
        // 頭部の行列の取り方: "component"（KakudollGpuRendererが毎フレーム書く）か "object-matrix"（静的経路、rootBone = 頭部）。
        public string headSource = string.Empty;
        // 静的経路でrootBoneを頭部にしたRendererと、boundsの変化（world の一辺の最大、m）。
        public List<string> staticRenderers = new List<string>();
        public int dynamicBones;          // 頭部に対して動く（PhysBone・Constraint）と判定したTransformの数（判定を渡したときだけ）
        public int matrixVertices;
        public int normalLengthVertices;
        public int localFrameVertices;
        public int localFrameBlendedVertices; // 局所枠のうち複数の Bone に weight があり、相対回転の影響を受けうる頂点
        public int localFrameTwoBoneVertices; // 上記のうち 2 Bone・直交等長の枠で最大特異値を使う頂点
        public int headApproximationVertices;
        public int excludedFrameVertices;
        public int pitchLevels;
        public string indexChannel = string.Empty;
        public int deltaTextureWidth;
        public int deltaTextureHeight;
        public long deltaTextureBytes;
        public int lutSamples;
        public int lutPitchSamples;
        public int lutRows;
        public int lutHeight;
        public int lutHeaderLines;
        public int lutAnalyticRows;
        public int lutDenseRows;
        public long lutBytes;
        public int materialsCreated;
        public int texturesCreated;
        // 焼いた先: "original"（元のMeshにそのまま）か "persistent-id"（NDMFのビルドで、最適化の後の最終のMeshに永続IDで対応づけた）。
        public string placement = "original";
        // 永続IDの対応（placement が persistent-id のときだけ意味を持つ）。数はすべて形状のmeshBindingの頂点。
        public int idTaggedVertices;          // 最終のMeshで、この文書の形状の印がある頂点
        public int idResolvedVertices;        // そのうち、元の頂点の番号が範囲内の頂点
        public int removedKeyformVertices;    // 差分を持つ元の頂点のうち、最終のMeshにない頂点（最適化・削除で消えた）
        public int duplicatedKeyformVertices; // 差分を持つ元の頂点のうち、最終のMeshに2回以上ある頂点（同じ差分を焼く）
        public int foreignVertices;           // 形状の最終のRendererにある、他のMeshから結合された頂点（差分なし）
        public double placementResidual;      // 頭部剛体の頂点の位置の対応の残差 |p_final − L·p_original| の最大（bind-mesh-localの単位）
        public List<string> materials = new List<string>();
        public List<string> channels = new List<string>();
        public List<string> unsupported = new List<string>();
        public List<string> warnings = new List<string>();
    }

    /// <summary>
    /// 焼く先の対応。NDMFのビルドでは、Modular Avatar・Avatar Optimizerが結合・削除・並べ替えをした後の最終のMeshに焼くため、
    /// ビルドの最初に頂点へ書いた永続ID（<see cref="KakudollPersistentIds"/>）から作ります。
    /// Compilerに渡さないときは、元のMesh（文書の完全一致のハッシュで照合したRenderer）にそのまま焼きます。
    /// </summary>
    internal sealed class KakudollGpuPlacement
    {
        /// <summary>文書のmeshBindingの元のslot → 最終のRendererとslot。最適化で消えたslotは入らない。</summary>
        internal readonly Dictionary<(int binding, int slot), List<(Renderer renderer, int slot)>> Slots =
            new Dictionary<(int, int), List<(Renderer, int)>>();

        /// <summary>meshBindingごとの元のslotの数（解決できたmeshBindingだけ）。</summary>
        internal readonly Dictionary<int, int> SlotCounts = new Dictionary<int, int>();

        /// <summary>解決できないmeshBindingの理由。</summary>
        internal readonly Dictionary<int, string> Failures = new Dictionary<int, string>();

        /// <summary>形状の最終のRenderer。</summary>
        internal SkinnedMeshRenderer GeometryRenderer;

        /// <summary>最終のMeshの頂点 → 形状のmeshBindingの元の頂点の番号（−1: 他のMeshの頂点）。nullなら同じ番号（元のMeshのまま）。</summary>
        internal int[] GeometryOriginal;

        /// <summary>元のMeshの頭部Boneのbindpose。差分を最終のMeshの空間へ運ぶ L = B_final⁻¹·B_original に使う。</summary>
        internal Matrix4x4 OriginalHeadBindpose = Matrix4x4.identity;

        /// <summary>元のMeshの頂点の位置（対応の残差の診断に使う。nullなら計算しない）。</summary>
        internal Vector3[] OriginalPositions;

        /// <summary>compact indexを書くUVチャンネル（永続IDのチャンネルを上書きする）。−1なら空いているチャンネルを探す。</summary>
        internal int IndexChannel = -1;

        /// <summary>対応を作るときに見つかった注意（ビルド報告の警告に入る）。</summary>
        internal readonly List<string> Warnings = new List<string>();
    }

    /// <summary>Compilerの結果。作った資源はすべて呼び出し側の所有で、元のMesh・Materialは変えない。</summary>
    internal sealed class KakudollGpuBuild : IDisposable
    {
        internal readonly List<Object> Created = new List<Object>();
        internal readonly KakudollGpuBuildReport Report = new KakudollGpuBuildReport();
        internal Texture2D DeltaTexture;
        internal Texture2D NormalDeltaTexture;
        internal Texture2D Lut;
        internal Mesh GeometryMesh;
        internal SkinnedMeshRenderer GeometryRenderer;
        internal readonly Dictionary<Renderer, Material[]> Materials = new Dictionary<Renderer, Material[]>();
        internal readonly Dictionary<Renderer, Material[]> OriginalMaterials = new Dictionary<Renderer, Material[]>();
        internal Mesh OriginalGeometryMesh;
        // 静的経路で変えたRendererの元のrootBoneとbounds（Revertで戻す）。
        internal readonly Dictionary<SkinnedMeshRenderer, (Transform root, Bounds bounds)> OriginalRoots =
            new Dictionary<SkinnedMeshRenderer, (Transform, Bounds)>();
        // Compileの頭部の行列の取り方（ApplyとApplyStaticの取り違えを防ぐ）。
        internal KakudollHeadSource HeadSource = KakudollHeadSource.Component;
        // 頭部Boneのbindpose（形状のRendererのMeshのbindposes[頭部]）。MaterialにShaderの _KdHeadBind として焼く。
        internal Matrix4x4 HeadBindpose = Matrix4x4.identity;
        // 影響頂点の差分の最大の長さ（bind-mesh-localの単位、全キー）。Boundsを広げる量に使う。
        internal double MaxDeltaLength;
        // LUTの各行のCPU参照（任意のYaw・Pitchで評価できる）と、最近傍で読む行（可視性・切り替え）かどうか。試験とビルド報告が使う。
        internal readonly List<Func<double, double, double[], bool>> RowReferences2D = new List<Func<double, double, double[], bool>>();
        // 従来のYawだけの参照（Pitchは0）。
        internal readonly List<Func<double, double[], bool>> RowReferences = new List<Func<double, double[], bool>>();
        internal readonly List<bool> RowIsVisibility = new List<bool>();
        // 論理行ごとのPitchの持ち方（0 Yawだけ、1 解析、2 密）。
        internal readonly List<int> RowLayouts = new List<int>();

        public void Dispose()
        {
            foreach (var item in Created) if (item != null) Object.DestroyImmediate(item);
            Created.Clear();
        }
    }

    /// <summary>
    /// v0.2〜v0.4の文書から、一般Unity向けGPU Runtimeの生成物（delta texture・法線のdelta texture、Appearance LUT、Kakudoll Shaderの
    /// Material複製、必要なら番号つきMesh複製、KakudollGpuRenderer）を作ります。元のアセットは変更しません。
    /// </summary>
    /// <remarks>
    /// <see cref="Apply"/>は渡したシーン上のアバター（複製を推奨）のRendererにだけ生成物を割り当てます。
    /// 形状は頭部Boneだけにweightを持つ頂点（頭部剛体）に限ります（K-042）。他はビルド報告に数を出して対象外にします。
    /// 差分は既定で行列の方式（頭部のworld行列とMaterialに焼いたbindposeで運ぶ）で、スケール・表情の法線の変化に依存しません。
    /// lilToonのMaterialは、lilToonの拡張Shader（Kakudoll/lilToon、lilToon本体を変えないカスタムShader）があればそれで描き、
    /// lilToonのプロパティをすべて保ちます。なければ参照Shader（Kakudoll/View-Dependent Toon）で描きます（見た目は近似）。
    /// </remarks>
    internal static class KakudollGpuCompiler
    {
        internal const string ShaderName = "Kakudoll/View-Dependent Toon";

        // 参照Shaderの複製で元のMaterialから写すプロパティ（v0.3から変えない）。
        private static readonly string[] CopiedColors = { "_Color", "_ShadeColor", "_EmissionColor", "_OutlineColor" };
        private static readonly string[] CopiedFloats = { "_OutlineWidth", "_ShadeShift" };
        // 参照Shaderどうしのとき（元が参照Shader）だけ写すv0.4のプロパティ。
        private static readonly string[] CopiedToonV04 = { "_ShadeSoftness", "_KdDepthOffset" };

        internal enum Hook
        {
            None, MainColor, ShadeColor, Emission, OutlineWidth, OutlineColor, ShadingThreshold, ShadingSoftness, LightDirection,
            DepthOffset, MainTexture, ShadowTexture, EmissionTexture,
        }

        // 描く側のShaderの系統ごとの、プロパティ名 → LUTのフック。
        private static readonly Dictionary<string, Hook> ToonHooks = new Dictionary<string, Hook>(StringComparer.Ordinal)
        {
            { "_Color", Hook.MainColor }, { "_ShadeColor", Hook.ShadeColor }, { "_EmissionColor", Hook.Emission },
            { "_OutlineWidth", Hook.OutlineWidth }, { "_OutlineColor", Hook.OutlineColor }, { "_ShadeShift", Hook.ShadingThreshold },
            { "_ShadeSoftness", Hook.ShadingSoftness }, { "_KdLightDirection", Hook.LightDirection }, { "_KdDepthOffset", Hook.DepthOffset },
            { "_MainTex", Hook.MainTexture }, { "_ShadeTex", Hook.ShadowTexture }, { "_EmissionMap", Hook.EmissionTexture },
        };

        internal static readonly Dictionary<string, Hook> LilToonHooks = new Dictionary<string, Hook>(StringComparer.Ordinal)
        {
            { "_Color", Hook.MainColor }, { "_ShadowColor", Hook.ShadeColor }, { "_EmissionColor", Hook.Emission },
            { "_OutlineWidth", Hook.OutlineWidth }, { "_OutlineColor", Hook.OutlineColor }, { "_ShadowBorder", Hook.ShadingThreshold },
            { "_ShadowBlur", Hook.ShadingSoftness }, { "_LightDirectionOverride", Hook.LightDirection }, { "_KdDepthOffset", Hook.DepthOffset },
            { "_MainTex", Hook.MainTexture },
        };

        // フックの値のLUTの行を渡すuniformの成分（Shaderの _KdRowsA〜D）。Materialへの書き込みはこの表から作る。
        // lilToonの拡張版の包み直し（custom_insert.hlsl）が同じ成分を読むことを、試験で確かめる。
        internal static readonly Dictionary<Hook, string> HookRows = new Dictionary<Hook, string>
        {
            { Hook.MainColor, "_KdRowsA.z" }, { Hook.ShadeColor, "_KdRowsA.w" }, { Hook.Emission, "_KdRowsB.x" }, { Hook.OutlineWidth, "_KdRowsB.y" },
            { Hook.OutlineColor, "_KdRowsB.z" }, { Hook.ShadingThreshold, "_KdRowsC.x" }, { Hook.ShadingSoftness, "_KdRowsC.y" }, { Hook.LightDirection, "_KdRowsC.z" },
            { Hook.DepthOffset, "_KdRowsC.w" }, { Hook.MainTexture, "_KdRowsD.x" }, { Hook.ShadowTexture, "_KdRowsD.y" }, { Hook.EmissionTexture, "_KdRowsD.z" },
        };

        // フックではない行（可視性・不透明度・輪郭線の表示）。
        internal const string VisibilityRow = "_KdRowsA.x", OpacityRow = "_KdRowsA.y", OutlineVisibleRow = "_KdRowsB.w";

        internal static KakudollGpuBuild Compile(Transform avatarRoot, Transform head, VlatDocument document,
            IReadOnlyList<byte[]> buffers, KakudollGpuCompileOptions options = null, IReadOnlyList<Texture> textures = null,
            KakudollGpuPlacement placement = null)
        {
            options ??= new KakudollGpuCompileOptions();
            if (avatarRoot == null || head == null) throw new ArgumentException("アバターのルートと頭部が必要です。");
            var shader = Shader.Find(ShaderName);
            if (shader == null) throw new InvalidOperationException(ShaderName + " が見つかりません。");
            var mapped = placement != null;
            placement ??= FromResolution(document, UniVrmAdapter.Resolve(avatarRoot, document));
            var build = new KakudollGpuBuild();
            try
            {
                build.Report.placement = mapped ? "persistent-id" : "original";
                build.HeadSource = options.HeadSource;
                build.Report.headSource = options.HeadSource == KakudollHeadSource.ObjectMatrix ? "object-matrix" : "component";
                build.Report.warnings.AddRange(placement.Warnings);
                var targets = ResolveTargets(build, placement, options);
                if (document.KeyformGroups.Count != 0) CompileGeometry(build, document, buffers, placement, head, options);
                var rows = document.AppearanceTracks.Count != 0
                    ? CompileAppearance(build, document, placement, options, targets, textures) : new Dictionary<(int, int), RowSet>();
                CreateMaterials(build, shader, document, placement, rows, options, targets);
                build.Report.texturesCreated = build.Created.Count(o => o is Texture);
                return build;
            }
            catch
            {
                build.Dispose();
                throw;
            }
        }

        /// <summary>生成物をシーン上のRendererへ割り当て、KakudollGpuRendererを付けます。元に戻すには<see cref="Revert"/>。</summary>
        internal static void Apply(KakudollGpuBuild build, Transform head)
        {
            if (build.HeadSource != KakudollHeadSource.Component)
                throw new InvalidOperationException("静的経路（ObjectMatrix）でCompileした生成物は ApplyStatic で割り当ててください。");
            foreach (var pair in build.Materials)
            {
                var renderer = pair.Key;
                if (!build.OriginalMaterials.ContainsKey(renderer)) build.OriginalMaterials[renderer] = renderer.sharedMaterials;
                renderer.sharedMaterials = pair.Value;
                var geometry = renderer == build.GeometryRenderer;
                if (geometry)
                {
                    build.OriginalGeometryMesh = build.GeometryRenderer.sharedMesh;
                    build.GeometryRenderer.sharedMesh = build.GeometryMesh;
                    var bounds = build.GeometryRenderer.localBounds;
                    bounds.Expand(2f * BoundsMargin(build, head));
                    build.GeometryRenderer.localBounds = bounds;
                }
                var driver = renderer.GetComponent<KakudollGpuRenderer>() ?? renderer.gameObject.AddComponent<KakudollGpuRenderer>();
                driver.Configure(renderer, head, geometry, geometry ? HeadBindpose(build.GeometryRenderer, head) : Matrix4x4.identity);
            }
        }

        /// <summary>
        /// 静的経路（VRChat向け、実行時のC#なし）で生成物を割り当てます。Materialと形状のMeshを差し替え、対象のSkinnedMeshRendererの
        /// rootBoneを頭部の枠（rootBoneを省くと頭部そのもの）にして、boundsを頭部の局所空間で作り直します（<see cref="StaticBounds"/>）。
        /// KakudollGpuRendererは付けません。元に戻すには<see cref="Revert"/>。
        /// </summary>
        /// <param name="build">ObjectMatrixでCompileした生成物。</param>
        /// <param name="head">頭部のBone。</param>
        /// <param name="rootBone">rootBoneにするTransform。頭部と同じ位置・回転・lossyScaleであること（VRChatのビルドでは
        /// <see cref="KakudollStaticHeadFrame"/>が作る頭部の子。Head Chopで縮まない）。nullなら頭部。</param>
        internal static void ApplyStatic(KakudollGpuBuild build, Transform head, Transform rootBone = null)
        {
            if (build.HeadSource != KakudollHeadSource.ObjectMatrix)
                throw new InvalidOperationException("Componentの経路でCompileした生成物は Apply で割り当ててください（Materialが頭部の行列をC#から受け取る設定です）。");
            if (head == null) throw new ArgumentException("頭部が必要です。");
            rootBone ??= head;
            if (rootBone != head && (rootBone.parent != head || rootBone.localPosition != Vector3.zero || rootBone.localRotation != Quaternion.identity ||
                                     rootBone.localScale != Vector3.one))
                throw new ArgumentException("rootBoneは頭部の子で、局所の位置0・回転なし・スケール1である必要があります（描画のObject行列を頭部の枠にするため）。");
            var deltaWorld = DeltaMarginWorld(build, head);
            foreach (var pair in build.Materials)
            {
                if (!(pair.Key is SkinnedMeshRenderer skinned)) continue;   // Compileで除外済み（念のため）
                if (!build.OriginalMaterials.ContainsKey(skinned)) build.OriginalMaterials[skinned] = skinned.sharedMaterials;
                if (!build.OriginalRoots.ContainsKey(skinned)) build.OriginalRoots[skinned] = (skinned.rootBone, skinned.localBounds);
                var before = skinned.bounds.size;
                var previousRoot = skinned.rootBone;
                skinned.sharedMaterials = pair.Value;
                var geometry = skinned == build.GeometryRenderer;
                if (geometry)
                {
                    build.OriginalGeometryMesh = skinned.sharedMesh;
                    skinned.sharedMesh = build.GeometryMesh;
                }
                var bounds = StaticBounds(skinned, head, geometry ? deltaWorld : 0, out var radius);
                skinned.rootBone = rootBone;
                skinned.localBounds = bounds;
                var beforeEdge = Mathf.Max(before.x, Mathf.Max(before.y, before.z));
                var afterEdge = 2 * radius;
                build.Report.staticRenderers.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "{0}: rootBone {1} → {2}、boundsの一辺 {3:F2} m → {4:F2} m{5}", skinned.name, previousRoot != null ? previousRoot.name : "(なし)",
                    rootBone == head ? head.name : head.name + "/" + rootBone.name,
                    beforeEdge, afterEdge, skinned.updateWhenOffscreen ? "（updateWhenOffscreen: Unityが毎フレームboundsを計算するため、このboundsは使われない）" : string.Empty));
                if (!skinned.updateWhenOffscreen && afterEdge > 1.5 * beforeEdge && afterEdge > 0.5)
                    build.Report.warnings.Add(skinned.name + string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        ": 静的経路でboundsの一辺が {0:F2} m から {1:F2} m になります（頭部が体に対してどう回っても体の頂点が入る大きさ）。" +
                        "VRChatのパフォーマンスランクのBoundsが変わることがあります。外観を変えるのが顔だけなら、顔のMeshに分けると小さくなります。", beforeEdge, afterEdge));
            }
        }

        internal static void Revert(KakudollGpuBuild build)
        {
            foreach (var pair in build.OriginalMaterials)
            {
                if (pair.Key == null) continue;
                pair.Key.sharedMaterials = pair.Value;
                var driver = pair.Key.GetComponent<KakudollGpuRenderer>();
                if (driver != null) Object.DestroyImmediate(driver);
                pair.Key.SetPropertyBlock(null);
            }
            if (build.GeometryRenderer != null && build.OriginalGeometryMesh != null) build.GeometryRenderer.sharedMesh = build.OriginalGeometryMesh;
            foreach (var pair in build.OriginalRoots)
            {
                if (pair.Key == null) continue;
                pair.Key.rootBone = pair.Value.root;
                pair.Key.localBounds = pair.Value.bounds;
            }
            build.OriginalMaterials.Clear();
            build.OriginalRoots.Clear();
        }

        // 形状の差分の最大の長さを world へ（頭部のbind変換 H·B の線形部のFrobeniusノルムで上から押さえる）。
        private static double DeltaMarginWorld(KakudollGpuBuild build, Transform head)
        {
            if (build.GeometryRenderer == null || build.MaxDeltaLength <= 0) return 0;
            return build.MaxDeltaLength * Frobenius(head.localToWorldMatrix * build.HeadBindpose);
        }

        private static double Frobenius(Matrix4x4 m)
        {
            double sum = 0;
            for (var r = 0; r < 3; r++) for (var c = 0; c < 3; c++) sum += (double)m[r, c] * m[r, c];
            return Math.Sqrt(sum);
        }

        // 静的経路の余裕（Boneの伸縮・丸め）。
        internal const double StaticBoundsSlack = 1.1;

        /// <summary>
        /// 静的経路のbounds（rootBone = 頭部の局所空間）: 頭部の原点を中心とする立方体。半径（world）は、頂点ごとに、weightを持つBoneについての
        /// 「骨格の経路の長さ（頭部 → Bone、いまの姿勢のTransformの間の距離の和）＋ Boneから頂点までの距離 ＋ BlendShapeの変位の和」の最大を
        /// 1.1倍し、形状の差分（extraWorld）を足したもの。関節の回転（頭の向き・PhysBone・Humanoidの姿勢）では頭部からの距離はこの値を超えないので、
        /// 頭部が体に対してどう回っても頂点はboundsに入る。Boneの平行移動・伸縮（Constraintで動かす部品、PhysBoneのStretch、スケールのアニメーション）は
        /// この前提の外（1.1倍の余裕だけ）。localBoundsはrootBoneの局所空間（スケールを含む）なので、頭部のスケールで割る。
        /// </summary>
        internal static Bounds StaticBounds(SkinnedMeshRenderer renderer, Transform head, double extraWorld, out double radiusWorld)
        {
            radiusWorld = 0;
            var mesh = renderer.sharedMesh;
            var bones = renderer.bones;
            if (mesh == null || bones.Length == 0) return renderer.localBounds;
            var bindposes = mesh.bindposes;
            // 頭部の祖先までの経路の長さ。
            var up = new Dictionary<Transform, double>();
            double along = 0;
            for (var t = head; t != null; t = t.parent)
            {
                up[t] = along;
                if (t.parent != null) along += (t.position - t.parent.position).magnitude;
            }
            var chain = new double[bones.Length];
            var stretch = new double[bones.Length];
            var toWorld = new Matrix4x4[bones.Length];
            for (var b = 0; b < bones.Length; b++)
            {
                var bone = bones[b];
                if (bone == null || b >= bindposes.Length) { chain[b] = double.NaN; continue; }
                double d = 0;
                var t = bone;
                while (t != null && !up.ContainsKey(t))
                {
                    if (t.parent != null) d += (t.position - t.parent.position).magnitude;
                    t = t.parent;
                }
                chain[b] = t != null ? d + up[t] : (bone.position - head.position).magnitude + along;
                toWorld[b] = bone.localToWorldMatrix;
                stretch[b] = Frobenius(bone.localToWorldMatrix * bindposes[b]);
            }
            var vertices = mesh.vertices;
            var n = vertices.Length;
            var blend = new double[n];
            if (mesh.blendShapeCount > 0)
            {
                var dv = new Vector3[n];
                var shapeMax = new double[n];
                for (var shape = 0; shape < mesh.blendShapeCount; shape++)
                {
                    Array.Clear(shapeMax, 0, n);
                    for (var frame = 0; frame < mesh.GetBlendShapeFrameCount(shape); frame++)
                    {
                        mesh.GetBlendShapeFrameVertices(shape, frame, dv, null, null);
                        for (var i = 0; i < n; i++) shapeMax[i] = Math.Max(shapeMax[i], dv[i].magnitude);
                    }
                    for (var i = 0; i < n; i++) blend[i] += shapeMax[i];
                }
            }
            double radius = 0;
            using (var counts = mesh.GetBonesPerVertex())
            using (var weights = mesh.GetAllBoneWeights())
            {
                var start = 0;
                for (var i = 0; i < n; i++)
                {
                    var count = counts.Length == n ? counts[i] : 0;
                    for (var k = 0; k < count; k++)
                    {
                        var w = weights[start + k];
                        var b = w.boneIndex;
                        if (w.weight <= 0 || b < 0 || b >= bones.Length || double.IsNaN(chain[b])) continue;
                        var local = bindposes[b].MultiplyPoint3x4(vertices[i]);
                        var r = chain[b] + toWorld[b].MultiplyVector(local).magnitude + stretch[b] * blend[i];
                        if (r > radius) radius = r;
                    }
                    start += count;
                }
            }
            if (!(radius > 0))
            {
                // Boneのweightがない（読めない）Mesh: いまのworldのboundsの角までの距離で代える。
                var b = renderer.bounds;
                for (var c = 0; c < 8; c++)
                {
                    var corner = b.center + Vector3.Scale(b.extents, new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1));
                    radius = Math.Max(radius, (corner - head.position).magnitude);
                }
            }
            radiusWorld = radius * StaticBoundsSlack + extraWorld;
            var scale = head.lossyScale;
            var smallest = Mathf.Min(Mathf.Abs(scale.x), Mathf.Min(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            var half = smallest > 1e-12f ? (float)(radiusWorld / smallest) : 0f;
            return new Bounds(Vector3.zero, Vector3.one * (2 * half));
        }

        // Boundsを広げる量（rootBoneの局所空間）: 差分の最大の長さを、頭部のbind変換（H·B）でworldへ、rootBoneのスケールで局所へ直す。
        // 固定値（以前は0.2）では、rootBoneのスケールが1でない階層（cm単位など）で、差分ではみ出た部分がカリングされる。
        internal static float BoundsMargin(KakudollGpuBuild build, Transform head)
        {
            if (build.GeometryRenderer == null || head == null || build.MaxDeltaLength <= 0) return 0f;
            var carry = head.localToWorldMatrix * build.HeadBindpose;
            var stretch = Mathf.Max(((Vector3)carry.GetColumn(0)).magnitude, Mathf.Max(((Vector3)carry.GetColumn(1)).magnitude, ((Vector3)carry.GetColumn(2)).magnitude));
            var root = build.GeometryRenderer.rootBone != null ? build.GeometryRenderer.rootBone : build.GeometryRenderer.transform;
            var scale = root.lossyScale;
            var smallest = Mathf.Min(Mathf.Abs(scale.x), Mathf.Min(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            if (!(smallest > 1e-12f)) return 0f;
            return (float)(build.MaxDeltaLength * stretch / smallest);
        }

        // slotごとの描く側のShader（lilToonの拡張版か参照Shaderか）。
        private sealed class Target
        {
            internal KakudollShaderFamily Family;
            internal Shader LilToonVariant;
            internal Dictionary<string, Hook> Hooks;
        }

        // 元のMeshにそのまま焼くときの対応（文書の完全一致のハッシュで照合したRendererの、同じ番号のslot）。
        private static KakudollGpuPlacement FromResolution(VlatDocument document, MeshBindingResolutionReport bindings)
        {
            var placement = new KakudollGpuPlacement();
            var geometryBinding = document.KeyformGroups.Count != 0 ? document.KeyformGroups[0].MeshBinding : -1;
            for (var b = 0; b < document.Metadata.TargetAvatar.MeshBindings.Count; b++)
            {
                var resolved = bindings[b];
                if (!resolved.IsSuccess)
                {
                    placement.Failures[b] = resolved.Message;
                    continue;
                }
                var count = resolved.Renderer.sharedMaterials.Length;
                placement.SlotCounts[b] = count;
                for (var s = 0; s < count; s++) placement.Slots[(b, s)] = new List<(Renderer, int)> { (resolved.Renderer, s) };
                if (b != geometryBinding) continue;
                if (resolved.Renderer is SkinnedMeshRenderer skinned) placement.GeometryRenderer = skinned;
                else placement.Failures[b] = resolved.Message;
            }
            return placement;
        }

        // 元のslotの最初の置き場所（なければnull）。
        private static Material MaterialOf(KakudollGpuPlacement placement, int binding, int slot)
        {
            if (!placement.Slots.TryGetValue((binding, slot), out var list) || list.Count == 0) return null;
            var (renderer, finalSlot) = list[0];
            var materials = renderer.sharedMaterials;
            return finalSlot >= 0 && finalSlot < materials.Length ? materials[finalSlot] : null;
        }

        private static Target TargetOf(Dictionary<(Renderer, int), Target> targets, KakudollGpuPlacement placement, int binding, int slot)
        {
            if (placement.Slots.TryGetValue((binding, slot), out var list) && list.Count != 0 && targets.TryGetValue(list[0], out var target)) return target;
            return new Target { Family = KakudollShaderFamily.KakudollToon, Hooks = ToonHooks };
        }

        private static Dictionary<(Renderer, int), Target> ResolveTargets(KakudollGpuBuild build, KakudollGpuPlacement placement,
            KakudollGpuCompileOptions options)
        {
            var targets = new Dictionary<(Renderer, int), Target>();
            foreach (var list in placement.Slots.Values)
            foreach (var place in list)
            {
                if (targets.ContainsKey(place)) continue;
                var materials = place.renderer.sharedMaterials;
                var target = new Target { Family = KakudollShaderFamily.KakudollToon, Hooks = ToonHooks };
                var original = place.slot < materials.Length ? materials[place.slot] : null;
                if (options.PreferLilToonVariant && original != null && KakudollLilToonVariants.IsLilToon(original.shader))
                {
                    var variant = KakudollLilToonVariants.Find(original.shader, out var reason);
                    if (variant != null)
                    {
                        target.Family = KakudollShaderFamily.LilToon;
                        target.LilToonVariant = variant;
                        target.Hooks = LilToonHooks;
                        if (variant.name.IndexOf("FakeShadow", StringComparison.OrdinalIgnoreCase) >= 0)
                            build.Report.warnings.Add(original.name + ": lilToonのFakeShadowは独自の頂点関数で描くため、Kakudollの形状と外観は効きません（元の見た目のまま）。");
                    }
                    else build.Report.warnings.Add(original.name + ": " + reason + " 参照Shaderで描きます（lilToonの見た目は再現しません）。");
                }
                targets[place] = target;
            }
            return targets;
        }

        private static void CompileGeometry(KakudollGpuBuild build, VlatDocument document, IReadOnlyList<byte[]> buffers,
            KakudollGpuPlacement placement, Transform head, KakudollGpuCompileOptions options)
        {
            var group = document.KeyformGroups[0];
            var skinned = placement.GeometryRenderer;
            if (skinned == null || skinned.sharedMesh == null)
            {
                placement.Failures.TryGetValue(group.MeshBinding, out var why);
                build.Report.unsupported.Add("形状: 対象のSkinnedMeshRendererを解決できません（" + (why ?? "最終のアバターに対象の頂点がありません") + "）。");
                return;
            }
            var source = skinned.sharedMesh;
            var headIndex = Array.IndexOf(skinned.bones, head);
            if (headIndex < 0)
            {
                build.Report.unsupported.Add("形状: 頭部BoneがこのRendererのbonesにありません。");
                return;
            }
            // 静的経路の頭部の行列（描画のObject行列）はスケールを持たないので、行列の方式では使えない（avatarのスケールが落ちる）。常にS1。
            var matrix = options.GeometryMethod == KakudollGeometryMethod.Matrix && options.HeadSource != KakudollHeadSource.ObjectMatrix;
            build.Report.geometryMethod = matrix ? "matrix" : "normal-length";
            build.HeadBindpose = HeadBindpose(skinned, head);
            CheckScale(build, skinned, head, matrix);
            var n = source.vertexCount;
            var map = placement.GeometryOriginal;
            if (map != null && map.Length != n)
            {
                build.Report.unsupported.Add("形状: 永続IDの対応の長さ（" + map.Length + "）が最終のMeshの頂点数（" + n + "）と違います。");
                return;
            }
            var evaluator = new KeyformReferenceEvaluator(document, buffers);
            var grid = ViewKeyGrids.For(group);
            var keys = group.Keys.Count;
            var hasNormals = evaluator.HasNormals;
            var deltas = new Float3[keys][];
            var normalDeltas = new Float3[keys][];
            var originalCount = map == null ? n : document.Metadata.TargetAvatar.MeshBindings[group.MeshBinding].VertexCount;
            // 元のMeshの空間 → 最終のMeshの空間。同じ頭部Boneで B_final·p_final = B_original·p_original なので L = B_final⁻¹·B_original。
            // 法線差分は向きなので、Lをスケールで割った回転で運ぶ（相似変換で厳密。結合で非一様の変換が入るときは近似）。
            var carry = map == null ? Matrix4x4.identity : build.HeadBindpose.inverse * placement.OriginalHeadBindpose;
            var normalCarry = NormalCarry(carry);
            var occurrences = map == null ? null : new int[originalCount];
            var hasDelta = map == null ? null : new bool[originalCount];
            if (map != null)
                for (var i = 0; i < n; i++)
                {
                    var o = map[i];
                    if (o >= 0 && o < originalCount) occurrences[o]++;
                }
            for (var k = 0; k < keys; k++)
            {
                // 格子の点ではそのキーの重みだけが1なので、評価値がキーの差分そのもの。
                var yaw = group.Keys[k].Yaw;
                var pitch = group.Keys[k].Pitch ?? 0;
                var original = new Float3[originalCount];
                evaluator.Evaluate(yaw, pitch, original);
                var originalNormals = new Float3[originalCount];
                if (hasNormals) evaluator.EvaluateNormals(yaw, pitch, originalNormals);
                if (map == null)
                {
                    deltas[k] = original;
                    normalDeltas[k] = originalNormals;
                    continue;
                }
                // 最終の頂点ごとに、元の頂点の差分を運ぶ（複製された頂点は同じ差分、他のMeshの頂点は0）。
                deltas[k] = new Float3[n];
                normalDeltas[k] = new Float3[n];
                for (var i = 0; i < n; i++)
                {
                    var o = map[i];
                    if (o < 0 || o >= originalCount) continue;
                    deltas[k][i] = Multiply(carry, original[o]);
                    normalDeltas[k][i] = Multiply(normalCarry, originalNormals[o]);
                }
                for (var o = 0; o < originalCount; o++)
                    hasDelta[o] |= !original[o].Equals(default(Float3)) || !originalNormals[o].Equals(default(Float3));
            }
            if (map != null)
            {
                for (var o = 0; o < originalCount; o++)
                {
                    if (!hasDelta[o]) continue;
                    if (occurrences[o] == 0) build.Report.removedKeyformVertices++;
                    else if (occurrences[o] > 1) build.Report.duplicatedKeyformVertices++;
                }
                for (var i = 0; i < n; i++)
                {
                    if (map[i] < 0) build.Report.foreignVertices++;
                    else
                    {
                        build.Report.idTaggedVertices++;
                        if (map[i] < originalCount) build.Report.idResolvedVertices++;
                    }
                }
                if (build.Report.removedKeyformVertices > 0)
                    build.Report.warnings.Add(build.Report.removedKeyformVertices + " 頂点は差分を持ちますが、ビルドの最適化・削除で最終のMeshから消えました（その頂点の形状はありません）。");
                if (build.Report.idResolvedVertices != build.Report.idTaggedVertices)
                    build.Report.unsupported.Add("形状: 永続IDの元の頂点の番号が範囲外の頂点が " + (build.Report.idTaggedVertices - build.Report.idResolvedVertices) + " あります（別の文書・別のMeshのIDの可能性）。");
            }
            var weights = source.boneWeights;
            var normals = source.normals;
            var tangents = source.tangents;
            var normalMorph = new bool[n];
            var tangentMorph = new bool[n];
            var dp = new Vector3[n]; var dn = new Vector3[n]; var dt = new Vector3[n];
            for (var shape = 0; shape < source.blendShapeCount; shape++)
                for (var f = 0; f < source.GetBlendShapeFrameCount(shape); f++)
                {
                    source.GetBlendShapeFrameVertices(shape, f, dp, dn, dt);
                    for (var i = 0; i < n; i++)
                    {
                        if (dn[i] != Vector3.zero) normalMorph[i] = true;
                        if (dt[i] != Vector3.zero) tangentMorph[i] = true;
                    }
                }
            // Boneの分類: 頭部と、頭部に対して静的な子孫（行列で厳密）／頭部の部分木（頭部の枠で近似できる）。
            var bones = skinned.bones;
            var rigidBone = new bool[bones.Length];
            var subtreeBone = new bool[bones.Length];
            for (var b = 0; b < bones.Length; b++)
            {
                var bone = bones[b];
                subtreeBone[b] = bone != null && (bone == head || bone.IsChildOf(head));
                rigidBone[b] = subtreeBone[b] && !MovesRelativeToHead(bone, head, options.IsDynamicBone);
            }
            if (map != null && placement.OriginalPositions != null && placement.OriginalPositions.Length == originalCount)
            {
                // 対応の診断: 頭部剛体の頂点では、最終の位置が元の位置を L で運んだ位置に一致するはず（BlendShapeの固定などで動いた頂点を除く）。
                var vertices = source.vertices;
                for (var i = 0; i < n; i++)
                {
                    var o = map[i];
                    if (o < 0 || o >= originalCount || !OnlyOn(weights, i, rigidBone)) continue;
                    var residual = (vertices[i] - carry.MultiplyPoint3x4(placement.OriginalPositions[o])).magnitude;
                    if (residual > build.Report.placementResidual) build.Report.placementResidual = residual;
                }
            }
            var compact = new List<int>();
            var methods = new List<byte>();      // delta texture の A。0 行列、1/2 S1、3/4 局所枠（4 は 2 Bone 用）
            for (var i = 0; i < n; i++)
            {
                var any = false;
                var anyNormal = false;
                for (var k = 0; k < keys; k++)
                {
                    any |= !deltas[k][i].Equals(default(Float3));
                    anyNormal |= !normalDeltas[k][i].Equals(default(Float3));
                }
                if (!any && !anyNormal) continue;
                build.Report.keyformVertices++;
                byte method;
                if (OnlyOn(weights, i, rigidBone))
                {
                    // 1・2: 頭部剛体（頭部と静的な子孫だけにweight）。
                    if (!RigidMethod(build, matrix, normalMorph[i], tangentMorph[i], normals, tangents, n, i, out method)) continue;
                }
                else if (options.NonRigid == KakudollNonRigidPolicy.Exclude)
                {
                    build.Report.excludedNonRigidVertices++;
                    continue;
                }
                else if ((options.ForceLocalFrameForExpressionVertices || (!normalMorph[i] && !tangentMorph[i])) && FrameUsable(normals, tangents, n, i))
                {
                    // 表情が法線・接線を変えない非剛体の頂点。局所枠（S2）。
                    method = 3;
                    build.Report.localFrameVertices++;
                    if (weights.Length != 0 && weights[i].weight1 > 0)
                    {
                        build.Report.localFrameBlendedVertices++;
                        if (UseTwoBoneFrame(weights[i], normals[i], tangents[i]))
                        {
                            method = 4;
                            build.Report.localFrameTwoBoneVertices++;
                        }
                    }
                }
                else if (OnlyOn(weights, i, subtreeBone))
                {
                    // 頭部の部分木のBoneだけ（表情が枠を変える、接線がないなど）。頭部の枠で近似（静止時は厳密、揺れで1次の誤差）。
                    if (!RigidMethod(build, matrix, normalMorph[i], tangentMorph[i], normals, tangents, n, i, out method)) continue;
                    build.Report.headApproximationVertices++;
                }
                else
                {
                    // 5: 対象外（数を報告する）。
                    build.Report.excludedNonRigidVertices++;
                    if (!FrameUsable(normals, tangents, n, i)) build.Report.excludedFrameVertices++;
                    else build.Report.excludedExpressionVertices++;
                    continue;
                }
                compact.Add(i);
                methods.Add(method);
                if (anyNormal) build.Report.normalDeltaVertices++;
            }
            build.Report.affectedVertices = compact.Count;
            build.Report.pitchLevels = grid.UsesPitch ? grid.PitchCount : 0;
            var mesh = Object.Instantiate(source);
            mesh.name = source.name + " (Kakudoll GPU)";
            mesh.hideFlags = HideFlags.DontSave;
            build.Created.Add(mesh);
            if (options.ReorderVertices)
            {
                build.Report.warnings.Add("頂点を並べ替えました。頂点IDを使う他の機能（一部のShader・ツール）と併用できません。");
                build.Report.indexChannel = "vertex-id";
                var order = new List<int>(compact);
                var used = new bool[n];
                foreach (var i in compact) used[i] = true;
                for (var i = 0; i < n; i++) if (!used[i]) order.Add(i);
                Object.DestroyImmediate(mesh);
                build.Created.Remove(mesh);
                mesh = Permute(source, order.ToArray());
                mesh.hideFlags = HideFlags.DontSave;
                build.Created.Add(mesh);
            }
            else
            {
                // 永続IDのチャンネル（この文書だけが使っている）があれば、そこをcompact indexで上書きする。
                var channel = placement.IndexChannel;
                for (var c = 4; c <= 7 && channel < 0; c++)
                    if (!source.HasVertexAttribute((VertexAttribute)((int)VertexAttribute.TexCoord0 + c))) channel = c;
                if (channel < 0)
                {
                    build.Report.unsupported.Add("形状: UV4〜UV7がすべて使われているため、頂点番号を書けません（並べ替えを使うか、UVを空けてください）。");
                    Object.DestroyImmediate(mesh);
                    build.Created.Remove(mesh);
                    return;
                }
                build.Report.indexChannel = "uv" + channel;
                var uv = new Vector4[n];
                for (var i = 0; i < n; i++) uv[i] = new Vector4(-1, 0, 0, 0);
                for (var c = 0; c < compact.Count; c++) uv[compact[c]] = new Vector4(c, 0, 0, 0);
                mesh.SetUVs(channel, uv);
            }
            mesh.UploadMeshData(false);
            build.GeometryMesh = mesh;
            build.GeometryRenderer = skinned;

            // 配置: タイルごとに Pitchの段 × (Yawの列 + 2) 行。各段の最初と最後の行は中立。Yawだけの文書は段1つ（従来と同じ）。
            var columns = grid.YawCount;
            var levels = grid.UsesPitch ? grid.PitchCount : 1;
            var count = Math.Max(1, compact.Count);
            var width = Math.Min(options.TileWidth, count);
            var tiles = (count + width - 1) / width;
            var rowsPerLevel = columns + 2;
            var rowsPerTile = rowsPerLevel * levels;
            var height = tiles * rowsPerTile;
            var data = new ushort[width * height * 4];
            var normalData = hasNormals ? new ushort[width * height * 4] : null;
            for (var c = 0; c < compact.Count; c++)
            {
                var i = compact[c];
                var tile = c / width;
                var x = c - tile * width;
                // 0 は差分そのもの、1・2 は法線長か接線長で割る。3・4 は bind 時の枠 [t n b] での係数。
                var method = methods[c];
                for (var k = 0; k < keys; k++)
                {
                    var level = k / columns;
                    var column = k - level * columns;
                    var texel = ((tile * rowsPerTile + level * rowsPerLevel + 1 + column) * width + x) * 4;
                    var d = deltas[k][i];
                    build.MaxDeltaLength = Math.Max(build.MaxDeltaLength, Math.Sqrt(d.LengthSquared));
                    var e = Encode(d, method, normals, tangents, i);
                    data[texel] = Mathf.FloatToHalf((float)e.X);
                    data[texel + 1] = Mathf.FloatToHalf((float)e.Y);
                    data[texel + 2] = Mathf.FloatToHalf((float)e.Z);
                    data[texel + 3] = Mathf.FloatToHalf(method);
                    if (normalData == null) continue;
                    var m = Encode(normalDeltas[k][i], method, normals, tangents, i);
                    normalData[texel] = Mathf.FloatToHalf((float)m.X);
                    normalData[texel + 1] = Mathf.FloatToHalf((float)m.Y);
                    normalData[texel + 2] = Mathf.FloatToHalf((float)m.Z);
                }
            }
            build.DeltaTexture = DeltaTexture("Kakudoll Delta", width, height, data, options.ReleaseTextureCpuCopy);
            build.Created.Add(build.DeltaTexture);
            if (normalData != null)
            {
                build.NormalDeltaTexture = DeltaTexture("Kakudoll Normal Delta", width, height, normalData, options.ReleaseTextureCpuCopy);
                build.Created.Add(build.NormalDeltaTexture);
            }
            build.Report.deltaTextureWidth = width;
            build.Report.deltaTextureHeight = height;
            build.Report.deltaTextureBytes = (long)width * height * 8 * (normalData != null ? 2 : 1);
            if (build.Report.localFrameBlendedVertices > 0)
                build.Report.warnings.Add("局所枠（S2）で変形する " + build.Report.localFrameVertices + " 頂点のうち " +
                    build.Report.localFrameBlendedVertices + " 頂点に複数の Bone が影響します。Bone 同士の相対回転で近似誤差が出るため、揺れたときの境界を確認してください。");
            if (build.Report.headApproximationVertices > 0)
                build.Report.warnings.Add(build.Report.headApproximationVertices + " 頂点は表情が法線・接線を変えるなどで局所枠を使えないため、頭部の枠で近似します（静止姿勢で厳密、Boneの回転で1次の誤差）。");
            if (build.Report.excludedNonRigidVertices > 0)
                build.Report.warnings.Add(build.Report.excludedNonRigidVertices + " 頂点は頭部剛体でなく、局所枠も頭部の枠での近似も使えないため、GPUでは形状を適用しません（CPU Runtimeでは適用されます）。" +
                    (options.NonRigid == KakudollNonRigidPolicy.Exclude ? "（非剛体を対象外にする設定）" : string.Empty));
            if (build.Report.excludedExpressionVertices > 0)
                build.Report.warnings.Add(build.Report.excludedExpressionVertices + " 頂点は表情BlendShapeが法線・接線を変えるため、GPUでは形状を適用しません。");
            if (build.Report.excludedDegenerateVertices > 0)
                build.Report.warnings.Add(build.Report.excludedDegenerateVertices + " 頂点は法線の長さが0のため、GPUでは形状を適用しません（面積0の三角形だけに接する頂点など）。");
            if (hasNormals && build.Report.tangentSigmaVertices > 0)
                build.Report.warnings.Add("表情が法線を変える頂点の法線差分は、表情と同時に効くと向きが近似になります（未検証）。");
        }

        private static Texture2D DeltaTexture(string name, int width, int height, ushort[] data, bool releaseCpuCopy)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGBAHalf, false, true)
            {
                name = name, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, anisoLevel = 0, hideFlags = HideFlags.DontSave,
            };
            texture.SetPixelData(data, 0);
            texture.Apply(false, releaseCpuCopy);
            return texture;
        }

        private static void CheckScale(KakudollGpuBuild build, SkinnedMeshRenderer renderer, Transform head, bool matrix)
        {
            foreach (var t in new[] { renderer.transform, head })
            {
                var s = t.lossyScale;
                if (s.x <= 0 || s.y <= 0 || s.z <= 0)
                    build.Report.warnings.Add(t.name + " のスケールに負の成分があります。形状の差分はこの条件で検証していません（INCONCLUSIVE、K-039）。");
                else if (!matrix && (Mathf.Abs(s.x - s.y) > 1e-4f * s.x || Mathf.Abs(s.x - s.z) > 1e-4f * s.x))
                    build.Report.warnings.Add(t.name + " のスケールが一様ではありません。S1（法線長）の前提を満たさず、差分がずれます（行列の方式なら厳密）。");
            }
        }

        // weightが印のついたBoneだけにあるか（印のないBoneのweightの和が1e-5以下）。
        private static bool OnlyOn(BoneWeight[] weights, int i, bool[] marked)
        {
            if (weights.Length == 0) return false;
            var w = weights[i];
            float other = 0;
            if (!Marked(marked, w.boneIndex0)) other += w.weight0;
            if (!Marked(marked, w.boneIndex1)) other += w.weight1;
            if (!Marked(marked, w.boneIndex2)) other += w.weight2;
            if (!Marked(marked, w.boneIndex3)) other += w.weight3;
            return other <= 1e-5f;
        }

        private static bool Marked(bool[] marked, int bone) => bone >= 0 && bone < marked.Length && marked[bone];

        // 頭部からそのBoneまでの間（そのBoneを含み、頭部を含まない）に、頭部に対して動くTransformがあるか。
        private static bool MovesRelativeToHead(Transform bone, Transform head, Func<Transform, bool> isDynamic)
        {
            if (isDynamic == null) return false;
            for (var t = bone; t != null && t != head; t = t.parent)
                if (isDynamic(t)) return true;
            return false;
        }

        // 頭部剛体の頂点（と頭部の枠で近似する頂点）の方式。行列なら0。S1なら法線長（1）か、表情が法線を変える頂点は接線長（2）。使えなければfalse。
        private static bool RigidMethod(KakudollGpuBuild build, bool matrix, bool normalMorph, bool tangentMorph, Vector3[] normals, Vector4[] tangents, int n, int i, out byte method)
        {
            method = 0;
            if (matrix)
            {
                // 行列の方式は法線・接線の長さを使わないので、表情が法線・接線を変える頂点も、法線長0の頂点も対象にできる。
                build.Report.matrixVertices++;
                return true;
            }
            var useTangent = false;
            if (normalMorph)
            {
                if (tangents.Length == n && !tangentMorph && tangents[i].sqrMagnitude > 0) useTangent = true;
                else { build.Report.excludedExpressionVertices++; return false; }
            }
            // σの基準（bind時の法線・接線の長さ）が0の頂点（球の極など、面積0の三角形だけに接する頂点）は、差分を割れないので対象外にする。
            var reference = useTangent ? ((Vector3)tangents[i]).magnitude : normals.Length == n ? normals[i].magnitude : 0f;
            if (!(reference > 1e-6f)) { build.Report.excludedDegenerateVertices++; return false; }
            method = useTangent ? (byte)2 : (byte)1;
            if (useTangent) build.Report.tangentSigmaVertices++;
            else build.Report.normalLengthVertices++;
            return true;
        }

        // 局所枠を作れる頂点か: 法線・接線があり、平行でない（‖n × t‖ > 1e-3 ‖n‖‖t‖）。
        private static bool FrameUsable(Vector3[] normals, Vector4[] tangents, int n, int i)
        {
            if (normals.Length != n || tangents.Length != n) return false;
            var nn = normals[i];
            var t = (Vector3)tangents[i];
            var c = Vector3.Cross(nn, t).magnitude;
            return nn.sqrMagnitude > 0 && t.sqrMagnitude > 0 && c > 1e-3 * nn.magnitude * t.magnitude;
        }

        // 2 Bone の回転の混合では、直交・等長の [n t] の最大特異値を使うと回転軸に対する最悪誤差が小さくなる。
        // Mesh.boneWeights は重みの降順。変形前から歪んだ枠や、3 Bone 以上では従来の面積に基づく方式を使う。
        internal static bool UseTwoBoneFrame(BoneWeight w, Vector3 n, Vector3 t)
        {
            if (w.weight0 <= 0 || w.weight1 <= 0 || w.weight2 > 0 || w.weight3 > 0 || w.boneIndex0 == w.boneIndex1) return false;
            float nn = n.sqrMagnitude, tt = t.sqrMagnitude;
            float tolerance = 1e-4f * Mathf.Min(nn, tt);
            return tolerance > 0 && Mathf.Abs(nn - tt) <= tolerance && Mathf.Abs(Vector3.Dot(n, t)) <= tolerance;
        }

        // 3・4: 枠 [t n b]（b = n × t）での係数 (α, γ, βs)。s は 3 で √‖b‖、4 で [n t] の最小特異値。
        internal static Float3 Encode(Float3 d, byte method, Vector3[] normals, Vector4[] tangents, int i)
        {
            switch (method)
            {
                case 1:
                {
                    var s = 1.0 / normals[i].magnitude;
                    return new Float3(d.X * s, d.Y * s, d.Z * s);
                }
                case 2:
                {
                    var s = 1.0 / ((Vector3)tangents[i]).magnitude;
                    return new Float3(d.X * s, d.Y * s, d.Z * s);
                }
                case 3:
                case 4:
                {
                    double nx = normals[i].x, ny = normals[i].y, nz = normals[i].z;
                    double tx = tangents[i].x, ty = tangents[i].y, tz = tangents[i].z;
                    // b = n × t
                    double bx = ny * tz - nz * ty, by = nz * tx - nx * tz, bz = nx * ty - ny * tx;
                    // クラメルの公式: [t n b] (α, γ, β)ᵀ = d。det = t · (n × b)。
                    double Det(double ax, double ay, double az, double cx, double cy, double cz, double ex, double ey, double ez) =>
                        ax * (cy * ez - cz * ey) + ay * (cz * ex - cx * ez) + az * (cx * ey - cy * ex);
                    var det = Det(tx, ty, tz, nx, ny, nz, bx, by, bz);
                    var alpha = Det(d.X, d.Y, d.Z, nx, ny, nz, bx, by, bz) / det;
                    var gamma = Det(tx, ty, tz, d.X, d.Y, d.Z, bx, by, bz) / det;
                    var beta = Det(tx, ty, tz, nx, ny, nz, d.X, d.Y, d.Z) / det;
                    var areaSquared = bx * bx + by * by + bz * bz;
                    if (method == 3) return new Float3(alpha, gamma, beta * Math.Sqrt(Math.Sqrt(areaSquared)));
                    // σ_min = ‖n × t‖ / σ_max。差の小さい 2 数の引き算を避け、静止時の丸めも補う。
                    var nn = nx * nx + ny * ny + nz * nz;
                    var tt = tx * tx + ty * ty + tz * tz;
                    var nt = nx * tx + ny * ty + nz * tz;
                    var maxSquared = .5 * (nn + tt + Math.Sqrt((nn - tt) * (nn - tt) + 4 * nt * nt));
                    return new Float3(alpha, gamma, beta * Math.Sqrt(areaSquared / maxSquared));
                }
                default:
                    return d;
            }
        }

        // 行列の3x3の部分を差分に掛ける（doubleで計算する）。
        private static Float3 Multiply(Matrix4x4 m, Float3 d) => new Float3(
            m.m00 * d.X + m.m01 * d.Y + m.m02 * d.Z,
            m.m10 * d.X + m.m11 * d.Y + m.m12 * d.Z,
            m.m20 * d.X + m.m21 * d.Y + m.m22 * d.Z);

        // 法線差分を運ぶ行列: Lを体積の3乗根で割った行列（相似変換なら回転そのもの）。
        private static Matrix4x4 NormalCarry(Matrix4x4 carry)
        {
            var det = carry.determinant;
            if (!(Math.Abs(det) > 1e-18)) return Matrix4x4.identity;
            var s = (float)(1.0 / Math.Pow(Math.Abs(det), 1.0 / 3.0));
            var m = carry;
            for (var r = 0; r < 3; r++)
                for (var c = 0; c < 3; c++)
                    m[r, c] = carry[r, c] * s;
            return m;
        }

        internal static Matrix4x4 HeadBindpose(SkinnedMeshRenderer renderer, Transform head)
        {
            var index = Array.IndexOf(renderer.bones, head);
            var mesh = renderer.sharedMesh;
            return index >= 0 && mesh != null && index < mesh.bindposes.Length ? mesh.bindposes[index] : Matrix4x4.identity;
        }

        // 適用先ごとのLUT行。
        private sealed class RowSet
        {
            internal int Visibility = -1, Opacity = -1, OutlineVisible = -1;
            internal readonly Dictionary<Hook, int> Rows = new Dictionary<Hook, int>();
            internal readonly Dictionary<Hook, bool> Crossfade = new Dictionary<Hook, bool>();
            internal readonly Dictionary<Hook, Texture[]> TextureSlots = new Dictionary<Hook, Texture[]>();
            internal bool HasOpacity;

            internal int Row(Hook hook) => Rows.TryGetValue(hook, out var row) ? row : -1;
        }

        // LUTの論理行（適用先の値ひとつ）。
        private sealed class LutRow
        {
            internal LutRowKind Kind;
            internal bool Convert;                       // sRGBの数値で作用させる（Linearの色空間の、HDRでない色）
            internal int[] Channels;                     // この行を決めるチャンネル（Pitchを使うトラックの数え上げに使う）
            internal readonly double[] Baked = new double[4];   // 焼いた時点の元の値（sRGBの数値）
            internal Action<double[], double[]> Resolve; // evaluator.Evaluate の後で呼ぶ。Affine: (係数M, 切片N)、それ以外: (値, 未使用)
            internal Action<double[]> Final;             // evaluator.Evaluate の後で呼ぶ。焼いた時点の元の値での最終値（色はLinearの色空間ならlinear）
            internal int Layout;                         // 0 Yawだけ、1 解析、2 密
            internal bool LinearPitch;                   // 解析行の実キー間だけ直線
            internal double[] PitchKeys = Array.Empty<double>();
            internal double PitchStart, PitchEnd;
            internal int Start, BlockRows;
        }

        internal enum LutRowKind { Affine, Plain, Nearest }

        private static Dictionary<(int, int), RowSet> CompileAppearance(KakudollGpuBuild build, VlatDocument document,
            KakudollGpuPlacement placement, KakudollGpuCompileOptions options, Dictionary<(Renderer, int), Target> targets,
            IReadOnlyList<Texture> textures)
        {
            var evaluator = AppearanceEvaluator.For(document);
            var channels = evaluator.Channels;
            var rows = new Dictionary<(int, int), RowSet>();
            var lutRows = new List<LutRow>();
            var samples = options.LutSamples;
            var linearSpace = QualitySettings.activeColorSpace == ColorSpace.Linear;
            // 可視性はRenderer全体とslotのANDを、slotごとの1行に焼く。
            var visibilityBySlot = new Dictionary<(int, int), List<int>>();
            var wholeByRenderer = new Dictionary<int, List<int>>();
            var values = new double[8];
            var contributions = new double[8];
            for (var c = 0; c < channels.Count; c++)
            {
                var channel = channels[c];
                if (!placement.SlotCounts.TryGetValue(channel.MeshBinding, out var slotCount))
                {
                    build.Report.unsupported.Add(Describe(channel) + ": Rendererを解決できません。");
                    continue;
                }
                if (channel.Kind == AppearanceTrackKinds.Visibility && channel.Semantic == null)
                {
                    if (channel.MaterialSlot < 0)
                    {
                        if (!wholeByRenderer.TryGetValue(channel.MeshBinding, out var list)) wholeByRenderer[channel.MeshBinding] = list = new List<int>();
                        list.Add(c);
                        for (var s = 0; s < slotCount; s++) Slot(rows, channel.MeshBinding, s);
                    }
                    else
                    {
                        var key = (channel.MeshBinding, channel.MaterialSlot);
                        if (!visibilityBySlot.TryGetValue(key, out var list)) visibilityBySlot[key] = list = new List<int>();
                        list.Add(c);
                        Slot(rows, channel.MeshBinding, channel.MaterialSlot);
                    }
                    continue;
                }
                var material = MaterialOf(placement, channel.MeshBinding, channel.MaterialSlot);
                if (channel.MaterialSlot < 0 || channel.MaterialSlot >= slotCount || material == null)
                {
                    build.Report.unsupported.Add(Describe(channel) + (channel.MaterialSlot >= 0 && channel.MaterialSlot < slotCount &&
                        !placement.Slots.ContainsKey((channel.MeshBinding, channel.MaterialSlot))
                            ? ": このslotの三角形はビルドの最適化・削除で最終のMeshに残っていません。" : ": Material slotがありません。"));
                    continue;
                }
                var set = Slot(rows, channel.MeshBinding, channel.MaterialSlot);
                var target = TargetOf(targets, placement, channel.MeshBinding, channel.MaterialSlot);
                var ci = c;
                if (channel.Kind == AppearanceTrackKinds.Opacity)
                {
                    set.Opacity = lutRows.Count;
                    set.HasOpacity = true;
                    var factor = new double[1];
                    lutRows.Add(new LutRow
                    {
                        Kind = LutRowKind.Plain, Channels = new[] { ci },
                        Resolve = (dest, _) => { evaluator.Resolve(ci, null, factor); Fill(dest, factor[0]); },
                        Final = dest => { evaluator.Resolve(ci, null, factor); Fill(dest, factor[0]); },
                    });
                    build.Report.channels.Add(Describe(channel) + " → LUT行 " + set.Opacity);
                    continue;
                }
                if (channel.Kind == AppearanceTrackKinds.Visibility)
                {
                    // semantic outline: 輪郭線だけの表示（最近傍）。
                    set.OutlineVisible = lutRows.Count;
                    var flag = new double[1];
                    lutRows.Add(new LutRow
                    {
                        Kind = LutRowKind.Nearest, Channels = new[] { ci },
                        Resolve = (dest, _) => { evaluator.Resolve(ci, null, flag); Fill(dest, flag[0]); },
                        Final = dest => { evaluator.Resolve(ci, null, flag); Fill(dest, flag[0]); },
                    });
                    build.Report.channels.Add(Describe(channel) + " → LUT行 " + set.OutlineVisible + "（輪郭線の表示）");
                    continue;
                }
                if (channel.Kind == AppearanceTrackKinds.RenderQueue)
                {
                    build.Report.unsupported.Add(Describe(channel) + ": GPU RuntimeではRender Queueを視点ごとに変えられません（CPU Runtimeで使えます。代わりにrender.depthOffsetを検討してください）。");
                    continue;
                }
                // 元のMaterialで値を読むプロパティと、描く側のShaderのフック。
                string baseProperty = channel.Property, targetProperty = channel.Property;
                if (channel.Semantic != null)
                {
                    if (!KakudollShaderProfiles.Resolve(material, channel.Semantic, out var binding, out var reason) &&
                        channel.Semantic != AppearanceSemantics.DepthOffset)
                    {
                        build.Report.unsupported.Add(Describe(channel) + ": " + reason);
                        continue;
                    }
                    baseProperty = binding?.Property;
                    var targetProfile = KakudollShaderProfiles.For(target.Family);
                    targetProperty = targetProfile != null && targetProfile.TryGet(channel.Semantic, out var tb) ? tb.Property : null;
                }
                if (targetProperty == null || !target.Hooks.TryGetValue(targetProperty, out var hook))
                {
                    build.Report.unsupported.Add(Describe(channel) + ": " + (target.Family == KakudollShaderFamily.LilToon ? "lilToonの拡張Shader" : "参照Shader") +
                        "にこのプロパティのフックがありません（" + string.Join(", ", target.Hooks.Keys) + " に対応）。");
                    continue;
                }
                if (set.Rows.ContainsKey(hook))
                {
                    // 同じslotの同じフックを、別の適用先（意味で指定したトラックとプロパティ名で指定したトラック）が両方操作している。
                    build.Report.unsupported.Add(Describe(channel) + ": 同じプロパティ（" + targetProperty + "）を別のトラックが操作しているため、このトラックは使いません。");
                    continue;
                }
                var row = lutRows.Count;
                if (channel.Kind == AppearanceTrackKinds.Texture)
                {
                    var slots = TextureSlots(document, evaluator, ci, textures, out var map, out var problem);
                    if (problem != null) { build.Report.unsupported.Add(Describe(channel) + ": " + problem); continue; }
                    var crossfade = channel.Blend == AppearanceBlendModes.Crossfade;
                    set.Rows[hook] = row;
                    set.Crossfade[hook] = crossfade;
                    set.TextureSlots[hook] = slots;
                    var selected = new double[1];
                    Action<double[]> weights = dest =>
                    {
                        dest[0] = dest[1] = dest[2] = dest[3] = 0;
                        if (!crossfade)
                        {
                            evaluator.Resolve(ci, null, selected);
                            dest[SlotOf(map, selected[0])] = 1;
                            return;
                        }
                        var count = evaluator.ResolveContributions(ci, values, contributions);
                        for (var i = 0; i < count; i++) dest[SlotOf(map, values[i])] += contributions[i];
                    };
                    lutRows.Add(new LutRow { Kind = crossfade ? LutRowKind.Plain : LutRowKind.Nearest, Channels = new[] { ci }, Resolve = (dest, _) => weights(dest), Final = weights });
                    build.Report.channels.Add(Describe(channel) + " → LUT行 " + row + "（" + (crossfade ? "crossfade" : "switch") + "、差し替え " + map.Count + " 枚）");
                    continue;
                }
                // 色・数値・ベクトル: 元の値 b へのアフィン作用（最終値 = M·b + N）。合成（override → multiply → add）は成分ごとに b について1次なので、
                // b = 0 での値が N、b = 1 での値 − N が M（評価器はそのまま使う）。キーの値は sRGB の数値なので、色は sRGB の数値で作用させる。
                var baseValue = ReadBase(material, baseProperty, channel);
                var components = channel.Components;
                var zero = new double[components];
                var one = Enumerable.Repeat(1.0, components).ToArray();
                var atZero = new double[components];
                var atOne = new double[components];
                var own = new double[components];
                var convert = channel.Kind == AppearanceTrackKinds.Color && linearSpace && !IsHdrColor(target, targetProperty);
                var lutRow = new LutRow
                {
                    Kind = LutRowKind.Affine, Channels = new[] { ci }, Convert = convert,
                    Resolve = (m, n) =>
                    {
                        evaluator.Resolve(ci, zero, atZero);
                        evaluator.Resolve(ci, one, atOne);
                        for (var i = 0; i < 4; i++)
                        {
                            var k = components == 1 ? 0 : i;
                            n[i] = atZero[k];
                            m[i] = atOne[k] - atZero[k];
                        }
                    },
                    Final = dest =>
                    {
                        evaluator.Resolve(ci, baseValue, own);
                        for (var i = 0; i < 4; i++) dest[i] = components == 1 ? own[0] : own[i];
                        if (convert) for (var i = 0; i < 3; i++) dest[i] = GammaToLinear(dest[i]);
                    },
                };
                for (var i = 0; i < 4; i++) lutRow.Baked[i] = components == 1 ? baseValue[0] : baseValue[i];
                lutRows.Add(lutRow);
                set.Rows[hook] = row;
                build.Report.channels.Add(Describe(channel) + " → LUT行 " + row + "（" + targetProperty + "）");
            }
            foreach (var pair in rows)
            {
                var (binding, slot) = pair.Key;
                var parts = new List<int>();
                if (visibilityBySlot.TryGetValue(pair.Key, out var own)) parts.AddRange(own);
                if (wholeByRenderer.TryGetValue(binding, out var whole)) parts.AddRange(whole);
                if (parts.Count == 0) continue;
                pair.Value.Visibility = lutRows.Count;
                var list = parts.ToArray();
                var flag = new double[1];
                Action<double[]> visible = dest =>
                {
                    var v = 1d;
                    foreach (var c in list) { evaluator.Resolve(c, null, flag); if (flag[0] < 0.5) v = 0; }
                    Fill(dest, v);
                };
                lutRows.Add(new LutRow { Kind = LutRowKind.Nearest, Channels = list, Resolve = (dest, _) => visible(dest), Final = visible });
                build.Report.channels.Add("visibility mesh " + binding + " slot " + slot + " → LUT行 " + pair.Value.Visibility);
            }
            if (lutRows.Count == 0) return rows;
            WriteLut(build, document, evaluator, lutRows, options);
            foreach (var lutRow in lutRows)
            {
                var r = lutRow;
                build.RowReferences2D.Add((yaw, pitch, dest) => { evaluator.Evaluate(yaw, pitch); r.Final(dest); return true; });
                build.RowReferences.Add((yaw, dest) => { evaluator.Evaluate(yaw, 0); r.Final(dest); return true; });
                build.RowIsVisibility.Add(r.Kind == LutRowKind.Nearest);
                build.RowLayouts.Add(r.Layout);
            }
            return rows;
        }

        private static void Fill(double[] dest, double value) => dest[0] = dest[1] = dest[2] = dest[3] = value;

        // 描く側のShaderで、そのプロパティがHDRの色か（UnityはHDRの色をLinearの色空間でもlinearに変換しない。lilToonのビルド時最適化と同じ扱い）。
        private static bool IsHdrColor(Target target, string property)
        {
            var shader = target.Family == KakudollShaderFamily.LilToon ? target.LilToonVariant : Shader.Find(ShaderName);
            if (shader == null || string.IsNullOrEmpty(property)) return false;
            var index = shader.FindPropertyIndex(property);
            return index >= 0 && (shader.GetPropertyFlags(index) & ShaderPropertyFlags.HDR) != 0;
        }

        // LUTを作る。論理行ごとにPitchの持ち方を選び（Yawだけ・解析・密）、header行に位置と持ち方を書き、標本ごとに評価器を1回だけ評価して全行に配る。
        private static void WriteLut(KakudollGpuBuild build, VlatDocument document, AppearanceEvaluator evaluator, List<LutRow> lutRows, KakudollGpuCompileOptions options)
        {
            var samples = options.LutSamples;
            var dense = Math.Max(2, options.PitchSamples);
            // Pitchを使うトラック（チャンネルごと）。
            var pitchTracks = new Dictionary<int, List<AppearanceTrack>>();
            for (var t = 0; t < document.AppearanceTracks.Count; t++)
            {
                var track = document.AppearanceTracks[t];
                if (!track.Enabled || !track.UsesPitch) continue;
                var channel = evaluator.GetTrackChannel(t);
                if (channel < 0) continue;
                if (!pitchTracks.TryGetValue(channel, out var list)) pitchTracks[channel] = list = new List<AppearanceTrack>();
                list.Add(track);
            }
            foreach (var row in lutRows)
            {
                var tracks = row.Channels.SelectMany(c => pitchTracks.TryGetValue(c, out var l) ? l : Enumerable.Empty<AppearanceTrack>()).ToList();
                if (tracks.Count == 0) row.Layout = 0;
                else if (tracks.Count == 1 && row.Kind != LutRowKind.Nearest && !options.ForceDenseLut)
                {
                    // 解析: Pitchを使うトラックが1本なら、最終値（アフィンの係数・切片、重み）はそのトラックのPitchの重みについて1次なので、
                    // 段と両端の行だけを持ち、Shaderで同じ区間と重みを計算する（2本以上の積は1次でないので密にする）。
                    var track = tracks[0];
                    row.Layout = 1;
                    row.LinearPitch = track.UsesLinear;
                    row.PitchKeys = track.Keys.Where(k => k.Pitch.HasValue).Select(k => k.Pitch.Value).Distinct().OrderBy(v => v).ToArray();
                    row.PitchStart = track.PitchSupportStart ?? -90;
                    row.PitchEnd = track.PitchSupportEnd ?? 90;
                    if (row.PitchKeys.Length > 4) { row.Layout = 2; row.PitchKeys = Array.Empty<double>(); }
                }
                else row.Layout = 2;
            }
            var headerLines = (lutRows.Count * 4 + samples - 1) / samples;
            int Height()
            {
                var h = headerLines;
                foreach (var row in lutRows)
                {
                    row.BlockRows = row.Layout == 0 ? 1 : row.Layout == 1 ? row.PitchKeys.Length + 2 : dense;
                    h += row.BlockRows * (row.Kind == LutRowKind.Affine ? 2 : 1);
                }
                return h;
            }
            var height = Height();
            while (height > 16384 && dense > 2)
            {
                dense = Math.Max(2, dense / 2);
                height = Height();
            }
            if (height > 16384) throw new InvalidOperationException("外観のLUTが大きすぎます（高さ " + height + "）。トラックを減らしてください。");
            var next = headerLines;
            foreach (var row in lutRows)
            {
                row.Start = next;
                next += row.BlockRows * (row.Kind == LutRowKind.Affine ? 2 : 1);
            }
            var pixels = new ushort[samples * height * 4];
            void Put(int x, int y, double a, double b, double c, double d)
            {
                var i = (y * samples + x) * 4;
                pixels[i] = Mathf.FloatToHalf((float)a); pixels[i + 1] = Mathf.FloatToHalf((float)b);
                pixels[i + 2] = Mathf.FloatToHalf((float)c); pixels[i + 3] = Mathf.FloatToHalf((float)d);
            }
            // header: 論理行 r の texel 4r〜4r+3。
            for (var r = 0; r < lutRows.Count; r++)
            {
                var row = lutRows[r];
                var keys = new double[4];
                for (var j = 0; j < 4; j++) keys[j] = j < row.PitchKeys.Length ? row.PitchKeys[j] : 0;
                var count = row.Layout == 1 ? row.PitchKeys.Length : row.Layout == 2 ? dense : 0;
                // 解析行の段数の符号で補間を区別する。従来の正の段数は smoothstep のまま。
                if (row.Layout == 1 && row.LinearPitch) count = -count;
                double[][] header =
                {
                    new double[] { row.Start / 256, row.Start % 256, row.Layout, count },
                    new double[] { row.PitchStart, row.PitchEnd, row.Kind == LutRowKind.Affine ? 1 : 0, row.Convert ? 1 : 0 },
                    keys,
                    row.Baked,
                };
                for (var j = 0; j < 4; j++)
                {
                    var i = r * 4 + j;
                    Put(i % samples, i / samples, header[j][0], header[j][1], header[j][2], header[j][3]);
                }
            }
            // 行ごとに必要なPitchの値（Yawだけの行は0、解析は両端と段、密は等間隔の標本）。同じPitchの行をまとめ、標本ごとに1回だけ評価する。
            var byPitch = new SortedDictionary<double, List<(LutRow row, int index)>>();
            void Need(double pitch, LutRow row, int index)
            {
                if (!byPitch.TryGetValue(pitch, out var list)) byPitch[pitch] = list = new List<(LutRow, int)>();
                list.Add((row, index));
            }
            foreach (var row in lutRows)
            {
                if (row.Layout == 0) Need(0, row, 0);
                else if (row.Layout == 1)
                {
                    Need(row.PitchStart, row, 0);
                    for (var j = 0; j < row.PitchKeys.Length; j++) Need(row.PitchKeys[j], row, j + 1);
                    Need(row.PitchEnd, row, row.PitchKeys.Length + 1);
                }
                else for (var j = 0; j < dense; j++) Need(LutPitch(j, dense), row, j);
            }
            var m = new double[4];
            var n = new double[4];
            foreach (var pair in byPitch)
                for (var i = 0; i < samples; i++)
                {
                    evaluator.Evaluate(LutYaw(i, samples), pair.Key);
                    foreach (var (row, index) in pair.Value)
                    {
                        row.Resolve(m, n);
                        Put(i, row.Start + index, m[0], m[1], m[2], m[3]);
                        if (row.Kind == LutRowKind.Affine) Put(i, row.Start + row.BlockRows + index, n[0], n[1], n[2], n[3]);
                    }
                }
            var lut = new Texture2D(samples, height, TextureFormat.RGBAHalf, false, true)
            {
                name = "Kakudoll Appearance LUT", filterMode = FilterMode.Bilinear, wrapModeU = TextureWrapMode.Repeat,
                wrapModeV = TextureWrapMode.Clamp, anisoLevel = 0, hideFlags = HideFlags.DontSave,
            };
            lut.SetPixelData(pixels, 0);
            lut.Apply(false, options.ReleaseTextureCpuCopy);
            build.Created.Add(lut);
            build.Lut = lut;
            build.Report.lutSamples = samples;
            build.Report.lutPitchSamples = lutRows.Any(r => r.Layout == 2) ? dense : 1;
            build.Report.lutRows = lutRows.Count;
            build.Report.lutHeight = height;
            build.Report.lutHeaderLines = headerLines;
            build.Report.lutAnalyticRows = lutRows.Count(r => r.Layout == 1);
            build.Report.lutDenseRows = lutRows.Count(r => r.Layout == 2);
            build.Report.lutBytes = (long)samples * height * 8;
        }

        // textureトラックの差し替え画像（文書の番号 → 差し替え1〜3）。元のテクスチャは0。
        private static Texture[] TextureSlots(VlatDocument document, AppearanceEvaluator evaluator, int channel,
            IReadOnlyList<Texture> textures, out Dictionary<int, int> map, out string problem)
        {
            map = new Dictionary<int, int>();
            problem = null;
            var slots = new Texture[4];
            for (var t = 0; t < document.AppearanceTracks.Count; t++)
            {
                if (evaluator.GetTrackChannel(t) != channel) continue;
                foreach (var key in document.AppearanceTracks[t].Keys)
                {
                    var index = (int)Math.Round(key.Value[0]);
                    if (index < 0 || map.ContainsKey(index)) continue;
                    if (map.Count == 3)
                    {
                        problem = "GPU Runtimeで1つの適用先に使える差し替え画像は3枚までです（CPU Runtimeは制限なし）。";
                        return slots;
                    }
                    var texture = textures != null && index < textures.Count ? textures[index] : null;
                    if (texture == null)
                    {
                        problem = "textures[" + index + "] のTextureが割り当てられていません。";
                        return slots;
                    }
                    map[index] = map.Count + 1;
                    slots[map[index]] = texture;
                }
            }
            return slots;
        }

        private static int SlotOf(Dictionary<int, int> map, double value)
        {
            var index = (int)Math.Round(value);
            return index >= 0 && map.TryGetValue(index, out var slot) ? slot : 0;
        }

        // UnityのColor.linearと同じsRGB→linear変換（負の値は符号を保つ）。
        internal static double GammaToLinear(double value)
        {
            var a = Math.Abs(value);
            var linear = a <= 0.04045 ? a / 12.92 : Math.Pow((a + 0.055) / 1.055, 2.4);
            return value < 0 ? -linear : linear;
        }

        /// <summary>LUTの標本iのYaw（texel中心）。Shaderは u = (yaw + 180) / 360 でbilinearに読む。</summary>
        internal static double LutYaw(int i, int samples) => -180.0 + 360.0 * (i + 0.5) / samples;

        /// <summary>LUTのPitch標本jのPitch（両端を含む等間隔）。標本数1ならPitchを使わない（0）。</summary>
        internal static double LutPitch(int j, int samples) => samples <= 1 ? 0 : -90.0 + 180.0 * j / (samples - 1);

        private static RowSet Slot(Dictionary<(int, int), RowSet> rows, int binding, int slot)
        {
            if (!rows.TryGetValue((binding, slot), out var set)) rows[(binding, slot)] = set = new RowSet();
            return set;
        }

        private static double[] ReadBase(Material material, string property, AppearanceChannel channel)
        {
            if (string.IsNullOrEmpty(property) || !material.HasProperty(property)) return new double[channel.Components];
            switch (channel.Kind)
            {
                case AppearanceTrackKinds.Color:
                {
                    var c = material.GetColor(property);
                    return new double[] { c.r, c.g, c.b, c.a };
                }
                case AppearanceTrackKinds.Vector:
                {
                    var v = material.GetVector(property);
                    return new double[] { v.x, v.y, v.z, v.w };
                }
                default:
                    return new double[] { material.GetFloat(property) };
            }
        }

        private static string Describe(AppearanceChannel channel) =>
            channel.Kind + " mesh " + channel.MeshBinding + " slot " + channel.MaterialSlot +
            (channel.Property == null ? string.Empty : " " + channel.Property) + (channel.Semantic == null ? string.Empty : " [" + channel.Semantic + "]");

        private static void CreateMaterials(KakudollGpuBuild build, Shader shader, VlatDocument document,
            KakudollGpuPlacement placement, Dictionary<(int, int), RowSet> rows, KakudollGpuCompileOptions options,
            Dictionary<(Renderer, int), Target> targets)
        {
            // 最終のslot → そこに置かれた元のslot（meshBinding, slot）。元のMeshに焼くときは同じ番号の1つ。
            var sources = new Dictionary<(Renderer, int), List<(int, int)>>();
            foreach (var pair in placement.Slots)
                foreach (var place in pair.Value)
                {
                    if (!sources.TryGetValue(place, out var list)) sources[place] = list = new List<(int, int)>();
                    list.Add(pair.Key);
                }
            var renderers = new List<Renderer>();
            if (build.GeometryRenderer != null) renderers.Add(build.GeometryRenderer);
            foreach (var key in rows.Keys)
                if (placement.Slots.TryGetValue(key, out var places))
                    foreach (var place in places)
                        if (!renderers.Contains(place.renderer)) renderers.Add(place.renderer);
            var group = document.KeyformGroups.Count != 0 ? document.KeyformGroups[0] : null;
            var grid = group != null ? ViewKeyGrids.For(group) : null;
            var objectMatrix = options.HeadSource == KakudollHeadSource.ObjectMatrix;
            var viewRotation = Vector4.zero;
            var viewOrigin = Vector4.zero;
            var frame = document.Metadata.TargetAvatar.ViewFrame;
            if (frame != null)
            {
                var q = frame.Rotation;
                var o = frame.Origin;
                viewRotation = new Vector4((float)q[0], (float)q[1], (float)q[2], (float)q[3]);
                // 静的経路の Object 行列にはスケールがない。頭部局所の距離をそのままワールド距離として使わない。
                if (!objectMatrix) viewOrigin = new Vector4((float)o[0], (float)o[1], (float)o[2], 0);
                else if (o[0] != 0 || o[1] != 0 || o[2] != 0)
                    build.Report.unsupported.Add("静的経路では頭部のスケールを取得できないため、viewFrame の回転だけを適用し、原点は頭部Boneの位置を使います。");
            }
            if (objectMatrix)
                renderers.RemoveAll(r =>
                {
                    if (r is SkinnedMeshRenderer skinnedRenderer && skinnedRenderer.sharedMesh != null && skinnedRenderer.bones.Length != 0) return false;
                    build.Report.unsupported.Add(r.name + ": 静的経路（rootBoneを頭部にする）はBoneを持つSkinnedMeshRendererだけに使えます。" +
                        "このRendererの外観は元のままです（MeshRendererはObject行列が頭部の枠にならない）。");
                    return true;
                });
            foreach (var renderer in renderers)
            {
                var originals = renderer.sharedMaterials;
                var copies = new Material[originals.Length];
                for (var s = 0; s < originals.Length; s++)
                {
                    var original = originals[s];
                    if (!sources.TryGetValue((renderer, s), out var from))
                    {
                        // 他のMeshから結合されたslot（この文書の頂点を含まない）は元のMaterialのまま。
                        copies[s] = original;
                        continue;
                    }
                    RowSet set = null;
                    var chosen = from[0];
                    foreach (var key in from)
                    {
                        if (!rows.TryGetValue(key, out var candidate)) continue;
                        if (set == null) { set = candidate; chosen = key; }
                        else if (!ReferenceEquals(set, candidate))
                            build.Report.unsupported.Add(renderer.name + " slot " + s + ": 外観の違う元のslot（mesh " + chosen.Item1 + " slot " + chosen.Item2 +
                                " と mesh " + key.Item1 + " slot " + key.Item2 + "）がビルドの最適化で1つのslotにまとめられました。前者の外観だけを適用します。");
                    }
                    targets.TryGetValue((renderer, s), out var target);
                    var lil = target != null && target.Family == KakudollShaderFamily.LilToon;
                    Material material;
                    if (lil)
                    {
                        // lilToonのプロパティ・キーワード・Render Queueをすべて保ち、Shaderだけを拡張版にする。
                        material = new Material(original) { name = original.name + " (Kakudoll GPU lilToon)", hideFlags = HideFlags.DontSave };
                        var queue = original.renderQueue;
                        material.shader = target.LilToonVariant;
                        material.renderQueue = queue;
                    }
                    else
                    {
                        material = new Material(shader) { name = (original != null ? original.name : "Slot " + s) + " (Kakudoll GPU)", hideFlags = HideFlags.DontSave };
                        CopyCommon(original, material);
                    }
                    build.Report.materials.Add(material.name + " ← " + (original != null && original.shader != null ? original.shader.name : "(なし)") +
                        " → " + material.shader.name);
                    var geometry = renderer == build.GeometryRenderer && build.DeltaTexture != null;
                    material.SetFloat("_KdGeometry", geometry ? 1 : 0);
                    if (material.HasProperty("_KdGeometryLinear"))
                        material.SetFloat("_KdGeometryLinear", geometry && grid.Linear ? 1 : 0);
                    else if (geometry && grid.Linear)
                        build.Report.unsupported.Add(material.name + ": 形状の直線補間には新しい拡張Shaderが必要です。" +
                            "Kakudoll > lilToon > 拡張Shaderを準備する を実行してから焼き直してください。");
                    // 頭部の行列の取り方。静的経路では実行時に _KdEnabled を書くC#がないので、1を焼く。
                    material.SetFloat("_KdHeadSource", objectMatrix ? 1 : 0);
                    material.SetFloat("_KdEnabled", 1);
                    foreach (var keyword in new[] { "KD_INDEX_UV4", "KD_INDEX_UV5", "KD_INDEX_UV6", "KD_INDEX_UV7", "KD_INDEX_VERTEXID" })
                        material.DisableKeyword(keyword);
                    var indexKeyword = geometry && build.Report.indexChannel == "vertex-id" ? "KD_INDEX_VERTEXID" :
                        geometry ? "KD_INDEX_" + build.Report.indexChannel.ToUpperInvariant() : "KD_INDEX_UV4";
                    if (!lil) material.EnableKeyword(indexKeyword);
                    // lilToonの拡張版はキーワードの代わりに番号の場所を数値で受け取る（0〜3: UV4〜UV7、4: 頂点ID）。
                    material.SetFloat("_KdIndexSource", indexKeyword == "KD_INDEX_VERTEXID" ? 4 : indexKeyword[indexKeyword.Length - 1] - '4');
                    material.SetVector("_KdViewRotation", viewRotation);
                    material.SetVector("_KdViewOrigin", viewOrigin);
                    if (geometry)
                    {
                        var bind = build.HeadBindpose;
                        material.SetVector("_KdHeadBind0", new Vector4(bind.m00, bind.m01, bind.m02, 0));
                        material.SetVector("_KdHeadBind1", new Vector4(bind.m10, bind.m11, bind.m12, 0));
                        material.SetVector("_KdHeadBind2", new Vector4(bind.m20, bind.m21, bind.m22, 0));
                        material.SetTexture("_KdDelta", build.DeltaTexture);
                        if (build.NormalDeltaTexture != null) material.SetTexture("_KdNormalDelta", build.NormalDeltaTexture);
                        var keys = new float[16];
                        for (var k = 0; k < 16; k++) keys[k] = k < grid.YawCount ? (float)grid.YawKey(k) : 1e9f;
                        material.SetVector("_KdKeys0", new Vector4(keys[0], keys[1], keys[2], keys[3]));
                        material.SetVector("_KdKeys1", new Vector4(keys[4], keys[5], keys[6], keys[7]));
                        material.SetVector("_KdKeys2", new Vector4(keys[8], keys[9], keys[10], keys[11]));
                        material.SetVector("_KdKeys3", new Vector4(keys[12], keys[13], keys[14], keys[15]));
                        material.SetVector("_KdSupport", new Vector4((float)group.SupportStart, (float)group.SupportEnd, grid.YawCount, build.Report.affectedVertices));
                        var levels = new float[4];
                        for (var j = 0; j < 4; j++) levels[j] = grid.UsesPitch && j < grid.PitchCount ? (float)grid.PitchKey(j) : 1e9f;
                        material.SetVector("_KdPitch", new Vector4(grid.UsesPitch ? (float)grid.PitchStart : 0, grid.UsesPitch ? (float)grid.PitchEnd : 0,
                            grid.UsesPitch ? grid.PitchCount : 0, build.NormalDeltaTexture != null ? 1 : 0));
                        material.SetVector("_KdPitchKeys", new Vector4(levels[0], levels[1], levels[2], levels[3]));
                        material.SetVector("_KdLayout", new Vector4(build.Report.deltaTextureWidth, grid.YawCount + 2, build.Report.deltaTextureWidth, build.Report.deltaTextureHeight));
                    }
                    if (build.Lut != null) material.SetTexture("_KdLut", build.Lut);
                    material.SetVector("_KdLutSize", new Vector4(Math.Max(1, build.Report.lutSamples), Math.Max(1, build.Report.lutHeight),
                        build.Report.lutHeaderLines, build.Report.lutRows));
                    set ??= new RowSet();
                    var rowVectors = new Dictionary<string, Vector4>
                    {
                        { "_KdRowsA", -Vector4.one }, { "_KdRowsB", -Vector4.one }, { "_KdRowsC", -Vector4.one }, { "_KdRowsD", -Vector4.one },
                    };
                    SetRow(rowVectors, VisibilityRow, set.Visibility);
                    SetRow(rowVectors, OpacityRow, set.Opacity);
                    SetRow(rowVectors, OutlineVisibleRow, set.OutlineVisible);
                    foreach (var hookRow in HookRows) SetRow(rowVectors, hookRow.Value, set.Row(hookRow.Key));
                    foreach (var rowVector in rowVectors) material.SetVector(rowVector.Key, rowVector.Value);
                    material.SetVector("_KdTexBlend", new Vector4(Flag(set, Hook.MainTexture), Flag(set, Hook.ShadowTexture), Flag(set, Hook.EmissionTexture), 0));
                    AssignTextureSlots(material, set, Hook.MainTexture, "_KdMainTex");
                    AssignTextureSlots(material, set, Hook.ShadowTexture, "_KdShadeTex");
                    AssignTextureSlots(material, set, Hook.EmissionTexture, "_KdEmissionTex");
                    if (lil) ConfigureLilToonOpacity(build, original, set);
                    else ConfigureBlend(build, original, material, set, options);
                    copies[s] = material;
                    build.Created.Add(material);
                    build.Report.materialsCreated++;
                }
                build.Materials[renderer] = copies;
            }
        }

        // "_KdRowsB.y" の成分に行の番号を入れる。
        private static void SetRow(Dictionary<string, Vector4> vectors, string uniform, int row)
        {
            var name = uniform.Substring(0, uniform.Length - 2);
            var component = "xyzw".IndexOf(uniform[uniform.Length - 1]);
            var v = vectors[name];
            v[component] = row;
            vectors[name] = v;
        }

        private static float Flag(RowSet set, Hook hook) => set.Crossfade.TryGetValue(hook, out var crossfade) && crossfade ? 1 : 0;

        private static void AssignTextureSlots(Material material, RowSet set, Hook hook, string prefix)
        {
            if (!set.TextureSlots.TryGetValue(hook, out var slots)) return;
            for (var i = 1; i <= 3; i++)
                if (slots[i] != null && material.HasProperty(prefix + i)) material.SetTexture(prefix + i, slots[i]);
        }

        private static void ConfigureLilToonOpacity(KakudollGpuBuild build, Material original, RowSet set)
        {
            if (!set.HasOpacity || original == null) return;
            if (original.renderQueue < (int)RenderQueue.Transparent)
                build.Report.unsupported.Add(original.name + ": 不透明のlilToon Materialでは不透明度トラックの見た目が変わりません（lilToonの透明系のShaderで使ってください）。");
        }

        private static void ConfigureBlend(KakudollGpuBuild build, Material original, Material material, RowSet set, KakudollGpuCompileOptions options)
        {
            var transparent = original != null && original.renderQueue >= (int)RenderQueue.Transparent;
            if (transparent)
            {
                material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                material.SetFloat("_ZWrite", 0);
                material.renderQueue = original.renderQueue;
                material.SetOverrideTag("RenderType", "Transparent");
                return;
            }
            if (set.HasOpacity)
            {
                if (options.DitherOpaqueOpacity)
                {
                    material.SetFloat("_KdOpacityMode", 1);
                    build.Report.warnings.Add(material.name + ": 不透明Materialの不透明度をディザ（4x4）で表します（近似。半透明の重なり順は変わりません）。");
                }
                else build.Report.unsupported.Add(material.name + ": 不透明Materialでは不透明度トラックが効きません。");
            }
            if (original != null) material.renderQueue = original.renderQueue;
        }

        private static void CopyCommon(Material original, Material material)
        {
            if (original == null) return;
            if (original.HasProperty("_MainTex")) material.SetTexture("_MainTex", original.GetTexture("_MainTex"));
            foreach (var name in CopiedColors)
                if (original.HasProperty(name) && IsType(original, name, ShaderPropertyType.Color)) material.SetColor(name, original.GetColor(name));
            foreach (var name in CopiedFloats)
                if (original.HasProperty(name) && !IsType(original, name, ShaderPropertyType.Color)) material.SetFloat(name, original.GetFloat(name));
            if (original.shader == null || original.shader.name != ShaderName) return;
            foreach (var name in CopiedToonV04) if (original.HasProperty(name)) material.SetFloat(name, original.GetFloat(name));
            foreach (var name in new[] { "_ShadeTex", "_EmissionMap" }) if (original.HasProperty(name)) material.SetTexture(name, original.GetTexture(name));
            if (original.HasProperty("_KdLightDirection")) material.SetVector("_KdLightDirection", original.GetVector("_KdLightDirection"));
        }

        private static bool IsType(Material material, string name, ShaderPropertyType type)
        {
            var index = material.shader.FindPropertyIndex(name);
            return index >= 0 && material.shader.GetPropertyType(index) == type;
        }

        /// <summary>頂点iがsource頂点order[i]になる Mesh（属性・weight・BlendShapeも同じ順）。</summary>
        internal static Mesh Permute(Mesh src, int[] order)
        {
            var n = order.Length;
            var inv = new int[n];
            for (var i = 0; i < n; i++) inv[order[i]] = i;
            var m = new Mesh { name = src.name + " (Kakudoll GPU reordered)", indexFormat = src.indexFormat };
            T[] P<T>(T[] a) { if (a == null || a.Length != n) return a; var b = new T[n]; for (var i = 0; i < n; i++) b[i] = a[order[i]]; return b; }
            m.vertices = P(src.vertices);
            m.normals = P(src.normals);
            m.tangents = P(src.tangents);
            // UV0〜UV7を次元（2〜4）を保って写す（以前はUV0だけで、UV1〜UV3を使うShader・ツールの値が消えていた。MT4-a）。
            for (var c = 0; c < 8; c++)
            {
                var attribute = (VertexAttribute)((int)VertexAttribute.TexCoord0 + c);
                if (!src.HasVertexAttribute(attribute)) continue;
                switch (src.GetVertexAttributeDimension(attribute))
                {
                    case 2: { var list = new List<Vector2>(); src.GetUVs(c, list); m.SetUVs(c, P(list.ToArray())); break; }
                    case 3: { var list = new List<Vector3>(); src.GetUVs(c, list); m.SetUVs(c, P(list.ToArray())); break; }
                    default: { var list = new List<Vector4>(); src.GetUVs(c, list); m.SetUVs(c, P(list.ToArray())); break; }
                }
            }
            m.colors = P(src.colors);
            m.boneWeights = P(src.boneWeights);
            m.bindposes = src.bindposes;
            m.subMeshCount = src.subMeshCount;
            for (var s = 0; s < src.subMeshCount; s++)
            {
                var idx = src.GetIndices(s);
                for (var i = 0; i < idx.Length; i++) idx[i] = inv[idx[i]];
                m.SetIndices(idx, src.GetTopology(s), s);
            }
            var dp = new Vector3[n]; var dn = new Vector3[n]; var dt = new Vector3[n];
            for (var shape = 0; shape < src.blendShapeCount; shape++)
                for (var f = 0; f < src.GetBlendShapeFrameCount(shape); f++)
                {
                    src.GetBlendShapeFrameVertices(shape, f, dp, dn, dt);
                    m.AddBlendShapeFrame(src.GetBlendShapeName(shape), src.GetBlendShapeFrameWeight(shape, f), P(dp), P(dn), P(dt));
                }
            m.bounds = src.bounds;
            return m;
        }
    }
}
