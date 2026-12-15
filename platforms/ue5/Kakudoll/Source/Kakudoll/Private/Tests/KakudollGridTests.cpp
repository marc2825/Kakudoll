#include "KakudollComponent.h"
#include "Misc/AutomationTest.h"
#include "UObject/StrongObjectPtr.h"

#if WITH_DEV_AUTOMATION_TESTS

IMPLEMENT_SIMPLE_AUTOMATION_TEST(FKakudollGridTest, "Kakudoll.Runtime.Grid",
    EAutomationTestFlags::EditorContext | EAutomationTestFlags::EngineFilter)

bool FKakudollGridTest::RunTest(const FString& Parameters)
{
    FKakudollGrid Grid;
    Grid.YawStart = 90;
    Grid.YawEnd = 270;
    Grid.Yaws = {135, 225};
    Grid.MorphNames = {FName("A"), FName("B")};
    double W[FKakudollGrid::MaxKeys];
    TestTrue(TEXT("Wrap"), Grid.Evaluate(-135, 0, W));
    TestEqual(TEXT("Wrapped key"), W[1], 1.);
    Grid.Evaluate(180, 45, W);
    TestEqual(TEXT("Between"), W[0], .5);
    Grid.Evaluate(90, 0, W);
    TestEqual(TEXT("Start"), W[0] + W[1], 0.);
    Grid.Evaluate(-90, 0, W);
    TestEqual(TEXT("End"), W[0] + W[1], 0.);
    Grid.bLinear = true;
    Grid.Evaluate(157.5, 0, W);
    TestEqual(TEXT("Linear interior"), W[1], .25);
    Grid.Evaluate(101.25, 0, W);
    TestEqual(TEXT("Smooth outer interval"), W[0], .15625);
    Grid.Pitches = {-30., 30.};
    Grid.MorphNames.Append({NAME_None, FName("C")});
    TestTrue(TEXT("2D"), Grid.Evaluate(157.5, 0, W));
    TestEqual(TEXT("Neutral cell participates"), W[2], .375);
    TestEqual(TEXT("Product"), W[3], .125);
    Grid.MorphNames[3] = FName("a");
    TestFalse(TEXT("No duplicate names"), Grid.Evaluate(157.5, 0, W));
    TestEqual(TEXT("Clear on failure"), W[2], 0.);
    Grid.MorphNames[3] = FName("C");
    Grid.Pitches[0] = Grid.Pitches[1];
    TestFalse(TEXT("Reject duplicate pitch"), Grid.IsValid());
    Grid.Pitches[0] = -30.;
    Grid.YawEnd = Grid.YawStart + 360.;
    TestFalse(TEXT("Reject full circle"), Grid.IsValid());
    return true;
}

IMPLEMENT_SIMPLE_AUTOMATION_TEST(FKakudollViewTest, "Kakudoll.Runtime.HeadFrame",
    EAutomationTestFlags::EditorContext | EAutomationTestFlags::EngineFilter)

bool FKakudollViewTest::RunTest(const FString& Parameters)
{
    TStrongObjectPtr<UKakudollProfile> Profile(NewObject<UKakudollProfile>());
    double Yaw, Pitch;
    const FTransform Head(FRotator(15, 45, 30), FVector(100, 300, 140), FVector(1.5, .5, 2.));
    Profile->ViewOrigin = FVector(3, 1, 2);
    Profile->ViewRotation = FQuat(FVector::UpVector, UE_DOUBLE_PI / 6);
    const FVector P = Head.TransformPosition(Profile->ViewOrigin + FVector(100, 0, 100));
    TestTrue(TEXT("Head-relative camera"), Profile->GetViewAngles(Head, P, Yaw, Pitch));
    TestTrue(TEXT("Yaw"), FMath::IsNearlyEqual(Yaw, 30., 1.e-5));
    TestTrue(TEXT("Pitch"), FMath::IsNearlyEqual(Pitch, 45., 1.e-5));
    TestFalse(TEXT("At origin"), Profile->GetViewAngles(Head, Head.TransformPosition(Profile->ViewOrigin), Yaw, Pitch));
    TStrongObjectPtr<UKakudollComponent> Component(NewObject<UKakudollComponent>());
    Component->Profile = Profile.Get();
    TestFalse(TEXT("No avatar"), Component->ApplyAngles(0, 0));
    return true;
}
#endif
