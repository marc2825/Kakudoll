using System;
using System.Collections.Generic;
using UnityEngine;
using VLat.Core.Model;

namespace VLat.Editor.Authoring
{
    // 外観トラック（v0.3）の編集用データ。Documentの直列化を共有し、Undo・Recoveryはそのまま働く。
    // enabledは保存する設定。Editorでの表示・非表示（モジュールの表示）と比較用の一時無効化はここに入れない。
    [Serializable]
    internal sealed class VlatAuthoringAppearanceKey
    {
        [SerializeField, HideInInspector] private string _editorIdentity = VlatAuthoringIdentity.NewIdentity();
        [SerializeField] private double _yaw;
        [SerializeField] private bool _hasPitch;
        [SerializeField] private double _pitch;
        [SerializeField] private List<double> _value = new List<double>();

        internal string EditorIdentity => VlatAuthoringIdentity.Ensure(ref _editorIdentity);
        internal double Yaw { get => _yaw; set => _yaw = value; }
        // v0.4のPitchの格子のキー。Yawだけのトラックではnull。
        internal double? Pitch
        {
            get => _hasPitch ? _pitch : (double?)null;
            set { _hasPitch = value.HasValue; _pitch = value ?? 0; }
        }
        internal List<double> Value => _value;

        /// <summary>複製します。keepIdentity: 1対1の置き換え（トラックの丸ごとの差し替え）ならEditor内のidentityを引き継ぐ。新しいキーには使わない。</summary>
        internal VlatAuthoringAppearanceKey Copy(bool keepIdentity = false)
        {
            var copy = new VlatAuthoringAppearanceKey { Yaw = _yaw, Pitch = Pitch };
            copy._value.AddRange(_value);
            if (keepIdentity) copy._editorIdentity = EditorIdentity;
            return copy;
        }
    }

    [Serializable]
    internal sealed class VlatAuthoringAppearanceTrack
    {
        [SerializeField, HideInInspector] private string _editorIdentity = VlatAuthoringIdentity.NewIdentity();
        [SerializeField] private string _id = string.Empty;
        [SerializeField] private string _name = string.Empty;
        [SerializeField] private string _kind = AppearanceTrackKinds.Visibility;
        [SerializeField] private bool _enabled = true;
        [SerializeField] private int _meshBinding = -1;
        [SerializeField] private int _materialSlot;
        [SerializeField] private string _property = string.Empty;
        [SerializeField] private string _blend = string.Empty;
        // v0.4: Shaderに依存しない意味（propertyの代わり）。空文字列ならproperty。
        [SerializeField] private string _semantic = string.Empty;
        [SerializeField] private bool _hasPitchSupport;
        [SerializeField] private double _pitchSupportStart = -60;
        [SerializeField] private double _pitchSupportEnd = 60;
        [SerializeField] private string _interpolation = "yaw-smoothstep";
        [SerializeField] private double _supportStart = -120;
        [SerializeField] private double _supportEnd = 120;
        [SerializeField] private List<VlatAuthoringAppearanceKey> _keys = new List<VlatAuthoringAppearanceKey>();

        internal string EditorIdentity => VlatAuthoringIdentity.Ensure(ref _editorIdentity);

        /// <summary>1対1で置き換える複製に、元のEditor内のidentity（Windowの選択の基準）を引き継ぎます。</summary>
        internal void AdoptIdentity(string identity)
        {
            if (!string.IsNullOrEmpty(identity)) _editorIdentity = identity;
        }

        internal string Id { get => _id; set => _id = value; }
        internal string Name { get => _name; set => _name = value; }
        internal string Kind { get => _kind; set => _kind = value; }
        internal bool Enabled { get => _enabled; set => _enabled = value; }
        internal int MeshBinding { get => _meshBinding; set => _meshBinding = value; }
        internal int MaterialSlot { get => _materialSlot; set => _materialSlot = value; }
        // Color・Float・Vector以外では空文字列（保存時はnull）。
        internal string Property { get => _property; set => _property = value ?? string.Empty; }
        internal string Blend { get => _blend; set => _blend = value ?? string.Empty; }
        internal string Semantic { get => _semantic; set => _semantic = value ?? string.Empty; }
        internal double? PitchSupportStart
        {
            get => _hasPitchSupport ? _pitchSupportStart : (double?)null;
            set { _hasPitchSupport = value.HasValue; if (value.HasValue) _pitchSupportStart = value.Value; }
        }
        internal double? PitchSupportEnd
        {
            get => _hasPitchSupport ? _pitchSupportEnd : (double?)null;
            set { _hasPitchSupport = value.HasValue; if (value.HasValue) _pitchSupportEnd = value.Value; }
        }
        internal bool UsesPitch => _interpolation == ViewInterpolations.YawPitch;

        // 格子のキーはPitchの段ごと（Pitch昇順）にYaw昇順。Yawだけならyaw昇順（従来どおり）。
        internal void SortKeys() => _keys.Sort((a, b) =>
        {
            var pitch = (a.Pitch ?? 0).CompareTo(b.Pitch ?? 0);
            return pitch != 0 ? pitch : a.Yaw.CompareTo(b.Yaw);
        });
        internal string Interpolation { get => _interpolation; set => _interpolation = value; }
        internal double SupportStart { get => _supportStart; set => _supportStart = value; }
        internal double SupportEnd { get => _supportEnd; set => _supportEnd = value; }
        internal List<VlatAuthoringAppearanceKey> Keys => _keys;

        internal AppearanceTrack ToImmutable()
        {
            var keys = new AppearanceKey[_keys.Count];
            for (var k = 0; k < keys.Length; k++)
                keys[k] = _keys[k] == null ? null : new AppearanceKey(_keys[k].Yaw, _keys[k].Value, _keys[k].Pitch);
            var hasProperty = AppearanceTrackKinds.HasProperty(_kind);
            var semantic = string.IsNullOrEmpty(_semantic) ? null : _semantic;
            return new AppearanceTrack(_id, string.IsNullOrEmpty(_name) ? null : _name, _kind, _enabled,
                new AppearanceTarget(_meshBinding, _materialSlot),
                hasProperty && semantic == null ? _property : null, hasProperty ? _blend : null,
                _interpolation, _supportStart, _supportEnd, keys, semantic, PitchSupportStart, PitchSupportEnd);
        }

        internal static VlatAuthoringAppearanceTrack FromImmutable(AppearanceTrack source)
        {
            var track = new VlatAuthoringAppearanceTrack
            {
                Id = source.Id, Name = source.Name ?? string.Empty, Kind = source.Kind, Enabled = source.Enabled,
                MeshBinding = source.Target.MeshBinding, MaterialSlot = source.Target.MaterialSlot,
                Property = source.Property, Blend = source.Blend, Interpolation = source.Interpolation,
                SupportStart = source.SupportStart, SupportEnd = source.SupportEnd, Semantic = source.Semantic,
            };
            if (source.PitchSupportStart.HasValue) track.PitchSupportStart = source.PitchSupportStart;
            if (source.PitchSupportEnd.HasValue) track.PitchSupportEnd = source.PitchSupportEnd;
            foreach (var key in source.Keys)
            {
                var copy = new VlatAuthoringAppearanceKey { Yaw = key.Yaw, Pitch = key.Pitch };
                copy.Value.AddRange(key.Value);
                track.Keys.Add(copy);
            }
            return track;
        }

        // 種類ごとの中立値（visibility・opacity=1、multiply=1、add=0、override=0、texture=-1（元のテクスチャ）、renderQueue=0）。
        // 新しいキーの初期値に使う。
        internal static double[] NeutralValue(string kind, string blend)
        {
            var components = AppearanceTrackKinds.Components(kind);
            var value = new double[Math.Max(components, 0)];
            if (kind == AppearanceTrackKinds.Texture) { if (value.Length > 0) value[0] = -1; return value; }
            if (kind == AppearanceTrackKinds.RenderQueue) return value;
            var one = !AppearanceTrackKinds.HasProperty(kind) || blend == AppearanceBlendModes.Multiply;
            for (var c = 0; c < value.Length; c++) value[c] = one ? 1d : 0d;
            return value;
        }
    }
}
