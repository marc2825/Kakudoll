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
    /// VRChat: 実行時のC#を使えないため、Kakudollのコンポーネントを外し、視点依存の効果を含めないことを報告します。
    /// Modular Avatarの後（Transforming）に動きます。Avatar Optimizerとの組み合わせは未検証です（docs/product/NDMF_INTEGRATION.md）。
    /// </summary>
    [RunsOnAllPlatforms]
    public sealed class KakudollNdmfPlugin : Plugin<KakudollNdmfPlugin>
    {
        /// <summary>pluginの識別名。</summary>
        public override string QualifiedName => "jp.vlat.kakudoll";

        /// <summary>表示名。</summary>
        public override string DisplayName => "Kakudoll";

        /// <inheritdoc />
        protected override void Configure()
        {
            InPhase(BuildPhase.Transforming)
                .AfterPlugin("nadena.dev.modular-avatar")
                .OnPlatforms(new[] { WellKnownPlatforms.VRChatAvatar30 }, sequence =>
                    sequence.Run("Kakudoll: VRChat向けにKakudollのコンポーネントを外す", context =>
                        Publish(KakudollAvatarBuild.StripForVRChat(context.AvatarRootObject, context.PlatformProvider.QualifiedName))))
                .OnPlatforms(new[] { WellKnownPlatforms.Generic }, sequence =>
                    sequence.Run("Kakudoll: 視点依存の形状・外観を組み込む（一般Unity）", context =>
                        Publish(KakudollAvatarBuild.BuildGeneric(context.AvatarRootObject, asset => context.AssetSaver.SaveAsset(asset),
                            context.PlatformProvider.QualifiedName))));
        }

        // 報告をLibraryにJSONで書き、NDMFのエラー報告とConsoleに要点を出す。
        private static void Publish(KakudollAvatarBuildReport report)
        {
            if (!report.HasWork) return;
            var path = KakudollAvatarBuild.WriteReport(report);
            foreach (var error in report.errors) ErrorReport.ReportError(new KakudollNdmfMessage(ErrorSeverity.Error, error, path));
            foreach (var warning in report.warnings) ErrorReport.ReportError(new KakudollNdmfMessage(ErrorSeverity.NonFatal, warning, path));
            var summary = report.players.Count + " 件の文書、外したコンポーネント " + report.removedComponents.Count + " 件";
            ErrorReport.ReportError(new KakudollNdmfMessage(ErrorSeverity.Information, summary, path));
            Debug.Log("Kakudoll（NDMF " + report.platform + "）: " + summary + "。報告: " + path);
        }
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
