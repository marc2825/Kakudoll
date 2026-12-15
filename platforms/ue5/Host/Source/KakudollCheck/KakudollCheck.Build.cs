using UnrealBuildTool;

public class KakudollCheck : ModuleRules
{
    public KakudollCheck(ReadOnlyTargetRules target) : base(target)
    {
        PCHUsage = PCHUsageMode.UseExplicitOrSharedPCHs;
        PublicDependencyModuleNames.AddRange(new[] { "Core", "CoreUObject", "Engine" });
        PrivateDependencyModuleNames.AddRange(new[] { "Kakudoll", "RenderCore", "RHI" });
    }
}
