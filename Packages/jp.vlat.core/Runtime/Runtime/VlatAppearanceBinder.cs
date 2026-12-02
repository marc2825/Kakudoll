using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using VLat.Core.Evaluation;
using VLat.Core.Model;

namespace VLat.Runtime
{
    /// <summary>外観トラック1適用先の、このRenderer・Materialでの再現度です。</summary>
    public enum AppearanceSupportLevel
    {
        /// <summary>CPU参照評価と同じ値を書き込みます。</summary>
        Exact,

        /// <summary>値は書き込みますが、見た目は近似です（Cutoutの閾値、crossfadeの切り替えなど）。</summary>
        Approximate,

        /// <summary>値は書き込みますが、このMaterialでは見た目が変わりません（不透明Materialの不透明度など）。</summary>
        Different,

        /// <summary>適用できません（プロパティがない、Rendererが見つからない、Shaderが意味に未対応など）。</summary>
        Unsupported,
    }

    /// <summary>適用先ごとの再現度と理由です。</summary>
    public sealed class AppearanceChannelSupport
    {
        internal AppearanceChannelSupport(int channel, AppearanceSupportLevel level, string message)
        {
            Channel = channel;
            Level = level;
            Message = message ?? string.Empty;
        }

        /// <summary><see cref="AppearanceEvaluator.Channels"/>のインデックス。</summary>
        public int Channel { get; }

        /// <summary>再現度。</summary>
        public AppearanceSupportLevel Level { get; }

        /// <summary>利用者向けの理由。</summary>
        public string Message { get; }
    }

    /// <summary>
    /// 外観トラック（v0.3・v0.4）をCPUでRendererへ適用します。元のMaterial・Meshは変更しません。
    /// visibility（Renderer全体はenabled、slotは描画しないMaterialへの差し替え、輪郭線だけは輪郭線の幅に0か1を掛ける）、
    /// opacity（主色のalphaへ掛ける）、Color・Float・Vector・TextureはslotごとのMaterialPropertyBlock、
    /// renderQueueはRender Queueだけを変えたMaterialの複製への差し替えで書き込みます。意味（semantic）はShaderプロファイルで
    /// プロパティへ対応づけます（<see cref="KakudollShaderProfiles"/>）。
    /// </summary>
    /// <remarks>
    /// 初期化・適用・復元はメインスレッドから呼びます。初期化後の<see cref="Apply(double, double)"/>は、renderQueueの複製を初めて使うときを除き
    /// 管理ヒープを割り当てません。1回の適用は呼んだ時点の1視点の値を書きます。複数Cameraで別々の値にするには、
    /// 各Cameraの描画直前に呼びます（<see cref="KakudollViewDependentPlayer"/>のper-camera mode）。
    /// v0.1文書の<see cref="MaterialOverrideBinder"/>と違い、不透明Materialを透明へ自動変換しません（中立で見た目が変わるため）。
    /// </remarks>
    public sealed class VlatAppearanceBinder : IDisposable
    {
        /// <summary>slotを描画しないときに使うShaderの名前です。</summary>
        public const string HiddenShaderName = "Hidden/Kakudoll/Hidden";

        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int AlphaModeId = Shader.PropertyToID("_AlphaMode");

        private AppearanceEvaluator _evaluator;
        private RendererState[] _renderers = Array.Empty<RendererState>();
        private SlotState[] _slots = Array.Empty<SlotState>();
        private ChannelState[] _channels = Array.Empty<ChannelState>();
        private AppearanceChannelSupport[] _support = Array.Empty<AppearanceChannelSupport>();
        private VlatRuntimeDiagnostic[] _diagnostics = Array.Empty<VlatRuntimeDiagnostic>();
        private Texture[] _textures = Array.Empty<Texture>();
        private Material _hiddenMaterial;
        private double[] _scratch = new double[4];
        private bool _applied;

        /// <summary>初期化済みかどうか。</summary>
        public bool IsInitialized => _evaluator != null;

        /// <summary>評価器（トラックの値・マスク）。未初期化ならnull。</summary>
        public AppearanceEvaluator Evaluator => _evaluator;

        /// <summary>適用先ごとの再現度。</summary>
        public IReadOnlyList<AppearanceChannelSupport> Support => _support;

        /// <summary>初期化時の診断。</summary>
        public IReadOnlyList<VlatRuntimeDiagnostic> Diagnostics => _diagnostics;

        /// <summary>
        /// 外観トラックをRendererへ結び付けます。<paramref name="renderers"/>はmeshBindingsと同じ順序で、未解決はnullです。
        /// </summary>
        /// <param name="tracks">検証済みドキュメントの外観トラック。</param>
        /// <param name="renderers">meshBindingsと同じ順序のRenderer。</param>
        /// <param name="hiddenShader">slotを描画しないShader。nullなら<see cref="HiddenShaderName"/>を探します。</param>
        /// <param name="textures">文書のtexturesと同じ順のTexture（textureトラック用、v0.4）。足りない番号は未対応として報告します。</param>
        /// <param name="sumDiscreteByValue">切り替えを値ごとの重みの合計で選ぶか（形式 0.5 の文書。<c>VlatValidator.SumsDiscreteByValue</c>）。</param>
        /// <returns>エラーなしで結び付けられたかどうか（未対応の適用先は警告として<see cref="Support"/>に残ります）。</returns>
        public bool Initialize(IReadOnlyList<AppearanceTrack> tracks, IReadOnlyList<Renderer> renderers, Shader hiddenShader = null,
            IReadOnlyList<Texture> textures = null, bool sumDiscreteByValue = false)
        {
            if (tracks == null) throw new ArgumentNullException(nameof(tracks));
            if (renderers == null) throw new ArgumentNullException(nameof(renderers));
            Dispose();
            _pendingTracks = tracks;
            var diagnostics = new List<VlatRuntimeDiagnostic>();
            var evaluator = new AppearanceEvaluator(tracks, sumDiscreteByValue);
            _textures = new Texture[textures?.Count ?? 0];
            for (var i = 0; i < _textures.Length; i++) _textures[i] = textures[i];
            var rendererStates = new List<RendererState>();
            var slotStates = new List<SlotState>();
            var channels = new ChannelState[evaluator.Channels.Count];
            var support = new AppearanceChannelSupport[channels.Length];
            var writtenProperties = new HashSet<(int, int)>();
            for (var c = 0; c < channels.Length; c++)
            {
                var channel = evaluator.Channels[c];
                var path = "appearance[" + c + "]";
                var state = new ChannelState(channel, c);
                channels[c] = state;
                var renderer = channel.MeshBinding < renderers.Count ? renderers[channel.MeshBinding] : null;
                if (renderer == null)
                {
                    support[c] = Unsupported(c, diagnostics, path, "対象のRendererが見つかりません。");
                    continue;
                }
                state.Renderer = FindOrAddRenderer(rendererStates, renderer);
                if (channel.MaterialSlot < 0)
                {
                    rendererStates[state.Renderer].OwnsEnabled = true;
                    support[c] = new AppearanceChannelSupport(c, AppearanceSupportLevel.Exact, "Renderer全体の表示");
                    continue;
                }
                var materials = rendererStates[state.Renderer].OriginalMaterials;
                if (channel.MaterialSlot >= materials.Length || materials[channel.MaterialSlot] == null)
                {
                    support[c] = Unsupported(c, diagnostics, path, "Material slot " + channel.MaterialSlot + " がありません。");
                    state.Renderer = -1;
                    continue;
                }
                state.Slot = FindOrAddSlot(slotStates, rendererStates, state.Renderer, channel.MaterialSlot);
                var slot = slotStates[state.Slot];
                support[c] = BindChannel(state, slot, hiddenShader, diagnostics, path);
                // 同じslotの同じプロパティを、別の適用先（意味で指定したトラックと、プロパティ名で指定したトラック）が両方操作すると、
                // 書く順で結果が変わる。後の適用先を未対応として報告し、使わない。
                if (support[c].Level != AppearanceSupportLevel.Unsupported && state.PropertyId != 0 &&
                    !writtenProperties.Add((state.Slot, state.PropertyId)))
                    support[c] = Unsupported(c, diagnostics, path,
                        "同じMaterialのプロパティを、別のトラック（意味で指定したものとプロパティ名で指定したもの）が操作しています。このトラックは使いません。");
                if (support[c].Level == AppearanceSupportLevel.Unsupported) { state.Renderer = -1; state.Slot = -1; }
            }
            // 輪郭線の表示（幅に0か1を掛ける）を持つslotでは、同じ幅のプロパティを書く適用先の値をslotで合成する。
            foreach (var state in channels)
            {
                if (state.Slot < 0 || state.PropertyId == 0) continue;
                var slot = slotStates[state.Slot];
                if (slot.OutlineGateId != 0 && state.PropertyId == slot.OutlineGateId && state.PropertyType == ShaderPropertyType.Float)
                    state.RouteToOutlineGate = true;
            }

            _evaluator = evaluator;
            _renderers = rendererStates.ToArray();
            _slots = slotStates.ToArray();
            _channels = channels;
            _support = support;
            _diagnostics = diagnostics.ToArray();
            var success = true;
            foreach (var d in _diagnostics) if (d.Severity == VlatRuntimeDiagnosticSeverity.Error) success = false;
            return success;
        }

        /// <summary>Editorの比較などで一部のトラックを一時的に外します（保存データのenabledとAND）。nullで解除します。</summary>
        public void SetMask(IReadOnlyList<bool> include) => _evaluator?.SetMask(include);

        /// <summary>指定Yawで評価し、変わった値だけを書きます（Pitchは0。Yawだけのトラックでは使いません）。</summary>
        /// <returns>実際に書き込んだ回数。</returns>
        public int Apply(double yaw) => Apply(yaw, 0);

        /// <summary>指定Yaw・Pitchで評価し、変わった値だけをRenderer・Material・MaterialPropertyBlockへ書きます。</summary>
        /// <returns>実際に書き込んだ回数。</returns>
        public int Apply(double yaw, double pitch)
        {
            if (_evaluator == null) throw new InvalidOperationException("VlatAppearanceBinderは初期化されていません。");
            _evaluator.Evaluate(yaw, pitch);
            for (var r = 0; r < _renderers.Length; r++) _renderers[r].DesiredVisible = true;
            for (var s = 0; s < _slots.Length; s++)
            {
                var slot = _slots[s];
                slot.DesiredHidden = false;
                slot.Opacity = 1d;
                slot.MainColorOverridden = false;
                slot.OutlineHidden = false;
                slot.OutlineWidthOverridden = false;
                slot.QueueOffset = 0;
            }

            for (var c = 0; c < _channels.Length; c++)
            {
                var channel = _channels[c];
                if (channel.Renderer < 0) continue;
                var kind = channel.Channel.Kind;
                if (kind == AppearanceTrackKinds.Visibility)
                {
                    _evaluator.Resolve(c, null, _scratch);
                    if (_scratch[0] >= 0.5) continue;
                    if (channel.OutlineOnly) _slots[channel.Slot].OutlineHidden = true;
                    else if (channel.Slot < 0) _renderers[channel.Renderer].DesiredVisible = false;
                    else _slots[channel.Slot].DesiredHidden = true;
                    continue;
                }
                var slot = _slots[channel.Slot];
                if (kind == AppearanceTrackKinds.Opacity)
                {
                    _evaluator.Resolve(c, null, _scratch);
                    slot.Opacity *= _scratch[0];
                    continue;
                }
                if (kind == AppearanceTrackKinds.RenderQueue)
                {
                    _evaluator.Resolve(c, null, _scratch);
                    slot.QueueOffset = (int)Math.Round(_scratch[0]);
                    continue;
                }
                if (kind == AppearanceTrackKinds.Texture)
                {
                    _evaluator.Resolve(c, null, _scratch);
                    var index = (int)Math.Round(_scratch[0]);
                    var texture = index < 0 || index >= _textures.Length || _textures[index] == null ? channel.BaseTexture : _textures[index];
                    if (channel.TextureWrittenValid && channel.TextureWritten == texture) continue;
                    slot.WorkingBlock.SetTexture(channel.PropertyId, texture != null ? texture : channel.DefaultTexture);
                    channel.TextureWritten = texture;
                    channel.TextureWrittenValid = true;
                    slot.BlockDirty = true;
                    continue;
                }
                _evaluator.Resolve(c, channel.BaseValue, channel.Value);
                if (channel.PropertyId == slot.MainColorId)
                {
                    slot.MainColorOverridden = true;
                    for (var i = 0; i < 4; i++) slot.MainColor[i] = channel.Value[i];
                    continue;
                }
                if (channel.RouteToOutlineGate)
                {
                    slot.OutlineWidthOverridden = true;
                    slot.OutlineWidth = channel.Value[0];
                    continue;
                }
                if (!channel.ValueDiffersFromWritten()) continue;
                WriteChannel(slot, channel);
                channel.MarkWritten();
                slot.BlockDirty = true;
            }

            var writes = 0;
            for (var s = 0; s < _slots.Length; s++) writes += ApplySlot(_slots[s]);
            for (var r = 0; r < _renderers.Length; r++) writes += ApplyRenderer(_renderers[r]);
            _applied = true;
            return writes;
        }

        /// <summary>元のenabled・Material配列・MaterialPropertyBlockへ戻します。再び<see cref="Apply(double, double)"/>できます。</summary>
        public void ResetToBase()
        {
            if (!_applied) return;
            foreach (var renderer in _renderers)
            {
                if (renderer.Renderer == null) continue;
                if (renderer.OwnsEnabled && renderer.LastVisible != true) renderer.Renderer.enabled = renderer.OriginalEnabled;
                if (renderer.MaterialsSwapped) renderer.Renderer.sharedMaterials = renderer.OriginalMaterials;
                renderer.MaterialsSwapped = false;
                renderer.LastVisible = null;
                Array.Copy(renderer.OriginalMaterials, renderer.WorkingMaterials, renderer.OriginalMaterials.Length);
            }
            foreach (var slot in _slots)
            {
                var renderer = _renderers[slot.Renderer].Renderer;
                if (renderer != null && slot.BlockTouched)
                    renderer.SetPropertyBlock(slot.OriginalBlockWasEmpty ? null : slot.OriginalBlock, slot.MaterialSlot);
                slot.BlockTouched = false;
                slot.LastHidden = false;
                slot.LastQueueOffset = 0;
                slot.ResetWorkingBlock(renderer);
            }
            foreach (var channel in _channels) channel.ForgetWritten();
            _applied = false;
        }

        /// <summary>元の状態へ戻し、生成したMaterialを破棄します。</summary>
        public void Dispose()
        {
            if (_evaluator != null) ResetToBase();
            DestroyMaterial(_hiddenMaterial);
            _hiddenMaterial = null;
            foreach (var slot in _slots)
                foreach (var clone in slot.QueueClones.Values) DestroyMaterial(clone);
            _evaluator = null;
            _renderers = Array.Empty<RendererState>();
            _slots = Array.Empty<SlotState>();
            _channels = Array.Empty<ChannelState>();
            _support = Array.Empty<AppearanceChannelSupport>();
            _textures = Array.Empty<Texture>();
            _pendingTracks = null;
        }

        private AppearanceChannelSupport BindChannel(ChannelState state, SlotState slot, Shader hiddenShader,
            List<VlatRuntimeDiagnostic> diagnostics, string path)
        {
            var channel = state.Channel;
            var material = slot.OriginalMaterial;
            switch (channel.Kind)
            {
                case AppearanceTrackKinds.Visibility:
                {
                    if (channel.Semantic == AppearanceSemantics.Outline)
                    {
                        if (!KakudollShaderProfiles.Resolve(material, AppearanceSemantics.Outline, out var gate, out var reason))
                            return Unsupported(state.Index, diagnostics, path, "輪郭線の表示: " + reason);
                        slot.OutlineGateId = Shader.PropertyToID(gate.Property);
                        slot.OutlineBase = ReadFloat(slot, slot.OutlineGateId);
                        state.OutlineOnly = true;
                        return new AppearanceChannelSupport(state.Index, AppearanceSupportLevel.Exact,
                            "輪郭線の幅（" + gate.Property + "）に0か1を掛けます");
                    }
                    if (_hiddenMaterial == null)
                    {
                        var shader = hiddenShader != null ? hiddenShader : Shader.Find(HiddenShaderName);
                        if (shader == null)
                            return Unsupported(state.Index, diagnostics, path,
                                "slotを隠すShader（" + HiddenShaderName + "）が見つかりません。ビルドに含めてください。");
                        _hiddenMaterial = new Material(shader) { name = "Kakudoll Hidden Slot", hideFlags = HideFlags.HideAndDontSave };
                    }
                    slot.UsesVisibility = true;
                    return new AppearanceChannelSupport(state.Index, AppearanceSupportLevel.Exact,
                        "描画しないMaterialへの差し替え（影・輪郭線・深度も消えます）");
                }
                case AppearanceTrackKinds.Opacity:
                {
                    if (slot.MainColorId == 0)
                        return Unsupported(state.Index, diagnostics, path, "主色（_Color・_BaseColor）がないMaterialです。");
                    slot.UsesMainColor = true;
                    var mode = BlendModeOf(material);
                    if (mode == 2) return new AppearanceChannelSupport(state.Index, AppearanceSupportLevel.Exact, "半透明Materialの主色alphaに掛けます");
                    if (mode == 1)
                        return new AppearanceChannelSupport(state.Index, AppearanceSupportLevel.Approximate,
                            "Cutout Material: alphaが閾値を下回ったところから消えます（途中の濃さは出ません）");
                    return new AppearanceChannelSupport(state.Index, AppearanceSupportLevel.Different,
                        "不透明Materialでは見た目が変わりません（透明への切り替えは未対応）");
                }
                case AppearanceTrackKinds.RenderQueue:
                {
                    slot.UsesQueue = true;
                    var transparent = material.renderQueue >= (int)RenderQueue.Transparent;
                    return new AppearanceChannelSupport(state.Index, transparent ? AppearanceSupportLevel.Exact : AppearanceSupportLevel.Approximate,
                        "Render Queueだけを変えたMaterialの複製に差し替えます" + (transparent ? "（半透明: 重なりの順が変わります）"
                            : "（不透明: 深度テストが前後を決めるため、ZTest・ステンシルを使う場合のほかは見た目がほとんど変わりません）"));
                }
                default:
                {
                    var name = channel.Property;
                    var note = "MaterialPropertyBlock";
                    if (channel.Semantic != null)
                    {
                        if (!KakudollShaderProfiles.Resolve(material, channel.Semantic, out var binding, out var reason))
                            return Unsupported(state.Index, diagnostics, path, reason);
                        name = binding.Property;
                        note = "意味「" + channel.Semantic + "」→ " + binding.Property + (binding.Note.Length == 0 ? string.Empty : "（" + binding.Note + "）");
                    }
                    var id = Shader.PropertyToID(name);
                    if (!TryGetPropertyType(material, name, out var type))
                        return Unsupported(state.Index, diagnostics, path, "Material「" + material.name + "」に " + name + " がありません。");
                    var expected = channel.Kind == AppearanceTrackKinds.Color ? ShaderPropertyType.Color :
                        channel.Kind == AppearanceTrackKinds.Vector ? ShaderPropertyType.Vector :
                        channel.Kind == AppearanceTrackKinds.Texture ? ShaderPropertyType.Texture : ShaderPropertyType.Float;
                    if (!(type == expected || (expected == ShaderPropertyType.Float && type == ShaderPropertyType.Range)))
                        return Unsupported(state.Index, diagnostics, path, name + " は " + type + " 型で、" + channel.Kind + " では書けません。");
                    state.PropertyId = id;
                    state.PropertyType = expected;
                    if (expected == ShaderPropertyType.Texture)
                    {
                        state.BaseTexture = slot.OriginalBlockWasEmpty || slot.OriginalBlock.GetTexture(id) == null
                            ? material.GetTexture(id) : slot.OriginalBlock.GetTexture(id);
                        state.DefaultTexture = DefaultTexture(material.shader, name);
                        slot.UsesBlock = true;
                        var missing = 0;
                        foreach (var key in TrackKeysOf(state)) if (key >= 0 && (key >= _textures.Length || _textures[key] == null)) missing++;
                        if (missing > 0)
                            diagnostics.Add(new VlatRuntimeDiagnostic(VlatRuntimeDiagnosticSeverity.Warning, path,
                                "textureトラックの画像 " + missing + " 件が割り当てられていません（元のテクスチャのまま）。"));
                        if (channel.Blend == AppearanceBlendModes.Crossfade)
                            return new AppearanceChannelSupport(state.Index, AppearanceSupportLevel.Approximate,
                                note + "。CPU Runtimeでは色を混ぜられないため、重みの最も大きい画像への切り替えで近似します（GPU Runtimeは混ぜます）");
                        return new AppearanceChannelSupport(state.Index, missing > 0 ? AppearanceSupportLevel.Approximate : AppearanceSupportLevel.Exact, note);
                    }
                    ReadBase(slot, state);
                    if (id == slot.MainColorId)
                    {
                        slot.UsesMainColor = true;
                        if (channel.Kind != AppearanceTrackKinds.Color)
                            return Unsupported(state.Index, diagnostics, path, "主色はcolorトラックで操作してください。");
                    }
                    slot.UsesBlock = true;
                    return new AppearanceChannelSupport(state.Index, AppearanceSupportLevel.Exact, note);
                }
            }
        }

        // このチャンネルのtextureトラックのキーの値（テクスチャ番号）。評価器は1チャンネル1本なので、そのトラックのキーを見る。
        private IEnumerable<int> TrackKeysOf(ChannelState state)
        {
            // Initializeに渡されたトラック一覧から、同じ適用先のtextureトラックを探す。
            if (_pendingTracks == null) yield break;
            for (var t = 0; t < _pendingTracks.Count; t++)
            {
                var track = _pendingTracks[t];
                if (track.Kind != AppearanceTrackKinds.Texture || track.Target.MeshBinding != state.Channel.MeshBinding ||
                    track.Target.MaterialSlot != state.Channel.MaterialSlot || track.Property != state.Channel.Property ||
                    track.Semantic != state.Channel.Semantic) continue;
                foreach (var key in track.Keys) yield return (int)Math.Round(key.Value[0]);
            }
        }

        private IReadOnlyList<AppearanceTrack> _pendingTracks;

        private static float ReadFloat(SlotState slot, int id) =>
            !slot.OriginalBlockWasEmpty && slot.OriginalBlock.HasFloat(id) ? slot.OriginalBlock.GetFloat(id) : slot.OriginalMaterial.GetFloat(id);

        // 割り当てのないテクスチャのプロパティを元に戻すときの、Shaderの既定値と同じテクスチャ（white・black・gray・bumpなど）。
        private static Texture DefaultTexture(Shader shader, string property)
        {
            var index = shader.FindPropertyIndex(property);
            var name = index < 0 ? "white" : shader.GetPropertyTextureDefaultName(index);
            switch (name)
            {
                case "black": return Texture2D.blackTexture;
                case "gray":
                case "grey": return Texture2D.grayTexture;
                case "linearGray":
                case "linearGrey": return Texture2D.linearGrayTexture;
                case "bump": return Texture2D.normalTexture;
                case "red": return Texture2D.redTexture;
                default: return Texture2D.whiteTexture;
            }
        }

        private static void ReadBase(SlotState slot, ChannelState state)
        {
            var material = slot.OriginalMaterial;
            switch (state.PropertyType)
            {
                case ShaderPropertyType.Color:
                {
                    var c = slot.OriginalBlockWasEmpty || !slot.OriginalBlock.HasColor(state.PropertyId)
                        ? material.GetColor(state.PropertyId) : slot.OriginalBlock.GetColor(state.PropertyId);
                    state.SetBase(c.r, c.g, c.b, c.a);
                    break;
                }
                case ShaderPropertyType.Vector:
                {
                    var v = slot.OriginalBlockWasEmpty || !slot.OriginalBlock.HasVector(state.PropertyId)
                        ? material.GetVector(state.PropertyId) : slot.OriginalBlock.GetVector(state.PropertyId);
                    state.SetBase(v.x, v.y, v.z, v.w);
                    break;
                }
                default:
                {
                    var f = slot.OriginalBlockWasEmpty || !slot.OriginalBlock.HasFloat(state.PropertyId)
                        ? material.GetFloat(state.PropertyId) : slot.OriginalBlock.GetFloat(state.PropertyId);
                    state.SetBase(f, 0, 0, 0);
                    break;
                }
            }
        }

        private static void WriteChannel(SlotState slot, ChannelState channel)
        {
            var v = channel.Value;
            switch (channel.PropertyType)
            {
                case ShaderPropertyType.Color:
                    slot.WorkingBlock.SetColor(channel.PropertyId, new Color((float)v[0], (float)v[1], (float)v[2], (float)v[3]));
                    break;
                case ShaderPropertyType.Vector:
                    slot.WorkingBlock.SetVector(channel.PropertyId, new Vector4((float)v[0], (float)v[1], (float)v[2], (float)v[3]));
                    break;
                default:
                    slot.WorkingBlock.SetFloat(channel.PropertyId, (float)v[0]);
                    break;
            }
        }

        private int ApplySlot(SlotState slot)
        {
            var writes = 0;
            var rendererState = _renderers[slot.Renderer];
            if (slot.UsesMainColor)
            {
                var r = slot.MainColorOverridden ? slot.MainColor[0] : slot.MainBase.r;
                var g = slot.MainColorOverridden ? slot.MainColor[1] : slot.MainBase.g;
                var b = slot.MainColorOverridden ? slot.MainColor[2] : slot.MainBase.b;
                var a = (slot.MainColorOverridden ? slot.MainColor[3] : slot.MainBase.a) * slot.Opacity;
                var color = new Color((float)r, (float)g, (float)b, (float)a);
                if (!slot.MainWrittenValid || color != slot.MainWritten)
                {
                    slot.WorkingBlock.SetColor(slot.MainColorId, color);
                    slot.MainWritten = color;
                    slot.MainWrittenValid = true;
                    slot.BlockDirty = true;
                }
            }
            if (slot.OutlineGateId != 0)
            {
                var width = (float)((slot.OutlineWidthOverridden ? slot.OutlineWidth : slot.OutlineBase) * (slot.OutlineHidden ? 0 : 1));
                if (!slot.OutlineWrittenValid || width != slot.OutlineWritten)
                {
                    slot.WorkingBlock.SetFloat(slot.OutlineGateId, width);
                    slot.OutlineWritten = width;
                    slot.OutlineWrittenValid = true;
                    slot.BlockDirty = true;
                }
            }
            if (slot.BlockDirty && rendererState.Renderer != null)
            {
                rendererState.Renderer.SetPropertyBlock(slot.WorkingBlock, slot.MaterialSlot);
                slot.BlockDirty = false;
                slot.BlockTouched = true;
                writes++;
            }
            var materialChanged = (slot.UsesVisibility && slot.DesiredHidden != slot.LastHidden) ||
                (slot.UsesQueue && slot.QueueOffset != slot.LastQueueOffset);
            if (materialChanged)
            {
                rendererState.WorkingMaterials[slot.MaterialSlot] = slot.DesiredHidden ? _hiddenMaterial : QueueMaterial(slot, slot.QueueOffset);
                rendererState.MaterialsDirty = true;
                slot.LastHidden = slot.DesiredHidden;
                slot.LastQueueOffset = slot.QueueOffset;
            }
            return writes;
        }

        // Render Queueだけを変えた複製（オフセットごとに1つ、使うときに作って使い回す）。0は元のMaterial。
        private static Material QueueMaterial(SlotState slot, int offset)
        {
            if (offset == 0) return slot.OriginalMaterial;
            if (slot.QueueClones.TryGetValue(offset, out var clone) && clone != null) return clone;
            clone = new Material(slot.OriginalMaterial)
            {
                name = slot.OriginalMaterial.name + " (Kakudoll queue " + (offset > 0 ? "+" : string.Empty) + offset + ")",
                hideFlags = HideFlags.HideAndDontSave,
            };
            clone.renderQueue = Mathf.Clamp(slot.OriginalMaterial.renderQueue + offset, 0, 5000);
            slot.QueueClones[offset] = clone;
            return clone;
        }

        private static int ApplyRenderer(RendererState state)
        {
            if (state.Renderer == null) return 0;
            var writes = 0;
            if (state.MaterialsDirty)
            {
                var swapped = false;
                for (var i = 0; i < state.WorkingMaterials.Length; i++)
                    if (state.WorkingMaterials[i] != state.OriginalMaterials[i]) swapped = true;
                state.Renderer.sharedMaterials = swapped ? state.WorkingMaterials : state.OriginalMaterials;
                state.MaterialsSwapped = swapped;
                state.MaterialsDirty = false;
                writes++;
            }
            if (state.OwnsEnabled && state.LastVisible != state.DesiredVisible)
            {
                state.Renderer.enabled = state.OriginalEnabled && state.DesiredVisible;
                state.LastVisible = state.DesiredVisible;
                writes++;
            }
            return writes;
        }

        // 0: 不透明, 1: Cutout, 2: 半透明。MToon10は_AlphaMode、それ以外はRender Queueで判定する。
        private static int BlendModeOf(Material material)
        {
            if (material.shader != null && material.shader.name == "VRM10/MToon10" && material.HasProperty(AlphaModeId))
                return Mathf.Clamp(Mathf.RoundToInt(material.GetFloat(AlphaModeId)), 0, 2);
            var queue = material.renderQueue;
            if (queue >= (int)RenderQueue.Transparent) return 2;
            return queue >= (int)RenderQueue.AlphaTest ? 1 : 0;
        }

        private static bool TryGetPropertyType(Material material, string name, out ShaderPropertyType type)
        {
            type = ShaderPropertyType.Float;
            if (material == null || material.shader == null || string.IsNullOrEmpty(name)) return false;
            var index = material.shader.FindPropertyIndex(name);
            if (index < 0) return false;
            type = material.shader.GetPropertyType(index);
            return true;
        }

        private static int FindOrAddRenderer(List<RendererState> states, Renderer renderer)
        {
            for (var i = 0; i < states.Count; i++) if (states[i].Renderer == renderer) return i;
            states.Add(new RendererState(renderer));
            return states.Count - 1;
        }

        private static int FindOrAddSlot(List<SlotState> slots, List<RendererState> renderers, int renderer, int materialSlot)
        {
            for (var i = 0; i < slots.Count; i++)
                if (slots[i].Renderer == renderer && slots[i].MaterialSlot == materialSlot) return i;
            slots.Add(new SlotState(renderer, materialSlot, renderers[renderer]));
            return slots.Count - 1;
        }

        private static AppearanceChannelSupport Unsupported(int channel, List<VlatRuntimeDiagnostic> diagnostics, string path, string message)
        {
            diagnostics.Add(new VlatRuntimeDiagnostic(VlatRuntimeDiagnosticSeverity.Warning, path, message));
            return new AppearanceChannelSupport(channel, AppearanceSupportLevel.Unsupported, message);
        }

        private static void DestroyMaterial(Material material)
        {
            if (material == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(material);
            else UnityEngine.Object.DestroyImmediate(material);
        }

        private sealed class RendererState
        {
            internal RendererState(Renderer renderer)
            {
                Renderer = renderer;
                OriginalEnabled = renderer.enabled;
                OriginalMaterials = renderer.sharedMaterials;
                WorkingMaterials = (Material[])OriginalMaterials.Clone();
            }

            internal readonly Renderer Renderer;
            internal readonly bool OriginalEnabled;
            internal readonly Material[] OriginalMaterials;
            internal readonly Material[] WorkingMaterials;
            internal bool OwnsEnabled;
            internal bool DesiredVisible = true;
            internal bool? LastVisible;
            internal bool MaterialsDirty;
            internal bool MaterialsSwapped;
        }

        private sealed class SlotState
        {
            internal SlotState(int renderer, int materialSlot, RendererState state)
            {
                Renderer = renderer;
                MaterialSlot = materialSlot;
                OriginalMaterial = state.OriginalMaterials[materialSlot];
                OriginalBlock = new MaterialPropertyBlock();
                WorkingBlock = new MaterialPropertyBlock();
                state.Renderer.GetPropertyBlock(OriginalBlock, materialSlot);
                state.Renderer.GetPropertyBlock(WorkingBlock, materialSlot);
                OriginalBlockWasEmpty = OriginalBlock.isEmpty;
                MainColorId = OriginalMaterial.HasProperty(ColorId) ? ColorId : OriginalMaterial.HasProperty(BaseColorId) ? BaseColorId : 0;
                if (MainColorId != 0)
                    MainBase = !OriginalBlockWasEmpty && OriginalBlock.HasColor(MainColorId)
                        ? OriginalBlock.GetColor(MainColorId) : OriginalMaterial.GetColor(MainColorId);
            }

            internal readonly int Renderer;
            internal readonly int MaterialSlot;
            internal readonly Material OriginalMaterial;
            internal readonly MaterialPropertyBlock OriginalBlock;
            internal readonly MaterialPropertyBlock WorkingBlock;
            internal readonly bool OriginalBlockWasEmpty;
            internal readonly int MainColorId;
            internal readonly Color MainBase;
            internal readonly double[] MainColor = new double[4];
            internal readonly Dictionary<int, Material> QueueClones = new Dictionary<int, Material>();
            internal bool UsesVisibility, UsesMainColor, UsesBlock, UsesQueue;
            internal bool DesiredHidden, LastHidden;
            internal int QueueOffset, LastQueueOffset;
            internal double Opacity = 1d;
            internal bool MainColorOverridden;
            internal Color MainWritten;
            internal bool MainWrittenValid;
            internal int OutlineGateId;
            internal double OutlineBase;
            internal bool OutlineHidden, OutlineWidthOverridden;
            internal double OutlineWidth;
            internal float OutlineWritten;
            internal bool OutlineWrittenValid;
            internal bool BlockDirty, BlockTouched;

            internal void ResetWorkingBlock(Renderer renderer)
            {
                WorkingBlock.Clear();
                if (renderer != null && !OriginalBlockWasEmpty) renderer.GetPropertyBlock(WorkingBlock, MaterialSlot);
                MainWrittenValid = false;
                OutlineWrittenValid = false;
            }
        }

        private sealed class ChannelState
        {
            internal ChannelState(AppearanceChannel channel, int index)
            {
                Channel = channel;
                Index = index;
                Value = new double[Math.Max(1, channel.Components)];
                BaseValue = new double[Value.Length];
                _written = new double[Value.Length];
            }

            internal readonly AppearanceChannel Channel;
            internal readonly int Index;
            internal readonly double[] Value;
            internal readonly double[] BaseValue;
            private readonly double[] _written;
            private bool _writtenValid;
            internal int Renderer = -1;
            internal int Slot = -1;
            internal int PropertyId;
            internal ShaderPropertyType PropertyType;
            internal bool OutlineOnly;
            internal bool RouteToOutlineGate;
            internal Texture BaseTexture;
            internal Texture DefaultTexture;
            internal Texture TextureWritten;
            internal bool TextureWrittenValid;

            internal void SetBase(double a, double b, double c, double d)
            {
                BaseValue[0] = a;
                if (BaseValue.Length > 1) { BaseValue[1] = b; BaseValue[2] = c; BaseValue[3] = d; }
            }

            internal bool ValueDiffersFromWritten()
            {
                if (!_writtenValid) return true;
                for (var i = 0; i < Value.Length; i++) if (!Value[i].Equals(_written[i])) return true;
                return false;
            }

            internal void MarkWritten()
            {
                Array.Copy(Value, _written, Value.Length);
                _writtenValid = true;
            }

            internal void ForgetWritten()
            {
                _writtenValid = false;
                TextureWrittenValid = false;
            }
        }
    }
}
