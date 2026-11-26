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
        [SerializeField] private List<double> _value = new List<double>();

        internal string EditorIdentity => VlatAuthoringIdentity.Ensure(ref _editorIdentity);
        internal double Yaw { get => _yaw; set => _yaw = value; }
        internal List<double> Value => _value;

        internal VlatAuthoringAppearanceKey Copy()
        {
            var copy = new VlatAuthoringAppearanceKey { Yaw = _yaw };
            copy._value.AddRange(_value);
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
        [SerializeField] private string _interpolation = "yaw-smoothstep";
        [SerializeField] private double _supportStart = -120;
        [SerializeField] private double _supportEnd = 120;
        [SerializeField] private List<VlatAuthoringAppearanceKey> _keys = new List<VlatAuthoringAppearanceKey>();

        internal string EditorIdentity => VlatAuthoringIdentity.Ensure(ref _editorIdentity);
        internal string Id { get => _id; set => _id = value; }
        internal string Name { get => _name; set => _name = value; }
        internal string Kind { get => _kind; set => _kind = value; }
        internal bool Enabled { get => _enabled; set => _enabled = value; }
        internal int MeshBinding { get => _meshBinding; set => _meshBinding = value; }
        internal int MaterialSlot { get => _materialSlot; set => _materialSlot = value; }
        // Color・Float・Vector以外では空文字列（保存時はnull）。
        internal string Property { get => _property; set => _property = value ?? string.Empty; }
        internal string Blend { get => _blend; set => _blend = value ?? string.Empty; }
        internal string Interpolation { get => _interpolation; set => _interpolation = value; }
        internal double SupportStart { get => _supportStart; set => _supportStart = value; }
        internal double SupportEnd { get => _supportEnd; set => _supportEnd = value; }
        internal List<VlatAuthoringAppearanceKey> Keys => _keys;

        internal AppearanceTrack ToImmutable()
        {
            var keys = new AppearanceKey[_keys.Count];
            for (var k = 0; k < keys.Length; k++)
                keys[k] = _keys[k] == null ? null : new AppearanceKey(_keys[k].Yaw, _keys[k].Value);
            var hasProperty = AppearanceTrackKinds.HasProperty(_kind);
            return new AppearanceTrack(_id, string.IsNullOrEmpty(_name) ? null : _name, _kind, _enabled,
                new AppearanceTarget(_meshBinding, _materialSlot),
                hasProperty ? _property : null, hasProperty ? _blend : null,
                _interpolation, _supportStart, _supportEnd, keys);
        }

        internal static VlatAuthoringAppearanceTrack FromImmutable(AppearanceTrack source)
        {
            var track = new VlatAuthoringAppearanceTrack
            {
                Id = source.Id, Name = source.Name ?? string.Empty, Kind = source.Kind, Enabled = source.Enabled,
                MeshBinding = source.Target.MeshBinding, MaterialSlot = source.Target.MaterialSlot,
                Property = source.Property, Blend = source.Blend, Interpolation = source.Interpolation,
                SupportStart = source.SupportStart, SupportEnd = source.SupportEnd,
            };
            foreach (var key in source.Keys)
            {
                var copy = new VlatAuthoringAppearanceKey { Yaw = key.Yaw };
                copy.Value.AddRange(key.Value);
                track.Keys.Add(copy);
            }
            return track;
        }

        // 種類ごとの中立値（visibility・opacity=1、multiply=1、add=0、override=0）。新しいキーの初期値に使う。
        internal static double[] NeutralValue(string kind, string blend)
        {
            var components = AppearanceTrackKinds.Components(kind);
            var value = new double[Math.Max(components, 0)];
            var one = !AppearanceTrackKinds.HasProperty(kind) || blend == AppearanceBlendModes.Multiply;
            for (var c = 0; c < value.Length; c++) value[c] = one ? 1d : 0d;
            return value;
        }
    }
}
