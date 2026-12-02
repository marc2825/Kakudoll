using Anatawa12.AvatarOptimizer.API;
using UnityEditor;
using VLat.Runtime;

namespace VLat.Editor.AvatarOptimizer
{
    // Avatar Optimizer（AAO）に、Kakudollの部品とShaderが何を使うかを知らせる（AAOがあるプロジェクトだけコンパイルされる）。
    // 知らせないと、AAOのTrace and Optimizeは知らない部品として警告し、参照先を保守的に残す。

    // KakudollViewDependentPlayer: CPU Runtimeでは実行時に頭部と対象のRendererを読む。GPU Runtimeにする文書は、
    // Kakudollの最後のpass（AAOの後）でこの部品を外す。対象のRendererは文書のハッシュで実行時に探すため、依存としては宣言できない。
    [ComponentInformation(typeof(KakudollViewDependentPlayer))]
    internal sealed class KakudollPlayerInformation : ComponentInformation<KakudollViewDependentPlayer>
    {
        protected override void CollectDependency(KakudollViewDependentPlayer component, ComponentDependencyCollector collector)
        {
            collector.MarkEntrypoint();
            collector.MarkBehaviour();
            if (component.HeadOverride != null) collector.AddDependency(component.HeadOverride);
            if (component.AvatarRootOverride != null) collector.AddDependency(component.AvatarRootOverride);
            if (component.VrmInstance != null) collector.AddDependency(component.VrmInstance);
        }
    }

    // KakudollGpuRenderer: 対象のRendererに頭部の行列を渡す。Rendererが残る限り必要で、頭部のTransformを読む。
    [ComponentInformation(typeof(KakudollGpuRenderer))]
    internal sealed class KakudollGpuRendererInformation : ComponentInformation<KakudollGpuRenderer>
    {
        protected override void CollectDependency(KakudollGpuRenderer component, ComponentDependencyCollector collector)
        {
            collector.MarkBehaviour();
            if (component.TargetRenderer != null) collector.AddDependency(component.TargetRenderer, component);
            if (component.Head != null) collector.AddDependency(component.Head);
        }
    }

    // 参照Shader（Kakudoll/View-Dependent Toon）: 頂点番号を頂点IDで引く変種（KD_INDEX_VERTEXID）では頂点の順を使う。
    // 知らせるのは頂点IDの使用だけ。textureとUVの使用は知らせない（知らせると全textureを列挙する必要があり、AAOはUVの使用が不明なMaterialの
    // UVを動かさないので、UV4〜UV7の頂点番号は守られる）。lilToonの拡張版は生成されるShaderのため登録しない（不明として扱われる）。
    [InitializeOnLoad]
    internal static class KakudollShaderInformation
    {
        internal const string ToonShaderGuid = "329f00a38dff4106b1394ea4abafbb3a";

        static KakudollShaderInformation()
        {
            ShaderInformationRegistry.RegisterShaderInformationWithGUID(ToonShaderGuid, new ToonInformation());
        }

        private sealed class ToonInformation : ShaderInformation
        {
            public override ShaderInformationKind SupportedInformationKind => ShaderInformationKind.VertexIndexUsage;

            public override void GetMaterialInformation(MaterialInformationCallback matInfo)
            {
                if (matInfo.IsShaderKeywordEnabled("KD_INDEX_VERTEXID") != false) matInfo.RegisterVertexIndexUsage();
            }
        }
    }
}
