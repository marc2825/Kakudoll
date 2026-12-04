using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using VLat.Core.Evaluation;
using VLat.Core.Model;
using VLat.Core.Validation;

namespace VLat.Editor.Authoring
{
    // v0.4の編集（Pitchの段、意味で指定するトラック、texture・renderQueue、textures、Keyformの法線差分）。
    // どの操作も変更後の内容を検証してから適用し、拒否したらDocumentを変えない。1回の操作は1回の元に戻すで戻る。
    internal sealed partial class VlatEditorDocumentController
    {
        /// <summary>Pitchを使い始めるときの既定の段（見上げ・見下ろし）と支持区間。</summary>
        internal static readonly double[] DefaultPitchLevels = { -45, 45 };
        internal const double DefaultPitchSupportStart = -85;
        internal const double DefaultPitchSupportEnd = 85;

        // ---- 意味・texture・renderQueueのトラック ----

        /// <summary>意味（semantic）で指定するトラックを足します。種類は意味から決まります（輪郭線・陰影・深度オフセット・テクスチャ）。</summary>
        internal int AddSemanticTrack(string semantic, GameObject avatarRoot, Renderer renderer, int materialSlot, string blend,
            double keyYaw, Mesh sourceMesh = null)
        {
            var kind = AppearanceSemantics.KindOf(semantic);
            if (kind == null) return RejectAppearanceIndex("$.appearanceTracks", "未知の意味です: " + semantic);
            if (kind == AppearanceTrackKinds.Visibility) blend = null;
            return AddAppearanceTrack(kind, avatarRoot, renderer, materialSlot, null, blend, keyYaw, sourceMesh, semantic);
        }

        /// <summary>Render Queueのトラック（CPU Runtimeだけ）を足します。</summary>
        internal int AddRenderQueueTrack(GameObject avatarRoot, Renderer renderer, int materialSlot, double keyYaw, Mesh sourceMesh = null) =>
            AddAppearanceTrack(AppearanceTrackKinds.RenderQueue, avatarRoot, renderer, materialSlot, null, null, keyYaw, sourceMesh);

        // ---- textures ----

        /// <summary>
        /// テクスチャを文書のtexturesに加え、その番号を返します。同じファイルが既にあればその番号。
        /// 画像はJSONのフォルダからの相対パスで参照します。フォルダの外にあれば textures/ へ写します（元のファイルは変えません）。
        /// 先に文書を保存しておく必要があります。
        /// </summary>
        internal int RegisterTexture(Texture texture, bool allowCopy = true)
        {
            RequireDocument();
            if (Document.Layers.Count != 0 || Document.Bands.Count != 0)
                return RejectAppearanceIndex("$.textures", "旧形式（v0.1）のファイルにはこの操作でテクスチャを足せません。");
            if (texture == null) return RejectAppearanceIndex("$.textures", "テクスチャを選んでください。");
            var path = SourcePath;
            if (string.IsNullOrEmpty(path))
                return RejectAppearanceIndex("$.textures", "テクスチャを使うには、先にファイルを保存してください（画像はファイルからの相対パスで参照します）。");
            var assetPath = AssetDatabase.GetAssetPath(texture);
            if (string.IsNullOrEmpty(assetPath))
                return RejectAppearanceIndex("$.textures", "プロジェクトの画像ファイル（PNG・JPEG）を選んでください。");
            var extension = Path.GetExtension(assetPath).ToLowerInvariant();
            if (extension != ".png" && extension != ".jpg" && extension != ".jpeg")
                return RejectAppearanceIndex("$.textures", "PNGかJPEGの画像を選んでください（" + extension + " は使えません）。");
            var source = Path.GetFullPath(assetPath);
            var folder = Path.GetDirectoryName(Path.GetFullPath(path));
            string relative;
            if (IsInside(source, folder)) relative = MakeRelative(source, folder);
            else
            {
                if (!allowCopy)
                    return RejectAppearanceIndex("$.textures", "画像がファイルのフォルダの外にあります。textures/ へ写すことを許可してください。");
                var target = Path.Combine(folder, "textures", Path.GetFileName(source));
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                if (File.Exists(target) && !SameFile(source, target))
                    target = Path.Combine(folder, "textures", Path.GetFileNameWithoutExtension(source) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + extension);
                if (!File.Exists(target)) File.Copy(source, target);
                relative = MakeRelative(target, folder);
                AssetDatabase.Refresh();
            }
            for (var i = 0; i < Document.Textures.Count; i++)
                if (Document.Textures[i] != null && !Document.Textures[i].IsEmbedded && Document.Textures[i].Uri == relative)
                    return i;
            var index = VlatAuthoringCommands.AddTexture(Document, new VlatAuthoringTexture { Name = texture.name, Uri = relative });
            CommitChange("テクスチャ「" + texture.name + "」を加えました（" + relative + "）。");
            return index;
        }

        private static bool IsInside(string file, string folder)
        {
            var f = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(file).StartsWith(f, StringComparison.OrdinalIgnoreCase);
        }

        private static string MakeRelative(string file, string folder)
        {
            var f = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(file).Substring(f.Length).Replace('\\', '/');
        }

        private static bool SameFile(string a, string b)
        {
            var x = File.ReadAllBytes(a);
            var y = File.ReadAllBytes(b);
            if (x.Length != y.Length) return false;
            for (var i = 0; i < x.Length; i++) if (x[i] != y[i]) return false;
            return true;
        }

        // ---- 外観トラックのPitch ----

        /// <summary>
        /// Yawだけのトラックを、Pitchの格子（既定は−45°と45°の2段、同じ値）にします。2段の間の見た目は変わらず、極の近くで元の見た目へ戻ります。
        /// </summary>
        internal bool EnableAppearancePitch(int index, IReadOnlyList<double> levels = null, double start = DefaultPitchSupportStart,
            double end = DefaultPitchSupportEnd)
        {
            var track = GetAppearanceTrack(index);
            if (track.UsesPitch) return CompleteUnchanged();
            levels ??= DefaultPitchLevels;
            if (!VlatAuthoringCommands.IsGridKeyCountAllowed(track.Keys.Count, levels.Count))
                return RejectAppearance("$.appearanceTracks[" + index + "].keys", "キーの総数（Yawの列 × Pitchの段）は16まで、段は4つまでです。");
            var candidate = Clone(track);
            candidate.Interpolation = ViewInterpolations.IsLinear(candidate.Interpolation) ? ViewInterpolations.YawPitchLinear : ViewInterpolations.YawPitch;
            candidate.PitchSupportStart = start;
            candidate.PitchSupportEnd = end;
            candidate.Keys.Clear();
            foreach (var level in levels)
                foreach (var key in track.Keys)
                {
                    var copy = key.Copy();
                    copy.Pitch = level;
                    candidate.Keys.Add(copy);
                }
            candidate.SortKeys();
            if (!ValidateCandidate(candidate, index, null)) return false;
            VlatAuthoringCommands.ReplaceAppearanceTrack(Document, index, candidate, "Use Pitch In Kakudoll Track");
            CommitChange("上下（Pitch）でも変えるようにしました（段 " + string.Join("°・", levels) + "°）。");
            return true;
        }

        /// <summary>格子のトラックをYawだけに戻します。残す段（keepLevel）のキーの値を使います。</summary>
        internal bool DisableAppearancePitch(int index, int keepLevel)
        {
            var track = GetAppearanceTrack(index);
            if (!track.UsesPitch) return CompleteUnchanged();
            var columns = Columns(track);
            var levels = track.Keys.Count / columns;
            if (keepLevel < 0 || keepLevel >= levels) return RejectAppearance("$.appearanceTracks[" + index + "]", "残す段がありません。");
            var candidate = Clone(track);
            candidate.Interpolation = ViewInterpolations.IsLinear(candidate.Interpolation) ? ViewInterpolations.YawLinear : ViewInterpolations.Yaw;
            candidate.PitchSupportStart = null;
            candidate.Keys.Clear();
            for (var i = 0; i < columns; i++)
            {
                var copy = track.Keys[keepLevel * columns + i].Copy();
                copy.Pitch = null;
                candidate.Keys.Add(copy);
            }
            if (!ValidateCandidate(candidate, index, null)) return false;
            VlatAuthoringCommands.ReplaceAppearanceTrack(Document, index, candidate, "Stop Using Pitch In Kakudoll Track");
            CommitChange("上下（Pitch）で変えるのをやめました（Yawだけに戻しました）。");
            return true;
        }

        /// <summary>格子のトラックにPitchの段を足します。値はその高さでの今の見た目（補間値）から始め、足しただけでは見た目を変えません。</summary>
        internal bool AddAppearancePitchLevel(int index, double pitch, IReadOnlyList<double> overrideBase = null)
        {
            var track = GetAppearanceTrack(index);
            if (!track.UsesPitch) return RejectAppearance("$.appearanceTracks[" + index + "]", "先に「上下でも変える」を選んでください。");
            var columns = Columns(track);
            var levels = track.Keys.Count / columns;
            if (!VlatAuthoringCommands.IsGridKeyCountAllowed(columns, levels + 1))
                return RejectAppearance("$.appearanceTracks[" + index + "].keys", "キーの総数（Yawの列 × Pitchの段）は16まで、段は4つまでです。");
            var evaluator = new AppearanceEvaluator(new[] { track.ToImmutable() }, VlatValidator.SumsDiscreteByValue(Document.Metadata.Version));
            var neutral = VlatAuthoringAppearanceTrack.NeutralValue(track.Kind, track.Blend);
            var baseValue = track.Blend == AppearanceBlendModes.Override && overrideBase != null ? overrideBase : neutral;
            var candidate = Clone(track);
            for (var i = 0; i < columns; i++)
            {
                var yaw = track.Keys[i].Yaw;
                evaluator.Evaluate(yaw, pitch);
                var value = new double[Math.Max(1, AppearanceTrackKinds.Components(track.Kind))];
                evaluator.GetTrackValue(0, baseValue, value);
                if (track.Kind == AppearanceTrackKinds.Visibility) value[0] = value[0] >= 0.5 ? 1 : 0;
                var key = new VlatAuthoringAppearanceKey { Yaw = yaw, Pitch = pitch };
                key.Value.AddRange(value);
                candidate.Keys.Add(key);
            }
            candidate.SortKeys();
            if (!ValidateCandidate(candidate, index, null)) return false;
            VlatAuthoringCommands.ReplaceAppearanceTrack(Document, index, candidate, "Add Kakudoll Pitch Level");
            CommitChange(FormatPitch(pitch) + " の段を足しました。");
            return true;
        }

        /// <summary>格子のトラックからPitchの段を消します（最後の段は消せません）。</summary>
        internal bool RemoveAppearancePitchLevel(int index, int level)
        {
            var track = GetAppearanceTrack(index);
            if (!track.UsesPitch) return CompleteUnchanged();
            var columns = Columns(track);
            var levels = track.Keys.Count / columns;
            if (levels <= 1) return RejectAppearance("$.appearanceTracks[" + index + "]", "最後の段は消せません。Yawだけに戻すときは「上下でも変える」を外します。");
            if (level < 0 || level >= levels) return RejectAppearance("$.appearanceTracks[" + index + "]", "その段はありません。");
            var candidate = Clone(track);
            candidate.Keys.RemoveRange(level * columns, columns);
            if (!ValidateCandidate(candidate, index, null)) return false;
            VlatAuthoringCommands.ReplaceAppearanceTrack(Document, index, candidate, "Remove Kakudoll Pitch Level");
            CommitChange("段を消しました。");
            return true;
        }

        /// <summary>格子のトラックのPitchの支持区間を変えます。</summary>
        internal bool UpdateAppearancePitchSupport(int index, double start, double end)
        {
            var track = GetAppearanceTrack(index);
            if (!track.UsesPitch) return CompleteUnchanged();
            if (track.PitchSupportStart == start && track.PitchSupportEnd == end) return CompleteUnchanged();
            var candidate = Clone(track);
            candidate.PitchSupportStart = start;
            candidate.PitchSupportEnd = end;
            if (!ValidateCandidate(candidate, index, null)) return false;
            VlatAuthoringCommands.ReplaceAppearanceTrack(Document, index, candidate, "Edit Kakudoll Pitch Support");
            CommitChange("上下の効く範囲を変えました。");
            return true;
        }

        // 格子のトラック: Yawの列を足す（全段に、その段の今の値で）。
        private int AddAppearanceGridColumn(int index, double yaw, IReadOnlyList<double> overrideBase)
        {
            var track = GetAppearanceTrack(index);
            var columns = Columns(track);
            var levels = track.Keys.Count / columns;
            if (!VlatAuthoringCommands.IsGridKeyCountAllowed(columns + 1, levels))
            {
                RejectAppearance("$.appearanceTracks[" + index + "].keys", "キーの総数（Yawの列 × Pitchの段）は16までです。");
                return -1;
            }
            var evaluator = new AppearanceEvaluator(new[] { track.ToImmutable() }, VlatValidator.SumsDiscreteByValue(Document.Metadata.Version));
            var neutral = VlatAuthoringAppearanceTrack.NeutralValue(track.Kind, track.Blend);
            var baseValue = track.Blend == AppearanceBlendModes.Override && overrideBase != null ? overrideBase : neutral;
            var candidate = Clone(track);
            for (var j = 0; j < levels; j++)
            {
                var pitch = track.Keys[j * columns].Pitch ?? 0;
                evaluator.Evaluate(yaw, pitch);
                var value = new double[Math.Max(1, AppearanceTrackKinds.Components(track.Kind))];
                evaluator.GetTrackValue(0, baseValue, value);
                if (track.Kind == AppearanceTrackKinds.Visibility) value[0] = value[0] >= 0.5 ? 1 : 0;
                var key = new VlatAuthoringAppearanceKey { Yaw = yaw, Pitch = pitch };
                key.Value.AddRange(value);
                candidate.Keys.Add(key);
            }
            candidate.SortKeys();
            if (!ValidateCandidate(candidate, index, null)) return -1;
            VlatAuthoringCommands.ReplaceAppearanceTrack(Document, index, candidate, "Add Kakudoll Appearance Key");
            CommitChange(FormatYaw(yaw) + " に全ての段のキーを足しました。");
            return Document.AppearanceTracks[index].Keys.FindIndex(k => k.Yaw == yaw);
        }

        // 格子のトラック: キーkの列を動かす（全段）か、値だけを変える。
        private int UpdateAppearanceGridKey(int index, int keyIndex, double yaw, IReadOnlyList<double> value)
        {
            var track = GetAppearanceTrack(index);
            var columns = Columns(track);
            var column = keyIndex % columns;
            var oldYaw = track.Keys[keyIndex].Yaw;
            var levelPitch = track.Keys[keyIndex].Pitch;
            var candidate = Clone(track);
            if (yaw != oldYaw)
                for (var j = 0; j * columns < candidate.Keys.Count; j++) candidate.Keys[j * columns + column].Yaw = yaw;
            candidate.Keys[keyIndex].Value.Clear();
            candidate.Keys[keyIndex].Value.AddRange(value);
            candidate.SortKeys();
            if (!ValidateCandidate(candidate, index, null)) return -1;
            VlatAuthoringCommands.ReplaceAppearanceTrack(Document, index, candidate, "Edit Kakudoll Appearance Key");
            CommitChange(yaw != oldYaw ? "キーの列を " + FormatYaw(yaw) + " へ動かしました（全ての段）。" : "キーを変えました。");
            return Document.AppearanceTracks[index].Keys.FindIndex(k => k.Yaw == yaw && k.Pitch == levelPitch);
        }

        private bool RemoveAppearanceGridColumn(int index, int keyIndex)
        {
            var track = GetAppearanceTrack(index);
            var columns = Columns(track);
            if (columns <= 1)
                return RejectAppearance("$.appearanceTracks[" + index + "].keys", "最後の列は消せません。要らなければトラックを削除してください。");
            var column = keyIndex % columns;
            var candidate = Clone(track);
            for (var j = candidate.Keys.Count / columns - 1; j >= 0; j--) candidate.Keys.RemoveAt(j * columns + column);
            if (!ValidateCandidate(candidate, index, null)) return false;
            VlatAuthoringCommands.ReplaceAppearanceTrack(Document, index, candidate, "Remove Kakudoll Appearance Key");
            CommitChange("キーの列を消しました（全ての段）。");
            return true;
        }

        internal static int Columns(VlatAuthoringAppearanceTrack track)
        {
            if (!track.UsesPitch || track.Keys.Count == 0) return Math.Max(1, track.Keys.Count);
            var columns = 0;
            while (columns < track.Keys.Count && track.Keys[columns].Pitch == track.Keys[0].Pitch) columns++;
            return Math.Max(1, columns);
        }

        // ---- KeyformのPitch ----

        /// <summary>Keyformのグループを、Pitchの格子（既定は−45°と45°の2段、同じ差分）にします。2段の間の形は変わりません。</summary>
        internal bool EnableKeyformPitch(int groupIndex, IReadOnlyList<double> levels = null, double start = DefaultPitchSupportStart,
            double end = DefaultPitchSupportEnd)
        {
            var group = GetKeyformGroup(groupIndex);
            if (group.UsesPitch) return CompleteUnchanged();
            levels ??= DefaultPitchLevels;
            if (!VlatAuthoringCommands.IsGridKeyCountAllowed(group.Keys.Count, levels.Count))
                return RejectKeyform("$.keyformGroups[0].keys", "キーの総数（Yawの列 × Pitchの段）は16まで、段は4つまでです。");
            var candidate = CloneGroup(group, includeKeys: false);
            candidate.Interpolation = ViewInterpolations.IsLinear(candidate.Interpolation) ? ViewInterpolations.YawPitchLinear : ViewInterpolations.YawPitch;
            candidate.PitchSupportStart = start;
            candidate.PitchSupportEnd = end;
            foreach (var level in levels)
                foreach (var key in group.Keys) candidate.Keys.Add(CopyKey(key, level));
            candidate.SortKeys();
            if (!ValidateGroupCandidate(candidate)) return false;
            VlatAuthoringCommands.ReplaceKeyformGroup(Document, groupIndex, candidate, "Use Pitch In Kakudoll Keyforms");
            Selection.SelectKeyformGroup(Document.KeyformGroups[groupIndex]);
            CommitChange("形状を上下（Pitch）でも変えるようにしました（段 " + string.Join("°・", levels) + "°）。");
            return true;
        }

        /// <summary>格子のグループをYawだけに戻します（残す段の差分を使います）。</summary>
        internal bool DisableKeyformPitch(int groupIndex, int keepLevel)
        {
            var group = GetKeyformGroup(groupIndex);
            if (!group.UsesPitch) return CompleteUnchanged();
            var columns = KeyformColumns(group);
            if (keepLevel < 0 || keepLevel >= group.Keys.Count / columns) return RejectKeyform("$.keyformGroups[0]", "残す段がありません。");
            var candidate = CloneGroup(group, includeKeys: false);
            candidate.Interpolation = ViewInterpolations.IsLinear(candidate.Interpolation) ? ViewInterpolations.YawLinear : ViewInterpolations.Yaw;
            candidate.PitchSupportStart = null;
            for (var i = 0; i < columns; i++) candidate.Keys.Add(CopyKey(group.Keys[keepLevel * columns + i], null));
            if (!ValidateGroupCandidate(candidate)) return false;
            VlatAuthoringCommands.ReplaceKeyformGroup(Document, groupIndex, candidate, "Stop Using Pitch In Kakudoll Keyforms");
            Selection.SelectKeyformGroup(Document.KeyformGroups[groupIndex]);
            CommitChange("形状を上下（Pitch）で変えるのをやめました。");
            return true;
        }

        /// <summary>格子のグループにPitchの段を足します。差分はその高さでの今の形（段の間の補間）から始めます。</summary>
        internal bool AddKeyformPitchLevel(int groupIndex, double pitch)
        {
            var group = GetKeyformGroup(groupIndex);
            if (!group.UsesPitch) return RejectKeyform("$.keyformGroups[0]", "先に「上下でも変える」を選んでください。");
            var columns = KeyformColumns(group);
            var levels = group.Keys.Count / columns;
            if (!VlatAuthoringCommands.IsGridKeyCountAllowed(columns, levels + 1))
                return RejectKeyform("$.keyformGroups[0].keys", "キーの総数（Yawの列 × Pitchの段）は16まで、段は4つまでです。");
            var pitches = new double[levels];
            for (var j = 0; j < levels; j++) pitches[j] = group.Keys[j * columns].Pitch ?? 0;
            var weights = new double[levels];
            PitchKeyInterpolation.Evaluate(pitch, group.PitchSupportStart ?? -90, group.PitchSupportEnd ?? 90, pitches, weights, ViewInterpolations.IsLinear(group.Interpolation));
            var candidate = CloneGroup(group, includeKeys: true);
            for (var i = 0; i < columns; i++)
            {
                var sum = new Dictionary<int, VlatAuthoringVertexDelta>();
                for (var j = 0; j < levels; j++)
                {
                    if (weights[j] == 0) continue;
                    foreach (var d in group.Keys[j * columns + i].Deltas)
                    {
                        if (!sum.TryGetValue(d.VertexIndex, out var acc)) sum[d.VertexIndex] = acc = new VlatAuthoringVertexDelta { VertexIndex = d.VertexIndex };
                        acc.PositionDelta += (float)weights[j] * d.PositionDelta;
                        acc.NormalDelta += (float)weights[j] * d.NormalDelta;
                    }
                }
                var key = new VlatAuthoringKeyform { Yaw = group.Keys[i].Yaw, Pitch = pitch };
                foreach (var d in sum.Values)
                    if (d.PositionDelta != Vector3.zero || d.NormalDelta != Vector3.zero) key.Deltas.Add(d);
                key.Deltas.Sort((a, b) => a.VertexIndex.CompareTo(b.VertexIndex));
                candidate.Keys.Add(key);
            }
            candidate.SortKeys();
            if (!ValidateGroupCandidate(candidate)) return false;
            VlatAuthoringCommands.ReplaceKeyformGroup(Document, groupIndex, candidate, "Add Kakudoll Pitch Level");
            Selection.SelectKeyformGroup(Document.KeyformGroups[groupIndex]);
            CommitChange(FormatPitch(pitch) + " の段を足しました。");
            return true;
        }

        /// <summary>格子のグループからPitchの段を消します（最後の段は消せません）。</summary>
        internal bool RemoveKeyformPitchLevel(int groupIndex, int level)
        {
            var group = GetKeyformGroup(groupIndex);
            if (!group.UsesPitch) return CompleteUnchanged();
            var columns = KeyformColumns(group);
            var levels = group.Keys.Count / columns;
            if (levels <= 1) return RejectKeyform("$.keyformGroups[0]", "最後の段は消せません。");
            if (level < 0 || level >= levels) return RejectKeyform("$.keyformGroups[0]", "その段はありません。");
            var candidate = CloneGroup(group, includeKeys: true);
            candidate.Keys.RemoveRange(level * columns, columns);
            if (!ValidateGroupCandidate(candidate)) return false;
            VlatAuthoringCommands.ReplaceKeyformGroup(Document, groupIndex, candidate, "Remove Kakudoll Pitch Level");
            Selection.SelectKeyformGroup(Document.KeyformGroups[groupIndex]);
            CommitChange("段を消しました。");
            return true;
        }

        // 格子のグループ: Yawの列を足す（全段に中立のキー。Yawだけのグループの「キーを足す」と同じ）。
        private bool AddKeyformGridColumn(int groupIndex, double yaw)
        {
            var group = GetKeyformGroup(groupIndex);
            var columns = KeyformColumns(group);
            var levels = group.Keys.Count / columns;
            if (!VlatAuthoringCommands.IsGridKeyCountAllowed(columns + 1, levels))
                return RejectKeyform("$.keyformGroups[0].keys", "キーの総数（Yawの列 × Pitchの段）は16までです。");
            var candidate = CloneGroup(group, includeKeys: true);
            for (var j = 0; j < levels; j++) candidate.Keys.Add(new VlatAuthoringKeyform { Yaw = yaw, Pitch = group.Keys[j * columns].Pitch });
            candidate.SortKeys();
            if (!ValidateGroupCandidate(candidate)) return false;
            VlatAuthoringCommands.ReplaceKeyformGroup(Document, groupIndex, candidate, "Add Kakudoll Keyform");
            var replaced = Document.KeyformGroups[groupIndex];
            var level = ActivePitchLevelHint;
            var select = replaced.Keys.Find(k => k.Yaw == yaw && k.Pitch == group.Keys[Math.Min(level, levels - 1) * columns].Pitch);
            if (select != null) Selection.SelectKeyform(replaced, select);
            CommitChange(FormatYaw(yaw) + " に全ての段のキーを足しました。");
            return true;
        }

        private bool RemoveKeyformGridColumn(int groupIndex, int keyIndex)
        {
            var group = GetKeyformGroup(groupIndex);
            var columns = KeyformColumns(group);
            if (columns <= 1) return RejectKeyform("$.keyformGroups[0].keys", "最後の列は消せません。");
            var column = keyIndex % columns;
            var candidate = CloneGroup(group, includeKeys: true);
            for (var j = candidate.Keys.Count / columns - 1; j >= 0; j--) candidate.Keys.RemoveAt(j * columns + column);
            if (!ValidateGroupCandidate(candidate)) return false;
            VlatAuthoringCommands.ReplaceKeyformGroup(Document, groupIndex, candidate, "Remove Kakudoll Keyform");
            var replaced = Document.KeyformGroups[groupIndex];
            Selection.SelectKeyform(replaced, replaced.Keys[Math.Min(keyIndex, replaced.Keys.Count - 1)]);
            CommitChange("キーの列を消しました（全ての段）。");
            return true;
        }

        private bool MoveKeyformGridColumn(int groupIndex, int keyIndex, double yaw)
        {
            var group = GetKeyformGroup(groupIndex);
            var columns = KeyformColumns(group);
            var column = keyIndex % columns;
            if (group.Keys[keyIndex].Yaw == yaw) return CompleteUnchanged();
            var candidate = CloneGroup(group, includeKeys: true);
            var selected = candidate.Keys[keyIndex];
            for (var j = 0; j * columns < candidate.Keys.Count; j++) candidate.Keys[j * columns + column].Yaw = yaw;
            candidate.SortKeys();
            if (!ValidateGroupCandidate(candidate)) return false;
            VlatAuthoringCommands.ReplaceKeyformGroup(Document, groupIndex, candidate, "Edit Kakudoll Keyform Yaw");
            var replaced = Document.KeyformGroups[groupIndex];
            Selection.SelectKeyform(replaced, replaced.Keys[candidate.Keys.IndexOf(selected)]);
            CommitChange("キーの列を " + FormatYaw(yaw) + " へ動かしました（全ての段）。");
            return true;
        }

        /// <summary>Windowが選んでいるPitchの段（列を足したあと、どの段のキーを選ぶか）。</summary>
        internal int ActivePitchLevelHint { get; set; }

        internal static int KeyformColumns(VlatAuthoringKeyformGroup group)
        {
            if (!group.UsesPitch || group.Keys.Count == 0) return Math.Max(1, group.Keys.Count);
            var columns = 0;
            while (columns < group.Keys.Count && group.Keys[columns].Pitch == group.Keys[0].Pitch) columns++;
            return Math.Max(1, columns);
        }

        // keepIdentity: 1対1の複製（グループの丸ごとの差し替え）ならidentityを引き継ぐ。段を作るための複製（1つのキーから複数）では引き継がない。
        private static VlatAuthoringKeyform CopyKey(VlatAuthoringKeyform key, double? pitch, bool keepIdentity = false)
        {
            var copy = new VlatAuthoringKeyform { Yaw = key.Yaw, Pitch = pitch };
            foreach (var d in key.Deltas) copy.Deltas.Add(d.Copy());
            if (keepIdentity) copy.AdoptIdentity(key.EditorIdentity);
            return copy;
        }

        private static VlatAuthoringKeyformGroup CloneGroup(VlatAuthoringKeyformGroup group, bool includeKeys)
        {
            var copy = new VlatAuthoringKeyformGroup
            {
                Id = group.Id, MeshBinding = group.MeshBinding, TopologyHash = group.TopologyHash,
                CoordinateSpace = group.CoordinateSpace, Interpolation = group.Interpolation,
                SupportStart = group.SupportStart, SupportEnd = group.SupportEnd,
            };
            if (group.PitchSupportStart.HasValue) { copy.PitchSupportStart = group.PitchSupportStart; copy.PitchSupportEnd = group.PitchSupportEnd; }
            copy.AdoptIdentity(group.EditorIdentity);
            if (includeKeys) foreach (var key in group.Keys) copy.Keys.Add(CopyKey(key, key.Pitch, keepIdentity: true));
            return copy;
        }

        private bool ValidateGroupCandidate(VlatAuthoringKeyformGroup group)
        {
            var keys = new YawKeyform[group.Keys.Count];
            for (var k = 0; k < keys.Length; k++) keys[k] = new YawKeyform(group.Keys[k].Yaw, null, group.Keys[k].Pitch);
            var definition = new KeyformGroup(string.IsNullOrEmpty(group.Id) ? "candidate" : group.Id, Math.Max(0, group.MeshBinding),
                string.IsNullOrEmpty(group.TopologyHash) ? "sha256:" + new string('0', 64) : group.TopologyHash,
                group.CoordinateSpace, group.Interpolation, group.SupportStart, group.SupportEnd, keys, group.PitchSupportStart, group.PitchSupportEnd);
            foreach (var diagnostic in VlatValidator.ValidateKeyformDefinition(definition))
                if (diagnostic.Severity == VlatDiagnosticSeverity.Error)
                    return RejectKeyform("$.keyformGroups[0]" + diagnostic.Path.Substring("$.keyformGroups[0]".Length), diagnostic.Message);
            return true;
        }

        // ---- 法線差分 ----

        /// <summary>
        /// キーの形（位置差分）に合わせて法線差分を作ります。元のMeshと変形後のMeshで同じ方法（RecalculateNormals）で法線を計算し、
        /// その差を元の法線に足す差分にします（UVの継ぎ目でも元の法線の分け方を保ちます）。差がない頂点は差分を持ちません。
        /// </summary>
        internal bool RecomputeKeyformNormals(int groupIndex, int keyIndex, Mesh source)
        {
            var group = GetKeyformGroup(groupIndex);
            if (keyIndex < 0 || keyIndex >= group.Keys.Count) return RejectKeyform("$.keyformGroups[0].keys", "選択キーが存在しません。");
            if (source == null) return RejectKeyform("$.keyformGroups[0]", "元のMeshがありません（パーツを選び直してください）。");
            var key = group.Keys[keyIndex];
            var vertices = source.vertices;
            var deformed = (Vector3[])vertices.Clone();
            foreach (var d in key.Deltas)
                if (d.VertexIndex >= 0 && d.VertexIndex < deformed.Length) deformed[d.VertexIndex] += d.PositionDelta;
            var before = RecalculatedNormals(source, vertices);
            var after = RecalculatedNormals(source, deformed);
            var normals = new Dictionary<int, Vector3>();
            for (var v = 0; v < before.Length; v++)
            {
                var dn = after[v] - before[v];
                if (dn.sqrMagnitude > 1e-12f) normals[v] = dn;
            }
            VlatAuthoringCommands.SetKeyformNormals(Document, groupIndex, keyIndex, normals, "Recompute Kakudoll Keyform Normals");
            CommitChange(normals.Count == 0 ? "このキーの形では法線は変わりません（法線差分を消しました）。"
                : normals.Count.ToString("N0") + " 頂点の法線差分を形に合わせて作りました。");
            return true;
        }

        /// <summary>
        /// 選んだ頂点の法線を、中心（Meshの座標）から外へ向かう向きへ寄せる差分にします（アニメ調の顔の陰影を滑らかにする球状の法線）。
        /// strengthは0〜1（1で完全に球の向き）。他の頂点の法線差分は変えません。
        /// </summary>
        internal bool SphericalKeyformNormals(int groupIndex, int keyIndex, IReadOnlyList<int> selection, Vector3 center, float strength, Mesh source)
        {
            var group = GetKeyformGroup(groupIndex);
            if (keyIndex < 0 || keyIndex >= group.Keys.Count) return RejectKeyform("$.keyformGroups[0].keys", "選択キーが存在しません。");
            if (source == null || selection == null || selection.Count == 0) return RejectKeyform("$.keyformGroups[0]", "頂点を選んでください。");
            if (!(strength >= 0 && strength <= 1)) return RejectKeyform("$.keyformGroups[0]", "強さは0〜1です。");
            var key = group.Keys[keyIndex];
            var vertices = source.vertices;
            var baseNormals = source.normals;
            if (baseNormals.Length != vertices.Length) return RejectKeyform("$.keyformGroups[0]", "このMeshには法線がありません。");
            var normals = new Dictionary<int, Vector3>();
            foreach (var d in key.Deltas) if (d.NormalDelta != Vector3.zero) normals[d.VertexIndex] = d.NormalDelta;
            var positions = new Dictionary<int, Vector3>();
            foreach (var d in key.Deltas) positions[d.VertexIndex] = d.PositionDelta;
            foreach (var v in selection)
            {
                if (v < 0 || v >= vertices.Length) continue;
                var p = vertices[v] + (positions.TryGetValue(v, out var dp) ? dp : Vector3.zero);
                var outward = (p - center).normalized;
                var n0 = baseNormals[v].normalized;
                if (outward == Vector3.zero) continue;
                var target = Vector3.Lerp(n0, outward, strength).normalized;
                var dn = target - baseNormals[v];
                if (dn.sqrMagnitude > 1e-12f) normals[v] = dn;
                else normals.Remove(v);
            }
            VlatAuthoringCommands.SetKeyformNormals(Document, groupIndex, keyIndex, normals, "Spherize Kakudoll Keyform Normals");
            CommitChange(selection.Count.ToString("N0") + " 頂点の法線を球の向きへ寄せました（強さ " + strength.ToString("0.##") + "）。");
            return true;
        }

        /// <summary>キーの法線差分をすべて消します（位置差分はそのまま）。</summary>
        internal bool ClearKeyformNormals(int groupIndex, int keyIndex)
        {
            var group = GetKeyformGroup(groupIndex);
            if (keyIndex < 0 || keyIndex >= group.Keys.Count) return RejectKeyform("$.keyformGroups[0].keys", "選択キーが存在しません。");
            if (!VlatAuthoringPersistence.KeyHasNormals(group.Keys[keyIndex])) return CompleteUnchanged();
            VlatAuthoringCommands.SetKeyformNormals(Document, groupIndex, keyIndex, new Dictionary<int, Vector3>(), "Clear Kakudoll Keyform Normals");
            CommitChange("このキーの法線差分を消しました（形はそのままです）。");
            return true;
        }

        // 同じ三角形・同じ頂点の分け方で、位置だけ変えたMeshの法線（Unityの計算）。
        private static Vector3[] RecalculatedNormals(Mesh source, Vector3[] positions)
        {
            var mesh = new Mesh { indexFormat = source.indexFormat, hideFlags = HideFlags.HideAndDontSave };
            try
            {
                mesh.vertices = positions;
                mesh.subMeshCount = source.subMeshCount;
                for (var s = 0; s < source.subMeshCount; s++)
                    if (source.GetTopology(s) == MeshTopology.Triangles) mesh.SetTriangles(source.GetTriangles(s), s);
                mesh.RecalculateNormals();
                return mesh.normals;
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); }
        }

        internal static string FormatPitch(double pitch) =>
            (pitch > 0 ? "上から " : pitch < 0 ? "下から " : "水平 ") + Math.Abs(pitch).ToString("0.#") + "°";
    }
}
