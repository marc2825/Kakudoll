using UnrealBuildTool;

public class KakudollCheckEditorTarget : TargetRules
{
    public KakudollCheckEditorTarget(TargetInfo target) : base(target)
    {
        Type = TargetType.Editor;
        DefaultBuildSettings = BuildSettingsVersion.V7;
        IncludeOrderVersion = EngineIncludeOrderVersion.Unreal5_8;
        ExtraModuleNames.Add("KakudollCheck");
    }
}
