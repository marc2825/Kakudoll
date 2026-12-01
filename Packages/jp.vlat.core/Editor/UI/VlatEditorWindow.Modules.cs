using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;
using VLat.Core.Model;
using VLat.Runtime;

namespace VLat.Editor.Authoring
{
    /// <summary>編集モジュール。どれも同じ角度レール（Yaw）を共有します。</summary>
    internal enum VlatEditorModule
    {
        Geometry,
        Visibility,
        Opacity,
        Material,
        Outline,
        Texture,
        Surface,
        RenderState,
    }

    // 編集モジュールの切り替えと外観トラックの画面。次の4つを混ぜない（docs/product/EDITOR_MODULES.md）:
    //   モジュールの表示（この画面の状態。保存しない・Runtimeに影響しない）
    //   トラックの有効・無効（保存する。Undoできる。データは残る）
    //   比較で外す（Previewだけの一時的な無効化。保存しない・Undoに入らない）
    //   トラックの削除（データを消す。確認し、Undoで戻せる）
    internal sealed partial class VlatEditorWindow
    {
        internal sealed class ModuleInfo
        {
            internal ModuleInfo(VlatEditorModule module, string label, string description, bool implemented, bool experimental = false)
            {
                Module = module;
                Label = label;
                Description = description;
                Implemented = implemented;
                Experimental = experimental;
            }

            internal VlatEditorModule Module { get; }
            internal string Label { get; }
            internal string Description { get; }
            internal bool Implemented { get; }
            internal bool Experimental { get; }
        }

        internal static readonly ModuleInfo[] Modules =
        {
            new ModuleInfo(VlatEditorModule.Geometry, "形状", "頂点の位置を角度ごとに直します。", true),
            new ModuleInfo(VlatEditorModule.Visibility, "可視性", "角度によってパーツ（Renderer・Material slot）を隠します。", true),
            new ModuleInfo(VlatEditorModule.Opacity, "透明度", "角度によって不透明度を変えます（半透明Materialで効きます）。", true),
            new ModuleInfo(VlatEditorModule.Material, "色・マテリアル", "角度によってMaterialの色・数値・ベクトルのプロパティを、名前を指定して変えます。", true),
            new ModuleInfo(VlatEditorModule.Outline, "輪郭線", "角度によって輪郭線の表示・幅・色を変えます。対応するShader（Kakudoll Toon・lilToon・MToon）ごとに決めたプロパティを使い、未対応のShaderでは警告します。", true),
            new ModuleInfo(VlatEditorModule.Texture, "テクスチャ", "角度によって主・影・発光などの画像を切り替えます（混ぜることもできます）。", true),
            new ModuleInfo(VlatEditorModule.Surface, "法線・陰影", "角度によって影の色・境界・ぼかし・光の向きを変え、形状のキーに法線差分（法線の向きそのもの）を作ります。", true),
            new ModuleInfo(VlatEditorModule.RenderState, "描画順序", "角度によってRender Queue（CPU Runtimeだけ）と深度オフセット（GPU Runtime）を変えます。", true),
        };

        [SerializeField] private List<VlatEditorModule> _shownModules = new List<VlatEditorModule> { VlatEditorModule.Geometry };
        [SerializeField] private VlatEditorModule _activeModule = VlatEditorModule.Geometry;
        [SerializeField] private string _selectedTrackIdentity = string.Empty;
        [SerializeField] private int _selectedTrackKey = -1;
        [SerializeField] private List<string> _bypassedTracks = new List<string>();
        [SerializeField] private bool _appearanceOnlyStart;
        [SerializeField] private int _newTargetIndex = -1;
        [SerializeField] private int _newTargetSlot;
        [SerializeField] private string _newProperty = string.Empty;
        [SerializeField] private string _newBlend = AppearanceBlendModes.Multiply;
        private int _moduleDocumentId;
        private VisualElement _moduleBar;
        private readonly List<bool> _bypassMask = new List<bool>();

        internal VlatEditorModule ActiveModule => _activeModule;
        internal IReadOnlyList<VlatEditorModule> ShownModules => _shownModules;
        internal bool IsAppearanceContext => _activeModule != VlatEditorModule.Geometry && !IsLegacyDocument(_controller?.Document);

        private void ConfigureModuleUi()
        {
            _moduleBar = RequireElement<VisualElement>("module-bar");
            RequireElement<Button>("start-appearance-button").clicked += () =>
            {
                _appearanceOnlyStart = true;
                if (!_shownModules.Contains(VlatEditorModule.Visibility)) _shownModules.Add(VlatEditorModule.Visibility);
                SetActiveModule(VlatEditorModule.Visibility);
            };
        }

        /// <summary>モジュールを表示に加え、編集対象にします（表示だけの操作。Documentは変えません）。</summary>
        internal void ShowModule(VlatEditorModule module)
        {
            if (!FindModule(module).Implemented) return;
            if (!_shownModules.Contains(module)) _shownModules.Add(module);
            SetActiveModule(module);
        }

        /// <summary>モジュールを表示から外します。トラックはそのまま残り、Previewと保存に使われます。</summary>
        internal void HideModule(VlatEditorModule module)
        {
            if (module == VlatEditorModule.Geometry) return;
            _shownModules.Remove(module);
            if (_activeModule == module) SetActiveModule(VlatEditorModule.Geometry);
            else RefreshAll();
        }

        internal void SetActiveModule(VlatEditorModule module)
        {
            if (!_shownModules.Contains(module)) return;
            _activeModule = module;
            if (IsAppearanceContext && CurrentTool != VlatEditorTool.View) SetTool(VlatEditorTool.View);
            var selected = SelectedTrackIndex();
            if (selected < 0 || ModuleOf(_controller.Document.AppearanceTracks[selected]) != module)
            {
                _selectedTrackIdentity = string.Empty;
                _selectedTrackKey = -1;
                foreach (var index in TracksOf(module)) { SelectTrack(index, refresh: false); break; }
            }
            RefreshAll();
        }

        internal static VlatEditorModule ModuleOf(VlatAuthoringAppearanceTrack track)
        {
            var semantic = track.Semantic ?? string.Empty;
            if (semantic.StartsWith("outline", StringComparison.Ordinal)) return VlatEditorModule.Outline;
            if (semantic.StartsWith("shading.", StringComparison.Ordinal)) return VlatEditorModule.Surface;
            if (semantic == AppearanceSemantics.DepthOffset) return VlatEditorModule.RenderState;
            switch (track.Kind)
            {
                case AppearanceTrackKinds.Visibility: return VlatEditorModule.Visibility;
                case AppearanceTrackKinds.Opacity: return VlatEditorModule.Opacity;
                case AppearanceTrackKinds.Texture: return VlatEditorModule.Texture;
                case AppearanceTrackKinds.RenderQueue: return VlatEditorModule.RenderState;
                default:
                    // v0.3のExperimentalの輪郭線（名前にOutlineを含む生のプロパティ）は、プロパティを名前で操作する「色・マテリアル」で編集する。
                    return VlatEditorModule.Material;
            }
        }

        private static ModuleInfo FindModule(VlatEditorModule module)
        {
            foreach (var info in Modules) if (info.Module == module) return info;
            throw new ArgumentOutOfRangeException(nameof(module));
        }

        private IEnumerable<int> TracksOf(VlatEditorModule module)
        {
            var tracks = _controller.Document.AppearanceTracks;
            for (var i = 0; i < tracks.Count; i++) if (tracks[i] != null && ModuleOf(tracks[i]) == module) yield return i;
        }

        internal int SelectedTrackIndex() => _controller == null ? -1 : _controller.FindAppearanceTrack(_selectedTrackIdentity);

        internal void SelectTrack(int index, bool refresh = true)
        {
            var track = _controller.GetAppearanceTrack(index);
            _selectedTrackIdentity = track.EditorIdentity;
            _selectedTrackKey = track.Keys.Count == 0 ? -1 : 0;
            if (refresh) RefreshAll();
        }

        // RefreshAllの最初に呼ぶ。新しく開いたファイルでは、トラックを持つモジュールを表示に加える（隠れたデータを作らない）。
        private void RefreshModuleState()
        {
            var document = _controller.Document;
            var id = document.GetInstanceID();
            if (id != _moduleDocumentId)
            {
                _moduleDocumentId = id;
                _appearanceOnlyStart = false;
                foreach (var track in document.AppearanceTracks)
                    if (track != null && !_shownModules.Contains(ModuleOf(track))) _shownModules.Add(ModuleOf(track));
                if (!_shownModules.Contains(_activeModule)) _activeModule = VlatEditorModule.Geometry;
            }
            if (!_shownModules.Contains(VlatEditorModule.Geometry)) _shownModules.Insert(0, VlatEditorModule.Geometry);
            var selected = SelectedTrackIndex();
            if (selected >= 0)
            {
                var keys = document.AppearanceTracks[selected].Keys.Count;
                if (_selectedTrackKey >= keys) _selectedTrackKey = keys - 1;
            }
            else _selectedTrackKey = -1;
            _bypassedTracks.RemoveAll(identity => _controller.FindAppearanceTrack(identity) < 0);
            _bypassMask.Clear();
            foreach (var track in document.AppearanceTracks)
                _bypassMask.Add(track == null || !_bypassedTracks.Contains(track.EditorIdentity));
            _preview?.SetAppearanceBypass(_bypassedTracks.Count == 0 ? null : _bypassMask);
        }

        private void RefreshModuleBar()
        {
            if (_moduleBar == null) return;
            _moduleBar.Clear();
            var legacy = IsLegacyDocument(_controller.Document);
            _moduleBar.style.display = legacy || IsStartScreenVisible() ? DisplayStyle.None : DisplayStyle.Flex;
            if (legacy) return;
            var caption = new Label("編集する属性");
            caption.AddToClassList("vlat-row-caption");
            _moduleBar.Add(caption);
            var row = new VisualElement();
            row.AddToClassList("vlat-row");
            row.AddToClassList("vlat-wrap");
            foreach (var module in _shownModules)
            {
                var info = FindModule(module);
                var count = 0;
                foreach (var _ in TracksOf(module)) count++;
                var text = info.Label + (module != VlatEditorModule.Geometry && count > 0 ? " " + count : string.Empty) +
                    (info.Experimental ? "（Experimental）" : string.Empty);
                var chip = new Button(() => SetActiveModule(module)) { text = text, name = "module-" + module, tooltip = info.Description };
                chip.AddToClassList("vlat-module-chip");
                chip.EnableInClassList("vlat-toggle-on", module == _activeModule);
                row.Add(chip);
            }
            var add = new Button(ShowAddModuleMenu) { text = "＋ 属性", name = "add-module-button",
                tooltip = "編集する属性（モジュール）を表示に加えます。表示を変えても、ファイルの内容は変わりません。" };
            row.Add(add);
            _moduleBar.Add(row);
            var hidden = 0;
            foreach (var track in _controller.Document.AppearanceTracks)
                if (track != null && !_shownModules.Contains(ModuleOf(track))) hidden++;
            if (hidden > 0)
            {
                var note = new Label("表示していない属性に " + hidden + " 本のトラックがあります（プレビューと保存には使われます）。");
                note.name = "module-hidden-note";
                note.AddToClassList("vlat-note");
                _moduleBar.Add(note);
            }
            if (_activeModule != VlatEditorModule.Geometry)
            {
                var hide = new Button(() => HideModule(_activeModule)) { text = "この属性を表示から外す", name = "hide-module-button",
                    tooltip = "画面から隠すだけです。トラックは残り、プレビューと保存に使われます。" };
                hide.AddToClassList("vlat-small-button");
                _moduleBar.Add(hide);
            }
        }

        private void ShowAddModuleMenu()
        {
            var menu = new GenericMenu();
            foreach (var info in Modules)
            {
                if (info.Module == VlatEditorModule.Geometry) continue;
                var label = info.Label + (info.Experimental ? "（Experimental）" : string.Empty);
                if (!info.Implemented) menu.AddDisabledItem(new GUIContent(info.Label + "（未対応）"));
                else
                {
                    var module = info.Module;
                    menu.AddItem(new GUIContent(label), _shownModules.Contains(module), () => ShowModule(module));
                }
            }
            menu.ShowAsContext();
        }

        // 形状モジュールで、まだ形状のグループがないとき（外観だけのファイル）。
        private void BuildNoGeometryInspector()
        {
            AddHeading("形状はまだ編集していません");
            AddNote("このファイルは外観の属性だけを持っています。形状も角度で直すときは、グループを作ってから直すパーツを決めます。");
            var create = new Button(() => ApplyChange(() => _controller.AddKeyformGroup())) { text = "形状のキーを作る", name = "create-geometry-group-button" };
            _buildTarget.Add(create);
        }

        // 右の列: 選んだモジュールのトラック一覧と、選んだトラックの設定。
        private void BuildAppearanceInspector()
        {
            var info = FindModule(_activeModule);
            AddHeading(info.Label + (info.Experimental ? "（Experimental）" : string.Empty));
            AddNote(info.Description);
            AddModuleScopeNote(_activeModule);
            var list = new VisualElement { name = "appearance-track-list" };
            _buildTarget.Add(list);
            var any = false;
            foreach (var index in TracksOf(_activeModule))
            {
                any = true;
                list.Add(BuildTrackRow(index));
            }
            if (!any) AddNote("まだトラックがありません。下で対象を選んで足します。");
            if (_activeModule == VlatEditorModule.Surface) BuildNormalSection();
            BuildNewTrackSection();
            var selected = SelectedTrackIndex();
            if (selected >= 0 && ModuleOf(_controller.Document.AppearanceTracks[selected]) == _activeModule)
                BuildTrackDetails(selected);
        }

        private VisualElement BuildTrackRow(int index)
        {
            var track = _controller.Document.AppearanceTracks[index];
            var row = new VisualElement { name = "appearance-track-" + index };
            row.AddToClassList("vlat-row");
            row.EnableInClassList("vlat-choice-selected", track.EditorIdentity == _selectedTrackIdentity);
            var enabled = new Toggle { value = track.Enabled, name = "appearance-track-enabled-" + index,
                tooltip = "有効・無効（保存します。元に戻すで戻せます）。無効でもデータは残ります。" };
            enabled.RegisterValueChangedCallback(evt => ApplyChange(() => _controller.SetAppearanceTrackEnabled(index, evt.newValue)));
            row.Add(enabled);
            var select = new Button(() => SelectTrack(index)) { text = VlatEditorDocumentController.DisplayName(track) + " — " + TargetLabel(track),
                name = "appearance-track-select-" + index };
            select.style.flexGrow = 1;
            select.style.unityTextAlign = TextAnchor.MiddleLeft;
            row.Add(select);
            var bypass = new Toggle("比較で外す") { value = _bypassedTracks.Contains(track.EditorIdentity), name = "appearance-track-bypass-" + index,
                tooltip = "プレビューだけ一時的に外して見比べます。保存せず、元に戻すの履歴にも入りません。" };
            bypass.RegisterValueChangedCallback(evt =>
            {
                if (evt.newValue) { if (!_bypassedTracks.Contains(track.EditorIdentity)) _bypassedTracks.Add(track.EditorIdentity); }
                else _bypassedTracks.Remove(track.EditorIdentity);
                RefreshModuleState();
                RenderAndRefreshPreview();
            });
            row.Add(bypass);
            var delete = new Button(() => DeleteTrack(index)) { text = "削除", name = "appearance-track-delete-" + index,
                tooltip = "トラックを削除します（無効にするのとは別の操作です）。元に戻すで戻せます。" };
            delete.AddToClassList("vlat-small-button");
            row.Add(delete);
            return row;
        }

        // 削除はデータを消すので確認する。試験では確認を差し替える。
        internal Func<string, bool> ConfirmTrackDeletion { get; set; }

        private void DeleteTrack(int index)
        {
            var track = _controller.Document.AppearanceTracks[index];
            var message = "「" + VlatEditorDocumentController.DisplayName(track) + "」を削除します。\n" +
                "一時的に止めたいだけなら、削除ではなく左のチェックを外して無効にしてください。削除は「元に戻す」で戻せます。";
            var confirmed = ConfirmTrackDeletion != null
                ? ConfirmTrackDeletion(message)
                : EditorUtility.DisplayDialog("トラックを削除", message, "削除", "キャンセル");
            if (!confirmed) return;
            ApplyChange(() => _controller.RemoveAppearanceTrack(index));
        }

        private void BuildNewTrackSection()
        {
            var caption = new Label("トラックを足す");
            caption.AddToClassList("vlat-row-caption");
            _buildTarget.Add(caption);
            if (_preview == null || !_preview.HasAvatar)
            {
                AddNote("VRM を開くと、プレビューのパーツから対象を選べます。");
                return;
            }
            var targets = _preview.VertexTargets;
            var names = new List<string>();
            for (var i = 0; i < targets.Count; i++) names.Add(targets[i].Renderer.name);
            if (_newTargetIndex < 0 || _newTargetIndex >= targets.Count) _newTargetIndex = targets.Count == 0 ? -1 : 0;
            if (_newTargetIndex < 0) { AddNote("このアバターにはパーツがありません。"); return; }
            var target = new DropdownField("パーツ", names, _newTargetIndex) { name = "appearance-new-target" };
            target.RegisterValueChangedCallback(_ => { _newTargetIndex = target.index; _newTargetSlot = 0; _newProperty = string.Empty; RefreshAll(); });
            _buildTarget.Add(target);
            var materials = OriginalMaterials(targets[_newTargetIndex].Renderer);
            var slots = new List<string>();
            if (_activeModule == VlatEditorModule.Visibility) slots.Add("パーツ全体");
            for (var s = 0; s < materials.Length; s++) slots.Add(s + ": " + (materials[s] == null ? "(なし)" : materials[s].name));
            var offset = _activeModule == VlatEditorModule.Visibility ? 1 : 0;
            var slotIndex = Mathf.Clamp(_newTargetSlot + offset, 0, slots.Count - 1);
            var slot = new DropdownField("Material", slots, slotIndex) { name = "appearance-new-slot" };
            slot.RegisterValueChangedCallback(_ => { _newTargetSlot = slot.index - offset; _newProperty = string.Empty; RefreshAll(); });
            _buildTarget.Add(slot);
            var kind = KindFor(_activeModule);
            if (IsSemanticModule(_activeModule))
            {
                var material = _newTargetSlot >= 0 && _newTargetSlot < materials.Length ? materials[_newTargetSlot] : null;
                BuildSemanticNewTrack(material, targets[_newTargetIndex]);
                return;
            }
            if (_activeModule == VlatEditorModule.Material)
            {
                var material = _newTargetSlot >= 0 && _newTargetSlot < materials.Length ? materials[_newTargetSlot] : null;
                var properties = PropertyChoices(material, false);
                if (properties.Count == 0)
                {
                    AddNote("このMaterialには操作できる色・数値・ベクトルのプロパティがありません。");
                    return;
                }
                if (!properties.Exists(p => p.Name == _newProperty)) _newProperty = properties[0].Name;
                var labels = properties.ConvertAll(p => p.Label);
                var property = new DropdownField("プロパティ", labels, properties.FindIndex(p => p.Name == _newProperty)) { name = "appearance-new-property" };
                property.RegisterValueChangedCallback(_ => { _newProperty = properties[property.index].Name; RefreshAll(); });
                _buildTarget.Add(property);
                kind = properties.Find(p => p.Name == _newProperty).Kind;
                var blends = new List<string> { "掛ける（multiply）", "足す（add）", "置き換える（override）" };
                var blendValues = new[] { AppearanceBlendModes.Multiply, AppearanceBlendModes.Add, AppearanceBlendModes.Override };
                var blend = new DropdownField("合成", blends, Math.Max(0, Array.IndexOf(blendValues, _newBlend))) { name = "appearance-new-blend",
                    tooltip = "掛ける: 元の値×キーの値（中立1）／足す: 元の値＋キーの値（中立0）／置き換える: キーの値（1つの対象に1本まで）。" };
                blend.RegisterValueChangedCallback(_ => _newBlend = blendValues[blend.index]);
                _buildTarget.Add(blend);
            }
            var yaw = Math.Round(_preview.GetViewState(VlatPreviewView.Main).Yaw);
            var add = new Button(() =>
            {
                var t = _preview.VertexTargets[_newTargetIndex];
                var index = -1;
                ApplyChange(() =>
                {
                    index = _controller.AddAppearanceTrack(kind, _preview.AvatarRoot, t.Renderer, _newTargetSlot,
                        _newProperty, _newBlend, yaw, t.SourceMesh);
                    return index >= 0;
                });
                if (index >= 0) SelectTrack(index);
            }) { text = "＋ " + FormatYaw(yaw) + " にキーのあるトラックを足す", name = "appearance-add-track" };
            add.AddToClassList("vlat-primary");
            _buildTarget.Add(add);
            AddNote("キーの値は中立（見た目が変わらない値）から始まります。");
        }

        private void BuildTrackDetails(int index)
        {
            var track = _controller.Document.AppearanceTracks[index];
            AddHeading("「" + VlatEditorDocumentController.DisplayName(track) + "」");
            AddDelayedText("名前", track.Name, value => ApplyChange(() => _controller.UpdateAppearanceTrack(index, value, track.SupportStart, track.SupportEnd)));
            AddNote("対象: " + TargetLabel(track) + (AppearanceTrackKinds.HasProperty(track.Kind) ? " / " + BlendLabel(track.Blend) : string.Empty));
            AddTrackRuntimeNote(track);
            var support = SupportFor(index);
            if (support != null)
            {
                var note = new Label("このMaterialでの再現度: " + SupportLabel(support.Level) + "（" + support.Message + "）") { name = "appearance-support" };
                note.AddToClassList(support.Level == AppearanceSupportLevel.Exact ? "vlat-note" : "vlat-message-warning");
                _buildTarget.Add(note);
            }
            AddDelayedDouble("効き始め", track.SupportStart, value => ApplyChange(() => _controller.UpdateAppearanceTrack(index, track.Name, value, track.SupportEnd)));
            AddDelayedDouble("効き終わり", track.SupportEnd, value => ApplyChange(() => _controller.UpdateAppearanceTrack(index, track.Name, track.SupportStart, value)));
            BuildAppearancePitchSection(index, track);
            var caption = new Label(track.UsesPitch ? "キー（この段: " + VlatEditorDocumentController.FormatPitch(LevelPitch(track, ActiveAppearanceLevel(track))) + "。レールのひし形でも選べます）"
                : "キー（レールのひし形でも選べます）");
            caption.AddToClassList("vlat-row-caption");
            _buildTarget.Add(caption);
            for (var k = 0; k < track.Keys.Count; k++)
                if (!track.UsesPitch || k / VlatEditorDocumentController.Columns(track) == ActiveAppearanceLevel(track)) _buildTarget.Add(BuildKeyRow(index, track, k));
        }

        private VisualElement BuildKeyRow(int index, VlatAuthoringAppearanceTrack track, int k)
        {
            var key = track.Keys[k];
            var row = new VisualElement { name = "appearance-key-" + k };
            row.AddToClassList("vlat-options-subgroup");
            row.EnableInClassList("vlat-choice-selected", k == _selectedTrackKey);
            var yaw = new DoubleField("角度") { value = key.Yaw, isDelayed = true, name = "appearance-key-yaw-" + k };
            yaw.RegisterValueChangedCallback(evt => ApplyChange(() => _controller.UpdateAppearanceKey(index, k, evt.newValue, key.Value) >= 0));
            row.Add(yaw);
            row.Add(BuildValueField(track, key, value => ApplyChange(() => _controller.UpdateAppearanceKey(index, k, key.Yaw, value) >= 0)));
            if (key.Pitch.HasValue) row.Add(new Label("高さ: " + VlatEditorDocumentController.FormatPitch(key.Pitch.Value)) { name = "appearance-key-pitch-" + k });
            var buttons = new VisualElement();
            buttons.AddToClassList("vlat-row");
            var view = new Button(() => { _selectedTrackKey = k; _preview.SetAngles(VlatPreviewView.Main, (float)key.Yaw, key.Pitch.HasValue ? (float)key.Pitch.Value : _previewPitch.value); RefreshAll(); })
                { text = "この角度で見る", name = "appearance-key-view-" + k };
            buttons.Add(view);
            var remove = new Button(() => ApplyChange(() => _controller.RemoveAppearanceKey(index, k))) { text = "キーを消す", name = "appearance-key-remove-" + k };
            remove.SetEnabled(track.Keys.Count > 1);
            buttons.Add(remove);
            row.Add(buttons);
            return row;
        }

        private VisualElement BuildValueField(VlatAuthoringAppearanceTrack track, VlatAuthoringAppearanceKey key, Action<double[]> changed)
        {
            var v = key.Value;
            switch (track.Kind)
            {
                case AppearanceTrackKinds.Texture:
                    return BuildTextureValueField(track, key, changed);
                case AppearanceTrackKinds.RenderQueue:
                {
                    var field = new IntegerField("Render Queueに足す数") { value = v.Count > 0 ? (int)Math.Round(v[0]) : 0, isDelayed = true, name = "appearance-key-value",
                        tooltip = "元のRender Queueに足す整数（−5000〜5000）。不透明のMaterialでは前後は深度テストで決まるため、見た目はほとんど変わりません。" };
                    field.RegisterValueChangedCallback(evt => changed(new[] { (double)evt.newValue }));
                    return field;
                }
                case AppearanceTrackKinds.Visibility:
                {
                    var field = new Toggle("表示する") { value = v.Count > 0 && v[0] >= 0.5, name = "appearance-key-value" };
                    field.RegisterValueChangedCallback(evt => changed(new[] { evt.newValue ? 1d : 0d }));
                    return field;
                }
                case AppearanceTrackKinds.Opacity:
                {
                    var field = new Slider("不透明度", 0, 1) { value = (float)(v.Count > 0 ? v[0] : 1), showInputField = true, name = "appearance-key-value" };
                    field.RegisterCallback<PointerCaptureOutEvent>(_ => changed(new[] { (double)field.value }));
                    field.Q<FloatField>()?.RegisterCallback<FocusOutEvent>(_ => changed(new[] { (double)field.value }));
                    return field;
                }
                case AppearanceTrackKinds.Color:
                {
                    var field = new ColorField("色") { value = new Color((float)v[0], (float)v[1], (float)v[2], (float)v[3]), showAlpha = true,
                        hdr = track.Blend != AppearanceBlendModes.Override, name = "appearance-key-value" };
                    field.RegisterValueChangedCallback(evt => changed(new double[] { evt.newValue.r, evt.newValue.g, evt.newValue.b, evt.newValue.a }));
                    return field;
                }
                case AppearanceTrackKinds.Vector:
                {
                    var field = new Vector4Field("値") { value = new Vector4((float)v[0], (float)v[1], (float)v[2], (float)v[3]), name = "appearance-key-value" };
                    field.RegisterValueChangedCallback(evt => changed(new double[] { evt.newValue.x, evt.newValue.y, evt.newValue.z, evt.newValue.w }));
                    return field;
                }
                default:
                {
                    var field = new DoubleField("値") { value = v.Count > 0 ? v[0] : 0, isDelayed = true, name = "appearance-key-value" };
                    field.RegisterValueChangedCallback(evt => changed(new[] { evt.newValue }));
                    return field;
                }
            }
        }

        // 角度レールを選んだトラックのキーと効く範囲に切り替える。
        private bool RefreshAppearanceRail()
        {
            if (!IsAppearanceContext) return false;
            var index = SelectedTrackIndex();
            _railKeys.Clear();
            _railShapes.Clear();
            VlatAuthoringAppearanceTrack track = index < 0 ? null : _controller.Document.AppearanceTracks[index];
            if (track != null)
            {
                var neutral = VlatAuthoringAppearanceTrack.NeutralValue(track.Kind, track.Blend);
                foreach (var key in RailKeys(track))
                {
                    _railKeys.Add(key.Yaw);
                    var changed = key.Value.Count != neutral.Length;
                    for (var c = 0; !changed && c < neutral.Length; c++) changed = key.Value[c] != neutral[c];
                    _railShapes.Add(changed);
                }
            }
            var main = _preview == null ? 0f : _preview.GetViewState(VlatPreviewView.Main).Yaw;
            var a = _preview == null ? 45f : _preview.GetViewState(VlatPreviewView.SubA).Yaw;
            var b = _preview == null ? 90f : _preview.GetViewState(VlatPreviewView.SubB).Yaw;
            _rail.SetState(_railKeys, _railShapes, track == null ? -1 : AppearanceKeyToRail(track, _selectedTrackKey), track != null,
                track?.SupportStart ?? 0, track?.SupportEnd ?? 0, main, a, b, CompareViewsVisible, track != null);
            var display = track != null ? DisplayStyle.Flex : DisplayStyle.None;
            _addKeyButton.style.display = display;
            _removeKeyButton.style.display = display;
            if (track == null) return true;
            var yaw = Math.Round(main);
            var inside = yaw > track.SupportStart && yaw < track.SupportEnd;
            foreach (var key in track.Keys) if (Math.Abs(key.Yaw - yaw) < 0.5) inside = false;
            var levels = track.UsesPitch ? track.Keys.Count / VlatEditorDocumentController.Columns(track) : 1;
            _addKeyButton.SetEnabled(inside && track.Keys.Count + levels <= VLat.Core.Validation.VlatValidator.MaximumKeyformKeys);
            _addKeyButton.text = "＋ " + FormatYaw(yaw) + " にキーを足す";
            _addKeyButton.tooltip = inside ? "今の角度に、今の見た目と同じ値のキーを足します。" : "効く範囲の内側で、キーのない角度にしてください。";
            _removeKeyButton.SetEnabled(_selectedTrackKey >= 0 && track.Keys.Count > 1);
            _removeKeyButton.tooltip = "選んでいるキーを消します。元に戻すで戻せます。";
            return true;
        }

        private bool AppearanceKeyClicked(int key, bool moveCamera)
        {
            if (!IsAppearanceContext) return false;
            var index = SelectedTrackIndex();
            if (index < 0) return true;
            var track = _controller.Document.AppearanceTracks[index];
            key = RailToAppearanceKey(track, key);
            if (key < 0 || key >= track.Keys.Count) return true;
            _selectedTrackKey = key;
            if (moveCamera && _preview != null)
                _preview.SetAngles(VlatPreviewView.Main, (float)track.Keys[key].Yaw, track.Keys[key].Pitch.HasValue ? (float)track.Keys[key].Pitch.Value : _previewPitch.value);
            RefreshAll();
            return true;
        }

        private bool AppearanceKeyMoved(int key, double yaw)
        {
            if (!IsAppearanceContext) return false;
            var index = SelectedTrackIndex();
            if (index < 0) return true;
            var track = _controller.Document.AppearanceTracks[index];
            key = RailToAppearanceKey(track, key);
            if (key < 0) return true;
            var moved = -1;
            ApplyChange(() => (moved = _controller.UpdateAppearanceKey(index, key, yaw, track.Keys[key].Value)) >= 0);
            if (moved >= 0) _selectedTrackKey = moved;
            return true;
        }

        private bool AddAppearanceKeyAtCurrentAngle()
        {
            if (!IsAppearanceContext) return false;
            var index = SelectedTrackIndex();
            if (index < 0) return true;
            var yaw = Math.Round(_preview.GetViewState(VlatPreviewView.Main).Yaw);
            var value = CurrentTrackValue(index, yaw);
            var track = _controller.Document.AppearanceTracks[index];
            var overrideBase = track.Blend == AppearanceBlendModes.Override ? MaterialBase(track) : null;
            var added = -1;
            ApplyChange(() => (added = _controller.AddAppearanceKey(index, yaw, value, overrideBase)) >= 0);
            if (added >= 0) { _selectedTrackKey = added; RefreshAll(); }
            return true;
        }

        private bool RemoveSelectedAppearanceKey()
        {
            if (!IsAppearanceContext) return false;
            var index = SelectedTrackIndex();
            if (index >= 0 && _selectedTrackKey >= 0) ApplyChange(() => _controller.RemoveAppearanceKey(index, _selectedTrackKey));
            return true;
        }

        private bool StepAppearanceKey(int direction)
        {
            if (!IsAppearanceContext) return false;
            var index = SelectedTrackIndex();
            if (index < 0) return true;
            var track = _controller.Document.AppearanceTracks[index];
            var count = RailKeys(track).Count;
            if (count == 0) return true;
            var current = AppearanceKeyToRail(track, _selectedTrackKey);
            AppearanceKeyClicked(Mathf.Clamp(current < 0 ? 0 : current + direction, 0, count - 1), true);
            return true;
        }

        // 新しいキーは今の角度での値（中立で埋めた補間値）から始め、足しただけでは見た目を変えない。
        private double[] CurrentTrackValue(int index, double yaw)
        {
            var track = _controller.Document.AppearanceTracks[index];
            var immutable = track.ToImmutable();
            var evaluator = new VLat.Core.Evaluation.AppearanceEvaluator(new[] { immutable });
            evaluator.Evaluate(yaw, track.UsesPitch ? LevelPitch(track, ActiveAppearanceLevel(track)) : 0);
            var value = new double[Math.Max(1, AppearanceTrackKinds.Components(track.Kind))];
            var baseValue = VlatAuthoringAppearanceTrack.NeutralValue(track.Kind, track.Blend);
            if (track.Blend == AppearanceBlendModes.Override) baseValue = MaterialBase(track) ?? baseValue;
            evaluator.GetTrackValue(0, baseValue, value);
            if (track.Kind == AppearanceTrackKinds.Visibility) value[0] = value[0] >= 0.5 ? 1 : 0;
            if (track.Kind == AppearanceTrackKinds.Opacity) value[0] = Math.Min(1, Math.Max(0, value[0]));
            return value;
        }

        private double[] MaterialBase(VlatAuthoringAppearanceTrack track)
        {
            var renderer = FindPreviewRenderer(track);
            if (renderer == null) return null;
            var materials = OriginalMaterials(renderer);
            if (track.MaterialSlot < 0 || track.MaterialSlot >= materials.Length || materials[track.MaterialSlot] == null) return null;
            var material = materials[track.MaterialSlot];
            var property = track.Property;
            if (!string.IsNullOrEmpty(track.Semantic))
                property = KakudollShaderProfiles.Resolve(material, track.Semantic, out var binding, out _) ? binding.Property : null;
            if (string.IsNullOrEmpty(property) || !material.HasProperty(property) || track.Kind == AppearanceTrackKinds.Texture) return null;
            switch (track.Kind)
            {
                case AppearanceTrackKinds.Color: { var c = material.GetColor(property); return new double[] { c.r, c.g, c.b, c.a }; }
                case AppearanceTrackKinds.Vector: { var v = material.GetVector(property); return new double[] { v.x, v.y, v.z, v.w }; }
                default: return new double[] { material.GetFloat(property) };
            }
        }

        private Renderer FindPreviewRenderer(VlatAuthoringAppearanceTrack track)
        {
            if (_preview == null || track.MeshBinding < 0 || track.MeshBinding >= _controller.Document.Metadata.MeshBindings.Count) return null;
            var path = _controller.Document.Metadata.MeshBindings[track.MeshBinding].HierarchyPath;
            foreach (var target in _preview.VertexTargets) if (target.HierarchyPath == path) return target.Renderer;
            return null;
        }

        // Previewの外観適用でslotが差し替わっていても、元のMaterialを返す。
        private Material[] OriginalMaterials(Renderer renderer)
        {
            var materials = renderer.sharedMaterials;
            var path = UniVrmAdapter.GetRelativeHierarchyPath(_preview.AvatarRoot.transform, renderer.transform);
            foreach (var binding in _controller.Document.Metadata.MeshBindings)
            {
                if (binding == null || binding.HierarchyPath != path) continue;
                foreach (var slot in binding.Materials)
                    if (slot.Slot < materials.Length && materials[slot.Slot] != null && materials[slot.Slot].shader != null &&
                        materials[slot.Slot].shader.name == VlatAppearanceBinder.HiddenShaderName)
                        materials[slot.Slot] = FindMaterialByName(slot.MaterialName) ?? materials[slot.Slot];
            }
            return materials;
        }

        private static Material FindMaterialByName(string name)
        {
            foreach (var material in Resources.FindObjectsOfTypeAll<Material>()) if (material.name == name) return material;
            return null;
        }

        private AppearanceChannelSupport SupportFor(int trackIndex)
        {
            var evaluator = _preview?.AppearanceEvaluator;
            if (evaluator == null || trackIndex >= evaluator.TrackCount) return null;
            var channel = evaluator.GetTrackChannel(trackIndex);
            foreach (var support in _preview.AppearanceSupport) if (support.Channel == channel) return support;
            return null;
        }

        private string TargetLabel(VlatAuthoringAppearanceTrack track)
        {
            var bindings = _controller.Document.Metadata.MeshBindings;
            var name = track.MeshBinding >= 0 && track.MeshBinding < bindings.Count && bindings[track.MeshBinding] != null
                ? bindings[track.MeshBinding].HierarchyPath : "(未設定)";
            var slot = track.MaterialSlot < 0 ? "全体" : "slot " + track.MaterialSlot;
            return name + " / " + slot + (string.IsNullOrEmpty(track.Semantic) ? string.Empty : " / " + SemanticLabel(track.Semantic)) +
                (string.IsNullOrEmpty(track.Property) ? string.Empty : " / " + track.Property);
        }

        private static string BlendLabel(string blend) =>
            blend == AppearanceBlendModes.Override ? "置き換える" : blend == AppearanceBlendModes.Add ? "足す" :
            blend == AppearanceBlendModes.Switch ? "切り替える" : blend == AppearanceBlendModes.Crossfade ? "混ぜる" : "掛ける";

        private static string SupportLabel(AppearanceSupportLevel level)
        {
            switch (level)
            {
                case AppearanceSupportLevel.Exact: return "そのまま再現";
                case AppearanceSupportLevel.Approximate: return "近似";
                case AppearanceSupportLevel.Different: return "見た目が変わらない";
                default: return "未対応";
            }
        }

        private static string KindFor(VlatEditorModule module)
        {
            switch (module)
            {
                case VlatEditorModule.Visibility: return AppearanceTrackKinds.Visibility;
                case VlatEditorModule.Opacity: return AppearanceTrackKinds.Opacity;
                case VlatEditorModule.Texture: return AppearanceTrackKinds.Texture;
                case VlatEditorModule.RenderState: return AppearanceTrackKinds.RenderQueue;
                default: return AppearanceTrackKinds.Float;
            }
        }

        private sealed class PropertyChoice
        {
            internal string Name;
            internal string Label;
            internal string Kind;
        }

        private static List<PropertyChoice> PropertyChoices(Material material, bool outlineOnly)
        {
            var result = new List<PropertyChoice>();
            if (material == null || material.shader == null) return result;
            var shader = material.shader;
            for (var i = 0; i < shader.GetPropertyCount(); i++)
            {
                if ((shader.GetPropertyFlags(i) & ShaderPropertyFlags.HideInInspector) != 0) continue;
                var name = shader.GetPropertyName(i);
                if (outlineOnly && name.IndexOf("outline", StringComparison.OrdinalIgnoreCase) < 0) continue;
                string kind;
                switch (shader.GetPropertyType(i))
                {
                    case ShaderPropertyType.Color: kind = AppearanceTrackKinds.Color; break;
                    case ShaderPropertyType.Vector: kind = AppearanceTrackKinds.Vector; break;
                    case ShaderPropertyType.Float:
                    case ShaderPropertyType.Range: kind = AppearanceTrackKinds.Float; break;
                    default: continue;
                }
                result.Add(new PropertyChoice { Name = name, Kind = kind, Label = shader.GetPropertyDescription(i) + " (" + name + ")" });
            }
            return result;
        }
    }
}
