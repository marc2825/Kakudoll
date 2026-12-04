using System;
using System.Collections.Generic;
using nadena.dev.ndmf;
using nadena.dev.ndmf.localization;
using UnityEngine;
using VLat.Editor.Authoring;

[assembly: ExportsPlugin(typeof(VLat.Editor.NDMF.KakudollNdmfPlugin))]

namespace VLat.Editor.NDMF
{
    /// <summary>
    /// NDMF（Non-Destructive Modular Framework）のplugin。ビルド用のclone（元のアバターではない）にだけ処理します。
    /// 一般Unity（Generic）: Kakudollの文書を、Playerの設定に従ってCPU RuntimeのままにするかGPU Runtimeに焼き込みます。
    /// 焼き込みは2回に分けます。Resolvingで文書のMeshを照合し、Meshの複製に永続IDを書きます。Optimizing（Modular Avatar・
    /// Avatar Optimizerの後）で最終のMeshからIDを読み、結合・削除・並べ替えの後の頂点とslotに焼きます。
    /// VRChat（PC）: 静的経路で焼きます。一般Unityと同じくResolvingで永続IDを書き、Optimizingで最終のMeshに焼いて、対象のRendererのrootBoneを頭部にし、
    /// Kakudollのコンポーネントをすべて外します（実行時のC#を残さない。VRChatクライアントでの製品のビルドの確認は未実施）。
    /// VRChat（Android・iOS）: 独自のShaderを使えないため、Kakudollのコンポーネントを外し、視点依存の効果を含めないことを報告します（Transforming）。
    /// </summary>
    [RunsOnAllPlatforms]
    public sealed class KakudollNdmfPlugin : Plugin<KakudollNdmfPlugin>
    {
        internal const string ModularAvatar = "nadena.dev.modular-avatar";
        internal const string AvatarOptimizer = "com.anatawa12.avatar-optimizer";

        /// <summary>pluginの識別名。</summary>
        public override string QualifiedName => "jp.vlat.kakudoll";

        /// <summary>表示名。</summary>
        public override string DisplayName => "Kakudoll";

        /// <inheritdoc />
        protected override void Configure()
        {
            // EditorOnlyの除去（NDMF）とModular Avatarの解決の後、Meshを変えるツールより前。
            InPhase(BuildPhase.Resolving)
                .AfterPlugin("nadena.dev.ndmf.InternalPasses")
                .AfterPlugin(ModularAvatar)
                .OnPlatforms(new[] { WellKnownPlatforms.Generic }, sequence =>
                    sequence.Run("Kakudoll: 文書のMeshを照合し、永続IDを書く（一般Unity）", context =>
                        context.GetState<KakudollNdmfState>().Generic = KakudollAvatarBuild.PrepareGeneric(context.AvatarRootObject,
                            context.PlatformProvider.QualifiedName, true, Register)));
            InPhase(BuildPhase.Resolving)
                .AfterPlugin("nadena.dev.ndmf.InternalPasses")
                .AfterPlugin(ModularAvatar)
                .OnPlatforms(new[] { WellKnownPlatforms.VRChatAvatar30 }, sequence =>
                    sequence.Run("Kakudoll: 文書のMeshを照合し、永続IDを書く（VRChat、静的経路）", context =>
                    {
                        if (KakudollAvatarBuild.BuildsForMobile()) return;
                        context.GetState<KakudollNdmfState>().VRChat = KakudollAvatarBuild.PrepareVRChat(context.AvatarRootObject,
                            context.PlatformProvider.QualifiedName, Register);
                    }));
            InPhase(BuildPhase.Transforming)
                .AfterPlugin(ModularAvatar)
                .OnPlatforms(new[] { WellKnownPlatforms.VRChatAvatar30 }, sequence =>
                    sequence.Run("Kakudoll: VRChatのAndroid・iOS向けにKakudollのコンポーネントを外す", context =>
                    {
                        if (!KakudollAvatarBuild.BuildsForMobile()) return;
                        Publish(KakudollAvatarBuild.StripForVRChat(context.AvatarRootObject, context.PlatformProvider.QualifiedName));
                    }));
            InPhase(BuildPhase.Optimizing)
                .AfterPlugin(ModularAvatar)
                .AfterPlugin(AvatarOptimizer)
                .OnPlatforms(new[] { WellKnownPlatforms.Generic }, sequence =>
                    sequence.Run("Kakudoll: 視点依存の形状・外観を最終のMeshに組み込む（一般Unity）", context =>
                    {
                        var state = context.GetState<KakudollNdmfState>().Generic;
                        if (state == null) return;
                        Publish(KakudollAvatarBuild.FinishGeneric(state, context.AvatarRootObject, asset => context.AssetSaver.SaveAsset(asset)));
                    }));
            InPhase(BuildPhase.Optimizing)
                .AfterPlugin(ModularAvatar)
                .AfterPlugin(AvatarOptimizer)
                .OnPlatforms(new[] { WellKnownPlatforms.VRChatAvatar30 }, sequence =>
                    sequence.Run("Kakudoll: 視点依存の形状・外観を最終のMeshに組み込み、rootBoneを頭部にする（VRChat、静的経路）", context =>
                    {
                        var state = context.GetState<KakudollNdmfState>().VRChat;
                        if (state == null) return;
                        Publish(KakudollAvatarBuild.FinishVRChat(state, context.AvatarRootObject, asset => context.AssetSaver.SaveAsset(asset)));
                    }));
        }

        // 元のMeshと永続IDを書いた複製の対応をNDMFに知らせる（エラー報告で元のアセットを辿るため）。同じMeshを2回置き換えたときは最初の対応を残す。
        private static void Register(UnityEngine.Object original, UnityEngine.Object copy)
        {
            try
            {
                ObjectRegistry.TryRegisterReplacedObject(ObjectRegistry.GetReference(original), copy);
            }
            catch (Exception exception) when (exception is ArgumentException || exception is NullReferenceException)
            {
                Debug.LogWarning("Kakudoll: 永続IDを書いたMeshをNDMFの対応表に登録できません（ビルドは続けます）: " + exception.Message);
            }
        }

        // 報告をLibraryにJSONで書き、NDMFのエラー報告とConsoleに要点を出す。
        private static void Publish(KakudollAvatarBuildReport report)
        {
            if (!report.HasWork) return;
            var path = KakudollAvatarBuild.WriteReport(report);
            foreach (var error in report.errors) ErrorReport.ReportError(new KakudollNdmfMessage(ErrorSeverity.Error, error, path));
            foreach (var warning in report.warnings) ErrorReport.ReportError(new KakudollNdmfMessage(ErrorSeverity.NonFatal, warning, path));
            var summary = report.players.Count + " 件の文書、外したコンポーネント " + report.removedComponents.Count + " 件" +
                (report.route == "vrchat-static" ? "（VRChatの静的経路。VRChatクライアントでの確認は未実施）" : string.Empty);
            ErrorReport.ReportError(new KakudollNdmfMessage(ErrorSeverity.Information, summary, path));
            Debug.Log("Kakudoll（NDMF " + report.platform + "）: " + summary + "。報告: " + path);
        }
    }

    // ビルドひとつの間の状態（ResolvingからOptimizingへ渡す）。
    internal sealed class KakudollNdmfState
    {
        internal KakudollGenericBuildState Generic;
        internal KakudollGenericBuildState VRChat;
    }

    internal sealed class KakudollNdmfMessage : SimpleError
    {
        private static readonly Localizer Messages = new Localizer("ja-JP", () => new List<(string, Func<string, string>)>
        {
            ("ja-JP", Lookup),
            ("en-US", Lookup),
        });

        private readonly ErrorSeverity _severity;
        private readonly string _message;
        private readonly string _report;

        internal KakudollNdmfMessage(ErrorSeverity severity, string message, string report)
        {
            _severity = severity;
            _message = message ?? string.Empty;
            _report = report ?? string.Empty;
        }

        public override Localizer Localizer => Messages;

        public override ErrorSeverity Severity => _severity;

        public override string TitleKey => "kakudoll.message";

        public override string[] TitleSubst => new[] { _message };

        public override string[] DetailsSubst => new[] { _message, _report };

        private static string Lookup(string key)
        {
            switch (key)
            {
                case "kakudoll.message": return "Kakudoll: {0}";
                case "kakudoll.message:description": return "詳しい報告: {1}";
                case "kakudoll.message:hint": return "Kakudollの対応範囲は docs/product/CAPABILITY_MATRIX.md を見てください。";
                default: return null;
            }
        }
    }
}
