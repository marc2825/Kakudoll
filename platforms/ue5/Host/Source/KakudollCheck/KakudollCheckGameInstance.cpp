#include "KakudollCheckGameInstance.h"
#include "KakudollComponent.h"
#include "Animation/MorphTarget.h"
#include "Camera/CameraComponent.h"
#include "Components/SceneCaptureComponent2D.h"
#include "Components/SkeletalMeshComponent.h"
#include "Engine/SkeletalMesh.h"
#include "Engine/TextureRenderTarget2D.h"
#include "Engine/World.h"
#include "GameFramework/Actor.h"
#include "Misc/CommandLine.h"
#include "UnrealClient.h"

namespace
{
constexpr int32 Side = 1024;
const FVector Front(100, 0, 0);
const FVector Back(-100, 0, 0);
const FVector Oblique(50, 50 * FMath::Sqrt(3.), 0);
}

void UKakudollCheckGameInstance::OnStart()
{
    Super::OnStart();
    if (!FParse::Param(FCommandLine::Get(), TEXT("KakudollCheckRuntime"))) return;
    USkeletalMesh* Asset = LoadObject<USkeletalMesh>(nullptr, TEXT("/Game/KakudollChecks/KD_Mesh.KD_Mesh"));
    UKakudollProfile* Profile = LoadObject<UKakudollProfile>(nullptr, TEXT("/Game/KakudollChecks/KD_Profile.KD_Profile"));
    if (!Asset || !Profile || !Profile->Grid.IsValid() || Profile->Grid.MorphNames.Num() != 1)
        return Finish(false, TEXT("missing cooked mesh or profile"));
    Morph = Profile->Grid.MorphNames[0];
    if (!Asset->FindMorphTargetAndIndex(Morph, Index))
        return Finish(false, TEXT("missing cooked morph"));

    AActor* Owner = GetWorld()->SpawnActor<AActor>();
    if (!Owner) return Finish(false, TEXT("spawn actor"));
    Mesh = NewObject<USkeletalMeshComponent>(Owner);
    Owner->SetRootComponent(Mesh);
    Mesh->SetSkeletalMesh(Asset);
    Mesh->VisibilityBasedAnimTickOption = EVisibilityBasedAnimTickOption::AlwaysTickPoseAndRefreshBones;
    Mesh->SetForcedLOD(1);
    Mesh->RegisterComponent();
    Driver = NewObject<UKakudollComponent>(Owner);
    Driver->TargetMesh = Mesh;
    Driver->Profile = Profile;
    Driver->HeadSocket = Mesh->GetBoneName(0);
    Driver->ViewCamera = NewObject<UCameraComponent>(Owner);
    Driver->ViewCamera->RegisterComponent();
    Driver->ViewCamera->SetWorldLocation(Mesh->GetSocketTransform(Driver->HeadSocket).TransformPosition(Back));
    Driver->RegisterComponent();

    // 視点入力用カメラとは別に固定した正投影で撮影し、移動した量を深度画像から読み取る。
    Capture = NewObject<USceneCaptureComponent2D>(Owner);
    Capture->bCaptureEveryFrame = false;
    Capture->bCaptureOnMovement = false;
    Capture->ProjectionType = ECameraProjectionMode::Orthographic;
    Capture->OrthoWidth = FMath::Max(10.f, static_cast<float>(Mesh->Bounds.BoxExtent.GetMax()) * 2.6f);
    Capture->CaptureSource = ESceneCaptureSource::SCS_SceneDepth;
    Capture->PrimitiveRenderMode = ESceneCapturePrimitiveRenderMode::PRM_UseShowOnlyList;
    Capture->ShowOnlyComponent(Mesh);
    Capture->TextureTarget = NewObject<UTextureRenderTarget2D>(Capture);
    Capture->TextureTarget->InitCustomFormat(Side, Side, PF_FloatRGBA, true);
    Capture->TextureTarget->UpdateResourceImmediate(true);
    Capture->SetWorldLocation(Mesh->Bounds.Origin - FVector(Capture->OrthoWidth * 2, 0, 0));
    Capture->RegisterComponent();
    AfterTick = FWorldDelegates::OnWorldPostActorTick.AddUObject(this, &UKakudollCheckGameInstance::Inspect);
}

bool UKakudollCheckGameInstance::Measure(double& Center)
{
    Capture->CaptureScene();
    TArray<FFloat16Color> Depth;
    if (!Capture->TextureTarget->GameThread_GetRenderTargetResource()->ReadFloat16Pixels(Depth) ||
        Depth.Num() != Side * Side) return false;
    int32 Count = 0;
    double Sum = 0;
    for (int32 I = 0; I < Depth.Num(); ++I)
    {
        const float Z = Depth[I].R.GetFloat();
        if (Z > 0 && Z < Capture->OrthoWidth * 5)
        {
            ++Count;
            Sum += I / Side;
        }
    }
    if (Count < 100 || Count > Side * Side * .95) return false;
    Center = Sum / Count;
    return true;
}

void UKakudollCheckGameInstance::Inspect(UWorld* World, ELevelTick TickType, float DeltaSeconds)
{
    if (World != GetWorld() || ++Frame < 0) return;
    static const FVector Inputs[] = {Back, Front, Oblique, Oblique, Oblique, Front, Front, Back, Oblique, Front, Front};
    static constexpr float Expected[] = {0, 1, .5f, .5f, .5f, 1, 1, 0, .5f, 1, 0};
    if (Frame >= UE_ARRAY_COUNT(Expected)) return;
    if (!Driver->IsSkinCacheAllowed()) return Finish(false, TEXT("Compute Skin Cache unavailable"));
    if (!Mesh->MorphTargetWeights.IsValidIndex(Index) ||
        !FMath::IsNearlyEqual(Mesh->MorphTargetWeights[Index], Expected[Frame]))
        return Finish(false, TEXT("unexpected evaluated weight"));
    double Center = 0;
    if (!Measure(Center)) return Finish(false, TEXT("could not read depth"));
    if (Frame == 0) Baseline = Center;
    const double Pixels = Baseline - Center;
    const double Target = Side * .5 * Expected[Frame] / Capture->OrthoWidth;
    UE_LOG(LogTemp, Display, TEXT("Kakudoll frame=%d weight=%.3f displacement=%.3fpx target=%.3fpx revision=%u"),
        Frame, Expected[Frame], Pixels, Target, Mesh->GetBoneTransformRevisionNumber());
    if (FMath::Abs(Pixels - Target) > 1.0 || (Target > 0 && Pixels <= 0))
        bMatched = false;
    if (Frame == UE_ARRAY_COUNT(Expected) - 1)
        return Finish(bMatched, bMatched ? TEXT("all rendered frames") : TEXT("unexpected rendered displacement"));
    Driver->ViewCamera->SetWorldLocation(Mesh->GetSocketTransform(Driver->HeadSocket).TransformPosition(Inputs[Frame + 1]));
    if (Frame == UE_ARRAY_COUNT(Expected) - 2) Driver->Deactivate();
}

void UKakudollCheckGameInstance::Finish(bool bSuccess, const TCHAR* Detail)
{
    FWorldDelegates::OnWorldPostActorTick.Remove(AfterTick);
    UE_LOG(LogTemp, Display, TEXT("Kakudoll cooked check %s (%s)"), bSuccess ? TEXT("PASS") : TEXT("FAIL"), Detail);
    FPlatformMisc::RequestExitWithStatus(false, bSuccess ? 0 : 2, TEXT("KakudollCheck"));
}

void UKakudollCheckGameInstance::Shutdown()
{
    FWorldDelegates::OnWorldPostActorTick.Remove(AfterTick);
    Super::Shutdown();
}
