using UnrealBuildTool;

public class KakudollEditor : ModuleRules
{
    public KakudollEditor(ReadOnlyTargetRules target) : base(target)
    {
        PCHUsage = PCHUsageMode.UseExplicitOrSharedPCHs;
        PublicDependencyModuleNames.AddRange(new[] { "Core", "CoreUObject", "Engine", "Kakudoll" });
        PrivateDependencyModuleNames.AddRange(new[] { "UnrealEd", "MeshDescription", "StaticMeshDescription",
            "SkeletalMeshDescription", "AssetTools", "AssetRegistry", "ToolMenus", "Slate", "SlateCore", "ContentBrowser",
            "RenderCore", "RHI" });
    }
}
