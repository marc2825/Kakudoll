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

        /// <summary>値は書き込みますが、見た目は近似です（Cutoutの閾値など）。</summary>
        Approximate,

        /// <summary>値は書き込みますが、このMaterialでは見た目が変わりません（不透明Materialの不透明度など）。</summary>
        Different,

        /// <summary>適用できません（プロパティがない、Rendererが見つからないなど）。</summary>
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
    /// 外観トラック（v0.3）をCPUでRendererへ適用します。元のMaterial・Meshは変更しません。
    /// visibility（Renderer全体はenabled、slotは描画しないMaterialへの差し替え）、opacity（主色のalphaへ掛ける）、
    /// Color・Float・VectorはslotごとのMaterialPropertyBlockで書き込みます。
    /// </summary>
    /// <remarks>
    /// 初期化・適用・復元はメインスレッドから呼びます。初期化後の<see cref="Apply"/>は管理ヒープを割り当てません。
    /// 1回の<see cref="Apply"/>は呼んだ時点の1視点の値を書きます。複数Cameraで別々の値にするには、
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
        /// <returns>エラーなしで結び付けられたかどうか（未対応の適用先は警告として<see cref="Support"/>に残ります）。</returns>
        public bool Initialize(IReadOnlyList<AppearanceTrack> tracks, IReadOnlyList<Renderer> renderers, Shader hiddenShader = null)
        {
            if (tracks == null) throw new ArgumentNullException(nameof(tracks));
            if (renderers == null) throw new ArgumentNullException(nameof(renderers));
            Dispose();
            var diagnostics = new List<VlatRuntimeDiagnostic>();
            var evaluator = new AppearanceEvaluator(tracks);
            var rendererStates = new List<RendererState>();
            var slotStates = new List<SlotState>();
            var channels = new ChannelState[evaluator.Channels.Count];
            var support = new AppearanceChannelSupport[channels.Length];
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
                support[c] = BindChannel(state, slot, rendererStates[state.Renderer], hiddenShader, diagnostics, path);
                if (support[c].Level == AppearanceSupportLevel.Unsupported) { state.Renderer = -1; state.Slot = -1; }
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

        /// <summary>指定Yawで評価し、変わった値だけをRenderer・Material・MaterialPropertyBlockへ書きます。</summary>
        /// <returns>実際に書き込んだ回数。</returns>
        public int Apply(double yaw)
        {
            if (_evaluator == null) throw new InvalidOperationException("VlatAppearanceBinderは初期化されていません。");
            _evaluator.Evaluate(yaw);
            for (var r = 0; r < _renderers.Length; r++) _renderers[r].DesiredVisible = true;
            for (var s = 0; s < _slots.Length; s++)
            {
                var slot = _slots[s];
                slot.DesiredHidden = false;
                slot.Opacity = 1d;
                slot.MainColorOverridden = false;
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
                    if (channel.Slot < 0) _renderers[channel.Renderer].DesiredVisible = false;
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
                _evaluator.Resolve(c, channel.BaseValue, channel.Value);
                if (channel.PropertyId == slot.MainColorId)
                {
                    slot.MainColorOverridden = true;
                    for (var i = 0; i < 4; i++) slot.MainColor[i] = channel.Value[i];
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

        /// <summary>元のenabled・Material配列・MaterialPropertyBlockへ戻します。再び<see cref="Apply"/>できます。</summary>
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
                slot.ResetWorkingBlock(renderer);
            }
            foreach (var channel in _channels) channel.ForgetWritten();
            _applied = false;
        }

        /// <summary>元の状態へ戻し、生成したMaterialを破棄します。</summary>
        public void Dispose()
        {
            if (_evaluator != null) ResetToBase();
            if (_hiddenMaterial != null)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(_hiddenMaterial);
                else UnityEngine.Object.DestroyImmediate(_hiddenMaterial);
            }
            _hiddenMaterial = null;
            _evaluator = null;
            _renderers = Array.Empty<RendererState>();
            _slots = Array.Empty<SlotState>();
            _channels = Array.Empty<ChannelState>();
            _support = Array.Empty<AppearanceChannelSupport>();
        }

        private AppearanceChannelSupport BindChannel(ChannelState state, SlotState slot, RendererState renderer,
            Shader hiddenShader, List<VlatRuntimeDiagnostic> diagnostics, string path)
        {
            var channel = state.Channel;
            var material = slot.OriginalMaterial;
            switch (channel.Kind)
            {
                case AppearanceTrackKinds.Visibility:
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
                default:
                {
                    var id = Shader.PropertyToID(channel.Property);
                    if (!TryGetPropertyType(material, channel.Property, out var type))
                        return Unsupported(state.Index, diagnostics, path, "Material「" + material.name + "」に " + channel.Property + " がありません。");
                    var expected = channel.Kind == AppearanceTrackKinds.Color ? ShaderPropertyType.Color :
                        channel.Kind == AppearanceTrackKinds.Vector ? ShaderPropertyType.Vector : ShaderPropertyType.Float;
                    if (!(type == expected || (expected == ShaderPropertyType.Float && type == ShaderPropertyType.Range)))
                        return Unsupported(state.Index, diagnostics, path, channel.Property + " は " + type + " 型で、" + channel.Kind + " では書けません。");
                    state.PropertyId = id;
                    state.PropertyType = expected;
                    ReadBase(slot, state);
                    if (id == slot.MainColorId)
                    {
                        slot.UsesMainColor = true;
                        if (channel.Kind != AppearanceTrackKinds.Color)
                            return Unsupported(state.Index, diagnostics, path, "主色はcolorトラックで操作してください。");
                    }
                    slot.UsesBlock = true;
                    return new AppearanceChannelSupport(state.Index, AppearanceSupportLevel.Exact, "MaterialPropertyBlock");
                }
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
            if (slot.BlockDirty && rendererState.Renderer != null)
            {
                rendererState.Renderer.SetPropertyBlock(slot.WorkingBlock, slot.MaterialSlot);
                slot.BlockDirty = false;
                slot.BlockTouched = true;
                writes++;
            }
            if (slot.UsesVisibility && slot.DesiredHidden != slot.LastHidden)
            {
                rendererState.WorkingMaterials[slot.MaterialSlot] = slot.DesiredHidden ? _hiddenMaterial : slot.OriginalMaterial;
                rendererState.MaterialsDirty = true;
                slot.LastHidden = slot.DesiredHidden;
            }
            return writes;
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
            if (material == null || material.shader == null) return false;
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
            internal bool UsesVisibility, UsesMainColor, UsesBlock;
            internal bool DesiredHidden, LastHidden;
            internal double Opacity = 1d;
            internal bool MainColorOverridden;
            internal Color MainWritten;
            internal bool MainWrittenValid;
            internal bool BlockDirty, BlockTouched;

            internal void ResetWorkingBlock(Renderer renderer)
            {
                WorkingBlock.Clear();
                if (renderer != null && !OriginalBlockWasEmpty) renderer.GetPropertyBlock(WorkingBlock, MaterialSlot);
                MainWrittenValid = false;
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

            internal void ForgetWritten() => _writtenValid = false;
        }
    }
}
