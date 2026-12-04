using System.Collections.Generic;
using VLat.Core.Model;
using VLat.Core.Validation;

namespace VLat.Editor.Authoring
{
    internal static partial class VlatAuthoringPersistence
    {
        // 構造（null・版・旧形式との混在）だけをここで見る。値域・参照先・競合はBuildImmutable後のCore検証が同じ規則で見る。
        private static void ValidateAppearanceStructure(VlatAuthoringDocument source, List<VlatDiagnostic> diagnostics)
        {
            if (source.AppearanceTracks.Count == 0) return;
            var expected = VlatAuthoringCommands.ContentVersion(source);
            if (source.Layers.Count != 0 || source.Bands.Count != 0 || (source.Textures.Count != 0 && !VlatValidator.IsViewEditingCapableVersion(expected)))
                diagnostics.Add(VlatAuthoringResultUtility.Error("$.appearanceTracks",
                    "外観トラックは旧形式（v0.1）のLayer/AngleBandと同じファイルに入れられません。"));
            if (source.Metadata.Version != expected)
                diagnostics.Add(VlatAuthoringResultUtility.Error("$.vlat.version", "外観トラックを含むこのファイルはversion " + expected + "です（版は中身から決まります）。"));
            for (var t = 0; t < source.AppearanceTracks.Count; t++)
            {
                var track = source.AppearanceTracks[t];
                var path = "$.appearanceTracks[" + t + "]";
                if (track == null)
                {
                    diagnostics.Add(VlatAuthoringResultUtility.Error(path, "トラックがnullです。"));
                    continue;
                }
                if (track.MeshBinding < 0 || track.MeshBinding >= source.Metadata.MeshBindings.Count ||
                    source.Metadata.MeshBindings[track.MeshBinding] == null)
                    diagnostics.Add(VlatAuthoringResultUtility.Error(path + ".target.meshBinding", "対象のRendererを設定してください。"));
                for (var k = 0; k < track.Keys.Count; k++)
                    if (track.Keys[k] == null || track.Keys[k].Value == null)
                        diagnostics.Add(VlatAuthoringResultUtility.Error(path + ".keys[" + k + "]", "キーがnullです。"));
            }
        }

        private static AppearanceTrack[] BuildAppearanceTracks(VlatAuthoringDocument source)
        {
            var tracks = new AppearanceTrack[source.AppearanceTracks.Count];
            for (var t = 0; t < tracks.Length; t++) tracks[t] = source.AppearanceTracks[t].ToImmutable();
            return tracks;
        }
    }
}
