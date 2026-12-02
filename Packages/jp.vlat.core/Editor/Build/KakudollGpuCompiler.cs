using System;
using System.Collections.Generic;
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

        /// <summary>頭部剛体の頂点の差分の運び方。一般Unityの既定は行列（頭部のworld行列を毎フレーム受ける）。</summary>
        internal KakudollGeometryMethod GeometryMethod = KakudollGeometryMethod.Matrix;

        /// <summary>頭部剛体でない頂点（髪・首の境界など）の扱い。既定は局所枠（S2）。Excludeは以前の規則（K-042、対象外にして数を報告）。</summary>
        internal KakudollNonRigidPolicy NonRigid = KakudollNonRigidPolicy.LocalFrame;

        /// <summary>
        /// 頭部に対して動く（PhysBone・Constraint・Animatorが動かす）Boneか。nullなら頭部の子孫はすべて静的とみなす。
        /// 静的なBoneだけにweightを持つ頂点は頭部剛体として扱う（行列で厳密）。NDMFのVRChat環境では部品から判定する実装を差す予定。
        /// </summary>
        internal Func<Transform, bool> IsDynamicBone;

        /// <summary>診断用（試験の負対照）: 表情が法線・接線を変える頂点も局所枠にする。製品では使わない。</summary>
        internal bool ForceLocalFrameForExpressionVertices;
    }

    /// <summary>頭部剛体でない頂点の扱い。</summary>
    internal enum KakudollNonRigidPolicy
    {
        /// <summary>対象外にして数を報告する（K-042、2026-12-01 までの規則）。</summary>
        Exclude = 0,

        /// <summary>skinning後の法線・接線の枠（S2）で運ぶ。静止姿勢で厳密、Boneの相対回転で2次の誤差。表情が枠を変える頂点は頭部の枠で近似か対象外。</summary>
        LocalFrame = 1,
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
        public int matrixVertices;
        public int normalLengthVertices;
        public int localFrameVertices;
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
        public long lutBytes;
        public int materialsCreated;
        public List<string> materials = new List<string>();
        public List<string> channels = new List<string>();
        public List<string> unsupported = new List<string>();
        public List<string> warnings = new List<string>();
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
        // 頭部Boneのbindpose（形状のRendererのMeshのbindposes[頭部]）。MaterialにShaderの _KdHeadBind として焼く。
        internal Matrix4x4 HeadBindpose = Matrix4x4.identity;
        // 影響頂点の差分の最大の長さ（bind-mesh-localの単位、全キー）。Boundsを広げる量に使う。
        internal double MaxDeltaLength;
        // LUTの各行のCPU参照（任意のYaw・Pitchで評価できる）と、最近傍で読む行（可視性・切り替え）かどうか。試験とビルド報告が使う。
        internal readonly List<Func<double, double, double[], bool>> RowReferences2D = new List<Func<double, double, double[], bool>>();
        // 従来のYawだけの参照（Pitchは0）。
        internal readonly List<Func<double, double[], bool>> RowReferences = new List<Func<double, double[], bool>>();
        internal readonly List<bool> RowIsVisibility = new List<bool>();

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
            IReadOnlyList<byte[]> buffers, KakudollGpuCompileOptions options = null, IReadOnlyList<Texture> textures = null)
        {
            options ??= new KakudollGpuCompileOptions();
            if (avatarRoot == null || head == null) throw new ArgumentException("アバターのルートと頭部が必要です。");
            var shader = Shader.Find(ShaderName);
            if (shader == null) throw new InvalidOperationException(ShaderName + " が見つかりません。");
            var report = UniVrmAdapter.Resolve(avatarRoot, document);
            var build = new KakudollGpuBuild();
            try
            {
                var targets = ResolveTargets(build, document, report, options);
                if (document.KeyformGroups.Count != 0) CompileGeometry(build, document, buffers, report, head, options);
                var rows = document.AppearanceTracks.Count != 0
                    ? CompileAppearance(build, document, report, options, targets, textures) : new Dictionary<(int, int), RowSet>();
                CreateMaterials(build, shader, document, report, rows, options, targets);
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
            build.OriginalMaterials.Clear();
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

        private static Dictionary<(int, int), Target> ResolveTargets(KakudollGpuBuild build, VlatDocument document,
            MeshBindingResolutionReport bindings, KakudollGpuCompileOptions options)
        {
            var targets = new Dictionary<(int, int), Target>();
            for (var b = 0; b < document.Metadata.TargetAvatar.MeshBindings.Count; b++)
            {
                var resolved = bindings[b];
                if (!resolved.IsSuccess) continue;
                var materials = resolved.Renderer.sharedMaterials;
                for (var s = 0; s < materials.Length; s++)
                {
                    var target = new Target { Family = KakudollShaderFamily.KakudollToon, Hooks = ToonHooks };
                    var original = materials[s];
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
                    targets[(b, s)] = target;
                }
            }
            return targets;
        }

        private static void CompileGeometry(KakudollGpuBuild build, VlatDocument document, IReadOnlyList<byte[]> buffers,
            MeshBindingResolutionReport bindings, Transform head, KakudollGpuCompileOptions options)
        {
            var group = document.KeyformGroups[0];
            var resolved = bindings[group.MeshBinding];
            if (!resolved.IsSuccess || !(resolved.Renderer is SkinnedMeshRenderer skinned))
            {
                build.Report.unsupported.Add("形状: 対象のSkinnedMeshRendererを解決できません（" + resolved.Message + "）。");
                return;
            }
            var source = resolved.Mesh;
            var headIndex = Array.IndexOf(skinned.bones, head);
            if (headIndex < 0)
            {
                build.Report.unsupported.Add("形状: 頭部BoneがこのRendererのbonesにありません。");
                return;
            }
            var matrix = options.GeometryMethod == KakudollGeometryMethod.Matrix;
            build.Report.geometryMethod = matrix ? "matrix" : "normal-length";
            build.HeadBindpose = HeadBindpose(skinned, head);
            CheckScale(build, skinned, head, matrix);
            var n = source.vertexCount;
            var evaluator = new KeyformReferenceEvaluator(document, buffers);
            var grid = ViewKeyGrids.For(group);
            var keys = group.Keys.Count;
            var hasNormals = evaluator.HasNormals;
            var deltas = new Float3[keys][];
            var normalDeltas = new Float3[keys][];
            for (var k = 0; k < keys; k++)
            {
                // 格子の点ではそのキーの重みだけが1なので、評価値がキーの差分そのもの。
                var yaw = group.Keys[k].Yaw;
                var pitch = group.Keys[k].Pitch ?? 0;
                deltas[k] = new Float3[n];
                evaluator.Evaluate(yaw, pitch, deltas[k]);
                normalDeltas[k] = new Float3[n];
                if (hasNormals) evaluator.EvaluateNormals(yaw, pitch, normalDeltas[k]);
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
            var compact = new List<int>();
            var methods = new List<byte>();      // 頂点ごとの方式（delta textureのA）: 0 行列、1 S1・法線長、2 S1・接線長、3 局所枠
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
                    // 3: 表情が法線・接線を変えない非剛体の頂点（髪・衣服・首の境界の大半）。局所枠（S2）。
                    method = 3;
                    build.Report.localFrameVertices++;
                }
                else if (OnlyOn(weights, i, subtreeBone))
                {
                    // 4: 頭部の部分木のBoneだけ（表情が枠を変える、接線がないなど）。頭部の枠で近似（静止時は厳密、揺れで1次の誤差）。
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
                var channel = -1;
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
                // 方式0（行列）: 差分そのもの。1・2（S1）: 差分 / bind時の法線長か接線長。3（局所枠）: bind時の枠 [t n b] での係数（βは√‖b‖を掛ける）。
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
            build.DeltaTexture = DeltaTexture("Kakudoll Delta", width, height, data);
            build.Created.Add(build.DeltaTexture);
            if (normalData != null)
            {
                build.NormalDeltaTexture = DeltaTexture("Kakudoll Normal Delta", width, height, normalData);
                build.Created.Add(build.NormalDeltaTexture);
            }
            build.Report.deltaTextureWidth = width;
            build.Report.deltaTextureHeight = height;
            build.Report.deltaTextureBytes = (long)width * height * 8 * (normalData != null ? 2 : 1);
            if (build.Report.localFrameVertices > 0)
                build.Report.warnings.Add(build.Report.localFrameVertices + " 頂点は頭部剛体でないため、skinning後の法線・接線の枠（S2）で差分を運びます。静止姿勢で厳密、Boneが頭部に対して回ると近似（30°・2 Boneで差分の約3.5%）になります。");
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

        private static Texture2D DeltaTexture(string name, int width, int height, ushort[] data)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGBAHalf, false, true)
            {
                name = name, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, anisoLevel = 0, hideFlags = HideFlags.DontSave,
            };
            texture.SetPixelData(data, 0);
            texture.Apply(false, false);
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

        // delta textureに焼く値。方式0: そのまま。1: / ‖n_bind‖。2: / ‖t_bind‖。3: 枠 [t n b]（b = n × t）での係数 (α, γ, β√‖b‖)。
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
                    var root = Math.Sqrt(Math.Sqrt(bx * bx + by * by + bz * bz));
                    return new Float3(alpha, gamma, beta * root);
                }
                default:
                    return d;
            }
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

        private static Dictionary<(int, int), RowSet> CompileAppearance(KakudollGpuBuild build, VlatDocument document,
            MeshBindingResolutionReport bindings, KakudollGpuCompileOptions options, Dictionary<(int, int), Target> targets,
            IReadOnlyList<Texture> textures)
        {
            var evaluator = new AppearanceEvaluator(document.AppearanceTracks);
            var channels = evaluator.Channels;
            var rows = new Dictionary<(int, int), RowSet>();
            var rowValues = new List<Func<double, double, double[], bool>>();
            var nearestRows = new HashSet<int>();
            var samples = options.LutSamples;
            var pitchSamples = evaluator.UsesPitch ? Math.Max(2, options.PitchSamples) : 1;
            // 可視性はRenderer全体とslotのANDを、slotごとの1行に焼く。
            var visibilityBySlot = new Dictionary<(int, int), List<int>>();
            var wholeByRenderer = new Dictionary<int, List<int>>();
            var values = new double[8];
            var contributions = new double[8];
            for (var c = 0; c < channels.Count; c++)
            {
                var channel = channels[c];
                var resolved = bindings[channel.MeshBinding];
                if (!resolved.IsSuccess)
                {
                    build.Report.unsupported.Add(Describe(channel) + ": Rendererを解決できません。");
                    continue;
                }
                var materials = resolved.Renderer.sharedMaterials;
                if (channel.Kind == AppearanceTrackKinds.Visibility && channel.Semantic == null)
                {
                    if (channel.MaterialSlot < 0)
                    {
                        if (!wholeByRenderer.TryGetValue(channel.MeshBinding, out var list)) wholeByRenderer[channel.MeshBinding] = list = new List<int>();
                        list.Add(c);
                        for (var s = 0; s < materials.Length; s++) Slot(rows, channel.MeshBinding, s);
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
                if (channel.MaterialSlot < 0 || channel.MaterialSlot >= materials.Length || materials[channel.MaterialSlot] == null)
                {
                    build.Report.unsupported.Add(Describe(channel) + ": Material slotがありません。");
                    continue;
                }
                var set = Slot(rows, channel.MeshBinding, channel.MaterialSlot);
                var material = materials[channel.MaterialSlot];
                var target = targets.TryGetValue((channel.MeshBinding, channel.MaterialSlot), out var t) ? t
                    : new Target { Family = KakudollShaderFamily.KakudollToon, Hooks = ToonHooks };
                var ci = c;
                if (channel.Kind == AppearanceTrackKinds.Opacity)
                {
                    set.Opacity = rowValues.Count;
                    set.HasOpacity = true;
                    var factor = new double[1];
                    rowValues.Add((yaw, pitch, dest) => { evaluator.Evaluate(yaw, pitch); evaluator.Resolve(ci, null, factor); dest[0] = dest[1] = dest[2] = dest[3] = factor[0]; return true; });
                    build.Report.channels.Add(Describe(channel) + " → LUT行 " + set.Opacity);
                    continue;
                }
                if (channel.Kind == AppearanceTrackKinds.Visibility)
                {
                    // semantic outline: 輪郭線だけの表示（最近傍）。
                    set.OutlineVisible = rowValues.Count;
                    nearestRows.Add(set.OutlineVisible);
                    var flag = new double[1];
                    rowValues.Add((yaw, pitch, dest) => { evaluator.Evaluate(yaw, pitch); evaluator.Resolve(ci, null, flag); dest[0] = dest[1] = dest[2] = dest[3] = flag[0]; return true; });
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
                var row = rowValues.Count;
                if (channel.Kind == AppearanceTrackKinds.Texture)
                {
                    var slots = TextureSlots(document, evaluator, ci, textures, out var map, out var problem);
                    if (problem != null) { build.Report.unsupported.Add(Describe(channel) + ": " + problem); continue; }
                    var crossfade = channel.Blend == AppearanceBlendModes.Crossfade;
                    if (crossfade && evaluator.UsesPitch)
                        build.Report.warnings.Add(Describe(channel) + ": Pitchを使う文書のcrossfadeは、標本の間で重みを線形に補間します。");
                    set.Rows[hook] = row;
                    set.Crossfade[hook] = crossfade;
                    set.TextureSlots[hook] = slots;
                    if (!crossfade) nearestRows.Add(row);
                    var selected = new double[1];
                    rowValues.Add((yaw, pitch, dest) =>
                    {
                        evaluator.Evaluate(yaw, pitch);
                        dest[0] = dest[1] = dest[2] = dest[3] = 0;
                        if (!crossfade)
                        {
                            evaluator.Resolve(ci, null, selected);
                            dest[SlotOf(map, selected[0])] = 1;
                            return true;
                        }
                        var count = evaluator.ResolveContributions(ci, values, contributions);
                        for (var i = 0; i < count; i++) dest[SlotOf(map, values[i])] += contributions[i];
                        return true;
                    });
                    build.Report.channels.Add(Describe(channel) + " → LUT行 " + row + "（" + (crossfade ? "crossfade" : "switch") + "、差し替え " + map.Count + " 枚）");
                    continue;
                }
                var baseValue = ReadBase(material, baseProperty, channel);
                var own = new double[channel.Components];
                // 色はMaterial・MaterialPropertyBlockと同じく、Linearの色空間ではRGBをlinearへ変換して焼く（alphaは変換しない）。
                var linearColor = channel.Kind == AppearanceTrackKinds.Color && QualitySettings.activeColorSpace == ColorSpace.Linear;
                rowValues.Add((yaw, pitch, dest) =>
                {
                    evaluator.Evaluate(yaw, pitch);
                    evaluator.Resolve(ci, baseValue, own);
                    // floatは4成分すべてに同じ値（Shaderは.xを読む）。
                    for (var i = 0; i < 4; i++) dest[i] = own.Length == 1 ? own[0] : own[i];
                    if (linearColor) for (var i = 0; i < 3; i++) dest[i] = GammaToLinear(dest[i]);
                    return true;
                });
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
                pair.Value.Visibility = rowValues.Count;
                nearestRows.Add(pair.Value.Visibility);
                var list = parts.ToArray();
                var flag = new double[1];
                rowValues.Add((yaw, pitch, dest) =>
                {
                    evaluator.Evaluate(yaw, pitch);
                    var visible = 1d;
                    foreach (var c in list) { evaluator.Resolve(c, null, flag); if (flag[0] < 0.5) visible = 0; }
                    dest[0] = dest[1] = dest[2] = dest[3] = visible;
                    return true;
                });
                build.Report.channels.Add("visibility mesh " + binding + " slot " + slot + " → LUT行 " + pair.Value.Visibility);
            }
            if (rowValues.Count == 0) return rows;
            build.RowReferences2D.AddRange(rowValues);
            foreach (var reference in rowValues)
            {
                var r2 = reference;
                build.RowReferences.Add((yaw, dest) => r2(yaw, 0, dest));
            }
            for (var r = 0; r < rowValues.Count; r++) build.RowIsVisibility.Add(nearestRows.Contains(r));
            var height = rowValues.Count * pitchSamples;
            var lut = new Texture2D(samples, height, TextureFormat.RGBAHalf, false, true)
            {
                name = "Kakudoll Appearance LUT", filterMode = FilterMode.Bilinear, wrapModeU = TextureWrapMode.Repeat,
                wrapModeV = TextureWrapMode.Clamp, anisoLevel = 0, hideFlags = HideFlags.DontSave,
            };
            var pixels = new ushort[samples * height * 4];
            var value = new double[4];
            for (var r = 0; r < rowValues.Count; r++)
                for (var j = 0; j < pitchSamples; j++)
                {
                    var pitch = LutPitch(j, pitchSamples);
                    for (var i = 0; i < samples; i++)
                    {
                        rowValues[r](LutYaw(i, samples), pitch, value);
                        var texel = ((r * pitchSamples + j) * samples + i) * 4;
                        for (var c = 0; c < 4; c++) pixels[texel + c] = Mathf.FloatToHalf((float)value[c]);
                    }
                }
            lut.SetPixelData(pixels, 0);
            lut.Apply(false, false);
            build.Created.Add(lut);
            build.Lut = lut;
            build.Report.lutSamples = samples;
            build.Report.lutPitchSamples = pitchSamples;
            build.Report.lutRows = rowValues.Count;
            build.Report.lutBytes = (long)samples * height * 8;
            return rows;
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
            MeshBindingResolutionReport bindings, Dictionary<(int, int), RowSet> rows, KakudollGpuCompileOptions options,
            Dictionary<(int, int), Target> targets)
        {
            var renderers = new Dictionary<Renderer, int>();
            if (build.GeometryRenderer != null) renderers[build.GeometryRenderer] = document.KeyformGroups[0].MeshBinding;
            foreach (var key in rows.Keys)
            {
                var resolved = bindings[key.Item1];
                if (resolved.IsSuccess) renderers[resolved.Renderer] = key.Item1;
            }
            var group = document.KeyformGroups.Count != 0 ? document.KeyformGroups[0] : null;
            var grid = group != null ? ViewKeyGrids.For(group) : null;
            foreach (var pair in renderers)
            {
                var renderer = pair.Key;
                var originals = renderer.sharedMaterials;
                var copies = new Material[originals.Length];
                for (var s = 0; s < originals.Length; s++)
                {
                    var original = originals[s];
                    rows.TryGetValue((pair.Value, s), out var set);
                    targets.TryGetValue((pair.Value, s), out var target);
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
                    foreach (var keyword in new[] { "KD_INDEX_UV4", "KD_INDEX_UV5", "KD_INDEX_UV6", "KD_INDEX_UV7", "KD_INDEX_VERTEXID" })
                        material.DisableKeyword(keyword);
                    var indexKeyword = geometry && build.Report.indexChannel == "vertex-id" ? "KD_INDEX_VERTEXID" :
                        geometry ? "KD_INDEX_" + build.Report.indexChannel.ToUpperInvariant() : "KD_INDEX_UV4";
                    if (!lil) material.EnableKeyword(indexKeyword);
                    // lilToonの拡張版はキーワードの代わりに番号の場所を数値で受け取る（0〜3: UV4〜UV7、4: 頂点ID）。
                    material.SetFloat("_KdIndexSource", indexKeyword == "KD_INDEX_VERTEXID" ? 4 : indexKeyword[indexKeyword.Length - 1] - '4');
                    // 視点の枠（当面は頭部Boneの軸と原点。0は単位）。頭部の行列そのものは実行時にMaterialPropertyBlockで受ける。
                    material.SetVector("_KdViewRotation", Vector4.zero);
                    material.SetVector("_KdViewOrigin", Vector4.zero);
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
                    material.SetVector("_KdLutSize", new Vector4(Math.Max(1, build.Report.lutSamples), Math.Max(1, build.Report.lutRows),
                        Math.Max(1, build.Report.lutPitchSamples), 0));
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
            m.uv = P(src.uv);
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
