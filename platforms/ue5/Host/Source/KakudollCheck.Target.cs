using UnrealBuildTool;

public class KakudollCheckTarget : TargetRules
{
    public KakudollCheckTarget(TargetInfo target) : base(target)
    {
        Type = TargetType.Game;
        DefaultBuildSettings = BuildSettingsVersion.V7;
        IncludeOrderVersion = EngineIncludeOrderVersion.Unreal5_8;
        ExtraModuleNames.Add("KakudollCheck");
    }
}
