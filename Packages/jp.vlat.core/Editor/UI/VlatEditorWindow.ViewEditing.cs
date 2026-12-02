using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using VLat.Core.Model;
using VLat.Runtime;

namespace VLat.Editor.Authoring
{
    // v0.4の編集画面（輪郭線・法線と陰影・テクスチャ・描画順序のモジュール、Pitchの段、法線の道具）。
    // 既存の「モジュールの表示・トラックの有効・比較で外す・削除」の4つの操作の区別はそのまま使う。
    internal sealed partial class VlatEditorWindow
    {
        [SerializeField] private int _activePitchLevel;
        [SerializeField] private string _newSemantic = string.Empty;
        [SerializeField] private string _newTextureBlend = AppearanceBlendModes.Switch;
        [SerializeField] private float _sphericalStrength = 0.5f;
        [SerializeField] private bool _normalOverlay;
        private Texture[] _documentTextures = Array.Empty<Texture>();
        private string _documentTexturesKey = string.Empty;

        private sealed class SemanticChoice
        {
            internal string Semantic;      // nullならrenderQueueのトラック、またはテクスチャの生のプロパティ
            internal string Property;      // テクスチャの生のプロパティ
            internal string Label;
            internal string DefaultBlend;
        }

        private static bool IsSemanticModule(VlatEditorModule module) =>
            module == VlatEditorModule.Outline || module == VlatEditorModule.Surface ||
            module == VlatEditorModule.Texture || module == VlatEditorModule.RenderState;

        private void AddModuleScopeNote(VlatEditorModule module)
        {
            switch (module)
            {
                case VlatEditorModule.Outline:
                    AddNote("対応: Kakudoll Toon・lilToon 2.x・MToon（輪郭線のあるShader）。プロパティの名前にOutlineを含むだけのShaderは対応とみなしません。");
                    break;
                case VlatEditorModule.Surface:
                    AddNote("影の色・境界は「色の変更」、法線差分は「ライティングの計算に使う向きそのもの」を変えます。法線差分は形状のキーに保存します（形状のグループが必要です）。");
                    break;
                case VlatEditorModule.Texture:
                    AddNote("画像はファイルからの相対パスで参照します。CPU Runtimeは切り替え（混ぜる指定は切り替えで近似）、GPU RuntimeはKakudollのShaderで混ぜることもできます。");
                    break;
                case VlatEditorModule.RenderState:
                    AddNote("Render Queueは描画の順番だけを変えます（CPU Runtimeだけ。不透明のMaterialでは前後は深度テストで決まります）。" +
                        "深度オフセットは深度テストの結果を変えます（GPU Runtime・KakudollのShader。描画順序とは別の仕組みです）。");
                    break;
            }
        }

        private List<SemanticChoice> SemanticChoices(VlatEditorModule module, Material material)
        {
            var choices = new List<SemanticChoice>();
            switch (module)
            {
                case VlatEditorModule.Outline:
                    choices.Add(new SemanticChoice { Semantic = AppearanceSemantics.Outline, Label = "輪郭線の表示" });
                    choices.Add(new SemanticChoice { Semantic = AppearanceSemantics.OutlineWidth, Label = "輪郭線の幅", DefaultBlend = AppearanceBlendModes.Multiply });
                    choices.Add(new SemanticChoice { Semantic = AppearanceSemantics.OutlineColor, Label = "輪郭線の色", DefaultBlend = AppearanceBlendModes.Multiply });
                    break;
                case VlatEditorModule.Surface:
                    choices.Add(new SemanticChoice { Semantic = AppearanceSemantics.ShadowColor, Label = "影の色", DefaultBlend = AppearanceBlendModes.Multiply });
                    choices.Add(new SemanticChoice { Semantic = AppearanceSemantics.ShadingThreshold, Label = "陰影の境界", DefaultBlend = AppearanceBlendModes.Add });
                    choices.Add(new SemanticChoice { Semantic = AppearanceSemantics.ShadingSoftness, Label = "陰影のぼかし", DefaultBlend = AppearanceBlendModes.Multiply });
                    choices.Add(new SemanticChoice { Semantic = AppearanceSemantics.LightDirection, Label = "光の向き（上書き）", DefaultBlend = AppearanceBlendModes.Override });
                    break;
                case VlatEditorModule.Texture:
                    choices.Add(new SemanticChoice { Semantic = AppearanceSemantics.MainTexture, Label = "主テクスチャ" });
                    choices.Add(new SemanticChoice { Semantic = AppearanceSemantics.ShadowTexture, Label = "影テクスチャ" });
                    choices.Add(new SemanticChoice { Semantic = AppearanceSemantics.EmissionTexture, Label = "発光テクスチャ" });
                    choices.Add(new SemanticChoice { Semantic = AppearanceSemantics.NormalTexture, Label = "法線マップ（切り替えだけ推奨）" });
                    if (material != null && material.shader != null)
                        for (var i = 0; i < material.shader.GetPropertyCount(); i++)
                        {
                            if (material.shader.GetPropertyType(i) != UnityEngine.Rendering.ShaderPropertyType.Texture) continue;
                            if ((material.shader.GetPropertyFlags(i) & UnityEngine.Rendering.ShaderPropertyFlags.HideInInspector) != 0) continue;
                            var name = material.shader.GetPropertyName(i);
                            choices.Add(new SemanticChoice { Property = name, Label = material.shader.GetPropertyDescription(i) + " (" + name + ")" });
                        }
                    break;
                case VlatEditorModule.RenderState:
                    choices.Add(new SemanticChoice { Label = "Render Queue（CPU Runtimeだけ）" });
                    choices.Add(new SemanticChoice { Semantic = AppearanceSemantics.DepthOffset, Label = "深度オフセット（GPU Runtime）", DefaultBlend = AppearanceBlendModes.Add });
                    break;
            }
            return choices;
        }

        private static string ChoiceKey(SemanticChoice choice) => choice.Semantic ?? (choice.Property != null ? "property:" + choice.Property : "renderQueue");

        // 意味（semantic）で足すトラックの欄。このMaterialのShaderで使えるかを、足す前に示す。
        private void BuildSemanticNewTrack(Material material, VlatVertexSelectionTarget target)
        {
            var choices = SemanticChoices(_activeModule, material);
            if (choices.Count == 0) return;
            var current = Math.Max(0, choices.FindIndex(c => ChoiceKey(c) == _newSemantic));
            _newSemantic = ChoiceKey(choices[current]);
            var dropdown = new DropdownField("属性", choices.ConvertAll(c => c.Label), current) { name = "appearance-new-semantic" };
            dropdown.RegisterValueChangedCallback(_ => { _newSemantic = ChoiceKey(choices[dropdown.index]); RefreshAll(); });
            _buildTarget.Add(dropdown);
            var choice = choices[current];
            var supportMessage = SupportPreview(choice, material, out var usable);
            var note = new Label(supportMessage) { name = "appearance-new-support" };
            note.AddToClassList(usable ? "vlat-note" : "vlat-message-warning");
            _buildTarget.Add(note);
            if (_activeModule == VlatEditorModule.Texture)
            {
                var blends = new List<string> { "切り替える（switch）", "混ぜる（crossfade）" };
                var values = new[] { AppearanceBlendModes.Switch, AppearanceBlendModes.Crossfade };
                var blend = new DropdownField("切り替え方", blends, Math.Max(0, Array.IndexOf(values, _newTextureBlend))) { name = "appearance-new-texture-blend",
                    tooltip = "切り替える: 隣のキーとの中間で画像が替わります。混ぜる: 重みで色を混ぜます（CPU Runtimeは切り替えで近似）。" };
                blend.RegisterValueChangedCallback(_ => _newTextureBlend = values[blend.index]);
                _buildTarget.Add(blend);
            }
            var yaw = Math.Round(_preview.GetViewState(VlatPreviewView.Main).Yaw);
            var add = new Button(() =>
            {
                var index = -1;
                ApplyChange(() =>
                {
                    if (_activeModule == VlatEditorModule.RenderState && choice.Semantic == null)
                        index = _controller.AddRenderQueueTrack(_preview.AvatarRoot, target.Renderer, _newTargetSlot, yaw, target.SourceMesh);
                    else if (_activeModule == VlatEditorModule.Texture && choice.Semantic == null)
                        index = _controller.AddAppearanceTrack(AppearanceTrackKinds.Texture, _preview.AvatarRoot, target.Renderer, _newTargetSlot,
                            choice.Property, _newTextureBlend, yaw, target.SourceMesh);
                    else
                        index = _controller.AddSemanticTrack(choice.Semantic, _preview.AvatarRoot, target.Renderer, _newTargetSlot,
                            _activeModule == VlatEditorModule.Texture ? _newTextureBlend : choice.DefaultBlend, yaw, target.SourceMesh);
                    return index >= 0;
                });
                if (index >= 0) SelectTrack(index);
            }) { text = "＋ " + FormatYaw(yaw) + " にキーのあるトラックを足す", name = "appearance-add-track" };
            add.AddToClassList("vlat-primary");
            _buildTarget.Add(add);
            AddNote("キーの値は中立（見た目が変わらない値）から始まります。");
        }

        // 足す前の再現度の見通し（CPU Runtime・Editor Previewでの効き方）。GPU Runtimeでの効き方はビルド報告に出る。
        private static string SupportPreview(SemanticChoice choice, Material material, out bool usable)
        {
            usable = true;
            if (choice.Semantic == null)
                return choice.Property != null ? "このMaterialの " + choice.Property + " を直接切り替えます。" :
                    "Render QueueだけをかえたMaterialの複製に差し替えます（CPU Runtime・Previewで効きます。GPU Runtime・VRChatでは視点ごとに変わりません）。";
            if (KakudollShaderProfiles.Resolve(material, choice.Semantic, out var binding, out var reason))
                return "このShader（" + KakudollShaderProfiles.For(material.shader).DisplayName + "）では " + binding.Property + " を使います" +
                    (binding.Note.Length == 0 ? "。" : "（" + binding.Note + "）。");
            usable = false;
            if (choice.Semantic == AppearanceSemantics.DepthOffset)
                return "元のShaderに深度オフセットがないため、CPU Runtime・Previewでは効きません。GPU Runtime（Kakudoll Toon・lilToonの拡張版）で効きます。";
            return "このShaderでは未対応です: " + reason + "（足すことはできますが、Preview・Runtimeでは効きません）";
        }

        private static string SemanticLabel(string semantic)
        {
            switch (semantic)
            {
                case AppearanceSemantics.Outline: return "輪郭線の表示";
                case AppearanceSemantics.OutlineWidth: return "輪郭線の幅";
                case AppearanceSemantics.OutlineColor: return "輪郭線の色";
                case AppearanceSemantics.ShadowColor: return "影の色";
                case AppearanceSemantics.ShadingThreshold: return "陰影の境界";
                case AppearanceSemantics.ShadingSoftness: return "陰影のぼかし";
                case AppearanceSemantics.LightDirection: return "光の向き";
                case AppearanceSemantics.DepthOffset: return "深度オフセット";
                case AppearanceSemantics.MainTexture: return "主テクスチャ";
                case AppearanceSemantics.ShadowTexture: return "影テクスチャ";
                case AppearanceSemantics.EmissionTexture: return "発光テクスチャ";
                case AppearanceSemantics.NormalTexture: return "法線マップ";
                default: return semantic;
            }
        }

        // トラックの種類ごとの、Runtimeでの効き方の注意。
        private void AddTrackRuntimeNote(VlatAuthoringAppearanceTrack track)
        {
            if (track.Kind == AppearanceTrackKinds.RenderQueue)
                AddNote("Render Queue: CPU Runtime（per-camera modeではCameraごと）とPreviewで効きます。GPU Runtime・VRChatでは視点ごとに変えられません。");
            else if (track.Semantic == AppearanceSemantics.DepthOffset)
                AddNote("深度オフセット: GPU Runtime（Kakudoll Toon・lilToonの拡張版）で効きます。単位はm、正の値で視点へ近づけます。画面上の位置は変わりません。");
            else if (track.Kind == AppearanceTrackKinds.Texture && track.Blend == AppearanceBlendModes.Crossfade)
                AddNote("混ぜる: CPU Runtime・Previewでは重みの最も大きい画像への切り替えで近似します。GPU Runtimeでは混ぜます（1つの適用先に差し替え画像3枚まで）。");
        }

        // ---- テクスチャのキー ----

        private VisualElement BuildTextureValueField(VlatAuthoringAppearanceTrack track, VlatAuthoringAppearanceKey key, Action<double[]> changed)
        {
            var container = new VisualElement { name = "appearance-key-value" };
            var index = key.Value.Count > 0 ? (int)Math.Round(key.Value[0]) : -1;
            var original = new Toggle("元のテクスチャ") { value = index < 0, name = "appearance-key-texture-original" };
            original.RegisterValueChangedCallback(evt => { if (evt.newValue) changed(new[] { -1d }); });
            container.Add(original);
            var textures = DocumentTextures();
            var field = new ObjectField("画像") { objectType = typeof(Texture2D), allowSceneObjects = false, name = "appearance-key-texture",
                value = index >= 0 && index < textures.Length ? textures[index] : null };
            field.SetEnabled(!string.IsNullOrEmpty(_controller.SourcePath));
            field.RegisterValueChangedCallback(evt =>
            {
                if (!(evt.newValue is Texture2D texture)) return;
                var registered = -1;
                ApplyChange(() => (registered = _controller.RegisterTexture(texture)) >= 0);
                if (registered >= 0) changed(new double[] { registered });
            });
            container.Add(field);
            if (string.IsNullOrEmpty(_controller.SourcePath)) container.Add(new Label("画像を選ぶには、先にファイルを保存してください。") { name = "appearance-key-texture-save-first" });
            return container;
        }

        // Preview・テクスチャの欄で使う、文書のtexturesのTexture（変わったときだけ読み直す）。
        private Texture[] DocumentTextures()
        {
            var document = _controller?.Document;
            if (document == null) return Array.Empty<Texture>();
            var key = (_controller.SourcePath ?? string.Empty) + "|";
            foreach (var t in document.Textures) key += (t == null ? "-" : t.Uri + ";" + t.IsEmbedded + ";" + (t.EmbeddedBytes?.Length ?? 0)) + "|";
            if (key == _documentTexturesKey) return _documentTextures;
            _documentTexturesKey = key;
            // 前の一時的なTexture（外部の画像・埋め込み画像）を破棄してから読み直す（以前は残り続けた）。
            VlatAuthoringTextures.ReleaseTemporary(_documentTextures);
            _documentTextures = VlatAuthoringTextures.Resolve(document, _controller.SourcePath);
            return _documentTextures;
        }

        private void ReleaseDocumentTextures()
        {
            VlatAuthoringTextures.ReleaseTemporary(_documentTextures);
            _documentTextures = Array.Empty<Texture>();
            _documentTexturesKey = string.Empty;
        }

        // RefreshAllの中でPreviewへ文書を渡す前に呼ぶ。
        private void SyncPreviewTextures()
        {
            if (_preview == null || _controller?.Document == null) return;
            _preview.SetDocumentTextures(DocumentTextures());
        }

        // ---- 外観トラックのPitch ----

        private int ActiveAppearanceLevel(VlatAuthoringAppearanceTrack track)
        {
            if (!track.UsesPitch) return 0;
            var levels = track.Keys.Count / VlatEditorDocumentController.Columns(track);
            return Mathf.Clamp(_activePitchLevel, 0, Math.Max(0, levels - 1));
        }

        private static double LevelPitch(VlatAuthoringAppearanceTrack track, int level)
        {
            if (!track.UsesPitch || track.Keys.Count == 0) return 0;
            var columns = VlatEditorDocumentController.Columns(track);
            return track.Keys[Math.Min(level * columns, track.Keys.Count - 1)].Pitch ?? 0;
        }

        // レールに出すキー（格子なら選んでいる段の列、Yawだけなら全部）。
        private List<VlatAuthoringAppearanceKey> RailKeys(VlatAuthoringAppearanceTrack track)
        {
            if (!track.UsesPitch) return track.Keys;
            var columns = VlatEditorDocumentController.Columns(track);
            var level = ActiveAppearanceLevel(track);
            return track.Keys.GetRange(level * columns, columns);
        }

        private int AppearanceKeyToRail(VlatAuthoringAppearanceTrack track, int keyIndex)
        {
            if (keyIndex < 0 || !track.UsesPitch) return keyIndex;
            var columns = VlatEditorDocumentController.Columns(track);
            return keyIndex / columns == ActiveAppearanceLevel(track) ? keyIndex % columns : -1;
        }

        private int RailToAppearanceKey(VlatAuthoringAppearanceTrack track, int railIndex)
        {
            if (railIndex < 0 || !track.UsesPitch) return railIndex;
            return ActiveAppearanceLevel(track) * VlatEditorDocumentController.Columns(track) + railIndex;
        }

        private double CurrentViewPitch() => _preview == null ? 0 : Math.Round(_preview.GetEvaluatedPitch(VlatPreviewView.Main));

        private void BuildAppearancePitchSection(int index, VlatAuthoringAppearanceTrack track)
        {
            var caption = new Label("上下（Pitch）");
            caption.AddToClassList("vlat-row-caption");
            _buildTarget.Add(caption);
            var toggle = new Toggle("上下でも変える") { value = track.UsesPitch, name = "appearance-pitch-toggle",
                tooltip = "オンにすると、見下ろす（上から）・見上げる（下から）高さの段ごとにキーの値を持てます。" +
                    "最初は−45°と45°の2段に今の値を写すので、その間の見た目は変わりません。オフに戻すと選んでいる段の値だけが残ります。" };
            toggle.RegisterValueChangedCallback(evt =>
            {
                if (evt.newValue) ApplyChange(() => _controller.EnableAppearancePitch(index));
                else ApplyChange(() => _controller.DisableAppearancePitch(index, ActiveAppearanceLevel(track)));
                _activePitchLevel = 0;
            });
            _buildTarget.Add(toggle);
            if (!track.UsesPitch)
            {
                AddNote("今はどの高さから見ても同じです（Yawだけ）。真上・真下ではYawが定まらないため、見た目が切り替わることがあります。");
                return;
            }
            var columns = VlatEditorDocumentController.Columns(track);
            var levels = track.Keys.Count / columns;
            var active = ActiveAppearanceLevel(track);
            for (var j = 0; j < levels; j++)
            {
                var level = j;
                var pitch = LevelPitch(track, j);
                var row = new VisualElement { name = "appearance-pitch-level-" + j };
                row.AddToClassList("vlat-row");
                row.EnableInClassList("vlat-choice-selected", j == active);
                var select = new Button(() => { _activePitchLevel = level; _selectedTrackKey = RailToAppearanceKey(track, 0); RefreshAll(); })
                    { text = VlatEditorDocumentController.FormatPitch(pitch) + (j == active ? "（編集中）" : string.Empty), name = "appearance-pitch-select-" + j };
                select.style.flexGrow = 1;
                row.Add(select);
                var view = new Button(() =>
                {
                    _activePitchLevel = level;
                    _preview.SetAngles(VlatPreviewView.Main, _preview.GetViewState(VlatPreviewView.Main).Yaw, (float)pitch);
                    RenderAndRefreshPreview();
                    RefreshAll();
                }) { text = "この高さで見る", name = "appearance-pitch-view-" + j };
                row.Add(view);
                var remove = new Button(() => ApplyChange(() => _controller.RemoveAppearancePitchLevel(index, level))) { text = "段を消す", name = "appearance-pitch-remove-" + j };
                remove.SetEnabled(levels > 1);
                row.Add(remove);
                _buildTarget.Add(row);
            }
            var now = CurrentViewPitch();
            var add = new Button(() =>
            {
                var overrideBase = track.Blend == AppearanceBlendModes.Override ? MaterialBase(track) : null;
                ApplyChange(() => _controller.AddAppearancePitchLevel(index, now, overrideBase));
            }) { text = "＋ 今の高さ（" + VlatEditorDocumentController.FormatPitch(now) + "）に段を足す", name = "appearance-pitch-add" };
            add.SetEnabled(levels < VLat.Core.Validation.VlatValidator.MaximumPitchLevels);
            _buildTarget.Add(add);
            AddDelayedDouble("上下の効き始め", track.PitchSupportStart ?? -85,
                value => ApplyChange(() => _controller.UpdateAppearancePitchSupport(index, value, track.PitchSupportEnd ?? 85)));
            AddDelayedDouble("上下の効き終わり", track.PitchSupportEnd ?? 85,
                value => ApplyChange(() => _controller.UpdateAppearancePitchSupport(index, track.PitchSupportStart ?? -85, value)));
            AddNote("上下の効く範囲の外（真上・真下の近く）では元の見た目に戻るので、極で見た目が飛びません。キーを足す・動かす・消すと、全ての段の同じ列が一緒に変わります。");
        }

        // ---- KeyformのPitch（形状） ----

        private int ActiveKeyformLevel(VlatAuthoringKeyformGroup group)
        {
            if (!group.UsesPitch) return 0;
            var levels = group.Keys.Count / VlatEditorDocumentController.KeyformColumns(group);
            return Mathf.Clamp(_activePitchLevel, 0, Math.Max(0, levels - 1));
        }

        private List<VlatAuthoringKeyform> KeyformRailKeys(VlatAuthoringKeyformGroup group)
        {
            if (!group.UsesPitch) return group.Keys;
            var columns = VlatEditorDocumentController.KeyformColumns(group);
            return group.Keys.GetRange(ActiveKeyformLevel(group) * columns, columns);
        }

        private int KeyformKeyToRail(VlatAuthoringKeyformGroup group, int keyIndex)
        {
            if (keyIndex < 0 || !group.UsesPitch) return keyIndex;
            var columns = VlatEditorDocumentController.KeyformColumns(group);
            return keyIndex / columns == ActiveKeyformLevel(group) ? keyIndex % columns : -1;
        }

        private int RailToKeyformKey(VlatAuthoringKeyformGroup group, int railIndex)
        {
            if (railIndex < 0 || !group.UsesPitch) return railIndex;
            return ActiveKeyformLevel(group) * VlatEditorDocumentController.KeyformColumns(group) + railIndex;
        }

        private void BuildKeyformPitchSection(int g, VlatAuthoringKeyformGroup group)
        {
            var caption = new Label("上下（Pitch）");
            caption.AddToClassList("vlat-row-caption");
            _buildTarget.Add(caption);
            var toggle = new Toggle("形を上下でも変える") { value = group.UsesPitch, name = "keyform-pitch-toggle",
                tooltip = "オンにすると、見下ろす・見上げる高さの段ごとに形のキーを持てます。最初は−45°と45°の2段に今の形を写すので、その間の形は変わりません。" };
            toggle.RegisterValueChangedCallback(evt =>
            {
                if (evt.newValue) ApplyChange(() => _controller.EnableKeyformPitch(g));
                else ApplyChange(() => _controller.DisableKeyformPitch(g, ActiveKeyformLevel(group)));
                _activePitchLevel = 0;
            });
            _buildTarget.Add(toggle);
            if (!group.UsesPitch) return;
            var columns = VlatEditorDocumentController.KeyformColumns(group);
            var levels = group.Keys.Count / columns;
            var active = ActiveKeyformLevel(group);
            _controller.ActivePitchLevelHint = active;
            for (var j = 0; j < levels; j++)
            {
                var level = j;
                var pitch = group.Keys[j * columns].Pitch ?? 0;
                var row = new VisualElement { name = "keyform-pitch-level-" + j };
                row.AddToClassList("vlat-row");
                row.EnableInClassList("vlat-choice-selected", j == active);
                var select = new Button(() =>
                {
                    _activePitchLevel = level;
                    _controller.SelectKeyform(g, level * columns + Math.Max(0, KeyformKeyToRail(group, _controller.Selection.FindKeyformIndex(_controller.Document)) % columns));
                    _preview.SetAngles(VlatPreviewView.Main, _preview.GetViewState(VlatPreviewView.Main).Yaw, (float)pitch);
                    RenderAndRefreshPreview();
                    RefreshAll();
                }) { text = VlatEditorDocumentController.FormatPitch(pitch) + (j == active ? "（編集中）" : string.Empty), name = "keyform-pitch-select-" + j };
                select.style.flexGrow = 1;
                row.Add(select);
                var remove = new Button(() => ApplyChange(() => _controller.RemoveKeyformPitchLevel(g, level))) { text = "段を消す", name = "keyform-pitch-remove-" + j };
                remove.SetEnabled(levels > 1);
                row.Add(remove);
                _buildTarget.Add(row);
            }
            var now = CurrentViewPitch();
            var add = new Button(() => ApplyChange(() => _controller.AddKeyformPitchLevel(g, now)))
                { text = "＋ 今の高さ（" + VlatEditorDocumentController.FormatPitch(now) + "）に段を足す", name = "keyform-pitch-add" };
            add.SetEnabled(levels < VLat.Core.Validation.VlatValidator.MaximumPitchLevels);
            _buildTarget.Add(add);
            AddNote("レールには編集中の段のキーが出ます。キーを足す・動かす・消すと、全ての段の同じ列が一緒に変わります。");
        }

        // ---- 法線の道具（法線・陰影モジュール） ----

        private void BuildNormalSection()
        {
            var caption = new Label("法線（形状のキー）");
            caption.AddToClassList("vlat-row-caption");
            _buildTarget.Add(caption);
            var document = _controller.Document;
            var g = DisplayGroupIndex();
            if (g < 0 || !IsGroupBound(g))
            {
                AddNote("法線差分は形状のキーに保存します。先に「形状」でグループを作り、直すパーツを決めてください。");
                return;
            }
            var group = document.KeyformGroups[g];
            var k = _controller.Selection.FindKeyformIndex(document);
            if (k < 0)
            {
                AddNote("形状のキーを選んでいません（レールの「形状」に戻ってキーを選ぶか、下の「今の角度のキーを選ぶ」）。");
                var pick = new Button(() => { SelectNearestKeyform(g, group); RefreshAll(); }) { text = "今の角度のキーを選ぶ", name = "normal-pick-key" };
                _buildTarget.Add(pick);
                return;
            }
            var key = group.Keys[k];
            var count = 0;
            foreach (var d in key.Deltas) if (d.NormalDelta != Vector3.zero) count++;
            AddNote("キー " + FormatYaw(key.Yaw) + (key.Pitch.HasValue ? " / " + VlatEditorDocumentController.FormatPitch(key.Pitch.Value) : string.Empty) +
                "：" + (count == 0 ? "法線差分なし（元の法線）" : count.ToString("N0") + " 頂点に法線差分"));
            TryGetBindingSource(g, out _, out var renderer, out var source);
            var recompute = new Button(() => ApplyChange(() => _controller.RecomputeKeyformNormals(g, k, source)))
                { text = "このキーの形に合わせて法線を作る", name = "normal-recompute",
                  tooltip = "形を変えた部分の法線を、変形後の形から計算し直します（陰影が形に沿います）。" };
            recompute.SetEnabled(source != null);
            _buildTarget.Add(recompute);
            var strength = new Slider("球の向きへ寄せる強さ", 0, 1) { value = _sphericalStrength, showInputField = true, name = "normal-spherical-strength" };
            strength.RegisterValueChangedCallback(evt => _sphericalStrength = evt.newValue);
            _buildTarget.Add(strength);
            var selected = _preview != null ? _preview.SelectedVertexIndices() : new List<int>();
            var spherize = new Button(() =>
            {
                var center = SphereCenter(source, key, selected);
                ApplyChange(() => _controller.SphericalKeyformNormals(g, k, selected, center, _sphericalStrength, source));
            }) { text = "選んだ " + selected.Count + " 頂点の法線を球の向きへ寄せる", name = "normal-spherize",
                 tooltip = "選んだ頂点の中心の少し奥を球の中心として、法線を外向きへ寄せます（顔の陰影を滑らかにする、アニメ調の法線）。頂点は「形状」の選ぶ道具で選びます。" };
            spherize.SetEnabled(source != null && selected.Count > 0);
            _buildTarget.Add(spherize);
            var clear = new Button(() => ApplyChange(() => _controller.ClearKeyformNormals(g, k))) { text = "このキーの法線差分を消す", name = "normal-clear" };
            clear.SetEnabled(count > 0);
            _buildTarget.Add(clear);
            var overlay = new Toggle("法線を線で表示する") { value = _normalOverlay, name = "normal-overlay",
                tooltip = "Previewだけの表示です（保存・Runtimeには影響しません）。選んだ頂点、なければ法線差分のある頂点の法線を表示します。" };
            overlay.RegisterValueChangedCallback(evt => { _normalOverlay = evt.newValue; RefreshAll(); });
            _buildTarget.Add(overlay);
            var vertices = selected.Count > 0 ? selected : NormalDeltaVertices(key);
            _preview?.SetNormalOverlay(_normalOverlay ? renderer : null, vertices.Count > 5000 ? vertices.GetRange(0, 5000) : vertices,
                source != null ? source.bounds.size.magnitude * 0.03f : 0.01f);
            AddNote("法線差分はv0.4の形式で保存します。CPU Runtimeは接線を新しい法線に直交させ、GPU RuntimeはKakudollのShaderで同じ計算をします。");
        }

        private static List<int> NormalDeltaVertices(VlatAuthoringKeyform key)
        {
            var list = new List<int>();
            foreach (var d in key.Deltas) if (d.NormalDelta != Vector3.zero) list.Add(d.VertexIndex);
            return list;
        }

        private void SelectNearestKeyform(int g, VlatAuthoringKeyformGroup group)
        {
            if (group.Keys.Count == 0 || _preview == null) return;
            var yaw = _preview.GetEvaluatedYaw(VlatPreviewView.Main);
            var pitch = _preview.GetEvaluatedPitch(VlatPreviewView.Main);
            var best = 0;
            var bestDistance = double.MaxValue;
            for (var i = 0; i < group.Keys.Count; i++)
            {
                var dy = Math.Abs(((group.Keys[i].Yaw - yaw) % 360 + 540) % 360 - 180);
                var dp = Math.Abs((group.Keys[i].Pitch ?? pitch) - pitch);
                if (dy + dp < bestDistance) { bestDistance = dy + dp; best = i; }
            }
            _controller.SelectKeyform(g, best);
        }

        // 選んだ頂点（変形後）の重心から、平均の法線の逆向きへ、選択の大きさの半分だけ下がった点。
        private static Vector3 SphereCenter(Mesh source, VlatAuthoringKeyform key, List<int> selected)
        {
            if (source == null || selected.Count == 0) return Vector3.zero;
            var vertices = source.vertices;
            var normals = source.normals;
            var offsets = new Dictionary<int, Vector3>();
            foreach (var d in key.Deltas) offsets[d.VertexIndex] = d.PositionDelta;
            var sum = Vector3.zero;
            var normal = Vector3.zero;
            var bounds = new Bounds();
            for (var i = 0; i < selected.Count; i++)
            {
                var v = selected[i];
                var p = vertices[v] + (offsets.TryGetValue(v, out var o) ? o : Vector3.zero);
                if (i == 0) bounds = new Bounds(p, Vector3.zero); else bounds.Encapsulate(p);
                sum += p;
                if (v < normals.Length) normal += normals[v];
            }
            var centroid = sum / selected.Count;
            var radius = Mathf.Max(bounds.extents.magnitude, 1e-4f);
            return normal.sqrMagnitude > 0 ? centroid - normal.normalized * radius : centroid;
        }
    }
}
